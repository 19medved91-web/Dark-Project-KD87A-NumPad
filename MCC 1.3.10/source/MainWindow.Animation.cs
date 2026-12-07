using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private byte[] animationPreview;
        private string animationPreviewId;
        private readonly object animationPreviewGate=new object();
        private readonly SemaphoreSlim animationResourceGate=new SemaphoreSlim(1,1);
        private bool animationImporting;
        private uint animationPreviewGeneration;

        private async void AnimationFromUi(Dictionary<string,object> message)
        {
            object raw;string action=message.TryGetValue("action",out raw)?raw as string:null;
            int requestId=message.TryGetValue("requestId",out raw)&&raw is int?(int)raw:0;
            int fps=message.TryGetValue("fps",out raw)&&raw is int?(int)raw:30;
            if(action=="release"){
                unchecked{animationPreviewGeneration++;}
                lock(animationPreviewGate){animationPreview=null;animationPreviewId=null;}return;
            }
            if(closing||Program.OfflineUi)return;
            if(animationImporting||(FirmwareBusy&&action!="preview")){await ReportAnimation(requestId,null,"Дождитесь завершения текущей операции.");return;}
            bool importing=action=="images"||action=="gif";
            if(!importing&&action!="preview"&&action!="fps"&&action!="reset"){await ReportAnimation(requestId,null,"Неизвестная команда анимации.");return;}
            uint generation=animationPreviewGeneration;
            animationImporting=true;
            ScreenAnimation.Metadata metadata=null;
            string error=null;
            try{
                if(action=="reset"){
                    unchecked{animationPreviewGeneration++;}
                    generation=animationPreviewGeneration;
                    lock(animationPreviewGate){animationPreview=null;animationPreviewId=null;}
                    metadata=await Task.Run(delegate{return ScreenAnimation.Reset();});
                }else{
                    byte[] data;
                    if(importing){
                        string[] paths;
                        using(var dialog=new OpenFileDialog()){
                            dialog.Title=action=="gif"?"Выберите GIF (до 69 кадров)":"Выберите от 1 до 69 изображений";
                            dialog.Multiselect=action=="images";dialog.CheckFileExists=true;dialog.RestoreDirectory=true;
                            dialog.Filter=action=="gif"?"GIF (*.gif)|*.gif":"Изображения (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.ico)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.ico";
                            if(dialog.ShowDialog(this)!=DialogResult.OK){await ReportAnimation(requestId,null,"Выбор отменён.");return;}
                            paths=dialog.FileNames;
                        }
                        data=await Task.Run(delegate{return ScreenAnimation.Import(paths,action=="gif",fps);});
                    }else if(action=="fps")data=await Task.Run(delegate{return ScreenAnimation.ChangeFps(fps);});
                    else data=await Task.Run(delegate{return ScreenAnimation.ReadCurrent();});
                    metadata=await Task.Run(delegate{return ScreenAnimation.PreviewMetadata(data);});
                    if(closing||generation!=animationPreviewGeneration)return;
                    lock(animationPreviewGate){animationPreview=data;animationPreviewId=metadata.id;}
                }
            }catch(Exception ex){error=ex.Message;metadata=null;}
            finally{animationImporting=false;}
            if(!closing&&generation==animationPreviewGeneration)await ReportAnimation(requestId,metadata,error);
        }
        private async Task ReportAnimation(int requestId,ScreenAnimation.Metadata metadata,string error)
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            var result=new{ok=error==null,error=error,requestId=requestId,count=metadata==null?0:metadata.count,
                delays=metadata==null?new int[0]:metadata.delays,id=metadata==null?null:metadata.id,
                mode=metadata==null?null:metadata.mode,fps=metadata==null?0:metadata.fps};
            try{await web.ExecuteScriptAsync("window.__nativeScreenAnimationResult&&window.__nativeScreenAnimationResult("+Program.Json.Serialize(result)+")");}catch(Exception){}
        }
        private Stream AnimationResource(string address)
        {
            Uri uri;
            if(!Uri.TryCreate(address,UriKind.Absolute,out uri)||uri.Scheme!="https"||
                !String.Equals(uri.Host,"medved.local",StringComparison.OrdinalIgnoreCase)||uri.Query.Length!=0||uri.Fragment.Length!=0)
                return null;
            byte[] data;string id;
            lock(animationPreviewGate){data=animationPreview;id=animationPreviewId;}
            if(data==null||id==null)return null;
            string prefix="/animation/"+id+"/frame-",path=uri.AbsolutePath;
            if(!path.StartsWith(prefix,StringComparison.Ordinal)||!path.EndsWith(".png",StringComparison.Ordinal))return null;
            string text=path.Substring(prefix.Length,path.Length-prefix.Length-4);int index;
            if(!Int32.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out index)||index<0||index>=data[6])return null;
            try{return ScreenAnimation.FramePng(data,index);}catch(ArgumentException){return null;}catch(InvalidDataException){return null;}
        }
        private async Task<Stream> AnimationResourceAsync(string address)
        {
            if(closing)return null;
            uint generation=animationPreviewGeneration;
            await animationResourceGate.WaitAsync();
            try{
                if(closing||generation!=animationPreviewGeneration)return null;
                return await Task.Run(delegate{return AnimationResource(address);});
            }finally{animationResourceGate.Release();}
        }
        private byte[] ReadAnimationTheme(int format,bool media=false,byte[] profiles=null)
        {
            byte[] data=ScreenAnimation.ForFormat(ScreenAnimation.ReadCurrent(),format,media);
            return profiles==null?data:ScreenAnimation.WithProfiles(data,profiles);
        }
    }
}

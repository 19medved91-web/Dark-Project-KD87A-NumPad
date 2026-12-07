using System;
using System.Collections.Generic;
using MedvedControl.EventProtocol;
namespace MedvedControl.EventProtocol
{
    internal sealed partial class EventController
    {
        private sealed partial class Link
        {
            internal int MasterBrightness=-1,MasterSpeed=-1;
            internal byte InfoMasterBrightness,InfoMasterSpeed,InfoMasterSchema;
            internal uint MasterRevision;
            internal Action<string,uint> RgbLevelsCompletion;
        }
        internal bool RgbLevelsSupported(string id)
        {Link l;return links.TryGetValue(id,out l)&&RgbSupported(id)&&(l.Capabilities.Features&0x8000u)!=0;}
        internal int? RgbMasterBrightness(string id)
        {Link l;return RgbLevelsSupported(id)&&links.TryGetValue(id,out l)&&(!HasProfiles(l)||l.Profiles!=null)&&l.MasterBrightness>=0&&l.MasterBrightness<=5?(int?)l.MasterBrightness:null;}
        internal int? RgbMasterSpeed(string id)
        {Link l;return RgbLevelsSupported(id)&&links.TryGetValue(id,out l)&&(!HasProfiles(l)||l.Profiles!=null)&&l.MasterSpeed>=1&&l.MasterSpeed<=6?(int?)l.MasterSpeed:null;}
        internal uint RgbMasterRevision(string id)
        {Link l;return RgbLevelsSupported(id)&&links.TryGetValue(id,out l)?l.MasterRevision:0;}
        internal string SetRgbLevels(string id,uint connection,byte[] body,Action<string,uint> complete,bool windowsPolicyActive=true,string expectedEpoch=null)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection)return "disconnected";
            if(!RgbLevelsSupported(id))return "unsupported";
            LightingStatus lighting=LightingActual(id);if(lighting==null)return "unavailable";
            if(lighting.WindowsEnabled&&windowsPolicyActive)return "windows_mode";
            if(body==null||complete==null)return "invalid_request";
            if(HasProfiles(l)){
                if(expectedEpoch!=ProfileEpoch(l))return "conflict";
                if(body.Length!=12||body[0]!=2||body[1]<1||body[1]>3||body[2]>2||body[5]!=0||body[6]!=0||body[7]!=0||Wire.U32(body,8)==0||
                    ((body[1]&1)!=0?body[3]>5:body[3]!=0)||((body[1]&2)!=0?body[4]<1||body[4]>6:body[4]!=0))return "invalid_request";
                if(l.Profiles==null||l.ProfileStreamError!=null)return "unavailable";
                if(body[2]!=l.Profiles.Selected||Wire.U32(body,8)!=l.Profiles.Revision)return "conflict";
            }else if(body.Length!=4||body[0]!=1)return "invalid_request";
            if(l.Waiting!=null||l.Blob!=null||l.Pending!=0||l.FnActive||l.MacroActive!=null||l.RgbLevelsCompletion!=null||l.ProfileControlsCompletion!=null||LightingPending(id))return "busy";
            l.RgbLevelsCompletion=complete;Send(id,l,36,0,body);return null;
        }
        private static void CompleteRgbLevels(Link l,string error,uint revision)
        {var complete=l.RgbLevelsCompletion;l.RgbLevelsCompletion=null;if(complete!=null)complete(error,revision);}
        private bool ReplyRgbLevels(string id,Link l,byte[] q,byte[] r)
        {
            if(q[5]!=36)return false;
            if(r[28]!=0){
                if(r[7]!=1){CommandFailed(id,l.Connection,Wire.U32(q,8),"Invalid direct RGB level error receipt");return true;}
                string error=r[28]==5?"busy":r[28]==4?"range":r[28]==7?"not_configured":r[28]==8?"conflict":"rejected";
                l.Waiting=null;CompleteRgbLevels(l,error,0);Next(id,l);return true;
            }
            if(HasProfiles(l)){
                RgbProfileState receipt;int p=q[30],fields=q[29];
                if(!RgbProfileState.TryRead(r,out receipt)||receipt.Selected!=p||
                    ((fields&1)!=0&&receipt.Brightness[p]!=q[31])||((fields&2)!=0&&receipt.Speed[p]!=q[32])||!AcceptProfileState(id,l,r)){
                    CommandFailed(id,l.Connection,Wire.U32(q,8),"Invalid profile RGB level receipt");return true;
                }
                l.Waiting=null;CompleteRgbLevels(l,null,receipt.Revision);Next(id,l);return true;
            }
            uint revision=Wire.U32(r,36);int legacyFields=q[29];
            bool valid=r[7]==13&&r[29]==1&&r[30]==0&&r[31]==legacyFields&&r[32]==0&&r[33]<=5&&r[34]>=1&&r[34]<=6&&
                ((legacyFields&1)==0||r[33]==q[30])&&((legacyFields&2)==0||r[34]==q[31])&&r[35]==1&&r[40]==0&&revision!=0&&revision>=l.MasterRevision;
            if(!valid){CommandFailed(id,l.Connection,Wire.U32(q,8),"Invalid direct RGB level receipt");return true;}
            l.MasterBrightness=r[33];l.MasterSpeed=r[34];l.MasterRevision=revision;l.Waiting=null;CompleteRgbLevels(l,null,revision);Next(id,l);return true;
        }
    }
}
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private static bool RgbLevelNumber(Dictionary<string,object> m,string name,long min,long max,out long value)
        {object item;value=0;if(!m.TryGetValue(name,out item)||!(item is int||item is long))return false;value=Convert.ToInt64(item);return value>=min&&value<=max;}
        private void RgbLevelsFromUi(Dictionary<string,object> message)
        {
            long requestId,connection,fields,brightness,speed,profile=0,expectedRevision=0;
            bool valid=RgbLevelNumber(message,"requestId",1,int.MaxValue,out requestId)&RgbLevelNumber(message,"connection",1,uint.MaxValue,out connection)&
                RgbLevelNumber(message,"fields",1,3,out fields)&RgbLevelNumber(message,"brightness",0,5,out brightness)&RgbLevelNumber(message,"speed",0,6,out speed);
            valid=valid&&((fields&1)!=0||brightness==0)&&((fields&2)!=0?speed>=1:speed==0);
            string path=null,profileEpoch=null;bool profiles=false;
            Action<string,uint> complete=delegate(string error,uint revision){
                int? masterBrightness=null,masterSpeed=null;
                if(path!=null&&serviceTransport!=null){
                    RgbProfileState state=serviceTransport.Controller.RgbProfiles(path);
                    if(profiles&&state!=null&&profile>=0&&profile<3){masterBrightness=state.Brightness[(int)profile];masterSpeed=state.Speed[(int)profile];}
                    else {masterBrightness=serviceTransport.Controller.RgbMasterBrightness(path);masterSpeed=serviceTransport.Controller.RgbMasterSpeed(path);}
                }
                PublishRgbLevelsResult((int)requestId,(uint)connection,(byte)fields,(byte)brightness,(byte)speed,profiles?(int?)profile:null,profileEpoch,masterBrightness,masterSpeed,error,revision);
            };
            if(!valid){complete("invalid_request",0);return;}
            if(Program.TestMode||closing||FirmwareBusy||serviceTransport==null||serviceDiscovery==null){complete("unavailable",0);return;}
            int devices=0;foreach(HidPresenceEntry entry in serviceDiscovery.Entries)if(entry.Target==1){path=entry.Path;devices++;}
            if(devices!=1){complete(devices>1?"ambiguous":"disconnected",0);return;}
            profiles=serviceTransport.Controller.RgbProfilesSupported(path);byte[] body;
            if(profiles){
                object epoch;profileEpoch=message.TryGetValue("profileEpoch",out epoch)?epoch as string:null;
                if(profileEpoch!=serviceTransport.Controller.RgbProfileEpoch(path)){complete("conflict",0);return;}
                if(!RgbLevelNumber(message,"profile",0,2,out profile)||!RgbLevelNumber(message,"revision",1,uint.MaxValue,out expectedRevision)){complete("invalid_request",0);return;}
                body=new byte[12];body[0]=2;body[1]=(byte)fields;body[2]=(byte)profile;body[3]=(byte)brightness;body[4]=(byte)speed;Wire.Put(body,8,(uint)expectedRevision);
            }else body=new byte[]{1,(byte)fields,(byte)brightness,(byte)speed};
            bool windowsPolicyActive=true;
            if(windowsLightingSettings!=null && !windowsLightingSettings.SupportsSystemLighting){
                var owner=serviceTransport.Controller.LightingActual(path);
                if(owner!=null && owner.Owner!=1){complete("windows_mode",0);return;}
            }
            if(windowsLightingSettings!=null){if(windowsLightingSettings.GlobalEnabled==false)windowsPolicyActive=false;foreach(WindowsLightingDeviceState state in windowsLightingSettings.States)if(state.target=="KD"&&state.known&&!state.enabled)windowsPolicyActive=false;}
            string rejected=serviceTransport.Controller.SetRgbLevels(path,(uint)connection,body,complete,windowsPolicyActive,profileEpoch);if(rejected!=null)complete(rejected,0);PublishService();
        }
        private async void PublishRgbLevelsResult(int requestId,uint connection,byte fields,byte brightness,byte speed,int? profile,string profileEpoch,int? masterBrightness,int? masterSpeed,string error,uint masterRevision)
        {
            if(closing||IsDisposed||web.CoreWebView2==null)return;
            var result=new{requestId,connection,fields,brightness,speed,profile,profileEpoch,masterBrightness,masterSpeed,status=error==null?"applied":"error",revision=masterRevision,masterRevision,error};
            try{await web.ExecuteScriptAsync("window.__nativeRgbLevelsResult&&window.__nativeRgbLevelsResult("+Program.Json.Serialize(result)+")");}catch(Exception){}
        }
    }
}

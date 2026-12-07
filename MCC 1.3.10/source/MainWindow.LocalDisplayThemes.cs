#if LOCAL_DISPLAY_THEMES
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private readonly DisplayThemeLibrary folderThemeLibrary=new DisplayThemeLibrary(Program.DataRoot,"LocalDisplayThemes");
        private volatile Dictionary<string,string> folderThemeRevisions=new Dictionary<string,string>(StringComparer.Ordinal);

        private async Task<DisplayThemeDescriptor[]> LoadLocalDisplayThemes()
        {
            var token=softwareUpdateCancellation.Token;
            string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Themes");
            try{
                await displayThemeCommands.WaitAsync(token);
                try{
                    var themes=await Task.Run(()=>ScanLocalDisplayThemes(folder,folderThemeLibrary,Program.DataRoot,token),token);
                    folderThemeRevisions=themes.ToDictionary(theme=>theme.id,theme=>theme.revision,StringComparer.Ordinal);
                    return themes;
                }finally{displayThemeCommands.Release();}
            }catch(OperationCanceledException){return new DisplayThemeDescriptor[0];}
            catch(Exception error){
                if(!IsLocalDisplayThemeInputError(error))throw;
                LogWindowError("Папка локальных тем",error);
                folderThemeRevisions=new Dictionary<string,string>(StringComparer.Ordinal);
                return new DisplayThemeDescriptor[0];
            }
        }

        private static DisplayThemeDescriptor[] ScanLocalDisplayThemes(string folder,DisplayThemeLibrary library,
            string dataRoot,CancellationToken token)
        {
            if(!Directory.Exists(folder)||(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)
                return new DisplayThemeDescriptor[0];
            var json=new JavaScriptSerializer{MaxJsonLength=128*1024};
            var recognized=new List<KeyValuePair<string,string>>();
            foreach(var path in Directory.EnumerateFiles(folder,"*.html",SearchOption.TopDirectoryOnly)){
                token.ThrowIfCancellationRequested();
                if(!String.Equals(Path.GetExtension(path),".html",StringComparison.OrdinalIgnoreCase))continue;
                try{
                    byte[] data=ReadLocalDisplayHtml(path);
                    if(data==null)continue;
                    byte[] descriptor=DisplayHtmlDescriptor(data);
                    if(descriptor==null)continue;
                    var theme=json.Deserialize<DisplayThemeDescriptor>(Encoding.UTF8.GetString(descriptor));
                    if(theme==null||!IsDisplayThemeId(theme.id))throw new InvalidDataException("Недопустимый ID темы.");
                    recognized.Add(new KeyValuePair<string,string>(theme.id,path));
                }catch(Exception error){
                    if(!IsLocalDisplayThemeInputError(error))throw;
                    LogWindowError("Локальная тема «"+Path.GetFileName(path)+"»",error);
                }
            }

            var cards=new List<DisplayThemeDescriptor>();
            foreach(var group in recognized.GroupBy(item=>item.Key,StringComparer.Ordinal)){
                token.ThrowIfCancellationRequested();
                var matching=group.Take(2).ToArray();
                if(matching.Length!=1){
                    LogWindowError("Локальные темы",new InvalidDataException("В папке Themes несколько HTML-тем с ID «"+group.Key+"»."));
                    continue;
                }
                string path=matching[0].Value;
                try{
                    byte[] data=ReadLocalDisplayHtml(path);
                    if(data==null)continue;
                    byte[] descriptor=DisplayHtmlDescriptor(data);
                    if(descriptor==null)continue;
                    cards.Add(ImportDisplayArchive(library,dataRoot,group.Key,PackDisplayHtml(data,descriptor,true),token,LocalDisplayThemeSource));
                }catch(Exception error){
                    if(!IsLocalDisplayThemeInputError(error))throw;
                    LogWindowError("Локальная тема «"+Path.GetFileName(path)+"»",error);
                }
            }
            return cards.OrderBy(theme=>theme.name,StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(theme=>theme.id,StringComparer.Ordinal).ToArray();
        }

        private static byte[] ReadLocalDisplayHtml(string path)
        {
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return null;
            using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(input.Length==0||input.Length>MaximumDisplayHtmlBytes)
                    throw new InvalidDataException("HTML-тема пуста или превышает 4 МБ.");
                var data=new byte[(int)input.Length];
                for(int at=0;at<data.Length;){
                    int count=input.Read(data,at,data.Length-at);
                    if(count==0)throw new EndOfStreamException("Не удалось прочитать файл локальной темы.");
                    at+=count;
                }
                return data;
            }
        }

        private static bool IsLocalDisplayThemeInputError(Exception error)
        {
            return error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||
                error is ArgumentException||error is InvalidOperationException||error is OverflowException;
        }
    }
}
#endif

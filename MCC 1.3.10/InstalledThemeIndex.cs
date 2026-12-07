using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace MedvedControl
{
    internal sealed class InstalledThemeName
    {
        public InstalledThemeName(){}
        public string Id {get;set;}
        public string Name {get;set;}
        public string FolderRevision {get;set;}
    }

    internal static class InstalledThemeIndex
    {
        private static string Receipt(string root,uint crc,uint bytes)
        {
            return SoftwareUpdates.FilePath(root,"InstalledThemes/"+crc.ToString("X8")+"-"+bytes.ToString(CultureInfo.InvariantCulture)+".json");
        }
        private static bool Valid(string value,int maximum)
        { return !String.IsNullOrWhiteSpace(value)&&value.Length<=maximum&&Array.TrueForAll(value.ToCharArray(),c=>!Char.IsControl(c)); }
        private static bool ValidFolderRevision(string value)
        { return value!=null&&value.Length==64&&Array.TrueForAll(value.ToCharArray(),c=>c>='0'&&c<='9'||c>='a'&&c<='f'); }
        private static InstalledThemeName Read(string path)
        {
            return new JavaScriptSerializer().Deserialize<InstalledThemeName>(LocalStorage.ReadSettingsText(path,4096));
        }
        internal static InstalledThemeName Find(string root,uint crc,uint bytes)
        {
            string builtin=KnownStoreThemes.Find(bytes,crc);
            if(builtin!=null)return new InstalledThemeName{Id=builtin};
            try{
                string path=Receipt(root,crc,bytes);
                if(File.Exists(path)){
                    var item=Read(path);
                    if(item!=null&&Valid(item.Id,220)&&Valid(item.Name,220))return item;
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidDataException){}
            catch(ArgumentException){}catch(InvalidOperationException){}
            return null;
        }
        internal static void Record(string root,uint crc,uint bytes,Dictionary<string,object> message)
        {
            object id,name;
            if(!message.TryGetValue("catalogId",out id)||!message.TryGetValue("catalogName",out name)||
                !Valid(id as string,220)||!Valid(name as string,220))return;
            try{
                string path=Receipt(root,crc,bytes);
                object revision;
                string folderRevision=message.TryGetValue("folderRevision",out revision)?revision as string:null;
                var item=new InstalledThemeName{Id=(string)id,Name=(string)name,
                    FolderRevision=ValidFolderRevision(folderRevision)?folderRevision:null};
                if(File.Exists(path)){
                    var previous=Read(path);
                    if(previous==null||previous.Id!=item.Id)item=new InstalledThemeName();
                    else if(previous.Name==item.Name&&previous.FolderRevision==item.FolderRevision)return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{
                    File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(item),new UTF8Encoding(false));
                    if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
                }finally{if(File.Exists(tmp))File.Delete(tmp);}
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidDataException){}
            catch(ArgumentException){}catch(InvalidOperationException){}
        }
    }
}

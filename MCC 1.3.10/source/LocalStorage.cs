using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MedvedControl
{
    // All MEDVED-controlled files live beside the executable. No external fallback.
    internal static class LocalStorage
    {
        internal static string WebViewLoaderPath(string root)
        { return Path.Combine(root,"runtime","1.0.4258.31-x64","WebView2Loader.dll"); }
        internal static bool SamePath(string first,string second)
        {return String.Equals(Path.GetFullPath(first).TrimEnd('\\'),Path.GetFullPath(second).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);}
        private static void CheckDirectory(string path)
        {
            if((Directory.Exists(path)||File.Exists(path))&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Перенаправление папки данных не допускается: "+path);
        }
        private static void CreateLocalDirectory(string path)
        {CheckDirectory(path);Directory.CreateDirectory(path);CheckDirectory(path);}
        // Settings I/O runs on a worker. Brief sharing conflicts must not select an older backup.
        internal static void WithSettingsRetry(Action operation)
        {
            for(int attempt=0;;attempt++){
                try{operation();return;}
                catch(IOException error){
                    int code=error.HResult&0xffff;
                    if((code!=32&&code!=33)||attempt>=5)throw;
                    System.Threading.Thread.Sleep(50<<attempt);
                }
            }
        }
        internal static void WriteSettingsText(string path,string json,bool keepExistingBackup)
        {
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllText(temp,json,new UTF8Encoding(false));
                WithSettingsRetry(delegate{
                    if(File.Exists(path))File.Replace(temp,path,keepExistingBackup?null:path+".bak");
                    else File.Move(temp,path);
                });
            }finally{
                try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        internal static string ReadSettingsText(string path,int maxCharacters)
        {
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            {
                // Check the same open file before allocating space for the decoded text.
                if(stream.Length>4L*maxCharacters+4)throw new InvalidDataException("Файл настроек слишком большой.");
                using(var reader=new StreamReader(stream,true)){
                    string text=reader.ReadToEnd();
                    if(text.Length>maxCharacters)throw new InvalidDataException("Файл настроек слишком большой.");
                    return text;
                }
            }
        }
        internal static string Initialize(string appDirectory,string testName)
        {
            string root=Path.Combine(Path.GetFullPath(appDirectory),"Data");
            try
            {
                CreateLocalDirectory(root);
                if(testName!=null)
                {
                    if(testName!=Path.GetFileName(testName)||String.IsNullOrEmpty(testName))throw new IOException("Invalid local test folder");
                    root=Path.Combine(root,"Tests");CreateLocalDirectory(root);
                    root=Path.Combine(root,testName);CreateLocalDirectory(root);
                }
                string probe=Path.Combine(root,".write-check-"+Guid.NewGuid().ToString("N"));
                using(var stream=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None))stream.WriteByte(1);
                File.Delete(probe);
                CreateLocalDirectory(Path.Combine(root,"Temp"));
                CheckDirectory(Path.Combine(root,"browser"));CheckDirectory(Path.Combine(root,"runtime"));CheckDirectory(Path.Combine(root,"driver-setup"));
                // Process-only variables also keep inherited component temporary files local.
                Environment.SetEnvironmentVariable("TEMP",Path.Combine(root,"Temp"),EnvironmentVariableTarget.Process);
                Environment.SetEnvironmentVariable("TMP",Path.Combine(root,"Temp"),EnvironmentVariableTarget.Process);
                Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER",Path.Combine(root,"browser"),EnvironmentVariableTarget.Process);
                return root;
            }
            catch(Exception ex){throw new IOException("Нужна запись в папку Data рядом с EXE. Другие папки для данных не используются. "+ex.Message,ex);}
        }
        internal static object Describe(string root)
        {return new{root,applicationDirectory=AppDomain.CurrentDomain.BaseDirectory,settings=Path.Combine(root,"settings.json"),window=Path.Combine(root,"window.json"),browser=Path.Combine(root,"browser"),runtime=Path.Combine(root,"runtime"),temporary=Path.Combine(root,"Temp"),externalFallback=false};}
        internal static object Check(string root,string browserFolder)
        {
            string appRoot=Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\')+"\\";
            string localRoot=Path.Combine(appRoot,"Data");
            var checks=new Dictionary<string,bool>();
            checks["data_folder_beside_exe"]=Path.GetFullPath(root).StartsWith(localRoot+"\\",StringComparison.OrdinalIgnoreCase)||SamePath(root,localRoot);
            checks["actual_browser_folder_local"]=SamePath(browserFolder,Path.Combine(root,"browser"));
            checks["temporary_folder_local"]=SamePath(Path.GetTempPath(),Path.Combine(root,"Temp"));
            checks["tmp_variable_local"]=SamePath(Environment.GetEnvironmentVariable("TMP"),Path.Combine(root,"Temp"));
            checks["browser_override_local"]=SamePath(Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER"),Path.Combine(root,"browser"));
            checks["native_loader_local"]=File.Exists(WebViewLoaderPath(root));
            bool passed=true;foreach(bool value in checks.Values)passed &= value;
            return new{passed,checks,paths=Describe(root)};
        }
    }
}

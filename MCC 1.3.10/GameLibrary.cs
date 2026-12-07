using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal static class GameLibrary
    {
        private const string Feed="https://disk.yandex.ru/d/ptWjmhb1e26fqQ";
        private const string GithubFolder="releases/Games";
        private static string ProgramDirectory
        {get{return Path.GetDirectoryName(typeof(GameLibrary).Assembly.Location);}}
        internal static string DirectoryPath
        {get{return SoftwareUpdates.FilePath(ProgramDirectory,"GAMES");}}

        internal sealed class Entry
        {
            internal string Name;
            internal UpdateRemoteFile Remote;
            internal GithubReleaseCatalog Github;
            internal bool Saved;
        }

        internal sealed class Catalog
        {
            internal readonly List<Entry> Entries=new List<Entry>();
            internal bool Online;
        }

        internal static Catalog Read(CancellationToken token)
        {
            string directory=DirectoryPath;
            var catalog=new Catalog();
            var names=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
            if(Directory.Exists(directory))
                foreach(string file in Directory.EnumerateFiles(directory,"*.gmd")){
                    string name=Path.GetFileName(file);
                    if(!IsGameName(name)||(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)continue;
                    names[name]=new Entry{Name=name,Saved=true};
                }
            try{
                var github=GithubReleaseCatalog.Open(token);
                catalog.Online=AddRemoteGames(names,github.List(GithubFolder),github,token);
            }catch(IOException){token.ThrowIfCancellationRequested();}
            catch(InvalidDataException){token.ThrowIfCancellationRequested();}
            if(!catalog.Online){
                try{
                    AddRemoteGames(names,YandexUpdates.List(Feed,token),null,token);
                    catalog.Online=true;
                }catch(IOException){token.ThrowIfCancellationRequested();}
                catch(InvalidDataException){token.ThrowIfCancellationRequested();}
            }
            catalog.Entries.AddRange(names.Values);
            catalog.Entries.Sort((left,right)=>StringComparer.CurrentCultureIgnoreCase.Compare(left.Name,right.Name));
            return catalog;
        }

        private static bool AddRemoteGames(Dictionary<string,Entry> names,IEnumerable<UpdateRemoteFile> files,
            GithubReleaseCatalog github,CancellationToken token)
        {
            bool found=false;
            foreach(UpdateRemoteFile file in files){
                token.ThrowIfCancellationRequested();
                if(file.IsDirectory||!IsGameName(file.Name)||file.Bytes<=GameUploadProtocol.HeaderBytes||
                    file.Bytes>GameUploadProtocol.MaximumBytes||github==null&&!IsHash(file.Hash))continue;
                Entry existing;
                names.TryGetValue(file.Name,out existing);
                names[file.Name]=new Entry{Name=existing==null?file.Name:existing.Name,
                    Remote=file,Github=github,Saved=existing!=null&&existing.Saved};
                found=true;
            }
            return found;
        }

        private static bool IsGameName(string name)
        {
            if(String.IsNullOrEmpty(name)||!name.EndsWith(".gmd",StringComparison.OrdinalIgnoreCase)||
                name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return false;
            try{SoftwareUpdates.FilePath(ProgramDirectory,"GAMES/"+name);return true;}
            catch(InvalidDataException){return false;}
            catch(IOException){return false;}
            catch(ArgumentException){return false;}
        }

        private static bool IsHash(string hash)
        {
            if(hash==null||hash.Length!=64)return false;
            foreach(char c in hash)if(!Uri.IsHexDigit(c))return false;
            return true;
        }

        internal static string SavedPath(string name)
        {
            if(!IsGameName(name))throw new InvalidDataException("Неверное имя файла игры.");
            return SoftwareUpdates.FilePath(DirectoryPath,name);
        }

        internal static string Download(Entry entry,CancellationToken token)
        {
            UpdateRemoteFile remote=entry.Remote;
            return Save(entry.Name,delegate(string temp){
                if(entry.Github!=null){
                    entry.Github.DownloadFile(GithubFolder+remote.Path,temp,remote.Bytes,token);
                    return;
                }
                string path=remote.IsSharedFileRoot?null:remote.Path;
                YandexUpdates.DownloadFile(Feed,path,temp,remote.Bytes,token);
                if(new FileInfo(temp).Length!=remote.Bytes||
                    !String.Equals(SoftwareUpdates.HashFile(temp),remote.Hash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Контрольная сумма игры не совпала. Повторите загрузку.");
            },token);
        }

        internal static string Import(string source,CancellationToken token)
        {
            string name=Path.GetFileName(source),destination=SavedPath(name);
            if(String.Equals(Path.GetFullPath(source),destination,StringComparison.OrdinalIgnoreCase)){
                GameUploadProtocol.ReadPackage(destination);
                return destination;
            }
            return Save(name,delegate(string temp){
                using(var input=File.OpenRead(source)){
                    if(input.Length>GameUploadProtocol.MaximumBytes)
                        throw new InvalidDataException("Недопустимый размер игрового файла.");
                    using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        input.CopyTo(output);
                }
            },token);
        }

        private static string Save(string name,Action<string> write,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string directory=SoftwareUpdateInstaller.EnsureGameDirectory();
            string destination=SavedPath(name);
            string temporary=SoftwareUpdates.FilePath(directory,".game-"+Guid.NewGuid().ToString("N")+".tmp");
            try{
                write(temporary);
                GameUploadProtocol.ReadPackage(temporary);
                token.ThrowIfCancellationRequested();
                if(File.Exists(destination))File.Replace(temporary,destination,null,true);
                else File.Move(temporary,destination);
                return destination;
            }finally{
                try{if(File.Exists(temporary))File.Delete(temporary);}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
            }
        }
    }
}

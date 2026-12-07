using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.Firmware;

namespace MedvedControl
{
    internal sealed class FirmwareUpdateOffer
    {
        public string Target {get;private set;}
        public string CatalogTarget {get;private set;}
        public string Version {get;private set;}
        public string FileName {get;private set;}
        public string Url {get;private set;}
        internal string Description {get;set;}
        internal bool NotesUnavailable {get;set;}
        internal readonly string ResourcePath;
        internal string Hash {get;private set;}
        internal readonly GithubReleaseCatalog Github;
        internal readonly long Bytes;
        internal readonly FirmwareUpdateVersions.VersionKey Key;

        internal FirmwareUpdateOffer(string catalogTarget,string version,UpdateRemoteFile file,string url,FirmwareUpdateVersions.VersionKey key,GithubReleaseCatalog github=null)
        {
            CatalogTarget=catalogTarget;Target=FirmwareUpdateVersions.IsKdTarget(catalogTarget)?"kd":"num";
            Version=version;FileName=file.Name;Url=url;Key=key;
            ResourcePath=file.IsSharedFileRoot?null:file.Path;
            Bytes=file.Bytes;Github=github;
            SetHash(file.Hash);
        }

        internal void SetHash(string hash)
        {Hash=hash;Description=FirmwareUpdateVersions.Description(hash);}
    }

    // The coordinator retains this immutable metadata snapshot. Re-evaluation
    // when an actual device label changes performs no network or device work.
    internal sealed class FirmwareUpdateCatalog
    {
        private readonly Dictionary<string,FirmwareUpdateOffer[]> offers;
        private readonly Dictionary<string,string> errors;

        internal FirmwareUpdateCatalog(Dictionary<string,FirmwareUpdateOffer[]> offers,Dictionary<string,string> errors)
        {
            this.offers=new Dictionary<string,FirmwareUpdateOffer[]>(offers,StringComparer.Ordinal);
            this.errors=new Dictionary<string,string>(errors,StringComparer.Ordinal);
        }

        internal string Error(string catalogTarget)
        {string error;return catalogTarget!=null&&errors.TryGetValue(catalogTarget,out error)?error:null;}

        internal FirmwareUpdateCatalog RetainUnavailable(FirmwareUpdateCatalog previous)
        {
            if(previous==null)return this;
            var retained=new Dictionary<string,FirmwareUpdateOffer[]>(offers,StringComparer.Ordinal);
            foreach(var item in errors){
                FirmwareUpdateOffer[] prior;
                if(item.Value!=null&&previous.offers.TryGetValue(item.Key,out prior))retained[item.Key]=prior;
            }
            return new FirmwareUpdateCatalog(retained,errors);
        }

        internal FirmwareUpdateOffer Newer(string catalogTarget,string actualInstalledLabel)
        {
            FirmwareUpdateOffer[] candidates;
            if(catalogTarget==null||!offers.TryGetValue(catalogTarget,out candidates)||candidates==null)return null;
            FirmwareUpdateVersions.VersionKey installed;string ignored;
            if(!FirmwareUpdateVersions.TryCatalogLabel(catalogTarget,actualInstalledLabel,out installed,out ignored))return null;
            foreach(var offer in candidates)
                if(offer.CatalogTarget==catalogTarget && offer.Key.Stable==installed.Stable && offer.Key.CompareTo(installed)>0)return offer;
            return null;
        }
    }

    internal static class FirmwareUpdateVersions
    {
        internal const string KdGamUrl="https://disk.yandex.ru/d/HYqiIot58VzyiA";
        internal const string KdGmsUrl="https://disk.yandex.ru/d/7clkbTMevc9-Nw";
        private const string KdGamStable13Sha256="ce026372430ddeef3e6db90862d97532c0bf73e8caa6dce3d703fe0cdc51a83f";
        private const string KdGamStable13PreviousSha256="62598aa817716e740f6ad7b39c578a32925a6a700545b27ab622b4d9c3f0c911";
        private const string KdGamStable14Sha256="49fd0646b4b18bf53cbaa8af2a97b0974654a1ce05d501d3ae9870bdef7ae519";
        private const string KdGamStable15Sha256="5cbcfda6b4dbb78e059984ae83899af298c431c74e85e9c6af539104d1be9d27";
        private const string NumGamStable14Sha256="636fd198fc3a0925ce28f00cf85babf17b5e9895238807e5b5cf97c984100bea";
        private const string KdGmsStable13Sha256="f27aeb2c2f2aae609ce40cb0b6e417b5f4818339bd64f9b3e4721f216f9464f3";
        private const string KdGmsStable14Sha256="d84ce29d930bd3433ceeccedf20b0c48c6331fab6232c42b1b0067154e35e28f";
        private const string KdGmsStable15Sha256="7037db1b17d469e0500b025a7047233f423ddf629e94e0503ca9ae3789883ae4";
        private const string NumGmsStable14Sha256="f7935f50b0a17ca32f98e31d15501fb2f4558636d681e39960e8edf7556c8b9a";
        private const string KdGmsStable13PreviousSha256="9557c02fae70d328f308ae651daff0f6a6338c49107d0bdbfeb1277d7b36f89b";
        private const string KdGamStable13Description="Обновлены отрисовка игровых кадров и восстановление темы после выхода из игры. Добавлено отдельное USB-имя KD87A GAM.";
        private const string KdGmsStable13Description="Игровой движок GAM адаптирован для KD87A GMS с памятью PUYA. После выхода из игры тема восстанавливается целыми строками.";
        private const string GamStable14Description="Исправлены эффекты «Интерактивный», «Крест» и «Капля». Импульсы от быстрых нажатий затухают независимо, даже когда волны пересекаются.";
        private const string KdStable15Description="Добавлены Fn-команды «Предыдущий трек», «Следующий трек» и «Стоп». Включённая подсветка продолжает работать при перезагрузке ПК, пока USB подаёт питание.";
        internal const string GamUrl="https://disk.yandex.ru/d/8oZ0KKDDWC84tA";
        internal const string GmsUrl="https://disk.yandex.ru/d/atTbGWU9FCxgCg";
        private const RegexOptions PatternOptions=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        private static readonly Regex KdStable=new Regex(@"^(?:(?:KD87A|KD)[ _-]+)?stable[ _-]*([0-9]+)\.([0-9]+)(?:\.([0-9]+))?$",PatternOptions);
        private static readonly Regex NumStable=new Regex(@"^(?:(?:NumPad|NUM|GAM|num_kd)[ _·-]+)?stable[ _-]*([0-9]+)\.([0-9]+)(?:\.([0-9]+))?$",PatternOptions);
        private static readonly Regex GmsStable=new Regex(@"^(?:GMS[ _-]+)?stable[ _-]*([0-9]+)\.([0-9]+)(?:\.([0-9]+))?$",PatternOptions);
        private static readonly Regex KdBeta=new Regex(@"^(?:(?:KD87A|KD)[ _-]+)?beta[ _-]*([0-9]+)\.([0-9]+)\.([0-9]+)$",PatternOptions);
        // Older GAM NumPads report beta 1.4.x as just the three numeric components.
        private static readonly Regex NumBeta=new Regex(@"^(?:GAM[ _·-]+)?(?:(?:num[ _-]+kd[ _-]+)?beta[ _-]*|(?=1\.4\.))([0-9]+)\.([0-9]+)\.([0-9]+)$",PatternOptions);
        private static readonly Regex GmsBeta=new Regex(@"^(?:GMS[ _-]+)?beta[ _-]*([0-9]+)\.([0-9]+)\.([0-9]+)$",PatternOptions);
        private static readonly Regex DownloadHash=new Regex(@"\A[0-9a-fA-F]{64}\z",RegexOptions.CultureInvariant);
        private static readonly Regex KdModelPrefix=new Regex(@"^(?:(?:KD87A|KD)[ _-]+)?(GAM|GMS)[ _-]+(.+)$",PatternOptions);
        private static readonly Regex CleanupName=new Regex(@"(?:^|[ _-])(?:clean|cleanup)(?:[ _-]|$)",PatternOptions);
        // Exact released bytes, never inferred from a beta number or the old
        // shared DP-KD-87A-000101-GMS descriptor. stable1.2 is the production
        // ancestor recorded by GAM126/127/128; GAM127's report explicitly
        // records the inherited GMS descriptor on that GAM branch.
        private static readonly Dictionary<string,string> KdModels=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
            {KdGamStable13Sha256,"GAM"},
            {KdGamStable13PreviousSha256,"GAM"},
            {KdGamStable14Sha256,"GAM"},
            {KdGamStable15Sha256,"GAM"},
            {KdGmsStable13Sha256,"GMS"},
            {KdGmsStable14Sha256,"GMS"},
            {KdGmsStable15Sha256,"GMS"},
            {KdGmsStable13PreviousSha256,"GMS"},
            {"16759b8e7de0800330b7c98df0265713d344db65418fc4dc94c46b347352b924","GAM"},
            {"184167b6ec8528e67ddbced381149693700514dcd2b0ef6001e7d4604efbb41e","GAM"},
            {"47ecdb52a1cdeb571d661a3f91b99cd5670f1a4a0eac21d10ad58753fdd9fc59","GAM"},
            {"01345d5b32218ba14a44bbedf6f671133c58aaea3d8cd973139f3e6c4884428d","GAM"},
            {"e07de4104c579b7b4a5caed337ef83a294523323886a16af1f3f73037611b2a0","GAM"},
            {"2be4bb48e160b6e832bc142b99969f2d1ecdb7f67dff4dcfde9c4775c6566abb","GAM"},
            {"4d1d6fd770ca8fae6a354bfc2d96e7f33d9d1782c5dec1af54a442072d0b405e","GMS"},
            {"579816a72263ac04328f927ef5c373d5ee4aecb0e0b7c22b9fbe45a5ff351fe7","GMS"}
        };
        private static readonly Dictionary<string,string> ReleaseNotes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
            {KdGamStable13Sha256,KdGamStable13Description},
            {KdGamStable13PreviousSha256,KdGamStable13Description},
            {KdGamStable14Sha256,GamStable14Description},
            {KdGamStable15Sha256,KdStable15Description},
            {NumGamStable14Sha256,GamStable14Description},
            {KdGmsStable13Sha256,KdGmsStable13Description},
            {KdGmsStable14Sha256,"Исправлены эффекты «Интерактивный», «Крест» и «Капля». Импульсы от быстрых нажатий затухают независимо, в том числе при пересечении волн."},
            {KdGmsStable15Sha256,KdStable15Description+" После отключения питания восстанавливается сохранённый профиль. При включённой подсветке дисплей остаётся активным в режиме приостановки USB."},
            {NumGmsStable14Sha256,"Исправлены эффекты «Интерактивный», «Крест» и «Капля» на NumPad GMS. Повторные нажатия и пересекающиеся волны сохраняют своё время затухания."},
            {KdGmsStable13PreviousSha256,KdGmsStable13Description},
            {"18308ff88bd6d9b4a93c73bf363f4b06eba98c3b67ea19de6ee2dde5dfaabd56","Восстановлен штатный вход в BOOT. Добавлена поддержка калькулятора"},
            {"16759b8e7de0800330b7c98df0265713d344db65418fc4dc94c46b347352b924","Первый стабильный выпуск"},
            {"80f17d40b4cab5eeb5a156c7e6df25bffaa1cc4850914509b70f3daf7cb10ba3","Первый стабильный выпуск"},
            {"184167b6ec8528e67ddbced381149693700514dcd2b0ef6001e7d4604efbb41e","Добавлена поддержка калькулятора"},
            {"a00d33d9fc8ac71eb509d7754b7b4ca5841b728427637f85e1ee0b2945ab2c11","Добавлена поддержка калькулятора"},
            {"22c3c009a31a21dcb6638fd536e7c097b75ca56eb64b41683c3b7aaf6623d4f7","Добавлена поддержка калькулятора"},
            {"47ecdb52a1cdeb571d661a3f91b99cd5670f1a4a0eac21d10ad58753fdd9fc59","Поддержка игр и обновление экрана блоками"}
        };

        internal static string Description(string sha256)
        {
            string text;
            return sha256!=null&&ReleaseNotes.TryGetValue(sha256,out text)?text:"";
        }

        internal static string KdPublishedVersion(KdFirmwareImage image)
        {
            // These two images keep their original numeric container and
            // USB revisions. Use the release label only for their exact images.
            if(image.Sha256==KdGamStable13PreviousSha256||image.Sha256==KdGmsStable13PreviousSha256)return "stable 1.3";
            return image.Version;
        }

        internal sealed class VersionKey : IComparable<VersionKey>
        {
            internal readonly bool Stable;
            private readonly int major,minor,patch;
            internal VersionKey(bool stable,int major,int minor,int patch)
            {Stable=stable;this.major=major;this.minor=minor;this.patch=patch;}
            public int CompareTo(VersionKey other)
            {
                if(other==null)return 1;
                // In the full download list, group stable releases before betas.
                if(Stable!=other.Stable)return Stable?1:-1;
                int result=major.CompareTo(other.major);
                if(result==0)result=minor.CompareTo(other.minor);
                return result==0?patch.CompareTo(other.patch):result;
            }
        }

        private static bool ReadMatch(Match match,bool stable,out VersionKey key,out string label)
        {
            key=null;label=null;int major,minor,patch=0;
            if(!match.Success||!Int32.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out major)||
                !Int32.TryParse(match.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out minor)||
                match.Groups[3].Success&&!Int32.TryParse(match.Groups[3].Value,NumberStyles.None,CultureInfo.InvariantCulture,out patch))return false;
            key=new VersionKey(stable,major,minor,patch);
            label=(stable?"stable ":"beta ")+major.ToString(CultureInfo.InvariantCulture)+"."+minor.ToString(CultureInfo.InvariantCulture);
            if(!stable||match.Groups[3].Success)label+="."+patch.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        // This accepts a known installed label, never a selected image path.
        // Unknown/empty labels deliberately cannot produce an update badge.
        internal static bool TryLabel(string target,string text,out VersionKey key,out string label)
        {
            key=null;label=null;if(String.IsNullOrWhiteSpace(text))return false;
            text=text.Trim();bool kd=String.Equals(target,"kd",StringComparison.OrdinalIgnoreCase);
            if(!kd&&!String.Equals(target,"num",StringComparison.OrdinalIgnoreCase))return false;
            if(!kd&&text.IndexOf("GMS",StringComparison.OrdinalIgnoreCase)>=0)return false;
            if(ReadMatch((kd?KdStable:NumStable).Match(text),true,out key,out label))return true;
            if(!ReadMatch((kd?KdBeta:NumBeta).Match(text),false,out key,out label))return false;
            if(kd)label=label.Replace("beta ","beta_");
            return true;
        }

        internal static bool TryGmsLabel(string text,out VersionKey key,out string label)
        {
            if(!ReadMatch(GmsStable.Match(text??""),true,out key,out label)&&
                !ReadMatch(GmsBeta.Match(text??""),false,out key,out label))return false;
            label="GMS "+label;return true;
        }

        internal static bool IsKdTarget(string catalogTarget)
        {return catalogTarget=="kd-gam"||catalogTarget=="kd-gms";}

        internal static string KdModelForHash(string sha256)
        {string model;return sha256!=null&&KdModels.TryGetValue(sha256,out model)?model:"";}

        internal static bool TryCatalogLabel(string catalogTarget,string text,out VersionKey key,out string label)
        {
            key=null;label=null;
            if(IsKdTarget(catalogTarget)){
                if(String.IsNullOrWhiteSpace(text))return false;
                text=text.Trim();
                Match model=KdModelPrefix.Match(text);
                if(model.Success){
                    if(!String.Equals(model.Groups[1].Value,catalogTarget=="kd-gam"?"GAM":"GMS",StringComparison.OrdinalIgnoreCase))return false;
                    text=model.Groups[2].Value;
                }
                return TryLabel("kd",text,out key,out label);
            }
            if(catalogTarget=="gam")return TryLabel("num",text,out key,out label);
            if(catalogTarget=="gms")return TryGmsLabel(text,out key,out label);
            return false;
        }

        private static string SourceUrl(string catalogTarget)
        {
            switch(catalogTarget){
                case "kd-gam":return KdGamUrl;
                case "kd-gms":return KdGmsUrl;
                case "gam":return GamUrl;
                case "gms":return GmsUrl;
                default:return null;
            }
        }

        private static string GithubFolder(string target)
        {
            switch(target){
                case "kd-gam":return "releases/Kd87A/GAM";
                case "kd-gms":return "releases/Kd87A/GMS";
                case "gam":return "releases/NumPad/GAM";
                case "gms":return "releases/NumPad/GMS";
                default:throw new ArgumentException("Неизвестная модель устройства.");
            }
        }

        private static bool IsPublishedFile(string resourcePath,string name,bool kd)
        {
            // KD releases must be direct children of their model's share.
            // NumPad also supports a direct link to a single public file.
            return resourcePath==null?!kd:String.Equals(resourcePath,"/"+name,StringComparison.Ordinal);
        }

        private static bool KdPublicationMatches(string catalogTarget,string name,string hash)
        {
            if(CleanupName.IsMatch(name)||String.Equals(hash,KdFirmwarePlan.GamCleanupSha256,StringComparison.OrdinalIgnoreCase)||
                String.Equals(hash,KdFirmwarePlan.GmsCleanupSha256,StringComparison.OrdinalIgnoreCase))return false;
            string expected=catalogTarget=="kd-gam"?"GAM":"GMS";
            string known=KdModelForHash(hash);
            if(known.Length!=0&&known!=expected)return false;
            Match named=KdModelPrefix.Match(Path.GetFileNameWithoutExtension(name));
            return !named.Success||String.Equals(named.Groups[1].Value,expected,StringComparison.OrdinalIgnoreCase);
        }

        internal static List<FirmwareUpdateOffer> List(string catalogTarget,CancellationToken token)
        {return List(catalogTarget,OpenGithub(token),false,token);}

        private static GithubReleaseCatalog OpenGithub(CancellationToken token)
        {
            try{return GithubReleaseCatalog.Open(token);}
            catch(IOException){token.ThrowIfCancellationRequested();}
            catch(InvalidDataException){token.ThrowIfCancellationRequested();}
            return null;
        }

        private static List<FirmwareUpdateOffer> List(string catalogTarget,GithubReleaseCatalog github,bool latestOnly,CancellationToken token)
        {
            string url=SourceUrl(catalogTarget);
            if(url==null)throw new ArgumentException("Неизвестная модель устройства.");
            if(github!=null){
                string folder=GithubFolder(catalogTarget);
                try{
                    var primary=ReadCatalog(catalogTarget,github.List(folder),
                        note=>ReadGithubNote(github,folder,catalogTarget,note,token),latestOnly,token,github);
                    if(primary.Count!=0)return primary;
                }
                catch(IOException){token.ThrowIfCancellationRequested();}
                catch(InvalidDataException){token.ThrowIfCancellationRequested();}
            }
            return ReadCatalog(catalogTarget,YandexUpdates.List(url,token),
                note=>YandexUpdates.DownloadBytes(url,note.Path,(int)note.Bytes,token),latestOnly,token);
        }

        internal const int MaximumNoteBytes=64*1024;
        internal static List<FirmwareUpdateOffer> ReadCatalog(string catalogTarget,List<UpdateRemoteFile> files,
            Func<UpdateRemoteFile,byte[]> readNotes,bool latestOnly,CancellationToken token,GithubReleaseCatalog github=null)
        {
            token.ThrowIfCancellationRequested();
            string url=SourceUrl(catalogTarget);
            if(url==null)throw new ArgumentException("Неизвестная модель устройства.");
            var offers=new List<FirmwareUpdateOffer>();
            var notes=new Dictionary<string,UpdateRemoteFile>(StringComparer.OrdinalIgnoreCase);
            bool kd=IsKdTarget(catalogTarget);
            string extension=kd?".md":".nmd";
            int minimum=kd?KdFirmwareImage.HeaderBytes+KdFirmwareImage.CodeBytes:NumFirmwareImage.ImageBytes;
            int maximum=minimum+(kd?KdFirmwareImage.GraphicsBytes:0);
            foreach(var file in files){
                token.ThrowIfCancellationRequested();
                if(file==null||file.IsDirectory||String.IsNullOrWhiteSpace(file.Name)||
                    file.Name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
                    !IsPublishedFile(file.IsSharedFileRoot?null:file.Path??"",file.Name,kd))continue;
                if(!file.IsSharedFileRoot&&String.Equals(Path.GetExtension(file.Name),".txt",StringComparison.OrdinalIgnoreCase)){
                    // Ambiguous names differing only in case cannot identify a single description.
                    notes[file.Name]=notes.ContainsKey(file.Name)?null:file;
                    continue;
                }
                if(file.Bytes<minimum||file.Bytes>maximum||github==null&&!DownloadHash.IsMatch(file.Hash??""))continue;
                if(!String.Equals(Path.GetExtension(file.Name),extension,StringComparison.OrdinalIgnoreCase))continue;
                if(kd&&!KdPublicationMatches(catalogTarget,file.Name,file.Hash))continue;
                VersionKey key;string version;
                if(!TryCatalogLabel(catalogTarget,Path.GetFileNameWithoutExtension(file.Name),out key,out version))continue;
                offers.Add(new FirmwareUpdateOffer(catalogTarget,version,file,url,key,github));
            }
            offers.Sort((left,right)=>{
                int order=right.Key.CompareTo(left.Key);
                return order!=0?order:StringComparer.OrdinalIgnoreCase.Compare(left.FileName,right.FileName);
            });
            var accepted=new List<FirmwareUpdateOffer>();
            foreach(var offer in offers){
                token.ThrowIfCancellationRequested();
                if(latestOnly && accepted.Count!=0 && accepted[0].Key.Stable==offer.Key.Stable)continue;
                if(github!=null){
                    string hash=github.Sha256(GithubFolder(catalogTarget)+offer.ResourcePath,(int)offer.Bytes,token);
                    if(!DownloadHash.IsMatch(hash??"")||kd&&!KdPublicationMatches(catalogTarget,offer.FileName,hash))continue;
                    offer.SetHash(hash);
                }
                accepted.Add(offer);
                if(latestOnly && accepted.Count==2)break;
            }
            foreach(var offer in accepted){
                token.ThrowIfCancellationRequested();
                string stem=Path.GetFileNameWithoutExtension(offer.FileName);
                UpdateRemoteFile note;
                if(!notes.TryGetValue(stem+".txt",out note)&&!notes.TryGetValue("Описание "+stem+".txt",out note))continue;
                offer.NotesUnavailable=true;
                if(note==null||note.Bytes<=0||note.Bytes>MaximumNoteBytes||github==null&&!DownloadHash.IsMatch(note.Hash??""))continue;
                try{
                    byte[] bytes=readNotes(note);
                    if(bytes==null||bytes.LongLength!=note.Bytes||
                        github==null&&!String.Equals(SoftwareUpdates.HashBytes(bytes),note.Hash,StringComparison.OrdinalIgnoreCase))continue;
                    string text=new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
                    if(String.IsNullOrWhiteSpace(text)||text.IndexOf('\0')>=0)continue;
                    offer.Description=text;
                    offer.NotesUnavailable=false;
                }catch(IOException){token.ThrowIfCancellationRequested();}
                catch(InvalidDataException){token.ThrowIfCancellationRequested();}
                catch(DecoderFallbackException){}
            }
            token.ThrowIfCancellationRequested();
            return accepted;
        }

        private static void ValidateOfferSource(FirmwareUpdateOffer offer)
        {
            string url=offer==null?null:SourceUrl(offer.CatalogTarget);
            if(url==null||offer.Url!=url||
                String.IsNullOrWhiteSpace(offer.FileName)||offer.FileName.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
                !DownloadHash.IsMatch(offer.Hash??"")||offer.Bytes<=0||offer.Bytes>Int32.MaxValue)
                throw new InvalidDataException("Источник прошивки не соответствует выбранной модели.");
            bool kd=IsKdTarget(offer.CatalogTarget);
            int minimum=kd?KdFirmwareImage.HeaderBytes+KdFirmwareImage.CodeBytes:NumFirmwareImage.ImageBytes;
            int maximum=minimum+(kd?KdFirmwareImage.GraphicsBytes:0);
            if(offer.Bytes<minimum||offer.Bytes>maximum||
                !String.Equals(Path.GetExtension(offer.FileName),kd?".md":".nmd",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Формат прошивки не соответствует выбранному каталогу.");
            if(!IsPublishedFile(offer.ResourcePath,offer.FileName,kd)||
                kd&&!KdPublicationMatches(offer.CatalogTarget,offer.FileName,offer.Hash))
                throw new InvalidDataException("Файл находится вне каталога выбранной модели.");
            VersionKey key;string label;
            if(!TryCatalogLabel(offer.CatalogTarget,Path.GetFileNameWithoutExtension(offer.FileName),out key,out label))
                throw new InvalidDataException("Версия прошивки не соответствует выбранному каталогу.");
        }

        private static byte[] ReadGithubNote(GithubReleaseCatalog github,string folder,string target,UpdateRemoteFile note,CancellationToken token)
        {
            try{return github.DownloadBytes(folder+note.Path,(int)note.Bytes,token);}
            catch(IOException){token.ThrowIfCancellationRequested();}
            catch(InvalidDataException){token.ThrowIfCancellationRequested();}
            return ReadMirror(target,note.Name,note.Bytes,null,note.GitBlobSha,token);
        }

        private static byte[] ReadMirror(string target,string name,long size,string hash,string gitBlobSha,CancellationToken token)
        {
            if(hash==null&&gitBlobSha==null)throw new InvalidDataException("Нет контрольной суммы опубликованного файла.");
            string url=SourceUrl(target);
            foreach(var file in YandexUpdates.List(url,token)){
                token.ThrowIfCancellationRequested();
                if(file==null||file.IsDirectory||file.Bytes!=size||
                    !String.Equals(file.Name,name,StringComparison.OrdinalIgnoreCase)||
                    !DownloadHash.IsMatch(file.Hash??"")||
                    hash!=null&&!String.Equals(hash,file.Hash,StringComparison.OrdinalIgnoreCase))continue;
                string path=file.IsSharedFileRoot?null:file.Path;
                if(!IsPublishedFile(path,file.Name,IsKdTarget(target)))continue;
                byte[] bytes=YandexUpdates.DownloadBytes(url,path,(int)size,token);
                if(bytes.LongLength==size&&String.Equals(SoftwareUpdates.HashBytes(bytes),file.Hash,StringComparison.OrdinalIgnoreCase)&&
                    (gitBlobSha==null||GithubReleaseCatalog.MatchesBlob(bytes,gitBlobSha)))return bytes;
            }
            throw new InvalidDataException("В резервном каталоге нет проверенной копии файла "+name+".");
        }

        internal static byte[] Download(FirmwareUpdateOffer offer,CancellationToken token)
        {
            ValidateOfferSource(offer);
            byte[] bytes;
            if(offer.Github!=null){
                try{
                    bytes=offer.Github.DownloadBytes(GithubFolder(offer.CatalogTarget)+offer.ResourcePath,(int)offer.Bytes,token);
                    if(bytes.LongLength!=offer.Bytes||!String.Equals(SoftwareUpdates.HashBytes(bytes),offer.Hash,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Контрольная сумма скачанной прошивки не совпала.");
                    token.ThrowIfCancellationRequested();
                    return bytes;
                }
                catch(IOException){token.ThrowIfCancellationRequested();}
                catch(InvalidDataException){token.ThrowIfCancellationRequested();}
                return ReadMirror(offer.CatalogTarget,offer.FileName,offer.Bytes,offer.Hash,null,token);
            }
            bytes=YandexUpdates.DownloadBytes(offer.Url,offer.ResourcePath,(int)offer.Bytes,token);
            if(bytes.LongLength!=offer.Bytes||!String.Equals(SoftwareUpdates.HashBytes(bytes),offer.Hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Контрольная сумма скачанной прошивки не совпала.");
            token.ThrowIfCancellationRequested();
            return bytes;
        }

        private static FirmwareUpdateOffer[] Read(string target,GithubReleaseCatalog github,CancellationToken token,out string error)
        {
            error=null;
            try{
                return List(target,github,true,token).ToArray();
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex){token.ThrowIfCancellationRequested();error=ex.Message;return null;}
        }

        internal static Task<FirmwareUpdateCatalog> CheckAsync(CancellationToken token)
        {
            return Task.Run(delegate{
                token.ThrowIfCancellationRequested();
                var offers=new Dictionary<string,FirmwareUpdateOffer[]>(StringComparer.Ordinal);
                var errors=new Dictionary<string,string>(StringComparer.Ordinal);
                GithubReleaseCatalog github=OpenGithub(token);
                foreach(string target in new[]{"kd-gam","kd-gms","gam","gms"}){
                    string error;offers[target]=Read(target,github,token,out error);errors[target]=error;
                }
                return new FirmwareUpdateCatalog(offers,errors);
            },token);
        }
    }
}

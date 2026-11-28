using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MedvedControl.Firmware
{
    // Storage bytes are never reconstructed from a local preview or draft.
    // Keep the six original A/B copies and the two policy pages verbatim.
    internal sealed class NumPreservedRgb
    {
        internal const int ObjectStart=0xe000, ObjectBytes=3456, PolicyStart=0xff40, PolicyBytes=128;
        internal const int Bytes=ObjectBytes+PolicyBytes, MarkerAddress=0xee00;
        internal readonly byte[] Raw;
        internal readonly NumRgbState State;
        internal readonly NumInputState Input;
        internal readonly int PolicyVersion;

        internal static uint Crc(byte[] bytes,int offset,int count)
        {
            uint crc=0xffffffffu;
            for(int i=0;i<count;i++){
                crc^=bytes[offset+i];
                for(int bit=0;bit<8;bit++)crc=(crc>>1)^((0u-(crc&1u))&0xedb88320u);
            }
            return ~crc;
        }
        private static uint U32(byte[] bytes,int offset){return NumFirmwareImage.U32(bytes,offset);}
        private static bool Zero(byte[] bytes,int first,int end)
        {for(int i=first;i<end;i++)if(bytes[i]!=0)return false;return true;}
        internal static bool Equal(byte[] first,byte[] second)
        {
            if(first==null||second==null||first.Length!=second.Length)return false;
            for(int i=0;i<first.Length;i++)if(first[i]!=second[i])return false;
            return true;
        }
        internal static bool Blank(byte[] bytes,int offset,int count)
        {for(int i=0;i<count;i++)if(bytes[offset+i]!=0xff)return false;return true;}
        internal static void CheckMarker(byte[] bytes,int offset)
        {
            uint[] fields={0x4e554d31u,1u,0xe000u,0xed80u,0xff40u,0xffc0u,512u,576u,3u,4u,64u,0u};
            if(bytes==null||offset<0||bytes.Length-offset<64||Encoding.ASCII.GetString(bytes,offset,8)!="MNUMRGB4")
                throw new InvalidDataException("Образ NUM не содержит подтверждённую разметку RGB schema4.");
            uint layoutRevision=U32(bytes,offset+12),flags=U32(bytes,offset+52);
            if(!(layoutRevision==1u&&flags==0u||layoutRevision==2u&&flags==1u||layoutRevision==3u&&flags==3u))
                throw new InvalidDataException("Описание возможностей RGB выбранного NUM не поддерживается.");
            for(int i=0;i<fields.Length;i++)if(i!=1&&i!=11&&U32(bytes,offset+8+4*i)!=fields[i])
                throw new InvalidDataException("Разметка RGB выбранного образа NUM несовместима с сохранением настроек.");
            if(U32(bytes,offset+56)!=Crc(bytes,offset,56)||U32(bytes,offset+60)!=0x344b4f4du)
                throw new InvalidDataException("Повреждено описание разметки RGB образа NUM.");
        }
        private static bool Empty(byte[] bytes,int at,int count,byte erased){for(int i=0;i<count;i++)if(bytes[at+i]!=erased)return false;return true;}
        internal static void CheckTarget(byte[] image,byte erased=255)
        {
            CheckMarker(image,MarkerAddress);
            if(!Empty(image,ObjectStart,ObjectBytes,erased)||!Empty(image,PolicyStart,PolicyBytes,erased))
                throw new InvalidDataException("Образ NUM содержит заполненные страницы RGB. Для безопасного сохранения нужен исходный образ с пустыми страницами настроек.");
        }
        private static bool Levels(byte[] bytes,int b,int s,int e)
        {return bytes[b]<=5&&bytes[s]>=1&&bytes[s]<=6&&bytes[e]<=1;}
        private static bool ObjectValid(byte[] bytes,int offset)
        {
            if(bytes[offset]!=2||bytes[offset+1]!=21||bytes[offset+2]<1||bytes[offset+2]>6||bytes[offset+3]>5)return false;
            int overlay=-1;
            for(int i=0;i<21;i++){
                int k=offset+8+i*24;
                if(bytes[k]>=9||bytes[k+1]>5||bytes[k+2]<1||bytes[k+2]>6||bytes[k+3]>3||
                    bytes[k+4]>95||bytes[k+5]>5||!Zero(bytes,k+21,k+24)||
                    bytes[k]==2&&bytes[k+3]!=0&&bytes[k+3]!=2)return false;
                if((bytes[k+4]&9)==9){int mode=bytes[k+4]&96;if(overlay>=0&&overlay!=mode)return false;overlay=mode;}
            }
            return true;
        }
        private static bool HeaderValid(byte[] bytes,int h,int profile)
        {
            return U32(bytes,h)==0x344f524du&&bytes[h+4]==4&&bytes[h+5]==profile&&bytes[h+6]==0&&bytes[h+7]==2&&
                U32(bytes,h+8)!=0&&Levels(bytes,h+16,h+17,h+18)&&Zero(bytes,h+19,h+56)&&
                U32(bytes,h+56)==Crc(bytes,h,56)&&U32(bytes,h+60)==0x344b4f4du&&
                U32(bytes,h+12)==Crc(bytes,h+64,512)&&ObjectValid(bytes,h+64);
        }
        private static bool PolicyValid(byte[] bytes,int h)
        {
            int version=bytes[h+4];
            if(U32(bytes,h)!=0x3450524du||(version!=4&&version!=5&&version!=6)||bytes[h+5]!=64||bytes[h+6]!=0||bytes[h+7]!=0||
                U32(bytes,h+8)==0||bytes[h+33]>=3||
                U32(bytes,h+56)!=Crc(bytes,h,56)||U32(bytes,h+60)!=0x344b4f4du)return false;
            if(version<6){
                if(bytes[h+34]>(version==5?1:0)||!Zero(bytes,h+35,h+56))return false;
            }else{
                if(bytes[h+34]>3)return false;
                for(int i=0;i<21;i++)if(!NumInputState.ValidTarget(bytes[h+35+i]))return false;
            }
            for(int i=0;i<3;i++)if(!Levels(bytes,h+24+i,h+27+i,h+30+i))return false;
            return true;
        }
        private static int LatestPolicy(byte[] bytes)
        {
            int policy=-1;
            for(int slot=0;slot<2;slot++){
                int h=ObjectBytes+slot*64;
                if(PolicyValid(bytes,h)&&(policy<0||unchecked((int)(U32(bytes,h+8)-U32(bytes,policy+8)))>0))policy=h;
            }
            return policy;
        }
        internal static void CheckRestore(byte[] image,byte[] raw,byte erased=255)
        {
            CheckTarget(image,erased);
            if(raw==null||raw.Length!=Bytes)throw new InvalidDataException("Неполная память RGB NUM для сохранения.");
            int policy=LatestPolicy(raw);
            uint layout=U32(image,MarkerAddress+12);
            if(policy>=0&&(raw[policy+4]>=5&&layout<2u||raw[policy+4]>=6&&layout<3u))
                throw new InvalidDataException("Выбранная прошивка NUM не читает сохранённые настройки нового формата. Выберите совместимый образ либо сначала явно выполните полную очистку.");
        }
        internal static NumPreservedRgb FromImage(NumFirmwareImage image)
        {
            byte[] code=image.CopyBytes(),raw=new byte[Bytes];
            Buffer.BlockCopy(code,ObjectStart,raw,0,ObjectBytes);
            Buffer.BlockCopy(code,PolicyStart,raw,ObjectBytes,PolicyBytes);
            return new NumPreservedRgb(raw);
        }

        internal NumPreservedRgb(byte[] raw)
        {
            if(raw==null||raw.Length!=Bytes)throw new InvalidDataException("Неполный снимок RGB NUM.");
            Raw=(byte[])raw.Clone();
            State=new NumRgbState{Supported=true,Revisions=new uint[3],Crcs=new uint[3],Brightness=new byte[]{5,5,5},
                Speed=new byte[]{4,4,4},Enabled=new bool[3],Profiles=new byte[3][]};
            Input=new NumInputState{Supported=true,Map=NumInputState.DefaultMapBytes()};
            for(int p=0;p<3;p++)for(int bank=0;bank<2;bank++){
                int h=(p*2+bank)*576;
                if(!HeaderValid(Raw,h,p))continue;
                uint revision=U32(Raw,h+8);
                if((State.ValidMask&(1<<p))!=0&&unchecked((int)(revision-State.Revisions[p]))<=0)continue;
                State.ValidMask|=1<<p;State.Revisions[p]=revision;State.Crcs[p]=U32(Raw,h+12);
                State.Brightness[p]=Raw[h+16];State.Speed[p]=Raw[h+17];State.Enabled[p]=Raw[h+18]!=0;
                State.Profiles[p]=new byte[512];Buffer.BlockCopy(Raw,h+64,State.Profiles[p],0,512);
            }
            int policy=LatestPolicy(Raw);
            PolicyVersion=policy<0?0:Raw[policy+4];
            if(policy>=0){
                State.Selected=Raw[policy+33];
                State.WindowsPreferred=Raw[policy+4]>=5&&(Raw[policy+34]&1)!=0;
                if(PolicyVersion==6){
                    Input.InvertNumLock=(Raw[policy+34]&2)!=0;
                    var map=new byte[21];Buffer.BlockCopy(Raw,policy+35,map,0,21);Input.Map=map;
                }
                for(int p=0;p<3;p++)if((State.ValidMask&(1<<p))!=0&&U32(Raw,policy+12+p*4)==State.Revisions[p]){
                    State.Brightness[p]=Raw[policy+24+p];State.Speed[p]=Raw[policy+27+p];State.Enabled[p]=Raw[policy+30+p]!=0;
                }
            }
            if((State.ValidMask&(1<<State.Selected))==0)
                for(int p=0;p<3;p++)if((State.ValidMask&(1<<p))!=0){State.Selected=p;break;}
        }
        internal void Match(NumRgbState actual)
        {
            if(actual.Busy||actual.ObjectJob||actual.Error!=0||State.ValidMask!=actual.ValidMask||State.Selected!=actual.Selected||
                State.WindowsPreferred!=actual.WindowsPreferred)
                throw new InvalidDataException("Сохранённое состояние RGB NUM не совпало с подтверждённой памятью.");
            for(int p=0;p<3;p++)if(State.Revisions[p]!=actual.Revisions[p]||State.Crcs[p]!=actual.Crcs[p]||
                (State.ValidMask&(1<<p))!=0&&(State.Brightness[p]!=actual.Brightness[p]||State.Speed[p]!=actual.Speed[p]||State.Enabled[p]!=actual.Enabled[p]))
                throw new InvalidDataException("Профиль RGB NUM изменился при сохранении перед прошивкой.");
        }
        internal static void MatchInfo(NumRgbState first,NumRgbState second)
        {
            if(first.Epoch!=second.Epoch||first.ValidMask!=second.ValidMask||first.Selected!=second.Selected||
                first.Busy||second.Busy||first.ObjectJob||second.ObjectJob||first.Error!=0||second.Error!=0||
                first.WindowsPreferred!=second.WindowsPreferred||first.WindowsSupported!=second.WindowsSupported)
                throw new InvalidDataException("Сеанс RGB NUM изменился при чтении памяти.");
            for(int p=0;p<3;p++)if(first.Revisions[p]!=second.Revisions[p]||first.Crcs[p]!=second.Crcs[p]||
                (first.ValidMask&(1<<p))!=0&&(first.Brightness[p]!=second.Brightness[p]||first.Speed[p]!=second.Speed[p]||first.Enabled[p]!=second.Enabled[p]))
                throw new InvalidDataException("Настройки RGB NUM изменились при чтении памяти.");
        }
        private static void MatchDurableMapToEffectiveState(NumInputState expected,NumInputState actual,bool requireSupported)
        {
            if(actual==null||!actual.Supported){
                if(requireSupported)throw new InvalidDataException("NUM не подтвердил сохранённые назначения клавиш.");
                return;
            }
            // Journal validation and exact RAW readback protect the durable
            // policy, including its stored inversion bit. The input reply has
            // effective inversion: a physical switch may change it without
            // writing Flash. MatchInputInfo still checks that runtime inversion
            // and CAS revision stay stable during the two-read capture.
            // Boot epoch and volatile CAS revision change across a restart.
            if(actual.Status!=0||actual.Error!=0||actual.Pending||
                !NumInputState.SameMap(actual.Map,expected.Map))
                throw new InvalidDataException("Сохранённые назначения клавиш NUM не совпали с памятью.");
        }
        internal void MatchConfig(NumInputState actual,bool requireSupported)
        {MatchDurableMapToEffectiveState(Input,actual,requireSupported||PolicyVersion>=6);}
        internal static void MatchDefaultConfig(NumInputState actual,bool requireSupported)
        {MatchDurableMapToEffectiveState(new NumInputState{Map=NumInputState.DefaultMapBytes()},actual,requireSupported);}
        internal static void CheckPath(string path)
        {
            for(string current=Path.GetFullPath(path);!String.IsNullOrEmpty(current);current=Path.GetDirectoryName(current))
                if((File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Папка восстановления NUM не должна проходить через перенаправленный путь.");
        }
        internal static void WriteFile(string path,byte[] bytes)
        {using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(bytes,0,bytes.Length);file.Flush(true);}}
        internal static string Hash(byte[] bytes)
        {using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        internal string SaveRecovery(string root,NumFirmwareImage original,NumFirmwareImage merged,string hub,uint port,string device,CancellationToken token)
        {
            if(String.IsNullOrEmpty(root))throw new IOException("Не задана папка Data для восстановления NUM.");
            CheckPath(root);Directory.CreateDirectory(root);CheckPath(root);
            string folder=Path.Combine(root,"num-"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N"));
            token.ThrowIfCancellationRequested();Directory.CreateDirectory(folder);CheckPath(folder);
            WriteFile(Path.Combine(folder,"rgb-nvm.bin"),Raw);
            if(merged!=null)WriteFile(Path.Combine(folder,"program.nmd"),merged.CopyBytes());
            string json=new JavaScriptSerializer().Serialize(new{schema=1,createdUtc=DateTime.UtcNow.ToString("o"),automaticRestore=false,
                hub=hub,port=port,device=device,sourceEpoch=State.Epoch,validMask=State.ValidMask,selected=State.Selected,
                revisions=State.Revisions,crcs=State.Crcs,nvmSha256=Hash(Raw),nvmCrc32=Crc(Raw,0,Raw.Length).ToString("x8"),
                sourceFile=original==null?null:original.FileName,
                sourceImage=original==null?null:original.Sha256,programImage=merged==null?null:merged.Sha256});
            WriteFile(Path.Combine(folder,"manifest.json"),new UTF8Encoding(false).GetBytes(json+Environment.NewLine));
            token.ThrowIfCancellationRequested();return folder;
        }
    }

    // The old A/B journal is retained as data, not interpreted as schema4.
    // Its backup remains usable with the old firmware after new RGB is saved.
    internal sealed class NumLegacyRgb
    {
        internal readonly byte[] Raw;
        internal NumLegacyRgb(byte[] raw)
        {
            if(raw==null||raw.Length!=NumPreservedRgb.PolicyBytes)
                throw new InvalidDataException("Неполный журнал прежних настроек RGB NUM.");
            for(int offset=0;offset<raw.Length;offset+=64)
                if(NumFirmwareImage.U32(raw,offset)==0x3450524du)
                    throw new InvalidDataException("В прежней прошивке обнаружены страницы нового RGB-формата. Автоматическая замена этих данных не разрешена.");
            Raw=(byte[])raw.Clone();
        }
        internal byte[] ExpectedNvm()
        {
            var expected=new byte[NumPreservedRgb.Bytes];
            for(int i=0;i<expected.Length;i++)expected[i]=0xff;
            Buffer.BlockCopy(Raw,0,expected,NumPreservedRgb.ObjectBytes,Raw.Length);
            return expected;
        }
        internal string SaveRecovery(string root,NumFirmwareImage original,NumFirmwareImage merged,string hub,uint port,string device,CancellationToken token)
        {
            if(String.IsNullOrEmpty(root))throw new IOException("Не задана папка Data для восстановления NUM.");
            NumPreservedRgb.CheckPath(root);Directory.CreateDirectory(root);NumPreservedRgb.CheckPath(root);
            string folder=Path.Combine(root,"num-legacy-"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fffffff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N"));
            token.ThrowIfCancellationRequested();Directory.CreateDirectory(folder);NumPreservedRgb.CheckPath(folder);
            NumPreservedRgb.WriteFile(Path.Combine(folder,"legacy-rgb-journal.bin"),Raw);
            if(merged!=null)NumPreservedRgb.WriteFile(Path.Combine(folder,"program.nmd"),merged.CopyBytes());
            string json=new JavaScriptSerializer().Serialize(new{schema=1,sourceFormat="legacy-rgb-journal",createdUtc=DateTime.UtcNow.ToString("o"),
                automaticRestore=false,activeLightingMigrated=false,newLightingInitiallyEnabled=false,
                hub=hub,port=port,device=device,address=NumPreservedRgb.PolicyStart,bytes=Raw.Length,
                sourceSha256=NumPreservedRgb.Hash(Raw),sourceCrc32=NumPreservedRgb.Crc(Raw,0,Raw.Length).ToString("x8"),
                selectedFile=original==null?null:original.FileName,selectedImage=original==null?null:original.Sha256,
                programImage=merged==null?null:merged.Sha256});
            NumPreservedRgb.WriteFile(Path.Combine(folder,"manifest.json"),new UTF8Encoding(false).GetBytes(json+Environment.NewLine));
            token.ThrowIfCancellationRequested();return folder;
        }
    }

    internal sealed partial class NumRomWorker
    {
        // An open ROM handle binds this proof to the live enumeration. A new
        // device at an identical path cannot revive a removed device handle.
        internal sealed class PreservationContext : IDisposable
        {
            internal readonly Endpoint endpoint;
            internal FeatureSession session;
            internal GmsNativeSession gms;
            internal readonly NumPreservedRgb rgb;
            internal readonly NumLegacyRgb legacy;
            internal bool CanInstall {get{return rgb!=null||legacy!=null;}}
            internal readonly bool Cleared;
            internal string RecoveryImageSha;
            internal PreservationContext(Endpoint endpoint,FeatureSession session,NumPreservedRgb rgb,bool cleared,NumLegacyRgb legacy=null)
            {this.endpoint=endpoint;this.session=session;this.rgb=rgb;this.legacy=legacy;Cleared=cleared;}
            public void Dispose(){if(session!=null){session.Dispose();session=null;}if(gms!=null){gms.Dispose();gms=null;}}
        }
        private PreservationContext preservation;
        internal PreservationContext TakePreservation(){var value=preservation;preservation=null;return value;}
        private static int rawSequence;
        private static byte[] ReadUserFlash(FeatureSession session,int address,int count,CancellationToken token)
        {
            var result=new byte[count];
            for(int used=0;used<count;){
                int size=Math.Min(48,count-used);var request=new byte[ReportBytes];
                request[1]=4;request[2]=0x7d;request[3]=1;request[4]=1;
                Buffer.BlockCopy(Encoding.ASCII.GetBytes("MVR2"),0,request,5,4);
                Put32(request,9,(uint)(address+used));request[13]=(byte)size;
                ushort sequence=unchecked((ushort)Interlocked.Increment(ref rawSequence));request[15]=(byte)sequence;request[16]=(byte)(sequence>>8);
                session.Set(request,token);byte[] reply=session.Get(token);
                for(int i=0;i<=16;i++){
                    byte expected=request[i];if(i>=5&&i<=8)expected=(byte)"MVD2"[i-5];
                    if(reply[i]!=expected)throw new InvalidDataException("NUM не подтвердил адрес, длину или номер чтения RGB из Flash.");
                }
                for(int i=17+size;i<ReportBytes;i++)if(reply[i]!=0)throw new InvalidDataException("Неверное дополнение ответа чтения Flash NUM.");
                Buffer.BlockCopy(reply,17,result,used,size);used+=size;
            }
            return result;
        }
        private static byte[] ReadNvm(FeatureSession session,CancellationToken token)
        {
            byte[] objects=ReadUserFlash(session,NumPreservedRgb.ObjectStart,NumPreservedRgb.ObjectBytes,token);
            byte[] policy=ReadUserFlash(session,NumPreservedRgb.PolicyStart,NumPreservedRgb.PolicyBytes,token);
            var raw=new byte[NumPreservedRgb.Bytes];Buffer.BlockCopy(objects,0,raw,0,objects.Length);Buffer.BlockCopy(policy,0,raw,objects.Length,policy.Length);return raw;
        }
        private static NumPreservedRgb CaptureRgb(FeatureSession session,CancellationToken token)
        {
            NumRgbState before=RgbInfo(session,token);
            if(!before.Supported)throw new NotSupportedException(before.Message);
            if(before.Busy)before=RgbWait(session,before.Epoch,token);
            if(before.Error!=0)throw new IOException("NUM сообщает ошибку сохранения RGB. Прошивка не начиналась.");
            byte[] marker=ReadUserFlash(session,NumPreservedRgb.MarkerAddress,64,token);
            if(!NumPreservedRgb.Blank(marker,0,64))NumPreservedRgb.CheckMarker(marker,0);
            NumInputState inputBefore=InputRead(session,token);
            byte[] first=ReadNvm(session,token),second=ReadNvm(session,token);
            if(!NumPreservedRgb.Equal(first,second))throw new IOException("Два чтения сохранённой RGB-памяти NUM различаются. BOOT не отправлен.");
            NumRgbState after=RgbInfo(session,token);NumPreservedRgb.MatchInfo(before,after);
            NumInputState inputAfter=InputRead(session,token);MatchInputInfo(inputBefore,inputAfter);
            if(inputAfter.Supported&&inputAfter.Epoch!=after.Epoch)
                throw new IOException("Сеанс настроек клавиш NUM не совпал с сеансом RGB перед BOOT.");
            var snapshot=new NumPreservedRgb(first);snapshot.Match(after);snapshot.MatchConfig(inputAfter,false);
            snapshot.State.Epoch=after.Epoch;return snapshot;
        }
        private static NumLegacyRgb CaptureLegacyRgb(FeatureSession session,CancellationToken token)
        {
            byte[] first=ReadUserFlash(session,NumPreservedRgb.PolicyStart,NumPreservedRgb.PolicyBytes,token);
            byte[] second=ReadUserFlash(session,NumPreservedRgb.PolicyStart,NumPreservedRgb.PolicyBytes,token);
            if(!NumPreservedRgb.Equal(first,second))throw new IOException("Два чтения прежних настроек RGB NUM различаются. Запись не запускалась.");
            return new NumLegacyRgb(first);
        }
        private PreservationContext PreparePreservation(PreservationContext previous,NumFirmwareImage image,string recoveryRoot,CancellationToken token,Action<int,string> progress)
        {
            if(previous!=null)return ConfirmPreservation(previous,token);
            NumPreservedRgb snapshot=null;
            NumLegacyRgb legacy=null;
            string recoveryImageSha=null;
            Endpoint endpoint=EnterBoot(token,progress,delegate(FeatureSession session,Endpoint source){
                Progress(progress,1,"Сохранение подтверждённых RGB-профилей NUM перед BOOT.");
                try{snapshot=CaptureRgb(session,token);}
                catch(NotSupportedException){
                    legacy=CaptureLegacyRgb(session,token);
                    NumFirmwareImage planned=image==null?null:image.WithLegacyJournal(legacy.Raw);
                    legacy.SaveRecovery(recoveryRoot,image,planned,source.Hub,source.Port,source.Device,token);
                    recoveryImageSha=planned==null?null:planned.Sha256;
                    Progress(progress,2,"Прежние настройки RGB сохранены в резерве. После установки новый RGB-формат потребует настройки.");return;
                }
                NumFirmwareImage merged=image==null?null:image.WithRgb(snapshot.Raw);
                snapshot.SaveRecovery(recoveryRoot,image,merged,source.Hub,source.Port,source.Device,token);
                recoveryImageSha=merged==null?null:merged.Sha256;
            });
            if(snapshot==null&&legacy==null)throw new IOException("NUM уже в BOOT, но сохранённые RGB-профили неизвестны. Верните рабочий NUM для сохранения либо явно выполните полную очистку.");
            var live=new FeatureSession(endpoint);
            try{ConfirmRom(live,token);return new PreservationContext(endpoint,live,snapshot,false,legacy){RecoveryImageSha=recoveryImageSha};}
            catch{live.Dispose();throw;}
        }
        private static PreservationContext ConfirmPreservation(PreservationContext previous,CancellationToken token)
        {
            try{
                if(previous.session==null)throw new IOException("Живой сеанс BOOT NUM уже закрыт.");
                Target target=SelectModel(CaptureModel(token,false,previous.endpoint),previous.endpoint);
                if(target==null||target.Rom==null||!SameControlEndpoint(target.Rom,previous.endpoint)||
                    target.Rom.InPlaceIsp!=previous.endpoint.InPlaceIsp)
                    throw new IOException("Подключение NUM изменилось после BOOT или очистки. Подтверждение сохранения утрачено.");
                // Cached caps only avoid reopening our exclusive8007 handle.
                // Every write still requires this original live CMD01 proof.
                ConfirmRom(previous.session,token);return previous;
            }catch{previous.Dispose();throw;}
        }
    }
}

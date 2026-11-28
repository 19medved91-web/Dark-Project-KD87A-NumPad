using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;

namespace MedvedControl.Firmware
{
    internal sealed class NumRgbState
    {
        internal string FirmwareVersion;
        public bool Supported {get;internal set;}
        public string Message {get;internal set;}
        public bool WindowsSupported {get;internal set;}
        public bool WindowsPreferred {get;internal set;}
        public bool WindowsAllowed {get;internal set;}
        public bool WindowsActive {get;internal set;}
        public uint Epoch {get;internal set;}
        public int Selected {get;internal set;}
        public int ValidMask {get;internal set;}
        public bool Busy {get;internal set;}
        public bool ObjectJob {get;internal set;}
        public int Error {get;internal set;}
        public uint[] Revisions {get;internal set;}
        public uint[] Crcs {get;internal set;}
        public byte[] Brightness {get;internal set;}
        public byte[] Speed {get;internal set;}
        public bool[] Enabled {get;internal set;}
        public byte[][] Profiles {get;internal set;}
    }

    // One explicit scene transaction. No streaming frames or idle polling.
    internal sealed partial class NumRomWorker
    {
        private static int rgbSequence;
        private static void RgbPut32(byte[] bytes,int offset,uint value)
        {for(int i=0;i<4;i++)bytes[offset+i]=(byte)(value>>(8*i));}
        private static byte[] RgbCommand(byte operation)
        {
            var request=new byte[ReportBytes];
            request[1]=4;request[2]=0x7c;request[3]=operation;request[4]=1;
            Buffer.BlockCopy(Encoding.ASCII.GetBytes("MRG3"),0,request,5,4);
            uint sequence=unchecked((uint)Interlocked.Increment(ref rgbSequence));
            if(sequence==0)sequence=unchecked((uint)Interlocked.Increment(ref rgbSequence));
            RgbPut32(request,13,sequence);return request;
        }
        private static bool LegacyRgbInfoReply(byte[] request,byte[] reply)
        {
            // Legacy capability reply has no request nonce. Recognize only its
            // unsupported INFO shape; never use it as write/preservation proof.
            if(request[3]!=0x10||reply==null||reply.Length!=ReportBytes)return false;
            for(int i=0;i<=8;i++)if(reply[i]!=request[i])return false;
            if(reply[9]!=0||reply[10]>1||reply[11]>1||reply[12]!=3||
                reply[13]!=0x7b||reply[14]!=0xd5||reply[15]!=0x15||reply[16]!=0xa8||reply[57]>1)return false;
            for(int i=33;i<=56;i++)if(reply[i]!=0)return false;
            for(int i=58;i<ReportBytes;i++)if(reply[i]!=0)return false;
            return true;
        }
        private static byte[] RgbExchange(FeatureSession session,byte[] request,CancellationToken token,bool allowLegacyInfo=false)
        {
            session.Set(request,token);
            // SET is never repeated on timeout. A stale mailbox is only read.
            for(int attempt=0;attempt<4;attempt++){
                byte[] reply=session.Get(token);bool matches=reply.Length==ReportBytes;
                for(int i=0;matches&&i<=8;i++)matches=reply[i]==request[i];
                for(int i=13;matches&&i<=16;i++)matches=reply[i]==request[i];
                if(matches){
                    if(reply[10]!=4)throw new InvalidDataException("NUM не поддерживает загрузку схем MEDVED. Установите прошивку с RGB schema4.");
                    if(reply[9]!=1&&reply[9]!=2)throw new InvalidDataException("NUM отклонил операцию со схемой RGB.");
                    return reply;
                }
                if(allowLegacyInfo&&LegacyRgbInfoReply(request,reply))return reply;
                if(attempt<3)Pause(5,token);
            }
            throw new InvalidDataException("NUM вернул ответ другой команды RGB. Сохранение не подтверждено.");
        }
        private static NumRgbState RgbInfo(FeatureSession session,CancellationToken token,bool allowUnsupported=false)
        {
            byte[] request=RgbCommand(0x10),p=RgbExchange(session,request,token,true);
            if(LegacyRgbInfoReply(request,p)){
                const string message="NUM подключён. Прежний формат RGB не поддерживает схемы MEDVED schema4; переход в BOOT доступен отдельно.";
                if(!allowUnsupported)throw new NotSupportedException(message);
                return new NumRgbState{Supported=false,Message=message};
            }
            var state=new NumRgbState{Supported=true,Epoch=NumFirmwareImage.U32(p,17),
                Selected=p[54],ValidMask=p[55],Busy=p[56]!=0,Error=p[57],ObjectJob=p[58]!=0,
                Revisions=new uint[3],Crcs=new uint[3],Brightness=new byte[3],Speed=new byte[3],Enabled=new bool[3]};
            if(p[60]!=0&&p[60]!=2)throw new InvalidDataException("NUM вернул неизвестную версию управления Windows.");
            state.WindowsSupported=p[60]==2;
            if(state.WindowsSupported){
                if(p[59]>1||p[61]>1||p[62]>1||p[62]>p[61]||p[63]!=0||p[64]!=0)
                    throw new InvalidDataException("NUM вернул неверное состояние Windows.");
                state.WindowsPreferred=p[59]!=0;state.WindowsAllowed=p[61]!=0;state.WindowsActive=p[62]!=0;
            }
            if(state.Epoch==0||state.Selected>2||state.ValidMask>7||p[56]>1||p[58]>1||state.ObjectJob&&!state.Busy)
                throw new InvalidDataException("NUM вернул неверное состояние RGB.");
            for(int i=0;i<3;i++){
                state.Revisions[i]=NumFirmwareImage.U32(p,21+4*i);
                state.Crcs[i]=NumFirmwareImage.U32(p,33+4*i);
                state.Brightness[i]=p[45+i];state.Speed[i]=p[48+i];state.Enabled[i]=p[51+i]!=0;
                if(state.Brightness[i]>5||state.Speed[i]<1||state.Speed[i]>6||p[51+i]>1||
                    ((state.ValidMask&(1<<i))!=0)!=(state.Revisions[i]!=0))
                    throw new InvalidDataException("NUM вернул неверные параметры профиля RGB.");
            }
            return state;
        }
        private static NumRgbState RgbWait(FeatureSession session,uint epoch,CancellationToken token)
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            for(;;){
                NumRgbState state=RgbInfo(session,token);
                if(state.Epoch!=epoch)throw new InvalidDataException("NUM перезапустился во время сохранения RGB.");
                if(state.Error!=0)throw new IOException("NUM не подтвердил запись схемы в память (код "+state.Error+").");
                if(!state.Busy)return state;
                if(watch.ElapsedMilliseconds>=30000)throw new IOException("Истекло ожидание сохранения RGB NUM. Отпустите клавиши и проверьте подключение.");
                Pause(25,token);
            }
        }
        private static byte[] RgbReadProfile(FeatureSession session,int profile,uint crc,CancellationToken token)
        {
            var bytes=new byte[512];
            for(int offset=0;offset<bytes.Length;){
                int size=Math.Min(48,bytes.Length-offset);byte[] request=RgbCommand(0x14);
                request[9]=(byte)profile;request[10]=(byte)size;request[11]=(byte)offset;request[12]=(byte)(offset>>8);
                byte[] reply=RgbExchange(session,request,token);
                if(reply[11]!=request[11]||reply[12]!=request[12])
                    throw new InvalidDataException("NUM вернул неверное смещение RGB-профиля.");
                Buffer.BlockCopy(reply,17,bytes,offset,size);offset+=size;
            }
            if(Wire.Crc(bytes,bytes.Length)!=crc)throw new InvalidDataException("Контрольная сумма прочитанного RGB-профиля NUM не совпала.");
            return bytes;
        }
        private static NumRgbState RgbReadAll(FeatureSession session,NumRgbState state,CancellationToken token)
        {
            if(!state.Supported)return state;
            state.Profiles=new byte[3][];
            for(int i=0;i<3;i++)if((state.ValidMask&(1<<i))!=0)
                state.Profiles[i]=RgbReadProfile(session,i,state.Crcs[i],token);
            NumRgbState after=RgbInfo(session,token);
            for(int i=0;i<3;i++)if(after.Epoch!=state.Epoch||after.Revisions[i]!=state.Revisions[i]||after.Crcs[i]!=state.Crcs[i]||after.ValidMask!=state.ValidMask)
                throw new InvalidDataException("Состояние RGB NUM изменилось при чтении.");
            after.Profiles=state.Profiles;return after;
        }
        private async Task<NumRgbState> WithNumRgb(CancellationToken cancellation,Func<FeatureSession,CancellationToken,NumRgbState> operation,NumLightingState expectedIdentity=null)
        {
            NumRgbState result=null;
            await Start(cancellation,delegate(CancellationToken token){
                Target target=Select(Capture(token),null);
                if(target==null||target.User==null||target.Rom!=null)
                    throw new InvalidDataException("RGB NUM доступен только в рабочем режиме NumPad.");
                Endpoint source=target.User;Target current=Select(Capture(token),source);
                if(current==null||current.User==null||current.Rom!=null||!String.Equals(current.User.Path,source.Path,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Подключение NUM изменилось перед передачей RGB.");
                if(expectedIdentity!=null&&(!String.Equals(source.Path,expectedIdentity.ControlPath,StringComparison.OrdinalIgnoreCase)||
                    expectedIdentity.Container==Guid.Empty||LightingContainer(source,token)!=expectedIdentity.Container))
                    throw new IOException("Физическое подключение NUM изменилось до передачи RGB.");
                using(var session=new FeatureSession(source)){
                    ConfirmUser(session,token);result=operation(session,token);
                    if(result!=null&&result.Supported&&result.Epoch!=0)
                        result.FirmwareVersion=NumFirmwareImage.UserVersion(session.UserModel,session.UserRevision,session.UserIdentity);
                }
            }).ConfigureAwait(false);
            return result;
        }
        internal Task<NumRgbState> ReadRgbState(CancellationToken cancellation)
        {return WithNumRgb(cancellation,(session,token)=>RgbReadAll(session,RgbInfo(session,token,true),token));}
        internal Task<NumRgbState> ReadRgbMetadata(CancellationToken cancellation)
        {return WithNumRgb(cancellation,(session,token)=>RgbInfo(session,token,true));}
        private static void RgbControls(FeatureSession session,int profile,int fields,int brightness,int speed,bool enabled,CancellationToken token)
        {
            byte[] request=RgbCommand(0x16);request[9]=(byte)profile;request[10]=(byte)fields;
            request[17]=(byte)((fields&1)!=0?brightness:0);
            request[18]=(byte)((fields&2)!=0?speed:0);
            request[19]=(byte)((fields&4)!=0&&enabled?1:0);
            RgbExchange(session,request,token);
        }
        private static bool ValidNumRgbProfile(byte[] scene)
        {return scene!=null&&scene.Length==512&&scene[0]==2&&scene[1]==21;}
        private static bool RgbProfileMatches(FeatureSession session,NumRgbState state,int profile,byte[] snapshot,uint crc,CancellationToken token)
        {
            return (state.ValidMask&(1<<profile))!=0&&state.Crcs[profile]==crc&&
                NumPreservedRgb.Equal(RgbReadProfile(session,profile,crc,token),snapshot);
        }
        private static bool RgbControlsMatch(NumRgbState state,int profile,int brightness,int speed,bool enabled)
        {return state.Brightness[profile]==brightness&&state.Speed[profile]==speed&&state.Enabled[profile]==enabled;}
        private static NumRgbState RgbWriteProfile(FeatureSession session,NumRgbState state,int profile,byte[] snapshot,uint crc,
            int brightness,int speed,bool enabled,uint epoch,CancellationToken token)
        {
            byte[] begin=RgbCommand(0x11);begin[9]=(byte)profile;begin[11]=0;begin[12]=2;
            RgbPut32(begin,17,state.Revisions[profile]);RgbPut32(begin,21,crc);
            begin[25]=(byte)brightness;begin[26]=(byte)speed;begin[27]=(byte)(enabled?1:0);
            RgbExchange(session,begin,token);
            for(int offset=0;offset<snapshot.Length;){
                int size=Math.Min(48,snapshot.Length-offset);byte[] chunk=RgbCommand(0x12);
                chunk[9]=(byte)profile;chunk[10]=(byte)size;chunk[11]=(byte)offset;chunk[12]=(byte)(offset>>8);
                Buffer.BlockCopy(snapshot,offset,chunk,17,size);RgbExchange(session,chunk,token);offset+=size;
            }
            byte[] commit=RgbCommand(0x13);commit[9]=(byte)profile;RgbExchange(session,commit,token);
            state=RgbWait(session,epoch,token);
            if((state.ValidMask&(1<<profile))==0||state.Crcs[profile]!=crc)
                throw new IOException("NUM не подтвердил сохранение RGB-профиля "+(profile+1)+".");
            if(!NumPreservedRgb.Equal(RgbReadProfile(session,profile,crc,token),snapshot))
                throw new IOException("RGB-профиль NUM отличается после записи.");
            return state;
        }
        private static NumRgbState RgbActivateProfile(FeatureSession session,int profile,uint revision,uint epoch,CancellationToken token)
        {
            byte[] select=RgbCommand(0x15);select[9]=(byte)profile;RgbPut32(select,17,revision);
            RgbExchange(session,select,token);return RgbWait(session,epoch,token);
        }
        internal Task<NumRgbState> SaveRgb(byte[][] profiles,int selected,byte[] brightness,byte[] speed,bool[] enabled,CancellationToken cancellation,uint expectedEpoch=0,NumLightingState expectedIdentity=null)
        {
            if(profiles==null||profiles.Length!=3||selected<0||selected>2||brightness==null||brightness.Length!=3||speed==null||speed.Length!=3||enabled==null||enabled.Length!=3)
                throw new ArgumentException("Неполные RGB-профили NUM.");
            var snapshots=new byte[3][];var levels=(byte[])brightness.Clone();var rates=(byte[])speed.Clone();var power=(bool[])enabled.Clone();
            for(int i=0;i<3;i++){
                if(!ValidNumRgbProfile(profiles[i])||levels[i]>5||rates[i]<1||rates[i]>6)
                    throw new ArgumentException("Недопустимый RGB-профиль NUM.");
                snapshots[i]=(byte[])profiles[i].Clone();
            }
            return WithNumRgb(cancellation,delegate(FeatureSession session,CancellationToken token){
                NumRgbState state=RgbInfo(session,token);uint epoch=state.Epoch;
                if(expectedEpoch!=0&&epoch!=expectedEpoch)throw new InvalidDataException("Сеанс RGB NUM изменился до записи профилей.");
                if(state.Busy)state=RgbWait(session,epoch,token);
                // Abandon only an incomplete incoming lease, never a committed
                // scene or an active Flash job. A retry can reuse saved scenes.
                RgbExchange(session,RgbCommand(0x17),token);
                state=RgbInfo(session,token);
                var verifiedRevisions=new uint[3];var verifiedCrcs=new uint[3];
                for(int i=0;i<3;i++){
                    var snapshot=snapshots[i];uint crc=Wire.Crc(snapshot,snapshot.Length);
                    if(!RgbProfileMatches(session,state,i,snapshot,crc,token))
                        state=RgbWriteProfile(session,state,i,snapshot,crc,levels[i],rates[i],power[i],epoch,token);
                    verifiedRevisions[i]=state.Revisions[i];verifiedCrcs[i]=crc;
                    if(!RgbControlsMatch(state,i,levels[i],rates[i],power[i])){
                        RgbControls(session,i,7,levels[i],rates[i],power[i],token);state=RgbWait(session,epoch,token);
                    }
                }
                state=RgbActivateProfile(session,selected,state.Revisions[selected],epoch,token);
                if(state.Selected!=selected)throw new IOException("NUM не подтвердил выбор RGB-профиля.");
                if(state.ValidMask!=7)throw new IOException("NUM не подтвердил все RGB-профили.");
                for(int i=0;i<3;i++){
                    if(state.Revisions[i]!=verifiedRevisions[i]||state.Crcs[i]!=verifiedCrcs[i])
                        throw new IOException("RGB-профили NUM изменились после проверки записи.");
                    if(!RgbControlsMatch(state,i,levels[i],rates[i],power[i]))
                        throw new IOException("NUM не подтвердил сохранение параметров RGB.");
                }
                state.Profiles=snapshots;return state;
            },expectedIdentity);
        }
        internal Task<NumRgbState> MirrorRgbProfile(int profile,byte[] scene,int brightness,int speed,bool enabled,
            CancellationToken cancellation,uint expectedEpoch,NumLightingState expectedIdentity)
        {
            if(profile<0||profile>2||!ValidNumRgbProfile(scene)||brightness<0||brightness>5||speed<1||speed>6||
                expectedEpoch==0||expectedIdentity==null)
                throw new ArgumentException("Неполные данные синхронизации RGB NUM.");
            byte[] snapshot=(byte[])scene.Clone();uint crc=Wire.Crc(snapshot,snapshot.Length);
            return WithNumRgb(cancellation,delegate(FeatureSession session,CancellationToken token){
                NumRgbState state=RgbWait(session,expectedEpoch,token);
                if(state.WindowsPreferred)throw new InvalidOperationException("Подсветкой NUM сейчас управляет Windows.");
                uint revision=state.Revisions[profile],previousCrc=state.Crcs[profile];
                bool same=RgbProfileMatches(session,state,profile,snapshot,crc,token);
                if(!same||state.Selected!=profile||!RgbControlsMatch(state,profile,brightness,speed,enabled)){
                    RgbExchange(session,RgbCommand(0x17),token);
                    state=RgbWait(session,expectedEpoch,token);
                    if(state.WindowsPreferred)throw new InvalidOperationException("Подсветкой NUM сейчас управляет Windows.");
                    if(state.Revisions[profile]!=revision||state.Crcs[profile]!=previousCrc)
                        throw new IOException("RGB-профиль NUM изменился перед синхронизацией.");
                    if(!same){
                        state=RgbWriteProfile(session,state,profile,snapshot,crc,brightness,speed,enabled,expectedEpoch,token);
                        revision=state.Revisions[profile];
                    }
                    if(!RgbControlsMatch(state,profile,brightness,speed,enabled)){
                        RgbControls(session,profile,7,brightness,speed,enabled,token);state=RgbWait(session,expectedEpoch,token);
                    }
                    if(state.Selected!=profile)state=RgbActivateProfile(session,profile,revision,expectedEpoch,token);
                }else state=RgbWait(session,expectedEpoch,token);
                if(state.WindowsPreferred||state.Selected!=profile||(state.ValidMask&(1<<profile))==0||
                    state.Revisions[profile]!=revision||state.Crcs[profile]!=crc||!RgbControlsMatch(state,profile,brightness,speed,enabled))
                    throw new IOException("NUM не подтвердил синхронизацию RGB-профиля.");
                state.Profiles=new byte[3][];state.Profiles[profile]=snapshot;
                return state;
            },expectedIdentity);
        }
        internal Task<NumRgbState> SelectRgb(int profile,uint revision,CancellationToken cancellation,uint expectedEpoch=0,NumLightingState expectedIdentity=null)
        {
            if(profile<0||profile>2||revision==0)throw new ArgumentException("Неверный RGB-профиль NUM.");
            return WithNumRgb(cancellation,delegate(FeatureSession session,CancellationToken token){
                NumRgbState state=RgbInfo(session,token);uint epoch=state.Epoch;
                if(expectedEpoch!=0&&epoch!=expectedEpoch)throw new InvalidDataException("Сеанс RGB NUM изменился до переключения профиля.");
                if(state.ObjectJob)state=RgbWait(session,epoch,token);
                RgbExchange(session,RgbCommand(0x17),token);
                state=RgbActivateProfile(session,profile,revision,epoch,token);
                if(state.Selected!=profile||state.Revisions[profile]!=revision)throw new IOException("NUM не подтвердил выбор RGB-профиля.");
                return state;
            },expectedIdentity);
        }
        internal Task<NumRgbState> SetRgbLevels(int profile,int fields,int brightness,int speed,bool enabled,CancellationToken cancellation,uint expectedEpoch=0)
        {
            if(profile<0||profile>2||fields<1||fields>7||brightness<0||brightness>5||speed<1||speed>6)
                throw new ArgumentException("Неверные параметры RGB NUM.");
            return WithNumRgb(cancellation,delegate(FeatureSession session,CancellationToken token){
                NumRgbState state=RgbInfo(session,token);uint epoch=state.Epoch;
                if(expectedEpoch!=0&&epoch!=expectedEpoch)throw new InvalidDataException("Сеанс RGB NUM изменился до регулировки параметров.");
                if(state.ObjectJob)state=RgbWait(session,epoch,token);
                RgbExchange(session,RgbCommand(0x17),token);
                RgbControls(session,profile,fields,brightness,speed,enabled,token);state=RgbWait(session,epoch,token);
                if((fields&1)!=0&&state.Brightness[profile]!=brightness||(fields&2)!=0&&state.Speed[profile]!=speed||(fields&4)!=0&&state.Enabled[profile]!=enabled)
                    throw new IOException("NUM не подтвердил параметры RGB.");
                return state;
            });
        }
        // ACK/readback confirms immediate controls only. The existing NUM
        // policy worker owns durability; rapid gestures never wait1.5seconds.
        internal Task<NumRgbState> SetRgbLevelsImmediate(int profile,int fields,int brightness,int speed,bool enabled,CancellationToken cancellation,uint expectedEpoch=0)
        {
            if(profile<0||profile>2||fields<1||fields>7||brightness<0||brightness>5||speed<1||speed>6)
                throw new ArgumentException("Неверные параметры RGB NUM.");
            return WithNumRgb(cancellation,delegate(FeatureSession session,CancellationToken token){
                NumRgbState state=RgbInfo(session,token);uint epoch=state.Epoch;
                if(expectedEpoch!=0&&epoch!=expectedEpoch)throw new InvalidDataException("Сеанс RGB NUM изменился до регулировки параметров.");
                if(state.WindowsPreferred)throw new InvalidOperationException("Яркостью NUM сейчас управляет Windows.");
                if(state.Selected!=profile)throw new InvalidDataException("Активный RGB-профиль NUM изменился до регулировки.");
                if(state.ObjectJob||state.Error!=0)throw new InvalidOperationException("Дождитесь завершения записи RGB NUM.");
                RgbExchange(session,RgbCommand(0x17),token);
                RgbControls(session,profile,fields,brightness,speed,enabled,token);
                state=RgbInfo(session,token);
                if(state.Epoch!=epoch||(fields&1)!=0&&state.Brightness[profile]!=brightness||
                   (fields&2)!=0&&state.Speed[profile]!=speed||(fields&4)!=0&&state.Enabled[profile]!=enabled)
                    throw new IOException("NUM не подтвердил применение параметров RGB.");
                return state;
            });
        }
    }
}

using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;

namespace MedvedControl.Firmware
{
    internal sealed class NumLayersLinkException : IOException
    {
        internal byte Status {get;private set;}
        internal NumLayersLinkException(byte status)
            :base("NumPad отклонил команду связи подсветки (код "+status+").")
        {Status=status;}
    }

    internal sealed class NumRgbState
    {
        internal string FirmwareVersion;
        public bool Supported {get;internal set;}
        public bool LayersV3 {get;internal set;}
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
        internal bool HasRevisions(uint[] expected)
        {
            return Revisions[0]==expected[0]&&Revisions[1]==expected[1]&&Revisions[2]==expected[2];
        }
        internal bool CanRetryWrite {get{return !ObjectJob && (Error==1 || Error==3);}}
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
        private static byte[] CorrelatedRgbReply(FeatureSession session,byte[] request,CancellationToken token,bool allowLegacyInfo=false)
        {
            session.Set(request,token);
            // SET is never repeated on timeout. A stale mailbox is only read.
            for(int attempt=0;attempt<4;attempt++){
                byte[] reply=session.Get(token);bool matches=reply.Length==ReportBytes;
                for(int i=0;matches&&i<=8;i++)matches=reply[i]==request[i];
                for(int i=13;matches&&i<=16;i++)matches=reply[i]==request[i];
                if(matches)return reply;
                if(allowLegacyInfo&&LegacyRgbInfoReply(request,reply))return reply;
                if(attempt<3)Pause(5,token);
            }
            throw new InvalidDataException("NUM вернул ответ другой команды RGB. Сохранение не подтверждено.");
        }
        private static byte[] RgbExchange(FeatureSession session,byte[] request,CancellationToken token,bool allowLegacyInfo=false)
        {
            byte[] reply=CorrelatedRgbReply(session,request,token,allowLegacyInfo);
            if(allowLegacyInfo&&LegacyRgbInfoReply(request,reply))return reply;
            if(reply[10]!=4)throw new InvalidDataException("NUM не поддерживает загрузку схем MEDVED. Установите прошивку с RGB schema4.");
            if(reply[9]!=1&&reply[9]!=2)throw new InvalidDataException("NUM отклонил операцию со схемой RGB.");
            return reply;
        }
        private static byte[] RgbLinkReply(FeatureSession session,byte[] body,CancellationToken token)
        {
            byte[] request=RgbCommand(0x22);
            Buffer.BlockCopy(body,0,request,17,body.Length);
            return CorrelatedRgbReply(session,request,token);
        }
        private static bool NumLayersSignature(byte[] reply)
        {return reply[17]==0x47&&reply[18]==0x4c&&reply[19]==3&&reply[20]==0x3f&&reply[38]==21;}
        private static bool ProbeNumLayers(FeatureSession session,CancellationToken token)
        {
            var probe=new byte[20];probe[1]=1;
            for(int attempt=0;;attempt++){
                byte[] reply;
                // Older firmware may leave the previous report in its mailbox.
                // The ordinary MRG3 operation still validates its own reply and nonce.
                try{reply=RgbLinkReply(session,probe,token);}
                catch(InvalidDataException){return false;}
                catch(TimeoutException){token.ThrowIfCancellationRequested();return false;}
                if(reply[9]==1&&reply[10]==0)return NumLayersSignature(reply);
                if(reply[9]!=0)throw new InvalidDataException("Неверный ответ NumPad на проверку формата RGB.");
                if(reply[10]!=4)return false;
                if(attempt<2){Pause(15,token);continue;}
                // Older MRG3 echoes the nonce and rejects unknown operations with
                // status 4 and entirely empty data. Command 0 has no event queue.
                if(reply[11]!=0||reply[12]!=0)throw new NumLayersLinkException(4);
                for(int i=17;i<reply.Length;i++)if(reply[i]!=0)throw new NumLayersLinkException(4);
                return false;
            }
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
        private static NumRgbState RgbWait(FeatureSession session,uint epoch,CancellationToken token,bool objectOnly=false)
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            for(;;){
                NumRgbState state=RgbInfo(session,token);
                if(state.Epoch!=epoch)throw new InvalidDataException("NUM перезапустился во время сохранения RGB.");
                // A failed policy page is retried by firmware while INFO reports it pending.
                if(state.Error!=0 && !(state.Error==2 && state.Busy && !state.ObjectJob))
                    throw new IOException("NUM не подтвердил запись схемы в память (код "+state.Error+").");
                bool pending=objectOnly?state.ObjectJob:state.Busy;
                if(!pending)return state;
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
            if(!ValidNumRgbProfile(bytes))throw new InvalidDataException("NUM вернул недопустимый формат RGB-профиля.");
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
        private async Task<NumRgbState> WithNumRgb(CancellationToken cancellation,Func<FeatureSession,CancellationToken,bool,NumRgbState> operation,NumLightingState expectedIdentity=null)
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
                    ConfirmUser(session,token);
                    bool layers=ProbeNumLayers(session,token);
                    result=operation(session,token,layers);
                    if(result!=null&&result.Supported&&result.Epoch!=0){
                        result.LayersV3=layers;
                        result.FirmwareVersion=NumFirmwareImage.UserVersion(session.UserModel,session.UserRevision,session.UserIdentity);
                    }
                }
            }).ConfigureAwait(false);
            return result;
        }
        internal Task<NumRgbState> ReadRgbState(CancellationToken cancellation)
        {return WithNumRgb(cancellation,(session,token,layers)=>RgbReadAll(session,RgbInfo(session,token,true),token));}
        internal Task<NumRgbState> ReadRgbMetadata(CancellationToken cancellation)
        {return WithNumRgb(cancellation,(session,token,layers)=>RgbInfo(session,token,true));}

        internal async Task<NumRgbState> ChangeExitPower(NumLightingState identity,bool enable,bool systemPaused,Func<NumRgbState,bool> authorize,
            CancellationToken cancellation)
        {
            var written=await WithLayersSession<NumRgbState>(identity.Epoch,identity,true,false,cancellation,delegate(FeatureSession session,NumRgbState state,CancellationToken token){
                if(!state.Supported || !state.WindowsSupported || state.WindowsActive || state.WindowsAllowed!=state.WindowsPreferred ||
                    !systemPaused && state.WindowsAllowed)
                    return null;
                if(state.Busy || state.Error!=0)throw new IOException("NumPad занят сохранением настроек подсветки.");
                // INFO describes the persistent profile even while another Center owns a RAM scene.
                // A read of the link must confirm that no other pair is active.
                var probe=new byte[20];probe[1]=1;
                byte[] link=RgbLinkReply(session,probe,token);
                if(link[9]!=1 || link[10]!=0 || !NumLayersSignature(link) || Wire.U32(link,21)!=0 || link[37]!=0)
                    return null;
                int p=state.Selected;
                var current=RgbInfo(session,token);
                NumPreservedRgb.MatchInfo(state,current);
                if(current.WindowsActive || current.WindowsAllowed!=state.WindowsAllowed || !authorize(current) ||
                    (current.ValidMask&(1<<p))==0 || current.Enabled[p]==enable)return null;
                return SetStandalonePower(session,current,enable,token);
            }).ConfigureAwait(false);
            if(written==null || !written.Busy)return written;
            // Policy persistence starts at 1500 ms. Release the input-reader mailbox during the wait.
            await Task.Delay(1550,cancellation).ConfigureAwait(false);
            return await WithLayersSession(identity.Epoch,identity,true,false,cancellation,
                (session,after,token)=>CheckExitPower(written,after,enable)).ConfigureAwait(false);
        }

        private static NumRgbState SetStandalonePower(FeatureSession session,NumRgbState current,bool enabled,CancellationToken token)
        {
            // A selected-slot control clears Windows preference even while Windows is paused.
            // Restore it after an uncertain ACK as well, without aborting another scene.
            try{RgbControls(session,current.Selected,4,0,0,enabled,token);}
            finally{
                if(current.WindowsPreferred){
                    using(var recovery=new CancellationTokenSource(550)){
                        var policy=LightingExchange(session,0,recovery.Token);
                        if(policy.Epoch==current.Epoch && !policy.Allowed && !policy.Preferred)
                            policy=LightingExchange(session,1,recovery.Token);
                        if(policy.Epoch!=current.Epoch || !policy.Allowed || !policy.Preferred)
                            throw new IOException("NumPad не подтвердил восстановление режима Windows.");
                    }
                }
            }
            return CheckExitPower(current,RgbInfo(session,token),enabled);
        }
        private static NumRgbState CheckExitPower(NumRgbState previous,NumRgbState state,bool enabled)
        {
            int p=previous.Selected;
            if(state.Epoch!=previous.Epoch || state.Selected!=p || state.ValidMask!=previous.ValidMask ||
                state.Error!=0 || state.ObjectJob || state.WindowsActive || state.WindowsAllowed!=previous.WindowsAllowed ||
                state.WindowsPreferred!=previous.WindowsPreferred || state.Revisions[p]!=previous.Revisions[p] || state.Crcs[p]!=previous.Crcs[p] ||
                state.Brightness[p]!=previous.Brightness[p] || state.Speed[p]!=previous.Speed[p] || state.Enabled[p]!=enabled)
                throw new IOException("NumPad не подтвердил питание выбранного профиля подсветки.");
            return state;
        }

        private static void RgbControls(FeatureSession session,int profile,int fields,int brightness,int speed,bool enabled,CancellationToken token)
        {
            byte[] request=RgbCommand(0x16);request[9]=(byte)profile;request[10]=(byte)fields;
            request[17]=(byte)((fields&1)!=0?brightness:0);
            request[18]=(byte)((fields&2)!=0?speed:0);
            request[19]=(byte)((fields&4)!=0&&enabled?1:0);
            RgbExchange(session,request,token);
        }
        internal static bool ValidNumRgbProfile(byte[] scene)
        {return scene!=null&&EventController.Fits(scene,21,0x1ffu,true,true);}
        private static bool RgbProfileMatches(FeatureSession session,NumRgbState state,int profile,byte[] snapshot,uint crc,CancellationToken token)
        {
            return (state.ValidMask&(1<<profile))!=0&&state.Crcs[profile]==crc&&
                NumPreservedRgb.Equal(RgbReadProfile(session,profile,crc,token),snapshot);
        }
        private static bool RgbControlsMatch(NumRgbState state,int profile,int brightness,int speed,bool enabled)
        {return state.Brightness[profile]==brightness&&state.Speed[profile]==speed&&state.Enabled[profile]==enabled;}
        private enum RgbDestination : byte { Store=0,StoreAndSelect=1,Temporary=2 }
        private static byte UploadNumRgb(FeatureSession session,NumRgbState state,int profile,byte[] snapshot,uint crc,
            int brightness,int speed,bool enabled,RgbDestination destination,CancellationToken token)
        {
            byte[] begin=RgbCommand(0x11);begin[9]=(byte)profile;begin[11]=0;begin[12]=2;
            RgbPut32(begin,17,state.Revisions[profile]);RgbPut32(begin,21,crc);
            begin[25]=(byte)brightness;begin[26]=(byte)speed;begin[27]=(byte)(enabled?1:0);
            begin[28]=(byte)destination;
            RgbExchange(session,begin,token);
            for(int offset=0;offset<snapshot.Length;){
                int size=Math.Min(48,snapshot.Length-offset);byte[] chunk=RgbCommand(0x12);
                chunk[9]=(byte)profile;chunk[10]=(byte)size;chunk[11]=(byte)offset;chunk[12]=(byte)(offset>>8);
                Buffer.BlockCopy(snapshot,offset,chunk,17,size);RgbExchange(session,chunk,token);offset+=size;
            }
            byte[] commit=RgbCommand(0x13);commit[9]=(byte)profile;
            return RgbExchange(session,commit,token)[9];
        }
        private static NumRgbState RgbWriteProfile(FeatureSession session,NumRgbState state,int profile,byte[] snapshot,uint crc,
            int brightness,int speed,bool enabled,uint epoch,CancellationToken token,bool select=false,bool objectOnly=false)
        {
            uint previousRevision=state.Revisions[profile];
            UploadNumRgb(session,state,profile,snapshot,crc,brightness,speed,enabled,
                select?RgbDestination.StoreAndSelect:RgbDestination.Store,token);
            state=RgbWait(session,epoch,token,objectOnly);
            if((state.ValidMask&(1<<profile))==0||state.Crcs[profile]!=crc||state.Revisions[profile]==previousRevision||
                select&&state.Selected!=profile)
                throw new IOException("NUM не подтвердил сохранение RGB-профиля "+(profile+1)+".");
            if(!NumPreservedRgb.Equal(RgbReadProfile(session,profile,crc,token),snapshot))
                throw new IOException("RGB-профиль NUM отличается после записи.");
            return state;
        }
        private static NumRgbState RgbActivateProfile(FeatureSession session,int profile,uint revision,uint epoch,CancellationToken token,
            bool objectOnly=false,NumRgbState observed=null)
        {
            byte[] select=RgbCommand(0x15);select[9]=(byte)profile;RgbPut32(select,17,revision);
            byte[] reply=CorrelatedRgbReply(session,select,token);
            if(reply[10]==4&&reply[9]==0&&observed!=null){
                // Older firmware rejects SELECT while a temporary scene or interrupted
                // upload owns staging. A correlated rejection proves SELECT did not run.
                // Newer firmware takes ownership directly and never enters this branch.
                var now=RgbInfo(session,token);
                if(now.Epoch!=epoch||now.ObjectJob||now.Selected!=observed.Selected||!now.HasRevisions(observed.Revisions)||
                    now.WindowsPreferred!=observed.WindowsPreferred||now.WindowsAllowed!=observed.WindowsAllowed||
                    now.WindowsActive!=observed.WindowsActive)
                    throw new IOException("Состояние NumPad изменилось перед выбором профиля.");
                RgbExchange(session,RgbCommand(0x17),token);
                return RgbActivateProfile(session,profile,revision,epoch,token,objectOnly);
            }
            if(reply[10]!=4||reply[9]!=1)throw new IOException("NumPad отклонил выбор RGB-профиля.");
            return RgbWait(session,epoch,token,objectOnly);
        }
        internal Task<NumRgbState> SaveRgb(byte[][] profiles,int selected,byte[] brightness,byte[] speed,bool[] enabled,CancellationToken cancellation,
            uint expectedEpoch=0,NumLightingState expectedIdentity=null,int writeMask=7,uint[] expectedRevisions=null)
        {
            return WriteRgbProfiles(profiles,selected,brightness,speed,enabled,cancellation,expectedEpoch,expectedIdentity,
                writeMask,expectedRevisions,false,false,0,false,false);
        }
        internal Task<NumRgbState> PreparePairRgbProfiles(byte[][] scenes,int selected,byte[] brightness,byte[] speed,bool[] enabled,
            CancellationToken cancellation,uint expectedEpoch,NumLightingState identity,bool systemPaused,int writeMask,
            uint previousPairEpoch=0,bool layers=true,uint[] expectedRevisions=null,bool allowMedvedClaim=false)
        {
            return WriteRgbProfiles(scenes,selected,brightness,speed,enabled,cancellation,expectedEpoch,identity,
                writeMask,expectedRevisions,true,systemPaused,previousPairEpoch,layers,allowMedvedClaim);
        }
        private Task<NumRgbState> WriteRgbProfiles(byte[][] profiles,int selected,byte[] brightness,byte[] speed,bool[] enabled,
            CancellationToken cancellation,uint expectedEpoch,NumLightingState expectedIdentity,int writeMask,uint[] expectedRevisions,
            bool pair,bool systemPaused,uint previousPairEpoch,bool pairLayers,bool allowMedvedClaim)
        {
            if(profiles==null||profiles.Length!=3||selected<0||selected>2||brightness==null||brightness.Length!=3||speed==null||speed.Length!=3||enabled==null||enabled.Length!=3)
                throw new ArgumentException("Неполные RGB-профили NUM.");
            if(writeMask<0||writeMask>7||(writeMask&(1<<selected))==0)
                throw new ArgumentException("Выберите настроенный RGB-профиль NumPad или задайте эффект для выбранного профиля.");
            if(expectedRevisions!=null&&expectedRevisions.Length!=3)throw new ArgumentException("Неверные версии RGB-профилей NumPad.");
            var expected=expectedRevisions==null?null:(uint[])expectedRevisions.Clone();
            var snapshots=new byte[3][];var levels=(byte[])brightness.Clone();var rates=(byte[])speed.Clone();var power=(bool[])enabled.Clone();
            for(int i=0;i<3;i++){
                if((writeMask&(1<<i))==0)continue;
                if(!ValidNumRgbProfile(profiles[i])||levels[i]>5||rates[i]<1||rates[i]>6)
                    throw new ArgumentException("Недопустимый RGB-профиль NUM.");
                snapshots[i]=(byte[])profiles[i].Clone();
            }
            Func<FeatureSession,NumRgbState,CancellationToken,bool,NumRgbState> apply=delegate(FeatureSession session,NumRgbState state,CancellationToken token,bool layers){
                foreach(byte[] snapshot in snapshots)if(snapshot!=null&&snapshot[0]==3&&!layers)
                    throw new NotSupportedException("NumPad не подтвердил поддержку схемы RGB 3.");
                uint epoch=state.Epoch;
                if(expectedEpoch!=0&&epoch!=expectedEpoch)throw new InvalidDataException("Сеанс RGB NUM изменился до записи профилей.");
                if(state.ObjectJob)state=RgbWait(session,epoch,token,true);
                if(state.Error==2&&state.Busy)state=RgbWait(session,epoch,token);
                if(state.Error!=0 && !state.CanRetryWrite)
                    throw new IOException("Запись RGB NumPad недоступна (код "+state.Error+").");
                if(pair&&layers){
                    var query=new byte[20];query[1]=1;
                    byte[] link=RgbLinkReply(session,query,token);
                    if(link[9]!=1||link[10]!=0||!NumLayersSignature(link))
                        throw new IOException("NumPad не подтвердил состояние пары перед сохранением профилей.");
                    uint current=Wire.U32(link,21);
                    if(current!=0&&current!=previousPairEpoch)
                        throw new IOException("NumPad уже участвует в другом сеансе подсветки.");
                }
                NumRgbState initial=state;
                var verifiedRevisions=(uint[])state.Revisions.Clone();
                if(expected!=null&&!state.HasRevisions(expected))
                    throw new IOException("RGB-профили NumPad изменились. Прочитайте их заново перед применением.");
                bool keepWindows=pair&&state.WindowsPreferred;
                bool cleared=false;
                // Install the final visible slot first. Updating the old active slot
                // before selection would briefly display an unrelated scene.
                for(int step=0;step<3;step++){
                    int i=(selected+step)%3;
                    if((writeMask&(1<<i))==0)continue;
                    var snapshot=snapshots[i];uint crc=Wire.Crc(snapshot,snapshot.Length);
                    bool same=RgbProfileMatches(session,state,i,snapshot,crc,token);
                    var current=RgbInfo(session,token);
                    if(current.Epoch!=epoch||current.ObjectJob||current.Selected!=state.Selected||
                        !current.HasRevisions(verifiedRevisions)||current.Crcs[i]!=state.Crcs[i]||
                        !RgbControlsMatch(current,i,state.Brightness[i],state.Speed[i],state.Enabled[i]))
                        throw new IOException("RGB-профили NumPad изменились во время применения.");
                    state=current;
                    if(state.Error!=0 && !state.CanRetryWrite)
                        throw new IOException("Состояние RGB NumPad не допускает повторную запись.");
                    // SELECT of an already active slot may leave its renderer untouched.
                    // After a reported APPLY failure, COMMIT-and-select must reapply it.
                    bool retryActiveApply=state.Error==3 && i==selected && state.Selected==i;
                    bool sameLevels=RgbControlsMatch(state,i,levels[i],rates[i],power[i]);
                    bool select=i==selected&&(state.Selected!=i||!pair&&(state.WindowsPreferred||state.WindowsAllowed||state.WindowsActive));
                    if(pair&&(state.WindowsActive||!systemPaused&&(state.WindowsPreferred||state.WindowsAllowed)||
                        state.WindowsPreferred!=keepWindows))
                        throw new IOException("Выбор подсветки Windows для NumPad изменился.");
                    // The firmware clears the Windows preference on active COMMIT, SET
                    // or SELECT. A compensating SET could be lost on disconnect.
                    if(keepWindows&&i==selected&&(!same||!sameLevels||select||retryActiveApply)){
                        if(!allowMedvedClaim)
                            throw new IOException("Для записи выбранного профиля NumPad отключите освещение Windows для NumPad.");
                        // Only an explicit Apply on a host without system lighting can
                        // claim this inactive preference. A no-op keeps it on the device.
                        keepWindows=false;
                    }
                    if(same&&sameLevels&&!select&&state.Error==0)continue;
                    if(!cleared&&(same&&!sameLevels||state.Error!=0)){
                        // SELECT/controls can be rejected by an interrupted upload.
                        // ABORT also releases RAM lighting; never issue it on a clean no-op.
                        RgbExchange(session,RgbCommand(0x17),token);cleared=true;
                    }
                    if(!same||retryActiveApply){
                        // On firmware with a separate RAM owner, updating the already
                        // selected slot can keep the old pair visible until its new JOIN.
                        bool takeSlot=i==selected&&(!pair||state.Selected!=i||retryActiveApply);
                        state=RgbWriteProfile(session,state,i,snapshot,crc,levels[i],rates[i],power[i],epoch,token,takeSlot,true);
                        verifiedRevisions[i]=state.Revisions[i];cleared=true;
                    }else{
                        if(!sameLevels)RgbControls(session,i,7,levels[i],rates[i],power[i],token);
                        if(select)state=RgbActivateProfile(session,i,verifiedRevisions[i],epoch,token,true,state);
                        else state=RgbInfo(session,token);
                    }
                }
                // The policy journal stores levels and the active slot. Wait for its
                // read-verified commit once, then read the actual bytes of every valid slot.
                state=RgbReadAll(session,RgbWait(session,epoch,token),token);
                if(state.Selected!=selected||state.Busy||state.Error!=0||state.WindowsPreferred!=keepWindows||
                    state.WindowsActive||!keepWindows&&state.WindowsAllowed||
                    (state.ValidMask&writeMask)!=writeMask||!state.HasRevisions(verifiedRevisions))
                    throw new IOException("NumPad не подтвердил записанные RGB-профили и активный слот.");
                for(int i=0;i<3;i++){
                    if((writeMask&(1<<i))==0){
                        if(state.Crcs[i]!=initial.Crcs[i]||
                            !RgbControlsMatch(state,i,initial.Brightness[i],initial.Speed[i],initial.Enabled[i]))
                            throw new IOException("Во время записи изменился другой RGB-профиль NumPad.");
                        continue;
                    }
                    if(!NumPreservedRgb.Equal(state.Profiles[i],snapshots[i]))
                        throw new IOException("RGB-профили NUM изменились после проверки записи.");
                    if(!RgbControlsMatch(state,i,levels[i],rates[i],power[i]))
                        throw new IOException("NUM не подтвердил сохранение параметров RGB.");
                }
                state.LayersV3=layers;
                state.FirmwareVersion=NumFirmwareImage.UserVersion(session.UserModel,session.UserRevision,session.UserIdentity);
                return state;
            };
            if(pair)return WithLayersSession(expectedEpoch,expectedIdentity,false,systemPaused,cancellation,
                (session,state,token)=>apply(session,state,token,pairLayers),true);
            return WithNumRgb(cancellation,(session,token,layers)=>apply(session,RgbInfo(session,token),token,layers),expectedIdentity);
        }
        internal Task<NumRgbState> MirrorRgbProfile(int profile,byte[] scene,int brightness,int speed,bool enabled,
            CancellationToken cancellation,uint expectedEpoch,NumLightingState expectedIdentity)
        {
            if(profile<0||profile>2||!ValidNumRgbProfile(scene)||brightness<0||brightness>5||speed<1||speed>6||
                expectedEpoch==0||expectedIdentity==null)
                throw new ArgumentException("Неполные данные синхронизации RGB NUM.");
            byte[] snapshot=(byte[])scene.Clone();uint crc=Wire.Crc(snapshot,snapshot.Length);
            return WithNumRgb(cancellation,delegate(FeatureSession session,CancellationToken token,bool layers){
                if(layers||snapshot[0]==3)
                    throw new NotSupportedException("Для расширенной подсветки NumPad требуется временный профиль пары.");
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
        internal Task<NumRgbState> SelectRgb(int profile,uint revision,CancellationToken cancellation,uint expectedEpoch=0,
            NumLightingState expectedIdentity=null,bool preserveWindows=false,bool allowMedvedClaim=false)
        {
            if(profile<0||profile>2||revision==0)throw new ArgumentException("Неверный RGB-профиль NUM.");
            return WithNumRgb(cancellation,delegate(FeatureSession session,CancellationToken token,bool layers){
                NumRgbState state=RgbInfo(session,token);uint epoch=state.Epoch;
                if(expectedEpoch!=0&&epoch!=expectedEpoch)throw new InvalidDataException("Сеанс RGB NUM изменился до переключения профиля.");
                if(state.ObjectJob)state=RgbWait(session,epoch,token);
                if(preserveWindows&&(state.WindowsActive || !allowMedvedClaim&&(state.WindowsPreferred||state.WindowsAllowed)))
                    throw new IOException("Подсветкой NumPad управляет Windows.");
                if((state.ValidMask&(1<<profile))==0||state.Revisions[profile]!=revision)
                    throw new IOException("RGB-профиль NumPad изменился до выбора.");
                if(state.Error!=0){
                    RgbExchange(session,RgbCommand(0x17),token);
                    state=RgbWait(session,epoch,token);
                }
                bool keepPolicy=preserveWindows && allowMedvedClaim && state.Selected==profile;
                bool preferred=keepPolicy && state.WindowsPreferred, allowed=keepPolicy && state.WindowsAllowed;
                if(state.Selected!=profile || !keepPolicy&&(state.WindowsPreferred||state.WindowsAllowed||state.WindowsActive))
                    state=RgbActivateProfile(session,profile,revision,epoch,token,false,state);
                else state=RgbWait(session,epoch,token);
                if(state.Selected!=profile||state.Revisions[profile]!=revision)throw new IOException("NUM не подтвердил выбор RGB-профиля.");
                RgbReadProfile(session,profile,state.Crcs[profile],token);
                var after=RgbInfo(session,token);
                if(after.Epoch!=epoch||after.Busy||after.Error!=0||after.Selected!=profile||
                    after.Revisions[profile]!=revision||after.Crcs[profile]!=state.Crcs[profile]||
                    !RgbControlsMatch(after,profile,state.Brightness[profile],state.Speed[profile],state.Enabled[profile])||
                    after.WindowsPreferred!=preferred||after.WindowsAllowed!=allowed||after.WindowsActive)
                    throw new IOException("Владелец, активный слот или параметры NumPad изменились при проверке профиля.");
                return after;
            },expectedIdentity);
        }
        internal Task<NumRgbState> SetRgbLevels(int profile,int fields,int brightness,int speed,bool enabled,CancellationToken cancellation,uint expectedEpoch=0)
        {
            if(profile<0||profile>2||fields<1||fields>7||brightness<0||brightness>5||speed<1||speed>6)
                throw new ArgumentException("Неверные параметры RGB NUM.");
            return WithNumRgb(cancellation,delegate(FeatureSession session,CancellationToken token,bool layers){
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
        internal Task<NumRgbState> SetRgbLevelsImmediate(int profile,int fields,int brightness,int speed,bool enabled,CancellationToken cancellation,uint expectedEpoch=0,bool preserveWindows=false,NumLightingState pausedPowerPolicy=null,bool forcePower=false)
        {
            if(profile<0||profile>2||fields<1||fields>7||brightness<0||brightness>5||speed<1||speed>6||
                forcePower&&(!preserveWindows||(fields&4)==0))
                throw new ArgumentException("Неверные параметры RGB NUM.");
            return WithNumRgb(cancellation,delegate(FeatureSession session,CancellationToken token,bool layers){
                NumRgbState state=RgbInfo(session,token);uint epoch=state.Epoch;
                if(expectedEpoch!=0&&epoch!=expectedEpoch)throw new InvalidDataException("Сеанс RGB NUM изменился до регулировки параметров.");
                if((pausedPowerPolicy!=null||forcePower) && layers){
                    var probe=new byte[20];probe[1]=1;
                    byte[] link=RgbLinkReply(session,probe,token);
                    if(link[9]!=1 || link[10]!=0 || !NumLayersSignature(link) || Wire.U32(link,21)!=0 || link[37]!=0)
                        throw new IOException("NumPad ещё находится в паре подсветки.");
                    var fresh=RgbInfo(session,token);
                    if(fresh.Epoch!=epoch || fresh.Selected!=state.Selected || fresh.Crcs[profile]!=state.Crcs[profile] ||
                        fresh.Revisions[profile]!=state.Revisions[profile])throw new IOException("Профиль NumPad изменился.");
                    state=fresh;
                }
                if(pausedPowerPolicy!=null){
                    if(!preserveWindows || fields!=4 || state.Selected!=profile || (state.ValidMask&(1<<profile))==0 ||
                        state.ObjectJob || state.Error!=0 || !state.WindowsSupported || state.WindowsActive ||
                        !state.WindowsAllowed || !state.WindowsPreferred || epoch!=pausedPowerPolicy.Epoch)
                        throw new IOException("NumPad не подтвердил профиль и паузу освещения Windows.");
                    return !forcePower && state.Enabled[profile]==enabled?state:SetStandalonePower(session,state,enabled,token);
                }
                if(state.WindowsPreferred || preserveWindows&&(state.WindowsAllowed||state.WindowsActive))
                    throw new InvalidOperationException("Подсветкой NumPad сейчас управляет Windows.");
                if(state.Selected!=profile)throw new InvalidDataException("Активный RGB-профиль NUM изменился до регулировки.");
                if(state.ObjectJob||state.Error!=0)throw new InvalidOperationException("Дождитесь завершения записи RGB NUM.");
                if(forcePower && (state.ValidMask&(1<<profile))==0)throw new IOException("Профиль NumPad не записан.");
                if(!forcePower&&((fields&1)==0||state.Brightness[profile]==brightness)&&((fields&2)==0||state.Speed[profile]==speed)&&
                   ((fields&4)==0||state.Enabled[profile]==enabled))return state;
                if(!forcePower)RgbExchange(session,RgbCommand(0x17),token);
                RgbControls(session,profile,fields,brightness,speed,enabled,token);
                state=RgbInfo(session,token);
                if(state.Epoch!=epoch||state.Selected!=profile||preserveWindows&&(state.WindowsPreferred||state.WindowsAllowed||state.WindowsActive)||
                   (fields&1)!=0&&state.Brightness[profile]!=brightness||
                   (fields&2)!=0&&state.Speed[profile]!=speed||(fields&4)!=0&&state.Enabled[profile]!=enabled)
                    throw new IOException("NUM не подтвердил применение параметров RGB.");
                return state;
            },pausedPowerPolicy);
        }
    }
}

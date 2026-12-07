using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace MedvedControl.EventProtocol
{
    internal sealed class Macro20Info
    {
        public bool supported=true;
        public int keyCount=88,slotCount=20,durationLimitMs=10000;
        public uint maxBytes,revision,storedBytes,mapId;
        public string epoch;
        internal uint Accepted,Flags;
        internal bool Busy {get{return (Flags&2)!=0;}}
        internal bool Player {get{return (Flags&4)!=0;}}
        internal int LastError {get{return (int)((Flags>>8)&255);}}
    }
    internal sealed class Macro20Snapshot
    {
        internal Macro20Info Info;
        internal Macro20Library Library;
        internal byte[] Payload;
    }
    // Explicit request-scoped protocol work. No device discovery, background
    // worker, heartbeat or transport-level mutation replay is introduced here.
    internal sealed class Macro20Client
    {
        internal const uint Maximum=262080;
        private readonly Func<byte[],Task<byte[]>> exchange;
        private readonly Func<string> currentEpoch;
        private readonly CancellationToken cancellation;
        private string epoch;
        internal Macro20Client(Func<byte[],Task<byte[]>> send,Func<string> session,CancellationToken token)
        {
            if(send==null||session==null)throw new ArgumentException();
            exchange=send;currentEpoch=session;cancellation=token;
        }
        internal static bool ValidRequest(byte[] q)
        {
            if(q==null||q.Length<4||q.Length>32||q[0]!=1||q[1]>8)return false;
            byte action=q[1];
            if(action==7)return q.Length==20&&q[2]<20&&q[3]<=4&&q[4]>0&&q[5]<=1&&q[6]==0&&q[7]==0&&
                Wire.U32(q,8)==(0x80000000u|(uint)(q[2]+1))&&Wire.U32(q,12)!=0&&Wire.U32(q,16)!=0;
            if(q[2]!=0||q[3]!=0)return false;
            if(action==1)return q.Length==16&&Wire.U32(q,4)!=uint.MaxValue&&Wire.U32(q,8)>=464&&Wire.U32(q,8)<=Maximum&&Wire.U32(q,8)%8==0;
            if(action==2)return q.Length>=16&&q.Length<=32&&q.Length%8==0&&Wire.U32(q,4)%8==0&&
                Wire.U32(q,4)<=Maximum-(uint)(q.Length-8);
            if(action==4)return q.Length==8&&Wire.U32(q,4)%8==0&&Wire.U32(q,4)<=Maximum;
            return q.Length==4&&(action==0||action==3||action==5||action==6||action==8);
        }
        internal static bool ValidPacketRequest(byte[] packet)
        {
            if(packet==null||packet.Length!=64||packet[5]!=43||packet[6]!=1||packet[7]<4||packet[7]>32||Wire.U32(packet,24)!=0)return false;
            var body=new byte[packet[7]];Array.Copy(packet,28,body,0,body.Length);return ValidRequest(body);
        }
        private static byte[] Query(byte action)
        {return new byte[]{1,action,0,0};}
        private void Session()
        {
            cancellation.ThrowIfCancellationRequested();string now=currentEpoch();
            if(String.IsNullOrEmpty(now)||epoch!=null&&now!=epoch)throw new IOException("Сеанс KD изменился во время операции с макросами.");
            if(epoch==null)epoch=now;
        }
        private async Task<byte[]> Call(byte[] request,Action sending=null)
        {
            if(!ValidRequest(request))throw new ArgumentException("Неверный запрос макросов.");
            Session();if(sending!=null)sending();byte[] p=await exchange((byte[])request.Clone());Session();
            if(p==null||p.Length<1)throw new InvalidDataException("KD не подтвердила ответ макросов.");
            return p;
        }
        private static Exception Rejected(byte status)
        {
            if(status==4)return new IOException("Отпустите клавиши и дождитесь завершения текущего макроса или сохранения.");
            if(status==8)return new IOException("Библиотека макросов изменилась. Прочитайте её заново.");
            if(status==9)return new IOException("KD не подтвердила запись или чтение памяти макросов.");
            return new InvalidDataException("KD отклонила запрос макросов: "+status+".");
        }
        private Macro20Info Info(byte[] p)
        {
            if(p.Length!=32||p[1]!=1||p[2]!=20||p[3]!=88||Wire.U32(p,4)!=KdKeyMap.Id||
                Wire.U32(p,8)<464||Wire.U32(p,8)>Maximum||Wire.U32(p,8)%8!=0||
                Wire.U32(p,16)>Wire.U32(p,8)||Wire.U32(p,16)%8!=0||Wire.U32(p,20)>Wire.U32(p,8)||
                Wire.U32(p,20)%8!=0||(Wire.U32(p,24)&~0x0000ff0fu)!=0||
                (p[28]|p[29]<<8)!=10000||p[30]!=1||p[31]!=16)
                throw new InvalidDataException("KD не подтвердила формат библиотеки макросов.");
            uint total=Wire.U32(p,16),flags=Wire.U32(p,24);
            if(total!=0&&total<464)throw new InvalidDataException("KD вернула неверный размер библиотеки макросов.");
            return new Macro20Info{maxBytes=Wire.U32(p,8),revision=Wire.U32(p,12),storedBytes=total,
                mapId=Wire.U32(p,4),Accepted=Wire.U32(p,20),Flags=flags,epoch=epoch};
        }
        private async Task<Macro20Info> QueryInfo()
        {
            byte[] p=await Call(Query(0));
            if(p[0]==5)throw new NotSupportedException("Установленная прошивка KD не поддерживает библиотеку макросов.");
            if(p[0]!=0)throw Rejected(p[0]);return Info(p);
        }
        private async Task Pause(Stopwatch deadline,int milliseconds=2)
        {
            if(deadline.ElapsedMilliseconds>=15000)throw new TimeoutException("KD ещё не подтвердила завершение операции с макросами. Прочитайте состояние заново.");
            await Task.Delay(milliseconds,cancellation);Session();
        }
        private async Task<Macro20Info> StableInfo(bool playerMustStop=false)
        {
            var deadline=Stopwatch.StartNew();
            for(;;){var info=await QueryInfo();if(!info.Busy&&(!playerMustStop||!info.Player)){if((info.Flags&1)==0){if(info.LastError!=0)throw Rejected((byte)info.LastError);throw new IOException("Память макросов KD ещё не готова.");}return info;}await Pause(deadline,10);}
        }
        private async Task<Macro20Info> Mutation(byte[] q,Action accepted=null,Action sending=null)
        {
            var deadline=Stopwatch.StartNew();
            for(;;){
                byte[] p=await Call(q,sending);
                if(p[0]!=0&&p[0]!=4)throw Rejected(p[0]);
                var info=Info(p);
                if(accepted!=null)accepted();
                if(q[1]==1&&p[0]==4&&(info.Flags&12)!=0)throw Rejected(4);
                if(p[0]==0){if(q[1]>=1&&q[1]<=3&&info.LastError!=0)throw Rejected((byte)info.LastError);return info;}
                // Only a valid correlated BUSY receipt authorizes exact mini
                // replay, under a fresh outer sequence and the same lease.
                await Pause(deadline);
            }
        }
        private async Task<byte[]> ReadBlock(uint offset,int count)
        {
            var q=new byte[8];q[0]=1;q[1]=4;Wire.Put(q,4,offset);var deadline=Stopwatch.StartNew();
            for(;;){
                byte[] p=await Call(q);
                if(p.Length!=32||p[1]!=1||p[2]!=4||Wire.U32(p,4)!=offset)
                    throw new InvalidDataException("KD вернула другой блок библиотеки макросов.");
                int amount=p[3];
                if(p[0]!=0){
                    if(amount!=0)throw new InvalidDataException("Неверный ответ ожидания чтения макросов.");
                    for(int i=8;i<32;i++)if(p[i]!=0)throw new InvalidDataException("Неизвестные данные ожидания библиотеки макросов.");
                    if(p[0]!=4)throw Rejected(p[0]);await Pause(deadline);continue;
                }
                if(amount!=count)throw new InvalidDataException("KD не подтвердила длину блока макросов.");
                for(int i=8+amount;i<32;i++)if(p[i]!=0)throw new InvalidDataException("Неизвестный хвост блока макросов.");
                var data=new byte[amount];Array.Copy(p,8,data,0,amount);return data;
            }
        }
        internal async Task<Macro20Snapshot> Read()
        {
            var before=await StableInfo();var data=new byte[(int)before.storedBytes];
            for(int offset=0;offset<data.Length;){int count=Math.Min(24,data.Length-offset);var chunk=await ReadBlock((uint)offset,count);Array.Copy(chunk,0,data,offset,count);offset+=count;}
            var after=await StableInfo();
            if(before.revision!=after.revision||before.storedBytes!=after.storedBytes)
                throw new IOException("Библиотека KD изменилась во время чтения.");
            var library=data.Length==0?Macro20Library.Empty(88,KdKeyMap.Id):Macro20Library.Read(data,88,KdKeyMap.Id);
            return new Macro20Snapshot{Info=after,Library=library,Payload=data};
        }
        private static bool Same(byte[] a,byte[] b)
        {if(a.Length!=b.Length)return false;for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;return true;}
        internal async Task<Macro20Snapshot> Edit(int id,string action,byte[] body,Macro20Binding binding,string expectedEpoch)
        {
            Session();if(String.IsNullOrEmpty(expectedEpoch)||expectedEpoch!=epoch)throw new IOException("Прочитайте актуальный сеанс библиотеки KD.");
            var before=await Read();before.Library.Apply(id,action,body,binding);byte[] desired=before.Library.Encode(before.Info.maxBytes);
            if(Same(desired,before.Payload)||before.Payload.Length==0&&(action=="delete"||action=="unbind"))return before;
            if(before.Info.revision==uint.MaxValue)throw new IOException("Счётчик библиотеки KD исчерпан.");
            if((before.Info.Flags&12)!=0)throw Rejected(4);
            bool staged=false,commitAttempted=false;Exception failure=null;Macro20Snapshot result=null;
            try{
                var begin=new byte[16];begin[0]=1;begin[1]=1;Wire.Put(begin,4,before.Info.revision);Wire.Put(begin,8,(uint)desired.Length);Wire.Put(begin,12,Wire.Crc(desired,desired.Length));
                var info=await Mutation(begin,()=>staged=true,()=>staged=true);
                if(info.revision!=before.Info.revision||info.Accepted!=0)throw new IOException("KD не подтвердила начало записи макросов.");
                for(int offset=0;offset<desired.Length;){
                    int count=Math.Min(24,desired.Length-offset);var q=new byte[8+count];q[0]=1;q[1]=2;Wire.Put(q,4,(uint)offset);Array.Copy(desired,offset,q,8,count);
                    info=await Mutation(q);offset+=count;
                    if(info.revision!=before.Info.revision||info.Accepted!=(uint)offset)throw new IOException("KD не подтвердила последовательность блоков макросов.");
                }
                info=await Mutation(Query(3),null,()=>commitAttempted=true);
                if(info.Busy||info.revision!=before.Info.revision+1||info.storedBytes!=desired.Length)
                    throw new IOException("KD не подтвердила сохранение библиотеки макросов.");
                var confirmed=await Read();
                if(confirmed.Info.revision!=info.revision||!Same(desired,confirmed.Payload))throw new IOException("Сохранённая библиотека KD отличается от отправленной.");
                staged=false;result=confirmed;
            }catch(Exception ex){failure=ex;}
            // C#5 does not allow await in catch/finally. A cancelled caller may
            // still own a live precommit transaction: clean it using the same
            // lease and epoch, but an independent bounded cancellation scope.
            // Once COMMIT was sent its outcome can be durable; never abort it.
            if(staged&&!commitAttempted&&currentEpoch()==epoch){
                using(var cleanup=new CancellationTokenSource(3000)){
                    try{var abort=new Macro20Client(exchange,currentEpoch,cleanup.Token);abort.epoch=epoch;await abort.Mutation(Query(5));}catch(Exception){}
                }
            }
            if(failure!=null)ExceptionDispatchInfo.Capture(failure).Throw();return result;
        }
        internal Task<Macro20Info> Probe() {return StableInfo();}
        internal async Task<bool[]> StoredSlots()
        {
            var info=await StableInfo();var slots=new bool[20];if(info.storedBytes==0)return slots;
            var data=new byte[464];
            for(int at=0;at<data.Length;){int count=(int)Math.Min(24u,info.storedBytes-(uint)at);var block=await ReadBlock((uint)at,count);int copy=Math.Min(count,data.Length-at);Array.Copy(block,0,data,at,copy);at+=copy;}
            if(Wire.U32(data,0)!=0x30324d4d||data[4]!=1||data[5]!=20||data[6]!=88||data[7]!=16||
                Wire.U32(data,8)!=KdKeyMap.Id||Wire.U32(data,12)!=info.storedBytes||Wire.U32(data,16)!=64||
                Wire.U32(data,20)!=10000||Wire.U32(data,24)!=80||Wire.U32(data,28)!=320)
                throw new InvalidDataException("KD не подтвердила каталог тел макросов.");
            for(int at=32;at<64;at++)if(data[at]!=0)throw new InvalidDataException("Неизвестный заголовок каталога макросов.");
            for(int id=0;id<20;id++){uint offset=Wire.U32(data,64+id*4);if(offset==uint.MaxValue)continue;
                if(offset<464||offset%8!=0||offset>info.storedBytes-8)throw new InvalidDataException("Неверный адрес тела макроса KD.");slots[id]=true;}
            var after=await StableInfo();if(after.revision!=info.revision||after.storedBytes!=info.storedBytes)throw new IOException("Каталог макросов KD изменился.");
            return slots;
        }
        internal Task<Macro20Info> CancelRemote() {return Mutation(Query(8));}
        internal async Task<Macro20Snapshot> Stop(bool remoteOnly)
        {await Mutation(Query(remoteOnly?(byte)8:(byte)6));await StableInfo(!remoteOnly);return await Read();}
        internal async Task<Macro20Info> Remote(int id,byte mode,byte repeat,bool down,uint owner,uint serial,uint revision)
        {
            if(id<0||id>=20||mode>4||repeat==0||owner==0||serial==0)throw new ArgumentException("Неверный удалённый запуск макроса.");
            var q=new byte[20];q[0]=1;q[1]=7;q[2]=(byte)id;q[3]=mode;q[4]=repeat;q[5]=down?(byte)1:(byte)0;
            Wire.Put(q,8,owner);Wire.Put(q,12,revision);Wire.Put(q,16,serial);return await Mutation(q);
        }
    }
}

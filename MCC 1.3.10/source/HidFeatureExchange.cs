// Owned command data and a one-command mailbox. No native I/O or device model.
using System;
using System.Threading;
namespace MedvedControl.EventProtocol
{
    internal sealed class HidFeatureResult
    {
        internal long KdPhaseTimestamp;
        internal bool KdGetInterrupted;
        internal bool KdHandshakeOpenFailed;
        internal bool EmptyStockReport;
        internal readonly string Error;
        internal readonly bool EarlierReply;
        internal readonly bool RetryableFramingFailure,ReceiptUnavailable;
        private readonly byte[] packet,diagnosticResponse;
        internal byte[] Packet { get { return packet==null?null:(byte[])packet.Clone(); } }
        internal byte[] DiagnosticResponse {get{return diagnosticResponse==null?null:(byte[])diagnosticResponse.Clone();}}
        internal HidFeatureResult(byte[] value,string error,bool earlierReply=false,bool retryableFramingFailure=false,bool receiptUnavailable=false,byte[] rawDiagnosticResponse=null)
        { packet=value==null?null:(byte[])value.Clone();diagnosticResponse=rawDiagnosticResponse==null?null:(byte[])rawDiagnosticResponse.Clone();Error=error;EarlierReply=earlierReply;RetryableFramingFailure=retryableFramingFailure;ReceiptUnavailable=receiptUnavailable; }
    }
    internal sealed class HidFeatureWork
    {
        internal const int ThemeUploadWindowBytes=768,ThemeUploadFragmentBytes=48;
        internal const byte ThemeWindowRaw=5,ThemeWindowCompressed=6;
        internal readonly uint Connection,Sequence;
        internal readonly byte Target;
        internal byte Operation { get { return request[5]; } }
        internal bool Shutdown { get { return request[5]==8&&request[7]==0&&Wire.U32(request,24)==0; } }
        private readonly byte[] request,report,themeWindow;
        internal byte[] Report { get { return (byte[])report.Clone(); } }
        internal bool HasThemeWindow { get { return themeWindow!=null; } }
        internal byte[] ThemeWindow { get { return themeWindow==null?null:(byte[])themeWindow.Clone(); } }
        internal HidFeatureWork(byte target,uint connection,byte[] packet)
        {
            int packetBytes=HidServiceContract.PacketBytes;
            if(packet!=null&&packet.Length>packetBytes){
                int length=packet.Length-packetBytes;
                if(target!=1||length>ThemeUploadWindowBytes)
                    throw new ArgumentException("Invalid KD theme upload window size or target");
                request=new byte[packetBytes];
                Buffer.BlockCopy(packet,0,request,0,packetBytes);
                themeWindow=new byte[length];
                Buffer.BlockCopy(packet,packetBytes,themeWindow,0,length);
            }else request=packet==null?null:(byte[])packet.Clone();
            byte[] encoded;
            if(connection==0||!HidServiceContract.TryEncodeRequest(target,request,out encoded))
                throw new ArgumentException("A current connection and valid target-specific command are required");
            bool flush=request[5]==HidServiceContract.StoreThemeOperation&&request[7]>=2&&IsThemeWindowAction(request[29]);
            if(flush!=HasThemeWindow||(flush&&
                (!ValidThemeWindow(request,28,request[7],themeWindow.Length)||Wire.U32(request,24)==0||
                 Wire.U32(request,8)==0||Wire.U64(request,12)==0||Wire.U32(request,20)==0||
                 (request[29]==ThemeWindowRaw&&Wire.U32(request,40)!=Wire.Crc(themeWindow,themeWindow.Length)))))
                throw new ArgumentException("Invalid KD theme upload window");
            report=encoded;Target=target;Connection=connection;Sequence=Wire.U32(request,8);
        }
        internal static bool IsThemeWindowAction(byte action)
        { return action==ThemeWindowRaw||action==ThemeWindowCompressed; }
        internal static int ThemeFragmentCount(int bytes)
        { return (bytes+ThemeUploadFragmentBytes-1)/ThemeUploadFragmentBytes; }
        internal static bool ValidThemeWindow(byte[] body,int at,int size,int staged)
        {
            bool compressed=body[at+1]==ThemeWindowCompressed;
            if(!IsThemeWindowAction(body[at+1])||size!=(compressed?20:16)||body[at]!=1||
                body[at+2]!=0||body[at+3]!=0||staged<1||staged>ThemeUploadWindowBytes||
                Wire.U32(body,at+8)!=(uint)staged)return false;
            uint raw=compressed?Wire.U32(body,at+12):(uint)staged;
            return raw<=ThemeUploadWindowBytes&&Wire.U32(body,at+4)<=uint.MaxValue-raw&&
                (!compressed||(raw>(uint)staged&&ThemeFragmentCount(staged)<ThemeFragmentCount((int)raw)));
        }
        internal HidFeatureResult Complete(byte[] received)
        {
            byte[] packet;
            if(!HidServiceContract.TryDecodeReply(Target,received,out packet)){
                // A valid envelope from another target or a request opcode is a
                // protocol mismatch, not unreadable cached receipt data.
                if(Wire.Valid(received))return Failed(ReplyDiagnostic("Unexpected HID feature response",received));
                return MalformedReceipt(ReplyDiagnostic("Invalid HID feature response",received));
            }
            if(packet[7]<1)return MalformedReceipt(ReplyDiagnostic("Empty HID feature response",received));
            if(packet[5]!=(request[5]|128)||Wire.U32(packet,8)!=Sequence||Wire.U32(packet,24)!=Wire.U32(request,24)){
                bool earlier=request[5]!=1&&packet[5]==(request[5]|128)&&Wire.U64(packet,12)==Wire.U64(request,12)&&
                    Wire.U32(packet,20)==Wire.U32(request,20)&&Wire.U32(packet,8)<Sequence;
                string error=string.Format("Ответ HID от другой команды. Ожидалось op=0x{0:X2}, seq={1}, tx={2}. Получено op=0x{3:X2}, seq={4}, tx={5}.",
                    request[5]|128,Sequence,Wire.U32(request,24),packet[5],Wire.U32(packet,8),Wire.U32(packet,24));
                return new HidFeatureResult(null,error,earlier);
            }
            if(request[5]==1 ? Wire.U64(packet,12)==0||Wire.U32(packet,20)==0 :
                Wire.U64(packet,12)!=Wire.U64(request,12)||Wire.U32(packet,20)!=Wire.U32(request,20))
                return Failed("HID response belongs to another device epoch");
            // A device error is still a correlated reply: the protocol owner interprets it.
            return new HidFeatureResult(packet,null);
        }
        private string ReplyDiagnostic(string reason,byte[] received)
        {
            reason+=string.Format(" [op=0x{0:X2}, seq={1}, tx={2}]",Operation,Sequence,Wire.U32(request,24));
            if(received==null||received.Length!=HidServiceContract.PacketBytes)
                return reason+" (bytes="+(received==null?0:received.Length)+", expected="+HidServiceContract.PacketBytes+")";
            return string.Format("{0} (bytes={1}, header={2:X2}{3:X2}{4:X2}{5:X2}, schema={6}, target={7}/{8}, payload={9}, CRC={10:X8}/{11:X8})",
                reason,received.Length,received[0],received[1],received[2],received[3],received[4],received[6],Target,received[7],Wire.U32(received,60),Wire.Crc(received,60));
        }
        internal HidFeatureResult MalformedReceipt(string reason)
        { return new HidFeatureResult(null,reason,false,true); }
        internal HidFeatureResult UnavailableReceipt(string reason)
        { return new HidFeatureResult(null,reason,false,false,true); }
        internal HidFeatureResult Failed(string reason)
        { return new HidFeatureResult(null,string.IsNullOrEmpty(reason)?"HID exchange failed":reason); }
    }
    internal sealed class HidFeatureMailbox
    {
        private readonly object gate=new object();
        private HidFeatureWork active,terminal;
        private int phase; // 0 idle, 1 queued, 2 in I/O, 3 awaiting serialized delivery.
        private bool retired,draining;
        internal bool Retired { get { lock(gate)return retired; } }
        internal bool HasCommand(byte operation,uint connection,uint sequence)
        {lock(gate)return active!=null&&active.Operation==operation&&active.Connection==connection&&active.Sequence==sequence;}
        internal bool TrySubmit(HidFeatureWork work)
        {
            if(work==null)throw new ArgumentNullException("work");
            lock(gate)
            {
                if(retired||draining||active!=null)return false;
                active=work;phase=1;Monitor.PulseAll(gate);return true;
            }
        }
        internal HidFeatureWork Take()
        {
            lock(gate)
            {
                while(!retired&&phase!=1)Monitor.Wait(gate);
                if(retired)return null;
                phase=2;return active;
            }
        }
        internal bool Finish(HidFeatureWork work)
        {
            lock(gate)
            {
                if(active!=work||phase!=2)return false;
                phase=3;
                if(draining&&terminal!=null){active=terminal;terminal=null;phase=1;Monitor.PulseAll(gate);return false;}
                if(draining)retired=true;return !retired;
            }
        }
        internal bool Accept(HidFeatureWork work)
        {
            lock(gate)
            {
                if(retired||active!=work||phase!=3)return false;
                active=null;phase=0;return true;
            }
        }
        internal bool Retire()
        {
            lock(gate)
            {
                if(retired)return false;
                retired=true;Monitor.PulseAll(gate);return true;
            }
        }
        internal bool CloseWith(HidFeatureWork last)
        {
            if(last==null||!last.Shutdown)throw new ArgumentException("Terminal command must invalidate the host session");
            lock(gate)
            {
                if(retired||draining)return false;draining=true;
                if(phase==2)terminal=last;
                else {active=last;phase=1;}
                Monitor.PulseAll(gate);return true;
            }
        }
        internal void Drain()
        {
            lock(gate)
            {
                draining=true;
                if(phase==0||phase==3)retired=true;
                Monitor.PulseAll(gate);
            }
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace MedvedControl.EventProtocol
{
    // Used only during pair setup. The stamp belongs to a confirmed KD reply.
    internal sealed class PairPhaseSample
    {
        private uint phase, epoch;
        private readonly byte kdProfile, numProfile;
        private byte speed, side, profile;
        private long capturedAt;

        internal PairPhaseSample(byte kdProfile,byte numProfile)
        {
            if(kdProfile>2 || numProfile>2)throw new ArgumentOutOfRangeException();
            this.kdProfile=kdProfile;this.numProfile=numProfile;
        }

        internal void Capture(byte[] state,long timestamp)
        {
            phase=Wire.U32(state,8);
            epoch=Wire.U32(state,4);
            profile=state[16];speed=state[18];side=state[20];
            capturedAt=timestamp;
        }

        internal static uint Advance(uint phase,byte speed,long elapsedMilliseconds)
        {
            // Both firmware clocks accumulate scene ticks at master speed / 8.
            return unchecked(phase+(uint)(((ulong)elapsedMilliseconds*speed)/8));
        }

        internal void Apply(byte[] command)
        {
            if(capturedAt==0 || speed<1 || speed>6 || (command[0]!=1 && command[0]!=2) ||
                profile!=kdProfile || command[2]!=side || command[3]!=numProfile || Wire.U32(command,4)!=epoch || epoch==0)
                throw new InvalidDataException("Фаза KD87A не подтверждена для этого сеанса подсветки.");
            long ticks=Stopwatch.GetTimestamp()-capturedAt;
            long elapsed=(long)(Math.Max(0,ticks)*(1000.0/Stopwatch.Frequency));
            Wire.Put(command,8,Advance(phase,speed,elapsed));
        }
    }

    internal sealed class KdLayerException : IOException
    {
        internal byte Status {get;private set;}
        internal KdLayerException(byte status)
            :base("KD отклонила команду слоёв RGB (код "+status+")."){Status=status;}
    }

    internal sealed class KdLayerTransportException : IOException
    {
        internal KdLayerTransportException(string reason):base(reason){}
    }

    internal sealed partial class EventController
    {
        internal const byte KdLayerOperation=47;
        private sealed partial class Link
        {
            internal bool KdGms,LayerProbePending,LayersV3;
            internal Task LayerRetry;
            internal int LayerRetryDelay;
            internal TaskCompletionSource<byte[]> LayerExchange;
            internal PairPhaseSample LayerPhaseSample;
        }

        internal static bool ValidKdLayerBody(byte[] b,int at,int length)
        {
            if(b==null||at<0||length<2||at>b.Length-length||b[at]>7||b[at+1]!=1||
                length!=(b[at]==7?24:20))return false;
            if(b[at]!=0)return (b[at+2]==1||b[at+2]==2)&&b[at+3]<3&&Wire.U32(b,at+4)!=0;
            for(int i=at+2;i<at+length;i++)if(b[i]!=0)return false;
            return true;
        }

        internal bool RgbLayersV3Supported(string path)
        {
            Link l;
            return links.TryGetValue(path,out l)&&l.Known&&l.Error==null&&l.LayersV3;
        }

        internal bool RgbKdGms(string path)
        {Link l;return links.TryGetValue(path,out l)&&l.KdGms;}

        internal bool RgbLayersPending(string path)
        {Link l;return links.TryGetValue(path,out l)&&l.Target==1&&l.StockTransport&&l.Error==null&&(!l.Known||l.LayerProbePending);}

        internal byte[] ConfirmedLayerProfile(string path,uint connection,byte profile,uint revision)
        {
            Link l;
            if(profile>=ProfilePolicy.Count||revision==0||!RgbLayersV3Supported(path)||
                !links.TryGetValue(path,out l)||connection!=l.Connection||l.Profiles==null||
                l.Profiles.ObjectRevisions[profile]!=revision||l.RgbConfirmedRevision[profile]!=revision)return null;
            byte[] data=l.RgbConfirmed[profile];
            return data==null?null:(byte[])data.Clone();
        }

        // The serialized transport calls this on its UI context. A busy probe
        // yields the mailbox to ordinary commands until its single delayed retry.
        private bool NextKdLayerProbe(string id,Link l)
        {
            if(!l.LayerProbePending||l.LayerRetry!=null||!CanReserveLegacyBoot(id)||!Ready(id))return false;
            byte[] body=new byte[20];body[1]=1;
            Send(id,l,KdLayerOperation,0,body);
            return true;
        }

        private async void RetryKdLayerProbe(string id,Link l)
        {
            Task delay=Task.Delay(l.LayerRetryDelay);l.LayerRetry=delay;
            l.LayerRetryDelay=Math.Min(2000,l.LayerRetryDelay*2);
            await delay;
            Link current;
            if(stopped||!links.TryGetValue(id,out current)||current!=l||l.LayerRetry!=delay)return;
            l.LayerRetry=null;
            if(l.LayerProbePending&&l.Known&&l.Error==null)Next(id,l);
        }

        internal Task<byte[]> TryKdLayerLink(string path,uint connection,byte[] body,PairPhaseSample phase=null)
        {
            if(!ValidKdLayerBody(body,0,body==null?0:body.Length))throw new ArgumentException("Неверная команда слоёв KD.");
            Link l;
            if(!links.TryGetValue(path,out l)||l.Connection!=connection||!RgbLayersV3Supported(path))
                throw new IOException("KD не подтвердила поддержку слоёв RGB в этом подключении.");
            if(!Ready(path)||!CanReserveLegacyBoot(path)||l.KeyRemap!=null||l.Pending!=0||l.LayerExchange!=null)return null;
            var completion=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            l.LayerExchange=completion;l.LayerPhaseSample=phase;Send(path,l,KdLayerOperation,0,body);
            return completion.Task;
        }

        internal Task PendingKdPairExchange(string path)
        {
            Link link;
            return links.TryGetValue(path,out link) && link.LayerExchange!=null ? link.LayerExchange.Task : null;
        }

        internal bool IsCurrentKdPairExchange(string path,uint connection,uint sequence)
        {
            Link l;
            return links.TryGetValue(path,out l)&&l.Connection==connection&&l.LayerExchange!=null&&
                l.Waiting!=null&&l.Waiting[5]==KdLayerOperation&&Wire.U32(l.Waiting,8)==sequence;
        }

        private static void FailKdLayer(Link l,string reason)
        {
            var task=l.LayerExchange;l.LayerExchange=null;l.LayerPhaseSample=null;l.LayerProbePending=false;l.LayerRetry=null;
            if(task!=null)task.TrySetException(new KdLayerTransportException(reason));
        }

        private static bool ValidLayerState(byte[] packet)
        {
            return packet[7]==25&&packet[29]==0x47&&packet[30]==0x4c&&packet[31]==3&&
                packet[32]==0x3f&&packet[50]==KdRgbLayout.Count;
        }

        private void ReplyKdLayer(string path,Link l,byte[] request,byte[] packet,long phaseTimestamp)
        {
            byte cmd=request[28],status=packet[28];
            var task=l.LayerExchange;l.LayerExchange=null;l.Waiting=null;
            var phase=l.LayerPhaseSample;l.LayerPhaseSample=null;
            if(task==null){
                if(status==4&&(packet[7]==1||packet[7]==25))RetryKdLayerProbe(path,l);
                else{l.LayerProbePending=false;l.LayersV3=status==0&&ValidLayerState(packet);}
            }else if(status!=0)task.TrySetException(new KdLayerException(status));
            else{
                bool valid=packet[7]==25;
                if(valid&&cmd==3)valid=Wire.U32(packet,29)==Wire.U32(request,36)&&packet[37]<KdRgbLayout.Count&&
                    packet[38]<=5&&(packet[39]|packet[40]<<8)<36000;
                else if(valid){
                    bool duplicate=cmd==4;
                    if(duplicate)for(int i=29;i<53;i++)if(packet[i]!=0){duplicate=false;break;}
                    valid=duplicate||ValidLayerState(packet)&&packet[45]<3&&packet[46]<=5&&packet[47]>=1&&
                        packet[47]<=6&&packet[48]<=1&&packet[49]<=2&&
                        (cmd==0||(cmd==5?Wire.U32(packet,33)==0&&packet[49]==0:
                          Wire.U32(packet,33)==Wire.U32(request,32)&&packet[45]==request[31]&&packet[49]==request[30]));
                }
                if(valid){
                    byte[] data=new byte[24];Array.Copy(packet,29,data,0,data.Length);
                    if(phase!=null && (cmd==1 || cmd==2))phase.Capture(data,phaseTimestamp);
                    task.TrySetResult(data);
                }else task.TrySetException(new IOException("KD вернула неполный или несогласованный ответ слоёв RGB."));
            }
            Next(path,l);
        }
    }
}

// Fresh event-only protocol coordinator. No device handle, timer or user-profile storage.
using System;
using System.Collections.Generic;
namespace MedvedControl.EventProtocol
{
    internal static class ProfilePolicy { internal const int Count=3; internal const int Mask=(1<<Count)-1; }
    internal static class Wire
    {
        internal static uint U32(byte[] b,int at) { return (uint)b[at]|((uint)b[at+1]<<8)|((uint)b[at+2]<<16)|((uint)b[at+3]<<24); }
        internal static ulong U64(byte[] b,int at) { return U32(b,at)|((ulong)U32(b,at+4)<<32); }
        internal static void Put(byte[] b,int at,uint value) { for(int i=0;i<4;i++)b[at+i]=(byte)(value>>(8*i)); }
        internal static uint Crc(byte[] b,int length){return Crc(b,0,length);}
        internal static uint Crc(byte[] b,int offset,int length) { uint crc=0xffffffff;for(int i=offset;i<offset+length;i++){crc^=b[i];for(int bit=0;bit<8;bit++)crc=(crc>>1)^((0u-(crc&1u))&0xedb88320u);}return ~crc; }
        internal static byte[] Packet(byte op,byte target,uint sequence,ulong boot,uint generation,uint transaction,byte[] payload)
        {
            if(payload==null||payload.Length>32||target<1||target>2)throw new ArgumentException("Invalid packet");
            byte[] b=new byte[64];b[0]=77;b[1]=86;b[2]=69;b[3]=50;b[4]=2;b[5]=op;b[6]=target;b[7]=(byte)payload.Length;
            Put(b,8,sequence);Put(b,12,(uint)boot);Put(b,16,(uint)(boot>>32));Put(b,20,generation);Put(b,24,transaction);Array.Copy(payload,0,b,28,payload.Length);Put(b,60,Crc(b,60));return b;
        }
        internal static bool Valid(byte[] b)
        {
            if(b==null||b.Length!=64||b[0]!=77||b[1]!=86||b[2]!=69||b[3]!=50||b[4]!=2||b[7]>32||Crc(b,60)!=U32(b,60))return false;
            for(int i=28+b[7];i<60;i++)if(b[i]!=0)return false;return true;
        }
    }
    internal sealed class SettingsPlan
    {
        internal readonly byte[][] Profiles;
        internal readonly byte Selected;
        internal readonly bool Enabled;
        internal readonly byte Target;
        internal readonly uint BoardMapId;
        internal bool ReactivePatternsRequired
        {get{foreach(byte[] profile in Profiles)if(profile.Length!=0&&profile[0]==2)for(int at=12;at<profile.Length;at+=24)if((profile[at]&0x60)!=0)return true;return false;}}
        internal SettingsPlan(byte target,uint boardMapId,byte[][] profiles,byte selected,bool enabled)
        {
            if(target<1||target>2||boardMapId==0)throw new ArgumentException("Explicit target and registered board map required");
            if(profiles==null||profiles.Length!=ProfilePolicy.Count||selected>=ProfilePolicy.Count)throw new ArgumentException("Three RGB profiles required");
            Target=target;BoardMapId=boardMapId;
            Profiles=new byte[ProfilePolicy.Count][];for(int i=0;i<ProfilePolicy.Count;i++){if(profiles[i]==null)throw new ArgumentException("Missing profile");Profiles[i]=(byte[])profiles[i].Clone();}Selected=selected;Enabled=enabled;
        }
    }
    internal sealed partial class EventController
    {
        private sealed partial class Link
        {
            internal byte Target,Profile,Count;
            internal ushort InfoEffects;
            internal DeviceCapabilities Capabilities;
            internal ulong Boot;
            internal uint Generation,Sequence,Transaction,Orphan,Connection;
            internal readonly uint[] Revisions=new uint[ProfilePolicy.Count];
            internal byte[] Waiting,Blob,SaveCompletion,SaveFeatureCompletion;
            internal bool SavePending;
            internal SettingsPlan Desired;
            internal int Pending=ProfilePolicy.Mask,Offset;
            internal bool Known,StockTransport,InitialRgbReadComplete,InitialRgbReadLost,InitialKdOpenFailed;
            internal string Error;
        }
        private readonly Dictionary<string,Link> links=new Dictionary<string,Link>(StringComparer.OrdinalIgnoreCase);
        private readonly Action<string,uint,byte[]> send;
        private uint nextConnection;
        private bool stopped;
        private bool kdFirmwareMaintenance;
        internal int Sent { get; private set; }
        internal Action<string,int,Func<bool>> ScheduleRgbReceiptDeadline;
        internal EventController(Action<string,uint,byte[]> sendPacket) { if(sendPacket==null)throw new ArgumentNullException("sendPacket");send=sendPacket; }
        internal uint Connection(string id) { Link l;return links.TryGetValue(id,out l)?l.Connection:0; }
        internal bool Ready(string id) { Link l;return links.TryGetValue(id,out l)&&(!kdFirmwareMaintenance||l.Target!=1)&&l.BootMode==0&&l.FirmwareRead==null&&l.AssetClear==null&&l.Media==null&&l.DisplayResources==null&&!l.AssetClearFailed&&l.Known&&l.Capabilities!=null&&l.Error==null; }
        internal string Error(string id) { Link l;return links.TryGetValue(id,out l)?l.Error:"Disconnected"; }
        internal bool InitialKdReadLost(string id)
        { Link l;return links.TryGetValue(id,out l)&&l.InitialRgbReadLost&&l.Error!=null&&!l.Known; }
        internal bool InitialKdOpenFailed(string id)
        { Link l;return links.TryGetValue(id,out l)&&l.InitialKdOpenFailed; }
        private void Send(string id,Link l,byte op,uint tx,byte[] body,byte[] themeWindow=null)
        {
            if(stopped||(l.KeyRemap!=null&&op!=11&&(op<16||op>20)&&op!=41&&op!=43&&
                op!=CalculatorProtocol.Operation&&op!=GameUploadProtocol.Operation&&op!=8)||(l.DisplayResources!=null&&op!=l.DisplayResources.Operation&&op!=8)||(l.Media!=null&&op!=34&&op!=8)||(l.AssetClearFailed&&op!=8)||(l.AssetClear!=null&&op!=32&&op!=8)||(l.BootMode!=0&&op!=29)||(l.FirmwareRead!=null&&op!=30&&op!=31&&op!=8))return;
            if(op!=1&&l.Sequence==uint.MaxValue){l.Error="Sequence exhausted; new confirmed device epoch required";if(l.BootMode!=0){l.BootMode=0;l.BootError=l.Error;}l.Waiting=null;l.Known=false;CancelRgbWork(l);CancelFnWork(l);CancelMacroWork(l);CancelClockWork(l);CancelFlashWork(l);CancelLightingWork(l);CancelFirmwareWork(l,l.Error);CancelAssetWork(l,l.Error);CancelMediaWork(l,l.Error);CancelKeyRemap(l,l.Error);CancelDisplayResources(l,l.Error);CancelKdFlashIdentity(l,l.Error);return;}
            uint seq=op==1?0:++l.Sequence;
            l.SavePending=false;l.SaveCompletion=null;l.SaveFeatureCompletion=null;
            l.Waiting=Wire.Packet(op,l.Target,seq,op==1?0:l.Boot,op==1?0:l.Generation,tx,body);Sent++;
            try {
                byte[] transportPacket;
                if(themeWindow==null)transportPacket=(byte[])l.Waiting.Clone();
                else{
                    // Keep Waiting as the exact MVE2 request. The host-only
                    // suffix is expanded to SET reports by the stock worker.
                    transportPacket=new byte[l.Waiting.Length+themeWindow.Length];
                    Buffer.BlockCopy(l.Waiting,0,transportPacket,0,l.Waiting.Length);
                    Buffer.BlockCopy(themeWindow,0,transportPacket,l.Waiting.Length,themeWindow.Length);
                }
                send(id,l.Connection,transportPacket);
            }
            catch(Exception ex) { l.Waiting=null;l.Known=false;CancelRgbWork(l);CancelFnWork(l);CancelMacroWork(l);CancelClockWork(l);CancelFlashWork(l);CancelLightingWork(l);l.Error="Transport: "+ex.Message;if(l.BootMode!=0){l.BootMode=0;l.BootError=l.Error;}CancelFirmwareWork(l,l.Error);CancelAssetWork(l,l.Error);CancelMediaWork(l,l.Error);CancelKeyRemap(l,l.Error);CancelDisplayResources(l,l.Error);CancelKdFlashIdentity(l,l.Error); }
        }
        internal void Arrived(string id,byte target,SettingsPlan desired,bool stockTransport=false,bool kdGms=false)
        {
            if(stopped)return;
            Link existing;
            if(links.TryGetValue(id,out existing)){if(existing.Target!=target)throw new InvalidOperationException("Endpoint identity cannot change target without removal");return;}
            if(string.IsNullOrEmpty(id)||target<1||target>2||(stockTransport&&target!=1)||(desired!=null&&desired.Target!=target))throw new ArgumentException("Verified endpoint and target-specific settings required");
            if(nextConnection==uint.MaxValue)throw new InvalidOperationException("Connection identifiers exhausted");
            // Stock-derived KD restores its own durable profiles. Only SaveAllRgb
            // queues an RGB write on this transport.
            if(stockTransport)desired=null;
            Link l=new Link{Target=target,StockTransport=stockTransport,KdGms=target==1&&stockTransport&&kdGms,Desired=desired==null?null:new SettingsPlan(desired.Target,desired.BoardMapId,desired.Profiles,desired.Selected,desired.Enabled),Pending=desired==null?0:ProfilePolicy.Mask,Connection=++nextConnection};links.Add(id,l);Send(id,l,1,0,new byte[0]);
        }
        internal void Removed(string id) { Link l;links.TryGetValue(id,out l);links.Remove(id);if(l!=null){CancelProfileWork(l,"disconnected");CompleteRgbLevels(l,"disconnected",0);CompleteRgbSelection(l,false);CancelFirmwareWork(l,"KD отключён во время чтения кода.");CancelAssetWork(l,"KD отключён во время очистки внешней памяти.");CancelMediaWork(l,"KD отключён.");CancelKeyRemap(l,"KD отключён.");CancelDisplayResources(l,"KD отключён.");CancelKdFlashIdentity(l,"KD отключён.");} }
        internal void SettingsChanged(string id,SettingsPlan desired,byte profile)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.StockTransport)return;
            if(desired==null||profile>=ProfilePolicy.Count||desired.Target!=l.Target)throw new ArgumentException("Invalid settings event or target");
            l.Desired=new SettingsPlan(desired.Target,desired.BoardMapId,desired.Profiles,desired.Selected,desired.Enabled);l.Pending|=1<<profile;l.Pending|=1<<desired.Selected;l.Error=null;
            if(l.Waiting!=null)return;
            if(!l.Known)Send(id,l,1,0,new byte[0]);else Next(id,l);
        }
        internal void CommandFailed(string id,uint connection,uint sequence,string reason)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||l.Waiting==null||Wire.U32(l.Waiting,8)!=sequence)return;
            // A missing optional map feature must not invalidate HELLO or BOOT.
            if(FailKeyRemap(l,reason))return;
            if(l.Waiting[5]==KdLayerOperation){l.Waiting=null;FailKdLayer(l,reason);Next(id,l);return;}
            if(FailKdFlashIdentity(l,reason)){Next(id,l);return;}
            l.Error=reason;l.Waiting=null;l.Known=false;l.SavePending=false;l.SaveCompletion=null;l.SaveFeatureCompletion=null; // No timed retransmission or state polling.
            if(l.BootMode!=0){l.BootMode=0;l.BootError=reason;}
            CancelRgbWork(l);CancelFnWork(l);
            CancelMacroWork(l);
            CancelClockWork(l);CancelFlashWork(l);CancelLightingWork(l);CancelFirmwareWork(l,reason);CancelAssetWork(l,reason);CancelMediaWork(l,reason);CancelKeyRemap(l,reason);CancelDisplayResources(l,reason);
        }
        internal static bool Fits(byte[] b,byte count,uint effects,bool reactivePatterns=false,bool layersV3=false)
        {
            if(b==null||count==0||b.Length!=8+count*24||b[1]!=count||b[2]<1||b[2]>6||b[3]>5)return false;
            bool extended=b[0]==3&&layersV3;
            if(!extended&&b[0]!=2)return false;
            int activeReactionMode=-1;
            for(int i=8;i<b.Length;i+=24){
                int mode=b[i+4]>>5;
                if(b[i]>=9||(effects&(1<<b[i]))==0||b[i+1]>5||b[i+2]<1||b[i+2]>6||(b[i]==2&&(b[i+3]&1)!=0))return false;
                if(extended){
                    int overlaySpeed=(b[i+5]>>3)&7;
                    if(mode>5||((b[i+3]>>2)&7)>5||(b[i+5]&0xc0)!=0x80||
                        (b[i+5]&7)>5||overlaySpeed<1||overlaySpeed>6)return false;
                }else if(b[i+3]>3||mode>2||!reactivePatterns&&mode!=0||b[i+5]>5||
                    b[i+21]!=0||b[i+22]!=0||b[i+23]!=0)return false;
                if((b[i+4]&9)==9){
                    if(activeReactionMode>=0&&activeReactionMode!=mode)return false;
                    activeReactionMode=mode;
                }
            }
            return true;
        }
        private void Next(string id,Link l)
        {
            if(stopped||l.KeyRemap!=null||l.Waiting!=null||l.BootMode!=0||l.FirmwareRead!=null||l.AssetClear!=null||l.Media!=null||l.DisplayResources!=null||l.AssetClearFailed)return;
            if(kdFirmwareMaintenance&&l.Target==1&&l.Blob==null&&!l.FnActive&&l.MacroActive==null&&!l.SavePending){CancelQueuedRgbSelection(l);return;}
            if(NextKdLayerProbe(id,l))return;
            if(!l.StockTransport&&NextAppVersion(id,l))return;
            if(NextRgbSelection(id,l))return;
            if(NextProfiles(id,l))return;
            if(NextIndicators(id,l))return;
            if(NextLighting(id,l))return;
            if(!l.StockTransport&&NextClock(id,l))return;
            if(NextNum(id,l))return;
            if(NextFlash(id,l))return;
            if(l.Pending==0){if(NextProfileObject(id,l))return;if(!HasProfiles(l))l.InitialRgbReadComplete=true;NextFn(id,l);return;}
            if(!PlanFits(l)){
                l.Pending=0;
                if(l.StockTransport&&HasProfiles(l))l.RgbSaveFailure="invalid_request";
                else l.Error="RGB capacity or registered LED map not supported";
                NextFn(id,l);return;
            }
            if(l.Transaction==uint.MaxValue){l.Error="Transaction id exhausted";return;}
            int profile=0;while((l.Pending&(1<<profile))==0)profile++;
            l.Pending&=~(1<<profile);l.Profile=(byte)profile;l.RgbCommitBase=l.Revisions[profile];l.RgbMap=l.Desired.BoardMapId;l.RgbConfirmed[profile]=null;l.RgbConfirmedRevision[profile]=0;l.Blob=(byte[])l.Desired.Profiles[profile].Clone();l.Offset=0;l.Transaction++;
            byte[] body=new byte[12];body[0]=(byte)profile;body[1]=(byte)(HasProfiles(l)?0:profile==l.Desired.Selected?(l.Desired.Enabled?3:1):0);body[2]=(byte)l.Blob.Length;body[3]=(byte)(l.Blob.Length>>8);Wire.Put(body,4,Wire.Crc(l.Blob,l.Blob.Length));Wire.Put(body,8,l.RgbCommitBase);
            Send(id,l,2,l.Transaction,body);
        }
        private static bool PlanFits(Link l)
        {
            DeviceCapabilities caps=l.Capabilities;
            if(l.Desired==null||caps==null||!caps.KnownRgbLayout(l.Desired.BoardMapId)||caps.Target!=l.Desired.Target||caps.RgbSlots!=l.Count||caps.Effects!=l.InfoEffects)return false;
            for(int i=0;i<ProfilePolicy.Count;i++)if(!Fits(l.Desired.Profiles[i],l.Count,caps.Effects,caps.ReactivePatterns,l.LayersV3))return false;
            return true;
        }
        private void Chunk(string id,Link l)
        {
            if(l.Offset==l.Blob.Length){Send(id,l,4,l.Transaction,new byte[0]);return;}
            int count=Math.Min(30,l.Blob.Length-l.Offset);byte[] body=new byte[count+2];body[0]=(byte)l.Offset;body[1]=(byte)(l.Offset>>8);Array.Copy(l.Blob,l.Offset,body,2,count);Send(id,l,3,l.Transaction,body);
        }
        private static bool SameSaveCompletion(byte[] first,byte[] second)
        {
            if(first==null||second==null||first.Length!=second.Length)return false;
            for(int i=0;i<first.Length;i++)if(first[i]!=second[i])return false;
            return true;
        }
        // BEGIN and CHUNK have only a feature receipt. These writes can instead
        // complete on the interrupt endpoint after their GET.
        private static bool IsDeferredRgbWrite(byte op)
        { return op==4 || op==6 || op==7 || op==36 || op==38; }
        private bool WaitForRgbCompletion(string id,Link l,uint sequence,string error)
        {
            if(ScheduleRgbReceiptDeadline==null || !l.StockTransport || l.Target!=1 || !l.ProfileStreamReady ||
                l.ProfileStreamError!=null || l.Capabilities==null || !(l.Capabilities.DeferredSave || HasProfiles(l)))return false;
            byte[] request=l.Waiting;
            byte op=request[5];
            if(!IsDeferredRgbWrite(op))return false;
            if(l.SavePending)return true;
            uint connection=l.Connection;
            l.SavePending=true;
            ScheduleRgbReceiptDeadline(id,op==4?3000:1000,delegate{
                Link current;
                if(stopped || !links.TryGetValue(id,out current) || current!=l ||
                    current.Connection!=connection || current.Waiting!=request || !current.SavePending)return false;
                CommandFailed(id,connection,sequence,error+"; нет итогового события RGB op"+op);
                return true;
            });
            return true;
        }
        internal void FeatureResult(string id,uint connection,uint sequence,HidFeatureResult result)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||l.Waiting==null||Wire.U32(l.Waiting,8)!=sequence)return;
            if(l.Target==1&&l.Waiting[5]==32&&result.DiagnosticResponse!=null)
                l.AssetClearResponse=result.DiagnosticResponse;
            // The transport invokes this only after Accept releases its one-
            // command mailbox. A trusted early event can now complete safely.
            if(result.Error!=null){
                if(RetryInterruptedKdRead(id,l,sequence,result))return;
                if((result.KdGetInterrupted||result.KdHandshakeOpenFailed)&&l.StockTransport&&!l.InitialRgbReadComplete&&!kdFirmwareMaintenance&&
                    l.BootMode==0&&l.Desired==null&&l.Blob==null&&l.Pending==0&&l.RgbRead==null&&!l.SavePending&&
                    l.RgbSelectCompletion==null&&l.ProfileControlsCompletion==null&&!l.RgbSaveRefresh){
                    // Only the initial identification, subscriptions and passive profile reads may reopen.
                    byte op=l.Waiting[5];
                    l.InitialKdOpenFailed=result.KdHandshakeOpenFailed&&(op==1||op==10);
                    l.InitialRgbReadLost=op==1||op==10||op==26||op==37||op==41||op==42||
                        op==5&&ProfileReadInFlight(l);
                }
                if(l.Waiting[5]==GameUploadProtocol.Operation&&
                    (result.ReceiptUnavailable||result.RetryableFramingFailure||result.EarlierReply)&&
                    FailKeyRemap(l,result.Error,true))return;
                if(l.SaveCompletion!=null&&(result.RetryableFramingFailure||result.ReceiptUnavailable||result.EarlierReply)){
                    byte[] completed=l.SaveCompletion;l.SaveCompletion=null;l.SavePending=true;Reply(id,connection,completed);return;
                }
                if(result.EmptyStockReport && WaitForRgbCompletion(id,l,sequence,result.Error))return;
                if((result.RetryableFramingFailure||result.ReceiptUnavailable||result.EarlierReply)&&
                    l.StockTransport&&l.Capabilities!=null&&l.Capabilities.StoreThemeRecovery&&
                    l.DisplayResources!=null&&l.DisplayStreamReady&&
                    l.Waiting[5]==HidServiceContract.StoreThemeOperation&&HidFeatureWork.IsThemeWindowAction(l.Waiting[29])){
                    // The final interrupt receipt may arrive after unreadable
                    // GETs. Keep this exact command until the caller's existing
                    // window deadline; SaveNotification still checks operation,
                    // sequence, transaction, target, epoch, generation and CRC.
                    // No SET, staging fragment or mutating command is replayed.
                    l.DisplayResources.ReceiptError=result.Error;l.SavePending=true;return;
                }
                CommandFailed(id,connection,sequence,result.Error);return;
            }
            byte[] packet=result.Packet;
            if(l.SaveCompletion!=null&&packet[28]!=10){
                if(!SameSaveCompletion(l.SaveCompletion,packet)){CommandFailed(id,connection,sequence,"Conflicting save completion and feature reply");return;}
                byte[] completed=l.SaveCompletion;l.SaveCompletion=null;l.SavePending=true;Reply(id,connection,completed);return;
            }
            if(!l.SavePending&&l.Waiting[5]==HidServiceContract.StoreThemeOperation&&
                l.Waiting[29]==HidFeatureWork.ThemeWindowRaw&&packet[28]==0){
                // A cached final GET may overtake its interrupt completion.
                // Keep raw-window success dependent on that matching event.
                l.SaveFeatureCompletion=(byte[])packet.Clone();return;
            }
            Reply(id,connection,packet,result.KdPhaseTimestamp);
        }
        internal void Reply(string id,uint connection,byte[] packet,long phaseTimestamp=0)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||l.Waiting==null||!Wire.Valid(packet))return;
            byte[] request=l.Waiting;byte op=request[5];
            if(packet[5]!=(op|128)||packet[6]!=l.Target||Wire.U32(packet,8)!=Wire.U32(request,8)||Wire.U32(packet,24)!=Wire.U32(request,24)||packet[7]<1)return;
            if(op!=1&&(Wire.U64(packet,12)!=l.Boot||Wire.U32(packet,20)!=l.Generation))return;
            if(packet[28]==10&&l.Capabilities!=null&&(l.Capabilities.DeferredSave||HasProfiles(l)||HasDisplayResources(l))&&(op==4||op==6||op==7||op==18||op==27||op==36||op==38||op==39||(op==HidServiceContract.StoreThemeOperation&&l.Capabilities.StoreTheme)||(op==34&&HasMedia(l))||(l.Capabilities.MacroSchema==3&&(op==12||op==16||op==17||op==19)))){
                if(packet[7]!=1){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid pending receipt");return;}
                string streamError=l.StockTransport?l.ProfileStreamError:l.LightingEventError??l.ProfileStreamError;
                if(HasProfiles(l)&&!l.ProfileStreamReady)streamError=streamError??"RGB event reader unavailable";
                if(streamError!=null){CommandFailed(id,connection,Wire.U32(request,8),"Save completion stream unavailable: "+streamError);return;}
                l.SavePending=true;
                if(l.SaveCompletion!=null){byte[] completed=l.SaveCompletion;l.SaveCompletion=null;Reply(id,connection,completed);}
                return; // Event-driven completion; no timer, polling or retransmission.
            }
            bool wasPending=l.SavePending;
            l.SavePending=false;l.SaveCompletion=null;l.SaveFeatureCompletion=null;
            if(op==KdLayerOperation){ReplyKdLayer(id,l,request,packet,phaseTimestamp);return;}
            if(ReplyKdFlashIdentity(id,l,request,packet))return;
            if(ReplyBoot(id,l,request,packet))return;
            if(ReplyFirmware(id,l,request,packet))return;
            if(ReplyAssetClear(id,l,request,packet))return;
            if(ReplyMedia(id,l,request,packet))return;
            if(ReplyDisplayResources(id,l,request,packet,wasPending))return;
            if(ReplyKeyRemap(l,request,packet))return;
            if(ReplyIndicators(id,l,request,packet))return;
            if(ReplyRgbLevels(id,l,request,packet)||ReplyProfiles(id,l,request,packet)||ReplyProfileObject(id,l,request,packet))return;
            if(packet[28]!=0){
                // Older KD firmware rejects the optional op11 selector with FORMAT or UNSUPPORTED.
                if(op==11&&request[7]==1&&request[28]==1&&l.FnKnown&&packet[7]==1&&(packet[28]==1||packet[28]==5)){
                    l.FnExtendedKnown=true;l.Waiting=null;Next(id,l);return;
                }
                                // BEGIN rejection owns no transaction; a deferred COMMIT has
                // already released its transaction before its final receipt.
                if(HasProfiles(l)&&(packet[28]==4||packet[28]==5||packet[28]==8)&&(op==2||op==4&&wasPending)&&packet[7]==1){
                    l.RgbSaveFailure=packet[28]==8?"conflict":"busy";l.Waiting=null;l.Pending=0;l.Blob=null;l.RgbRead=null;l.SavePending=false;Next(id,l);return;
                }
                string reason=l.StockTransport&&packet[28]==4?"fn_device_busy":"Device rejected command: "+packet[28];
                CommandFailed(id,l.Connection,Wire.U32(request,8),reason);return;
            }
            if(ReplyAppVersion(id,l,request,packet)||ReplyNum(id,l,request,packet)||ReplyRgbRead(id,l,request,packet)||ReplyLighting(id,l,request,packet)||ReplyFlash(id,l,request,packet)||ReplyClock(id,l,request,packet)||ReplyMacro(id,l,request,packet)||ReplyFn(id,l,request,packet))return;
            if(op==1)
            {
                if(packet[7]!=32||Wire.U64(packet,12)==0||Wire.U32(packet,20)==0||packet[33]==0||packet[33]>102){CommandFailed(id,l.Connection,0,"Invalid capabilities");return;}
                l.Count=packet[33];l.InfoEffects=(ushort)(packet[34]|packet[35]<<8);
                l.LayersV3=false;l.LayerProbePending=false;l.LayerRetry=null;l.LayerRetryDelay=80;
                if(l.StockTransport&&!l.RgbSaveRefresh){l.Desired=null;l.Pending=0;}
                else if(l.Boot!=Wire.U64(packet,12)||l.Generation!=Wire.U32(packet,20))l.Pending=l.Desired==null?0:ProfilePolicy.Mask;
                CancelRgbWork(l);
                InvalidateFn(l);
                InvalidateMacro(l);
                DiscoveredClock(l);l.NumConfirmed=false;l.NumHostState=0;l.NumPending=numObservations.ContainsKey(id);
                l.Boot=Wire.U64(packet,12);l.Generation=Wire.U32(packet,20);l.Sequence=Wire.U32(packet,48);l.Orphan=Wire.U32(packet,52);l.Transaction=Math.Max(l.Transaction,l.Orphan);
                for(int i=0;i<ProfilePolicy.Count;i++)l.Revisions[i]=Wire.U32(packet,36+i*4);
                l.InfoMasterBrightness=packet[56];l.InfoMasterSpeed=packet[57];l.InfoMasterSchema=packet[58];
                l.MasterBrightness=l.MasterSpeed=-1;l.MasterRevision=0;
                l.Known=false;l.Capabilities=null;l.Waiting=null;
                Send(id,l,10,0,new byte[0]);return;
            }
            if(op==10)
            {
                DeviceCapabilities caps;
                if(!DeviceCapabilities.TryRead(request,packet,out caps)){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid capability response");return;}
                if(l.StockTransport&&(caps.FnSchema!=1||caps.KeyAddressSchema!=1||caps.KeySlots!=88||
                    caps.MaxFnBytes<184||(caps.Features&68u)!=68u)){
                    CommandFailed(id,l.Connection,Wire.U32(request,8),"KD stock Fn capability not confirmed");return;
                }
                l.Capabilities=caps;l.AppVersionPending=applicationVersion!=null&&l.Target==1;l.AppVersionConfirmed=false;DiscoveredLighting(l);DiscoveredProfiles(l);
                l.LayerProbePending=l.Target==1&&l.StockTransport&&caps.KnownRgbLayout(KdRgbLayout.Id)&&caps.RgbSlots==KdRgbLayout.Count&&caps.PersistentRgb;
                if(!caps.ProfileControls&&(caps.Features&0x8000u)!=0&&l.InfoMasterSchema==1&&l.InfoMasterBrightness<=5&&l.InfoMasterSpeed>=1&&l.InfoMasterSpeed<=6){
                    l.MasterBrightness=l.InfoMasterBrightness;l.MasterSpeed=l.InfoMasterSpeed;
                }
                l.Waiting=null;
                Discovered(id,l);return;
            }
            if(op==4)
            {
                if(!RgbCommitReceipt.Valid(packet,l.Profile,l.RgbCommitBase,Wire.Crc(l.Blob,l.Blob.Length),l.Capabilities!=null&&l.Capabilities.PersistentRgb)){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid apply receipt");return;}
                if(l.Capabilities!=null&&l.Capabilities.PersistentRgb){
                    RgbReadback read;
                    if(!RgbReadback.TryCreate(l.Profile,l.Blob,l.RgbCommitBase,request,packet,out read,l.LayersV3)){
                        CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid durable RGB readback start");return;
                    }
                    l.RgbRead=read;l.Revisions[l.Profile]=Math.Max(l.Revisions[l.Profile],l.RgbCommitBase+1);l.Waiting=null;ReadRgb(id,l);return;
                }
                // RAM-only algorithm endpoints cannot produce a saved-profile confirmation.
                l.Revisions[l.Profile]++;l.Waiting=null;l.Blob=null;Next(id,l);return;
            }
            if(op==6&&l.RgbSelectCompletion!=null)
            {
                if(packet[7]!=5||packet[32]!=request[28]){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid RGB profile selection receipt");return;}
                l.Waiting=null;l.LightingRead=HasLighting(l);CompleteRgbSelection(l,true);Next(id,l);return;
            }
            if(packet[7]!=5&&!(op==9&&packet[7]==1)){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid ACK length");return;}
            l.Waiting=null;
            if(op==2)Chunk(id,l);
            else if(op==3){l.Offset+=request[7]-2;Chunk(id,l);}
            else if(op==9){l.Orphan=0;Next(id,l);}
        }
        internal void SaveNotification(string id,uint connection,byte[] packet)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||l.Waiting==null||
                l.Capabilities==null||!(l.Capabilities.DeferredSave||HasProfiles(l)||HasDisplayResources(l))||!Wire.Valid(packet))return;
            byte[] q=l.Waiting;byte op=q[5];
            if((op!=4&&op!=6&&op!=7&&op!=18&&op!=27&&op!=36&&op!=38&&op!=39&&!(op==HidServiceContract.StoreThemeOperation&&l.Capabilities.StoreTheme)&&!(op==34&&HasMedia(l))&&!(l.Capabilities.MacroSchema==3&&(op==12||op==16||op==17||op==19)))||packet[5]!=(op|128)||packet[6]!=l.Target||packet[7]<1||packet[28]==10||
                Wire.U32(packet,8)!=Wire.U32(q,8)||Wire.U32(packet,24)!=Wire.U32(q,24)||
                Wire.U64(packet,12)!=l.Boot||Wire.U32(packet,20)!=l.Generation)return;
            if(!l.SavePending){
                if(l.SaveFeatureCompletion!=null){
                    if(!SameSaveCompletion(l.SaveFeatureCompletion,packet)){CommandFailed(id,connection,Wire.U32(q,8),"Conflicting save completion and feature reply");return;}
                    l.SaveFeatureCompletion=null;l.SavePending=true;Reply(id,connection,packet);return;
                }
                if(l.SaveCompletion!=null)for(int i=0;i<64;i++)if(l.SaveCompletion[i]!=packet[i]){
                    CommandFailed(id,connection,Wire.U32(q,8),"Conflicting save completion");return;
                }
                l.SaveCompletion=(byte[])packet.Clone();return;
            }
            Reply(id,connection,packet);
        }
        private void Discovered(string id,Link l)
        {
            l.Known=true;l.Waiting=null;
            if(l.Orphan!=0)Send(id,l,l.StockTransport?(byte)20:(byte)9,l.Orphan,new byte[0]);else Next(id,l);
        }
        internal void SystemEndSession(bool ending,uint flags)
        {
            if(stopped||!ending)return; // Every confirmed application-session end hides host-owned LCD data.
            foreach(var l in links.Values){
                if(l.SavePending && l.Waiting!=null && IsDeferredRgbWrite(l.Waiting[5]))CancelRgbWork(l);
                FailKdLayer(l,"ПО закрыто.");
            }
            CloseHostNum();
            foreach(KeyValuePair<string,Link> entry in links)if(!entry.Value.StockTransport&&entry.Value.Boot!=0&&entry.Value.Generation!=0)Send(entry.Key,entry.Value,8,0,new byte[0]);
            stopped=true;foreach(var l in links.Values){CancelFirmwareWork(l,"ПО закрыто.");CancelAssetWork(l,"ПО закрыто.");CancelMediaWork(l,"ПО закрыто.");CancelKeyRemap(l,"ПО закрыто.");CancelDisplayResources(l,"ПО закрыто.");CancelKdFlashIdentity(l,"ПО закрыто.");}links.Clear(); // One attempt; no wait for a receipt during OS termination.
        }
        internal void ApplicationClosed() {
            if(stopped)return;
            foreach(var l in links.Values){
                if(l.SavePending && l.Waiting!=null && IsDeferredRgbWrite(l.Waiting[5]))CancelRgbWork(l);
                FailKdLayer(l,"ПО закрыто.");
            }
            CloseHostNum();
            foreach(var entry in links)if(!entry.Value.StockTransport&&entry.Value.Boot!=0&&entry.Value.Generation!=0)Send(entry.Key,entry.Value,8,0,new byte[0]);
            stopped=true;foreach(var l in links.Values){CancelFirmwareWork(l,"ПО закрыто.");CancelAssetWork(l,"ПО закрыто.");CancelMediaWork(l,"ПО закрыто.");CancelKeyRemap(l,"ПО закрыто.");CancelDisplayResources(l,"ПО закрыто.");CancelKdFlashIdentity(l,"ПО закрыто.");}links.Clear();numObservations.Clear(); // Session invalidation; autonomous RGB/Fn/macros remain.
        }
    }
}

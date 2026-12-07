using System;
using System.Collections.Generic;
namespace MedvedControl.EventProtocol
{
    internal sealed class FnBrightnessIntent
    {
        internal uint FirstSequence,LastSequence;
        internal int Shift,Low,High,MedvedLevel;
        internal bool Exhausted;
        internal int Apply(int level){return Math.Max(Low,Math.Min(High,level+Shift));}
        internal FnBrightnessIntent Then(FnBrightnessIntent next)
        {
            int low=next.Apply(Low),high=next.Apply(High);
            return new FnBrightnessIntent{FirstSequence=FirstSequence,LastSequence=next.LastSequence,
                Shift=low==high?0:Shift+next.Shift,Low=low,High=high,MedvedLevel=next.MedvedLevel,Exhausted=Exhausted||next.Exhausted};
        }
        internal static bool TryRead(byte[] p,out FnBrightnessIntent value)
        {
            value=null;
            if(!Wire.Valid(p)||p[5]!=0xe3||p[6]!=1||p[7]!=16||p[28]!=0||p[29]!=1||p[30]>1||p[31]!=0||p[43]>5)return false;
            int shift=unchecked((sbyte)p[40]),low=p[41],high=p[42];
            uint first=Wire.U32(p,32),last=Wire.U32(p,36);
            if(shift< -5||shift>5||low>high||high>5||low==high&&shift!=0||p[30]==0&&last<=first)return false;
            value=new FnBrightnessIntent{FirstSequence=first,LastSequence=last,Shift=shift,Low=low,High=high,MedvedLevel=p[43],Exhausted=p[30]!=0};return true;
        }
    }
    internal sealed class RgbProfileState
    {
        internal byte Selected,LoadedMask,EnabledMask;
        internal readonly int[] Brightness=new int[3],Speed=new int[3];
        internal readonly uint[] ObjectRevisions=new uint[3];
        internal uint Revision,EventRevision;
        internal bool Persisting;
        internal static bool TryRead(byte[] packet,out RgbProfileState state)
        {
            state=null;
            if(!Wire.Valid(packet)||packet[7]!=32||packet[28]!=0||packet[29]!=1||packet[30]>2||packet[31]>7||packet[32]>7||(packet[39]&~1)!=0)return false;
            var value=new RgbProfileState{Selected=packet[30],LoadedMask=packet[31],EnabledMask=packet[32],Persisting=(packet[39]&1)!=0,Revision=Wire.U32(packet,40),EventRevision=Wire.U32(packet,56)};
            if(value.Revision==0||value.EventRevision==0)return false;
            for(int p=0;p<3;p++){
                value.Brightness[p]=packet[33+p];value.Speed[p]=packet[36+p];value.ObjectRevisions[p]=Wire.U32(packet,44+p*4);
                if(value.Brightness[p]>5||value.Speed[p]<1||value.Speed[p]>6||(((value.LoadedMask>>p)&1)!=0)!=(value.ObjectRevisions[p]!=0))return false;
            }
            state=value;return true;
        }
        internal bool Same(RgbProfileState other)
        {
            if(other==null||Selected!=other.Selected||LoadedMask!=other.LoadedMask||EnabledMask!=other.EnabledMask||Persisting!=other.Persisting||Revision!=other.Revision||EventRevision!=other.EventRevision)return false;
            for(int p=0;p<3;p++)if(Brightness[p]!=other.Brightness[p]||Speed[p]!=other.Speed[p]||ObjectRevisions[p]!=other.ObjectRevisions[p])return false;
            return true;
        }
        internal bool[] Power {get{return new[]{(EnabledMask&1)!=0,(EnabledMask&2)!=0,(EnabledMask&4)!=0};}}
    }
    internal sealed class RgbProfileData
    {
        public uint connection,revision;public string profileEpoch;
        public byte profile;
        public int[] @object;
    }
    internal sealed class RgbProfileControls
    {
        internal readonly byte[] Brightness,Speed;
        internal readonly byte EnabledMask;
        internal RgbProfileControls(byte[] brightness,byte[] speed,byte enabled)
        {Brightness=(byte[])brightness.Clone();Speed=(byte[])speed.Clone();EnabledMask=enabled;}
        internal bool Same(RgbProfileControls other)
        {if(other==null||EnabledMask!=other.EnabledMask)return false;for(int p=0;p<3;p++)if(Brightness[p]!=other.Brightness[p]||Speed[p]!=other.Speed[p])return false;return true;}
    }
    internal sealed partial class EventController
    {
        private sealed partial class Link
        {
            internal RgbProfileState Profiles;
            internal bool ProfileQuery,ProfileStreamReady;
            internal int SnapshotRetries;
            internal Action PendingSnapshotRetry;
            internal string ProfileStreamError,ProfileSnapshotError,ProfileControlsEpoch;
            internal int ProfileReadMask,ProfileReadRetryMask,ProfileReadBusyMask,ProfileReading=-1,ProfileReadOffset;
            internal uint ProfileReadRevision,PassiveRetrySequence;
            internal byte[] ProfileReadObject,ProfileControlsBody;
            internal Action<string,RgbProfileState> ProfileControlsCompletion;
            internal readonly uint[] ProfileDelivered=new uint[3];
            internal readonly string[] ProfileReadErrors=new string[3];
            internal readonly int[] DeferredProfileReads=new int[3];
            internal int RgbSelectQueued=-1;
            internal string RgbSelectEpoch;
            internal bool FnIntentQuery;
            internal bool? FnIntentSupported;
            internal uint FnIntentSequence;
            internal string FnIntentError;
            internal FnBrightnessIntent FnIntentEarly;
        }
        internal event Action<string,uint,RgbProfileState,RgbProfileState> RgbProfileEvent;
        internal Action<int,Action> ScheduleProfileReadRetry;
        internal event Action<string,uint,string,FnBrightnessIntent> FnBrightnessIntentEvent;
        internal bool? FnBrightnessSupported(string id){Link l;return links.TryGetValue(id,out l)?l.FnIntentSupported:null;}
        internal string FnBrightnessError(string id){Link l;return links.TryGetValue(id,out l)?l.FnIntentError:null;}
        private static bool HasProfiles(Link link){return link.Target==1&&link.Capabilities!=null&&link.Capabilities.ProfileControls;}
        private static string ProfileEpoch(Link l){return l.Boot.ToString("x16")+":"+l.Generation.ToString("x8");}
        internal string RgbProfileEpoch(string id){Link l;return links.TryGetValue(id,out l)&&HasProfiles(l)?ProfileEpoch(l):null;}
        internal bool RgbProfilesSupported(string id){Link l;return links.TryGetValue(id,out l)&&l.Known&&HasProfiles(l);}
        internal RgbProfileState RgbProfiles(string id){Link l;return links.TryGetValue(id,out l)&&l.Known&&l.Error==null&&l.ProfileStreamError==null?l.Profiles:null;}
        internal string RgbProfileError(string id){Link l;return links.TryGetValue(id,out l)?l.ProfileStreamError:null;}
        internal string RgbProfileReadError(string id)
        {
            Link l;if(!links.TryGetValue(id,out l))return null;
            if(l.ProfileStreamError!=null||l.ProfileSnapshotError!=null)return l.ProfileStreamError??l.ProfileSnapshotError;
            foreach(string error in l.ProfileReadErrors)if(error!=null)return error;
            return null;
        }
        internal bool NeedsEventStream(string id){return LightingEventsSupported(id)||RgbProfilesSupported(id)||DisplayResourcesSupported(id);}
        private static void ClearProfileRead(Link l)
        {
            l.ProfileReading=-1;l.ProfileReadOffset=0;l.ProfileReadRevision=0;l.ProfileReadObject=null;
        }
        private static bool ProfileReadInFlight(Link l)
        {return l.ProfileReading>=0&&l.RgbRead==null&&l.Waiting!=null&&l.Waiting[5]==5;}
        private static void DiscoveredProfiles(Link l)
        {
            l.PassiveRetrySequence=0;
            l.FnIntentQuery=HasProfiles(l);l.FnIntentSupported=null;l.FnIntentSequence=0;l.FnIntentError=null;l.FnIntentEarly=null;
            l.Profiles=null;l.ProfileQuery=HasProfiles(l);ClearProfileRead(l);
            l.ProfileReadMask=l.ProfileReadRetryMask=l.ProfileReadBusyMask=0;l.ProfileControlsBody=null;
            l.ProfileStreamError=l.ProfileSnapshotError=null;
            for(int p=0;p<3;p++){l.ProfileDelivered[p]=0;l.ProfileReadErrors[p]=null;l.DeferredProfileReads[p]=0;}
        }
        private static void CancelProfileWork(Link l,string reason)
        {
            FailKdLayer(l,reason);
            l.FnIntentQuery=false;l.FnIntentSupported=null;l.FnIntentSequence=0;l.FnIntentError=null;l.FnIntentEarly=null;
            l.Profiles=null;l.ProfileQuery=false;l.ProfileReadMask=l.ProfileReadRetryMask=l.ProfileReadBusyMask=0;
            ClearProfileRead(l);l.ProfileStreamReady=false;
            l.RgbSelectQueued=-1;l.RgbSelectEpoch=null;
            l.ProfileControlsBody=null;var complete=l.ProfileControlsCompletion;l.ProfileControlsCompletion=null;
            if(complete!=null)complete(reason,null);
        }
        internal void ProfileStreamStarted(string id,uint connection)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||!l.Known||!HasProfiles(l))return;
            if(l.ProfileStreamReady)return;
            l.ProfileStreamReady=true;l.ProfileStreamError=null;l.ProfileQuery=true;
            l.SnapshotRetries=0;l.PendingSnapshotRetry=null;
            if(l.Waiting==null)Next(id,l);
        }
        internal void ProfileStreamLost(string id,uint connection,string reason)
        {
            Link l;if(!links.TryGetValue(id,out l)||l.Connection!=connection)return;
            l.FnIntentQuery=HasProfiles(l);l.FnIntentSupported=null;l.FnIntentSequence=0;l.FnIntentError=reason;l.FnIntentEarly=null;
            l.ProfileStreamError=reason;l.ProfileStreamReady=false;l.Profiles=null;l.ProfileQuery=HasProfiles(l);l.ProfileReadMask=0;
            // Keep the request owner until the outstanding op5 is delivered.
            // Its reply cannot be mistaken for the readback of an explicit save.
            if(!ProfileReadInFlight(l))ClearProfileRead(l);
            CancelQueuedRgbSelection(l);
            if(l.SavePending&&l.Waiting!=null)CommandFailed(id,connection,Wire.U32(l.Waiting,8),"Profile completion stream lost: "+reason);
        }
        private bool AcceptProfileState(string id,Link l,byte[] packet)
        {
            RgbProfileState next;if(!RgbProfileState.TryRead(packet,out next))return false;
            RgbProfileState previous=l.Profiles;
            if(previous!=null){
                if(next.EventRevision<previous.EventRevision)return true;
                if(next.EventRevision==previous.EventRevision){
                    if(!next.Same(previous))return false;
                    l.ProfileSnapshotError=null;return true;
                }
                if(next.Revision<previous.Revision)return false;
            }
            l.ProfileSnapshotError=null;
            l.Profiles=next;
            // Stock KD reports the owner on request. Refresh it once when
            // the active profile changes, including a selection made by Fn.
            if(previous!=null&&previous.Selected!=next.Selected&&HasLighting(l)&&!HasLightingEvents(l))l.LightingRead=true;
            l.MasterBrightness=next.Brightness[next.Selected];l.MasterSpeed=next.Speed[next.Selected];l.MasterRevision=next.Revision;
            for(int p=0;p<3;p++){
                int bit=1<<p;uint revision=next.ObjectRevisions[p];
                l.Revisions[p]=revision;
                if(previous==null||previous.ObjectRevisions[p]!=revision)l.DeferredProfileReads[p]=0;
                // A fresh device event can release a read deferred by BUSY.
                // A format error still requires a different object revision.
                if(previous==null||previous.ObjectRevisions[p]!=revision||(l.ProfileReadBusyMask&bit)!=0){
                    l.ProfileReadRetryMask&=~bit;
                    l.ProfileReadBusyMask&=~bit;
                    l.ProfileReadErrors[p]=null;
                }
                if(revision==0){l.RgbConfirmed[p]=null;l.RgbConfirmedRevision[p]=0;l.ProfileDelivered[p]=0;l.ProfileReadMask&=~bit;}
                else if(l.RgbConfirmedRevision[p]!=revision&&l.ProfileReadErrors[p]==null&&
                        (l.ProfileReading!=p||l.ProfileReadRevision!=revision))l.ProfileReadMask|=bit;
            }
            return true;
        }
        internal bool ProfileNotification(string id,uint connection,byte[] packet)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||!l.Known||!HasProfiles(l)||!l.ProfileStreamReady||!Wire.Valid(packet)||packet[5]!=0xe1||packet[6]!=l.Target||Wire.U32(packet,8)!=0||Wire.U32(packet,24)!=0||Wire.U64(packet,12)!=l.Boot||Wire.U32(packet,20)!=l.Generation)return false;
            RgbProfileState previous=l.Profiles;
            if(!AcceptProfileState(id,l,packet)){ProfileStreamLost(id,connection,"Conflicting RGB profile state");return false;}
            var callback=RgbProfileEvent;
            if(callback!=null&&!Object.ReferenceEquals(previous,l.Profiles))callback(id,connection,previous,l.Profiles);
            if(l.Waiting==null)Next(id,l);return true;
        }
        internal bool FnBrightnessNotification(string id,uint connection,byte[] packet)
        {
            Link l;FnBrightnessIntent value;
            if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||!l.Known||!l.ProfileStreamReady||
                !FnBrightnessIntent.TryRead(packet,out value)||Wire.U32(packet,8)!=0||Wire.U32(packet,24)!=0||
                Wire.U64(packet,12)!=l.Boot||Wire.U32(packet,20)!=l.Generation)return false;
            if(l.FnIntentSupported==null&&l.Waiting!=null&&l.Waiting[5]==42){
                // EP6 can arrive before its feature subscription receipt.
                // Decode ordered transforms now, apply only after its baseline.
                if(l.FnIntentEarly==null)l.FnIntentEarly=value;
                else if(value.FirstSequence==l.FnIntentEarly.LastSequence)l.FnIntentEarly=l.FnIntentEarly.Then(value);
                else l.FnIntentEarly.Exhausted=true;
                return true;
            }
            if(l.FnIntentSupported!=true)return false;
            return AcceptFnIntent(id,l,connection,value);
        }
        private bool AcceptFnIntent(string id,Link l,uint connection,FnBrightnessIntent value)
        {
            if(value.Exhausted||value.FirstSequence!=l.FnIntentSequence){
                if(!value.Exhausted&&value.LastSequence<=l.FnIntentSequence)return true;
                l.FnIntentSupported=false;l.FnIntentError="Последовательность Fn изменилась. Переподключите KD для синхронизации яркости.";return false;
            }
            l.FnIntentSequence=value.LastSequence;
            var callback=FnBrightnessIntentEvent;if(callback!=null)callback(id,connection,ProfileEpoch(l),value);
            return true;
        }
        private bool NextProfiles(string id,Link l)
        {
            if(!HasProfiles(l))return false;
            if(l.ProfileQuery){
                if(!l.ProfileStreamReady)return true;
                Send(id,l,37,0,new byte[0]);return true;
            }
            if(l.FnIntentQuery){
                if(!l.ProfileStreamReady)return true;
                l.FnIntentEarly=null;l.FnIntentError=null;
                Send(id,l,42,0,new byte[]{1,1,0,0});return true;
            }
                        if(l.ProfileControlsBody!=null){
                if(l.ProfileControlsEpoch!=ProfileEpoch(l)||l.Profiles==null||Wire.U32(l.ProfileControlsBody,8)!=l.Profiles.Revision||l.ProfileControlsBody[12]!=l.Profiles.Selected){var callback=l.ProfileControlsCompletion;l.ProfileControlsBody=null;l.ProfileControlsCompletion=null;if(callback!=null)callback("conflict",l.Profiles);return false;}
                Send(id,l,38,0,l.ProfileControlsBody);return true;
            }
            return false;
        }
        private bool NextProfileObject(string id,Link l)
        {
            if(!HasProfiles(l)||!l.ProfileStreamReady||l.Profiles==null||l.ProfileQuery||l.LayerProbePending||l.Pending!=0||l.Blob!=null||l.RgbRead!=null||l.FnActive||l.FnPending||l.MacroActive!=null||l.MacroPending.Count!=0)return false;
            if(l.ProfileReading>=0){
                if(l.Profiles.ObjectRevisions[l.ProfileReading]==l.ProfileReadRevision){SendProfileChunk(id,l);return true;}
                ClearProfileRead(l);
            }
            while(l.ProfileReadMask!=0){
                int p=l.Profiles.Selected;
                if((l.ProfileReadMask&(1<<p))==0){p=0;while((l.ProfileReadMask&(1<<p))==0)p++;}
                l.ProfileReadMask&=~(1<<p);
                uint revision=l.Profiles.ObjectRevisions[p];
                if(revision==0||l.RgbConfirmedRevision[p]==revision||l.ProfileReadErrors[p]!=null)continue;
                l.ProfileReading=p;l.ProfileReadOffset=0;l.ProfileReadRevision=revision;l.ProfileReadObject=new byte[KdRgbLayout.Bytes];
                SendProfileChunk(id,l);return true;
            }
            l.InitialRgbReadComplete=true;
            return false;
        }
        private void SendProfileChunk(string id,Link l)
        {Send(id,l,5,0,new byte[]{(byte)l.ProfileReading,(byte)l.ProfileReadOffset,(byte)(l.ProfileReadOffset>>8)});}
        private bool RetryInterruptedKdRead(string id,Link l,uint sequence,HidFeatureResult result)
        {
            // Stock RGB GET consumes its pending request. If Windows lost the
            // reply, a second GET can return the ordinary vendor report. Only
            // a passive read may ask again, with a fresh sequence in this epoch.
            if(!result.KdGetInterrupted||(!result.RetryableFramingFailure&&!result.EarlierReply)||
                !l.StockTransport||!Ready(id)||l.PassiveRetrySequence==sequence||l.Sequence==uint.MaxValue)return false;
            if(l.Waiting[5]==5 && l.RgbRead!=null && l.Blob!=null){
                // COMMIT was acknowledged. Verify the same bytes at the same offset.
                // RgbReadback advances only after checking the payload and object revision.
                l.PassiveRetrySequence=l.Sequence+1;
                l.Waiting=null;ReadRgb(id,l);return true;
            }
            if(!l.LayersV3||!l.InitialRgbReadComplete||
                l.Profiles==null||!l.ProfileStreamReady||l.RgbRead!=null||
                l.Blob!=null||l.SavePending||l.FnActive||l.MacroActive!=null||l.KeyRemap!=null)return false;
            bool profile=ProfileReadInFlight(l);
            bool owner=l.Waiting[5]==26&&l.Waiting[7]==0&&Wire.U32(l.Waiting,24)==0&&
                !l.LightingDesired.HasValue&&!l.LightingVerify.HasValue;
            if(!profile&&!owner)return false;
            l.Waiting=null;
            if(profile&&l.Profiles.ObjectRevisions[l.ProfileReading]!=l.ProfileReadRevision){
                ClearProfileRead(l);Next(id,l);return true;
            }
            l.PassiveRetrySequence=l.Sequence+1;
            if(profile)SendProfileChunk(id,l);
            else Send(id,l,26,0,new byte[0]);
            return true;
        }
        private void RetryBusyProfile(string id,Link l,int profile)
        {
            if(ScheduleProfileReadRetry==null||l.DeferredProfileReads[profile]>=2)return;
            int attempt=++l.DeferredProfileReads[profile],bit=1<<profile;
            uint revision=l.ProfileReadRevision,generation=l.Generation;
            ulong boot=l.Boot;
            ScheduleProfileReadRetry(attempt==1?300:1000,delegate{
                Link current;
                if(stopped||!links.TryGetValue(id,out current)||current!=l||!l.Known||l.Boot!=boot||l.Generation!=generation||
                    l.Profiles==null||l.Profiles.ObjectRevisions[profile]!=revision||l.DeferredProfileReads[profile]!=attempt||
                    (l.ProfileReadBusyMask&bit)==0)return;
                l.ProfileReadErrors[profile]=null;l.ProfileReadBusyMask&=~bit;l.ProfileReadMask|=bit;
                Next(id,l);
            });
        }
        private bool ReplyProfileObject(string id,Link l,byte[] request,byte[] packet)
        {
            if(request[5]!=5||!ProfileReadInFlight(l))return false;
            int p=l.ProfileReading;
            int bit=1<<p;
            if(l.Profiles==null||l.Profiles.ObjectRevisions[p]!=l.ProfileReadRevision){
                l.Waiting=null;ClearProfileRead(l);Next(id,l);return true;
            }
            if(packet[28]!=0){
                if(packet[7]!=1){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid RGB profile read error receipt");return true;}
                l.Waiting=null;
                bool busy=packet[28]==4||packet[28]==5;
                if(busy&&(l.ProfileReadRetryMask&bit)==0)l.ProfileReadRetryMask|=bit;
                else{
                    if(busy)l.ProfileReadBusyMask|=bit;
                    l.ProfileReadErrors[p]="KD: не удалось прочитать профиль "+(p+1)+" (код "+packet[28]+").";
                    if(busy)RetryBusyProfile(id,l,p);
                    ClearProfileRead(l);
                }
                Next(id,l);return true;
            }
            int amount=Math.Min(24,KdRgbLayout.Bytes-l.ProfileReadOffset);uint revision=Wire.U32(packet,32);
            if(packet[7]!=8+amount||packet[29]!=p||(packet[30]|packet[31]<<8)!=l.ProfileReadOffset){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid profile data read");return true;}
            l.Waiting=null;
            if(revision!=l.ProfileReadRevision){
                l.ProfileReadErrors[p]="KD: версия профиля "+(p+1)+" изменилась при чтении.";
                ClearProfileRead(l);Next(id,l);return true;
            }
            Array.Copy(packet,36,l.ProfileReadObject,l.ProfileReadOffset,amount);l.ProfileReadOffset+=amount;
            if(l.ProfileReadOffset<KdRgbLayout.Bytes){Next(id,l);return true;}
            if(!Fits(l.ProfileReadObject,l.Count,l.Capabilities.Effects,l.Capabilities.ReactivePatterns,l.LayersV3))
                l.ProfileReadErrors[p]="KD: сохранённый профиль "+(p+1)+" не прошёл проверку.";
            else{
                l.RgbConfirmed[p]=l.ProfileReadObject;l.RgbConfirmedRevision[p]=revision;l.RgbConfirmedMap[p]=l.Capabilities.BoardMapId;
                l.ProfileReadErrors[p]=null;l.DeferredProfileReads[p]=0;
            }
            ClearProfileRead(l);Next(id,l);return true;
        }
        private void RetryInitialProfileSnapshot(string id,Link l)
        {
            if(ScheduleProfileReadRetry==null||l.SnapshotRetries>=2)return;
            uint connection=l.Connection,generation=l.Generation;
            ulong boot=l.Boot;
            Action retry=null;
            retry=delegate{
                Link current;
                if(stopped||!links.TryGetValue(id,out current)||current!=l||l.Connection!=connection||
                    l.Boot!=boot||l.Generation!=generation||!l.ProfileStreamReady||l.PendingSnapshotRetry!=retry)return;
                l.PendingSnapshotRetry=null;
                if(l.Profiles!=null)return;
                l.ProfileQuery=true;
                if(l.Waiting==null)Next(id,l);
            };
            l.PendingSnapshotRetry=retry;
            ScheduleProfileReadRetry(++l.SnapshotRetries==1?300:1000,retry);
        }
        private bool ReplyProfiles(string id,Link l,byte[] request,byte[] packet)
        {
            if(request[5]==42){
                l.Waiting=null;l.FnIntentQuery=false;
                if(packet[28]!=0){
                    if(packet[7]!=1){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid Fn intent subscription error");return true;}
                    l.FnIntentSupported=false;l.FnIntentError=packet[28]==1||packet[28]==5?
                        "Fn яркости Windows требует KD с поддержкой событий намерения (0.0.73 или новее).":
                        "KD не подтвердила подписку Fn (код "+packet[28]+"). Переподключите KD для синхронизации.";
                }else if(packet[7]!=8||packet[29]!=1||packet[30]!=1||packet[31]!=0){
                    CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid Fn intent subscription receipt");return true;
                }else{
                    l.FnIntentSupported=true;l.FnIntentSequence=Wire.U32(packet,32);l.FnIntentError=null;
                    if(l.FnIntentEarly!=null)AcceptFnIntent(id,l,l.Connection,l.FnIntentEarly);
                }
                l.FnIntentEarly=null;
                Next(id,l);return true;
            }
            byte op=request[5];if(op!=37&&op!=38&&!(HasProfiles(l)&&(op==6||op==7)))return false;
            if(packet[28]!=0){
                if(packet[7]!=1){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid RGB profile error receipt");return true;}
                l.Waiting=null;
                if(op==37){
                    l.ProfileQuery=false;
                    if(l.Profiles==null){
                        l.ProfileSnapshotError="KD: не удалось прочитать состояние RGB-профилей (код "+packet[28]+").";
                        if(packet[28]==4)RetryInitialProfileSnapshot(id,l);
                    }
                }
                if(op==38){var callback=l.ProfileControlsCompletion;l.ProfileControlsCompletion=null;l.ProfileControlsBody=null;if(callback!=null)callback(packet[28]==5?"busy":packet[28]==4?"range":packet[28]==8?"conflict":"rejected",l.Profiles);}
                if(op==6)CompleteRgbSelection(l,false);Next(id,l);return true;
            }
            RgbProfileState receipt,prior=l.Profiles;
            if(!RgbProfileState.TryRead(packet,out receipt)||!AcceptProfileState(id,l,packet)){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid RGB profile state receipt");return true;}
            l.Waiting=null;
            if(op==37){
                l.ProfileQuery=false;
                // A successful subscription returns the latest absolute state and clears
                // the firmware's dirty E1 flag. There may be no separate power event.
                var observed=l.Profiles;
                if(observed!=null && (prior==null || ((prior.EnabledMask^observed.EnabledMask)&(1<<observed.Selected))!=0)){
                    var observer=RgbProfileEvent;
                    if(observer!=null)observer(id,l.Connection,null,observed);
                }
            }
            if(op==6)CompleteRgbSelection(l,receipt.Selected==request[28]);
            if(op==38){
                bool same=receipt.Selected==request[41];for(int p=0;p<3;p++)if(receipt.Brightness[p]!=request[30+p]||receipt.Speed[p]!=request[33+p]||receipt.EnabledMask!=request[29])same=false;
                var callback=l.ProfileControlsCompletion;l.ProfileControlsCompletion=null;l.ProfileControlsBody=null;if(callback!=null)callback(same?null:"conflict",receipt);
            }
            Next(id,l);return true;
        }
        internal string SetProfileControls(string id,uint connection,RgbProfileControls controls,Action<string,RgbProfileState> complete,string expectedEpoch=null,uint expectedRevision=0,byte expectedSelected=0,byte desiredSelected=0)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection)return "disconnected";
            if(!HasProfiles(l)||l.Profiles==null||l.ProfileStreamError!=null)return "unsupported";
            if(expectedEpoch!=ProfileEpoch(l)||expectedRevision==0||expectedRevision!=l.Profiles.Revision||expectedSelected!=l.Profiles.Selected)return "conflict";
            if(desiredSelected>=3||expectedSelected>=3)return "invalid_request";
            if(controls==null||complete==null||l.ProfileControlsCompletion!=null)return "busy";
            byte[] body=new byte[16];body[0]=1;body[1]=controls.EnabledMask;
            for(int p=0;p<3;p++){body[2+p]=controls.Brightness[p];body[5+p]=controls.Speed[p];}
            Wire.Put(body,8,expectedRevision);body[12]=expectedSelected;body[13]=desiredSelected;
            l.ProfileControlsEpoch=expectedEpoch;l.ProfileControlsBody=body;l.ProfileControlsCompletion=complete;if(l.Waiting==null)Next(id,l);return null;
        }
        internal RgbProfileData[] PendingProfileData(string id)
        {
            Link l;var rows=new List<RgbProfileData>();if(!links.TryGetValue(id,out l)||!HasProfiles(l)||l.Profiles==null)return rows.ToArray();
            for(byte p=0;p<3;p++)if(l.RgbConfirmed[p]!=null&&l.RgbConfirmedRevision[p]==l.Profiles.ObjectRevisions[p]&&l.ProfileDelivered[p]!=l.RgbConfirmedRevision[p])
                {int[] data=Array.ConvertAll(l.RgbConfirmed[p],delegate(byte value){return (int)value;});rows.Add(new RgbProfileData{connection=l.Connection,profileEpoch=ProfileEpoch(l),profile=p,revision=l.RgbConfirmedRevision[p],@object=data});}
            return rows.ToArray();
        }
        internal void ProfileDataDelivered(string id,RgbProfileData row)
        {Link l;if(links.TryGetValue(id,out l)&&l.Connection==row.connection&&ProfileEpoch(l)==row.profileEpoch&&l.RgbConfirmedRevision[row.profile]==row.revision)l.ProfileDelivered[row.profile]=row.revision;}
    }
}

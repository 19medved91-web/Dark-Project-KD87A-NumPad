using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private const string KdExitKey="kd-medved";

        private sealed class KdExitMark
        {
            public byte Profile {get;set;}
            public uint SceneRevision {get;set;}
            public uint SceneCrc {get;set;}
            public byte OffMask {get;set;}
            public byte LoadedMask {get;set;}
            public int[] Brightness {get;set;}
            public int[] Speed {get;set;}
            public uint OffRevision {get;set;}
            public string Epoch {get;set;}
            public bool Durable {get;set;}
            public bool OffConfirmed {get;set;}

            internal bool Matches(RgbProfileState state,uint crc)
            {
                if(Profile>=3 || state.Selected!=Profile || state.ObjectRevisions[Profile]!=SceneRevision ||
                    state.LoadedMask!=LoadedMask || state.EnabledMask!=OffMask || SceneCrc!=crc ||
                    Brightness==null || Brightness.Length!=3 || Speed==null || Speed.Length!=3)return false;
                for(int p=0;p<3;p++)if(state.Brightness[p]!=Brightness[p] || state.Speed[p]!=Speed[p])return false;
                return true;
            }
        }

        private HidPresenceEntry KdExitTarget(out RgbProfileState state)
        {
            state=null;
            if(Program.OfflineUi || Program.TestMode || closing || serviceSuspended || serviceStopped ||
                serviceTransport==null || serviceDiscovery==null || FirmwareBusy || driverBusy ||
                lightingOperation!=null || kdWindowsOwner!=null || serviceRgb!=null && serviceRgb.Busy)return null;
            HidPresenceEntry kd=null;
            foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){
                if(kd!=null)return null;
                kd=entry;
            }
            if(kd==null || kd.ContainerId==Guid.Empty)return null;
            var controller=serviceTransport.Controller;
            if(!controller.Ready(kd.Path) || !KdAllowsMedvedPair(kd.Path,controller.LightingActual(kd.Path)) ||
                controller.LightingPending(kd.Path) || controller.SoftwareUpdateWritesPending)return null;
            state=controller.RgbProfiles(kd.Path);
            return state!=null && state.Selected<3 && state.ObjectRevisions[state.Selected]!=0 &&
                controller.KdExitPowerReady(kd.Path,state.Selected,state.ObjectRevisions[state.Selected]) ? kd : null;
        }

        private bool KdExitLightReady()
        {
            RgbProfileState state;
            return KdExitTarget(out state)!=null;
        }

        private void SaveKdExitMarks(Dictionary<string,KdExitMark> marks)
        {
            if(marks.Count==0)ExitLightDelete(KdExitKey);
            else ExitLightWrite(KdExitKey,marks);
        }

        private async Task<bool> ApplyKdExitLight(bool restore)
        {
            RgbProfileState state;
            var target=KdExitTarget(out state);
            if(target==null)return false;
            var controller=serviceTransport.Controller;
            string path=target.Path,key=target.ContainerId.ToString("D"),epoch=controller.RgbProfileEpoch(path);
            uint connection=controller.Connection(path);
            byte profile=state.Selected,bit=(byte)(1<<profile);
            uint crc=controller.KdExitSceneCrc(path,profile);
            var marks=ExitLightRead<Dictionary<string,KdExitMark>>(KdExitKey) ?? new Dictionary<string,KdExitMark>();
            KdExitMark mark;
            marks.TryGetValue(key,out mark);
            if(restore){
                if(mark==null)return true;
                // HELLO increments the session generation on every app restart. After
                // power loss the controls revision starts at 1 even for a saved scene.
                // Firmware can reuse the same HELLO generation after a power cycle.
                // The reset revision is independent of it. Match the boot token as
                // well as the durable scene and the three profiles' control values.
                int separator=epoch==null?-1:epoch.IndexOf(':');
                bool sameToken=separator>0 && mark.Epoch!=null && mark.Epoch.Length>separator &&
                    String.CompareOrdinal(epoch,0,mark.Epoch,0,separator+1)==0;
                bool restarted=(mark.Durable || mark.OffConfirmed) && state.Revision==1;
                if(!sameToken || !mark.Matches(state,crc) || (state.EnabledMask&bit)!=0 ||
                    state.Revision!=mark.OffRevision && !restarted){
                    marks.Remove(key);SaveKdExitMarks(marks);return false;
                }
            }else{
                if((state.EnabledMask&bit)==0)return true;
                if(state.Revision>=UInt32.MaxValue-1)return false;
                mark=new KdExitMark{Profile=profile,SceneRevision=state.ObjectRevisions[profile],SceneCrc=crc,
                    LoadedMask=state.LoadedMask,OffMask=(byte)(state.EnabledMask&~bit),OffRevision=state.Revision+1,
                    Epoch=epoch,Brightness=(int[])state.Brightness.Clone(),Speed=(int[])state.Speed.Clone()};
                marks[key]=mark;SaveKdExitMarks(marks);
            }
            var completion=new TaskCompletionSource<RgbProfileState>(TaskCreationOptions.RunContinuationsAsynchronously);
            string failure=null;
            var levels=new RgbProfileControls(Array.ConvertAll(state.Brightness,v=>(byte)v),
                Array.ConvertAll(state.Speed,v=>(byte)v),(byte)(restore?state.EnabledMask|bit:mark.OffMask));
            string rejected=controller.SetKdExitPower(path,connection,epoch,state,levels,delegate(string error,RgbProfileState result){
                failure=error;completion.TrySetResult(result);
            });
            if(rejected!=null){
                if(!restore || rejected=="conflict"){marks.Remove(key);SaveKdExitMarks(marks);}
                return false;
            }
            if(await Task.WhenAny(completion.Task,Task.Delay(1600))!=completion.Task){
                LogWindowError("Питание подсветки KD",new IOException("Не получено подтверждение изменения питания."));
                return false;
            }
            var receipt=await completion.Task;
            if(failure!=null){
                if(failure=="conflict" || !restore && (failure=="busy" || failure=="range" || failure=="rejected")){
                    marks.Remove(key);SaveKdExitMarks(marks);
                }
                return false;
            }
            if(receipt==null || receipt.Selected!=profile || receipt.Revision!=state.Revision+1 ||
                receipt.ObjectRevisions[profile]!=mark.SceneRevision || receipt.EnabledMask!=levels.EnabledMask)return false;
            if(!restore && receipt.Persisting){
                // Firmware acknowledged OFF. If the process ends before the save event,
                // an identical OFF snapshot at the next cold boot confirms persistence.
                mark.OffConfirmed=true;
                SaveKdExitMarks(marks);
            }
            // Wait only on cached event-stream data. No USB polling or additional SET.
            for(int i=0;receipt.Persisting && i<12;i++){
                await Task.Delay(50);
                if(controller.Connection(path)!=connection || controller.RgbProfileEpoch(path)!=epoch)return false;
                receipt=controller.RgbProfiles(path);
                if(receipt==null || receipt.Selected!=profile || receipt.Revision!=state.Revision+1 ||
                    receipt.EnabledMask!=levels.EnabledMask || receipt.ObjectRevisions[profile]!=mark.SceneRevision)return false;
            }
            if(receipt.Persisting)return false;
            if(restore)marks.Remove(key);
            else mark.Durable=true;
            SaveKdExitMarks(marks);
            return true;
        }
    }
}

namespace MedvedControl.EventProtocol
{
    internal sealed partial class EventController
    {
        internal bool KdExitPowerReady(string path,byte profile,uint revision)
        {
            Link link;
            return links.TryGetValue(path,out link) && link.Waiting==null && link.ProfileStreamReady &&
                link.ProfileControlsCompletion==null && !link.ProfileQuery && !link.FnIntentQuery &&
                link.RgbConfirmed[profile]!=null && link.RgbConfirmedRevision[profile]==revision;
        }
        internal uint KdExitSceneCrc(string path,byte profile)
        {
            byte[] data=links[path].RgbConfirmed[profile];
            return Wire.Crc(data,data.Length);
        }
        internal string SetKdExitPower(string path,uint connection,string epoch,RgbProfileState state,
            RgbProfileControls levels,Action<string,RgbProfileState> complete)
        {
            if(!KdExitPowerReady(path,state.Selected,state.ObjectRevisions[state.Selected]))return "busy";
            string error=SetProfileControls(path,connection,levels,complete,epoch,state.Revision,state.Selected,state.Selected);
            if(error!=null)return error;
            // Never leave an unsent exit command queued behind higher-priority work.
            var link=links[path];
            if(link.ProfileControlsCompletion==complete && (link.Waiting==null || link.Waiting[5]!=38)){
                link.ProfileControlsBody=null;link.ProfileControlsCompletion=null;return "busy";
            }
            return null;
        }
    }
}

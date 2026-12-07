using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MedvedControl.Firmware;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private readonly CancellationTokenSource softwareUpdateCancellation=new CancellationTokenSource();
        private System.Windows.Forms.Timer softwareUpdateTimer;
        private DateTime softwareUpdateDue;
        private SoftwareUpdateOffer softwareUpdateOffer;
        private SoftwareUpdatePlan softwareUpdatePlan;
        private FirmwareUpdateCatalog softwareFirmwareCatalog;
        private Task softwareUpdateCheck;
        private CancellationToken softwareUpdateCheckToken;
        private CancellationTokenSource backgroundUpdateCancellation;
        private bool automaticUpdateChecks=true;
        private bool softwareUpdateStaging,softwareUpdatePreparingClose,softwareUpdateRestart;
        private bool softwareUpdateRecording,softwareUpdateStopped,softwareUpdateReobserve;
        private bool softwareReleaseNotes;
        private string softwareUpdateMessage="",softwareUpdatePublished,softwareUpdateNotified;
        private string softwareUpdateFirmwareIdentity,firmwareCatalogCheckError;
        private readonly HashSet<string> firmwareUpdatesNotified=new HashSet<string>(StringComparer.Ordinal);

        private void StartSoftwareUpdates()
        {
            if(Program.TestMode||Program.OfflineUi||closing||softwareUpdateTimer!=null)return;
            softwareUpdateTimer=new System.Windows.Forms.Timer();
            softwareUpdateTimer.Tick+=delegate{
                softwareUpdateTimer.Stop();ScheduleSoftwareUpdateCheck();CheckSoftwareUpdatesBackground();
            };
            trayIcon.BalloonTipClicked+=delegate{
                if(!closing){RestoreWindow();PublishSoftwareUpdates(true);}
            };
            if(automaticUpdateChecks){ScheduleSoftwareUpdateCheck();CheckSoftwareUpdatesBackground();}
            LoadSoftwareReleaseNotes();
        }
        private void SetAutomaticUpdateChecks(bool enabled)
        {
            if(automaticUpdateChecks==enabled)return;
            automaticUpdateChecks=enabled;
            if(softwareUpdateTimer==null||softwareUpdateStopped||closing)return;
            if(enabled){ScheduleSoftwareUpdateCheck();CheckSoftwareUpdatesBackground();}
            else{
                softwareUpdateTimer.Stop();
                if(backgroundUpdateCancellation!=null)backgroundUpdateCancellation.Cancel();
                // This catalogue comes only from background checks. A later connection
                // must not raise a new firmware notice from an earlier automatic check.
                softwareFirmwareCatalog=null;
                firmwareCatalogCheckError=null;
                PublishSoftwareUpdates(false);
            }
        }
        private async void LoadSoftwareReleaseNotes()
        {
            try{
                CancellationToken token=softwareUpdateCancellation.Token;
                bool available=await Task.Run(()=>SoftwareUpdateInstaller.HasPendingReleaseNotes(token),token);
                if(!available||closing||softwareUpdateStopped)return;
                softwareReleaseNotes=true;
                PublishSoftwareUpdates(false);
                try{await Task.Run((Action)SoftwareUpdateInstaller.RepairDesktopShortcutsAfterUpdate,token);}
                catch(Exception error){if(!token.IsCancellationRequested)LogWindowError("Ярлык после обновления",error);}
            }catch(OperationCanceledException){}
            catch(Exception error){if(!closing)LogWindowError("Что нового",error);}
        }
        private void ScheduleSoftwareUpdateCheck()
        {
            if(!automaticUpdateChecks||softwareUpdateTimer==null||softwareUpdateStopped||closing)return;
            DateTime now=DateTime.Now;softwareUpdateDue=now.Date.AddHours(13);
            if(softwareUpdateDue<=now)softwareUpdateDue=softwareUpdateDue.AddDays(1);
            softwareUpdateTimer.Stop();
            softwareUpdateTimer.Interval=(int)Math.Max(1000,Math.Min(int.MaxValue,(softwareUpdateDue-now).TotalMilliseconds));
            softwareUpdateTimer.Start();
        }
        private void SoftwareUpdatesResumed()
        {
            if(!automaticUpdateChecks||softwareUpdateTimer==null||softwareUpdateStopped||closing)return;
            bool due=DateTime.Now>=softwareUpdateDue;
            ScheduleSoftwareUpdateCheck();if(due)CheckSoftwareUpdatesBackground();
        }
        private async void CheckSoftwareUpdatesBackground()
        {
            if(!automaticUpdateChecks||closing||softwareUpdateStopped||softwareUpdateStaging||softwareUpdatePlan!=null||
                backgroundUpdateCancellation!=null&&!backgroundUpdateCancellation.IsCancellationRequested)return;
            var work=CancellationTokenSource.CreateLinkedTokenSource(softwareUpdateCancellation.Token);
            backgroundUpdateCancellation=work;
            try{
                var token=work.Token;
                await CheckSoftwareUpdates(false,token);
                if(token.IsCancellationRequested||closing||softwareUpdateStaging||softwareUpdatePlan!=null)return;
                var fresh=await FirmwareUpdateVersions.CheckAsync(token);
                token.ThrowIfCancellationRequested();
                softwareFirmwareCatalog=fresh.RetainUnavailable(softwareFirmwareCatalog);
                firmwareCatalogCheckError=null;
            }catch(OperationCanceledException){}
            catch(Exception ex){if(!work.IsCancellationRequested)firmwareCatalogCheckError="Не удалось проверить прошивки: "+ex.Message;}
            finally{
                if(backgroundUpdateCancellation==work)backgroundUpdateCancellation=null;
                work.Dispose();
                if(!closing&&!softwareUpdateStopped)PublishSoftwareUpdates(false);
            }
        }
        private async Task CheckSoftwareUpdates(bool forceRefresh,CancellationToken token)
        {
            while(!token.IsCancellationRequested&&!Program.TestMode&&!Program.OfflineUi&&!closing&&!softwareUpdateStopped&&!softwareUpdateStaging&&softwareUpdatePlan==null){
                if(softwareUpdateCheck==null){
                    softwareUpdateCheckToken=token;
                    softwareUpdateCheck=CheckSoftwareUpdateCore(forceRefresh,token);
                }
                var activeToken=softwareUpdateCheckToken;
                await softwareUpdateCheck;
                // A manual request that joined a cancelled automatic check still gets a result.
                if(!activeToken.IsCancellationRequested)return;
            }
        }
        private async Task CheckSoftwareUpdateCore(bool forceRefresh,CancellationToken token)
        {
            await Task.Yield();
            string previousMessage=softwareUpdateMessage;
            softwareUpdateMessage="Проверка обновлений…";
            try{
                token.ThrowIfCancellationRequested();
                PublishSoftwareUpdates(false);
                var offer=await SoftwareUpdates.CheckAsync(SoftwareUpdates.CurrentVersion,token,forceRefresh);
                token.ThrowIfCancellationRequested();
                if(!closing&&!softwareUpdateStopped){
                    softwareUpdateOffer=offer;
                    softwareUpdateMessage=offer==null?"Установлена актуальная версия ПО":"Доступно обновление ПО "+offer.Manifest.version+".";
                }
            }catch(OperationCanceledException){softwareUpdateMessage=previousMessage;}
            catch(Exception ex){softwareUpdateMessage=token.IsCancellationRequested?previousMessage:"Не удалось проверить обновление ПО: "+ex.Message;}
            finally{softwareUpdateCheck=null;if(!closing&&!softwareUpdateStopped)PublishSoftwareUpdates(false);}
        }
        private async Task SoftwareUpdatesFromUi(Dictionary<string,object> message)
        {
            object raw;string action=message.TryGetValue("action",out raw)?raw as string:null;
            if(action=="automatic"){
                if(message.TryGetValue("enabled",out raw)&&raw is bool)SetAutomaticUpdateChecks((bool)raw);
                return;
            }
            if(action=="activity"){
                if(!message.TryGetValue("recording",out raw)||!(raw is bool))return;
                softwareUpdateRecording=(bool)raw;ConsiderSoftwareUpdateInstall();return;
            }
            if(Program.TestMode||Program.OfflineUi||closing||softwareUpdateStopped)return;
            if(action=="dismissReleaseNotes"){
                if(!softwareReleaseNotes)return;
                softwareReleaseNotes=false;
                try{SoftwareUpdateInstaller.DismissReleaseNotes();}
                catch(Exception error){LogWindowError("Закрытие списка изменений",error);}
                return;
            }
            if(action=="check"){await CheckSoftwareUpdates(true,softwareUpdateCancellation.Token);PublishSoftwareUpdates(true);return;}
            if(action!="install"||softwareUpdateOffer==null||softwareUpdateCheck!=null||softwareUpdateStaging||softwareUpdatePlan!=null)return;
            string version=message.TryGetValue("version",out raw)?raw as string:null;
            if(version!=softwareUpdateOffer.Manifest.version)return;
            SoftwareUpdateOffer offer=softwareUpdateOffer;
            softwareUpdateStaging=true;softwareUpdateMessage="Подготовка загрузки обновления…";PublishSoftwareUpdates(false);
            try{
                softwareUpdatePlan=await SoftwareUpdates.StageAsync(offer,Program.DataRoot,ReportSoftwareUpdateStatus,softwareUpdateCancellation.Token);
                if(!closing&&!softwareUpdateStopped){softwareUpdateMessage="Обновление загружено. Ожидание завершения текущих операций…";}
            }catch(OperationCanceledException){}
            catch(Exception ex){softwareUpdateMessage="Обновление не установлено: "+ex.Message;}
            finally{softwareUpdateStaging=false;if(!closing&&!softwareUpdateStopped){PublishSoftwareUpdates(false);ConsiderSoftwareUpdateInstall();}}
        }
        private void ReportSoftwareUpdateStatus(string message)
        {
            if(closing||softwareUpdateStopped||IsDisposed)return;
            if(InvokeRequired){try{BeginInvoke((Action)(()=>ReportSoftwareUpdateStatus(message)));}catch(InvalidOperationException){}return;}
            softwareUpdateMessage=message??"";PublishSoftwareUpdates(false);
        }
        private string SoftwareUpdateNumVersion()
        {
            if(firmwareNumStatus==null||firmwareNumStatus.Phase!="user")return "";
            if(!String.IsNullOrEmpty(firmwareNumStatus.InstalledVersion))return firmwareNumStatus.InstalledVersion;
            return numRgbActual!=null&&numRgbActual.Supported?numRgbActual.FirmwareVersion??"":"";
        }
        private bool SoftwareUpdateDeviceBusy
        {
            get{
                if(gameChoosing||firmwareDownloading||FirmwareBusy||GmsNativeSession.Owned||driverBusy||lightingOperation!=null||numBrightnessRunning||numWindowsOperation||
                    NumRomWorker.OrdinaryNumOperationPending||serviceRgb!=null&&serviceRgb.Busy)return true;
                return serviceTransport!=null&&serviceTransport.Controller.SoftwareUpdateWritesPending;
            }
        }
        private void ObserveFirmwareUpdateVersions()
        {
            if(closing||softwareUpdateStopped||Program.TestMode||Program.OfflineUi)return;
            string identity=CurrentFirmwareUpdateIdentity();
            if(identity==softwareUpdateFirmwareIdentity)return;
            softwareUpdateFirmwareIdentity=identity;
            PublishSoftwareUpdates(false);
        }
        private string ConnectedNumCatalogTarget()
        {
            if(closing||serviceSuspended||FirmwareBusy||firmwareNumCaptureBusy||firmwareNumCaptureDirty||
                firmwareNumStatus==null||firmwareNumStatus.Phase!="user"||!firmwareNumStatus.Model.HasValue||
                firmwareNumStatus.Model.Value!=NumRomWorker.SelectedModel)return null;
            return firmwareNumStatus.Model.Value==NumPadModel.GMS?"gms":"gam";
        }
        private string CurrentFirmwareUpdateIdentity()
        {
            string kd=ConnectedKdCatalogTarget(),num=ConnectedNumCatalogTarget();
            // This is only a change detector. Offers below always read the live
            // USER proof again; remembered labels never authorize a suggestion.
            return (kd??"")+"|"+(kd==null?"":firmwareCurrentVersion)+"|"+
                (num??"")+"|"+(num==null?"":SoftwareUpdateNumVersion());
        }
        private FirmwareUpdateOffer ConnectedFirmwareOffer(string target,string connectedTarget,string installed)
        {
            return softwareFirmwareCatalog!=null&&target==connectedTarget?
                softwareFirmwareCatalog.Newer(target,installed):null;
        }
        private object FirmwareOfferStatus(string target,FirmwareUpdateOffer offer)
        {
            return new{available=offer!=null,version=offer==null?"":offer.Version,
                description=offer==null?"":offer.Description,
                error=offer!=null&&offer.NotesUnavailable?"Не удалось прочитать описание "+offer.FileName+".":
                    softwareFirmwareCatalog==null?null:softwareFirmwareCatalog.Error(target)};
        }
        private void ConsiderSoftwareUpdateInstall()
        {
            if(closing||softwareUpdateStopped||Program.TestMode||Program.OfflineUi)return;
            ObserveFirmwareUpdateVersions();
            if(softwareUpdatePreparingClose){if(softwareUpdatePlan!=null)softwareUpdateReobserve=true;return;}
            if(softwareUpdatePlan==null||softwareUpdateStaging||softwareUpdateRestart||confirmingExit||
                SoftwareUpdateDeviceBusy||softwareUpdateRecording)return;
            PrepareSoftwareUpdateRestart();
        }
        private async void PrepareSoftwareUpdateRestart()
        {
            if(softwareUpdatePreparingClose||softwareUpdatePlan==null)return;
            softwareUpdatePreparingClose=true;SoftwareUpdatePlan plan=softwareUpdatePlan;
            try{
                if(web.CoreWebView2==null)return;
                string json=await web.ExecuteScriptAsync("window.__softwareUpdatePrepareClose?window.__softwareUpdatePrepareClose():null");
                var snapshot=Program.Json.Deserialize<Dictionary<string,object>>(json);object recording,canSave,data;
                if(snapshot==null||!snapshot.TryGetValue("recording",out recording)||!(recording is bool)||
                    !snapshot.TryGetValue("canSave",out canSave)||!(canSave is bool))throw new IOException("Не удалось проверить состояние интерфейса перед обновлением.");
                softwareUpdateRecording=(bool)recording;
                if(softwareUpdateRecording)return;
                if(!(bool)canSave||!snapshot.TryGetValue("data",out data)||data==null)throw new IOException("Не удалось сохранить текущие настройки перед обновлением.");
                await SaveConfig(data);
                if(closing||softwareUpdateStopped||confirmingExit||plan!=softwareUpdatePlan||SoftwareUpdateDeviceBusy||softwareUpdateRecording)return;
                bool inTray=!Visible||WindowState==FormWindowState.Minimized;
                using(var helper=SoftwareUpdateInstaller.Start(plan,inTray)){}
                softwareUpdateRestart=true;Close();
            }catch(Exception ex){
                softwareUpdatePlan=null;softwareUpdateMessage="Автоматическая установка не запущена: "+ex.Message;
                if(!closing&&!softwareUpdateStopped)PublishSoftwareUpdates(false);
            }finally{
                if(!closing&&!softwareUpdateRestart)ReleaseSoftwareUpdateCloseGuard();
                else softwareUpdatePreparingClose=false;
            }
        }
        private async void ReleaseSoftwareUpdateCloseGuard()
        {
            try{if(web!=null&&web.CoreWebView2!=null&&!IsDisposed)await web.ExecuteScriptAsync("window.__softwareUpdateCancelClose&&window.__softwareUpdateCancelClose()");}
            catch(Exception){}
            finally{
                softwareUpdatePreparingClose=false;
                if(softwareUpdateReobserve&&!closing&&!softwareUpdateStopped&&!softwareUpdateRestart){
                    softwareUpdateReobserve=false;try{BeginInvoke((Action)ConsiderSoftwareUpdateInstall);}catch(InvalidOperationException){}
                }
            }
        }
        private async void ReopenSoftwareUpdateNotice()
        {
            if(closing||IsDisposed||!interfaceUsable||web==null||web.CoreWebView2==null)return;
            try{await web.ExecuteScriptAsync("window.__softwareUpdateWindowOpened&&window.__softwareUpdateWindowOpened()");}
            catch(InvalidOperationException){}
            catch(System.Runtime.InteropServices.COMException){}
        }
        private async void PublishSoftwareUpdates(bool show)
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            string kdTarget=ConnectedKdCatalogTarget(),numTarget=ConnectedNumCatalogTarget();
            FirmwareUpdateOffer kdGam=ConnectedFirmwareOffer("kd-gam",kdTarget,firmwareCurrentVersion);
            FirmwareUpdateOffer kdGms=ConnectedFirmwareOffer("kd-gms",kdTarget,firmwareCurrentVersion);
            FirmwareUpdateOffer gam=ConnectedFirmwareOffer("gam",numTarget,SoftwareUpdateNumVersion());
            FirmwareUpdateOffer gms=ConnectedFirmwareOffer("gms",numTarget,SoftwareUpdateNumVersion());
            var snapshot=new{checking=softwareUpdateCheck!=null,downloading=softwareUpdateStaging,waiting=softwareUpdatePlan!=null,
                currentVersion=SoftwareUpdates.CurrentVersion.ToString(3),available=softwareUpdateOffer!=null,
                releaseNotes=softwareReleaseNotes,
                version=softwareUpdateOffer==null?"":softwareUpdateOffer.Manifest.version,message=softwareUpdateMessage,
                firmwareDownloading,firmwareMessage=String.IsNullOrEmpty(firmwareDownloadMessage)?firmwareCatalogCheckError:firmwareDownloadMessage,
                connectedKdTarget=kdTarget??"",connectedNumTarget=numTarget??"",
                kdGam=FirmwareOfferStatus("kd-gam",kdGam),kdGms=FirmwareOfferStatus("kd-gms",kdGms),
                gam=FirmwareOfferStatus("gam",gam),gms=FirmwareOfferStatus("gms",gms)};
            string json=Program.Json.Serialize(snapshot);if(!show&&json==softwareUpdatePublished)return;
            softwareUpdatePublished=json;
            NotifyAvailableUpdates(kdGam,kdGms,gam,gms);
            try{await web.ExecuteScriptAsync("window.__nativeSoftwareUpdates&&window.__nativeSoftwareUpdates("+json+","+(show?"true":"false")+")");}
            catch(Exception){softwareUpdatePublished=null;}
        }
        private void NotifyAvailableUpdates(FirmwareUpdateOffer kdGam,FirmwareUpdateOffer kdGms,FirmwareUpdateOffer gam,FirmwareUpdateOffer gms)
        {
            var updates=new List<string>();
            if(softwareUpdateOffer==null)softwareUpdateNotified=null;
            else if(softwareUpdateNotified!=softwareUpdateOffer.Manifest.version){
                softwareUpdateNotified=softwareUpdateOffer.Manifest.version;
                updates.Add("ПО "+softwareUpdateNotified);
            }
            if(kdGam!=null&&firmwareUpdatesNotified.Add("kd-gam:"+kdGam.Version))
                updates.Add("KD87A GAM "+kdGam.Version);
            if(kdGms!=null&&firmwareUpdatesNotified.Add("kd-gms:"+kdGms.Version))
                updates.Add("KD87A GMS "+kdGms.Version);
            if(gam!=null&&firmwareUpdatesNotified.Add("GAM:"+gam.Version))
                updates.Add("NumPad GAM "+gam.Version);
            if(gms!=null&&firmwareUpdatesNotified.Add("GMS:"+gms.Version))
                updates.Add("NumPad "+gms.Version);
            if(updates.Count>0&&(!Visible||WindowState==FormWindowState.Minimized))
                trayIcon.ShowBalloonTip(8000,"Доступны обновления",String.Join("\n",updates),ToolTipIcon.Info);
        }
        private void StopSoftwareUpdates()
        {
            if(softwareUpdateStopped)return;softwareUpdateStopped=true;
            if(softwareUpdateTimer!=null){softwareUpdateTimer.Stop();softwareUpdateTimer.Dispose();softwareUpdateTimer=null;}
            softwareUpdateCancellation.Cancel();
        }
        private void DisposeSoftwareUpdates(){StopSoftwareUpdates();softwareUpdateCancellation.Dispose();}
    }
}

namespace MedvedControl.EventProtocol
{
    internal sealed partial class EventController
    {
        // Observe existing write owners only; unsupported/unknown devices and
        // ordinary read-only handshakes are not an update eligibility gate.
        internal bool SoftwareUpdateWritesPending
        {
            get{
                foreach(var l in links.Values){
                    if(l.FnPending||l.FnActive||l.Blob!=null||l.SavePending||l.SaveCompletion!=null||l.SaveFeatureCompletion!=null||
                        l.Desired!=null&&l.Pending!=0||l.RgbSelectQueued>=0||l.RgbSelectCompletion!=null||
                        l.RgbLevelsCompletion!=null||l.ProfileControlsBody!=null||l.ProfileControlsCompletion!=null||
                        l.Profiles!=null&&l.Profiles.Persisting||l.LightingQueued.HasValue||l.LightingDesired.HasValue||l.LightingVerify.HasValue)return true;
                }
                return false;
            }
        }
    }
}

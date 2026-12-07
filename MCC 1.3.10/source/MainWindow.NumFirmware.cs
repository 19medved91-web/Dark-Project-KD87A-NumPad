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
        private NumFirmwareImage firmwareNum;
        private NumDeviceStatus firmwareNumStatus;
        private NumRomWorker firmwareNumWorker;
        private NumRomWorker.PreservationContext firmwareNumPreservation;
        private ulong firmwareNumPreservationRevision;
        private CancellationTokenSource firmwareNumCancellation,firmwareNumCaptureCancellation;
        private Task firmwareNumCaptureTask=Task.FromResult(true);
        private bool firmwareNumSelecting,firmwareNumCaptureBusy,firmwareNumCaptureDirty;
        private string firmwareNumMessage="Выберите образ .nmd для НАМ.";
        private string firmwareNumPublished;
        private uint firmwareNumPublishSequence;
        private bool firmwareNumPublishWatching;
        private int firmwareNumProgress;
        private bool NumFirmwareBusy {get{return firmwareNumSelecting||firmwareNumWorker!=null;}}
        // The worker gate either prevents a later CS0/BEGIN change or reports
        // that the committed transaction must drain. A bare flag read would race.
        private bool NumFirmwareCritical
        {
            get{
                var worker=firmwareNumWorker;
                return worker!=null&&!worker.TryStopBeforeProgramming();
            }
        }

        private void NumFirmwareUsbChanged()
        {
            if(Program.TestMode||closing||serviceSuspended)return;
            // During an owned transition the worker alone owns its native IO.
            // Idle proofs are retired on every new USB generation; no saved
            // Data file can recreate permission to reuse an old snapshot.
            if(firmwareNumWorker==null)ClearNumFirmwarePreservation();
            firmwareNumStatus=null;
            firmwareNumCaptureDirty=true;
            StartNumFirmwareCapture();
        }
        private void ClearNumFirmwarePreservation()
        {
            var previous=firmwareNumPreservation;firmwareNumPreservation=null;
            if(previous!=null)previous.Dispose();
        }
        private void StartNumFirmwareCapture()
        {
            if(firmwareNumCaptureBusy||FirmwareBusy||closing||serviceSuspended||Program.TestMode||driverBusy||
                lightingOperation!=null||numBackgroundOperation!=null||
                GmsNativeSession.TransportOwned&&firmwareNumPreservation==null)return;
            firmwareNumCaptureTask=CaptureNumFirmware();
        }
        private async Task CaptureNumFirmware()
        {
            firmwareNumCaptureBusy=true;
            try{
                while(firmwareNumCaptureDirty&&!FirmwareBusy&&!closing&&!serviceSuspended){
                    firmwareNumCaptureDirty=false;
                    ulong revision=firmwareUsbRevision;
                    var cancellation=new CancellationTokenSource();
                    firmwareNumCaptureCancellation=cancellation;
                    try{
                        var proof=firmwareNumPreservation;
                        var owned=proof!=null&&proof.session!=null&&proof.endpoint.InPlaceIsp&&
                            firmwareNumPreservationRevision==revision?proof.endpoint:null;
                        NumDeviceStatus status=proof!=null&&proof.gms!=null&&proof.gms.IsOpen?
                            new NumDeviceStatus(false,true,"","GMS находится в подтверждённом штатном BOOT; живой сеанс принадлежит выбранной модели.","rom"):
                            await NumRomWorker.DiscoverReadOnly(cancellation.Token,owned);
                        if(!closing&&!serviceSuspended&&!NumFirmwareBusy&&!cancellation.IsCancellationRequested&&revision==firmwareUsbRevision){
                            if(status!=null&&status.Model.HasValue&&
                                !await ApplyNumModel(status.Model.Value,revision)){
                                firmwareNumStatus=new NumDeviceStatus(false,false,"","Ожидание завершения текущей операции NumPad для определения модели.","busy");
                                firmwareNumCaptureDirty=true;break;
                            }
                            if(closing||serviceSuspended||NumFirmwareBusy||cancellation.IsCancellationRequested||revision!=firmwareUsbRevision){
                                firmwareNumCaptureDirty=true;continue;
                            }
                            firmwareNumStatus=status;
                            if(status!=null&&status.Phase=="user")RetryNumInputAfterExternalCompletion();
                        }
                    }catch(OperationCanceledException){}
                    catch(Exception ex){
                        if(!closing&&!serviceSuspended&&!NumFirmwareBusy&&revision==firmwareUsbRevision)
                            firmwareNumStatus=new NumDeviceStatus{Message=ex.Message};
                    }finally{
                        // RGB, input and model selection can take this channel while discovery
                        // is running. Resume the missing check on the owner's completion.
                        if(!closing&&!serviceSuspended&&(NumFirmwareBusy||cancellation.IsCancellationRequested||revision!=firmwareUsbRevision))
                            firmwareNumCaptureDirty=true;
                        if(firmwareNumCaptureCancellation==cancellation)firmwareNumCaptureCancellation=null;
                        cancellation.Dispose();
                    }
                    if(!closing)await PublishFirmware();
                }
            }finally{firmwareNumCaptureBusy=false;}
            if(!closing)await PublishFirmware();
        }
        private async Task RefreshNumFirmwareStatus()
        {
            if(Program.TestMode||closing||serviceSuspended)return;
            firmwareNumCaptureDirty=true;
            StartNumFirmwareCapture();
            await firmwareNumCaptureTask;
        }
        private void NumFirmwareProgress(NumRomWorker worker,int value,string message)
        {
            if(closing||IsDisposed)return;
            if(InvokeRequired){
                try{BeginInvoke((Action)delegate{NumFirmwareProgress(worker,value,message);});}
                catch(InvalidOperationException){}
                return;
            }
            if(firmwareNumWorker!=worker)return;
            firmwareNumProgress=Math.Max(0,Math.Min(100,value));
            if(!String.IsNullOrEmpty(message))firmwareNumMessage=message;
            PublishFirmwareBackground();
        }
        private async Task NumFirmwareActionFromUi(Dictionary<string,object> message)
        {
            object operation;
            if(Program.TestMode||closing||FirmwareBusy||driverBusy||serviceSuspended||
                !message.TryGetValue("operation",out operation)||!(operation is string))return;
            string action=(string)operation;
            if(action!="boot"&&action!="program"&&action!="diagnostic"&&action!="clean")return;
            if(action=="program"&&firmwareNum==null){
                firmwareNumMessage="Сначала выберите проверенный образ .nmd для НАМ.";
                await PublishFirmware();return;
            }
            NumFirmwareImage image=firmwareNum;
            if(firmwareNumPreservation!=null&&firmwareNumPreservationRevision!=firmwareUsbRevision)
                ClearNumFirmwarePreservation();
            // Transfer ownership before the first await. PnP/close can dispose
            // an idle proof, but must never free a worker's overlapped buffer.
            var previous=firmwareNumPreservation;firmwareNumPreservation=null;
            var worker=new NumRomWorker();var cancellation=new CancellationTokenSource();
            firmwareNumWorker=worker;firmwareNumCancellation=cancellation;
            firmwareNumProgress=0;firmwareNumStatus=null;
            if(numRgbActual!=null)numRgbActual.FirmwareVersion=null;
            firmwareNumMessage=action=="diagnostic"?"Чтение состояния RGB НАМ…":
                action=="clean"?"Подготовка полной очистки прошивки и настроек НАМ…":
                action=="boot"?"Переход НАМ в BOOT…":"Подготовка установки прошивки NumPad…";
            bool legacyPaused=false,declinedDefaults=false;
            try{
                if(firmwareNumCaptureCancellation!=null)firmwareNumCaptureCancellation.Cancel();
                await firmwareNumCaptureTask;
                await PublishFirmware();
                cancellation.Token.ThrowIfCancellationRequested();
                // Drain the existing compatibility reader before the NUM
                // backend owns its USER/ROM handles. It resumes from one event.
                legacyPaused=true;await PauseLegacyLcdForDisplay();
                cancellation.Token.ThrowIfCancellationRequested();
                if(action=="diagnostic")await ReadNumRgbDiagnostic(worker,image,cancellation.Token);
                else{
                    string completionMessage=null;
                    Action<int,string> progress=delegate(int value,string text){if(value==100)completionMessage=text;NumFirmwareProgress(worker,value,text);};
                    string recovery=Path.Combine(Program.DataRoot,"NumRecovery");
                    if(action=="boot")await worker.Boot(cancellation.Token,progress,previous,recovery);
                    else if(action=="clean")await worker.Clean(cancellation.Token,progress,previous);
                    else await worker.Program(image,cancellation.Token,progress,previous,recovery,delegate(NumPadModel model){
                        bool approved=(bool)Invoke((Func<bool>)delegate{
                            if(closing||serviceSuspended||firmwareNumWorker!=worker)return false;
                            return MessageBox.Show(this,
                                "Убедитесь, что подключён NumPad "+model+". Снимка настроек нет. Установка образа"+
                                " заменит сохранённые профили RGB и назначения клавиш настройками из файла. Продолжить?",
                                "Прошивка NumPad из BOOT",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                                MessageBoxDefaultButton.Button2)==DialogResult.Yes;
                        });
                        declinedDefaults=!approved;return approved;
                    });
                    firmwareNumProgress=100;
                    firmwareNumMessage=action=="boot"?"НАМ переведён в boot. Запись и очистка не запускались.":
                        action=="clean"?"Прошивка и настройки НАМ полностью очищены. Контрольная сумма совпала; НАМ оставлен в BOOT. После установки нового образа RGB будет выключен.":
                        completionMessage??"Прошивка завершена: SUM16 и RGB-память проверены.";
                }
            }catch(OperationCanceledException){
                firmwareNumMessage=declinedDefaults?"Установка отменена. Запись не начиналась.":
                    action=="diagnostic"?"Диагностика RGB остановлена.":worker.StoppedInRom?
                    "Запись и контрольная сумма подтверждены. НАМ оставлен в boot по запросу остановки.":
                    "Операция НАМ остановлена. Состояние устройства требует проверки.";
            }catch(Exception ex){firmwareNumMessage=ex.Message;}
            finally{
                var preserved=worker.TakePreservation();
                if(previous!=null&&previous!=preserved)previous.Dispose();
                if(closing||serviceSuspended){if(preserved!=null)preserved.Dispose();}
                else{firmwareNumPreservation=preserved;firmwareNumPreservationRevision=firmwareUsbRevision;}
                worker.Dispose();cancellation.Dispose();
                if(firmwareNumWorker==worker){firmwareNumWorker=null;firmwareNumCancellation=null;}
                if(legacyPaused)ResumeLegacyLcdAfterDisplay();
            }
            if(!closing){
                firmwareNumCaptureDirty=true;StartNumFirmwareCapture();
                PublishService();
                await PublishFirmware();
            }
        }
        private async Task ReadNumRgbDiagnostic(NumRomWorker worker,NumFirmwareImage image,CancellationToken cancellation)
        {
            NumRgbDiagnostic diagnostic=await worker.ReadRgbDiagnostic(cancellation);
            DateTime captured=DateTime.UtcNow;
            string json=Program.Json.Serialize(new{
                schema=1,capturedAtUtc=captured.ToString("o"),
                applicationVersion=typeof(Program).Assembly.GetName().Version.ToString(),
                selectedImage=image==null?null:new{file=image.FileName,sha256=image.Sha256},
                diagnostic=diagnostic
            });
            await Task.Run(delegate{return SaveNumRgbDiagnostic(captured,json,cancellation);});
            firmwareNumProgress=100;
            firmwareNumMessage=NumRgbDiagnosticSummary(diagnostic)+" Отчёт сохранён в Data\\NumDiagnostics.";
        }
        private static string NumRgbDiagnosticSummary(NumRgbDiagnostic diagnostic)
        {
            if(!diagnostic.Supported)return String.IsNullOrEmpty(diagnostic.Message)?
                "Диагностика RGB не поддерживается этой прошивкой.":diagnostic.Message;
            int[] counts=diagnostic.FrontPulseCounts;
            string state="NumLock: "+(diagnostic.NumLock?"включён":"выключен")+".";
            if(counts==null||counts.Length!=3)return state+" План импульсов не получен.";
            return state+" Импульсы R/G/B в плане: "+String.Join(" / ",Array.ConvertAll(counts,value=>value.ToString(System.Globalization.CultureInfo.InvariantCulture)))+" из 31.";
        }
        private static void RejectNumDiagnosticReparse(string path)
        {
            string current=Path.GetFullPath(path);
            while(!String.IsNullOrEmpty(current)){
                if((File.Exists(current)||Directory.Exists(current))&&
                    (File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Папка диагностики не должна проходить через перенаправленный путь.");
                string parent=Path.GetDirectoryName(current);
                if(String.Equals(parent,current,StringComparison.OrdinalIgnoreCase))break;
                current=parent;
            }
        }
        private static string SaveNumRgbDiagnostic(DateTime captured,string json,CancellationToken cancellation)
        {
            string root=Path.GetFullPath(Program.DataRoot),folder=Path.Combine(root,"NumDiagnostics");
            RejectNumDiagnosticReparse(root);RejectNumDiagnosticReparse(folder);
            cancellation.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);RejectNumDiagnosticReparse(folder);
            string stamp=captured.ToString("yyyyMMdd_HHmmss_fffffff",System.Globalization.CultureInfo.InvariantCulture);
            string name="num-rgb-"+stamp+"-"+Guid.NewGuid().ToString("N")+".json";
            string target=Path.Combine(folder,name),temporary=target+".tmp";
            try{
                byte[] bytes=new System.Text.UTF8Encoding(false).GetBytes(json+Environment.NewLine);
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                }
                cancellation.ThrowIfCancellationRequested();RejectNumDiagnosticReparse(folder);
                File.Move(temporary,target);return name;
            }finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        private void StopNumFirmware()
        {
            ClearNumFirmwarePreservation();
            firmwareNumCaptureDirty=false;
            if(firmwareNumCaptureCancellation!=null)firmwareNumCaptureCancellation.Cancel();
            if(firmwareNumCancellation!=null)firmwareNumCancellation.Cancel();
            if(firmwareNumWorker!=null)firmwareNumWorker.Dispose();
        }
        private async Task PublishNumFirmware()
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            if(!firmwareNumPublishWatching){
                web.CoreWebView2.NavigationStarting+=delegate{
                    firmwareNumPublished=null;unchecked{firmwareNumPublishSequence++;}
                };
                firmwareNumPublishWatching=true;
            }
            bool busy=FirmwareBusy||serviceSuspended;
            string details=firmwareNumStatus==null?"":firmwareNumStatus.Message;
            string phase=firmwareNumStatus==null?"error":firmwareNumStatus.Phase;
            if(phase!="user"&&phase!="rom"&&phase!="absent"&&phase!="error"&&phase!="busy")phase="error";
            bool preserved=firmwareNumPreservation!=null&&firmwareNumPreservation.CanInstall&&firmwareNumPreservationRevision==firmwareUsbRevision;
            if(phase=="user"&&numRgbUnsupported)
                details+=" Старые RGB-настройки сохранятся в резерве; после установки новый формат RGB потребует настройки.";
            if(phase=="rom"&&!busy&&!preserved)
                details+=" Доступна установка из BOOT с настройками из образа.";
            var snapshot=new{
                target="num",model=NumRomWorker.SelectedModel.ToString(),modelDetected=firmwareNumStatus!=null&&firmwareNumStatus.Model.HasValue,
                busy=busy,file=firmwareNum==null?"":firmwareNum.FileName,
                numChosenDescription=firmwareNum==null||firmwareNumPublication==null?"":firmwareNumPublication.Description,
                connectionPhase=phase,
                connectionChecking=firmwareNumStatus==null&&(firmwareNumCaptureBusy||firmwareNumCaptureDirty||NumFirmwareBusy),
                version=firmwareNum==null?"":firmwareNum.Version,
                installedVersion=phase=="rom"?"BOOT":SoftwareUpdateNumVersion(),
                sha256=firmwareNum==null?"":firmwareNum.Sha256,
                message=firmwareNumMessage+(String.IsNullOrEmpty(details)?"":" "+details),
                progress=firmwareNumProgress,running=firmwareNumWorker!=null&&!numRgbOperation,
                canRetryMetadata=!busy&&!firmwareNumCaptureBusy&&phase!="user"&&phase!="rom",
                canBoot=!busy&&firmwareNumStatus!=null&&firmwareNumStatus.CanBoot,
                canProgram=!busy&&firmwareNum!=null&&firmwareNumStatus!=null&&firmwareNumStatus.CanProgram,
                canClean=!busy&&firmwareNumStatus!=null&&(firmwareNumStatus.CanBoot||firmwareNumStatus.CanProgram),canUpdate=false
            };
            string json=Program.Json.Serialize(snapshot);
            ScheduleNumRgbRead();
            ScheduleNumInputRead();
            ScheduleNumWindowsRead();
            if(json==firmwareNumPublished)return;
            uint sequence=unchecked(++firmwareNumPublishSequence);firmwareNumPublished=json;
            if(!await SendFirmwareStatus(json)&&sequence==firmwareNumPublishSequence)firmwareNumPublished=null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private const string InterfaceUri="https://medved.local/app.html";
        private const int RuntimeDeadlineMilliseconds=45000,PageDeadlineMilliseconds=12000;
        private StartupAttempt startupAttempt;
        private bool interfaceUsable,startingInterface,startedSession;
        private bool checkingInterface,sessionEnding,exitAccepted;
        private string restartArguments;
        internal string ReopenArguments { get; private set; }
        private Control startupSurface;
        private Label startupStatus;
        private Button retryInterface;

        private sealed class StartupAttempt
        {
            internal ulong? Navigation;
            internal bool DocumentLoaded;
            internal Dictionary<string,object> Page;
            internal object PendingSettings;
            internal Exception Failure;
            internal readonly TaskCompletionSource<bool> Navigating=
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> Ready=
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            internal void CompleteIfReady()
            {
                if(DocumentLoaded&&Page!=null)Ready.TrySetResult(true);
            }

            internal void Fail(Exception error)
            {
                Failure=error;
                Ready.TrySetException(error);
            }
        }

        private void PrepareInterfaceSurface()
        {
            var surface=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=BackColor,RowCount=3,ColumnCount=1};
            surface.RowStyles.Add(new RowStyle(SizeType.Percent,50));
            surface.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            surface.RowStyles.Add(new RowStyle(SizeType.Percent,50));
            var content=new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
                Anchor=AnchorStyles.None,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(20)};
            var titleFont=new Font("Segoe UI",15,FontStyle.Bold);
            var title=new Label{AutoSize=true,ForeColor=Color.FromArgb(240,238,233),Text="Медведь — Центр управления",
                Font=titleFont,Margin=new Padding(0,0,0,10)};
            title.Disposed+=delegate{titleFont.Dispose();};
            startupStatus=new Label{AutoSize=true,ForeColor=Color.FromArgb(164,165,170),MaximumSize=new Size(540,0),
                Text="Загрузка интерфейса…",Margin=new Padding(0,0,0,14)};
            var actions=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=Padding.Empty};
            retryInterface=new Button{Text="Повторить",AutoSize=true,Visible=false};
            retryInterface.Click+=async delegate{
                if(!startedSession){await Initialize();return;}
                RestartInterface(false);
            };
            var close=new Button{Text="Закрыть",AutoSize=true};
            close.Click+=delegate{Close();};
            actions.Controls.Add(retryInterface);
            actions.Controls.Add(close);
            content.Controls.Add(title);
            content.Controls.Add(startupStatus);
            content.Controls.Add(actions);
            surface.Controls.Add(content,0,1);
            startupSurface=surface;
            Controls.Add(surface);
            surface.BringToFront();
        }

        private void ShowInterfaceStatus(string message,bool retry)
        {
            startupStatus.Text=message;
            retryInterface.Text=startedSession?"Перезапустить приложение":"Повторить";
            retryInterface.Visible=retry;
            startupSurface.Show();
            startupSurface.BringToFront();
        }

        private void ReplaceInterfaceControl()
        {
            startupAttempt=null;
            WebView2 previous=web;
            web=new WebView2{Dock=DockStyle.Fill,DefaultBackgroundColor=BackColor};
            Controls.Remove(previous);
            previous.Dispose();
            Controls.Add(web);
            startupSurface.BringToFront();
        }

        private bool OwnsInterface(StartupAttempt attempt)
        {
            return attempt!=null&&!sessionEnding&&!IsDisposed&&Object.ReferenceEquals(startupAttempt,attempt);
        }

        private bool IsCurrentStartup(StartupAttempt attempt)
        {
            return !exitAccepted&&!closing&&OwnsInterface(attempt);
        }

        private void RestartInterface(bool automatic)
        {
            if(closing||exitAccepted||sessionEnding||restartArguments!=null)return;
            if(SoftwareUpdateDeviceBusy||softwareUpdateStaging||softwareUpdatePreparingClose||softwareUpdateRestart||
                (automatic&&(confirmingExit||softwareUpdateRecording))){
                startupStatus.Text="Интерфейс остановлен. Дождитесь завершения текущей операции и повторите запуск.";
                return;
            }
            restartArguments=automatic?"--reopen --recover-interface":"--reopen";
            if(automatic&&!Visible&&useTray)restartArguments+=" --startup";
            Close();
            if(!exitAccepted&&!closing)restartArguments=null;
        }

        private async Task OpenInterfaceOnce(StartupAttempt attempt)
        {
            using(var deadline=new CancellationTokenSource()){
                Task opening=InitializeInterface(web,attempt,deadline.Token);
                Task timeout=Task.Delay(RuntimeDeadlineMilliseconds,deadline.Token);
                Task finished=await Task.WhenAny(opening,attempt.Navigating.Task,timeout);
                if(finished==attempt.Navigating.Task){
                    timeout=Task.Delay(PageDeadlineMilliseconds,deadline.Token);
                    finished=await Task.WhenAny(opening,timeout);
                }
                if(finished!=opening){
                    deadline.Cancel();
                    attempt.Ready.TrySetCanceled();
                    ObserveStartupFailure(opening);
                    throw new TimeoutException(attempt.Navigating.Task.IsCompleted?
                        "Страница интерфейса не подтвердила загрузку за 12 секунд.":
                        "Не удалось подготовить компонент WebView2 за 45 секунд.");
                }
                deadline.Cancel();
                await opening;
                if(attempt.Failure!=null)throw attempt.Failure;
            }
        }

        private async Task Initialize()
        {
            if(startingInterface||startedSession||closing)return;
            startingInterface=true;
            try{
                await Task.Run((Action)LoadConfig);
                Exception failure=null;
                int attemptLimit=2;
                for(int attempt=0;attempt<attemptLimit;attempt++){
                    if(closing||IsDisposed)return;
                    ShowInterfaceStatus(attempt==0?"Загрузка интерфейса…":"Повторная загрузка интерфейса…",false);
                    if(startupAttempt!=null)ReplaceInterfaceControl();
                    var current=new StartupAttempt();
                    startupAttempt=current;
                    try{
                        await OpenInterfaceOnce(current);
                        if(!IsCurrentStartup(current))return;
                        if(await RecoverRejectedSettings(current.Page)){
                            // Opening the backup does not consume a WebView recovery attempt.
                            attemptLimit++;
                            continue;
                        }
                        if(!IsCurrentStartup(current))return;
                        CompleteInterfaceStartup(current.Page);
                        failure=null;
                        break;
                    }catch(Exception error){
                        if(closing||IsDisposed)return;
                        failure=error;
                        LogWindowError("Запуск интерфейса, попытка "+(attempt+1),error);
                    }
                }
                if(failure!=null)throw failure;
                interfaceUsable=startedSession=true;
                UpdateInterfaceScale();
                startupSurface.Hide();
                web.BringToFront();
                if(startupAttempt.PendingSettings!=null)SaveInitialSettings(startupAttempt.PendingSettings);
                if(useTray && (WindowState==FormWindowState.Minimized || Program.StartupLaunch&&!restoreRequested))
                    HideToTray();
                if(Program.TestMode){
                    if(!Program.OfflineUi)await InitializeDeviceServices();
                    await SelfTest();
                }else{
                    try{StartSoftwareUpdates();}
                    catch(Exception error){LogWindowError("Запуск проверки обновлений",error);}
                    await Task.WhenAll(InitializeDeviceServices(),Task.Run((Action)FirmwareLibrary.PrepareWritableFirmwareFolders));
                }
            }catch(Exception error){
                if(closing||IsDisposed)return;
                if(Program.TestMode){
                    Directory.CreateDirectory(Program.TestDirectory);
                    File.WriteAllText(Path.Combine(Program.TestDirectory,"FAILURE.txt"),error.ToString());
                    Environment.ExitCode=1;
                    closing=readyToClose=true;
                    Close();
                    return;
                }
                if(startedSession){LogWindowError("Запуск служб",error);return;}
                ShowInterfaceStatus("Интерфейс не загрузился. Можно повторить запуск или закрыть окно.",true);
            }finally{startingInterface=false;}
        }

        private async Task<bool> RecoverRejectedSettings(Dictionary<string,object> page)
        {
            object accepted;
            if(recovered||!page.TryGetValue("settingsLoaded",out accepted)||!Equals(accepted,false))return false;
            try{return await Task.Run(()=>TryLoadConfig(configFile+".bak"));}
            catch(IOException error){LogWindowError("Чтение резервных настроек",error);}
            catch(UnauthorizedAccessException error){LogWindowError("Чтение резервных настроек",error);}
            return false;
        }

        private async void SaveInitialSettings(object data)
        {
            try{await SaveConfig(data);}
            catch(Exception error){LogWindowError("Сохранение настроек",error);if(!closing)ShowCommandError("save",error);}
        }

        private void CompleteInterfaceStartup(Dictionary<string,object> message)
        {
            ReadInterfacePreferences(message);
            if(Program.OfflineUi)return;
            try{InitializeNumModel(message);InitializeMacro20(message);InitializeGmsPair(message);}
            catch(Exception error){
                if(Program.TestMode)throw;
                LogWindowError("Настройки NumPad",error);
            }
        }

        private void ReadInterfacePreferences(Dictionary<string,object> message)
        {
            object value,tray;
            var general=message.TryGetValue("general",out value)?value as Dictionary<string,object>:null;
            if(general!=null&&general.TryGetValue("tray",out tray)&&tray is bool)useTray=(bool)tray;
            object automatic;
            SetAutomaticUpdateChecks(general==null||!general.TryGetValue("automaticUpdateChecks",out automatic)||!Equals(automatic,false));
        }

        private void InterfaceReady(Dictionary<string,object> message)
        {
            if(interfaceUsable){ReadInterfacePreferences(message);return;}
            if(!IsCurrentStartup(startupAttempt)||startupAttempt.Ready.Task.IsCompleted)return;
            startupAttempt.Page=message;
            startupAttempt.CompleteIfReady();
        }

        private void InterfaceProcessFailed(StartupAttempt attempt,CoreWebView2ProcessFailedEventArgs args)
        {
            if(!IsCurrentStartup(attempt))return;
            CoreWebView2ProcessFailedKind kind=args.ProcessFailedKind;
            if(kind!=CoreWebView2ProcessFailedKind.BrowserProcessExited&&
                kind!=CoreWebView2ProcessFailedKind.RenderProcessExited&&
                kind!=CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)return;
            var error=new IOException("WebView2: "+kind+" ("+args.Reason+").");
            if(!startedSession){
                // A slow first paint can still complete within its startup deadline.
                if(kind!=CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)attempt.Fail(error);
                return;
            }
            if(!interfaceUsable)return;
            if(kind==CoreWebView2ProcessFailedKind.RenderProcessUnresponsive){
                // Chromium can throttle or suspend a hidden page. Check it
                // when it is visible and Windows has resumed its compositor.
                if(Visible&&WindowState!=FormWindowState.Minimized&&!checkingInterface)CheckInterfaceResponse(attempt,true);
                return;
            }
            ReportInterfaceFailure(attempt,error,!Program.RecoveringInterface);
        }

        private static async Task ConfirmInterfaceResponse(Task<string> response,int timeoutMilliseconds)
        {
            using(var limit=new CancellationTokenSource()){
                if(await Task.WhenAny(response,Task.Delay(timeoutMilliseconds,limit.Token))!=response){
                    ObserveStartupFailure(response);
                    throw new TimeoutException("Интерфейс не ответил на проверку WebView2.");
                }
                limit.Cancel();
                if(await response!="1")throw new IOException("Страница не подтвердила ответ.");
            }
        }

        private async void CheckInterfaceResponse(StartupAttempt attempt,bool showWaiting)
        {
            checkingInterface=true;
            try{
                // Leave the WebView2 callback before submitting the single liveness check.
                await Task.Yield();
                if(!IsCurrentStartup(attempt)||!interfaceUsable||!Visible||WindowState==FormWindowState.Minimized)return;
                if(showWaiting)ShowInterfaceStatus("Ожидание ответа интерфейса…",true);
                const string probe="(window.__medvedShellReady && window.__medvedExtensionsReady && "+
                    "document.querySelector('#stage .topbar') && document.querySelector('#stage .sidebar')) ? 1 : 0";
                await ConfirmInterfaceResponse(web.ExecuteScriptAsync(probe),PageDeadlineMilliseconds);
                if(!IsCurrentStartup(attempt)||!interfaceUsable)return;
                startupSurface.Hide();
                web.BringToFront();
            }catch(Exception error){
                if(IsCurrentStartup(attempt)&&interfaceUsable&&Visible&&WindowState!=FormWindowState.Minimized)
                    ReportInterfaceFailure(attempt,error,!Program.RecoveringInterface);
            }finally{checkingInterface=false;}
        }

        private void HandleInterfaceControlFailure(Exception error)
        {
            if(interfaceUsable&&IsCurrentStartup(startupAttempt))
                ReportInterfaceFailure(startupAttempt,error,!Program.RecoveringInterface);
        }
        private void ReportInterfaceFailure(StartupAttempt attempt,Exception error,bool restart=false)
        {
            interfaceUsable=false;
            LogWindowError("Интерфейс",error);
            BeginInvoke((Action)delegate{
                if(!IsCurrentStartup(attempt))return;
                UpdatePhysicalCapture();
                ShowInterfaceStatus("Интерфейс остановлен. Можно перезапустить приложение.",true);
                if(restart)RestartInterface(true);
            });
        }
    }
}

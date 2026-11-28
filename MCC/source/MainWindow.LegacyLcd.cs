using System;
using System.Windows.Forms;
using System.Threading.Tasks;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private LegacyLcd.LcdSync legacyLcd;
        private int? legacyClockOffset;
        private string legacyLcdStatus;
        private int legacyLcdDisplayPauseDepth;
        private Task legacyLcdDisplayDrain;
        private void StartLegacyLcd()
        {
            if(Program.TestMode||closing||serviceSuspended||legacyLcd!=null||legacyLcdDisplayPauseDepth!=0)return;
            if(Firmware.KdFirmwareRecovery.Pending(Program.DataRoot)){
                legacyLcdStatus="Синхронизация LCD приостановлена до завершения восстановления KD.";return;
            }
            try
            {
                legacyClockOffset=(int)SampleServiceClock().Offset.TotalMinutes;
                legacyLcd=new LegacyLcd.LcdSync(delegate(string status)
                {
                    if(closing||IsDisposed)return;
                    try {BeginInvoke((Action)delegate{if(closing||IsDisposed)return;legacyLcdStatus=status;PublishService();});}
                    catch(InvalidOperationException){}
                },delegate(string path,byte state,Func<bool> current)
                {
                    if(closing||IsDisposed)return;
                    try{BeginInvoke((Action)delegate{if(!closing&&!IsDisposed&&serviceTransport!=null&&current()){serviceTransport.Controller.NumPresence(path,state,current);PublishService();}});}
                    catch(InvalidOperationException){}
                });
            }
            catch(Exception ex){legacyLcdStatus="Синхронизация LCD: "+ex.Message;}
        }
        private void LegacyLcdMessage(ref Message message)
        {
            if(legacyLcd==null||closing)return;
            if(message.Msg==0x218)
            {
                int reason=message.WParam.ToInt32();
                if(reason==4)legacyLcd.Suspend();
                else if(reason==7||reason==18)legacyLcd.Resume();
            }
            else if(message.Msg==0x16&&message.WParam!=IntPtr.Zero)StopLegacyLcd();
            else if(message.Msg==0x1e||message.Msg==0x1a)
            {
                try
                {
                    int offset=(int)SampleServiceClock().Offset.TotalMinutes;
                    if(message.Msg==0x1e||legacyClockOffset!=offset)legacyLcd.ClockChanged();
                    legacyClockOffset=offset;
                }
                catch(Exception){}
            }
        }
        private void StopLegacyLcd(){if(legacyLcd!=null){legacyLcd.Dispose();legacyLcd=null;}}
        private async Task PauseLegacyLcdForDisplay()
        {
            if(legacyLcdDisplayPauseDepth++==0){
                var old=legacyLcd;
                StopLegacyLcd();
                // Dispose prevents new native04/28/02 work and invalidates
                // queued presence callbacks. ClosedTask waits for any native
                // request already running to close its runtime lease.
                legacyLcdDisplayDrain=old==null?Task.FromResult(true):old.ClosedTask;
            }
            await legacyLcdDisplayDrain;
        }
        private void ResumeLegacyLcdAfterDisplay()
        {
            if(legacyLcdDisplayPauseDepth<=0)throw new InvalidOperationException("LCD pause owner missing");
            if(--legacyLcdDisplayPauseDepth!=0)return;
            legacyLcdDisplayDrain=null;
            // One ordinary event snapshot restores time/NUM after success,
            // cancellation or failure. No polling/heartbeat is introduced.
            StartLegacyLcd();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
namespace MedvedControl.LegacyLcd
{
    // Owned by the CC window lifetime, including its hidden/tray state.
    // The timer is one-shot and exists only for pending work from real events.
    internal sealed class LcdSync:IDisposable
    {
        private sealed class Notice {internal int Kind;internal string Node;}
        private readonly object gate=new object();
        private readonly Queue<Notice> notices=new Queue<Notice>();
        private readonly LcdEvents events=new LcdEvents();
        private readonly HashSet<string> awaiting=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private readonly Timer timer;
        private readonly Action<string> publish;
        private readonly Action<string,byte,Func<bool>> newPresence;
        private UsbNotifications notifications;
        private bool stopped,paused,running;
        private readonly TaskCompletionSource<bool> drained=new TaskCompletionSource<bool>();
        internal Task ClosedTask {get{return drained.Task;}}
        private long? scanDue;
        private ulong scanRevision;
        private int scanAttempts;
        private ushort sequence;
        internal LcdSync(Action<string> status,Action<string,byte,Func<bool>> presence)
        {
            publish=status;newPresence=presence;timer=new Timer(Work,null,Timeout.Infinite,Timeout.Infinite);
            try {notifications=new UsbNotifications(delegate(bool arrival,string node){Enqueue(arrival?1:2,node);},delegate{Enqueue(3,null);});Enqueue(4,null);}
            catch {Dispose();throw;}
        }
        private void Enqueue(int kind,string node)
        {
            lock(gate){if(stopped||paused)return;notices.Enqueue(new Notice{Kind=kind,Node=node});timer.Change(0,Timeout.Infinite);}
        }
        internal void ClockChanged(){Enqueue(5,null);}
        internal void Suspend(){lock(gate){if(stopped)return;paused=true;notices.Clear();timer.Change(Timeout.Infinite,Timeout.Infinite);}}
        internal void Resume(){lock(gate){if(stopped||!paused)return;paused=false;notices.Enqueue(new Notice{Kind=4});timer.Change(0,Timeout.Infinite);}}
        private bool Inactive(){lock(gate)return stopped||paused;}
        private void Status(string text){if(Inactive())return;try{if(publish!=null)publish(text);}catch(Exception){}}
        private void Drain()
        {
            var batch=new List<Notice>();lock(gate){while(notices.Count>0)batch.Add(notices.Dequeue());}
            lock(gate)foreach(Notice n in batch)
            {
                long now=clock.ElapsedMilliseconds;
                if(n.Kind==5){events.ClockChanged(now);continue;}
                checked{++scanRevision;}
                if(n.Kind==4){events.Reset();awaiting.Clear();}
                else if(n.Kind==1){events.Arrival(n.Node,now);awaiting.Add(n.Node);}
                else if(n.Kind==2){events.Removal(n.Node,now);awaiting.Remove(n.Node);continue;}
                scanAttempts=0;scanDue=now+(n.Kind==1?75:0);
            }
        }
        private void Work(object ignored)
        {
            lock(gate){if(stopped||paused||running)return;running=true;}
            try
            {
                Drain();if(Inactive())return;
                if(scanDue.HasValue&&scanDue.Value<=clock.ElapsedMilliseconds)
                {
                    scanDue=null;ulong revision=scanRevision;
                    try
                    {
                        List<HidCollection> rows=ReadOnlyHid.Scan();Drain();if(Inactive())return;
                        if(revision==scanRevision)
                        {
                            lock(gate)events.Snapshot(rows,clock.ElapsedMilliseconds);bool uncertain=false;
                            foreach(HidCollection row in rows)
                            {
                                if(!String.IsNullOrEmpty(row.Error))uncertain=true;
                                if(!String.IsNullOrEmpty(row.UsbDevice)&&String.IsNullOrEmpty(row.Error)&&
                                    row.UsbPort>=1&&!String.IsNullOrEmpty(row.UsbHub)&&
                                    (row.ProductId!="0x8009"||LcdEvents.IsKeyboard(row)))awaiting.Remove(row.UsbDevice);
                            }
                            if((uncertain||awaiting.Count!=0)&&++scanAttempts<4)scanDue=clock.ElapsedMilliseconds+(scanAttempts==1?100:scanAttempts==2?300:1000);
                            else if(uncertain||awaiting.Count!=0)Status("LCD: устройство ещё не готово; повтор — при следующем событии подключения.");
                        }
                        else if(!scanDue.HasValue)scanDue=clock.ElapsedMilliseconds; // A removal during capture invalidated that one capture.
                    }
                    catch(Exception ex){if(++scanAttempts<4)scanDue=clock.ElapsedMilliseconds+300;Status("LCD: "+ex.Message);}
                }
                Drain();if(Inactive())return;
                foreach(LcdEvents.Delivery d in events.Due(clock.ElapsedMilliseconds))
                {
                    Drain();if(Inactive())return;if(!events.Current(d))continue;
                    try
                    {
                        bool stockClock=LcdEvents.IsStockClockKeyboard(d.Route.Keyboard);
                        if(LcdEvents.IsNewKeyboard(d.Route.Keyboard)&&(!d.Time||!stockClock))
                        {
                            if(!d.Time&&newPresence!=null){LcdEvents.Delivery observed=d;newPresence(d.Route.Keyboard.Path,d.Presence,delegate{lock(gate)return !stopped&&!paused&&events.Observed(observed);});}
                            events.Complete(d,true,clock.ElapsedMilliseconds);continue;
                        }
                        if(d.Time)PresenceWire.SendTime(d.Route.Keyboard.Path,stockClock&&!LcdEvents.IsLegacyKeyboard(d.Route.Keyboard));
                        else {unchecked{++sequence;}if(sequence==0)sequence=1;PresenceWire.Send(d.Route.Keyboard.Path,d.Present,sequence);}
                        Drain();if(Inactive())return;
                        if(events.Complete(d,true,clock.ElapsedMilliseconds))Status(d.Time?"Время передано в KD (Windows приняла команду).":"Состояние NUM подтверждено KD.");
                    }
                    catch(Exception ex){Drain();if(Inactive())return;if(events.Complete(d,false,clock.ElapsedMilliseconds))Status("LCD: "+ex.Message);}
                }
            }
            catch(Exception ex){Status("LCD: "+ex.Message);}
            finally
            {
                lock(gate)
                {
                    running=false;
                    if(stopped)drained.TrySetResult(true);
                    if(!stopped&&!paused)
                    {
                        long? next=events.NextDue();if(scanDue.HasValue&&(!next.HasValue||scanDue.Value<next.Value))next=scanDue;
                        if(notices.Count>0)timer.Change(0,Timeout.Infinite);
                        else if(next.HasValue)timer.Change((int)Math.Max(0,Math.Min(Int32.MaxValue,next.Value-clock.ElapsedMilliseconds)),Timeout.Infinite);
                    }
                }
            }
        }
        public void Dispose()
        {
            lock(gate){if(stopped)return;stopped=true;notices.Clear();timer.Dispose();if(!running)drained.TrySetResult(true);}
            if(notifications!=null){notifications.Dispose();notifications=null;}
        }
    }
}

// Serialized owner connecting the protocol coordinator to native feature exchanges.
// Form/PnP integration supplies confirmed collection paths; construction performs no I/O.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
namespace MedvedControl.EventProtocol
{
    internal sealed class WindowsHidTransport
    {
        private sealed class Endpoint
        {
            internal WindowsHidFeatureEndpoint Channel;
            internal WindowsHidEventReader Events;
            internal bool FeatureClosed,EventsClosed=true,EventsReady,EventsFailed,EventsRestarted,ResumeEventsAfterClose;
            internal TaskCompletionSource<bool> EventsDrained;
            internal readonly HidReconnectState Lifetime=new HidReconnectState();
        }
        private readonly Dictionary<string,Endpoint> endpoints=new Dictionary<string,Endpoint>(StringComparer.OrdinalIgnoreCase);
        private readonly SynchronizationContext context;
        private readonly int ownerThread;
        private readonly Action<string,string> changed;
        private bool stopped;
        private string legacyBootEventsPath;
        private readonly TaskCompletionSource<bool> closed=new TaskCompletionSource<bool>();
        internal readonly EventController Controller;
        internal WindowsHidTransport(SynchronizationContext serializedContext,Action<string,string> onChanged)
            :this(serializedContext,onChanged,null){}
        internal WindowsHidTransport(SynchronizationContext serializedContext,Action<string,string> onChanged,Func<DateTimeOffset> clockSample)
        {
            if(serializedContext==null||serializedContext.GetType()==typeof(SynchronizationContext)||onChanged==null)
                throw new ArgumentException("A serialized application context and state callback are required");
            context=serializedContext;changed=onChanged;ownerThread=Thread.CurrentThread.ManagedThreadId;
            Controller=new EventController(Send,clockSample);
            Controller.ScheduleProfileReadRetry=ScheduleProfileReadRetry;
            Controller.ScheduleRgbReceiptDeadline=(path,delay,expire)=>ScheduleProfileReadRetry(delay,delegate{
                if(expire())changed(path,Controller.Error(path));
            });
            Controller.CancelPendingKdFlashIdentityIo=CancelPendingKdFlashIdentityIo;
            Controller.SetApplicationVersion(typeof(WindowsHidTransport).Assembly.GetName().Version);
        }
        private void ScheduleProfileReadRetry(int delay,Action retry)
        {
            var timer=new System.Windows.Forms.Timer{Interval=delay};
            timer.Tick+=delegate{timer.Dispose();if(!stopped)retry();};
            timer.Start();
        }
        private void Owner()
        { if(Thread.CurrentThread.ManagedThreadId!=ownerThread)throw new InvalidOperationException("Transport must run on its owning context"); }
        internal bool Connect(string path,byte target,SettingsPlan desired)
        {
            Owner();if(stopped)return false;
            if(string.IsNullOrEmpty(path))throw new ArgumentException("Collection path required");
            if(desired!=null&&desired.Target!=target)throw new ArgumentException("Settings target mismatch");
            // Includes retiring paths: old native I/O must finish before a new connection can use one.
            Endpoint existing;if(endpoints.TryGetValue(path,out existing))return existing.Lifetime.Request(target,desired);
            var endpoint=new Endpoint();
            endpoint.Channel=new WindowsHidFeatureEndpoint(path,target,context,
                delegate(string error)
                {
                    Owner();if(!Current(path,endpoint)||endpoint.Lifetime.Retiring||stopped)return;
                    if(error!=null){changed(path,error);Remove(path);return;}
                    Controller.Arrived(path,target,desired,endpoint.Channel.StockTransport,endpoint.Channel.KdGms);changed(path,Controller.Error(path));
                },
                delegate(HidFeatureWork work,HidFeatureResult result)
                {
                    Owner();if(!Current(path,endpoint)||endpoint.Lifetime.Retiring||stopped)return;
                    if(!endpoint.Channel.Accept(work))return;
                    bool quietControlReply=Controller.IsCurrentQuietControlReply(path,work.Connection,work.Sequence,result)||
                        Controller.IsCurrentKdPairExchange(path,work.Connection,work.Sequence);
                    Controller.FeatureResult(path,work.Connection,work.Sequence,result);
                    EnsureEvents(path,endpoint,target);
                    string error=Controller.Error(path);
                    // Macro and calculator packets only complete their private operation.
                    // Entry/exit and hardware events publish their own state;
                    // avoid serializing an unchanged full UI snapshot per24B.
                    if(!quietControlReply||error!=null)changed(path,error);
                },
                delegate
                {
                    Owner();if(!Current(path,endpoint))return;
                    endpoint.FeatureClosed=true;endpoint.EventsReady=false;
                    Controller.Removed(path);if(endpoint.Events!=null)endpoint.Events.Stop();
                    FinishClosed(path,endpoint);

                });
            endpoints.Add(path,endpoint);
            try { endpoint.Channel.Start(); }
            catch { endpoints.Remove(path);endpoint.Channel.Retire();throw; }
            return true;
        }
        private void FinishClosed(string path,Endpoint endpoint)
        {
            if(!Current(path,endpoint)||!endpoint.FeatureClosed||!endpoint.EventsClosed)return;
            Controller.Removed(path);endpoints.Remove(path);if(stopped&&endpoints.Count==0)closed.TrySetResult(true);HidReconnectRequest reconnect=endpoint.Lifetime.Closed();
            if(!stopped&&reconnect!=null){try{Connect(path,reconnect.Target,reconnect.Rgb);}catch(Exception ex){changed(path,ex.Message);return;}}
            if(!stopped)changed(path,Controller.Error(path));
        }
        private bool Active(string path,Endpoint endpoint)
        {return Current(path,endpoint)&&!endpoint.FeatureClosed&&!endpoint.Lifetime.Retiring&&!stopped;}
        private bool EventsAllowed(string path,Endpoint endpoint)
        {
            return Active(path,endpoint)&&Controller.BootMode(path)!=3&&
                !String.Equals(path,legacyBootEventsPath,StringComparison.OrdinalIgnoreCase);
        }
        internal Task<bool> PauseLegacyBootEvents(string path,uint connection)
        {
            Owner();
            if(stopped||legacyBootEventsPath!=null)return Task.FromResult(false);
            Endpoint endpoint;
            if(!endpoints.TryGetValue(path,out endpoint)){
                if(connection!=0)return Task.FromResult(false);
                legacyBootEventsPath=path;return Task.FromResult(true);
            }
            if(!Active(path,endpoint)||!endpoint.Channel.StockTransport||connection==0||
                Controller.Connection(path)!=connection||Controller.BootMode(path)!=3)return Task.FromResult(false);
            legacyBootEventsPath=path;
            endpoint.EventsReady=false;endpoint.ResumeEventsAfterClose=false;
            Controller.LegacyBootEventsPaused(path,connection);
            Controller.IndicatorStreamLost(path,connection);
            if(endpoint.EventsClosed)return Task.FromResult(true);
            // CancelIoEx only requests cancellation. The worker closes its
            // native handle before posting the callback that completes this task.
            endpoint.EventsDrained=new TaskCompletionSource<bool>();
            endpoint.Events.Stop();return endpoint.EventsDrained.Task;
        }
        internal void EndLegacyBootEvents(string path,uint connection,bool unsent)
        {
            Owner();
            if(!String.Equals(path,legacyBootEventsPath,StringComparison.OrdinalIgnoreCase))return;
            legacyBootEventsPath=null;
            Endpoint endpoint;
            if(!endpoints.TryGetValue(path,out endpoint)||!EventsAllowed(path,endpoint)||
                (!unsent&&Controller.Connection(path)==connection))return;
            endpoint.EventsFailed=false;
            if(endpoint.EventsClosed)EnsureEvents(path,endpoint,1);
            else if(!endpoint.EventsReady)endpoint.ResumeEventsAfterClose=true;
        }
        private void EventReaderFailed(string path,Endpoint endpoint,uint connection,string error)
        {
            if(!EventsAllowed(path,endpoint))return;
            endpoint.EventsReady=false;endpoint.EventsFailed=true;
            if(Controller.LightingEventsSupported(path))Controller.LightingStreamLost(path,connection,error);
            if(Controller.RgbProfilesSupported(path))Controller.ProfileStreamLost(path,connection,error);
            if(Controller.DisplayResourcesSupported(path))Controller.DisplayStreamLost(path,connection,error);
            Controller.IndicatorStreamLost(path,connection);
            changed(path,Controller.Error(path)??error);
        }
        private void EventReaderClosed(string path,Endpoint endpoint,byte target)
        {
            endpoint.EventsClosed=true;endpoint.EventsReady=false;endpoint.Events=null;
            var drained=endpoint.EventsDrained;endpoint.EventsDrained=null;
            FinishClosed(path,endpoint);
            if(EventsAllowed(path,endpoint)){
                bool resume=endpoint.ResumeEventsAfterClose;endpoint.ResumeEventsAfterClose=false;
                if(!resume&&endpoint.EventsFailed&&!endpoint.EventsRestarted){
                    endpoint.EventsRestarted=true;resume=true;
                }
                if(resume){endpoint.EventsFailed=false;EnsureEvents(path,endpoint,target);}
            }
            if(drained!=null)drained.TrySetResult(Active(path,endpoint));
        }
        private void EnsureEvents(string path,Endpoint endpoint,byte target)
        {
            if(!EventsAllowed(path,endpoint)||endpoint.EventsFailed||!Controller.NeedsEventStream(path))return;
            if(endpoint.Events!=null){if(endpoint.EventsReady){Controller.ProfileStreamStarted(path,Controller.Connection(path));Controller.DisplayStreamStarted(path,Controller.Connection(path));Controller.IndicatorStreamStarted(path,Controller.Connection(path));}return;}
            uint connection=Controller.Connection(path);endpoint.EventsClosed=false;
            endpoint.Events=new WindowsHidEventReader(path,target,context,
                delegate{Owner();if(!EventsAllowed(path,endpoint))return;endpoint.EventsReady=true;Controller.LightingStreamStarted(path,connection);Controller.ProfileStreamStarted(path,connection);Controller.DisplayStreamStarted(path,connection);Controller.IndicatorStreamStarted(path,connection);changed(path,Controller.Error(path));},
                delegate(LightingEvent value){Owner();if(!EventsAllowed(path,endpoint)||!Controller.LightingEventsSupported(path))return;
                    if(Controller.LightingNotification(path,connection,value))endpoint.EventsRestarted=false;
                    if(Controller.LightingEventError(path)!=null){endpoint.EventsReady=false;endpoint.EventsFailed=true;endpoint.Events.Stop();}
                    changed(path,Controller.Error(path));},
                delegate(string error){Owner();EventReaderFailed(path,endpoint,connection,error);},
                delegate{Owner();EventReaderClosed(path,endpoint,target);},
                delegate(byte[] packet){Owner();if(!EventsAllowed(path,endpoint))return;Controller.SaveNotification(path,connection,packet);changed(path,Controller.Error(path));},
                delegate(byte[] packet){
                    Owner();if(!EventsAllowed(path,endpoint))return;
                    if(packet[5]==0xe3){
                        if(Controller.FnBrightnessNotification(path,connection,packet))endpoint.EventsRestarted=false;
                        changed(path,Controller.Error(path));return;
                    }
                    if(packet[5]==HidServiceContract.KeyIndicatorsEvent){
                        if(Controller.IndicatorNotification(path,connection,packet)){
                            endpoint.EventsRestarted=false;
                            changed(path,Controller.Error(path));
                        }
                        return;
                    }
                    // A valid notification ends the previous outage. A second,
                    // unrelated failure may now make its own single retry.
                    if(Controller.ProfileNotification(path,connection,packet))endpoint.EventsRestarted=false;
                    if(Controller.RgbProfileError(path)!=null){
                        endpoint.EventsReady=false;endpoint.EventsFailed=true;
                        Controller.IndicatorStreamLost(path,connection);endpoint.Events.Stop();
                    }
                    changed(path,Controller.Error(path));
                });
            try{endpoint.Events.Start();}catch(Exception ex){EventReaderFailed(path,endpoint,connection,ex.Message);EventReaderClosed(path,endpoint,target);}
        }
        private bool Current(string path,Endpoint endpoint)
        { Endpoint current;return endpoints.TryGetValue(path,out current)&&current==endpoint; }
        internal bool MissingEndpoint(string path)
        {
            Owner();Endpoint endpoint;
            return !stopped&&(!endpoints.TryGetValue(path,out endpoint)||endpoint.Lifetime.NeedsReplacement);
        }
        private bool CancelPendingKdFlashIdentityIo(string path,uint connection,uint sequence)
        {
            Owner();Endpoint endpoint;
            return endpoints.TryGetValue(path,out endpoint)&&Active(path,endpoint)&&
                endpoint.Channel.CancelPendingKdFlashIdentityIo(connection,sequence);
        }
        private void Send(string path,uint connection,byte[] packet)
        {
            Owner();Endpoint endpoint;
            if(stopped||!endpoints.TryGetValue(path,out endpoint)||endpoint.Lifetime.Retiring||
                (packet.Length>HidServiceContract.PacketBytes&&
                 (!endpoint.Channel.StockTransport||Controller.Connection(path)!=connection))||
                !(packet[5]==8?endpoint.Channel.CloseWith(connection,packet):endpoint.Channel.TrySend(connection,packet)))
                throw new InvalidOperationException("HID endpoint unavailable or command still in progress");
        }
        internal void Remove(string path)
        {
            Owner();Endpoint endpoint;if(stopped||!endpoints.TryGetValue(path,out endpoint))return;
            endpoint.Lifetime.Remove();Controller.Removed(path);endpoint.Channel.Retire();if(endpoint.Events!=null)endpoint.Events.Stop();
        }
        // Explicit recovery event, no polling and no replay of an old save.
        // A retiring channel keeps its native handles until both workers end.
        internal bool Reconnect(string path,byte target)
        {
            Owner();if(stopped||target!=1||Controller.BootMode(path)!=0)return false;
            Remove(path);return Connect(path,target,null);
        }
        internal void Close()
        {
            Owner();if(stopped)return;Controller.ApplicationClosed();stopped=true;
            foreach(Endpoint endpoint in endpoints.Values){endpoint.Lifetime.Remove();endpoint.Channel.DrainAndRetire();if(endpoint.Events!=null)endpoint.Events.Stop();}
            if(endpoints.Count==0)closed.TrySetResult(true);
        }
        internal Task ClosedTask {get{return closed.Task;}}
        internal void AbortClose()
        {Owner();foreach(Endpoint endpoint in endpoints.Values)endpoint.Channel.Retire();}
        internal void EndSession(bool ending,uint flags)
        {
            Owner();if(stopped||!ending)return;
            Controller.SystemEndSession(ending,flags);stopped=true;
            foreach(Endpoint endpoint in endpoints.Values){endpoint.Lifetime.Remove();endpoint.Channel.DrainAndRetire();if(endpoint.Events!=null)endpoint.Events.Stop();}
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;

namespace MedvedControl.Firmware
{
    internal sealed class NumLayerTransportException : IOException
    {
        internal NumLayerTransportException() : base("Сменился канал связи с NumPad.") {}
    }

    internal sealed partial class NumRomWorker
    {
        private static readonly object layersGate=new object();
        private static LayersMailbox layersMailbox;

        // The macro reader already owns the exclusive USER handle. It can wake
        // its pending input read and perform a short batch on that same thread.
        private sealed class LayersMailbox : IDisposable
        {
            internal readonly string Path;
            internal readonly ManualResetEvent Ready=new ManualResetEvent(false);
            internal readonly Queue<Action<FeatureSession,CancellationToken>> Pending=
                new Queue<Action<FeatureSession,CancellationToken>>();
            internal LayersMailbox(string path){Path=path;}
            internal bool RunNext(FeatureSession session,CancellationToken token)
            {
                Action<FeatureSession,CancellationToken> work;
                lock(layersGate){
                    if(Pending.Count==0)return false;
                    work=Pending.Dequeue();
                    if(Pending.Count==0)Ready.Reset();
                }
                work(session,token);
                if(!session.CanContinue)throw new IOException("Соединение NumPad прервалось при обмене подсветкой.");
                return true;
            }
            public void Dispose()
            {
                lock(layersGate){
                    if(layersMailbox==this)layersMailbox=null;
                    while(Pending.Count!=0)Pending.Dequeue()(null,CancellationToken.None);
                    Ready.Dispose();
                }
            }
        }
        private static LayersMailbox AttachLayersMailbox(FeatureSession session)
        {
            lock(layersGate)return layersMailbox=new LayersMailbox(session.BoundEndpoint.Path);
        }

        private async Task<T> WithLayersSession<T>(uint expectedEpoch,NumLightingState identity,bool permitWindows,bool systemPaused,
            CancellationToken cancellation,Func<FeatureSession,NumRgbState,CancellationToken,T> execute,bool exclusive=false)
        {
            if(expectedEpoch==0||identity==null||identity.Epoch!=expectedEpoch||identity.ControlEndpoint==null||
                identity.ControlEndpoint.Model!=SelectedModel||identity.Container==Guid.Empty)
                throw new IOException("Не подтверждено подключение NumPad для обмена подсветкой.");
            Func<FeatureSession,CancellationToken,T> run=delegate(FeatureSession session,CancellationToken token){
                token.ThrowIfCancellationRequested();
                if(!String.Equals(session.BoundEndpoint.Path,identity.ControlPath,StringComparison.OrdinalIgnoreCase)||
                    session.UserModel!=identity.ControlEndpoint.Model || session.UserModel!=SelectedModel)
                    throw new IOException("Подключение NumPad изменилось.");
                if(session.LayersContainer==Guid.Empty)session.LayersContainer=LightingContainer(session.BoundEndpoint,token);
                if(session.LayersContainer!=identity.Container)throw new IOException("Изменился физический NumPad.");
                NumRgbState state=RgbInfo(session,token);
                if(state.Epoch!=expectedEpoch)throw new NumLayersLinkException(2);
                if(!permitWindows&&(state.WindowsActive||!systemPaused&&(state.WindowsAllowed||state.WindowsPreferred)))
                    throw new IOException("Подсветкой NumPad управляет Windows.");
                return execute(session,state,token);
            };
            Task<T> queued=null;CancellationTokenSource queuedLifetime=null;
            lock(layersGate){
                // A persistent Apply must outlive the background input reader.
                LayersMailbox mailbox=exclusive?null:layersMailbox;
                if(mailbox!=null&&String.Equals(mailbox.Path,identity.ControlPath,StringComparison.OrdinalIgnoreCase)){
                    var completion=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
                    lock(gate){
                        if(disposed)throw new ObjectDisposedException("NumRomWorker");
                        if(active)throw new InvalidOperationException("Операция NUM уже выполняется.");
                        queuedLifetime=CancellationTokenSource.CreateLinkedTokenSource(cancellation,stop.Token);active=true;
                    }
                    mailbox.Pending.Enqueue(delegate(FeatureSession session,CancellationToken readerToken){
                        if(session==null){
                            if(queuedLifetime.IsCancellationRequested)completion.TrySetCanceled();
                            else completion.TrySetException(new NumLayerTransportException());
                            return;
                        }
                        using(var linked=CancellationTokenSource.CreateLinkedTokenSource(readerToken,queuedLifetime.Token)){
                            try{completion.TrySetResult(run(session,linked.Token));}
                            catch(OperationCanceledException){
                                if(queuedLifetime.IsCancellationRequested)completion.TrySetCanceled();
                                else completion.TrySetException(new NumLayerTransportException());
                            }
                            catch(Exception error){completion.TrySetException(error);}
                        }
                    });
                    mailbox.Ready.Set();queued=completion.Task;
                }
            }
            if(queued!=null){
                try{return await queued.ConfigureAwait(false);}
                finally{
                    queuedLifetime.Dispose();
                    lock(gate){active=false;if(disposed)stop.Dispose();}
                }
            }
            T result=default(T);
            await Start(cancellation,delegate(CancellationToken token){
                using(var session=new FeatureSession(identity.ControlEndpoint)){
                    ConfirmUser(session,token);
                    result=run(session,token);
                }
            },tryLayers:!exclusive).ConfigureAwait(false);
            return result;
        }

        internal async Task<byte[]> ExchangeLayersLink(byte[] body,uint expectedEpoch,NumLightingState expectedIdentity,CancellationToken cancellation,bool systemPaused=false,PairPhaseSample phase=null)
        {
            byte[][] result=await ExchangeLayersBatch(new[]{body},expectedEpoch,expectedIdentity,cancellation,systemPaused,phase).ConfigureAwait(false);
            return result[0];
        }
        internal Task<byte[][]> ExchangeLayersBatch(byte[][] bodies,uint expectedEpoch,NumLightingState expectedIdentity,CancellationToken cancellation,bool systemPaused=false,PairPhaseSample phase=null)
        {
            var elapsed=Stopwatch.StartNew();
            if(bodies==null||bodies.Length==0)throw new ArgumentException("Отсутствуют команды подсветки NumPad.");
            var requests=new byte[bodies.Length][];bool permitWindows=true;
            for(int i=0;i<requests.Length;i++){
                byte[] body=bodies[i];
                if(body==null||body.Length<2||body[0]>7||body[1]!=1||body.Length!=(body[0]==7?24:20))
                    throw new ArgumentException("Неверная команда связи подсветки NumPad.");
                requests[i]=(byte[])body.Clone();
                if(body[0]!=0&&body[0]!=5)permitWindows=false;
            }
            return WithLayersSession(expectedEpoch,expectedIdentity,permitWindows,systemPaused,cancellation,delegate(FeatureSession session,NumRgbState state,CancellationToken token){
                var results=new byte[requests.Length][];
                for(int i=0;i<requests.Length;i++){
                    byte[] body=requests[i];
                    if(body[0]==4){
                        long age=Wire.U32(body,16)+elapsed.ElapsedMilliseconds;
                        if(age>=48000)throw new NumLayersLinkException(2);
                        Wire.Put(body,16,(uint)age);
                    }
                    // Queueing, endpoint confirmation and RGB INFO are already complete here.
                    if(phase!=null)phase.Apply(body);
                    byte[] reply=RgbLinkReply(session,body,token);
                    if(reply[9]!=1||reply[10]!=0)throw new NumLayersLinkException(reply[10]);
                    // A replay of cmd4 may return a successful empty reply.
                    // Cmd3 returns event data in place of the ordinary state.
                    if(body[0]!=3&&body[0]!=4&&!NumLayersSignature(reply))
                        throw new InvalidDataException("NumPad не подтвердил формат связи RGB 3.");
                    results[i]=new byte[24];Buffer.BlockCopy(reply,17,results[i],0,24);
                }
                return results;
            });
        }

        internal Task<byte[]> LoadAndJoinTransientRgb(int profile,byte[] scene,int brightness,int speed,bool enabled,
            CancellationToken cancellation,uint expectedEpoch,NumLightingState expectedIdentity,bool systemPaused,
            byte[] join,PairPhaseSample phase,uint ownRevision=0,uint savedCrc=0,int savedSelection=-1)
        {
            if(profile<0||profile>2||!ValidNumRgbProfile(scene)||scene[0]!=3||brightness<0||brightness>5||speed<1||speed>6)
                throw new ArgumentException("Неверный временный RGB-профиль NumPad.");
            if(join==null||join.Length!=20||join[0]!=1||join[1]!=1||join[3]!=profile||phase==null&&ownRevision==0)
                throw new ArgumentException("Неверная команда подключения подсветки NumPad.");
            byte[] snapshot=(byte[])scene.Clone();uint crc=Wire.Crc(snapshot,snapshot.Length);
            return WithLayersSession(expectedEpoch,expectedIdentity,false,systemPaused,cancellation,delegate(FeatureSession session,NumRgbState before,CancellationToken token){
                if(before.Busy)throw new NumLayersLinkException(4);
                if(ownRevision!=0 && (before.Selected!=savedSelection || (before.ValidMask&(1<<profile))==0 ||
                    before.Revisions[profile]!=ownRevision || before.Crcs[profile]!=savedCrc ||
                    !RgbControlsMatch(before,profile,brightness,speed,enabled)))
                    throw new InvalidDataException("Сохранённая сцена или параметры NumPad изменились до подключения пары.");
                if(!ProbeNumLayers(session,token))throw new NotSupportedException("NumPad не подтвердил поддержку схемы RGB 3.");
                if(UploadNumRgb(session,before,profile,snapshot,crc,brightness,speed,enabled,RgbDestination.Temporary,token)!=1)
                    throw new IOException("NumPad не подтвердил временную загрузку RGB в RAM.");
                // The firmware releases an unjoined temporary profile after three seconds.
                // JOIN must be the next command after COMMIT on this same handle.
                token.ThrowIfCancellationRequested();
                if(phase!=null)phase.Apply(join);
                byte[] reply=RgbLinkReply(session,join,token);
                if(reply[9]!=1||reply[10]!=0)throw new NumLayersLinkException(reply[10]);
                if(!NumLayersSignature(reply)||reply[33]!=profile||Wire.U32(reply,21)!=Wire.U32(join,4)||reply[37]!=join[2]||
                    reply[34]!=brightness||reply[35]!=speed||reply[36]!=(enabled?1:0))
                    throw new IOException("NumPad не подтвердил применение временного профиля и уровней RGB.");
                NumRgbState after=RgbInfo(session,token);
                NumPreservedRgb.MatchInfo(before,after);
                var joined=new byte[24];Buffer.BlockCopy(reply,17,joined,0,joined.Length);
                return joined;
            });
        }
    }
}

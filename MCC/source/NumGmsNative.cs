using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
namespace MedvedControl.Firmware
{
    internal sealed class GmsNativeSession : IDisposable
    {
        private static readonly object ownerGate=new object();
        private static GmsNativeSession owner;
        private static readonly List<GmsNativeSession> uncertain=new List<GmsNativeSession>();
        private static int requestId;
        private readonly object io=new object(),writes=new object();
        private Process process;private Task<string> errorOutput;private bool disposed;
        private string sourcePath,romPath;private bool mutationActive,removedDuringMutation;
        private readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=1048576};
        internal NumRomWorker.Endpoint Endpoint {get;private set;}
        internal bool StoppedInRom {get;private set;}
        internal bool IsOpen {get{lock(io)return !disposed&&process!=null&&!process.HasExited;}}
        internal static bool TransportOwned {get{lock(ownerGate)return owner!=null;}}
        internal static bool Owned {get{lock(ownerGate)return owner!=null||uncertain.Count!=0;}}
        private bool MatchesPath(string path){return !String.IsNullOrEmpty(path)&&(String.Equals(path,sourcePath,StringComparison.OrdinalIgnoreCase)||String.Equals(path,romPath,StringComparison.OrdinalIgnoreCase));}
        internal static void RequireCertain(string path)
        {
            lock(ownerGate)foreach(var session in uncertain)if(String.IsNullOrEmpty(path)||session.MatchesPath(path))
                throw new IOException("Результат записи GMS не определён. Физически переподключите GMS перед следующей операцией.");
        }
        internal static void Removed(string path)
        {
            bool changed=false;lock(ownerGate){
                if(owner!=null&&owner.mutationActive&&owner.MatchesPath(path))owner.removedDuringMutation=true;
                for(int i=uncertain.Count-1;i>=0;i--)if(uncertain[i].MatchesPath(path)){uncertain.RemoveAt(i);changed=true;}
            }
            if(changed)NotifyReleased();
        }
        private void BeginMutation(){lock(ownerGate){mutationActive=true;removedDuringMutation=false;}}
        private void EndMutation(bool unknown){lock(ownerGate){if(unknown&&!removedDuringMutation&&!uncertain.Contains(this))uncertain.Add(this);mutationActive=false;}}
        private static void NotifyReleased(){var notify=Released;if(notify!=null)try{notify();}catch(Exception){}}
        internal static Action Released;
        private static string PreparedExecutable()
        {
            string pin=GmsNativeBuildHash.Sha256;
            if(pin==null||pin.Length!=64)throw new IOException("Сборка модуля GMS не подтверждена.");
            string source=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Resources","Native","MEDVED_GMS_NATIVE_019.exe");
            if(!File.Exists(source))throw new FileNotFoundException("Отсутствует штатный модуль GMS. Запустите ПО из полной папки сборки.",source);
            NumPreservedRgb.CheckPath(source);
            if(MedvedControl.SoftwareUpdates.HashFile(source)!=pin)throw new IOException("Контрольная сумма исходного модуля GMS не совпала.");
            string folder=Path.Combine(Program.DataRoot,"runtime","GMS_NATIVE_019",pin);NumPreservedRgb.CheckPath(folder);Directory.CreateDirectory(folder);NumPreservedRgb.CheckPath(folder);
            string target=Path.Combine(folder,"MEDVED_GMS_NATIVE_019.exe");NumPreservedRgb.CheckPath(target);
            if(!File.Exists(target))File.Copy(source,target,false);
            return target;
        }
        internal GmsNativeSession()
        {
            lock(ownerGate){if(owner!=null)throw new IOException("Предыдущий сеанс GMS ещё завершается. Дождитесь освобождения загрузчика.");owner=this;}
            try{
                string file=PreparedExecutable();
                process=new Process{StartInfo=new ProcessStartInfo(file){WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                    StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8}};
                using(var verified=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    using(var hash=System.Security.Cryptography.SHA256.Create())
                        if(BitConverter.ToString(hash.ComputeHash(verified)).Replace("-","").ToLowerInvariant()!=GmsNativeBuildHash.Sha256)
                            throw new IOException("Контрольная сумма модуля GMS не совпала.");
                    if(!process.Start())throw new IOException("Не удалось запустить штатный сеанс GMS.");
                }
                errorOutput=process.StandardError.ReadToEndAsync();
            }catch{Dispose();throw;}
        }
        internal NumRomWorker.Endpoint Call(string command,byte[] image,CancellationToken token,NumRomWorker.Endpoint expectedSource=null)
        {
            lock(io){
                if(disposed||process==null||process.HasExited)throw new IOException("Сеанс загрузчика GMS закрыт.");
                RequireCertain(expectedSource==null?(Endpoint==null?null:Endpoint.Path):expectedSource.Path);
                token.ThrowIfCancellationRequested();int id=Interlocked.Increment(ref requestId);if(id<=0)throw new IOException("Номер операции GMS исчерпан.");
                string body=json.Serialize(new{requestId=id,command=command,sourcePath=expectedSource==null?null:expectedSource.Path,image=image==null?null:Convert.ToBase64String(image),sha256=image==null?null:NumPreservedRgb.Hash(image)});
                Process child=process;bool mutation=command=="program"||command=="clean",unknown=false;
                if(mutation)BeginMutation();
                try{
                // A lost receipt after a mutation might leave the native ROM raw receiver active.
                // Keep only this physical session uncertain until its real USB removal.
                if(mutation)unknown=true;
                lock(writes){child.StandardInput.WriteLine(body);child.StandardInput.Flush();}
                string stopBody="{\"requestId\":"+id.ToString(System.Globalization.CultureInfo.InvariantCulture)+",\"command\":\"stop\"}";
                using(var cancel=token.Register(delegate{
                    try{lock(writes){child.StandardInput.WriteLine(stopBody);child.StandardInput.Flush();}}
                    catch(IOException){}catch(InvalidOperationException){}
                })){
                var line=new StringBuilder();for(;;){int ch=process.StandardOutput.Read();if(ch<0)throw new IOException("Штатный сеанс GMS завершился без подтверждения.");if(ch==10)break;if(line.Length>=200000)throw new IOException("Слишком большой ответ сеанса GMS.");if(ch!=13)line.Append((char)ch);}
                var reply=json.Deserialize<Dictionary<string,object>>(line.ToString());object raw;
                if(reply==null||!reply.TryGetValue("requestId",out raw)||Convert.ToInt64(raw)!=id||!reply.TryGetValue("kind",out raw)||!String.Equals(raw as string,command,StringComparison.Ordinal))
                    throw new IOException("Ответ GMS относится к другой операции.");
                if(!reply.TryGetValue("ok",out raw)||!(raw is bool)||(bool)raw==false){
                    if(mutation)unknown=!reply.TryGetValue("uncertain",out raw)||!(raw is bool)||(bool)raw;
                    token.ThrowIfCancellationRequested();string error=reply.TryGetValue("error",out raw)?raw as string:null;throw new IOException("GMS: "+(error??"операция не подтверждена"));}
                StoppedInRom=reply.TryGetValue("stopped",out raw)&&raw is bool&&(bool)raw;
                var endpoint=new NumRomWorker.Endpoint{Path=(string)reply["path"],Product=Convert.ToUInt16(reply["product"]),Revision=Convert.ToUInt16(reply["revision"]),
                    UsagePage=Convert.ToUInt16(reply["usagePage"]),Usage=Convert.ToUInt16(reply["usage"]),FeatureBytes=Convert.ToUInt16(reply["featureBytes"]),InputBytes=Convert.ToUInt16(reply["inputBytes"]),
                    Hub=(string)reply["location"],Model=NumPadModel.GMS,InPlaceIsp=(command!="program"||StoppedInRom)&&Convert.ToUInt16(reply["product"])==0x8006};
                if(String.IsNullOrEmpty(endpoint.Path)||endpoint.FeatureBytes!=65||endpoint.Product!=0x8006&&endpoint.Product!=0x7040||
                    endpoint.Product==0x8006&&(endpoint.UsagePage!=0xff13||endpoint.Usage!=1))throw new IOException("Неверные метаданные подтверждённого GMS.");
                Endpoint=endpoint;
                if(command=="boot"||command=="resume"){
                    sourcePath=reply.TryGetValue("sourcePath",out raw)?raw as string:null;romPath=endpoint.Path;
                    if(String.IsNullOrEmpty(sourcePath)||
                        command=="resume"&&(expectedSource==null||
                            !String.Equals(sourcePath,expectedSource.Path,StringComparison.OrdinalIgnoreCase)||
                            !String.Equals(endpoint.Path,expectedSource.Path,StringComparison.OrdinalIgnoreCase)||
                            endpoint.Product!=expectedSource.Product||!endpoint.Rom))
                        throw new IOException("Не подтверждён исходный интерфейс GMS.");
                    token.ThrowIfCancellationRequested();
                }
                unknown=false;return endpoint;
                }
                }finally{if(mutation)EndMutation(unknown);}
            }
        }
        public void Dispose()
        {
            Process child;lock(io){if(disposed)return;disposed=true;child=process;process=null;try{if(child!=null)child.StandardInput.Close();}catch(IOException){}catch(InvalidOperationException){}}
            if(child==null){Release();return;}
            bool exited=false;try{exited=child.WaitForExit(1000);}catch(InvalidOperationException){exited=true;}
            if(exited){DrainErrors();child.Dispose();Release();return;}
            // No Kill/forced native handle close. Keep the owner rooted until
            // its real process and native calls have completed.
            Task.Run(delegate{try{child.WaitForExit();DrainErrors();}finally{child.Dispose();Release();}});
        }
        private void DrainErrors(){try{if(errorOutput!=null)errorOutput.GetAwaiter().GetResult();}catch(IOException){}catch(ObjectDisposedException){}}
        private void Release(){bool released=false;lock(ownerGate)if(owner==this){owner=null;released=true;}if(released)NotifyReleased();}
    }
    internal sealed partial class NumRomWorker
    {
        private NumPreservedRgb GmsSnapshot(CancellationToken token,bool optional,out Endpoint source)
        {
            Target target=Select(Capture(token),null);source=target==null?null:target.User;
            if(source==null||target.Rom!=null)throw new IOException("Для нового сеанса GMS подключите устройство в рабочем режиме.");
            GmsNativeSession.RequireCertain(source.Path);
            if(source.Product!=0x8006)throw new IOException("Модель рабочего GMS не подтверждена.");
            string version;bool modern=GmsImageProof.TryIdentity(source.IdentityString,source.Revision,out version);
            if(source.Revision==0x0106&&!modern)return new NumPreservedRgb(new byte[NumPreservedRgb.Bytes]);
            if(!modern){
                if(optional)return null;throw new IOException("Настройки этой прошивки GMS не распознаны; BOOT доступен отдельно.");}
            using(var session=new FeatureSession(source)){ConfirmUser(session,token);return CaptureRgb(session,token);}
        }
        private PreservationContext GmsContext(PreservationContext previous,CancellationToken token,Action<int,string> progress,bool optional)
        {
            if(previous!=null){if(previous.endpoint.Model!=NumPadModel.GMS||previous.gms==null)throw new IOException("Живой сеанс принадлежит другой модели NumPad.");return previous;}
            Endpoint source=null;NumPreservedRgb snapshot;
            try{snapshot=GmsSnapshot(token,optional,out source);}catch(OperationCanceledException){throw;}catch(Exception){if(!optional)throw;snapshot=null;}
            var native=new GmsNativeSession();
            try{Progress(progress,5,"Штатный переход GMS в BOOT — механизм GMS флешера 0.19.");Endpoint boot=native.Call("boot",null,token,source);
                return new PreservationContext(boot,null,snapshot,false){gms=native};}
            catch{native.Dispose();throw;}
        }
        private Task GmsBoot(CancellationToken cancellation,Action<int,string> progress,PreservationContext previous,string recoveryRoot)
        {
            return Start(cancellation,delegate(CancellationToken token){
                var context=GmsContext(previous,token,progress,true);if(previous!=null)context.gms.Call("boot",null,token);preservation=context;StoppedInRom=true;
                Progress(progress,100,"GMS находится в подтверждённом штатном BOOT. Запись и очистка не запускались.");
            });
        }
        private Task GmsClean(CancellationToken cancellation,Action<int,string> progress,PreservationContext previous)
        {
            return Start(cancellation,delegate(CancellationToken token){
                PreservationContext context=GmsContext(previous,token,progress,true);
                try{lock(gate){token.ThrowIfCancellationRequested();programmingCommitted=true;}
                    context.gms.Call("clean",null,token);StoppedInRom=true;
                    var clean=new PreservationContext(context.gms.Endpoint,null,new NumPreservedRgb(new byte[NumPreservedRgb.Bytes]),true){gms=context.gms};context.gms=null;preservation=clean;
                    Progress(progress,100,"GMS полностью очищен, SUM16 совпала; устройство оставлено в штатном BOOT.");
                }finally{context.Dispose();}
            });
        }
        private PreservationContext GmsProgramContext(PreservationContext previous,CancellationToken token,Action<int,string> progress)
        {
            Endpoint direct=previous==null?FindProgramRom(Select(Capture(token),null),token):null;
            if(direct==null)return GmsContext(previous,token,progress,false);
            var native=new GmsNativeSession();
            try{
                Progress(progress,5,"Проверка уже открытого BOOT GMS.");
                Endpoint rom=native.Call("resume",null,token,direct);
                return new PreservationContext(rom,null,null,false){gms=native};
            }catch{native.Dispose();throw;}
        }
        private Task GmsProgram(NumFirmwareImage image,CancellationToken cancellation,Action<int,string> progress,
            PreservationContext previous,string recoveryRoot,Func<NumPadModel,bool> confirmDefaults)
        {
            GmsImageProof.Validate(image.CopyBytes(),true);
            return Start(cancellation,delegate(CancellationToken token){
                PreservationContext context=GmsProgramContext(previous,token,progress);
                bool defaults=!context.CanInstall;
                Endpoint returned;NumPreservedRgb snapshot=context.rgb;
                try{
                    if(defaults){
                        ConfirmNumDefaults(confirmDefaults,token);
                        snapshot=NumPreservedRgb.FromImage(image);
                    }
                    NumFirmwareImage merged=defaults?image:image.WithRgb(snapshot.Raw);
                    if(!defaults) snapshot.SaveRecovery(recoveryRoot,image,merged,context.endpoint.Hub,context.endpoint.Port,context.endpoint.Device,token);
                    lock(gate){token.ThrowIfCancellationRequested();programmingCommitted=true;}
                    Progress(progress,10,"Запись GMS. Не отключайте устройство.");returned=context.gms.Call("program",merged.CopyBytes(),token);
                    if(context.gms.StoppedInRom){StoppedInRom=true;preservation=context;context=null;throw new OperationCanceledException("Запись и SUM16 завершены. GMS оставлен в BOOT по запросу остановки.",token);}
                }finally{if(context!=null)context.Dispose();}
                using(var user=new FeatureSession(returned)){
                    ConfirmUser(user,CancellationToken.None);byte[] actual=ReadNvm(user,CancellationToken.None);
                    if(!NumPreservedRgb.Equal(snapshot.Raw,actual))
                        throw new IOException(defaults?"GMS вернулся в рабочий режим, но настройки отличаются от образа.":
                            "GMS вернулся в рабочий режим, но настройки отличаются от подготовленного снимка. Резерв находится в Data/NumRecovery.");
                    snapshot.Match(RgbInfo(user,CancellationToken.None));snapshot.MatchConfig(InputRead(user,CancellationToken.None),true);
                }
                Progress(progress,100,defaults?"GMS прошит из BOOT. SUM16, запуск и начальные настройки проверены.":
                    "GMS записан; SUM16, возврат в USER и сохранённые настройки проверены.");
            });
        }
    }
}

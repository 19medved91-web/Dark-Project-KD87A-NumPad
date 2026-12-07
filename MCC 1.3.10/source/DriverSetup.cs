using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
namespace MedvedControl
{
    internal sealed class DriverSetupStatus {public bool legacyAvailable,busy;public string message="",error="";}
    internal sealed class DriverInstallResult {
        public string nonce,stage,message,error="";public bool success;public int selection;
        public Dictionary<string,string> components=new Dictionary<string,string>();
    }
    internal static class DriverSetup
    {
        internal static DriverSetupStatus Capture(string dataRoot)
        {return new DriverSetupStatus{legacyAvailable=true,busy=false,message="Имя KD изменяется средствами Windows. Службы не устанавливаются."};}
        internal static string CheckSelection(DriverSetupStatus status,int selection,bool kdConnected){
            if(selection!=1)return "Выберите имя клавиатуры для установки.";
            if(status.error!="")return status.message;
            if(!status.legacyAvailable)return "Изменение имени недоступно.";
            return kdConnected?null:"Подключите KD для изменения имени.";
        }
        internal static string OutputDirectory(string dataRoot,string nonce){
            Guid value;if(!Guid.TryParseExact(nonce,"N",out value))throw new ArgumentException("nonce");
            string parent=Path.Combine(dataRoot,"driver-setup"),root=Path.Combine(parent,nonce);
            foreach(string path in new[]{dataRoot,parent,root}){
                if(Directory.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Перенаправление Data запрещено.");
                Directory.CreateDirectory(path);
            }
            return root;
        }
        internal static async Task<DriverInstallResult> Install(string dataRoot,int selection){
            if(selection!=1)throw new ArgumentException("selection");
            string nonce=Guid.NewGuid().ToString("N"),pipeName="MEDVED_Identity_"+nonce,root=OutputDirectory(dataRoot,nonce);
            var security=new PipeSecurity();security.SetAccessRuleProtection(true,false);
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),PipeAccessRights.ReadWrite,AccessControlType.Allow));
            using(var pipe=new NamedPipeServerStream(pipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,4096,security))
            using(var timeout=new CancellationTokenSource()){
                var connected=Task.Factory.FromAsync(pipe.BeginWaitForConnection,pipe.EndWaitForConnection,null);
                Process child=await Task.Run(delegate{return Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    "--install-drivers 1 "+nonce){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=dataRoot});});
                using(child){
                    timeout.CancelAfter(30000);
                    using(timeout.Token.Register(delegate{pipe.Dispose();})){
                        await connected;
                        var backup=await IdentityWire.Read(pipe,nonce,timeout.Token);
                        if(backup.kind!="backup")throw new InvalidDataException(backup.error??"Не получена резервная копия имени KD.");
                        byte[] bytes=IdentityWire.Encode(backup);
                        // Only the unelevated parent writes files; backup is durable before APPLY.
                        using(var file=new FileStream(Path.Combine(root,"BACKUP.json"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)){
                            file.Write(bytes,0,bytes.Length);file.Flush(true);
                        }
                        await IdentityWire.Write(pipe,new IdentityMessage{nonce=nonce,kind="apply"},timeout.Token);
                        var reply=await IdentityWire.Read(pipe,nonce,timeout.Token);
                        if(reply.kind!="result")throw new InvalidDataException("Неверный результат изменения имени.");
                        var result=new DriverInstallResult{nonce=nonce,selection=1,success=reply.success,error=reply.error??"",stage="Имя KD",
                            message=reply.success?"Имя KD подтверждено Windows.":"Изменение имени не подтверждено: "+reply.error};
                        result.components["Имя KD"]=reply.success?"Установлено":"Не подтверждено";
                        File.WriteAllText(Path.Combine(root,"RESULT.json"),new JavaScriptSerializer().Serialize(result),new UTF8Encoding(false));return result;
                    }
                }
            }
        }
        internal static int RunElevated(string selectionText,string nonce){
            Guid id;if(selectionText!="1"||!Guid.TryParseExact(nonce,"N",out id))return 2;
            if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))return 5;
            try{return RunIdentity(nonce).GetAwaiter().GetResult();}catch(Exception){return 1;}
        }
        // Fixed native property only: no privileged file writes or scripts.
        private static async Task<int> RunIdentity(string nonce){
            using(var pipe=new NamedPipeClientStream(".","MEDVED_Identity_"+nonce,PipeDirection.InOut,PipeOptions.Asynchronous))
            using(var timeout=new CancellationTokenSource(30000)){
                pipe.Connect(30000);
                using(timeout.Token.Register(delegate{pipe.Dispose();})){
                    string failure=null;
                    try{
                        var ids=KeyboardIdentityNative.FindPresent(IdentityWire.Prefix);
                        if(ids.Length==0||ids.Length>16)throw new InvalidOperationException("Подключите один или несколько KD.");
                        var entries=new IdentityEntry[ids.Length];
                        for(int i=0;i<ids.Length;i++)entries[i]=new IdentityEntry{instanceId=ids[i],friendlyName=KeyboardIdentityNative.GetFriendlyName(ids[i])};
                        await IdentityWire.Write(pipe,new IdentityMessage{nonce=nonce,kind="backup",entries=entries},timeout.Token);
                        var consent=await IdentityWire.Read(pipe,nonce,timeout.Token);if(consent.kind!="apply")return 2;
                        foreach(var entry in entries){
                            KeyboardIdentityNative.SetFriendlyName(entry.instanceId,IdentityWire.Name);
                            if(KeyboardIdentityNative.GetFriendlyName(entry.instanceId)!=IdentityWire.Name)throw new InvalidOperationException("Windows не подтвердила имя KD.");
                        }
                    }catch(Exception ex){failure=ex.Message;}
                    if(pipe.IsConnected&&!timeout.IsCancellationRequested)
                        await IdentityWire.Write(pipe,new IdentityMessage{nonce=nonce,kind="result",success=failure==null,error=failure},timeout.Token);
                    return failure==null?0:1;
                }
            }
        }
    }
}

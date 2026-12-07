using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
namespace MedvedControl
{
    internal static class DriverSetupChecks
    {
        private static bool Reject(Action action){try{action();return false;}catch(ArgumentException){return true;}catch(InvalidDataException){return true;}catch(IOException){return true;}}
        internal static object Check(string directory)
        {
            var checks=new Dictionary<string,bool>();string nonce=new string('a',32);
            var entry=new IdentityEntry{instanceId=@"USB\VID_0C45&PID_8009\TEST",friendlyName="Original KD"};
            var message=new IdentityMessage{nonce=nonce,kind="backup",entries=new[]{entry}};
            byte[] encoded=IdentityWire.Encode(message);
            checks["Identity backup roundtrip"]=IdentityWire.Decode(encoded,nonce).entries[0].friendlyName==entry.friendlyName;
            checks["Wrong nonce rejected"]=Reject(delegate{IdentityWire.Decode(encoded,new string('b',32));});
            checks["NUM target rejected"]=!IdentityWire.Allowed(@"USB\VID_0C45&PID_8007\TEST");
            checks["HID child rejected"]=!IdentityWire.Allowed(@"USB\VID_0C45&PID_8009&MI_03\TEST");
            checks["NUL target rejected"]=!IdentityWire.Allowed(entry.instanceId+"\0");
            checks["Oversized payload rejected"]=Reject(delegate{IdentityWire.Decode(new byte[65537],nonce);});
            message.entries=new[]{entry,entry};
            checks["Duplicate backup rejected"]=Reject(delegate{IdentityWire.Decode(IdentityWire.Encode(message),nonce);});
            message.entries=new[]{entry};message.kind="execute";
            checks["Arbitrary action rejected"]=Reject(delegate{IdentityWire.Decode(IdentityWire.Encode(message),nonce);});message.kind="backup";
            using(var stream=new MemoryStream()){
                IdentityWire.Write(stream,message,CancellationToken.None).GetAwaiter().GetResult();
                byte[] frame=stream.ToArray();stream.Position=0;
                checks["Bounded IPC frame roundtrip"]=IdentityWire.Read(stream,nonce,CancellationToken.None).GetAwaiter().GetResult().entries[0].instanceId==entry.instanceId;
                bool truncated=true;
                for(int i=0;i<frame.Length;i++)using(var shortStream=new MemoryStream(frame,0,i))
                    truncated &= Reject(delegate{IdentityWire.Read(shortStream,nonce,CancellationToken.None).GetAwaiter().GetResult();});
                checks["Every truncated frame rejected"]=truncated;
            }
            string root=DriverSetup.OutputDirectory(directory,nonce);
            checks["Only local output directory"]=LocalStorage.SamePath(root,Path.Combine(directory,"driver-setup",nonce));
            checks["Invalid output token rejected"]=Reject(delegate{DriverSetup.OutputDirectory(directory,"../bad");});
            var status=new DriverSetupStatus{legacyAvailable=true};
            checks["Identity enabled only with KD"]=DriverSetup.CheckSelection(status,1,true)==null&&DriverSetup.CheckSelection(status,1,false)!=null;
            checks["Removed component masks rejected"]=DriverSetup.CheckSelection(status,2,true)!=null&&DriverSetup.CheckSelection(status,3,true)!=null&&DriverSetup.CheckSelection(status,7,true)!=null;
            checks["Invalid privileged invocation has no system access"]=DriverSetup.RunElevated("7","invalid")==2;
            bool passed=true;foreach(bool value in checks.Values)passed &= value;
            return new{passed,checks,systemInstallPerformed=false,provenance="COMPILED_IDENTITY_IPC_AND_LOCAL_FILES_ONLY"};
        }
    }
}

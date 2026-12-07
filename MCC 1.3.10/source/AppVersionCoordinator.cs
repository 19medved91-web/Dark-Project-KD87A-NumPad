using System;
namespace MedvedControl.EventProtocol
{
    internal sealed partial class EventController
    {
        private byte[] applicationVersion;
        private sealed partial class Link {internal bool AppVersionPending,AppVersionConfirmed;}
        // Called from the actual executing assembly metadata, once at startup.
        internal void SetApplicationVersion(Version version)
        {
            if(version==null||version.Major<0||version.Major>255||version.Minor<0||version.Minor>255||version.Build<0||version.Build>255||
                (version.Major==0&&version.Minor==0&&version.Build==0))return;
            if(applicationVersion!=null&&applicationVersion[0]==version.Major&&applicationVersion[1]==version.Minor&&applicationVersion[2]==version.Build)return;
            applicationVersion=new byte[]{(byte)version.Major,(byte)version.Minor,(byte)version.Build};
            foreach(var pair in links){var l=pair.Value;l.AppVersionPending=l.Target==1;l.AppVersionConfirmed=false;if(l.Waiting==null&&l.Known)Next(pair.Key,l);}
        }
        internal bool ApplicationVersionConfirmed(string id)
        {Link l;return links.TryGetValue(id,out l)&&l.Known&&l.AppVersionConfirmed&&!l.AppVersionPending;}
        private bool NextAppVersion(string id,Link l)
        {
            if(!l.AppVersionPending||l.Waiting!=null||!l.Known||l.Orphan!=0||l.FnActive||l.MacroActive!=null)return false;
            l.AppVersionPending=false;
            if(l.Target!=1||applicationVersion==null||l.Capabilities==null||(l.Capabilities.Features&262144u)==0)return false;
            Send(id,l,33,0,new byte[]{1,applicationVersion[0],applicationVersion[1],applicationVersion[2]});return true;
        }
        private bool ReplyAppVersion(string id,Link l,byte[] request,byte[] reply)
        {
            if(request[5]!=33)return false;
            if(reply[7]!=8||reply[29]!=1||reply[30]!=1||reply[31]!=0||reply[35]!=0||
                reply[32]!=request[29]||reply[33]!=request[30]||reply[34]!=request[31]){
                CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid CC version event receipt");return true;
            }
            l.Waiting=null;l.AppVersionConfirmed=true;Next(id,l);return true;
        }
    }
}

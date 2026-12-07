using System;
namespace MedvedControl.EventProtocol
{
    internal sealed partial class EventController
    {
        private sealed partial class Link
        {internal byte BootMode;internal string BootError;}
        internal bool FirmwareMaintenance {get{return kdFirmwareMaintenance;}}
        internal void SetFirmwareMaintenance(bool active)
        {
            kdFirmwareMaintenance=active;
            if(!active)foreach(var pair in links)if(pair.Value.Target==1&&pair.Value.Known)Next(pair.Key,pair.Value);
        }
        internal bool CanEnterBoot(string id)
        {
            Link l;return !stopped&&links.TryGetValue(id,out l)&&l.Target==1&&l.BootMode==0&&
                l.Known&&l.Error==null&&l.Capabilities!=null&&(l.Capabilities.Features&32768u)!=0&&
                l.FirmwareRead==null&&l.AssetClear==null&&l.Media==null&&l.DisplayResources==null&&!l.AssetClearFailed&&l.Waiting==null&&!l.SavePending&&l.Orphan==0&&(l.Pending==0||kdFirmwareMaintenance)&&l.Blob==null&&!l.FnActive&&l.MacroActive==null;
        }
        // Legacy FF13 and MVE2 share EP0 on one physical KD. Reserve that
        // device's protocol channel before the stock handoff; no sibling writer.
        // FF13 is independently identified by USB discovery. Its stock command
        // does not require a successful MVE2 version/capability exchange.
        internal bool CanReserveLegacyBoot(string id)
        {
            Link l;return !stopped&&links.TryGetValue(id,out l)&&l.Target==1&&l.BootMode==0&&
                l.FirmwareRead==null&&l.AssetClear==null&&l.Media==null&&l.DisplayResources==null&&!l.AssetClearFailed&&
                l.Waiting==null&&!l.SavePending&&l.Orphan==0&&l.Blob==null&&!l.FnActive&&l.MacroActive==null;
        }
        internal bool ReserveLegacyBoot(string id,uint connection)
        {
            Link l;if(!CanReserveLegacyBoot(id)||!links.TryGetValue(id,out l)||l.Connection!=connection)return false;
            l.BootMode=3;l.BootError=null;return true;
        }
        internal void LegacyBootEventsPaused(string id,uint connection)
        {
            Link l;if(!links.TryGetValue(id,out l)||l.Connection!=connection||l.BootMode!=3)return;
            l.ProfileStreamReady=false;l.ProfileQuery=HasProfiles(l);l.DisplayStreamReady=false;
        }
        // Only a handoff which never attempted a native write can be canceled
        // back to USER. An ambiguous sent BOOT retains its ROM recovery guard.
        internal bool CancelUnsentLegacyBoot(string id,uint connection)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||l.BootMode!=3)return false;
            l.BootMode=0;l.BootError=null;Next(id,l);return true;
        }
        internal bool EnterBoot(string id,uint connection)
        {
            Link l;if(!CanEnterBoot(id)||!links.TryGetValue(id,out l)||l.Connection!=connection)return false;
            l.BootMode=1;l.BootError=null;Send(id,l,29,0,new byte[]{1,0,0,0});
            return l.BootMode!=0;
        }
        internal byte BootMode(string id){Link l;return links.TryGetValue(id,out l)?l.BootMode:(byte)0;}
        internal string BootError(string id){Link l;return links.TryGetValue(id,out l)?l.BootError:null;}
        private bool ReplyBoot(string id,Link l,byte[] request,byte[] response)
        {
            if(request[5]!=29)return false;
            if(response[28]!=0){
                l.BootMode=0;l.BootError="Переход в boot отклонён устройством: "+response[28];
                if(response[28]==5){l.Waiting=null;Next(id,l);}
                else CommandFailed(id,l.Connection,Wire.U32(request,8),l.BootError);
                return true;
            }
            if(response[7]!=8||response[29]!=1||response[30]!=1||response[31]!=0||
                response[32]!=0x40||response[33]!=0x71||response[34]!=0||response[35]!=0){
                CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid BOOT receipt");return true;
            }
            l.Waiting=null;l.BootMode=2;l.Known=false;
            // This confirms the USER request, not re-enumeration in ROM.
            // The same endpoint must not receive any more ordinary commands.
            return true;
        }
    }
}

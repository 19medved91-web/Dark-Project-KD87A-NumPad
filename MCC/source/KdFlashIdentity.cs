using System;

namespace MedvedControl.EventProtocol
{
    internal sealed class KdFlashIdentityReply
    {
        internal byte Manufacturer,MemoryType,Density;
        internal bool Pending;
        internal string Error;
    }

    internal sealed partial class EventController
    {
        internal const byte KdFlashIdentityOperation=46;
        internal Func<string,uint,uint,bool> CancelPendingKdFlashIdentityIo;
        private sealed partial class Link
        {internal Action<KdFlashIdentityReply> FlashIdentityReply;}

        internal bool ReadKdFlashIdentity(string id,uint connection,string confirmedModel,Action<KdFlashIdentityReply> completed)
        {
            Link l;
            // Empty op46 reads the cached identity if this main firmware implements it.
            if((confirmedModel!="GMS"&&confirmedModel!="GAM")||completed==null||kdFirmwareMaintenance||!Ready(id)||!CanReserveLegacyBoot(id)||
                !links.TryGetValue(id,out l)||l.Connection!=connection||!l.StockTransport||l.Target!=1||
                l.Capabilities.Features==0x20008044u||
                l.KeyRemap!=null||l.FlashIdentityReply!=null)return false;
            l.FlashIdentityReply=completed;
            Send(id,l,KdFlashIdentityOperation,0,new byte[0]);
            return true;
        }

        internal void KdFlashIdentityTimedOut(string id,uint connection,Action<KdFlashIdentityReply> completed)
        {
            Link l;
            if(!links.TryGetValue(id,out l)||l.Connection!=connection||l.FlashIdentityReply!=completed||
                l.Waiting==null||l.Waiting[5]!=KdFlashIdentityOperation)return;
            uint sequence=Wire.U32(l.Waiting,8);
            // If Windows still owns the exchange, its completion releases the mailbox
            // before CommandFailed/Reply can dispatch the next command.
            if(CancelPendingKdFlashIdentityIo!=null&&CancelPendingKdFlashIdentityIo(id,connection,sequence))return;
            CommandFailed(id,connection,sequence,"Истекло ожидание ответа KD на запрос JEDEC.");
        }

        private static void CancelKdFlashIdentity(Link l,string reason)
        {
            var completed=l.FlashIdentityReply;l.FlashIdentityReply=null;
            if(completed!=null)completed(new KdFlashIdentityReply{Error=reason});
        }

        private static bool FailKdFlashIdentity(Link l,string reason)
        {
            if(l.FlashIdentityReply==null||l.Waiting==null||l.Waiting[5]!=KdFlashIdentityOperation)return false;
            l.Waiting=null;
            CancelKdFlashIdentity(l,reason);
            return true;
        }

        private bool ReplyKdFlashIdentity(string id,Link l,byte[] request,byte[] response)
        {
            if(request[5]!=KdFlashIdentityOperation)return false;
            var completed=l.FlashIdentityReply;
            l.FlashIdentityReply=null;l.Waiting=null;
            if(completed==null){Next(id,l);return true;}
            var result=new KdFlashIdentityReply();
            if(response[7]!=8||response[29]!=1||response[33]!=0||response[34]!=0||response[35]!=0)
                result.Error="KD не вернула идентификатор внешней памяти.";
            else if(response[28]==10&&response[30]==0&&response[31]==0&&response[32]==0)
                result.Pending=true;
            else if(response[28]!=0)
                result.Error=response[28]==4?"Канал KD занят.":"Идентификатор внешней памяти KD недоступен.";
            else if(response[30]==0||response[30]==0xff||response[32]==0||response[32]==0xff)
                result.Error="Недействительный JEDEC.";
            else{
                result.Manufacturer=response[30];result.MemoryType=response[31];result.Density=response[32];
            }
            completed(result);
            Next(id,l);
            return true;
        }
    }
}

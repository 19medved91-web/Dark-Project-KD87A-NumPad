using System;
using System.IO;
namespace MedvedControl.EventProtocol
{
    internal sealed class KdAssetClearStatus
    {
        internal const uint Feature=0x20000000u,TotalSectors=4096u,CapacityBytes=0x1000000u,
            FullClearJedec=0x184068u,GmsFullClearJedec=0x182085u;
        internal byte Phase,ErrorCode;
        internal bool Busy,ReportUnavailable;
        internal uint Verified,Total,Cursor,Jedec,Capacity;
        internal string Error,ErrorDetails;
        internal byte[] RawResponse;
        internal bool Done {get{return Error==null&&!ReportUnavailable&&Phase==2&&Verified==TotalSectors&&Total==TotalSectors&&Cursor==0&&Capacity==CapacityBytes;}}
        internal static KdAssetClearStatus Parse(byte[] request,byte[] response)
        {return Parse(request,response,FullClearJedec);}
        internal static KdAssetClearStatus Parse(byte[] request,byte[] response,uint expectedJedec)
        {
            if(expectedJedec!=FullClearJedec&&expectedJedec!=GmsFullClearJedec)
                throw new ArgumentOutOfRangeException("expectedJedec");
            if(!Wire.Valid(request)||request[5]!=32||request[6]!=1||request[7]!=4||Wire.U32(request,24)!=0||Wire.U32(request,28)>1||
                !Wire.Valid(response)||response[5]!=160||response[6]!=1||
                Wire.U32(response,8)!=Wire.U32(request,8)||Wire.U64(response,12)!=Wire.U64(request,12)||
                Wire.U32(response,20)!=Wire.U32(request,20)||Wire.U32(response,24)!=0)
                throw new InvalidDataException("KD не подтвердил очистку внешней памяти.");
            // STATUS_STALE has no report body. It must not reset the last
            // confirmed geometry/progress, or turn a poll into another start.
            if(response[7]==1&&response[28]==10)
                return new KdAssetClearStatus{ReportUnavailable=true,RawResponse=(byte[])response.Clone()};
            if(response[7]!=24||response[28]!=0||response[29]!=2)
                throw new InvalidDataException("KD не подтвердил очистку внешней памяти.");
            var s=new KdAssetClearStatus{Phase=response[30],ErrorCode=response[31],Verified=Wire.U32(response,32),Total=Wire.U32(response,36),
                Cursor=Wire.U32(response,40),Jedec=Wire.U32(response,44),Capacity=Wire.U32(response,48),RawResponse=(byte[])response.Clone()};
            bool validId=s.Jedec==expectedJedec;
            bool unknownGeometry=s.Phase==1&&s.Verified==0&&s.Cursor==0&&
                s.Jedec==0&&s.Capacity==0;
            bool activeGeometry=s.Phase==1&&validId&&s.Capacity==CapacityBytes&&s.Verified<TotalSectors&&
                s.Cursor==s.Verified*4096u;
            if(s.Phase<1||s.Phase>3||s.Total!=TotalSectors||s.Verified>s.Total||(s.Jedec>>24)!=0||
                (s.Phase==3?s.ErrorCode==0:s.ErrorCode!=0)||
                (s.Phase==1&&!unknownGeometry&&!activeGeometry)||
                (s.Phase==2&&(!s.Done||!validId)))throw new InvalidDataException("Неверный результат проверки внешней памяти KD.");
            if(s.Phase==3){
                switch(s.ErrorCode){
                    case 1:s.Error="Истекло время ответа внешней памяти KD.";break;
                    case 2:s.Error="KD не подтвердила тип внешней памяти.";break;
                    case 3:s.Error="Внешняя память KD защищена от стирания.";break;
                    case 4:s.Error="Ошибка обмена с внешней памятью KD.";break;
                    case 5:s.Error="После стирания обнаружены данные в секторе SPI 0x"+s.Cursor.ToString("X6")+".";break;
                    case 6:s.Error="KD не подтвердила перезапись буфера дисплея.";break;
                    default:s.Error="Ошибка очистки внешней памяти KD: "+s.ErrorCode;break;
                }
            }
            return s;
        }
    }
    internal sealed partial class EventController
    {
        private sealed class AssetClearWork
        {
            internal Action<KdAssetClearStatus> Pending;
            internal uint Verified,Jedec,Capacity,Cursor,ExpectedJedec;
            internal byte Phase;
            internal string ErrorDetails;
        }
        private sealed partial class Link
        {internal AssetClearWork AssetClear;internal bool AssetClearFailed;internal byte[] AssetClearResponse;}
        internal bool AssetClearSupported(string id)
        {Link l;return links.TryGetValue(id,out l)&&l.Target==1&&l.Capabilities!=null&&(l.Capabilities.Features&KdAssetClearStatus.Feature)!=0;}
        internal bool CleanupRuntimeConfirmed(string id,uint connection)
        {
            Link l;
            if(!links.TryGetValue(id,out l)||l.Connection!=connection||!l.StockTransport||l.Target!=1||
                !l.Known||l.Error!=null||l.Boot==0||l.Generation==0||l.Count!=85||l.InfoEffects!=0x1ff)return false;
            var caps=l.Capabilities;
            // Exact op10 contract of the selected SHA-pinned cleanup image. Normal
            // KD has RGB/theme features and cannot pass this restricted shape.
            // The caller also owns the original USB port and confirmed ROM write.
            return caps!=null&&caps.Target==1&&caps.Features==0x20008044u&&caps.BoardMapId==0x4b520001u&&
                caps.ProfileSchema==2&&caps.FnSchema==1&&caps.MacroSchema==0&&
                caps.KeyAddressSchema==1&&caps.RgbAddressSchema==1&&caps.Profiles==3&&
                caps.RgbSlots==85&&caps.KeySlots==88&&caps.Effects==0x1ff&&
                caps.MaxProfileBytes==2048&&caps.MaxFnBytes==184&&caps.MaxMacroBytes==0;
        }
        internal bool StartAssetClear(string id,uint connection,Action<KdAssetClearStatus> completed)
        {return StartAssetClear(id,connection,KdAssetClearStatus.FullClearJedec,completed);}
        internal bool StartAssetClear(string id,uint connection,uint expectedJedec,Action<KdAssetClearStatus> completed)
        {
            if(expectedJedec!=KdAssetClearStatus.FullClearJedec&&expectedJedec!=KdAssetClearStatus.GmsFullClearJedec)return false;
            Link l;if(completed==null||!CanEnterBoot(id)||!AssetClearSupported(id)||!links.TryGetValue(id,out l)||l.Connection!=connection)return false;
            l.AssetClearResponse=null;l.AssetClear=new AssetClearWork{Pending=completed,ExpectedJedec=expectedJedec};
            Send(id,l,32,0,new byte[]{1,0,0,0});return true;
        }
        internal byte[] AssetClearLastResponse(string id,uint connection)
        {
            Link l;
            return links.TryGetValue(id,out l)&&l.Connection==connection&&l.AssetClearResponse!=null?
                (byte[])l.AssetClearResponse.Clone():null;
        }
        internal bool PollAssetClear(string id,uint connection,Action<KdAssetClearStatus> completed)
        {
            Link l;if(stopped||completed==null||!links.TryGetValue(id,out l)||l.Connection!=connection||l.AssetClear==null||l.AssetClear.Pending!=null||l.Waiting!=null)return false;
            l.AssetClear.Pending=completed;Send(id,l,32,0,new byte[4]);return true;
        }
        internal void CancelAssetClear(string id,uint connection,string reason)
        {
            Link l;if(!links.TryGetValue(id,out l)||l.Connection!=connection||l.AssetClear==null)return;
            l.Error=reason??"Очистка внешней памяти прервана. Автоматического повторения нет.";l.Known=false;l.Waiting=null;CancelAssetWork(l,l.Error);
        }
        private static void CancelAssetWork(Link l,string reason)
        {
            var work=l.AssetClear;if(work==null)return;l.AssetClear=null;l.AssetClearFailed=true;
            var callback=work.Pending;work.Pending=null;
            if(callback!=null)callback(new KdAssetClearStatus{Error=reason??"KD отключён во время очистки внешней памяти.",
                ErrorDetails=work.ErrorDetails,RawResponse=l.AssetClearResponse==null?null:(byte[])l.AssetClearResponse.Clone()});
        }
        private bool ReplyAssetClear(string id,Link l,byte[] request,byte[] response)
        {
            if(request[5]!=32)return false;
            var work=l.AssetClear;
            if(work==null||work.Pending==null){CommandFailed(id,l.Connection,Wire.U32(request,8),"Unexpected asset clear response");return true;}
            l.AssetClearResponse=(byte[])response.Clone();
            if(Wire.U32(request,28)==1&&response[7]==1&&response[28]==4){
                l.Waiting=null;l.AssetClear=null;var completed=work.Pending;work.Pending=null;
                completed(new KdAssetClearStatus{Busy=true,RawResponse=(byte[])response.Clone()});return true;
            }
            try{
                var state=KdAssetClearStatus.Parse(request,response,work.ExpectedJedec);
                if(state.ReportUnavailable){
                    state.Phase=work.Phase;state.Verified=work.Verified;state.Total=KdAssetClearStatus.TotalSectors;
                    state.Cursor=work.Cursor;state.Jedec=work.Jedec;state.Capacity=work.Capacity;
                    l.Waiting=null;var available=work.Pending;work.Pending=null;available(state);return true;
                }
                if(state.Verified<work.Verified)throw new InvalidDataException("Счётчик проверенных секторов KD уменьшился.");
                if(state.Phase!=3&&((work.Jedec!=0&&state.Jedec!=work.Jedec)||(work.Capacity!=0&&state.Capacity!=work.Capacity)))
                    throw new InvalidDataException("Геометрия внешней памяти KD изменилась во время очистки.");
                work.Phase=state.Phase;work.Verified=state.Verified;work.Cursor=state.Cursor;
                work.Jedec=state.Jedec;work.Capacity=state.Capacity;l.Waiting=null;var completed=work.Pending;work.Pending=null;
                if(state.Done)l.AssetClear=null;
                else if(state.Error!=null){l.AssetClear=null;l.AssetClearFailed=true;l.Known=false;l.Error=state.Error;}
                completed(state); // Do not dispatch queued ordinary work between DONE and the caller's next firmware step.
            }catch(InvalidDataException ex){work.ErrorDetails=ex.ToString();CommandFailed(id,l.Connection,Wire.U32(request,8),ex.Message);}
            return true;
        }
    }
}

using System;
using System.IO;
namespace MedvedControl.EventProtocol
{
    internal sealed class DisplayResourcesStatus
    {
        internal const byte ThemeWindowDiscarded=11;
        internal bool Ready,Pending,MovieMedia,MovieProfiles;
        internal uint Crc,Total,Revision,Capacity;
        internal string Error;internal byte Status,DisplayStatus,MaximumThemeFormat,FrameCodec;
        internal static DisplayResourcesStatus Failed(string reason){return new DisplayResourcesStatus{Error=reason};}
        internal static DisplayResourcesStatus Read(byte[] packet)
        {
            if(packet[28]!=0){
                if(packet[7]!=1)throw new InvalidDataException("Неверный отказ установки ресурсов KD.");
                string error=packet[28]==4?"KD занята":packet[28]==2?"Сеанс ресурсов KD изменился":packet[28]==5?"Ресурсы дисплея не поддерживаются":"Ошибка установки ресурсов KD: "+packet[28];
                var failed=Failed(error);failed.Status=packet[28];return failed;
            }
            if(packet[7]!=16||packet[29]!=1||packet[30]>1||packet[31]>1)throw new InvalidDataException("Неверное подтверждение ресурсов KD.");
            var value=new DisplayResourcesStatus{Ready=packet[30]!=0,Pending=packet[31]!=0,Crc=Wire.U32(packet,32),Total=Wire.U32(packet,36),Revision=Wire.U32(packet,40)};
            if(value.Total<33||value.Total>4056||value.Revision==0||value.Revision>0xffffu||(value.Revision&15)>9||((value.Revision>>4)&15)>9||((value.Revision>>8)&15)>9||((value.Revision>>12)&15)>9)throw new InvalidDataException("Неверная геометрия ресурсов KD.");
            return value;
        }
    }
    internal sealed partial class EventController
    {
        private sealed class DisplayResourcesWork
        {internal Action<DisplayResourcesStatus> Reply;internal uint Transaction;internal byte Operation;internal string ReceiptError;}
        private sealed partial class Link
        {
            internal DisplayResourcesWork DisplayResources;internal bool DisplayStreamReady;
            internal byte NegotiatedThemeFormat;
            internal DeviceCapabilities NegotiatedThemeCapabilities;
        }
        private static bool HasDisplayResources(Link l)
        {return l.StockTransport&&l.Target==1&&l.Capabilities!=null&&l.Capabilities.DisplayResources;}
        internal bool DisplayResourcesSupported(string id)
        {Link l;return links.TryGetValue(id,out l)&&l.Known&&l.Error==null&&HasDisplayResources(l);}
        internal bool DisplayResourcesReady(string id)
        {Link l;return DisplayResourcesSupported(id)&&links.TryGetValue(id,out l)&&l.DisplayStreamReady&&l.Waiting==null&&l.BootMode==0&&l.Orphan==0&&l.Blob==null&&!l.FnActive&&l.MacroActive==null&&l.FirmwareRead==null&&l.AssetClear==null&&l.Media==null&&l.DisplayResources==null;}
        internal bool StoreThemeRecoverySupported(string id)
        {Link l;return links.TryGetValue(id,out l)&&l.Capabilities!=null&&l.Capabilities.StoreThemeRecovery;}
        internal bool StoreThemeFastUploadSupported(string id)
        {Link l;return links.TryGetValue(id,out l)&&HasDisplayResources(l)&&l.Capabilities.FastThemeUpload;}
        internal bool StoreThemeCompressedUploadSupported(string id)
        {Link l;return links.TryGetValue(id,out l)&&HasDisplayResources(l)&&l.Capabilities.CompressedThemeUpload;}
        internal int StoreThemeFormat(string id)
        {
            Link l;
            if(!DisplayResourcesSupported(id)||!links.TryGetValue(id,out l)||!l.Capabilities.StoreTheme)return 0;
            // A negotiated value belongs to this exact HELLO/capability
            // session. A same-path reconnect starts with a new Link, and a
            // repeated HELLO replaces Capabilities, invalidating this cache.
            if(l.NegotiatedThemeFormat!=0&&Object.ReferenceEquals(l.NegotiatedThemeCapabilities,l.Capabilities))
                return l.NegotiatedThemeFormat;
            return l.Capabilities.DictionaryFrameTheme?8:l.Capabilities.WholeEventDmaTheme?7:l.Capabilities.NativeProfileDmaTheme?6:l.Capabilities.ProfileDmaTheme?5:l.Capabilities.ExpandedStoreTheme?4:l.Capabilities.AnimatedStoreTheme?3:l.Capabilities.KeyIndicators?2:1;
        }
        internal string StoreThemeStartError(string id,uint connection)
        {
            Link l;
            if(!links.TryGetValue(id,out l)||l.Connection!=connection)
                return connection==0?null:"KD отключилась перед записью темы.";
            if(l.Error!=null)return "Не удалось связаться с KD. "+l.Error;
            if(l.Capabilities!=null&&(!HasDisplayResources(l)||!l.Capabilities.StoreTheme))
                return "Подключённая KD не сообщила о поддержке загрузки тем.";
            return null;
        }
        internal void DisplayStreamStarted(string id,uint connection)
        {Link l;if(links.TryGetValue(id,out l)&&l.Connection==connection&&HasDisplayResources(l))l.DisplayStreamReady=true;}
        internal void DisplayStreamLost(string id,uint connection,string reason)
        {
            Link l;if(!links.TryGetValue(id,out l)||l.Connection!=connection)return;l.DisplayStreamReady=false;
            if(l.DisplayResources!=null&&l.Waiting!=null&&l.Waiting[5]==l.DisplayResources.Operation)CommandFailed(id,connection,Wire.U32(l.Waiting,8),"Канал ресурсов KD закрыт: "+reason);
        }
        internal bool BeginDisplayResources(string id,uint connection,byte operation=39)
        {
            Link l;if(!DisplayResourcesReady(id)||!links.TryGetValue(id,out l)||l.Connection!=connection||l.Transaction==uint.MaxValue)return false;
            if(operation!=39&&(operation!=HidServiceContract.StoreThemeOperation||!l.Capabilities.StoreTheme))return false;
            l.DisplayResources=new DisplayResourcesWork{Transaction=++l.Transaction,Operation=operation};return true;
        }
        internal bool DisplayResourcesRequest(string id,uint connection,byte[] body,Action<DisplayResourcesStatus> reply,byte[] themeWindow=null)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||l.DisplayResources==null||!l.DisplayStreamReady||l.DisplayResources.Reply!=null||l.Waiting!=null||body==null||body.Length<4||body.Length>32||body[0]!=1||reply==null)return false;
            if(themeWindow==null){
                if(body[1]>4)return false;
            }else if(l.DisplayResources.Operation!=HidServiceContract.StoreThemeOperation||!StoreThemeFastUploadSupported(id)||
                !HidFeatureWork.ValidThemeWindow(body,0,body.Length,themeWindow.Length)||
                (body[1]==HidFeatureWork.ThemeWindowCompressed&&!StoreThemeCompressedUploadSupported(id)))return false;
            l.DisplayResources.ReceiptError=null;l.DisplayResources.Reply=reply;Send(id,l,l.DisplayResources.Operation,body[1]==0?0:l.DisplayResources.Transaction,body,themeWindow);return true;
        }
        internal void EndDisplayResources(string id,uint connection)
        {
            Link l;if(!links.TryGetValue(id,out l)||l.Connection!=connection||l.DisplayResources==null||l.Waiting!=null||l.DisplayResources.Reply!=null)return;
            l.DisplayResources=null;if(l.Known&&l.Error==null)Next(id,l);
        }
        internal void DisplayResourcesTimedOut(string id,uint connection)
        {Link l;if(links.TryGetValue(id,out l)&&l.Connection==connection&&l.DisplayResources!=null&&l.Waiting!=null&&l.Waiting[5]==l.DisplayResources.Operation)CommandFailed(id,connection,Wire.U32(l.Waiting,8),"Истекло ожидание ресурсов дисплея KD."+
            (l.DisplayResources.ReceiptError==null?"":" GET_FEATURE не дал читаемого ответа; соответствующее IRQ-подтверждение также не пришло. "+l.DisplayResources.ReceiptError));}
        private static void CancelDisplayResources(Link l,string reason)
        {
            var work=l.DisplayResources;l.DisplayResources=null;l.DisplayStreamReady=false;if(work==null)return;
            var reply=work.Reply;work.Reply=null;if(reply!=null)reply(DisplayResourcesStatus.Failed(reason??"KD отключена при установке ресурсов."));
        }
        private bool ReplyDisplayResources(string id,Link l,byte[] request,byte[] packet,bool completedDeferred)
        {
            if(request[5]!=39&&request[5]!=HidServiceContract.StoreThemeOperation)return false;
            var work=l.DisplayResources;
            if(work==null||work.Reply==null||work.Operation!=request[5]){CommandFailed(id,l.Connection,Wire.U32(request,8),"Неожиданное подтверждение ресурсов KD.");return true;}
            DisplayResourcesStatus status;
            try{
                if(work.Operation==HidServiceContract.StoreThemeOperation&&packet[28]==0){
                    if(request[29]==0){
                        bool detailed=request[30]!=0,expanded=request[30]>=2,codec=request[30]>=3&&request[30]<=5;
                        if(packet[7]!=(codec?24:expanded?20:detailed?16:12)||packet[29]!=1||packet[30]>1||packet[31]>1||
                            (detailed&&(packet[40]>3||(packet[40]==0)!=(packet[30]==0)||
                             packet[41]!=0||packet[42]!=0||packet[43]!=0)))
                            throw new InvalidDataException("Неверное состояние темы KD.");
                        status=new DisplayResourcesStatus{Ready=packet[30]!=0,Pending=packet[31]!=0,Crc=Wire.U32(packet,32),Total=Wire.U32(packet,36)};
                        if(detailed)status.DisplayStatus=packet[40];
                        if(expanded){
                            status.Capacity=Wire.U32(packet,44);
                            if(status.Capacity<131040||status.Capacity>6418400||status.Total>status.Capacity)
                                throw new InvalidDataException("Неверная ёмкость области темы KD.");
                        }
                        if(codec){
                            status.MaximumThemeFormat=packet[48];status.FrameCodec=packet[49];
                            if(status.MaximumThemeFormat<8||status.MaximumThemeFormat>11||status.FrameCodec!=(status.MaximumThemeFormat>=11?2:1)||
                                (request[30]==5?packet[50]!=3:request[30]==4?packet[50]>1:packet[50]!=0)||packet[51]!=0)
                                throw new InvalidDataException("Неверная поддержка формата темы KD.");
                            status.MovieMedia=request[30]==5||(request[30]==4&&packet[50]==1);
                            status.MovieProfiles=request[30]==5;
                            l.NegotiatedThemeFormat=status.MaximumThemeFormat;
                            l.NegotiatedThemeCapabilities=l.Capabilities;
                        }
                    }else{
                        if(packet[7]!=1||(request[29]==5&&!completedDeferred))
                            throw new InvalidDataException("Неверное подтверждение темы KD.");
                        status=new DisplayResourcesStatus();
                    }
                }else{
                    status=request[29]==4&&packet[28]==0&&packet[7]==1?new DisplayResourcesStatus():DisplayResourcesStatus.Read(packet);
                    if(work.Operation==HidServiceContract.StoreThemeOperation&&status.Status==5)
                        status.Error="KD не разрешила подготовку памяти темы (код 5). Системные надписи проверены.";
                    if(work.Operation==HidServiceContract.StoreThemeOperation&&status.Status==9)
                        status.Error="В новой области SPI Flash есть прежние данные. Установленная тема сохранена.";
                    if(work.Operation==HidServiceContract.StoreThemeOperation&&status.Status==3)
                        status.Error="KD отклонила смещение или размер блока темы.";
                    if(work.Operation==HidServiceContract.StoreThemeOperation&&status.Status==DisplayResourcesStatus.ThemeWindowDiscarded){
                        if(!HidFeatureWork.IsThemeWindowAction(request[29])||
                            (request[29]==HidFeatureWork.ThemeWindowRaw&&completedDeferred))
                            throw new InvalidDataException("KD не подтвердила, что блок темы отброшен до записи.");
                        status.Error="KD отбросила неполный блок темы до записи во Flash.";
                    }
                    if(work.Operation==HidServiceContract.StoreThemeOperation&&HidFeatureWork.IsThemeWindowAction(request[29])&&completedDeferred&&status.Status==4)
                        throw new InvalidDataException("KD вернула занятость после начала записи блока темы.");
                }
            }
            catch(InvalidDataException ex){CommandFailed(id,l.Connection,Wire.U32(request,8),ex.Message);return true;}
            l.Waiting=null;l.SavePending=false;var completed=work.Reply;work.Reply=null;completed(status);return true;
        }
    }
}

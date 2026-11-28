using System;
using System.IO;

namespace MedvedControl.EventProtocol
{
    internal sealed class KdSystemSettings
    {
        internal string Os;
        internal bool WinLock;
        internal static KdSystemSettings Decode(byte[] packet)
        {
            if(packet==null||packet.Length!=64)throw new InvalidDataException("KD вернула неполный ответ системной настройки.");
            if(packet[7]==1&&(packet[28]==1||packet[28]==6))
                throw new NotSupportedException("Установленная прошивка KD не поддерживает управление режимом ОС и Win Lock из ПО.");
            if(packet[28]!=0)throw new IOException(packet[28]==4?
                "Отпустите клавиши KD и дождитесь завершения операции с устройством.":
                "KD отклонила системную настройку: "+packet[28]+".");
            if(packet[7]!=8||packet[29]!=2||(packet[30]&~0x17)!=0||packet[31]>1||Wire.U32(packet,32)==0)
                throw new InvalidDataException("KD не подтвердила формат системных настроек.");
            return new KdSystemSettings{Os=packet[31]==0?"Windows":"macOS",WinLock=(packet[30]&4)!=0};
        }
    }
    internal sealed partial class EventController
    {
        internal void ObserveSystemSettings(string id,uint connection,byte[] packet)
        {
            Link l;
            if(!links.TryGetValue(id,out l)||l.Connection!=connection||!l.Known||l.Error!=null)return;
            // The typed snapshot carries the same indicator revision as the
            // existing event stream. Feed its flags through the same receipt.
            byte[] indicators=(byte[])packet.Clone();indicators[29]=1;indicators[31]=0;
            AcceptIndicators(l,indicators);
        }
    }
}

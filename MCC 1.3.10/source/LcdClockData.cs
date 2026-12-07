using System;
namespace MedvedControl.EventProtocol
{
    // Pure civil-time payload codec. No timer, service, HID or automatic sync here.
    internal static class LcdClockData
    {
        internal static byte[] Encode(DateTimeOffset value)
        {
            int year=value.Year,ms=value.Millisecond,offset=(int)value.Offset.TotalMinutes;
            return new byte[]{1,0,(byte)year,(byte)(year>>8),(byte)value.Month,(byte)value.Day,
                (byte)value.Hour,(byte)value.Minute,(byte)value.Second,0,(byte)ms,(byte)(ms>>8),
                (byte)offset,(byte)(offset>>8),0,0};
        }
        internal static bool TryDecode(byte[] bytes,out DateTimeOffset value)
        {
            value=default(DateTimeOffset);
            if(bytes==null||bytes.Length!=16||bytes[0]!=1||bytes[1]!=0||bytes[9]!=0||bytes[14]!=0||bytes[15]!=0)return false;
            int offset=bytes[12]|(bytes[13]<<8);if(offset>=32768)offset-=65536;
            if(offset < -840||offset>840)return false;
            try {
                value=new DateTimeOffset(bytes[2]|(bytes[3]<<8),bytes[4],bytes[5],bytes[6],bytes[7],bytes[8],
                    bytes[10]|(bytes[11]<<8),TimeSpan.FromMinutes(offset));return true;
            } catch(ArgumentException) {return false;}
        }
    }
}

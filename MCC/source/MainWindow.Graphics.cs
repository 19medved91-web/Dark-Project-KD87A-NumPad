using System;
using System.IO;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
using MedvedControl.Firmware;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private bool firmwareGraphicsBusy;
        private static void GraphicsReceipt(KdMediaStatus status,uint position,uint crc,bool open)
        {
            if(status==null||status.Error!=null||status.Position!=position||status.Total!=KdFirmwareImage.GraphicsBytes||
                status.Candidate!=crc||((status.Flags&1)!=0)!=open)
                throw new IOException("KD не подтвердил запись системной графики.");
        }
        private async Task InstallFirmwareGraphics(KdFirmwareImage image)
        {
            if(image==null||!image.HasGraphics)throw new InvalidDataException("В образе отсутствует комплект системной графики.");
            string path=firmwareUserPath;uint connection=firmwareUserConnection;var transport=serviceTransport;
            if(closing||path==null||transport==null||transport.Controller.Connection(path)!=connection||
                !transport.Controller.BeginMedia(path,connection,true))
                throw new IOException("Канал установки системной графики KD недоступен.");
            firmwareGraphicsBusy=true;
            try{
                Exception failure=null;
                try{
                    byte[] data=image.GraphicsSnapshot();uint crc=Wire.Crc(data,data.Length);
                    byte[] begin=new byte[9];begin[0]=8;Wire.Put(begin,1,(uint)data.Length);Wire.Put(begin,5,crc);
                    firmwareMessage="Подготовка ячеек системной графики.";await PublishFirmware();
                    GraphicsReceipt(await MediaCall(path,connection,begin,120000),0,crc,true);
                    int offset=0,lastProgress=-1;
                    while(offset<data.Length){
                        if(closing)throw new OperationCanceledException("ПО закрыто.");
                        while(offset<data.Length&&data[offset]==255)offset++;
                        if(offset==data.Length)break;
                        int count=Math.Min(27,Math.Min(data.Length-offset,256-(offset&255)));
                        byte[] body=new byte[5+count];body[0]=9;Wire.Put(body,1,(uint)offset);
                        Buffer.BlockCopy(data,offset,body,5,count);
                        GraphicsReceipt(await MediaCall(path,connection,body),checked((uint)(offset+count)),crc,true);
                        offset+=count;int progress=offset*100/data.Length;
                        if(progress!=lastProgress){lastProgress=progress;firmwareMessage="Запись системной графики: "+progress+"%";await PublishFirmware();}
                    }
                    firmwareMessage="Завершение установки системной графики.";await PublishFirmware();
                    GraphicsReceipt(await MediaCall(path,connection,new byte[]{10},120000),(uint)data.Length,crc,false);
                }catch(Exception ex){failure=ex;}
                if(failure!=null){
                    if(!closing&&transport.Controller.Connection(path)==connection&&transport.Controller.Error(path)==null){
                        try{await MediaCall(path,connection,new byte[]{11},15000);}catch(Exception){}
                    }
                    throw failure;
                }
            }finally{
                transport.Controller.EndMedia(path,connection);
                if(!closing&&transport.Controller.Error(path)!=null)RecoverKdConnection(path,connection);
                firmwareGraphicsBusy=false;PublishService();
            }
        }
    }
}

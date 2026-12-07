using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MedvedControl.Firmware
{
    internal sealed class NumMacroFrame
    {
        internal uint Cookie,Nonce,Sequence,Bitmap;
        internal byte Flags;
    }

    internal sealed partial class NumRomWorker
    {
        private static long macroEventNonce=(long)(BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(),0)&0x7fffffffu)+1L;
        private const uint NumMacroMap=0x4e550001u;
        private static uint NextMacroEventNonce()
        {
            long value=Interlocked.Increment(ref macroEventNonce);
            if(value<=0||value>UInt32.MaxValue)
                throw new InvalidOperationException("Исчерпаны номера подключения событий NUM. Перезапустите ПО.");
            return (uint)value;
        }
        private static uint MacroEventCrc(byte[] p,int start,int count)
        {
            uint crc=UInt32.MaxValue;
            for(int i=start;i<start+count;i++){
                crc^=p[i];for(int k=0;k<8;k++)crc=(crc>>1)^((0u-(crc&1u))&0xedb88320u);
            }
            return ~crc;
        }
        private static byte[] MacroEventCommand(byte op,uint cookie,uint nonce)
        {
            byte[] p=new byte[ReportBytes];
            Buffer.BlockCopy(Encoding.ASCII.GetBytes("MKE1"),0,p,1,4);
            p[5]=1;p[6]=op;p[7]=2;
            Put32(p,9,cookie);Put32(p,13,nonce);Put32(p,61,MacroEventCrc(p,1,60));
            return p;
        }
        private static NumMacroFrame ParseMacroEvent(byte[] p,byte kind,uint cookie,uint nonce,bool query)
        {
            if(p==null||p.Length!=ReportBytes||p[0]!=0||p[1]!='M'||p[2]!='K'||p[3]!='E'||p[4]!='1'){
                if(query)throw new NotSupportedException("Прошивка NUM не поддерживает события запуска макросов.");
                throw new InvalidDataException("NUM вернул ответ другого обработчика вместо события клавиш.");
            }
            if(p[5]!=1||p[6]!=kind||p[7]!=2||NumFirmwareImage.U32(p,61)!=MacroEventCrc(p,1,60)||
               NumFirmwareImage.U32(p,25)!=NumMacroMap||NumFirmwareImage.U32(p,13)!=nonce)
                throw new InvalidDataException("Неверный формат или номер подключения события NUM.");
            for(int i=29;i<=60;i++)if(p[i]!=0)throw new InvalidDataException("Неверные резервные поля события NUM.");
            uint actualCookie=NumFirmwareImage.U32(p,9),sequence=NumFirmwareImage.U32(p,17),bitmap=NumFirmwareImage.U32(p,21);
            if(actualCookie==0||cookie!=0&&actualCookie!=cookie||(bitmap&~0x001fffffu)!=0)
                throw new IOException("Сеанс или физическая матрица событий NUM изменились.");
            byte flags=p[8];
            if(kind==0x40){
                if(flags!=1&&flags!=2&&flags!=4||sequence==0)
                    throw new InvalidDataException("Неизвестный тип события физических клавиш NUM.");
            }else if(kind==0x84){
                if(flags!=0&&flags!=1&&flags!=4&&flags!=8)
                    throw new InvalidDataException("NUM вернул неизвестный статус калькулятора.");
            }else if(flags!=0){
                if(flags==8)throw new IOException("Сеанс подписки событий NUM изменился.");
                if(flags==1&&kind==0x83)throw new NotSupportedException("Прошивка NUM не поддерживает временные сочетания запуска макросов.");
                throw new InvalidDataException("NUM отклонил запрос событий клавиш ("+flags+").");
            }
            return new NumMacroFrame{Cookie=actualCookie,Nonce=nonce,Sequence=sequence,Bitmap=bitmap,Flags=flags};
        }
        private static NumMacroFrame MacroEventExchange(FeatureSession session,byte op,uint cookie,uint nonce,
                                                         CancellationToken token,int timeout=IoTimeoutMs)
        {
            session.Set(MacroEventCommand(op,cookie,nonce),token,timeout);
            return ParseMacroEvent(session.Get(token,timeout),(byte)(0x80|op),cookie,nonce,op==0);
        }
        private static void ConfigureMacroEvents(FeatureSession session,uint cookie,uint nonce,uint[] masks,CancellationToken token)
        {
            for(int first=0;first<20;first+=8){
                int count=Math.Min(8,20-first);byte[] request=MacroEventCommand(3,cookie,nonce);
                request[17]=(byte)first;request[18]=(byte)count;
                for(int i=0;i<count;i++)Put32(request,21+4*i,masks[first+i]);
                Put32(request,61,MacroEventCrc(request,1,60));
                session.Set(request,token);
                NumMacroFrame reply=ParseMacroEvent(session.Get(token),0x83,cookie,nonce,false);
                if(reply.Sequence!=(uint)(first+count))throw new IOException("NUM не подтвердил полную страницу временных сочетаний макросов.");
            }
        }
        private static NumMacroFrame CalculatorEventExchange(FeatureSession session,uint cookie,uint nonce,
                                                            byte action,uint sequence,CancellationToken token)
        {
            byte[] request=MacroEventCommand(4,cookie,nonce);
            request[17]=action;
            Put32(request,21,sequence);
            Put32(request,61,MacroEventCrc(request,1,60));
            session.Set(request,token,600);
            return ParseMacroEvent(session.Get(token,600),0x84,cookie,nonce,false);
        }
        internal Task WatchMacroKeys(CancellationToken cancellation,uint[] masks,Action<NumMacroFrame> received,
                                     NumCalculatorCommands calculator=null)
        {
            if(received==null)throw new ArgumentNullException("received");
            if(masks==null||masks.Length!=20)throw new ArgumentException("Нужны двадцать строк временных сочетаний NUM.");
            uint[] configured=(uint[])masks.Clone();
            for(int a=0;a<20;a++){
                uint mask=configured[a];if((mask&~0x001fffffu)!=0)throw new ArgumentException("Сочетание NUM выходит за пределы физических клавиш.");
                if(mask==0)continue;
                for(int b=0;b<a;b++)if(configured[b]!=0&&((mask&configured[b])==mask||(mask&configured[b])==configured[b]))
                    throw new ArgumentException("Сочетания NUM не должны совпадать или включать друг друга.");
            }
            return Start(cancellation,delegate(CancellationToken token){
                Target target=Select(Capture(token),null);
                if(target==null||target.User==null||target.Rom!=null)
                    throw new IOException("События клавиш доступны только в рабочем режиме NUM.");
                Endpoint source=target.User;
                Target current=Select(Capture(token),source);
                if(current==null||current.User==null||current.Rom!=null||!SameControlEndpoint(source,current.User)||
                   source.InputBytes!=ReportBytes||current.User.InputBytes!=ReportBytes)
                    throw new IOException("Управляющее подключение событий NUM изменилось.");
                using(var session=new FeatureSession(source)){
                    ConfirmUser(session,token);
                    uint nonce=NextMacroEventNonce();
                    NumMacroFrame info=MacroEventExchange(session,0,0,nonce,token);
                    bool subscribed=false;LayersMailbox layers=null;
                    try{
                        // A CFG or SUB SET may reach NUM even when its receipt
                        // fails. Cleanup owns this exact nonce from the first CFG.
                        subscribed=true;
                        ConfigureMacroEvents(session,info.Cookie,nonce,configured,token);
                        MacroEventExchange(session,1,info.Cookie,nonce,token);
                        if(calculator!=null){
                            var support=CalculatorEventExchange(session,info.Cookie,nonce,NumCalculatorCommands.Probe,0,token);
                            if(support.Flags==0){
                                var enabled=CalculatorEventExchange(session,info.Cookie,nonce,NumCalculatorCommands.Enable,0,token);
                                calculator.LegacyMuteExit=source.Revision==0x1430;
                                calculator.Enabled=enabled.Flags==0;
                            }
                            if(!calculator.Enabled&&Array.TrueForAll(configured,mask=>mask==0))return;
                        }
                        layers=AttachLayersMailbox(session);
                        uint sequence=0;bool seeded=false,recovering=false;
                        while(true){
                            token.ThrowIfCancellationRequested();
                            NumCalculatorCommands.Command command;
                            if(calculator!=null&&calculator.Enabled&&calculator.TryTake(out command)){
                                try{
                                    command.Result.TrySetResult(CalculatorEventExchange(
                                        session,info.Cookie,nonce,command.Action,command.Sequence,token));
                                }catch(OperationCanceledException){command.Result.TrySetCanceled();throw;}
                                catch(Exception error){command.Result.TrySetException(error);throw;}
                                continue;
                            }
                            if(layers!=null&&layers.RunNext(session,token))continue;
                            byte[] raw=session.ReadInput(token,calculator!=null&&calculator.Enabled?calculator.Available:null,layers==null?null:layers.Ready);
                            if(raw==null)continue;
                            // Windows may retain reports from a previously cancelled
                            // subscription on the same unchanged USER collection. They
                            // cannot seed or drive this stream's physical-key state.
                            if(raw.Length==ReportBytes&&raw[0]==0&&raw[1]=='M'&&raw[2]=='K'&&raw[3]=='E'&&raw[4]=='1'&&
                               NumFirmwareImage.U32(raw,13)!=nonce)continue;
                            NumMacroFrame frame=ParseMacroEvent(raw,0x40,info.Cookie,nonce,false);
                            if(frame.Flags==4){
                                if(sequence!=0&&frame.Sequence<=sequence)
                                    throw new IOException("Получено устаревшее уведомление о потере событий NUM.");
                                sequence=frame.Sequence;seeded=false;recovering=true;received(frame);continue;
                            }
                            if(!seeded){
                                if(frame.Flags!=1||recovering&&(frame.Bitmap!=0||sequence==UInt32.MaxValue||frame.Sequence!=sequence+1u)||
                                   !recovering&&frame.Sequence!=1u)
                                    throw new IOException("NUM не передал исходное состояние физических клавиш.");
                                sequence=frame.Sequence;seeded=true;received(frame);continue;
                            }
                            if(frame.Flags!=2||sequence==UInt32.MaxValue||frame.Sequence!=sequence+1u)
                                throw new IOException("Потеряна последовательность событий NUM; запуск макросов остановлен.");
                            sequence=frame.Sequence;received(frame);
                        }
                    }finally{
                        if(layers!=null)layers.Dispose();
                        if(calculator!=null)calculator.Stop();
                        // ReadInput cancels and observes the exact pending read first.
                        // Never open a second HID handle or reuse an uncertain owner.
                        if(subscribed&&session.CanContinue){
                            using(var cleanup=new CancellationTokenSource(1000))
                                try{MacroEventExchange(session,2,info.Cookie,nonce,cleanup.Token,750);}catch(Exception){}
                        }
                    }
                }
            },true);
        }
    }
}

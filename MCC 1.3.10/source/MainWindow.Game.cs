using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MedvedControl.EventProtocol;

namespace MedvedControl.EventProtocol
{
    internal static class GameUploadProtocol
    {
        internal const byte Operation=45;
        internal const byte Status=0,Begin=1,Write=2,Commit=3,Abort=4,TileSupport=5,PrepareProgress=6;
        internal const byte Idle=0,Busy=1,Receiving=2,Failed=3;
        internal const int HeaderBytes=32,ArenaBytes=2048,LegacyMaximumBytes=ushort.MaxValue,
            MaximumBytes=HeaderBytes+ArenaBytes+512*4088;
        internal const byte LegacySchema=1,PreparedSchema=2,TiledFormat=5,PreparedFormat=6;
        private const int BankBytes=1752,BankRecordBytes=16,MaximumBanks=32,TileDrawBytes=48;

        internal sealed class Receipt
        {
            internal byte Phase;
            internal bool Installed;
            internal int Accepted;
            internal int Maximum;
            internal int? Preparation;
        }

        internal sealed class ReceiptLostException : IOException
        {
            internal ReceiptLostException(string message) : base(message) {}
        }

        private static int U16(byte[] bytes,int offset)
        {return bytes[offset]|bytes[offset+1]<<8;}
        private static int ReadOffset(byte[] bytes,int offset,byte schema)
        {return U16(bytes,offset)|(schema==PreparedSchema?bytes[offset+2]<<16:0);}
        private static int Limit(byte schema)
        {return schema==PreparedSchema?MaximumBytes:LegacyMaximumBytes;}
        private static int OffsetBytes(byte schema)
        {return schema==PreparedSchema?3:2;}

        internal static byte[] DataCommand(byte schema,byte action,int value,byte[] package=null,int count=0)
        {
            int first=2+OffsetBytes(schema);
            var body=new byte[first+count];
            body[0]=schema;body[1]=action;body[2]=(byte)value;body[3]=(byte)(value>>8);
            if(schema==PreparedSchema)body[4]=(byte)(value>>16);
            if(count!=0)Buffer.BlockCopy(package,value,body,first,count);
            return body;
        }

        internal static int ChunkBytes(byte schema){return 30-OffsetBytes(schema);}

        internal static bool ValidRequest(byte[] bytes,int start,int count)
        {
            if(bytes==null||count<2||count>32||start<0||start>bytes.Length-count)return false;
            byte schema=bytes[start];
            if(schema!=LegacySchema&&schema!=PreparedSchema)return false;
            int first=2+OffsetBytes(schema),limit=Limit(schema);
            switch(bytes[start+1]){
                case Status:
                case Commit:
                case Abort:
                case PrepareProgress:
                case TileSupport:return count==2;
                case Begin:return count==first&&ReadOffset(bytes,start+2,schema)>HeaderBytes&&ReadOffset(bytes,start+2,schema)<=limit;
                case Write:return count>first&&ReadOffset(bytes,start+2,schema)<=limit-(count-first);
                default:return false;
            }
        }

        internal static bool ValidPacketRequest(byte[] packet)
        {
            return packet!=null&&packet.Length==64&&packet[5]==Operation&&Wire.U32(packet,24)==0&&
                ValidRequest(packet,28,packet[7]);
        }

        internal static Receipt ReadReceipt(byte[] packet,byte schema,byte action)
        {
            if(packet==null||packet.Length!=64||packet[7]<1)
                throw new InvalidDataException("КД вернула неполный ответ установки игры.");
            if(packet[7]==1&&(packet[28]==1||packet[28]==5||schema==PreparedSchema&&action==TileSupport&&packet[28]==3))
                throw new IOException(schema==PreparedSchema?"Установленная прошивка КД не поддерживает формат этой игры.":
                    "Установленная прошивка КД не поддерживает загрузку игр.");
            if(packet[28]==4)throw new IOException("КД занята. Выйдите из игры и дождитесь завершения записи.");
            if(packet[28]!=0)throw new IOException("КД отклонила установку игры ("+packet[28]+").");
            bool capability=schema==PreparedSchema&&action==TileSupport;
            int statusBytes=4+OffsetBytes(schema);
            int receiptBytes=statusBytes+(capability?3:action==PrepareProgress?1:0);
            if(packet[7]!=receiptBytes||packet[29]!=schema||packet[30]>Failed||packet[31]>1)
                throw new InvalidDataException("КД вернула неизвестный формат подтверждения игры.");
            int accepted=ReadOffset(packet,32,schema),maximum=capability?ReadOffset(packet,35,schema):Limit(schema);
            if(accepted>Limit(schema)||maximum<=HeaderBytes||maximum>Limit(schema))
                throw new InvalidDataException("КД вернула недопустимый размер игры.");
            int? preparation=action==PrepareProgress?(int?)packet[28+statusBytes]:null;
            if(preparation>100)throw new InvalidDataException("КД вернула недопустимый процент подготовки.");
            return new Receipt{Phase=packet[30],Installed=packet[31]==1,Accepted=accepted,Maximum=maximum,
                Preparation=preparation};
        }

        private static bool CommandNotApplied(byte[] command,Receipt current,int commitBytes)
        {
            switch(command[1]){
                case Begin:return current.Phase==Idle;
                case Write:return current.Phase==Receiving&&current.Accepted==ReadOffset(command,2,command[0]);
                case Commit:return current.Phase==Receiving&&current.Accepted==commitBytes;
                default:return false;
            }
        }

        internal static async Task<Receipt> RunCommand(byte[] command,Func<byte[],Task<byte[]>> exchange,
            Func<bool> cancelled,int timeout,string phase,Func<long,int?,Task> progress,int commitBytes=-1)
        {
            var elapsed=Stopwatch.StartNew();
            long nextProgress=1000;
            byte schema=command[0],action=command[1];
            byte[] status=new byte[]{schema,action==Begin&&progress!=null?PrepareProgress:Status},request=command;
            string label=phase??"Запись игры";
            bool uncertain=false,retried=false;
            int lost=0,lastPreparation=-1;
            for(;;){
                if(cancelled())throw new OperationCanceledException();
                if(elapsed.ElapsedMilliseconds>=timeout)
                    throw new TimeoutException(label+": КД не завершила операцию за "+timeout/1000+" с.");
                Receipt receipt=null;
                try{
                    byte[] packet=await exchange(request);
                    if(request[1]==PrepareProgress&&packet!=null&&packet.Length==64&&packet[7]==1&&packet[28]==1){
                        status=new byte[]{schema,Status};
                        request=status;
                        continue;
                    }
                    receipt=ReadReceipt(packet,schema,request[1]);
                }catch(ReceiptLostException error){
                    if(++lost>3)
                        throw new IOException(label+": не удалось прочитать подтверждение КД. "+error.Message,error);
                    // The capability query is read-only and may be repeated as is.
                    if(action!=TileSupport){
                        if(action!=Status&&request==command)uncertain=true;
                        request=status;
                    }
                }
                if(receipt==null){
                    await Task.Delay(12);
                    continue;
                }
                lost=0;
                if(receipt.Phase==Failed&&action!=Status)
                    throw new IOException(label+": КД сообщила об ошибке памяти.");
                // Never repeat a mutating SET just because its GET failed.
                // Only a fresh correlated status can prove it did not run.
                if(uncertain&&!retried&&CommandNotApplied(command,receipt,commitBytes)){
                    retried=true;
                    uncertain=false;
                    request=command;
                    continue;
                }
                if(progress!=null&&receipt.Preparation.HasValue&&receipt.Preparation.Value!=lastPreparation){
                    lastPreparation=receipt.Preparation.Value;
                    await progress(elapsed.ElapsedMilliseconds,lastPreparation);
                }
                if(receipt.Phase!=Busy)return receipt;
                uncertain=false;
                long milliseconds=elapsed.ElapsedMilliseconds;
                if(progress!=null&&!receipt.Preparation.HasValue&&milliseconds>=nextProgress){
                    await progress(milliseconds,null);
                    nextProgress=elapsed.ElapsedMilliseconds+1000;
                }
                if(schema!=PreparedSchema||action!=Write)
                    await Task.Delay(phase==null?12:100);
                request=status;
            }
        }

        internal static byte[] ReadPackage(string path)
        {
            byte[] package;
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var reader=new BinaryReader(stream)){
                if(stream.Length<=HeaderBytes||stream.Length>MaximumBytes)
                    throw new InvalidDataException("Недопустимый размер игрового файла.");
                package=reader.ReadBytes((int)stream.Length);
                if(package.LongLength!=stream.Length)throw new EndOfStreamException();
            }
            uint code=Wire.U32(package,8);
            int state=U16(package,12);
            uint flags=Wire.U32(package,20);
            uint assets=flags>>8;
            uint format=flags&255;
            bool banked=format>=3&&format<=PreparedFormat;
            int limit=format==PreparedFormat?MaximumBytes:LegacyMaximumBytes;
            bool validLayout=flags==1?code==(uint)(package.Length-HeaderBytes):
                (format==2||banked)&&assets>0&&assets<=limit-HeaderBytes-ArenaBytes&&package.Length==HeaderBytes+ArenaBytes+assets;
            if(Encoding.ASCII.GetString(package,0,8)!="MDVGAME1"||package.Length>limit||!validLayout||code<2||code>ArenaBytes||
                state==0||state>64||(!banked&&state>ArenaBytes-((code+3u)&~3u))||
                Wire.U32(package,28)!=Wire.Crc(package,28))
                throw new InvalidDataException("Файл игры повреждён или использует другой формат.");
            if(banked)ValidateBanks(package,(int)code,assets,format);
            else{
                for(int offset=14;offset<=18;offset+=2){
                    int entry=U16(package,offset);
                    if((entry&1)!=0||entry+2>code)throw new InvalidDataException("Недопустимая точка входа игры.");
                }
            }
            if(Wire.Crc(package,HeaderBytes,package.Length-HeaderBytes)!=Wire.U32(package,24))
                throw new InvalidDataException("Контрольная сумма игрового модуля не совпала.");
            return package;
        }

        private static void ValidateBanks(byte[] package,int directoryBytes,uint assetBytes,uint format)
        {
            int count=directoryBytes/BankRecordBytes;
            int draw=U16(package,18);
            bool fullWidth=format>=4;
            if(directoryBytes%BankRecordBytes!=0||count>MaximumBanks||
                U16(package,14)>=count||U16(package,16)>=count||U16(package,18)>=count)
                throw new InvalidDataException("Недопустимый каталог модулей игры.");
            for(int record=HeaderBytes;record<HeaderBytes+directoryBytes;record+=BankRecordBytes){
                uint start=Wire.U32(package,record);
                int size=U16(package,record+4),entry=U16(package,record+6),prepare=U16(package,record+8);
                int index=(record-HeaderBytes)/BankRecordBytes;
                bool validPrepare=prepare==ushort.MaxValue||(fullWidth?
                    index==draw&&prepare<count&&prepare!=index:
                    (prepare&1)==0&&prepare+2<=size);
                if(format>=TiledFormat&&index==draw&&(size>TileDrawBytes||prepare==ushort.MaxValue))
                    throw new InvalidDataException("Недопустимый модуль отрисовки игры.");
                if(size<2||size>BankBytes||start>=assetBytes||size>assetBytes-start||
                    (entry&1)!=0||entry+2>size||U16(package,record+10)!=0||!validPrepare)
                    throw new InvalidDataException("Недопустимый модуль игры.");
                if(Wire.Crc(package,HeaderBytes+ArenaBytes+(int)start,size)!=Wire.U32(package,record+12))
                    throw new InvalidDataException("Контрольная сумма модуля игры не совпала.");
            }
        }
    }
}

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private bool gameChoosing,gameInstalling;
        private GameLibrary.Catalog gameCatalog;
        private string gameCatalogRequest;
        private string selectedGameName="";

        private async Task ReportKdGame(string message,bool busy,int? progress=null)
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            string json=Program.Json.Serialize(new{message,busy,file=selectedGameName,progress});
            try{await web.ExecuteScriptAsync("window.__nativeKdGame&&window.__nativeKdGame("+json+")");}
            catch(InvalidOperationException){}
            catch(System.Runtime.InteropServices.COMException){}
        }

        private Task<GameUploadProtocol.Receipt> GameUploadCommand(string path,uint connection,byte[] body,
            int timeout=15000,string phase=null,int commitBytes=-1)
        {
            Func<long,int?,Task> progress=null;
            if(body[1]==GameUploadProtocol.Begin&&phase!=null)
                progress=(ms,percent)=>percent.HasValue?ReportKdGame(phase+" · "+percent+"%",true,percent):
                    ReportKdGame(phase+" · "+ms/1000+" с",true);
            return GameUploadProtocol.RunCommand(body,
                request=>KdKeyRemapCall(path,connection,GameUploadProtocol.Operation,request),
                ()=>closing,timeout,phase,progress,commitBytes);
        }

        private async Task ChooseKdGameFromUi(System.Collections.Generic.Dictionary<string,object> command)
        {
            object raw;
            string request=command.TryGetValue("request",out raw)?raw as string:null;
            if(String.IsNullOrEmpty(request)||request.Length>24||closing)return;
            if(Program.TestMode||Program.OfflineUi||gameChoosing||gameInstalling){
                await ReportGameCatalog(request,null,"Дождитесь завершения текущей операции.");
                return;
            }
            object entries=null;
            string message="";
            gameChoosing=true;
            gameCatalog=null;
            gameCatalogRequest=request;
            try{
                CancellationToken token=softwareUpdateCancellation.Token;
                gameCatalog=await Task.Run(()=>GameLibrary.Read(token),token);
                var rows=new System.Collections.Generic.List<object>();
                for(int i=0;i<gameCatalog.Entries.Count;i++){
                    var entry=gameCatalog.Entries[i];
                    rows.Add(new{id=i,name=entry.Name,saved=entry.Saved,remote=entry.Remote!=null});
                }
                entries=rows;
                message=gameCatalog.Online?(rows.Count==0?"В каталоге пока нет игр.":""):
                    "Онлайн-каталоги игр недоступны. Можно выбрать ранее сохранённую игру или файл на ПК.";
            }catch(OperationCanceledException){}
            catch(Exception error){message=error.Message;}
            finally{gameChoosing=false;}
            await ReportGameCatalog(request,entries,message);
            ConsiderSoftwareUpdateInstall();
        }

        private async Task ReportGameCatalog(string request,object entries,string message)
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            string json=Program.Json.Serialize(new{request,entries,message});
            try{await web.ExecuteScriptAsync("window.__nativeGameCatalog&&window.__nativeGameCatalog("+json+")");}
            catch(InvalidOperationException){}
            catch(System.Runtime.InteropServices.COMException){}
        }

        private async Task SelectCatalogGameFromUi(System.Collections.Generic.Dictionary<string,object> message)
        {
            if(Program.TestMode||Program.OfflineUi||closing||gameChoosing||gameInstalling||gameCatalog==null)return;
            object raw;
            if(!message.TryGetValue("request",out raw)||!String.Equals(raw as string,gameCatalogRequest,StringComparison.Ordinal))return;
            if(!message.TryGetValue("id",out raw)||!(raw is int))return;
            int id=(int)raw;
            if(id<0||id>=gameCatalog.Entries.Count)return;
            GameLibrary.Entry entry=gameCatalog.Entries[id];
            await SelectGameFile(delegate(CancellationToken token){
                if(entry.Remote!=null)return GameLibrary.Download(entry,token);
                string path=GameLibrary.SavedPath(entry.Name);
                GameUploadProtocol.ReadPackage(path);
                return path;
            },entry.Remote==null?"Проверка игры…":"Загрузка игры в GAMES…");
        }

        private async Task ChooseLocalGameFromUi()
        {
            if(Program.TestMode||Program.OfflineUi||closing||gameChoosing||gameInstalling)return;
            string path=null;
            gameChoosing=true;
            try{
                using(var dialog=new OpenFileDialog()){
                    dialog.Title="Выбрать игру для KD87A";
                    dialog.Filter="Игры KD87A (*.gmd)|*.gmd";
                    dialog.CheckFileExists=true;
                    dialog.Multiselect=false;
                    dialog.RestoreDirectory=true;
                    if(dialog.ShowDialog(this)==DialogResult.OK)path=dialog.FileName;
                }
            }finally{gameChoosing=false;}
            if(path==null||closing){ConsiderSoftwareUpdateInstall();return;}
            await SelectGameFile(token=>GameLibrary.Import(path,token),"Сохранение игры в GAMES…");
        }

        private async Task SelectGameFile(Func<CancellationToken,string> select,string progress)
        {
            string status="";
            CancellationToken token=softwareUpdateCancellation.Token;
            gameChoosing=true;
            try{
                await ReportKdGame(progress,true);
                string path=await Task.Run(()=>select(token),token);
                selectedGameName=Path.GetFileName(path);
                status="Игра сохранена в GAMES.";
            }catch(OperationCanceledException error){if(!closing&&!token.IsCancellationRequested)status=error.Message;}
            catch(Exception error){status=error.Message;}
            finally{gameChoosing=false;}
            await ReportKdGame(status,false);
            ConsiderSoftwareUpdateInstall();
        }

        private async Task InstallKdGameFromUi()
        {
            if(Program.TestMode||Program.OfflineUi||closing||gameChoosing||gameInstalling||String.IsNullOrEmpty(selectedGameName))return;
            if(FirmwareBusy||driverBusy||lightingOperation!=null){
                await ReportKdGame("Дождитесь завершения текущей операции.",false);
                return;
            }
            string path=FirmwareKdEndpoint();
            if(path==null){
                await ReportKdGame("Для установки подключите одну KD87A.",false);
                return;
            }
            var controller=serviceTransport.Controller;
            uint connection=controller.Connection(path);
            string status="";
            bool acquired=false,started=false,installed=false;
            byte schema=GameUploadProtocol.LegacySchema;
            gameInstalling=true;
            try{
                try{
                    await ReportKdGame("Чтение игры из GAMES…",true);
                    string gamePath=GameLibrary.SavedPath(selectedGameName);
                    byte[] package=await Task.Run(()=>GameUploadProtocol.ReadPackage(gamePath));
                    if(closing)throw new OperationCanceledException();
                    schema=package[20]==GameUploadProtocol.PreparedFormat?GameUploadProtocol.PreparedSchema:GameUploadProtocol.LegacySchema;
                    // Each 4 KiB sector is checked in 32-byte steps. Replacement can
                    // require erasing and reading the sector again before writing.
                    int sectors=1+(Math.Max(0,package.Length-GameUploadProtocol.HeaderBytes-GameUploadProtocol.ArenaBytes)+4087)/4088;
                    int prepareTimeout=15000+sectors*1000;
                    int commitTimeout=15000+sectors*450;
                    if(connection==0||!controller.BeginKeyRemap(path,connection))
                        throw new IOException("КД занята или подключение изменилось. Повторите установку.");
                    acquired=true;
                    if(package[20]>=GameUploadProtocol.TiledFormat){
                        var capability=await GameUploadCommand(path,connection,new byte[]{schema,GameUploadProtocol.TileSupport});
                        if(package.Length>capability.Maximum)throw new IOException("Игра превышает размер, который поддерживает КД.");
                    }
                    var initial=await GameUploadCommand(path,connection,new byte[]{schema,GameUploadProtocol.Status});
                    if(initial.Phase!=GameUploadProtocol.Idle&&initial.Phase!=GameUploadProtocol.Failed)
                        throw new IOException("КД уже принимает игру.");
                    await ReportKdGame("Подготовка памяти КД…",true);
                    started=true;
                    var receipt=await GameUploadCommand(path,connection,
                        GameUploadProtocol.DataCommand(schema,GameUploadProtocol.Begin,package.Length),prepareTimeout,"Подготовка памяти КД");
                    if(receipt.Phase!=GameUploadProtocol.Receiving||receipt.Accepted!=0)
                        throw new IOException("КД не подтвердила начало установки.");
                    await ReportKdGame("Запись игры на КД · 0%",true,0);
                    int chunkBytes=GameUploadProtocol.ChunkBytes(schema),lastProgress=0;
                    for(int offset=0;offset<package.Length;){
                        if(closing)throw new OperationCanceledException();
                        int count=Math.Min(chunkBytes,package.Length-offset);
                        var body=GameUploadProtocol.DataCommand(schema,GameUploadProtocol.Write,offset,package,count);
                        receipt=await GameUploadCommand(path,connection,body);
                        if(receipt.Phase!=GameUploadProtocol.Receiving||receipt.Accepted!=offset+count)
                            throw new IOException("КД не подтвердила записанную часть игры.");
                        offset+=count;
                        int progress=receipt.Accepted*100/package.Length;
                        if(progress>lastProgress){
                            lastProgress=progress;
                            await ReportKdGame("Запись игры на КД · "+progress+"%",true,progress);
                        }
                    }
                    receipt=await GameUploadCommand(path,connection,new byte[]{schema,GameUploadProtocol.Commit},commitTimeout,
                        "Завершение установки игры",package.Length);
                    if(receipt.Phase!=GameUploadProtocol.Idle||!receipt.Installed||receipt.Accepted!=package.Length)
                        throw new IOException("КД не подтвердила завершение установки игры.");
                    started=false;
                    installed=true;
                    status="Игра установлена · "+selectedGameName;
                }catch(OperationCanceledException){}
                catch(Exception error){status=error.Message;}
                if(started&&!closing&&controller.Connection(path)==connection){
                    try{await KdKeyRemapCall(path,connection,GameUploadProtocol.Operation,new byte[]{schema,GameUploadProtocol.Abort});}
                    catch(Exception){}
                }
            }finally{
                if(acquired)controller.EndKeyRemap(path,connection);
                gameInstalling=false;
            }
            await ReportKdGame(status,false,installed?(int?)100:null);
            ConsiderSoftwareUpdateInstall();
        }
    }
}

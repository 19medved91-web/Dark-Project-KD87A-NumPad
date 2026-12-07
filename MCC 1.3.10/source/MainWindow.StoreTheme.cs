using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private bool storeThemeBusy,storeThemePreparedMovieMedia,storeThemePreparedMovieProfiles;
        private int storeThemePreparedRequest,storeThemePreparedFormat,storeThemePreparedThemeId;
        private uint storeThemePreparedConnection;
        private string storeThemePreparedPath;
        private string installedThemePath, installedThemeState;
        private uint installedThemeConnection, installedThemeGeneration;
        private bool installedThemeReadNeeded = true, installedThemeReading;
        private int installedThemePendingRetries;

        private async void ShowInstalledTheme(string state, DisplayResourcesStatus status = null)
        {
            if (closing || IsDisposed || web.CoreWebView2 == null || installedThemeState == state) return;
            installedThemeState = state;
            if(state!="installed")ForgetPortableTheme();
            try {
                var name = state == "installed" ? InstalledThemeIndex.Find(Program.DataRoot, status.Crc, status.Total) : null;
                if(state=="installed"&&name==null)portableStatus=status;
                await PublishInstalledTheme(state,status,name);
                UpdatePortableThemeVisibility();
            } catch (Exception) { installedThemeState = null; }
        }

        private Task PublishInstalledTheme(string state,DisplayResourcesStatus status,InstalledThemeName name)
        {
            var value=new {state,connection=installedThemeConnection,crc32=state=="installed"?status.Crc.ToString("X8"):null,
                bytes=status==null?0u:status.Total,displayStatus=status==null?0:(int)status.DisplayStatus,
                id=name==null?null:name.Id,name=name==null?null:name.Name,folderRevision=name==null?null:name.FolderRevision};
            return web.ExecuteScriptAsync("window.__nativeInstalledTheme&&window.__nativeInstalledTheme("+Program.Json.Serialize(value)+")");
        }

        private void InvalidateInstalledTheme()
        {
            ForgetPortableTheme();
            ++installedThemeGeneration;
            installedThemeReadNeeded = true;
            installedThemePendingRetries = 0;
            installedThemeState = null;
        }

        private void RequestInstalledThemeRead()
        {
            if (!installedThemeReading) InvalidateInstalledTheme();
            ObserveInstalledTheme();
        }

        private void ObserveInstalledTheme()
        {
            if (!interfaceUsable || closing || IsDisposed || web.CoreWebView2 == null) return;
            string path = null;
            int count = 0;
            if (!serviceSuspended && serviceDiscovery != null && serviceTransport != null) {
                foreach (var entry in serviceDiscovery.Entries)
                    if (entry.Target == 1) { path = entry.Path; ++count; }
            }
            if (count != 1) path = null;
            uint connection = path == null ? 0 : serviceTransport.Controller.Connection(path);
            if (path != installedThemePath || connection != installedThemeConnection) {
                installedThemePath = path;
                installedThemeConnection = connection;
                InvalidateInstalledTheme();
            }
            if (connection == 0) {
                bool present = !serviceSuspended && lastPresence != null && lastPresence.ok && lastPresence.kd;
                ShowInstalledTheme(count == 0 && !present ? "disconnected" : "unavailable");
                return;
            }
            var controller = serviceTransport.Controller;
            if (controller.Error(path) != null || controller.StoreThemeFormat(path) == 0) {
                installedThemeReadNeeded = true;
                ShowInstalledTheme("unavailable"); return;
            }
            if (!installedThemeReadNeeded || installedThemeReading) return;
            ShowInstalledTheme("reading");
            if (FirmwareBusy || cleanupPreparing || lightingOperation != null || !controller.Ready(path) ||
                !controller.BeginDisplayResources(path, connection, HidServiceContract.StoreThemeOperation)) return;
            installedThemeReading = true;
            installedThemeReadNeeded = false;
            ReadInstalledTheme(path, connection, installedThemeGeneration);
        }

        private async void ReadInstalledTheme(string path, uint connection, uint generation)
        {
            var controller = serviceTransport.Controller;
            DisplayResourcesStatus status = null;
            try {
                byte detail = (byte)(controller.StoreThemeRecoverySupported(path) ? 1 : 0);
                status = await DisplayResourceCall(path, connection, new byte[] { 1, 0, detail, 0 }, 10000, 0, null, false);
            } catch (Exception) { }
            finally {
                controller.EndDisplayResources(path, connection);
                installedThemeReading = false;
            }
            ObserveInstalledTheme();
            if (generation != installedThemeGeneration || closing || serviceSuspended ||
                controller.Connection(path) != connection || controller.Error(path) != null) return;
            if (status == null || (status.Ready ? status.Total == 0 : status.Crc != 0 || status.Total != 0)) {
                ShowInstalledTheme("unavailable"); return;
            }
            ShowInstalledTheme(status.Pending ? "pending" : status.Ready ? "installed" : "empty", status);
            // Startup verification can finish just after INFO. Only a visible window gets
            // up to three follow-ups, with the channel released between requests.
            if (status.Pending && Visible && WindowState != FormWindowState.Minimized && installedThemePendingRetries < 3) {
                await Task.Delay(500 << installedThemePendingRetries++);
                if (generation == installedThemeGeneration && Visible && WindowState != FormWindowState.Minimized && !closing) {
                    installedThemeReadNeeded = true;
                    ObserveInstalledTheme();
                }
            }
        }

        private async Task<int> ReadMaximumThemeFormat(string path,uint connection)
        {
            var status=await DisplayResourceCall(path,connection,new byte[]{1,0,3,0},10000,1);
            int maximum=status.Status==1?serviceTransport.Controller.StoreThemeFormat(path):status.MaximumThemeFormat;
            // Select the existing LE contract, including when an older KD advertises BE11.
            return Math.Min(maximum,10);
        }
        private async Task<bool> ReadMovieMediaCapability(string path,uint connection)
        {
            // Optional read-only feature query. Older firmware returns FORMAT;
            // it continues to receive its existing animation package.
            var status=await DisplayResourceCall(path,connection,new byte[]{1,0,4,0},10000,1);
            return status.Status==0&&status.MovieMedia&&status.MaximumThemeFormat>=10;
        }
        private async Task<bool> ReadMovieProfilesCapability(string path,uint connection)
        {
            var status=await DisplayResourceCall(path,connection,new byte[]{1,0,5,0},10000,1);
            return status.Status==0&&status.MovieProfiles&&status.MaximumThemeFormat>=10;
        }
        private async void PrepareStoreThemeFromUi(Dictionary<string,object> message)
        {
            object request,id;
            if(!message.TryGetValue("requestId",out request)||!(request is int)||(int)request<1||
                !message.TryGetValue("themeId",out id)||!(id is int)||(int)id<1)return;
            int requestId=(int)request,themeFormat=0;uint connection=0;string path=null,error=null;
            bool acquired=false,owned=false,legacyPaused=false,movieMedia=false,movieProfiles=false;
            try{
                if(Program.OfflineUi||closing||FirmwareBusy||lightingOperation!=null||serviceDiscovery==null||serviceTransport==null)
                    throw new IOException("KD недоступна или занята.");
                int devices=0;
                foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){path=entry.Path;devices++;}
                if(devices!=1)throw new IOException("Для загрузки подключите одну KD.");
                storeThemeBusy=true;owned=true;storeThemePreparedRequest=0;storeThemePreparedMovieMedia=false;storeThemePreparedMovieProfiles=false;
                legacyPaused=true;await PauseLegacyLcdForDisplay();
                connection=serviceTransport.Controller.Connection(path);
                if(connection!=0&&serviceTransport.Controller.Error(path)!=null){
                    // A new explicit Apply may recover its failed connection.
                    // The retired workers drain before HELLO/capabilities on a
                    // fresh Link; no old BEGIN/window/commit is resubmitted.
                    if(!serviceTransport.Reconnect(path,1))throw new IOException("Не удалось открыть новый сеанс KD после ошибки.");
                    connection=0;
                }
                connection=await AcquireThemeDisplaySession(path,connection,HidServiceContract.StoreThemeOperation);acquired=true;
                themeFormat=await ReadMaximumThemeFormat(path,connection);
                if((int)id==5&&themeFormat>=10){
                    movieProfiles=await ReadMovieProfilesCapability(path,connection);
                    movieMedia=movieProfiles||await ReadMovieMediaCapability(path,connection);
                }
                if(themeFormat<1||themeFormat>11||serviceTransport.Controller.Connection(path)!=connection)
                    throw new IOException("Подключение KD изменилось. Повторите применение темы.");
                storeThemePreparedRequest=requestId;storeThemePreparedConnection=connection;storeThemePreparedPath=path;
                storeThemePreparedFormat=themeFormat;storeThemePreparedThemeId=(int)id;
                storeThemePreparedMovieMedia=movieMedia;
                storeThemePreparedMovieProfiles=movieProfiles;
            }catch(Exception ex){error=ex.Message;}
            finally{
                if(acquired)serviceTransport.Controller.EndDisplayResources(path,connection);
                if(owned){storeThemeBusy=false;ObserveGmsPair();}
                if(legacyPaused)ResumeLegacyLcdAfterDisplay();
            }
            if(closing||IsDisposed||web.CoreWebView2==null)return;
            try{await web.ExecuteScriptAsync("window.__nativeStoreThemePrepareResult&&window.__nativeStoreThemePrepareResult("+
                Program.Json.Serialize(new{requestId,ok=error==null,themeFormat,connection,movieProfiles,message=error})+")");}catch(Exception){}
        }

        private const int LegacyStoreThemeBytes = 130816, LegacyExpandedStoreThemeBytes = 4714464,
            MaxStoreThemeBytes = 6418400;

        private async Task ReportStoreTheme(int requestId, bool done, bool ok, string message, int percent)
        {
            if (closing || IsDisposed || web.CoreWebView2 == null) return;
            try {
                await web.ExecuteScriptAsync("window.__nativeStoreThemeResult&&window.__nativeStoreThemeResult(" +
                    Program.Json.Serialize(new { requestId, done, ok, message, percent }) + ")");
            } catch (Exception) { }
        }

        private async Task<uint> AcquireThemeDisplaySession(string path,uint connection,byte operation)
        {
            var controller=serviceTransport.Controller;
            for(int attempt=0;!closing;++attempt){
                if(connection==0)connection=controller.Connection(path);
                if(connection!=0&&controller.BeginDisplayResources(path,connection,operation))return connection;
                string reason=controller.StoreThemeStartError(path,connection);
                if(reason!=null)throw new IOException(reason);
                if(attempt==20)throw new IOException(connection==0?"KD ещё не подключилась.":"Канал KD занят или ещё не готов. Повторите установку.");
                await Task.Delay(100);
            }
            throw new OperationCanceledException("ПО закрыто.");
        }

        private async Task<bool> SendThemeWindow(string path,uint connection,int offset,int rawBytes,uint crc,byte[] payload)
        {
            bool compressed=rawBytes!=payload.Length;
            byte[] flush=new byte[compressed?20:16];
            flush[0]=1;
            flush[1]=compressed?HidFeatureWork.ThemeWindowCompressed:HidFeatureWork.ThemeWindowRaw;
            Wire.Put(flush,4,(uint)offset);
            Wire.Put(flush,8,(uint)payload.Length);
            if(compressed)Wire.Put(flush,12,(uint)rawBytes);
            Wire.Put(flush,flush.Length-4,crc);
            for(int attempt=0;attempt<3;attempt++){
                var receipt=await DisplayResourceCall(path,connection,flush,10000,
                    DisplayResourcesStatus.ThemeWindowDiscarded,payload);
                if(receipt.Status!=DisplayResourcesStatus.ThemeWindowDiscarded)return true;
            }
            return false;
        }

        private static int ThemeMasks(byte[] data, int field, int count)
        {
            int width = data[field + 2], height = data[field + 3];
            if (width == 0 || height == 0 || data[field] + width > 240 || data[field + 1] + height > 135)
                throw new InvalidDataException("Текст темы выходит за пределы дисплея KD.");
            return ((width + 7) / 8) * height * count;
        }

        private static byte[] StoreThemeBlob(byte[] data, int themeId)
        {
            if (data.Length < 64832 || data.Length > MaxStoreThemeBytes ||
                data[0] != 'M' || data[1] != 'T' || data[2] != 'H' || data[3] != '1' ||
                data[4] < 1 || data[4] > 11 || (data[4]<4&&data.Length>LegacyStoreThemeBytes) ||
                (data[4]<7&&data.Length>LegacyExpandedStoreThemeBytes) ||
                themeId < 1 || (data[4] < 10 && (themeId > 3 || data[5] != themeId)))
                throw new InvalidDataException("Неверный формат темы KD.");
            if(data[4]>=10&&data[5]==128){ScreenAnimation.Validate(data);return data;}
            int features=data[4]>=10?data[5]:data[5]==3?21:data[5]==2?10:0;
            if((features&~31)!=0)throw new InvalidDataException("Неверные свойства темы KD.");
            bool panel=(features&1)!=0;
            int alternateBytes = 0;
            if (Wire.U32(data, 28) != 0) {
                int alternateWidth = data[30], alternateHeight = data[31];
                alternateBytes = 2 * alternateWidth * alternateHeight;
                if (alternateBytes == 0 || alternateBytes > 8192 ||
                    data[28] + alternateWidth > 240 || data[29] + alternateHeight > 135)
                    throw new InvalidDataException("Неверная область анимации темы KD.");
            }
            int width = data[8], height = data[9], colon = data[11];
            int indicatorBytes = data[4] >= 2 ? 24 : 0;
            int footer = 64832 + ((width + 7) / 8) * height * 11 +
                ThemeMasks(data, 16, 7) + ThemeMasks(data, 22, 43) + alternateBytes * (data[4] >= 3 ? 8 : 1);
            int expected = footer + indicatorBytes;
            if (width == 0 || height == 0 || colon == 0 || colon > width ||
                data[6] + 4 * width + 4 * data[10] + colon > 240 || data[7] + height > 135 ||
                data.Length < expected)
                throw new InvalidDataException("Неверная раскладка ресурсов темы KD.");
            ValidateThemeIndicators(data,footer,indicatorBytes);
            if (data[4] >= 3) {
                if (data[4]<10 && panel != (alternateBytes == 0))
                    throw new InvalidDataException("Неверный набор кадров глаз KD.");
                if(data[4]==3)ValidateThemeAnimations(data,expected);
                else{
                    bool eventDma=data[4]>=7;
                    int blackSource=0;
                    int stripEnd=expected+16800,alternateIndicators=eventDma||panel?30:0;
                    int alternateAt=stripEnd+(eventDma?16800:0);
                    ValidateThemeIndicators(data,alternateAt,alternateIndicators);
                    bool profileDma=data[4]>=5;
                    int first=alternateAt+alternateIndicators;
                    if(eventDma){
                        int aligned=Math.Max(first,131040);
                        for(int at=first;at<aligned;at++)
                            if(at>=data.Length||data[at]!=0)
                                throw new InvalidDataException("Неверное начало фона восстановления темы KD.");
                        first=aligned;
                        ValidateThemeWireCopy(data,expected,first,16800);
                        ValidateThemeWireCopy(data,32+240*100*2,first+16800,16800);
                        ValidateThemeWireCopy(data,stripEnd,first+33600,16800);
                        first+=50400;
                    }
                    if(profileDma){
                        first=Math.Max(first,131040);
                        if(panel){
                            blackSource=first;
                            int end=first+64800;
                            if(end>data.Length)throw new InvalidDataException("Фон анимации часов KD отсутствует.");
                            for(int at=first;at<end;at++)
                                if(data[at]!=0)throw new InvalidDataException("Неверный фон анимации часов KD.");
                            first=end;
                            if(data[4]>=6){
                                end=first+64800;
                                if(end>data.Length)throw new InvalidDataException("Фон восстановления часов KD отсутствует.");
                                ValidateThemeWireCopy(data,32,first,64800);
                                first=end;
                            }
                        }
                    }
                    ThemeDictionary cacheDictionary=null;
                    if(eventDma)first=ValidateThemeClockAtlas(data,first,features,blackSource,out cacheDictionary);
                    ValidateThemeTracks(data,first,profileDma,data[4]>=6,eventDma,data[4]>=8,blackSource,cacheDictionary);
                }
            } else if (data.Length != expected)
                throw new InvalidDataException("Неверная длина ресурсов темы KD.");
            return data;
        }

        private static int ThemeU16(byte[] data,int at)
        {return data[at]|data[at+1]<<8;}

        private static void ValidateThemeWireCopy(byte[] data,int source,int target,int count)
        {
            if(source<0||target<0||source+count>data.Length||target+count>data.Length)
                throw new InvalidDataException("Фон восстановления темы KD отсутствует.");
            bool littleEndian=data[4]<11;
            for(int at=0;at<count;at+=2)
                if(data[target+at]!=data[source+at+(littleEndian?1:0)]||
                    data[target+at+1]!=data[source+at+(littleEndian?0:1)])
                    throw new InvalidDataException("Неверный фон восстановления темы KD.");
        }

        private static int ThemeDateSplit(byte[] data,int masks,int width,int height)
        {
            int stride=(width+7)/8,plane=stride*height,dayRight=-1,monthLeft=width;
            for(int glyph=0;glyph<43;glyph++)for(int y=0;y<height;y++)for(int x=0;x<width;x++){
                if((data[masks+glyph*plane+y*stride+x/8]&(1<<(x&7)))==0)continue;
                if(glyph<31)dayRight=Math.Max(dayRight,x);
                else monthLeft=Math.Min(monthLeft,x);
            }
            if(dayRight<0||monthLeft>=width||dayRight>=monthLeft)
                throw new InvalidDataException("Области дня и месяца KD пересекаются.");
            return (dayRight+monthLeft+1)/2;
        }

        private static int ThemeReferenceBytes(int width,int height)
        {return 2*((width*height*2+511)/512);}
        private static void ValidateThemeClockPatch(byte[] data,ref int cursor,int x,int y,int width,int height,
            int mask,int stride,int maskX,int color,int lastRowColor=-1,ThemeDictionary dictionary=null)
        {
            int begin=cursor;
            if(dictionary!=null){
                int references=ThemeReferenceBytes(width,height);
                if(begin<0||references>dictionary.Start-begin)
                    throw new InvalidDataException("Готовый кадр часов KD выходит за границы.");
                for(int at=0;at<references;at+=2){
                    int id=ThemeU16(data,begin+at);
                    if(id==65535){
                        if(dictionary.Zero==0)throw new InvalidDataException("Чёрный блок часов KD отсутствует.");
                    }else{
                        if(id>=dictionary.Blocks)throw new InvalidDataException("Часы KD ссылаются за пределы словаря.");
                        dictionary.Used[id]=true;
                    }
                }
            }
            for(int row=0;row<height;row++)for(int column=0;column<width;column++){
                int background=32+((y+row)*240+x+column)*2;
                int expected=data[background]<<8|data[background+1],bit=column+maskX;
                if(mask>=0&&(data[mask+row*stride+bit/8]&(1<<(bit&7)))!=0)
                    expected=row==height-1&&lastRowColor>=0?lastRowColor:color;
                int pixel=2*(row*width+column),source=begin+pixel;
                if(dictionary!=null){
                    int id=ThemeU16(data,begin+2*(pixel/512));
                    source=id==65535?dictionary.Zero+pixel%512:dictionary.Start+id*512+pixel%512;
                }
                if((data[4]>=11?(data[source]<<8|data[source+1]):ThemeU16(data,source))!=expected)
                    throw new InvalidDataException("Готовые кадры часов KD не совпадают с оформлением.");
            }
            cursor+=dictionary!=null?ThemeReferenceBytes(width,height):width*height*2;
        }

        private static int ValidateThemeClockAtlas(byte[] data,int start,int features,int expectedZero,out ThemeDictionary dictionary)
        {
            if(start+2>data.Length)throw new InvalidDataException("Готовые кадры часов KD отсутствуют.");
            int split=data[start],clockW=data[8],clockH=data[9],colonW=data[11];
            int weekdayW=data[18],weekdayH=data[19],dateW=data[24],dateH=data[25];
            int clockStride=(clockW+7)/8,clockPlane=clockStride*clockH;
            int weekdayStride=(weekdayW+7)/8,weekdayPlane=weekdayStride*weekdayH;
            int dateStride=(dateW+7)/8,datePlane=dateStride*dateH;
            bool compact=data[4]>=9;
            int size=compact?2+29*ThemeReferenceBytes(clockW,clockH)+2*ThemeReferenceBytes(colonW,clockH)+
                7*ThemeReferenceBytes(weekdayW,weekdayH)+31*ThemeReferenceBytes(split,dateH)+
                12*ThemeReferenceBytes(dateW-split,dateH):
                2+80*clockW*clockH+4*colonW*clockH+14*weekdayW*weekdayH+
                62*split*dateH+24*(dateW-split)*dateH;
            dictionary=compact?ReadThemeDictionary(data,start+size,expectedZero):null;
            int mask=64832,dateMasks=mask+11*clockPlane+7*weekdayPlane;
            if(data[start+1]!=0||split<1||split>=dateW||size>data.Length-start||
                split!=ThemeDateSplit(data,dateMasks,dateW,dateH))
                throw new InvalidDataException("Неверная раскладка кадров часов KD.");
            int cursor=start+2,hour=ThemeU16(data,12),minute=ThemeU16(data,14);
            int weekday=ThemeU16(data,20),date=ThemeU16(data,26);
            for(int slot=0;slot<4;slot++){
                int x=data[6]+slot*(clockW+data[10])+(slot>=2?colonW+data[10]:0);
                int digits=compact?new[]{3,10,6,10}[slot]:10;
                for(int digit=0;digit<digits;digit++)
                    ValidateThemeClockPatch(data,ref cursor,x,data[7],clockW,clockH,
                        mask+digit*clockPlane,clockStride,0,slot<2?hour:minute,-1,dictionary);
            }
            int colonX=data[6]+2*(clockW+data[10]);
            ValidateThemeClockPatch(data,ref cursor,colonX,data[7],colonW,clockH,
                mask+10*clockPlane,clockStride,0,hour,-1,dictionary);
            ValidateThemeClockPatch(data,ref cursor,colonX,data[7],colonW,clockH,
                (features&2)!=0?mask+10*clockPlane:-1,clockStride,0,minute,-1,dictionary);
            mask+=11*clockPlane;
            for(int day=0;day<7;day++)
                ValidateThemeClockPatch(data,ref cursor,data[16],data[17],weekdayW,weekdayH,
                    mask+day*weekdayPlane,weekdayStride,0,weekday,(features&4)!=0&&(data[4]>=10||weekdayH==28)?date:-1,dictionary);
            mask+=7*weekdayPlane;
            for(int day=0;day<31;day++)
                ValidateThemeClockPatch(data,ref cursor,data[22],data[23],split,dateH,
                    mask+day*datePlane,dateStride,0,date,-1,dictionary);
            for(int month=0;month<12;month++)
                ValidateThemeClockPatch(data,ref cursor,data[22]+split,data[23],dateW-split,dateH,
                    mask+(31+month)*datePlane,dateStride,split,date,-1,dictionary);
            if(cursor!=start+size)throw new InvalidDataException("Неверная длина кадров часов KD.");
            return cursor;
        }

        private static void ValidateThemeIndicators(byte[] data,int start,int count)
        {
            if(start+count>data.Length)throw new InvalidDataException("Индикаторы темы KD отсутствуют.");
            for(int at=start;at<start+count;at+=6){
                int w=data[at+2],h=data[at+3];
                if(w<1||w>16||h<1||h>16||data[at]+w>240||data[at+1]+h>135)
                    throw new InvalidDataException("Индикатор выходит за пределы дисплея KD.");
            }
        }

        private static void ValidateThemeAnimations(byte[] data,int table)
        {
            const int entries=15,entryBytes=8;
            int payload=table+entries*entryBytes,cursor=payload;
            if(payload>=data.Length)throw new InvalidDataException("Атлас анимации KD отсутствует.");
            for(int at=table;at<payload;at+=entryBytes){
                int w=data[at+2],h=data[at+3],length=ThemeU16(data,at+6);
                if(w<1||h<1||data[at]+w>240||data[at+1]+h>135||
                    ThemeU16(data,at+4)!=cursor-payload||length>data.Length-cursor)
                    throw new InvalidDataException("Неверная область анимации KD.");
                ValidateThemeFrame(data,cursor,cursor+length,w,h,30);
                cursor+=length;
            }
            if(cursor!=data.Length)throw new InvalidDataException("Неверная длина атласа анимации KD.");
        }

        private sealed class ThemeDictionary
        {
            internal int Start,Blocks,Zero;
            internal bool[] Used;
        }
        private static ThemeDictionary ReadThemeDictionary(byte[] data,int table,int expectedZero)
        {
            const int blockBytes=512,footerBytes=16;
            if(data.Length<table+15*12+footerBytes)
                throw new InvalidDataException("Словарь кадров KD отсутствует.");
            int footer=data.Length-footerBytes;
            uint start=Wire.U32(data,footer+4),bytes=Wire.U32(data,footer+8),zero=Wire.U32(data,footer+12);
            if(Wire.U32(data,footer)!=0x3144424du||start<131040||start>footer||
                (start-131040)%blockBytes!=0||bytes%blockBytes!=0||bytes!=(uint)footer-start||
                bytes==0||bytes/blockBytes>=65535||zero!=(uint)expectedZero||
                expectedZero!=0&&(expectedZero<131040||expectedZero>table-64800))
                throw new InvalidDataException("Неверные границы словаря кадров KD.");
            return new ThemeDictionary{Start=(int)start,Blocks=(int)(bytes/blockBytes),Zero=(int)zero,
                Used=new bool[bytes/blockBytes]};
        }
        private static void ValidateThemeTracks(byte[] data,int table,bool profileDma,bool sharedProfileRect,
            bool eventDma,bool dictionaryFrames,int expectedZero,ThemeDictionary cacheDictionary=null)
        {
            const int entries=15,entryBytes=12,recordBytes=8,blockBytes=512;
            var dictionary=dictionaryFrames?(cacheDictionary??ReadThemeDictionary(data,table,expectedZero)):null;
            int contentEnd=dictionary==null?data.Length:dictionary.Start;
            int payload=table+entries*entryBytes,cursor=payload;
            if(payload>=contentEnd)throw new InvalidDataException("Кадры анимации KD отсутствуют.");
            for(int at=table;at<payload;at+=entryBytes){
                int index=(at-table)/entryBytes;
                int w=data[at+2],h=data[at+3],count=data[at+4],repeat=data[at+5],duration=ThemeU16(data,at+6);
                if(sharedProfileRect&&index<3)
                    for(int axis=0;axis<4;axis++)
                        if(data[at+axis]!=data[table+axis])
                            throw new InvalidDataException("Области трёх профилей KD должны совпадать.");
                if(w<1||h<1||data[at]+w>240||data[at+1]+h>135||count<1||count>120||
                    (repeat!=255&&repeat>=count)||duration<1||duration>5000)
                    throw new InvalidDataException("Неверная дорожка анимации KD.");
                bool raw=profileDma&&(data[4]>=10||index<3||(eventDma&&index>=5));
                bool references=dictionaryFrames&&raw;
                int records=(count+1)*recordBytes,blocks=(2*w*h+blockBytes-1)/blockBytes;
                int frameBytes=references?2*blocks:2*w*h;
                uint relativeEnd=at+entryBytes<payload?Wire.U32(data,at+entryBytes+8):
                    references?(uint)(cursor-payload+records+count*frameBytes):(uint)(data.Length-payload);
                if(Wire.U32(data,at+8)!=cursor-payload||relativeEnd>contentEnd-payload||
                    relativeEnd<=cursor-payload)
                    throw new InvalidDataException("Неверная дорожка анимации KD.");
                int end=payload+(int)relativeEnd,length=end-cursor;
                if(records>=length||ThemeU16(data,cursor)!=0||Wire.U32(data,cursor+4)!=records)
                    throw new InvalidDataException("Неверное начало анимации KD.");
                for(int frame=0;frame<count;frame++){
                    int record=cursor+frame*recordBytes,next=record+recordBytes;
                    int time=ThemeU16(data,record),nextTime=ThemeU16(data,next),flags=references?1:0;
                    uint from=Wire.U32(data,record+4),to=Wire.U32(data,next+4);
                    if(ThemeU16(data,record+2)!=flags||nextTime<=time||nextTime>duration||from<records||
                        to<=from||to>length||(frame==count-1&&(to!=length||nextTime!=duration||ThemeU16(data,next+2)!=flags)))
                        throw new InvalidDataException("Неверное смещение кадра KD.");
                    if(raw){
                        if(to-from!=frameBytes)
                            throw new InvalidDataException("Неверная длина готового кадра KD.");
                        if(references)for(int block=0;block<blocks;block++){
                            int id=ThemeU16(data,cursor+(int)from+2*block);
                            if(id==65535){
                                if(dictionary.Zero==0)throw new InvalidDataException("Чёрный блок кадра KD отсутствует.");
                            }else{
                                if(id>=dictionary.Blocks)throw new InvalidDataException("Кадр KD ссылается за пределы словаря.");
                                dictionary.Used[id]=true;
                            }
                        }
                    }else ValidateThemeFrame(data,cursor+(int)from,cursor+(int)to,w,h,38);
                }
                cursor=end;
            }
            if(dictionary!=null){
                int aligned=131040+((Math.Max(cursor,131040)-131040+blockBytes-1)/blockBytes)*blockBytes;
                if(dictionary.Start!=aligned)throw new InvalidDataException("Неверное начало словаря кадров KD.");
                for(int at=cursor;at<dictionary.Start;at++)
                    if(data[at]!=0)throw new InvalidDataException("Лишние данные перед словарём кадров KD.");
                if(dictionary.Blocks==1&&!dictionary.Used[0]&&dictionary.Zero!=0){
                    // Mandatory minimum pool for an all-black Clock theme.
                    for(int at=dictionary.Start;at<dictionary.Start+blockBytes;at++)
                        if(data[at]!=0)throw new InvalidDataException("Лишние данные в пустом словаре кадров KD.");
                }else foreach(bool used in dictionary.Used)
                    if(!used)throw new InvalidDataException("Неиспользуемый блок словаря кадров KD.");
            }
        }

        private static void ValidateThemeFrame(byte[] data,int begin,int end,int width,int height,int paletteBytes)
        {
            int rows=begin+paletteBytes,runs=rows+2*(height+1);
            if(runs>end||ThemeU16(data,rows)!=0||ThemeU16(data,rows+2*height)!=end-runs)
                throw new InvalidDataException("Неверная область кадра KD.");
            int start=0;
            for(int row=0;row<height;row++){
                int next=ThemeU16(data,rows+2*(row+1));
                if(next<start||next>end-runs)throw new InvalidDataException("Неверная строка анимации KD.");
                if(next==start)continue;
                int pixels=0;
                for(int i=start;i<next;i++){
                    byte run=data[runs+i];
                    if(run==0xf0){
                        if(++i==next)throw new InvalidDataException("Неполная строка анимации KD.");
                        pixels+=16+data[runs+i];
                    }else pixels+=(run>>4)+1;
                }
                if(pixels!=width)throw new InvalidDataException("Неверная ширина строки анимации KD.");
                start=next;
            }
        }

        private async Task<byte[]> ReadBearTheme(Dictionary<string,object> message)
        {
            object revision;
            if(message.TryGetValue("revision",out revision)&&revision!=null){
                StoreCatalog snapshot;UpdateRemoteFile file;
                if(!(revision is string)||!storeSnapshots.TryGetValue((string)revision,out snapshot)||
                    !snapshot.TryGetFile("bear-kd.md.theme",out file)||file.Bytes<64832||file.Bytes>LegacyStoreThemeBytes)
                    throw new InvalidDataException("Готовый пакет темы отсутствует в выбранной версии магазина.");
                return await ReadStoreFileAsync(snapshot,file);
            }
            using (var stream = OpenStoreResource("bear-kd.md.theme", false)) {
                if (stream == null) throw new IOException("Файл темы «Медведь рассвет» отсутствует в Resources.");
                if (stream.Length < 64832 || stream.Length > LegacyStoreThemeBytes)
                    throw new InvalidDataException("Недопустимый размер темы KD.");
                using (var reader = new BinaryReader(stream))
                    return reader.ReadBytes((int)stream.Length);
            }
        }

        private async void InstallStoreThemeFromUi(Dictionary<string,object> message)
        {
            object request, id, encoded, resource;
            if (!message.TryGetValue("requestId", out request) || !(request is int) || (int)request < 1) return;
            int requestId = (int)request;
            var totalTime = Stopwatch.StartNew();
            if (Program.OfflineUi || closing || FirmwareBusy || lightingOperation != null ||
                serviceDiscovery == null || serviceTransport == null) {
                await ReportStoreTheme(requestId, true, false, "KD недоступна или занята.", 0);
                return;
            }
            bool nativeAnimation=message.ContainsKey("nativeAnimation")&&message["nativeAnimation"] is bool&&(bool)message["nativeAnimation"];
            bool preparedBear = message.TryGetValue("preparedBear", out resource) && resource is bool && (bool)resource;
            message.TryGetValue("base64", out encoded);
            if (!message.TryGetValue("themeId", out id) || !(id is int) ||
                (preparedBear ? (int)id != 1 : nativeAnimation ? (int)id != 5 : !(encoded is string))) {
                await ReportStoreTheme(requestId, true, false, "Пакет темы KD отсутствует.", 0);
                return;
            }
            string path = null;
            int countKd = 0;
            foreach (var entry in serviceDiscovery.Entries)
                if (entry.Target == 1) { path = entry.Path; ++countKd; }
            if (countKd != 1) {
                await ReportStoreTheme(requestId, true, false, "Для загрузки подключите одну KD.", 0);
                return;
            }
            var controller = serviceTransport.Controller;
            uint connection = controller.Connection(path);
            if(storeThemePreparedRequest!=requestId||storeThemePreparedConnection!=connection||storeThemePreparedPath!=path||storeThemePreparedThemeId!=(int)id){
                await ReportStoreTheme(requestId,true,false,"Подключение KD изменилось. Повторите применение темы.",0);return;
            }
            int preparedFormat=storeThemePreparedFormat;
            bool preparedMovieMedia=storeThemePreparedMovieMedia;
            bool preparedMovieProfiles=storeThemePreparedMovieProfiles;
            storeThemePreparedRequest=0;
            byte[] blob = null;
            string validationError = null;
            storeThemeBusy = true;
            try {
                if (!preparedBear && !nativeAnimation && ((string)encoded).Length > (MaxStoreThemeBytes + 2) / 3 * 4)
                    throw new InvalidDataException("Недопустимый размер темы KD.");
                byte[] profileBytes=null;
                if(nativeAnimation&&preparedMovieProfiles){
                    object profiles;
                    if(!message.TryGetValue("profilesBase64",out profiles)||!(profiles is string)||
                        ((string)profiles).Length<1||((string)profiles).Length>(MaxStoreThemeBytes+2)/3*4)
                        throw new InvalidDataException("Пакет профилей анимации отсутствует.");
                    profileBytes=Convert.FromBase64String((string)profiles);
                }
                blob = StoreThemeBlob(preparedBear ? await ReadBearTheme(message) : nativeAnimation ? ReadAnimationTheme(preparedFormat,preparedMovieMedia,profileBytes) : Convert.FromBase64String((string)encoded), (int)id);
                if(closing||controller.Connection(path)!=connection)
                    throw new IOException("Подключение KD изменилось. Повторите применение темы.");
                if(blob[4]!=preparedFormat)
                    throw new InvalidDataException("Формат пакета не совпал с подтверждёнными возможностями KD. Запись не начата.");
            }
            catch (Exception ex) { validationError = ex.Message; blob = null; }
            if (blob == null) {
                storeThemeBusy = false;
                await ReportStoreTheme(requestId, true, false, validationError, 0);
                return;
            }
            InvalidateInstalledTheme();
            ObserveInstalledTheme();
            bool acquired = false, started = false, complete = false, legacyPaused = false;
            string result = null;
            string phase = "Подключение к KD";
            int written = 0, savedFragments = 0;
            var phaseTime = new Stopwatch();
            double prepareSeconds = 0, writeSeconds = 0;
            try {
                try {
                    legacyPaused=true;await PauseLegacyLcdForDisplay();
                    connection=await AcquireThemeDisplaySession(path,connection,39);
                    acquired=true;firmwareGraphicsBusy=true;
                    phase="Проверка системных надписей KD";
                    await ReportStoreTheme(requestId,false,true,phase+"…",0);
                    try{await EnsureStoreThemeResources(path,connection,requestId);}
                    finally{controller.EndDisplayResources(path,connection);acquired=false;}
                    phase="Подключение к KD";
                    connection=await AcquireThemeDisplaySession(path,connection,HidServiceContract.StoreThemeOperation);
                    acquired=true;
                    int supportedFormat = blob[4]>=9?await ReadMaximumThemeFormat(path,connection):controller.StoreThemeFormat(path);
                    if (blob[4] != supportedFormat)
                        throw new IOException("Подключённая KD не поддерживает формат этого пакета темы.");
                    if(blob[4]>=10&&blob[5]==128&&blob[7]==3&&!await ReadMovieMediaCapability(path,connection))
                        throw new IOException("Подключённая KD не подтвердила индикацию громкости и яркости для анимации. Запись не начата.");
                    if(blob[4]>=10&&blob[5]==128&&blob[7]==7&&!await ReadMovieProfilesCapability(path,connection))
                        throw new IOException("Подключённая KD не подтвердила профили анимации. Запись не начата.");
                    firmwareGraphicsBusy = true;
                    uint crc = Wire.Crc(blob, blob.Length), size = (uint)blob.Length;
                    bool displayStatusSupported = controller.StoreThemeRecoverySupported(path);
                    bool fastUpload = controller.StoreThemeFastUploadSupported(path);
                    bool compressedUpload = controller.StoreThemeCompressedUploadSupported(path);
                    byte[] info = {1, 0, (byte)(supportedFormat>=4?2:displayStatusSupported?1:0), 0};
                    phase = "Чтение состояния темы";
                    var current = await DisplayResourceCall(path, connection, info, 10000);
                    if(supportedFormat>=4&&size>current.Capacity)
                        throw new IOException("Тема требует "+size.ToString("N0")+" байт, подключённая KD предоставляет "+current.Capacity.ToString("N0")+" байт. Установка не начата.");
                    int verifyAttempts=supportedFormat>=4?1200:120;
                    for (int attempt = 0; current.Pending && attempt < verifyAttempts; ++attempt) {
                        await Task.Delay(500);
                        current = await DisplayResourceCall(path, connection, info, 10000);
                    }
                    if (current.Pending) throw new IOException("KD ещё проверяет память темы.");
                    if (!current.Ready || current.Crc != crc || current.Total != size) {
                        phase = "Подготовка памяти KD";
                        await ReportStoreTheme(requestId, false, true, "Подготовка памяти KD…", 0);
                        phaseTime.Start();
                        byte[] begin = {1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0};
                        Wire.Put(begin, 4, size);
                        Wire.Put(begin, 8, crc);
                        int prepareTimeout=120000+(int)(size/1024u)*75;
                        started = true;
                        var preparation=await DisplayResourceCall(path,connection,begin,prepareTimeout,9);
                        if(preparation.Status==9){
                            phaseTime.Stop();
                            started=false;
                            if(closing||MessageBox.Show(this,
                                "В выделенных секторах SPI Flash есть прежние данные. Для установки темы нужно стереть эти сектора. Продолжить?",
                                "Память темы KD",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                                throw new IOException("Установка отменена. Прежняя тема сохранена.");
                            begin[2]=1;
                            started=true;
                            phaseTime.Start();
                            await DisplayResourceCall(path,connection,begin,prepareTimeout);
                        }
                        prepareSeconds=phaseTime.Elapsed.TotalSeconds;
                        phaseTime.Restart();
                        phase = "Запись темы на KD";
                        int previous = 0;
                        var encoder=compressedUpload?new ThemeWindowEncoder(blob):null;
                        for (int offset = 0; offset < blob.Length;) {
                            // The first NOR page shares its first 32 bytes
                            // with the commit record. Align subsequent windows.
                            int capacity=fastUpload?HidFeatureWork.ThemeUploadWindowBytes-(offset==0?32:0):24;
                            int count = Math.Min(capacity, blob.Length - offset);
                            bool writeSlow=true;
                            if(fastUpload){
                                byte[] window=new byte[count];
                                Buffer.BlockCopy(blob,offset,window,0,count);
                                uint windowCrc=Wire.Crc(window,count);
                                byte[] compressed=encoder==null?null:encoder.Encode(offset,count);
                                if(compressed!=null&&await SendThemeWindow(path,connection,offset,count,windowCrc,compressed)){
                                    savedFragments+=HidFeatureWork.ThemeFragmentCount(count)-HidFeatureWork.ThemeFragmentCount(compressed.Length);
                                }else if(!await SendThemeWindow(path,connection,offset,count,windowCrc,window)){
                                    // Every retry above has a correlated receipt confirming
                                    // that staging was discarded before any NOR write.
                                    // A failed fast path must not silently switch this or
                                    // any later theme to one command per 24 bytes.
                                    throw new IOException("KD не приняла блок темы после повторных передач. Быстрая установка остановлена. Повторите установку.");
                                }
                                writeSlow=false;
                            }
                            if(writeSlow){
                                // Compatibility only for a device that did not advertise
                                // fast upload; the same capability policy serves all themes.
                                int end=offset+count;
                                while(written<end){
                                    int part=Math.Min(24,end-written);
                                    byte[] chunk=new byte[8+part];
                                    chunk[0]=1;
                                    chunk[1]=2;
                                    Wire.Put(chunk,4,(uint)written);
                                    Buffer.BlockCopy(blob,written,chunk,8,part);
                                    await DisplayResourceCall(path,connection,chunk,10000);
                                    written+=part;
                                }
                            }
                            offset += count;
                            written = offset;
                            int percent = offset * 99 / blob.Length;
                            if (percent != previous) {
                                previous = percent;
                                await ReportStoreTheme(requestId, false, true, "Запись темы на KD", percent);
                            }
                        }
                        writeSeconds=phaseTime.Elapsed.TotalSeconds;
                        phaseTime.Restart();
                        phase = "Подтверждение записи темы";
                        await ReportStoreTheme(requestId, false, true, "Проверка темы на KD…", 99);
                        await DisplayResourceCall(path, connection, new byte[] {1, 3, 0, 0}, 120000);
                        current = await DisplayResourceCall(path, connection, info, 10000);
                    }
                    if (!current.Ready || current.Pending || current.Crc != crc || current.Total != size)
                        throw new IOException("KD не подтвердила записанную тему.");
                    started = false;
                    if (displayStatusSupported) {
                        phase = "Тема сохранена. Проверка отрисовки";
                        if (current.DisplayStatus == 1)
                            await ReportStoreTheme(requestId, false, true, "Отрисовка темы на KD…", 99);
                        for (int attempt = 0; current.DisplayStatus == 1 && attempt < 30; ++attempt) {
                            await Task.Delay(500);
                            current = await DisplayResourceCall(path, connection, info, 10000);
                            if (!current.Ready || current.Crc != crc || current.Total != size)
                                throw new IOException("Сохранённая тема изменилась.");
                        }
                        if (current.DisplayStatus != 2) throw new IOException(current.DisplayStatus == 3
                            ? "KD сообщила об ошибке вывода на дисплей."
                            : "KD не подтвердила вывод на дисплей.");
                    }
                    complete = true;
                    InstalledThemeIndex.Record(Program.DataRoot,crc,size,message);
                    result = displayStatusSupported ? "Тема установлена и выведена на KD." : "Тема сохранена на KD.";
                    if(written!=0)result+=string.Format(" Работа с KD {0:F1} с. Подготовка {1:F1} с, запись {2:F1} с, подтверждение {3:F1} с.",
                        totalTime.Elapsed.TotalSeconds,prepareSeconds,writeSeconds,phaseTime.Elapsed.TotalSeconds);
                    if(savedFragments!=0)result+=string.Format(" Сжатие убрало {0} пакетов данных из подтверждённых блоков.",savedFragments);
                } catch (Exception ex) {
                    result = phase + (phase == "Запись темы на KD"
                        ? " (" + written + " из " + blob.Length + " байт подтверждено). " : ". ") + ex.Message;
                }
                if (!complete && started && !closing && controller.Connection(path) == connection && controller.Error(path) == null) {
                    try { await DisplayResourceCall(path, connection, new byte[] {1, 4, 0, 0}, 5000); }
                    catch (Exception) { }
                }
            } finally {
                if (acquired) {
                    controller.EndDisplayResources(path, connection);
                }
                firmwareGraphicsBusy = false;
                storeThemeBusy = false;
                if(legacyPaused)ResumeLegacyLcdAfterDisplay();
                PublishService();
            }
            await ReportStoreTheme(requestId, true, complete, result, complete ? 100 : 0);
        }
    }
}

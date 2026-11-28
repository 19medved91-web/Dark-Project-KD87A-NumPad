using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace MedvedControl
{
    // PC-side import and exact RGB565 dictionary packaging. No USB/native
    // device calls, background service, frame cache or per-frame Flash writes.
    internal static class ScreenAnimation
    {
        internal const int Width=240,Height=135,MaxFrames=69,BlockBytes=512;
        private const int HeaderBytes=32,Table=131040,FrameBytes=Width*Height*2,
            RefsPerFrame=(FrameBytes+BlockBytes-1)/BlockBytes,RefsBytes=RefsPerFrame*2,
            MaxBytes=6418400,MediaCards=10;
        private const uint Magic=0x3144424d;
        internal sealed class Metadata
        {public int count,fps;public int[] delays;public string id,mode;}
        private sealed class Header
        {internal int Count,Pool,PoolBytes,MediaRefs,MediaCount,Profiles,DirectoryEnd;}
        private sealed class Settings
        {public Settings(){}public int schema=1,fps;public string id,mode;}

        private static ushort U16(byte[] b,int at){return (ushort)(b[at]|b[at+1]<<8);}
        private static uint U32(byte[] b,int at){return (uint)b[at]|(uint)b[at+1]<<8|(uint)b[at+2]<<16|(uint)b[at+3]<<24;}
        private static void Put16(byte[] b,int at,int v){b[at]=(byte)v;b[at+1]=(byte)(v>>8);}
        private static void Put32(byte[] b,int at,uint v){for(int i=0;i<4;i++)b[at+i]=(byte)(v>>(8*i));}
        private static int Align(int value){return (value+BlockBytes-1)/BlockBytes*BlockBytes;}
        private static int Delay(int fps)
        {if(fps<1||fps>50)throw new InvalidDataException("Частота анимации должна быть от 1 до 50 кадров/с.");return Math.Max(20,(int)Math.Round(1000.0/fps));}
        private static string Id(byte[] data)
        {using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data),0,16).Replace("-","").ToLowerInvariant();}

        private static Header ReadHeader(byte[] data)
        {
            if(data==null||data.Length<Table+8+RefsBytes+BlockBytes+16||data.Length>MaxBytes||
                data[0]!='M'||data[1]!='T'||data[2]!='H'||data[3]!='1'||(data[4]!=10&&data[4]!=11)||data[5]!=128||
                data[6]<1||data[6]>MaxFrames||(data[7]!=1&&data[7]!=3&&data[7]!=7)||U32(data,8)!=Table)
                throw new InvalidDataException("Неверный пакет анимации KD.");
            int count=data[6],mediaCount=(data[7]&2)!=0?MediaCards:0;
            int mediaRefs=mediaCount==0?0:Table+count*(8+RefsBytes);
            int end=Table+count*(8+RefsBytes)+mediaCount*RefsBytes;
            int profiles=data[7]==7?end:0;
            if(U32(data,28)!=(uint)profiles||(profiles!=0&&data[4]!=10))
                throw new InvalidDataException("Неверная таблица профилей анимации KD.");
            uint rawPool=U32(data,12);
            if(rawPool>Int32.MaxValue)throw new InvalidDataException("Неверный словарь анимации KD.");
            int pool=(int)rawPool;
            if(U32(data,20)!=(uint)mediaRefs||U32(data,24)!=(uint)mediaCount)
                throw new InvalidDataException("Неверная таблица индикации анимации KD.");
            uint bytes=U32(data,16);
            int footer=data.Length-16;
            if(pool<end||bytes==0||bytes%BlockBytes!=0||
                bytes>(uint)(footer-pool)||pool>footer||pool+(long)bytes!=footer||
                bytes/BlockBytes>65535||U32(data,footer)!=Magic||U32(data,footer+4)!=(uint)pool||
                U32(data,footer+8)!=bytes||U32(data,footer+12)!=0)
                throw new InvalidDataException("Неверные границы словаря анимации KD.");
            if(profiles!=0)end=ProfileDirectory(data,profiles,pool,(int)bytes/BlockBytes,null);
            if(pool!=Table+Align(end-Table))throw new InvalidDataException("Неверное размещение словаря анимации KD.");
            return new Header{Count=count,Pool=pool,PoolBytes=(int)bytes,MediaRefs=mediaRefs,MediaCount=mediaCount,
                Profiles=profiles,DirectoryEnd=end};
        }

        private static int ProfileDirectory(byte[] data,int directory,int limit,int blocks,bool[] used)
        {
            if(directory<0||directory>limit-36||limit>data.Length)
                throw new InvalidDataException("Неверные границы профилей анимации KD.");
            int first=directory+36,end=first;
            for(int profile=0;profile<3;profile++){
                int entry=directory+profile*12,count=data[entry+4];
                if(data[entry]!=0||data[entry+1]!=0||data[entry+2]!=Width||data[entry+3]!=Height||
                    count<1||count>62||data[entry+5]!=255||U16(data,entry+6)!=2000||U32(data,entry+8)!=(uint)(end-first))
                    throw new InvalidDataException("Неверная дорожка профиля анимации KD.");
                int bytes=(count+1)*8+count*RefsBytes;
                if(end>limit-bytes)throw new InvalidDataException("Дорожка профиля выходит за границы KD.");
                int last=-1,refs=end+(count+1)*8;
                for(int frame=0;frame<=count;frame++){
                    int record=end+frame*8,time=U16(data,record);
                    if(time<=last||(frame==0&&time!=0)||(frame<count&&time>=2000)||(frame==count&&time!=2000)||
                        U16(data,record+2)!=1||U32(data,record+4)!=(uint)((count+1)*8+frame*RefsBytes))
                        throw new InvalidDataException("Неверное время или смещение профиля анимации KD.");
                    last=time;if(frame==count)break;
                    for(int block=0;block<RefsPerFrame;block++){
                        int id=U16(data,refs+frame*RefsBytes+block*2);
                        if(id>=blocks)throw new InvalidDataException("Профиль анимации ссылается за пределы словаря KD.");
                        if(used!=null)used[id]=true;
                    }
                    int tail=U16(data,refs+frame*RefsBytes+(RefsPerFrame-1)*2);
                    for(int at=FrameBytes%BlockBytes;at<BlockBytes;at++)
                        if(data[limit+tail*BlockBytes+at]!=0)
                            throw new InvalidDataException("Неверное заполнение кадра профиля анимации KD.");
                }
                end+=bytes;
            }
            return end;
        }
        internal static void Validate(byte[] data)
        {
            Header h=ReadHeader(data);
            for(int at=HeaderBytes;at<Table;at++)if(data[at]!=0)
                throw new InvalidDataException("Лишние данные в начале анимации KD.");
            var used=new bool[h.PoolBytes/BlockBytes];
            int firstRefs=Table+h.Count*8,baseBlocks=0;
            for(int frame=0;frame<h.Count;frame++){
                int record=Table+frame*8,refs=firstRefs+frame*RefsBytes;
                if(U32(data,record)!=(uint)refs||U32(data,record+4)<20||U32(data,record+4)>655350)
                    throw new InvalidDataException("Неверная длительность или таблица кадров KD.");
                for(int block=0;block<RefsPerFrame;block++){
                    int id=U16(data,refs+block*2);
                    if(id>=used.Length)throw new InvalidDataException("Кадр анимации ссылается за пределы словаря.");
                    used[id]=true;
                    baseBlocks=Math.Max(baseBlocks,id+1);
                }
                int last=U16(data,refs+(RefsPerFrame-1)*2);
                for(int at=FrameBytes%BlockBytes;at<BlockBytes;at++)
                    if(data[h.Pool+last*BlockBytes+at]!=0)
                        throw new InvalidDataException("Неверное заполнение последнего блока кадра KD.");
            }
            if(h.MediaCount!=0){
                if(baseBlocks+RefsPerFrame>used.Length)
                    throw new InvalidDataException("Чёрная область индикации анимации KD отсутствует.");
                for(int id=0;id<baseBlocks;id++)if(!used[id])
                    throw new InvalidDataException("В исходной анимации есть неиспользуемые блоки.");
                // This consecutive zero range is reserved once, including the
                // positions covered by text in every card. Such zero blocks
                // need not all be referenced by the ten prepared cards.
                for(int id=baseBlocks;id<baseBlocks+RefsPerFrame;id++){
                    for(int at=0;at<BlockBytes;at++)if(data[h.Pool+id*BlockBytes+at]!=0)
                        throw new InvalidDataException("Неверный чёрный фон индикации анимации KD.");
                    used[id]=true;
                }
                for(int card=0;card<h.MediaCount;card++){
                    int refs=h.MediaRefs+card*RefsBytes;
                    for(int block=0;block<RefsPerFrame;block++){
                        int id=U16(data,refs+block*2);
                        if(id<baseBlocks||id>=used.Length||
                            id<baseBlocks+RefsPerFrame&&id!=baseBlocks+block)
                            throw new InvalidDataException("Неверная ссылка индикации анимации KD.");
                        used[id]=true;
                    }
                    int last=U16(data,refs+(RefsPerFrame-1)*2);
                    for(int at=FrameBytes%BlockBytes;at<BlockBytes;at++)
                        if(data[h.Pool+last*BlockBytes+at]!=0)
                            throw new InvalidDataException("Неверное заполнение карточки индикации KD.");
                }
            }
            if(h.Profiles!=0)ProfileDirectory(data,h.Profiles,h.Pool,used.Length,used);
            int directoryEnd=h.DirectoryEnd;
            for(int at=directoryEnd;at<h.Pool;at++)if(data[at]!=0)
                throw new InvalidDataException("Лишние данные перед словарём анимации KD.");
            foreach(bool value in used)if(!value)throw new InvalidDataException("В анимации есть неиспользуемые блоки.");
        }

        private sealed class NaturalPathComparer:IComparer<string>
        {
            internal static readonly NaturalPathComparer Instance=new NaturalPathComparer();
            public int Compare(string left,string right)
            {
                string a=Path.GetFileName(left),b=Path.GetFileName(right);int x=0,y=0;
                while(x<a.Length&&y<b.Length){
                    if(a[x]>='0'&&a[x]<='9'&&b[y]>='0'&&b[y]<='9'){
                        int ax=x,by=y;
                        while(x<a.Length&&a[x]>='0'&&a[x]<='9')x++;
                        while(y<b.Length&&b[y]>='0'&&b[y]<='9')y++;
                        int az=ax,bz=by;while(az<x-1&&a[az]=='0')az++;while(bz<y-1&&b[bz]=='0')bz++;
                        int order=(x-az).CompareTo(y-bz);
                        if(order==0)order=String.CompareOrdinal(a,az,b,bz,x-az);
                        if(order!=0)return order;
                        order=(x-ax).CompareTo(y-by);if(order!=0)return order;
                    }else{
                        int order=Char.ToUpperInvariant(a[x]).CompareTo(Char.ToUpperInvariant(b[y]));
                        if(order!=0)return order;x++;y++;
                    }
                }
                int end=(a.Length-x).CompareTo(b.Length-y);
                return end!=0?end:StringComparer.OrdinalIgnoreCase.Compare(left,right);
            }
        }
        private static void RejectReparse(string path)
        {
            string current=Path.GetFullPath(path);
            while(!String.IsNullOrEmpty(current)){
                if((File.Exists(current)||Directory.Exists(current))&&
                    (File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Путь анимации не должен проходить через перенаправленные папки или файлы.");
                string parent=Path.GetDirectoryName(current);
                if(String.Equals(parent,current,StringComparison.OrdinalIgnoreCase))break;
                current=parent;
            }
        }
        private static string Folder(bool create)
        {
            string root=Path.GetFullPath(Program.DataRoot),folder=Path.Combine(root,"ScreenAnimation");
            RejectReparse(root);RejectReparse(folder);
            if(create){Directory.CreateDirectory(folder);RejectReparse(folder);}
            return folder;
        }
        private static void AtomicWrite(string file,byte[] bytes)
        {
            RejectReparse(file);string temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                }
                RejectReparse(file);
                if(File.Exists(file))File.Replace(temporary,file,null);else File.Move(temporary,file);
            }finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        private static void Save(byte[] data,string mode,int fps)
        {
            Validate(data);string folder=Folder(true);
            AtomicWrite(Path.Combine(folder,"current.md.theme"),data);
            var settings=new Settings{id=Id(data),mode=mode,fps=fps};
            byte[] json=new System.Text.UTF8Encoding(false).GetBytes(new JavaScriptSerializer().Serialize(settings));
            AtomicWrite(Path.Combine(folder,"state.json"),json);
        }
        internal static byte[] ReadCurrent()
        {
            string file=Path.Combine(Folder(false),"current.md.theme");RejectReparse(file);
            if(!File.Exists(file))throw new FileNotFoundException("Сначала загрузите изображения или GIF.");
            var info=new FileInfo(file);
            if(info.Length>MaxBytes)throw new InvalidDataException("Пакет анимации слишком большой.");
            byte[] data=File.ReadAllBytes(file);Validate(data);return data;
        }
        internal static Metadata Reset()
        {
            string folder=Folder(false),bundle=Path.Combine(folder,"current.md.theme"),state=Path.Combine(folder,"state.json");
            RejectReparse(bundle);RejectReparse(state);
            // Remove the canonical bundle first: interruption cannot leave an
            // installable old movie with reset/default timing metadata.
            if(File.Exists(bundle))File.Delete(bundle);
            if(File.Exists(state))File.Delete(state);
            return new Metadata{count=0,delays=new int[0],id=null,mode="images",fps=30};
        }
        private static Settings ReadSettings(string id)
        {
            // A missing/torn sidecar must never allow retiming a GIF silently.
            var fallback=new Settings{id=id,mode="gif",fps=30};
            string file=Path.Combine(Folder(false),"state.json");RejectReparse(file);
            if(!File.Exists(file)||new FileInfo(file).Length>4096)return fallback;
            try{
                Settings value=new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(file));
                return value!=null&&value.schema==1&&value.id==id&&(value.mode=="images"||value.mode=="gif")&&value.fps>=1&&value.fps<=50?value:fallback;
            }catch(ArgumentException){return fallback;}catch(InvalidOperationException){return fallback;}
        }
        internal static Metadata PreviewMetadata(byte[] data)
        {
            Validate(data);Header h=ReadHeader(data);string id=Id(data);Settings settings=ReadSettings(id);
            var delays=new int[h.Count];for(int i=0;i<delays.Length;i++)delays[i]=(int)U32(data,Table+i*8+4);
            return new Metadata{count=h.Count,delays=delays,id=id,mode=settings.mode,fps=settings.fps};
        }
        internal static byte[] ChangeFps(int fps)
        {
            int delay=Delay(fps);byte[] data=ReadCurrent();Settings settings=ReadSettings(Id(data));
            if(settings.mode!="images")throw new InvalidDataException("GIF использует собственную длительность кадров. Частоту можно менять у набора изображений.");
            for(int i=0;i<data[6];i++)Put32(data,Table+i*8+4,(uint)delay);
            Save(data,"images",fps);return data;
        }

        private static byte[] Render(Image image)
        {
            using(var bitmap=new Bitmap(Width,Height,PixelFormat.Format24bppRgb)){
                using(var graphics=Graphics.FromImage(bitmap))using(var attributes=new ImageAttributes()){
                    graphics.Clear(Color.Black);graphics.CompositingMode=CompositingMode.SourceOver;
                    graphics.CompositingQuality=CompositingQuality.HighQuality;
                    graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;graphics.PixelOffsetMode=PixelOffsetMode.HighQuality;
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    graphics.DrawImage(image,new Rectangle(0,0,Width,Height),0,0,image.Width,image.Height,GraphicsUnit.Pixel,attributes);
                }
                BitmapData locked=bitmap.LockBits(new Rectangle(0,0,Width,Height),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
                try{
                    byte[] row=new byte[Width*3],pixels=new byte[FrameBytes];
                    for(int y=0;y<Height;y++){
                        Marshal.Copy(IntPtr.Add(locked.Scan0,y*locked.Stride),row,0,row.Length);
                        for(int x=0;x<Width;x++){
                            int at=x*3,color=(row[at+2]>>3)<<11|(row[at+1]>>2)<<5|row[at]>>3;
                            int pixel=2*(y*Width+x);pixels[pixel]=(byte)(color>>8);pixels[pixel+1]=(byte)color;
                        }
                    }
                    return pixels;
                }finally{bitmap.UnlockBits(locked);}
            }
        }
        private static void Orient(Image image)
        {
            if(Array.IndexOf(image.PropertyIdList,0x112)<0)return;
            byte[] value=image.GetPropertyItem(0x112).Value;if(value.Length<2)return;
            int orientation=value[0]|value[1]<<8;
            RotateFlipType[] transforms={RotateFlipType.RotateNoneFlipNone,RotateFlipType.RotateNoneFlipNone,
                RotateFlipType.RotateNoneFlipX,RotateFlipType.Rotate180FlipNone,RotateFlipType.Rotate180FlipX,
                RotateFlipType.Rotate90FlipX,RotateFlipType.Rotate90FlipNone,RotateFlipType.Rotate270FlipX,RotateFlipType.Rotate270FlipNone};
            if(orientation>1&&orientation<transforms.Length)image.RotateFlip(transforms[orientation]);
        }
        private sealed class Pool
        {
            internal readonly List<byte[]> Blocks=new List<byte[]>();
            private readonly Dictionary<uint,List<int>> hashes=new Dictionary<uint,List<int>>();
            internal ushort Add(byte[] pixels,int offset)
            {
                byte[] block=new byte[BlockBytes];Buffer.BlockCopy(pixels,offset,block,0,Math.Min(BlockBytes,pixels.Length-offset));
                uint hash=2166136261u;foreach(byte value in block)hash=unchecked((hash^value)*16777619u);
                List<int> matches;
                if(hashes.TryGetValue(hash,out matches))foreach(int id in matches){
                    byte[] other=Blocks[id];bool equal=true;
                    for(int i=0;i<BlockBytes;i++)if(other[i]!=block[i]){equal=false;break;}
                    if(equal)return (ushort)id;
                }
                else{matches=new List<int>();hashes.Add(hash,matches);}
                if(Blocks.Count>=65535)throw new InvalidDataException("Словарь анимации слишком большой.");
                int next=Blocks.Count;Blocks.Add(block);matches.Add(next);return (ushort)next;
            }
        }
        internal static byte[] Import(string[] paths,bool gif,int fps)
        {
            int delay=Delay(fps);
            if(paths==null||paths.Length<1||(gif?paths.Length!=1:paths.Length>MaxFrames))
                throw new InvalidDataException("Выберите от 1 до 69 изображений или один GIF.");
            paths=(string[])paths.Clone();Array.Sort(paths,NaturalPathComparer.Instance);
            foreach(string path in paths){RejectReparse(path);if(!File.Exists(path))throw new FileNotFoundException("Файл изображения не найден.",path);}
            var pool=new Pool();var references=new List<ushort[]>();var delays=new List<int>();
            Action<Image,int> append=delegate(Image image,int milliseconds){
                byte[] pixels=Render(image);var ids=new ushort[RefsPerFrame];
                for(int i=0;i<ids.Length;i++)ids[i]=pool.Add(pixels,i*BlockBytes);
                references.Add(ids);delays.Add(milliseconds);
            };
            if(gif){
                using(var image=Image.FromFile(paths[0])){
                    if(image.RawFormat.Guid!=ImageFormat.Gif.Guid)throw new InvalidDataException("Выбранный файл не является GIF.");
                    bool timed=Array.IndexOf(image.FrameDimensionsList,FrameDimension.Time.Guid)>=0;
                    int count=timed?image.GetFrameCount(FrameDimension.Time):1;
                    if(count<1||count>MaxFrames)throw new InvalidDataException("GIF содержит "+count+" кадров. Допустимо не более 69; кадры не обрезаны.");
                    byte[] timing=Array.IndexOf(image.PropertyIdList,0x5100)>=0?image.GetPropertyItem(0x5100).Value:null;
                    if(timing!=null&&timing.Length<count*4)throw new InvalidDataException("Повреждены длительности кадров GIF.");
                    for(int i=0;i<count;i++){
                        if(timed)image.SelectActiveFrame(FrameDimension.Time,i);
                        uint ticks=timing==null?0:U32(timing,i*4);
                        if(ticks>65535)throw new InvalidDataException("Неверная длительность кадра GIF.");
                        int milliseconds=timing==null?delay:Math.Max(20,(int)ticks*10);
                        append(image,milliseconds);
                    }
                }
            }else foreach(string path in paths)using(var image=Image.FromFile(path)){Orient(image);append(image,delay);}
            int frames=references.Count,refsStart=Table+frames*8,poolStart=Table+Align(frames*(8+RefsBytes)),poolBytes=pool.Blocks.Count*BlockBytes;
            int total=poolStart+poolBytes+16;
            if(total>MaxBytes)throw new InvalidDataException("Анимация требует "+total.ToString("N0")+" байт; в области KD доступно "+MaxBytes.ToString("N0")+" байт.");
            var data=new byte[total];data[0]=(byte)'M';data[1]=(byte)'T';data[2]=(byte)'H';data[3]=(byte)'1';
            data[4]=11;data[5]=128;data[6]=(byte)frames;data[7]=1;
            Put32(data,8,Table);Put32(data,12,(uint)poolStart);Put32(data,16,(uint)poolBytes);
            for(int i=0;i<frames;i++){
                int refs=refsStart+i*RefsBytes;Put32(data,Table+i*8,(uint)refs);Put32(data,Table+i*8+4,(uint)delays[i]);
                for(int j=0;j<RefsPerFrame;j++)Put16(data,refs+j*2,references[i][j]);
            }
            for(int i=0;i<pool.Blocks.Count;i++)Buffer.BlockCopy(pool.Blocks[i],0,data,poolStart+i*BlockBytes,BlockBytes);
            int footer=total-16;Put32(data,footer,Magic);Put32(data,footer+4,(uint)poolStart);Put32(data,footer+8,(uint)poolBytes);
            Save(data,gif?"gif":"images",fps);return data;
        }
        private sealed class MediaRun
        {internal int First;internal byte[] Bytes;}
        private sealed class MediaPool
        {
            internal readonly List<MediaRun> Runs=new List<MediaRun>();
            private readonly Dictionary<uint,List<MediaRun>> hashes=new Dictionary<uint,List<MediaRun>>();
            internal int Next;
            internal MediaPool(int first){Next=first;}
            internal int Add(byte[] pixels,int first,int count)
            {
                var bytes=new byte[count*BlockBytes];
                Buffer.BlockCopy(pixels,first*BlockBytes,bytes,0,Math.Min(bytes.Length,pixels.Length-first*BlockBytes));
                uint hash=2166136261u;foreach(byte value in bytes)hash=unchecked((hash^value)*16777619u);
                List<MediaRun> matches;
                if(hashes.TryGetValue(hash,out matches))foreach(var run in matches){
                    if(run.Bytes.Length!=bytes.Length)continue;
                    bool equal=true;for(int i=0;i<bytes.Length;i++)if(run.Bytes[i]!=bytes[i]){equal=false;break;}
                    if(equal)return run.First;
                }
                else{matches=new List<MediaRun>();hashes.Add(hash,matches);}
                if(Next+count>65535)throw new InvalidDataException("Словарь индикации анимации слишком большой.");
                var added=new MediaRun{First=Next,Bytes=bytes};Next+=count;Runs.Add(added);matches.Add(added);return added.First;
            }
        }
        private static float MediaText(Graphics graphics,Font font,StringFormat format,string text,float y)
        {
            graphics.DrawString(text,font,Brushes.White,new PointF(120,y),format);
            return graphics.MeasureString(text,font,PointF.Empty,format).Width;
        }
        private static byte[] MediaPixels(int card,bool littleEndian)
        {
            using(var bitmap=new Bitmap(Width,Height,PixelFormat.Format24bppRgb)){
                using(var graphics=Graphics.FromImage(bitmap))
                using(var font=new Font("Times New Roman",20,FontStyle.Regular,GraphicsUnit.Pixel))
                using(var format=(StringFormat)StringFormat.GenericTypographic.Clone())
                using(var pen=new Pen(Color.White,1)){
                    graphics.Clear(Color.Black);graphics.SmoothingMode=SmoothingMode.AntiAlias;
                    graphics.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    format.Alignment=StringAlignment.Center;format.LineAlignment=StringAlignment.Center;
                    format.FormatFlags|=StringFormatFlags.NoWrap;
                    bool brightness=card<6;
                    float heading=MediaText(graphics,font,format,brightness?"Яркость":"Громкость",24);
                    graphics.DrawLine(pen,120-heading/2,36,120+heading/2,36);
                    if(brightness){
                        MediaText(graphics,font,format,(card*20).ToString(CultureInfo.InvariantCulture)+"%",67);
                        const float stepWidth=10.32f,gap=3.12f;
                        float left=120-(5*stepWidth+4*gap)/2;
                        using(var inactive=new SolidBrush(Color.FromArgb(69,69,69)))
                            for(int step=0;step<5;step++)
                                graphics.FillRectangle(step<card?Brushes.White:inactive,left+step*(stepWidth+gap),107,stepWidth,1.68f);
                    }else{
                        const float scale=55.2f/88f;
                        Func<float,float,PointF> point=(x,y)=>new PointF(120-72*scale+x*scale,37+y*scale);
                        pen.Width=2.4f*scale;pen.StartCap=pen.EndCap=LineCap.Round;pen.LineJoin=LineJoin.Round;
                        graphics.DrawPolygon(pen,new[]{point(31,34),point(45,34),point(67,18),point(67,70),point(45,54),point(31,54)});
                        if(card==6||card==7)graphics.DrawLine(pen,point(83,44),point(111,44));
                        if(card==7)graphics.DrawLine(pen,point(97,30),point(97,58));
                        if(card==8){graphics.DrawLine(pen,point(87,34),point(107,54));graphics.DrawLine(pen,point(107,34),point(87,54));}
                        if(card==9){
                            graphics.DrawBezier(pen,point(83,32),point(91,40),point(91,48),point(83,56));
                            graphics.DrawBezier(pen,point(94,24),point(108,37.333333f),point(108,50.666667f),point(94,64));
                        }
                        string label=new[]{"Тише","Громче","Без звука","Звук включён"}[card-6];
                        float footer=MediaText(graphics,font,format,label,109);
                        pen.Width=1;graphics.DrawLine(pen,120-footer/2,97,120+footer/2,97);
                    }
                }
                BitmapData locked=bitmap.LockBits(new Rectangle(0,0,Width,Height),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
                try{
                    var row=new byte[Width*3];var pixels=new byte[FrameBytes];
                    for(int y=0;y<Height;y++){
                        Marshal.Copy(IntPtr.Add(locked.Scan0,y*locked.Stride),row,0,row.Length);
                        for(int x=0;x<Width;x++){
                            int at=x*3,color=(row[at+2]>>3)<<11|(row[at+1]>>2)<<5|row[at]>>3,pixel=2*(y*Width+x);
                            pixels[pixel]=(byte)(littleEndian?color:color>>8);pixels[pixel+1]=(byte)(littleEndian?color>>8:color);
                        }
                    }
                    return pixels;
                }finally{bitmap.UnlockBits(locked);}
            }
        }
        private static bool BlackBlock(byte[] pixels,int block)
        {
            int first=block*BlockBytes,end=Math.Min(first+BlockBytes,pixels.Length);
            for(int at=first;at<end;at++)if(pixels[at]!=0)return false;
            return true;
        }
        private static byte[] WithMedia(byte[] data,Header h)
        {
            int baseBlocks=h.PoolBytes/BlockBytes,blackEnd=baseBlocks+RefsPerFrame;
            if(blackEnd>65535)throw new InvalidDataException("В словаре анимации нет места для индикации.");
            var pool=new MediaPool(blackEnd);var cards=new ushort[MediaCards][];
            for(int card=0;card<MediaCards;card++){
                byte[] pixels=MediaPixels(card,data[4]==10);var refs=new ushort[RefsPerFrame];
                for(int block=0;block<RefsPerFrame;){
                    if(BlackBlock(pixels,block)){refs[block]=(ushort)(baseBlocks+block);block++;continue;}
                    int first=block;
                    do{block++;}while(block<RefsPerFrame&&!BlackBlock(pixels,block));
                    // Reuse a complete prepared run, keeping every run contiguous.
                    // Equal individual glyph rows must not fragment the DMA chain.
                    int id=pool.Add(pixels,first,block-first);
                    for(int at=first;at<block;at++)refs[at]=(ushort)(id+at-first);
                }
                cards[card]=refs;
            }
            int mediaRefs=Table+h.Count*(8+RefsBytes),poolStart=Table+Align(h.Count*(8+RefsBytes)+MediaCards*RefsBytes);
            int poolBytes=pool.Next*BlockBytes,total=poolStart+poolBytes+16;
            if(total>MaxBytes)throw new InvalidDataException("Анимация с индикацией требует "+total.ToString("N0")+" байт; доступно "+MaxBytes.ToString("N0")+" байт. Кадры не обрезаны.");
            var copy=new byte[total];
            Buffer.BlockCopy(data,0,copy,0,mediaRefs);
            copy[7]=3;Put32(copy,12,(uint)poolStart);Put32(copy,16,(uint)poolBytes);
            Put32(copy,20,(uint)mediaRefs);Put32(copy,24,MediaCards);
            for(int card=0;card<MediaCards;card++)for(int block=0;block<RefsPerFrame;block++)
                Put16(copy,mediaRefs+card*RefsBytes+block*2,cards[card][block]);
            Buffer.BlockCopy(data,h.Pool,copy,poolStart,h.PoolBytes);
            // The one consecutive127-block black range is already zero-filled.
            foreach(var run in pool.Runs)Buffer.BlockCopy(run.Bytes,0,copy,poolStart+run.First*BlockBytes,run.Bytes.Length);
            int footer=total-16;Put32(copy,footer,Magic);Put32(copy,footer+4,(uint)poolStart);Put32(copy,footer+8,(uint)poolBytes);
            Validate(copy);return copy;
        }
        internal static byte[] ForFormat(byte[] data,int format)
        {return ForFormat(data,format,false);}
        internal static byte[] ForFormat(byte[] data,int format,bool media=false)
        {
            Validate(data);
            if(format!=10&&format!=11)throw new InvalidDataException("Подключённая KD не поддерживает анимацию.");
            Header h=ReadHeader(data);
            if(media&&h.MediaCount==0){data=WithMedia(data,h);h=ReadHeader(data);}
            if(data[4]==format)return data;
            byte[] copy=(byte[])data.Clone();copy[4]=(byte)format;
            for(int at=h.Pool;at<h.Pool+h.PoolBytes;at+=2){byte first=copy[at];copy[at]=copy[at+1];copy[at+1]=first;}
            Validate(copy);return copy;
        }

        internal static byte[] WithProfiles(byte[] data,byte[] prepared)
        {
            Validate(data);Header h=ReadHeader(data);
            if(data[4]!=10||h.MediaCount!=MediaCards||h.Profiles!=0||prepared==null||prepared.Length<52+BlockBytes||
                prepared.Length>MaxBytes||prepared[0]!='M'||prepared[1]!='P'||prepared[2]!='P'||prepared[3]!='1'||U32(prepared,12)!=0)
                throw new InvalidDataException("Неверный пакет профилей анимации KD.");
            uint rawPool=U32(prepared,4),rawBytes=U32(prepared,8);
            if(rawPool>Int32.MaxValue||rawBytes>Int32.MaxValue)
                throw new InvalidDataException("Неверный словарь профилей анимации KD.");
            int sourcePool=(int)rawPool,sourceBytes=(int)rawBytes;
            if(sourcePool<52||sourcePool>prepared.Length||sourceBytes==0||sourceBytes%BlockBytes!=0||
                sourcePool+(long)sourceBytes!=prepared.Length)
                throw new InvalidDataException("Неверные границы словаря профилей анимации KD.");
            var used=new bool[sourceBytes/BlockBytes];
            int sourceEnd=ProfileDirectory(prepared,16,sourcePool,used.Length,used);
            foreach(bool value in used)if(!value)
                throw new InvalidDataException("В пакете профилей анимации есть неиспользуемые блоки.");
            if(sourcePool!=Align(sourceEnd))throw new InvalidDataException("Неверное размещение профилей анимации KD.");
            for(int at=sourceEnd;at<sourcePool;at++)if(prepared[at]!=0)
                throw new InvalidDataException("Лишние данные в профилях анимации KD.");
            int firstBlock=h.PoolBytes/BlockBytes,blackStart=0;
            int gifRefs=Table+h.Count*8;
            for(int at=gifRefs;at<gifRefs+h.Count*RefsBytes;at+=2)blackStart=Math.Max(blackStart,U16(data,at)+1);
            int directory=h.DirectoryEnd,trackBytes=sourceEnd-52,end=directory+36+trackBytes;
            var tracks=new byte[36+trackBytes];Buffer.BlockCopy(prepared,16,tracks,0,tracks.Length);
            var runs=new MediaPool(firstBlock);var pixels=new byte[FrameBytes];
            for(int profile=0;profile<3;profile++){
                int entry=profile*12,count=tracks[entry+4],track=36+(int)U32(tracks,entry+8);
                int refs=track+(count+1)*8;
                for(int frame=0;frame<count;frame++){
                    int frameRefs=refs+frame*RefsBytes;
                    for(int block=0;block<RefsPerFrame;block++){
                        int id=U16(tracks,frameRefs+block*2),offset=block*BlockBytes;
                        Buffer.BlockCopy(prepared,sourcePool+id*BlockBytes,pixels,offset,Math.Min(BlockBytes,FrameBytes-offset));
                    }
                    // Keep authored pixels exact, but lay out the prepared
                    // positive runs consecutively like the existing media
                    // encoder. Black uses its already reserved127-block run:
                    // one black frame must not become127 DMA fragments.
                    for(int block=0;block<RefsPerFrame;){
                        if(BlackBlock(pixels,block)){Put16(tracks,frameRefs+block*2,blackStart+block);block++;continue;}
                        int first=block;do{block++;}while(block<RefsPerFrame&&!BlackBlock(pixels,block));
                        int id=runs.Add(pixels,first,block-first);
                        for(int at=first;at<block;at++)Put16(tracks,frameRefs+at*2,id+at-first);
                    }
                }
            }
            int pool=Table+Align(end-Table),poolBytes=runs.Next*BlockBytes,total=pool+poolBytes+16;
            if(total>MaxBytes)
                throw new InvalidDataException("Анимация с профилями требует "+total.ToString("N0")+" байт; доступно "+MaxBytes.ToString("N0")+" байт. Кадры не обрезаны.");
            var copy=new byte[total];Buffer.BlockCopy(data,0,copy,0,h.DirectoryEnd);
            copy[7]=7;Put32(copy,12,(uint)pool);Put32(copy,16,(uint)poolBytes);Put32(copy,28,(uint)directory);
            Buffer.BlockCopy(tracks,0,copy,directory,tracks.Length);
            Buffer.BlockCopy(data,h.Pool,copy,pool,h.PoolBytes);
            foreach(var run in runs.Runs)Buffer.BlockCopy(run.Bytes,0,copy,pool+run.First*BlockBytes,run.Bytes.Length);
            int footer=total-16;Put32(copy,footer,Magic);Put32(copy,footer+4,(uint)pool);Put32(copy,footer+8,(uint)poolBytes);
            Validate(copy);return copy;
        }
        internal static Stream FramePng(byte[] data,int index)
        {
            Header h=ReadHeader(data);
            if(index<0||index>=h.Count)throw new ArgumentOutOfRangeException("index");
            int refs=Table+h.Count*8+index*RefsBytes;
            using(var bitmap=new Bitmap(Width,Height,PixelFormat.Format24bppRgb)){
                BitmapData locked=bitmap.LockBits(new Rectangle(0,0,Width,Height),ImageLockMode.WriteOnly,PixelFormat.Format24bppRgb);
                try{
                    var row=new byte[Width*3];
                    for(int y=0;y<Height;y++){
                        for(int x=0;x<Width;x++){
                            int pixel=2*(y*Width+x),id=U16(data,refs+2*(pixel/BlockBytes));
                            if(id>=h.PoolBytes/BlockBytes)throw new InvalidDataException("Неверная ссылка кадра.");
                            int address=h.Pool+id*BlockBytes+pixel%BlockBytes;
                            int color=data[4]>=11?(data[address]<<8|data[address+1]):U16(data,address),at=x*3;
                            row[at]=(byte)((color&31)*255/31);row[at+1]=(byte)(((color>>5)&63)*255/63);row[at+2]=(byte)(((color>>11)&31)*255/31);
                        }
                        Marshal.Copy(row,0,IntPtr.Add(locked.Scan0,y*locked.Stride),row.Length);
                    }
                }finally{bitmap.UnlockBits(locked);}
                var output=new MemoryStream();bitmap.Save(output,ImageFormat.Png);output.Position=0;return output;
            }
        }
    }
}

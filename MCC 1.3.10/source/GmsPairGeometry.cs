using System;
using System.Collections.Generic;

namespace MedvedControl
{
    internal sealed class GmsPairGeometry
    {
        private struct Point
        {
            internal readonly int X, Y, Row, Column;
            internal Point(int x,int y,int row,int column) { X=x; Y=y; Row=row; Column=column; }
        }

        // Firmware board tables. Indices are local RGB slots; coordinates are in tenths of a mm.
        private static readonly Point[] Kd = {
            new Point(95,95,0,0), new Point(476,95,0,4), new Point(664,95,0,7), new Point(857,95,0,9),
            new Point(1045,95,0,11), new Point(1334,95,0,14), new Point(1522,95,0,16), new Point(1715,95,0,18),
            new Point(1903,95,0,20), new Point(2188,95,0,24), new Point(2375,95,0,26), new Point(2569,95,0,28),
            new Point(2756,95,0,30), new Point(3019,95,0,31), new Point(95,379,1,0), new Point(288,379,1,2),
            new Point(476,379,1,4), new Point(664,379,1,7), new Point(857,379,1,9), new Point(1045,379,1,11),
            new Point(1238,379,1,13), new Point(1426,379,1,15), new Point(1613,379,1,17), new Point(1807,379,1,19),
            new Point(1994,379,1,21), new Point(2188,379,1,24), new Point(2375,379,1,26), new Point(2660,379,1,29),
            new Point(3019,379,1,31), new Point(3207,379,1,32), new Point(3395,379,1,33), new Point(143,567,2,0),
            new Point(379,567,2,3), new Point(572,567,2,5), new Point(760,567,2,8), new Point(948,567,2,10),
            new Point(1141,567,2,12), new Point(1329,567,2,14), new Point(1522,567,2,16), new Point(1710,567,2,18),
            new Point(1903,567,2,20), new Point(2091,567,2,23), new Point(2279,567,2,25), new Point(2472,567,2,27),
            new Point(2708,567,2,30), new Point(3019,567,2,31), new Point(3207,567,2,32), new Point(3395,567,2,33),
            new Point(167,760,3,1), new Point(427,760,3,4), new Point(615,760,3,6), new Point(808,760,3,8),
            new Point(996,760,3,10), new Point(1189,760,3,12), new Point(1377,760,3,15), new Point(1570,760,3,17),
            new Point(1758,760,3,19), new Point(1946,760,3,21), new Point(2139,760,3,23), new Point(2327,760,3,26),
            new Point(2636,760,3,29), new Point(213,948,4,1), new Point(524,948,4,5), new Point(712,948,4,7),
            new Point(905,948,4,9), new Point(1093,948,4,11), new Point(1281,948,4,13), new Point(1474,948,4,16),
            new Point(1662,948,4,18), new Point(1855,948,4,20), new Point(2043,948,4,22), new Point(2236,948,4,24),
            new Point(2590,948,4,28), new Point(3207,948,4,32), new Point(119,1147,5,0), new Point(360,1147,5,3),
            new Point(596,1147,5,6), new Point(1310,1147,5,14), new Point(2024,1147,5,22), new Point(2260,1147,5,25),
            new Point(2496,1147,5,27), new Point(2732,1147,5,30), new Point(3019,1147,5,31), new Point(3207,1147,5,32),
            new Point(3395,1147,5,33)
        };
        private static readonly Point[] Num = {
            new Point(95,95,0,0), new Point(286,95,0,1), new Point(476,95,0,2), new Point(667,95,0,3),
            new Point(95,286,1,0), new Point(286,286,1,1), new Point(476,286,1,2), new Point(667,286,1,3),
            new Point(95,476,2,0), new Point(286,476,2,1), new Point(476,476,2,2), new Point(667,572,2,3),
            new Point(95,667,3,0), new Point(286,667,3,1), new Point(476,667,3,2), new Point(95,857,4,0),
            new Point(286,857,4,1), new Point(476,857,4,2), new Point(667,953,4,3), new Point(191,1048,5,0),
            new Point(476,1048,5,2)
        };

        internal readonly byte[] Scene;
        internal readonly bool SpatialOverlay;
        internal readonly bool SharedCoordinates;
        internal readonly bool NumAnimated;
        internal readonly ushort[] Projection = new ushort[106];
        internal readonly byte[] KdStars = new byte[11], NumStars = new byte[11];
        // In tenths of a mm. This aligns all six regular rows at the firmware's
        // half-key threshold and preserves the centres of NumPad Plus and Enter.
        internal const uint OffsetY=8;
        internal readonly int OffsetX, StarSpeed, StarPitch;

        internal GmsPairGeometry(byte[] kd,byte side,byte[] savedNumScene=null)
        {
            if(kd==null || kd.Length!=2048 || kd[0]!=3 || kd[1]!=85 || (side!=1 && side!=2))
                throw new ArgumentException("Для пары требуется активный RGB-профиль KD схемы 3.");
            OffsetX=side==1?-762:3490;
            int[] edge=side==1?new[]{0,14,31,48,61,74}:new[]{13,30,47,60,73,84};
            if(savedNumScene!=null){
                if(savedNumScene.Length!=512 || savedNumScene[0]!=3 || savedNumScene[1]!=21)
                    throw new ArgumentException("Неверная сохранённая сцена пары NumPad.");
                Scene=(byte[])savedNumScene.Clone();
                UseSharedOverlay(kd,Scene);
                // Firmware draws a remote impulse only on keys with the same spatial overlay mode.
                SpatialOverlay=(SpatialModes(kd)&SpatialModes(Scene))!=0;
                int motion=UniformMotion(kd);
                SharedCoordinates=motion>=0 && motion==UniformMotion(Scene);
                if(!SharedCoordinates)return;
            }else{
                SharedCoordinates=true;
                Scene=new byte[512];
                Buffer.BlockCopy(kd,0,Scene,0,8);
                Scene[1]=21;
                for(int i=0;i<Num.Length;i++)
                    Buffer.BlockCopy(kd,8+24*edge[Num[i].Row],Scene,8+24*i,24);
            }

            var points=new Point[106];
            var effects=new List<int>[9];
            var directions=new byte[106];
            for(int effect=0;effect<effects.Length;effect++)effects[effect]=new List<int>();
            int starSpeed=0;
            for(int i=0;i<points.Length;i++){
                bool isNum=i>=85;
                int slot=isNum?i-85:i;
                Point local=isNum?Num[slot]:Kd[slot];
                byte[] obj=isNum?Scene:kd;
                int at=8+24*slot;
                if((obj[at+4]&1)==0)continue;
                if(savedNumScene==null && (obj[at+4]&8)!=0 && (obj[at+4]>>5)!=0)SpatialOverlay=true;
                int effect=obj[at];
                if(isNum && (effect!=0 || (obj[at+4]&8)!=0))NumAnimated=true;
                if(effect>=effects.Length)throw new ArgumentException("Неизвестный эффект RGB в профиле пары.");
                // Give Wave the KD row height on both boards, including the two tall NumPad keys.
                int y=isNum && effect==1?Kd[edge[local.Row]].Y:local.Y;
                points[i]=new Point(local.X+(isNum?OffsetX:0),y,local.Row,
                    local.Column+(side==1?(isNum?0:4):(isNum?34:0)));
                effects[effect].Add(i);
                directions[i]=(byte)(obj[at+3]&3);
                if(effect==6){
                    (isNum?NumStars:KdStars)[slot/8]|=(byte)(1<<(slot%8));
                    starSpeed+=obj[at+2];
                }
            }
            foreach(int effect in new[]{1,2,4}){
                List<int> group=effects[effect];
                if(group.Count==0)continue;
                int minX=int.MaxValue,maxX=int.MinValue,minY=int.MaxValue,maxY=int.MinValue;
                foreach(int i in group){
                    minX=Math.Min(minX,points[i].X);maxX=Math.Max(maxX,points[i].X);
                    minY=Math.Min(minY,points[i].Y);maxY=Math.Max(maxY,points[i].Y);
                }
                foreach(int i in group){
                    Point p=points[i];
                    if(effect==2){Projection[i]=Angle(2*p.X-minX-maxX,2*p.Y-minY-maxY);continue;}
                    bool vertical=(directions[i]&1)!=0;
                    int span=vertical?maxY-minY:maxX-minX;
                    int offset=vertical?p.Y-minY:p.X-minX;
                    if(directions[i]<2)offset=span-offset;
                    Projection[i]=(ushort)(span==0?0:(offset*10000+span/2)/span);
                }
            }
            List<int> path=effects[8];
            if(path.Count!=0){
                OrderPath(path,points,false);
                int direction=directions[path[0]];
                if((direction&1)!=0)OrderPath(path,points,true);
                if(direction>=2)path.Reverse();
                for(int rank=0;rank<path.Count;rank++)Projection[path[rank]]=(ushort)(path.Count<<8|rank);
            }
            List<int> stars=effects[6];
            StarSpeed=stars.Count==0?1:(starSpeed+stars.Count/2)/stars.Count;
            StarPitch=1;
            if(stars.Count>1){
                var nearest=new List<int>(stars.Count);
                foreach(int i in stars){
                    int best=int.MaxValue;
                    foreach(int j in stars)if(i!=j){
                        int dx=points[i].X-points[j].X,dy=points[i].Y-points[j].Y;
                        best=Math.Min(best,dx*dx+dy*dy);
                    }
                    nearest.Add(best);
                }
                nearest.Sort();
                StarPitch=Math.Max(1,Math.Min(8192,(int)Math.Sqrt(nearest[nearest.Count/2])));
            }
        }

        // Colour and brightness may differ even when the keys share one animation.
        // Tap, static and the random base ripple have no common motion to project.
        private static int UniformMotion(byte[] scene)
        {
            int signature=-1;
            for(int at=8;at<scene.Length;at+=24){
                if((scene[at+4]&1)==0)continue;
                int effect=scene[at];
                if(effect==0 || effect==3 || effect==7 || effect>8)return -1;
                int motion=effect<<16 | scene[at+2]<<8 | (scene[at+3]&3);
                if(signature>=0 && motion!=signature)return -1;
                signature=motion;
            }
            return signature;
        }

        // A whole spatial layer can be recovered from KD after older Centers left
        // the NumPad layer off. Base colour, background, direction and enable bits
        // belong to the receiving key. A deliberate per-key layer stays local.
        private static void UseSharedOverlay(byte[] kd,byte[] num)
        {
            int source=UniformOverlay(kd),target=UniformOverlay(num);
            if(source<0 || target<0)return;
            int mode=kd[source+4]>>5;
            if((kd[source+4]&8)==0 || mode==0 ||
                (num[target+4]&8)!=0 && (num[target+4]>>5)==mode)return;
            for(int at=8;at<num.Length;at+=24){
                if((num[at+4]&1)==0)continue;
                num[at+3]=(byte)((num[at+3]&127)|(kd[source+3]&128));
                num[at+4]=(byte)((num[at+4]&7)|(kd[source+4]&248));
                num[at+5]=kd[source+5];
                Buffer.BlockCopy(kd,source+18,num,at+18,3);
            }
        }

        private static int UniformOverlay(byte[] scene)
        {
            int first=-1;
            for(int at=8;at<scene.Length;at+=24){
                if((scene[at+4]&1)==0)continue;
                if(first<0){first=at;continue;}
                // Saved colours and levels of disabled overlays do not make an active per-key layer.
                if(((scene[first+4]|scene[at+4])&8)==0)continue;
                if(((scene[first+3]^scene[at+3])&128)!=0 || ((scene[first+4]^scene[at+4])&248)!=0 ||
                    scene[first+5]!=scene[at+5] || scene[first+18]!=scene[at+18] ||
                    scene[first+19]!=scene[at+19] || scene[first+20]!=scene[at+20])return -1;
            }
            return first;
        }

        private static int SpatialModes(byte[] scene)
        {
            int mask=0;
            for(int i=0;i<scene[1];i++){
                byte options=scene[8+24*i+4];
                int mode=options>>5;
                if((options&9)==9 && mode!=0)mask|=1<<mode;
            }
            return mask;
        }

        private static ushort Angle(int x,int y)
        {
            int ax=Math.Abs(x),ay=Math.Abs(y),large=Math.Max(ax,ay);
            if(large==0)return 0;
            int ratio=(Math.Min(ax,ay)*256+large/2)/large;
            int angle=(int)Math.Round(Math.Atan(ratio/256.0)*18000/Math.PI);
            if(ay>ax)angle=9000-angle;
            if(x<0)angle=18000-angle;
            if(y<0)angle=36000-angle;
            return (ushort)(angle%36000);
        }

        private static void OrderPath(List<int> path,Point[] points,bool vertical)
        {
            Func<int,int> group=i=>vertical?points[i].Column:points[i].Row;
            Func<int,int> along=i=>vertical?points[i].Y:points[i].X;
            path.Sort(delegate(int a,int b){
                int first=group(a).CompareTo(group(b));
                return first!=0?first:along(a).CompareTo(along(b));
            });
            bool reverse=false;
            for(int first=0;first<path.Count;){
                int end=first+1;
                while(end<path.Count && group(path[first])==group(path[end]))end++;
                if(reverse)path.Reverse(first,end-first);
                first=end;reverse=!reverse;
            }
        }

        internal static byte[] Command(byte cmd,byte side,byte profile,uint epoch,uint a=0,uint x=0,uint y=0)
        {
            byte[] body=new byte[cmd==7?24:20];
            body[0]=cmd;body[1]=1;body[2]=side;body[3]=profile;
            Put32(body,4,epoch);Put32(body,8,a);Put32(body,12,x);Put32(body,16,y);
            return body;
        }
        internal byte[][] Setup(bool num,byte side,byte profile,uint epoch)
        {
            int count=num?21:85;
            var commands=new List<byte[]>((count+3)/4+1);
            for(int i=0;i<count;i+=4){
                byte[] body=Command(6,side,profile,epoch,(uint)i);
                for(int j=0;j<4 && i+j<count;j++){
                    int value=Projection[(num?85:0)+i+j];
                    body[12+2*j]=(byte)value;body[13+2*j]=(byte)(value>>8);
                }
                commands.Add(body);
            }
            byte[] stars=Command(7,side,profile,epoch);
            Buffer.BlockCopy(num?KdStars:NumStars,0,stars,8,11);
            stars[19]=(byte)StarSpeed;stars[20]=(byte)StarPitch;stars[21]=(byte)(StarPitch>>8);
            commands.Add(stars);
            return commands.ToArray();
        }
        private static void Put32(byte[] data,int at,uint value)
        {
            for(int i=0;i<4;i++)data[at+i]=(byte)(value>>(8*i));
        }
    }
}

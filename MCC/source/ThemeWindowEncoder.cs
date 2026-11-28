using System;

namespace MedvedControl.EventProtocol
{
    internal sealed class ThemeWindowEncoder
    {
        private const int History=65536,HistoryMask=History-1,MaxMatch=130,MaxLiteral=128;
        private readonly byte[] source;
        // Positions are stored one-based so zero marks the end of a hash chain.
        private readonly int[] heads=new int[History], previous=new int[History];
        private readonly byte[] scratch=new byte[HidFeatureWork.ThemeUploadWindowBytes*2];

        internal ThemeWindowEncoder(byte[] source)
        {
            this.source=source;
        }

        // Consume windows in upload order. Index the source even when the
        // caller sends a window raw, since it becomes the same NOR history.
        internal byte[] Encode(int start,int count)
        {
            int end=start+count,output=0,literalLength=0,literalToken=0;
            for(int position=start;position<end;)
            {
                int distance;
                int length=FindMatch(start,position,Math.Min(MaxMatch,end-position),out distance);
                if(length>=4)
                {
                    literalLength=0;
                    scratch[output++]=(byte)(128+length-3);
                    scratch[output++]=(byte)distance;
                    scratch[output++]=(byte)(distance>>8);
                }
                else
                {
                    if(literalLength==0)literalToken=output++;
                    scratch[output++]=source[position];
                    scratch[literalToken]=(byte)(++literalLength-1);
                    if(literalLength==MaxLiteral)literalLength=0;
                    length=1;
                }
                int next=position+length;
                for(;position<next;++position)
                {
                    if(position+2>=source.Length)continue;
                    int hash=Hash(position);
                    previous[position&HistoryMask]=heads[hash];
                    heads[hash]=position+1;
                }
            }
            if(HidFeatureWork.ThemeFragmentCount(output)>=HidFeatureWork.ThemeFragmentCount(count))return null;
            byte[] encoded=new byte[output];
            Buffer.BlockCopy(scratch,0,encoded,0,output);
            return encoded;
        }

        private int Hash(int position)
        {
            return ((source[position]*251+source[position+1])*251+source[position+2])&HistoryMask;
        }

        private int FindMatch(int windowStart,int position,int limit,out int distance)
        {
            distance=0;
            if(limit<4)return 0;
            int best=0,bestSaving=0;
            int entry=heads[Hash(position)];
            for(int attempts=0;entry!=0&&attempts<6;++attempts)
            {
                int candidate=entry-1;
                int candidateDistance=position-candidate;
                if(candidateDistance>HistoryMask)break;
                int length=0;
                while(length<limit&&source[candidate+length]==source[position+length])++length;
                // A history read from NOR costs more than a copy within SRAM.
                int saving=length-(candidate<windowStart?11:3);
                if(saving>bestSaving)
                {
                    best=length;
                    bestSaving=saving;
                    distance=candidateDistance;
                    if(best==limit)break;
                }
                entry=previous[candidate&HistoryMask];
            }
            return best;
        }
    }
}

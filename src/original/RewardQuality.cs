using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WuwaChest
{
    internal enum Quality : byte { Unknown, Common, Uncommon, Rare, Epic }

    internal static class RewardPalette
    {
        // Wuwa Tappo 1.0.6 开箱提示文字原色。未知是助手自己的中性灰。
        static readonly Color[] Colors={
            Color.FromArgb(230,235,237), Color.FromArgb(0xcf,0xe6,0xba),
            Color.FromArgb(0xba,0xc9,0xe6), Color.FromArgb(0xee,0xc2,0xe6),
            Color.FromArgb(0xf9,0x99,0x8c)
        };
        static readonly string[] Labels={"未知","普通","优良","稀有","史诗"};
        internal static Color Fill(Quality grade){return Colors[(int)grade];}
        internal static string Name(Quality grade){return Labels[(int)grade];}
        internal static string Description(Quality grade)
        {
            return grade==Quality.Unknown?"未知":Name(grade)+" · "+grade;
        }
        // 只认接近实色的笔画，避免把插图的平均色当作稀有度。
        internal static int Match(int pixel)
        {
            int r=(pixel>>16)&255,g=(pixel>>8)&255,b=pixel&255;
            if(r<180 || g<147 || b<134)return 0;
            for(int i=1;i<Colors.Length;i++)
            {
                Color c=Colors[i];
                if(Math.Abs(r-c.R)<=6 && Math.Abs(g-c.G)<=6 && Math.Abs(b-c.B)<=6)return i;
            }
            return 0;
        }
    }

    // 一次后台点击只产生一个短期观察结果。只留色标和写入序号，不保留截图。
    internal sealed class RewardProbe
    {
        readonly Chest hit;
        Rectangle region,source;
        int baseline;
        int candidate;
        bool conflict;
        internal bool Ready {get;private set;}
        internal long Before {get;private set;}
        internal long After {get;private set;}
        internal Quality Grade {get;private set;}

        internal RewardProbe(Chest chest){hit=chest;}
        internal void Prepare(Bitmap frame, Point origin, BagHistory bag)
        {
            Ready=false;
            source=new Rectangle(origin,frame.Size);
            double scale=hit.Scale;
            int x=hit.Center.X-origin.X,y=hit.Center.Y-origin.Y;
            // 以已核对的本人宝箱为锚点，兼容上下两格与不同的桌宠缩放。
            region=Rectangle.Intersect(new Rectangle(Point.Empty,frame.Size),
                Rectangle.FromLTRB(x-(int)(248*scale),y-(int)(240*scale),x+(int)(102*scale),y+(int)(60*scale)));
            if(region.Width<16 || region.Height<8 || bag==null)return;
            Before=After=bag.Latest;
            baseline=Bands(frame);
            Ready=true;
        }
        internal bool SameArea(Rectangle area){return source==area;}
        internal void Observe(Bitmap frame)
        {
            if(!Ready || conflict)return;
            int mask=Bands(frame)&~baseline;
            if(mask==0){candidate=0;return;}
            if((mask&(mask-1))!=0 || (candidate!=0 && candidate!=mask) ||
                (Grade!=Quality.Unknown && mask!=(1<<(int)Grade)))
            {
                conflict=true;Grade=Quality.Unknown;return;
            }
            if(candidate==mask)
                for(int i=1;i<5;i++)if(mask==(1<<i))Grade=(Quality)i;
            candidate=mask;
        }
        internal bool Complete(BagHistory bag)
        {
            if(!Ready || conflict || Grade==Quality.Unknown || bag==null || bag.Latest<=Before)return false;
            After=bag.Latest;
            return true;
        }

        // 新奖励的文字是一行。要求多个有间隔的笔画分布在多行，排除单点、直线和纯色块。
        int Bands(Bitmap frame)
        {
            int width=region.Width,height=region.Height;
            int[] row=new int[width],counts=new int[height*5];
            int[] left=new int[counts.Length],right=new int[counts.Length],runs=new int[counts.Length];
            BitmapData data=frame.LockBits(region,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
            try
            {
                for(int y=0;y<height;y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,width);
                    int last=0;
                    for(int x=0;x<width;x++)
                    {
                        int k=RewardPalette.Match(row[x]);
                        if(k!=0)
                        {
                            int p=y*5+k;
                            if(counts[p]++==0)left[p]=x;
                            right[p]=x;
                            if(k!=last)runs[p]++;
                        }
                        last=k;
                    }
                }
            }
            finally{frame.UnlockBits(data);}
            int found=0,band=Math.Max(9,(int)Math.Ceiling(28*hit.Scale));
            int span=Math.Max(12,(int)(26*hit.Scale)),minimum=Math.Max(12,(int)(32*hit.Scale*hit.Scale));
            for(int k=1;k<=4;k++)
            {
                for(int start=0;start<height;start++)
                {
                    if(counts[start*5+k]==0)continue;
                    int count=0,rows=0,parts=0,lo=width,hi=0;
                    for(int y=start;y<height && y<start+band;y++)
                    {
                        int p=y*5+k;
                        if(counts[p]==0)continue;
                        count+=counts[p];rows++;
                        if(runs[p]>=3)parts++;
                        lo=Math.Min(lo,left[p]);hi=Math.Max(hi,right[p]);
                    }
                    if(count>=minimum && rows>=4 && parts>=3 && hi-lo>=span &&
                        count*10<(hi-lo+1)*rows*7)
                    {found|=1<<k;break;}
                }
            }
            return found;
        }
    }
}

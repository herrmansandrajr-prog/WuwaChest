using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Collections.Generic;

namespace WuwaChest
{
    // 1.0.6 桌宠界面。只用颜色和几何关系，不附带客户端图片。
    // 以宝箱中心为原点，按实际图标宽度计算缩放，最后用自己的星标和菜单复核。
    internal struct Chest
    {
        public Point Center;
        public int Slot;
        public double Scale;
        public Chest(int x, int y, int slot, double scale)
        { Center = new Point(x, y); Slot = slot; Scale = scale; }
        public bool Same(Chest other)
        {
            return Slot == other.Slot && Math.Abs(Center.X - other.Center.X) <= 3 &&
                   Math.Abs(Center.Y - other.Center.Y) <= 3;
        }
    }

    internal sealed class Vision
    {
        const byte Gold = 1, Brown = 2, Cream = 4, Ink = 8, Warm = 16;
        readonly int w, h;
        readonly byte[] mask;
        readonly Point origin;
        internal uint Fingerprint {get;private set;}
        internal Vision(Bitmap image, Point topLeft, bool checkMotion=false, Rectangle? motionArea=null)
        {
            origin = topLeft;
            w = image.Width; h = image.Height;
            mask = new byte[w*h];
            Rectangle watch=motionArea ?? new Rectangle(0,0,w,h);
            BitmapData data = image.LockBits(new Rectangle(0,0,w,h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                int[] row = new int[w];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, data.Stride*y), row, 0, w);
                    if(checkMotion && y>=watch.Top && y<watch.Bottom)
                        for(int i=watch.Left;i<watch.Right;i++)
                            Fingerprint=unchecked(Fingerprint*16777619u ^ ((uint)row[i]&0xFFFFFFu));
                    for (int x = 0, p = y*w; x < w; x++, p++)
                    {
                        int c = row[x], r = (c>>16)&255, g = (c>>8)&255, b = c&255;
                        if (r >= 231 && g >= 188 && g <= 227 && b >= 121 && b <= 169 &&
                            r-g >= 29 && g-b >= 46) mask[p] = Gold;
                        else if (r >= 228 && g >= 223 && b >= 209 && r-b <= 36 && r+9 >= g)
                            mask[p] = r-b>=7 && r>g ? (byte)(Cream|Warm) : Cream;
                        else if (r >= 104 && r <= 169 && g >= 57 && g <= 123 && b >= 29 && b <= 93 &&
                                 r-g >= 30 && r-g <= 69 && g-b >= 13 && g-b <= 46) mask[p] = Brown | Ink;
                        else if (r >= 121 && r < 221 && r-g >= 14 && g-b >= 8 && r-b >= 29) mask[p] = Ink;
                    }
                }
            }
            finally { image.UnlockBits(data); }
        }

        bool Has(double x, double y, int color)
        {
            int i = (int)Math.Round(x), j = (int)Math.Round(y);
            return (uint)i < (uint)w && (uint)j < (uint)h && (mask[j*w+i]&color)!=0;
        }

        bool Shape(double x, double y, double s)
        {
            // 深棕色箱体，四周是金色气泡。倒计时的白色底和灰色加载图案均不通过。
            int body = 0, ring = 0;
            foreach (int sign in Signs)
            {
                double t = sign*s;
                foreach (int d in BodyRows)
                {
                    if (Has(x+7*t, y+d*s, Brown)) body++;
                    if (Has(x+10*t, y+d*s, Brown)) body++;
                }
                foreach (int d in EdgeRows)
                {
                    if (Has(x+19*t, y+d*s, Gold)) ring++;
                    if (Has(x+d*s, y+14*t, Gold)) ring++;
                }
            }
            return body >= 16 && ring >= 16;
        }
        static readonly int[] Signs = { -1,1 };
        static readonly int[] BodyRows = { -8,-4,0,4,8 };
        static readonly int[] EdgeRows = { -9,-5,0,5,9 };

        bool OwnBar(int sx, int sy, double s)
        {
            // 本人的输入计数栏才有四角星及三道菜单线。联机同伴的姓名条没有。
            if (!Has(sx,sy,Gold)) return false;
            int star = 0, bg = 0;
            foreach (int sign in Signs)
            {
                double ray = sign*Math.Max(2.0, 3*s);
                if (Has(sx+ray,sy,Gold) || (s<.63 && Has(sx+sign,sy,Gold))) star++;
                if (Has(sx,sy+ray,Gold) || (s<.63 && Has(sx,sy+sign,Gold))) star++;
                if (Has(sx-18*s,sy+6*s*sign,Cream)) bg++;
                if (Has(sx-26*s,sy+6*s*sign,Cream)) bg++;
                if (Has(sx+16*s,sy+6*s*sign,Cream)) bg++;
                if (Has(sx+32*s,sy+4*s*sign,Cream)) bg++;
            }
            if (star < 2 || bg < 6) return false;
            int lines = 0;
            int radius = (int)Math.Ceiling(7*s);
            for (int k=-radius; k<=radius; k++)
                if (Has(sx+23*s, sy+k, Ink) && Has(sx+27*s, sy+k, Ink)) lines++;
            return lines >= 1;
        }

        // 没有宝箱时，仍需区分空白画面与有效的等待状态。
        internal bool HasOwnBar()
        {
            for(int y=3;y<h-3;y++)
            {
                int start=y*w,end=start+w;
                for(int p=start;p<end;)
                {
                    if(mask[p]!=Gold) {p++;continue;}
                    int first=p;
                    while(p<end && mask[p]==Gold)p++;
                    int n=p-first;
                    if(n>88)continue;
                    int x=(first+p-1)/2-start;
                    if(!Has(x,y-1,Gold) && !Has(x,y+1,Gold) &&
                        !(n<=3 && Has(x,y-2,Gold) && Has(x,y+2,Gold)))continue;
                    int hi=Math.Min(126,(int)Math.Ceiling(28*(n+3)/8.0));
                    for(int m=Math.Max(11,(int)(28*(n-2)/18.0));m<=hi;m++)
                    {
                        double scale=m/28.0;
                        if((Has(x-23*scale,y-5*scale,Warm) || Has(x-23*scale,y+5*scale,Warm)) &&
                            Has(x+16*scale,y,Cream) && OwnBar(x,y,scale))return true;
                    }
                }
            }
            return false;
        }

        int SlotFor(double x, double y, double s)
        {
            // CSS 布局的相对距离。允许渲染时存在少量取整偏差。
            int tol = (int)Math.Ceiling(1.8+1.6*s);
            for (int slot=0; slot<2; slot++)
            {
                int ax=(int)Math.Round(x-(44+10*slot)*s);
                int ay=(int)Math.Round(y+(40.5+48*slot)*s);
                for (int b=-tol; b<=tol; b++)
                    for (int a=-tol; a<=tol; a++)
                        if (OwnBar(ax+a,ay+b,s)) return slot;
            }
            return -1;
        }

        // 搜索金色气泡夹住的棕色区域。只在周围颜色也匹配时才做完整检查。
        internal List<Chest> Find()
        {
            List<Chest> results = new List<Chest>();
            for (int y=0; y<h; y++)
            {
                int end=w*(y+1), p=end-w;
                int prev=-1, older=-1, width=0, oldWidth=0;
                while (p<end)
                {
                    if (mask[p]!=Gold) { p++; continue; }
                    int begin=p;
                    while (p<end && mask[p]==Gold) p++;
                    int n=p-begin;
                    if (n<2) continue;
                    if (prev>=0) Probe(results,y,prev,width,begin,n);
                    if (older>=0 && width<=24) Probe(results,y,older,oldWidth,begin,n);
                    older=prev; oldWidth=width; prev=p; width=n;
                }
            }
            return results;
        }
        static readonly int[] AdjustW={0,-1,1,-2,2,-3,3,-4,4};
        static readonly int[] AdjustY={0,1,-1,2,-2,3,-3,4,-4,5,-5,6,-6,7,-7,8,-8,9,-9};
        void Probe(List<Chest> results, int y, int a, int left, int b, int right)
        {
            int gap=b-a;
            if (gap<10 || gap>130 || left*7<gap || right*7<gap ||
                (left>gap && right>gap) || (mask[a+gap/4]&Brown)==0 || (mask[b-1-gap/4]&Brown)==0) return;
            int x=(a+b-1)/2-y*w;
            foreach (Chest c in results)
                if (Math.Abs(c.Center.X-origin.X-x)<gap/2 && Math.Abs(c.Center.Y-origin.Y-y)<=gap*0.8) return;
            foreach (int dy in AdjustY)
            {
                // 每一行都参与扫描，优先用箱体中间几行定位。
                if (Math.Abs(dy)>Math.Max(1,gap/14)) break;
                double cy=y+dy;
                foreach (int dw in AdjustW)
                {
                    double s=(gap+dw)/28.0;
                    if (s<0.375 || s>4.5 || !Shape(x,cy,s)) continue;
                    int slot=SlotFor(x,cy,s);
                    if (slot<0) continue;
                    results.Add(new Chest(x+origin.X,(int)cy+origin.Y,slot,s));
                    return;
                }
            }
        }
    }
}

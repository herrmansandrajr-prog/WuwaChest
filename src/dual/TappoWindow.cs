using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace WuwaChest
{
    internal enum ClickResult { Sent, Busy, Covered, Blocked, Unavailable, Uncertain }

    internal static class TappoWindow
    {
        // 只接受这套安装。搬过目录后修改这里，再用 Build.cmd 编译。
        internal const string Target = @"D:\WuwaTappo\WuwaTappo.exe";
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L,T,R,B; }
        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint size, time; }
        [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int size, flags; public IntPtr cursor; public Point pt; }
        [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT
        { public int x,y; public uint data, flags, time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] struct INPUT { public int type; public MOUSEINPUT mouse; }
        delegate bool EnumProc(IntPtr hwnd, IntPtr arg);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc fn, IntPtr p);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref Point p);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int cap);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int cap);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, int flags);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref Point p);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint rights, bool inherit, uint pid);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder s, ref int n);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll",SetLastError=true)] static extern bool BitBlt(IntPtr dst,int dx,int dy,int w,int h,IntPtr src,int x,int y,uint op);
        [DllImport("user32.dll",SetLastError=true)] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO info);
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] input, int size);
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        internal static void InitDpi()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; }
            catch (EntryPointNotFoundException) { }
            SetProcessDPIAware();
        }
        static uint Pid(IntPtr h)
        {
            uint pid;
            return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out pid)!=0 ? pid : 0;
        }
        static bool IsTappo(uint pid)
        {
            if (pid==0) return false;
            IntPtr process=OpenProcess(0x1000,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION，只核对路径
            if (process==IntPtr.Zero) return false;
            try
            {
                int n=1024; var s=new StringBuilder(n);
                return QueryFullProcessImageName(process,0,s,ref n) && String.Equals(s.ToString(),Target,StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseHandle(process); }
        }
        static bool IsPane(IntPtr h)
        {
            var s=new StringBuilder(160);
            GetClassName(h,s,s.Capacity);
            if (s.ToString()=="DesktopCatInput") return true;
            s.Length=0; GetWindowText(h,s,s.Capacity);
            return s.ToString()=="DesktopCatInput";
        }
        static bool IsPetRoot(IntPtr h)
        {
            if(h==IntPtr.Zero || !IsWindowVisible(h) || IsIconic(h)) return false;
            if(IsPane(h)) return true;
            var s=new StringBuilder(180);
            GetWindowText(h,s,s.Capacity);
            return s.ToString().Replace(" ","").Equals("WuwaTappo",StringComparison.OrdinalIgnoreCase);
        }
        static IntPtr Hit(Point p)
        {
            IntPtr h=WindowFromPoint(p), root=GetAncestor(h,2);
            if (!IsPetRoot(root) || !IsTappo(Pid(root))) return IntPtr.Zero;
            return h;
        }
        internal static bool OtherFullScreen()
        {
            IntPtr h=GetForegroundWindow();
            if(h==IntPtr.Zero || h==GetShellWindow() || IsIconic(h)) return false;
            var cls=new StringBuilder(100);
            GetClassName(h,cls,cls.Capacity);
            if(cls.ToString()=="Progman" || cls.ToString()=="WorkerW") return false;
            RECT r;
            Point pt=Point.Empty;
            if(!GetClientRect(h,out r) || !ClientToScreen(h,ref pt)) return false;
            Rectangle bounds=Screen.FromHandle(h).Bounds;
            return pt.X<=bounds.Left && pt.Y<=bounds.Top && pt.X+r.R>=bounds.Right &&
                   pt.Y+r.B>=bounds.Bottom && !IsTappo(Pid(h));
        }
        // 只扫经完整路径核验的可见桌宠窗口，图像仅在内存中短暂存在。
        internal static List<Rectangle> Areas()
        {
            var ids=new HashSet<uint>();
            foreach (Process p in Process.GetProcessesByName("WuwaTappo"))
                using (p) { if (IsTappo((uint)p.Id)) ids.Add((uint)p.Id); }
            var areas=new List<Rectangle>();
            if(ids.Count==0) return areas;
            EnumWindows(delegate(IntPtr h,IntPtr unused) {
                RECT r;
                if(ids.Contains(Pid(h)) && IsPetRoot(h) && GetWindowRect(h,out r) && r.R-r.L>25 && r.B-r.T>20)
                {
                    Rectangle window=Rectangle.FromLTRB(r.L,r.T,r.R,r.B);
                    foreach (Screen mon in Screen.AllScreens)
                    {
                        Rectangle area=Rectangle.Intersect(mon.Bounds,window);
                        if(area.Width>25 && area.Height>20 && !areas.Exists(a=>a.Contains(area)))
                        { areas.RemoveAll(a=>area.Contains(a)); areas.Add(area); }
                    }
                }
                return true;
            },IntPtr.Zero);
            return areas;
        }
        static List<Chest> Scan(Rectangle r)
        {
            if(r.Width<=0 || r.Height<=0) return new List<Chest>();
            using (Bitmap b=new Bitmap(r.Width,r.Height,PixelFormat.Format32bppRgb))
            {
                using (Graphics g=Graphics.FromImage(b))
                {
                    IntPtr src=GetDC(IntPtr.Zero);
                    if (src==IntPtr.Zero) throw new InvalidOperationException("桌面暂不可读");
                    try
                    {
                        IntPtr dst=g.GetHdc();
                        try
                        {
                            if(!BitBlt(dst,0,0,r.Width,r.Height,src,r.X,r.Y,0x40CC0020))
                                throw new InvalidOperationException("无法读取桌宠画面");
                        }
                        finally { g.ReleaseHdc(dst); }
                    }
                    finally { ReleaseDC(IntPtr.Zero,src); }
                }
                return new Vision(b,r.Location).Find();
            }
        }
        internal static List<Chest> Search(List<Rectangle> areas)
        {
            var result=new List<Chest>();
            foreach(Rectangle r in areas)
                foreach(Chest c in Scan(r))
                    if (!result.Exists(d=>d.Same(c))) result.Add(c);
            return result;
        }
        static bool Confirm(Chest c)
        {
            int k=(int)Math.Ceiling(c.Scale*125)+20;
            Rectangle around=new Rectangle(c.Center.X-k,c.Center.Y-k/2,2*k,k+k/2);
            return Scan(Rectangle.Intersect(around,Screen.FromPoint(c.Center).Bounds)).Exists(d=>d.Same(c));
        }
        static bool NoHeldKeys()
        {
            foreach(int vk in new int[]{1,2,4,5,6,16,17,18,91,92})
                if ((GetAsyncKeyState(vk)&0x8000)!=0) return false;
            return true;
        }
        static bool Idle()
        {
            var li=new LASTINPUTINFO {size=(uint)Marshal.SizeOf(typeof(LASTINPUTINFO))};
            var ci=new CURSORINFO {size=Marshal.SizeOf(typeof(CURSORINFO))};
            return GetLastInputInfo(ref li) && unchecked((uint)Environment.TickCount-li.time)>=2000 &&
                   GetCursorInfo(ref ci) && (ci.flags&1)!=0 && NoHeldKeys();
        }
        internal static ClickResult Click(Chest c, bool physical, Func<bool> cancelled)
        {
            if(!Confirm(c)) return ClickResult.Covered;
            Point p=c.Center;
            IntPtr h=Hit(p);
            // 有的布局中图标中间的小孔是透明的，检查同一箱体两侧的实体部分。
            if(h==IntPtr.Zero)
            {
                int shift=Math.Max(2,(int)Math.Round(7*c.Scale));
                foreach(int dx in new[]{-shift,shift})
                {
                    Point inner=new Point(c.Center.X+dx,c.Center.Y);
                    IntPtr owner=Hit(inner);
                    if(owner!=IntPtr.Zero) { h=owner;p=inner;break; }
                }
            }
            if (h==IntPtr.Zero || Hit(p)!=h) return ClickResult.Covered;
            if (cancelled() || !NoHeldKeys() || OtherFullScreen()) return ClickResult.Busy;
            if (!physical)
            {
                // 只向桌宠自己的输入窗格投递一次完整左键，绝不向桌面广播。
                if(!IsPane(h) || !IsTappo(Pid(h))) return ClickResult.Unavailable;
                Point q=p;
                if (!ScreenToClient(h,ref q) || q.X<0 || q.Y<0 || q.X>32767 || q.Y>32767 || Hit(p)!=h)
                    return ClickResult.Covered;
                IntPtr pos=new IntPtr((q.Y<<16)|q.X);
                if (cancelled()) return ClickResult.Busy;
                // 切换到另一格时，先更新该输入窗格自身的悬停位置。
                if(!PostMessage(h,0x200,IntPtr.Zero,pos))
                    return Marshal.GetLastWin32Error()==5 ? ClickResult.Blocked : ClickResult.Unavailable;
                if(cancelled() || Hit(p)!=h) return ClickResult.Busy;
                if(!PostMessage(h,0x201,new IntPtr(1),pos))
                    return Marshal.GetLastWin32Error()==5 ? ClickResult.Blocked : ClickResult.Unavailable;
                return PostMessage(h,0x202,IntPtr.Zero,pos) ? ClickResult.Sent : ClickResult.Uncertain;
            }
            // 兼容模式。空闲两秒才短暂移动指针，移动前后都检查窗口及目标。
            Point old,current;
            if(!Idle() || !GetCursorPos(out old) || cancelled()) return ClickResult.Busy;
            if(!SetCursorPos(p.X,p.Y)) return ClickResult.Blocked;
            try
            {
                Thread.Sleep(55);
                if(!GetCursorPos(out current) || current!=p || !NoHeldKeys() || cancelled()) return ClickResult.Busy;
                // 移入后桌宠可能重建透明输入窗格，按当前的目标进程重新确认。
                IntPtr after=Hit(p);
                if(after==IntPtr.Zero || !Confirm(c) || Hit(p)!=after) return ClickResult.Covered;
                if(!GetCursorPos(out current) || current!=p || !NoHeldKeys() || cancelled()) return ClickResult.Busy;
                INPUT[] pair=new INPUT[2];
                pair[0].mouse.flags=2; pair[1].mouse.flags=4;
                uint n=SendInput(2,pair,Marshal.SizeOf(typeof(INPUT)));
                if(n==0) return ClickResult.Blocked;
                if(n==1)
                {
                    SendInput(1,new[]{pair[1]},Marshal.SizeOf(typeof(INPUT)));
                    return ClickResult.Uncertain;
                }
                Thread.Sleep(55);
                return ClickResult.Sent;
            }
            finally
            {
                if(GetCursorPos(out current) && current==p && NoHeldKeys()) SetCursorPos(old.X,old.Y);
            }
        }
    }
}

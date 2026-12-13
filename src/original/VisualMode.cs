using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace WuwaChest
{
    internal static partial class TappoWindow
    {
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h,EnumProc fn,IntPtr param);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
        [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr h);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetProp(IntPtr h,string name,IntPtr value);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetProp(IntPtr h,string name);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr h,string name);

        // 仅移动已核实的窗口，不切换桌宠自带的隐藏状态。位置标记随该窗口销毁。
        internal sealed class VisualMode
        {
            const string SavedX="WuwaChest.106.RestoreX",SavedY="WuwaChest.106.RestoreY";
            const int Offset=1000000;
            const uint MoveOnly=0x0001|0x0004|0x0010|0x0200; // 保持尺寸、层级和焦点
            readonly IntPtr root,pane;
            readonly uint pid;
            readonly Rectangle parked;
            bool? usePrint;
            uint lastFrame;
            readonly Stopwatch unchanged=new Stopwatch();
            internal bool Verified {get{return usePrint.HasValue;}}

            VisualMode(IntPtr window,IntPtr child,Rectangle bounds)
            {
                root=window; pane=child; pid=Pid(window); parked=bounds;
            }

            static Rectangle Bounds(IntPtr h)
            {
                RECT r;
                return GetWindowRect(h,out r) ? Rectangle.FromLTRB(r.L,r.T,r.R,r.B) : Rectangle.Empty;
            }
            static bool Marked(IntPtr h)
            {
                return GetProp(h,SavedX)!=IntPtr.Zero && GetProp(h,SavedY)!=IntPtr.Zero;
            }
            static void Clear(IntPtr h)
            {
                RemoveProp(h,SavedX);
                RemoveProp(h,SavedY);
            }
            static bool RestoreWindow(IntPtr h,uint id)
            {
                if(Pid(h)!=id || !Marked(h))return true;
                if(!IsTappo(id) || IsHungAppWindow(h))return false;
                var b=Bounds(h);
                if(b.IsEmpty)return false;
                Point p=new Point(GetProp(h,SavedX).ToInt32()-Offset,GetProp(h,SavedY).ToInt32()-Offset);
                if(!Array.Exists(Screen.AllScreens,s=>s.Bounds.IntersectsWith(new Rectangle(p,b.Size))))
                    p=Screen.PrimaryScreen.WorkingArea.Location;
                if(b.Location!=p && !SetWindowPos(h,IntPtr.Zero,p.X,p.Y,0,0,MoveOnly))return false;
                if(!Array.Exists(Screen.AllScreens,s=>s.Bounds.IntersectsWith(Bounds(h))))return false;
                Clear(h);
                return true;
            }
            internal bool Restore(){return RestoreWindow(root,pid);}
            // 强制结束助手后，再次启动也可找到上次移走的同一窗口。
            internal static bool Recover()
            {
                bool ok=true;
                EnumWindows(delegate(IntPtr h,IntPtr arg){
                    if(Marked(h) && IsTappo(Pid(h)))ok&=RestoreWindow(h,Pid(h));
                    return true;
                },IntPtr.Zero);
                return ok;
            }

            internal static VisualMode Start()
            {
                if(OtherFullScreen())throw new InvalidOperationException("请先退出其他应用的全屏模式。");
                var roots=new List<IntPtr>();
                var ids=PetIds();
                EnumWindows(delegate(IntPtr h,IntPtr arg){
                    if(ids.Contains(Pid(h)) && IsPetRoot(h))roots.Add(h);
                    return true;
                },IntPtr.Zero);
                if(roots.Count!=1)throw new InvalidOperationException("请先显示一个桌宠。若用 F9 隐藏过，请先用 F9 恢复。");
                IntPtr window=roots[0];
                uint id=Pid(window);
                if(!IsTappo(id) || IsHungAppWindow(window) || Marked(window))
                    throw new InvalidOperationException("桌宠繁忙或上次未复位。请先从托盘恢复桌宠。");
                var panes=new List<IntPtr>();
                if(IsPane(window))panes.Add(window);
                EnumChildWindows(window,delegate(IntPtr h,IntPtr arg){
                    if(Pid(h)==id && IsWindowVisible(h) && IsPane(h))panes.Add(h);
                    return true;
                },IntPtr.Zero);
                if(panes.Count!=1)throw new InvalidOperationException("无法唯一确定桌宠输入窗格，已跳过隐藏。");
                Rectangle old=Bounds(window), desktop=SystemInformation.VirtualScreen;
                if(old.Width<32 || old.Height<32 || (long)old.Width*old.Height>20000000 ||
                    !Array.Exists(Screen.AllScreens,s=>s.Bounds.IntersectsWith(old)))
                    throw new InvalidOperationException("请先将桌宠放回屏幕内。");
                var dest=new Rectangle(desktop.Right+64,old.Y,old.Width,old.Height);
                if(dest.Right>32760)dest.X=desktop.Left-old.Width-64;
                if(dest.Left< -32760 || dest.IntersectsWith(desktop))
                    throw new InvalidOperationException("当前显示器布局不支持隐藏。");
                var mode=new VisualMode(window,panes[0],dest);
                if(mode.pid!=id || Bounds(window)!=old || !SetProp(window,SavedX,new IntPtr(old.X+Offset)))
                    throw new InvalidOperationException("无法记录桌宠位置。请检查两程序权限是否一致。");
                if(!SetProp(window,SavedY,new IntPtr(old.Y+Offset)))
                {
                    Clear(window);
                    throw new InvalidOperationException("无法记录桌宠位置。");
                }
                try
                {
                    if(!SetWindowPos(window,IntPtr.Zero,dest.X,dest.Y,0,0,MoveOnly) || !mode.Valid())
                        throw new InvalidOperationException("桌宠未能保持在屏幕外，已停止隐藏。");
                    return mode;
                }
                catch
                {
                    if(!mode.Restore())throw new InvalidOperationException("恢复位置失败，请从助手托盘重试恢复桌宠。");
                    throw;
                }
            }

            bool Valid()
            {
                return Pid(root)==pid && IsTappo(pid) && Marked(root) && IsPetRoot(root) &&
                    !IsHungAppWindow(root) && Pid(pane)==pid && GetAncestor(pane,2)==root &&
                    IsWindowVisible(pane) && IsPane(pane) && Bounds(root)==parked &&
                    !SystemInformation.VirtualScreen.IntersectsWith(parked);
            }
            void Check(Func<bool> stop)
            {
                if(stop())throw new OperationCanceledException();
                if(!Valid())throw new InvalidOperationException("桌宠已移动、隐藏或退出，已停止后台检测。");
            }

            List<Chest> Frame(bool print,Func<bool> stop,out uint hash)
            {
                Check(stop);
                using(Bitmap image=print ? WindowFrame.Print(root,parked.Size,stop) : WindowFrame.Read(root,parked.Size,stop))
                {
                    Check(stop);
                    var vision=new Vision(image,Point.Empty,true);
                    hash=vision.Fingerprint;
                    var hits=vision.Find();
                    return hits.Count!=0 || vision.HasOwnBar() ? hits : null;
                }
            }

            // 首帧可能是窗口移动前的缓存。需同一渠道采到三张不同的本人画面。
            internal List<Chest> Read(Func<bool> stop)
            {
                uint hash;
                if(!Verified)
                {
                    bool staticFrame=false;
                    foreach(bool print in new[]{true,false})
                    {
                        var frames=new HashSet<uint>();
                        for(int i=0;i<8;i++)
                        {
                            if(i>0)Thread.Sleep(300);
                            Check(stop);
                            List<Chest> seen;
                            try {seen=Frame(print,stop,out hash);}
                            catch(OperationCanceledException){throw;}
                            catch(Exception){Check(stop);break;}
                            if(seen==null)continue;
                            if(!frames.Add(hash)){staticFrame=true;continue;}
                            if(frames.Count<3)continue;
                            usePrint=print; lastFrame=hash; unchanged.Restart();
                            return seen;
                        }
                    }
                    throw new InvalidOperationException(staticFrame ? "屏幕外的桌宠画面没有更新，已停止隐藏。" :
                        "屏幕外无法读取本人计数栏。请检查不透明度和桌宠版本。");
                }
                var current=Frame(usePrint.Value,stop,out hash);
                if(current==null)
                {
                    Thread.Sleep(200);
                    current=Frame(usePrint.Value,stop,out hash);
                }
                if(current==null)throw new InvalidOperationException("后台画面丢失或计数栏不可见，已停止隐藏。");
                if(hash!=lastFrame){lastFrame=hash;unchanged.Restart();}
                else if(unchanged.Elapsed.TotalSeconds>30)
                    throw new InvalidOperationException("后台画面持续未更新，已停止隐藏。");
                return current;
            }

            internal ClickResult Click(Chest hit,Func<bool> stop)
            {
                if(stop() || !NoHeldKeys() || OtherFullScreen())return ClickResult.Busy;
                uint before=lastFrame;
                Thread.Sleep(170);
                var choices=Read(stop).FindAll(c=>c.Slot==hit.Slot);
                if(choices.Count!=1 || !choices[0].Same(hit))return ClickResult.Covered;
                if(lastFrame==before)return ClickResult.Busy;
                Point p=choices[0].Center;
                p.Offset(parked.Location);
                RECT client;
                if(!ScreenToClient(pane,ref p) || !GetClientRect(pane,out client) || p.X<0 || p.Y<0 ||
                    p.X>=client.R || p.Y>=client.B || p.X>32767 || p.Y>32767)
                    return ClickResult.Unavailable;
                var pos=new IntPtr((p.Y<<16)|p.X);
                Check(stop);
                if(!NoHeldKeys() || OtherFullScreen() || stop())return ClickResult.Busy;
                if(!PostMessage(pane,0x201,new IntPtr(1),pos))return ClickResult.Blocked;
                return PostMessage(pane,0x202,IntPtr.Zero,pos) ? ClickResult.Sent : ClickResult.Uncertain;
            }
        }
    }
}

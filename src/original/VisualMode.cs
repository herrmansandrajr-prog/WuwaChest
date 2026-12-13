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
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,uint command);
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
            readonly bool split;
            IntPtr capture;
            bool? usePrint;
            uint lastFrame;
            readonly Stopwatch unchanged=new Stopwatch();
            internal bool Verified {get{return usePrint.HasValue;}}

            VisualMode(IntPtr window,IntPtr child,Rectangle bounds)
            {
                root=window; pane=child; pid=Pid(window); parked=bounds;
                split=child!=window && GetAncestor(child,2)==child;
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
            internal bool Restore()
            {
                bool ok=RestoreWindow(root,pid);
                if(split)ok&=RestoreWindow(pane,pid);
                return ok;
            }
            // 强制结束助手后，再次启动也可找到上次移走的同一窗口。
            internal static bool Recover()
            {
                var windows=new List<IntPtr>();
                EnumWindows(delegate(IntPtr h,IntPtr arg){
                    if(Marked(h) && IsTappo(Pid(h)))windows.Add(h);
                    return true;
                },IntPtr.Zero);
                // 画面窗复位时可能同时带动输入窗，最后单独复位输入窗。
                bool ok=true;
                foreach(bool input in new[]{false,true})
                    foreach(IntPtr h in windows)
                        if(IsPane(h)==input)ok&=RestoreWindow(h,Pid(h));
                return ok;
            }

            // Windows 会把桌宠的顶层输入窗和辅助小窗一并枚举出来。
            // 先找有效的输入区域，再按父子关系、所属进程和相对位置找到配套画面。
            static bool OnScreen(Rectangle b)
            {
                return b.Width>=32 && b.Height>=32 &&
                    Array.Exists(Screen.AllScreens,s=>s.Bounds.IntersectsWith(b));
            }
            static void Locate(out IntPtr window,out IntPtr input)
            {
                var ids=PetIds();
                if(ids.Count==0)throw new InvalidOperationException("未匹配到桌宠进程。请核对安装位置和两个程序的运行权限。");
                var renders=new List<IntPtr>();
                var inputs=new List<IntPtr>();
                int invisible=0, tiny=0;
                EnumWindows(delegate(IntPtr h,IntPtr arg){
                    uint id=Pid(h);
                    if(!ids.Contains(id))return true;
                    if(!IsWindowVisible(h) || IsIconic(h)){invisible++;return true;}
                    var b=Bounds(h);
                    if(!OnScreen(b)){tiny++;return true;}
                    if(IsPane(h)){inputs.Add(h);return true;}
                    if(!IsPetRoot(h))return true;
                    renders.Add(h);
                    EnumChildWindows(h,delegate(IntPtr child,IntPtr unused){
                        if(Pid(child)==id && IsWindowVisible(child) && IsPane(child) && OnScreen(Bounds(child)))
                            inputs.Add(child);
                        return true;
                    },IntPtr.Zero);
                    return true;
                },IntPtr.Zero);
                if(inputs.Count==0 && renders.Count==0)
                    throw new InvalidOperationException("桌宠进程已找到，但没有可见主窗。隐藏 "+invisible+" 个，小窗或屏外 "+tiny+" 个。");
                if(inputs.Count==0)
                    throw new InvalidOperationException("找到 "+renders.Count+" 个桌宠主窗，未找到可见输入窗。请先显示本人计数栏。");
                if(inputs.Count>1)
                    throw new InvalidOperationException("检测到 "+inputs.Count+" 个桌宠输入区域。请暂时关闭联机同伴后重试。");
                IntPtr pane=inputs[0],parent=GetAncestor(pane,2);
                input=pane;
                if(parent!=pane)
                {
                    if(!renders.Contains(parent))throw new InvalidOperationException("输入窗所属的桌宠窗口已变化，请重试。");
                    window=parent;
                    return;
                }
                var box=Bounds(pane);
                var same=renders.FindAll(h=>Pid(h)==Pid(pane));
                var possible=same.FindAll(h=>{
                    var view=Bounds(h);
                    return view.Contains(box.Left+box.Width/2,box.Top+box.Height/2) ||
                        box.Contains(view.Left+view.Width/2,view.Top+view.Height/2);
                });
                // 独立弹窗既可能有所有者，也可能和绘制窗口平级。
                IntPtr owner=GetWindow(pane,4); // GW_OWNER
                if(possible.Contains(owner))window=owner;
                else if(possible.Count==1)window=possible[0];
                else if(same.Count==0)window=pane;
                else throw new InvalidOperationException("匹配到 "+possible.Count+" 个覆盖桌宠的画面窗口。无法确认时不会移动或点击。");
                if(renders.Exists(h=>Pid(h)!=Pid(pane)))
                    throw new InvalidOperationException("发现不同进程的桌宠窗口，请只保留一个桌宠客户端。");
            }

            static void Remember(IntPtr h,uint id,Rectangle before)
            {
                if(Pid(h)!=id || !IsTappo(id) || IsHungAppWindow(h) || Marked(h) || Bounds(h)!=before)
                    throw new InvalidOperationException("桌宠位置已变动或窗口繁忙。请稍后重试。");
                if(!SetProp(h,SavedX,new IntPtr(before.X+Offset)))
                    throw new InvalidOperationException("无法记录桌宠位置。请检查两程序权限是否一致。");
                if(!SetProp(h,SavedY,new IntPtr(before.Y+Offset)))
                {
                    Clear(h);
                    throw new InvalidOperationException("无法记录桌宠位置。");
                }
            }
            static void Move(IntPtr h,uint id,Point point)
            {
                if(Pid(h)!=id || !Marked(h) || IsHungAppWindow(h) ||
                    !SetWindowPos(h,IntPtr.Zero,point.X,point.Y,0,0,MoveOnly))
                    throw new InvalidOperationException("未能移动已核对的桌宠窗口。请检查桌宠是否响应。");
            }
            internal string Description
            {
                get
                {
                    var b=Bounds(pane);
                    return "画面 "+parked.Width+"×"+parked.Height+"，"+(split?"独立输入窗 ":"输入区 ")+b.Width+"×"+b.Height;
                }
            }
            internal static VisualMode Start()
            {
                if(OtherFullScreen())throw new InvalidOperationException("请先退出其他应用的全屏模式。");
                IntPtr window,input;
                Locate(out window,out input);
                uint id=Pid(window);
                if(id!=Pid(input) || !IsTappo(id) || !IsPetRoot(window) || !IsPane(input))
                    throw new InvalidOperationException("桌宠窗口归属已改变，请重试。");
                if(Marked(window) || Marked(input))
                    throw new InvalidOperationException("上次未复位。请先在助手托盘选择「恢复桌宠」。");
                var old=Bounds(window);
                var oldInput=Bounds(input);
                var desktop=SystemInformation.VirtualScreen;
                if(!OnScreen(old) || !OnScreen(oldInput) || (long)old.Width*old.Height>20000000)
                    throw new InvalidOperationException("桌宠位置或大小异常，请将桌宠放回屏幕内。");
                // 两个独立顶层窗口平移相同距离，子窗口则随父窗移动。
                Rectangle group=Rectangle.Union(old,oldInput);
                int dx=desktop.Right+64-group.Left;
                if(group.Right+dx>32760)dx=desktop.Left-64-group.Right;
                if(group.Left+dx< -32760 || group.Right+dx>32760)
                    throw new InvalidOperationException("当前显示器布局不支持隐藏。");
                var dest=old;
                dest.Offset(dx,0);
                var mode=new VisualMode(window,input,dest);
                if(mode.pid!=id)throw new InvalidOperationException("桌宠已重新启动，请重试。");
                Remember(window,id,old);
                try
                {
                    if(mode.split)Remember(input,id,oldInput);
                    Move(window,id,dest.Location);
                    if(mode.split)
                    {
                        oldInput.Offset(dx,0);
                        if(Bounds(input).Location!=oldInput.Location)Move(input,id,oldInput.Location);
                    }
                    if(!mode.Valid())throw new InvalidOperationException("桌宠未能保持在屏幕外，已停止隐藏。");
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
                if(Pid(root)!=pid || !IsTappo(pid) || !Marked(root) || !IsPetRoot(root) ||
                    IsHungAppWindow(root) || Pid(pane)!=pid || !IsWindowVisible(pane) || !IsPane(pane) ||
                    Bounds(root)!=parked || SystemInformation.VirtualScreen.IntersectsWith(parked))return false;
                if(!split)return GetAncestor(pane,2)==root;
                var b=Bounds(pane);
                return GetAncestor(pane,2)==pane && Marked(pane) && !IsIconic(pane) && !IsHungAppWindow(pane)
                    && b.Width>=32 && b.Height>=32 && (long)b.Width*b.Height<=20000000 &&
                    !SystemInformation.VirtualScreen.IntersectsWith(b) && parked.IntersectsWith(b);
            }
            void Check(Func<bool> stop)
            {
                if(stop())throw new OperationCanceledException();
                if(!Valid())throw new InvalidOperationException("桌宠已移动、隐藏或退出，已停止后台检测。");
            }

            List<Chest> Frame(bool print,Func<bool> stop,out uint hash)
            {
                Check(stop);
                var area=Bounds(capture);
                if(area.Width<32 || area.Height<32 || (long)area.Width*area.Height>20000000)
                    throw new InvalidOperationException("桌宠画面大小异常。");
                using(Bitmap image=print ? WindowFrame.Print(capture,area.Size,stop) : WindowFrame.Read(capture,area.Size,stop))
                {
                    Check(stop);
                    if(Bounds(capture)!=area){hash=0;return null;}
                    var origin=new Point(area.Left-parked.Left,area.Top-parked.Top);
                    var vision=new Vision(image,origin,true);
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
                    foreach(IntPtr candidate in split ? new[]{root,pane} : new[]{root})
                    {
                        capture=candidate;
                        var frames=new HashSet<uint>();
                        for(int i=0;i<8;i++)
                        {
                            if(i>0)Thread.Sleep(300);
                            Check(stop);
                            List<Chest> seen;
                            try {seen=Frame(print,stop,out hash);}
                            catch(OperationCanceledException){throw;}
                            catch(Exception){Check(stop);break;}
                            if(seen==null)
                            {
                                if(i>=2 && frames.Count==0)break;
                                continue;
                            }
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
                var currentPane=Bounds(pane);
                var choices=Read(stop).FindAll(c=>c.Slot==hit.Slot);
                if(choices.Count!=1 || !choices[0].Same(hit))return ClickResult.Covered;
                if(Bounds(pane)!=currentPane)return ClickResult.Covered;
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
                if(Bounds(pane)!=currentPane || Pid(pane)!=pid)return ClickResult.Covered;
                if(!PostMessage(pane,0x201,new IntPtr(1),pos))return ClickResult.Blocked;
                return PostMessage(pane,0x202,IntPtr.Zero,pos) ? ClickResult.Sent : ClickResult.Uncertain;
            }
        }
    }
}

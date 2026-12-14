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
            Rectangle parked,desktop;
            Point relativeInput;
            readonly bool split;
            bool edge;
            internal enum Condition { Ready, FullScreen, InputOff, Moving, Unavailable, Gone }
            const int Corner=4;
            // 按窗口和取图方式独立保存两格的状态，不能把两个来源的差异当作新宝箱。
            sealed class Source
            {
                internal IntPtr Window;
                internal bool Print;
                readonly HashSet<uint> samples=new HashSet<uint>();
                readonly int[] empty=new int[2];
                readonly Chest?[] arrivals=new Chest?[2];
                uint last;
                internal bool Animated {get{return samples.Count>=3;}}
                internal bool Ready {get{return Animated || arrivals[0].HasValue || arrivals[1].HasValue;}}
                internal bool IsNew(Chest hit)
                {
                    var item=arrivals[hit.Slot];
                    return item.HasValue && item.Value.Same(hit);
                }
                internal void Consumed(int slot){arrivals[slot]=null;}
                internal void RestartProof()
                {
                    samples.Clear();
                    samples.Add(last);
                    arrivals[0]=arrivals[1]=null;
                }
                internal void Reset()
                {
                    samples.Clear();
                    for(int i=0;i<2;i++){empty[i]=0;arrivals[i]=null;}
                }
                internal bool Observe(List<Chest> seen,uint hash)
                {
                    bool changed=samples.Count!=0 && hash!=last;
                    last=hash;
                    if(!Animated)samples.Add(hash);
                    for(int i=0;i<2;i++)
                    {
                        var found=seen.FindAll(c=>c.Slot==i);
                        if(found.Count==0)
                        {
                            empty[i]=Math.Min(2,empty[i]+1);
                            arrivals[i]=null;
                            continue;
                        }
                        // 同一格连续两次为空，之后在新画面中出现唯一图标。仍需复核位置和输入窗。
                        if(found.Count==1 && empty[i]>=2 && changed)arrivals[i]=found[0];
                        else if(found.Count!=1 || !IsNew(found[0]))arrivals[i]=null;
                        empty[i]=0;
                    }
                    return changed;
                }
            }
            readonly List<Source> probes=new List<Source>();
            readonly Stopwatch idle=new Stopwatch();
            Source live;
            bool advanced;
            internal bool Verified {get{return live!=null;}}
            internal bool HasBar {get;private set;}

            VisualMode(IntPtr window,IntPtr child,Rectangle bounds)
            {
                root=window; pane=child; pid=Pid(window); parked=bounds;
                split=child!=window && GetAncestor(child,2)==child;
                desktop=SystemInformation.VirtualScreen;
                edge=desktop.IntersectsWith(parked);
                relativeInput=Difference(Bounds(pane),Bounds(root));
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
                    return (edge?"边角模式 ":"屏外模式 ")+parked.Width+"×"+parked.Height+"，"+(split?"独立输入窗 ":"输入区 ")+b.Width+"×"+b.Height;
                }
            }
            // 对大画面与小输入窗分离的桌宠，只让远离桌宠的一个角与显示器相交。
            // 不改透明度或窗口样式。输入窗必须完全离开可用屏幕，并留出活动余量。
            static bool CornerPosition(Rectangle screen,Rectangle view,Rectangle input,out Rectangle target)
            {
                target=Rectangle.Empty;
                if(view.Width<2*input.Width || view.Height<2*input.Height || !view.Contains(input))return false;
                int best=-1;
                foreach(int x in new[]{screen.Right-Corner,screen.Left+Corner-view.Width})
                foreach(int y in new[]{screen.Bottom-Corner,screen.Top+Corner-view.Height})
                {
                    var candidate=new Rectangle(x,y,view.Width,view.Height);
                    if(candidate.Left < -32760 || candidate.Right>32760 || candidate.Top < -32760 || candidate.Bottom>32760)continue;
                    var overlap=Rectangle.Intersect(candidate,screen);
                    if(!Array.Exists(Screen.AllScreens,s=>s.Bounds.Contains(overlap)))continue;
                    var box=input;
                    box.Offset(x-view.X,y-view.Y);
                    box.Inflate(48,48);
                    if(screen.IntersectsWith(box))continue;
                    int distance=Math.Max(box.Left-screen.Right,screen.Left-box.Right)
                               + Math.Max(box.Top-screen.Bottom,screen.Top-box.Bottom);
                    if(distance>best){best=distance;target=candidate;}
                }
                return best>=0;
            }
            static Point Difference(Rectangle box,Rectangle view)
            {
                return new Point(box.X-view.X,box.Y-view.Y);
            }
            static Rectangle Destination(Rectangle screen,Rectangle view,Rectangle input,bool separate)
            {
                Rectangle dest;
                if(separate && CornerPosition(screen,view,input,out dest))return dest;
                Rectangle group=Rectangle.Union(view,input);
                int dx=screen.Right+64-group.Left;
                if(group.Right+dx>32760)dx=screen.Left-64-group.Right;
                if(group.Left+dx< -32760 || group.Right+dx>32760)
                    throw new InvalidOperationException("当前显示器布局不支持隐藏。");
                dest=view;
                dest.Offset(dx,0);
                return dest;
            }
            // 只重新定位本次隐藏已标记的同一组窗口。保留最初的恢复坐标，不调起被客户端隐藏的输入窗。
            bool SameWindows()
            {
                if(Pid(root)!=pid || !Marked(root) || !IsTappo(pid) || IsHungAppWindow(root) ||
                   !IsPetWindowName(root) || Pid(pane)!=pid || !IsPane(pane) || IsHungAppWindow(pane))return false;
                return split ? GetAncestor(pane,2)==pane && Marked(pane) : GetAncestor(pane,2)==root;
            }
            static bool Usable(Rectangle box)
            {
                return box.Width>=32 && box.Height>=32 && (long)box.Width*box.Height<=20000000;
            }
            void Repark(Rectangle screen,Rectangle view,Rectangle input)
            {
                if(screen.Width<32 || screen.Height<32 || !Usable(view) || !Usable(input))return;
                if(split)
                {
                    // 客户端可能只把其中一个窗口拉回屏内。另一个仍在原处时，不能沿用两者现在的距离。
                    input.Location=new Point(view.Left+relativeInput.X,view.Top+relativeInput.Y);
                    // 分辨率缩小时旧输入区可能超出画面。先让两窗离屏，等布局重新重叠再允许检测。
                }
                Rectangle dest=Destination(screen,view,input,split);
                if(!SameWindows() || Bounds(root)!=view || SystemInformation.VirtualScreen!=screen)return;
                if(view.Location!=dest.Location)Move(root,pid,dest.Location);
                if(split)
                {
                    var point=new Point(dest.Left+relativeInput.X,dest.Top+relativeInput.Y);
                    if(Bounds(pane).Location!=point && SameWindows())Move(pane,pid,point);
                }
                parked=dest;desktop=screen;edge=screen.IntersectsWith(dest);
            }
            // 主线程按可见性维护位置。取图线程尚未退出时只报告变化，不和它并发修改坐标。
            internal Condition Inspect(bool fullScreen,bool canMove)
            {
                if(Pid(root)!=pid || !Marked(root))return Condition.Gone;
                if(!SameWindows())return Condition.Unavailable;
                var screen=SystemInformation.VirtualScreen;
                var view=Bounds(root);
                var box=Bounds(pane);
                bool laidOut=screen==desktop && view==parked &&
                    (!split || (!screen.IntersectsWith(box) && view.IntersectsWith(box)));
                if(!laidOut && canMove && !IsIconic(root) && !IsIconic(pane))
                {
                    try { Repark(screen,view,box); }
                    catch(InvalidOperationException) {return Condition.Unavailable;}
                }
                if(fullScreen)return Condition.FullScreen;
                if(!IsWindowVisible(root) || !IsWindowVisible(pane) || IsIconic(root) || IsIconic(pane))
                    return Condition.InputOff;
                if(!laidOut || !Valid())return Condition.Moving;
                if(split && canMove)relativeInput=Difference(box,view);
                return Condition.Ready;
            }
            internal void ResetFrames()
            {
                probes.Clear();live=null;advanced=false;HasBar=false;idle.Reset();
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
                var dest=Destination(desktop,old,oldInput,input!=window && GetAncestor(input,2)==input);
                var mode=new VisualMode(window,input,dest);
                if(mode.pid!=id)throw new InvalidOperationException("桌宠已重新启动，请重试。");
                Remember(window,id,old);
                try
                {
                    if(mode.split)Remember(input,id,oldInput);
                    Move(window,id,dest.Location);
                    if(mode.split)
                    {
                        oldInput.Offset(dest.X-old.X,dest.Y-old.Y);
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
                    Bounds(root)!=parked || SystemInformation.VirtualScreen!=desktop)return false;
                if(edge)
                {
                    var overlap=Rectangle.Intersect(parked,desktop);
                    if(!split || overlap.Width>Corner || overlap.Height>Corner)return false;
                }
                if(!split)return GetAncestor(pane,2)==root;
                var b=Bounds(pane);
                return GetAncestor(pane,2)==pane && Marked(pane) && !IsIconic(pane) && !IsHungAppWindow(pane)
                    && b.Width>=32 && b.Height>=32 && (long)b.Width*b.Height<=20000000 &&
                    !SystemInformation.VirtualScreen.IntersectsWith(b) && parked.IntersectsWith(b);
            }
            void Check(Func<bool> stop)
            {
                if(stop())throw new OperationCanceledException();
                if(OtherFullScreen())throw new OperationCanceledException("全屏切换，暂缓读取。");
                if(!Valid())throw new InvalidOperationException("桌宠已移动、隐藏或退出，已停止后台检测。");
            }

            List<Chest> Frame(Source source,Func<bool> stop,out uint hash,RewardProbe probe=null)
            {
                Check(stop);
                IntPtr capture=source.Window;
                var area=Bounds(capture);
                var input=Bounds(pane);
                if(area.Width<32 || area.Height<32 || (long)area.Width*area.Height>20000000)
                    throw new InvalidOperationException("桌宠画面大小异常。");
                using(Bitmap image=source.Print ? WindowFrame.Print(capture,area.Size,stop) : WindowFrame.Read(capture,area.Size,stop))
                {
                    Check(stop);
                    if(Bounds(capture)!=area || Bounds(pane)!=input){hash=0;return null;}
                    var origin=new Point(area.Left-parked.Left,area.Top-parked.Top);
                    var sample=Rectangle.Intersect(input,area);
                    sample.Offset(-area.X,-area.Y);
                    var vision=new Vision(image,origin,true,sample);
                    hash=vision.Fingerprint;
                    var hits=vision.Find();
                    if(probe!=null && hits.Count>0)
                    {
                        try {probe.Prepare(image,origin,BagHistory.Read());}
                        catch(Exception) { } // 背包不可读时照常检查宝箱，只跳过取色。
                    }
                    return hits.Count!=0 || vision.HasOwnBar() ? hits : null;
                }
            }

            // 有本人计数栏就保留检测。静止期间没有截止时间，只有窗口或画面失效才停止。
            List<Chest> Probe(Func<bool> stop,Source prior=null)
            {
                bool first=probes.Count==0;
                if(first)
                {
                    foreach(bool print in new[]{true,false})
                    foreach(IntPtr candidate in split ? new[]{root,pane} : new[]{root})
                    {
                        bool same=prior!=null && prior.Window==candidate && prior.Print==print;
                        probes.Add(same ? prior : new Source{Window=candidate,Print=print});
                    }
                }
                bool valid=false;
                foreach(var probe in probes.ToArray())
                {
                    bool readable=false;
                    for(int i=0;i<(first?4:2);i++)
                    {
                        if(i>0)Thread.Sleep(240);
                        Check(stop);
                        uint hash;
                        List<Chest> seen;
                        try{seen=Frame(probe,stop,out hash);}
                        catch(OperationCanceledException){throw;}
                        catch(Exception){Check(stop);break;}
                        if(seen==null)
                        {
                            if(i>=2 && !readable)break;
                            continue;
                        }
                        valid=readable=HasBar=true;
                        probe.Observe(seen,hash);
                        if(probe.Ready)
                        {
                            live=probe;
                            probes.Clear();
                            advanced=false;
                            idle.Restart();
                            return seen;
                        }
                        if(!first)break;
                    }
                    if(!readable)
                    {
                        probe.Reset();
                        if(first)probes.Remove(probe);
                    }
                }
                if(!valid)throw new InvalidOperationException("没有读到本人的计数栏。请检查不透明度，或使用普通模式。");
                return new List<Chest>();
            }

            internal List<Chest> Read(Func<bool> stop,RewardProbe probe=null)
            {
                if(live==null)return Probe(stop);
                uint hash;
                List<Chest> current=null;
                try
                {
                    current=Frame(live,stop,out hash,probe);
                    if(current==null)
                    {
                        Thread.Sleep(200);
                        current=Frame(live,stop,out hash,probe);
                    }
                }
                catch(OperationCanceledException){throw;}
                catch(Exception){Check(stop);hash=0;}
                if(current==null)
                {
                    // 取图方式失效时重新核对各来源，不能沿用旧坐标和旧的空格记录。
                    live=null;
                    return Probe(stop);
                }
                advanced=live.Observe(current,hash);
                if(advanced)idle.Restart();
                else if(idle.Elapsed.TotalSeconds>30)
                {
                    // 给其他取图方式发现新画面的机会，同时保留同一来源的空格记录。
                    var prior=live;
                    prior.RestartProof();
                    live=null;
                    return Probe(stop,prior);
                }
                return current;
            }

            // 复用点击前验证过的画面来源，在下一次检测前短暂观察开箱提示。
            // 不更新宝箱识别状态。窗口、全屏或取消状态有变时放弃取色。
            internal void ObserveReward(RewardProbe probe,Func<bool> stop)
            {
                if(probe==null || !probe.Ready || live==null)return;
                var source=live;
                var clock=Stopwatch.StartNew();
                try
                {
                    var area=Bounds(source.Window);
                    if(!probe.SameArea(new Rectangle(Difference(area,parked),area.Size)))return;
                    for(int i=0;i<12 && clock.ElapsedMilliseconds<4200;i++)
                    {
                        Thread.Sleep(i==0?650:260);
                        Check(stop);
                        if(live!=source || Bounds(source.Window)!=area)return;
                        if(probe.Grade==Quality.Unknown || clock.ElapsedMilliseconds<1650)
                        {
                            using(var frame=source.Print ? WindowFrame.Print(source.Window,area.Size,stop)
                                                        : WindowFrame.Read(source.Window,area.Size,stop))
                            {
                                Check(stop);
                                if(Bounds(source.Window)!=area || frame.Size!=area.Size)return;
                                probe.Observe(frame);
                            }
                        }
                        if(probe.Grade!=Quality.Unknown && clock.ElapsedMilliseconds>=1500 &&
                            probe.Complete(BagHistory.Read()))return;
                    }
                }
                catch(Exception) { } // 取色失败不能改变冷却、触发重试或取消隐藏。
            }

            internal ClickResult Click(Chest hit,Func<bool> stop,RewardProbe probe=null)
            {
                if(!Verified || stop() || !NoHeldKeys() || OtherFullScreen())return ClickResult.Busy;
                var source=live;
                bool changed=advanced;
                Thread.Sleep(170);
                var currentPane=Bounds(pane);
                var choices=Read(stop,probe).FindAll(c=>c.Slot==hit.Slot);
                if(live!=source || choices.Count!=1 || !choices[0].Same(hit))return ClickResult.Covered;
                if(Bounds(pane)!=currentPane)return ClickResult.Covered;
                // 新出现的宝箱可能只刷新一帧。已存在的图标仍须通过动态画面复核。
                if(!source.IsNew(hit) && (!source.Animated || (!changed && !advanced)))return ClickResult.Busy;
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
                source.Consumed(hit.Slot);
                return PostMessage(pane,0x202,IntPtr.Zero,pos) ? ClickResult.Sent : ClickResult.Uncertain;
            }
        }
    }
}

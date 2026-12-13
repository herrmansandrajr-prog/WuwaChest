using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;

namespace WuwaChest
{
    internal enum Decision { Ready, Wait, Done, NoChange }
    // 两个位置独立计时。只根据屏幕变化限流，绝不把一次点击当作到账证据。
    internal sealed class SlotState
    {
        internal bool Pending, Physical, NeedPointer;
        internal double Last, CoolUntil;
        int gone;
        public void Sent(double t,bool physical)
        {
            Last=t; Pending=true; Physical=physical; NeedPointer=false; gone=0;
        }
        public Decision Observe(double t,bool visible,bool fallback)
        {
            if(t<CoolUntil) return Decision.Wait;
            if(!Pending)
            {
                if(!visible) NeedPointer=false;
                return visible ? Decision.Ready : Decision.Wait;
            }
            if(t-Last<6) return Decision.Wait;
            if(!visible)
            {
                if(++gone<2) return Decision.Wait;
                Pending=false; CoolUntil=Last+29*60; NeedPointer=false;
                return Decision.Done;
            }
            gone=0;
            if(t-Last<18) return Decision.Wait;
            Pending=false;
            if(!Physical && fallback)
            {
                NeedPointer=true;
                return Decision.Ready;
            }
            CoolUntil=Last+29*60; NeedPointer=false;
            return Decision.NoChange;
        }
    }

    internal class Report
    {
        internal string Title, Description, Log;
        internal int Delay;
        internal bool Stop;
        internal Report(string title, string desc, int delay, string log=null, bool stop=false)
        { Title=title; Description=desc; Delay=delay; Log=log; Stop=stop; }
    }

    internal sealed class Watcher
    {
        readonly SlotState[] slots={new SlotState(),new SlotState()};
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly List<Chest> last=new List<Chest>();
        double lastAt=-100;
        public void ResetView() { lastAt=-100; }
        static string Where(int i) { return i==0 ? "下方宝箱" : "上方宝箱"; }
        public Report Step(bool pointer,Func<bool> cancelled,TappoWindow.VisualMode hidden=null)
        {
            if(TappoWindow.OtherFullScreen())
            {
                ResetView();
                return new Report("全屏期间暂缓领取","退出全屏后会自动恢复。此时不会读取画面或移动鼠标。",12);
            }
            List<Chest> seen;
            if(hidden!=null)
            {
                pointer=false;
                seen=hidden.Read(cancelled);
                if(!hidden.Verified)
                {
                    ResetView();
                    return new Report("已隐藏，等待画面刷新","已读到计数栏，确认了 "+hidden.Samples+
                        "/3 张不同画面。等待期间不点击，剩余 "+hidden.Remaining+" 秒。",3);
                }
            }
            else
            {
                var areas=TappoWindow.Areas();
                if(areas.Count==0)
                {
                    ResetView();
                    return new Report("等待桌宠","请启动 D 盘的 Wuwa Tappo，让自己的桌宠显示在桌面上。",12);
                }
                seen=TappoWindow.Search(areas);
            }
            double t=clock.Elapsed.TotalSeconds;
            if(cancelled()) return null;
            var previous=last.ToArray();
            double elapsed=t-lastAt;
            last.Clear(); last.AddRange(seen); lastAt=t;
            string log=null;
            bool busy=false, waiting=false, needMouse=false;
            for(int i=0;i<2;i++)
            {
                SlotState s=slots[i];
                if(hidden!=null)s.NeedPointer=false;
                var list=seen.FindAll(c=>c.Slot==i);
                Decision choice=s.Observe(t,list.Count!=0,pointer);
                if(choice==Decision.Done) log=Where(i)+"按钮已消失，本位置进入冷却。";
                if(choice==Decision.NoChange) log=Where(i)+"仍在，未确认领取。本位置已暂停重试 29 分钟。";
                if(choice==Decision.NoChange && hidden!=null)
                    return new Report("后台领取未确认","点击后图标仍在。请核对背包，助手已暂停。",0,log,true);
                if(choice!=Decision.Ready) { waiting|=s.Pending; continue; }
                if(list.Count!=1) return new Report("发现多个候选位置","为避免误点，本轮跳过。请只保留一个自己的桌宠。",12);
                Chest hit=list[0];
                if(elapsed<0.55 || elapsed>16 || !Array.Exists(previous,x=>x.Same(hit)))
                    return new Report("正在复核"+Where(i),"等待图标位置稳定。",1,log);
                bool physical=s.NeedPointer;
                if(physical && !pointer) {needMouse=true;continue;}
                if(cancelled()) return null;
                ClickResult result=hidden==null ? TappoWindow.Click(hit,physical,cancelled) : hidden.Click(hit,cancelled);
                if(hidden!=null && (result==ClickResult.Unavailable || result==ClickResult.Blocked))
                    return new Report("后台点击不可用","无法向桌宠输入窗格发送点击，助手已暂停。",0,"隐藏模式未使用鼠标补点。",true);
                if(result==ClickResult.Unavailable && pointer && !cancelled())
                {
                    physical=true;
                    result=TappoWindow.Click(hit,true,cancelled);
                }
                if(result==ClickResult.Unavailable) { needMouse=true; continue; }
                if(result==ClickResult.Busy) { busy=true; continue; }
                if(result==ClickResult.Covered)
                {
                    if(hidden!=null)return new Report("正在重新定位","窗口中的宝箱发生变化，已跳过本轮。",3,log);
                    return new Report("本轮已跳过","目标被遮挡或位置发生变化。请让宝箱和计数栏保持可见。",8,log);
                }
                if(result==ClickResult.Blocked)
                    return new Report("点击权限不足","请退出助手，右键 WuwaChest.exe，选择「以管理员身份运行」。",10,"Windows 拒绝了点击，助手已暂停。",true);
                if(result==ClickResult.Uncertain)
                {
                    s.Sent(t,true);
                    return new Report("点击状态不确定","请核对桌宠状态，助手已暂停，避免重复操作。",10,"点击状态不确定，已暂停。",true);
                }
                // 隐藏期间发出的点击，即使随后切回普通模式，也禁止鼠标补点。
                s.Sent(clock.Elapsed.TotalSeconds,physical || hidden!=null);
                return new Report("正在检查按钮变化","已发出一次点击，等待桌宠界面更新。",7,
                    Where(i)+(physical ? "已在空闲时点击。" : "已发送后台点击。"));
            }
            if(waiting) return new Report("正在检查按钮变化",hidden==null && pointer ?
                "等待桌宠更新。后台点击未生效时，最多补试一次空闲点击。" :
                "等待桌宠更新，不使用鼠标补点。",4,log);
            if(needMouse) return new Report("等待可用的点击方式","当前窗口不支持后台点击。可勾选下方的兼容选项。",12,log);
            if(busy) return new Report("已找到宝箱",hidden==null ? "等键鼠空闲 2 秒后再试。" : "正在等待画面更新或按键释放。",3,log);
            if(seen.Count>0) return new Report("避免重复领取","这个位置刚刚尝试过。冷却期间仍会检查另一个位置。",12,log);
            if(hidden!=null)return new Report("桌宠已隐藏","已读取到更新中的计数栏画面。每 12 秒检查一次，仅后台点击。",12,log);
            return new Report("等待可领宝箱","每 12 秒检查一次。请保持宝箱区域和自己的计数栏可见。",12,log);
        }
    }
}

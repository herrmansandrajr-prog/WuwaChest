using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace WuwaChest
{
    // 每个位置独立观察。按钮消失只用于控制点击频率，不作为到账证据。
    internal sealed class SlotState
    {
        internal string Status = "待检查";
        internal bool Pending, UseMouse, Ready;
        internal double RetryAt, SentAt;
        internal int Attempts;
        internal Chest Hit;
        double lastSeen=-100, firstGone=-100, firstSeen=-100;
        bool present;
        public void ResetView() { present=false; firstGone=firstSeen=lastSeen=-100; Ready=false; }
        public void Sent(double now, bool pointer)
        {
            Pending=true; Attempts++; SentAt=now; firstGone=-100;
            UseMouse=pointer; Ready=false; Status="已点击，待复核";
        }
        public void Observe(List<Chest> hits, double now, bool allowMouse, Action<string> log)
        {
            Ready=false;
            if (hits.Count>1)
            {
                ResetView();Status="位置不明确";return;
            }
            if(hits.Count==0)
            {
                present=false;
                if(firstGone<0) firstGone=now;
                if(Pending && now-SentAt>=3 && now-firstGone>=0.8)
                {
                    Pending=false;
                    // 动画、遮挡及缩放变化都可能使按钮短暂消失，恢复后需重新复核。
                    RetryAt=Math.Max(RetryAt,SentAt+8);
                    log("图标已消失，继续检查另一格。");
                }
                if(!Pending && now-firstGone>=18)
                { Attempts=0; UseMouse=false; RetryAt=0; }
                Status=Pending?"复核中":Attempts>0?"图标已消失":"未见可领图标";
                return;
            }
            firstGone=-100;
            Chest found=hits[0];
            if(!present || !Hit.Same(found) || now-lastSeen>16)
                firstSeen=now;
            present=true; lastSeen=now; Hit=found;
            bool stable=now-firstSeen>=0.6;
            if(Pending)
            {
                if(now-SentAt<8 || !stable) {Status="等待界面更新";return;}
                Pending=false;
                UseMouse=allowMouse && !UseMouse;
                if(Attempts==1 && UseMouse)
                {
                    RetryAt=now;
                    log("仍可见，等待空闲时补点。");
                }
                else
                {
                    // 点击未生效时退避。另一格始终可以独立领取。
                    RetryAt=now+(Attempts<=2 ? 20 : Attempts==3 ? 60 : 180);
                    log("仍可见，稍后重新检查。");
                }
            }
            if(!stable) { Status="复核位置";return; }
            if(now<RetryAt) { Status="等待重试 "+(int)Math.Ceiling(RetryAt-now)+" 秒";return; }
            if(!allowMouse) UseMouse=false;
            if(Attempts>0 && allowMouse && !UseMouse && now-SentAt>=8 && Attempts==1)
                UseMouse=true;
            Ready=true; Status="可领取";
        }
    }

    internal class Report
    {
        internal string Title,Description,Upper,Lower;
        internal List<string> Events=new List<string>();
        internal int Delay;
        internal bool Stop;
        internal Report(string title,string desc,int delay,string log=null,bool stop=false)
        {
            Title=title;Description=desc;Delay=delay;Stop=stop;
            if(log!=null) Events.Add(log);
        }
    }

    internal sealed class Watcher
    {
        readonly SlotState[] slots={new SlotState(),new SlotState()};
        readonly Stopwatch clock=Stopwatch.StartNew();
        int next=1;
        double lastClick=-100, followUntil=-100;
        public void ResetView() { foreach(var slot in slots)slot.ResetView(); }
        static string Name(int slot) { return slot==0 ? "下方" : "上方"; }
        public Report Step(bool pointer,Func<bool> cancelled)
        {
            if(cancelled())return null;
            if(TappoWindow.OtherFullScreen())
            {
                ResetView();
                return new Report("全屏期间暂缓领取","退出全屏后会自动恢复。",10);
            }
            var areas=TappoWindow.Areas();
            if(areas.Count==0)
            {
                ResetView();
                return new Report("等待桌宠","请启动 D 盘的 Wuwa Tappo，保持桌宠和计数栏可见。",10);
            }
            var seen=TappoWindow.Search(areas);
            return ProcessFrame(seen,clock.Elapsed.TotalSeconds,pointer,cancelled,TappoWindow.Click);
        }

        // 每一帧先同时更新两格，再选择一个可点击目标。每次点击后重新定位，
        // 旧画面的坐标永远不直接用于下一次点击。测试也使用同一入口。
        internal Report ProcessFrame(List<Chest> seen,double now,bool pointer,Func<bool> cancelled,
            Func<Chest,bool,Func<bool>,ClickResult> click)
        {
            if(cancelled())return null;
            var events=new List<string>();
            for(int i=0;i<2;i++)
            {
                string label=Name(i);
                slots[i].Observe(seen.FindAll(c=>c.Slot==i),now,pointer,s=>events.Add(label+s));
            }
            bool pending=slots[0].Pending || slots[1].Pending;
            int delay=(now<followUntil || pending || seen.Count>0)?1:10;
            string title=pending?"正在复核两个位置":"等待可领宝箱";
            string desc=now<followUntil?"正在跟进另一格，等图标稳定后再点。":"每 10 秒检查上下两个位置。请保持自己的计数栏可见。";
            bool stop=false;
            if(seen.Count>0) {title="正在复核宝箱"; desc="等待图标稳定，只点击仍可领取的位置。";}
            if(now-lastClick<3) {title="等待开箱动画";desc="画面稳定后，会继续检查另一格。";}
            else
            {
                int start=next;
                for(int pass=0;pass<2;pass++)
                {
                    int index=(start+pass)%2;
                    var s=slots[index];
                    if(!s.Ready) continue;
                    if(cancelled())return null;
                    bool physical=s.UseMouse && pointer;
                    ClickResult r=click(s.Hit,physical,cancelled);
                    if(r==ClickResult.Unavailable && pointer && !physical && !cancelled())
                    {
                        physical=true;
                        r=click(s.Hit,true,cancelled);
                    }
                    if(r==ClickResult.Busy || r==ClickResult.Covered || r==ClickResult.Unavailable)
                    {
                        if(r==ClickResult.Busy) {s.Status="等键鼠空闲";desc="等键鼠空闲 2 秒后尝试领取。";}
                        if(r==ClickResult.Covered) {s.Status="被遮挡或移动";desc="请保持宝箱和计数栏可见，助手会重新定位。";}
                        if(r==ClickResult.Unavailable) {s.Status="后台点击不可用";desc="可勾选下方选项，允许空闲时点击。";}
                        title="正在等待可用位置";
                        // 一个位置被挡住或不可点击，仍需处理另一个。
                        continue;
                    }
                    if(r==ClickResult.Blocked || r==ClickResult.Uncertain)
                    {
                        bool blocked=r==ClickResult.Blocked;
                        title=blocked?"点击权限不足":"点击状态不确定";
                        desc=blocked?"先退出助手，右键 WuwaChest.exe 选择「以管理员身份运行」。":"请核对桌宠状态，助手已暂停。";
                        s.Status=title;events.Add(Name(index)+title+"，已暂停。");stop=true;break;
                    }
                    s.Sent(now,physical); lastClick=now; next=1-index; followUntil=now+30;
                    events.Add(Name(index)+"已"+(physical?"空闲点击":"发送后台点击")+"，下一步检查"+Name(next)+"。");
                    title="已点击"+Name(index)+"宝箱";
                    desc="等开箱动画结束，再复核"+Name(next)+"的图标。";
                    delay=1;break;
                }
            }
            var report=new Report(title,desc,delay,null,stop);
            report.Upper=slots[1].Status;report.Lower=slots[0].Status;
            report.Events=events;
            return report;
        }
    }
}

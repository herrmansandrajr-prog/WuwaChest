using System;
using System.Drawing;
using System.Diagnostics;
using HiddenState=WuwaChest.TappoWindow.VisualMode.Condition;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Security.Principal;

namespace WuwaChest
{
    internal sealed class PanelForm : Form
    {
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer hiddenTimer=new System.Windows.Forms.Timer {Interval=350};
        readonly Stopwatch stable=new Stopwatch();
        HiddenState hold=HiddenState.Ready;
        bool rechecking;
        readonly Watcher watcher = new Watcher();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ToolStripMenuItem pauseItem=new ToolStripMenuItem("暂停");
        readonly CheckBox allowMouse=new CheckBox();
        readonly CheckBox startAtLogin=new CheckBox();
        readonly CheckBox hidePet=new CheckBox();
        TappoWindow.VisualMode hidden;
        bool restoreFailed;
        readonly StartupShortcut startup;
        readonly SessionPanel stats;
        readonly ListBox history = new ListBox();
        Label state,desc,stamp;
        Button pause,check;
        bool paused,working;
        volatile bool closing;
        volatile int epoch;
        readonly Color ink=Color.FromArgb(31,46,58), accent=Color.FromArgb(0,108,101), dim=Color.FromArgb(78,99,110);
        static Icon ChestIcon()
        {
            using(var b=new Bitmap(32,32))
            using(Graphics g=Graphics.FromImage(b))
            {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.FillEllipse(Brushes.DarkSlateGray,0,0,32,32);
                g.FillRectangle(Brushes.Moccasin,5,10,22,14);
                g.FillRectangle(Brushes.Goldenrod,5,8,22,6);
                g.FillRectangle(Brushes.DarkSlateGray,5,14,22,2);
                g.FillRectangle(Brushes.DarkSlateGray,13,13,6,6);
                g.FillRectangle(Brushes.White,15,14,2,4);
                IntPtr h=b.GetHicon();
                try { using(var orig=Icon.FromHandle(h)) return (Icon)orig.Clone(); }
                finally{DestroyIcon(h);}
            }
        }
        Label Txt(string text,int x,int y,int w,int h,float size,Color fg,bool bold=false)
        {
            var l=new Label{Text=text,Location=new Point(x,y),Size=new Size(w,h),
                Font=new Font("Microsoft YaHei UI",size,bold ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel),
                ForeColor=fg,TextAlign=ContentAlignment.MiddleLeft};
            Controls.Add(l); return l;
        }
        Button Btn(string text,int x,int width,bool primary,EventHandler onClick)
        {
            var b=new Button{Text=text,Location=new Point(x,364),Size=new Size(width,37),FlatStyle=FlatStyle.Flat,
                ForeColor=primary?Color.White:ink,BackColor=primary?accent:Color.FromArgb(235,241,243),
                Cursor=Cursors.Hand};
            b.FlatAppearance.BorderSize=0; b.Click+=onClick; Controls.Add(b);return b;
        }
        public PanelForm() : this(false, false, new StartupShortcut()) { }
        internal PanelForm(bool fromLogin, bool noMouse, StartupShortcut shortcut)
        {
            startup=shortcut;
            SuspendLayout();
            AutoScaleMode=AutoScaleMode.Dpi;
            AutoScaleDimensions=new SizeF(96,96);
            Text="Wuwa Tappo  ·  自动领箱（奖励品质版）"; Icon=ChestIcon();
            StartPosition=FormStartPosition.CenterScreen; FormBorderStyle=FormBorderStyle.FixedSingle;
            BackColor=Color.White; ClientSize=new Size(804,426); MaximizeBox=false;
            Font=new Font("Microsoft YaHei UI",14,GraphicsUnit.Pixel);
            if(fromLogin) { ShowInTaskbar=false; WindowState=FormWindowState.Minimized; }
            bool elevated=new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            Txt("WUWA TAPPO   /   自动领箱",22,16,276,23,13,accent,true);
            stamp=Txt(elevated?"管理员模式":"普通模式",286,16,141,23,12,dim);
            stamp.TextAlign=ContentAlignment.MiddleRight;
            state=Txt("准备检测",20,45,412,40,24,ink,true);
            desc=Txt("请先显示桌宠。需要隐藏时，使用下方的隐藏选项。",22,85,406,50,14,dim);
            allowMouse.Text="后台点击无效时，允许在空闲时短暂移动鼠标";
            allowMouse.Checked=!noMouse;
            allowMouse.SetBounds(22,139,410,26); allowMouse.ForeColor=ink;
            Controls.Add(allowMouse);
            startAtLogin.SetBounds(22,171,410,26); startAtLogin.ForeColor=ink;
            startAtLogin.AutoCheck=false;
            Controls.Add(startAtLogin);
            hidePet.Text="隐藏桌宠并自动领取（实验，仅后台点击）";
            hidePet.SetBounds(22,203,410,26); hidePet.ForeColor=ink;
            hidePet.AutoCheck=false;
            hidePet.Click+=delegate {if(hidden==null)StartHidden();else ShowPet();};
            Controls.Add(hidePet);
            Txt("最近记录",22,243,106,22,13,dim,true);
            Txt("只保留本次运行记录",215,243,211,22,12,dim).TextAlign=ContentAlignment.MiddleRight;
            history.SetBounds(24,270,402,81); history.Font=new Font("Microsoft YaHei UI",12,GraphicsUnit.Pixel);
            history.BorderStyle=BorderStyle.None;history.ForeColor=ink;
            history.HorizontalScrollbar=true;history.TabStop=false; Controls.Add(history);
            RefreshStartup(!fromLogin);
            startAtLogin.Click+=delegate {SaveStartup(!startAtLogin.Checked,false);};
            allowMouse.CheckedChanged+=delegate {
                epoch++;
                if(startAtLogin.Checked) SaveStartup(true,true);
                if(!paused) Schedule(1);
            };
            pause=Btn("暂停",23,115,true,delegate{Toggle();});
            check=Btn("立即检测",150,126,false,delegate{Schedule(0);});
            Btn("收起到托盘",288,138,false,delegate{Hide();});
            stats=new SessionPanel(this,HiddenSession.LastFile);
            stats.NativeChanged+=NativeChanged;
            tray.Icon=Icon; tray.Text="Wuwa Tappo · 自动领箱";
            var menu=new ContextMenuStrip();
            menu.Items.Add("显示窗口",null,delegate {Restore();});
            menu.Items.Add("恢复桌宠",null,delegate {ShowPet();});
            pauseItem.Click+=delegate{Toggle();}; menu.Items.Add(pauseItem);
            menu.Items.Add("退出",null,delegate{Close();}); tray.ContextMenuStrip=menu;
            tray.DoubleClick+=delegate{Restore();}; tray.Visible=true;
            Resize+=delegate{ if(WindowState==FormWindowState.Minimized) Hide(); };
            timer.Tick+=delegate{Scan();};
            hiddenTimer.Tick+=delegate{MaintainHidden();};
            Shown+=delegate {
                if(fromLogin) Hide();
                Record(fromLogin ? "已随 Windows 登录启动，正在托盘运行。" : "已启动。只识别自己的宝箱，不增加键鼠计数。");
                stats.Start();
                if(!TappoWindow.VisualMode.Recover())RestoreWarning();
                else Schedule(0);
            };
            ResumeLayout(true);
        }
        void RefreshStartup(bool loadMouse)
        {
            try
            {
                bool savedMouse;
                StartupShortcut.Status status=startup.Read(out savedMouse);
                startAtLogin.Checked=status==StartupShortcut.Status.On;
                startAtLogin.Text=status==StartupShortcut.Status.OtherCopy ?
                    "开机自启动（勾选后改用当前目录的原版）" : "开机自启动（登录 Windows 后收起到托盘）";
                startAtLogin.Enabled=true;
                if(loadMouse && startAtLogin.Checked) allowMouse.Checked=savedMouse;
            }
            catch(Exception ex)
            {
                startAtLogin.Checked=false;
                startAtLogin.Enabled=false;
                startAtLogin.Text="开机自启动（读取失败，请查看最近记录）";
                Record(ex.Message);
            }
        }
        void SaveStartup(bool enable, bool mouseOnly)
        {
            try
            {
                startup.Set(enable,allowMouse.Checked,mouseOnly);
                if(!mouseOnly) Record(enable ? "已开启自启动，下次登录时在托盘运行。" : "已关闭开机自启动。");
            }
            catch(Exception ex)
            {
                Record("保存启动设置失败。");
                MessageBox.Show(this,ex.Message,"无法保存开机自启动设置",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
            RefreshStartup(false);
        }
        void Record(string line)
        {
            history.Items.Insert(0,DateTime.Now.ToString("HH:mm:ss")+"   "+line);
            if(history.Items.Count>24) history.Items.RemoveAt(24);
        }
        void Restore()
        {
            RefreshStartup(false);
            ShowInTaskbar=true;
            Show();
            WindowState=FormWindowState.Normal;
            if(!Visible)Show();
            Activate();
        }
        void Schedule(int seconds)
        {
            timer.Stop();
            if(!closing && !paused && hold==HiddenState.Ready) {timer.Interval=Math.Max(120,1000*seconds);timer.Start();}
        }
        void NativeChanged()
        {
            if(paused || closing || hidden!=null)return;
            epoch++;timer.Stop();
            check.Enabled=hidePet.Enabled=!working && !stats.NativeHidden;
            if(stats.NativeHidden)
            {
                state.Text="桌宠已隐藏，仅统计";
                desc.Text="检测到桌宠自带隐藏。按 F9 或用桌宠托盘恢复显示后，助手会继续检测宝箱。";
                tray.Text="Wuwa Tappo · 已隐藏，仅统计";
                Record("开始统计。桌宠自带隐藏期间暂停自动领取。");
            }
            else
            {
                if(!working)watcher.ResetView();
                state.Text="隐藏统计已结束";
                desc.Text="右侧保留本次结果，下一次隐藏时自动重置。";
                Record(state.Text);Schedule(0);
            }
        }
        // 全屏、输入窗暂时撤下、显示器切换都不结束本次统计，也不调用恢复位置。
        // 先取消旧一轮检测，再等待窗口连续稳定两秒。恢复前丢弃先前的图标和坐标。
        bool MaintainHidden()
        {
            var mode=hidden;
            if(mode==null || paused || closing)return false;
            HiddenState next;
            try {next=mode.Inspect(TappoWindow.OtherFullScreen(),!working);}
            catch(Exception) {next=HiddenState.Unavailable;}
            if(next==HiddenState.Gone)
            {
                SetPaused(true);
                if(restoreFailed){RestoreWarning();return true;}
                state.Text="原桌宠窗口已关闭";
                desc.Text="已结束统计。重新打开桌宠后，请点「继续」再开启隐藏。";
                tray.Text="Wuwa Tappo · 已暂停";
                Record(state.Text);return true;
            }
            if(next!=HiddenState.Ready)
            {
                stable.Reset();
                if(hold==HiddenState.Ready)
                {
                    epoch++;timer.Stop();check.Enabled=false;
                    Record("暂缓检测，保留隐藏位置和本次统计。");
                }
                if(next!=hold)
                {
                    hold=next;
                    state.Text=next==HiddenState.FullScreen?"全屏期间保持隐藏":
                        next==HiddenState.InputOff?"等待桌宠恢复输入":
                        next==HiddenState.Moving?"正在调整隐藏位置":"等待桌宠窗口响应";
                    desc.Text=next==HiddenState.Unavailable?
                        "暂时无法核实原窗口。统计继续，已停止点击。可取消勾选以恢复原位置。":
                        "继续统计按键和新增奖励。窗口恢复稳定后自动重新检测，不移动鼠标。";
                    tray.Text="Wuwa Tappo · "+state.Text;
                }
                return true;
            }
            if(hold==HiddenState.Ready)return false;
            if(!stable.IsRunning)stable.Start();
            if(working || stable.ElapsedMilliseconds<2000)return true;
            hold=HiddenState.Ready;stable.Reset();rechecking=true;
            mode.ResetFrames();watcher.ResetView();check.Enabled=true;
            state.Text="正在重新核对桌宠";
            desc.Text="本次统计已保留。确认本人计数栏、宝箱和输入位置后再继续领取。";
            tray.Text="Wuwa Tappo · 隐藏 · 正在复核";
            Record("窗口已稳定，重新核对桌宠画面。");Schedule(0);
            return true;
        }
        void StartHidden()
        {
            if(paused || working || closing || stats.NativeHidden)return;
            timer.Stop(); epoch++; watcher.ResetView();
            try
            {
                hidden=TappoWindow.VisualMode.Start();
                stats.Begin(false,LocalSample.Read());
                hidePet.Checked=true; allowMouse.Enabled=false;
                hiddenTimer.Start();
                state.Text="正在验证隐藏模式";
                desc.Text="正在核对本人计数栏。确认后会保持隐藏，定期检测宝箱。";
                tray.Text="Wuwa Tappo · 正在验证隐藏模式";
                Record(hidden.Description);
                Schedule(0);
            }
            catch(Exception ex)
            {
                SetPaused(true);
                state.Text="未能隐藏，已暂停";
                desc.Text=ex.Message; Record(ex.Message);
                tray.Text="Wuwa Tappo · 已暂停";
            }
        }
        void EndHidden()
        {
            if(hidden==null)return;
            hiddenTimer.Stop();stable.Reset();hold=HiddenState.Ready;rechecking=false;
            var mode=hidden;
            var last=LocalSample.Read();
            hidden=null; hidePet.Checked=false; allowMouse.Enabled=true;
            restoreFailed=!mode.Restore();
            stats.Finish(last);
            if(!working)watcher.ResetView();
            Record(restoreFailed ? "桌宠位置恢复失败。请从助手托盘重试。" : "已结束隐藏模式并请求恢复原位置。");
        }
        void RestoreWarning()
        {
            SetPaused(true);
            restoreFailed=true;
            state.Text="恢复桌宠失败";
            tray.Text="Wuwa Tappo · 恢复桌宠失败";
            desc.Text="请等桌宠恢复响应，再右键助手托盘图标选择「恢复桌宠」。";
            Record(desc.Text);
            if(!Visible)tray.ShowBalloonTip(5000,state.Text,desc.Text,ToolTipIcon.Warning);
        }
        void ShowPet()
        {
            if(hidden==null)
            {
                if(!TappoWindow.VisualMode.Recover()){RestoreWarning();return;}
                if(restoreFailed){restoreFailed=false; state.Text="已暂停"; desc.Text="已检查桌宠位置。点击「继续」恢复检测。";}
                return;
            }
            epoch++; timer.Stop(); EndHidden();
            if(restoreFailed){RestoreWarning();return;}
            check.Enabled=hidePet.Enabled=!working && !paused;
            state.Text="已退出隐藏模式";
            desc.Text="已恢复普通检测。请让桌宠和本人的计数栏保持可见。";
            tray.Text="Wuwa Tappo · 普通模式";
            Schedule(1);
        }
        void SetPaused(bool yes)
        {
            paused=yes; epoch++; timer.Stop();
            if(yes)EndHidden();
            stats.Pause(yes);
            hidePet.Enabled=!working && !paused;
            pause.Text=pauseItem.Text=paused?"继续":"暂停";
            check.Enabled=!working && !paused;
        }
        void Toggle()
        {
            if(paused && restoreFailed){ShowPet();if(restoreFailed)return;}
            SetPaused(!paused);
            if(restoreFailed){RestoreWarning();return;}
            state.Text=paused?"已暂停":"准备检测";
            tray.Text="Wuwa Tappo · "+state.Text;
            desc.Text=paused?"停止检测和点击。点击「继续」可恢复。":"即将重新检测宝箱。";
            Record(state.Text); if(!paused) Schedule(0);
        }
        async void Scan()
        {
            timer.Stop(); if(paused || closing) return;
            if(stats.NativeHidden || MaintainHidden())return;
            if(working) {Schedule(1);return;}
            working=true; check.Enabled=false;
            var mode=hidden;
            bool checkingBar=mode!=null && !mode.HasBar;
            hidePet.Enabled=mode!=null;
            int ticket=epoch; bool allow=mode==null && allowMouse.Checked;
            Report report;
            bool interrupted=false,switched=false;
            try
            {
                Func<bool> cancelled=()=>closing || ticket!=epoch;
                report=await Task.Run(delegate {
                    var result=watcher.Step(allow,cancelled,mode);
                    if(mode!=null && result!=null && result.Probe!=null && !cancelled())
                    {
                        var elapsed=System.Diagnostics.Stopwatch.StartNew();
                        mode.ObserveReward(result.Probe,cancelled);
                        result.Delay=Math.Max(1,result.Delay-(int)elapsed.Elapsed.TotalSeconds);
                    }
                    return result;
                });
            }
            catch(Exception ex)
            {
                switched=ex is OperationCanceledException;
                interrupted=mode!=null && (switched || ex is InvalidOperationException || ex is TimeoutException);
                report=mode==null ? new Report("本轮已跳过","无法读取桌宠界面。稍后自动重试。",15,"检测异常  "+ex.GetType().Name) :
                    new Report("隐藏检测已暂停",ex is InvalidOperationException || ex is TimeoutException ?
                        ex.Message : "无法持续读取后台画面。可改用普通模式。",0,"无法核对桌宠窗口或计数栏，已停止点击。",true);
            }
            finally { working=false; }
            if(closing || IsDisposed) return;
            if(MaintainHidden())return;
            check.Enabled=hidePet.Enabled=!paused && !stats.NativeHidden;
            if(ticket!=epoch || report==null) {watcher.ResetView();if(!stats.NativeHidden)Schedule(1);return;}
            if(mode!=null && interrupted && (rechecking || mode.HasBar || switched))
            {
                // 全屏退出后渲染可能比窗口慢。不能因一帧空白把桌宠送回游戏上方。
                if(!rechecking)Record("桌宠画面暂不可读，保留隐藏，等待重新验证。");
                rechecking=true;mode.ResetFrames();watcher.ResetView();
                state.Text="已隐藏，等待画面恢复";
                desc.Text="统计继续，已停止点击。稍后重试。若一直没有恢复，可取消勾选后重新隐藏。";
                tray.Text="Wuwa Tappo · 等待桌宠画面";
                Schedule(8);return;
            }
            if(report.Probe!=null)stats.Observe(report.Probe);
            if(mode!=null && mode.HasBar && !report.Stop)rechecking=false;
            if(checkingBar && mode.HasBar && !report.Stop)
                Record("已识别本人计数栏，静止时保持隐藏并继续检测。");
            if(report.Log!=null) Record(report.Log);
            if(report.Stop)
            {
                SetPaused(true);
                if(restoreFailed){RestoreWarning();return;}
                if(!Visible)tray.ShowBalloonTip(5000,report.Title,report.Description,ToolTipIcon.Warning);
            }
            state.Text=report.Title; desc.Text=report.Description;
            tray.Text="Wuwa Tappo · "+(hidden==null ? "" : "隐藏 · ")+report.Title+"  "+DateTime.Now.ToString("HH:mm:ss");
            if(!paused) Schedule(report.Delay);
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing=true; epoch++; timer.Stop();
            EndHidden();stats.Pause(true);
            if(restoreFailed && e.CloseReason==CloseReason.UserClosing)
                MessageBox.Show(this,"未能恢复桌宠位置。待桌宠响应后，请重新打开此版助手以恢复。","Wuwa Tappo");
            tray.Visible=false; tray.Dispose(); timer.Dispose();hiddenTimer.Dispose();
            base.OnFormClosing(e);
        }
    }
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool fromLogin=Array.IndexOf(args,StartupShortcut.LoginArg)>=0;
            bool noMouse=fromLogin && Array.IndexOf(args,StartupShortcut.NoMouseArg)>=0;
            TappoWindow.InitDpi();
            bool fresh;
            using(var mutex=new Mutex(true,@"Local\WuwaChest.OnlyInstance.106.a",out fresh))
            {
                if(!fresh)
                {
                    if(!fromLogin) MessageBox.Show("自动领箱已在运行，可从右下角托盘打开。","Wuwa Tappo");
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new PanelForm(fromLogin,noMouse,new StartupShortcut()));
            }
        }
    }
}

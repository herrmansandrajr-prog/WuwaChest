using System;
using System.Drawing;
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
        readonly Watcher watcher = new Watcher();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ToolStripMenuItem pauseItem=new ToolStripMenuItem("暂停");
        readonly CheckBox allowMouse=new CheckBox();
        readonly CheckBox startAtLogin=new CheckBox();
        readonly StartupShortcut startup;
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
            var b=new Button{Text=text,Location=new Point(x,332),Size=new Size(width,37),FlatStyle=FlatStyle.Flat,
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
            Text="Wuwa Tappo  ·  自动领箱"; Icon=ChestIcon();
            StartPosition=FormStartPosition.CenterScreen; FormBorderStyle=FormBorderStyle.FixedSingle;
            BackColor=Color.White; ClientSize=new Size(450,394); MaximizeBox=false;
            Font=new Font("Microsoft YaHei UI",14,GraphicsUnit.Pixel);
            if(fromLogin) { ShowInTaskbar=false; WindowState=FormWindowState.Minimized; }
            bool elevated=new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            Txt("WUWA TAPPO   /   自动领箱",22,16,276,23,13,accent,true);
            stamp=Txt(elevated?"管理员模式":"普通模式",286,16,141,23,12,dim);
            stamp.TextAlign=ContentAlignment.MiddleRight;
            state=Txt("准备检测",20,45,412,40,24,ink,true);
            desc=Txt("保持桌宠可见，最小化后继续运行。",22,85,406,50,14,dim);
            allowMouse.Text="后台点击无效时，允许在空闲时短暂移动鼠标";
            allowMouse.Checked=!noMouse;
            allowMouse.SetBounds(22,139,410,26); allowMouse.ForeColor=ink;
            Controls.Add(allowMouse);
            startAtLogin.SetBounds(22,171,410,26); startAtLogin.ForeColor=ink;
            startAtLogin.AutoCheck=false;
            Controls.Add(startAtLogin);
            Txt("最近记录",22,211,106,22,13,dim,true);
            Txt("只保留本次运行记录",215,211,211,22,12,dim).TextAlign=ContentAlignment.MiddleRight;
            history.SetBounds(24,238,402,81); history.Font=new Font("Microsoft YaHei UI",12,GraphicsUnit.Pixel);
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
            tray.Icon=Icon; tray.Text="Wuwa Tappo · 自动领箱";
            var menu=new ContextMenuStrip();
            menu.Items.Add("显示窗口",null,delegate {Restore();});
            pauseItem.Click+=delegate{Toggle();}; menu.Items.Add(pauseItem);
            menu.Items.Add("退出",null,delegate{Close();}); tray.ContextMenuStrip=menu;
            tray.DoubleClick+=delegate{Restore();}; tray.Visible=true;
            Resize+=delegate{ if(WindowState==FormWindowState.Minimized) Hide(); };
            timer.Tick+=delegate{Scan();};
            Shown+=delegate {
                if(fromLogin) Hide();
                Record(fromLogin ? "已随 Windows 登录启动，正在托盘运行。" : "已启动。只识别自己的宝箱，不增加键鼠计数。");
                Schedule(0);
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
            ShowInTaskbar=true; WindowState=FormWindowState.Normal; Show(); Activate();
        }
        void Schedule(int seconds)
        {
            timer.Stop();
            if(!closing && !paused) {timer.Interval=Math.Max(120,1000*seconds);timer.Start();}
        }
        void SetPaused(bool yes)
        {
            paused=yes; epoch++; timer.Stop();
            pause.Text=pauseItem.Text=paused?"继续":"暂停";
            check.Enabled=!working && !paused;
        }
        void Toggle()
        {
            SetPaused(!paused);
            state.Text=paused?"已暂停":"准备检测";
            tray.Text="Wuwa Tappo · "+state.Text;
            desc.Text=paused?"停止检测和点击。点击「继续」可恢复。":"即将重新检测宝箱。";
            Record(state.Text); if(!paused) Schedule(0);
        }
        async void Scan()
        {
            timer.Stop(); if(paused || closing) return;
            if(working) {Schedule(1);return;}
            working=true; check.Enabled=false;
            int ticket=epoch; bool allow=allowMouse.Checked;
            Report report;
            try
            {
                report=await Task.Run(()=>watcher.Step(allow,()=>closing || ticket!=epoch));
            }
            catch(Exception ex)
            {
                report=new Report("本轮已跳过","无法读取桌宠界面。稍后自动重试。",15,"检测异常  "+ex.GetType().Name);
            }
            finally { working=false; }
            if(closing || IsDisposed) return;
            check.Enabled=!paused;
            if(ticket!=epoch || report==null) {watcher.ResetView();Schedule(1);return;}
            if(report.Log!=null) Record(report.Log);
            if(report.Stop)
            {
                SetPaused(true);
                if(!Visible) {tray.ShowBalloonTip(5000,report.Title,report.Description,ToolTipIcon.Warning);Restore();}
            }
            state.Text=report.Title; desc.Text=report.Description;
            tray.Text="Wuwa Tappo · "+report.Title+"  "+DateTime.Now.ToString("HH:mm:ss");
            if(!paused) Schedule(report.Delay);
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing=true; epoch++; timer.Stop();
            tray.Visible=false; tray.Dispose(); timer.Dispose();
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

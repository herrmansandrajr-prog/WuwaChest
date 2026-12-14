using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WuwaChest
{
    internal sealed class SessionPanel : Panel
    {
        static readonly Color Accent=Color.FromArgb(0,108,101),Ink=Color.FromArgb(31,46,58),
            Dim=Color.FromArgb(78,99,110),Soft=Color.FromArgb(227,243,239),Warn=Color.FromArgb(149,84,9);
        readonly Label title,state,interval,total,keyNote,heading,empty,hint,foot,clear;
        readonly ListBox list=new ListBox();
        readonly Panel card=new Panel();
        readonly PictureBox picture=new PictureBox();
        readonly Label caption,missing;
        readonly Timer timer=new Timer();
        readonly string saveFile;
        HiddenSession session;
        RewardCatalog catalog;
        int epoch,previewId=-1,hover=-1,unknown;
        bool loading;
        sealed class Row
        {
            internal string Caption;
            internal Reward Item;
            public override string ToString(){return Caption+"  "+RewardPalette.Name(Item.Grade);}
        }
        bool busy,paused,saveError;
        internal event Action NativeChanged;
        internal bool NativeHidden {get{return session!=null && session.Native && session.Active;}}
        bool? lastVisible;

        static Label Line(Control parent,string text,int x,int y,int w,int h,float size,Color color,bool bold=false)
        {
            var label=new Label {Text=text,Bounds=new Rectangle(x,y,w,h),
                 Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel),
                 ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,UseMnemonic=false};
            parent.Controls.Add(label);return label;
        }
        internal SessionPanel(Form owner,string file)
        {
            saveFile=file;
            SuspendLayout();
            DoubleBuffered=true;
            Bounds=new Rectangle(450,0,354,426);
            BackColor=Color.FromArgb(243,248,248);
            Controls.Add(new Panel{Bounds=new Rectangle(0,0,1,426),BackColor=Color.FromArgb(224,234,234)});
            title=Line(this,"隐藏统计",22,15,170,25,15,Ink,true);
            state=Line(this,"等待隐藏",228,15,104,25,12,Accent,true);
            state.BackColor=Soft;state.TextAlign=ContentAlignment.MiddleCenter;
            interval=Line(this,"隐藏时开始，下次隐藏时重置",22,43,310,23,12,Dim);
            var meter=new Panel {BackColor=Color.White,Bounds=new Rectangle(22,76,310,102)};
            Controls.Add(meter);
            Line(meter,"按键增量",14,7,155,22,12,Dim,true);
            total=Line(meter,"—",12,25,288,45,32,Accent,true);
            keyNote=Line(meter,"按桌宠写入的本地计数统计",14,70,289,25,12,Dim);
            heading=Line(this,"新增奖励",22,187,145,25,14,Ink,true);
            hint=Line(this,"悬停预览 · 右键改品质",149,187,183,25,12,Dim);
            hint.TextAlign=ContentAlignment.MiddleRight;
            list.SetBounds(22,219,310,143);list.DrawMode=DrawMode.OwnerDrawFixed;
            list.ItemHeight=35;list.IntegralHeight=false;
            list.Resize+=delegate{list.ItemHeight=Math.Max(24,list.ClientSize.Height*35/143);};list.BorderStyle=BorderStyle.None;
            list.BackColor=Color.White;list.ForeColor=Ink;
            list.AccessibleName="隐藏期间新增奖励、品质及发现时间";
            list.Font=new Font("Microsoft YaHei UI",13,GraphicsUnit.Pixel);
            list.DrawItem+=DrawRow;
            list.MouseMove+=delegate(object sender,MouseEventArgs args)
            {
                int row=list.IndexFromPoint(args.Location);
                if(row<0 || args.X>list.ClientSize.Width-TimeWidth())HidePreview();
                else Preview(row);
            };
            list.MouseLeave+=delegate{HidePreview();};
            list.MouseWheel+=delegate{HidePreview();};
            list.SelectedIndexChanged+=delegate{if(list.Focused)Preview(list.SelectedIndex);};
            list.MouseUp+=delegate(object sender,MouseEventArgs args)
            {
                if(args.Button==MouseButtons.Right)ChooseGrade(list.IndexFromPoint(args.Location),args.Location);
            };
            list.KeyDown+=delegate(object sender,KeyEventArgs args)
            {
                if(args.KeyCode==Keys.Escape)HidePreview();
                if(list.SelectedIndex>=0 && (args.KeyCode==Keys.Apps || (args.Shift && args.KeyCode==Keys.F10)))
                {
                    Rectangle row=list.GetItemRectangle(list.SelectedIndex);
                    ChooseGrade(list.SelectedIndex,new Point(row.Left+12,row.Bottom));
                    args.Handled=true;
                }
            };
            list.LostFocus+=delegate{HidePreview();};
            Controls.Add(list);
            empty=Line(this,"隐藏后，这里会列出背包新增物品",22,219,310,143,13,Dim);
            empty.BackColor=Color.White;empty.TextAlign=ContentAlignment.MiddleCenter;
            empty.BringToFront();
            foot=Line(this,"只统计本地新增标记，重复掉落可能遗漏。",22,368,310,45,12,Dim);
            clear=Line(this,"清除",273,43,59,23,12,Accent,true);
            clear.TextAlign=ContentAlignment.MiddleRight;clear.Cursor=Cursors.Hand;
            clear.Visible=false;clear.Click+=delegate{ClearSaved();};
            clear.BringToFront();
            owner.Controls.Add(this);

            // 在主窗口内向左展开，避免预览遮挡名称、抢焦点或留在托盘之外。
            card.Visible=false;card.BackColor=Color.FromArgb(222,235,232);
            card.Bounds=new Rectangle(196,130,234,269);card.Padding=new Padding(1);
            var body=new Panel{BackColor=Color.White,Dock=DockStyle.Fill};card.Controls.Add(body);
            picture.Bounds=new Rectangle(8,6,216,218);picture.SizeMode=PictureBoxSizeMode.Zoom;
            body.Controls.Add(picture);
            missing=Line(body,"正在读取图片…",10,8,212,213,13,Dim);
            missing.TextAlign=ContentAlignment.MiddleCenter;missing.BringToFront();
            caption=Line(body,"",3,224,226,36,13,Accent,true);
            caption.TextAlign=ContentAlignment.MiddleCenter;
            owner.Controls.Add(card);card.BringToFront();
            owner.VisibleChanged+=delegate{if(!owner.Visible)HidePreview();};
            owner.Deactivate+=delegate{HidePreview();};
            timer.Interval=1500;timer.Tick+=delegate{Poll();};
            ResumeLayout(true);
        }

        internal void Start()
        {
            session=HiddenSession.Load(saveFile);
            lastVisible=TappoWindow.PetVisible();
            RefreshSummary();
            timer.Start();
        }
        internal void Pause(bool value)
        {
            paused=value;epoch++;
            if(paused){timer.Stop();Finish();}
            else {lastVisible=TappoWindow.PetVisible();timer.Start();}
        }
        internal void Begin(bool native,LocalSample baseline)
        {
            epoch++;lastVisible=null;unknown=0;
            HidePreview();
            session=HiddenSession.Begin(native,baseline);
            saveError=!RemoveSummary();
            list.Items.Clear();
            RefreshSummary();
            if(native && NativeChanged!=null)NativeChanged();
        }
        internal void Finish(LocalSample final=null)
        {
            if(session==null || !session.Active)return;
            epoch++;lastVisible=null;
            session.Finish(final??LocalSample.Read());
            saveError=!session.Save(saveFile);
            RefreshSummary();
            if(session.Native && NativeChanged!=null)NativeChanged();
        }
        bool RemoveSummary()
        {
            try {if(File.Exists(saveFile))File.Delete(saveFile);return true;}
            catch(Exception){return false;}
        }
        void ClearSaved()
        {
            if(session==null || session.Active)return;
            if(!RemoveSummary()){foot.ForeColor=Warn;foot.Text="上次汇总文件正被占用，暂时无法清除。";return;}
            HidePreview();session=null;list.Items.Clear();saveError=false;RefreshSummary();
        }
        async void Poll()
        {
            if(busy || paused || IsDisposed)return;
            busy=true;
            int ticket=epoch;
            try
            {
                bool check=session==null || !session.Active || session.Native;
                bool? before=lastVisible;
                bool? visible=check ? await Task.Run(()=>TappoWindow.PetVisible(before)) : null;
                if(ticket!=epoch || paused || IsDisposed)return;
                if(check)
                {
                    bool justHidden=lastVisible==true && visible==false;
                    if(visible.HasValue){lastVisible=visible;unknown=0;}
                    else if(++unknown>=2)lastVisible=null;
                    if(session==null || !session.Active)
                    {
                        if(justHidden)Begin(true,LocalSample.Read());
                        return;
                    }
                    if(visible==true || unknown>=2){Finish();lastVisible=visible;return;}
                }
                LocalSample sample=await Task.Run(()=>LocalSample.Read());
                if(ticket!=epoch || paused || IsDisposed)return;
                session.Update(sample);
                RefreshSummary();
            }
            finally {busy=false;}
        }

        async void LoadLabels()
        {
            if(loading || session==null || session.Rewards.Count==0 || (catalog!=null && catalog.Count>0))return;
            loading=true;
            var loaded=await Task.Run(()=>RewardCatalog.Load());
            loading=false;
            if(IsDisposed || Disposing || (catalog!=null && catalog.Count>0))return;
            catalog=loaded;
            Relabel();
        }
        string NameFor(int id){return catalog==null?"物品  #"+id:catalog.Name(id);}
        void Relabel()
        {
            if(session==null)return;
            for(int i=0;i<list.Items.Count && i<session.Rewards.Count;i++)
                ((Row)list.Items[i]).Caption=NameFor(session.Rewards[i].Id);
            list.Invalidate();
        }
        internal void Observe(RewardProbe probe)
        {
            if(session==null)return;
            session.Observe(probe);
            RefreshSummary();
        }
        void ChooseGrade(int index,Point here)
        {
            if(session==null || index<0 || index>=session.Rewards.Count)return;
            HidePreview();
            var menu=GradeMenu(session,session.Rewards[index]);
            menu.Closed+=delegate{menu.Dispose();};
            menu.Show(list,here);
        }
        ContextMenuStrip GradeMenu(HiddenSession owner,Reward item)
        {
            var menu=new ContextMenuStrip();
            foreach(Quality grade in new[]{Quality.Common,Quality.Uncommon,Quality.Rare,Quality.Epic,Quality.Unknown})
            {
                Quality choice=grade;
                var option=new ToolStripMenuItem(RewardPalette.Description(choice));
                option.Checked=choice==item.Grade;
                option.BackColor=RewardPalette.Fill(choice);option.ForeColor=Ink;
                option.Click+=delegate
                {
                    if(IsDisposed || session!=owner)return;
                    item.Grade=choice;item.Edited=true;
                    if(!owner.Active)saveError=!owner.Save(saveFile);
                    RefreshSummary();
                };
                menu.Items.Add(option);
            }
            return menu;
        }
        void ColorPreview(Reward item)
        {
            caption.BackColor=RewardPalette.Fill(item.Grade);
            caption.ForeColor=Ink;
            caption.AccessibleDescription=RewardPalette.Description(item.Grade);
        }
        internal void RefreshSummary()
        {
            var s=session;
            bool idle=s==null,live=!idle && s.Active;
            title.Text=idle?"隐藏统计":live?"本次隐藏":"上次隐藏";
            state.Text=idle?"等待隐藏":live?(s.Native?"桌宠隐藏中":"助手隐藏中"):"已结束";
            state.BackColor=live?Accent:Soft;
            state.ForeColor=live?Color.White:Accent;
            clear.Visible=!idle && !live;
            interval.Text=idle?"隐藏时开始，下次隐藏时重置":s.Start.ToString("MM/dd  HH:mm:ss")+"  —  "+
                (live?"现在":s.End.ToString(s.Start.Date==s.End.Date?"HH:mm:ss":"MM/dd HH:mm:ss"));
            total.Text=idle || !s.Increase.HasValue?"—":"+"+s.Increase.Value.ToString("N0");
            keyNote.ForeColor=idle || (s.KeyOK && !s.Partial)?Dim:Warn;
            keyNote.Text=idle?"按桌宠写入的本地计数统计":
                !s.KeyOK?(live?"计数暂不可读，正在重试":"结束时未读到计数，保留最后读数"):
                s.Partial?"仅累计已读到的增量，可能有遗漏":s.Reset?"桌宠计数已归零，按归零前后分段累计":"本地计数增量，未扣除开箱消耗";
            int n=idle?0:s.Rewards.Count;
            heading.Text=idle?"新增奖励":"新增奖励  "+n+" 项";
            list.Visible=n>0;empty.Visible=n==0;
            empty.Text=idle?"隐藏后，这里会列出背包新增物品":
                !s.BagOK?(live?"背包记录暂不可读，正在重试":"结束时未读到背包记录"):
                live?"暂未发现新增物品":"这段时间未发现新增物品";
            if(n>list.Items.Count)
            {
                HidePreview();list.BeginUpdate();
                for(int k=list.Items.Count;k<n;k++)list.Items.Add(new Row{Caption=NameFor(s.Rewards[k].Id),Item=s.Rewards[k]});
                list.EndUpdate();list.TopIndex=Math.Max(0,n-Math.Max(1,list.ClientSize.Height/list.ItemHeight));
                if(catalog==null || catalog.Count==0)LoadLabels();
            }
            if(n>0)
            {
                list.Invalidate();
                if(hover>=0 && hover<n)ColorPreview(s.Rewards[hover]);
            }
            foot.ForeColor=saveError || (!idle && (!s.BagOK || s.Gap))?Warn:Dim;
            foot.Text=saveError?"汇总无法写入本机，本次结果只保留在窗口内。":
                !idle && !s.BagOK?(live?"背包读取中断，正在重试。":"背包最后一次读取失败，列表可能不完整。"):
                !idle && s.Gap?"背包记录曾中断，只列出已确认的新增物品。":
                live && s.Native?"桌宠自带隐藏时仅统计，无法读取开箱提示。\n可右键补标奖励品质。":
                n>0?"色标沿用桌宠开箱文字颜色，灰色表示未知。\n时间为发现时间，重复掉落可能遗漏。":
                "只统计背包新增标记，重复掉落可能遗漏。\n时间为助手发现物品的时间。";
        }
        int TimeWidth(){return Math.Max(74,list.ItemHeight*23/10);}
        void DrawRow(object sender,DrawItemEventArgs e)
        {
            if(session==null || e.Index<0 || e.Index>=session.Rewards.Count || e.Index>=list.Items.Count)return;
            Rectangle r=e.Bounds;
            bool selected=e.Index==hover || (list.Focused && list.SelectedIndex==e.Index);
            using(var bg=new SolidBrush(selected?Soft:Color.White))e.Graphics.FillRectangle(bg,r);
            var item=session.Rewards[e.Index];
            int right=TimeWidth(),pad=Math.Max(5,r.Height/5);
            var flags=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|
                TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
            Rectangle badge=new Rectangle(r.Left+pad,r.Top+pad,r.Height*5/4,r.Height-2*pad);
            using(var fill=new SolidBrush(RewardPalette.Fill(item.Grade)))e.Graphics.FillRectangle(fill,badge);
            TextRenderer.DrawText(e.Graphics,RewardPalette.Name(item.Grade),state.Font,badge,Ink,flags|TextFormatFlags.HorizontalCenter);
            int name=badge.Right+pad;
            TextRenderer.DrawText(e.Graphics,((Row)list.Items[e.Index]).Caption,list.Font,
                new Rectangle(name,r.Top,Math.Max(0,r.Right-right-name),r.Height),selected?Accent:Ink,flags);
            TextRenderer.DrawText(e.Graphics,item.Time.ToString("HH:mm:ss"),hint.Font,
                new Rectangle(r.Right-right,r.Top,right-pad,r.Height),Dim,flags|TextFormatFlags.Right);
        }
        void DropPicture()
        {
            Image old=picture.Image;picture.Image=null;
            if(old!=null)old.Dispose();
        }
        void HidePreview()
        {
            if(hover<0)return;
            hover=-1;previewId++;card.Visible=false;
            DropPicture();list.Invalidate();
        }
        async void Preview(int row)
        {
            if(row==hover || session==null || row<0 || row>=session.Rewards.Count)return;
            hover=row;int token=++previewId;
            int id=session.Rewards[row].Id;
            ColorPreview(session.Rewards[row]);
            list.Invalidate();DropPicture();
            caption.Text=NameFor(id);
            missing.Text="正在读取图片…";missing.Visible=true;
            card.Visible=true;card.BringToFront();
            RewardCatalog source=catalog;
            Bitmap image=await Task.Run(delegate {
                if(source==null || source.Count==0)source=RewardCatalog.Load();
                var b=source.Picture(id);
                if(b==null)
                {
                    var fresh=RewardCatalog.Load();
                    if(fresh.Count>0){source=fresh;b=source.Picture(id);}
                }
                return b;
            });
            if(IsDisposed || Disposing || token!=previewId || row!=hover){if(image!=null)image.Dispose();return;}
            if(catalog!=source){catalog=source;Relabel();}
            caption.Text=NameFor(id);
            if(image==null)missing.Text="本机还没有这张图\n打开桌宠图鉴后再试";
            else {picture.Image=image;missing.Visible=false;}
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                epoch++;previewId++;timer.Dispose();
                DropPicture();
                if(!card.IsDisposed)card.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

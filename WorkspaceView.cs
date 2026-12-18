using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CpuWatch {
    sealed class WorkspaceView:MonitorPanel {
        readonly float scale;
        readonly Form window;
        readonly Dashboard history;
        readonly Func<Center> createCenter;
        readonly BalancePlanner planner;
        readonly Action compact,showFull;
        const int NoticesTab=3,SettingsPage=4;
        readonly Button[] tabs=new Button[4];
        readonly Button back,mini,language,hardware,optimization;
        internal readonly Button sampleMode;
        readonly string[] shortNames;
        readonly int[] normalWidths=new int[4],shortWidths=new int[4];
        int pendingCount;
        internal int Navigation {get;private set;}
        internal int ActiveTab {get{return current==SettingsPage?NoticesTab:current==3?2:current;}}
        public Action<string> ChangeLanguage=delegate{};
        readonly Label brand;
        readonly Panel body=new MonitorPanel();
        readonly Panel drawer=new MonitorPanel{BackColor=Style.Bg,Visible=false};
        readonly Control[] pages=new Control[5];
        internal AlertRules Rules;
        readonly ToolTip tips=new ToolTip();
        int current,previous=-1;
        Form inspector;
        Control focus;
        bool fromCompact;
        internal bool ShowHistory {get{return current==0&&inspector==null;}}
        internal int Current {get{return current;}}
        internal Form Inspector {get{return inspector;}}
        public Action RefreshHistory=delegate{};
        public Action OpenAnomalies=delegate{};
        int S(int x){return (int)Math.Round(scale*x);}
        public WorkspaceView(Form root,Dashboard plot,float dpi,Func<Center> factory,BalancePlanner plan,Action collapse,Action expand){
            window=root;scale=dpi;history=plot;createCenter=factory;planner=plan;
            compact=collapse;showFull=expand;
            root.Tag=this;
            BackColor=Style.Bg;MinimumSize=new Size(S(1000),S(510));
            Size=new Size(S(1260),S(802));
            brand=Ui.Brand();Controls.Add(brand);
            language=Lang.Picker(code=>ChangeLanguage(code));Controls.Add(language);
            sampleMode=Ui.Button("",delegate{});sampleMode.Name="samplingMode";Controls.Add(sampleMode);
            hardware=Ui.Button(Lang.T("Система","System"),()=>ToHardware(false));Controls.Add(hardware);
            optimization=Ui.Button(Lang.T("Оптимизация ядер","Core optimization"),()=>ToHardware(true));Controls.Add(optimization);
            string[] names={Lang.T("Мониторинг","Monitoring"),Lang.T("Аномалии","Anomalies"),Lang.T("Оборудование","Hardware"),Lang.T("Настройки","Settings")};
            shortNames=(string[])names.Clone();
            for(int i=0;i<tabs.Length;i++){
                int index=i;
                var b=tabs[i]=Ui.Button(names[i],()=>Go(index));Controls.Add(b);
                b.Name="tab"+i;b.AccessibleRole=AccessibleRole.PageTab;
                b.AccessibleName=names[i];tips.SetToolTip(b,names[i]+"   Ctrl+"+(i+1));
                normalWidths[i]=TextRenderer.MeasureText(names[i]+(i==1?" (99+)":""),b.Font).Width+S(16);
                shortWidths[i]=TextRenderer.MeasureText(shortNames[i]+(i==1?" !":""),b.Font).Width+S(12);
            }
            back=Ui.Button("←",Back);Controls.Add(back);
            back.AccessibleName=Lang.T("Назад","Back");
            mini=Ui.Button(Lang.T("← Кратко","← Compact"),ToCompact,true);Controls.Add(mini);
            tips.SetToolTip(back,Lang.T("Вернуться  ·  Esc","Go back  ·  Esc"));
            Controls.Add(body);body.Controls.Add(drawer);
            body.BackColor=Style.Bg;
            history.JoinWorkspace();
            pages[0]=history;body.Controls.Add(history);
            root.KeyPreview=true;root.KeyDown+=KeysPressed;
            SizeChanged+=(s,e)=>Arrange();
            Paint+=(s,e)=>{using(var pen=new Pen(Style.Line))e.Graphics.DrawLine(pen,0,S(54),Width,S(54));};
            Arrange();
        }
        public static WorkspaceView Find(Control c){
            for(;c!=null;c=c.Parent){
                var view=c as WorkspaceView;
                if(view!=null)return view;
                var root=c as Form;
                if(root!=null&&root.Tag is WorkspaceView)return (WorkspaceView)root.Tag;
            }
            return null;
        }
        void KeysPressed(object sender,KeyEventArgs e){
            if(!Visible)return;
            if(e.KeyCode==Keys.Escape||e.KeyData==(Keys.Alt|Keys.Left))Back();
            else if(e.Modifiers==Keys.Control&&e.KeyCode>=Keys.D1&&e.KeyCode<=Keys.D4)Go(e.KeyCode-Keys.D1);
            else if(e.Control&&!e.Alt&&e.KeyCode==Keys.Tab)Go((ActiveTab+tabs.Length+(e.Shift?-1:1))%tabs.Length);
            else return;
            e.SuppressKeyPress=true;
        }
        public void MarkAlert(int pending){
            pendingCount=pending;
            tabs[1].Tag=pending>0;StyleTabs();
        }
        bool smallHeader;
        void StyleTabs(){
            for(int i=0;i<tabs.Length;i++){
                var b=tabs[i];bool active=i==ActiveTab;
                string label=smallHeader&&!(i==NoticesTab&&Width>=S(1200))?shortNames[i]:b.AccessibleName;
                if(i==1&&pendingCount>0)label+=smallHeader?" !":" ("+(pendingCount>99?"99+":pendingCount.ToString())+")";
                b.Text=label;
                b.BackColor=active?Color.FromArgb(26,62,68):Style.Panel;
                b.ForeColor=b.Tag is bool&&(bool)b.Tag?Style.Warn:active?Style.Mint:Style.Muted;
                b.FlatAppearance.BorderColor=active?Style.Mint:Style.Line;
            }
            back.Enabled=inspector!=null||previous>=0||current!=0;
        }
        void Go(int index){
            if(index==ActiveTab){if(inspector!=null){fromCompact=false;CloseDetail();}return;}
            if(index==1){OpenAnomalies();return;}
            SelectPage(index==NoticesTab?SettingsPage:index,true);
        }
        void ToCompact(){
            fromCompact=false;
            if(CloseDetail()){Navigation++;compact();}
        }
        public void ToHistory(Signal item=null){
            if(SelectPage(0,item!=null)&&item!=null)history.Navigate(item);
        }
        public void ToHardware(bool balance){SelectPage(balance?3:2,true);}
        public Center Diagnostics(){
            return SelectPage(1,true)?(Center)pages[1]:null;
        }
        public bool CloseDetail(){
            if(inspector==null)return true;
            inspector.Close();
            return inspector==null;
        }
        public void Back(){
            if(inspector is ReportWindow&&((ReportWindow)inspector).BackToReport())return;
            if(inspector!=null){inspector.Close();return;}
            if(current==1&&((Center)pages[1]).RestoreFilter())return;
            if(previous>=0){int next=previous;previous=-1;SelectPage(next,false);}
            else if(current!=0)SelectPage(0,false);
            else ToCompact();
        }
        bool SelectPage(int index,bool remember){
            fromCompact=false;
            if(!CloseDetail())return false;
            Navigation++;
            showFull();
            if(index!=current){
                previous=remember?current:-1;
                if(current==1)((Center)pages[current]).RestoreFilter();
                pages[current].Hide();
                current=index;
            }
            if(pages[index]==null||pages[index].IsDisposed){
                Form view=index==SettingsPage?(Form)new NotificationPage(Rules,scale):index==1?(Form)createCenter():
                    index==2?(Form)new SystemView():new BalanceWindow(planner);
                pages[index]=view;
                if(index==2)foreach(var button in view.Controls.OfType<Button>())
                    if(button.Text==Lang.T("Закрыть","Close"))button.Visible=false;
                Mount(view,body);
            }
            if(index==0){body.AutoScroll=false;body.AutoScrollPosition=Point.Empty;}
            Arrange();pages[index].Show();pages[index].BringToFront();
            if(current==0)RefreshHistory();
            return true;
        }
        void Mount(Form view,Panel host){
            view.TopLevel=false;view.ShowInTaskbar=false;
            // Once embedded, Fit owns both dimensions, including the minimum for scrolling.
            view.MinimumSize=Size.Empty;view.MaximumSize=Size.Empty;view.FormBorderStyle=FormBorderStyle.None;
            view.AutoScroll=false;view.StartPosition=FormStartPosition.Manual;
            view.BackColor=Style.Bg;
            foreach(var name in view.Controls.OfType<Label>().Where(l=>l.Text=="CPU WATCH"))
                name.Visible=false;
            host.Controls.Add(view);
            if(view is BalanceWindow||view is FreezeWindow||view is HandleReview){
                var heading=view.Controls.OfType<Label>().FirstOrDefault(l=>l.Text!="CPU WATCH"&&l.Top<S(22));
                if(heading!=null){heading.Width+=heading.Left-S(18);heading.Left=S(18);}
            }
        }
        public void Process(Archive db,Instance item){
            ShowDetail(new HandleReview(db,item,planner));
        }
        public void ShowDetail(Form view){
            bool mini=!Visible;
            fromCompact=false;
            if(!CloseDetail()){view.Dispose();return;}
            if(mini)showFull();
            fromCompact=mini;
            focus=window.ActiveControl;
            while(focus is ContainerControl&&((ContainerControl)focus).ActiveControl!=null)
                focus=((ContainerControl)focus).ActiveControl;
            inspector=view;
            Navigation++;
            Mount(view,drawer);
            view.FormClosed+=(s,e)=>{
                if(IsDisposed||Disposing||view!=inspector)return;
                inspector=null;Navigation++;drawer.Hide();pages[current].Enabled=true;
                pages[current].Show();
                bool restore=fromCompact;fromCompact=false;
                Arrange();
                if(restore)compact();
                else{
                    if(focus!=null&&focus.CanFocus)focus.Focus();
                    if(current==0)RefreshHistory();
                }
            };
            pages[current].Enabled=false;
            drawer.Show();drawer.BringToFront();
            Arrange();view.Show();view.SelectNextControl(null,true,true,true,false);
        }
        void Arrange(){
            if(Disposing||IsDisposed||ClientSize.Width==0||ClientSize.Height==0)return;
            int w=ClientSize.Width,h=ClientSize.Height;
            brand.SetBounds(S(18),S(7),S(170),S(40));
            language.SetBounds(S(189),S(12),S(46),S(30));
            sampleMode.SetBounds(S(241),S(12),S(108),S(30));
            mini.SetBounds(w-S(124),S(9),S(106),S(36));
            back.SetBounds(mini.Left-S(42),S(9),S(36),S(36));
            int x=S(357),gap=S(5),space=back.Left-S(10)-x-gap*(tabs.Length-1);
            smallHeader=space<normalWidths.Sum();
            shortWidths[NoticesTab]=w>=S(1200)?normalWidths[NoticesTab]:
                TextRenderer.MeasureText(shortNames[NoticesTab],tabs[NoticesTab].Font).Width+S(12);
            int[] widths=smallHeader?shortWidths:normalWidths;
            int spare=space-widths.Sum();
            for(int i=0;i<tabs.Length;i++){
                int width=widths[i]+spare*(i+1)/tabs.Length-spare*i/tabs.Length;
                tabs[i].SetBounds(x,S(9),width,S(36));x+=width+gap;
            }
            bool hw=ActiveTab==2&&inspector==null;
            hardware.Visible=optimization.Visible=hw;
            if(hw){
                hardware.SetBounds(S(18),S(60),S(155),S(31));
                optimization.SetBounds(S(180),S(60),S(230),S(31));
                hardware.ForeColor=current==2?Style.Mint:Style.Ink;
                optimization.ForeColor=current==3?Style.Mint:Style.Ink;
                hardware.FlatAppearance.BorderColor=current==2?Style.Mint:Style.Line;
                optimization.FlatAppearance.BorderColor=current==3?Style.Mint:Style.Line;
            }
            int top=S(hw?97:55);
            body.SetBounds(0,top,w,Math.Max(1,h-top));
            StyleTabs();
            if(current==0)history.Bounds=body.ClientRectangle;
            else Fit((Form)pages[current],body,0);
            if(inspector==null)return;
            pages[current].Hide();
            drawer.Bounds=body.ClientRectangle;drawer.BringToFront();
            Fit(inspector,drawer,0);
        }
        void Fit(Form view,Panel host,int line){
            if(view==null||view.IsDisposed)return;
            int minH=view is TaskCenter?450:view is Center?630:view is BalanceWindow?530:view is SystemView?505:
                view is FreezeWindow?495:view is HandleReview?548:view is NotificationPage?455:540;
            int minW=view is Center?1000:view is ReportWindow?914:view is HandleReview?868:866;
            host.AutoScroll=host.Height<S(minH)||host.Width-line<S(minW);
            var scroll=host.AutoScrollPosition;
            int width=Math.Max(host.ClientSize.Width-line,S(minW)),height=Math.Max(host.ClientSize.Height,S(minH));
            view.SetBounds(scroll.X+line,scroll.Y,width,height);
        }
        protected override void Dispose(bool disposing){
            if(disposing){
                window.KeyDown-=KeysPressed;tips.Dispose();
                if(window.Tag==this)window.Tag=null;
            }
            base.Dispose(disposing);
        }
    }
}

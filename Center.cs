using System.Text;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    sealed class Bars:Control {
        public Incident Group;
        public long LeftTime,RightTime,CursorTime;
        public Action<Signal> Chosen;
        int[] counts=new int[96];
        public Bars(){DoubleBuffered=true;ResizeRedraw=true;BackColor=Style.Panel;Cursor=Cursors.Hand;}
        public void Set(Incident g,long from,long to){
            Group=g;LeftTime=from;RightTime=to;
            Array.Clear(counts,0,counts.Length);
            if(g!=null)foreach(var x in g.Items)counts[Bin(x.Time)]++;
            Invalidate();
        }
        int Bin(long t){return (int)Math.Max(0,Math.Min(95,(t-LeftTime)*96/Math.Max(1,RightTime-LeftTime+1)));}
        protected override void OnMouseDown(MouseEventArgs e){
            if(Group==null||Group.Items.Count==0)return;
            long t=LeftTime+(RightTime-LeftTime)*Math.Max(0,Math.Min(Width-24,e.X-12))/Math.Max(1,Width-24);
            Chosen(Group.Items.OrderBy(x=>Math.Abs(x.Time-t)).First());
        }
        protected override void OnPaint(PaintEventArgs e){
            if(Group==null||Group.Items.Count==0)return;
            var g=e.Graphics;
            int max=Math.Max(1,counts.Max()),bottom=Height-Font.Height-9;
            if(bottom<12||Width<120)return;
            int step=Math.Max(4,Font.Height/3),levels=Math.Max(1,(bottom-7)/step);
            using(var fill=new SolidBrush(Style.PriorityColor(Group.Priority)))
            using(var dim=new SolidBrush(Color.FromArgb(32,48,66)))
            using(var baseline=new SolidBrush(Style.Line)){
                for(int i=0;i<counts.Length;i++){
                    int start=12+i*(Width-24)/counts.Length,end=12+(i+1)*(Width-24)/counts.Length;
                    int level=(int)Math.Ceiling((double)levels*counts[i]/max);
                    for(int k=0;k<levels;k++)
                        g.FillRectangle(k<level?fill:k==0?baseline:dim,start,bottom-(k+1)*step,Math.Max(1,end-start-1),step-1);
                }
                if(CursorTime>0){
                    int x=12+(int)((Bin(CursorTime)+.5)*(Width-24)/counts.Length);
                    g.DrawLine(Pens.White,x,4,x,bottom);
                }
            }
            for(int i=0;i<5;i++){
                string s=Frame.Local(LeftTime+(RightTime-LeftTime)*i/4).ToString(RightTime-LeftTime<=86400?"HH:mm":"dd MMM");
                int w=TextRenderer.MeasureText(s,Font).Width;
                TextRenderer.DrawText(g,s,Font,new Point(7+(Width-w-14)*i/4,bottom+4),Style.Muted);
            }
        }
    }
    sealed class Center:Form {
        readonly string folder;
        readonly Archive archive;
        readonly Button refresh,report,peak,related,load,restart;
        ProcessControl restartPlan;
        bool restarting;
        readonly Label status,headline,analysis,hint,when,details,caption,sub,summaryTitle,adviceTitle;
        readonly Panel summary;
        readonly Label[] totals=new Label[4];
        readonly ListBox groups,rows;
        readonly Button copyName,properties,webInfo,autoReset;
        readonly System.Windows.Forms.Timer copied=new System.Windows.Forms.Timer{Interval=1100};
        string imagePath;
        internal Action<string> CopyText=Clipboard.SetText;
        internal Action<string> OpenBrowser=url=>{
            using(Process.Start(new ProcessStartInfo(url){UseShellExecute=true})){}
        };
        readonly ToolTip priorityTip=new ToolTip{InitialDelay=350,ReshowDelay=100,AutoPopDelay=9000};
        Incident hovered;
        readonly ComboBox days,types;
        readonly TextBox search;
        readonly Bars bars;
        readonly Timeline curve;
        readonly List<string> extra=new List<string>();
        readonly List<Signal> visible=new List<Signal>();
        readonly List<Incident> filtered=new List<Incident>();
        readonly Action<Signal> navigate;
        CancellationTokenSource token;
        Evidence data;
        ContextData context;
        Incident group;
        Signal point,groupPoint;
        int generation;
        bool around,setting;

        internal Func<Evidence> SampleEvidence {get;set;}
        public bool Loaded;
        readonly AlertRules rules;
        public Center(string root,Archive db,Action<Signal> open,string query="",AlertRules rules=null){
            this.rules=rules??new AlertRules(root);
            folder=root;archive=db;navigate=open;
            Ui.Setup(this,Lang.T("CPU Watch · Центр диагностики","CPU Watch · Diagnostics"),1196,742);
            Ui.Place(this,Ui.Brand(),18,10,175,40);
            Ui.Place(this,Ui.Label(Lang.T("Центр диагностики","Diagnostics"),15,Style.Ink,true),201,10,265,40);
            days=Ui.Place(this,Ui.Choice(Lang.T("24 часа","24 hours"),Lang.T("7 дней","7 days"),Lang.T("30 дней","30 days")),645,18,122,30);
            days.SelectedIndexChanged+=(s,e)=>Reload();
            refresh=Ui.Place(this,Ui.Button(Lang.T("Обновить","Refresh"),Reload),778,13,119,36);
            Ui.Place(this,Ui.Button(Lang.T("+ Журнал","+ Log"),Import),907,13,127,36);
            Ui.Place(this,Ui.Button(Lang.T("Система","System"),()=>{
                var host=WorkspaceView.Find(this);
                if(host!=null)host.ToHardware(false);else using(var w=new SystemView())w.ShowDialog(this);
            }),1044,13,134,36);
            string[] cards={Lang.T("Сбои служб","Service failures"),Lang.T("Падения приложений","App crashes"),Lang.T("Зависания","Hangs"),Lang.T("Рост ресурсов за час","Resource growth in 1 h")};
            string[] keys={Lang.T("Службы","Services"),Lang.T("Падения","Crashes"),Lang.T("Зависания","Hangs"),Lang.T("Рост ресурсов","Resource growth")};
            for(int i=0;i<4;i++){
                int j=i;var panel=Ui.Place(this,new Panel{BackColor=Style.Panel,Cursor=Cursors.Hand},18+i*292,64,284,68);
                var color=i==0?Style.Warn:i==1?Color.FromArgb(255,139,138):i==2?Color.FromArgb(191,168,255):Style.Mint;
                var label=Ui.Place(panel,Ui.Label(cards[i],13,color,true),10,1,263,27);
                totals[i]=Ui.Place(panel,new MatrixNumber{ForeColor=color,AccessibleName=cards[i]},10,28,263,34);
                EventHandler choose=(s,e)=>{search.Clear();types.SelectedItem=keys[j];};
                panel.Click+=choose;totals[i].Click+=choose;label.Click+=choose;
            }
            types=Ui.Place(this,Ui.Choice(Lang.T("Все источники","All sources"),Lang.T("Службы","Services"),Lang.T("Падения","Crashes"),Lang.T("Зависания","Hangs"),Lang.T("Рост ресурсов","Resource growth"),Lang.T("Система","System"),Lang.T("Запуски","Starts"),Lang.T("Нагрузка","Load"),Lang.T("Отчёты WER","WER reports"),Lang.T("Предупреждения","Warnings"),Lang.T("Свои логи","Custom logs"),ActivityReview.Cycles,ActivityReview.Restarts),18,148,182,31);
            Ui.Place(this,Ui.Label(Lang.T("Поиск","Search"),9,Style.Muted),210,146,54,31);
            search=Ui.Place(this,new TextBox{BackColor=Style.Line,ForeColor=Style.Ink,BorderStyle=BorderStyle.FixedSingle,Text=query},264,149,155,30);
            Ui.Place(this,Ui.Button("×",()=>{types.SelectedIndex=0;search.Clear();}),425,146,31,30);
            search.TextChanged+=(s,e)=>Filter();types.SelectedIndexChanged+=(s,e)=>Filter();
            groups=Ui.Place(this,Box(51),18,188,438,491);groups.DrawItem+=DrawGroup;
            groups.MouseMove+=(s,e)=>{
                int index=groups.IndexFromPoint(e.Location);
                SetHover(index>=0&&index<filtered.Count?filtered[index]:null);
            };
            groups.MouseLeave+=(s,e)=>SetHover(null);
            groups.MouseWheel+=(s,e)=>SetHover(null);
            groups.MouseDown+=(s,e)=>SetHover(null);
            Disposed+=(s,e)=>priorityTip.Dispose();
            groups.SelectedIndexChanged+=(s,e)=>{if(!setting)Choose();};
            var header=Ui.Place(this,new Panel(),480,139,696,40);
            headline=Ui.Place(header,Ui.Label(Lang.T("Читаю журналы Windows…","Reading Windows logs…"),15,Style.Ink,true),0,0,596,40);
            copyName=Ui.Place(header,Ui.Button("",CopySubject),600,4,32,32);
            properties=Ui.Place(header,Ui.Button("",OpenProperties),638,4,32,32);
            webInfo=Ui.Place(header,Ui.Button("",SearchSubject),664,4,32,32);
            autoReset=Ui.Place(header,Ui.Button("",ToggleAutoReset),530,4,166,32);
            autoReset.Name="smartRestart";
            autoReset.AccessibleName=Lang.T("Автосброс для процесса","Automatic restart for process");
            priorityTip.SetToolTip(autoReset,Lang.T("Разрешить умный перезапуск для этого процесса. Автоматическое действие доступно для проверенной службы Razer с нужными правами.",
                "Allow smart restart for this process. Automatic action requires the verified Razer service and permission to restart it."));
            autoReset.Visible=false;
            copyName.AccessibleName=Lang.T("Копировать имя","Copy name");
            properties.AccessibleName=Lang.T("Свойства файла","File properties");
            webInfo.AccessibleName=Lang.T("Искать в Google","Search Google");
            webInfo.AccessibleDescription=Lang.T("Поиск по имени в браузере по умолчанию. Путь, PID и журнал не передаются.",
                "Search by name in the default browser. No path, PID or log is sent.");
            priorityTip.SetToolTip(webInfo,webInfo.AccessibleName+Environment.NewLine+webInfo.AccessibleDescription);
            priorityTip.SetToolTip(copyName,copyName.AccessibleName);
            copyName.Paint+=(s,e)=>PaintIcon(copyName,e.Graphics,true);
            properties.Paint+=(s,e)=>PaintIcon(properties,e.Graphics,false);
            webInfo.Paint+=(s,e)=>PaintInfo(e.Graphics);
            copied.Tick+=(s,e)=>{copied.Stop();copyName.Invalidate();};
            Disposed+=(s,e)=>copied.Dispose();
            header.SizeChanged+=(s,e)=>ArrangeHeader();
            headline.TextChanged+=(s,e)=>ArrangeHeader();
            copyName.Visible=properties.Visible=webInfo.Visible=false;
            ArrangeHeader();
            sub=Ui.Place(this,Ui.Label("",9,Style.Muted),481,179,696,23);
            summary=Ui.Place(this,new Panel{Name="IncidentSummary",BackColor=Style.Panel},480,207,698,103);
            summaryTitle=Ui.Place(summary,Ui.Label(Lang.T("Что происходит","What happened"),10,Style.Mint,true),12,4,141,49);
            adviceTitle=Ui.Place(summary,Ui.Label(Lang.T("Что проверить","What to check"),10,Style.Mint,true),12,55,141,44);
            analysis=Ui.Place(summary,Ui.Label("",10,Style.Ink),154,3,534,50);
            hint=Ui.Place(summary,Ui.Label("",9.5f,Style.Ink),154,55,534,45);
            analysis.Anchor=hint.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Top;
            summary.Paint+=(s,e)=>{
                using(var accent=new SolidBrush(summaryTitle.ForeColor))e.Graphics.FillRectangle(accent,0,0,3,summary.Height);
                using(var line=new Pen(Style.Line))e.Graphics.DrawLine(line,12,hint.Top-2,summary.Width-12,hint.Top-2);
            };
            summary.Visible=false;
            bars=Ui.Place(this,new Bars(),480,316,698,99);
            curve=Ui.Place(this,new Timeline(CreateDpi()){Visible=false},480,316,698,99);
            curve.Pick=t=>{if(group!=null&&group.Latest.Curve!=null){
                var v=group.Latest;
                var run=v.Review!=null&&v.Review.Before!=null&&t<v.Review.Split?v.Review.Before:v.Run;
                var chosen=new Signal{Time=t,Metric=v.Metric,Run=run,Subject=v.Subject,Pid=run==null?v.Pid:run.Pid,
                    Born=run==null?v.Born:run.Born,Type=v.Type,Note=v.Note,Source=v.Source};
                navigate(chosen);
            }};
            curve.Zoom=curve.Pick;curve.WheelZoom=(t,d)=>{};
            bars.Chosen=x=>{around=false;FillRows(x);};
            peak=Ui.Place(this,Ui.Button(Lang.T("Пик за 5 минут","Peak in 5 min"),()=>{if(Handles(point))HandleReview.ShowFor(this,archive,point.Run);else if(CanReview(point))Review(point);else{around=false;FillRows(group.Items.First(x=>x.Time==group.PeakTime));}}),480,421,155,32);
            related=Ui.Place(this,Ui.Button(Lang.T("Рядом ±2 мин","Nearby ±2 min"),()=>{
                around=!around;FillRows(around?point:groupPoint);
            }),641,421,155,32);
            restart=Ui.Place(this,Ui.Button(Lang.T("Перезапустить…","Restart…"),RestartSelected),802,421,155,32);
            restart.Name="restartProcess";
            restart.ForeColor=Style.Mint;
            restart.Paint+=(s,e)=>{
                if(restart.Enabled)return;
                var bounds=Rectangle.Inflate(restart.ClientRectangle,-1,-1);
                using(var brush=new SolidBrush(Style.Panel))e.Graphics.FillRectangle(brush,bounds);
                TextRenderer.DrawText(e.Graphics,restart.Text,restart.Font,bounds,Style.Muted,
                    TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
            };
            caption=Ui.Place(this,Ui.Label("",9,Style.Muted),961,421,217,32);
            rows=Ui.Place(this,Box(25),480,460,698,142);rows.DrawItem+=DrawRow;rows.SelectedIndexChanged+=(s,e)=>{if(!setting)SelectSignal();};
            when=Ui.Place(this,Ui.Label("",10,Style.Mint,true),481,605,694,23);
            details=Ui.Place(this,Ui.Label("",9.5f,Style.Ink),481,629,694,48);
            status=Ui.Place(this,Ui.Label(Lang.T("Локальная проверка","Local analysis"),9,Style.Muted),18,685,766,36);
            load=Ui.Place(this,Ui.Button(Lang.T("К графику","View graph"),()=>navigate(point)),798,685,170,36);
            report=Ui.Place(this,Ui.Button(Lang.T("Отчёт и ИИ","Report and AI"),ShowReport,true),974,685,204,36);
            when.TextAlign=details.TextAlign=ContentAlignment.TopLeft;
            caption.TextAlign=ContentAlignment.MiddleRight;
            AttachProcessMenu(groups,i=>filtered[i].Latest);
            AttachProcessMenu(rows,i=>visible[i]);
            this.rules.Changed+=RulesChanged;
            Disposed+=(s,e)=>this.rules.Changed-=RulesChanged;
            Disable();Shown+=(s,e)=>EnsureEvents();Disposed+=(s,e)=>{if(token!=null)token.Cancel();};
            ResumeLayout(true);
            Flex.Window(this,1196,742,true);
            if(StartPosition!=FormStartPosition.Manual)WindowMemory.Remember(this,"center");

        }
        void ArrangeHeader(){
            var area=headline.Parent.ClientSize;
            int side=Math.Max(20,area.Height*4/5),gap=Math.Max(4,side/6);
            int reserved=(webInfo.Visible?3:2)*(side+gap)+(autoReset.Visible?autoReset.Width+gap:0);
            int width=Math.Max(1,Math.Min(TextRenderer.MeasureText(headline.Text,headline.Font).Width+gap,area.Width-reserved));
            headline.SetBounds(0,0,width,area.Height);
            copyName.SetBounds(width+gap,(area.Height-side)/2,side,side);
            properties.SetBounds(copyName.Right+gap,copyName.Top,side,side);
            webInfo.SetBounds(properties.Right+gap,copyName.Top,side,side);
            autoReset.Location=new Point(area.Width-autoReset.Width,copyName.Top);
        }
        void ToggleAutoReset(){
            var target=autoReset.Tag as string;
            if(target==null)return;
            try{rules.SetSmartRestart(target,!rules.SmartRestartFor(target));}
            catch(IOException){MessageBox.Show(this,Lang.T("Не удалось сохранить правило автосброса.","Could not save the restart rule."));}
            catch(UnauthorizedAccessException){MessageBox.Show(this,Lang.T("Не удалось сохранить правило автосброса.","Could not save the restart rule."));}
        }
        void PaintInfo(Graphics g){
            int u=Math.Max(1,webInfo.Height/15),cx=webInfo.Width/2,cy=webInfo.Height/2,r=5*u;
            using(var pen=new Pen(Style.Mint,u))
            using(var ink=new SolidBrush(Style.Mint)){
                g.DrawEllipse(pen,cx-r,cy-r,2*r,2*r);
                g.FillRectangle(ink,cx-u,cy-3*u,2*u,2*u);
                g.FillRectangle(ink,cx-u,cy,2*u,3*u);
                g.FillRectangle(ink,cx-2*u,cy+2*u,4*u,u);
            }
        }
        void SearchSubject(){
            // The header stays on the group even when a nearby event is selected.
            string url=ProcessMenu.SearchUrl(group==null?null:group.Latest);
            if(url==null)return;
            try{OpenBrowser(url);}
            catch(System.ComponentModel.Win32Exception){status.Text=Lang.T("Не удалось открыть браузер по умолчанию.","Could not open the default browser.");}
        }
        void PaintIcon(Button button,Graphics g,bool copy){
            int u=Math.Max(1,button.Height/15),x=(button.Width-9*u)/2,y=(button.Height-9*u)/2;
            using(var ink=new Pen(button.Enabled?Style.Mint:Style.Muted,u)){
                if(copy&&copied.Enabled){
                    g.DrawLines(ink,new[]{new Point(x,y+4*u),new Point(x+3*u,y+7*u),new Point(x+9*u,y+u)});
                }else if(copy){
                    g.DrawRectangle(ink,x+3*u,y+3*u,5*u,6*u);
                    g.DrawLines(ink,new[]{new Point(x+u,y+6*u),new Point(x+u,y),new Point(x+6*u,y),new Point(x+6*u,y+u)});
                }else{
                    g.DrawRectangle(ink,x+u,y,7*u,9*u);
                    for(int i=2;i<=6;i+=2)g.DrawLine(ink,x+3*u,y+i*u,x+(i==6?5:6)*u,y+i*u);
                }
            }
        }
        void CopySubject(){
            if(group==null)return;
            try{CopyText(group.Latest.Subject);copied.Stop();copied.Start();copyName.Invalidate();}
            catch(System.Runtime.InteropServices.ExternalException ex){MessageBox.Show(this,ex.Message,"CPU Watch");}
        }
        void SetImage(string path){
            imagePath=path;
            properties.Enabled=path!=null;
            priorityTip.SetToolTip(properties,path==null?Lang.T("Файл недоступен или не удалось проверить процесс.","File unavailable or process identity could not be verified."):properties.AccessibleName+Environment.NewLine+path);
            // Disabled buttons do not receive mouse messages.
            priorityTip.SetToolTip(headline.Parent,path==null?priorityTip.GetToolTip(properties):"");
        }
        void OpenProperties(){
            OpenProperties(imagePath);
        }
        void OpenProperties(string path){
            if(!ProcessMenu.ShowProperties(Handle,path)){
                if(path==imagePath)SetImage(null);
                MessageBox.Show(this,Lang.T("Не удалось открыть свойства файла.","Could not open file properties."),"CPU Watch");
            }
        }
        void AttachProcessMenu(ListBox list,Func<int,Signal> at){
            var menu=ProcessMenu.CreateMenu(list);
            list.MouseDown+=(s,e)=>{
                if(e.Button!=MouseButtons.Right)return;
                int i=list.IndexFromPoint(e.Location);
                list.SelectedIndex=i;
            };
            menu.Opening+=(s,e)=>{
                while(menu.Items.Count>0)menu.Items[0].Dispose();
                int i=list.SelectedIndex;
                if(setting||i<0||i>=list.Items.Count||data==null){e.Cancel=true;return;}
                // Nearby events may belong to a different process than the group on the left.
                var selected=at(i);
                var snapshot=data;
                var info=selected==point?context:null;
                var run=selected.MeasuredRun;
                var path=ProcessMenu.DiagnosticImage(selected,info==null?null:info.Closest);
                int pid=run==null?selected.Pid:run.Pid;
                ProcessMenu.AddIdentity(menu,selected.Subject,pid,path,CopyText);
                ProcessMenu.AddCommand(menu,properties.AccessibleName,path==null?null:(Action)(()=>OpenProperties(path)));
                ProcessMenu.AddCommand(menu,Lang.T("Копировать событие","Copy event"),()=>CopyText(
                    Frame.Local(selected.Time).ToString("G")+" · "+selected.Subject+(pid>0?" · PID "+pid:"")+
                    "\r\n"+selected.Source+(selected.Id>0?" #"+selected.Id:"")+" · "+selected.Note));
                menu.Items.Add(new ToolStripSeparator());
                ProcessMenu.AddCommand(menu,run==null?Lang.T("График вокруг события","Graph around event"):Lang.T("Открыть график","View graph"),
                    archive==null||info!=null&&info.Points.Count==0?null:(Action)(()=>navigate(selected)),
                    Lang.T("Нет замеров рядом с событием.","No samples near the event."));
                ProcessMenu.AddCommand(menu,Lang.T("Handles и управление…","Handles and controls…"),
                    run==null||run.Born<=0||archive==null?null:(Action)(()=>HandleReview.ShowFor(this,archive,run)),
                    Lang.T("Не удалось установить точное время запуска процесса.","Exact process creation time unavailable."));
                ProcessMenu.AddCommand(menu,Lang.T("Отчёт и ИИ…","Report and AI…"),()=>ShowReportFor(snapshot,selected,info));
                ProcessMenu.AddRules(menu,rules,AlertRules.Key(selected));
                e.Cancel=false;
            };
            list.ContextMenuStrip=menu;
        }
        void RulesChanged(){
            if(data==null||IsDisposed)return;
            foreach(var item in data.Groups)item.ApplyRule(rules);
            data.Groups=data.Groups.OrderByDescending(x=>x.Priority).ThenByDescending(x=>x.Burst).ThenByDescending(x=>x.Latest.Time).ToList();
            Filter(group);
        }
        ListBox Box(int height){
            var box=new ListBox{BorderStyle=BorderStyle.None,BackColor=Style.Panel,ForeColor=Style.Ink,IntegralHeight=false,DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=(int)(height*CreateDpi()),Cursor=Cursors.Hand};
            // Native ListBox otherwise repaints only the newly exposed strip.
            box.ClientSizeChanged+=(s,e)=>box.Invalidate();
            return box;
        }
        float CreateDpi(){using(var g=CreateGraphics())return g.DpiX/96f;}
        static void Write(DrawItemEventArgs e,string text,int x,int y,int w,int h,Color c,bool right=false){
            TextRenderer.DrawText(e.Graphics,text,e.Font,new Rectangle(e.Bounds.Left+x,e.Bounds.Top+y,w,h),c,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|(right?TextFormatFlags.Right:TextFormatFlags.Left));
        }
        static void Background(DrawItemEventArgs e){
            bool selected=(e.State&DrawItemState.Selected)!=0;
            using(var b=new SolidBrush(selected?Color.FromArgb(32,64,80):Style.Panel))e.Graphics.FillRectangle(b,e.Bounds);
            if(selected)using(var b=new SolidBrush(Style.Mint))e.Graphics.FillRectangle(b,e.Bounds.Left,e.Bounds.Top,3,e.Bounds.Height);
            using(var p=new Pen(Style.Line))e.Graphics.DrawLine(p,0,e.Bounds.Bottom-1,e.Bounds.Width,e.Bounds.Bottom-1);
        }
        void SetHover(Incident item){
            if(item==hovered)return;
            hovered=item;
            priorityTip.SetToolTip(groups,item==null?"":item.PriorityTip());
        }
        static int DrawPriority(DrawItemEventArgs e,int priority){
            int unit=Math.Max(2,e.Bounds.Height/17),x=e.Bounds.Left+unit*3;
            int bottom=e.Bounds.Top+2+e.Bounds.Height/4+unit*3;
            using(var ink=new SolidBrush(Style.PriorityColor(priority))){
                if(priority<0)e.Graphics.FillRectangle(ink,x+unit,bottom-3*unit,5*unit,unit);
                else if(priority==0)e.Graphics.FillRectangle(ink,x+2*unit,bottom-4*unit,2*unit,2*unit);
                else using(var dim=new SolidBrush(Color.FromArgb(68,89,110))){
                    for(int i=0;i<5;i++){
                        int height=(i+1)*unit;
                        e.Graphics.FillRectangle(i<priority?ink:dim,x+i*(unit+1),bottom-height,unit,height);
                    }
                }
            }
            return 10*unit+6;
        }
        void DrawGroup(object sender,DrawItemEventArgs e){
            if(e.Index<0||e.Index>=filtered.Count)return;
            var g=filtered[e.Index];var it=g.Latest;int w=((ListBox)sender).ClientSize.Width,h=e.Bounds.Height;
            Background(e);
            int start=DrawPriority(e,g.Priority);
            Write(e,it.Subject,start,2,w-h*3/2-start-4,h/2,Style.Ink);
            Write(e,g.Items.Count.ToString("N0"),w-h*3/2,2,h*3/2-8,h/2,Style.PriorityColor(g.Priority),true);
            string tag=g.Factor==1?"":g.Factor==0?Lang.T("Откл. · ","Muted · "):"×"+g.Factor+" · ";
            Write(e,tag+it.Type+(it.Review==null?"":" · "+Style.Titles[it.Metric])+"  ·  "+it.Clock,start,h/2-2,w-start-6,h/2,Style.Muted);
        }
        void DrawRow(object sender,DrawItemEventArgs e){
            if(e.Index<0||e.Index>=visible.Count)return;
            var si=visible[e.Index];int w=((ListBox)sender).ClientSize.Width,h=e.Bounds.Height;
            // Scale the time and ID columns with the row DPI, never the window width.
            int code=7*h,description=code+3*h;
            Background(e);Write(e,si.Clock,6,0,code-8,h,Style.Ink);
            Write(e,si.Id==0?"—":si.Id.ToString(),code,0,description-code,h,Style.Muted);
            Write(e,(around?si.Subject+" · ":"")+(si.Note??"").Replace("\n","   "),description,0,Math.Max(1,w-description-8),h,Style.Ink);
        }
        void SetRestart(ProcessControl plan){
            restartPlan=plan;
            restart.Enabled=!restarting&&plan!=null&&plan.CanRestart;
            priorityTip.SetToolTip(restart,plan==null?"":plan.Label);
        }
        async void RestartSelected(){
            var plan=restartPlan;
            if(restarting||!Loaded||plan==null||!plan.CanRestart)return;
            var question=plan.Question(true)+"\n\n"+plan.Target.Name+" · PID "+plan.Target.Pid;
            if(MessageBox.Show(this,question,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2)!=DialogResult.Yes||plan!=restartPlan)return;
            restarting=true;SetRestart(null);
            try{
                string result=await Task.Run(()=>plan.Execute(true));
                if(!IsDisposed)MessageBox.Show(this,result,Text);
            }finally{
                restarting=false;
                if(!IsDisposed&&Loaded)SelectSignal();
            }
        }
        void Disable(){SetRestart(null);peak.Text=Lang.T("Пик за 5 минут","Peak in 5 min");peak.Enabled=related.Enabled=report.Enabled=load.Enabled=false;}
        static bool Handles(Signal s){return s!=null&&s.Metric==9&&s.Run!=null;}
        internal static bool CanReview(Signal s){return s!=null&&s.Type==Lang.T("Зависания","Hangs");}
        internal void Review(Signal selected){
            var window=new FreezeWindow(archive,selected.Time){Icon=Icon};
            var host=WorkspaceView.Find(this);
            if(host!=null){
                window.OpenGraph=()=>navigate(selected);
                host.ShowDetail(window);
            }else using(window)if(window.ShowDialog(this)==DialogResult.OK)navigate(selected);
        }
        int RangeDays {get{return new[]{1,7,30}[days.SelectedIndex];}}
        void Import(){
            using(var dialog=new OpenFileDialog{Title=Lang.T("Добавить журнал на время просмотра","Add a log for this session"),Filter=Lang.T("Текстовые журналы|*.log;*.txt","Text logs|*.log;*.txt"),Multiselect=true}){
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                foreach(string path in dialog.FileNames)if(!extra.Contains(path)&&extra.Count<12)extra.Add(path);
                search.Clear();types.SelectedItem=Lang.T("Свои логи","Custom logs");Reload();
            }
        }
        Signal requested;
        Action selectedNotice;
        string savedSearch;
        int savedType;
        public void RefreshEvents(){if(Loaded)Reload();}
        internal Signal Selection {get{return Loaded?point:null;}}
        void EnsureEvents(){
            if(!Loaded&&refresh.Enabled)Reload();
        }
        internal IEnumerable<Signal> Choices(bool hangs){
            if(!Loaded)return Enumerable.Empty<Signal>();
            return hangs?data.All.Where(CanReview).OrderByDescending(x=>x.Time):data.Groups.Select(x=>x.Latest);
        }
        internal bool RestoreFilter(){
            if(savedSearch==null)return false;
            var oldSearch=savedSearch;savedSearch=null;
            requested=null;selectedNotice=null;
            types.SelectedIndex=savedType;search.Text=oldSearch;
            return true;
        }
        internal void FocusAlert(Signal target,Action read=null){
            if(savedSearch==null){savedSearch=search.Text;savedType=types.SelectedIndex;}
            requested=target;selectedNotice=read;
            types.SelectedIndex=0;search.Text=target.Subject;
            if(Loaded||refresh.Enabled)Reload();
        }
        // A log may have been rotated or a new event may not yet be indexed.
        // Retain the original evidence for this view only, never substitute another PID.
        static Signal Locate(Evidence snapshot,Signal wanted){
            var item=snapshot.All.FirstOrDefault(x=>x.Key==wanted.Key&&x.Time==wanted.Time&&
                x.Record==wanted.Record&&x.Source==wanted.Source&&x.Id==wanted.Id&&x.Pid==wanted.Pid&&x.Born==wanted.Born);
            if(item!=null)return item;
            snapshot.All.Add(wanted);
            snapshot.From=Math.Min(snapshot.From,wanted.Time);
            snapshot.To=Math.Max(snapshot.To,wanted.Time);
            snapshot.Group();
            return wanted;
        }
        async void Reload(){
            generation++;SetRestart(null);
            if(token!=null)token.Cancel();
            token=new CancellationTokenSource();var cancel=token.Token;
            int range=RangeDays;
            string[] logs=extra.ToArray();
            refresh.Enabled=false;Loaded=false;status.Text=Lang.T("Читаю события и проверяю рост ресурсов…","Reading events and checking for resource growth…");
            try{
                var snapshot=await Task.Run(()=>{
                    var d=SampleEvidence!=null?SampleEvidence():Evidence.Load(folder,archive,range,cancel);
                    foreach(var path in logs){
                        cancel.ThrowIfCancellationRequested();
                        try{d.All.AddRange(ExtraLogs.Read(path,d.From,d.To));}
                        catch(Exception ex){d.Warnings.Add(ex is IOException&&ex.Message.StartsWith(Lang.T("Выберите","Select"))?ex.Message:Lang.T("Файл не удалось прочитать полностью.","Could not read the entire file."));}
                    }
                    if(logs.Length>0)d.Group();
                    return d;
                });
                if(cancel.IsCancellationRequested||IsDisposed)return;
                data=snapshot;
                var target=requested==null?null:Locate(data,requested);requested=null;
                string[] keys={Lang.T("Службы","Services"),Lang.T("Падения","Crashes"),Lang.T("Зависания","Hangs"),Lang.T("Рост ресурсов","Resource growth")};
                for(int i=0;i<4;i++)totals[i].Text=data.All.Count(x=>x.Type==keys[i]).ToString("N0");
                RulesChanged();
                if(target!=null){
                    int index=filtered.FindIndex(g=>g.Items.Contains(target));
                    if(index>=0){
                        groups.SelectedIndex=index;
                        FillRows(target);
                        if(Visible){
                            if(rows.CanFocus)rows.Focus();
                            var read=selectedNotice;selectedNotice=null;
                            if(read!=null)read();
                        }
                    }
                }
                Loaded=true;
            }catch(OperationCanceledException){}catch(Exception ex){if(!IsDisposed&&!cancel.IsCancellationRequested)status.Text=Lang.T("Ошибка чтения · ","Read error · ")+ex.Message;}
            finally{
                if(!IsDisposed&&!cancel.IsCancellationRequested){
                    refresh.Enabled=true;
                    if(Loaded&&requested!=null)Reload();
                }
            }
        }
        void Filter(Incident keep=null){
            if(data==null)return;
            SetHover(null);
            string key=types.SelectedIndex==0?"":types.Text;
            string term=search.Text.Trim();
            setting=true;groups.BeginUpdate();groups.Items.Clear();filtered.Clear();
            foreach(var g in data.Groups){
                var e=g.Latest;
                if(key!=""&&e.Type!=key)continue;
                if(term!=""&&(e.Subject+" "+e.Source+" "+e.Id+" "+e.Type+" "+e.Note).IndexOf(term,StringComparison.OrdinalIgnoreCase)<0)continue;
                filtered.Add(g);groups.Items.Add(e.Subject);
            }
            if(filtered.Count>0)groups.SelectedIndex=keep==null?0:Math.Max(0,filtered.IndexOf(keep));
            groups.EndUpdate();setting=false;
            status.Text=data.Warnings.Count>0?String.Join(" · ",data.Warnings):Lang.T("Групп   ","Groups   ")+filtered.Count+Lang.T("   /   записей   ","   /   entries   ")+filtered.Sum(g=>g.Items.Count).ToString("N0")+Lang.T("      ·      На этом ПК      ·      Обновлено ","      ·      On this PC      ·      Updated ")+Frame.Local(data.To).ToString("HH:mm:ss");
            Choose();
        }
        void Choose(){
            copied.Stop();copyName.Invalidate();
            var current=groups.SelectedIndex<0?null:filtered[groups.SelectedIndex].Latest;
            summary.Visible=current!=null;
            copyName.Visible=properties.Visible=current!=null;
            webInfo.Visible=ProcessMenu.SearchUrl(current)!=null;
            autoReset.Tag=null;autoReset.Visible=false;
            SetImage(null);
            generation++;Disable();around=false;bars.Visible=true;curve.Visible=false;point=groupPoint=null;context=null;group=null;
            if(groups.SelectedIndex<0){
                rows.Items.Clear();visible.Clear();bars.Set(null,0,1);
                headline.Text=Lang.T("Нет подходящих событий","No matching events");caption.Text=analysis.Text=hint.Text=when.Text=sub.Text="";
                ArrangeHeader();
                details.Text=types.Text==Lang.T("Запуски","Starts")?Lang.T("CPU Watch сохраняет запуски, замеченные при замерах.","CPU Watch records processes seen during sampling."):types.Text==Lang.T("Свои логи","Custom logs")?Lang.T("Нужны строки с датой вида 2026-12-12 16:30:00 и уровнем ERROR, timeout, crash или «ошибка».","Each line needs a timestamp such as 2026-12-12 16:30:00 and a level such as ERROR, timeout or crash."):Lang.T("Увеличьте период или очистите поиск.","Choose a longer period or clear the search.");
                return;
            }
            group=filtered[groups.SelectedIndex];var e=group.Latest;
            headline.Text=e.Subject;
            ArrangeHeader();
            string first=e.Curve!=null?Frame.Local(e.Curve.First().Time).ToString("dd MMM HH:mm:ss"):group.Items.Last().Clock;
            sub.Text=group.PriorityLabel+"  ·  "+e.Type+"  ·  "+first+" — "+e.Clock;
            summaryTitle.ForeColor=Style.PriorityColor(group.Priority);
            adviceTitle.Text=e.Review!=null&&e.Review.Before!=null?Lang.T("Смена PID","PID change"):Lang.T("Что проверить","What to check");
            analysis.Text=group.Summary.Description;hint.Text=group.Summary.Advice;
            summary.Invalidate();
            bars.Set(group,data.From,data.To);peak.Enabled=related.Enabled=true;
            if(e.Curve!=null){
                curve.Visible=true;bars.Visible=false;peak.Enabled=false;
                long start=e.Curve.First().Time;
                curve.BreakAt=e.Review==null?0:e.Review.Split;
                curve.LoadData(e.Curve,start,e.Time,e.Metric,curve.BreakAt);
            }
            FillRows(e);
        }
        void FillRows(Signal selected){
            if(group==null||selected==null)return;
            setting=true;visible.Clear();rows.BeginUpdate();rows.Items.Clear();
            visible.AddRange(around?data.All.Where(x=>Math.Abs(x.Time-selected.Time)<=120).OrderByDescending(x=>x.Time).ToList():group.Items);
            rows.Items.AddRange(visible.Select(x=>(object)x.Clock).ToArray());
            int index=visible.IndexOf(selected);
            if(index<0&&!around&&visible.Count>0)index=0;
            rows.SelectedIndex=index;rows.TopIndex=Math.Max(0,index-1);
            rows.EndUpdate();setting=false;
            related.Text=around?Lang.T("К группе","Back to group"):Lang.T("Рядом ±2 мин","Nearby ±2 min");
            caption.Text=(around?Lang.T("Рядом ","Nearby "):Lang.T("Всего ","Total "))+visible.Count.ToString("N0");
            SelectSignal();
        }
        async void SelectSignal(){
            SetRestart(null);
            int i=rows.SelectedIndex;
            if(i<0||i>=visible.Count){
                generation++;point=null;context=null;Disable();
                related.Enabled=around&&groupPoint!=null;
                when.Text=details.Text="";SetImage(null);bars.CursorTime=0;bars.Invalidate();
                return;
            }
            var e=visible[i];point=e;context=null;int job=++generation;
            if(!around)groupPoint=e;
            related.Enabled=true;
            peak.Text=Handles(e)?Lang.T("Handles…","Handles…"):CanReview(e)?Freeze.AnalysisTitle:Lang.T("Пик за 5 минут","Peak in 5 min");
            peak.Enabled=Handles(e)||CanReview(e)||group.Latest.Curve==null;report.Enabled=load.Enabled=false;
            // Nearby events can belong to another app. The header always describes the selected group.
            var target=around&&!group.Items.Contains(e)?group.Latest:e;
            SetImage(null);
            bars.CursorTime=e.Time;bars.Invalidate();
            when.Text=e.Clock+(around?"   ·   "+e.Subject:"")+(e.Pid>0?"   PID "+e.Pid:"")+"   ·   "+e.Source+(e.Id>0?"  #"+e.Id:"")+(e.Record>0?"  /  "+e.Record:"");
            details.Text=Lang.T("Ищу ближайшие замеры…","Finding nearby samples…");
            try{
                string path=null;bool supportsReset=false;ProcessControl action=null;
                var info=await Task.Run(()=>{
                    var dataAtTime=ContextData.Read(archive,e);
                    path=ProcessMenu.DiagnosticImage(target,target==e?dataAtTime.Closest:null);
                    if(target==e&&job==generation&&e.MeasuredRun!=null){
                        action=ProcessControl.Resolve(e.MeasuredRun);
                        if(action!=null&&!String.Equals(Path.GetFileNameWithoutExtension(action.PathName),
                            action.Target.Name,StringComparison.OrdinalIgnoreCase))action=null;
                    }
                    if(Handles(target)&&SmartRestart.RazerCandidate(target.Run)){
                        var service=target==e?action:ProcessControl.Resolve(target.Run);
                        supportsReset=service!=null&&service.SupportsSmartRestart();
                    }
                    return dataAtTime;
                });
                if(IsDisposed||job!=generation)return;
                SetRestart(action);
                autoReset.Tag=supportsReset?target.Subject:null;
                autoReset.Visible=supportsReset;
                if(supportsReset){
                    bool enabled=rules.SmartRestartFor(target.Subject);
                    autoReset.Text=(enabled?"✓  ":"□  ")+Lang.T("Автосброс","Auto-restart");
                    autoReset.ForeColor=enabled?Style.Mint:Style.Muted;
                    autoReset.FlatAppearance.BorderColor=enabled?Style.Mint:Ui.ButtonEdge;
                }
                SetImage(path);ArrangeHeader();
                context=info;details.Text=info.Summary();load.Enabled=info.Points.Count>0;
            }catch(Exception){if(IsDisposed||job!=generation)return;context=null;details.Text=Lang.T("Не удалось прочитать замеры.","Could not read samples.");}
            report.Enabled=true;
        }
        void ShowReport(){
            if(point!=null)ShowReportFor(data,point,context);
        }
        internal void ReportFor(Signal selected){
            if(Loaded&&selected!=null)ShowReportFor(data,selected,point==selected?context:null);
        }
        async void ShowReportFor(Evidence snapshot,Signal selected,ContextData info){
            var chosen=snapshot.Groups.FirstOrDefault(x=>String.Equals(x.Latest.Key,selected.Key,StringComparison.OrdinalIgnoreCase));
            if(chosen==null)return;
            var host=WorkspaceView.Find(this);
            int request=host==null?0:host.Navigation;
            if(info==null){
                try{info=await Task.Run(()=>ContextData.Read(archive,selected));}
                catch(Exception){info=null;}
            }
            if(IsDisposed||(host!=null&&host.Navigation!=request))return;
            ReportWindow.Open(this,folder,include=>LocalReport.Text(snapshot,chosen,selected,info,include));
        }
    }
}

using System;
using System.Drawing;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Reflection;

namespace CpuWatch {
    // Keep native button focus, keyboard access and the full metric in the accessible name.
    sealed class MeterButton:Button {
        readonly int metric;
        string value="—",number="",suffix="";
        bool hot;
        const TextFormatFlags Line=TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix;
        public MeterButton(int index,Action choose){
            metric=index;DoubleBuffered=true;ResizeRedraw=true;Cursor=Cursors.Hand;
            FlatStyle=FlatStyle.Flat;Font=new Font("Consolas",9.5f,FontStyle.Bold);
            Click+=(s,e)=>choose();
            SetValue("—");
        }
        public void SetValue(string reading){
            if(reading==value&&Text.Length!=0)return;
            value=reading;
            int split=value.IndexOfAny(new[]{' ','%'});
            number=split<0?value:value.Substring(0,split);
            suffix=split<0?"":value.Substring(split).Trim();
            Text=Style.Titles[metric]+Environment.NewLine+value;
            Invalidate();
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;g.Clear(hot?Color.FromArgb(33,52,72):BackColor);
            int pad=Math.Max(4,Height/11);
            var header=new Rectangle(pad,2,Width-2*pad,Height*2/5);
            string name=Style.Titles[metric];
            if(TextRenderer.MeasureText(g,name,Font,Size.Empty,Line).Width>header.Width){
                if(metric==9)name="Handles";
                if(metric==8)name="Private";
                if(metric==4)name="Shared";
            }
            TextRenderer.DrawText(g,name,Font,header,Style.Ink,Line|TextFormatFlags.EndEllipsis);
            var area=new Rectangle(pad,header.Bottom,header.Width,Height-header.Bottom-pad);
            int units=suffix.Length==0?0:TextRenderer.MeasureText(g,suffix,Font,Size.Empty,Line).Width+pad;
            int available=area.Width-units;
            if(value=="—"||available<MatrixNumber.Columns(number)*2){
                TextRenderer.DrawText(g,value,Font,area,ForeColor,Line|TextFormatFlags.EndEllipsis);
            }else{
                MatrixNumber.Draw(g,new Rectangle(area.X,area.Y,available,area.Height),number,ForeColor);
                if(units!=0)TextRenderer.DrawText(g,suffix,Font,area,Style.Muted,Line|TextFormatFlags.Right);
            }
            if(metric<2&&Tag is double)
                using(var brush=new SolidBrush(ForeColor))
                    g.FillRectangle(brush,1,Height-3,(int)((Width-2)*Math.Max(0,(double)Tag)),2);
            using(var pen=new Pen(hot||Focused?ForeColor:FlatAppearance.BorderColor))g.DrawRectangle(pen,0,0,Width-1,Height-1);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-3,-3),ForeColor,BackColor);
        }
    }
    sealed class Dashboard:Panel {
        internal const int PreferredWidth=1260;
        readonly Archive store;
        internal Archive Archive {get{return store;}}
        internal Instance FocusedRun {get{return process;}}
        readonly float scale;
        readonly Timeline chart;
        readonly MeterButton[] meters=new MeterButton[10];
        readonly Button[] ranges=new Button[6],modes=new Button[3];
        readonly Button[] resources=new Button[3];
        const int PrioritySort=15,StatusSort=16;
        int resource;
        DataGridViewColumn flag,state;
        readonly Dictionary<int,Entry> live=new Dictionary<int,Entry>();
        Dictionary<int,Incident> markers=new Dictionary<int,Incident>();
        Dictionary<Instance,Instance> matchedStarts=new Dictionary<Instance,Instance>();
        bool fresh;
        readonly Label title,detail,footer,count;
        readonly Button events,back,anomalies;
        readonly TextBox find;
        readonly ToolTip tip=new ToolTip{InitialDelay=260,AutoPopDelay=10000,ReshowDelay=80};
        readonly DataGridView grid;
        readonly ProcessRows tree;
        bool snapshot;
        public Action Collapse=delegate{};
        public void FocusProcess(Instance p){resource=0;ChangeRange(0,0);SetMode(0);find.Clear();var entry=p as Entry;if(entry!=null)metric=entry.V[1]>entry.V[0]?1:0;FocusOn(p);}
        public Action Diagnose=delegate{}, Balance=delegate{};
        public BalancePlanner Planner {get;set;}
        public void MarkAlert(bool pending){Ui.SetAlert(anomalies,pending);}
        internal bool Integrated {get;private set;}
        internal void JoinWorkspace(){
            Integrated=true;
            anomalies.Visible=false;
            foreach(var c in Controls.Cast<Control>()){
                if(c.Text=="CPU WATCH"||c.Text==Lang.T("Балансировка","Balancing")||c.Text==Lang.T("Диагностика","Diagnostics"))
                    c.Visible=false;
            }
            FitColumns();
        }
        // Native Fill can re-enter column visibility changes when crossing the
        // width breakpoint. Use one explicit budget including the scrollbar.
        void FitColumns(){
            if(grid==null||grid.Columns.Count<5||grid.IsDisposed)return;
            bool narrow=Width<S(1500);
            int free=grid.ClientSize.Width-SystemInformation.VerticalScrollBarWidth;
            int weights=0;
            for(int i=0;i<grid.Columns.Count;i++){
                var col=grid.Columns[i];
                bool show=col==flag||col==state||!narrow||mode==2||i<6||
                    (mode==0?(i==metric+2||i==14||Width>=S(1170)&&(i==9||i==11)):i>=8);
                if(mode!=2&&resource!=0&&i>=2&&i<(mode==0?4:6))show=(i-2)/(mode==0?1:2)==resource-1;
                if(col.Visible!=show)col.Visible=show;
                if(show){free-=col.MinimumWidth;weights+=(int)col.FillWeight;}
            }
            foreach(DataGridViewColumn col in grid.Columns){
                if(!col.Visible)continue;
                int weight=(int)col.FillWeight;
                int extra=(int)((long)Math.Max(0,free)*weight/weights);
                int width=col.MinimumWidth+extra;
                if(col.Width!=width)col.Width=width;
                weights-=weight;free-=extra;
            }
        }
        public void SnapshotMode(){
            snapshot=true;
            events.Visible=anomalies.Visible=false;
            foreach(var b in Controls.OfType<Button>()){
                if(b.Text==Lang.T("Скрыть в трей","Hide to tray"))b.Text=Lang.T("Закрыть","Close");
                if(b.Text==Lang.T("← Кратко","← Compact")||b.Text==Lang.T("Журнал","Log")||b.Text==Lang.T("Диагностика","Diagnostics")||b.Text==Lang.T("Балансировка","Balancing")||b.Text==TaskActions.Title||b.Text==Lang.T("К текущему времени","Back to live"))b.Visible=false;
            }
            notice=Lang.T("Архивный снимок CPU Watch","CPU Watch snapshot");
        }
        public void Navigate(Signal signal){
            resource=0;find.Clear();process=signal.MeasuredRun;tree.Reveal(process);metric=signal.Metric;
            // Starts need room for the first samples after launch. Growth graphs look back one hour.
            span=signal.Critical?2:signal.Run==null?0:1;end=signal.Time+(signal.Run==null&&!signal.Critical?300:2);
            diskNotice=signal.Critical&&signal.Metric==6;
            memoryNotice=signal.Critical&&signal.Metric==8;
            selected=signal.Time;pinned=null;pickJob++;eventSelected=true;findingSample=true;
            SetMode(0);
            RefreshPlot();PinNearest(signal.Time);
        }
        async void PinNearest(long time){
            int job=++pickJob;
            try{
                // Keep the cursor on the event. Only show a table for samples close enough
                // to also qualify as the event's snapshot in diagnostics and reports.
                long until=Math.Min(end,time+ContextData.SampleTolerance);
                var frame=await Task.Run(()=>{
                    var data=store.Plot(time-ContextData.SampleTolerance,until,0,null);
                    return data.Count==0?null:store.At(data.OrderBy(x=>Math.Abs(time-x.Time)).First().Time,true);
                });
                if(IsDisposed||job!=pickJob)return;
                findingSample=false;pinned=frame;Header();Populate();
                if(mode==0&&process!=null&&process.Born>0){
                    int index=shown.FindIndex(p=>p.Key==process.Key&&String.Equals(p.Name,process.Name,StringComparison.OrdinalIgnoreCase));
                    grid.ClearSelection();
                    if(index>=0){
                        grid.CurrentCell=grid.Rows[index].Cells[0];
                        grid.Rows[index].Selected=true;
                        if(!grid.Rows[index].Displayed)grid.FirstDisplayedScrollingRowIndex=index;
                    }
                }
            }catch(Exception ex){if(!IsDisposed&&job==pickJob){findingSample=false;Problem(ex);}}
        }
        public Action EventToggle=delegate{};
        public Action<string> Error=delegate{};
        readonly int[] widths={900,3600,21600,86400,604800,2592000};
        int span=0,metric=0,mode=0,sort=0;
        long end,selected;
        int plotJob,listJob,pickJob;
        bool descending=true,eventSelected,findingSample,diskNotice,memoryNotice;
        Instance process;
        Frame latest,pinned;
        internal CellTrends Trends=new CellTrends();
        Dictionary<string,Load> alerts=new Dictionary<string,Load>();
        List<Instance> registry=new List<Instance>(),shown=new List<Instance>();
        string warning="",notice="",changeText="";
        long Now {get{return Frame.Unix(DateTime.UtcNow);}}
        long Until {get{return end==0?Now:end;}}
        int S(int v){return (int)Math.Round(scale*v);}
        T Add<T>(T item,int x,int y,int w,int h)where T:Control{
            item.SetBounds(S(x),S(y),S(w),S(h));Controls.Add(item);return item;
        }
        Label LabelAt(int x,int y,int w,int h,string text,float size,Color color,bool strong=false){
            return Add(new Label{Text=text,Font=new Font("Consolas",size,strong?FontStyle.Bold:FontStyle.Regular),ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true},x,y,w,h);
        }
        Button Btn(int x,int y,int w,int h,string text,Action act){
            return Add(Ui.Button(text,act),x,y,w,h);
        }
        static void Active(Button b,bool on,Color c){
            bool meter=b is MeterButton;
            b.BackColor=on?Color.FromArgb(35,59,75):meter?Style.Panel:Style.Line;
            b.ForeColor=on?c:Style.Ink;b.FlatAppearance.BorderColor=on?c:meter?Style.Line:Ui.ButtonEdge;
        }
        public Dashboard(Archive db,float dpi,Action log,Action task,Action hide,AlertRules rules=null){
            store=db;scale=dpi;BackColor=Style.Bg;ForeColor=Style.Ink;Font=new Font("Consolas",9);
            Size=new Size(S(1222),S(722));
            Add(Ui.Brand(),18,10,175,40);
            title=LabelAt(201,10,216,40,Lang.T("Весь компьютер","Whole PC"),15,Style.Ink,true);
            Btn(425,13,141,36,Lang.T("Балансировка","Balancing"),()=>Balance());
            Btn(729,13,123,36,Lang.T("Диагностика","Diagnostics"),()=>Diagnose());
            anomalies=Btn(860,13,155,36,"",()=>Diagnose());
            MarkAlert(false);
            back=Btn(574,13,147,36,Lang.T("← Весь компьютер","← Whole PC"),()=>FocusOn(null));
            back.Visible=false;
            events=Btn(1023,13,181,36,Lang.T("+ Короткие запуски","+ Track short runs"),()=>EventToggle());
#if STORE
            events.Visible=false;
#endif
            tip.SetToolTip(events,Lang.T("Запросить у Windows права для записи запусков и завершений. Действует до выхода из CPU Watch.","Ask Windows for permission to record starts and exits until CPU Watch closes."));
            for(int i=0;i<10;i++){
                int j=i;
                meters[i]=Add(new MeterButton(i,()=>{metric=j;if(j<2&&resource!=0&&resource!=j+1)resource=0;StyleResources();FitColumns();if(mode==0)sort=j;else if(mode==1)sort=new[]{0,2,4,5,0,0,0,0,4,0}[j];descending=true;RefreshPlot();Populate();}),18+i*119,62,115,62);
                tip.SetToolTip(meters[i],Style.Titles[i]+" · "+Style.Help[i]);
            }
            string[] captions={Lang.T("15 мин","15 min"),Lang.T("1 час","1 hour"),Lang.T("6 часов","6 hours"),Lang.T("24 часа","24 hr"),Lang.T("7 дней","7 days"),Lang.T("30 дней","30 days")};
            for(int i=0;i<6;i++){
                int j=i;ranges[i]=Btn(18+i*96,134,92,31,captions[i],()=>ChangeRange(j,0));
            }
            Btn(608,134,97,31,Lang.T("Вчера","Yesterday"),()=>ChangeRange(3,Frame.Unix(DateTime.Today)-1));
            Btn(714,134,48,31,"◀",()=>ChangeRange(span,Math.Max(Now-Archive.Life+widths[span],Until-widths[span])));
            Btn(766,134,48,31,"▶",()=>ChangeRange(span,Until+widths[span]));
            Btn(826,134,175,31,Lang.T("Показать пик","Show peak"),()=>chart.Peak());
            Btn(1010,134,194,31,Lang.T("К текущему времени","Back to live"),()=>{resource=0;ChangeRange(0,0);SetMode(0);});
            chart=Add(new Timeline(scale),18,174,1186,156);
            chart.Pick=Pick;
            chart.WheelZoom=(t,delta)=>{
                int next=Math.Max(0,Math.Min(5,span+(delta>0?-1:1)));
                if(next==span)return;
                double ratio=(chart.To-t)/(double)Math.Max(1,chart.To-chart.From);
                long anchor=Math.Max(Now-Archive.Life+widths[next],t+(long)(ratio*widths[next]));
                ChangeRange(next,anchor);
            };
            chart.Zoom=t=>{int next=Math.Max(0,span-1);ChangeRange(next,t+widths[next]/2);Pick(t);};
            detail=LabelAt(19,332,1185,30,Lang.T("Собираю замер…","Collecting a sample…"),10,Style.Muted);
            modes[0]=Btn(18,367,98,32,Lang.T("Снимок","Snapshot"),()=>SetMode(0));
            modes[1]=Btn(121,367,128,32,Lang.T("Статистика","Statistics"),()=>SetMode(1));
            modes[2]=Btn(254,367,96,32,Lang.T("Запуски","Starts"),()=>SetMode(2));
            resources[0]=Btn(367,367,104,32,"CPU + GPU",()=>FilterResource(0));
            resources[1]=Btn(476,367,82,32,"CPU > 0",()=>FilterResource(1));
            resources[2]=Btn(563,367,82,32,"GPU > 0",()=>FilterResource(2));
            count=LabelAt(657,367,265,32,"",9,Style.Muted);
            LabelAt(928,367,113,32,Lang.T("Имя или PID","Name or PID"),9,Style.Muted);
            find=Add(new TextBox{BackColor=Style.Panel,ForeColor=Style.Ink,Font=new Font("Consolas",11),BorderStyle=BorderStyle.FixedSingle},1044,370,160,28);
            find.TextChanged+=(s,e)=>Populate();
            grid=Add(new ProcessGrid{ReadOnly=true,VirtualMode=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,RowHeadersVisible=false,BackgroundColor=Style.Panel,BorderStyle=BorderStyle.None,EnableHeadersVisualStyles=false,MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,GridColor=Style.Line,ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None,ScrollBars=ScrollBars.Vertical},18,409,1186,251);
            grid.DefaultCellStyle=new DataGridViewCellStyle{BackColor=Style.Panel,ForeColor=Style.Ink,SelectionBackColor=Color.FromArgb(39,80,92),SelectionForeColor=Style.Mint,Font=new Font("Consolas",9.5f),Padding=new Padding(4,0,4,0)};
            grid.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{BackColor=Style.Line,ForeColor=Style.Ink,SelectionBackColor=Style.Line,SelectionForeColor=Style.Ink,Font=new Font("Consolas",9)};
            grid.ColumnHeadersHeight=S(30);grid.RowTemplate.Height=S(26);
            grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(25,37,56);
            grid.CellValueNeeded+=Cell;
            grid.CellPainting+=(s,e)=>{
                if(flag!=null&&e.ColumnIndex==flag.Index&&e.RowIndex>=0&&e.RowIndex<shown.Count){
                    ProcessGrid.DrawFlag(e,Marker(shown[e.RowIndex]));return;
                }
                int j=e.ColumnIndex-2;
                if(e.RowIndex<0||e.RowIndex>=shown.Count||j<0||mode==2||j>=(mode==1?4:2))return;
                var trails=mode!=0?null:selected==0?Trends:pinned==null?null:pinned.Trends;
                LoadColors.Paint(e,Number(shown[e.RowIndex],j),mode==1?j/2:j,trails,shown[e.RowIndex]);
            };
            grid.CellToolTipTextNeeded+=(s,e)=>{
                if(e.RowIndex<0||e.RowIndex>=shown.Count||e.ColumnIndex<0)return;
                if(grid.Columns[e.ColumnIndex]==flag){
                    var mark=Marker(shown[e.RowIndex]);e.ToolTipText=mark==null?"":mark.PriorityTip();
                }else if(grid.Columns[e.ColumnIndex]==state)e.ToolTipText=state.ToolTipText;
                else if(mode==0&&(e.ColumnIndex==2||e.ColumnIndex==3))e.ToolTipText=CellTrends.Hint;
            };
            tip.SetToolTip(modes[1],Lang.T("Все запуски с замерами в интервале графика. Avg — среднее, Peak — максимум.","Every run sampled in the chart range. Avg is the mean and Peak is the highest value."));
            tip.SetToolTip(modes[2],Lang.T("События запуска и завершения за время на графике.","Start and exit events in the chart range."));
            tip.SetToolTip(resources[0],Lang.T("Все процессы, включая простаивающие.","All processes, including idle ones."));
            for(int i=1;i<=2;i++)tip.SetToolTip(resources[i],(i==1?"CPU":"GPU")+Lang.T(" выше нуля в снимке или хотя бы в одном замере периода."," above zero in this sample or at least once in the range."));
            tip.SetToolTip(modes[0],Lang.T("Все процессы в выбранный момент. Выше те, у кого больше CPU или GPU.","Processes at the selected time, ranked by CPU or GPU load."));
            tree=new ProcessRows(grid,i=>i>=0&&i<shown.Count?shown[i]:null,Populate,scale);
            ProcessMenu.Attach(grid,i=>i<shown.Count?shown[i]:null,p=>{if(mode==2)EventGraph(p);else FocusOn(p);},rules,store,()=>Planner,()=>snapshot);
            grid.CellMouseClick+=(s,e)=>{
                if(e.Button!=MouseButtons.Left)return;
                if(e.RowIndex>=0&&e.RowIndex<shown.Count){
                    var row=shown[e.RowIndex];
                    if(row is ProcessGroup){if(e.Clicks==1)tree.Toggle(row);return;}
                    if(e.ColumnIndex==14||e.ColumnIndex<0||grid.Columns[e.ColumnIndex]==flag||grid.Columns[e.ColumnIndex]==state)return;
                    if(mode==2)EventGraph(row);
                    else{
                        int col=e.ColumnIndex-2;
                        if(col>=0&&col<(mode==1?4:2))metric=mode==1?col/2:col;
                        else if(sort==-3&&mode==0){var v=((Entry)row).V;metric=v[1]>v[0]?1:0;}
                        FocusOn(row);
                    }
                }
            };
            grid.ColumnHeaderMouseClick+=(s,e)=>{
                if(e.Button!=MouseButtons.Left||e.ColumnIndex<0)return;
                int key=SortKey(grid.Columns[e.ColumnIndex]);
                if(key==PrioritySort&&sort==key&&!descending){sort=DefaultSort();descending=true;}
                else{descending=sort==key?!descending:key>=0;sort=key;}
                Populate();
            };
            grid.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter&&grid.CurrentRow!=null){e.Handled=true;var p=shown[grid.CurrentRow.Index];if(tree.Toggle(p))return;if(mode==2)EventGraph(p);else FocusOn(p);}};
            grid.CellFormatting+=(s,e)=>{
                if(e.RowIndex<0||e.RowIndex>=shown.Count)return;
                var p=shown[e.RowIndex];
                if(e.ColumnIndex>=0&&grid.Columns[e.ColumnIndex]==state){
                    e.CellStyle.ForeColor=State(p)>0?Style.Mint:Style.Muted;return;
                }
                if(mode!=2&&e.ColumnIndex>=2&&e.ColumnIndex<(mode==1?6:4))return;
                if(mode==0&&selected==0&&alerts.ContainsKey(p.Key))e.CellStyle.ForeColor=Style.Warn;
                else if(mode!=2&&process!=null&&p.Key==process.Key)e.CellStyle.ForeColor=Style.Mint;
                else if(mode==0&&e.ColumnIndex==metric+2)e.CellStyle.ForeColor=Style.Tones[metric];
            };
            footer=LabelAt(18,668,598,41,Lang.T("Замер каждые 10 с   ·   История на этом ПК за 30 дней","Every 10 s   ·   30 days of local history"),9,Style.Muted);
            Btn(625,672,102,36,Lang.T("Журнал","Log"),log);
            Btn(734,672,177,36,TaskActions.Title,task);
            Btn(918,672,128,36,Lang.T("Скрыть в трей","Hide to tray"),hide);
            Add(Ui.Button(Lang.T("← Кратко","← Compact"),()=>Collapse(),true),1053,672,151,36);
            SetMode(0);Header();Flex.History(this,scale,chart,grid,title);
            SizeChanged+=(s,e)=>FitColumns();
        }
        int SortKey(DataGridViewColumn col){return col==flag?PrioritySort:col==state?StatusSort:col.Index-2;}
        int DefaultSort(){
            if(mode==2)return 0;
            if(resource>0)return mode==0?resource-1:(resource-1)*2+1;
            return mode==0?-3:new[]{0,2,4,5,0,0,0,0,4,0}[metric];
        }
        void StyleResources(){
            for(int i=0;i<3;i++){
                resources[i].Enabled=mode!=2;
                Active(resources[i],mode!=2&&resource==i,i==2?Style.Tones[1]:Style.Mint);
            }
        }
        void FilterResource(int index){
            resource=index;sort=DefaultSort();descending=true;
            if(index!=0)metric=index-1;
            StyleResources();FitColumns();Populate();RefreshPlot();
        }
        void SetMode(int next){
            mode=next;listJob++;registry.Clear();shown.Clear();grid.RowCount=0;grid.Columns.Clear();
            string[] labels=mode==0?new[]{Lang.T("Процесс  ›","Process  ›"),"PID"}.Concat(Style.Titles).Concat(new[]{"Cores",Lang.T("≥0,85","≥0.85"),"Parent"}).ToArray():new[]{Lang.T("Процесс  ›","Process  ›"),"PID",mode==1?Lang.T("Первый замер","First seen"):Lang.T("Запуск","Start"),mode==1?Lang.T("Последний замер","Last seen"):Lang.T("Завершение","Exit"),mode==1?Lang.T("Охват","Coverage"):Lang.T("Длительность","Duration")};
            int[] sizes=mode==0?new[]{195,63,67,67,84,84,93,91,91,79,95,83,68,77,155}:new[]{285,95,218,218,172};
            if(mode==1){
                labels=new[]{Lang.T("Процесс  ›","Process  ›"),"PID","Avg CPU","Peak CPU","Avg GPU","Peak GPU","Peak RAM","Peak VRAM",Lang.T("Первый замер","First seen"),Lang.T("Последний замер","Last seen")};
                sizes=new[]{193,65,87,94,87,94,96,101,162,174};
            }else if(mode==2)sizes=new[]{310,95,247,247,211};
            for(int i=0;i<labels.Length;i++){
                if(mode==0&&i==10)labels[i]="Private";
                if(mode==0&&i==11)labels[i]="Handles";
                if(mode==0&&i==6)labels[i]="Shared";
                var col=new DataGridViewTextBoxColumn{CellTemplate=new ProcessGrid.ProcessCell(),HeaderText=labels[i],Width=S(sizes[i]),SortMode=DataGridViewColumnSortMode.Programmatic};
                if(i>0&&i!=14)col.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;
                if(mode==0&&i>=2&&i<12)col.ToolTipText=Style.Help[i-2];
                if(mode!=2&&i>=2&&i<(mode==1?6:4))LoadColors.Column(col,mode==0?i-2:(i-2)/2);
                grid.Columns.Add(col);
            }
            foreach(DataGridViewColumn col in grid.Columns){col.MinimumWidth=col.Width*3/4;col.FillWeight=col.Width;}
            grid.Columns[1].MinimumWidth=S(68);
            grid.Columns[0].MinimumWidth=S(170);
            if(mode==0){grid.Columns[14].MinimumWidth=S(120);grid.Columns[14].DisplayIndex=2;}
            flag=ProcessGrid.Flag(S(34));flag.MinimumWidth=flag.Width;flag.FillWeight=1;
            state=new DataGridViewTextBoxColumn{CellTemplate=new ProcessGrid.ProcessCell(),Name="State",
                HeaderText=Lang.T("Статус","Status"),MinimumWidth=S(101),FillWeight=50,SortMode=DataGridViewColumnSortMode.Programmatic};
            grid.Columns.Add(flag);flag.DisplayIndex=0;
            grid.Columns.Add(state);state.DisplayIndex=3;
            StyleResources();FitColumns();Header();
            sort=DefaultSort();descending=true;
            for(int i=0;i<3;i++)Active(modes[i],mode==i,Style.Mint);
            if(mode==0){Populate();if(end!=0&&selected==0)RefreshPlot();}else LoadList();
        }
        async void EventGraph(Instance ev){
            var from=Until-widths[span];var to=Until;
            try{
                var trace=registry.ToArray();int job=++pickJob;
                var matches=await Task.Run(()=>RunMatch.Link(trace,store.List(from,to)));
                if(IsDisposed||job!=pickJob||mode!=2)return;
                Instance found;matches.TryGetValue(ev,out found);
                if(found==null){detail.Text=Lang.T("Нет однозначного совпадения с замерами этого запуска.","No unambiguous sample match for this launch.");return;}
                FocusOn(found);
            }catch(Exception e){Problem(e);}
        }
        void FocusOn(Instance row){
            process=row;tree.Reveal(row);RefreshPlot();Header();grid.Invalidate();
        }
        void ChangeRange(int index,long anchor){
            span=index;end=anchor>=Now?0:anchor;selected=0;pinned=null;pickJob++;eventSelected=false;
            RefreshPlot();if(mode!=0)LoadList();else Populate();
        }
        void Header(){
            title.Text=process==null?Lang.T("Весь компьютер","Whole PC"):process.Name+"  ·  PID "+process.Pid;
            if(tip.GetToolTip(title)!=title.Text)tip.SetToolTip(title,title.Text);
            back.Visible=process!=null;
            var f=selected>0?pinned:end>0?null:latest;
            Entry row=f==null||process==null?null:f.Rows.FirstOrDefault(x=>x.Key==process.Key&&RunMatch.SameName(x,process));
            var values=process==null&&f!=null?f.V:row!=null?row.V:null;
            for(int i=0;i<10;i++){
                meters[i].Tag=i<2&&values!=null?Math.Min(1,values[i]/10000.0):0;
                meters[i].SetValue(values==null?"—":Style.Format(values[i],i));
                Active(meters[i],i==metric,Style.Tones[i]);
                meters[i].ForeColor=Style.Tones[i];
                if(i==metric)meters[i].BackColor=Color.FromArgb(Style.Tones[i].R/6+14,Style.Tones[i].G/6+22,Style.Tones[i].B/6+30);
            }
            for(int i=0;i<6;i++)Active(ranges[i],i==span,Style.Mint);
            long until=Until;
            string period=Frame.Local(until-widths[span]+1).ToString("dd MMM HH:mm")+" – "+Frame.Local(until).ToString("dd MMM HH:mm");
            string when=f==null?Lang.T("Выбери точку на графике","Select a point on the graph"):(selected!=0?Lang.T("Выбрано  ","Selected  "):Lang.T("Сейчас  ","Live  "))+Frame.Local(f.T).ToString("dd MMM HH:mm:ss");
            detail.Text=period+"    /    "+when+"    /    "+(values==null&&process!=null?Lang.T("Нет замера процесса в этой точке","No process sample at this point"):Lang.T("Щелчок — процессы в этот момент, двойной — приблизить","Click for processes, double-click to zoom"));
            if(eventSelected){
                string sample=findingSample?Lang.T("Ищу замер…","Finding sample…"):f==null?
                    Lang.T("Нет замера в пределах ±15 с. Выберите точку вручную.","No sample within ±15 s. Select a point manually."):
                    Lang.T("Замер ПК  ","PC sample  ")+Frame.Local(f.T).ToString("HH:mm:ss")+
                    (values==null&&process!=null?Lang.T("   ·   Нет замера процесса","   ·   No process sample"):"");
                detail.Text=period+"    /    "+Lang.T("Событие  ","Event  ")+Frame.Local(selected).ToString("HH:mm:ss")+"    /    "+sample;
                if(memoryNotice&&metric==8&&values!=null)detail.Text+="   ·   "+Lang.T("Сигнал по Commit, график по Private RAM","Commit alert, Private RAM chart");
                if(diskNotice&&metric==6&&values!=null)detail.Text+="   ·   "+Lang.T("График Write включает сеть и устройства","Write chart includes network and device I/O");
            }
            if(mode!=0)detail.Text=period+"   ·   "+(mode==1?
                Lang.T("Процессы за этот период. Avg — среднее, Peak — максимум.","Processes sampled in this range. Avg is the mean, Peak is the maximum."):
                Lang.T("События запуска и завершения за время на графике.","Start and exit events in the chart range."));
            footer.Text=warning!=""?warning:changeText!=""?changeText:notice;
            footer.ForeColor=warning!=""?Style.Warn:Style.Muted;
        }
        void Problem(Exception ex){if(IsDisposed)return;warning=Lang.T("История недоступна · ","History unavailable · ")+ex.Message;Header();if(Error!=null)Error(ex.Message);}
        public void EventState(string text,bool active){
            if(IsDisposed)return;
            events.Text=text;Active(events,active,Style.Mint);
            tip.SetToolTip(events,active?Lang.T("Выключить сбор событий","Stop event capture"):Lang.T("Записывать запуски и завершения до выхода из CPU Watch. Потребуется подтверждение Windows.","Record starts and exits until CPU Watch closes. Windows will ask for permission."));
            if(mode==2)LoadList();
        }
        public void Failed(string s){warning=s;if(Visible){Header();if(fresh){fresh=false;Populate();}}}
        public void UpdateFrame(Frame f,Snapshot snap,string hint,string err,Dictionary<int,Incident> flags=null){
            Trends.Observe(f);
            latest=f;notice=hint;warning=err;
            live.Clear();
            foreach(var row in f.Rows)live[row.Pid]=row;
            markers=flags??new Dictionary<int,Incident>();
            fresh=!snapshot&&live.Count>0&&Math.Abs(Now-f.T)<=Detector.Period*2;
            alerts=snap.Rows.Where(p=>p.Seconds>0).ToDictionary(p=>p.Process.Key);
            if(Visible)RefreshNow();
        }
        public void RefreshNow(){
            if(end==0||chart.To==0)RefreshPlot();else Header();
            if(mode==0||end!=0)Populate();else LoadList();
        }
        async void RefreshPlot(){
            int job=++plotJob,m=metric;long right=Until,left=right-widths[span]+1;var p=process;changeText="";Header();
            try{
                var dots=await Task.Run(()=>store.Plot(left,right,m,p));
                if(job!=plotJob||IsDisposed)return;
                chart.LoadData(dots,left,right,m,selected);
                if((m==9||m==8||m==2||m==3)&&dots.Count>1){
                    var first=dots.FirstOrDefault(x=>x.Value>=0);var last=dots.LastOrDefault(x=>x.Value>=0);
                    if(first.Time>0&&last.Time>first.Time&&warning==""){
                        long change=last.Value-first.Value;
                        changeText=footer.Text=Style.Titles[m]+Lang.T(" за период     "," in range     ")+Style.Format(first.Value,m)+"  →  "+Style.Format(last.Value,m)+"     ("+(change>0?"+":change<0?"−":"")+Style.Format(Math.Abs(change),m)+")";
                    }
                }
                if(mode==0&&end!=0&&selected==0&&dots.Count>0)Pick(dots.Last().Time);
            }catch(Exception e){Problem(e);}
        }
        async void Pick(long time){
            eventSelected=false;
            int job=++pickJob;if(end==0)end=chart.To;selected=time;chart.Selected=time;chart.Invalidate();pinned=null;
            if(mode!=0)SetMode(0);
            try{
                var frame=await Task.Run(()=>store.At(time,true));
                if(job!=pickJob||IsDisposed)return;
                pinned=frame;Header();Populate();
            }catch(Exception e){Problem(e);}
        }
        async void LoadList(){
            int job=++listJob,m=mode;long right=Until,left=right-widths[span]+1;
            try{
                var rows=await Task.Run(()=>m==1?store.List(left,right):store.Events(left,right));
                if(job!=listJob||IsDisposed)return;
                registry=rows;Populate();
            }catch(Exception e){Problem(e);}
        }
        // Compare the full observed lifetime, never just a PID or executable name.
        int State(Instance p){
            var group=p as ProcessGroup;
            if(group!=null)return group.Running>0?1:group.Unknown>0?-1:0;
            if(mode==2&&p.Last>0)return 0;
            if(!fresh||snapshot)return -1;
            if(mode==2)return matchedStarts.ContainsKey(p)?1:-1;
            if(p.Born<=0)return -1;
            Entry now;
            if(!live.TryGetValue(p.Pid,out now))return 0;
            if(now.Born<=0)return -1;
            return now.Born==p.Born&&RunMatch.SameName(now,p)?1:0;
        }
        string StateText(Instance p){
            var g=p as ProcessGroup;
            if(g!=null&&g.Running>0&&g.Running<g.Children.Count)
                return g.Running+"/"+g.Children.Count+(g.Unknown>0?" ?":"");
            int n=State(p);
            return n>0?Lang.T("Запущен","Running"):n==0?Lang.T("Архив","Archived"):"—";
        }
        Incident Marker(Instance p){
            var g=p as ProcessGroup;
            if(g!=null)return g.Alert;
            Incident mark;
            return State(p)>0&&markers.TryGetValue(p.Pid,out mark)?mark:null;
        }
        long Number(Instance p,int index){
            if(index==StatusSort)return State(p);
            if(index==PrioritySort){var mark=Marker(p);return mark==null?0:mark.Priority;}
            if(index==-3)return LoadColors.Peak((Entry)p);
            if(index==-1)return p.Pid;
            if(mode==1){
                switch(index){
                    case 0:return p.CpuN==0?-1:(long)Math.Round((double)p.CpuSum/p.CpuN);
                    case 1:return p.CpuMax;
                    case 2:return p.GpuN==0?-1:(long)Math.Round((double)p.GpuSum/p.GpuN);
                    case 3:return p.GpuMax;
                    case 4:return p.RamMax;
                    case 5:return p.VramMax;
                    case 6:return p.First;
                    default:return p.Last;
                }
            }
            if(mode==2)return index==0?p.First:index==1?p.Last:p.Last>0&&p.First>0?p.Last-p.First:-1;
            if(index<10)return ((Entry)p).V[index];
            if(index==10)return ((Entry)p).V[0];
            if(p is ProcessGroup)return selected==0?(long)((ProcessGroup)p).Seconds:-1;
            Load a;return selected==0&&alerts.TryGetValue(p.Key,out a)?(long)a.Seconds:-1;
        }
        IEnumerable<Instance> SortRows(IEnumerable<Instance> items){
            if(sort==-2)return descending?items.OrderByDescending(p=>p.Name):items.OrderBy(p=>p.Name);
            if(mode==0&&sort==12)return descending?items.OrderByDescending(ProcessRows.Parent):items.OrderBy(ProcessRows.Parent);
            return descending?items.OrderByDescending(p=>Number(p,sort)):items.OrderBy(p=>Number(p,sort));
        }
        internal IEnumerable<Instance> Runs(){
            var f=selected>0?pinned:end>0?null:latest;
            return mode!=0?registry.AsEnumerable():f==null?Enumerable.Empty<Instance>():f.Rows.Cast<Instance>();
        }
        void Populate(){
            if(grid.Columns.Count==0)return;
            if(fresh&&Math.Abs(Now-latest.T)>Detector.Period*2)fresh=false;
            if(mode==2&&fresh)matchedStarts=RunMatch.Link(registry,latest.Rows);
            else matchedStarts.Clear();
            state.ToolTipText=Lang.T("Запущен — есть в последнем замере. Архив — только в истории. Для группы показано, сколько запущено. Прочерк означает, что данных нет.",
                "Running means present in the latest sample. Archived means history only. Groups show how many are running. A dash means unknown.")+
                (fresh?"  "+Frame.Local(latest.T).ToString("HH:mm:ss"):"");
            IEnumerable<Instance> all=Runs();
            if(resource>0&&mode!=2)all=all.Where(p=>mode==0?((Entry)p).V[resource-1]>0:(resource==1?p.CpuMax:p.GpuMax)>0);
            string term=find.Text.Trim();
            if(term!="")all=all.Where(p=>p.Name.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0||p.Pid.ToString().Contains(term));
            var selectedRow=grid.SelectedRows.Count>0&&grid.SelectedRows[0].Index<shown.Count?shown[grid.SelectedRows[0].Index]:null;
            shown=tree.Build(all,SortRows,selected==0?alerts:null,markers,State);
            count.Text=Lang.T("Найдено  ","Found  ")+tree.Count;
            if(fresh&&count.Width>=S(220))count.Text+="  ·  "+Lang.T("Статус","Status")+" "+Frame.Local(latest.T).ToString("HH:mm:ss");
            if(grid.RowCount!=shown.Count)grid.RowCount=shown.Count;
            grid.ClearSelection();
            if(selectedRow!=null&&!(selectedRow is ProcessGroup)){
                int index=shown.FindIndex(p=>p.Key==selectedRow.Key&&(p.Born!=0||p.First==selectedRow.First));
                if(index>=0)grid.Rows[index].Selected=true;
            }
            foreach(DataGridViewColumn c in grid.Columns)c.HeaderCell.SortGlyphDirection=SortKey(c)!=sort?SortOrder.None:descending?SortOrder.Descending:SortOrder.Ascending;
            grid.Invalidate();
        }
        void Cell(object sender,DataGridViewCellValueEventArgs e){
            if(e.RowIndex<0||e.RowIndex>=shown.Count)return;
            var p=shown[e.RowIndex];int j=e.ColumnIndex-2;
            if(grid.Columns[e.ColumnIndex]==flag){e.Value=Marker(p)==null?"":"!";return;}
            if(grid.Columns[e.ColumnIndex]==state){e.Value=StateText(p);return;}
            if(j==-2)e.Value=ProcessRows.Title(p);
            else if(j==-1){if(!(p is ProcessGroup))e.Value=p.Pid;}
            else if(j==12)e.Value=ProcessRows.Parent(p);
            else if(mode==2&&p is ProcessGroup)e.Value="—";
            else if(mode==0){
                long n=Number(p,j);
                if(j<10)e.Value=Style.Format(n,j);
                else if(j==10)e.Value=n<0?"—":(n*Environment.ProcessorCount/10000.0).ToString("0.00");
                else e.Value=n<0?"—":(n/60)+":"+(n%60).ToString("00");
            }else{
                long n=Number(p,j);
                if(mode==1&&j<6)e.Value=Style.Format(n,j<4?j/2:j-2);
                else if(j==2)e.Value=n<0?"—":TimeSpan.FromMilliseconds(mode==2?n:n*1000).ToString(mode==2?@"d\.hh\:mm\:ss\.fff":@"d\.hh\:mm\:ss");
                else e.Value=n==0?"—":Frame.Epoch.AddMilliseconds(mode==2?n:n*1000).ToLocalTime().ToString(mode==2?"dd MMM HH:mm:ss.fff":"dd MMM HH:mm:ss");
            }
        }
        protected override void Dispose(bool disposing){if(disposing)tip.Dispose();base.Dispose(disposing);}
    }
}

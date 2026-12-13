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
                if(metric==9)name=Lang.T("Дескр.","Handles");
                if(metric==8)name=Lang.T("Своя ОЗУ","Private");
                if(metric==4)name=Lang.T("Общ. GPU","Shared");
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
        readonly float scale;
        readonly Timeline chart;
        readonly MeterButton[] meters=new MeterButton[10];
        readonly Button[] ranges=new Button[6],modes=new Button[3];
        readonly Label title,detail,footer,count;
        readonly Button events,back;
        readonly TextBox find;
        readonly ToolTip tip=new ToolTip{InitialDelay=260,AutoPopDelay=10000,ReshowDelay=80};
        readonly DataGridView grid;
        public Action Collapse=delegate{};
        public void FocusProcess(Instance p){ChangeRange(0,0);SetMode(0);find.Clear();var entry=p as Entry;if(entry!=null)metric=entry.V[1]>entry.V[0]?1:0;FocusOn(p);}
        public Action Diagnose=delegate{};
        public void SnapshotMode(){
            events.Visible=false;
            foreach(var b in Controls.OfType<Button>()){
                if(b.Text==Lang.T("Скрыть в трей","Hide to tray"))b.Text=Lang.T("Закрыть","Close");
                if(b.Text==Lang.T("← Кратко","← Compact")||b.Text==Lang.T("Журнал","Log")||b.Text==Lang.T("Диагностика","Diagnostics")||b.Text==Lang.T("Диспетчер задач","Task Manager")||b.Text==Lang.T("К текущему времени","Back to live"))b.Visible=false;
            }
            notice=Lang.T("Архивный снимок CPU Watch","CPU Watch snapshot");
        }
        public void Navigate(Signal signal){
            find.Clear();process=signal.Run;metric=signal.Metric;
            SetMode(0);span=signal.Run==null?0:1;end=signal.Time+(signal.Run==null?300:2);
            selected=signal.Time;pinned=null;pickJob++;
            RefreshPlot();PinNearest(signal.Time);
        }
        async void PinNearest(long time){
            int job=++pickJob;
            try{
                var data=await Task.Run(()=>store.Plot(time-120,time+120,0,null));
                if(!IsDisposed&&job==pickJob&&data.Count>0)Pick(data.OrderBy(x=>Math.Abs(time-x.Time)).First().Time);
            }catch(Exception ex){Problem(ex);}
        }
        public Action EventToggle=delegate{};
        public Action<string> Error=delegate{};
        readonly int[] widths={900,3600,21600,86400,604800,2592000};
        int span=0,metric=0,mode=0,sort=0;
        long end,selected;
        int plotJob,listJob,pickJob;
        bool descending=true;
        Instance process;
        Frame latest,pinned;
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
        public Dashboard(Archive db,float dpi,Action log,Action task,Action hide){
            store=db;scale=dpi;BackColor=Style.Bg;ForeColor=Style.Ink;Font=new Font("Consolas",9);
            Size=new Size(S(1222),S(722));
            Add(Ui.Brand(),18,10,175,40);
            title=LabelAt(201,10,458,40,Lang.T("Весь компьютер","Whole PC"),15,Style.Ink,true);
            Btn(675,13,172,36,Lang.T("Диагностика","Diagnostics"),()=>Diagnose());
            back=Btn(860,13,155,36,Lang.T("← Весь компьютер","← Whole PC"),()=>FocusOn(null));
            back.Visible=false;
            events=Btn(1023,13,181,36,Lang.T("+ Короткие запуски","+ Track short runs"),()=>EventToggle());
#if STORE
            events.Visible=false;
#endif
            tip.SetToolTip(events,Lang.T("Запросить у Windows права для записи запусков и завершений. Действует до выхода из CPU Watch.","Ask Windows for permission to record starts and exits until CPU Watch closes."));
            for(int i=0;i<10;i++){
                int j=i;
                meters[i]=Add(new MeterButton(i,()=>{metric=j;if(mode==0)sort=j;else if(mode==1)sort=new[]{0,2,4,5,0,0,0,0,4,0}[j];descending=true;RefreshPlot();Populate();}),18+i*119,62,115,62);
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
            Btn(1010,134,194,31,Lang.T("К текущему времени","Back to live"),()=>{ChangeRange(0,0);SetMode(0);});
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
            detail=LabelAt(19,332,1185,30,Lang.T("Первый замер через 10 секунд","First sample in 10 seconds"),10,Style.Muted);
            modes[0]=Btn(18,367,142,32,"CPU + GPU",()=>SetMode(0));
            modes[1]=Btn(165,367,149,32,Lang.T("Все за период","All in range"),()=>SetMode(1));
            modes[2]=Btn(319,367,117,32,Lang.T("Запуски","Starts"),()=>SetMode(2));
            count=LabelAt(448,367,355,32,"",9,Style.Muted);
            LabelAt(809,367,153,32,Lang.T("Имя или PID","Name or PID"),9,Style.Muted);
            find=Add(new TextBox{BackColor=Style.Panel,ForeColor=Style.Ink,Font=new Font("Consolas",11),BorderStyle=BorderStyle.FixedSingle},968,370,236,28);
            find.TextChanged+=(s,e)=>Populate();
            grid=Add(new ProcessGrid{ReadOnly=true,VirtualMode=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,RowHeadersVisible=false,BackgroundColor=Style.Panel,BorderStyle=BorderStyle.None,EnableHeadersVisualStyles=false,MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,GridColor=Style.Line,ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None,ScrollBars=ScrollBars.Vertical},18,409,1186,251);
            grid.DefaultCellStyle=new DataGridViewCellStyle{BackColor=Style.Panel,ForeColor=Style.Ink,SelectionBackColor=Color.FromArgb(39,80,92),SelectionForeColor=Style.Mint,Font=new Font("Consolas",9.5f),Padding=new Padding(4,0,4,0)};
            grid.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{BackColor=Style.Line,ForeColor=Style.Ink,SelectionBackColor=Style.Line,SelectionForeColor=Style.Ink,Font=new Font("Consolas",9)};
            grid.ColumnHeadersHeight=S(30);grid.RowTemplate.Height=S(26);
            grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(25,37,56);
            grid.CellValueNeeded+=Cell;
            grid.CellPainting+=(s,e)=>{
                int j=e.ColumnIndex-2;
                if(e.RowIndex<0||e.RowIndex>=shown.Count||j<0||mode==2||j>=(mode==1?4:2))return;
                LoadColors.Paint(e,Number(shown[e.RowIndex],j),mode==1?j/2:j);
            };
            tip.SetToolTip(modes[0],Lang.T("Все процессы в выбранный момент. Выше те, у кого больше CPU или GPU.","Processes at the selected time, ranked by CPU or GPU load."));
            ProcessMenu.Attach(grid,i=>i<shown.Count?shown[i]:null,p=>{if(mode==2)EventGraph(p);else FocusOn(p);});
            grid.CellMouseClick+=(s,e)=>{
                if(e.Button!=MouseButtons.Left)return;
                if(e.RowIndex>=0&&e.RowIndex<shown.Count){
                    var row=shown[e.RowIndex];
                    if(mode==2)EventGraph(row);
                    else{
                        int col=e.ColumnIndex-2;
                        if(col>=0&&col<(mode==1?4:2))metric=mode==1?col/2:col;
                        else if(sort==-3&&mode==0){var v=((Entry)row).V;metric=v[1]>v[0]?1:0;}
                        FocusOn(row);
                    }
                }else if(e.RowIndex==-1&&e.ColumnIndex>=0){
                    int key=e.ColumnIndex-2;
                    descending=sort==key?!descending:key>=0;sort=key;Populate();
                }
            };
            grid.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter&&grid.CurrentRow!=null){e.Handled=true;var p=shown[grid.CurrentRow.Index];if(mode==2)EventGraph(p);else FocusOn(p);}};
            grid.CellFormatting+=(s,e)=>{
                if(e.RowIndex<0||e.RowIndex>=shown.Count)return;
                var p=shown[e.RowIndex];
                if(mode!=2&&e.ColumnIndex>=2&&e.ColumnIndex<(mode==1?6:4))return;
                if(mode==0&&selected==0&&alerts.ContainsKey(p.Key))e.CellStyle.ForeColor=Style.Warn;
                else if(mode!=2&&process!=null&&p.Key==process.Key)e.CellStyle.ForeColor=Style.Mint;
                else if(mode==0&&e.ColumnIndex==metric+2)e.CellStyle.ForeColor=Style.Tones[metric];
            };
            footer=LabelAt(18,668,598,41,Lang.T("Замер каждые 10 с   ·   История на этом ПК за 30 дней","Every 10 s   ·   30 days of local history"),9,Style.Muted);
            Btn(625,672,102,36,Lang.T("Журнал","Log"),log);
            Btn(734,672,177,36,Lang.T("Диспетчер задач","Task Manager"),task);
            Btn(918,672,128,36,Lang.T("Скрыть в трей","Hide to tray"),hide);
            Add(Ui.Button(Lang.T("← Кратко","← Compact"),()=>Collapse(),true),1053,672,151,36);
            SetMode(0);Header();Flex.History(this,scale,chart,grid,title);
        }
        void SetMode(int next){
            mode=next;listJob++;registry.Clear();shown.Clear();grid.RowCount=0;grid.Columns.Clear();
            string[] labels=mode==0?new[]{Lang.T("Процесс  ›","Process  ›"),"PID"}.Concat(Style.Titles).Concat(new[]{Lang.T("Ядер","Cores"),Lang.T("≥0,85","≥0.85")}).ToArray():new[]{Lang.T("Процесс  ›","Process  ›"),"PID",mode==1?Lang.T("Первый замер","First seen"):Lang.T("Запуск","Start"),mode==1?Lang.T("Последний замер","Last seen"):Lang.T("Завершение","Exit"),mode==1?Lang.T("Охват","Coverage"):Lang.T("Длительность","Duration")};
            int[] sizes=mode==0?new[]{140,59,67,67,84,84,93,91,91,79,95,83,68,77}:new[]{285,95,218,218,172};
            if(mode==1){
                labels=new[]{Lang.T("Процесс  ›","Process  ›"),"PID",Lang.T("CPU ср.","Avg CPU"),Lang.T("CPU пик","Peak CPU"),Lang.T("GPU ср.","Avg GPU"),Lang.T("GPU пик","Peak GPU"),Lang.T("ОЗУ пик","Peak RAM"),Lang.T("VRAM пик","Peak VRAM"),Lang.T("Первый замер","First seen"),Lang.T("Последний замер","Last seen")};
                sizes=new[]{193,65,87,94,87,94,96,101,162,174};
            }else if(mode==2)sizes=new[]{310,95,247,247,211};
            for(int i=0;i<labels.Length;i++){
                if(mode==0&&i==10)labels[i]=Lang.T("Своя ОЗУ","Private");
                if(mode==0&&i==11)labels[i]=Lang.T("Дескр.","Handles");
                if(mode==0&&i==6)labels[i]=Lang.T("Общ. GPU","Shared");
                var col=new DataGridViewTextBoxColumn{CellTemplate=new ProcessGrid.ProcessCell(),HeaderText=labels[i],Width=S(sizes[i]),SortMode=DataGridViewColumnSortMode.Programmatic};
                if(i>0)col.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;
                if(mode==0&&i>=2&&i<12)col.ToolTipText=Style.Help[i-2];
                if(mode!=2&&i>=2&&i<(mode==1?6:4))LoadColors.Column(col,mode==0?i-2:(i-2)/2);
                grid.Columns.Add(col);
            }
            foreach(DataGridViewColumn col in grid.Columns){col.MinimumWidth=col.Width*3/4;col.FillWeight=col.Width;col.AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;}
            sort=mode==0?-3:mode==1?new[]{0,2,4,5,0,0,0,0,4,0}[metric]:0;descending=true;
            for(int i=0;i<3;i++)Active(modes[i],mode==i,Style.Mint);
            if(mode==0){Populate();if(end!=0&&selected==0)RefreshPlot();}else LoadList();
        }
        async void EventGraph(Instance ev){
            var from=Until-widths[span];var to=Until;
            try{
                var data=await Task.Run(()=>store.List(from,to));
                if(IsDisposed)return;
                var found=data.FirstOrDefault(p=>p.Pid==ev.Pid&&p.Last>=ev.First/1000&&(ev.Last==0||p.First<=ev.Last/1000)&&String.Equals(p.Name,Path.GetFileNameWithoutExtension(ev.Name),StringComparison.OrdinalIgnoreCase));
                if(found==null){detail.Text=Lang.T("Нет замеров во время этого запуска. Известны только события Windows.","No samples for this run. Only Windows events are available.");return;}
                FocusOn(found);
            }catch(Exception e){Problem(e);}
        }
        void FocusOn(Instance row){
            process=row;RefreshPlot();Header();grid.Invalidate();
        }
        void ChangeRange(int index,long anchor){
            span=index;end=anchor>=Now?0:anchor;selected=0;pinned=null;pickJob++;
            RefreshPlot();if(mode!=0)LoadList();else Populate();
        }
        void Header(){
            title.Text=process==null?Lang.T("Весь компьютер","Whole PC"):process.Name+"  ·  PID "+process.Pid;
            back.Visible=process!=null;
            var f=selected>0?pinned:end>0?null:latest;
            Entry row=f==null||process==null?null:f.Rows.FirstOrDefault(x=>x.Key==process.Key);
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
        public void Failed(string s){warning=s;if(Visible)Header();}
        public void UpdateFrame(Frame f,Snapshot snap,string hint,string err){
            latest=f;notice=hint;warning=err;
            alerts=snap.Rows.Where(p=>p.Seconds>0).ToDictionary(p=>p.Process.Key);
            if(Visible)RefreshNow();
        }
        public void RefreshNow(){
            if(end==0||chart.To==0)RefreshPlot();else Header();
            if(mode==0)Populate();else if(end==0)LoadList();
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
            int job=++pickJob;if(end==0)end=chart.To;selected=time;chart.Selected=time;chart.Invalidate();pinned=null;
            if(mode!=0)SetMode(0);
            try{
                var frame=await Task.Run(()=>store.At(time));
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
        long Number(Instance p,int index){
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
            Load a;return selected==0&&alerts.TryGetValue(p.Key,out a)?(long)a.Seconds:-1;
        }
        void Populate(){
            if(grid.Columns.Count==0)return;
            var f=selected>0?pinned:end>0?null:latest;
            IEnumerable<Instance> all=mode!=0?registry.AsEnumerable():f==null?Enumerable.Empty<Instance>():f.Rows.Cast<Instance>();
            string term=find.Text.Trim();
            if(term!="")all=all.Where(p=>p.Name.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0||p.Pid.ToString().Contains(term));
            if(sort==-2)all=descending?all.OrderByDescending(p=>p.Name):all.OrderBy(p=>p.Name);
            else all=descending?all.OrderByDescending(p=>Number(p,sort)):all.OrderBy(p=>Number(p,sort));
            shown=all.ToList();
            count.Text=mode==2&&shown.Count==0?Lang.T("Нет записанных событий","No recorded events") :sort==-3?shown.Count+Lang.T("  ·  По большей нагрузке","  ·  Highest load first"):Lang.T("Найдено  ","Found  ")+shown.Count+Lang.T("    ·    Клик → график","    ·    Click for graph");
            if(grid.RowCount!=shown.Count)grid.RowCount=shown.Count;
            grid.ClearSelection();
            foreach(DataGridViewColumn c in grid.Columns)c.HeaderCell.SortGlyphDirection=c.Index!=sort+2?SortOrder.None:descending?SortOrder.Descending:SortOrder.Ascending;
            grid.Invalidate();
        }
        void Cell(object sender,DataGridViewCellValueEventArgs e){
            if(e.RowIndex<0||e.RowIndex>=shown.Count)return;
            var p=shown[e.RowIndex];int j=e.ColumnIndex-2;
            if(j==-2)e.Value=p.Name;
            else if(j==-1)e.Value=p.Pid;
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

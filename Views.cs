using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Collections.Generic;
namespace CpuWatch {
    // The stock WinForms accessible row computes its Y via all preceding
    // siblings. On a full process list, a bounds sweep can starve the UI thread.
    // Both read-only grids have fixed row heights and no hidden or frozen rows.
    sealed class ProcessGrid:DataGridView {
        public ProcessGrid(){
            DoubleBuffered=true;
            AllowUserToResizeColumns=false;
            ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            RowTemplate=new ProcessRow();
        }
        protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e){
            base.OnCellPainting(e);
            if(e.Handled||e.RowIndex!=-1||e.ColumnIndex<0)return;
            e.Paint(e.ClipBounds,e.PaintParts);
            var bounds=e.CellBounds;
            using(var pen=new Pen(Color.FromArgb(102,132,157)))
                e.Graphics.DrawLine(pen,bounds.Right-1,bounds.Top+3,bounds.Right-1,bounds.Bottom-4);
            e.Handled=true;
        }
        internal static DataGridViewColumn Flag(int width){
            var flag=new DataGridViewTextBoxColumn{CellTemplate=new ProcessGrid.ProcessCell(),Name="Priority",HeaderText="!",
                Width=width,AutoSizeMode=DataGridViewAutoSizeColumnMode.None,SortMode=DataGridViewColumnSortMode.Programmatic};
            flag.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
            flag.DefaultCellStyle.Padding=Padding.Empty;
            flag.ToolTipText=Lang.T("Приоритет за 5 минут. Красный — высокий, жёлтый — средний, синий — низкий. Нажмите для сортировки.",
                "Priority in the last 5 minutes. Red is high, yellow medium, blue low. Click to sort.");
            return flag;
        }
        internal static void DrawFlag(DataGridViewCellPaintingEventArgs e,Incident mark){
            e.Paint(e.ClipBounds,DataGridViewPaintParts.All&~DataGridViewPaintParts.ContentForeground);
            if(mark!=null){
                int u=Math.Max(2,e.CellBounds.Height/9);
                int x=e.CellBounds.Left+e.CellBounds.Width/2,y=e.CellBounds.Top+e.CellBounds.Height/2;
                using(var brush=new SolidBrush(Style.PriorityColor(mark.Priority))){
                    e.Graphics.FillRectangle(brush,x-3*u,y-3*u,6*u,6*u);
                    brush.Color=Style.Bg;
                    e.Graphics.FillRectangle(brush,x-u/2,y-2*u,u,3*u-1);
                    e.Graphics.FillRectangle(brush,x-u/2,y+u+1,u,u);
                }
            }
            e.Handled=true;
        }
        protected override AccessibleObject CreateAccessibilityInstance(){return new GridInfo(this);}
        sealed class GridInfo:DataGridViewAccessibleObject {
            readonly ProcessGrid grid;
            public GridInfo(ProcessGrid owner):base(owner){grid=owner;}
            public override AccessibleObject GetChild(int index){
                int row=index-(grid.ColumnHeadersVisible?1:0);
                // Process rows are sorted in the model, in display order. Keep native headers and scroll bars.
                if(row>=0&&row<grid.RowCount)return grid.Rows[row].AccessibilityObject;
                return base.GetChild(index);
            }
        }
        internal static Rectangle ScreenBounds(DataGridView grid,int row,int column){
            if(grid==null||grid.IsDisposed||!grid.IsHandleCreated||!grid.Visible||
                row<0||row>=grid.RowCount||column>=grid.ColumnCount)return Rectangle.Empty;
            int first=grid.FirstDisplayedScrollingRowIndex;
            if(first<0||row<first||row-first>grid.ClientSize.Height/Math.Max(1,grid.RowTemplate.Height)+1)
                return Rectangle.Empty;
            Rectangle area=column<0?grid.GetRowDisplayRectangle(row,true):grid.GetCellDisplayRectangle(column,row,true);
            return area.Width>0&&area.Height>0?grid.RectangleToScreen(area):Rectangle.Empty;
        }
        sealed class ProcessRow:DataGridViewRow {
            public ProcessRow(){}
            protected override AccessibleObject CreateAccessibilityInstance(){return new RowInfo(this);}
            sealed class RowInfo:DataGridViewRowAccessibleObject {
                readonly DataGridViewRow row;
                public RowInfo(DataGridViewRow owner):base(owner){row=owner;}
                // Preserve row discovery and direct cell access. Only enumerate realized cells.
                public override int GetChildCount(){
                    return row.DataGridView==null||row.Index<0||!row.Displayed?0:base.GetChildCount();
                }
                public override Rectangle Bounds { get{return ScreenBounds(row.DataGridView,row.Index,-1);} }
            }
        }
        public sealed class ProcessCell:DataGridViewTextBoxCell {
            protected override AccessibleObject CreateAccessibilityInstance(){return new CellInfo(this);}
            sealed class CellInfo:DataGridViewTextBoxCellAccessibleObject {
                readonly DataGridViewCell cell;
                public CellInfo(DataGridViewCell owner):base(owner){cell=owner;}
                public override Rectangle Bounds { get{return ScreenBounds(cell.DataGridView,cell.RowIndex,cell.ColumnIndex);} }
            }
        }
    }

    static class LoadColors {
        public static long Peak(Entry p){return Math.Max(p.V[0],p.V[1]);}
        public static void Column(DataGridViewColumn col,int resource){
            Color tone=Style.Tones[resource];
            col.DefaultCellStyle.ForeColor=col.DefaultCellStyle.SelectionForeColor=tone;
            col.HeaderCell.Style.ForeColor=col.HeaderCell.Style.SelectionForeColor=tone;
            col.HeaderCell.Style.BackColor=col.HeaderCell.Style.SelectionBackColor=resource==0?Color.FromArgb(24,65,67):Color.FromArgb(52,44,83);
        }
        public static void Paint(DataGridViewCellPaintingEventArgs e,long value,int resource,CellTrends trends=null,Instance row=null){
            if(value<0)return;
            var r=e.CellBounds;var color=Style.Tones[resource];
            e.PaintBackground(e.ClipBounds,true);
            using(var wash=new SolidBrush(Color.FromArgb(15,color)))
            using(var ink=new SolidBrush(Color.FromArgb(45,color))){
                e.Graphics.FillRectangle(wash,r.X,r.Y,r.Width,r.Height-1);
                int width=(int)Math.Round(r.Width*Math.Min(1,value/10000.0));
                if(trends!=null)trends.Draw(e.Graphics,r,row,resource,color);
                else if(width>0)e.Graphics.FillRectangle(ink,r.X,r.Y,width,r.Height-1);
            }
            e.PaintContent(e.ClipBounds);e.Handled=true;
        }
    }
    // A 5 x 7 LED readout. Keep the actual text available to accessibility clients.
    sealed class MatrixNumber:Label {
        static readonly byte[][] digits={
            new byte[]{14,17,19,21,25,17,14},new byte[]{4,12,4,4,4,4,14},
            new byte[]{14,17,1,2,4,8,31},new byte[]{30,1,1,14,1,1,30},
            new byte[]{2,6,10,18,31,2,2},new byte[]{31,16,16,30,1,1,30},
            new byte[]{14,16,16,30,17,17,14},new byte[]{31,1,2,4,8,8,8},
            new byte[]{14,17,17,14,17,17,14},new byte[]{14,17,17,15,1,1,14}
        };
        public MatrixNumber(){AutoSize=false;DoubleBuffered=true;ResizeRedraw=true;}
        protected override void OnPaint(PaintEventArgs e){
            Draw(e.Graphics,ClientRectangle,Text,ForeColor);
        }
        public static int Columns(string value){
            int n=0;
            foreach(char d in value)n+=d>='0'&&d<='9'?6:3;
            return Math.Max(1,n-1);
        }
        public static void Draw(Graphics g,Rectangle area,string value,Color color){
            int row=Math.Max(1,area.Height/8),unit=Math.Max(1,Math.Min(row,area.Width/Columns(value)));
            int left=area.Left+1,top=area.Top+(area.Height-7*row)/2,dot=Math.Max(1,row-1),inkWidth=Math.Min(unit,dot);
            using(var lit=new SolidBrush(color))
            using(var unlit=new SolidBrush(Color.FromArgb(34,51,70))){
                for(int y=0;y<7;y++)
                    for(int x=0;x<area.Width/unit;x++)
                        g.FillRectangle(unlit,left+x*unit,top+y*row,Math.Max(1,unit-1),dot);
                foreach(char d in value){
                    if(d<'0'||d>'9'){
                        if(d=='.'||d==','){
                            g.FillRectangle(lit,left,top+6*row,inkWidth,dot);
                            if(d==',')g.FillRectangle(lit,left-unit,top+7*row,inkWidth,dot);
                        }
                        left+=3*unit;continue;
                    }
                    for(int y=0;y<7;y++)for(int x=0;x<5;x++)
                        if((digits[d-'0'][y]&(16>>x))!=0)
                            g.FillRectangle(lit,left+x*unit,top+y*row,inkWidth,dot);
                    left+=6*unit;
                }
            }
        }
    }
    sealed class Pulse:Control{
        readonly int metric;
        readonly Queue<long> values=new Queue<long>();
        long time=-1;
        public Pulse(int index){
            DoubleBuffered=true;ResizeRedraw=true;metric=index;BackColor=Style.Panel;
            ForeColor=Style.Tones[index];Font=new Font("Consolas",11,FontStyle.Bold);
            Set(-1,-1);
        }
        public void Set(long t,long load){
            if(t!=time){if(values.Count==26)values.Dequeue();values.Enqueue(load);time=t;}
            Text=Style.Titles[metric]+" "+Style.Format(load,metric);Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e){
            int n=Math.Max(2,Height/11),w=Width-4*n;
            using(var b=new SolidBrush(ForeColor)){
                e.Graphics.FillRectangle(b,0,n,Math.Max(2,n-1),Height-2*n);
                var r=new Rectangle(n*2,0,w,Height);
                TextRenderer.DrawText(e.Graphics,Text,Font,r,ForeColor,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
                int graphWidth=Math.Min(w/3,w-TextRenderer.MeasureText(Text,Font).Width);
                if(graphWidth<20)return;
                int bottom=Height-2*n;
                using(var line=new Pen(Style.Line))e.Graphics.DrawLine(line,r.Right-graphWidth,bottom,r.Right,bottom);
                if(values.Count==0)return;
                long high=Math.Max(500,values.Max());
                int step=Math.Max(2,graphWidth/15),i=0;
                foreach(long v in values.Reverse().Take(graphWidth/step)){
                    if(v>=0){int h=Math.Max(1,(int)(v*(Height-4*n)/high));e.Graphics.FillRectangle(b,r.Right-(i+1)*step,bottom-h,step-1,h);}
                    i++;
                }
            }
        }
    }
    // Give accessibility clients direct access to the existing children. The
    // legacy reordered MSAA enumerator repeatedly marshals every sibling HWND.
    class MonitorPanel:Panel {
        sealed class Children:ControlAccessibleObject {
            readonly MonitorPanel panel;
            public Children(MonitorPanel p):base(p){panel=p;}
            public override int GetChildCount(){
                int n=0;
                foreach(Control c in panel.Controls)if(c.Visible)n++;
                return n;
            }
            public override AccessibleObject GetChild(int index){
                foreach(Control c in panel.Controls)if(c.Visible&&index--==0)return c.AccessibilityObject;
                return null;
            }
            public override AccessibleObject Parent {get{return panel.Parent==null?base.Parent:panel.Parent.AccessibilityObject;}}
        }
        protected override AccessibleObject CreateAccessibilityInstance(){return new Children(this);}
    }
    sealed class SecondsBox:NumericUpDown {
        public SecondsBox(){
            Minimum=1;Maximum=300;Increment=1;Value=1;
            Font=new Font("Consolas",11,FontStyle.Bold);
            BackColor=Style.Panel;ForeColor=Style.Mint;
            TextAlign=HorizontalAlignment.Center;BorderStyle=BorderStyle.FixedSingle;
            AccessibleName=Lang.T("Обновление карты ядер в секундах","Map refresh interval in seconds");
            UpdateEditText();
        }
        protected override void UpdateEditText(){
            if(UserEdit)ParseEditText();
            ChangingText=true;Text=Value.ToString("000");
        }
        protected override void OnMouseWheel(MouseEventArgs e){
            if(e.Delta>0)UpButton();else if(e.Delta<0)DownButton();
            var handled=e as HandledMouseEventArgs;if(handled!=null)handled.Handled=true;
        }
    }
    sealed class CompactView:MonitorPanel {
        internal readonly CellTrends Trends=new CellTrends();
        readonly Label status,stamp;
        readonly Pulse cpu,gpu;
        internal readonly Button sampleMode;
        readonly DataGridView list;
        readonly CoreMap map;
        readonly Button cores,alerts;
        public Action Diagnose=delegate{}, Balance=delegate{};
        readonly Button auto;
        readonly ToolTip compactTip=new ToolTip();
        BalancePlanner planner;
        public BalancePlanner Planner {
            get{return planner;}
            set{
                if(planner!=null)planner.Changed-=UpdateAuto;
                planner=value;map.Planner=value;
                if(planner!=null)planner.Changed+=UpdateAuto;
                UpdateAuto();
            }
        }
        void UpdateAuto(){BalancePlanner.PaintAuto(auto,planner);}
        public void MarkAlert(bool pending){Ui.SetAlert(alerts,pending);}
        readonly Label meanTitle,meanValue;
        readonly SecondsBox interval;
        readonly ThermalButton temperature;
        public Action<int> WindowChanged=delegate{};
        public void SetWindow(int seconds){interval.Value=seconds;}
        public Action ToggleCores=delegate{};
        public bool CoresOpen {get;private set;}
        public void MonitorCores(bool active){map.SetActive(active&&CoresOpen);temperature.SetActive(active&&CoresOpen);}
        public void SetCores(bool open){
            CoresOpen=open;
            cores.Text=open?"Cores + GPU  ▴":"Cores + GPU  ▾";
            cores.BackColor=open?Style.Mint:Style.Line;
            cores.ForeColor=open?Style.Bg:Style.Ink;
            cores.FlatAppearance.MouseOverBackColor=open?Color.FromArgb(129,249,221):Color.FromArgb(58,88,112);
            temperature.Visible=meanTitle.Visible=interval.Visible=meanValue.Visible=map.Visible=open;
            PositionMap();
        }
        protected override void OnLayout(LayoutEventArgs e){
            base.OnLayout(e);
            if(sampleMode!=null&&cpu!=null&&gpu!=null){
                int x=sampleMode.Right+S(7),w=Math.Max(0,ClientSize.Width-x-S(24));
                cpu.SetBounds(x,S(9),w/2,S(38));
                gpu.SetBounds(x+w/2+S(7),S(9),w-w/2,S(38));
            }
            if(map!=null&&list!=null&&stamp!=null)PositionMap();
        }
        void PositionMap(){
            int room=stamp.Top-S(88);
            int height=CoresOpen?Math.Max(S(100),Math.Min(room-S(136),map.PreferredMapHeight(ClientSize.Width-2*S(17)))):0;
            int top=S(83)+(CoresOpen?height+S(41):0);
            if(CoresOpen){
                map.SetBounds(S(17),S(83),ClientSize.Width-2*S(17),height);
                int y=map.Bottom+S(1);
                meanTitle.SetBounds(S(18),y,S(99),S(31));
                interval.SetBounds(S(119),y+S(3),S(78),S(28));
                meanValue.SetBounds(S(205),y,S(45),S(31));
                temperature.SetBounds(ClientSize.Width-S(251),y+S(2),S(234),S(27));
            }
            list.SetBounds(S(17),top,ClientSize.Width-2*S(17),Math.Max(0,stamp.Top-S(5)-top));
        }
        List<Entry> rows=new List<Entry>(),sourceRows=new List<Entry>();
        readonly ProcessRows tree;
        const int FlagColumn=6;
        Dictionary<int,Incident> markers=new Dictionary<int,Incident>();
        Incident Marker(int row){
            var group=row>=0&&row<rows.Count?rows[row] as ProcessGroup:null;
            if(group!=null)return group.Alert;
            Incident mark;
            return row>=0&&row<rows.Count&&markers.TryGetValue(rows[row].Pid,out mark)?mark:null;
        }
        Dictionary<string,Load> history=new Dictionary<string,Load>();
        int sort=-1;bool descending=true;
        public Action<Instance> Expand=delegate{};
        public Action<string> ChangeLanguage=delegate{};
        readonly float dpi;
        int S(int n){return (int)Math.Round(n*dpi);}
        T Place<T>(T item,int x,int y,int w,int h,AnchorStyles anchor)where T:Control{
            item.SetBounds(S(x),S(y),S(w),S(h));item.Anchor=anchor;Controls.Add(item);return item;
        }
        public CompactView(float scale,Action log,Action task,Action hide,AlertRules rules=null,Archive archive=null){
            dpi=scale;Size=new Size(S(630),S(446));BackColor=Style.Bg;Font=new Font("Consolas",9.5f);
            var tl=AnchorStyles.Top|AnchorStyles.Left;
            var tr=AnchorStyles.Top|AnchorStyles.Right;
            var bl=AnchorStyles.Bottom|AnchorStyles.Left;
            var br=AnchorStyles.Bottom|AnchorStyles.Right;
            Place(Ui.Brand(),18,8,175,40,tl);
            Place(Lang.Picker(code=>ChangeLanguage(code)),190,13,46,30,tl);
            sampleMode=Place(Ui.Button("",delegate{}),242,13,108,30,tl);
            sampleMode.Name="samplingMode";
            cpu=Place(new Pulse(0),287,9,153,38,tr);
            gpu=Place(new Pulse(1),447,9,166,38,tr);
            status=Place(Ui.Label("…",9,Style.Muted),17,49,76,28,tl|tr);
            status.AutoEllipsis=true;
            Place(Ui.Button(Lang.T("Оптимизация ядер","Core optimization"),()=>Balance()),99,51,171,26,tr).Name="optimize";
            auto=Place(Ui.Button("",()=>planner.SetAutomatic(!planner.Automatic)),275,51,74,26,tr);
            auto.Name="autoBalance";UpdateAuto();compactTip.SetToolTip(auto,auto.AccessibleDescription);
            Disposed+=(s,e)=>{if(planner!=null)planner.Changed-=UpdateAuto;compactTip.Dispose();};
            alerts=Place(Ui.Button("",()=>Diagnose()),355,51,116,26,tr);
            MarkAlert(false);
            cores=Place(Ui.Button("Cores + GPU  ▾",()=>ToggleCores()),477,51,136,26,tr);
            map=Place(new CoreMap(scale){Visible=false},17,83,596,218,tl);
            meanTitle=Place(Ui.Label(Lang.T("Обновление","Refresh"),9.5f,Style.Ink,true),18,0,99,31,tl);
            interval=Place(new SecondsBox(),119,0,78,28,tl);
            meanValue=Place(Ui.Label(Lang.T("сек","sec"),9.5f,Style.Muted),205,0,45,31,tl);
            temperature=Place(new ThermalButton(),350,0,234,27,tl);
            temperature.Visible=meanTitle.Visible=interval.Visible=meanValue.Visible=false;
            interval.ValueChanged+=(s,e)=>{
                int seconds=(int)interval.Value;
                map.SetPeriod(seconds);WindowChanged(seconds);
            };
            list=Place(new ProcessGrid{ScrollBars=ScrollBars.Vertical,ReadOnly=true,VirtualMode=true,MultiSelect=false,BackgroundColor=Style.Panel,RowHeadersVisible=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,AllowUserToResizeColumns=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,BorderStyle=BorderStyle.None,EnableHeadersVisualStyles=false,ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,GridColor=Style.Line},17,83,596,266,tl);
            list.ColumnHeadersHeight=S(31);list.RowTemplate.Height=S(26);
            list.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{ForeColor=Style.Ink,BackColor=Style.Line,SelectionForeColor=Style.Ink,SelectionBackColor=Style.Line,Font=new Font("Consolas",9)};
            list.DefaultCellStyle=new DataGridViewCellStyle{BackColor=Style.Panel,ForeColor=Style.Ink,SelectionBackColor=Color.FromArgb(40,64,85),SelectionForeColor=Style.Ink,Font=new Font("Consolas",9.5f),Padding=new Padding(3,0,3,0)};
            list.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(25,37,56);
            string[] headings={Lang.T("Процесс","Process"),"PID","CPU","GPU","Cores",Lang.T("≥ 0,85","≥ 0.85")};
            int[] widths={115,65,82,82,66,74};
            for(int i=0;i<headings.Length;i++){
                var col=new DataGridViewTextBoxColumn{CellTemplate=new ProcessGrid.ProcessCell(),HeaderText=headings[i],MinimumWidth=S(widths[i]),FillWeight=i==0?210:widths[i],AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill,SortMode=DataGridViewColumnSortMode.Programmatic};
                if(i>0)col.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;
                if(i==2||i==3)LoadColors.Column(col,i-2);
                list.Columns.Add(col);
            }
            // Keep the existing metric indices while displaying the status column first.
            var flag=ProcessGrid.Flag(S(35));
            list.Columns.Add(flag);flag.DisplayIndex=0;
            list.CellToolTipTextNeeded+=(s,e)=>{
                if(e.RowIndex>=0&&(e.ColumnIndex==2||e.ColumnIndex==3))e.ToolTipText=CellTrends.Hint;
                if(e.ColumnIndex!=FlagColumn||e.RowIndex<0)return;
                var mark=Marker(e.RowIndex);
                e.ToolTipText=mark==null?"":mark.PriorityTip();
            };
            list.Columns[5].ToolTipText=Lang.T("Время непрерывной нагрузки от 0,85 ядра","Time continuously using at least 0.85 cores");
            list.CellValueNeeded+=(s,e)=>{
                if(e.RowIndex<0||e.RowIndex>=rows.Count)return;
                if(e.ColumnIndex==FlagColumn){e.Value=Marker(e.RowIndex)==null?"":"!";return;}
                var p=rows[e.RowIndex];Load l;history.TryGetValue(p.Key,out l);
                var group=p as ProcessGroup;
                if(group!=null&&e.ColumnIndex==4){e.Value=p.V[0]<0?"—":group.Cores.ToString("N2");return;}
                if(group!=null&&e.ColumnIndex==5){int n=(int)group.Seconds;e.Value=n==0?"—":(n/60).ToString("00")+":"+(n%60).ToString("00");return;}
                switch(e.ColumnIndex){
                    case 0:e.Value=ProcessRows.Title(p);break;case 1:if(group==null)e.Value=p.Pid;break;
                    case 2:case 3:e.Value=Style.Format(p.V[e.ColumnIndex-2],e.ColumnIndex-2);break;
                    case 4:e.Value=l==null?"—":l.Cores.ToString("N2");break;
                    case 5:e.Value=l==null||l.Seconds<=0?"—":((int)l.Seconds/60).ToString("00")+":"+((int)l.Seconds%60).ToString("00");break;
                }
            };
            list.CellPainting+=(s,e)=>{
                if(e.ColumnIndex==FlagColumn&&e.RowIndex>=0){
                    ProcessGrid.DrawFlag(e,Marker(e.RowIndex));return;
                }
                if(e.RowIndex>=0&&e.RowIndex<rows.Count&&(e.ColumnIndex==2||e.ColumnIndex==3))
                    LoadColors.Paint(e,rows[e.RowIndex].V[e.ColumnIndex-2],e.ColumnIndex-2,Trends,rows[e.RowIndex]);
            };
            list.CellFormatting+=(s,e)=>{
                Load l;if(e.RowIndex>=0&&e.RowIndex<rows.Count&&(e.ColumnIndex==0||e.ColumnIndex==5)&&history.TryGetValue(rows[e.RowIndex].Key,out l)&&l.Seconds>0)e.CellStyle.ForeColor=l.Alerted?Style.Warn:Style.Mint;
            };
            map.BoardChanged=()=>{if(CoresOpen&&stamp!=null)PositionMap();};
            tree=new ProcessRows(list,i=>i>=0&&i<rows.Count?rows[i]:null,Order,dpi);
            list.CellMouseClick+=(s,e)=>{
                if(e.Button==MouseButtons.Left&&e.Clicks==1&&e.RowIndex>=0&&e.RowIndex<rows.Count)tree.Toggle(rows[e.RowIndex]);
            };
            compactTip.SetToolTip(list,Lang.T("Двойной щелчок → управление","Double-click → controls"));
            ProcessMenu.Attach(list,i=>i<rows.Count?rows[i]:null,p=>Expand(p),rules,archive,()=>Planner);
            list.ColumnHeaderMouseClick+=(s,e)=>{
                if(e.Button!=MouseButtons.Left)return;
                if(e.ColumnIndex==sort&&!descending){sort=-1;descending=true;}
                else{descending=e.ColumnIndex!=sort;sort=e.ColumnIndex;}
                Order();
            };
            list.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter&&list.CurrentCell!=null){e.Handled=true;Open(list.CurrentCell.RowIndex);}};
            stamp=Place(Ui.Label(Lang.T("Собираю замер…","Collecting a sample…"),9,Style.Muted),17,354,596,31,bl|br);
            Place(Ui.Button(Lang.T("Журнал","Log"),log),17,393,94,36,bl);
            Place(Ui.Button(TaskActions.Title,task),120,393,159,36,bl);
            Place(Ui.Button(Lang.T("В трей","To tray"),hide),362,393,91,36,br);
            Place(Ui.Button(Lang.T("Подробнее  →","Details  →"),()=>Expand(null),true),462,393,151,36,br);
        }
        void Open(int i){if(i>=0&&i<rows.Count&&!tree.Toggle(rows[i]))Expand(rows[i]);}
        double Value(Entry p){
            var group=p as ProcessGroup;
            if(group!=null){
                if(sort==FlagColumn)return group.Alert==null?0:group.Alert.Priority;
                if(sort==4)return group.Cores;
                if(sort==5)return group.Seconds;
            }
            if(sort==FlagColumn){Incident mark;return markers.TryGetValue(p.Pid,out mark)?mark.Priority:0;}
            Load l;history.TryGetValue(p.Key,out l);
            switch(sort){case 1:return p.Pid;case 2:case 3:return p.V[sort-2];case 4:return l==null?-1:l.Cores;case 5:return l==null?-1:l.Seconds;default:return LoadColors.Peak(p);}
        }
        IEnumerable<Instance> SortRows(IEnumerable<Instance> items){
            if(sort==0)return descending?items.OrderByDescending(x=>x.Name):items.OrderBy(x=>x.Name);
            return (descending?items.OrderByDescending(x=>Value((Entry)x)):items.OrderBy(x=>Value((Entry)x))).ThenBy(x=>x.Name);
        }
        void Order(){
            rows=tree.Build(sourceRows,SortRows,history,markers).Cast<Entry>().ToList();
            if(list.RowCount!=rows.Count)list.RowCount=rows.Count;
            foreach(DataGridViewColumn c in list.Columns)c.HeaderCell.SortGlyphDirection=c.Index!=sort?SortOrder.None:descending?SortOrder.Descending:SortOrder.Ascending;
            list.ClearSelection();list.Invalidate();
        }
        public void Failed(string text){status.Text=text;status.ForeColor=Style.Warn;}
        public void UpdateFrame(Frame frame,Snapshot snap,string message,Dictionary<int,Incident> flags=null){
            markers=flags??new Dictionary<int,Incident>();
            Trends.Observe(frame);
            cpu.Set(frame.T,frame.V[0]);gpu.Set(frame.T,frame.V[1]);
            int active=snap.Rows.Count(x=>x.Alerted);
            status.Text=message!=""?message:active>0?"CPU ! "+active:frame.V[0]<0?"…":Lang.T("Процессы","Processes");
            status.ForeColor=message!=""||active>0?Style.Warn:Style.Muted;
            stamp.Text=Frame.Local(frame.T).ToString("HH:mm:ss")+"   ·   "+frame.Rows.Count+Lang.T(" процессов   ·   RAM "," processes   ·   RAM ")+Style.Format(frame.V[2],2)+"   ·   VRAM "+Style.Format(frame.V[3],3);
            sourceRows=frame.Rows;history=snap.Rows.ToDictionary(x=>x.Process.Key);Order();
        }
    }
    static class Flex {
        // Layout is always derived from the original rectangles so DPI rounding never accumulates.
        public static void History(Dashboard d,float scale,Control chart,DataGridView grid,Control title){
            var initial=d.Size;
            var rects=d.Controls.Cast<Control>().ToDictionary(c=>c,c=>c.Bounds);
            d.MinimumSize=new Size((int)(1000*scale),(int)(510*scale));
            d.SizeChanged+=(s,e)=>{
                if(d.IsDisposed||d.Width<=0||d.Height<=0)return;
                d.SuspendLayout();
                int dw=d.ClientSize.Width-initial.Width,dh=d.ClientSize.Height-initial.Height,dy=(int)(dh*.39);
                try{
                    foreach(var pair in rects){
                        var c=pair.Key;var r=pair.Value;int y=(int)Math.Round(r.Y/scale),x=(int)Math.Round(r.X/scale);
                        if(c==chart){r.Width+=dw;r.Height+=dy;}
                        else if(c==grid){r.Y+=dy;r.Width+=dw;r.Height+=dh-dy;}
                        else if(y<45){
                            if(d.Integrated&&c==title){r.X=(int)(18*scale);r.Width=(int)(540*scale)+dw;}
                            else if(c==title)r.Width+=dw;
                            else if(x>400)r.X+=dw;
                            if(d.Integrated&&x==574)r.X=(int)(570*scale)+dw;
                        }else if(y<156){
                            int start=(int)(dw*(x-18)/1186.0);
                            int end=(int)(dw*(x+r.Width/scale-18)/1186.0);
                            r.X+=start;r.Width+=end-start;
                            if(dw<0&&y>125){
                                // Preserve space for Yesterday and both navigation arrows.
                                var xp=new[]{18,99,180,261,342,423,506,606,650,697,831};
                                var old=new[]{18,114,210,306,402,498,608,714,766,826,1010};
                                int i=Array.FindIndex(old,n=>Math.Abs(n-x)<=1);
                                if(i>=0){
                                    int left=(int)Math.Round(xp[i]*d.Width/1000.0);
                                    int right=(int)Math.Round((i==10?987:xp[i+1])*d.Width/1000.0);
                                    r.X=left;r.Width=right-left-(int)(4*scale);
                                }
                            }
                        }else if(y<400){
                            r.Y+=dy;
                            if(y<360||x==657)r.Width+=dw;
                            else if(x>700)r.X+=dw;
                        }else{
                            r.Y+=dh;if(x<50)r.Width+=dw;else r.X+=dw;
                        }
                        c.Bounds=r;
                    }
                }finally{d.ResumeLayout(true);}
            };
        }
        public static void Attach(Form f,Control child,float scale,int w,int h){
            var bounds=Screen.FromControl(f).WorkingArea;
            f.MinimumSize=new Size(Math.Min((int)(w*scale),bounds.Width-12),Math.Min((int)(h*scale),bounds.Height-12));
            child.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Bottom|AnchorStyles.Right;
        }
        public static void Window(Form form,int designWidth,int designHeight,bool center){
            form.FormBorderStyle=FormBorderStyle.Sizable;form.MaximizeBox=true;
            var original=form.ClientSize;
            var limits=Screen.FromControl(form).WorkingArea;
            double scale=(double)original.Width/designWidth;
            // WinForms may scale an owner-drawn list height twice at fractional DPI.
            if(center)foreach(var box in form.Controls.OfType<ListBox>())
                box.Height=(int)Math.Round((box.Left<462*scale?491:142)*scale);
            var initial=form.Controls.Cast<Control>().ToDictionary(c=>c,c=>c.Bounds);
            var frame=form.Size-form.ClientSize;
            form.AutoScroll=original.Width+frame.Width>limits.Width-16||original.Height+frame.Height>limits.Height-16;
            form.MinimumSize=new Size(Math.Min(limits.Width-16,original.Width+frame.Width),Math.Min(limits.Height-16,original.Height+frame.Height));
            form.ClientSizeChanged+=(s,e)=>{
                if(form.WindowState==FormWindowState.Minimized||form.IsDisposed)return;
                int dw=form.ClientSize.Width-original.Width,dh=form.ClientSize.Height-original.Height;
                if(form.TopLevel){dw=Math.Max(0,dw);dh=Math.Max(0,dh);}
                int leftDelta=Math.Min(0,dw/2);
                int headerDelta=Math.Min(0,dh/3);
                form.SuspendLayout();
                try{
                    foreach(var pair in initial){
                        var c=pair.Key;var r=pair.Value;
                        int x=(int)Math.Round(r.X/scale),y=(int)Math.Round(r.Y/scale);
                        if(center){
                            if(y<55){
                                if(x>=480)r.X+=dw;
                                else if(!form.TopLevel&&c is Label&&x>150){r.X=(int)(18*scale);r.Width+=(int)(170*scale)+Math.Min(0,dw);}
                            }
                            else if(y<132){
                                int idx=(int)Math.Round((x-18)/292.0);
                                r.X+=idx*dw/4;r.Width+=(idx+1)*dw/4-idx*dw/4;
                                foreach(Control card in c.Controls)card.Width=r.Width-(int)(20*scale);
                            }else if(y>670){r.Y+=dh;if(x>720)r.X+=dw;else r.Width+=dw;}
                            else if(x<462){
                                if(c is ListBox){r.Height+=dh;r.Width+=leftDelta;}
                                else if(c is TextBox)r.Width+=leftDelta;
                                else if(c is Button)r.X+=leftDelta;
                            }else{
                                r.X+=leftDelta;
                                if(!(c is Button))r.Width+=dw-leftDelta;
                                // Keep the diagnostics chart and its controls together. Only the list grows vertically.
                                if(y>310&&y<410)r.Height+=headerDelta;
                                if(y>=410&&y<520)r.Y+=headerDelta;
                                if(c is ListBox)r.Height+=dh-headerDelta;
                                else if(y>520)r.Y+=dh;
                            }
                        }else{
                            if(c is TextBox){r.Width+=dw;r.Height+=dh;}
                            else{
                                if(y>=420)r.Y+=dh;
                                if(x>450)r.X+=dw;
                                if(c is Label&&r.Width>original.Width/2&&y>=420)r.Width+=dw;
                                if(c is ComboBox)r.Width+=dw;
                            }
                        }
                        c.Bounds=r;
                    }
                }finally{form.ResumeLayout(true);}
            };
        }
    }
}

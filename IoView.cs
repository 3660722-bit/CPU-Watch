using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    sealed class IoSample {
        internal long Stamp=Stopwatch.GetTimestamp();
        internal long Time=Frame.Unix(DateTime.UtcNow);
        internal Dictionary<string,long[]> Disks,Adapters;
        internal Dictionary<int,DiskWrites> Processes;
        internal readonly Dictionary<string,string> Names=new Dictionary<string,string>();
        internal static IoSample Read(){
            var s=new IoSample();
            var disk=DiskSample.Read();if(disk!=null)s.Disks=disk.disks;
            try{s.Processes=DiskWrites.Read();}catch(Exception){}
            try{
                var adapters=new Dictionary<string,long[]>();
                foreach(var n in NetworkInterface.GetAllNetworkInterfaces()){
                    if(n.OperationalStatus!=OperationalStatus.Up||n.NetworkInterfaceType==NetworkInterfaceType.Loopback)continue;
                    try{
                        var info=n.GetIPStatistics();
                        adapters[n.Id]=new[]{info.BytesReceived,info.BytesSent};
                        s.Names[n.Id]=n.Name;
                    }catch(NetworkInformationException){}
                }
                s.Adapters=adapters;
            }catch(Exception){}
            return s;
        }
        internal static long Rate(long current,long previous,double seconds){
            if(seconds<.25||seconds>25||previous<0||current<previous)return -1;
            return (long)Math.Round((current-previous)/seconds);
        }
        internal double Interval(IoSample old){
            return old==null?0:(Stamp-old.Stamp)/(double)Stopwatch.Frequency;
        }
        internal long Device(IoSample old,bool net,string key,int i){
            if(old==null)return -1;
            var src=net?Adapters:Disks;var prev=net?old.Adapters:old.Disks;
            if(src==null||prev==null||src.Count==0||key==null&&src.Count!=prev.Count)return -1;
            long sum=0;bool found=false;
            foreach(var d in src){
                if(key!=null&&d.Key!=key)continue;
                long[] earlier;
                if(!prev.TryGetValue(d.Key,out earlier))return -1;
                long v=Rate(d.Value[i],earlier[i],Interval(old));
                if(v<0)return -1;
                sum+=v;found=true;
            }
            return found?sum:-1;
        }
        internal void Fill(IoSample old,Entry p,long[] values){
            DiskWrites a,b;
            if(old==null||old.Processes==null||Processes==null||p.Born<=0||
               !old.Processes.TryGetValue(p.Pid,out a)||!Processes.TryGetValue(p.Pid,out b)||
               a.Born!=p.Born||b.Born!=p.Born)return;
            double dt=Interval(old);
            values[3]=Rate(b.ReadBytes,a.ReadBytes,dt);values[4]=Rate(b.Bytes,a.Bytes,dt);
            if(b.Reads>=a.Reads&&b.Operations>=a.Operations&&a.Reads>=0&&a.Operations>=0)
                values[5]=Rate(b.Reads-a.Reads+b.Operations-a.Operations,0,dt);
        }
    }

    // Both directions share a scale. Leave holes for missing devices and gaps.
    sealed class RatePlot:Control {
        readonly bool net;
        readonly float scale;
        readonly List<long[]> points=new List<long[]>();
        readonly Color first,second;
        public RatePlot(bool network,float dpi){
            net=network;scale=dpi;DoubleBuffered=true;ResizeRedraw=true;BackColor=Style.Panel;
            first=net?Style.Mint:Style.Tones[5];second=net?Style.Tones[1]:Style.Tones[6];
        }
        int S(int v){return (int)Math.Round(v*scale);}
        internal void Clear(){points.Clear();Invalidate();}
        internal void Add(long t,long a,long b){
            points.RemoveAll(v=>v[0]<t-300);
            if(points.Count==0||points.Last()[0]<t)points.Add(new[]{t,a,b});
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;int w=Width,h=Height,bottom=h-S(19),top=S(26);
            if(w<100||bottom<=top)return;
            var last=points.LastOrDefault();long max=1;
            foreach(var v in points)max=Math.Max(max,Math.Max(v[1],v[2]));
            var flags=TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter;
            using(var pen=new Pen(Style.Line)){
                for(int j=0;j<=5;j++){int x=S(9)+(w-S(18))*j/5;g.DrawLine(pen,x,top,x,bottom);}
                for(int j=0;j<=2;j++){int y=top+(bottom-top)*j/2;g.DrawLine(pen,S(9),y,w-S(9),y);}
            }
            for(int k=1;k<=2;k++){
                var color=k==1?first:second;
                string label=(net?(k==1?"↓ RX":"↑ TX"):(k==1?"↓ Read":"↑ Write"))+"  "+Style.Format(last==null?-1:last[k],5);
                TextRenderer.DrawText(g,label,Font,new Rectangle(S(10)+(k-1)*w/2,0,w/2-S(12),top),color,flags);
                using(var pen=new Pen(color,Math.Max(1,scale))){
                    Point? prev=null;long time=0;
                    foreach(var v in points){
                        if(v[k]<0){prev=null;continue;}
                        int x=w-S(9)-(int)((last[0]-v[0])*(w-S(18))/300);
                        var pt=new Point(x,bottom-(int)((double)v[k]/max*(bottom-top)));
                        if(prev.HasValue&&v[0]-time<=25)g.DrawLine(pen,prev.Value,pt);
                        else g.DrawRectangle(pen,x-1,pt.Y-1,2,2);
                        prev=pt;time=v[0];
                    }
                }
            }
            string axis=last==null?"":Frame.Local(last[0]-300).ToString("HH:mm:ss")+"    "+Frame.Local(last[0]).ToString("HH:mm:ss");
            TextRenderer.DrawText(g,axis,Font,new Rectangle(S(9),bottom,w-S(18),h-bottom),Style.Muted,flags);
            if(last!=null&&(last[1]>=0||last[2]>=0))
                TextRenderer.DrawText(g,"Max "+Style.Format(max,5),Font,new Rectangle(S(9),bottom,w-S(18),h-bottom),Style.Muted,flags|TextFormatFlags.Right);
        }
    }

    sealed class IoView:Panel {
        sealed class Table:DataGridView { public Table(){DoubleBuffered=true;} }
        sealed class Item {
            public Entry Process;
            public long[] Values;
            public long Total {get{return Values[3]<0||Values[4]<0?-1:Values[3]+Values[4];}}
        }
        sealed class Device {
            internal string Id,Label;
            public override string ToString(){return Label;}
        }
        readonly float scale;
        readonly ComboBox[] outputs=new ComboBox[2];
        readonly RatePlot[] graphs=new RatePlot[2];
        readonly List<IoSample> samples=new List<IoSample>();
        readonly DataGridView grid=new Table();
        readonly TextBox filter=new TextBox();
        readonly Label info=Ui.Label("",9,Style.Muted);
        readonly Button capture;
        readonly List<Item> items=new List<Item>();
        List<Item> shown=new List<Item>();
        int sort=-1,generation;
        bool descending=true,changing,pending;
        long last;
        CancellationTokenSource cancel;
        string status;
        int S(int v){return (int)Math.Round(v*scale);}
        static string CaptureTitle {get{return Lang.T("Трафик PID · 60 с","PID traffic · 60 s");}}
        internal IoView(float dpi,Action<Instance> focus){
            scale=dpi;BackColor=Style.Bg;
            for(int i=0;i<2;i++){
                int n=i;
                var box=outputs[i]=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat,
                    BackColor=Style.Line,ForeColor=Style.Ink,AccessibleName=i==0?Lang.T("Диск","Disk"):Lang.T("Сетевой адаптер","Network adapter")};
                graphs[i]=new RatePlot(i==1,dpi);
                Controls.Add(box);Controls.Add(graphs[i]);
                SetDevices(i,null);box.SelectedIndexChanged+=(s,e)=>{if(!changing)Redraw(n);};
            }
            filter.BackColor=Style.Panel;filter.ForeColor=Style.Ink;filter.BorderStyle=BorderStyle.FixedSingle;
            filter.AccessibleName=Lang.T("Имя или PID","Name or PID");filter.TextChanged+=(s,e)=>Render();
            capture=Ui.Button(CaptureTitle,CaptureTraffic);
            Controls.AddRange(new Control[]{filter,info,capture,grid});
            grid.VirtualMode=true;grid.ReadOnly=true;grid.RowHeadersVisible=false;grid.MultiSelect=false;
            grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
            grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.AllowUserToResizeRows=grid.AllowUserToResizeColumns=false;
            grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight=S(30);grid.RowTemplate.Height=S(25);grid.ScrollBars=ScrollBars.Vertical;
            grid.BorderStyle=BorderStyle.None;grid.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;grid.EnableHeadersVisualStyles=false;
            grid.GridColor=Style.Line;grid.BackgroundColor=grid.DefaultCellStyle.BackColor=Style.Panel;
            grid.DefaultCellStyle.ForeColor=Style.Ink;grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(32,64,79);
            grid.DefaultCellStyle.SelectionForeColor=Style.Ink;
            grid.ColumnHeadersDefaultCellStyle.BackColor=grid.ColumnHeadersDefaultCellStyle.SelectionBackColor=Style.Line;
            grid.ColumnHeadersDefaultCellStyle.ForeColor=Style.Ink;grid.ColumnHeadersDefaultCellStyle.WrapMode=DataGridViewTriState.False;
            var titles=new[]{Lang.T("Процесс","Process"),"PID","CPU","Read","Write","IOPS","RAM","Handles","↓ RX","↑ TX"};
            var weights=new[]{212,68,75,119,119,67,95,85,116,116};
            var colors=new[]{Style.Ink,Style.Muted,Style.Mint,Style.Tones[5],Style.Tones[6],Style.Warn,Style.Tones[2],Style.Tones[9],Style.Mint,Style.Tones[1]};
            for(int i=0;i<titles.Length;i++){
                var col=grid.Columns[grid.Columns.Add("io"+i,titles[i])];col.FillWeight=weights[i];col.Resizable=DataGridViewTriState.False;
                col.SortMode=DataGridViewColumnSortMode.Programmatic;col.DefaultCellStyle.ForeColor=colors[i];
                col.HeaderCell.Style.BackColor=i%2==0?Style.Line:Color.FromArgb(37,53,72);
                if(i>0)col.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;
                if(i>=8)col.Visible=false;
            }
            grid.Columns[5].ToolTipText=Lang.T("Чтения и записи на диск в секунду","Disk reads and writes per second");
            grid.CellValueNeeded+=(s,e)=>{
                if(e.RowIndex<0||e.RowIndex>=shown.Count||e.ColumnIndex<0)return;
                var row=shown[e.RowIndex];int i=e.ColumnIndex;long v=row.Values[i];
                e.Value=i==0?row.Process.Name:v<0?"—":i==1||i==5||i==7?v.ToString():Style.Format(v,i==2?0:i==6?2:5);
            };
            grid.ColumnHeaderMouseClick+=(s,e)=>{
                if(e.ColumnIndex<0)return;
                descending=sort==e.ColumnIndex?!descending:e.ColumnIndex>1;sort=e.ColumnIndex;
                foreach(DataGridViewColumn c in grid.Columns)c.HeaderCell.SortGlyphDirection=c.Index==sort?(descending?SortOrder.Descending:SortOrder.Ascending):SortOrder.None;
                Render();
            };
            grid.CellDoubleClick+=(s,e)=>{if(e.RowIndex>=0&&e.RowIndex<shown.Count)focus(shown[e.RowIndex].Process);};
            Resize+=(s,e)=>Arrange();
#if STORE
            capture.Visible=false;
#endif
        }
        void Arrange(){
            int gap=S(8),w=(Width-gap)/2,h=Math.Max(S(78),Math.Min(S(178),Height/4));
            for(int i=0;i<2;i++){
                outputs[i].SetBounds(i*(w+gap),0,w,S(26));
                graphs[i].SetBounds(i*(w+gap),outputs[i].Bottom+gap,w,h);
            }
            int y=graphs[0].Bottom+gap;
            filter.SetBounds(0,y+S(4),Math.Min(w/2,S(215)),filter.PreferredHeight);
            capture.SetBounds(Width-S(185),y,S(185),S(30));
#if STORE
            int end=Width;
#else
            int end=capture.Left-gap;
#endif
            info.SetBounds(filter.Right+gap,y,end-filter.Right-gap,S(30));
            grid.SetBounds(0,y+S(37),Width,Math.Max(1,Height-y-S(37)));
        }
        string Key(int index){var d=outputs[index].SelectedItem as Device;return d==null?null:d.Id;}
        void SetDevices(int index,IoSample sample){
            var box=outputs[index];var id=Key(index);
            var list=new List<Device>{new Device{Label=index==0?Lang.T("Все диски","All disks"):Lang.T("Все адаптеры","All adapters")}};
            if(sample!=null){
                var src=index==0?sample.Disks:sample.Adapters;
                if(src==null)return;
                foreach(var k in src.Keys.OrderBy(k=>k))list.Add(new Device{Id=k,Label=index==0?Lang.T("Диск","Disk")+" "+k:sample.Names[k]});
            }
            if(list.Count==box.Items.Count&&list.Select((v,i)=>v.Id==((Device)box.Items[i]).Id&&v.Label==box.Items[i].ToString()).All(v=>v))return;
            changing=true;box.BeginUpdate();
            try{box.Items.Clear();box.Items.AddRange(list.ToArray());box.SelectedIndex=Math.Max(0,list.FindIndex(v=>v.Id==id));}
            finally{box.EndUpdate();changing=false;}
            Redraw(index);
        }
        void Redraw(int index){
            graphs[index].Clear();IoSample old=null;
            foreach(var s in samples){Plot(index,s,old);old=s;}
        }
        void Plot(int i,IoSample s,IoSample old){
            var key=Key(i);graphs[i].Add(s.Time,s.Device(old,i==1,key,0),s.Device(old,i==1,key,1));
        }
        internal async void UpdateSample(Frame frame){
            long now=Frame.Unix(DateTime.UtcNow);
            if(!Visible||pending||now<=last)return;
            int version=generation;last=now;pending=true;
            try{
                var next=await Task.Run(()=>IoSample.Read());
                if(IsDisposed||version!=generation||!Visible)return;
                var old=samples.LastOrDefault();
                samples.RemoveAll(v=>v.Time<next.Time-300);samples.Add(next);
                for(int i=0;i<2;i++){SetDevices(i,next);Plot(i,next,old);}
                items.Clear();
                if(frame!=null&&frame.T>=next.Time-25)foreach(var p in frame.Rows){
                    var values=new[]{0L,p.Pid,p.V[0],-1,-1,-1,p.V[2],p.V[9],-1,-1};
                    next.Fill(old,p,values);
                    items.Add(new Item{Process=p,Values=values});
                }
                Render();
            }catch(Exception ex){if(!IsDisposed&&version==generation)info.Text=ex.Message;}
            finally{if(version==generation)pending=false;}
        }
        void Render(){
            string key=grid.CurrentRow!=null&&grid.CurrentRow.Index<shown.Count?shown[grid.CurrentRow.Index].Process.Key:null;
            int top=grid.FirstDisplayedScrollingRowIndex;
            string q=filter.Text.Trim();
            var rows=items.Where(r=>q==""||r.Process.Name.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0||r.Process.Pid.ToString().Contains(q));
            foreach(var row in items)SetTraffic(row);
            if(sort==0)shown=(descending?rows.OrderByDescending(r=>r.Process.Name):rows.OrderBy(r=>r.Process.Name)).ThenBy(r=>r.Process.Pid).ToList();
            else shown=rows.OrderByDescending(r=>sort<0?r.Total>=0:r.Values[sort]>=0)
                .ThenByDescending(r=>sort<0?r.Total:descending?r.Values[sort]:-r.Values[sort]).ThenByDescending(r=>r.Values[2]).ThenBy(r=>r.Process.Pid).ToList();
            grid.SuspendLayout();
            try{
                if(grid.RowCount!=shown.Count)grid.RowCount=shown.Count;
                int pick=key==null?-1:shown.FindIndex(r=>r.Process.Key==key);
                if(pick>=0&&grid.CurrentCell!=null&&grid.CurrentCell.RowIndex!=pick)grid.CurrentCell=grid[0,pick];
                if(top>=0&&top<shown.Count&&grid.FirstDisplayedScrollingRowIndex!=top)grid.FirstDisplayedScrollingRowIndex=top;
                grid.Invalidate();
            }finally{grid.ResumeLayout();}
            var latest=samples.LastOrDefault();
            info.Text=filter.AccessibleName+"   "+shown.Count+" / "+items.Count+"   ·   "+(status??(latest==null||samples.Count<2?Lang.T("Ожидаю второй замер…","Waiting for second sample…"):
                latest.Processes==null?Lang.T("Нет данных по дискам","Disk data unavailable"):Frame.Local(latest.Time).ToString("HH:mm:ss")));
        }
        NetworkMeasure.Batch traffic;
        void SetTraffic(Item row){
            long[] rates=null;
            bool valid=traffic!=null&&traffic.Lookup(row.Process,out rates);
            if(!valid){row.Values[8]=row.Values[9]=-1;return;}
            row.Values[8]=rates[0];row.Values[9]=rates[1];
        }
        async void CaptureTraffic(){
            if(cancel!=null){cancel.Cancel();return;}
            var stop=cancel=new CancellationTokenSource();
            int version=generation;
            capture.Text=Lang.T("Остановить","Stop");
            status=Lang.T("Ожидаю разрешения Windows…","Waiting for Windows permission…");traffic=null;
            grid.Columns[8].Visible=grid.Columns[9].Visible=true;Render();
            try{
                await NetworkMeasure.Live(stop.Token,b=>{
                    if(IsDisposed||generation!=version||stop.IsCancellationRequested)return;
                    traffic=b;
                    status=b.Done?Lang.T("Среднее за 60 с","60 s average")+(b.Lost>0?" · ETW −"+b.Lost:""):
                        Lang.T("Среднее","Average")+" TCP + UDP   ·   "+b.Seconds+" / 60 s";
                    Render();
                });
            }catch(Exception ex){
                if(!IsDisposed&&generation==version){
                    status=stop.IsCancellationRequested?Lang.T("Замер остановлен","Capture stopped"):ex.Message;traffic=null;
                }
            }finally{
                stop.Dispose();
                if(!IsDisposed&&generation==version){cancel=null;capture.Text=CaptureTitle;Render();}
            }
        }
        internal void Reset(){
            generation++;pending=false;last=0;status=null;traffic=null;
            if(cancel!=null){cancel.Cancel();cancel=null;}
            capture.Text=CaptureTitle;
            samples.Clear();items.Clear();shown.Clear();grid.RowCount=0;
            if(sort>=8){grid.Columns[sort].HeaderCell.SortGlyphDirection=SortOrder.None;sort=-1;}
            grid.Columns[8].Visible=grid.Columns[9].Visible=false;
            foreach(var g in graphs)g.Clear();
        }
        protected override void Dispose(bool disposing){
            if(disposing){generation++;if(cancel!=null)cancel.Cancel();}
            base.Dispose(disposing);
        }
    }
}

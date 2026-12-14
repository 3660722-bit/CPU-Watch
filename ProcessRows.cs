using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    // Display-only rows never become a target for process actions or archive queries.
    sealed class ProcessGroup:Entry {
        public readonly List<Instance> Children;
        public Incident Alert;
        public int Running,Unknown;
        public double Seconds;
        public double Cores;
        public bool Open;
        public ProcessGroup(List<Instance> members,bool open,Dictionary<string,Load> loads,Dictionary<int,Incident> alerts,Func<Instance,int> state){
            Name=members[0].Name;Pid=-1;Children=members;Open=open;
            First=members[0].First;Parent=members[0].Parent;
            V[1]=-1;
            foreach(var p in members){
                Merge(p);
                int live=state==null?1:state(p);
                if(live>0)Running++;else if(live<0)Unknown++;
                Incident marker;
                if(live>0&&alerts!=null&&alerts.TryGetValue(p.Pid,out marker)&&(Alert==null||marker.Priority>Alert.Priority))Alert=marker;
                if(Parent!=null&&(p.Parent==null||p.Parent.Pid!=Parent.Pid||p.Parent.Born!=Parent.Born))Parent=null;
                var row=p as Entry;
                if(row==null)continue;
                for(int m=0;m<V.Length;m++){
                    // A GPU reading is a per-process engine peak. Summing peaks of
                    // different engines can give a misleading utilization above 100%.
                    if(m==1)V[m]=Math.Max(V[m],row.V[m]);
                    else V[m]=V[m]<0||row.V[m]<0?-1:V[m]+row.V[m];
                }
                Load load;
                if(loads!=null&&loads.TryGetValue(p.Key,out load)){
                    Seconds=Math.Max(Seconds,load.Seconds);Cores+=load.Cores;
                }
            }
            V[0]=Math.Min(10000,V[0]);
        }
    }

    sealed class ProcessRows {
        readonly HashSet<string> open=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> expanded=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly DataGridView grid;
        readonly Func<int,Instance> at;
        readonly Action refresh;
        readonly int size;
        readonly ProcessIcons icons;
        public int Count {get;private set;}
        public ProcessRows(DataGridView table,Func<int,Instance> lookup,Action redraw,float dpi){
            grid=table;at=lookup;refresh=redraw;size=(int)Math.Round(16*dpi);
            icons=new ProcessIcons(grid);
            grid.CellPainting+=Draw;
            grid.CellToolTipTextNeeded+=(s,e)=>{
                if(e.RowIndex<0||e.ColumnIndex<0)return;
                var p=at(e.RowIndex);if(p==null)return;
                var group=p as ProcessGroup;
                if(group!=null){
                    e.ToolTipText=Title(p)+"\n"+(group.Children[0] is Entry?
                        Lang.T("Нажмите, чтобы раскрыть. CPU и память суммируются. GPU и время нагрузки — максимум среди процессов.",
                            "Click to expand. CPU and memory are totals. GPU and load duration show the highest individual values."):
                        Lang.T("Нажмите, чтобы увидеть отдельные запуски.","Click to see individual runs."));
                }else if(e.ColumnIndex==0){
                    e.ToolTipText=p.Name+"  ·  PID "+p.Pid+"\nParent  ·  "+Parent(p);
                }
            };
            grid.KeyDown+=(s,e)=>{
                if(grid.CurrentCell==null)return;
                var group=at(grid.CurrentCell.RowIndex) as ProcessGroup;
                if(group==null)return;
                if(e.KeyCode==Keys.Space||e.KeyCode==Keys.Left&&group.Open||e.KeyCode==Keys.Right&&!group.Open){
                    e.SuppressKeyPress=true;Toggle(group);
                }
            };
        }
        public static string Parent(Instance p){return p.Parent==null?"—":p.Parent.Label;}
        public static string Title(Instance p){
            var group=p as ProcessGroup;
            return group==null?p.Name:(group.Open?"▾ ":"▸ ")+p.Name+" ("+group.Children.Count+")";
        }
        public void Reveal(Instance p){if(p!=null)open.Add(p.Name);}
        public bool Toggle(Instance p){
            var group=p as ProcessGroup;if(group==null)return false;
            if(!open.Remove(p.Name))open.Add(p.Name);
            refresh();
            return true;
        }
        public List<Instance> Build(IEnumerable<Instance> source,Func<IEnumerable<Instance>,IEnumerable<Instance>> sort,
            Dictionary<string,Load> loads=null,Dictionary<int,Incident> alerts=null,Func<Instance,int> state=null){
            expanded.Clear();Count=0;
            var roots=new List<Instance>();
            foreach(var family in source.GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase)){
                int n=family.Count();Count+=n;
                if(n==1){roots.Add(family.First());continue;}
                bool show=open.Contains(family.Key);
                if(show)expanded.Add(family.Key);
                roots.Add(new ProcessGroup(family.ToList(),show,loads,alerts,state));
            }
            var result=new List<Instance>();
            foreach(var p in sort(roots)){
                result.Add(p);
                var group=p as ProcessGroup;
                if(group!=null&&group.Open)result.AddRange(sort(group.Children));
            }
            return result;
        }
        void Draw(object sender,DataGridViewCellPaintingEventArgs e){
            if(e.ColumnIndex!=0||e.RowIndex<0)return;
            var p=at(e.RowIndex);if(p==null)return;
            var group=p as ProcessGroup;
            var g=e.Graphics;var r=e.CellBounds;
            e.Paint(e.ClipBounds,DataGridViewPaintParts.Background|DataGridViewPaintParts.SelectionBackground|DataGridViewPaintParts.Border|DataGridViewPaintParts.Focus);
            int mid=r.Top+r.Height/2,x=r.Left+size/2;
            if(group!=null){
                int d=Math.Max(3,size/5);
                using(var pen=new Pen(Style.Mint,Math.Max(1,size/8))){
                    if(group.Open)g.DrawLines(pen,new[]{new Point(x-d,mid-2),new Point(x,mid+2),new Point(x+d,mid-2)});
                    else g.DrawLines(pen,new[]{new Point(x-2,mid-d),new Point(x+2,mid),new Point(x-2,mid+d)});
                }
            }else if(expanded.Contains(p.Name)){
                x+=size;
                using(var pen=new Pen(Style.Line))g.DrawLines(pen,new[]{new Point(x-size,r.Top),new Point(x-size,mid),new Point(x-3,mid)});
            }
            x+=size/2;
            var icon=icons.Get(group==null?p:group.Children[0]);
            if(icon!=null)g.DrawImage(icon,x,mid-size/2,size,size);
            else g.DrawIcon(SystemIcons.Application,new Rectangle(x,mid-size/2,size,size));
            x+=size+5;
            var color=(e.State&DataGridViewElementStates.Selected)!=0?Style.Mint:e.CellStyle.ForeColor;
            var area=new Rectangle(x,r.Top,Math.Max(1,r.Right-x-5),r.Height);
            var flags=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
            if(group!=null){
                string n="("+group.Children.Count+")";
                int nameWidth=TextRenderer.MeasureText(g,p.Name,e.CellStyle.Font,Size.Empty,flags).Width;
                int countWidth=TextRenderer.MeasureText(g,n,e.CellStyle.Font,Size.Empty,flags).Width;
                area.Width=Math.Max(1,Math.Min(area.Width-countWidth-5,nameWidth+1));
                TextRenderer.DrawText(g,n,e.CellStyle.Font,new Rectangle(area.Right+4,r.Top,countWidth+1,r.Height),Style.Muted,flags);
            }
            TextRenderer.DrawText(g,p.Name,e.CellStyle.Font,area,color,flags|TextFormatFlags.EndEllipsis);
            e.Handled=true;
        }
    }

    // Only paint requests enqueue work. No extra polling or stored executable paths.
    sealed class ProcessIcons {
        readonly DataGridView grid;
        readonly Queue<Instance> pending=new Queue<Instance>();
        readonly Dictionary<string,Bitmap> byRun=new Dictionary<string,Bitmap>();
        readonly Dictionary<string,Bitmap> byPath=new Dictionary<string,Bitmap>(StringComparer.OrdinalIgnoreCase);
        bool busy,disposed;
        public ProcessIcons(DataGridView owner){
            grid=owner;
            grid.Disposed+=(s,e)=>{disposed=true;Clear();};
        }
        void Clear(){
            foreach(var icon in byPath.Values)if(icon!=null)icon.Dispose();
            byRun.Clear();byPath.Clear();pending.Clear();
        }
        public Bitmap Get(Instance p){
            if(disposed||!grid.Visible||p.Pid<=0||p.Born<=0)return null;
            Bitmap value;
            if(byRun.TryGetValue(p.Key,out value))return value;
            if(pending.Count>=100)return null;
            if(byRun.Count>=1024||byPath.Count>=192)Clear();
            byRun.Add(p.Key,null);pending.Enqueue(p);
            if(!busy)Drain();
            return null;
        }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
        static extern uint ExtractIconEx(string path,int index,IntPtr large,out IntPtr small,uint count);
        [DllImport("user32.dll")]static extern bool DestroyIcon(IntPtr icon);
        static Bitmap Read(string path){
            try{
                if(path.Length<4||path[1]!=':'||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
                    new DriveInfo(path.Substring(0,3)).DriveType!=DriveType.Fixed)return null;
                IntPtr h;
                if(ExtractIconEx(path,0,IntPtr.Zero,out h,1)!=1||h==IntPtr.Zero)return null;
                try{using(var ico=Icon.FromHandle(h))return ico.ToBitmap();}
                finally{DestroyIcon(h);}
            }catch(Exception){return null;}
        }
        async void Drain(){
            busy=true;
            try{
                while(!disposed&&pending.Count>0){
                    var item=pending.Dequeue();
                    var path=await Task.Run(()=>ProcessMenu.ImagePath(item));
                    if(disposed||String.IsNullOrEmpty(path))continue;
                    Bitmap icon;
                    if(!byPath.TryGetValue(path,out icon)){
                        icon=await Task.Run(()=>Read(path));
                        if(disposed){if(icon!=null)icon.Dispose();return;}
                        byPath[path]=icon;
                    }
                    byRun[item.Key]=icon;
                }
            }catch(Exception){pending.Clear();}
            finally{
                busy=false;
                if(!disposed&&grid.IsHandleCreated&&grid.ColumnCount>0)grid.InvalidateColumn(0);
            }
        }
    }
}

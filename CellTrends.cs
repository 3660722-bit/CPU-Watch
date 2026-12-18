using System;
using System.Collections.Generic;
using System.Drawing;

namespace CpuWatch {
    // Only percentages and lifetime IDs survive a refresh. No Frame, icon or process references.
    sealed class CellTrends {
        internal const int Seconds=120;
        internal const int Limit=61;
        internal struct Pair {
            public long Born;
            public short Cpu,Gpu;
        }
        internal sealed class Slot {
            public long Time;
            readonly Dictionary<int,Pair> values=new Dictionary<int,Pair>();
            public void Reset(long time){Time=time;values.Clear();}
            public void Put(int pid,long born,long[] v){
                if(born<=0||pid<=0)return;
                values[pid]=new Pair{Born=born,Cpu=(short)Math.Max(-1,Math.Min(10000,v[0])),Gpu=(short)Math.Max(-1,Math.Min(10000,v[1]))};
            }
            int Single(Instance p,int m){
                Pair v;
                if(!values.TryGetValue(p.Pid,out v)||p.Born!=v.Born)return -1;
                return m==0?v.Cpu:v.Gpu;
            }
            public int Value(Instance p,int m){
                var group=p as ProcessGroup;
                if(group==null)return Single(p,m);
                int total=-1;
                foreach(var child in group.Children){
                    Pair value;
                    if(!values.TryGetValue(child.Pid,out value)||value.Born!=child.Born)continue;
                    // A member with an unknown CPU value invalidates the sum.
                    if(m==0&&value.Cpu<0)return -1;
                    total=m==0?Math.Min(10000,Math.Max(total,0)+value.Cpu):Math.Max(total,value.Gpu);
                }
                return total;
            }
        }
        readonly List<Slot> samples=new List<Slot>(Limit);
        readonly int[] heights=new int[Limit];
        internal int Count {get{return samples.Count;}}
        internal Slot Append(long time){
            if(Count>0&&time<=samples[Count-1].Time){
                if(time==samples[Count-1].Time)return null;
                samples.Clear();
            }
            Slot next=null;
            while(Count>0&&(Count>=Limit||time-samples[0].Time>Seconds)){
                next=samples[0];samples.RemoveAt(0);
            }
            if(next==null)next=new Slot();
            next.Reset(time);samples.Add(next);return next;
        }
        public void Observe(Frame frame){
            var slot=Append(frame.T);
            if(slot!=null)foreach(var p in frame.Rows)slot.Put(p.Pid,p.Born,p.V);
        }
        public static string Hint {get{return Lang.T("Фон · до 2 мин, масштаб по пику строки. В группе CPU суммируется, GPU по максимуму.","Background · up to 2 min, scaled to row peak. Groups sum CPU and take peak GPU.");}}
        // The same row can move on each sort. Resolve by lifetime, never by row number.
        public void Draw(Graphics g,Rectangle cell,Instance row,int metric,Color tone){
            if(Count<2||cell.Height<6||cell.Width<6)return;
            int peak=0;
            for(int i=0;i<Count;i++){
                heights[i]=samples[i].Value(row,metric);
                peak=Math.Max(peak,heights[i]);
            }
            if(peak==0)return;
            long span=Math.Max(20,samples[Count-1].Time-samples[0].Time);
            int ceiling=Math.Max(100,peak),bottom=cell.Bottom-2,height=cell.Height-5;
            // Fade under the right-aligned text. The newest part remains visible.
            using(var fill=new System.Drawing.Drawing2D.LinearGradientBrush(cell,Color.FromArgb(49,tone),Color.FromArgb(23,tone),0f))
            using(var lineInk=new System.Drawing.Drawing2D.LinearGradientBrush(cell,Color.FromArgb(114,tone),Color.FromArgb(39,tone),0f))
            using(var edge=new Pen(lineInk)){
                int start=0;
                while(start<Count){
                    if(heights[start]<0){start++;continue;}
                    int end=start;
                    while(end+1<Count&&heights[end+1]>=0&&samples[end+1].Time-samples[end].Time<=25)end++;
                    if(end>start){
                        var line=new Point[end-start+1];
                        for(int j=start;j<=end;j++){
                            int x=cell.Right-2-(int)((samples[Count-1].Time-samples[j].Time)*(cell.Width-3)/span);
                            int y=bottom-(int)Math.Round(height*heights[j]/(double)ceiling);
                            line[j-start]=new Point(x,y);
                        }
                        var area=new Point[line.Length+2];line.CopyTo(area,0);
                        area[line.Length]=new Point(line[line.Length-1].X,bottom);
                        area[line.Length+1]=new Point(line[0].X,bottom);
                        g.FillPolygon(fill,area);g.DrawLines(edge,line);
                    }
                    start=end+1;
                }
            }
        }
    }
}

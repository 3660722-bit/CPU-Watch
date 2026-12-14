using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    sealed class CoreInfo {
        public int Package, Number;
        // Map labels count physical cores. Windows preference APIs address logical processors.
        public int Logical=-1;
        public int[] Siblings;
        public string Kind="";
        public string[] Threads;
        public string Label {get{return Kind+Number.ToString("00");}}
        public double Load=-1,RecentMean=-1,ClassMean=-1;
        public double Seconds;
    }
    sealed class CoreReader {
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetLogicalProcessorInformationEx(int relation,IntPtr buffer,ref int size);
        [DllImport("kernel32.dll")]
        static extern bool GetNumaProcessorNodeEx(ref uint processor,out ushort node);
        sealed class Mask {
            public int Class;
            public List<int> Threads=new List<int>();
        }
        // x64 SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX, followed by PROCESSOR_RELATIONSHIP.
        static List<Mask> Masks(int relation){
            var result=new List<Mask>();
            int bytes=0;
            GetLogicalProcessorInformationEx(relation,IntPtr.Zero,ref bytes);
            if(bytes<=0||IntPtr.Size!=8)throw new InvalidOperationException();
            var buffer=Marshal.AllocHGlobal(bytes);
            try{
                if(!GetLogicalProcessorInformationEx(relation,buffer,ref bytes))throw new InvalidOperationException();
                for(int pos=0;pos<bytes;){
                    if(bytes-pos<32)throw new InvalidOperationException();
                    int size=Marshal.ReadInt32(buffer,pos+4),groups=(ushort)Marshal.ReadInt16(buffer,pos+30);
                    if(groups<1||size<32+16*groups||size>bytes-pos)throw new InvalidOperationException();
                    var row=new Mask{Class=Marshal.ReadByte(buffer,pos+9)};
                    for(int g=0;g<groups;g++){
                        int start=pos+32+g*16;
                        ulong bits=(ulong)Marshal.ReadInt64(buffer,start);
                        int group=(ushort)Marshal.ReadInt16(buffer,start+8);
                        for(int j=0;j<64;j++)if((bits&(1UL<<j))!=0)row.Threads.Add(group*64+j);
                    }
                    if(row.Threads.Count>0)result.Add(row);
                    pos+=size;
                }
            }finally{Marshal.FreeHGlobal(buffer);}
            return result.OrderBy(m=>m.Threads.Min()).ToList();
        }
        static CoreInfo[] Topology(out string[] order){
            order=null;
            var packages=Masks(3);
            var cores=Masks(0);
            var nodes=new Dictionary<int,int>();
            var names=new Dictionary<int,string>();
            foreach(int id in cores.SelectMany(c=>c.Threads).OrderBy(i=>i)){
                uint key=(uint)((id>>6)|((id&63)<<16));ushort node;
                if(!GetNumaProcessorNodeEx(ref key,out node)||node==65535)throw new InvalidOperationException();
                int next;nodes.TryGetValue(node,out next);
                names.Add(id,node+","+next);
                nodes[node]=next+1;
            }
            order=names.OrderBy(p=>p.Key).Select(p=>p.Value).ToArray();
            var items=new List<CoreInfo>();
            foreach(var core in cores){
                int slot=packages.FindIndex(p=>core.Threads.All(p.Threads.Contains));
                if(slot<0)throw new InvalidOperationException();
                items.Add(new CoreInfo{Package=slot,Number=items.Count,Siblings=core.Threads.ToArray(),Logical=core.Threads.Count==1?core.Threads[0]:-1,Threads=core.Threads.Select(t=>names[t]).ToArray()});
            }
            foreach(var group in items.GroupBy(c=>c.Package)){
                var levels=group.Select(c=>cores[c.Number].Class).Distinct().OrderBy(n=>n).ToArray();
                if(levels.Length==2)foreach(var c in group)c.Kind=cores[c.Number].Class==levels[1]?"P":"E";
            }
            return items.ToArray();
        }
        internal static CoreInfo[] PhysicalCores(){
            if(GetActiveProcessorGroupCount()!=1)return new CoreInfo[0];
            string[] order;
            return Topology(out order);
        }
        public struct Counter {
            public long Time,Idle,Total;
            public Counter(long time,long idle){Time=Total=time;Idle=idle;}
            public Counter(long time,long idle,long total){Time=time;Idle=idle;Total=total;}
        }
        public static double Average(string[] threads,Dictionary<string,Counter> before,Dictionary<string,Counter> now,int seconds=10){
            if(threads.Length==0||before==null)return -1;
            double sum=0;
            foreach(string k in threads){
                Counter a,b;
                if(!before.TryGetValue(k,out a)||!now.TryGetValue(k,out b))return -1;
                long delta=b.Time-a.Time,idle=b.Idle-a.Idle;
                // Idle cores may report their elapsed ticks late. Subtract idle
                // from the same core's kernel + user counters, not the wall clock.
                long total=b.Total-a.Total;
                if(delta<2500000||delta>Math.Max(3,seconds*1.5)*10000000||idle<0||total<0||idle>total+2000000)return -1;
                sum+=Math.Max(0,Math.Min(100,100.0*(total-idle)/delta));
            }
            return sum/threads.Length;
        }
        CoreInfo[] layout;
        Dictionary<string,Counter> previous;
        public bool LogicalOnly {get;private set;}
        public string Model {get;private set;}
        // SystemProcessorPerformanceInformation, x64: one 48-byte record per logical CPU.
        // Use this path only when the OS has one group with a known thread order.
        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int kind,[Out] long[] rows,int bytes,out int returned);
        [DllImport("kernel32.dll")]
        static extern ushort GetActiveProcessorGroupCount();
        long[] cpuTimes;
        string[] order;
        public bool Fast {get{return cpuTimes!=null;}}
        public CoreInfo[] Read(int seconds=1,bool fastOnly=false){
            if(Model==null){
                Model="CPU";
                try{
                    using(var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")){
                        var text=key.GetValue("ProcessorNameString") as string;
                        if(!String.IsNullOrWhiteSpace(text))Model=text.Replace("(R)","").Replace("(TM)","").Trim();
                    }
                }catch(Exception){}
                try{
                    if(GetActiveProcessorGroupCount()==1){
                        layout=Topology(out order);
                        if(order.Length>0)cpuTimes=new long[6*order.Length];
                    }
                }catch(Exception){cpuTimes=null;}
            }
            var now=new Dictionary<string,Counter>(order==null?0:order.Length);
            if(cpuTimes!=null){
                int bytes=cpuTimes.Length*8,returned;
                try{
                    if(NtQuerySystemInformation(8,cpuTimes,bytes,out returned)==0&&returned==bytes){
                        long stamp=DateTime.UtcNow.Ticks;
                        for(int i=0;i<order.Length;i++)now[order[i]]=new Counter(stamp,cpuTimes[i*6],cpuTimes[i*6+1]+cpuTimes[i*6+2]);
                    }
                }catch(EntryPointNotFoundException){}
                if(now.Count==0){cpuTimes=null;previous=null;}
            }
            if(cpuTimes==null){
                if(fastOnly)return new CoreInfo[0];
                using(var q=new ManagementObjectSearcher("SELECT Name,Timestamp_Sys100NS,PercentIdleTime FROM Win32_PerfRawData_Counters_ProcessorInformation"))
                using(var rows=q.Get())foreach(ManagementBaseObject item in rows)using(item){
                    string key=(string)item["Name"];int num;
                    if(key.Contains(",")&&Int32.TryParse(key.Substring(key.IndexOf(',')+1),out num)&&item["PercentIdleTime"]!=null)
                        now[key]=new Counter(Convert.ToInt64(item["Timestamp_Sys100NS"]),Convert.ToInt64(item["PercentIdleTime"]));
                }
                if(now.Count==0)throw new InvalidOperationException();
                if(layout==null||previous==null||now.Count!=previous.Count||!previous.Keys.All(now.ContainsKey)){
                    try{layout=Topology(out order);}catch(Exception){layout=null;}
                    LogicalOnly=layout==null||!new HashSet<string>(layout.SelectMany(c=>c.Threads)).SetEquals(now.Keys);
                    if(LogicalOnly)layout=now.Keys.OrderBy(k=>Int32.Parse(k.Split(',')[0])).ThenBy(k=>Int32.Parse(k.Split(',')[1]))
                        .Select((k,i)=>new CoreInfo{Number=i,Threads=new[]{k}}).ToArray();
                    previous=null;
                }
            }
            var values=layout.Select(c=>new CoreInfo{Package=c.Package,Number=c.Number,Logical=c.Logical,Siblings=c.Siblings,Kind=c.Kind,Threads=c.Threads,
                Seconds=previous==null?0:(now[c.Threads[0]].Time-previous[c.Threads[0]].Time)/1e7,
                Load=Average(c.Threads,previous,now,seconds)}).ToArray();
            previous=now;
            return values;
        }
    }

    // Owned by the UI thread. Each slot holds one actual interval and
    // hundredths of a percent per physical core. No process snapshots.
    sealed class CoreHistory {
        const int Capacity=301;
        readonly double[] widths=new double[Capacity];
        readonly ushort[] loads;
        readonly int count;
        int head,used;
        public readonly CoreInfo[] Values;
        public int StorageBytes {get{return widths.Length*8+loads.Length*2;}}
        public CoreHistory(CoreInfo[] layout){
            Values=layout;count=layout.Length;
            loads=new ushort[count*Capacity];
        }
        public bool Matches(CoreInfo[] cores){
            if(cores.Length!=count)return false;
            for(int i=0;i<count;i++)if(cores[i].Threads!=Values[i].Threads)return false;
            return true;
        }
        public void Add(CoreInfo[] cores){
            double seconds=cores[0].Seconds;
            if(seconds<0.25||seconds>3){used=0;return;}
            widths[head]=seconds;
            for(int i=0;i<count;i++){
                double v=cores[i].Load;
                loads[head*count+i]=v<0?ushort.MaxValue:(ushort)Math.Round(v*100);
            }
            head=(head+1)%Capacity;
            if(used<Capacity)used++;
        }
        public CoreInfo[] Average(int seconds){
            for(int i=0;i<count;i++){
                double total=0,span=0;
                for(int j=0;j<used&&span<seconds;j++){
                    int slot=(head+Capacity-1-j)%Capacity;
                    ushort value=loads[slot*count+i];
                    if(value==ushort.MaxValue)break;
                    double dt=Math.Min(widths[slot],seconds-span);
                    total+=value*dt;span+=dt;
                }
                // Fractional sample widths can round a saturated engine just above 100.
                Values[i].Load=span>0?Math.Min(100,total/(span*100)):-1;
                Values[i].Seconds=span;
            }
            return Values;
        }
    }

    sealed partial class CoreMap:ScrollableControl {
        int period=1;
        CoreHistory history;
        double elapsed;
        GpuReader gpu;
        GpuFrame[] cards=new GpuFrame[0];
        CoreHistory[] gpuHistory=new CoreHistory[0];
        void UpdateCards(GpuFrame[] sample){
            if(gpuHistory.Length!=sample.Length)gpuHistory=new CoreHistory[sample.Length];
            for(int i=0;i<sample.Length;i++){
                var engines=sample[i].Engines;
                var ring=gpuHistory[i];
                if(ring==null||!ring.Matches(engines))gpuHistory[i]=ring=new CoreHistory(engines);
                ring.Add(engines);
                sample[i].Engines=ring.Values;
            }
            cards=sample;
        }
        void Redraw(){
            foreach(var ring in gpuHistory)ring.Average(period);
            if(history!=null)Display(history.Average(period),model,logical);
        }
        static void Release(GpuReader source){
            System.Threading.ThreadPool.QueueUserWorkItem(_=>source.Dispose());
        }
        void StopReaders(){
            reader=null;history=null;elapsed=0;
            var old=gpu;gpu=null;
            if(old!=null&&!sampling)Release(old);
            cards=new GpuFrame[0];gpuHistory=new CoreHistory[0];
        }
        public void SetPeriod(int seconds){
            if(period==seconds)return;
            period=seconds;elapsed=0;
            Redraw();
        }
        readonly float dpi;
        readonly Timer timer=new Timer{Interval=1000};
        readonly ToolTip tip=new ToolTip{InitialDelay=200,ReshowDelay=60};
        readonly Font modelFont=new Font("Segoe UI",9.5f,FontStyle.Bold);
        readonly Font digits=new Font("Consolas",11,FontStyle.Bold);
        readonly Font small=new Font("Consolas",8.5f);
        readonly Dictionary<Rectangle,CoreInfo> targets=new Dictionary<Rectangle,CoreInfo>();
        CoreInfo hover;
        CoreReader reader;
        bool sampling;
        string model="",message=Lang.T("Читаю конфигурацию процессора…","Reading CPU configuration…");
        bool logical;
        CoreInfo[][] packages=new CoreInfo[0][];
        int S(int n){return (int)Math.Round(n*dpi);}
        public CoreMap(float scale){
            dpi=scale;DoubleBuffered=true;ResizeRedraw=true;AutoScroll=true;
            BackColor=Style.Bg;AccessibleName=Lang.T("Загрузка ядер CPU и блоков GPU","CPU core and GPU engine load");TabStop=true;
            timer.Tick+=(s,e)=>Sample();
        }
        public void SetActive(bool active){
            if(IsDisposed||Disposing)return;
            if(!active){timer.Stop();StopReaders();return;}
            if(reader!=null)return;

            packages=new CoreInfo[0][];
            message=Lang.T("Читаю конфигурацию процессора…","Reading CPU configuration…");
            LayoutMap();Invalidate();
            reader=new CoreReader();gpu=new GpuReader();timer.Start();Sample();
        }
        async void Sample(){
            if(sampling||reader==null)return;
            sampling=true;
            var source=reader;var video=gpu;
            try{
                GpuFrame[] sample=null;
                var result=await Task.Run(()=>{
                    var cpu=source.Read();
                    sample=video.Read();
                    return cpu;
                });
                if(source==reader&&!IsDisposed){
                    model=source.Model;logical=source.LogicalOnly;
                    bool reset=history==null||!history.Matches(result)||result[0].Seconds<=0||result[0].Seconds>3;
                    if(reset){history=new CoreHistory(result);elapsed=0;}
                    history.Add(result);
                    UpdateCards(sample);
                    elapsed+=result[0].Seconds;
                    // Fill a short history immediately, then respect the requested redraw interval.
                    if(reset||history.Values[0].Seconds<period||elapsed>=period){
                        Redraw();
                        elapsed=0;
                    }
                }
            }catch(Exception){
                if(source==reader&&!IsDisposed){

                    history=null;packages=new CoreInfo[0][];message=Lang.T("Счётчики ядер недоступны · повтор через 1 с","Core counters unavailable · retrying in 1 s");
                    AutoScrollMinSize=Size.Empty;Invalidate();
                }
            }finally{
                if(video!=gpu)Release(video);
                sampling=false;
                if(!IsDisposed&&source!=reader&&reader!=null)Sample();
            }
        }
        internal void Display(CoreInfo[] cores,string name,bool fallback){
            model=name;logical=fallback;
            int previous=AutoScrollMinSize.Height;
            packages=cores.GroupBy(c=>c.Package).OrderBy(g=>g.Key).Select(g=>g.ToArray()).ToArray();
            if(PreferredMapHeight(Width)!=previous)BoardChanged();
            int actual=(int)Math.Round(cores.Where(c=>c.Load>=0).Select(c=>c.Seconds).DefaultIfEmpty(0).Min());
            message=actual==0?Lang.T("Собираю первый замер…","Collecting first sample…"):Lang.T("Среднее за ","Average over ")+actual+(actual<period?Lang.T(" из "," of ")+period:"")+Lang.T(" с"," s");
            hover=null;tip.SetToolTip(this,null);
            LayoutMap();Invalidate();
        }
        protected override void OnResize(EventArgs e){base.OnResize(e);if(packages!=null&&dpi>0)LayoutMap();}
        static readonly Color[] colors={Color.FromArgb(26,48,65),Color.FromArgb(22,103,117),Color.FromArgb(37,181,155),Color.FromArgb(247,192,87),Color.FromArgb(255,99,85)};
        static readonly int[] stops={0,12,35,68,100};
        internal static Color Heat(double value){
            if(value<0)return Style.Panel;
            for(int i=1;i<colors.Length;i++)if(value<=stops[i]){
                double t=(value-stops[i-1])/(stops[i]-stops[i-1]);
                var a=colors[i-1];var b=colors[i];
                return Color.FromArgb((int)(a.R+(b.R-a.R)*t),(int)(a.G+(b.G-a.G)*t),(int)(a.B+(b.B-a.B)*t));
            }
            return colors.Last();
        }
        static void PaintText(Graphics g,string text,Font f,Rectangle r,Color ink,TextFormatFlags align){
            TextRenderer.DrawText(g,text,f,r,ink,align|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        }
        static string CountLabel(int n){
            int k=n%10;
            return n+(n%100>=11&&n%100<=14?Lang.T(" ядер"," cores"):k==1?Lang.T(" ядро"," core"):k>=2&&k<=4?Lang.T(" ядра"," cores"):Lang.T(" ядер"," cores"));
        }
        void Legend(Graphics g,int w,int top){
            int line=S(24);
            PaintText(g,message,small,new Rectangle(S(8),top,w-S(239),line),Style.Muted,TextFormatFlags.Left);
            PaintText(g,"0%",small,new Rectangle(w-S(214),top,S(35),line),Style.Muted,TextFormatFlags.Right);
            for(int i=0;i<20;i++)using(var b=new SolidBrush(Heat(i*100.0/19)))
                g.FillRectangle(b,w-S(170)+S(6*i),top+S(8),S(5),S(8));
            PaintText(g,"100%",small,new Rectangle(w-S(43),top,S(42),line),Style.Muted,TextFormatFlags.Left);
        }
        protected override void OnScroll(ScrollEventArgs e){base.OnScroll(e);Invalidate();}
        public BalancePlanner Planner;
        protected override void OnMouseUp(MouseEventArgs e){
            base.OnMouseUp(e);
            if(e.Button!=MouseButtons.Right)return;
            var hit=targets.FirstOrDefault(pair=>pair.Key.Contains(e.Location)).Value;
            if(hit==null||gpuTips.ContainsKey(hit))return;
            tip.Hide(this);
            using(var window=new CoreActivity(hit.Label,logical?-1:hit.Number,Planner))
                window.ShowDialog(FindForm());
        }
        protected override void OnMouseMove(MouseEventArgs e){
            base.OnMouseMove(e);
            var c=targets.FirstOrDefault(pair=>pair.Key.Contains(e.Location)).Value;
            if(c==hover)return;
            hover=c;Invalidate();
            tip.SetToolTip(this,c==null?null:(gpuTips.ContainsKey(c)?gpuTips[c]:(logical?Lang.T("Логический CPU ","Logical CPU "):Lang.T("Ядро ","Core "))+c.Label+Lang.T(" · потоков "," · threads ")+c.Threads.Length)+
                (c.Load<0?Lang.T(" · ожидаю замер"," · waiting for sample"):" · "+c.Load.ToString("0.0")+Lang.T("% за ","% over ")+c.Seconds.ToString("0")+Lang.T(" с"," s"))+
                (gpuTips.ContainsKey(c)?"":Lang.T("\nПКМ · кто загружает ядро?","\nRight-click · which processes are using this core?")));
        }
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=null;Invalidate();}
        protected override void Dispose(bool disposing){
            if(disposing){StopReaders();timer.Dispose();tip.Dispose();digits.Dispose();small.Dispose();modelFont.Dispose();}
            base.Dispose(disposing);
        }
    }
}

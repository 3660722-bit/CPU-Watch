using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace CpuWatch {
    // A suggestion is bound to a measured process lifetime, never just its display name.
    sealed class BalanceRow {
        public string Name,Hint="Windows",Reason;
        public double Mean,Peak;
        public bool Suggested;
        public Instance Target;
        public int Logical=-1;
        public ulong Sources;
        public string Kind="E";
    }
    sealed class BalanceReport {
        internal static bool Enough(Instance p){
            return p.CpuN*Detector.Period>=1800&&(p.First==0||p.Last-p.First>=1800-Detector.Period);
        }
        public DateTime Stamp;
        public int Days, Count, Samples, Available;
        public string CoreSummary="",Trend="";
        public List<BalanceRow> Rows=new List<BalanceRow>();
        static readonly HashSet<string> Background=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
            "DesktopMeters","OneDrive.Sync.Service","DropboxUpdate","GoogleUpdater"
        };
        internal static bool Known(string name){return Background.Contains(name);}
        // A processor can look idle precisely because Windows parked it or set
        // it aside. Read this once per analysis and again before a trial applies.
        [DllImport("kernel32.dll")]
        static extern bool GetSystemCpuSetInformation([Out] byte[] data,int size,out int used,IntPtr process,uint flags);
        internal static ulong AvailableMask(){
            int bytes;
            try{
                GetSystemCpuSetInformation(null,0,out bytes,IntPtr.Zero,0);
                if(bytes<32||bytes>1024*1024)return 0;
                byte[] data=new byte[bytes];
                if(!GetSystemCpuSetInformation(data,data.Length,out bytes,IntPtr.Zero,0)||bytes>data.Length)return 0;
                ulong mask=0;
                for(int offset=0;offset<bytes;){
                    if(bytes-offset<8)return 0;
                    int n=BitConverter.ToInt32(data,offset);
                    if(n<8||n>bytes-offset)return 0;
                    if(n>=32&&BitConverter.ToInt32(data,offset+4)==0&&BitConverter.ToUInt16(data,offset+12)==0){
                        int logical=data[offset+14],flags=data[offset+19];
                        if(logical<64&&(flags&3)==0)mask|=1UL<<logical;
                    }
                    offset+=n;
                }
                return mask;
            }catch(EntryPointNotFoundException){return 0;}
        }
        internal static bool Allowed(CoreInfo core,ulong mask){
            return core.Logical>=0&&core.Logical<64&&core.Threads.Length==1&&(mask&(1UL<<core.Logical))!=0;
        }
        // Never cross core classes. Check both sides of the same class average.
        internal static ulong BusySources(CoreInfo[] cores,CoreInfo dest){
            ulong mask=0;
            foreach(var core in cores)
                if((dest.Kind=="P"||dest.Kind=="E")&&core.Kind==dest.Kind&&core.Package==dest.Package&&core.Logical!=dest.Logical&&
                    (dest.RecentMean<0||core.RecentMean>core.ClassMean&&dest.RecentMean<dest.ClassMean&&core.RecentMean>=dest.RecentMean+5)&&
                    Allowed(core,ulong.MaxValue)&&core.Load>=15&&core.Load>=dest.Load+8)
                    mask|=1UL<<core.Logical;
            return mask;
        }
        static string Describe(CoreInfo[] cores){
            var p=cores.Where(c=>c.Kind=="P"&&c.Load>=0).OrderByDescending(c=>c.Load).ToArray();
            var e=cores.Where(c=>c.Kind=="E"&&c.Load>=0).ToArray();
            if(p.Length==0||e.Length==0)return "";
            return String.Format("P ×{0}  {1:N1}%    E ×{2}  {3:N1}%    ·    ",p.Length,p.Average(c=>c.Load),e.Length,e.Average(c=>c.Load))+
                String.Join("    ",p.Take(2).Select(c=>c.Label+" "+c.Load.ToString("N1")+"%"));
        }
        internal static BalanceReport Analyze(DateTime utc,int days,int samples,IEnumerable<Instance> history,CoreInfo[] cores,
            Dictionary<string,ulong> workers,ulong available=ulong.MaxValue){
            var result=new BalanceReport{Stamp=utc,Days=days,Samples=samples,CoreSummary=Describe(cores)};
            if(samples==0)return result;
            bool hybrid=cores.Select(c=>c.Package).Distinct().Count()==1&&cores.Any(c=>c.Kind=="P")&&cores.Any(c=>c.Kind=="E");
            var candidates=cores.Where(c=>hybrid&&Allowed(c,available)&&c.Load>=0)
                .OrderBy(c=>c.RecentMean).ThenBy(c=>c.Load).ThenBy(c=>c.Number).ToList();
            result.Available=candidates.Count(c=>c.Kind=="E"&&c.Load<50);
            var efficient=candidates.Where(c=>c.Kind=="E"&&c.Load<50&&c.RecentMean<50&&(BusySources(cores,c)&available)!=0).ToList();
            var fast=candidates.Where(c=>c.Kind=="P"&&c.Load<35&&c.RecentMean<35&&(BusySources(cores,c)&available)!=0).ToList();
            int threads=cores.Sum(c=>c.Threads.Length);
            var groups=history.Where(p=>p.CpuN>0&&!String.IsNullOrEmpty(p.Name))
                .GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g=>g.Sum(p=>p.CpuSum)).ThenBy(g=>g.Key,StringComparer.OrdinalIgnoreCase);
            foreach(var group in groups){
                var row=new BalanceRow{Name=group.Key,Mean=group.Sum(p=>p.CpuSum)/(samples*100.0),Peak=group.Max(p=>p.CpuMax)/100.0};
                string name=row.Name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?row.Name.Substring(0,row.Name.Length-4):row.Name;
                row.Target=group.OrderByDescending(p=>p.Last).ThenByDescending(p=>p.Born).First();
                var recent=group.Where(p=>p.Last>=Frame.Unix(utc)-60).ToArray();
                // Rate while this instance was running, in percent of a single
                // logical CPU. A recently started worker must not be diluted by
                // the time it was absent from a seven-day report.
                double active=row.Target.CpuSum*threads/(100.0*row.Target.CpuN);
                ulong eligible;
                workers.TryGetValue(row.Target.Key,out eligible);
                eligible&=available;
                CoreInfo source=null,core=null;
                foreach(var src in cores.Where(c=>Allowed(c,eligible)).OrderByDescending(c=>c.RecentMean-c.ClassMean).ThenByDescending(c=>c.Load)){
                    var pool=src.Kind=="P"?fast:efficient;
                    core=pool.FirstOrDefault(c=>(BusySources(cores,c)&(1UL<<src.Logical))!=0);
                    if(core!=null){source=src;break;}
                }
                if(!Known(name))
                    row.Reason=Lang.T("По имени нельзя уверенно выделить фоновую задачу. Выбор ядра оставляем Windows.","No known background role for this name. Leave scheduling to Windows.");
                else if(recent.Length==0)
                    row.Reason=Lang.T("В последнюю минуту процесс не наблюдался.","No samples for this process in the last minute.");
                else if(recent.Length!=1)
                    row.Reason=Lang.T("Несколько экземпляров с одним именем. Оставляем выбор Windows.","More than one recent instance. Leave scheduling to Windows.");
                else if(!Enough(recent[0]))
                    row.Reason=Lang.T("Для текущего экземпляра нужно около 30 минут замеров.","The current instance needs about 30 minutes of samples.");
                else if(row.Mean<0.05)
                    row.Reason=Lang.T("Вклад в нагрузку CPU слишком мал для переноса.","CPU contribution is too small to warrant a change.");
                else if(row.Peak*threads>150||active>65)
                    row.Reason=Lang.T("Заметные пики или высокая нагрузка. Важна свобода выбора быстрых ядер.","Large spikes or sustained load. Leave fast core selection to Windows.");
                else if(eligible==0&&cores.Length>0&&cores.All(c=>c.RecentMean<0))
                    row.Reason=Lang.T("Нужна минута замеров ядер. Затем обновите анализ.","Collect one minute of core samples, then refresh.");
                else if(eligible==0)
                    row.Reason=Lang.T("Не найден доступный фоновый поток с нагрузкой от 2% одного ядра.","No eligible background thread using at least 2% of one core.");
                else if(core==null)
                    row.Reason=Lang.T("Нет пары одного типа с устойчивой разницей нагрузки.","No same-type pair with a persistent load gap.");
                else{
                    fast.Remove(core);efficient.Remove(core);row.Kind=core.Kind;
                    row.Sources=1UL<<source.Logical;
                    row.Suggested=true;row.Target=recent[0];row.Logical=core.Logical;row.Hint=core.Label;result.Count++;
                    row.Reason=Lang.T("Предпочтение потока","Thread preference")+"   "+source.Label+" → "+core.Label+
                        String.Format("    ·    3 s   {0:N1}% / {1:N1}%",source.Load,core.Load)+
                        (source.RecentMean<0?"":String.Format("\nAvg   {0} {1:N1}%    {2} {3:N1}%    ·    Ø {4} {5:N1}%",
                            source.Label,source.RecentMean,core.Label,core.RecentMean,source.Kind,source.ClassMean));
                }
                result.Rows.Add(row);
            }
            result.Rows=result.Rows.OrderByDescending(r=>r.Suggested).ToList();
            return result;
        }
        static CoreInfo[] Snapshot(){
            try{
                var reader=new CoreReader();
                var cores=reader.Read(1,true);
                if(!reader.Fast||!cores.Any(c=>c.Kind=="E"))return new CoreInfo[0];
                var loads=new double[cores.Length];
                for(int i=0;i<3;i++){
                    System.Threading.Thread.Sleep(1000);
                    cores=reader.Read(1,true);
                    if(!reader.Fast||cores.Length!=loads.Length)return new CoreInfo[0];
                    for(int k=0;k<cores.Length;k++)
                        loads[k]=cores[k].Load<0||loads[k]<0?-1:loads[k]+cores[k].Load/3;
                }
                for(int k=0;k<cores.Length;k++)cores[k].Load=loads[k];
                return cores;
            }catch(Exception){return new CoreInfo[0];}
        }
        internal static int WindowSeconds(int days){return days==0?3600:days*86400;}
        public static BalanceReport Read(Archive store,int days){
            if(store==null)throw new IOException(Lang.T("Нет доступа к истории.","History unavailable."));
            var stamp=DateTime.UtcNow;
            long to=Frame.Unix(stamp),from=to-WindowSeconds(days);
            int samples=store.Plot(from,to,0,null).Count(x=>x.Value>=0);
            var runs=store.List(from,to);
            var probes=new Dictionary<string,WorkerPreference>();
            var workers=new Dictionary<string,ulong>();
            CoreInfo[] cores;
            try{
                foreach(var group in runs.Where(r=>r.Last>=to-60&&Known(r.Name)).GroupBy(r=>r.Name,StringComparer.OrdinalIgnoreCase)){
                    if(group.Count()!=1)continue;
                    var run=group.First();
                    if(!Enough(run))continue;
                    var probe=new WorkerPreference(run,0);
                    probes[run.Key]=probe;
                    long total;
                    try{if(probe.Begin(out total))workers[run.Key]=0;}catch(Exception){}
                }
                var watch=System.Diagnostics.Stopwatch.StartNew();
                cores=Snapshot();
                foreach(string key in workers.Keys.ToArray())
                    try{workers[key]=probes[key].Preview(watch.Elapsed.TotalSeconds);}catch(Exception){workers[key]=0;}
            }finally{
                foreach(var probe in probes.Values){bool restored;probe.Restore(out restored);}
            }
            double span=store.CoreMeans(from,to,cores);
            if(span==0)workers.Clear();
            var report=Analyze(stamp,days,samples,runs,cores,workers,AvailableMask());
            if(span>0){
                var p=cores.Where(c=>c.Kind=="P").ToArray();
                report.Trend=String.Format("{0:00}:{1:00}:{2:00}    ",(int)span/3600,(int)span/60%60,(int)span%60)+
                    Describe(cores.Select(c=>new CoreInfo{Number=c.Number,Kind=c.Kind,Load=c.RecentMean}).ToArray());
                if(p.Length>0&&p.Length<=8)report.Trend+="\n"+String.Join("  ",p.Select(c=>c.Label+" "+c.RecentMean.ToString("N1")+"%"));
            }
            return report;
        }
    }

    sealed class BalancePlanner {
        readonly string path;
        readonly Archive store;
        internal static readonly int[] Periods={0,1,7}; // 0 is the one-hour window. Existing files store 1 and 7 days.
        internal static readonly int[] Hours={0,1,6,24};
        public int Days {get;private set;}
        public int Interval {get;private set;}
        public DateTime Next {get;private set;}
        public bool Automatic {get;private set;}
        BalanceTrial automaticTrial;
        int generation;
        public bool Busy {get;private set;}
        public BalanceReport Report {get;private set;}
        public string Error {get;private set;}
        public event Action Changed=delegate{};
        readonly Dictionary<string,BalanceTrial> trials=new Dictionary<string,BalanceTrial>(StringComparer.OrdinalIgnoreCase);
        readonly Action<string> log;
        public Archive Store {get{return store;}}
        public IEnumerable<BalanceTrial> Live {get{return trials.Values.Where(t=>t.Running);}}
        public BalanceTrial Find(Instance item){
            BalanceTrial t;
            return item!=null&&trials.TryGetValue(item.Name,out t)&&t.Row.Target.Key==item.Key?t:null;
        }
        public BalanceRow Suggestion(Instance item){
            return Report==null||item==null?null:Report.Rows.FirstOrDefault(r=>r.Suggested&&r.Target.Key==item.Key);
        }
        sealed class ManualHint {
            public WorkerPreference Worker;
            public string Label;
            public int Logical;
        }
        readonly Dictionary<string,ManualHint> manual=new Dictionary<string,ManualHint>();
        public int ManualCount{get{return manual.Count;}}
        public string ManualLabel(Instance target){
            ManualHint hint;
            return manual.TryGetValue(target.Key,out hint)?hint.Label:null;
        }
        internal static int Destination(CoreInfo source,CoreInfo dest,ulong available){
            if(source==null||dest==null||source.Number==dest.Number||source.Package!=dest.Package||
                source.Kind!=dest.Kind||dest.Siblings==null)return -1;
            foreach(int cpu in dest.Siblings)if(cpu>=0&&cpu<64&&(available&(1UL<<cpu))!=0)return cpu;
            return -1;
        }
        internal bool CanMove(Instance target,int logical){
            return logical>=0&&target.Pid>4&&target.Born>0&&!manual.ContainsKey(target.Key)&&
                !manual.Values.Any(m=>m.Logical==logical)&&
                !Live.Any(t=>t.Row.Target.Key==target.Key||t.Row.Logical==logical);
        }
        internal bool Move(CoreSample.Share row,int source,int dest){
            var target=row.Target;
            var cores=CoreReader.PhysicalCores();
            var to=cores.FirstOrDefault(c=>c.Number==dest);
            int cpu=Destination(cores.FirstOrDefault(c=>c.Number==source),to,BalanceReport.AvailableMask());
            if(!CanMove(target,cpu))return false;
            var worker=new WorkerPreference(target,cpu);
            bool success=false;
            try{
                success=worker.ApplyMeasured(row.Tid,row.ThreadBorn);
            }finally{
                bool restored;
                if(success||!worker.Restore(out restored)){
                    manual[target.Key]=new ManualHint{Worker=worker,Label=to.Label,Logical=cpu};
                    Changed();
                }
            }
            return success;
        }
        bool RestoreManual(string key){
            bool restored;
            if(!manual[key].Worker.Restore(out restored))return false;
            return manual.Remove(key);
        }
        public bool UndoManual(Instance target){
            if(!manual.ContainsKey(target.Key))return true;
            if(!RestoreManual(target.Key))return false;
            Changed();return true;
        }
        public bool CanStart(BalanceRow row){
            return !Busy&&Error==null&&Report!=null&&row!=null&&row.Suggested&&row.Logical>=0&&row.Logical<64&&
                !manual.ContainsKey(row.Target.Key)&&!manual.Values.Any(m=>m.Logical==row.Logical)&&
                !Live.Any(t=>t.Row.Logical==row.Logical||t.Row.Target.Key==row.Target.Key||String.Equals(t.Row.Name,row.Name,StringComparison.OrdinalIgnoreCase));
        }
        public void Start(BalanceRow single=null){
            if(Busy||Report==null||single!=null&&!Report.Rows.Contains(single))return;
            Error=null;
            foreach(var row in Report.Rows.Where(r=>single==null||r==single)){
                if(!CanStart(row))continue;
                var trial=new BalanceTrial(row,log);
                trials[row.Name]=trial;
                trial.Begin(DateTime.UtcNow);
            }
            Changed();
        }
        public void Undo(Instance item=null){
            foreach(string key in manual.Keys.Where(k=>item==null||k==item.Key).ToArray())RestoreManual(key);
            foreach(var t in Live.Where(x=>item==null||x.Row.Target.Key==item.Key).ToArray())
                t.Stop(Lang.T("Отменено.","Cancelled."));
            Changed();
        }
        public bool Shutdown(){
            generation++;
            for(int i=0;i<3&&(Live.Any()||ManualCount>0);i++){
                if(i>0)System.Threading.Thread.Sleep(100*i);
                Undo();
            }
            return !Live.Any()&&ManualCount==0;
        }
        public BalancePlanner(string folder,Archive archive,Action<string> logger=null){
            log=logger??delegate{};
            path=Path.Combine(folder,"balance.txt");store=archive;Days=1;
            if(!File.Exists(path))return;
            try{
                var fields=File.ReadAllLines(path);
                int days=int.Parse(fields[0]),hours=int.Parse(fields[1]);
                var next=new DateTime(long.Parse(fields[2]),DateTimeKind.Utc);
                if(!Periods.Contains(days)||!Hours.Contains(hours)||next>DateTime.UtcNow.AddHours(25))throw new FormatException();
                Days=days;Interval=hours;Next=next;Automatic=hours>0&&fields.Length>3&&fields[3]=="1";
            }catch(Exception){Error=Lang.T("Расписание не прочитано. Включён ручной режим.","Cannot read schedule. Using manual mode.");}
        }
        bool Save(int days,int hours,DateTime next,bool? auto=null){
            bool enabled=hours>0&&(auto??Automatic);
            try{
                File.WriteAllLines(path,new[]{days.ToString(),hours.ToString(),next.Ticks.ToString(),enabled?"1":"0"});
                Days=days;Interval=hours;Next=next;Error=null;
                Automatic=enabled;
                if(!enabled)CancelAutomatic();
                return true;
            }catch(Exception ex){Error=ex.Message;return false;}
        }
        void CancelAutomatic(){
            generation++;
            if(automaticTrial!=null&&automaticTrial.Running)automaticTrial.Stop(Lang.T("Отменено.","Cancelled."));
            automaticTrial=null;
        }
        public void SetAutomatic(bool value){
            if(value==Automatic)return;
            int hours=value&&Interval==0?1:Interval;
            if(!Save(Days,hours,hours==Interval?Next:DateTime.UtcNow.AddHours(hours),value)){
                if(!value){Automatic=false;CancelAutomatic();}
                MessageBox.Show(Error,"CPU Watch",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
            Changed();
        }
        internal static void PaintAuto(Button button,BalancePlanner plan){
            bool on=plan!=null&&plan.Automatic;
            button.Enabled=plan!=null;
            button.Text=(on?"✓ ":"□ ")+Lang.T("Авто","Auto");
            button.BackColor=on?Style.Mint:Style.Line;
            button.ForeColor=on?Style.Bg:Style.Ink;
            button.FlatAppearance.MouseOverBackColor=on?Color.FromArgb(129,249,221):Color.FromArgb(58,88,112);
            button.AccessibleName=button.Text;
            button.AccessibleDescription=Lang.T("По расписанию пробовать одну подсказку Windows. Без улучшения она отменится. Если расписания нет, проверять каждый час.",
                "Try one Windows hint per scheduled check. Revert if ineffective. Defaults to hourly when no schedule is set.");
        }
        public void Configure(int days,int hours,DateTime utc){
            if(Busy||!Hours.Contains(hours)||!Periods.Contains(days))return;
            if(Save(days,hours,hours==Interval?Next:utc.AddHours(hours))&&Report!=null&&Report.Days!=Days)Report=null;
            Changed();
        }
        // Called from the existing UI timer. Coalesce missed intervals after sleep.
        public void Tick(DateTime utc){
            bool update=false;
            if(manual.Count!=0)
                foreach(string key in manual.Where(x=>!x.Value.Worker.Confirmed()).Select(x=>x.Key).ToArray())
                    update|=RestoreManual(key);
            if(trials.Count!=0)foreach(var trial in trials.Values)update|=trial.Tick(utc);
            if(update)Changed();
            if(Busy||Interval==0||utc<Next)return;
            var step=TimeSpan.FromHours(Interval);
            DateTime next=utc.AddTicks(step.Ticks-(utc-Next).Ticks%step.Ticks);
            if(!Save(Days,Interval,next)){Interval=0;Automatic=false;CancelAutomatic();Changed();return;}
            RefreshCore(Automatic);
        }
        public void Refresh(){RefreshCore(false);}
        async void RefreshCore(bool scheduled){
            int epoch=generation;
            if(Busy)return;
            Busy=true;Error=null;Changed();
            try{
                Report=await Task.Run(()=>BalanceReport.Read(store,Days));
                foreach(string name in trials.Where(p=>!p.Value.Running).Select(p=>p.Key).ToList())trials.Remove(name);
                if(Live.Any())Report.Rows=Report.Rows.OrderByDescending(r=>Find(r.Target)!=null).ToList();
            }
            catch(Exception ex){Error=ex.Message;}
            finally{Busy=false;Changed();}
            if(scheduled&&epoch==generation&&Automatic&&Error==null&&Report!=null&&!Live.Any()){
                var row=Report.Rows.FirstOrDefault(r=>BalanceReport.Known(r.Name)&&CanStart(r));
                if(row!=null){Start(row);automaticTrial=Find(row.Target);}
            }
        }
    }
    sealed class BalanceWindow:Form {
        readonly BalancePlanner plan;
        readonly ComboBox period,schedule;
        readonly Button run,apply,undo,auto;
        readonly ToolTip autoTip=new ToolTip();
        readonly Label mode,progress;
        readonly Label status,detail,selected,next,coreSummary;
        readonly MatrixNumber[] totals=new MatrixNumber[3];
        readonly ProcessGrid list;
        readonly TextBox filter;
        BalanceReport shown;
        bool syncing;
        public BalanceWindow(BalancePlanner planner){
            plan=planner;
            Ui.Setup(this,Lang.T("CPU Watch · Балансировка","CPU Watch · Balancing"),866,650);
            Ui.Place(this,Ui.Brand(),18,9,170,38);
            Ui.Place(this,Ui.Label(Lang.T("Балансировка","Balancing"),15,Style.Ink,true),196,9,230,38);
            mode=Ui.Place(this,Ui.Label("",10,Style.Mint,true),425,9,425,38);
            Ui.Place(this,Ui.Label(Lang.T("История","History"),10,Style.Muted),18,55,75,30);
            period=Ui.Place(this,Ui.Choice(Lang.T("1 час","1 hour"),Lang.T("24 часа","24 hours"),Lang.T("7 дней","7 days")),94,58,120,28);
            Ui.Place(this,Ui.Label(Lang.T("Обновление","Refresh"),10,Style.Muted),240,55,110,30);
            schedule=Ui.Place(this,Ui.Choice(Lang.T("Вручную","Manual"),Lang.T("Каждый час","Hourly"),Lang.T("Каждые 6 часов","Every 6 hours"),Lang.T("Каждые 24 часа","Every 24 hours")),350,58,182,28);
            auto=Ui.Place(this,Ui.Button("",()=>plan.SetAutomatic(!plan.Automatic)),540,51,92,36);
            BalancePlanner.PaintAuto(auto,plan);autoTip.SetToolTip(auto,auto.AccessibleDescription);
            Disposed+=(s,e)=>autoTip.Dispose();
            run=Ui.Place(this,Ui.Button(Lang.T("Обновить сейчас","Refresh now"),plan.Refresh,true),640,51,208,36);
            next=Ui.Place(this,Ui.Label("",9,Style.Muted),18,89,830,25);
            string[] labels={Lang.T("Замеры CPU","CPU samples"),Lang.T("E-ядра с нагрузкой <50%","E cores below 50%"),Lang.T("Рекомендации","Suggestions")};
            for(int i=0;i<3;i++){
                var panel=Ui.Place(this,new Panel{BackColor=Style.Panel},18+i*279,119,272,65);
                var color=i==0?Style.Ink:i==1?Color.FromArgb(191,168,255):Style.Mint;
                Ui.Place(panel,Ui.Label(labels[i],10,color,true),10,2,255,25);
                totals[i]=Ui.Place(panel,new MatrixNumber{ForeColor=color,AccessibleName=labels[i]},10,28,251,32);
            }
            status=Ui.Place(this,Ui.Label("",9.5f,Style.Muted),18,190,538,30);
            var findLabel=Ui.Place(this,Ui.Label(Lang.T("Поиск","Find"),9.5f,Style.Muted),560,190,60,30);
            filter=Ui.Place(this,new TextBox{BackColor=Style.Line,ForeColor=Style.Ink,BorderStyle=BorderStyle.FixedSingle},620,194,228,26);
            coreSummary=Ui.Place(this,Ui.Label("",9.5f,Style.Mint,true),18,219,830,60);
            coreSummary.Anchor|=AnchorStyles.Right;
            list=Ui.Place(this,new ProcessGrid{ReadOnly=true,MultiSelect=false,BackgroundColor=Style.Panel,RowHeadersVisible=false,
                AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,AllowUserToResizeColumns=false,
                SelectionMode=DataGridViewSelectionMode.FullRowSelect,BorderStyle=BorderStyle.None,EnableHeadersVisualStyles=false,
                ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,
                GridColor=Style.Line,ScrollBars=ScrollBars.Vertical},18,282,830,174);
            list.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{ForeColor=Style.Ink,BackColor=Style.Line,SelectionBackColor=Style.Line};
            list.DefaultCellStyle=new DataGridViewCellStyle{BackColor=Style.Panel,ForeColor=Style.Ink,SelectionBackColor=Color.FromArgb(32,64,80),SelectionForeColor=Style.Ink,Padding=new Padding(5,0,5,0)};
            var heads=new[]{Lang.T("Процесс","Process"),Lang.T("Ср. CPU","Avg CPU"),Lang.T("Пик","Peak"),Lang.T("Подсказка","Hint"),Lang.T("Состояние","Status"),Lang.T("CPU до → после","CPU before → after")};
            var widths=new[]{230,86,78,100,134,180};
            for(int i=0;i<heads.Length;i++){
                var col=new DataGridViewTextBoxColumn{CellTemplate=new ProcessGrid.ProcessCell(),HeaderText=heads[i],FillWeight=widths[i],AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill,SortMode=DataGridViewColumnSortMode.NotSortable};
                if(i>0)col.DefaultCellStyle.Alignment=col.HeaderCell.Style.Alignment=DataGridViewContentAlignment.MiddleCenter;
                list.Columns.Add(col);
            }
            list.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            list.Columns[1].ToolTipText=Lang.T("Вклад всех одноимённых процессов за доступные замеры","Contribution of all instances across available samples");
            list.Columns[2].ToolTipText=Lang.T("Пик одного экземпляра","Single-instance peak");
            list.Columns[5].ToolTipText=Lang.T("Средний CPU одного процесса за три интервала до и после подсказки","Mean CPU of one instance over three intervals before and after the hint");
            selected=Ui.Place(this,Ui.Label("",10,Style.Mint,true),18,461,830,25);
            detail=Ui.Place(this,Ui.Label("",10,Style.Ink),18,488,830,46);
            progress=Ui.Place(this,Ui.Label("",9.5f,Style.Muted),18,539,830,45);
            Ui.Place(this,Ui.Label(Lang.T("Двойной щелчок → управление процессом","Double-click → process controls"),9,Style.Muted),18,593,372,38);
            undo=Ui.Place(this,Ui.Button(Lang.T("Отменить все","Undo all"),()=>plan.Undo()),400,593,187,38);
            apply=Ui.Place(this,Ui.Button("",()=>plan.Start(),true),599,593,249,38);
            Instance first=null;
            list.CellMouseDown+=(s,e)=>{
                if(e.Button==MouseButtons.Left&&e.Clicks==1)
                    first=e.RowIndex<0?null:((BalanceRow)list.Rows[e.RowIndex].Tag).Target;
            };
            list.CellMouseDoubleClick+=(s,e)=>{
                if(e.Button!=MouseButtons.Left||e.RowIndex<0)return;
                if(first!=null&&plan.Store!=null)HandleReview.ShowFor(this,plan.Store,first,plan);
                else Manage(e.RowIndex);
                first=null;
            };
            list.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter&&list.CurrentRow!=null){e.SuppressKeyPress=true;Manage(list.CurrentRow.Index);}};
            list.SelectionChanged+=(s,e)=>Explain();
            filter.TextChanged+=(s,e)=>Fill();
            schedule.SelectedIndexChanged+=Configure;period.SelectedIndexChanged+=Configure;
            ResumeLayout(true);
            AutoScroll=false;
            var area=Screen.FromControl(this).WorkingArea;
            var min=new Size(Math.Min(Width,area.Width-12),Math.Min(Height,area.Height-12));
            if(min!=Size)AutoScroll=true;
            MinimumSize=min;
            list.Anchor|=AnchorStyles.Bottom|AnchorStyles.Right;
            run.Anchor=filter.Anchor=findLabel.Anchor=AnchorStyles.Top|AnchorStyles.Right;
            status.Anchor|=AnchorStyles.Right;mode.Anchor|=AnchorStyles.Right;next.Anchor|=AnchorStyles.Right;
            var cards=totals.Select(v=>v.Parent).ToArray();
            int gap=cards[1].Left-cards[0].Right,margin=cards[0].Left;
            foreach(var card in cards)foreach(Control c in card.Controls)c.Anchor|=AnchorStyles.Right;
            ClientSizeChanged+=(s,e)=>{
                if(WindowState==FormWindowState.Minimized)return;
                int step=ClientSize.Width-2*margin+gap;
                for(int n=0;n<cards.Length;n++){
                    int start=margin+step*n/3;
                    cards[n].SetBounds(start,cards[n].Top,Math.Max(1,margin+step*(n+1)/3-start-gap),cards[n].Height);
                }
            };
            foreach(Control c in Controls)if(c.Top>list.Bottom)c.Anchor=c is Button?AnchorStyles.Bottom|AnchorStyles.Right:AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
            list.RowTemplate.Height=Math.Max(24,list.Font.Height+8);
            list.ColumnHeadersHeight=list.RowTemplate.Height+4;
            plan.Changed+=UpdateState;
            Disposed+=(s,e)=>plan.Changed-=UpdateState;
            UpdateState();
        }
        void Manage(int index){
            if(index>=list.Rows.Count||plan.Store==null)return;
            var row=list.Rows[index].Tag as BalanceRow;
            if(row!=null&&row.Target!=null)HandleReview.ShowFor(this,plan.Store,row.Target,plan);
        }
        void Configure(object s,EventArgs e){
            if(!syncing&&period.SelectedIndex>=0&&schedule.SelectedIndex>=0)plan.Configure(BalancePlanner.Periods[period.SelectedIndex],BalancePlanner.Hours[schedule.SelectedIndex],DateTime.UtcNow);
        }
        void UpdateState(){
            syncing=true;
            period.SelectedIndex=Array.IndexOf(BalancePlanner.Periods,plan.Days);schedule.SelectedIndex=Array.IndexOf(BalancePlanner.Hours,plan.Interval);
            syncing=false;
            period.Enabled=schedule.Enabled=run.Enabled=!plan.Busy;
            BalancePlanner.PaintAuto(auto,plan);
            next.Text=plan.Interval==0?Lang.T("Ручной режим. Анализ запускается только по кнопке.","Manual mode. Analysis runs only on request."):
                Lang.T("Следующий анализ · ","Next analysis · ")+plan.Next.ToLocalTime().ToString("dd MMM HH:mm")+Lang.T("   /   пока CPU Watch запущен, в том числе в трее","   /   while CPU Watch is running, including in the tray");
            var r=plan.Report;
            coreSummary.Text=r==null||r.CoreSummary==""?"":Lang.T("За 3 с      ","Last 3 s    ")+r.CoreSummary+"\n"+
                (r.Trend==""?Lang.T("Среднее по ядрам появится после минуты замеров.","Core averages appear after one minute of samples."):
                    Lang.T("За  ","For ")+r.Trend);
            status.ForeColor=plan.Error==null?Style.Muted:Style.Warn;
            status.Text=plan.Error??(plan.Busy?Lang.T("Замер ядер и анализ истории…","Sampling cores and reading history…"):
                r==null?Lang.T("Для анализа нажми «Обновить сейчас».","Choose Refresh now to analyze history."):
                r.Samples==0?Lang.T("За этот период нет замеров CPU.","No CPU samples in this period."):
                r.Stamp.ToLocalTime().ToString("dd MMM HH:mm")+String.Format(Lang.T("   ·   замеров {0:N0}   ·   имён {1}","   ·   {0:N0} samples   ·   {1} names"),r.Samples,r.Rows.Count));
            totals[0].Text=r==null?"":r.Samples.ToString("N0");
            totals[1].Text=r==null?"":r.Available.ToString();
            totals[2].Text=r==null?"":r.Count.ToString();
            int active=plan.ManualCount+plan.Live.Count(t=>t.Applied),waiting=plan.Live.Count(t=>!t.Applied);
            int count=r==null?0:r.Rows.Count(plan.CanStart);
            mode.Text=active+waiting==0&&plan.Automatic?Lang.T("Авто · ожидание проверки","Auto · waiting for next check"):
                active+waiting==0?Lang.T("Наблюдение  ·  привязки не меняются","Preview  ·  no affinity changes"):
                String.Format(Lang.T("Подсказок · {0}     Замер до · {1}","Active hints · {0}     Baseline · {1}"),active,waiting);
            undo.Enabled=active+waiting>0;
            apply.Enabled=count>0&&filter.Text.Trim().Length==0;
            apply.Text=Lang.T("Применить все","Apply all")+(count>0?"  ("+count+")":"");
            progress.Text=plan.ManualCount>0?Lang.T("Ручные предпочтения действуют до отмены, выхода или завершения потока.","Manual hints last until undone, CPU Watch exits or the thread ends."):
                undo.Enabled?Lang.T("Три замера до и после. Если разброс нагрузки внутри группы не снизится, CPU Watch вернёт прежнее предпочтение.",
                "Three samples before and after. CPU Watch restores the preference if load variation within the group does not decrease."):
                plan.Automatic?auto.AccessibleDescription:
                Lang.T("Только P → P и E → E. Сравниваем ядра со средним по их группе. Расписание обновляет рекомендации. Для пробного применения нажмите «Применить все».",
                    "Only P → P and E → E. Cores are compared with their group average. Scheduled updates refresh suggestions. Choose Apply all to test them.");
            if(shown!=r||r==null){shown=r;Fill();}
            else{
                foreach(DataGridViewRow item in list.Rows){
                    var row=item.Tag as BalanceRow;
                    if(row!=null&&plan.Find(row.Target)!=null)SetTrial(item,row);
                }
                Explain();
            }
        }
        void SetTrial(DataGridViewRow item,BalanceRow row){
            var t=plan.Find(row.Target);
            item.Cells[3].Value=t!=null&&t.Running?t.Row.Hint:row.Hint;
            item.Cells[4].Value=t==null?"—":t.Running?t.State:t.Before<0?Lang.T("Пропуск","Skipped"):Lang.T("Снято","Off");
            item.Cells[4].Style.ForeColor=item.Cells[4].Style.SelectionForeColor=t==null?Style.Muted:t.Running?Style.Mint:Style.Warn;
            item.Cells[5].Value=t==null?"—":t.Comparison;
        }
        void Fill(){
            string prior=list.CurrentRow==null?null:(string)list.CurrentRow.Cells[0].Value;
            apply.Enabled=filter.Text.Trim().Length==0&&shown!=null&&shown.Rows.Any(plan.CanStart);
            list.SuspendLayout();
            try{
                list.Rows.Clear();
                if(shown!=null)foreach(var r in shown.Rows){
                    if(r.Name.IndexOf(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)<0)continue;
                    var row=list.Rows[list.Rows.Add(r.Name,r.Mean.ToString("N2")+"%",r.Peak.ToString("N2")+"%",r.Hint)];
                    row.Tag=r;SetTrial(row,r);
                    row.Cells[3].Style.ForeColor=row.Cells[3].Style.SelectionForeColor=r.Suggested?Style.Mint:Style.Muted;
                    if(r.Name==prior)list.CurrentCell=row.Cells[0];
                }
            }finally{list.ResumeLayout();Explain();}
        }
        void Explain(){
            var row=list.CurrentRow==null?null:list.CurrentRow.Tag as BalanceRow;
            var trial=row==null?null:plan.Find(row.Target);
            if(trial!=null&&(trial.Running||trial.Row==row)){
                selected.Text=row.Name+"   /   "+trial.Row.Hint+(trial.Running?"   ·   "+trial.State:"");
                detail.Text=trial.Details;return;
            }
            selected.Text=row==null&&plan.Automatic?Lang.T("Оптимизация ядер","Core optimization"):row==null?Lang.T("Только рекомендации","Preview only"):row.Name+"   /   "+row.Hint;
            detail.Text=row!=null?row.Reason:shown!=null&&shown.Rows.Count>0?Lang.T("Нет совпадений.","No matches."):
                plan.Automatic?Lang.T("При следующей проверке CPU Watch может выбрать один фоновый поток. Все ядра останутся доступны.",
                    "At the next check CPU Watch may select one background thread. All cores remain available."):
                Lang.T("Используем историю процессов и трёхсекундный замер ядер. Настройки процессов не меняются.","Uses process history and a three-second core sample. Process settings stay unchanged.");
        }
    }
}

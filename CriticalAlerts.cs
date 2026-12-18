using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace CpuWatch {
    // The regular IO write counter also includes network and device traffic.
    // Read the x64 PROCESS_DISK_COUNTERS extension only on a recognized layout.
    struct DiskWrites {
        public long Born,Bytes,Operations,ReadBytes,Reads;

        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int info,IntPtr buffer,int size,out int used);
        internal static Dictionary<int,DiskWrites> Read(){
            if(IntPtr.Size!=8)return null;
            int size=1024*1024;
            while(size<=32*1024*1024){
                IntPtr data=Marshal.AllocHGlobal(size);
                try{
                    int used;
                    int status=NtQuerySystemInformation(5,data,size,out used);
                    if(status==unchecked((int)0xc0000004)&&used>size&&used<=32*1024*1024){
                        size=used+65536;continue;
                    }
                    if(status!=0||used<=0||used>size)return null;
                    var counters=Decode(data,used);
                    return counters==null||counters.Count==0?null:counters;
                }finally{Marshal.FreeHGlobal(data);}
            }
            return null;
        }
        internal static Dictionary<int,DiskWrites> Decode(IntPtr data,int used){
            var result=new Dictionary<int,DiskWrites>();
            const int header=256,thread=80,counters=40;
            int pos=0;
            while(used-pos>=header){
                var p=IntPtr.Add(data,pos);
                int next=Marshal.ReadInt32(p),threads=Marshal.ReadInt32(p,4);
                int len=next==0?used-pos:next;
                if(len<header||len>used-pos||threads<0||threads>(len-header)/thread)return null;
                int ext=header+threads*thread;
                long pid=Marshal.ReadInt64(p,80),born=Marshal.ReadInt64(p,32);
                if(pid>4&&pid<=Int32.MaxValue&&born>0){
                    long image=Marshal.ReadInt64(p,64)-p.ToInt64();
                    int nameBytes=(ushort)Marshal.ReadInt16(p,56);
                    if(nameBytes>0&&image>=ext+counters&&image<=len-nameBytes){
                        long bytes=Marshal.ReadInt64(p,ext+8),ops=Marshal.ReadInt64(p,ext+24);
                        if(bytes>=0&&ops>=0)result[(int)pid]=new DiskWrites{Born=born,Bytes=bytes,Operations=ops,
                            ReadBytes=Marshal.ReadInt64(p,ext),Reads=Marshal.ReadInt64(p,ext+16)};
                    }
                }
                if(next==0)return result;
                pos+=next;
            }
            return null;
        }
    }

    // One owner (the sampling worker). Only the usual ten-second samples advance time.
    sealed partial class CriticalAlerts {
        readonly AlertRules rules;
        readonly Archive archive;
        readonly int cores;
        readonly Action<Signal> report;
        readonly Dictionary<string,long> sent=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int,State> active=new Dictionary<int,State>();
        long last,nextDisk,nextHandles,diskTime;
        int currentForeground;
        Dictionary<int,DiskWrites> prior;

        // Require 90% in EACH ten-minute block. Cap each contribution at one
        // so a short all-core spike or a large file copy cannot buy quiet time.
        struct Streak {
            int seconds;
            double credit;
            public int Completed;
            public void Add(int elapsed,double fraction){
                while(elapsed>0){
                    int step=Math.Min(elapsed,600-seconds);
                    seconds+=step;credit+=step*Math.Min(1,fraction);elapsed-=step;
                    if(seconds>=600){
                        Completed=credit>=540?Completed+600:0;
                        seconds=0;credit=0;
                    }
                }
            }
        }
        sealed class State {
            public long Born,Seen;
            public int HotSeconds;
            public Streak Cpu,Bytes,Ops;
            public bool DiskBlocked;
            public long PressureSince;
            public Queue<Dot> Commits;
            public long NextCommit;
        }
        public CriticalAlerts(AlertRules rules,Archive archive,int cores,Action<Signal> report){
            this.rules=rules;this.archive=archive;this.cores=cores;this.report=report;
        }
        public void Observe(Frame frame,SmartRestart maintenance=null){
            if(maintenance!=null)maintenance.Observe(frame);
            Observe(frame,Detector.ForegroundPid(),DiskWrites.Read,maintenance);
        }
        internal void Observe(Frame frame,int front,Func<Dictionary<int,DiskWrites>> read,SmartRestart maintenance=null){
            currentForeground=front;
            long now=frame.T;
            if(last<=0||now<=last||now-last>25){
                active.Clear();prior=null;nextDisk=nextHandles=0;last=now;
            }
            int dt=(int)(now-last);last=now;
            bool disk=rules.Mode(AlertKind.DiskWrites)>0;
            bool ram=rules.Mode(AlertKind.Ram)>0&&frame.TotalKiB>0;
            bool cpu=rules.Mode(AlertKind.Cpu)>0;
            if(!disk){prior=null;nextDisk=0;}
            bool refresh=disk&&now>=nextDisk;
            Dictionary<int,DiskWrites> current=null;
            if(refresh){
                try{current=read();}catch(EntryPointNotFoundException){}catch(DllNotFoundException){}
                nextDisk=now+(current==null?600:60);
            }
            if(sent.Count>0){
                foreach(var key in sent.Where(x=>now-x.Value>=86400).Select(x=>x.Key).ToList())sent.Remove(key);
            }
            foreach(var row in frame.Rows){
                if(row.Pid<=4||row.Born<=0||String.IsNullOrEmpty(row.Name))continue;
                State state;
                bool same=active.TryGetValue(row.Pid,out state)&&state.Born==row.Born;
                if(!same)active[row.Pid]=state=new State{Born=row.Born,DiskBlocked=true};
                state.Seen=now;
                bool blocked=front==row.Pid||rules.IsGame(row.Name);
                state.HotSeconds=cpu&&same&&row.V[0]*cores/10000.0>=Detector.Threshold
                    ?state.HotSeconds+dt:0;
                if(ram&&row.CommitKiB>0&&!blocked)CheckMemory(state,row,frame);
                else{state.Commits=null;state.PressureSince=state.NextCommit=0;}
                if(!cpu||blocked||row.V[0]<0)state.Cpu=new Streak();
                else if(same){
                    state.Cpu.Add(dt,row.V[0]*cores/10000.0);
                    if(state.Cpu.Completed>=7200){
                        int minutes=Math.Max(120,rules.Limit(AlertKind.Cpu))*rules.ProcessFactor(row.Name);
                        if(state.Cpu.Completed>=minutes*60)
                            Emit(row,now,0,Lang.T("Фоновая нагрузка CPU от 90% одного ядра, мин. ","Background CPU at least 90% of one core, min ")+state.Cpu.Completed/60);
                    }
                }
                state.DiskBlocked|=blocked;
                if(!refresh&&disk)continue;
                DiskWrites a,b;
                long elapsed=now-diskTime;
                if(!state.DiskBlocked&&current!=null&&prior!=null&&elapsed>=60&&elapsed<=85&&
                    prior.TryGetValue(row.Pid,out a)&&current.TryGetValue(row.Pid,out b)&&
                    a.Born==row.Born&&b.Born==row.Born&&b.Bytes>=a.Bytes&&b.Operations>=a.Operations){
                    state.Bytes.Add((int)elapsed,b.Bytes-a.Bytes>=elapsed*1048576L?1:0);
                    state.Ops.Add((int)elapsed,b.Operations-a.Operations>=elapsed*50L?1:0);
                    int seconds=Math.Max(state.Bytes.Completed,state.Ops.Completed);
                    if(seconds>=3600&&seconds>=rules.Limit(AlertKind.DiskWrites)*60*rules.ProcessFactor(row.Name))
                        Emit(row,now,6,Lang.T("Фоновая запись на диск","Background disk writes")+" · "+
                            (state.Bytes.Completed>=state.Ops.Completed?"≥ 1 MiB/s":"≥ 50 IOPS")+" · "+seconds/60+Lang.T(" мин"," min"));
                }else state.Bytes=state.Ops=new Streak();
                state.DiskBlocked=blocked;
            }
            ObserveFamilies(frame,front,dt,cpu,disk,refresh,current);
            if(refresh){prior=current;diskTime=now;}
            foreach(var id in active.Where(p=>p.Value.Seen!=now).Select(p=>p.Key).ToList())active.Remove(id);
            if(archive!=null&&now>=nextHandles&&rules.Mode(AlertKind.Handles)>0){
                nextHandles=now+300;
                try{CheckHandles(frame,front,maintenance!=null&&maintenance.Ready(frame)?maintenance:null);}
                catch(System.IO.IOException){}catch(System.IO.InvalidDataException){}
            }
        }
        bool Due(Entry row,long now,int metric){
            long when;
            return rules.ProcessFactor(row.Name)>0&&(!sent.TryGetValue(metric+":"+AlertRules.Key(row.Name),out when)||now-when>=86400);
        }
        // Private commit includes pages outside the working set. Keep only minute
        // baselines in memory, separate from the archived resident-memory graph.
        void CheckMemory(State state,Entry row,Frame frame){
            const long GiB=1024L*1024;
            long now=frame.T;
            if(state.Commits==null)state.Commits=new Queue<Dot>(11);
            var history=state.Commits;
            while(history.Count>0&&history.Peek().Time<now-600)history.Dequeue();
            if(now>=state.NextCommit){
                history.Enqueue(new Dot{Time=now,Value=row.CommitKiB});
                state.NextCommit=now+60;
            }
            if(frame.FreeKiB>Math.Min(2*GiB,frame.TotalKiB/10)||row.CommitKiB<Math.Max(2*GiB,frame.TotalKiB/4)){
                state.PressureSince=0;return;
            }
            if(state.PressureSince==0)state.PressureSince=now;
            if(now-state.PressureSince<60||!Due(row,now,8))return;
            long delta=row.CommitKiB-history.Min(d=>d.Value);
            if(delta<Math.Max(2*GiB,rules.GrowthLimit(8))*rules.ProcessFactor(row.Name))return;
            Emit(row,now,8,String.Format(Lang.T("Private commit +{0:N1} GiB за ≤10 мин. Доступно RAM {1:N1} GiB.",
                "Private commit +{0:N1} GiB within 10 min. Available RAM {1:N1} GiB."),delta/(double)GiB,frame.FreeKiB/(double)GiB));
        }
        void CheckHandles(Frame frame,int front,SmartRestart maintenance){
            long now=frame.T;
            long minimum=Math.Max(8000,rules.GrowthLimit(9)*4);
            var leaks=new List<KeyValuePair<Entry,HandleTrend>>();
            var candidates=frame.Rows.Where(p=>p.Pid>4&&p.Pid!=front&&p.Born>0&&p.V[9]>=(maintenance==null?minimum:8000)&&
                !rules.IsGame(p.Name)&&rules.ProcessFactor(p.Name)>0&&(Due(p,now,9)||maintenance!=null)).ToArray();
            if(candidates.Length==0)return;
            var start=archive.Plot(now-7210,now-7180,0,null).FirstOrDefault().Time;
            if(start<=0)return;
            var baseline=archive.At(start);
            if(baseline==null)return;
            var old=new Dictionary<int,Entry>();
            foreach(var row in baseline.Rows)old[row.Pid]=row;
            foreach(var p in candidates){
                Entry before;
                int factor=rules.ProcessFactor(p.Name);
                long limit=minimum*factor;
                long scanLimit=maintenance==null?limit:8000L*factor;
                if(factor<=0||!old.TryGetValue(p.Pid,out before)||before.Born!=p.Born||before.Name!=p.Name||
                    before.V[9]<0||p.V[9]-before.V[9]<scanLimit)continue;
                var trend=new HandleTrend(archive.Plot(start,now,9,p));
                if(!SmartRestart.Confirmed(trend,now,scanLimit))continue;
                if(maintenance!=null)leaks.Add(new KeyValuePair<Entry,HandleTrend>(p,trend));
                if(limit==scanLimit||SmartRestart.Confirmed(trend,now,limit))
                    Emit(p,now,9,Lang.T("Устойчивый рост Handles за 2 ч, +","Sustained Handles growth over 2 h, +")+trend.Delta.ToString("N0"),trend.Points);
            }
            if(maintenance!=null)maintenance.Consider(frame,leaks);
        }
        void Emit(Entry p,long now,int metric,string note,List<Dot> trend=null){
            if(!Due(p,now,metric))return;
            if(rules.AutoRender&&rules.Render.Active(currentForeground,now))return;
            sent[metric+":"+AlertRules.Key(p.Name)]=now;
            report(new Signal{Time=now,Source="CPU Watch",Subject=p.Name,Pid=p.Pid,Born=p.Born,Metric=metric,Critical=true,
                Curve=trend,Run=trend==null?null:p,
                Type=metric==9||metric==8?Lang.T("Рост ресурсов","Resource growth"):Lang.T("Нагрузка","Load"),Note=note});
        }
    }
}

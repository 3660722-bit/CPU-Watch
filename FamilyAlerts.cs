using System;
using System.Collections.Generic;
using System.Linq;

namespace CpuWatch {
    sealed partial class CriticalAlerts {
        // Unlike the display grouping, require a live same-name ancestry chain.
        // State follows the root's lifetime, including across renderer replacements.
        sealed class Family {
            public int CpuSeconds, BusySeconds;
            public long NextProbe,Seen;
            public double CpuTotal;
            public Streak Cpu,Bytes,Ops;
            public bool Wrist,DiskBlocked=true;
            public HashSet<int> PreviousMembers;
        }
        readonly Dictionary<string,Family> families=new Dictionary<string,Family>();
        internal Func<long,bool> CheckWrist=RazerWrist.Recent;
        long nextWristRead;
        static Entry Root(Entry row,Dictionary<int,Entry> byPid){
            Entry p;
            while(row.Parent!=null&&row.Parent.Born>0&&row.Parent.Born<row.Born&&
                byPid.TryGetValue(row.Parent.Pid,out p)&&p.Born==row.Parent.Born&&
                String.Equals(row.Name,p.Name,StringComparison.OrdinalIgnoreCase))row=p;
            return row;
        }
        void ObserveFamilies(Frame frame,int front,int dt,bool cpu,bool disk,bool refresh,Dictionary<int,DiskWrites> current){
            long now=frame.T;
            if(dt==0||(!cpu&&!disk)){families.Clear();nextWristRead=0;}
            if(!cpu&&!disk){
                foreach(var p in frame.Rows)p.FamilyAlert=null;
                return;
            }
            var byPid=new Dictionary<int,Entry>(frame.Rows.Count);
            foreach(var p in frame.Rows){
                p.FamilyAlert=null;
                if(p.Pid>4&&p.Born>0&&!String.IsNullOrEmpty(p.Name))byPid[p.Pid]=p;
            }
            var trees=new Dictionary<Entry,List<Entry>>();
            foreach(var p in byPid.Values){
                Entry root=Root(p,byPid);
                if(root==p)continue;
                List<Entry> members;
                if(!trees.TryGetValue(root,out members))trees[root]=members=new List<Entry>{root};
                members.Add(p);
            }
            foreach(var pair in trees){
                var root=pair.Key;var rows=pair.Value;
                string key=root.Key;
                int factor=rules.ProcessFactor(root.Name);
                if(factor<=0||rules.IsGame(root.Name)||rows.Any(p=>p.Pid==front))continue;
                Family f;
                bool same=families.TryGetValue(key,out f);
                if(!same)families[key]=f=new Family();
                f.Seen=now;
                double total=rows.Sum(p=>Math.Max(0,p.V[0]))*cores/10000.0;
                if(cpu&&same){
                    f.Cpu.Add(dt,total);
                    if(total>=Detector.Threshold){f.CpuSeconds+=dt;f.CpuTotal+=total*dt;}
                    else{f.CpuSeconds=0;f.CpuTotal=0;}
                }else{f.CpuSeconds=0;f.CpuTotal=0;f.Cpu=new Streak();}
                if(!disk){f.Bytes=f.Ops=new Streak();f.DiskBlocked=true;f.PreviousMembers=null;}
                else if(refresh)FamilyDisk(f,rows,current,now);
                if(cpu&&disk&&same&&String.Equals(root.Name,"RazerAppEngine",StringComparison.OrdinalIgnoreCase)
                    &&total>=Detector.Threshold&&rows.Sum(p=>Math.Max(0,p.V[6]))>=1048576){
                    f.BusySeconds+=dt;
                    if(f.BusySeconds>=60*factor&&now>=f.NextProbe&&now>=nextWristRead){
                        f.NextProbe=nextWristRead=now+60;
                        f.Wrist=CheckWrist(now);
                    }
                    if(f.Wrist){
                        FamilyReport(root,now,Signal.Wrist,false,
                            Lang.T("Synapse часто переключает состояние подставки BlackWidow V4 Pro. CPU группы ",
                                   "Synapse repeatedly toggles the BlackWidow V4 Pro wrist rest state. Group CPU ")+
                            (total*100/cores).ToString("0.0")+"%.");
                    }
                }else{f.BusySeconds=0;f.Wrist=false;}
                int min=rules.Limit(AlertKind.Cpu)*factor;
                bool important=f.Cpu.Completed>=Math.Max(120*factor,min)*60;
                // A busy renderer can change every sample. Only suppress a duplicate
                // once one particular process has stayed hot for the whole interval.
                if(important||f.CpuSeconds>=min*60&&!f.Wrist&&!rows.Any(p=>active[p.Pid].HotSeconds>=min*60)){
                    int minutes=important?f.Cpu.Completed/60:f.CpuSeconds/60;
                    string load=important?"≥ 0.90":(f.CpuTotal/f.CpuSeconds).ToString("0.00");
                    FamilyReport(root,now,important?Signal.HeavyFamily:Signal.CpuFamily,important,
                        String.Format(Lang.T("Группа из {0} процессов · в среднем {1} ядра CPU за {2} мин.",
                                             "Group of {0} processes · average CPU {1} cores over {2} min."),rows.Count,load,minutes));
                }
                int seconds=Math.Max(f.Bytes.Completed,f.Ops.Completed);
                if(seconds>=rules.Limit(AlertKind.DiskWrites)*60*factor)
                    FamilyReport(root,now,Signal.DiskFamily,true,
                        Lang.T("Фоновая запись на диск","Background disk writes")+" · "+rows.Count+" PID · "+
                        (f.Bytes.Completed>=f.Ops.Completed?"≥ 1 MiB/s":"≥ 50 IOPS")+" · "+seconds/60+Lang.T(" мин"," min"));
            }
            foreach(var k in families.Where(p=>p.Value.Seen!=now).Select(p=>p.Key).ToList())families.Remove(k);
        }
        void FamilyDisk(Family f,List<Entry> rows,Dictionary<int,DiskWrites> current,long now){
            long elapsed=now-diskTime;
            bool valid=!f.DiskBlocked&&elapsed>=60&&elapsed<=85&&current!=null&&prior!=null;
            long bytes=0,ops=0;
            var members=new HashSet<int>();
            foreach(var row in rows){
                DiskWrites a,b;
                members.Add(row.Pid);
                if(!valid||!f.PreviousMembers.Contains(row.Pid))continue;
                if(!prior.TryGetValue(row.Pid,out a)||!current.TryGetValue(row.Pid,out b)||
                    a.Born!=row.Born||b.Born!=row.Born||b.Bytes<a.Bytes||b.Operations<a.Operations){valid=false;continue;}
                bytes+=b.Bytes-a.Bytes;ops+=b.Operations-a.Operations;
            }
            f.PreviousMembers=members;f.DiskBlocked=current==null;
            if(!valid){f.Bytes=f.Ops=new Streak();return;}
            f.Bytes.Add((int)elapsed,bytes>=elapsed*1048576L?1:0);
            f.Ops.Add((int)elapsed,ops>=elapsed*50L?1:0);
        }
        void FamilyReport(Entry root,long now,string reason,bool critical,string note){
            if(rules.AutoRender&&rules.Render.Active(currentForeground,now))return;
            int metric=reason==Signal.DiskFamily?6:0;
            var signal=new Signal{Time=now,Source="CPU Watch",Subject=root.Name,Metric=metric,
                Critical=critical,FamilyCode=reason,Type=Lang.T("Нагрузка","Load"),Note=note};
            if(root.FamilyAlert==null||critical&&!root.FamilyAlert.Critical)root.FamilyAlert=signal;
            // Share critical cooldowns with the individual detector. Early hints stay separate.
            string key=(critical?metric.ToString():reason)+":"+AlertRules.Key(root.Name);
            long when;
            if(sent.TryGetValue(key,out when)&&now-when<(critical?86400:3600))return;
            sent[key]=now;
            report(signal);
        }
    }
}

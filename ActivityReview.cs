using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace CpuWatch {
    // Built only during a Diagnostics refresh. No timer, new counters or persistent data.
    internal sealed class ActivityReview {
        internal static string Cycles {get{return Lang.T("Циклы · 2 ч","Cycles · 2 h");}}
        internal static string Restarts {get{return Lang.T("После перезапуска","After restart");}}
        internal sealed class Finding {
            internal Instance Before;
            internal long Split;
            internal string Advice,Redacted;
            internal int Level;
        }
        internal struct Sample {
            public long Time,Read,Write;
            public int Cpu,Handles;
            public Sample(long t,long[] v){
                Time=t;Cpu=(int)v[0];Handles=(int)v[9];Read=v[5];Write=v[6];
            }
            public long Value(int m){return m==0?Cpu:m==9?Handles:m==5?Read:Write;}
        }
        internal struct Pulse {
            public long Start,Peak,End,Height,Step;
        }
        const int Gap=25;
        internal sealed class Cycle {
            public int Count;
            public long First,Last,Height,Period;
        }
        // A pulse may straddle two samples. Test spacing and phase so a run of
        // unrelated bursts or an alternating fast/slow pattern cannot drift into a match.
        internal static Cycle Detect(List<Sample> data,int metric,long threshold,long from){
            Cycle best=null;
            var train=new List<Pulse>();
            Pulse pulse=new Pulse();
            long previous=0;bool armed=false;int pulses=0;
            foreach(var s in data){
                if(s.Time<from)continue;
                long dt=s.Time-previous;previous=s.Time;
                long value=s.Value(metric);
                if(dt<=0||dt>Gap||value<0){
                    pulse=new Pulse();train.Clear();armed=value>=0&&value<threshold/3;continue;
                }
                if(value>=threshold&&armed){
                    if(pulse.Start==0)pulse.Start=s.Time;
                    pulse.Step=Math.Max(dt,pulse.Step);pulse.End=s.Time;
                    if(value>pulse.Height){pulse.Height=value;pulse.Peak=s.Time;}
                }
                if(value>threshold/3)continue;
                armed=true;
                if(pulse.Start==0)continue;
                pulses++;train.Add(pulse);pulse=new Pulse();
                // Keep the longest regular suffix. Most observations are quiet.
                while(train.Count>=2){
                    var first=train[0];var last=train[train.Count-1];
                    double period=(last.Peak-first.Peak)/(double)(train.Count-1);
                    bool ok=period>=20&&period<=600;
                    for(int k=0;k<train.Count&&ok;k++){
                        var p=train[k];
                        double jitter=Math.Max(p.Step,period*.12);
                        if(period<3*p.Step||p.End-p.Start+p.Step>period*.55||
                           Math.Abs(p.Peak-first.Peak-k*period)>jitter||
                           (k>0&&Math.Abs(p.Peak-train[k-1].Peak-period)>jitter))ok=false;
                    }
                    if(!ok){train.RemoveAt(0);continue;}
                    if(train.Count>=7&&last.Peak-first.Peak>=300&&(best==null||train.Count>=best.Count)){
                        best=new Cycle{Count=train.Count,First=first.Peak,Last=last.Peak,
                            Height=train.Max(p=>p.Height),Period=(long)Math.Round(period)};
                    }
                    break;
                }
            }
            // With many unrelated bursts the chance of a short regular suffix increases.
            if(best!=null&&pulses>best.Count*2&&best.Count<10)return null;
            return best;
        }
        internal static long Birth(Instance run){
            return (run.Born-116444736000000000L)/10000000;
        }
        // Exclude confirmed children of the same application. Never pair
        // overlapping roots, even if one PID happens to be newer.
        internal static IEnumerable<Tuple<Instance,Instance>> Pairs(IEnumerable<Instance> source,long from,Dictionary<Instance,Instance> matches=null){
            var exits=matches==null?new Dictionary<Instance,long>():matches.Where(kv=>kv.Key.Last>0).ToDictionary(kv=>kv.Value,kv=>kv.Key.Last);
            foreach(var group in source.Where(r=>r.Pid>4&&r.Born>116444736000000000L&&!String.IsNullOrEmpty(r.Name))
                    .GroupBy(r=>r.Name,StringComparer.OrdinalIgnoreCase)){
                var runs=group.Where(r=>r.Parent==null||r.Parent.Born<=0||r.Parent.Born>=r.Born||
                    !String.Equals(r.Parent.Name,r.Name,StringComparison.OrdinalIgnoreCase))
                    .OrderBy(r=>r.Born).ToArray();
                long end=0;
                for(int i=1;i<runs.Length;i++){
                    var a=runs[i-1];var b=runs[i];
                    bool overlap=end>=Birth(a);
                    long exit;
                    exits.TryGetValue(a,out exit);
                    end=Math.Max(end,Math.Max(a.Last,exit/1000));
                    // A stop observed between polls can disprove a handoff.
                    if(exit>0&&exit>=(b.Born-116444736000000000L)/10000)continue;
                    long t=Birth(b);
                    if(overlap||a.Key==b.Key||a.Last>=t||t-a.Last>120||a.Last-600<from||a.Last-a.First<575||
                       b.First<t||b.First-t>Gap||b.Last-t<720||i+1<runs.Length&&Birth(runs[i+1])<=b.Last)continue;
                    if(a.Parent!=null&&b.Parent!=null&&!String.IsNullOrEmpty(a.Parent.Name)&&
                       !String.IsNullOrEmpty(b.Parent.Name)&&!String.Equals(a.Parent.Name,b.Parent.Name,StringComparison.OrdinalIgnoreCase))continue;
                    yield return Tuple.Create(a,b);
                }
            }
        }
        // CPU and IO are interval rates. Weight by elapsed time across sampling
        // mode changes. Handles compare slopes rather than a lower count at startup.
        internal static double? Window(List<Sample> rows,int m,long start,int length=600){
            long end=start+length,coverage=0,last=0;double sum=0;
            long firstTime=0,firstValue=0,lastTime=0,lastValue=0;
            foreach(var row in rows){
                long t=row.Time;
                if(t<start){last=t;continue;}
                if(t>end)break;
                long v=row.Value(m);
                if(v<0||last!=0&&t<=last)return null;
                if(firstTime==0){firstTime=t;firstValue=v;}
                if(last>0&&t>start){
                    if(t-last>Gap&&last>=start)return null;
                    if(t-last<=Gap){long seconds=t-Math.Max(start,last);coverage+=seconds;sum+=v*(double)seconds;}
                }
                lastTime=last=t;lastValue=v;
            }
            if(coverage<length-40||firstTime-start>Gap||end-lastTime>Gap||lastTime-firstTime<length-40)return null;
            if(m==9)return (lastValue-firstValue)*3600.0/(lastTime-firstTime);
            return sum/coverage;
        }
        internal static string Outcome(double before,double early,double? late){
            if(!late.HasValue)return Lang.T("Пока только ранний замер","Early result only");
            double ratio=late.Value/before;
            if(ratio>=1.25)return Lang.T("Стало хуже","Worse");
            if(early<=before*.5&&ratio>=.8)return Lang.T("Нагрузка вернулась","Load returned");
            if(ratio<=.5)return early<=before*.5?Lang.T("Снижение сохранилось","Reduction held"):Lang.T("Снижение с задержкой","Delayed reduction");
            if(ratio<.8)return Lang.T("Частичное снижение","Partial reduction");
            return Lang.T("Без явного улучшения","No clear improvement");
        }

        readonly long from,to;
        readonly CancellationToken token;
        readonly int cores;
        readonly Dictionary<string,List<Sample>> fresh=new Dictionary<string,List<Sample>>();
        readonly List<Signal> findings=new List<Signal>();
        int stored;
        internal ActivityReview(long start,long end,CancellationToken cancel){
            from=start;to=end;token=cancel;cores=Math.Max(1,Environment.ProcessorCount);
        }
        // Reuse the already decoded current hour from Archive.List; never call
        // Archive.Plot per process. Bound temporary memory on unusually busy hosts.
        internal void Observe(Entry p){
            if((stored&4095)==0)token.ThrowIfCancellationRequested();
            if(p.Pid<=4||p.Born<=0||p.First<to-7200||stored>=1000000)return;
            List<Sample> rows;
            if(!fresh.TryGetValue(p.Key,out rows))fresh.Add(p.Key,rows=new List<Sample>());
            rows.Add(new Sample(p.First,p.V));stored++;
        }
        List<Sample> Slice(Db db,Instance p,long left,long right){
            token.ThrowIfCancellationRequested();
            var list=new List<Sample>();
            Archive.ReadSeries(db,p,left,right,(t,v)=>list.Add(new Sample(t,v)));
            List<Sample> current;
            if(fresh.TryGetValue(p.Key,out current))
                foreach(var row in current)if(row.Time>=left&&row.Time<=right)list.Add(row);
            // Compaction may have moved the current hour since the first read.
            if(list.Count>1&&current!=null&&current.Count>0){
                list.Sort((a,b)=>a.Time.CompareTo(b.Time));
                int n=1;
                for(int i=1;i<list.Count;i++)if(list[i].Time!=list[n-1].Time)list[n++]=list[i];
                list.RemoveRange(n,list.Count-n);
            }
            return list;
        }
        static string Name(int m){return m==9?Lang.T("Handles/ч","Handles/h"):m==0?"CPU":"I/O "+Style.Titles[m];}
        static string Value(int m,double x){return m==9?x.ToString("+0;-0;0"):Style.Format((long)Math.Round(x),m);}
        static List<Dot> Curve(List<Sample> rows,int m,long left,long right){
            var result=new List<Dot>();
            foreach(var p in rows)if(p.Time>=left&&p.Time<=right)result.Add(new Dot(p.Time,p.Value(m)));
            return result;
        }
        void Inspect(Instance p,List<Sample> rows,long left){
            if(rows.Count<20)return;
            Cycle best=null;int metric=0;
            foreach(int m in new[]{6,5,0}){
                long threshold=m==0?Math.Max(1,6000/cores):256*1024;
                var match=Detect(rows,m,threshold,left);
                if(match!=null&&(best==null||match.Count>best.Count)){best=match;metric=m;}
            }
            if(best==null)return;
            string note=String.Format(Lang.T("{0} · пиков {1}, интервал ≈ {2} с, максимум {3}.","{0} · {1} peaks, about {2} s apart, max {3}."),Name(metric),best.Count,best.Period,Value(metric,best.Height));
            string advice=metric==0?Lang.T("Сверьте с таймерами и фоновыми задачами. Периодичность сама по себе не означает сбой.","Check timers and background jobs. A regular pattern alone does not prove a fault."):
                Lang.T("I/O включает сеть и устройства. Сверьте с «Задачи → Диск и сеть».","I/O includes network and devices. Compare with Tasks → Disk & network.");
            findings.Add(new Signal{Time=best.Last,Subject=p.Name,Type=Cycles,Source="CPU Watch",Run=p,Pid=p.Pid,Born=p.Born,
                Metric=metric,Note=note,Curve=Curve(rows,metric,best.First,best.Last),Review=new Finding{Advice=advice,Level=2}});
        }
        internal void Compare(Instance a,Instance b,List<Sample> before,List<Sample> after){
            long split=Birth(b);
            foreach(int metric in new[]{0,9,6,5}){
                double? old=Window(before,metric,a.Last-600),early=Window(after,metric,split+120);
                if(!old.HasValue||!early.HasValue)continue;
                double limit=metric==0?5000.0/cores:metric==9?2000:256*1024;
                if(old.Value<limit)continue;
                // Reject a one-off spike in just one half of the baseline.
                if(!(Window(before,metric,a.Last-600,300)>=limit*.5&&Window(before,metric,a.Last-300,300)>=limit*.5))continue;
                double? late=Window(after,metric,split+1200);
                string outcome=Outcome(old.Value,early.Value,late);
                string note=Name(metric)+" · "+outcome+"\n"+Lang.T("До (10 мин) ","Before (10 min) ")+Value(metric,old.Value)+
                    "   +2–12 "+Lang.T("мин ","min ")+Value(metric,early.Value)+
                    "   +20–30 "+Lang.T("мин ","min ")+(late.HasValue?Value(metric,late.Value):"—");
                string change=Lang.T("Возможный перезапуск ","Possible restart ")+Frame.Local(split).ToString("HH:mm:ss");
                string tip=(metric==9?Lang.T(". Сравниваем темп роста.",". Comparing growth rates."):
                    metric==0?Lang.T(". Сверьте объём работы.",". Check the workload."):
                    Lang.T(". I/O включает сеть.",". I/O includes network."));
                long end=late.HasValue?split+1800:split+720;
                var line=Curve(before,metric,a.Last-600,a.Last);line.AddRange(Curve(after,metric,split,end));
                findings.Add(new Signal{Time=line.Last().Time,Subject=b.Name,Type=Restarts,Source="CPU Watch",Run=b,Pid=b.Pid,Born=b.Born,
                    Metric=metric,Note=note,Curve=line,Review=new Finding{Advice=change+" · PID "+a.Pid+" → "+b.Pid+tip,Redacted=change+tip,Before=a,Split=split,
                    Level=!late.HasValue?1:late.Value>=.8*old.Value?3:1}});
            }
        }
        internal void Analyze(Archive db,List<Instance> runs,Evidence target,Dictionary<Instance,Instance> matches=null){
            var pairs=Pairs(runs,from,matches).OrderByDescending(x=>x.Item2.Born).Take(65).ToList();
            long left=Math.Max(from,to-7200);
            using(var read=db.OpenReview()){
                foreach(var p in runs){
                    if(p.Pid<=4||p.Born<=0||p.Last-Math.Max(left,p.First)<300)continue;
                    Inspect(p,Slice(read,p,left,to),left);
                }
                foreach(var pair in pairs.Take(64)){
                    var a=pair.Item1;var b=pair.Item2;
                    var before=Slice(read,a,a.Last-625,a.Last);
                    var after=Slice(read,b,Birth(b),Birth(b)+1800);
                    Compare(a,b,before,after);
                }
            }
            fresh.Clear();
            target.All.AddRange(findings);
            if(stored>=1000000||pairs.Count>64)target.Warnings.Add(Lang.T("Часть истории пропущена из-за ограничения объёма анализа.","Review limited to a subset of history."));
        }
    }
}

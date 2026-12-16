using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics.Eventing.Reader;

namespace CpuWatch {
    sealed class Warnings:IDisposable {
        // Keep only the three growth counters in the five-minute window.
        struct Counters {
            public long Born,Handles,PrivateKiB,VideoKiB;
            public long Value(int m){return m==9?Handles:m==8?PrivateKiB:VideoKiB;}
        }
        sealed class Sample {
            public readonly long T;
            readonly Dictionary<int,Counters> rows;
            public Sample(Frame f){
                T=f.T;rows=new Dictionary<int,Counters>(f.Rows.Count);
                foreach(var p in f.Rows)
                    rows[p.Pid]=new Counters{Born=p.Born,Handles=p.V[9],PrivateKiB=p.V[8],VideoKiB=p.V[3]};
            }
            public bool Contains(int pid,long born){
                Counters c;return rows.TryGetValue(pid,out c)&&c.Born==born;
            }
            public long Value(Entry p,int m){
                Counters data;
                return rows.TryGetValue(p.Pid,out data)&&data.Born==p.Born?data.Value(m):-1;
            }
        }
        readonly Queue<Sample> recent=new Queue<Sample>();
        // A game may allocate a level's worth of resources and then level off.
        // Require a second non-overlapping window for the same run and metric.
        readonly Dictionary<string,Signal> gameGrowth=new Dictionary<string,Signal>();
        bool ConfirmGameGrowth(Signal issue){
            var first=issue.Curve[0];var last=issue.Curve.Last();
            long limit=rules.GrowthLimit(issue.Metric);
            if(last.Value-first.Value>=(issue.Metric==9?2000:2*1024*1024))return true;
            Signal earlier;
            if(gameGrowth.TryGetValue(issue.Key,out earlier)){
                if(first.Time<earlier.Time)return false;
                var peak=earlier.Curve.Last().Value;
                if(first.Time-earlier.Time<=90&&first.Value>=peak-limit/4&&last.Value-peak>=limit)return true;
            }
            gameGrowth[issue.Key]=issue;
            return false;
        }
        // Load an hour only for candidates, then append the overlapping five-minute tail.
        readonly Dictionary<string,List<Dot>> trends=new Dictionary<string,List<Dot>>();
        readonly Archive archive;
        bool ReturnedToBaseline(Instance p,List<Dot> tail){
            long now=tail.Last().Time;
            List<Dot> series;
            if(!trends.TryGetValue(p.Key,out series)||series.Last().Time<tail[0].Time){
                series=new List<Dot>();
                if(archive!=null)try{
                    series=archive.Plot(now-3600,tail[0].Time-1,9,p);
                }catch(System.IO.IOException){ /* History unavailable. Use the live window. */ }
                trends[p.Key]=series;
            }
            series.RemoveAll(x=>x.Time<now-3600||x.Time>=tail[0].Time);
            series.AddRange(tail);
            return new HandleTrend(series).Cycling;
        }
        // Retain only recent evidence, never a second copy of the full event log.
        readonly List<Signal> activity=new List<Signal>();
        readonly Dictionary<int,Signal> running=new Dictionary<int,Signal>();
        Sample previous;
        readonly Dictionary<string,Queue<long>> hits=new Dictionary<string,Queue<long>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,long> sent=new Dictionary<string,long>();
        readonly List<EventLogWatcher> subscriptions=new List<EventLogWatcher>();
        readonly AlertRules rules;
        readonly Action<string,string,int,Signal> warn;
        readonly object sync=new object();
        long next;
        public Warnings(Action<string,string,int> action,AlertRules rules,Archive archive=null)
            :this((message,key,factor,signal)=>action(message,key,factor),rules,archive){}
        public Warnings(Action<string,string,int,Signal> action,AlertRules rules,Archive archive=null){warn=action;this.rules=rules;this.archive=archive;}
        public void Subscribe(Action<string> log){
            foreach(string channel in new[]{"System","Application"}){
                try{
                    string test=channel=="System"?"Provider[@Name='Service Control Manager'] and (EventID=7031 or EventID=7034)":"(Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002)";
                    var w=new EventLogWatcher(new EventLogQuery(channel,PathType.LogName,"*[System["+test+"]]"));
                    subscriptions.Add(w);
                    w.EventRecordWritten+=(s,e)=>{
                        if(e.EventRecord==null)return;
                        using(var r=e.EventRecord)try{
                            var it=Evidence.Parse(r.Id,r.ProviderName,r.Properties,Frame.Unix(r.TimeCreated??DateTime.Now),r.RecordId??0);
                            if(it!=null)Receive(it);
                        }catch(Exception){}
                    };
                    w.Enabled=true;
                }catch(Exception){log(Lang.T("Предупреждения недоступны · ","Alerts unavailable · ")+channel);}
            }
        }
        public void Receive(Signal it){
            if(it.Type==Lang.T("Падения","Crashes")||it.Type==Lang.T("Зависания","Hangs")){
                lock(sync)activity.Add(it);
            }
            if(!it.Crash)return;
            string target=AlertRules.Key(it);
            int factor=rules.Factor(target);
            if(factor==0)return;
            lock(sync){
                Queue<long> list;
                if(!hits.TryGetValue(it.Key,out list))hits[it.Key]=list=new Queue<long>();
                while(list.Count>0&&it.Time-list.Peek()>=300)list.Dequeue();
                list.Enqueue(it.Time);
                if(list.Count>=rules.Limit(AlertRules.Kind(it).Value)*factor)Notify(it,target,factor,it.Subject+" · "+list.Count+Lang.T(" сбоев за последние 5 минут."," crashes in the last 5 minutes."));
            }
        }
        void Notify(Signal signal,string target,int factor,string text){
            if(!rules.Enabled(signal))return;
            string key=signal.Key;long t=signal.Time;
            lock(sync){
                long old;if(sent.TryGetValue(key,out old)&&t-old<3600)return;
                sent[key]=t;
                foreach(var k in sent.Where(x=>t-x.Value>7200).Select(x=>x.Key).ToList())sent.Remove(k);
                foreach(var k in hits.Where(x=>x.Value.Count>0&&t-x.Value.Last()>3600).Select(x=>x.Key).ToList())hits.Remove(k);
            }
            warn(text,target,rules.Setting(target)==AlertRules.Game?AlertRules.Game:factor,signal);
        }
        void TrackStarts(Frame frame,Sample sample){
            // Only count actual start times. An already running process is not a new launch.
            lock(sync){
                activity.RemoveAll(s=>s.Time<=frame.T-300||s.Time>frame.T+2);
                if(previous!=null){
                    foreach(var pair in running.ToArray()){
                        var signal=pair.Value;
                        if(signal.Time<=frame.T-300||!sample.Contains(pair.Key,signal.Born)){
                            if(frame.T-previous.T<=25)signal.Stop=previous.T;
                            running.Remove(pair.Key);
                        }
                    }
                }
                foreach(var p in frame.Rows){
                    long started=(p.Born-116444736000000000L)/10000000;
                    if(started<=frame.T-300||started>frame.T||previous!=null&&previous.Contains(p.Pid,p.Born))continue;
                    var signal=new Signal{Type=Lang.T("Запуски","Starts"),Time=started,Pid=p.Pid,Subject=p.Name,Born=p.Born};
                    activity.Add(signal);running[p.Pid]=signal;
                }
            }
            previous=sample;
        }
        // Only called for the visible compact table. Starts and failures refer to the
        // app name. CPU and resource growth are specific to a single process lifetime.
        public Dictionary<int,Incident> Markers(Frame frame,Snapshot snap){
            var result=new Dictionary<int,Incident>();
            var apps=new Dictionary<string,Incident>(StringComparer.OrdinalIgnoreCase);
            var instances=new Dictionary<string,Incident>();
            Signal[] signals;
            lock(sync)signals=activity.Where(s=>s.Time>frame.T-300).ToArray();
            foreach(var bucket in signals.GroupBy(s=>s.Key,StringComparer.OrdinalIgnoreCase)){
                var group=new Incident(bucket);
                group.ApplyRule(rules);
                if(group.Priority<=0)continue;
                var item=group.Latest;
                var map=item.Run==null?apps:instances;
                string key=item.Run==null?AlertRules.Key(item):item.Run.Key;
                Incident other;
                if(key!=null&&(!map.TryGetValue(key,out other)||group.Priority>other.Priority||
                    group.Priority==other.Priority&&item.Time>other.Latest.Time))map[key]=group;
            }
            foreach(var load in snap.Rows.Where(l=>l.Alerted)){
                var p=load.Process;
                int factor=rules.ProcessFactor(p.Name);
                if(!instances.ContainsKey(p.Key)&&rules.Mode(AlertKind.Cpu)>0&&factor>0&&load.Seconds>=rules.Limit(AlertKind.Cpu)*60*factor)
                    instances[p.Key]=new Incident(new[]{new Signal{Subject=p.Name,Type=Lang.T("Нагрузка","Load"),Time=frame.T,
                        Note=Lang.T("Нагрузка от 0,85 ядра · ","At least 0.85 cores · ")+(int)(load.Seconds/60)+Lang.T(" мин"," min")}});
            }
            foreach(var root in frame.Rows.Where(p=>p.FamilyAlert!=null)){
                var group=new Incident(new[]{root.FamilyAlert});
                group.ApplyRule(rules);
                Incident other;
                if(group.Priority>0&&(!instances.TryGetValue(root.Key,out other)||group.Priority>other.Priority))
                    instances[root.Key]=group;
            }
            if(instances.Count==0&&apps.Count==0)return result;
            foreach(var p in frame.Rows){
                Incident best=null,specific;
                string app=apps.Count==0?null:AlertRules.Key(p.Name);
                if(app!=null)apps.TryGetValue(app,out best);
                if(instances.Count>0&&instances.TryGetValue(p.Key,out specific)&&(best==null||specific.Priority>best.Priority))best=specific;
                if(best!=null)result[p.Pid]=best;
            }
            return result;
        }
        public void Observe(Frame f){
            var sampleNow=new Sample(f);
            if(previous!=null&&(f.T<=previous.T||f.T-previous.T>25)){trends.Clear();gameGrowth.Clear();recent.Clear();next=0;}
            TrackStarts(f,sampleNow);
            // Keep the five-minute growth baseline independent of live UI cadence.
            if(recent.Count>0&&f.T-recent.Last().T<Detector.Period-1)return;
            if(gameGrowth.Count>0)foreach(var pair in gameGrowth.ToArray()){
                var s=pair.Value;
                if(f.T-s.Time>450||!sampleNow.Contains(s.Pid,s.Run.Born)||!rules.IsGame(s.Subject))
                    gameGrowth.Remove(pair.Key);
            }
            recent.Enqueue(sampleNow);
            while(recent.Count>1&&recent.ElementAt(1).T<=f.T-300)recent.Dequeue();
            if(f.T<next||recent.Count<12||recent.Peek().T>f.T-300)return;
            next=f.T+60;
            foreach(var key in trends.Where(t=>t.Value.Last().Time<f.T-300).Select(t=>t.Key).ToList())trends.Remove(key);
            var first=recent.Peek();if(f.T-first.T>360)return;
            foreach(int m in new[]{9,8,3}){
                if(rules.Mode(AlertRules.GrowthKind(m))==0)continue;
                long limit=rules.GrowthLimit(m);
                int confirmed=0;
                foreach(var p in f.Rows.Where(row=>{
                    long baseline=first.Value(row,m);
                    if(baseline<0||row.V[m]-baseline<limit)return false;
                    int multiplier=rules.ProcessFactor(row.Name);
                    return multiplier>0&&row.V[m]-baseline>=limit*multiplier;
                })
                    .OrderByDescending(row=>row.V[m]-first.Value(row,m))){
                    string target=AlertRules.Key(p.Name);
                    int factor=rules.Factor(target);
                    var series=new List<Dot>(recent.Count);
                    foreach(var sample in recent)series.Add(new Dot(sample.T,sample.Value(p,m)));
                    var issue=Evidence.Growth(p,m,series,factor,limit);
                    if(issue!=null){
                        if(m==9&&ReturnedToBaseline(p,series))continue;
                        if(rules.IsGame(p.Name)&&!ConfirmGameGrowth(issue))continue;
                        lock(sync)activity.Add(issue);
                        Notify(issue,target,factor,p.Name+" · "+issue.Note);
                        if(++confirmed>=4)break;
                    }
                }
            }
        }
        public void Dispose(){foreach(var q in subscriptions)q.Dispose();}
    }
}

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
            public long Value(Entry p,int m){
                Counters data;
                return rows.TryGetValue(p.Pid,out data)&&data.Born==p.Born?data.Value(m):-1;
            }
        }
        readonly Queue<Sample> recent=new Queue<Sample>();
        readonly Dictionary<string,Queue<long>> hits=new Dictionary<string,Queue<long>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,long> sent=new Dictionary<string,long>();
        readonly List<EventLogWatcher> subscriptions=new List<EventLogWatcher>();
        readonly Action<string> warn;
        readonly object sync=new object();
        long next;
        public Warnings(Action<string> action){warn=action;}
        public void Subscribe(Action<string> log){
            foreach(string channel in new[]{"System","Application"}){
                try{
                    string test=channel=="System"?"Provider[@Name='Service Control Manager'] and (EventID=7031 or EventID=7034)":"Provider[@Name='Application Error'] and EventID=1000";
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
            if(!it.Crash)return;
            lock(sync){
                Queue<long> list;
                if(!hits.TryGetValue(it.Key,out list))hits[it.Key]=list=new Queue<long>();
                while(list.Count>0&&it.Time-list.Peek()>=300)list.Dequeue();
                list.Enqueue(it.Time);
                if(list.Count>=3)Notify(it.Key,it.Time,it.Subject+" · "+list.Count+Lang.T(" сбоев за последние 5 минут."," crashes in the last 5 minutes."));
            }
        }
        void Notify(string key,long t,string text){
            lock(sync){
                long old;if(sent.TryGetValue(key,out old)&&t-old<3600)return;
                sent[key]=t;
                foreach(var k in sent.Where(x=>t-x.Value>7200).Select(x=>x.Key).ToList())sent.Remove(k);
                foreach(var k in hits.Where(x=>x.Value.Count>0&&t-x.Value.Last()>3600).Select(x=>x.Key).ToList())hits.Remove(k);
            }
            warn(text);
        }
        public void Observe(Frame f){
            recent.Enqueue(new Sample(f));
            while(recent.Count>31)recent.Dequeue();
            if(f.T<next||recent.Count<31)return;
            next=f.T+60;
            var first=recent.Peek();if(f.T-first.T>360)return;
            foreach(int m in new[]{9,8,3}){
                foreach(var p in f.Rows.Where(row=>first.Value(row,m)>=0)
                    .OrderByDescending(row=>row.V[m]-first.Value(row,m)).Take(4)){
                    if(p.V[m]-first.Value(p,m)<(m==9?200:131072))break;
                    var series=new List<Dot>(recent.Count);
                    foreach(var sample in recent)series.Add(new Dot(sample.T,sample.Value(p,m)));
                    var issue=Evidence.Growth(p,m,series);
                    if(issue!=null)Notify(issue.Key,f.T,p.Name+" · "+issue.Note);
                }
            }
        }
        public void Dispose(){foreach(var q in subscriptions)q.Dispose();}
    }
}

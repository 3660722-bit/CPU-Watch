using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;

namespace CpuWatch {
    internal class Reading {
        public int Id,ParentId;
        public string Name;
        public long Start, Time, Busy, PrivateBytes, CommitBytes, Ram, ReadBytes, WriteBytes, Threads, Handles;
        public string Key { get { return Id + "/" + Start; } }
    }

    internal static class Sampler {
        // Process.TotalProcessorTime can miss system services without elevation.
        static ManagementObjectCollection Query(ManagementObjectSearcher search){
            search.Options.Timeout=TimeSpan.FromSeconds(6);
            search.Options.ReturnImmediately=true;search.Options.Rewindable=false;search.Options.BlockSize=64;
            return search.Get();
        }
        public static List<Reading> Read() {
            const string query = "SELECT IDProcess, CreatingProcessID, Name, WorkingSet, WorkingSetPrivate, PrivateBytes, IOReadBytesPersec, IOWriteBytesPersec, ThreadCount, HandleCount, ElapsedTime, PercentProcessorTime, Timestamp_Sys100NS FROM Win32_PerfRawData_PerfProc_Process";
            var list = new List<Reading>();
            using (var search = new ManagementObjectSearcher(query))
            using (var results = Query(search)) {
                foreach (ManagementBaseObject row in results) using (row) {
                    var name = Convert.ToString(row["Name"]);
                    if (name == "_Total" || String.IsNullOrEmpty(name)) continue;
                    int ix = name.LastIndexOf('#'), suffix;
                    if (ix>0 && Int32.TryParse(name.Substring(ix+1), out suffix)) name = name.Substring(0,ix);
                    list.Add(new Reading { Name=name, Id=Convert.ToInt32(row["IDProcess"]), ParentId=Convert.ToInt32(row["CreatingProcessID"]), CommitBytes=Convert.ToInt64(row["PrivateBytes"]), PrivateBytes=Convert.ToInt64(row["WorkingSetPrivate"]), Ram=Convert.ToInt64(row["WorkingSet"]), Threads=Convert.ToInt64(row["ThreadCount"]), Handles=Convert.ToInt64(row["HandleCount"]), ReadBytes=Convert.ToInt64(row["IOReadBytesPersec"]), WriteBytes=Convert.ToInt64(row["IOWriteBytesPersec"]),
                       Start=Convert.ToInt64(row["ElapsedTime"]), Busy=Convert.ToInt64(row["PercentProcessorTime"]),
                       Time=Convert.ToInt64(row["Timestamp_Sys100NS"]) });
                }
            }
            if (list.Count < 2 || !list.Any(p=>p.Id==0)) throw new InvalidOperationException(Lang.T("Нет данных счётчиков Windows","Windows performance counters unavailable"));
            return list;
        }
    }

    internal class Load {
        public Reading Process;
        public double Cores, Seconds, Average;
        public double BackgroundSeconds;
        public bool Alerted;
    }
    internal class Snapshot {
        public double Total;
        public List<Load> Rows=new List<Load>(), Alerts=new List<Load>(), Recovered=new List<Load>();
    }

    internal class Detector {
        public const int Period=10, Duration=3600;
        public const double Threshold=.85;
        public readonly int Count;
        Dictionary<string, Load> last = new Dictionary<string,Load>();
        readonly AlertRules rules;
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        internal static int ForegroundPid(){
            int pid;return GetWindowThreadProcessId(GetForegroundWindow(),out pid)==0?0:pid;
        }
        public Detector(int cores,AlertRules rules=null) { Count=cores;this.rules=rules; }
        public bool Eligible(Load load){
            int duration=rules==null?Duration:rules.Limit(AlertKind.Cpu)*60;
            if(load.Seconds<duration||rules!=null&&rules.Mode(AlertKind.Cpu)==0)return false;
            if(rules!=null&&rules.IsGame(load.Process.Name))return load.BackgroundSeconds>=duration;
            int factor=rules==null?1:rules.ProcessFactor(load.Process.Name);
            return factor>0&&load.Seconds>=duration*factor;
        }
        public void Reset() {last.Clear();}
        public Snapshot Sample(List<Reading> sample) {
            return Sample(sample,ForegroundPid);
        }
        internal Snapshot Sample(List<Reading> sample,Func<int> foreground) {
            int? front=null;
            var snap = new Snapshot { Total=-1 };
            var next = new Dictionary<string,Load>();
            foreach (var r in sample) {
                Load prev, cur=new Load {Process=r};
                next[r.Key]=cur;
                if (!last.TryGetValue(r.Key, out prev) || r.Name!=prev.Process.Name) continue;
                double seconds=(r.Time-prev.Process.Time)/1e7;
                if (seconds<.25 || seconds>Period*2.5 || r.Busy<prev.Process.Busy) continue;
                cur.Cores=(r.Busy-prev.Process.Busy)/1e7/seconds;
                if (r.Id==0) {
                    snap.Total=Math.Max(0, Math.Min(100,100*(1-cur.Cores/Count)));
                    continue;
                }
                if(cur.Cores>=Threshold) {
                    cur.Seconds=prev.Seconds+seconds;
                    if(rules!=null&&rules.IsGame(r.Name)){
                        if(!front.HasValue)front=foreground();
                        if(front.Value!=r.Id)cur.BackgroundSeconds=prev.BackgroundSeconds+seconds;
                    }
                    cur.Average=(prev.Average*prev.Seconds+cur.Cores*seconds)/cur.Seconds;
                    cur.Alerted=Eligible(cur);
                    if(cur.Alerted && !prev.Alerted) snap.Alerts.Add(cur);
                } else if (prev.Alerted&&Eligible(prev)) snap.Recovered.Add(prev);
                if(cur.Cores>0) snap.Rows.Add(cur);
            }
            foreach(var pair in last) if(pair.Value.Alerted && Eligible(pair.Value) && !next.ContainsKey(pair.Key)) snap.Recovered.Add(pair.Value);
            last=next;
            snap.Rows.Sort((a,b)=>b.Cores.CompareTo(a.Cores));
            return snap;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
namespace CpuWatch {
    sealed class Creator {
        public int Pid;
        public long Born;
        public string Name;
        public string Label {get{return String.IsNullOrEmpty(Name)?"PID "+Pid:Name+"  ·  "+Pid;}}
        public static void Resolve(Dictionary<int,Entry> frame){
            foreach(var row in frame.Values){
                var link=row.Parent;
                Entry parent;
                if(link==null||!frame.TryGetValue(link.Pid,out parent))continue;
                // A reused creator PID can now belong to a younger, unrelated program.
                if(parent.Born<=0||parent.Born>=row.Born)continue;
                link.Name=parent.Name;link.Born=parent.Born;
            }
        }
    }
    class Instance {
        public Creator Parent;
        public string Name;
        public int Pid;
        public long Born, First, Last;
        public long CpuSum,GpuSum,CpuN,GpuN,CpuMax=-1,GpuMax=-1,RamMax=-1,VramMax=-1;
        public void Include(long time,long[] v){
            if(First==0||time<First)First=time;
            Last=Math.Max(Last,time);
            if(v[0]>=0){CpuSum+=v[0];CpuN++;CpuMax=Math.Max(CpuMax,v[0]);}
            if(v[1]>=0){GpuSum+=v[1];GpuN++;GpuMax=Math.Max(GpuMax,v[1]);}
            RamMax=Math.Max(RamMax,v[2]);VramMax=Math.Max(VramMax,v[3]);
        }
        public void Merge(Instance p){
            First=Math.Min(First,p.First);Last=Math.Max(Last,p.Last);
            CpuSum+=p.CpuSum;CpuN+=p.CpuN;CpuMax=Math.Max(CpuMax,p.CpuMax);
            GpuSum+=p.GpuSum;GpuN+=p.GpuN;GpuMax=Math.Max(GpuMax,p.GpuMax);
            RamMax=Math.Max(RamMax,p.RamMax);VramMax=Math.Max(VramMax,p.VramMax);
        }
        public string Key {get{return Pid+"/"+Born;}}
    }
    // Trace timestamps are milliseconds, process birth is FILETIME, counters use seconds.
    // Resolve one-to-one within each PID. Never attach a later occupant of the same PID.
    static class RunMatch {
        static string Normal(string name){
            return name!=null&&name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?name.Substring(0,name.Length-4):name;
        }
        public static bool SameName(Instance a,Instance b){
            return !String.IsNullOrEmpty(a.Name)&&String.Equals(Normal(a.Name),Normal(b.Name),StringComparison.OrdinalIgnoreCase);
        }
        public static Dictionary<Instance,Instance> Link(IEnumerable<Instance> events,IEnumerable<Instance> runs){
            var result=new Dictionary<Instance,Instance>();
            var measured=runs.Where(p=>p.Born>=116444736000000000L).GroupBy(p=>p.Key).Select(g=>g.First()).ToLookup(p=>p.Pid);
            foreach(var group in events.Where(x=>x.First>0).GroupBy(x=>x.Pid)){
                var trace=group.OrderBy(x=>x.First).ToArray();
                var candidates=new Dictionary<Instance,List<Instance>>();
                var hits=new Dictionary<string,int>();
                foreach(var p in measured[group.Key]){
                    long birth=(p.Born-116444736000000000L)/10000;
                    for(int i=0;i<trace.Length;i++){
                        var e=trace[i];
                        if(e.First>birth+2000)break;
                        if(Math.Abs(e.First-birth)>2000||!SameName(e,p))continue;
                        if(e.Last>0&&(birth>e.Last||p.First*1000>e.Last+999))continue;
                        if(i+1<trace.Length&&(birth>=trace[i+1].First||p.First*1000>=trace[i+1].First))continue;
                        if(i>0&&birth<trace[i-1].First)continue;
                        if(!candidates.ContainsKey(e))candidates[e]=new List<Instance>();
                        candidates[e].Add(p);
                        hits[p.Key]=hits.ContainsKey(p.Key)?hits[p.Key]+1:1;
                    }
                }
                foreach(var pair in candidates)
                    if(pair.Value.Count==1&&hits[pair.Value[0].Key]==1)result.Add(pair.Key,pair.Value[0]);
            }
            return result;
        }
    }
    class Entry : Instance {
        public Signal FamilyAlert; // live marker on the root only, never a per-PID measurement
        public long CommitKiB; // live only
        public int RenderLoad; // Live 3D/compute only, in basis points. Never stored in the archive.
        public long[] V=new long[10]; // CPU and GPU basis points, resident KiB, dedicated and shared GPU KiB, I/O B/s, threads, private KiB, handles
    }
    class Frame {
        internal CellTrends Trends; // Only for an explicitly selected historical snapshot.
        public long TotalKiB,FreeKiB; // live only
        public CoreInfo[] Cores;
        public long T;
        public long[] V=new long[10];
        public List<Entry> Rows=new List<Entry>();
        public static readonly DateTime Epoch=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
        public static long Unix(DateTime d){return (long)(d.ToUniversalTime()-Epoch).TotalSeconds;}
        public static DateTime Local(long t){return Epoch.AddSeconds(t).ToLocalTime();}
    }
    class Engine {
        public long Time;
        public ulong Busy;
        public int Pid;
        public string Device;
    }
    class MonitorData : IDisposable {
        PdhCounters engineQuery,processQuery,adapterQuery;
        DateTime nativeRetry,engineRetry,processRetry,adapterRetry;
        internal bool NativeProcesses {get{return nativeRetry==DateTime.MinValue;}}
        internal bool NativeGpu {get{return engineQuery!=null;}}
        public void Dispose(){
            foreach(var q in new[]{engineQuery,processQuery,adapterQuery})if(q!=null)q.Dispose();
        }
        List<Reading> Processes(){
            if(DateTime.UtcNow>=nativeRetry)try{
                var r=ProcessSnapshot.Read();nativeRetry=DateTime.MinValue;return r;
            }catch(Exception){nativeRetry=DateTime.UtcNow.AddMinutes(5);}
            return Sampler.Read();
        }
        static bool Fast(ref PdhCounters query,ref DateTime retry,string group,Action<int,string,long> receive){
            if(DateTime.UtcNow<retry)return false;
            try{
                if(query==null)query=new PdhCounters(group,group=="GPU Engine"?new[]{"Running Time"}:new[]{"Dedicated Usage","Shared Usage"});
                query.Read(receive);
                return true;
            }catch(Exception){
                if(query!=null)query.Dispose();query=null;
                retry=DateTime.UtcNow.AddMinutes(5);return false;
            }
        }
        bool FastMemory(Dictionary<int,Entry> byPid){
            if(Fast(ref processQuery,ref processRetry,"GPU Process Memory",(i,name,v)=>{
                int split=name.IndexOf('_',4),pid;Entry item;
                if(split>4&&Int32.TryParse(name.Substring(4,split-4),out pid)&&byPid.TryGetValue(pid,out item))
                    item.V[3+i]+=v/1024;
            }))return true;
            foreach(var item in byPid.Values)item.V[3]=item.V[4]=0;
            return false;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Memory { public uint Length,Load; public ulong Total,Free,Page,PageFree,Virtual,VirtualFree,Extended; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory m);
        Dictionary<string,Reading> prior=new Dictionary<string,Reading>();
        Dictionary<string,Engine> engines=new Dictionary<string,Engine>();
        DateTime retryEngine,retryMemory,retryAdapters;
        // Windows can attribute the same allocation to several processes, especially DWM.
        // Read each physical adapter once. Never use a sum of process counters as a fallback.
        void ReadAdapterMemory(Frame f){
            long video=-1,shared=-1;
            var totals=new long[2];
            if(Fast(ref adapterQuery,ref adapterRetry,"GPU Adapter Memory",(i,name,v)=>totals[i]=checked(totals[i]+v))){
                SetAdapterMemory(f,totals[0]/1024,totals[1]/1024);return;
            }
            if(DateTime.UtcNow>=retryAdapters)try{
                long dedicatedBytes=0,sharedBytes=0;
                var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using(var q=new ManagementObjectSearcher("SELECT Name,DedicatedUsage,SharedUsage FROM Win32_PerfRawData_GPUPerformanceCounters_GPUAdapterMemory"))
                using(var rows=Timed(q))foreach(ManagementBaseObject r in rows)using(r){
                    var name=r["Name"] as string;
                    if(String.IsNullOrEmpty(name)||name=="_Total"||!names.Add(name))continue;
                    if(r["DedicatedUsage"]==null||r["SharedUsage"]==null)throw new InvalidOperationException();
                    dedicatedBytes=checked(dedicatedBytes+Convert.ToInt64(r["DedicatedUsage"]));
                    sharedBytes=checked(sharedBytes+Convert.ToInt64(r["SharedUsage"]));
                }
                if(names.Count>0){video=dedicatedBytes/1024;shared=sharedBytes/1024;}
            }catch(Exception){retryAdapters=DateTime.UtcNow.AddMinutes(5);}
            SetAdapterMemory(f,video,shared);
        }
        internal static void SetAdapterMemory(Frame f,long video,long shared){
            f.V[3]=video;f.V[4]=shared;
            // Inconsistent per-process counters cannot support a growth alert.
            foreach(var p in f.Rows)
                for(int m=3;m<=4;m++)if(f.V[m]>=0&&p.V[m]>f.V[m])p.V[m]=-1;
        }
        public List<Reading> Readings;
        Dictionary<string,Engine> Gpu(){
            var result=new Dictionary<string,Engine>();
            long stamp=DateTime.UtcNow.ToFileTimeUtc();
            if(Fast(ref engineQuery,ref engineRetry,"GPU Engine",(i,name,v)=>{
                int sep=name.IndexOf("_luid_",StringComparison.Ordinal),id;
                if(sep>4&&int.TryParse(name.Substring(4,sep-4),out id))
                    result[name]=new Engine{Time=stamp,Busy=unchecked((ulong)v),Pid=id,Device=name.Substring(sep)};
            })&&result.Count>0)return result;
            result.Clear();
            using(var q=new ManagementObjectSearcher("SELECT Name,RunningTime,Timestamp_Sys100NS FROM Win32_PerfRawData_GPUPerformanceCounters_GPUEngine"))
            using(var rows=Timed(q))
            foreach(ManagementBaseObject r in rows)using(r){
                var name=(string)r["Name"];
                int split=name.IndexOf("_luid_",StringComparison.Ordinal), pid;
                if(split<=4||!int.TryParse(name.Substring(4,split-4),out pid))continue;
                result[name]=new Engine{Time=Convert.ToInt64(r["Timestamp_Sys100NS"]),Busy=Convert.ToUInt64(r["RunningTime"]),Pid=pid,Device=name.Substring(split)};
            }
            return result;
        }
        static ManagementObjectCollection Timed(ManagementObjectSearcher q){
            q.Options.Timeout=TimeSpan.FromSeconds(5);
            q.Options.ReturnImmediately=true;q.Options.Rewindable=false;q.Options.BlockSize=64;
            return q.Get();
        }
        internal void GpuIntervals(Frame f,Dictionary<int,Entry> byPid,Dictionary<string,Engine> now){
            var device=new Dictionary<string,double>();
            var incomplete=new HashSet<int>();
            bool partial=false;
            foreach(var pair in now){
                var e=pair.Value;Engine prev;Entry item;
                if(!byPid.TryGetValue(e.Pid,out item)){if(e.Busy>0)partial=true;continue;}
                if(!engines.TryGetValue(pair.Key,out prev)||!prior.ContainsKey(item.Key)||
                    e.Time-prev.Time<2500000||e.Time-prev.Time>250000000||e.Busy<prev.Busy){
                    incomplete.Add(e.Pid);
                    if(e.Busy>0||prev!=null)partial=true;
                    continue;
                }
                // The provider reports a UInt64 counter. Only its delta is a duration.
                // Some drivers use an origin above Int64.MaxValue even at idle.
                ulong elapsed=(ulong)(e.Time-prev.Time),delta=e.Busy-prev.Busy;
                if(delta>elapsed*2){incomplete.Add(e.Pid);partial=true;continue;}
                double used=Math.Min(10000,10000.0*delta/elapsed);
                if(IsRenderEngine(e.Device))item.RenderLoad=Math.Max(item.RenderLoad,(int)Math.Round(used));
                double total;device.TryGetValue(e.Device,out total);device[e.Device]=total+used;
                item.V[1]=Math.Max(item.V[1],(long)Math.Round(used));
            }
            foreach(int pid in incomplete)byPid[pid].V[1]=-1;
            f.V[1]=!partial&&device.Count>0?Math.Min(10000,(long)Math.Round(device.Values.Max())):-1;
            engines=now;
        }
        internal static bool IsRenderEngine(string device){
            return device!=null&&(device.IndexOf("_engtype_3D",StringComparison.OrdinalIgnoreCase)>=0||
                device.IndexOf("_engtype_Compute",StringComparison.OrdinalIgnoreCase)>=0);
        }
        static long Rate(long a,long b,double sec){return a<b?-1:(long)Math.Round((a-b)/sec);}
        public Frame Read(Detector detector,out Snapshot snap){
            Readings=Processes();
            snap=detector.Sample(Readings);
            var f=new Frame{T=Frame.Unix(DateTime.UtcNow)};
            f.V[0]=(long)Math.Round(snap.Total*100);
            var mem=new Memory{Length=(uint)Marshal.SizeOf(typeof(Memory))};
            f.V[2]=GlobalMemoryStatusEx(ref mem)?(long)((mem.Total-mem.Free)/1024):-1;
            if(f.V[2]>=0){f.TotalKiB=(long)(mem.Total/1024);f.FreeKiB=(long)(mem.Free/1024);}
            var byPid=new Dictionary<int,Entry>();
            foreach(var p in Readings){
                if(p.Id<=0)continue;
                var item=new Entry{Name=p.Name,Pid=p.Id,Born=p.Start,First=f.T,Last=f.T};
                if(p.ParentId>0&&p.ParentId!=p.Id)item.Parent=new Creator{Pid=p.ParentId};
                var v=item.V; v[0]=v[1]=v[5]=v[6]=-1; v[2]=p.Ram/1024; v[7]=p.Threads;v[8]=p.PrivateBytes/1024;item.CommitKiB=p.CommitBytes/1024;v[9]=p.Handles;
                Reading old;
                if(prior.TryGetValue(p.Key,out old)&&old.Name==p.Name){
                    double sec=(p.Time-old.Time)/1e7;
                    if(sec>=.25&&sec<=25){
                        if(p.Busy>=old.Busy)v[0]=Math.Min(10000,(long)Math.Round((p.Busy-old.Busy)/sec/1000/detector.Count));
                        v[5]=Rate(p.ReadBytes,old.ReadBytes,sec);v[6]=Rate(p.WriteBytes,old.WriteBytes,sec);
                    }
                }
                byPid[p.Id]=item; f.Rows.Add(item);
            }
            Creator.Resolve(byPid);
            f.V[1]=-1;
            if(DateTime.UtcNow>=retryEngine)try{
                GpuIntervals(f,byPid,Gpu());
            }catch(Exception){engines.Clear();retryEngine=DateTime.UtcNow.AddMinutes(5);}
            bool available=FastMemory(byPid);
            if(!available&&DateTime.UtcNow>=retryMemory)try{
                using(var q=new ManagementObjectSearcher("SELECT Name,DedicatedUsage,SharedUsage FROM Win32_PerfRawData_GPUPerformanceCounters_GPUProcessMemory"))
                using(var rows=Timed(q))foreach(ManagementBaseObject r in rows)using(r){
                    var parts=((string)r["Name"]).Split('_');int pid;Entry item;
                    if(parts.Length<3||!int.TryParse(parts[1],out pid))continue;
                    available=true;
                    if(!byPid.TryGetValue(pid,out item))continue;
                    item.V[3]+=Convert.ToInt64(r["DedicatedUsage"])/1024;
                    item.V[4]+=Convert.ToInt64(r["SharedUsage"])/1024;
                }
            }catch(Exception){available=false;retryMemory=DateTime.UtcNow.AddMinutes(5);}
            if(!available)foreach(var item in f.Rows)item.V[3]=item.V[4]=-1;
            ReadAdapterMemory(f);
            for(int i=5;i<f.V.Length;i++)f.V[i]=f.Rows.Any(p=>p.V[i]>=0)?f.Rows.Sum(p=>Math.Max(0,p.V[i])):-1;
            prior=Readings.GroupBy(p=>p.Key).ToDictionary(g=>g.Key,g=>g.First());
            return f;
        }
    }
}

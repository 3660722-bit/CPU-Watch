using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
namespace CpuWatch {
    class Instance {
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
    class Entry : Instance {
        public long[] V=new long[10]; // CPU and GPU basis points, resident KiB, dedicated and shared GPU KiB, I/O B/s, threads, private KiB, handles
    }
    class Frame {
        public long T;
        public long[] V=new long[10];
        public List<Entry> Rows=new List<Entry>();
        public static readonly DateTime Epoch=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
        public static long Unix(DateTime d){return (long)(d.ToUniversalTime()-Epoch).TotalSeconds;}
        public static DateTime Local(long t){return Epoch.AddSeconds(t).ToLocalTime();}
    }
    class Engine {
        public long Time, Busy;
        public int Pid;
        public string Device;
    }
    class MonitorData {
        [StructLayout(LayoutKind.Sequential)]
        struct Memory { public uint Length,Load; public ulong Total,Free,Page,PageFree,Virtual,VirtualFree,Extended; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory m);
        Dictionary<string,Reading> prior=new Dictionary<string,Reading>();
        Dictionary<string,Engine> engines=new Dictionary<string,Engine>();
        DateTime retryEngine,retryMemory;
        public List<Reading> Readings;
        static Dictionary<string,Engine> Gpu(){
            var result=new Dictionary<string,Engine>();
            using(var q=new ManagementObjectSearcher("SELECT Name,RunningTime,Timestamp_Sys100NS FROM Win32_PerfRawData_GPUPerformanceCounters_GPUEngine WHERE RunningTime>0"))
            using(var rows=q.Get())foreach(ManagementBaseObject r in rows)using(r){
                var name=(string)r["Name"];
                int split=name.IndexOf("_luid_",StringComparison.Ordinal), pid;
                if(split<=4||!int.TryParse(name.Substring(4,split-4),out pid))continue;
                result[name]=new Engine{Time=Convert.ToInt64(r["Timestamp_Sys100NS"]),Busy=Convert.ToInt64(r["RunningTime"]),Pid=pid,Device=name.Substring(split)};
            }
            return result;
        }
        static long Rate(long a,long b,double sec){return a<b?-1:(long)Math.Round((a-b)/sec);}
        public Frame Read(Detector detector,out Snapshot snap){
            Readings=Sampler.Read();
            snap=detector.Sample(Readings);
            var f=new Frame{T=Frame.Unix(DateTime.UtcNow)};
            f.V[0]=(long)Math.Round(snap.Total*100);
            var mem=new Memory{Length=(uint)Marshal.SizeOf(typeof(Memory))};
            f.V[2]=GlobalMemoryStatusEx(ref mem)?(long)((mem.Total-mem.Free)/1024):-1;
            var byPid=new Dictionary<int,Entry>();
            foreach(var p in Readings){
                if(p.Id<=0)continue;
                var item=new Entry{Name=p.Name,Pid=p.Id,Born=p.Start,First=f.T,Last=f.T};
                var v=item.V; v[0]=v[1]=v[5]=v[6]=-1; v[2]=p.Ram/1024; v[7]=p.Threads;v[8]=p.PrivateBytes/1024;v[9]=p.Handles;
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
            f.V[1]=-1;
            if(DateTime.UtcNow>=retryEngine)try{
                var now=Gpu();
                var device=new Dictionary<string,double>();
                foreach(var pair in now){
                    var e=pair.Value; Engine prev; Entry item;
                    if(!engines.TryGetValue(pair.Key,out prev)||!byPid.TryGetValue(e.Pid,out item)||!prior.ContainsKey(item.Key))continue;
                    long ticks=e.Time-prev.Time;
                    if(ticks<2500000||ticks>250000000||e.Busy<prev.Busy)continue;
                    double used=Math.Min(10000,10000.0*(e.Busy-prev.Busy)/ticks);
                    double total;device.TryGetValue(e.Device,out total);device[e.Device]=total+used;
                    item.V[1]=Math.Max(item.V[1],(long)Math.Round(used));
                }
                if(device.Count>0){
                    f.V[1]=Math.Min(10000,(long)Math.Round(device.Values.Max()));
                    foreach(var item in f.Rows)if(item.V[1]<0&&prior.ContainsKey(item.Key))item.V[1]=0;
                }
                engines=now;
            }catch(Exception){engines.Clear();retryEngine=DateTime.UtcNow.AddMinutes(5);}
            bool available=false;
            if(DateTime.UtcNow>=retryMemory)try{
                using(var q=new ManagementObjectSearcher("SELECT Name,DedicatedUsage,SharedUsage FROM Win32_PerfRawData_GPUPerformanceCounters_GPUProcessMemory"))
                using(var rows=q.Get())foreach(ManagementBaseObject r in rows)using(r){
                    var parts=((string)r["Name"]).Split('_');int pid;Entry item;
                    if(parts.Length<3||!int.TryParse(parts[1],out pid))continue;
                    available=true;
                    if(!byPid.TryGetValue(pid,out item))continue;
                    item.V[3]+=Convert.ToInt64(r["DedicatedUsage"])/1024;
                    item.V[4]+=Convert.ToInt64(r["SharedUsage"])/1024;
                }
            }catch(Exception){available=false;retryMemory=DateTime.UtcNow.AddMinutes(5);}
            if(!available)foreach(var item in f.Rows)item.V[3]=item.V[4]=-1;
            for(int i=3;i<f.V.Length;i++)f.V[i]=f.Rows.Any(p=>p.V[i]>=0)?f.Rows.Sum(p=>Math.Max(0,p.V[i])):-1;
            prior=Readings.GroupBy(p=>p.Key).ToDictionary(g=>g.Key,g=>g.First());
            return f;
        }
    }
}

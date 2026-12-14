using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
namespace CpuWatch{
 static class ArchiveChecks{
    static void Assert(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);}
    static void GpuChecks(){
        var source=new MonitorData();
        var item=new Entry{Name="GPU test",Pid=120,Born=33};
        var rows=new System.Collections.Generic.Dictionary<int,Entry>{{120,item}};
        var f=new Frame();
        var history=(System.Collections.Generic.Dictionary<string,Reading>)typeof(MonitorData)
            .GetField("prior",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(source);
        history[item.Key]=new Reading{Id=item.Pid,Start=item.Born};
        Action<long,ulong,ulong> measure=(time,busy,other)=>{
            item.V[1]=-1;
            source.GpuIntervals(f,rows,new System.Collections.Generic.Dictionary<string,Engine>{
                {"A",new Engine{Pid=item.Pid,Device="A",Time=time,Busy=busy}},
                {"B",new Engine{Pid=item.Pid,Device="B",Time=time,Busy=other}}
            });
        };
        const ulong origin=18446744063739209303UL;
        measure(0,origin,0);
        Assert(f.V[1]<0&&item.V[1]<0,"GPU first sample unknown");
        measure(10000000,origin,0);
        Assert(f.V[1]==0&&item.V[1]==0,"GPU confirmed idle with unsigned source");
        measure(20000000,origin+2500000,1000000);
        Assert(f.V[1]==2500&&item.V[1]==2500,"GPU max across engines and unsigned delta");
        measure(30000000,0,1500000);
        Assert(f.V[1]<0&&item.V[1]<0,"GPU reset is unknown despite another valid device");
        measure(40000000,1500000,1500000);
        Assert(f.V[1]==1500&&item.V[1]==1500,"GPU recovers on next interval");
        item.Born++;
        measure(50000000,2000000,1600000);
        Assert(f.V[1]<0&&item.V[1]<0,"GPU PID reuse needs a new baseline");
    }
    public static void Test(){
        GpuChecks();
        string root=Path.Combine(Path.GetTempPath(),"CpuWatch-"+Guid.NewGuid().ToString("N"));
        try{
            var store=new Archive(root);
            long hour=Frame.Unix(DateTime.UtcNow)/3600*3600-6*3600;
            var born=Frame.Epoch.AddSeconds(hour).ToFileTimeUtc();
            var child=new Entry{Pid=55,Name="ChildApp",Born=born,Parent=new Creator{Pid=40}};
            var parent=new Entry{Pid=40,Name="WrongApp",Born=born+1};
            var map=new System.Collections.Generic.Dictionary<int,Entry>{{55,child},{40,parent}};
            Creator.Resolve(map);
            Assert(child.Parent.Name==null,"never substitute a younger creator PID");
            parent.Born=born-10000;parent.Name="Starter";
            Creator.Resolve(map);
            Assert(child.Parent.Name=="Starter","validated parent name");
            foreach(int offset in new[]{10,3600,20,3610,3620}){
                var a=new Frame{T=hour+offset};
                if(offset>10)child.Parent=new Creator{Pid=40};
                child.V[0]=offset;a.Rows.Add(child);store.Save(a);
            }
            store=new Archive(root);
            Assert(store.Plot(hour,hour+3650,0,child).Select(x=>x.Value).SequenceEqual(new long[]{10,20,3600,3610,3620}),"clock rollback merges compacted hour");
            Assert(store.At(hour+10).Rows.Single().Parent.Name=="Starter"&&store.List(hour,hour+3650).Single().Parent.Name=="Starter","creator survives exit, compaction and reopen");
            var observed=new Instance{First=hour*1000,Last=(hour+15)*1000,Pid=55,Name="ChildApp.exe"};
            var other=new Instance{Pid=55,Name="ChildApp",Born=born+1000,First=hour+2};
            Assert(RunMatch.Link(new[]{observed},new[]{child}).Count==1&&RunMatch.Link(new[]{observed},new[]{child,other}).Count==0,"unique lifetime required for start matching");
            observed.Name="Different";
            Assert(RunMatch.Link(new[]{observed},new[]{child}).Count==0,"PID alone never matches");
            var peak=new Freeze.Peak{Metric=0};
            var high=new Frame{T=hour};high.V[0]=8000;
            var low=new Frame{T=hour+10};low.V[0]=200;
            var jump=new Frame{T=hour+20};jump.V[0]=5600;
            peak.Add(high,null);peak.Add(low,high);peak.Add(jump,low);
            Assert(peak.Value==8000&&peak.LatestChange.Time==jump.T,"later spike below absolute maximum");
            Snapshot snap;var monitor=new Detector(Environment.ProcessorCount);var input=new MonitorData();
            input.Read(monitor,out snap);Thread.Sleep(1500);
            var f=input.Read(monitor,out snap);long t=f.T/3600*3600-7200;
            Assert(f.Rows.Count>=snap.Rows.Count&&f.Rows.Any(p=>p.V[2]>0)&&f.V[0]>=0,"all processes incl. memory");
            Console.WriteLine("Windows: {0} processes, CPU {1:F2}%, GPU {2:F2}%, RAM {3} MiB, VRAM {4} MiB, Shared {5} MiB",f.Rows.Count,f.V[0]/100.0,f.V[1]/100.0,f.V[2]/1024,f.V[3]/1024,f.V[4]/1024);
            var example=f.Rows.First();example.Name="Тест 'проверка'";example.V[0]=0;
            for(int i=0;i<12;i++){f.T=t+i*10;example.V[5]=i*1000;store.Save(f);}
            Assert(store.At(t).Rows.First().V[5]==0&&store.Plot(t,t+130,5,example).Last().Value==11000,"live graph");
            var previous=new Instance{Born=example.Born,Pid=example.Pid};example.Born++;f.T=t+3600;
            store.Save(f);store=new Archive(root);
            var back=store.At(t+50);
            Assert(back.Rows.Count==f.Rows.Count&&back.Rows.Any(p=>p.Key==previous.Key&&p.V[5]==5000&&p.Name==example.Name),"restore compacted hour with original PID and name");
            Assert(store.Plot(t,f.T,5,previous).Count==12 && store.Plot(t,f.T,0,example).Count==1&&store.List(t,f.T).Count==f.Rows.Count+1,"PID reuse, sleep gap, archived and recent");
            var stats=store.List(t+20,t+60).Single(p=>p.Key==previous.Key);
            Assert(stats.First==t+20&&stats.Last==t+60&&stats.CpuN==5&&stats.CpuMax==0&&stats.CpuSum==0,"partial hour exact range and idle samples");
            var all=store.List(t,f.T);Assert(all.Single(p=>p.Key==previous.Key).CpuN==12&&all.Single(p=>p.Key==example.Key).CpuN==1,"merged archive statistics");
            store.Event(t*1000+100,123,"тест",true);store.Event(t*1000+220,123,"тест",false);
            var ev=store.Events(t,t+1).Single();Assert(ev.Last-ev.First==120,"sub-second launch without counter samples");
            f.T=t+Archive.Life+4000;store.Save(f);
            Assert(store.At(t)==null&&store.Events(t,t+1).Count==0&&store.Plot(t,f.T,0,previous).Count==0,"30 day retention");
        }finally{
            if(Directory.Exists(root)){
                foreach(var p in Directory.GetFiles(root,"history.db*"))File.Delete(p);
                Directory.Delete(root);
            }
        }
    }
 }
}

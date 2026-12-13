using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
namespace CpuWatch{
 static class ArchiveChecks{
    static void Assert(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);}
    public static void Test(){
        string root=Path.Combine(Path.GetTempPath(),"CpuWatch-"+Guid.NewGuid().ToString("N"));
        try{
            var store=new Archive(root);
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

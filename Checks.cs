using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
namespace CpuWatch{
 class Checks{
    static Detector detector=new Detector(24);
    static long now=1000000,busy=0;
    static Snapshot Tick(double cores,int seconds=10,int start=1,bool include=true){
        now+=seconds*10000000L;busy+=(long)(cores*seconds*10000000);
        var list=new List<Reading>{new Reading{Name="Idle",Id=0,Time=now,Busy=22*now}};
        if(include)list.Add(new Reading{Name="Test",Id=42,Start=start,Time=now,Busy=busy});
        return detector.Sample(list);
    }
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
    public static int Main(){
        try{
        Tick(0);
        for(int i=0;i<29;i++)if(Tick(1).Alerts.Count>0)throw new Exception("early");
        var s=Tick(1);Check(s.Alerts.Count==1 && s.Rows[0].Seconds==300 && Math.Abs(s.Total-8.3333)<.001,"one core sustained, 24 logical CPUs");
        Check(Tick(1).Alerts.Count==0,"no duplicate");
        Check(Tick(.1).Recovered.Count==1,"recovery");
        for(int i=0;i<40;i++)if(Tick(i%2==0?3:.1).Alerts.Count>0)throw new Exception("spike");
        Check(Tick(.85).Rows[0].Seconds==10,"short peaks and exact threshold");
        Check(Tick(1,10,2).Rows.Count==0,"same PID new start");
        Check(Tick(1,1800,2).Alerts.Count==0,"sleep");
        for(int i=0;i<30;i++)s=Tick(2,10,2);
        Check(s.Alerts.Count==1&&Tick(0,10,2,false).Recovered.Count==1,"multiple cores and process exit");
        detector.Reset();
        var a=Sampler.Read();detector.Sample(a);Thread.Sleep(2000);var b=Sampler.Read();s=detector.Sample(b);
        Check(s.Total>=0 && s.Rows.Count>0,"Windows counters");
        using(var self=System.Diagnostics.Process.GetCurrentProcess()){
            var me=b.Single(p=>p.Id==self.Id);
            var row=new Entry{Name=me.Name,Pid=me.Id,Born=me.Start,First=Frame.Unix(DateTime.Now)};
            Check(String.Equals(ProcessMenu.ImagePath(row),self.MainModule.FileName,StringComparison.OrdinalIgnoreCase),"live process image path");
            Check(!ProcessMenu.Summary(row,false).Contains(me.Name)&&ProcessMenu.Summary(row,true).Contains(me.Name),"process report opt-in name");
            row.Born--;
            Check(ProcessMenu.ImagePath(row)==null,"reject recycled PID");
            row.Born=0;
            Check(ProcessMenu.ImagePath(row)==null,"event without creation timestamp");
        }
        Console.WriteLine("CPU {0:F2}%, {1} processes, NV display present: {2}",s.Total,b.Count,b.Count(x=>x.Name=="NVDisplay.Container"));
        foreach(var r in s.Rows.Where(r=>r.Process.Name=="NVDisplay.Container"))Console.WriteLine("NV PID {0}, {1:F3} cores",r.Process.Id,r.Cores);
        ArchiveChecks.Test();return 0;
        }catch(Exception e){Console.WriteLine(e);return 1;}
    }
 }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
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
    static void SmartRestartChecks(){
        var razer=Enumerable.Range(0,721).Select(i=>new Dot(i*10,67414+(13208L*i)/360)).ToList();
        Func<IEnumerable<Dot>,long,bool> confirm=(points,end)=>SmartRestart.Confirmed(new HandleTrend(points.ToList()),end,8000);
        Check(confirm(razer,7200),"Razer-shaped rise qualifies after two hours");
        Check(!confirm(razer.Take(361),3600),"one hour alone cannot qualify");
        Check(!confirm(razer.Where(d=>d.Time<3500||d.Time>3600),7200),"a resumed session starts a new observation window");
        Check(!confirm(razer.Select(d=>new Dot(d.Time,67414+(d.Time/10)%180*125)),7200),"periodic cleanup cannot qualify");
        Check(!confirm(razer.Select(d=>new Dot(d.Time,d.Time<3600?67414:98000)),7200),"one large jump cannot qualify");
        Check(!confirm(razer.Select(d=>new Dot(d.Time,67414+Math.Min(6300,d.Time)*4)),7200),"a flat idle tail cannot qualify");
        Check(!confirm(razer,7210),"stale sample cannot qualify");
    }
    static void FamilyChecks(){
        var dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"CpuWatch-family-"+Guid.NewGuid().ToString("N"));
        var rules=new AlertRules(dir);
        var events=new List<Signal>();
        var monitor=new CriticalAlerts(rules,null,24,events.Add);
        var f=new Frame{T=100000};
        var root=new Entry{Pid=42,Born=100,Name="Split"};
        var child=new Entry{Pid=43,Born=101,Name="Split",Parent=new Creator{Pid=42,Born=100}};
        f.Rows.Add(root);f.Rows.Add(child);
        int reads=0,probes=0;
        monitor.CheckWrist=t=>{probes++;return true;};
        root.V[0]=child.V[0]=210;
        root.V[6]=child.V[6]=2000000;
        Action<int> tick=front=>{
            f.T+=10;
            monitor.Observe(f,front,()=>{
                reads++;
                return f.Rows.ToDictionary(p=>p.Pid,p=>new DiskWrites{Born=p.Born,Bytes=f.T*600000L});
            });
        };
        for(int i=0;i<=720;i++)tick(0);
        Check(reads==121&&probes==0&&events.Count==3&&events[0].Time==103610&&events[0].FamilyCode==Signal.CpuFamily&&
            !rules.Popup(events[0],()=>0)&&events[1].FamilyCode==Signal.HeavyFamily&&events[2].FamilyCode==Signal.DiskFamily,
            "split CPU and real disk activity, separate quiet and critical thresholds, no extra sampling");
        Check(root.FamilyAlert!=null&&child.FamilyAlert==null&&events.All(s=>s.MeasuredRun==null)&&
            events.All(s=>Signal.Watch(s.Time,s.WatchMessage()).Key==s.Key),"family alerts survive log round trip without blaming one PID");
        using(var warnings=new Warnings((m,k,x)=>{},rules)){
            var marks=warnings.Markers(f,new Snapshot());
            Check(marks.Count==1&&marks[root.Pid].Priority==4,"actionable group marker on the verified root");
        }
        tick(43);
        Check(root.FamilyAlert==null,"foreground child clears background family marker");
        events.Clear();monitor=new CriticalAlerts(rules,null,24,events.Add);
        for(int i=0;i<=360;i++){
            root.V[0]=i%2==0?416:0;child.V[0]=416-root.V[0];tick(0);
        }
        Check(events.Count==1&&events[0].FamilyCode==Signal.CpuFamily,"alternating busy PIDs trigger a single family alert");
        events.Clear();monitor=new CriticalAlerts(rules,null,24,events.Add);
        for(int i=0;i<=360;i++)tick(0);
        Check(events.Count==0,"one continuously busy PID does not duplicate its ordinary CPU alert");
        root.V[0]=child.V[0]=210;
        events.Clear();monitor=new CriticalAlerts(rules,null,24,events.Add);
        monitor.CheckWrist=t=>{probes++;return true;};
        root.Name=child.Name="RazerAppEngine";
        child.Parent.Born=99;
        for(int i=0;i<13;i++)tick(0);
        child.Parent.Born=100;
        for(int i=0;i<13;i++)tick(43);
        for(int i=0;i<6;i++)tick(0);
        f.T+=30;
        for(int i=0;i<6;i++)tick(0);
        Check(events.Count==0&&probes==0,"unrelated PID, foreground renderer, gap and short spikes cannot trigger wrist check");
        for(int i=0;i<6;i++)tick(0);
        Check(events.Count==1&&probes==1&&events[0].FamilyCode==Signal.Wrist&&
            new Incident(new[]{Signal.Watch(f.T,events[0].WatchMessage())}).Summary.Advice.Contains("подставку"),
            "Razer evidence after a full minute, bounded probe and actionable diagnosis");
        child.V[6]=root.V[6]=0;
        for(int i=0;i<12;i++)tick(0);
        Check(root.FamilyAlert==null&&probes==1,"Razer recovery clears marker and stops file access");
        child.V[6]=root.V[6]=2000000;
        rules.Set(AlertRules.Key(root.Name),0);
        for(int i=0;i<13;i++)tick(0);
        rules.Set(AlertRules.Key(root.Name),AlertRules.Game);
        for(int i=0;i<13;i++)tick(0);
        Check(probes==1,"muted and game families skip wrist checks");
        rules.Set(AlertRules.Key(root.Name),1);
        foreach(int category in new[]{0,8}){
            rules.Configure("n:mode"+category,0);
            for(int i=0;i<12;i++)tick(0);
            rules.Configure("n:mode"+category,2);
        }
        Check(probes==1,"disabled CPU or disk checks prevent Synapse file access");
        for(int i=0;i<5;i++)tick(0);
        child.Parent.Born=root.Born=99;
        for(int i=0;i<6;i++)tick(0);
        Check(probes==1,"recycled root PID restarts family observation");
        tick(0);
        Check(probes==2&&events.Count==1,"reconfirmed incident has a per-app cooldown");
        var nowLocal=new DateTime(2026,12,16,3,24,52);
        Func<int,int,int,bool> wrist=(step,age,flip)=>{
            var text=new System.Text.StringBuilder();
            for(int i=0;i<=30;i++){
                text.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                    "[{0:yyyy/MM/dd HH:mm:ss.fff}] info: HardwareEventHandler.onWristRestChange() productId:653, instanceId:{{test}}, isWristRestConnected:{1} ==>\r\n",
                    nowLocal.AddMilliseconds((i-30)*step).AddSeconds(-age),i%2*flip);
            }
            using(var stream=new System.IO.MemoryStream(System.Text.Encoding.ASCII.GetBytes(text.ToString())))
                return RazerWrist.Alternating(stream,nowLocal);
        };
        Check(wrist(32,0,1)&&!wrist(32,60,1)&&!wrist(32,0,0)&&!wrist(500,0,1),
            "only fresh rapid alternating BlackWidow rest events qualify");
    }
    static void CriticalChecks(){
        var dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"CpuWatch-quiet-"+Guid.NewGuid().ToString("N"));
        var rules=new AlertRules(dir);
        var ordinary=new Signal{Type="Нагрузка",Subject="Example",Pid=73};
        var crash=new Signal{Type="Падения",Subject="Example",Pid=73};
        Check(rules.WindowsMode==AlertRules.Quiet&&!rules.Popup(ordinary,()=>0)&&!rules.Popup(crash,()=>0)&&rules.Enabled(crash),"normal alerts stay in app by default");
        var events=new List<Signal>();
        var monitor=new CriticalAlerts(rules,null,24,events.Add);
        var f=new Frame{T=100000};
        var writes=new Dictionary<int,DiskWrites>();
        for(int pid=10;pid<=20;pid++){
            var row=new Entry{Pid=pid,Name="Test"+pid,Born=pid+1};
            f.Rows.Add(row);writes[pid]=new DiskWrites{Born=row.Born};
        }
        rules.Set(AlertRules.Key("Test19"),0);
        rules.Set(AlertRules.Key("Test20"),AlertRules.Game);
        int reads=0;
        for(int i=0;i<=900;i++){
            f.T=100000+10*i;
            var next=new Dictionary<int,DiskWrites>();
            foreach(var row in f.Rows){
                int id=row.Pid;
                var data=writes[id];
                if(id==10)row.V[0]=i%60==1?0:408;
                if(id==11)data.Bytes+=11*1024*1024;
                if(id==12){data.Operations+=550;data.Bytes+=550*512;}
                if(id==13)row.V[5]=99999999;
                if(id==14)row.V[6]=99999999;
                if(id==15&&i==200)data.Bytes+=1L<<37;
                if(id==16){row.V[0]=415;data.Operations+=600;}
                if(id==17){row.V[0]=415;data.Operations+=600;if(i==400)row.Born=data.Born=12345;}
                if(id==18)row.V[0]=i%2==0?10000:0;
                if(id>=19){row.V[0]=415;data.Operations+=600;}
                next[id]=data;
            }
            writes=next;monitor.Observe(f,16,()=>{reads++;return writes;});
            if(i<720&&events.Count!=0)throw new Exception("premature critical warning");
        }
        Check(reads==151&&events.Count==3,"one disk snapshot per minute, no repeats");
        Check(events.Single(x=>x.Metric==0).Pid==10&&events.All(x=>rules.Popup(x,()=>16)),"98% of one core with brief dips triggers quiet mode");
        Check(events.Where(x=>x.Metric==6).Select(x=>x.Pid).SequenceEqual(new[]{11,12}),"disk bytes and small writes, exclude reads, generic IO, spikes, foreground, PID reuse, muted apps and games");
        var disk=events.First(x=>x.Metric==6);
        Check(new Incident(new[]{disk}).Summary.Description.Contains("диск"),"disk signal has a disk-specific explanation");
        rules.Configure("n:mode8",1);
        Check(!rules.Popup(disk,()=>0)&&rules.Enabled(disk),"disk in-app only");
        rules.Configure("n:mode8",2);
        rules.Configure("n:windows",0);
        Check(!new AlertRules(dir).Popup(disk,()=>0),"explicit global off blocks critical exceptions");
        rules.Configure("n:windows",1);
        Check(new AlertRules(dir).Popup(crash,()=>0),"opt-in restores normal alerts");
        rules.Configure("n:windows",2);
        events.Clear();
        const long GiB=1024L*1024;
        var pressure=new Frame{T=120000,TotalKiB=32*GiB,FreeKiB=6*GiB};
        var large=new Entry{Pid=79,Born=900,Name="MemoryTest",CommitKiB=9*GiB};
        pressure.Rows.Add(large);
        monitor.Observe(pressure,0,()=>null);
        large.CommitKiB+=3*GiB;
        for(int n=0;n<9;n++){pressure.T+=10;monitor.Observe(pressure,0,()=>null);}
        Check(events.Count==0,"no RAM emergency with ample available memory");
        pressure.FreeKiB=GiB;
        for(int n=0;n<6;n++){pressure.T+=10;monitor.Observe(pressure,0,()=>null);}
        Check(events.Count==0,"brief RAM pressure suppressed");
        for(int n=0;n<8;n++){pressure.T+=10;monitor.Observe(pressure,0,()=>null);}
        Check(events.Count==1&&events[0].Metric==8&&rules.Popup(events[0],()=>0),"rapid private commit growth and low RAM escalate once");
        rules.Configure("n:mode2",1);
        Check(!rules.Popup(events[0],()=>0),"RAM respects app-only preference");
        rules.Configure("n:mode2",2);events.Clear();
        var archive=new Archive(dir);
        monitor=new CriticalAlerts(rules,archive,24,events.Add);
        long start=Frame.Unix(DateTime.Now)-7200;
        var h=new Entry{Pid=570,Born=Frame.Epoch.AddSeconds(start-60).ToFileTimeUtc(),Name="Leak"};
        var sample=new Frame();sample.Rows.Add(h);
        rules.Configure("n:smart-restart",0);
        for(int i=0;i<=720;i++){
            sample.T=start+10*i;h.V[9]=67414+13208L*i/360;
            archive.Save(sample);
        }
        monitor.Observe(sample,0,()=>null);
        Check(events.Count==1&&events[0].Metric==9&&rules.Popup(events[0],()=>0),"slow Razer pattern escalates from archive even with restart disabled");
        monitor.Observe(sample,0,()=>null);
        Check(events.Count==1,"Handles cooldown");
        using(var self=System.Diagnostics.Process.GetCurrentProcess()){
            var real=DiskWrites.Read();
            if(real!=null&&real.ContainsKey(self.Id)){
                Check(real[self.Id].Born==self.StartTime.ToFileTimeUtc(),"native disk sample matches process lifetime");
                using(var stream=new System.IO.FileStream(System.IO.Path.Combine(dir,"probe.tmp"),System.IO.FileMode.CreateNew,System.IO.FileAccess.Write,System.IO.FileShare.None,4096,System.IO.FileOptions.WriteThrough|System.IO.FileOptions.DeleteOnClose)){
                    var bytes=new byte[1024*1024];new Random(5).NextBytes(bytes);
                    stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                    var after=DiskWrites.Read()[self.Id];
                    Console.WriteLine("Disk probe bytes {0} ops {1}",after.Bytes-real[self.Id].Bytes,after.Operations-real[self.Id].Operations);
                }
            }else Console.WriteLine("Disk counters not available");
        }
    }
    static void IoChecks(){
        var a=new IoSample{Stamp=0,Processes=new Dictionary<int,DiskWrites>(),Disks=new Dictionary<string,long[]>()};
        var b=new IoSample{Stamp=2*System.Diagnostics.Stopwatch.Frequency,Processes=new Dictionary<int,DiskWrites>(),Disks=new Dictionary<string,long[]>()};
        a.Disks.Add("0 C:",new long[]{10,22});b.Disks.Add("0 C:",new long[]{20,42});
        Check(b.Device(a,false,null,0)==5&&b.Device(a,false,"0 C:",1)==10,"disk byte rate and selection");
        b.Disks.Add("1 D:",new long[]{1000,2000});
        Check(b.Device(a,false,null,1)<0&&b.Device(a,false,"0 C:",1)==10,"hot plug resets only affected device series");
        Check(IoSample.Rate(0,8,2)<0&&IoSample.Rate(18,0,29)<0&&IoSample.Rate(18,0,0)<0,"counter reset and suspend gaps");
        a.Processes[6]=new DiskWrites{Born=42,ReadBytes=10,Bytes=30,Reads=2,Operations=1};
        b.Processes[6]=new DiskWrites{Born=42,ReadBytes=50,Bytes=130,Reads=5,Operations=2};
        var row=new Entry{Pid=6,Born=43};var v=Enumerable.Repeat(-1L,10).ToArray();
        b.Fill(a,row,v);Check(v[3]==-1&&v[4]==-1,"disk PID reuse rejected");
        row.Born=42;b.Fill(a,row,v);Check(v[3]==20&&v[4]==50&&v[5]==2,"per-process read write and IOPS");
        using(var stream=new System.IO.MemoryStream()){
            var w=new System.IO.BinaryWriter(stream);
            w.Write(false);w.Write(0);w.Write(43L);w.Write(2000L);w.Write(1);w.Write(6);w.Write(80L);w.Write(140L);
            stream.Position=0;
            var batch=NetworkMeasure.ReadBatch(new System.IO.BinaryReader(stream));long[] rates;
            Check(batch.Lookup(row,out rates)&&rates[0]==40&&rates[1]==70,"PID traffic rates");
            row.Born=44;Check(!batch.Lookup(row,out rates),"traffic never assigned across PID reuse");
        }
    }
    static void CoreUsageChecks(){
        var start=new Dictionary<int,CoreSample.Owner>{
            {4,new CoreSample.Owner{Pid=20,Born=1,Name="browser"}},
            {6,new CoreSample.Owner{Pid=20,Born=2,Name="browser"}},
            {7,new CoreSample.Owner{Pid=21,Born=3,Name="browser"}},
            {8,new CoreSample.Owner{Pid=22,Born=4,Name="tool"}}};
        var stop=new Dictionary<int,CoreSample.Owner>(start);
        stop[8]=new CoreSample.Owner{Pid=22,Born=5,Name="tool"};
        var record=Marshal.AllocHGlobal(128);
        try{
            // Replay the actual x64 EVENT_RECORD and Thread_V2/CSwitch field layout.
            var trace=new CoreSample(new[]{1});trace.Begin(100,100);
            Marshal.Copy(new byte[128],0,record,128);
            Marshal.Copy(new Guid("3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c").ToByteArray(),0,IntPtr.Add(record,24),16);
            Marshal.WriteByte(record,45,36);Marshal.WriteByte(record,80,1);
            Marshal.WriteInt16(record,86,8);Marshal.WriteIntPtr(record,96,IntPtr.Add(record,112));
            Marshal.WriteInt32(record,112,4);Marshal.WriteInt32(record,116,0);
            Marshal.WriteInt64(record,16,123);trace.Count(record);
            Check(trace.Finish(start,stop).Single().Ticks==77&&trace.Idle==23,"ETW Thread_V2 decode, old and new TID order");
        }finally{Marshal.FreeHGlobal(record);}
        var s=new CoreSample(new[]{1,3});s.Begin(100,100);
        s.Switch(0,120,4,4);s.Switch(1,90,0,4);s.Switch(1,135,4,6);
        s.Switch(1,170,6,8);s.Switch(1,210,8,4);s.Switch(3,145,0,7);
        var rows=s.Finish(start,stop);
        Check(rows.Count==2&&rows[0].Pid==20&&rows[0].Ticks==70&&rows[1].Pid==21&&rows[1].Ticks==55,"selected SMT siblings only, PID grouping and clipped boundaries");
        Check(s.Total==200&&s.Idle==45&&s.Unknown==30,"idle and reused thread ID counted separately");
        s=new CoreSample(new[]{0,1});s.Begin(0,100);s.Switch(0,10,0,4);s.Switch(0,90,6,0);
        Check(s.Finish(start,stop).Count==0&&s.Unknown==180&&s.Idle==20,"missing switches and unobserved lanes stay unattributed");
        var topology=new[]{
            new CoreInfo{Kind="P",Number=0,Siblings=new[]{0,1}},
            new CoreInfo{Kind="P",Number=1,Siblings=new[]{2,3}},
            new CoreInfo{Kind="E",Number=2,Siblings=new[]{4}}};
        long frequency=System.Diagnostics.Stopwatch.Frequency;
        s=new CoreSample(topology,0);s.Begin(0,5*frequency);
        s.Switch(0,frequency,4,6);s.Switch(1,2*frequency,4,0);
        s.Switch(2,frequency,6,7);s.Switch(3,frequency,7,0);s.Switch(4,2*frequency,4,8);
        using(var stream=new System.IO.MemoryStream()){
            s.Write(new System.IO.BinaryWriter(stream));stream.Position=0;
            s=new CoreSample(topology,0);s.Read(new System.IO.BinaryReader(stream));
        }
        rows=s.Finish(start,stop);
        Check(rows.Count==1&&rows[0].Pid==20&&rows[0].Tid==6&&rows[0].ThreadBorn==2&&rows[0].Ticks==7*frequency,
            "selected lanes determine rank and hottest thread after collector transfer");
        Check(s.Portion(rows[0],1)==10&&s.Portion(rows[0],2)==40&&s.Load(1)==60&&s.Load(2)==100,
            "same PID on other cores, sibling normalization and full core load");
        Check(BalancePlanner.Destination(topology[0],topology[1],8)==3&&
            BalancePlanner.Destination(topology[0],topology[2],ulong.MaxValue)==-1&&
            BalancePlanner.Destination(topology[0],topology[0],ulong.MaxValue)==-1&&
            BalancePlanner.Destination(topology[0],topology[1],0)==-1,"manual hints stay in class and skip unavailable cores");
        using(var current=System.Diagnostics.Process.GetCurrentProcess())
            Check(CoreSample.Threads().Values.Any(t=>t.Pid==current.Id&&t.ProcessBorn==current.StartTime.ToFileTimeUtc()&&t.Born>0&&t.Name.Equals(current.ProcessName+".exe",StringComparison.OrdinalIgnoreCase)),"live Win64 thread ownership");
    }
    static void SamplingChecks(){
        string folder=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"CW-sampling-"+Guid.NewGuid().ToString("N"));
        var policy=new Sampling(folder);
        Check(policy.Mode==SamplingMode.Auto&&policy.Update(false,false,1)==10&&policy.Update(true,false,2)==2,
            "auto default, tray 10 seconds and visible 2 seconds");
        policy.Alert(100);
        Check(policy.Update(false,false,399)==2&&policy.Update(true,true,399)==10&&policy.Update(false,false,400)==10,
            "alert boost expires after five minutes and yields to games");
        policy.Select(SamplingMode.Eco);policy.Alert(401);
        Check(policy.Update(true,false,402)==10&&new Sampling(folder).Mode==SamplingMode.Eco,"persistent eco overrides alert");
        policy.Select(SamplingMode.Active);
        Check(policy.Update(false,true,403)==2&&new Sampling(folder).Mode==SamplingMode.Active,"persistent manual active in tray");
        policy.Select(SamplingMode.Auto);
        Check(new Sampling(folder).Mode==SamplingMode.Auto,"auto saved");
        foreach(var steps in new[]{new[]{9,11},new[]{2,2,2,10},new[]{2},new[]{10}}){
            int count=0;
            using(var w=new Warnings((msg,key,factor)=>count++,new AlertRules(folder))){
                var f=new Frame();
                var row=new Entry{Pid=917,Born=100,Name="GrowthTest"};f.Rows.Add(row);
                for(int i=0,t=0;t<=400;t+=steps[i++%steps.Length]){
                    f.T=100000+t;row.V[8]=9000L*t;w.Observe(f);
                    if(t<300&&count>0)throw new Exception("early RAM growth");
                }
            }
            Check(count==1,"five-minute growth across polling cadence "+String.Join(",",steps));
        }
        Check(!BalanceReport.Enough(new Instance{First=10000,Last=10360,CpuN=180})&&
             BalanceReport.Enough(new Instance{First=10000,Last=11800,CpuN=900}),"active samples cannot shorten 30-minute balance threshold");
        bool caught=false;
        try{ProcessSnapshot.Decode(IntPtr.Zero,32,0);}catch(System.IO.InvalidDataException){caught=true;}
        Check(caught,"native counters reject short header");
        using(var input=new MonitorData()){
            var d=new Detector(Environment.ProcessorCount);
            Snapshot snap;
            var f=input.Read(d,out snap);
            var self=System.Diagnostics.Process.GetCurrentProcess();
            var run=f.Rows.Single(x=>x.Pid==self.Id);
            Check(run.Born==self.StartTime.ToFileTimeUtc()&&run.Name==self.ProcessName&&run.V[9]>0&&run.V[2]>0&&run.CommitKiB>0,"live process counters preserve lifetime, memory and handles");
            Console.WriteLine("Fast counters · processes {0} GPU {1}",input.NativeProcesses,input.NativeGpu);
            self.Dispose();
        }
        System.IO.File.Delete(System.IO.Path.Combine(folder,"sampling.txt"));
        System.IO.Directory.Delete(folder);
    }
    static void ActivityChecks(){
        long t=Frame.Unix(DateTime.UtcNow)/3600*3600-3600;
        var rows=new List<ActivityReview.Sample>();
        for(int i=0;i<=60;i++){
            var v=new long[10];v[0]=i%6==2?1000:20;v[5]=500000;v[6]=i%6==2?500000:0;
            rows.Add(new ActivityReview.Sample(t+i*10,v));
        }
        var cycle=ActivityReview.Detect(rows,6,262144,t);
        Check(cycle!=null&&cycle.Count==10&&cycle.Period==60&&ActivityReview.Detect(rows,0,300,t)!=null,"periodic CPU and write peaks");
        Check(ActivityReview.Detect(rows,5,262144,t)==null&&ActivityReview.Detect(rows,0,1300,t)==null,"flat or small activity is not periodic");
        var random=rows.Select((p,i)=>{p.Write=new[]{2,5,12,16,26,32,40,43,50,57}.Contains(i)?600000:0;return p;}).ToList();
        Check(ActivityReview.Detect(random,6,262144,t)==null,"irregular spikes are ignored");
        rows.RemoveRange(26,4);
        Check(ActivityReview.Detect(rows,6,262144,t)==null&&!ActivityReview.Window(rows,0,t).HasValue,"missing samples split a cycle and invalidate averages");
        rows.Clear();
        for(int i=0;i<=600;i+=i<300?2:10)rows.Add(new ActivityReview.Sample(t+i,new long[]{i<=300?100:900,0,0,0,0,0,0,0,0,0}));
        Check(ActivityReview.Window(rows,0,t)==500,"time weighting across 2 s and 10 s samples");
        Check(ActivityReview.Outcome(100,5,90)==Lang.T("Нагрузка вернулась","Load returned")&&
            ActivityReview.Outcome(100,5,10)!=ActivityReview.Outcome(100,5,null),"temporary, sustained and early improvements are distinct");
        string folder=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"CW-review-"+Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        try{
            var db=new Archive(folder);
            var old=new Entry{Name="TestService",Pid=12345,Born=Frame.Epoch.AddSeconds(t-1000).ToFileTimeUtc()};
            var next=new Entry{Name=old.Name,Pid=54321,Born=Frame.Epoch.AddSeconds(t).ToFileTimeUtc()};
            var f=new Frame();
            for(int i=-61;i<=180;i++){
                var row=i<0?old:next;
                f.T=t+i*10;f.Rows.Clear();f.Rows.Add(row);
                row.V[0]=i<0||i>100?6000:0;
                row.V[6]=i>0&&i%6==2?500000:0;
                row.V[5]=i==-3?100000000:0;
                row.V[9]=i<0?54000+i*40:100+i*40;
                db.Save(f);
            }
            var result=new Evidence{From=t-700,To=t+1800};
            var past=db.At(t+50,true);
            Check(past.Trends.Count==13&&db.At(t+50).Trends==null,"on-demand cell trends across a compressed hour");
            var trails=new CellTrends();
            var slot=trails.Append(t);
            slot.Put(old.Pid,old.Born,new long[]{150,500});
            slot.Put(next.Pid,next.Born,new long[]{250,200});
            var group=new ProcessGroup(new List<Instance>{old,next},false,null,null,null);
            Check(slot.Value(group,0)==400&&slot.Value(group,1)==500&&slot.Value(new Instance{Pid=old.Pid,Born=next.Born},0)<0,"background trends respect group metrics and PID reuse");
            slot.Put(old.Pid,old.Born,new long[]{-1,-1});
            Check(slot.Value(group,0)==-1&&slot.Value(group,1)==200,"unknown group CPU is a gap, GPU keeps the highest known reading");
            for(int j=0;j<1800;j++)trails.Append(t+j*2);
            Check(trails.Count==61&&trails.Append(t+3598)==null,"bounded two-minute cell history and duplicate frames");
            var scan=new ActivityReview(result.From,result.To,CancellationToken.None);
            var runs=db.List(result.From,result.To,scan);
            scan.Analyze(db,runs,result);result.Group();
            var cpu=result.All.Single(s=>s.Type==ActivityReview.Restarts&&s.Metric==0);
            Check(cpu.Review.Split==t&&cpu.Review.Before.Key==old.Key&&cpu.Run.Key==next.Key&&cpu.Curve.Count==242&&cpu.Note.Contains(ActivityReview.Outcome(100,0,100)),"compressed and live samples join at restart, CPU rebound");
            Check(result.All.Single(s=>s.Metric==9).Review.Level==3&&result.All.All(s=>s.Metric!=5),"handle reset with unchanged slope, one-off read spike excluded");
            Check(result.Groups.Count==3&&result.All.Single(s=>s.Type==ActivityReview.Cycles).Metric==6,"separate cycle and metric groups");
            var incident=result.Groups.Single(g=>g.Latest==cpu);
            var report=LocalReport.Text(result,incident,cpu,null,false);
            Check(!report.Contains(old.Name)&&!report.Contains("12345")&&!report.Contains("54321")&&report.Contains(cpu.Note),"anonymous restart report");
            var a=runs.Single(r=>r.Pid==old.Pid);var b=runs.Single(r=>r.Pid==next.Pid);
            var stop=new Instance{Name=a.Name+".exe",Pid=a.Pid,First=(t-1000)*1000,Last=(t+4)*1000};
            var matches=RunMatch.Link(new[]{stop},runs);
            Check(!ActivityReview.Pairs(runs,result.From,matches).Any(),"trace proves overlap between polls");
            stop.Last=(t-1)*1000;
            Check(ActivityReview.Pairs(runs,result.From,matches).Any()&&ActivityReview.Outcome(100,5,200)==Lang.T("Стало хуже","Worse"),"confirmed stop before birth and worse rebound");
            b.Parent=new Creator{Name=a.Name,Pid=a.Pid,Born=a.Born};
            Check(!ActivityReview.Pairs(runs,result.From).Any(),"same-name child is not a restart");
            b.Parent=null;a.Last=t+5;
            Check(!ActivityReview.Pairs(runs,result.From).Any(),"overlapping instances are not restarts");
            a.Last=t-10;b.Born=0;
            Check(!ActivityReview.Pairs(runs,result.From).Any(),"missing birth time is not a restart");
        }finally{
            foreach(string path in System.IO.Directory.GetFiles(folder,"history.db*"))System.IO.File.Delete(path);
            System.IO.Directory.Delete(folder);
        }
    }
    public static int Main(){
        try{
        ActivityChecks();
        IoChecks();
        CoreUsageChecks();
        SamplingChecks();
        Check(TaskItem.Image(@"""C:\Test Path\app.exe"" --private argument")==@"C:\Test Path\app.exe"&&
            TaskItem.Image(@"C:\Test Path\app.exe /a")==@"C:\Test Path\app.exe","startup hides arguments");
        Check(TaskItem.State(null)=="—"&&TaskItem.State(new byte[12])=="—","unknown startup status");
        Check(TaskActions.Priority(new Instance{Pid=4,Born=1})==0&&TaskActions.Priority(null)==0,"no system or missing priority target");
        using(var me=System.Diagnostics.Process.GetCurrentProcess()){
            var dead=new Instance{Pid=me.Id,Born=me.StartTime.ToFileTimeUtc()-1,Name=me.ProcessName};
            Check(ProcessMenu.ImagePath(dead)==null&&TaskActions.Priority(dead)==0&&ForceStop.Resolve(dead)==null,"reused PID has no actions");
        }
        SmartRestartChecks();
        CriticalChecks();
        FamilyChecks();
        Tick(0);
        for(int i=0;i<359;i++)if(Tick(1).Alerts.Count>0)throw new Exception("early");
        var s=Tick(1);Check(s.Alerts.Count==1 && s.Rows[0].Seconds==3600 && Math.Abs(s.Total-8.3333)<.001,"one core sustained, 24 logical CPUs");
        Check(Tick(1).Alerts.Count==0,"no duplicate");
        Check(Tick(.1).Recovered.Count==1,"recovery");
        for(int i=0;i<40;i++)if(Tick(i%2==0?3:.1).Alerts.Count>0)throw new Exception("spike");
        Check(Tick(.85).Rows[0].Seconds==10,"short peaks and exact threshold");
        Check(Tick(1,10,2).Rows.Count==0,"same PID new start");
        Check(Tick(1,1800,2).Alerts.Count==0,"sleep");
        for(int i=0;i<360;i++)s=Tick(2,10,2);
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

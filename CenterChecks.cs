using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Globalization;
using System.Collections.Generic;
namespace CpuWatch {
    class CenterChecks {
        static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);Console.WriteLine("PASS "+msg);}
        static void Snap(Form form,string dest){
            using(var image=new Bitmap(form.Width,form.Height)){
                form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));
                image.Save(dest);
            }
        }
        static void FreezeChecks(string dir){
            long t=Frame.Unix(DateTime.Now),s=TimeSpan.TicksPerSecond;
            var delay=new DelayDetector();
            Check(!delay.Observe(s,s)&&!delay.Observe(11*s,11*s)&&!delay.Observe(51*s,25*s),"ignore regular ticks and sleep");
            Check(delay.Observe(65*s,39*s)&&!delay.Observe(80*s,54*s),"timer delay uses cooldown");
            var one=new Frame{T=t-10};var two=new Frame{T=t};
            one.V[0]=500;two.V[0]=9000;one.V[1]=two.V[1]=-1;
            one.Rows.Add(new Entry{Pid=1,Name="prev"});
            var p=new Entry{Pid=2,Name="driver",Born=116444736000000000L+(t-2)*10000000};
            p.V[0]=8700;two.Rows.Add(p);
            var frames=new List<Frame>{one,two,new Frame{T=t+1,V=new long[]{9999}}};
            var events=new List<Instance>{new Instance{Pid=2,First=(t-2)*1000,Name="driver"},new Instance{Pid=3,First=(t-1)*1000,Last=t*1000,Name="short"}};
            var log=new List<Signal>();
            var a=Freeze.Analyze(t,frames,events,log);
            Check(a.Samples==2&&a.Peaks[0].Spike&&a.Peaks[1].Value<0&&a.Finding.Contains("driver"),"peak attribution excludes future and missing GPU");
            Check(a.Starts==2&&a.Stops==2&&a.Lines.Count(x=>x.Type=="Исчез")==1,"merge short runs and samples without duplicate starts");
            log.Add(new Signal{Time=t-1,Subject="Display",Id=4101,Note="driver recovered"});
            Check(Freeze.Analyze(t,frames,events,log).Finding.Contains("Display"),"nearby Windows event");
            string path=Path.Combine(dir,"events.log");
            string now=Frame.Local(t).ToString("yyyy-MM-dd HH:mm:ss");
            string source=now+"   [MARK]\n"+now+"   [DELAY]\n"+now+"   [WATCH] FrameStudio · test\n";
            File.WriteAllText(path,source);
            using(var cancel=new System.Threading.CancellationTokenSource()){
                var evidence=Evidence.Load(dir,null,1,cancel.Token);
                var local=evidence.All.Where(x=>x.Source=="CPU Watch").ToArray();
                Check(local.Length==1&&local[0].Subject=="FrameStudio","legacy markers hidden and log warnings retained");
                Check(File.ReadAllText(path)==source,"legacy log preserved verbatim");
            }
        }
        static void RulesTest(string dir){
            var rules=new AlertRules(dir);
            var example=new Entry{Pid=33,Born=99,Name="chrome"};
            Func<int,List<Dot>> trend=gain=>Enumerable.Range(0,31).Select(i=>new Dot(i*10,2173+(long)gain*i/30)).ToList();
            Check(Evidence.Growth(example,9,trend(388))==null&&Evidence.Growth(example,9,trend(1999))==null,
                "browser-sized handle increase stays below threshold");
            Check(Evidence.Growth(example,9,trend(2000))!=null&&Evidence.Growth(example,9,trend(1108))==null,
                "handle threshold inclusive and sustained leak still detected");
            foreach(var metric in new[]{3,8})
                Check(Evidence.Growth(example,metric,trend(2048*1024-1))==null&&Evidence.Growth(example,metric,trend(2048*1024))!=null,
                    "memory limit 2048 MiB for metric "+metric);
            Check(new Incident(Enumerable.Range(0,49).Select(i=>new Signal{Time=100+i,Subject="Test",Type="Запуски"})).Priority==0,
                "49 overlapping starts remain in history without a badge");
            Check(new Incident(Enumerable.Range(0,50).Select(i=>new Signal{Time=100+i,Subject="Test",Type="Запуски"})).Priority==2,"50 starts trigger a badge");
            Check(rules.Limit(AlertKind.Cpu)==60&&rules.GrowthLimit(9)==2000&&rules.GrowthLimit(3)==2097152&&rules.GrowthLimit(8)==2097152&&rules.Limit(AlertKind.Starts)==50,"quiet defaults");
            rules.Configure("n:limit0",10);rules.Configure("n:limit1",500);rules.Configure("n:limit6",10);
            string app=AlertRules.Key("Test.exe"),svc=AlertRules.Key("Test",true);
            rules.Set(app,2);rules.Set(svc,0);
            var d=new Detector(8,rules);
            Func<int,Snapshot> tick=i=>d.Sample(new List<Reading>{new Reading{Id=42,Start=1,Name="TEST",Time=i*100000000L,Busy=i*100000000L}});
            for(int i=0;i<120;i++)if(tick(i).Alerts.Count!=0)throw new Exception("early raised CPU alert");
            Check(tick(120).Alerts.Count==1,"double CPU duration is twenty minutes");
            rules.Set(app,0);
            var snap=tick(121);
            Check(!snap.Rows[0].Alerted&&snap.Rows[0].Seconds==1210&&snap.Recovered.Count==0,"mute keeps CPU history without false recovery");
            rules.Set(app,2);
            int count=0;
            using(var alerts=new Warnings((msg,key,factor)=>count++,rules)){
                for(int i=0;i<6;i++)alerts.Receive(new Signal{Type="Службы",Time=100+i,Subject="Test"});
                for(int i=0;i<5;i++)alerts.Receive(new Signal{Type="Падения",Time=100+i,Subject="test.exe"});
                Check(count==0,"service mute isolated from raised application threshold");
                alerts.Receive(new Signal{Type="Падения",Time=106,Subject="test.exe"});
                Check(count==1,"double crash threshold");
                for(int i=0;i<=30;i++){
                    var f=new Frame{T=2000+10*i};
                    for(int j=1;j<=6;j++){
                        var p=new Entry{Pid=j,Born=15,Name=j<6?"Test":"Other"};
                        p.V[9]=i*(j==6?17:23);f.Rows.Add(p);
                    }
                    alerts.Observe(f);
                }
                Check(count==2,"below-threshold growth cannot crowd other alerts out of top four");
            }
            var starts=new Incident(Enumerable.Range(0,10).Select(i=>new Signal{Time=100+i,Subject="Test.exe",Type="Запуски"}));
            starts.ApplyRule(rules);
            Check(starts.Priority==0,"raise burst threshold");
            rules.Set(app,0);starts.ApplyRule(rules);
            Check(starts.Priority<0&&starts.Items.Count==10,"muted groups retained with lower priority");
            rules.Set(app,1);starts.ApplyRule(rules);
            Check(starts.Priority==2&&new AlertRules(dir).Factor(svc)==0,"reset process retains independent service rule");
            rules.Set(svc,1);
            rules.Set(app,4);
            Check(!tick(122).Rows[0].Alerted,"quadruple duration above twenty minutes");
            for(int i=123;i<240;i++)if(tick(i).Alerts.Count!=0)throw new Exception("early quadruple CPU alert");
            Check(tick(240).Alerts.Count==1&&tick(241).Alerts.Count==0,"quadruple duration alerts once after forty minutes");
            rules.Set(app,1);
        }
        static void GameTests(string dir){
            var rules=new AlertRules(dir);
            rules.Configure("n:windows",1);
            rules.Configure("n:limit0",10);rules.Configure("n:limit1",500);rules.Configure("n:limit3",512);
            string key=AlertRules.Key("Racer.exe");
            using(var menu=rules.Menu(key))menu.DropDownItems[5].PerformClick();
            rules=new AlertRules(dir);
            Check(rules.IsGame("racer")&&!rules.IsGame("Racer2")&&rules.Factor(key)==1,"game profile saved by process name");
            var growth=new Signal{Type="Рост ресурсов",Pid=42,Subject="Racer",Metric=9};
            var crash=new Signal{Type="Падения",Pid=42,Subject="Racer.exe"};
            Check(rules.Enabled(growth)&&!rules.Popup(growth,()=>42)&&rules.Popup(growth,()=>52)&&rules.Popup(crash,()=>42),
                "foreground game keeps resource alerts in app, crashes still notify");
            rules.Configure("n:mode1",0);
            Check(!rules.Enabled(growth)&&rules.Enabled(crash)&&!rules.Popup(growth,()=>52),"mute handles independently");
            rules.Configure("n:mode1",1);
            Check(rules.Enabled(growth)&&!rules.Popup(growth,()=>52),"in-app without Windows pop-up");
            rules.Configure("n:mode1",2);rules.Configure("n:windows",0);
            Check(!rules.Popup(crash)&&rules.Enabled(crash)&&rules.Exceptions.SequenceEqual(new[]{key}),"master switch preserves markers and process rules");
            rules.Configure("n:windows",1);
            var monitor=new Rectangle(-1920,0,1920,1080);
            Check(RenderActivity.CoversMonitor(monitor,monitor)&&!RenderActivity.CoversMonitor(new Rectangle(-1920,0,1920,1040),monitor),
                "fullscreen on secondary display and maximized window distinguished");
            Check(MonitorData.IsRenderEngine("_engtype_3D")&&MonitorData.IsRenderEngine("_engtype_Compute_0")&&
                !MonitorData.IsRenderEngine("_engtype_VideoDecode")&&!MonitorData.IsRenderEngine("_engtype_Copy"),"render engine selection");
            var frontApp=new Entry{Name="Editor",Pid=55,Born=99,RenderLoad=2200};
            long now=Frame.Unix(DateTime.UtcNow);
            rules.Render.Update(now-10,frontApp,false);
            Check(rules.AutoRender&&rules.Popup(growth,()=>55),"auto enabled by default, single spike ignored");
            rules.Render.Update(now,frontApp,false);
            Check(!rules.Popup(growth,()=>55)&&rules.Popup(growth,()=>56)&&rules.Enabled(growth)&&rules.Popup(crash,()=>55),
                "3D switches only resource popups to in-app until foreground changes");
            frontApp.Born++;
            rules.Render.Update(now+10,frontApp,false);
            Check(!rules.Render.Active(55,now+10),"PID reuse resets render detection");
            frontApp.RenderLoad=0;
            rules.Render.Update(now,frontApp,true);
            Check(!rules.Popup(growth,()=>55)&&!rules.Render.Active(55,now+26),"fullscreen without GPU and stale session expiry");
            rules.Configure("n:auto",0);
            Check(!new AlertRules(dir).AutoRender&&rules.Popup(growth,()=>55),"auto opt-out saved");
            rules.Render.Reset();rules.Configure("n:auto",1);
            int front=42;
            var d=new Detector(8,rules);
            Func<int,Snapshot> tick=i=>d.Sample(new List<Reading>{new Reading{Id=42,Start=1,Name="Racer",Time=i*100000000L,Busy=i*300000000L}},()=>front);
            for(int i=0;i<62;i++)if(tick(i).Alerts.Count!=0)throw new Exception("foreground game alert");
            Check(tick(62).Rows[0].Seconds==620,"foreground play keeps full load history");
            front=10;
            for(int i=63;i<122;i++)if(tick(i).Alerts.Count!=0)throw new Exception("early background game alert");
            Check(tick(122).Alerts.Count==1,"ten continuous minutes in background trigger CPU alert");
            front=42;
            Check(!tick(123).Rows[0].Alerted,"returning to game clears load marker");
            var messages=new List<Signal>();
            using(var warnings=new Warnings((msg,k,setting,signal)=>messages.Add(signal),rules)){
                for(int i=0;i<=60;i++){
                    var f=new Frame{T=2000+10*i};
                    var p=new Entry{Pid=42,Born=15,Name="Racer"};
                    p.V[9]=i*19;p.V[3]=Math.Min(i,30)*20000;p.V[8]=i*80000;
                    f.Rows.Add(p);warnings.Observe(f);
                    if(i==30)Check(messages.Count==1&&messages[0].Metric==8,"extreme growth still alerts on first window");
                    if(i==59)Check(messages.Count==1,"overlapping game windows do not confirm growth");
                }
                Check(messages.Count==2&&messages.Last().Metric==9,"continued handle growth confirmed, VRAM plateau ignored");
                for(int i=0;i<3;i++)warnings.Receive(new Signal{Type="Падения",Time=2700+i,Subject="Racer.exe"});
                Check(messages.Count==3&&messages.Last().Crash,"game profile preserves crash alerts");
            }
            rules.Set(key,1);
            Check(!new AlertRules(dir).IsGame("Racer"),"game rule removable");
            var frame=new Frame();var a=new Entry();var b=new Entry();
            a.V[3]=9500;b.V[3]=4000;a.V[4]=120;b.V[4]=130;
            frame.Rows.Add(a);frame.Rows.Add(b);
            MonitorData.SetAdapterMemory(frame,6700,160);
            Check(frame.V[3]==6700&&frame.V[4]==160&&a.V[3]==-1&&b.V[3]==4000,"adapter totals replace double counting and reject impossible process VRAM");
            MonitorData.SetAdapterMemory(frame,-1,-1);
            Check(frame.V[3]==-1&&frame.V[4]==-1&&b.V[3]==4000,"missing adapter memory stays unknown");
        }
        static void MarkerTests(string dir){
            var rules=new AlertRules(dir);
            rules.Configure("n:limit0",10);rules.Configure("n:limit6",10);
            using(var alerts=new Warnings((msg,key,factor)=>{},rules)){
                var frame=new Frame{T=1800000000};
                var snap=new Snapshot();
                for(int i=1;i<=9;i++){
                    var p=new Entry{Pid=i,Name=i<6?"Worker":"App"+i,Born=Frame.Local(frame.T-20).ToFileTimeUtc()};
                    frame.Rows.Add(p);
                    if(i==6)snap.Rows.Add(new Load{Alerted=true,Seconds=610,Process=new Reading{Id=i,Start=p.Born,Name=p.Name}});
                }
                for(int i=10;i<=14;i++)frame.Rows.Add(new Entry{Pid=i,Name="Worker",Born=Frame.Local(frame.T-20).ToFileTimeUtc()});
                alerts.Observe(frame);
                alerts.Receive(new Signal{Subject="App7.exe",Time=frame.T,Type="Зависания"});
                for(int j=0;j<3;j++)alerts.Receive(new Signal{Subject="App8.exe",Time=frame.T-j,Type="Падения"});
                var badges=alerts.Markers(frame,snap);
                Check(badges[1].Priority==2&&badges[1].PriorityTip().Contains("10 / 10"),"ten starts produce a blue app marker with threshold");
                Check(badges[6].Priority==2&&badges[7].Priority==3&&badges[8].Priority==5&&!badges.ContainsKey(9),"CPU, hang, repeated crashes and unaffected process");
                rules.Set(AlertRules.Key("Worker"),2);rules.Set(AlertRules.Key("App8"),0);
                badges=alerts.Markers(frame,snap);
                Check(!badges.ContainsKey(1)&&!badges.ContainsKey(8),"muted and below threshold apps do not get flags");
                rules.Set(AlertRules.Key("Worker"),1);rules.Set(AlertRules.Key("App8"),1);
                frame.Rows[5].Born++;
                Check(!alerts.Markers(frame,snap).ContainsKey(6),"CPU flag does not follow a recycled PID");
                frame.T+=301;alerts.Observe(frame);
                Check(alerts.Markers(frame,snap).Count==0,"expired activity clears without counting existing apps as new");
            }
            using(var self=System.Diagnostics.Process.GetCurrentProcess()){
                var p=new Entry{Pid=self.Id,Born=self.StartTime.ToFileTimeUtc(),Name=self.ProcessName};
                var signal=new Signal{Subject=p.Name,Run=p};
                Check(ProcessMenu.DiagnosticImage(signal)==self.MainModule.FileName,"file properties resolve current instance");
                p.Born++;Check(ProcessMenu.DiagnosticImage(signal)==null,"properties unavailable for stale PID");
            }
        }
        static void HandleTests(string dir){
            var steady=Enumerable.Range(0,361).Select(i=>new Dot(i*10,500000+i*40)).ToList();
            var trend=new HandleTrend(steady);
            Check(trend.Growing&&trend.Forecast&&trend.Hour==14400&&trend.Seconds==3600&&trend.Drops==0,"steady leak, actual duration and rate");
            Check(!new HandleTrend(steady.Take(60).ToList()).Forecast,"no daily prediction after a short rise");
            // The live +2400 rise crosses the alert limit but stays below the archived peak.
            var cyclic=Enumerable.Range(0,361).Select(i=>new Dot(i*10,1300+(i%180)*15)).ToList();
            var loop=new HandleTrend(cyclic);
            Check(loop.Cycling&&!loop.Growing&&!loop.Forecast&&loop.Drops==2,"periodic handle cleanup");
            var staircase=Enumerable.Range(0,361).Select(i=>new Dot(i*10,1300+i*4+(i%90)*3)).ToList();
            Check(new HandleTrend(staircase).Growing,"rising floor despite partial cleanup");
            Check(!new HandleTrend(steady.Select(x=>new Dot(x.Time,Math.Min(x.Value,501000))).ToList()).Forecast,"startup burst followed by flat line");
            Check(new HandleTrend(steady.Where(x=>x.Time<3000||x.Time>=3300).ToList()).Seconds==300,"no extrapolation across sleep");
            var db=new Archive(Path.Combine(dir,"handles"));
            var start=Frame.Unix(DateTime.UtcNow)/3600*3600-7200;
            for(int i=0;i<361;i++){
                var frame=new Frame{T=start+i*10};var test=new Entry{Name="Period",Pid=508,Born=Frame.Epoch.AddSeconds(start-10).ToFileTimeUtc()};
                test.V[9]=cyclic[i].Value;frame.Rows.Add(test);db.Save(frame);
            }
            int alerts=0;
            using(var watch=new Warnings((msg,key,factor)=>alerts++,new AlertRules(dir),db)){
                for(int i=0;i<=40;i++){
                    if(i==31)Check(alerts==0,"saved cycles suppress a false alert after restarting CPU Watch");
                    var f=new Frame{T=start+3600+i*10};
                    var row=new Entry{Name="Period",Pid=508,Born=Frame.Epoch.AddSeconds(start-10).ToFileTimeUtc()};
                    row.V[9]=1300+i*80;f.Rows.Add(row);watch.Observe(f);
                }
            }
            Check(alerts==1,"growth beyond the previous cycle still alerts");
            var next=new Frame{T=start+3640};
            next.Rows.Add(new Entry{Name="Period",Pid=508,Born=Frame.Epoch.AddSeconds(start+3630).ToFileTimeUtc()});
            db.Save(next);
            var runs=db.NamedRuns("Period",start,start+3700);
            Check(runs.Count==2&&HandleTrend.Previous(runs,runs[0])==runs[1],"same PID, different lifetimes, previous run across archive boundary");
            runs[1].Last=runs[0].First;
            Check(HandleTrend.Previous(runs,runs[0])==null,"no before and after for parallel processes");
            Check(ProcessControl.Resolve(runs[0])==null&&ProcessControl.Resolve(new Instance{Pid=4})==null,"no action on stale or system process");
        }
        static void Tests(string dir){
            HandleTests(dir);
            MarkerTests(Path.Combine(dir,"markers"));
            RulesTest(Path.Combine(dir,"rules"));
            GameTests(Path.Combine(dir,"game"));
            var warnings=new List<string>();
            using(var alerts=new Warnings((msg,key,factor)=>warnings.Add(msg),new AlertRules(dir))){
                for(int i=0;i<6;i++)alerts.Receive(new Signal{Type="Службы",Time=100+i*5,Subject="svc"});
                Check(warnings.Count==1,"incident notification cooldown");
                for(int i=0;i<=36;i++){
                    var f=new Frame{T=1000+10*i};
                    var item=new Entry{Name="Test",Pid=10,Born=99};item.V[9]=10000+80*i;
                    f.Rows.Add(item);
                    var recycled=new Entry{Name="Recycled",Pid=42,Born=i<24?1:2};
                    recycled.V[8]=i*80000;
                    f.Rows.Add(recycled);alerts.Observe(f);
                }
                Check(warnings.Count==2&&warnings.Last().StartsWith("Test"),"growth notification excludes reused PID");
            }
            Check(Incident.Repeats(new[]{new Signal{Time=500,Stop=525},new Signal{Time=510,Stop=560},new Signal{Time=570,Stop=600}})==1,"overlapping launches excluded");
            var g=new Incident(new[]{1,3,10,301,302}.Select(t=>new Signal{Time=t,Subject="Example",Type="Службы",Recovery=t%2==0}));
            Check(g.Burst==4&&g.Items.Count==5&&g.Items.Count(x=>x.Recovery)==2,"rolling 5 minute window, scheduled recovery");
            Check(g.Summary.Description.Contains("5 раз")&&g.Summary.Description.Contains("2 перезапуска")&&g.Summary.Description.Contains("— 4."),"service summary separates failures, peak and scheduled restarts");
            var launches=new Incident(new[]{new Signal{Time=100,Stop=110,Type="Запуски"},new Signal{Time=104,Stop=115,Type="Запуски"},new Signal{Time=132,Stop=139,Type="Запуски"}});
            Check(launches.Summary.Description.Contains("3 раза")&&launches.Summary.Description.Contains("снова 1 раз"),"overlapping launches are not classified as restarts");
            var disk=new Incident(new[]{new Signal{Id=153,Type="Система"}});
            Check(disk.Summary.Description.Contains("повторить обращение"),"disk retry has specific explanation");
            var p=new Entry{Name="secret.exe",Pid=99};
            var series=Enumerable.Range(0,18).Select(x=>new Dot(x*10,12345+x*140)).ToList();
            Check(Evidence.Growth(p,9,series)!=null,"sustained growth");
            var handles=new Incident(new[]{Evidence.Growth(p,9,series)}).Summary;
            Check(handles.Description.Contains("дескрипторов")&&handles.Description.Contains("+"+2380.ToString("N0"))&&handles.Description.Contains("2 минуты 50 с"),"growth summary includes actual value change and elapsed time");
            series.Insert(12,new Dot(115,-1));
            Check(Evidence.Growth(p,9,series)==null,"missing values break trend");
            var file=Path.Combine(dir,"private.log");File.WriteAllText(file,"2026-12-10T14:20:00Z ERROR secret C:\\Users\\Tester\\Data\n2026-12-10T14:20:01Z OK");
            var e=ExtraLogs.Read(file,0,3000000000);
            Check(e.Count==1&&e[0].Record==1&&!e[0].Note.Contains("secret"),"parse timestamped error without original content");
            var d=new Evidence{All=e,From=0,To=3000000000};
            var c=new ContextData{Closest=new Frame{T=2,Rows=new List<Entry>{p}},Peaks="CPU 1%"};
            p.V[0]=2000;
            var report=LocalReport.Text(d,new Incident(e),e[0],c,false);
            Check(!report.Contains("secret")&&!report.Contains("private.log")&&!report.Contains("Tester")&&!report.Contains("Users"),"report redaction");
            Check(NetworkMeasure.Direction(10)==1&&NetworkMeasure.Direction(59)==0&&NetworkMeasure.Direction(12)==-1,"send, receive and unrelated event types");
        }
        [STAThread] public static int Main(string[] args){
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Program.SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            CultureInfo.CurrentCulture=new CultureInfo("ru-RU");
            var dir=args[0];Tests(dir);FreezeChecks(dir);
            var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CpuWatch");
            var db=new Archive(folder);
            string sensors=SystemView.Inspect();Console.WriteLine(sensors.Split('\n').FirstOrDefault(s=>s.Contains("NVIDIA 0")));
            var rules=new AlertRules(dir);
            using(var w=new Center(dir,db,s=>{},rules:rules)){
                w.StartPosition=FormStartPosition.Manual;w.Location=new Point(-18000,-18000);w.ShowInTaskbar=false;
                w.Shown+=async (s,e)=>{
                    try{
                        for(int i=0;i<200&&!w.Loaded;i++)await Task.Delay(100);
                        Check(w.Loaded,"live event index");
                        var period=w.Controls.OfType<ComboBox>().Single(x=>x.Items.Contains("24 часа"));
                        var range=w.Controls.OfType<Bars>().Single();
                        Check(period.Text=="24 часа"&&range.RightTime-range.LeftTime+1==86400,"anomalies default to last 24 hours");
                        period.SelectedItem="7 дней";
                        for(int i=0;i<200&&!w.Loaded;i++)await Task.Delay(100);
                        Check(w.Loaded&&range.RightTime-range.LeftTime+1==7*86400&&period.Items.Contains("30 дней"),"manual seven-day range and 30-day option");
                        await Task.Delay(350);
                        var lists=w.Controls.OfType<ListBox>().ToList();
                        Check(lists[0].Items.Count>0,"group list");
                        var icons=w.Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<Button>()).ToList();
                        var copy=icons.Single(b=>b.AccessibleName=="Копировать имя");
                        var properties=icons.Single(b=>b.AccessibleName=="Свойства файла");
                        string copied=null;w.CopyText=name=>copied=name;
                        Check(copy.Visible&&properties.Visible&&copy.Right<properties.Left&&properties.Right<=copy.Parent.Width,"name and properties buttons fit beside heading");
                        Snap(w,Path.Combine(dir,"center.png"));
                        copy.PerformClick();
                        Check(copied==(string)lists[0].SelectedItem,"copy full selected name without changing clipboard");
                        var peak=w.Controls.OfType<Button>().Single(b=>b.Text=="Пик за 5 минут");
                        var bars=w.Controls.OfType<Bars>().Single();
                        var summary=(Panel)w.Controls["IncidentSummary"];
                        Check(summary.Visible&&summary.Bottom<=bars.Top&&summary.Controls.Cast<Control>().Any(x=>x.Text==bars.Group.Summary.Description),"summary over chart matches selected group");
                        var original=w.Size;
                        int left=lists[0].Width,right=lists[1].Width;
                        int firstRow=lists[1].ItemHeight;
                        int plot=bars.Height,top=peak.Top,rows=lists[1].Height;
                        foreach(int delta in new[]{210,80,320,0}){
                            w.Size=original+new Size(delta,delta);w.Refresh();
                            Check(summary.Width==bars.Width&&summary.Bottom<=bars.Top&&summary.Controls.Cast<Control>().All(x=>summary.ClientRectangle.Contains(x.Bounds)),"summary fits after resize "+delta);
                            Check(lists[0].Width==left&&lists[1].Width==right+w.Width-original.Width&&lists[1].ItemHeight==firstRow,"fixed group panel and date/code widths "+delta);
                            Console.WriteLine("Window delta {0}, list delta {1}",w.Height-original.Height,lists[1].Height-rows);
                            Check(bars.Height==plot&&peak.Top==top&&bars.Bottom<=peak.Top&&lists[1].Height==rows+delta,"fixed peak chart and expanding events list "+delta);
                        }
                        w.Width+=820;await Task.Delay(100);
                        Snap(w,Path.Combine(dir,"wide.png"));
                        w.Size=original;
                        peak.PerformClick();await Task.Delay(300);
                        Check(lists[1].SelectedIndex>=0,"peak navigation");
                        w.Controls.OfType<Button>().Single(b=>b.Text=="Рядом ±2 мин").PerformClick();await Task.Delay(300);
                        Check(lists[1].Items.Count>0,"correlation");
                        if(AlertRules.Key(bars.Group.Latest)!=null){
                            var key=AlertRules.Key(bars.Group.Latest);
                            var menu=lists[0].ContextMenuStrip;
                            menu.Show(lists[0],Point.Empty);
                            menu.Items.OfType<ToolStripMenuItem>().Single(x=>x.HasDropDownItems).DropDownItems[4].PerformClick();menu.Close();
                            Check(rules.Factor(key)==0&&bars.Group.Factor==0,"diagnostic menu mutes the selected group");
                            rules.Set(key,1);
                        }
                        var search=w.Controls.OfType<TextBox>().Single();
                        search.Text="NO_SUCH_ITEM_"+Guid.NewGuid().ToString("N");
                        Check(!summary.Visible,"empty results hide previous description");
                        search.Clear();
                        var types=w.Controls.OfType<ComboBox>().Single(x=>x.Items.Contains("Рост ресурсов"));
                        types.SelectedItem="Запуски";
                        Check(!summary.Visible||summary.Controls.Cast<Control>().Any(x=>x.Text==bars.Group.Summary.Description),"changing process updates explanation");
                        Snap(w,Path.Combine(dir,"starts.png"));
                        types.SelectedItem="Рост ресурсов";
                        await Task.Delay(250);
                        if(summary.Visible)Snap(w,Path.Combine(dir,"resources.png"));
                        types.SelectedIndex=0;
                        search.Text="Service";
                        await Task.Delay(650);
                        Snap(w,Path.Combine(dir,"growth.png"));
                        var button=w.Controls.OfType<Button>().Single(b=>b.Text=="К графику");
                        Console.WriteLine("Growth matches "+lists[0].Items.Count+" plot "+button.Enabled);
                        var titles=w.Controls.OfType<Panel>().Where(x=>x.Controls.OfType<MatrixNumber>().Any()).ToList();
                        Check(titles.Count==4&&titles.All(x=>x.Controls.OfType<Label>().First().Font.Size==13&&x.Controls.OfType<Label>().First().ForeColor==x.Controls.OfType<MatrixNumber>().First().ForeColor),"four large color matched titles");
                        var selection=lists[0].SelectedItem;
                        Check(!types.Items.Contains("Метки")&&!w.Controls.OfType<Button>().Any(b=>b.Text=="Отметить зависание"),
                            "no manual freeze controls");
                        var hang=new Signal{Id=1002,Time=Frame.Unix(DateTime.UtcNow),Source="Application Hang",
                            Subject="FrameStudio.exe",Type="Зависания",Note="Приложение перестало отвечать"};
                        var hungData=new Evidence{From=hang.Time-86399,To=hang.Time};
                        hungData.All.Add(hang);hungData.Group();
                        w.SampleEvidence=()=>hungData;search.Clear();w.RefreshEvents();
                        for(int i=0;i<120&&!w.Loaded;i++)await Task.Delay(50);
                        Check(w.Loaded&&lists[0].Items.Count==1&&(string)lists[0].Items[0]==hang.Subject&&w.Selection==hang,
                            "automatic hang appears under the app name");
                        bool reviewed=false;
                        w.BeginInvoke(new Action(async()=>{
                            var dialog=Application.OpenForms.OfType<FreezeWindow>().FirstOrDefault();
                            if(dialog==null)return;
                            dialog.Location=w.Location;
                            for(int n=0;n<120&&!dialog.Ready;n++)await Task.Delay(70);
                            reviewed=dialog.Ready;
                            Snap(dialog,Path.Combine(dir,"freeze.png"));
                            ((Button)dialog.CancelButton).PerformClick();
                        }));
                        Check(peak.Text=="Разбор зависания","automatic event opens freeze analysis");
                        peak.PerformClick();
                        Check(reviewed&&w.Selection==hang,"analysis returns to the same application event");
                        var saved=new Archive(Path.Combine(dir,"handles"));
                        var newest=saved.NamedRuns("Period",0,Frame.Unix(DateTime.UtcNow)).First();
                        var growth=new Signal{Source="CPU Watch",Time=hang.Time-1,Subject=newest.Name,
                            Type="Рост ресурсов",Metric=9,Run=newest,Pid=newest.Pid,Note="Test growth",
                            Curve=new List<Dot>{new Dot(hang.Time-600,1000),new Dot(hang.Time-1,9000)}};
                        hungData.All.Add(growth);hungData.Group();w.RefreshEvents();
                        for(int i=0;i<120&&!w.Loaded;i++)await Task.Delay(50);
                        lists[0].SelectedItem=growth.Subject;
                        var smart=w.Controls.Find("smartRestart",true).OfType<Button>().Single();
                        Check(!smart.Visible&&new AlertRules(dir).SmartRestart,"unsupported app has no automatic recovery toggle");
                        rules.SetSmartRestart(growth.Subject,false);
                        Check(!new AlertRules(dir).SmartRestartFor(growth.Subject)&&new AlertRules(dir).SmartRestartFor("Another.exe"),"independent restart rules");
                        rules.SetSmartRestart(growth.Subject,true);
                        lists[0].SelectedItem=hang.Subject;
                        Check(!smart.Visible,"automatic recovery toggle stays on handle growth events");
                        using(var review=new HandleReview(saved,newest)){
                            review.StartPosition=FormStartPosition.Manual;review.Location=w.Location;review.Show();
                            for(int i=0;i<100&&!review.Ready;i++)await Task.Delay(50);
                            var picker=review.Controls.OfType<ComboBox>().Single();
                            Check(review.Ready&&picker.Items.Count==2&&review.Controls.OfType<Label>().Any(l=>l.Text.Contains("Предыдущий")&&l.Text.Contains("PID 508")),"two lifetime comparison displayed");
                            Check(review.Controls.OfType<Button>().Count(b=>!b.Enabled)==3,"no stop, restart or force quit for archived process");
                            picker.SelectedIndex=1;
                            for(int i=0;i<100&&!review.Ready;i++)await Task.Delay(50);
                            var plotView=review.Controls.OfType<Timeline>().Single();
                            int h=plotView.Height;
                            review.Size+=new Size(180,130);review.Refresh();
                            Check(review.Ready&&plotView.Height==h+130&&review.Controls.Cast<Control>().All(c=>review.ClientRectangle.Contains(c.Bounds)),"switch run and resize handles review");
                            Snap(review,Path.Combine(dir,"compare.png"));review.Close();
                        }
                        using(var rw=new ReportWindow(dir,x=>"Test")){
                            rw.StartPosition=FormStartPosition.Manual;rw.Location=w.Location;rw.ShowInTaskbar=false;rw.Show();
                            await Task.Delay(50);Snap(rw,Path.Combine(dir,"report.png"));rw.Close();
                        }
                    }catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}finally{w.Close();}
                };
                Application.Run(w);
            }
            return Environment.ExitCode;
        }
    }
}

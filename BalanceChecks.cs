using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
namespace CpuWatch {
    class BalanceChecks {
        static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);Console.WriteLine("PASS "+msg);}
        static void Native(){
            int high=0;
            Check(!BalanceTrial.Regressed(0.5,0.95)&&BalanceTrial.Regressed(0.5,1.2)&&!BalanceTrial.Regressed(2,2.8),"relative and absolute regression thresholds");
            Check(!BalanceTrial.Sustained(ref high,true)&&!BalanceTrial.Sustained(ref high,true)&&!BalanceTrial.Sustained(ref high,false)&&
                !BalanceTrial.Sustained(ref high,true)&&!BalanceTrial.Sustained(ref high,true)&&BalanceTrial.Sustained(ref high,true),"ignore isolated spikes, act on three consecutive samples");
            var reader=new CoreReader();
            var cores=reader.Read(1,true).Where(c=>c.Kind=="E"&&c.Logical>=0).ToArray();
            if(cores.Length<2){Console.WriteLine("SKIP native hint test needs two E cores");return;}
            string gate="Local\\CpuWatchTrial-"+Guid.NewGuid().ToString("N");
            using(var stop=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.ManualReset,gate))
            using(var child=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath,"--worker "+gate){CreateNoWindow=true,UseShellExecute=false})){
                var known=(System.Collections.Generic.HashSet<string>)typeof(BalanceReport).GetField("Background",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic).GetValue(null);
                string name=child.ProcessName;known.Add(name);
                try{
                    System.Threading.Thread.Sleep(350);
                    var mask=child.ProcessorAffinity;
                    var priority=child.PriorityClass;
                    var item=new Instance{Pid=child.Id,Name=name,Born=child.StartTime.ToFileTimeUtc()};
                    long total;bool restored;
                    var stale=new WorkerPreference(new Instance{Pid=item.Pid,Name=name,Born=item.Born-1},cores[0].Logical);
                    Check(!stale.Begin(out total)&&stale.Restore(out restored),"stale PID rejected");
                    bool success=false;
                    foreach(var core in cores.Take(2)){
                        var worker=new WorkerPreference(item,core.Logical);
                        try{
                            Check(worker.Begin(out total),"verified fixture process");
                            System.Threading.Thread.Sleep(400);
                            if(!worker.Apply(ulong.MaxValue,0))continue;
                            Check(worker.Confirmed()&&worker.Tid>0,"native ideal processor set and verified");
                            child.Refresh();
                            Check(mask==child.ProcessorAffinity&&priority==child.PriorityClass,"affinity and priority unchanged");
                            Check(worker.Restore(out restored)&&restored&&!worker.Applied,"native preference restored and verified");
                            success=true;break;
                        }finally{worker.Restore(out restored);}
                    }
                    Check(success,"end to end on dedicated test child");
                    known.Remove(name);
                    var snapshot=CoreSample.Threads().Where(pair=>pair.Value.Pid==item.Pid).OrderBy(pair=>pair.Value.Born).First();
                    var candidate=new CoreSample.Share{Pid=item.Pid,Name=snapshot.Value.Name,Born=snapshot.Value.ProcessBorn,
                        Tid=snapshot.Key,ThreadBorn=snapshot.Value.Born};
                    var plan=new BalancePlanner(Path.GetTempPath(),null);
                    var available=BalanceReport.AvailableMask();
                    var options=cores.Where(c=>BalanceReport.Allowed(c,available)).Take(3).ToArray();
                    Check(options.Length>=3,"available manual targets");
                    int prior=WorkerPreference.Preferred(candidate);
                    Check(prior>=0,"read exact worker preference before move");
                    candidate.ThreadBorn--;
                    Check(!plan.Move(candidate,options[0].Number,options[1].Number)&&plan.ManualCount==0,"reused TID rejected");
                    candidate.ThreadBorn++;
                    var to=options.Skip(1).FirstOrDefault(c=>plan.Move(candidate,options[0].Number,c.Number));
                    Check(to!=null&&plan.ManualLabel(item)==to.Label,"manual hint on measured child thread");
                    Check(!plan.CanMove(item,options[0].Logical)&&plan.ManualCount==1,"duplicate manual hint blocked");
                    child.Refresh();
                    Check(mask==child.ProcessorAffinity&&priority==child.PriorityClass,"manual hint keeps all cores and priority");
                    Check(WorkerPreference.Preferred(candidate)==to.Logical,"measured thread now prefers the requested core");
                    Check(plan.UndoManual(item)&&plan.ManualCount==0&&WorkerPreference.Preferred(candidate)==prior,"manual undo");
                    Check(plan.Move(candidate,options[0].Number,to.Number)&&plan.Shutdown()&&plan.ManualCount==0&&WorkerPreference.Preferred(candidate)==prior,"manual hint restored at shutdown");
                }finally{known.Remove(name);stop.Set();child.WaitForExit(2000);}
            }
        }
        static void DoubleClick(DataGridView grid,string target,string dir){
            bool seen=false;int ticks=0;
            using(var timer=new Timer{Interval=50}){
                timer.Tick+=(s,e)=>{
                    var dialog=Application.OpenForms.OfType<HandleReview>().FirstOrDefault();
                    if(dialog==null||!dialog.Ready&&++ticks<50)return;
                    seen=dialog.Ready&&dialog.Controls.OfType<Label>().Any(l=>l.Text==target);
                    if(seen)using(var img=new Bitmap(dialog.Width,dialog.Height)){dialog.DrawToBitmap(img,new Rectangle(Point.Empty,dialog.Size));img.Save(Path.Combine(dir,"manage.png"));}
                    dialog.Close();
                };
                timer.Start();
                typeof(DataGridView).GetMethod("OnCellMouseDoubleClick",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
                    .Invoke(grid,new object[]{new DataGridViewCellMouseEventArgs(0,0,5,5,new MouseEventArgs(MouseButtons.Left,2,5,5,0))});
                timer.Stop();
            }
            Check(seen,"double-click → handles and controls, correct process");
        }
        static void Wait(BalancePlanner p){
            DateTime limit=DateTime.UtcNow.AddSeconds(20);
            while(p.Busy&&DateTime.UtcNow<limit){Application.DoEvents();System.Threading.Thread.Sleep(15);}
            Check(!p.Busy&&p.Error==null,"refresh finished "+p.Error);
        }
        [STAThread] public static int Main(string[] args){
            if(args.Length==2&&args[0]=="--worker"){
                using(var gate=System.Threading.EventWaitHandle.OpenExisting(args[1])){
                    for(int i=0;i<2000&&!gate.WaitOne(10);i++)System.Threading.Thread.SpinWait(12000);
                }
                return 0;
            }
            try{
                Application.ThreadException+=(sender,e)=>{Console.WriteLine("FAIL UI "+e.Exception);Environment.Exit(1);};
                Program.SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                int result=1;
                using(var host=new Form{Opacity=0,ShowInTaskbar=false}){
                    host.Shown+=(s,e)=>host.BeginInvoke((Action)(()=>{
                        try{CheckAll(args);result=0;}catch(Exception ex){Console.WriteLine("FAIL "+ex);}
                        finally{host.Close();}
                    }));
                    Application.Run(host);
                }
                return result;
            }catch(Exception ex){Console.WriteLine("FAIL "+ex);return 1;}
        }
        static void CheckAll(string[] args){
                Lang.Init(new[]{"--ru"});
                string dir=args[0];
                Native();
                var now=DateTime.UtcNow;long t=Frame.Unix(now);
                var cores=new[]{new CoreInfo{Kind="P",Logical=0,Threads=new[]{"0"},Load=0},
                    new CoreInfo{Kind="E",Logical=1,Threads=new[]{"1"},Number=1,Load=12},
                    new CoreInfo{Kind="E",Logical=2,Threads=new[]{"2"},Number=2,Load=1},
                    new CoreInfo{Kind="E",Logical=3,Threads=new[]{"3"},Number=3,Load=85}};
                var rows=new[]{"OneDrive.Sync.Service","onedrive.sync.service","DesktopMeters","Unknown","SearchIndexer","GoogleUpdater","DropboxUpdate"}.Select((n,i)=>
                    new Instance{Name=n,Pid=i,Last=t,CpuN=200,CpuSum=4000,CpuMax=95}).ToArray();
                rows[1].Last-=120;rows[4].Last-=120;rows[5].CpuN=100;rows[6].CpuMax=9000;
                var sources=rows.ToDictionary(r=>r.Key,r=>8UL);
                var report=BalanceReport.Analyze(now,1,200,rows,cores,sources);
                Check(report.Count==2&&report.Rows.Count==6&&report.Rows[0].Hint=="E02"&&report.Rows[1].Hint=="E01","unique lightly loaded E cores for known background names only");
                Check(report.Rows[0].Mean==0.4&&report.Rows[0].Peak==0.95,"per-name contribution and single-instance peak");
                Check(BalanceReport.Analyze(now,1,0,rows,cores,sources).Rows.Count==0,"empty archive");
                Check(BalanceReport.Analyze(now,7,200,rows,new CoreInfo[0],sources).Count==0,"missing topology");
                cores[0].Package=2;
                Check(BalanceReport.Analyze(now,7,200,rows,cores,sources).Count==0,"multiple sockets");
                var hybrid=new[]{new CoreInfo{Kind="P",Number=0,Logical=0,Threads=new[]{"0"},Load=36},
                    new CoreInfo{Kind="E",Number=1,Logical=1,Threads=new[]{"1"},Load=1},
                    new CoreInfo{Kind="P",Number=2,Logical=2,Threads=new[]{"2"},Load=7},
                    new CoreInfo{Kind="E",Number=3,Logical=3,Threads=new[]{"3"},Load=2}};
                var worker=new Instance{Name="DesktopMeters",Pid=10,Last=t,CpuN=200,CpuSum=70000,CpuMax=400};
                var light=new Instance{Name="OneDrive.Sync.Service",Pid=20,Last=t,CpuN=200,CpuSum=5000,CpuMax=75};
                var jobs=new[]{worker,light};
                sources[worker.Key]=1UL;sources[light.Key]=2UL;
                var plan=BalanceReport.Analyze(now,1,200,jobs,hybrid,sources,13UL);
                Check(plan.Count==1&&plan.Rows[0].Hint=="P02","no move from parked E");
                Check(BalanceReport.BusySources(hybrid,hybrid[2])==1UL&&plan.CoreSummary.Contains("P00"),"pressure uses logical IDs and recognizes mixed order");
                Check(BalanceReport.Analyze(now,1,200,jobs,hybrid,sources,11UL).Count==0,"no fallback to E for a P worker when target unavailable");
                hybrid[1].Load=35;
                plan=BalanceReport.Analyze(now,1,200,jobs,hybrid,sources);
                Check(plan.Count==2&&plan.Rows[1].Hint=="E03"&&plan.Rows[1].Sources==2UL,"E to E only");
                Check(BalanceReport.Analyze(now,1,200,jobs,hybrid,sources,7UL).Count==1,"no E to P fallback");
                hybrid[0].Load=10;
                Check(BalanceReport.Analyze(now,1,200,jobs,hybrid,sources).Count==1,"skip P suggestion when load gap disappears");
                hybrid[2].Load=41;
                Check(BalanceReport.BusySources(hybrid,hybrid[0])==4UL,"no fixed pair of preferred core numbers");
                Check(WorkerPreference.Active(6000000,30)&&!WorkerPreference.Active(5999999,30),"thread must account for 2 percent of a core");
                Check(!BalanceTrial.Improved(31,31,12,31.12,33.6)&&!BalanceTrial.Improved(27,20,15,25.84,27.86),"undo trials without measurable relief");
                Check(BalanceTrial.Improved(41,33,14,47,47),"relief without a new hotspot");
                Check(BalanceTrial.Spread(new double[]{40,2,10,2},hybrid,hybrid[0])==15&&
                    BalanceTrial.Spread(new double[]{40,2,10,2},hybrid,hybrid[1])==0,"dispersion measured only among same class cores");
                Check(BalanceReport.WindowSeconds(0)==3600&&BalanceReport.WindowSeconds(1)==86400&&BalanceReport.WindowSeconds(7)==604800,"hour day week");
                var metrics=new Archive(Path.Combine(dir,"history-test"));
                for(int i=0;i<12;i++){
                    var sample=new Frame{T=t-i*10,Cores=hybrid};
                    foreach(var c in hybrid)c.Seconds=i%2==0?8:12;
                    hybrid[0].Load=i%2==0?10:20;
                    hybrid[2].Load=40;
                    metrics.Save(sample);
                }
                metrics=new Archive(Path.Combine(dir,"history-test"));
                Check(metrics.CoreMeans(t-3600,t,hybrid)==120&&hybrid[0].RecentMean==16&&hybrid[0].ClassMean==28&&
                    hybrid[1].ClassMean==18.5,"time-weighted P and E averages survive restart");
                Check(BalanceReport.BusySources(hybrid,hybrid[0])==4UL,"persistent P imbalance");
                hybrid[0].Load=48;hybrid[2].Load=5;
                Check(BalanceReport.BusySources(hybrid,hybrid[2])==0,"brief spike against history suppressed");
                hybrid[1].Logical=5;
                Check(metrics.CoreMeans(t-3600,t,hybrid)==0,"incompatible CPU ignored");
                var db=new Archive(dir);
                for(int i=0;i<184;i++){
                    var f=new Frame{T=t-(183-i)*10};f.V[0]=350;
                    var a=new Entry{Pid=142,Born=1,Name="CpuWatch",First=f.T,Last=f.T};a.V[0]=22;f.Rows.Add(a);
                    db.Save(f);
                }
                var p=new BalancePlanner(dir,db);
                p.Tick(now.AddDays(3));
                Check(p.Interval==0&&!p.Busy&&p.Report==null,"manual by default");
                p.Configure(0,0,now);
                Check(new BalancePlanner(dir,db).Days==0,"one-hour preference persisted");
                p.Configure(7,6,now);
                p=new BalancePlanner(dir,db);
                Check(p.Interval==6&&p.Days==7&&p.Next==now.AddHours(6),"schedule persisted");
                File.WriteAllLines(Path.Combine(dir,"balance.txt"),new[]{"7","6",p.Next.Ticks.ToString()});
                p=new BalancePlanner(dir,db);
                Check(!p.Automatic&&p.Interval==6,"legacy schedules remain preview only");
                p.SetAutomatic(true);
                Check(p.Automatic&&p.Interval==6&&p.Next==now.AddHours(6),"auto preserves existing schedule");
                p.Configure(7,0,now);
                Check(!p.Automatic&&!new BalancePlanner(dir,db).Automatic,"manual schedule cancels auto");
                p.Configure(7,6,now);
                using(var w=new BalanceWindow(p)){
                    w.Show();Application.DoEvents();
                    p.Tick(now.AddHours(5));Check(!p.Busy,"not due");
                    p.Tick(now.AddHours(13));p.Tick(now.AddHours(13));
                    Check(p.Next==now.AddHours(18),"missed intervals coalesced");
                    Wait(p);
                    Check(w.Controls.OfType<ProcessGrid>().Single().RowCount==1,"rendered");Check(p.Report.Samples==184&&p.Report.Rows.Count==1,"archive sample count");
                    DoubleClick(w.Controls.OfType<ProcessGrid>().Single(),"CpuWatch",dir);
                    var frame=new Frame{T=t};frame.V[0]=350;frame.Rows.Add(new Entry{Pid=142,Born=1,Name="CpuWatch",First=t,Last=t});
                    using(var panel=new CompactView(1,()=>{},()=>{},()=>{},null,db))
                    using(var full=new Dashboard(db,1,()=>{},()=>{},()=>{}))
                    using(var view=new Form{Opacity=0,ShowInTaskbar=false}){
                        bool expanded=false;
                        view.Controls.Add(panel);view.Controls.Add(full);view.Show();
                        panel.Expand=x=>expanded=true;
                        panel.UpdateFrame(frame,new Snapshot(),"");Application.DoEvents();
                        DoubleClick(panel.Controls.OfType<ProcessGrid>().Single(),"CpuWatch",dir);
                        Check(!expanded,"compact stays compact");
                        panel.Hide();full.Show();full.UpdateFrame(frame,new Snapshot(),"","");Application.DoEvents();
                        DoubleClick(full.Controls.OfType<ProcessGrid>().Single(),"CpuWatch",dir);
                        view.Close();
                    }
                    p.Configure(1,0,now);Check(p.Report==null,"period invalidates report");
                    p.Refresh();Wait(p);Check(p.Report.Days==1&&p.Interval==0,"on demand");
                    w.Close();
                }
                if(args.Length>1){
                    Check(File.Exists(Path.Combine(args[1],"history.db")),"existing history path");
                    foreach(var lang in new[]{"ru","en"}){
                        Lang.Init(new[]{"--"+lang});
                        var live=new BalancePlanner(dir,new Archive(args[1]));
                        using(var w=new BalanceWindow(live)){
                            w.Show();Application.DoEvents();
                            live.Refresh();Wait(live);
                            Application.DoEvents();
                            Check(w.Controls.OfType<ProcessGrid>().Single().RowCount==live.Report.Rows.Count,"live rows "+lang);
                            Console.WriteLine("Samples "+live.Report.Samples+" / "+live.Report.Rows.Count+" / "+live.Report.Count);
                            using(var im=new Bitmap(w.Width,w.Height)){w.DrawToBitmap(im,new Rectangle(Point.Empty,w.Size));im.Save(Path.Combine(dir,"balance-"+lang+".png"));}
                            var text=w.Controls.OfType<TextBox>().Single();text.Text="CpuWatch";Application.DoEvents();
                            Check(w.Controls.OfType<ProcessGrid>().Single().Rows.Count==live.Report.Rows.Count(x=>x.Name.IndexOf("CpuWatch",StringComparison.OrdinalIgnoreCase)>=0),"name filter");
                            w.Close();
                        }
                    }
                }

        }
    }
}

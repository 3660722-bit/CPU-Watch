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
        static void Tests(string dir){
            var warnings=new List<string>();
            using(var alerts=new Warnings(msg=>warnings.Add(msg))){
                for(int i=0;i<6;i++)alerts.Receive(new Signal{Type="Службы",Time=100+i*5,Subject="svc"});
                Check(warnings.Count==1,"incident notification cooldown");
                for(int i=0;i<=36;i++){
                    var f=new Frame{T=1000+10*i};
                    var item=new Entry{Name="Test",Pid=10,Born=99};item.V[9]=10000+10*i;
                    f.Rows.Add(item);
                    var recycled=new Entry{Name="Recycled",Pid=42,Born=i<24?1:2};
                    recycled.V[8]=i*20000;
                    f.Rows.Add(recycled);alerts.Observe(f);
                }
                Check(warnings.Count==2&&warnings.Last().StartsWith("Test"),"growth notification excludes reused PID");
            }
            Check(Incident.Repeats(new[]{new Signal{Time=500,Stop=525},new Signal{Time=510,Stop=560},new Signal{Time=570,Stop=600}})==1,"overlapping launches excluded");
            var g=new Incident(new[]{1,3,10,301,302}.Select(t=>new Signal{Time=t,Subject="Example",Type="Службы",Recovery=t%2==0}));
            Check(g.Burst==4&&g.Items.Count==5&&g.Items.Count(x=>x.Recovery)==2,"rolling 5 minute window, scheduled recovery");
            var p=new Entry{Name="secret.exe",Pid=99};
            var series=Enumerable.Range(0,18).Select(x=>new Dot(x*10,12345+x*40)).ToList();
            Check(Evidence.Growth(p,9,series)!=null,"sustained growth");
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
            var dir=args[0];Tests(dir);
            var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CpuWatch");
            var db=new Archive(folder);
            string sensors=SystemView.Inspect();Console.WriteLine(sensors.Split('\n').FirstOrDefault(s=>s.Contains("NVIDIA 0")));
            using(var w=new Center(folder,db,s=>{})){
                w.StartPosition=FormStartPosition.Manual;w.Location=new Point(-18000,-18000);w.ShowInTaskbar=false;
                w.Shown+=async (s,e)=>{
                    try{
                        for(int i=0;i<200&&!w.Loaded;i++)await Task.Delay(100);
                        Check(w.Loaded,"live event index");
                        await Task.Delay(350);
                        var lists=w.Controls.OfType<ListBox>().ToList();
                        Check(lists[0].Items.Count>0,"group list");
                        Snap(w,Path.Combine(dir,"center.png"));
                        var peak=w.Controls.OfType<Button>().Single(b=>b.Text=="Пик за 5 минут");
                        var bars=w.Controls.OfType<Bars>().Single();
                        var original=w.Size;
                        int plot=bars.Height,top=peak.Top,rows=lists[1].Height;
                        foreach(int delta in new[]{210,80,320,0}){
                            w.Size=original+new Size(delta,delta);w.Refresh();
                            Console.WriteLine("Window delta {0}, list delta {1}",w.Height-original.Height,lists[1].Height-rows);
                            Check(bars.Height==plot&&peak.Top==top&&bars.Bottom<=peak.Top&&lists[1].Height==rows+delta,"fixed peak chart and expanding events list "+delta);
                        }
                        peak.PerformClick();await Task.Delay(300);
                        Check(lists[1].SelectedIndex>=0,"peak navigation");
                        w.Controls.OfType<Button>().Single(b=>b.Text=="Рядом ±2 мин").PerformClick();await Task.Delay(300);
                        Check(lists[1].Items.Count>0,"correlation");
                        w.Controls.OfType<TextBox>().Single().Text="Service";
                        await Task.Delay(650);
                        Snap(w,Path.Combine(dir,"growth.png"));
                        var button=w.Controls.OfType<Button>().Single(b=>b.Text=="К графику");
                        Console.WriteLine("Growth matches "+lists[0].Items.Count+" plot "+button.Enabled);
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

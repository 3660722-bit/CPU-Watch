using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace CpuWatch {
    static class ForceChecks {
        static void Check(bool ok,string label){
            if(!ok)throw new Exception(label);
            Console.WriteLine("PASS "+label);
        }
        static Process Child(){
            return Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--fixture"){UseShellExecute=false,CreateNoWindow=true});
        }
        static Instance Row(Process p){
            return new Instance{Name=p.ProcessName,Pid=p.Id,Born=p.StartTime.ToFileTimeUtc()};
        }
        static void WaitFor(Func<bool> ready){
            var clock=Stopwatch.StartNew();
            while(!ready()){
                if(clock.ElapsedMilliseconds>8000)throw new TimeoutException();
                Application.DoEvents();Thread.Sleep(20);
            }
        }
        static void Shortcut(Archive db,Instance row,string dir){
            long t=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var data=new Evidence{From=t-86400,To=t};
            data.All.Add(new Signal{Subject=row.Name+".exe",Pid=row.Pid,Born=row.Born,Time=t,Stop=t,
                Source="CPU Watch",Type=Lang.T("Запуски","Starts"),Note="Test"});
            data.Group();
            using(var w=new Center(dir,db,p=>{}){SampleEvidence=()=>data,StartPosition=FormStartPosition.Manual,Location=new Point(-5000,0)}){
                w.Show();
                var restart=(Button)w.Controls["restartProcess"];
                WaitFor(()=>w.Loaded&&restart.Enabled);
                Check(!w.Controls.OfType<Button>().Any(b=>b!=restart&&b.Visible&&restart.Bounds.IntersectsWith(b.Bounds)),"diagnostic restart layout");
                w.Controls.OfType<ListBox>().OrderBy(c=>c.Left).Last().SelectedIndex=-1;
                Check(!restart.Enabled,"clearing selection invalidates restart");
                w.Close();
            }
        }
        static void Review(Archive db,Instance row,string dir,string tag,bool normal){
            using(var screen=new HandleReview(db,row){StartPosition=FormStartPosition.Manual,Location=new Point(-5000,0)}){
                screen.Show();
                WaitFor(()=>screen.Ready);
                var buttons=screen.Controls.OfType<Button>().ToArray();
                var force=buttons.Single(b=>b.Text==Lang.T("Принудительно завершить…","Force quit…"));
                Check(force.Enabled&&buttons.Single(b=>b.Text==Lang.T("Остановить…","Stop…")).Enabled==normal&&
                    buttons.Single(b=>b.Text==Lang.T("Перезапустить…","Restart…")).Enabled==normal,tag+" independent controls");
                Check(buttons.All(b=>screen.ClientRectangle.Contains(b.Bounds)&&!buttons.Any(o=>o!=b&&o.Bounds.IntersectsWith(b.Bounds))),tag+" layout");
                using(var img=new Bitmap(screen.Width,screen.Height)){
                    screen.DrawToBitmap(img,new Rectangle(Point.Empty,screen.Size));
                    img.Save(Path.Combine(dir,tag+".png"));
                }
                screen.Size+=new Size(177,65);screen.Refresh();
                Check(force.Right<=screen.ClientSize.Width&&force.Bottom<=screen.ClientSize.Height&&
                    !buttons.Any(b=>b!=force&&b.Bounds.IntersectsWith(force.Bounds)),tag+" resized");
                screen.Close();
            }
        }
        [STAThread] public static int Main(string[] args){
            Program.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if(args.Length==1&&args[0]=="--fixture"){
                using(var form=new Form{Text="CPU Watch fixture",StartPosition=FormStartPosition.Manual,Location=new Point(-5000,0)})
                using(var timer=new System.Windows.Forms.Timer{Interval=25000}){
                    timer.Tick+=(s,e)=>form.Close();timer.Start();Application.Run(form);return 0;
                }
            }
            try{
                var db=new Archive(args[0]);
                Lang.Init(new[]{"--ru"});
                using(var self=Process.GetCurrentProcess())
                    Check(ForceStop.Resolve(Row(self))==null&&ForceStop.Resolve(null)==null&&
                        ForceStop.Resolve(new Instance{Pid=4,Born=1,Name="System"})==null,"self, null, system");
                using(var a=Child())
                using(var b=Child()){
                    try{
                        WaitFor(()=>{a.Refresh();b.Refresh();return a.MainWindowHandle!=IntPtr.Zero&&b.MainWindowHandle!=IntPtr.Zero;});
                        var first=Row(a);var second=Row(b);
                        var action=ForceStop.Resolve(first);var other=ForceStop.Resolve(second);
                        Check(action!=null&&other!=null&&first.Name==second.Name,"two instances of dedicated fixture");
                        Check(ForceStop.Resolve(new Instance{Pid=a.Id,Name=a.ProcessName,Born=first.Born-1})==null&&
                              ForceStop.Resolve(new Instance{Pid=a.Id,Name="WrongName",Born=first.Born})==null,"wrong birth or name rejected");
                        var question=action.Question();
                        Check(question.Contains("PID "+a.Id)&&question.Contains(Application.ExecutablePath)&&question.Contains("без сохранения"),"exact target and warning");
                        Shortcut(db,first,args[0]);
                        Review(db,first,args[0],"app-ru",true);
                        Lang.Init(new[]{"--en"});
                        Review(db,first,args[0],"app-en",true);
                        Check(!a.HasExited&&!b.HasExited,"opening review leaves both running");
                        var result=action.Execute();
                        Check(a.WaitForExit(3000)&&a.ExitCode==1&&result.Contains("Process ended")&&!b.HasExited,"only selected test child ended");
                        Check(ForceStop.Resolve(first)==null&&!action.Execute().Contains("Process ended")&&!b.HasExited,"stale target never reused");
                        b.CloseMainWindow();
                        Check(b.WaitForExit(3000)&&!other.Execute().Contains("Process ended"),"exit while confirmation pending");
                    }finally{
                        if(!a.HasExited)a.CloseMainWindow();
                        if(!b.HasExited)b.CloseMainWindow();
                    }
                }
                if(args.Length==2&&args[1]=="--inspect-razer"){
                    Lang.Init(new[]{"--ru"});
                    var p=Sampler.Read().FirstOrDefault(r=>r.Name.StartsWith("RzDLLService_v",StringComparison.OrdinalIgnoreCase));
                    if(p!=null){
                        var row=new Instance{Pid=p.Id,Name=p.Name,Born=p.Start};
                        var found=ForceStop.Resolve(row);
                        Check(found!=null&&found.Razer&&found.Question().Contains("функции устройств Razer"),"Razer read-only warning");
                        Review(db,row,args[0],"razer",ProcessControl.Resolve(row)!=null);
                        Check(ProcessMenu.ImagePath(row)!=null,"Razer still running");
                    }
                }
                return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}

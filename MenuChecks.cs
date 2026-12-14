using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    sealed class MenuChecks {
        static void Check(bool ok,string label){
            if(!ok)throw new Exception(label);
            Console.WriteLine("PASS "+label);
        }
        static ToolStripMenuItem Find(ContextMenuStrip menu,string text){
            return menu.Items.OfType<ToolStripMenuItem>().Single(x=>x.Text==text);
        }
        static ContextMenuStrip Open(ListBox list){
            var menu=list.ContextMenuStrip;
            menu.Show(list,Point.Empty);
            if(!menu.Visible)throw new Exception("Menu did not open");
            return menu;
        }
        static void Snap(Control c,string file){
            using(var img=new Bitmap(c.Width,c.Height)){
                c.DrawToBitmap(img,new Rectangle(Point.Empty,c.Size));
                img.Save(file,System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        [STAThread] public static int Main(string[] args){
            Program.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Lang.Init(new[]{"--en"});
            var sampleQuery=new Signal{Type="Resource growth",Subject="RzDLLService_v1.0.30.0",Pid=1234,Note="Private log",EventImage=@"C:\Users\Test\Private\RzDLLService_v1.0.30.0.exe"};
            Check(Uri.UnescapeDataString(ProcessMenu.SearchUrl(sampleQuery))=="https://www.google.com/search?q=\"RzDLLService_v1.0.30.0\" Windows process","English search contains just the display name and process keywords");
            var escaped=ProcessMenu.SearchUrl(new Signal{Type="Crashes",Subject=@"C:\Users\Tester\Игра A&B+#1.exe"});
            Check(Uri.UnescapeDataString(escaped)=="https://www.google.com/search?q=\"Игра A&B+#1.exe\" Windows process"&&
                escaped.IndexOfAny(new[]{'&','+','#',' '})<0,"strip path and encode Unicode and query delimiters");
            Check(ProcessMenu.SearchUrl(null)==null&&new[]{"Markers","Custom logs","System","WER reports"}.All(
                type=>ProcessMenu.SearchUrl(new Signal{Type=type,Subject="private.log"})==null),"no web lookup for markers, logs or hardware");
            Lang.Init(new[]{"--ru"});
            string dir=args[0];
            var db=new Archive(dir);
            long now=Frame.Unix(DateTime.UtcNow),start=now-1800;
            long born=Frame.Epoch.AddSeconds(start).ToFileTimeUtc();
            for(int i=0;i<=180;i++){
                var f=new Frame{T=start+10*i};
                var sample=new Entry{Name="FrameStudio",Pid=7624,Born=born};
                sample.V[0]=530;sample.V[9]=1700+12*i;f.Rows.Add(sample);
                db.Save(f);
            }
            var data=new Evidence{From=now-86399,To=now};
            var launch=new Signal{Type="Запуски",Time=start,Pid=7624,Born=born,Subject="FrameStudio.exe",Source="CPU Watch",Note="Тестовый запуск"};
            var other=new Signal{Type="Зависания",Id=1002,Time=start+9,Pid=5080,Subject="AudioStudio.exe",Source="Windows",Note="Не отвечает"};
            data.All.Add(launch);data.All.Add(other);data.Group();
            Signal navigated=null;
            string copied=null,browsed=null;
            using(var w=new Center(dir,db,item=>navigated=item){SampleEvidence=()=>data,CopyText=t=>copied=t,OpenBrowser=url=>browsed=url,
                StartPosition=FormStartPosition.Manual,Location=new Point(-7000,0),ShowInTaskbar=false}){
                w.Shown+=async(s,e)=>{
                    try{
                        for(int i=0;i<100&&!w.Loaded;i++)await Task.Delay(40);
                        var lists=w.Controls.OfType<ListBox>().ToArray();
                        var groups=lists[0];var rows=lists[1];
                        groups.SelectedItem=launch.Subject;
                        await Task.Delay(150);
                        var icons=w.Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<Button>()).ToArray();
                        var info=icons.Single(x=>x.AccessibleName=="Искать в Google");
                        var props=icons.Single(x=>x.AccessibleName=="Свойства файла");
                        Check(browsed==null&&info.Visible&&info.Enabled&&props.Right<info.Left&&info.Right<=info.Parent.ClientSize.Width,"info follows properties, fits and waits for explicit click");
                        Snap(w,Path.Combine(dir,"search.png"));
                        info.PerformClick();
                        Check(Uri.UnescapeDataString(browsed)=="https://www.google.com/search?q=\"FrameStudio.exe\" что за процесс Windows","Russian info button searches an exited process by name");
                        var report=LocalReport.Text(data,new Incident(new[]{launch}),launch,ContextData.Read(db,launch),false);
                        Check(report.Contains("Замеры всего ПК")&&report.Contains("Последний замер экземпляра")&&!report.Contains("FrameStudio"),"report distinguishes lifetime from system sampling without disclosing names");
                        var groupMenu=Open(groups);
                        Check(groupMenu.Items[0].Text.Contains("7624")&&groupMenu.Items.OfType<ToolStripMenuItem>().Any(x=>x.HasDropDownItems),"group menu identity and alert rules");
                        Check(!Find(groupMenu,"Копировать путь").Enabled&&!Find(groupMenu,"Свойства файла").Enabled,"no file operations on stale PID");
                        Snap(groupMenu,Path.Combine(dir,"menu.png"));
                        var alerts=groupMenu.Items.OfType<ToolStripMenuItem>().Single(x=>x.HasDropDownItems);
                        alerts.ShowDropDown();
                        var choices=alerts.DropDown;
                        Check(choices.Visible&&choices.Renderer is DarkMenu&&choices.BackColor==Style.Panel&&choices.ForeColor==Style.Ink,
                            "alert submenu uses the same dark palette");
                        Check(choices.Items[0].ForeColor==Style.Mint&&choices.Items[choices.Items.Count-1].ForeColor==Style.Muted,
                            "readable rule heading and notes");
                        choices.Items[2].Select();
                        Snap(choices,Path.Combine(dir,"rules.png"));
                        alerts.HideDropDown();
                        foreach(string locale in new[]{"en","es"}){
                            Lang.Init(new[]{"--"+locale});
                            using(var hostMenu=ProcessMenu.CreateMenu(groups)){
                                ProcessMenu.AddRules(hostMenu,new AlertRules(dir),"p:FrameStudio.exe");
                                hostMenu.Show(groups,Point.Empty);
                                var root=(ToolStripMenuItem)hostMenu.Items[0];
                                root.ShowDropDown();
                                Snap(root.DropDown,Path.Combine(dir,"rules-"+locale+".png"));
                                hostMenu.Close();
                            }
                        }
                        Lang.Init(new[]{"--ru"});
                        Find(groupMenu,"Копировать имя").PerformClick();groupMenu.Close();
                        Check(copied==launch.Subject,"group copies full name");
                        groupMenu=Open(groups);
                        Find(groupMenu,"Открыть график").PerformClick();groupMenu.Close();
                        Check(navigated==launch&&navigated.MeasuredRun.Born==born&&navigated.MeasuredRun.Name=="FrameStudio","graph identifies measured instance");
                        bool opened=false;
                        using(var timer=new Timer{Interval=60}){
                            int ticks=0;
                            timer.Tick+=(sender,eventArgs)=>{
                                var dialog=Application.OpenForms.OfType<HandleReview>().FirstOrDefault();
                                if(dialog==null||(!dialog.Ready&&ticks++<100))return;
                                opened=dialog.Ready&&dialog.Controls.OfType<ComboBox>().Single().Text.Contains("7624");
                                if(opened)Snap(dialog,Path.Combine(dir,"review.png"));
                                dialog.Close();
                            };
                            timer.Start();
                            groupMenu=Open(groups);
                            Find(groupMenu,"Handles и управление…").PerformClick();
                            timer.Stop();groupMenu.Close();
                        }
                        Check(opened,"menu opens selected lifetime in handles dialog");
                        w.Controls.OfType<Button>().Single(x=>x.Text=="Рядом ±2 мин").PerformClick();
                        rows.SelectedItem=other.Clock;
                        browsed=null;info.PerformClick();
                        Check(browsed==ProcessMenu.SearchUrl(launch),"nearby event does not redirect header search");
                        var right=Open(rows);
                        Check(right.Items[0].Text.Contains("AudioStudio")&&!Find(right,"Handles и управление…").Enabled,"nearby event uses its own identity and refuses PID-only control");
                        Find(right,"Копировать PID").PerformClick();right.Close();
                        Check(copied=="5080","right event copies its own PID");
                        right=Open(rows);
                        Find(right,"Копировать событие").PerformClick();right.Close();
                        Check(copied.Contains("AudioStudio")&&copied.Contains("1002")&&copied.Contains("Не отвечает"),"event copy uses selected row");
                        groupMenu=Open(groups);
                        Find(groupMenu,"Копировать PID").PerformClick();groupMenu.Close();
                        Check(copied=="7624","group menu not redirected by adjacent event");
                        var nearby=w.Controls.OfType<Button>().Single(x=>x.Text=="К группе");
                        var graph=w.Controls.OfType<Button>().Single(x=>x.Text=="К графику");
                        var reportButton=w.Controls.OfType<Button>().Single(x=>x.Text=="Отчёт и ИИ");
                        navigated=null;nearby.PerformClick();
                        for(int i=0;i<80&&!graph.Enabled;i++)await Task.Delay(25);
                        graph.PerformClick();
                        Check(rows.SelectedIndex==0&&rows.SelectedItem.Equals(launch.Clock)&&navigated==launch&&reportButton.Enabled,"back from another app restores the originating event and graph");
                        nearby.PerformClick();rows.SelectedItem=other.Clock;
                        nearby.PerformClick();
                        rows.SelectedIndex=-1;rows.ContextMenuStrip.Show(rows,Point.Empty);
                        Check(!rows.ContextMenuStrip.Visible,"empty selection has no menu");
                        await Task.Delay(200);
                        Check(!graph.Enabled&&!reportButton.Enabled&&!nearby.Enabled,"clearing selection invalidates outstanding event actions");
                        using(var dashboard=new Dashboard(db,1,()=>{},()=>{},()=>{})){
                            var table=dashboard.Controls.OfType<DataGridView>().Single();
                            dashboard.Navigate(new Signal{Time=start-15,Subject="Test",Type="Падения"});
                            for(int i=0;i<80&&table.RowCount==0;i++)await Task.Delay(25);
                            Check(table.RowCount==1&&dashboard.Controls.OfType<Label>().Any(x=>x.Text.Contains("Событие")&&x.Text.Contains("Замер ПК")),"15 second edge shows distinct event and sample times");
                            dashboard.Navigate(new Signal{Time=start-70,Subject="Test",Type="Падения"});
                            for(int i=0;i<80&&!dashboard.Controls.OfType<Label>().Any(x=>x.Text.Contains("±15"));i++)await Task.Delay(25);
                            Check(table.RowCount==0&&dashboard.Controls.OfType<Label>().Any(x=>x.Text.Contains("±15")),"no stale table or auto-jump across a 70 second gap");
                        }
                        groups.SelectedItem=other.Subject;
                        info.PerformClick();
                        Check(browsed==ProcessMenu.SearchUrl(other),"changing groups changes the search target");
                        w.Controls.OfType<TextBox>().Single().Text="no such group";
                        Check(!info.Visible,"info hidden when a filter leaves no selection");
                    }catch(Exception error){Console.WriteLine(error);Environment.ExitCode=1;}
                    finally{w.Close();}
                };
                Application.Run(w);
            }
            return Environment.ExitCode;
        }
    }
}

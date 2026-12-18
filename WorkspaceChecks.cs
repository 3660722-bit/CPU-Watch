using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace CpuWatch {
    static class WorkspaceChecks {
        static readonly BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
        static T Get<T>(object value,string key){return (T)value.GetType().GetField(key,Private).GetValue(value);}
        static void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
        static void AutoColumns(DataGridView table,string name){
            Check(!table.AllowUserToResizeColumns&&table.ColumnHeadersHeightSizeMode==DataGridViewColumnHeadersHeightSizeMode.DisableResizing&&
                table.Columns.Cast<DataGridViewColumn>().All(c=>c.Resizable==DataGridViewTriState.False),name+" fixed dividers");
            Check(table.Columns.GetColumnsWidth(DataGridViewElementStates.Visible)<=table.ClientSize.Width&&
                !table.Controls.OfType<HScrollBar>().Any(b=>b.Visible),name+" auto width fits");
        }
        static void Pump(int ms){
            var until=DateTime.UtcNow.AddMilliseconds(ms);
            do{Application.DoEvents();Thread.Sleep(10);}while(DateTime.UtcNow<until);
        }
        static void Wait(Func<bool> condition,string name){
            var until=DateTime.UtcNow.AddSeconds(15);
            do{Pump(30);}while(!condition()&&DateTime.UtcNow<until);
            Check(condition(),name);
        }
        static void Verify(Control c){
            if(!c.Visible)return;
            if(Lang.Code!="ru"&&System.Text.RegularExpressions.Regex.IsMatch(c.Text,"[а-яА-ЯёЁ]"))throw new Exception("translation "+c.Text);
            foreach(Control child in c.Controls)Verify(child);
        }
        static void Snap(Control control,string name){
            Pump(130);Verify(control);
            using(var bmp=new Bitmap(control.Width,control.Height)){
                control.DrawToBitmap(bmp,control.ClientRectangle);
                bmp.Save(Path.Combine("release","desk-"+Lang.Code+"-"+name+".png"),System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        static Signal Crash(long time,int record){
            return new Signal{Type=Lang.T("Падения","Crashes"),Subject="SampleStudio.exe",Time=time,Record=record,
                Source="Application Error",Id=1000,Note="Sample.dll",Pid=701};
        }
        static Evidence Events(long now,Archive db){
            var data=new Evidence{From=now-86399,To=now};
            for(int n=0;n<8;n++)data.All.Add(new Signal{Type=Lang.T("Службы","Services"),Subject="Demo Service",Time=now-10*n,Source="System",Id=7034,Note="Service"});
            for(int n=1;n<=4;n++)data.All.Add(Crash(now-60+n*10,n));
            data.All.Add(new Signal{Id=1002,Time=now-10,Subject="Demo.exe",Source="Application Hang",Type=Lang.T("Зависания","Hangs"),Note="Test hang"});
            var scan=new ActivityReview(data.From,data.To,CancellationToken.None);
            var old=new Entry{Name="SampleWorker",Pid=45441,Born=Frame.Epoch.AddSeconds(now-2600).ToFileTimeUtc(),First=now-2410,Last=now-1810};
            var next=new Entry{Name=old.Name,Pid=41567,Born=Frame.Epoch.AddSeconds(now-1800).ToFileTimeUtc(),First=now-1800,Last=now};
            for(int i=-61;i<=180;i++){
                var row=i<0?old:next;
                scan.Observe(new Entry{First=now-1800+i*10,Pid=row.Pid,Born=row.Born,Name=row.Name,
                    V=new long[]{i<0?6000:90,0,0,0,0,0,i>0&&i%6==1?400000:0,0,0,i<0?60000+i*40:500+i*41}});
            }
            scan.Analyze(db,new System.Collections.Generic.List<Instance>{old,next},data);
            data.Group();return data;
        }
        [STAThread] public static int Main(string[] args){
            try{
                Program.SetProcessDPIAware();Lang.Init(args);Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                var dir=Path.Combine(Path.GetTempPath(),"CpuWatch-desk-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset))
                using(var app=new Watch(wake,true,dir)){
                    var root=Get<Form>(app,"form");
                    var preferences=Get<AlertRules>(app,"rules");
                    Check(preferences.WindowsMode==AlertRules.Quiet,"quiet by default");
                    preferences.Configure("n:windows",1);
                    root.ShowInTaskbar=false;root.Opacity=0;root.StartPosition=FormStartPosition.Manual;
                    root.Location=new Point(-22000,-22000);
                    var db=Get<Archive>(app,"archive");
                    long now=Frame.Unix(DateTime.UtcNow),born=Frame.Epoch.AddSeconds(now-500).ToFileTimeUtc();
                    Frame f=null;Entry item=null;
                    var self=System.Diagnostics.Process.GetCurrentProcess();
                    for(int i=0;i<36;i++){
                        f=new Frame{T=now-350+i*10};
                        f.V=new long[]{1100+18*i,240,10240000,2400000,24100,234500,125000,12345,8200000,400000};
                        for(int j=0;j<20;j++){
                            var obj=new Entry{Name="Example"+j,Pid=2200+j,Born=born+j,First=f.T,Last=f.T,V=f.V.Select(v=>v/(j+1)).ToArray()};
                            if(j<4){obj.Name="chrome";obj.V[0]=270+j;obj.V[1]=420-j;}
                            if(j>=4&&j<9)obj.Name="svchost";
                            if(j>=9&&j<12)obj.Name="conhost";
                            if(j==12)obj.Name="SampleStudio";
                            if(j==13){obj.Pid=self.Id;obj.Name=self.ProcessName;obj.Born=self.StartTime.ToFileTimeUtc();obj.V[0]=540;}
                            if(j>0)obj.Parent=new Creator{Pid=2200,Born=born,Name="chrome"};
                            f.Rows.Add(obj);
                        }
                        var entry=new Entry{Pid=701,Name="SampleStudio",Born=i<34?born:born+4600000000L,First=f.T,Last=f.T};
                        entry.V[0]=77;entry.V[9]=600+i*123;f.Rows.Add(entry);
                        if(i==33)item=entry;
                        db.Save(f);
                    }
                    Exception failure=null;
                    Control.CheckForIllegalCrossThreadCalls=true;
                    root.BeginInvoke(new Action(()=>{
                    try{
                    app.Show();Pump(40);
                    var mini=Get<CompactView>(app,"compact");
                    var desk=Get<WorkspaceView>(app,"workspace");
                    var dash=Get<Dashboard>(app,"dashboard");
                    var frequency=Get<Sampling>(app,"sampling");
                    Check(frequency.Seconds==2&&mini.sampleMode.Right<Get<Pulse>(mini,"cpu").Left,"visible auto and header spacing");
                    using(var choices=new ContextMenuStrip()){
                        frequency.Fill(choices);
                        choices.Items[0].PerformClick();
                        Check(frequency.Seconds==10&&mini.sampleMode.Text==desk.sampleMode.Text,"eco from menu in both views");
                    }
                    frequency.Select(SamplingMode.Auto);
                    root.Hide();Pump(20);
                    Check(frequency.Seconds==10,"hidden auto interval");
                    app.Show();Pump(20);
                    Check(frequency.Seconds==2,"restored auto interval");
                    var demoLoad=new Random(238);
                    for(int k=60;k>=1;k--){
                        var slot=mini.Trends.Append(now-k*2);
                        foreach(var p in f.Rows){
                            double phase=(k+p.Pid%100)*0.16;
                            long cpu=(long)(p.V[0]*(0.25+0.75*Math.Pow(Math.Sin(phase),4)+demoLoad.NextDouble()*0.5));
                            long gpu=(long)(p.V[1]*(0.15+Math.Abs(Math.Cos(phase*0.57))+demoLoad.NextDouble()*0.3));
                            slot.Put(p.Pid,p.Born,new long[]{cpu,gpu});
                        }
                    }
                    mini.UpdateFrame(f,new Snapshot(),"");
                    Check(mini.Trends==dash.Trends&&mini.Trends.Count==61,"CPU and GPU background history shared by both views");
                    Check(mini.Controls["language"].Visible,"compact flag");
                    var toggle=(Button)mini.Controls["autoBalance"];
                    Check(!mini.Planner.Automatic&&mini.Controls["optimize"].Right<toggle.Left&&toggle.Right<Get<Button>(mini,"alerts").Left,"compact optimization and Auto");
                    toggle.PerformClick();
                    Check(new BalancePlanner(dir,null).Automatic&&mini.Planner.Interval>0&&!mini.Planner.Live.Any(),"schedule opt-in persists without immediate action");
                    toggle.PerformClick();
                    Check(!new BalancePlanner(dir,null).Automatic,"compact opt-out persists");
                    var compactGrid=Get<DataGridView>(mini,"list");
                    AutoColumns(compactGrid,"compact");
                    var tree=Get<ProcessRows>(mini,"tree");
                    var chrome=Get<System.Collections.Generic.List<Entry>>(mini,"rows").OfType<ProcessGroup>().Single(x=>x.Name=="chrome");
                    Check(chrome.Children.Count==4&&chrome.V[0]==1086&&chrome.V[1]==420,"group CPU sum and GPU engine peak");
                    int folded=compactGrid.RowCount;
                    tree.Toggle(chrome);mini.UpdateFrame(f,new Snapshot(),"");
                    Check(compactGrid.RowCount==folded+4&&Get<System.Collections.Generic.List<Entry>>(mini,"rows").OfType<ProcessGroup>().Single(x=>x.Name=="chrome").Open,"group remains expanded across samples");
                    Check(ProcessRows.Parent(f.Rows[1]).Contains("chrome")&&db.At(now).Rows.Any(x=>x.Parent!=null&&x.Parent.Name=="chrome"),"parent in live data and history");
                    Pump(340);
                    var cache=Get<ProcessIcons>(tree,"icons");
                    Wait(()=>Get<System.Collections.Generic.Dictionary<string,Bitmap>>(cache,"byRun").Values.Any(x=>x!=null),"real app icon from verified process");
                    using(var choices=new ContextMenuStrip()){
                        var changed="";Lang.Choices(choices.Items,c=>changed=c);
                        var items=choices.Items.OfType<ToolStripMenuItem>().Where(x=>x.Enabled).ToArray();
                        Check(items.Length==3&&items.All(x=>x.Image!=null)&&items.Count(x=>x.Checked)==1,"three language flags and one selection");
                        items.First(x=>!x.Checked).PerformClick();
                        Check(changed!=""&&changed!=Lang.Code,"language menu routes selection");
                    }
                    Snap(mini,"compact");
                    mini.Controls.OfType<Button>().Single(b=>b.Text==TaskActions.Title).PerformClick();
                    Pump(130);
                    var tasks=desk.Inspector as TaskCenter;
                    Check(tasks!=null&&tasks.Visible,"open task center from compact");
                    tasks.UpdatePlots(f);
                    Wait(()=>Get<Timeline[]>(tasks,"plots")[0].To-Get<Timeline[]>(tasks,"plots")[0].From==300,"five minute performance range");
                    Check(Get<Timeline[]>(tasks,"plots").Length==6,"six performance charts");
                    Snap(tasks,"tasks");
                    var prevFrame=Get<Frame>(app,"last");
                    typeof(Watch).GetField("last",Private).SetValue(app,f);
                    tasks.SelectPage(3);
                    var io=Get<IoView>(tasks,"io");var ioGrid=Get<DataGridView>(io,"grid");
                    Wait(()=>ioGrid.RowCount==f.Rows.Count,"I/O page live process count");
                    AutoColumns(ioGrid,"disk and network");
                    var netButton=Get<Button>(io,"capture");
#if STORE
                    Check(!netButton.Visible,"no elevated traffic control in Store");
#else
                    Check(netButton.Visible&&Get<Label>(io,"info").Right<netButton.Left,"traffic action accessible on first visit");
#endif
                    Check(!Get<Button[]>(tasks,"tabs")[3].Text.Contains("&&"),"unescaped network tab");
                    var ioFilter=Get<TextBox>(io,"filter");
                    ioFilter.Text="SampleStudio";Check(ioGrid.RowCount==2,"I/O name filter");
                    ioFilter.Text="";Check(ioGrid.RowCount==f.Rows.Count,"I/O clear filter");
                    Check(Get<ComboBox[]>(io,"outputs").All(b=>b.Items.Count>=1),"device selectors ready");
                    Pump(1100);tasks.UpdatePlots(f);
                    Wait(()=>Get<System.Collections.Generic.List<IoSample>>(io,"samples").Count>=2,"I/O second sample");
                    Snap(tasks,"io");
                    tasks.SelectPage(0);Check(ioGrid.RowCount==0&&!io.Visible&&Get<System.Collections.Generic.List<IoSample>>(io,"samples").Count==0,"leaving I/O stops and clears samples");
                    tasks.SelectPage(3);tasks.SelectPage(0);Pump(200);
                    Check(ioGrid.RowCount==0,"late I/O result ignored");
                    typeof(Watch).GetField("last",Private).SetValue(app,prevFrame);
                    tasks.SelectPage(1);
                    Wait(()=>Get<Button>(tasks,"refresh").Enabled,"startup query complete");
                    var taskGrid=Get<DataGridView>(tasks,"grid");
                    Check(taskGrid.Columns.Count==4,"startup columns");
                    Get<TextBox>(tasks,"search").Text="NoSuchApplicationForTest";
                    Check(taskGrid.RowCount==0,"startup filter");
                    tasks.SelectPage(2);
                    Wait(()=>Get<Button>(tasks,"refresh").Enabled,"service query complete");
                    Check(taskGrid.Columns.Count==5&&taskGrid.Rows.Count>0,"service table");
                    AutoColumns(taskGrid,"services");
                    desk.Back();Pump(35);Check(mini.Visible&&desk.Inspector==null,"back to compact");
                    desk.ToHistory();
                    dash.Controls.OfType<Button>().Single(b=>b.Text==TaskActions.Title).PerformClick();
                    Pump(50);Check(desk.Inspector is TaskCenter,"open task center from monitoring");
                    desk.Back();Pump(35);Check(desk.ShowHistory,"return to monitoring");
                    var center=desk.Diagnostics();center.SampleEvidence=()=>Events(now,db);
                    Wait(()=>center.Loaded,"diagnostics embedded");
                    var filter=Get<ComboBox>(center,"types");
                    filter.SelectedItem=ActivityReview.Restarts;Pump(50);
                    Check(center.Selection!=null&&center.Selection.Metric==9&&Get<Timeline>(center,"curve").BreakAt==now-1800,"restart comparison and chart boundary");
                    Snap(desk,"restart");
                    filter.SelectedItem=ActivityReview.Cycles;Pump(50);
                    Check(center.Selection!=null&&center.Selection.Metric==6&&Get<Timeline>(center,"curve").BreakAt==0,"switch to cycles clears chart boundary");
                    Snap(desk,"cycles");
                    filter.SelectedIndex=0;
                    Get<TextBox>(center,"search").Text="Demo";
                    desk.ToHistory();
                    var target=new Signal{Subject=item.Name,Type=Lang.T("Рост ресурсов","Resource growth"),Time=item.Last,Run=item,Pid=item.Pid,Metric=9};
                    var tray=Get<NotifyIcon>(app,"tray");
                    var enqueue=typeof(Watch).GetMethod("Notify",Private);
                    enqueue.Invoke(app,new object[]{target,AlertRules.Key(target.Subject),1,"Alert",target.Subject});
                    var warnings=Get<Warnings>(app,"warnings");
                    for(int n=1;n<=3;n++)warnings.Receive(Crash(now-60+n*10,n));
                    Pump(50);
                    var click=typeof(NotifyIcon).GetMethod("OnBalloonTipClicked",Private);
                    click.Invoke(tray,null);
                    Wait(()=>Get<Frame>(dash,"pinned")!=null,"balloon opens archived sample");
                    Check(desk.Visible&&desk.Current==0&&Get<Instance>(dash,"process").Key==item.Key&&Get<int>(dash,"metric")==9,"exact historical lifetime and metric after PID reuse");
                    var grid=Get<DataGridView>(dash,"grid");
                    Check(grid.SelectedRows.Count==1&&(int)grid.SelectedRows[0].Cells[1].Value==701,"target row selected");
                    var marks=new System.Collections.Generic.Dictionary<int,Incident>();
                    marks[701]=new Incident(new[]{Crash(now,5)});
                    marks[2200]=new Incident(new[]{new Signal{Subject="chrome",Time=now,Type=Lang.T("Зависания","Hangs")}});
                    dash.UpdateFrame(f,new Snapshot(),"","",marks);
                    var selectedRow=grid.SelectedRows[0];
                    Check((string)selectedRow.Cells["State"].Value==Lang.T("Архив","Archived")&&
                        (string)selectedRow.Cells["Priority"].Value=="","no live alert on reused historical PID");
                    var allRows=Get<System.Collections.Generic.List<Instance>>(dash,"shown");
                    int family=allRows.FindIndex(x=>x is ProcessGroup&&x.Name=="chrome");
                    Check(grid.Columns["Priority"].DisplayIndex==0&&(string)grid["Priority",family].Value=="!"&&
                        (string)grid["State",family].Value==Lang.T("Запущен","Running"),"live priority carried by family");
                    Action clickPriority=()=>typeof(DataGridView).GetMethod("OnColumnHeaderMouseClick",Private)
                        .Invoke(grid,new object[]{new DataGridViewCellMouseEventArgs(grid.Columns["Priority"].Index,-1,4,4,new MouseEventArgs(MouseButtons.Left,1,4,4,0))});
                    clickPriority();Check((string)grid["Priority",0].Value=="!","detailed priority descending");
                    clickPriority();Check((string)grid["Priority",0].Value=="","detailed priority ascending");
                    clickPriority();Check(Get<int>(dash,"sort")==-3,"load order restored after priority sort");
                    Check(!Get<Button>(dash,"anomalies").Visible,"one anomalies entry in full view");
                    Check(desk.Controls["language"].Visible,"workspace flag");
                    Snap(desk,"history");
                    AutoColumns(grid,"history");
                    Wait(()=>{
                        var current=Get<object>(app,"activeNotice");
                        return current!=null&&(Signal)current.GetType().GetField("Target").GetValue(current)!=target;
                    },"queued balloon");
                    click.Invoke(tray,null);
                    Wait(()=>desk.Current==1&&center.Loaded&&Get<Signal>(center,"point")!=null&&Get<Signal>(center,"point").Record==3,"second balloon selects original record even with active filter");
                    Check(Get<TextBox>(center,"search").Text=="SampleStudio.exe","failed process found by name");
                    Check(Get<Incident>(center,"group").Items.Count==4,"no duplicate alert after reload");
                    Snap(desk,"diagnostics");
                    center.FocusAlert(Crash(now-230,99));
                    Wait(()=>center.Loaded&&Get<Signal>(center,"point").Record==99,"rotated event visible from notification");
                    desk.Process(db,item);
                    Wait(()=>desk.Inspector is HandleReview,"shared process card");
                    Check(desk.Inspector.Visible&&desk.Inspector.Parent.Parent.Controls.GetChildIndex(desk.Inspector.Parent)==0,"process panel in front");
                    Snap(desk.Inspector,"process");
                    desk.Back();Check(desk.Inspector==null&&center.Visible&&center.Enabled,"back to selected event");
                    desk.Back();Check(Get<TextBox>(center,"search").Text=="Demo","previous search restored after alert");
                    desk.ToHardware(true);Snap(desk,"balance");
                    AutoColumns(Get<DataGridView>(Get<Control[]>(desk,"pages")[3],"list"),"balance");
                    desk.ToHardware(false);Pump(50);
                    Check(desk.Current==2,"hardware page");
                    var tabs=Get<Button[]>(desk,"tabs");
                    Check(tabs.Length==4&&tabs.All(b=>b.Visible),"four fixed tabs");
                    var bounds=tabs.Select(b=>b.Bounds).ToArray();
                    desk.MarkAlert(999);
                    int original=desk.Width;
                    foreach(int width in new[]{desk.MinimumSize.Width,original,original+400}){
                        desk.Width=width;Pump(20);
                        Check(tabs.Zip(tabs.Skip(1),(a,b)=>a.Right<b.Left).All(x=>x)&&tabs.All(b=>b.Visible&&
                            TextRenderer.MeasureText(b.Text,b.Font).Width+3<=b.Width)&&tabs.Last().Right<Get<Button>(desk,"back").Left,"tab labels fit "+width);
                    }
                    desk.Width=original;
                    typeof(Watch).GetField("last",Private).SetValue(app,f);
                    typeof(Watch).GetField("recent",Private).SetValue(app,new Snapshot());
                    foreach(int tab in new[]{0,2,3,1,0}){
                        tabs[tab].PerformClick();Pump(70);
                        Check(desk.ActiveTab==tab&&tabs.All(b=>b.Visible)&&tabs.Select(b=>b.Bounds).SequenceEqual(bounds),"fixed navigation "+tab);
                        if(tab==3){
                            var options=(NotificationPage)Get<Control[]>(desk,"pages")[4];
                            var modesUi=Get<ComboBox[]>(options,"modes");
                            var limitsUi=Get<ComboBox[]>(options,"limits");
                            Check(modesUi.Length==9&&limitsUi[8].SelectedItem.ToString().StartsWith("120")&&modesUi[1].SelectedIndex==2&&limitsUi[1].Text=="2000","notification defaults");
                            var commit=typeof(ComboBox).GetMethod("OnSelectionChangeCommitted",Private);
                            modesUi[1].SelectedIndex=1;commit.Invoke(modesUi[1],new object[]{EventArgs.Empty});
                            Check(new AlertRules(dir).Mode(AlertKind.Handles)==1,"app-only setting persisted");
                            limitsUi[1].SelectedIndex=3;commit.Invoke(limitsUi[1],new object[]{EventArgs.Empty});
                            Check(new AlertRules(dir).GrowthLimit(9)==1000,"threshold saved");
                            var windows=Get<ComboBox>(options,"master");
                            windows.SelectedIndex=0;commit.Invoke(windows,new object[]{EventArgs.Empty});
                            Check(!new AlertRules(dir).WindowsEnabled,"master Windows switch saved");
                            windows.SelectedIndex=AlertRules.Quiet;commit.Invoke(windows,new object[]{EventArgs.Empty});
                            Check(new AlertRules(dir).WindowsMode==AlertRules.Quiet,"quiet mode restored");
                            var initial=desk.Size;
                            desk.Size=desk.MinimumSize;Pump(30);
                            Check(options.Controls.Cast<Control>().All(c=>c.Bottom<=options.Height&&c.Right<=options.Width),"notification layout fits");
                            desk.Size=initial;Pump(30);
                            desk.Rules.Configure("n:mode1",2);desk.Rules.Configure("n:limit1",2000);
                            Snap(desk,"notifications");
                        }
                        if(tab==2){
                            Get<Button>(desk,"optimization").PerformClick();Check(desk.Current==3&&desk.ActiveTab==2,"hardware optimization");
                            Get<Button>(desk,"hardware").PerformClick();Check(desk.Current==2,"hardware overview");
                        }
                        if(tab==1){
                            Wait(()=>center.Loaded,"diagnostics ready");
                            var hang=center.Choices(true).First();
                            center.Review(hang);
                            Wait(()=>desk.Inspector is FreezeWindow,"review selected hang");
                            var review=(FreezeWindow)desk.Inspector;
                            Wait(()=>review.Ready,"freeze results ready");
                            var events=Get<ProcessGrid>(review,"lines");
                            var cards=Get<Panel[]>(review,"plots").Select(p=>p.Parent).ToArray();
                            var finding=Get<Label>(review,"finding");
                            var graph=Get<Button>(review,"graph");
                            var before=desk.Size;
                            int listHeight=events.Height;
                            foreach(var size in new[]{before,new Size(before.Width+380,before.Height+205),desk.MinimumSize,before}){
                                desk.Size=size;Pump(40);
                                var host=(Panel)review.Parent;
                                Check(review.Width==host.ClientSize.Width&&review.Height>=host.ClientSize.Height&&
                                    !host.HorizontalScroll.Visible&&host.BackColor==Style.Bg,"freeze fills drawer "+size);
                                Check(Math.Abs(finding.Right-events.Right)<=2&&Math.Abs(cards.Last().Right-events.Right)<=2&&
                                    cards.Max(c=>c.Width)-cards.Min(c=>c.Width)<=1&&Math.Abs(graph.Right-events.Right)<=2,
                                    "freeze cards and actions align "+size);
                                Check(events.Bottom<graph.Top&&graph.Bottom<=review.Height&&events.Height>0&&
                                    (size.Height<=before.Height||events.Height>listHeight),"freeze events use available height "+size);
                            }
                            Snap(desk,"freeze");
                            AutoColumns(events,"freeze");
                            desk.Back();Check(desk.Inspector==null&&desk.Current==1,"return to anomalies");
                            center.ReportFor(hang);Wait(()=>desk.Inspector is ReportWindow,"report for selected hang");
                            var report=(ReportWindow)desk.Inspector;
                            var back=(Button)report.Controls["reportBack"];
                            Check(back.Visible&&back.Text==Lang.T("← Назад","← Back"),"back button inside report");
                            Snap(desk,"report-preview");
                            report.ShowResponse("Test");desk.Back();
                            Check(desk.Inspector==report&&back.Visible,"answer back to preview");
                            back.PerformClick();Pump(40);
                            Check(desk.Inspector==null&&desk.Current==1,"back to selected diagnostics");
                        }
                    }
                    tabs[0].PerformClick();dash.UpdateFrame(f,new Snapshot(),"","",marks);
                    var filters=Get<Button[]>(dash,"resources");
                    var modes=Get<Button[]>(dash,"modes");
                    modes[1].PerformClick();Wait(()=>grid.RowCount>0,"statistics loaded");
                    Check(Get<Label>(dash,"detail").Text.Contains("Avg"),"statistics explains period");
                    filters[2].PerformClick();
                    Check(grid.Columns[4].Visible&&!grid.Columns[2].Visible&&Get<System.Collections.Generic.List<Instance>>(dash,"shown").All(r=>r.GpuMax>0),"GPU-only in range");
                    filters[1].PerformClick();
                    Check(grid.Columns[2].Visible&&!grid.Columns[4].Visible&&Get<System.Collections.Generic.List<Instance>>(dash,"shown").All(r=>r.CpuMax>0),"CPU-only in range");
                    filters[0].PerformClick();
                    Snap(desk,"stats");
                    modes[0].PerformClick();filters[2].PerformClick();
                    Check(grid.Columns[3].Visible&&!grid.Columns[2].Visible&&Get<System.Collections.Generic.List<Instance>>(dash,"shown").Cast<Entry>().All(r=>r.V[1]>0),"GPU-only in sample");
                    filters[0].PerformClick();
                    Check(grid.Columns[2].Visible&&grid.Columns[3].Visible,"combined sample");
                    var notify=typeof(Watch).GetMethod("MarkAlert",Private);
                    notify.Invoke(app,new object[]{AlertRules.Key(item.Name),1,target});
                    tabs[1].PerformClick();
                    Wait(()=>desk.ActiveTab==1&&center.Loaded&&Get<Signal>(center,"point")==target,"anomalies tab opens diagnostics for growth");
                    desk.ToHistory();desk.Back();
                    Console.WriteLine("PASS tabs and return");
                    var disk=new Signal{Type=Lang.T("Нагрузка","Load"),Subject=item.Name,Pid=item.Pid,Born=item.Born,Time=item.Last,Metric=6,Critical=true};
                    app.OpenAlert(disk,AlertRules.Key(item.Name));
                    Wait(()=>Get<Frame>(dash,"pinned")!=null,"critical disk sample selected");
                    Check(Get<Instance>(dash,"process").Key==item.Key&&Get<int>(dash,"metric")==6&&Get<int>(dash,"span")==2&&
                        Get<Label>(dash,"detail").Text.Contains("Write"),"disk alert opens correct run and identifies mixed I/O chart");
                    var pressure=new Signal{Type=Lang.T("Рост ресурсов","Resource growth"),Subject=item.Name,Pid=item.Pid,Born=item.Born,Time=item.Last,Metric=8,Critical=true};
                    app.OpenAlert(pressure,AlertRules.Key(item.Name));
                    Wait(()=>Get<Frame>(dash,"pinned")!=null&&Get<Label>(dash,"detail").Text.Contains("Commit"),"commit alert distinguishes archived resident memory");
                    }catch(Exception ex){failure=ex;}
                    finally{app.ExitThread();}
                    }));
                    Application.Run(app);
                    if(failure!=null)throw failure;
                }
                return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}

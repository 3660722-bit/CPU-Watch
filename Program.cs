using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Globalization;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly:System.Reflection.AssemblyTitle("CPU Watch")]
[assembly:System.Reflection.AssemblyVersion("2.4.8.0")]
namespace CpuWatch {
    internal static class Program {
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
        [STAThread] static void Main(string[] args) {
            Lang.Init(args);
#if !STORE
            if(args.Length==2&&args[0]=="--core-activity"){CoreSample.Collect(args[1]);return;}
            if(args.Length>0&&args[0]=="--handle-service"){Environment.ExitCode=ProcessControl.ServiceRequest(args);return;}
            if(args.Length==2&&args[0]=="--temperature"){ThermalButton.Collect(args[1]);return;}
            if(args.Length==2&&args[0]=="--events"){Lifecycle.Collect(args[1]);return;}
            if(args.Length==2&&args[0]=="--live-traffic"){NetworkMeasure.CollectLive(args[1]);return;}
            if(args.Length==2&&args[0]=="--traffic"){NetworkMeasure.Collect(args[1]);return;}
#endif
            SetProcessDPIAware();
            using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\CpuWatch.Open.v1"))
            using(var diagnose=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\CpuWatch.Diagnostics.v1"))
            using(var hardware=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\CpuWatch.Balance.v1"))
            using(var owner=new Mutex(false,@"Local\CpuWatch.Monitor.v1")){
                bool acquired;
                try{acquired=owner.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
                if(!acquired){
                    (args.Contains("--diagnose")?diagnose:args.Contains("--balance")?hardware:wake).Set();
                    return;
                }
                try{
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using(var app=new Watch(wake,args.Contains("--tray"),null,diagnose,hardware)){
                    if(args.Contains("--diagnose"))app.Diagnose();
                    if(args.Contains("--balance"))app.OpenBalance();
                    try{Application.Run(app);}finally{app.RestoreHints();}
                }
                }finally{owner.ReleaseMutex();}
            }
            if(Restart)Process.Start(Application.ExecutablePath);
        }
        internal static bool Restart;
    }

    internal sealed class Watch:ApplicationContext {
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        static readonly Color Bg=Color.FromArgb(14,21,34), Panel=Color.FromArgb(23,35,52), Ink=Color.FromArgb(221,234,247), Muted=Color.FromArgb(156,177,199), Mint=Color.FromArgb(99,238,209), Warn=Color.FromArgb(255,184,98);
        const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CpuWatch");
        readonly Detector monitor;
        readonly AlertRules rules;
        readonly Form form=new Form();
        readonly NotifyIcon tray=new NotifyIcon();
        readonly Icon normal=MakeIcon(Mint),hot=MakeIcon(Warn);
        readonly DelayDetector delays=new DelayDetector();
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=Detector.Period*1000};
        readonly MonitorData input=new MonitorData();
        readonly Sampling sampling;
        bool game,testing;
        void Schedule(){
            if(exiting)return;
            int seconds=sampling.Update(form.Visible&&form.WindowState!=FormWindowState.Minimized,game,Frame.Unix(DateTime.UtcNow));
            if(!testing&&timer.Interval!=seconds*1000)timer.Interval=seconds*1000;
            if(compact!=null)sampling.Paint(compact.sampleMode);
            if(workspace!=null)sampling.Paint(workspace.sampleMode);
        }
        readonly CoreReader coreSamples=new CoreReader();
        Dashboard dashboard;
        CompactView compact;
        readonly Dictionary<string,Notice> pending=new Dictionary<string,Notice>(StringComparer.OrdinalIgnoreCase);
        void MarkAlert(string key,int factor,Signal target){
            sampling.Alert(Frame.Unix(DateTime.UtcNow));Schedule();
            pending[key??""]=new Notice{Key=key,Factor=factor,Target=target};
            SyncAlertButtons();
        }
        void SyncAlertButtons(){
            if(compact!=null)compact.MarkAlert(pending.Count>0);
            if(dashboard!=null)dashboard.MarkAlert(pending.Count>0);
            if(workspace!=null)workspace.MarkAlert(pending.Count);
        }
        void RulesChanged(){
            foreach(string key in pending.Keys.Where(k=>rules.Setting(k)!=pending[k].Factor||!rules.Enabled(pending[k].Target)).ToList())pending.Remove(key);
            int n=notices.Count;
            while(n-->0){var item=notices.Dequeue();if(rules.Popup(item.Target))notices.Enqueue(item);}
            SyncAlertButtons();
            if(!busy&&!unavailable&&recent!=null&&recent.Total>=0)UpdateAlerts(last,recent);
        }
        readonly Panel host;
        readonly WindowMemory memory;
        readonly float dpi;
        Frame last;
        Snapshot recent;
        string lastError="",lastHint="";
        bool unavailable;
        bool detailed, switching;
        FormWindowState lastState=FormWindowState.Normal;
        EventSource events;
        readonly Warnings warnings;
        readonly CriticalAlerts critical;
        Archive archive;
        readonly SmartRestart smartRestart;
        readonly ToolStripMenuItem auto=new ToolStripMenuItem(Lang.T("Запускать при входе в Windows","Start when I sign in to Windows"));
        readonly List<RegisteredWaitHandle> listeners=new List<RegisteredWaitHandle>();
        WorkspaceView workspace;
        bool exiting,busy;
        DateTime lastFailure;
        static Icon MakeIcon(Color c){
            using(var b=new Bitmap(32,32))using(var g=Graphics.FromImage(b))using(var brush=new SolidBrush(c)){
                g.Clear(Bg);
                int[] heights={8,18,12,24,16};
                for(int i=0;i<heights.Length;i++)g.FillRectangle(brush,2+i*6,28-heights[i],4,heights[i]);
                var h=b.GetHicon(); try{using(var tmp=Icon.FromHandle(h))return (Icon)tmp.Clone();}finally{DestroyIcon(h);}
            }
        }
        Center center;
        readonly BalancePlanner planner;
        public void RestoreHints(){planner.Shutdown();}
        void ChangeLanguage(string code){
            if(code==Lang.Code||!ReadyToExit())return;
            try{Lang.Save(code);Program.Restart=true;ExitThread();}
            catch(Exception ex){MessageBox.Show(form,ex.Message,"CPU Watch");}
        }
        bool ReadyToExit(){
            return planner.Shutdown()||MessageBox.Show(form,
                Lang.T("Не удалось отменить все предпочтения ядер. При выходе они могут остаться до завершения потоков. Всё равно выйти?",
                    "Some core preferences could not be restored and may remain until the threads exit. Exit anyway?"),
                "CPU Watch",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        }
        public void OpenBalance(){
            Show();workspace.ToHardware(true);
        }
        void ShowLatestAlert(){
            var notice=pending.Values.OrderByDescending(x=>x.Target.Time).FirstOrDefault();
            if(notice==null){Diagnose();return;}
            Show();
            center=workspace.Diagnostics();
            if(center!=null)center.FocusAlert(notice.Target,()=>ReadNotice(notice.Key,notice.Target));
        }
        public void Diagnose(){
            Show();
            var opened=workspace.Diagnostics();
            if(opened==null)return;
            center=opened;
            if(center.Loaded)center.RefreshEvents();
        }
        // NotifyIcon only tells us that a balloon was clicked, not which one.
        // Keep a single active target until the shell reports a click or a dismissal.
        sealed class Notice {
            public Signal Target;
            public string Key,Title,Message;
            public int Factor;
        }
        readonly Queue<Notice> notices=new Queue<Notice>();
        readonly System.Windows.Forms.Timer advance=new System.Windows.Forms.Timer();
        Notice activeNotice,lastNotice;
        void Notify(Signal target,string key,int factor,string title,string message){
            if(!rules.Popup(target))return;
            if(notices.Count>=12)notices.Dequeue();
            notices.Enqueue(new Notice{Target=target,Key=key,Factor=factor,Title=title,Message=message});
            if(activeNotice==null)NextNotice();
        }
        void NextNotice(){
            advance.Stop();activeNotice=null;
            while(!exiting&&notices.Count>0){
                var next=notices.Dequeue();
                if(rules.Setting(next.Key)!=next.Factor||!rules.Popup(next.Target))continue;
                activeNotice=lastNotice=next;
                // Windows can suppress balloons without delivering the close callback.
                advance.Interval=120000;advance.Start();
                if(tray.Visible)tray.ShowBalloonTip(10000,next.Title,next.Message,ToolTipIcon.Warning);
                break;
            }
        }
        void NoticeClosed(){
            if(exiting||activeNotice==null)return;
            advance.Stop();advance.Interval=750;advance.Start();
        }
        void NoticeClicked(){
            var notice=activeNotice??lastNotice;
            if(exiting||notice==null)return;
            NoticeClosed();
            OpenAlert(notice.Target,notice.Key);lastNotice=null;
        }
        internal void OpenAlert(Signal target,string key){
            Show();
            if(target.MeasuredRun!=null&&target.MeasuredRun.Born>0)
                workspace.ToHistory(target);
            else{
                center=workspace.Diagnostics();
                if(center==null)return;
                center.FocusAlert(target,()=>ReadNotice(key,target));
                return;
            }
            ReadNotice(key,target);
        }
        void ReadNotice(string key,Signal target){
            Notice current;
            if(pending.TryGetValue(key??"",out current)&&current.Target==target)pending.Remove(key??"");
            SyncAlertButtons();
        }
        void Listen(EventWaitHandle handle,Action action){
            if(handle==null)return;
            listeners.Add(ThreadPool.RegisterWaitForSingleObject(handle,(s,timeout)=>{
                try{if(!exiting)form.BeginInvoke(new Action(()=>{if(!exiting)action();}));}catch(InvalidOperationException){}
            },null,Timeout.Infinite,false));
        }
        public Watch(EventWaitHandle wake,bool hidden,string testFolder=null,EventWaitHandle diagnose=null,EventWaitHandle hardware=null) {
            if(testFolder!=null)folder=testFolder;
            testing=testFolder!=null;
            sampling=new Sampling(folder);
            sampling.Changed+=Schedule;
            form.VisibleChanged+=(s,e)=>Schedule();
            rules=new AlertRules(folder);
            monitor=new Detector(Environment.ProcessorCount,rules);
            rules.Changed+=RulesChanged;
            Ui.DarkFrame(form);form.SuspendLayout();
            form.AutoScaleMode=AutoScaleMode.None;
            form.Text=Lang.T("CPU Watch · История нагрузки","CPU Watch · Load history");form.Icon=normal;form.BackColor=Bg;
            form.StartPosition=FormStartPosition.CenterScreen;form.FormBorderStyle=FormBorderStyle.Sizable;form.MaximizeBox=true;
            using(var g=form.CreateGraphics())dpi=g.DpiX/96f;
            host=new MonitorPanel{Dock=DockStyle.Fill};
            memory=new WindowMemory(folder);
            form.Controls.Add(host);
            try{archive=new Archive(folder);}catch(Exception ex){
                archive=new Archive(folder,true);
                Log(Lang.T("Не удалось открыть историю · ","Could not open history · ")+ex.Message);
            }
            planner=new BalancePlanner(folder,archive,Log);
            if(testFolder==null)smartRestart=new SmartRestart(rules,folder,Log);
            form.FormClosing+=(s,e)=>{if(e.CloseReason==CloseReason.WindowsShutDown)planner.Shutdown();SaveWindow();if(!exiting&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}};
            form.Resize+=(s,e)=>{
                if(switching)return;
                if(form.WindowState==FormWindowState.Minimized)form.Hide();
                else if(form.WindowState!=lastState){lastState=form.WindowState;SaveWindow();}
            };
            form.ResumeLayout(true);
            var menu=new ContextMenuStrip();DarkMenu.Apply(menu);
            menu.Items.Add(Lang.T("Открыть CPU Watch","Open CPU Watch"),null,(s,e)=>Show());
            var modeMenu=new ToolStripMenuItem(Sampling.Title);
            DarkMenu.Apply(modeMenu.DropDown);sampling.Fill(modeMenu.DropDown);
            menu.Opening+=(s,e)=>sampling.Fill(modeMenu.DropDown);
            menu.Items.Add(modeMenu);
            menu.Items.Add(TaskActions.Title,null,(s,e)=>{Show();OpenTasks();});
            menu.Items.Add(TaskActions.NewTitle,null,(s,e)=>TaskActions.Launch(form));
            menu.Items.Add(Lang.T("Балансировка","Balancing"),null,(s,e)=>OpenBalance());
            var undoHints=menu.Items.Add(Lang.T("Отменить балансировку","Undo balancing"),null,(s,e)=>planner.Undo());
            menu.Opening+=(s,e)=>undoHints.Visible=planner.Live.Any()||planner.ManualCount>0;
            menu.Items.Add(Lang.T("Центр диагностики","Diagnostics"),null,(s,e)=>Diagnose());
            rules.AddToTray(menu);
            menu.Items.Add(Lang.T("Журнал","Log"),null,(s,e)=>OpenLog());
            menu.Items.Add(new ToolStripSeparator());
            var langMenu=new ToolStripMenuItem(Lang.T("Язык","Language"));
            DarkMenu.Apply(langMenu.DropDown);
            Lang.Choices(langMenu.DropDownItems,ChangeLanguage);
            menu.Items.Add(langMenu);
#if STORE
            menu.Items.Add(Lang.T("Автозагрузка Windows","Windows startup settings"),null,(s,e)=>Launch("ms-settings:startupapps",""));
#else
            menu.Items.Add(auto);auto.Click+=(s,e)=>ToggleStart();
            menu.Opening+=(s,e)=>{try{auto.Checked=Started();}catch{auto.Enabled=false;}};
#endif
            menu.Items.Add(Lang.T("Выход","Exit"),null,(s,e)=>{if(ReadyToExit())ExitThread();});
            tray.Icon=normal;tray.Text=Lang.T("CPU Watch · наблюдение","CPU Watch · Monitoring");tray.ContextMenuStrip=menu;
            tray.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left) Show();};tray.BalloonTipClicked+=(s,e)=>NoticeClicked();
            tray.BalloonTipClosed+=(s,e)=>NoticeClosed();
            advance.Tick+=(s,e)=>NextNotice();tray.Visible=testFolder==null;
            var handle=form.Handle;
            Action<string,string,int,Signal> report=(message,key,factor,target)=>{
                if(exiting)return;
                try{form.BeginInvoke(new Action(()=>{
                    if(exiting||rules.Setting(key)!=factor||!rules.Enabled(target))return;
                    MarkAlert(key,factor,target);
                    Log("[WATCH] "+(target.FamilyCode==null?message:target.WatchMessage()));
                    Notify(target,key,factor,Lang.T("CPU Watch · Проверьте диагностику","CPU Watch · Check Diagnostics"),message);
                }));}catch(InvalidOperationException){}
            };
            warnings=new Warnings(report,rules,archive);
            critical=new CriticalAlerts(rules,archive,monitor.Count,target=>{
                var key=AlertRules.Key(target);
                report(target.Subject+" · "+target.Note,key,rules.Setting(key),target);
            });
            if(testFolder==null)warnings.Subscribe(Log);
            Listen(wake,Show);Listen(diagnose,Diagnose);Listen(hardware,OpenBalance);
            if(testFolder==null){delays.Tick();timer.Tick+=(s,e)=>{if(delays.Tick())Log("[DELAY]");Poll();planner.Tick(DateTime.UtcNow);};timer.Start();}
            if(!hidden)Show();
            Schedule();
            if(testFolder==null)form.BeginInvoke(new Action(Poll));
        }
        void ReportProblem(string message){
            if(DateTime.Now-lastFailure>TimeSpan.FromMinutes(10)){
                Log(Lang.T("История · ","History · ")+message);lastFailure=DateTime.Now;
            }
        }
        void OpenTasks(){
            if(workspace.Inspector is TaskCenter)return;
            workspace.ShowDetail(new TaskCenter(archive,dpi,()=>last,p=>{
                workspace.ToHistory();
                dashboard.FocusProcess(p);
            }));
        }
        void EnsureViews(){
            if(dashboard!=null)return;
            dashboard=new Dashboard(archive,dpi,OpenLog,OpenTasks,Hide,rules);
            dashboard.Diagnose=ShowLatestAlert;dashboard.Balance=OpenBalance;dashboard.Planner=planner;
            compact=new CompactView(dpi,OpenLog,OpenTasks,Hide,rules,archive);
            dashboard.Trends=compact.Trends;
            compact.ChangeLanguage=ChangeLanguage;compact.Diagnose=ShowLatestAlert;compact.Balance=OpenBalance;compact.Planner=planner;
            workspace=new WorkspaceView(form,dashboard,dpi,()=>{
                var view=new Center(folder,archive,item=>workspace.ToHistory(item),rules:rules);
                view.Icon=normal;
                return view;
            },planner,()=>Switch(false),()=>{if(!detailed)Switch(true);});
            workspace.ChangeLanguage=ChangeLanguage;
            form.KeyDown+=(s,e)=>{
                if(e.KeyData==(Keys.Control|Keys.N)){
                    e.SuppressKeyPress=true;
                    TaskActions.Launch(form);
                }
            };
            sampling.Attach(compact.sampleMode);sampling.Attach(workspace.sampleMode);
            workspace.Rules=rules;
            workspace.OpenAnomalies=ShowLatestAlert;
            workspace.RefreshHistory=UpdateVisible;
            SyncAlertButtons();
            compact.Expand=p=>{Switch(true);workspace.ToHistory();if(p!=null)dashboard.FocusProcess(p);};
            compact.SetWindow(memory.CoreSeconds);
            compact.WindowChanged=seconds=>memory.CoreSeconds=seconds;
            compact.SetCores(memory.CoresOpen);
            compact.ToggleCores=()=>Switch(false,false,true);
            dashboard.Collapse=()=>Switch(false);
            form.VisibleChanged+=(s,e)=>compact.MonitorCores(form.Visible&&!detailed);
            Switch(memory.Detailed,true);
            host.ClientSizeChanged+=(s,e)=>Fit();
            form.ResizeEnd+=(s,e)=>SaveWindow();
            events=new EventSource(archive,dashboard.EventState);
            dashboard.EventToggle=()=>{if(archive!=null)events.Toggle();};
            dashboard.Error=ReportProblem;
        }
        void Fit(){
            if(form.WindowState==FormWindowState.Minimized||host.ClientSize.Width<1)return;
            Control active=detailed?(Control)workspace:compact;
            active.Size=new Size(Math.Max(active.MinimumSize.Width,host.ClientSize.Width),Math.Max(active.MinimumSize.Height,host.ClientSize.Height));
        }
        string ViewKey {get{return detailed?"full":compact.CoresOpen?"cores":"compact";}}
        void SaveWindow(){if(compact!=null&&!switching)memory.Save(form,ViewKey,dpi);}
        void Hide(){SaveWindow();form.Hide();}
        void Switch(bool full,bool initial=false,bool toggleCores=false){
            if(!initial){SaveWindow();if(detailed==full&&!toggleCores)return;}
            switching=true;
            try{
                var previous=form.Size;
                form.WindowState=FormWindowState.Normal;
                form.MaximumSize=Size.Empty;
                form.MaximizeBox=full;
                if(toggleCores){
                    compact.SetCores(!compact.CoresOpen);
                    memory.ShowCores(compact.CoresOpen);
                }
                bool map=!full&&compact.CoresOpen;
                detailed=full;
                var work=Screen.FromControl(form).WorkingArea;
                // Match the 804 px window at 106 DPI, including its resize frame.
                int frameWidth=form.Width-form.ClientSize.Width;
                int width=Math.Min(work.Width-12,full?(int)Math.Ceiling(Dashboard.PreferredWidth*dpi)+frameWidth:(int)Math.Round(728*dpi));
                form.MinimumSize=new Size(width,Math.Min(work.Height-12,(int)((full?642:map?546:362)*dpi)));
                if(!full)form.MaximumSize=new Size(width,work.Height);
                compact.MinimumSize=new Size((int)(538*dpi),(int)((map?492:300)*dpi));
                host.Controls.Clear();workspace.Visible=full;compact.Visible=!full;
                host.AutoScrollPosition=Point.Empty;
                Control active=full?(Control)workspace:compact;
                // Never retain the previous view's virtual extent when the hardware map folds.
                host.AutoScroll=width-frameWidth<active.MinimumSize.Width||
                    form.MinimumSize.Height-(form.Height-form.ClientSize.Height)<active.MinimumSize.Height;
                active.Location=Point.Empty;host.Controls.Add(active);
                form.Text=full?Lang.T("CPU Watch · Подробно","CPU Watch · Details"):Lang.T("CPU Watch · Кратко","CPU Watch · Compact");
                var size=new Size((int)((full?Dashboard.PreferredWidth:712)*dpi)+form.Width-form.ClientSize.Width,(int)((full?802:map?705:446)*dpi)+form.Height-form.ClientSize.Height);
                if(toggleCores)size=new Size(width,previous.Height+(int)((map?259:-259)*dpi));
                memory.Restore(form,ViewKey,size,dpi,!initial);
                lastState=form.WindowState;Fit();
                compact.MonitorCores(form.Visible&&!full);
                if(!initial)memory.Mode(full);
                UpdateVisible();
            }finally{switching=false;}
        }
        void UpdateVisible(){
            if(!form.Visible)return;
            if(detailed&&!workspace.ShowHistory){
                var tasks=workspace.Inspector as TaskCenter;
                if(tasks!=null)tasks.UpdatePlots(last);
                return;
            }
            if(last!=null){
                if(detailed)dashboard.UpdateFrame(last,recent,lastHint,lastError,warnings.Markers(last,recent));
                else compact.UpdateFrame(last,recent,lastError,warnings.Markers(last,recent));
            }else if(detailed)dashboard.RefreshNow();
            if(unavailable){
                string message=busy?Lang.T("Данные устарели · ожидаю источник","Stale data · waiting for provider"):Lang.T("Нет данных · повторяю через 10 с","No data · retrying in 10 s").Replace("10 ",sampling.Seconds+" ");
                if(detailed)dashboard.Failed(message);else compact.Failed(message);
            }
        }
        internal void Show(){
            if(exiting)return;
            EnsureViews();
            // Changing WindowState while hidden can turn the minimized icon's
            // location into the normal window's restore bounds. Show it first.
            bool restore=form.WindowState==FormWindowState.Minimized;
            var target=lastState;
            switching=true;
            try{
                form.Show();
                if(restore)form.WindowState=target;
                WindowMemory.EnsureVisible(form);
            }finally{switching=false;}
            form.Activate();Fit();
            UpdateVisible();
        }
        bool Started(){return String.Equals(Registry.GetValue(@"HKEY_CURRENT_USER\"+RunKey,"CpuWatch",null) as string,StartupCommand,StringComparison.OrdinalIgnoreCase);}
        string StartupCommand {get{return "\""+Application.ExecutablePath+"\" --tray";}}
        void ToggleStart(){
            try{using(var key=Registry.CurrentUser.CreateSubKey(RunKey)){
                if(Started())key.DeleteValue("CpuWatch",false);
                else if(key.GetValue("CpuWatch")==null)key.SetValue("CpuWatch",StartupCommand);
                else throw new Exception(Lang.T("Имя CpuWatch в автозапуске уже занято.","Another startup item already uses the name CpuWatch."));
            }}catch(Exception ex){MessageBox.Show(ex.Message,"CPU Watch");}
        }
        string LogPath { get{return Path.Combine(folder,"events.log");} }
        void Log(string message) {
            try{EventJournal.Append(folder,DateTime.Now,message);}
            catch(Exception ex){if(dashboard!=null)dashboard.Failed(Lang.T("Журнал недоступен · ","Log unavailable · ")+ex.Message);}
        }
        void Launch(string exe,string arg) {
            try{Process.Start(exe,arg);}catch(Exception ex){MessageBox.Show(ex.Message,"CPU Watch");}
        }
        void OpenLog(){
            if(!File.Exists(LogPath)) Log(Lang.T("Пока нет записанных событий.","No events recorded yet."));
            if(File.Exists(LogPath))Launch(Path.Combine(Environment.SystemDirectory,"notepad.exe"),"\""+LogPath+"\"");
        }
        static string Duration(double seconds){
            if(seconds<=0)return "—";
            return ((int)seconds/60).ToString("00")+":"+((int)seconds%60).ToString("00");
        }
        string Summary(Load p){return String.Format(Lang.T("{0}  PID {1}  ·  {2} мин:с  ·  {3:N2} ядра  ·  {4:N2}% CPU","{0}  PID {1}  ·  {2} min:s  ·  {3:N2} cores  ·  {4:N2}% CPU"),p.Process.Name,p.Process.Id,Duration(p.Seconds),p.Average,p.Average*100/monitor.Count);}
        void UpdateAlerts(Frame f,Snapshot snap){
            // A rule may have changed while the background sample was being collected.
            foreach(var p in snap.Rows)if(p.Alerted&&!monitor.Eligible(p))p.Alerted=false;
            int n=snap.Rows.Count(p=>p.Alerted);
            tray.Icon=n>0?hot:normal;
            tray.Text="CPU Watch · CPU "+Style.Format(f.V[0],0)+" · GPU "+Style.Format(f.V[1],1)+(n>0?Lang.T(" · Внимание "," · Alerts ")+n:"");
            lastHint=n>0?Lang.T("Длительная нагрузка · процессов ","Sustained CPU load · processes ")+n+Lang.T("   /   проверь журнал","   /   check the log"):String.Format(Lang.T("Замер каждые 10 с   ·   30 дней на этом ПК   ·   Порог 0,85 ядра за {0} мин","Every 10 s   ·   30 days on this PC   ·   0.85 cores for {0} min"),rules.Limit(AlertKind.Cpu)).Replace("10 ",sampling.Seconds+" ");
            UpdateVisible();
        }
        long startedPoll;
        async void Poll(){
            if(exiting)return;
            if(busy){
                if(!unavailable&&Stopwatch.GetTimestamp()-startedPoll>20*Stopwatch.Frequency){
                    unavailable=true;
                    tray.Icon=hot;tray.Text=Lang.T("CPU Watch · замер задержан","CPU Watch · sample delayed");
                    UpdateVisible();
                }
                return;
            }
            busy=true;startedPoll=Stopwatch.GetTimestamp();
            try{
                rules.Reload();
                Snapshot snap=null;
                bool playing=false;
                string error="";
                var f=await Task.Run(()=>{
                    var frame=input.Read(monitor,out snap);
                    if(rules.AutoRender){
                        try{rules.Render.Observe(frame);}catch(EntryPointNotFoundException){rules.Render.Reset();}
                    }else rules.Render.Reset();
                    int foreground=Detector.ForegroundPid();
                    playing=rules.Render.Active(foreground,frame.T)||frame.Rows.Any(r=>r.Pid==foreground&&rules.IsGame(r.Name));
                    // Use the same poll and transaction. Never start WMI for core history.
                    try{frame.Cores=coreSamples.Read(15,true);}catch(Exception){frame.Cores=null;}
                    {
                        try{archive.Save(frame);}
                        catch(InvalidDataException ex){error=ex.Message;}
                        catch(Exception ex){error=Lang.T("История не записана · ","History not saved · ")+ex.Message;}
                    }
                    if(!exiting){
                        warnings.Observe(frame);
                        critical.Observe(frame,error==""?smartRestart:null);
                    }
                    return frame;
                });
                if(exiting)return;
                last=f;recent=snap;lastError=error;unavailable=false;
                game=playing;Schedule();
                if(error!="")ReportProblem(error);
                if(snap.Total<0){lastHint=Lang.T("Собираю замер…","Collecting a sample…");UpdateVisible();return;}
                UpdateAlerts(f,snap);
                snap.Alerts.RemoveAll(p=>!p.Alerted);
                snap.Recovered.RemoveAll(p=>!monitor.Eligible(p));
                foreach(var p in snap.Recovered)Log(Lang.T("Нагрузка спала или процесс завершён · ","Load dropped or process exited · ")+Summary(p));
                foreach(var p in snap.Alerts)Log(Lang.T("Длительная нагрузка · ","Sustained load · ")+Summary(p));
                if(snap.Alerts.Count>0){
                    foreach(var load in snap.Alerts){
                        var p0=load.Process;
                        var target=new Signal{Time=f.T,Source="CPU Watch",Type=Lang.T("Нагрузка","Load"),Subject=p0.Name,
                            Pid=p0.Id,Born=p0.Start,Note=Summary(load)};
                        var key=AlertRules.Key(p0.Name);int factor=rules.Setting(key);
                        MarkAlert(key,factor,target);
                        if(load==snap.Alerts[0])Notify(target,key,factor,
                            Lang.T("CPU Watch · длительная нагрузка","CPU Watch · Sustained load"),
                            target.Note+(snap.Alerts.Count>1?Lang.T(" и ещё "," and more ")+(snap.Alerts.Count-1):""));
                    }
                }
            }catch(Exception ex){
                if(exiting)return;monitor.Reset();tray.Icon=hot;tray.Text=Lang.T("CPU Watch · нет данных","CPU Watch · No data");
                unavailable=true;
                if(compact!=null)compact.Failed(Lang.T("Нет данных · повторяю через 10 с","No data · retrying in 10 s").Replace("10 ",sampling.Seconds+" "));
                if(dashboard!=null)dashboard.Failed(Lang.T("Нет данных · повторяю через 10 с","No data · retrying in 10 s").Replace("10 ",sampling.Seconds+" "));
                if(DateTime.Now-lastFailure>TimeSpan.FromMinutes(10)){Log(Lang.T("Ошибка · ","Error · ")+ex.Message);lastFailure=DateTime.Now;}
            }finally{busy=false;if(exiting)input.Dispose();}
        }
        protected override void ExitThreadCore(){
            if(smartRestart!=null)smartRestart.Stop();
            planner.Shutdown();SaveWindow();exiting=true;
            if(!busy)input.Dispose();
            foreach(var listener in listeners)listener.Unregister(null);
            advance.Dispose();notices.Clear();activeNotice=lastNotice=null;warnings.Dispose();if(events!=null)events.Dispose();timer.Stop();timer.Dispose();
            if(workspace!=null)workspace.Dispose();
            tray.Visible=false;tray.ContextMenuStrip.Dispose();tray.Dispose();form.Dispose();if(dashboard!=null&&!dashboard.IsDisposed)dashboard.Dispose();if(compact!=null&&!compact.IsDisposed)compact.Dispose();normal.Dispose();hot.Dispose();
            base.ExitThreadCore();
        }
    }
}

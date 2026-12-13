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
[assembly:System.Reflection.AssemblyVersion("2.2.3.0")]
namespace CpuWatch {
    internal static class Program {
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
        [STAThread] static void Main(string[] args) {
            Lang.Init(args);
#if !STORE
            if(args.Length==2&&args[0]=="--temperature"){ThermalButton.Collect(args[1]);return;}
            if(args.Length==2&&args[0]=="--events"){Lifecycle.Collect(args[1]);return;}
            if(args.Length==2&&args[0]=="--traffic"){NetworkMeasure.Collect(args[1]);return;}
#endif
            SetProcessDPIAware();
            bool first;
            using(var wake = new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\CpuWatch.Open.v1",out first)){
                if(!first&&!args.Contains("--diagnose")) {wake.Set();return;}
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                if(!first){
                    var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CpuWatch");
                    try{
                        var db=new Archive(folder);
                        using(var window=new Center(folder,db,s=>Watch.OpenSnapshot(db,s)))Application.Run(window);
                    }catch(Exception ex){MessageBox.Show(ex.Message,"CPU Watch");}
                    return;
                }
                using(var app=new Watch(wake,args.Contains("--tray"))){
                    if(args.Contains("--diagnose"))app.Diagnose();
                    Application.Run(app);
                }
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
        readonly Detector monitor=new Detector(Environment.ProcessorCount);
        readonly Form form=new Form();
        readonly NotifyIcon tray=new NotifyIcon();
        readonly Icon normal=MakeIcon(Mint),hot=MakeIcon(Warn);
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=Detector.Period*1000};
        readonly MonitorData input=new MonitorData();
        Dashboard dashboard;
        CompactView compact;
        bool pendingAlert;
        void MarkAlert(bool value){
            pendingAlert=value;
            if(compact!=null)compact.MarkAlert(value);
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
        Archive archive;
        readonly ToolStripMenuItem auto=new ToolStripMenuItem(Lang.T("Запускать при входе в Windows","Start when I sign in to Windows"));
        readonly RegisteredWaitHandle wakeHandle;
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
        public static void OpenSnapshot(Archive archive,Signal signal){
            using(var dialog=new Form{Text=Lang.T("CPU Watch · Снимок нагрузки","CPU Watch · Load snapshot"),AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.CenterScreen}){
                Ui.DarkFrame(dialog);float dpi;using(var g=dialog.CreateGraphics())dpi=g.DpiX/96f;
                var board=new Dashboard(archive,dpi,()=>{},()=>{},dialog.Close);
                board.SnapshotMode();
                dialog.Controls.Add(board);
                var bounds=Screen.PrimaryScreen.WorkingArea;
                dialog.AutoScroll=bounds.Width<1030*dpi+24||bounds.Height<640*dpi+60;
                dialog.ClientSize=new Size(Math.Min(board.Width,bounds.Width-24),Math.Min(board.Height,bounds.Height-60));
                Flex.Attach(dialog,board,dpi,Dashboard.PreferredWidth,640);
                WindowMemory.Remember(dialog,"snapshot");
                dialog.Shown+=(s,e)=>board.Navigate(signal);
                dialog.ShowDialog();
            }
        }
        public void Diagnose(){
            MarkAlert(false);
            if(center!=null&&!center.IsDisposed){center.WindowState=FormWindowState.Normal;center.Activate();return;}
            center=new Center(folder,archive,s=>{Show();if(!detailed)Switch(true);dashboard.Navigate(s);form.BringToFront();});
            center.Icon=normal;center.Show();
        }
        public Watch(EventWaitHandle wake,bool hidden,string testFolder=null) {
            if(testFolder!=null)folder=testFolder;
            Ui.DarkFrame(form);form.SuspendLayout();
            form.AutoScaleMode=AutoScaleMode.None;
            form.Text=Lang.T("CPU Watch · История нагрузки","CPU Watch · Load history");form.Icon=normal;form.BackColor=Bg;
            form.StartPosition=FormStartPosition.CenterScreen;form.FormBorderStyle=FormBorderStyle.Sizable;form.MaximizeBox=true;
            using(var g=form.CreateGraphics())dpi=g.DpiX/96f;
            host=new MonitorPanel{Dock=DockStyle.Fill};
            memory=new WindowMemory(folder);
            form.Controls.Add(host);
            try{archive=new Archive(folder);}catch(Exception ex){Log(Lang.T("Не удалось открыть историю · ","Could not open history · ")+ex.Message);}
            form.FormClosing+=(s,e)=>{SaveWindow();if(!exiting&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}};
            form.Resize+=(s,e)=>{
                if(switching)return;
                if(form.WindowState==FormWindowState.Minimized)form.Hide();
                else if(form.WindowState!=lastState){lastState=form.WindowState;SaveWindow();}
            };
            form.ResumeLayout(true);
            var menu=new ContextMenuStrip();
            menu.Items.Add(Lang.T("Открыть CPU Watch","Open CPU Watch"),null,(s,e)=>Show());
            menu.Items.Add(Lang.T("Центр диагностики","Diagnostics"),null,(s,e)=>Diagnose());
            menu.Items.Add(Lang.T("Отметить зависание","Mark a freeze"),null,(s,e)=>{Log("[MARK]");tray.ShowBalloonTip(2500,"CPU Watch",Lang.T("Отметка добавлена в центр диагностики.","Marker added to Diagnostics."),ToolTipIcon.Info);});
            menu.Items.Add(Lang.T("Журнал","Log"),null,(s,e)=>OpenLog());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Lang.English?"Русский  ·  Restart":"English  ·  Перезапустить",null,(s,e)=>{
                try{Lang.Switch();Program.Restart=true;ExitThread();}
                catch(Exception ex){MessageBox.Show(ex.Message,"CPU Watch");}
            });
#if STORE
            menu.Items.Add(Lang.T("Автозагрузка Windows","Windows startup settings"),null,(s,e)=>Launch("ms-settings:startupapps",""));
#else
            menu.Items.Add(auto);auto.Click+=(s,e)=>ToggleStart();
            menu.Opening+=(s,e)=>{try{auto.Checked=Started();}catch{auto.Enabled=false;}};
#endif
            menu.Items.Add(Lang.T("Выход","Exit"),null,(s,e)=>ExitThread());
            tray.Icon=normal;tray.Text=Lang.T("CPU Watch · наблюдение","CPU Watch · Monitoring");tray.ContextMenuStrip=menu;
            tray.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left) Show();};tray.BalloonTipClicked+=(s,e)=>Diagnose();tray.Visible=testFolder==null;
            var handle=form.Handle;
            warnings=new Warnings(message=>{
                if(exiting)return;
                try{form.BeginInvoke(new Action(()=>{
                    if(exiting)return;
                    MarkAlert(true);
                    Log("[WATCH] "+message);
                    tray.ShowBalloonTip(9000,Lang.T("CPU Watch · Проверьте диагностику","CPU Watch · Check Diagnostics"),message,ToolTipIcon.Warning);
                }));}catch(InvalidOperationException){}
            });
            if(testFolder==null)warnings.Subscribe(Log);
            wakeHandle=ThreadPool.RegisterWaitForSingleObject(wake,(s,timeout)=>{
                try{form.BeginInvoke(new Action(Show));}catch(InvalidOperationException){}
            },null,Timeout.Infinite,false);
            if(testFolder==null){timer.Tick+=(s,e)=>Poll();timer.Start();}
            if(!hidden)Show();
            if(testFolder==null)form.BeginInvoke(new Action(Poll));
        }
        void ReportProblem(string message){
            if(DateTime.Now-lastFailure>TimeSpan.FromMinutes(10)){
                Log(Lang.T("История · ","History · ")+message);lastFailure=DateTime.Now;
            }
        }
        void EnsureViews(){
            if(dashboard!=null)return;
            dashboard=new Dashboard(archive,dpi,OpenLog,()=>Launch(Path.Combine(Environment.SystemDirectory,"Taskmgr.exe"),""),Hide);
            dashboard.Diagnose=Diagnose;
            compact=new CompactView(dpi,OpenLog,()=>Launch(Path.Combine(Environment.SystemDirectory,"Taskmgr.exe"),""),Hide);
            compact.Diagnose=Diagnose;
            compact.MarkAlert(pendingAlert);
            compact.Expand=p=>{Switch(true);if(p!=null)dashboard.FocusProcess(p);};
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
            Control active=detailed?(Control)dashboard:compact;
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
                host.Controls.Clear();dashboard.Visible=full;compact.Visible=!full;
                host.AutoScrollPosition=Point.Empty;
                Control active=full?(Control)dashboard:compact;
                // Never retain the previous view's virtual extent when the hardware map folds.
                host.AutoScroll=width-frameWidth<active.MinimumSize.Width||
                    form.MinimumSize.Height-(form.Height-form.ClientSize.Height)<active.MinimumSize.Height;
                active.Location=Point.Empty;host.Controls.Add(active);
                form.Text=full?Lang.T("CPU Watch · Подробно","CPU Watch · Details"):Lang.T("CPU Watch · Кратко","CPU Watch · Compact");
                var size=new Size((int)((full?Dashboard.PreferredWidth:712)*dpi)+form.Width-form.ClientSize.Width,(int)((full?722:map?705:446)*dpi)+form.Height-form.ClientSize.Height);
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
            if(last!=null){
                if(detailed)dashboard.UpdateFrame(last,recent,lastHint,lastError);
                else compact.UpdateFrame(last,recent,lastError);
            }else if(detailed)dashboard.RefreshNow();
            if(unavailable){
                string message=Lang.T("Нет данных · повторяю через 10 с","No data · retrying in 10 s");
                if(detailed)dashboard.Failed(message);else compact.Failed(message);
            }
        }
        internal void Show(){
            if(exiting)return;
            EnsureViews();
            if(form.WindowState==FormWindowState.Minimized)form.WindowState=lastState;
            form.Show();form.Activate();Fit();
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
            try{
                Directory.CreateDirectory(folder);
                if(File.Exists(LogPath) && new FileInfo(LogPath).Length>1048576) {
                    File.Copy(LogPath,LogPath+".previous",true);File.WriteAllText(LogPath,"",Encoding.UTF8);
                }
                File.AppendAllText(LogPath,DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"   "+message+Environment.NewLine,Encoding.UTF8);
            } catch(Exception ex){if(dashboard!=null)dashboard.Failed(Lang.T("Журнал недоступен · ","Log unavailable · ")+ex.Message);}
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
        async void Poll(){
            if(busy || exiting)return;
            busy=true;
            try{
                Snapshot snap=null;
                string error="";
                var f=await Task.Run(()=>{
                    var frame=input.Read(monitor,out snap);
                    {
                        try{if(archive==null)throw new IOException(Lang.T("Файл недоступен","File unavailable"));archive.Save(frame);}
                        catch(Exception ex){error=Lang.T("История не записана · ","History not saved · ")+ex.Message;}
                    }
                    return frame;
                });
                if(exiting)return;
                last=f;recent=snap;lastError=error;unavailable=false;
                warnings.Observe(f);
                if(error!="")ReportProblem(error);
                if(snap.Total<0){lastHint=Lang.T("Собираю замер за 10 секунд…","Collecting a 10-second sample…");UpdateVisible();return;}
                int n=snap.Rows.Count(p=>p.Alerted);
                tray.Icon=n>0?hot:normal;
                tray.Text="CPU Watch · CPU "+Style.Format(f.V[0],0)+" · GPU "+Style.Format(f.V[1],1)+(n>0?Lang.T(" · Внимание "," · Alerts ")+n:"");
                lastHint=n>0?Lang.T("Длительная нагрузка · процессов ","Sustained CPU load · processes ")+n+Lang.T("   /   проверь журнал","   /   check the log"):Lang.T("Замер каждые 10 с   ·   30 дней на этом ПК   ·   Порог 0,85 ядра за 5 мин","Every 10 s   ·   30 days on this PC   ·   Threshold 0.85 cores for 5 min");
                UpdateVisible();
                foreach(var p in snap.Recovered)Log(Lang.T("Нагрузка спала или процесс завершён · ","Load dropped or process exited · ")+Summary(p));
                foreach(var p in snap.Alerts)Log(Lang.T("Длительная нагрузка · ","Sustained load · ")+Summary(p));
                if(snap.Alerts.Count>0){
                    MarkAlert(true);
                    tray.ShowBalloonTip(12000,Lang.T("CPU Watch · нагрузка дольше 5 минут","CPU Watch · High load for over 5 minutes"),Summary(snap.Alerts[0])+(snap.Alerts.Count>1?Lang.T(" и ещё "," and more ")+(snap.Alerts.Count-1):""),ToolTipIcon.Warning);
                }
            }catch(Exception ex){
                if(exiting)return;monitor.Reset();tray.Icon=hot;tray.Text=Lang.T("CPU Watch · нет данных","CPU Watch · No data");
                unavailable=true;
                if(compact!=null)compact.Failed(Lang.T("Нет данных · повторяю через 10 с","No data · retrying in 10 s"));
                if(dashboard!=null)dashboard.Failed(Lang.T("Нет данных · повторяю через 10 с","No data · retrying in 10 s"));
                if(DateTime.Now-lastFailure>TimeSpan.FromMinutes(10)){Log(Lang.T("Ошибка · ","Error · ")+ex.Message);lastFailure=DateTime.Now;}
            }finally{busy=false;}
        }
        protected override void ExitThreadCore(){
            SaveWindow();exiting=true;warnings.Dispose();if(center!=null&&!center.IsDisposed)center.Close();if(events!=null)events.Dispose();timer.Stop();timer.Dispose();wakeHandle.Unregister(null);
            tray.Visible=false;tray.ContextMenuStrip.Dispose();tray.Dispose();form.Dispose();if(dashboard!=null&&!dashboard.IsDisposed)dashboard.Dispose();if(compact!=null&&!compact.IsDisposed)compact.Dispose();normal.Dispose();hot.Dispose();
            base.ExitThreadCore();
        }
    }
}

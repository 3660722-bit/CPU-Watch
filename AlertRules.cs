using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CpuWatch {
    enum AlertKind { Cpu,Handles,Ram,Vram,Crashes,Services,Starts,Hangs,DiskWrites }
    // Transient foreground evidence, never an automatically saved exception.
    sealed class RenderActivity {
        [DllImport("shell32.dll")]
        static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out Rectangle size);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window,ref Point point);
        internal static bool CoversMonitor(Rectangle client,Rectangle monitor){
            return monitor.Width>0&&monitor.Height>0&&Math.Abs(client.Left-monitor.Left)<=1&&Math.Abs(client.Top-monitor.Top)<=1&&
                Math.Abs(client.Right-monitor.Right)<=1&&Math.Abs(client.Bottom-monitor.Bottom)<=1;
        }
        static bool Fullscreen(IntPtr window){
            Rectangle size;Point origin=Point.Empty;
            if(!GetClientRect(window,out size)||!ClientToScreen(window,ref origin))return false;
            return CoversMonitor(new Rectangle(origin,size.Size),Screen.FromHandle(window).Bounds);
        }
        int previousPid;
        long previousBorn,previousTime;
        bool previousBusy;
        sealed class Session {public int Pid;public long Seen;}
        volatile Session current;
        public void Reset(){previousBusy=false;current=null;}
        public void Observe(Frame frame){
            var window=GetForegroundWindow();
            int pid,state;
            if(window==IntPtr.Zero||GetWindowThreadProcessId(window,out pid)==0){Reset();return;}
            var front=frame.Rows.FirstOrDefault(p=>p.Pid==pid);
            if(front==null||String.Equals(front.Name,"explorer",StringComparison.OrdinalIgnoreCase)||
                String.Equals(front.Name,"CpuWatch",StringComparison.OrdinalIgnoreCase)){Reset();return;}
            bool full=SHQueryUserNotificationState(out state)==0&&state==3; // QUNS_RUNNING_D3D_FULL_SCREEN
            Update(frame.T,front,full||Fullscreen(window));
        }
        internal void Update(long now,Entry front,bool full){
            if(front==null||front.Pid<=0||front.Born<=0){Reset();return;}
            bool same=previousPid==front.Pid&&previousBorn==front.Born&&now>previousTime&&now-previousTime<=25;
            bool busy=front.RenderLoad>=2000;
            bool active=full||same&&((busy&&previousBusy)||(current!=null&&front.RenderLoad>=1000));
            current=active?new Session{Pid=front.Pid,Seen=now}:null;
            previousTime=now;previousPid=front.Pid;previousBorn=front.Born;previousBusy=busy;
        }
        internal bool Active(int pid,long now){
            var session=current;
            return session!=null&&session.Pid==pid&&now>=session.Seen&&now-session.Seen<=25;
        }
        internal static bool BlocksMaintenance(Frame frame,AlertRules rules){
            int state;
            if(SHQueryUserNotificationState(out state)!=0||(state!=5&&state!=1))return true;
            var window=GetForegroundWindow();
            if(window==IntPtr.Zero)return false;
            int pid;
            if(GetWindowThreadProcessId(window,out pid)==0)return true;
            var front=frame.Rows.FirstOrDefault(p=>p.Pid==pid);
            if(front==null)return Fullscreen(window);
            if(String.Equals(front.Name,"explorer",StringComparison.OrdinalIgnoreCase))return false;
            return rules.IsGame(front.Name)||front.RenderLoad>=1000||Fullscreen(window);
        }
    }
    // Writers run on the UI thread. Sampling and event callbacks only read immutable snapshots.
    sealed class AlertRules {
        readonly string path;
        volatile Dictionary<string,int> values=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        DateTime stamp;
        public event Action Changed;
        public AlertRules(string folder){
            path=Path.Combine(folder,"alert-rules.tsv");
            Reload();
        }
        public static string Key(string name,bool service=false){
            if(String.IsNullOrWhiteSpace(name)||name.Any(Char.IsControl))return null;
            name=name.Trim();
            if(!service&&name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))name=name.Substring(0,name.Length-4);
            return name.Length==0?null:(service?"s:":"p:")+name;
        }
        public static string Key(Signal s){
            if(s==null||s.Subject==Lang.T("Неизвестно","Unknown"))return null;
            if(s.Type==Lang.T("Службы","Services"))return Key(s.Subject,true);
            if(s.Review!=null||s.Crash||s.Type==Lang.T("Запуски","Starts")||s.Type==Lang.T("Нагрузка","Load")||
               s.Type==Lang.T("Рост ресурсов","Resource growth")||s.Type==Lang.T("Зависания","Hangs"))return Key(s.Subject);
            return null;
        }
        public const int Game=-1;
        public int Setting(string key){
            int v;return key!=null&&values.TryGetValue(key,out v)?v:1;
        }
        public bool IsGame(string name){return values.Count!=0&&Setting(Key(name))==Game;}
        public int Factor(string key){int v=Setting(key);return v==Game?1:v;}
        public int ProcessFactor(string name){return values.Count==0?1:Factor(Key(name));}

        public static readonly int[][] Limits={
            new[]{Detector.Duration/60,5,10,15,20,30,90,120},new[]{2000,200,500,750,1000,5000},
            new[]{2048,128,256,512,1024,4096},new[]{2048,128,256,512,1024,4096},
            new[]{3,2,5,10},new[]{3,2,5,10},new[]{Incident.StartLimit,5,10,15,20,30,100},new[]{1},new[]{120,60,240,480}
        };
        public static AlertKind GrowthKind(int m){return m==9?AlertKind.Handles:m==8?AlertKind.Ram:AlertKind.Vram;}
        public static AlertKind? Kind(Signal s){
            if(s==null)return null;
            if(s.Type==Lang.T("Нагрузка","Load"))return s.Metric==6?AlertKind.DiskWrites:AlertKind.Cpu;
            if(s.Type==Lang.T("Рост ресурсов","Resource growth"))return GrowthKind(s.Metric);
            if(s.Type==Lang.T("Падения","Crashes"))return AlertKind.Crashes;
            if(s.Type==Lang.T("Службы","Services"))return AlertKind.Services;
            if(s.Type==Lang.T("Запуски","Starts"))return AlertKind.Starts;
            if(s.Type==Lang.T("Зависания","Hangs"))return AlertKind.Hangs;
            return null;
        }
        // Keep existing explicit 0 (off) and 1 (all allowed categories) values.
        public const int Quiet=2;
        public static bool CanPopup(int i){return i<6||i==(int)AlertKind.DiskWrites;}
        static int DefaultOption(string key){
            if(key=="n:windows")return Quiet;
            if(key=="n:auto"||key=="n:smart-restart"||IsRestartRule(key))return 1;
            for(int i=0;i<Limits.Length;i++){
                if(key=="n:mode"+i)return CanPopup(i)?2:1;
                if(key=="n:limit"+i)return Limits[i][0];
            }
            return -1;
        }
        static bool ValidOption(string key,int value){
            if(key=="n:windows")return value>=0&&value<=Quiet;
            if(key=="n:auto"||key=="n:smart-restart"||IsRestartRule(key))return value==0||value==1;
            for(int i=0;i<Limits.Length;i++){
                if(key=="n:mode"+i)return value>=0&&value<=(CanPopup(i)?2:1);
                if(key=="n:limit"+i)return Limits[i].Contains(value);
            }
            return false;
        }
        static bool IsRestartRule(string key){
            return key.StartsWith("n:restart:p:",StringComparison.Ordinal)&&key.Length>12&&key.Length<=130&&
                !key.Any(Char.IsControl);
        }
        static string RestartKey(string name){return "n:restart:"+Key(name);}
        int Option(string key,int fallback){int value;return values.TryGetValue(key,out value)?value:fallback;}
        public int WindowsMode {get{return Option("n:windows",Quiet);}}
        public bool WindowsEnabled {get{return WindowsMode!=0;}}
        public bool AutoRender {get{return Option("n:auto",1)!=0;}}
        public bool SmartRestart {get{return Option("n:smart-restart",1)!=0;}}
        public bool SmartRestartFor(string name){return Option(RestartKey(name),1)!=0;}
        public void SetSmartRestart(string name,bool enabled){Configure(RestartKey(name),enabled?1:0);}
        internal readonly RenderActivity Render=new RenderActivity();
        public int Limit(AlertKind k){return Option("n:limit"+(int)k,Limits[(int)k][0]);}
        public int Mode(AlertKind k){return Option("n:mode"+(int)k,CanPopup((int)k)?2:1);}
        public bool Enabled(Signal s){var kind=Kind(s);return !kind.HasValue||Mode(kind.Value)>0;}
        public bool Popup(Signal s){return Popup(s,Detector.ForegroundPid);}
        internal bool Popup(Signal s,Func<int> foreground){
            var kind=Kind(s);
            if(!WindowsEnabled||!kind.HasValue||Mode(kind.Value)!=2||Factor(Key(s))==0)return false;
            if(WindowsMode==Quiet&&(!s.Critical||kind!=AlertKind.Cpu&&kind!=AlertKind.Handles&&kind!=AlertKind.Ram&&kind!=AlertKind.DiskWrites))return false;
            if(kind==AlertKind.Cpu||kind==AlertKind.DiskWrites||kind==AlertKind.Handles||kind==AlertKind.Ram||kind==AlertKind.Vram){
                int pid=foreground();
                if(AutoRender&&Render.Active(pid,Frame.Unix(DateTime.UtcNow)))return false;
                if(s.Pid>0&&pid==s.Pid&&(IsGame(s.Subject)||s.Critical))return false;
            }
            return true;
        }
        public long GrowthLimit(int metric){return Limit(GrowthKind(metric))*(metric==9?1L:1024L);}
        public string[] Exceptions {get{return values.Keys.Where(k=>!k.StartsWith("n:")).OrderBy(k=>k,StringComparer.OrdinalIgnoreCase).ToArray();}}
        public void Configure(string key,int value){
            if(!ValidOption(key,value))throw new ArgumentException();
            Reload();
            if(Option(key,DefaultOption(key))==value)return;
            Save(key,value,DefaultOption(key));
        }

        // The standalone diagnostics window can be opened in a second process.
        public void Reload(){
            try{
                var time=File.GetLastWriteTimeUtc(path);
                if(time==stamp)return;
                var next=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
                if(File.Exists(path))foreach(string line in File.ReadAllLines(path)){
                    var parts=line.Split('\t');int factor;
                    if(parts.Length==2&&parts[0].StartsWith("n:")&&Int32.TryParse(parts[1],out factor)&&ValidOption(parts[0],factor))
                        next[parts[0]]=factor;
                    if(parts.Length==2&&parts[0].Length>2&&(parts[0].StartsWith("p:")||parts[0].StartsWith("s:"))&&
                       Int32.TryParse(parts[1],out factor)&&(factor==0||factor==2||factor==4||
                       factor==Game&&parts[0].StartsWith("p:")))next[parts[0]]=factor;
                }
                stamp=time;values=next;
            }catch(IOException){return;}catch(UnauthorizedAccessException){return;}
            if(Changed!=null)Changed();
        }
        public void Set(string key,int factor){
            if(key==null||!(factor==1||factor==0||factor==2||factor==4||factor==Game&&key.StartsWith("p:")))throw new ArgumentException();
            Reload();
            if(Setting(key)==factor)return;
            Save(key,factor,1);
        }
        void Save(string key,int factor,int defaultValue){
            var next=new Dictionary<string,int>(values,StringComparer.OrdinalIgnoreCase);
            if(factor==defaultValue)next.Remove(key);else next[key]=factor;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllLines(tmp,next.Select(p=>p.Key+"\t"+p.Value));
                if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
            values=next;stamp=File.GetLastWriteTimeUtc(path);
            if(Changed!=null)Changed();
        }
        public static string Label(int factor){
            if(factor==Game)return Lang.T("Игра","Game");
            return factor==0?Lang.T("Без предупреждений","Muted"):factor==1?Lang.T("Обычный порог","Default threshold"):Lang.T("Порог ×","Threshold ×")+factor;
        }
        public ToolStripMenuItem Menu(string key,bool named=false){
            bool service=key.StartsWith("s:");
            string name=(service?Lang.T("Служба · ","Service · "):Lang.T("Процесс · ","Process · "))+key.Substring(2).Replace("&","&&");
            int current=Setting(key);
            var menu=new ToolStripMenuItem((named?name:Lang.T("Предупреждения","Alerts"))+"  ·  "+Label(current));
            DarkMenu.Apply(menu.DropDown);
            menu.DropDownItems.Add(new ToolStripLabel(named?Lang.T("Изменить порог","Change threshold"):name){ForeColor=Style.Mint,Padding=new Padding(0,5,0,5),TextAlign=System.Drawing.ContentAlignment.MiddleLeft});
            foreach(int factor in service?new[]{1,2,4,0}:new[]{1,2,4,0,Game}){
                string text=Label(factor);
                if(factor==Game)text+=Lang.T("   ·   CPU только в фоне","   ·   CPU alerts only in background");
                else if(factor!=0){
                    text+="   ·   "+(service?"":"CPU "+(Limit(AlertKind.Cpu)*factor)+Lang.T(" мин, "," min, "))+Lang.T("сбоев за 5 мин ≥ ","failures in 5 min ≥ ")+(Limit(service?AlertKind.Services:AlertKind.Crashes)*factor);
                }
                var item=new ToolStripMenuItem(text){Checked=factor==current,Padding=new Padding(4,4,4,4)};
                if(factor==Game)item.ToolTipText=Lang.T("Во время игры рост ресурсов виден только в программе. Оповещения о сбоях остаются.",
                    "Foreground play keeps resource alerts in the app. Crash alerts stay on.");
                item.Click+=(s,e)=>{
                    try{Set(key,factor);}
                    catch(Exception ex){
                        if(!(ex is IOException||ex is UnauthorizedAccessException))throw;
                        MessageBox.Show(Lang.T("Не удалось сохранить правило. ","Could not save the rule. ")+ex.Message,"CPU Watch");
                    }
                };
                menu.DropDownItems.Add(item);
            }
            menu.DropDownItems.Add(new ToolStripSeparator());
            menu.DropDownItems.Add(new ToolStripLabel(service?Lang.T("Только эта служба. История сохраняется.","Only this service. History is retained."):
                Lang.T("Для всех процессов с этим именем. История сохранится.","All processes with this name. History is retained.")));
            if(!service)menu.DropDownItems.Add(new ToolStripLabel(Lang.T("Учитывает RAM, VRAM, Handles и частоту запусков.","Also applies to memory, handles and frequent starts.")));
            for(int i=1;i<menu.DropDownItems.Count;i++){
                var note=menu.DropDownItems[i] as ToolStripLabel;
                if(note!=null){note.ForeColor=Style.Muted;note.Padding=new Padding(0,2,0,2);note.TextAlign=System.Drawing.ContentAlignment.MiddleLeft;}
            }
            return menu;
        }
        public void AddToTray(ContextMenuStrip tray){
            var list=new ToolStripMenuItem(Lang.T("Правила предупреждений","Alert rules"));
            DarkMenu.Apply(list.DropDown);
            tray.Items.Add(list);
            tray.Opening+=(s,e)=>{
                Reload();
                while(list.DropDownItems.Count>0)list.DropDownItems[0].Dispose();
                var exceptions=Exceptions;
                foreach(var key in exceptions)list.DropDownItems.Add(Menu(key,true));
                if(exceptions.Length==0)list.DropDownItems.Add(new ToolStripMenuItem(Lang.T("Задайте правило правой кнопкой по процессу","Right-click a process to add a rule")){Enabled=false});
            };
        }
    }
}

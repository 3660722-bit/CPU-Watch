using System;
using System.IO;
using System.Windows.Forms;

namespace CpuWatch {
    enum SamplingMode { Eco, Auto, Active }

    // Only the UI thread changes the schedule. No polling timer of its own.
    sealed class Sampling {
        public SamplingMode Mode {get;private set;}
        public const int Fast=2,Slow=10;
        public int Seconds {get;private set;}
        long until;
        readonly string path;
        public event Action Changed;
        public Sampling(string folder){
            path=Path.Combine(folder,"sampling.txt");
            Mode=SamplingMode.Auto;Seconds=Slow;
            try{
                string value=File.ReadAllText(path).Trim();
                if(value=="Eco")Mode=SamplingMode.Eco;
                else if(value=="Active")Mode=SamplingMode.Active;
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        public void Select(SamplingMode mode){
            if(mode==Mode)return;
            Mode=mode;until=0;
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path,mode.ToString());
            }catch(IOException){}catch(UnauthorizedAccessException){}
            if(Changed!=null)Changed();
        }
        public void Alert(long now){if(Mode==SamplingMode.Auto)until=now+300;}
        public int Update(bool visible,bool game,long now){
            bool active=Mode==SamplingMode.Active||Mode==SamplingMode.Auto&&!game&&(visible||until>now);
            return Seconds=active?Fast:Slow;
        }
        static string Label(SamplingMode mode){
            if(mode==SamplingMode.Eco)return Lang.T("ЭКО","ECO");
            if(mode==SamplingMode.Active)return Lang.T("АКТИВНЫЙ","ACTIVE");
            return Lang.T("АВТО","AUTO");
        }
        public static string Title {get{return Lang.T("Режим мониторинга","Monitoring mode");}}
        public void Fill(ToolStripDropDown menu){
            menu.Items.Clear();
            foreach(SamplingMode mode in Enum.GetValues(typeof(SamplingMode))){
                var choice=mode;
                string suffix=mode==SamplingMode.Auto?Lang.T("Окно и аномалии 2 с, трей и игры 10 с","Window and alerts 2 s, tray and games 10 s"):
                    (mode==SamplingMode.Eco?"10":"2")+Lang.T(" с"," s");
                var item=new ToolStripMenuItem(Label(mode)+"   ·   "+suffix){Checked=Mode==mode};
                item.Click+=(s,e)=>Select(choice);menu.Items.Add(item);
            }
        }
        public void Attach(Button b){
            var menu=new ContextMenuStrip();
            DarkMenu.Apply(menu);
            b.AccessibleName=Title;
            b.Click+=(s,e)=>{Fill(menu);menu.Show(b,0,b.Height);};
            b.Disposed+=(s,e)=>menu.Dispose();
            Paint(b);
        }
        public void Paint(Button b){
            if(b==null||b.IsDisposed)return;
            string label=Label(Mode)+(Mode==SamplingMode.Auto?" "+Seconds+Lang.T("с","s"):"")+" ▾";
            if(b.Text!=label)b.Text=label;
            b.ForeColor=Mode==SamplingMode.Active?System.Drawing.Color.FromArgb(255,189,111):Style.Mint;
            b.AccessibleDescription=Title+" · "+Label(Mode)+" · "+Seconds+Lang.T(" с"," s");
        }
    }
}

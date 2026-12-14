using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    // One ledger per logical processor. Only the selected physical core contributes.
    sealed class CoreSample {
        internal sealed class Owner {
            public int Pid;
            public string Name;
            public long Born;
        }
        internal sealed class Share {
            public int Pid;
            public string Name;
            public long Ticks;
        }
        sealed class Lane {public long At;public int Running=-1;}
        readonly Lane[] lanes=new Lane[64];
        readonly Dictionary<int,long> ticks=new Dictionary<int,long>();
        long begin,end;
        public long Total,Idle,Unknown;
        public CoreSample(int[] processors){
            foreach(int cpu in processors)lanes[cpu]=new Lane();
        }
        internal void Begin(long at,long duration){
            begin=at;end=at+duration;
            foreach(var lane in lanes)if(lane!=null){lane.At=at;Total+=duration;}
        }
        void Credit(int tid,long duration){
            if(duration<=0)return;
            if(tid<0){Unknown+=duration;return;}
            if(tid==0){Idle+=duration;return;}
            long value;ticks.TryGetValue(tid,out value);ticks[tid]=value+duration;
        }
        internal void Switch(int cpu,long time,int oldTid,int newTid){
            if(cpu<0||cpu>=lanes.Length)return;
            var lane=lanes[cpu];
            if(lane==null||time<begin||time<lane.At||lane.At>=end)return;
            long until=Math.Min(time,end);
            Credit(lane.Running<0||lane.Running==oldTid?oldTid:-1,until-lane.At);
            lane.At=until;lane.Running=newTid;
        }
        internal void Count(IntPtr record){
            // EVENT_RECORD (Win64), Thread_V2/CSwitch, NewThreadId followed by OldThreadId.
            if(Marshal.ReadByte(record,45)!=36)return;
            int cpu=Marshal.ReadByte(record,80);
            if(cpu>=lanes.Length||lanes[cpu]==null||Marshal.ReadInt16(record,86)<8||
                Marshal.ReadInt64(record,24)!=0x11d0fe053d6fa8d1L||
                Marshal.ReadInt64(record,32)!=0x7cbad74fc000da9dL)return;
            IntPtr data=Marshal.ReadIntPtr(record,96);
            if(data!=IntPtr.Zero)Switch(cpu,Marshal.ReadInt64(record,16),Marshal.ReadInt32(data,4),Marshal.ReadInt32(data));
        }
        internal List<Share> Finish(Dictionary<int,Owner> before,Dictionary<int,Owner> after){
            foreach(var lane in lanes)if(lane!=null)Credit(lane.Running,end-lane.At);
            var result=new Dictionary<int,Share>();
            foreach(var entry in ticks){
                Owner a,b;
                if(!before.TryGetValue(entry.Key,out a)||!after.TryGetValue(entry.Key,out b)||
                    a.Pid!=b.Pid||a.Born!=b.Born||a.Born<=0||a.Name!=b.Name){
                    Unknown+=entry.Value;continue;
                }
                Share share;
                if(!result.TryGetValue(a.Pid,out share))result[a.Pid]=share=new Share{Pid=a.Pid,Name=a.Name};
                share.Ticks+=entry.Value;
            }
            return result.Values.OrderByDescending(x=>x.Ticks).ThenBy(x=>x.Pid).ToList();
        }

        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int info,IntPtr data,int bytes,out int used);
        // SystemProcessInformation (Win64). A single snapshot includes creation times
        // even for OS threads we cannot open. Never guess the owner of a recycled TID.
        internal static Dictionary<int,Owner> Threads(){
            var owners=new Dictionary<int,Owner>();
            for(int bytes=1024*1024;bytes<=128*1024*1024;bytes*=2){
                IntPtr buffer=Marshal.AllocHGlobal(bytes);
                try{
                    int used;
                    int status=NtQuerySystemInformation(5,buffer,bytes,out used);
                    if(status==unchecked((int)0xc0000004))continue;
                    if(status!=0||used>bytes||used<256)throw new InvalidOperationException();
                    for(int pos=0;pos<=used-256;){
                        IntPtr p=IntPtr.Add(buffer,pos);
                        int next=Marshal.ReadInt32(p),n=Marshal.ReadInt32(p,4);
                        int size=next==0?used-pos:next;
                        if(size<256||size>used-pos||n<0||n>(size-256)/80)throw new InvalidOperationException();
                        int pid=Marshal.ReadInt32(p,80);
                        int length=(ushort)Marshal.ReadInt16(p,56);
                        long ptr=Marshal.ReadIntPtr(p,64).ToInt64();
                        if(pid>0&&length>0&&ptr>=buffer.ToInt64()&&ptr<=buffer.ToInt64()+used-length){
                            string name=Marshal.PtrToStringUni(new IntPtr(ptr),length/2);
                            for(int j=0;j<n;j++){
                                IntPtr t=IntPtr.Add(p,256+80*j);
                                int id=Marshal.ReadInt32(t,48);
                                if(id>0&&Marshal.ReadInt32(t,40)==pid)
                                    owners[id]=new Owner{Pid=pid,Name=name,Born=Marshal.ReadInt64(t,16)};
                            }
                        }
                        if(next==0)break;
                        pos+=next;
                    }
                    if(owners.Count==0)throw new InvalidOperationException();
                    return owners;
                }finally{Marshal.FreeHGlobal(buffer);}
            }
            throw new InvalidOperationException();
        }
        public List<Share> Measure(){
            var before=Threads();
            int status=TraceSession.Record("CpuWatch-Core-"+Guid.NewGuid().ToString("N"),Guid.Empty,Count,5000,
                at=>Begin(at,5*Stopwatch.Frequency));
            if(status<0)throw new Win32Exception(-status);
            if(status>0)throw new InvalidOperationException(Lang.T("Windows потеряла события. Повторите замер.","Windows lost events. Please repeat the sample."));
            return Finish(before,Threads());
        }
    }

    sealed class CoreActivity:Form {
        readonly Label status;
        readonly Button measure;
        readonly ListBox list;
        readonly int number;
        readonly bool elevate;
        bool busy;
        CoreSample sample;
        public CoreActivity(string label,int number,bool helper){
            this.number=number;
#if !STORE
            elevate=!helper&&!ProcessControl.Admin();
#endif
            Ui.Setup(this,"CPU Watch · "+label,590,442);
            FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;
            Ui.Place(this,Ui.Label(Lang.T("Кто загружает ","What's using ")+label+"?",15,Style.Mint,true),16,10,365,38);
            measure=Ui.Place(this,Ui.Button(Lang.T("Замерить 5 с","Measure 5 s"),Measure,true),388,12,186,34);
            status=Ui.Place(this,Ui.Label("",10,Style.Ink),16,52,558,42);
            Ui.Place(this,Ui.Label(Lang.T("Процесс","Process"),10,Style.Muted,true),24,101,260,24);
            Ui.Place(this,Ui.Label("PID",10,Style.Muted,true),295,101,55,24);
            Ui.Place(this,Ui.Label(Lang.T("Доля ядра","Core share"),10,Style.Muted,true),374,101,190,24).TextAlign=ContentAlignment.MiddleRight;
            list=Ui.Place(this,new ListBox{DrawMode=DrawMode.OwnerDrawFixed,BorderStyle=BorderStyle.None,
                BackColor=Style.Panel,ForeColor=Style.Ink,IntegralHeight=false,AccessibleName=Lang.T("Процессы на ядре","Processes on core")},16,129,558,240);
            list.DrawItem+=Draw;
            Ui.Place(this,Ui.Label(Lang.T("Доля времени на ядре, включая возможные прерывания. Короткие и сменившиеся потоки могут попасть в «Не определено».",
                "Share of core time, possibly including interrupts. Short-lived or replaced threads may appear as unknown."),9,Style.Muted),16,376,558,56);
            if(elevate||number<0){
                foreach(Control c in Controls)if(c.Top>=100)c.Visible=false;
                ClientSize=new Size(590,110);
            }
            ResumeLayout(true);
            list.ItemHeight=Math.Max(20,list.Height/9);
            Shown+=(s,e)=>{
                if(number<0){
                    status.Text=Lang.T("Windows не сообщила точное соответствие ядер и потоков.","Windows did not provide an exact core mapping.");
                    measure.Enabled=false;
                }else if(elevate){
                    status.Text=Lang.T("На 5 секунд потребуется доступ администратора к событиям планировщика Windows. Замер в памяти, без записи на диск.",
                        "Windows scheduler events need administrator access for 5 seconds. The sample stays in memory.");
                }else Measure();
            };
            FormClosing+=(s,e)=>{if(busy&&e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
            KeyPreview=true;KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Escape)Close();};
        }
        internal static void RunHelper(string[] args){
            int index;
            if(args.Length!=3||!Int32.TryParse(args[1],out index)||index<0||index>=64||!ProcessControl.Admin())return;
            var cores=new CoreReader().Read(1,true);
            var core=cores.FirstOrDefault(c=>c.Number==index);
            using(var window=new CoreActivity(core==null?index.ToString("00"):core.Label,core==null?-1:index,true))
                Application.Run(window);
        }
        async void Measure(){
            if(busy)return;
            if(elevate){
                try{
                    using(Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--core-activity "+number+" --"+Lang.Code){
                        Verb="runas",UseShellExecute=true,WorkingDirectory=Environment.SystemDirectory})){}
                    Close();
                }catch(Win32Exception ex){status.Text=ex.NativeErrorCode==1223?Lang.T("Запрос отменён.","Request cancelled."):ex.Message;}
                return;
            }
            busy=true;measure.Enabled=false;list.Items.Clear();
            status.Text=Lang.T("Считаю время потоков на ядре · 5 с…","Measuring thread time on this core · 5 s…");
            try{
                var cpu=CoreReader.Processors(number);
                if(cpu==null||cpu.Length==0)throw new InvalidOperationException();
                sample=new CoreSample(cpu);
                var rows=await Task.Run(()=>sample.Measure());
                if(IsDisposed)return;
                ShowResult(sample,rows);
            }catch(Exception ex){
                if(!IsDisposed)status.Text=Lang.T("Замер недоступен · ","Sample unavailable · ")+ex.Message;
            }finally{
                busy=false;
                if(!IsDisposed){measure.Text=Lang.T("Повторить · 5 с","Repeat · 5 s");measure.Enabled=true;}
            }
        }
        static string Percent(double v){return v>0&&v<0.01?"<0.01%":v.ToString("0.##")+"%";}
        internal void ShowResult(CoreSample data,List<CoreSample.Share> rows){
            sample=data;
            list.BeginUpdate();
            try{
                list.Items.Clear();
                foreach(var row in rows)list.Items.Add(row);
            }finally{list.EndUpdate();}
            double k=100.0/data.Total;
            status.Text=Lang.T("Процессы ","Processes ")+Percent(k*rows.Sum(r=>r.Ticks))+
                Lang.T("   Простой ","   Idle ")+Percent(k*data.Idle)+
                Lang.T("   Не определено ","   Unknown ")+Percent(k*data.Unknown);
            if(data.Unknown==data.Total)status.Text=Lang.T("Нет надёжных данных о переключениях. Повторите замер.","No reliable switch data. Repeat the sample.");
        }
        void Draw(object sender,DrawItemEventArgs e){
            if(e.Index<0||e.Index>=list.Items.Count)return;
            var row=(CoreSample.Share)list.Items[e.Index];
            double percent=100.0*row.Ticks/sample.Total;
            Rectangle r=e.Bounds;
            var g=e.Graphics;
            using(var brush=new SolidBrush((e.State&DrawItemState.Selected)!=0?Style.Line:Style.Panel))g.FillRectangle(brush,r);
            int unit=r.Width/100;
            var flags=TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g,row.Name,list.Font,new Rectangle(r.Left+unit,r.Top,r.Width*47/100,r.Height),Style.Ink,flags);
            TextRenderer.DrawText(g,row.Pid.ToString(),list.Font,new Rectangle(r.Left+r.Width/2,r.Top,r.Width*16/100,r.Height),Style.Muted,flags);
            int start=r.Left+r.Width*66/100;
            for(int j=0;j<16;j++){
                using(var brush=new SolidBrush(j<Math.Round(percent*16/100)?Style.Mint:Style.Line))
                    g.FillRectangle(brush,start+j*unit,r.Top+r.Height/3,unit-1,r.Height/3);
            }
            TextRenderer.DrawText(g,Percent(percent),list.Font,new Rectangle(r.Right-r.Width/5,r.Top,r.Width/5-unit,r.Height),Style.Mint,flags|TextFormatFlags.Right);
        }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    // One five-second interval for every logical CPU. Only the selected physical
    // core contributes to the primary column and the idle/unknown counters.
    sealed class CoreSample {
        internal sealed class Owner {
            public int Pid;
            public string Name;
            public long Born,ProcessBorn;
        }
        internal sealed class Share {
            public int Pid,Tid;
            public string Name;
            public long Ticks,Born,ThreadBorn,ThreadTicks;
            public readonly long[] Other=new long[64];
            public Instance Target {get{return new Instance{Pid=Pid,Name=Name,Born=Born};}}
            public override string ToString(){return Name+"   PID "+Pid;}
        }
        sealed class Lane {
            public long At;
            public int Running=-1;
            public readonly Dictionary<int,long> Times=new Dictionary<int,long>();
            public void Credit(int tid,long duration){
                if(duration<=0)return;
                long value;Times.TryGetValue(tid,out value);Times[tid]=value+duration;
            }
        }
        readonly Lane[] lanes=new Lane[64];
        readonly int[] physical=new int[64];
        readonly long[] busy=new long[64],capacity=new long[64],missing=new long[64];
        readonly int selected;
        long begin,end;
        public long Total,Idle,Unknown;
        internal CoreSample(int[] cpus):this(new[]{new CoreInfo{Number=0,Siblings=cpus}},0){}
        internal CoreSample(CoreInfo[] cores,int number){
            selected=number;
            foreach(var core in cores)foreach(int id in core.Siblings){
                if(id<0||id>=64||lanes[id]!=null)throw new InvalidOperationException();
                lanes[id]=new Lane();physical[id]=core.Number;
            }
        }
        internal void Begin(long at,long duration){
            begin=at;end=at+duration;
            for(int i=0;i<lanes.Length;i++)if(lanes[i]!=null){
                lanes[i].At=at;capacity[physical[i]]+=duration;
            }
            Total=capacity[selected];
            if(Total<=0)throw new InvalidOperationException();
        }
        internal void Switch(int cpu,long time,int oldTid,int newTid){
            if(cpu<0||cpu>=lanes.Length)return;
            var lane=lanes[cpu];
            if(lane==null||time<begin||time<lane.At||lane.At>=end)return;
            long until=Math.Min(time,end);
            lane.Credit(lane.Running<0||lane.Running==oldTid?oldTid:-1,until-lane.At);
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
        void Seal(){
            foreach(var lane in lanes)if(lane!=null){
                lane.Credit(lane.Running,end-lane.At);
                lane.At=end;
            }
        }
        internal double Load(int core){
            return capacity[core]<=0||missing[core]!=0?-1:100.0*busy[core]/capacity[core];
        }
        internal double Portion(Share row,int core){return 100.0*row.Other[core]/capacity[core];}
        internal List<Share> Finish(Dictionary<int,Owner> before,Dictionary<int,Owner> after){
            Seal();
            var result=new Dictionary<int,Share>();
            var threadTime=new Dictionary<int,long>();
            // Visit the selected lanes first so no unrelated PID needs a row.
            foreach(int i in Enumerable.Range(0,64).Where(id=>lanes[id]!=null).OrderBy(id=>physical[id]!=selected)){
                int core=physical[i];
                foreach(var entry in lanes[i].Times){
                    int tid=entry.Key;long time=entry.Value;
                    if(tid==0){if(core==selected)Idle+=time;continue;}
                    if(tid<0)missing[core]+=time;else busy[core]+=time;
                    Owner a,b;
                    if(tid<0||!before.TryGetValue(tid,out a)||!after.TryGetValue(tid,out b)||
                        a.Pid!=b.Pid||a.Born!=b.Born||a.Born<=0||a.ProcessBorn!=b.ProcessBorn||a.Name!=b.Name){
                        if(core==selected)Unknown+=time;
                        continue;
                    }
                    Share row;
                    if(!result.TryGetValue(a.Pid,out row)){
                        if(core!=selected)continue;
                        result[a.Pid]=row=new Share{Pid=a.Pid,Name=a.Name,Born=a.ProcessBorn};
                    }
                    if(core!=selected){row.Other[core]+=time;continue;}
                    row.Ticks+=time;
                    long sum;threadTime.TryGetValue(tid,out sum);sum+=time;threadTime[tid]=sum;
                    if(sum>row.ThreadTicks){
                        row.ThreadTicks=sum;row.Tid=tid;row.ThreadBorn=a.Born;
                    }
                }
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
                                    owners[id]=new Owner{Pid=pid,Name=name,ProcessBorn=Marshal.ReadInt64(p,32),Born=Marshal.ReadInt64(t,16)};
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
        const int Milliseconds=5000;
        void Trace(){
            int status=TraceSession.Record("CpuWatch-Core-"+Guid.NewGuid().ToString("N"),Guid.Empty,Count,Milliseconds,
                at=>Begin(at,5*Stopwatch.Frequency));
            if(status<0)throw new Win32Exception(-status);
            if(status>0)throw new InvalidOperationException(Lang.T("Windows потеряла события. Повторите замер.","Windows lost events. Please repeat the sample."));
            Seal();
        }
        // The elevated collector can only produce a single read-only sample.
        // Process names, identity checks and actual scheduling hints stay in the monitor.
        internal void Write(BinaryWriter writer){
            Seal();
            writer.Write(end-begin);
            foreach(var lane in lanes){
                writer.Write(lane==null?-1:lane.Times.Count);
                if(lane==null)continue;
                foreach(var pair in lane.Times){writer.Write(pair.Key);writer.Write(pair.Value);}
            }
        }
        internal void Read(BinaryReader reader){
            long duration=reader.ReadInt64();
            if(duration!=5*Stopwatch.Frequency)throw new InvalidDataException();
            Begin(0,duration);
            int remaining=1000000;
            foreach(var lane in lanes){
                int n=reader.ReadInt32();
                if(lane==null&&n==-1)continue;
                if(lane==null||n<1||n>remaining)throw new InvalidDataException();
                remaining-=n;
                for(int j=0;j<n;j++){
                    int id=reader.ReadInt32();long time=reader.ReadInt64();
                    if(id< -1||time<=0||time>duration-lane.At)throw new InvalidDataException();
                    lane.Credit(id,time);lane.At+=time;
                }
                if(lane.At!=duration)throw new InvalidDataException();
            }
        }
        [DllImport("kernel32.dll")]
        static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle h,out int pid);
        internal static void Collect(string token){
            Guid check;
            if(!Guid.TryParseExact(token,"N",out check))return;
            try{
                using(var pipe=new NamedPipeClientStream(".","CpuWatch.Core."+token,PipeDirection.InOut,PipeOptions.Asynchronous,
                    System.Security.Principal.TokenImpersonationLevel.Identification)){
                    pipe.Connect(5000);
                    byte[] ready=new byte[1];
                    var request=pipe.ReadAsync(ready,0,1);
                    if(!request.Wait(5000)||request.Result!=1||ready[0]!=1)return;
                    var data=new CoreSample(CoreReader.PhysicalCores(),0);
                    using(var w=new BinaryWriter(pipe)){
                        try{data.Trace();}
                        catch(Win32Exception ex){w.Write(ex.NativeErrorCode);return;}
                        catch(InvalidOperationException){w.Write(-1);return;}
                        w.Write(0);data.Write(w);
                    }
                }
            }catch(Exception){Environment.ExitCode=1;}
        }
        public async Task<List<Share>> Measure(bool elevate){
            if(!elevate)return await Task.Run(()=>{
                var first=Threads();Trace();return Finish(first,Threads());
            });
            string token=Guid.NewGuid().ToString("N");
            using(var pipe=new NamedPipeServerStream("CpuWatch.Core."+token,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous))
            using(var helper=Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--core-activity "+token){
                Verb="runas",UseShellExecute=true,WorkingDirectory=Environment.SystemDirectory})){
                var connection=pipe.WaitForConnectionAsync();
                if(await Task.WhenAny(connection,Task.Delay(8000))!=connection)throw new TimeoutException();
                await connection;
                int pid;
                if(helper==null||!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid)||pid!=helper.Id)throw new InvalidDataException();
                var receive=Task.Run(()=>{
                    var first=Threads();pipe.WriteByte(1);
                    using(var r=new BinaryReader(pipe)){
                        int code=r.ReadInt32();
                        if(code<0)throw new InvalidOperationException(Lang.T("Windows потеряла события. Повторите замер.","Windows lost events. Please repeat the sample."));
                        if(code>0)throw new Win32Exception(code);
                        Read(r);
                    }
                    return Finish(first,Threads());
                });
                if(await Task.WhenAny(receive,Task.Delay(18000))!=receive)throw new TimeoutException();
                return await receive;
            }
        }
    }

    sealed class CoreActivity:Form {
        readonly Label status,detail,notice;
        readonly Button measure;
        readonly ListBox list;
        readonly int number;
        readonly bool elevate;
        readonly Size fullSize;
        readonly BalancePlanner planner;
        readonly ContextMenuStrip menu=new ContextMenuStrip();
        readonly ToolTip tip=new ToolTip{AutoPopDelay=18000,InitialDelay=250,ReshowDelay=100};
        bool busy;
        CoreSample sample;
        CoreInfo[] cores;
        CoreInfo source;
        readonly List<string> previews=new List<string>();
        public CoreActivity(string label,int number,BalancePlanner planner){
            this.number=number;this.planner=planner;
#if !STORE
            elevate=!ProcessControl.Admin();
#endif
            Ui.Setup(this,"CPU Watch · "+label,860,524);
            FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;
            Ui.Place(this,Ui.Label(Lang.T("Кто загружает ","What's using ")+label+"?",15,Style.Mint,true),16,10,365,38);
            measure=Ui.Place(this,Ui.Button(Lang.T("Замерить 5 с","Measure 5 s"),Measure,true),658,12,186,34);
            status=Ui.Place(this,Ui.Label("",10,Style.Ink),16,52,828,42);
            Ui.Place(this,Ui.Label(Lang.T("Процесс","Process"),10,Style.Muted,true),24,101,200,24);
            Ui.Place(this,Ui.Label("PID",10,Style.Muted,true),229,101,68,24);
            Ui.Place(this,Ui.Label(Lang.T("Доля ядра","Core share")+" "+label,10,Style.Mint,true),304,101,178,24);
            Ui.Place(this,Ui.Label(Lang.T("Другие ядра за 5 с","Other cores in 5 s"),10,Style.Tones[1],true),496,101,330,24);
            list=Ui.Place(this,new ListBox{DrawMode=DrawMode.OwnerDrawFixed,BorderStyle=BorderStyle.None,
                BackColor=Style.Panel,ForeColor=Style.Ink,IntegralHeight=false,AccessibleName=Lang.T("Процессы на ядре","Processes on core")},16,129,828,250);
            list.DrawItem+=Draw;
            detail=Ui.Place(this,Ui.Label("",9.5f,Style.Tones[1]),16,384,828,68);
            notice=Ui.Place(this,Ui.Label("",9.5f,Style.Muted),16,456,828,58);
            list.SelectedIndexChanged+=(s,e)=>Describe();
            list.MouseDown+=(s,e)=>{
                if(e.Button==MouseButtons.Right)list.SelectedIndex=list.IndexFromPoint(e.Location);
            };
            DarkMenu.Apply(menu);
            list.ContextMenuStrip=menu;
            menu.Opening+=(s,e)=>e.Cancel=!BuildMenu();
            Disposed+=(s,e)=>{tip.Dispose();menu.Dispose();if(planner!=null)planner.Changed-=HintsChanged;};
            if(planner!=null)planner.Changed+=HintsChanged;
            ResumeLayout(true);
            list.ItemHeight=Math.Max(20,list.Height/9);
            fullSize=ClientSize;
            if(elevate||number<0){
                foreach(Control c in Controls)if(c.Top>=status.Bottom)c.Visible=false;
                measure.Left=measure.Left*388/658;
                status.Width=status.Width*558/828;
                ClientSize=new Size(measure.Right+status.Left,status.Bottom+status.Left);
            }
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
            KeyPreview=true;KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Escape&&!menu.Visible)Close();};
        }
        void Expand(){
            if(list.Visible)return;
            var middle=new Point(Left+Width/2,Top+Height/2);
            ClientSize=fullSize;
            measure.Left=list.Right-measure.Width;status.Width=list.Width;
            foreach(Control c in Controls)c.Visible=true;
            var area=Screen.FromPoint(middle).WorkingArea;
            Location=new Point(Math.Max(area.Left,Math.Min(area.Right-Width,middle.X-Width/2)),
                Math.Max(area.Top,Math.Min(area.Bottom-Height,middle.Y-Height/2)));
        }
        async void Measure(){
            if(busy)return;
            busy=true;measure.Enabled=false;list.Items.Clear();previews.Clear();
            status.Text=Lang.T("Считаю время потоков на ядре · 5 с…","Measuring thread time on this core · 5 s…");
            notice.Text=detail.Text="";
            try{
                cores=CoreReader.PhysicalCores();
                source=cores.Single(c=>c.Number==number);
                sample=new CoreSample(cores,number);
                var rows=await sample.Measure(elevate);
                if(IsDisposed)return;
                ShowResult(sample,rows,cores);
            }catch(Exception ex){
                var native=ex as Win32Exception;
                if(!IsDisposed)status.Text=native!=null&&native.NativeErrorCode==1223?Lang.T("Запрос отменён.","Request cancelled."):
                    Lang.T("Замер недоступен · ","Sample unavailable · ")+ex.Message;
            }finally{
                busy=false;
                if(!IsDisposed){measure.Text=Lang.T("Повторить · 5 с","Repeat · 5 s");measure.Enabled=true;}
            }
        }
        static string Percent(double v){return v<0?"—":v>0&&v<0.01?"<0.01%":v.ToString("0.##")+"%";}
        IEnumerable<CoreInfo> Others(CoreSample.Share row){
            return cores.Where(c=>c.Number!=number&&row.Other[c.Number]>0)
                .OrderByDescending(c=>sample.Portion(row,c.Number)).ThenBy(c=>c.Number);
        }
        internal void ShowResult(CoreSample data,List<CoreSample.Share> rows,CoreInfo[] topology){
            sample=data;cores=topology;source=cores.Single(c=>c.Number==number);
            Expand();
            list.BeginUpdate();
            try{
                list.Items.Clear();previews.Clear();
                foreach(var row in rows){
                    var other=Others(row).Select(c=>c.Label).ToArray();
                    previews.Add(other.Length==0?"—":String.Join(" ",other.Take(6))+(other.Length>6?"  +"+(other.Length-6):""));
                    list.Items.Add(row);
                }
                if(rows.Count>0)list.SelectedIndex=0;
            }finally{list.EndUpdate();}
            double k=100.0/data.Total;
            status.Text=Lang.T("Процессы ","Processes ")+Percent(k*rows.Sum(r=>r.Ticks))+
                Lang.T("   Простой ","   Idle ")+Percent(k*data.Idle)+
                Lang.T("   Не определено ","   Unknown ")+Percent(k*data.Unknown);
            if(data.Unknown==data.Total)status.Text=Lang.T("Нет надёжных данных о переключениях. Повторите замер.","No reliable switch data. Repeat the sample.");
            notice.ForeColor=Style.Muted;
            notice.Text=Lang.T("ПКМ по процессу → выбрать ядро для самого активного потока. Все ядра останутся доступны. Проценты могут включать прерывания.",
                "Right-click a process to suggest a core for its busiest thread. All cores remain available. Percentages may include interrupts.");
        }
        void HintsChanged(){list.Invalidate();Describe();}
        void Describe(){
            var row=list.SelectedItem as CoreSample.Share;
            if(row==null){detail.Text="";return;}
            var parts=Others(row).Select(c=>c.Label+" "+Percent(sample.Portion(row,c.Number))).ToArray();
            string hint=planner==null?null:planner.ManualLabel(row.Target);
            string title=row.Name+"  ·  TID "+row.Tid+(hint==null?"":"  →  "+hint);
            string body=parts.Length==0?Lang.T("На других ядрах не замечен.","No activity observed on other cores."):String.Join("    ",parts);
            detail.Text=title+Environment.NewLine+body;
            tip.SetToolTip(detail,title+Environment.NewLine+String.Join(Environment.NewLine,
                parts.Select((v,i)=>new{v,i}).GroupBy(p=>p.i/5).Select(g=>String.Join("   ",g.Select(p=>p.v)))));
        }
        internal bool BuildMenu(){
            var row=list.SelectedItem as CoreSample.Share;
            if(busy||row==null||planner==null)return false;
            while(menu.Items.Count>0)menu.Items[0].Dispose();
            var target=row.Target;
            menu.Items.Add(row.Name.Replace("&","&&")+"   ·   PID "+row.Pid+"   ·   TID "+row.Tid).Enabled=false;
            menu.Items.Add(new ToolStripSeparator());
            string hint=planner.ManualLabel(target);
            if(hint!=null){
                menu.Items.Add(Lang.T("Отменить перенос на ","Undo move to ")+hint,null,(s,e)=>{
                    bool ok=planner.UndoManual(target);
                    notice.ForeColor=ok?Style.Mint:Style.Warn;
                    notice.Text=ok?Lang.T("Ручное предпочтение снято.","Manual hint removed."):
                        Lang.T("Не удалось вернуть предпочтение. Повторите отмену.","Could not restore the hint. Try undo again.");
                });
                return true;
            }
            int preferred=WorkerPreference.Preferred(row);
            if(preferred<0){
                menu.Items.Add(Lang.T("Поток завершён или недоступен","Thread ended or inaccessible")).Enabled=false;
                return true;
            }
            ulong mask=BalanceReport.AvailableMask();
            var move=new ToolStripMenuItem(Lang.T("Направить на другое ядро","Suggest another core"));
            DarkMenu.Apply(move.DropDown);
            foreach(var core in cores.OrderBy(c=>sample.Load(c.Number)<0?101:sample.Load(c.Number)).ThenBy(c=>c.Number)){
                int cpu=BalancePlanner.Destination(source,core,mask);
                if(cpu<0||!planner.CanMove(target,cpu))continue;
                var dest=core;
                string text=dest.Label+"    "+Percent(sample.Load(dest.Number));
                if(dest.Siblings.Contains(preferred)){
                    move.DropDownItems.Add(text+Lang.T("  · уже выбрано","  · already preferred")).Enabled=false;
                }else move.DropDownItems.Add(text,null,(s,e)=>MoveThread(row,dest));
            }
            if(move.DropDownItems.Count>0)menu.Items.Add(move);
            else{
                move.Dispose();
                menu.Items.Add(Lang.T("Нет доступных ядер для переноса","No available destination cores")).Enabled=false;
            }
            return true;
        }
        void MoveThread(CoreSample.Share row,CoreInfo dest){
            if(busy||row!=list.SelectedItem)return;
            string question=row.Name+"   ·   PID "+row.Pid+"   ·   TID "+row.Tid+"\n\n"+
                Lang.T("Предложить Windows ядро ","Suggest core ")+dest.Label+
                Lang.T(" для этого потока? Остальные ядра останутся доступны. Отмена через ПКМ или «Отменить все» в балансировке.",
                    " for this thread? All other cores stay available. Undo here or use Undo all in Core optimization.");
            if(MessageBox.Show(this,question,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            bool ok=false;
            try{ok=planner.Move(row,number,dest.Number);}
            catch(Win32Exception){}catch(InvalidOperationException){}catch(ArgumentException){}
            notice.ForeColor=ok?Style.Mint:Style.Warn;
            notice.Text=ok?"TID "+row.Tid+" → "+dest.Label+Lang.T(" · Windows приняла предпочтение. Повторите замер для проверки."," · Windows accepted the hint. Sample again to verify."):
                Lang.T("Перенос недоступен. Поток мог завершиться, иметь собственные ограничения, окно или уже предпочитать это ядро.",
                "Cannot move this thread. It may have exited, have restrictions or a window, or already prefer this core.");
        }
        void Draw(object sender,DrawItemEventArgs e){
            if(e.Index<0||e.Index>=list.Items.Count)return;
            var row=(CoreSample.Share)list.Items[e.Index];
            double percent=100.0*row.Ticks/sample.Total;
            Rectangle r=e.Bounds;
            var g=e.Graphics;
            bool marked=planner!=null&&planner.ManualLabel(row.Target)!=null;
            using(var brush=new SolidBrush((e.State&DrawItemState.Selected)!=0?Style.Line:Style.Panel))g.FillRectangle(brush,r);
            var flags=TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis;
            int w=list.Width;
            TextRenderer.DrawText(g,(marked?"→ ":"")+row.Name,list.Font,new Rectangle(w/100,r.Top,w*24/100,r.Height),marked?Style.Mint:Style.Ink,flags);
            TextRenderer.DrawText(g,row.Pid.ToString(),list.Font,new Rectangle(w*26/100,r.Top,w*9/100,r.Height),Style.Muted,flags);
            int start=w*35/100,unit=w/130;
            for(int j=0;j<15;j++){
                using(var brush=new SolidBrush(j<Math.Round(percent*15/100)?Style.Mint:Style.Line))
                    g.FillRectangle(brush,start+j*unit,r.Top+r.Height/3,unit-1,r.Height/3);
            }
            TextRenderer.DrawText(g,Percent(percent),list.Font,new Rectangle(w*46/100,r.Top,w/10,r.Height),Style.Mint,flags|TextFormatFlags.Right);
            TextRenderer.DrawText(g,previews[e.Index],list.Font,new Rectangle(w*58/100,r.Top,r.Width-w*59/100,r.Height),Style.Tones[1],flags);
        }
    }
}

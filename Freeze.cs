using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    // A late UI timer can indicate a stall, but cannot establish that the entire PC froze.
    sealed class DelayDetector {
        [DllImport("kernel32.dll")] static extern bool QueryUnbiasedInterruptTime(out long time);
        long wall,awake,last;
        public bool Tick(){
            long active;
            return QueryUnbiasedInterruptTime(out active)&&Observe(DateTime.UtcNow.Ticks,active);
        }
        public bool Observe(long now,long active){
            const long second=TimeSpan.TicksPerSecond;
            long elapsed=active-awake,delta=now-wall;
            bool delayed=awake!=0&&elapsed>=(Detector.Period+3)*second&&Math.Abs(delta-elapsed)<second
                &&(last==0||active-last>=120*second);
            wall=now;awake=active;
            if(delayed)last=active;
            return delayed;
        }
    }

    // The tray and a standalone diagnostics window can write the same two log files.
    static class EventJournal {
        public static void Locked(Action action){
            using(var mutex=new Mutex(false,@"Local\CpuWatch.EventJournal")){
                try{if(!mutex.WaitOne(750))throw new IOException("CPU Watch log is busy.");}
                catch(AbandonedMutexException){ /* Ownership passed to this thread. */ }
                try{action();}finally{mutex.ReleaseMutex();}
            }
        }
        public static void Append(string folder,DateTime now,string message){
            Locked(()=>{
                Directory.CreateDirectory(folder);
                var path=Path.Combine(folder,"events.log");
                if(File.Exists(path)&&new FileInfo(path).Length>1048576){
                    File.Copy(path,path+".previous",true);File.WriteAllText(path,"",Encoding.UTF8);
                }
                File.AppendAllText(path,now.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)+"   "+message+Environment.NewLine,Encoding.UTF8);
            });
        }
    }

    sealed class Freeze {
        public const int Window=120;
        public static string AnalysisTitle {get{return Lang.T("Разбор зависания","Freeze analysis");}}
        public sealed class Peak {
            public long Time,Value=-1,Share,Previous=-1;
            public string Name;
            public int Metric;
            public readonly List<long> Values=new List<long>();
            public string Format(long v){return Style.Format(v,Metric);}
            public bool High {get{return Metric==5?Value>=50*1024*1024:Value>=8500;}}
            public bool Spike {get{return Previous>=0&&(Metric==5?Value>=20*1024*1024&&Value>=Previous*3:Value-Previous>=3000);}}
            public Peak LatestChange;
            public void Add(Frame f,Frame prior){
                if(prior!=null&&f.T>prior.T&&f.T-prior.T<=15){
                    var latest=new Peak{Metric=Metric,Value=Read(f.V),Time=f.T,Previous=Read(prior.V)};
                    if(latest.Spike){
                        latest.Leader(f);LatestChange=latest;
                    }
                }
                long v=Read(f.V);
                Values.Add(v);
                if(v<=Value)return;
                Previous=prior!=null&&f.T>prior.T&&f.T-prior.T<=15?Read(prior.V):-1;
                Value=v;Time=f.T;Leader(f);
            }
            void Leader(Frame f){
                var leader=f.Rows.OrderByDescending(p=>Read(p.V)).FirstOrDefault();
                Share=leader==null?0:Read(leader.V);
                Name=Share>0?Evidence.Clean(leader.Name):null;
            }
            long Read(long[] v){return Metric!=5?v[Metric]:v[5]<0&&v[6]<0?-1:Math.Max(0,v[5])+Math.Max(0,v[6]);}
        }
        public readonly Peak[] Peaks={new Peak{Metric=0},new Peak{Metric=1},new Peak{Metric=5}};
        public readonly List<Signal> Lines=new List<Signal>();
        public string Finding;
        public int Samples,Errors,Starts,Stops;
        public bool Partial;
        public static Freeze Read(Archive db,long time,CancellationToken token){
            var log=Evidence.Windows(time-Window,time,token);
            var frames=new List<Frame>();
            var events=new List<Instance>();
            if(db!=null)try{
                foreach(var stamp in db.Plot(time-Window,time,0,null)){
                    token.ThrowIfCancellationRequested();
                    var f=db.At(stamp.Time);
                    if(f!=null)frames.Add(f);
                }
                events=db.Events(time-Window,time);
            }catch(OperationCanceledException){throw;}catch(Exception){log.Warnings.Add("archive");}
            var result=Analyze(time,frames,events,log.All);
            result.Partial=log.Warnings.Count!=0||db==null;
            return result;
        }
        static Signal Change(Instance p,long t,bool start,bool inferred){
            return new Signal{Time=t,Subject=Evidence.Clean(p.Name),Pid=p.Pid,
                Type=start?Lang.T("Запуск","Start"):inferred?Lang.T("Исчез","Gone"):Lang.T("Завершение","Exit"),
                Note=inferred?Lang.T("Нет в следующем замере","Absent at next sample"):"PID "+p.Pid};
        }
        public static Freeze Analyze(long time,List<Frame> frames,List<Instance> events,List<Signal> log){
            var r=new Freeze();
            long from=time-Window;
            var errors=log.Where(x=>x.Time>=from&&x.Time<=time).OrderByDescending(x=>x.Time).ToList();
            r.Errors=errors.Count;r.Lines.AddRange(errors);
            var trace=events.ToLookup(x=>x.Pid);
            var matched=RunMatch.Link(events,frames.Where(f=>f.T>=from&&f.T<=time).SelectMany(f=>f.Rows));
            var starts=new HashSet<string>(matched.Values.Select(p=>p.Key));
            foreach(var p in events){
                if(p.First/1000>=from&&p.First/1000<=time&&p.First>0){r.Lines.Add(Change(p,p.First/1000,true,false));r.Starts++;}
                if(p.Last/1000>=from&&p.Last/1000<=time&&p.Last>0){r.Lines.Add(Change(p,p.Last/1000,false,false));r.Stops++;}
            }
            var seen=new HashSet<string>();
            Frame prior=null;
            foreach(var f in frames.Where(x=>x.T>=from&&x.T<=time).OrderBy(x=>x.T)){
                r.Samples++;
                foreach(var peak in r.Peaks)peak.Add(f,prior);
                var keys=new HashSet<string>();
                foreach(var p in f.Rows){
                    keys.Add(p.Key);
                    if(!seen.Add(p.Key)||p.Born<116444736000000000L)continue;
                    long t=(p.Born-116444736000000000L)/10000000;
                    if(t<from||t>f.T||starts.Contains(p.Key))continue;
                    r.Lines.Add(Change(p,t,true,false));r.Starts++;
                }
                if(prior!=null&&f.T-prior.T<=15)foreach(var p in prior.Rows){
                    if(keys.Contains(p.Key)||trace[p.Pid].Any(x=>x.Last/1000>=prior.T&&x.Last/1000<=f.T+1&&RunMatch.SameName(x,p)&&(x.First==0||matched.ContainsKey(x)&&matched[x].Key==p.Key)))continue;
                    r.Lines.Add(Change(p,f.T,false,true));r.Stops++;
                }
                prior=f;
            }
            r.Lines.Sort((a,b)=>b.Time.CompareTo(a.Time));
            var error=errors.FirstOrDefault(x=>x.Id!=1001&&time-x.Time<=30);
            var busy=r.Peaks.SelectMany(p=>new[]{p,p.LatestChange}).Where(x=>x!=null&&(x.High||x.Spike)).OrderByDescending(x=>x.Time).FirstOrDefault();
            if(error!=null)r.Finding=Clock(error.Time)+"  "+error.Subject+" · "+error.Note+
                (error.Id==4101?Lang.T(". Перезапуск видеодрайвера мог прервать вывод изображения.",". A driver reset may have interrupted the display."):
                error.Id==129||error.Id==153?Lang.T(". Возможна задержка доступа к диску.",". Disk access may have stalled."):
                Lang.T(". Проверьте связь с подвисанием.",". Check whether this coincided with the freeze."));
            else if(busy!=null){
                string name=busy.Metric==5?Lang.T("Чтение и запись","Read and write"):Style.Titles[busy.Metric];
                r.Finding=Clock(busy.Time)+"  "+name+"  "+(busy.Spike?busy.Format(busy.Previous)+" → ":"")+busy.Format(busy.Value)+
                    (busy.Name==null?"":Lang.T(". Больше всего у ",". Top process ")+busy.Name+" ("+busy.Format(busy.Share)+")")+
                    (time-busy.Time>30?Lang.T(". Пик был более 30 с назад. Связь неясна.",". The peak was over 30 s earlier. The connection is uncertain."):
                    busy.Metric==5?Lang.T(". Ввод-вывод включает и сетевые операции.",". I/O can also include network activity."):
                    Lang.T(". Высокая нагрузка могла замедлить отклик.",". The load may have delayed the response."));
            }else r.Finding=r.Samples<2?Lang.T("Слишком мало замеров для сравнения. Проверьте события Windows ниже.","Too few samples to compare. Check the Windows events below."):
                Lang.T("Явного скачка нагрузки или другого сбоя рядом с событием не видно. Короткое подвисание могло попасть между замерами.","No clear load spike or other failure was found around this event. A brief freeze may have fallen between samples.");
            return r;
        }
        public static string Clock(long t){return Frame.Local(t).ToString("HH:mm:ss");}
    }

    sealed class FreezeWindow:Form {
        readonly CancellationTokenSource cancel=new CancellationTokenSource();
        readonly Label finding,status,count;
        readonly Label[] values=new Label[3],leaders=new Label[3];
        readonly Panel[] plots=new Panel[3];
        readonly ProcessGrid lines;
        readonly Button graph;
        public Action OpenGraph;
        void ReturnToList(){
            if(TopLevel)DialogResult=DialogResult.Cancel;
            else Close();
        }
        public bool Ready;
        public FreezeWindow(Archive db,long time){
            Ui.Setup(this,"CPU Watch · "+Freeze.AnalysisTitle,840,554);
            StartPosition=FormStartPosition.CenterParent;
            ShowInTaskbar=false;
            Ui.Place(this,Ui.Brand(),18,9,178,38);
            Ui.Place(this,Ui.Label(Freeze.AnalysisTitle,15,Style.Ink,true),205,9,244,38);
            var stamp=Ui.Place(this,Ui.Label(Frame.Local(time).ToString("dd MMM yyyy")+"   "+Freeze.Clock(time-Freeze.Window)+" — "+Freeze.Clock(time),10,Style.Muted),451,9,370,38);
            stamp.TextAlign=ContentAlignment.MiddleRight;
            stamp.Anchor=AnchorStyles.Top|AnchorStyles.Right;
            finding=Ui.Place(this,Ui.Label(Lang.T("Проверяю замеры и журналы Windows за две минуты…","Checking two minutes of samples and Windows logs…"),11,Style.Ink,true),18,52,804,66);
            finding.BackColor=Style.Panel;finding.Padding=new Padding(10,0,10,0);
            for(int i=0;i<3;i++){
                var color=Style.Tones[i==2?5:i];
                var tile=Ui.Place(this,new Panel{BackColor=Style.Panel},18+271*i,126,262,124);
                Ui.Place(tile,Ui.Label(i==2?Lang.T("Ввод/вывод","I/O"):Style.Titles[i],12,color,true),9,3,112,25);
                values[i]=Ui.Place(tile,Ui.Label("—",11,color,true),122,3,130,25);
                values[i].TextAlign=ContentAlignment.MiddleRight;
                values[i].Anchor=AnchorStyles.Top|AnchorStyles.Right;
                plots[i]=Ui.Place(tile,new Panel(),10,31,242,36);
                leaders[i]=Ui.Place(tile,Ui.Label("",9.5f,Style.Ink),9,69,245,52);
                plots[i].Anchor=leaders[i].Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right;
                plots[i].SizeChanged+=(s,e)=>((Panel)s).Invalidate();
            }
            count=Ui.Place(this,Ui.Label(Lang.T("События","Events"),10,Style.Mint,true),18,254,804,32);
            lines=Ui.Place(this,new ProcessGrid{ReadOnly=true,VirtualMode=true,MultiSelect=false,RowHeadersVisible=false,
                AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
                SelectionMode=DataGridViewSelectionMode.FullRowSelect,ScrollBars=ScrollBars.Vertical,
                BackgroundColor=Style.Panel,BorderStyle=BorderStyle.None,EnableHeadersVisualStyles=false,
                ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None,GridColor=Style.Line,
                CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill},18,288,804,154);
            lines.DefaultCellStyle=new DataGridViewCellStyle{BackColor=Style.Panel,ForeColor=Style.Ink,
                Padding=new Padding(4,0,4,0),SelectionBackColor=Color.FromArgb(39,80,92),SelectionForeColor=Style.Ink};
            lines.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{BackColor=Style.Line,SelectionBackColor=Style.Line,ForeColor=Style.Ink};
            lines.ColumnHeadersHeight=lines.Font.Height+10;
            lines.RowTemplate.Height=lines.Font.Height+8;
            var headers=new[]{Lang.T("Время","Time"),Lang.T("Событие","Event"),Lang.T("Процесс","Process"),Lang.T("Подробности","Details")};
            int[] weights={12,18,29,41},minimum={86,110,142,164};
            for(int i=0;i<headers.Length;i++)lines.Columns.Add(new DataGridViewTextBoxColumn{
                HeaderText=headers[i],FillWeight=weights[i],MinimumWidth=minimum[i],SortMode=DataGridViewColumnSortMode.NotSortable});
            lines.Columns[3].DefaultCellStyle.ForeColor=Style.Muted;
            status=Ui.Place(this,Ui.Label(Lang.T("Короткое зависание может попасть между замерами. Совпадение по времени не доказывает причину.","A short freeze can fall between samples. Timing alone cannot prove the cause."),9,Style.Muted),18,445,804,43);
            var back=Ui.Place(this,Ui.Button(Lang.T("← Назад","← Back"),ReturnToList,true),18,497,174,38);
            back.DialogResult=DialogResult.Cancel;CancelButton=back;
            graph=Ui.Place(this,Ui.Button(Lang.T("К графику","View graph"),()=>{if(OpenGraph!=null)OpenGraph();else DialogResult=DialogResult.OK;}),639,497,183,38);
            graph.Enabled=false;
            Ui.Place(this,Ui.Label(Lang.T("Esc  ·  К диагностике","Esc  ·  Diagnostics"),9,Style.Muted),208,497,216,38).Anchor=AnchorStyles.Bottom|AnchorStyles.Left;
            lines.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Bottom;
            finding.Anchor=count.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right;
            status.Anchor=AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
            back.Anchor=AnchorStyles.Bottom|AnchorStyles.Left;
            graph.Anchor=AnchorStyles.Bottom|AnchorStyles.Right;
            ResumeLayout(true);
            // Use the scaled content bounds for both the standalone and embedded views.
            int gap=Math.Max(1,finding.Left/2);
            finding.SizeChanged+=(s,e)=>FitCards(gap);
            FitCards(gap);
            var screen=Screen.FromControl(this).WorkingArea;
            var size=Size;
            MaximumSize=new Size(size.Width,0);
            MinimumSize=new Size(Math.Min(size.Width,screen.Width-12),Math.Min(size.Height,screen.Height-12));
            if(size.Height>screen.Height-12||size.Width>screen.Width-12)Size=MinimumSize;
            FormClosed+=(s,e)=>cancel.Cancel();
            Shown+=async(s,e)=>{
                var token=cancel.Token;
                try{
                    var result=await Task.Run(()=>Freeze.Read(db,time,token),token);
                    if(!token.IsCancellationRequested)Display(result);
                }catch(OperationCanceledException){}catch(Exception){
                    if(!token.IsCancellationRequested)finding.Text=Lang.T("Не удалось прочитать историю. Событие можно открыть позже.","Could not read history. Reopen the event later.");
                }
            };
        }
        protected override void Dispose(bool disposing){if(disposing&&!IsDisposed){cancel.Cancel();cancel.Dispose();}base.Dispose(disposing);}
        void FitCards(int gap){
            int span=finding.Width+gap;
            for(int i=0;i<plots.Length;i++){
                var tile=plots[i].Parent;
                int start=i*span/plots.Length,end=(i+1)*span/plots.Length;
                tile.SetBounds(finding.Left+start,tile.Top,Math.Max(1,end-start-gap),tile.Height);
            }
        }
        void Display(Freeze result){
            finding.Text=result.Finding;
            for(int i=0;i<3;i++){
                var p=result.Peaks[i];var plot=plots[i];var color=values[i].ForeColor;
                values[i].Text=p.Format(p.Value);
                leaders[i].Text=p.Value<0?Lang.T("Нет замеров","No samples"):
                    Lang.T("Пик в ","Peak at ")+Freeze.Clock(p.Time)+(p.Name==null?"":"  ·  "+p.Format(p.Share)+"\n"+p.Name);
                plot.Paint+=(s,e)=>{
                    using(var ink=new SolidBrush(color))
                    using(var dim=new SolidBrush(Style.Line)){
                        int height=plot.Height;
                        for(int j=0;j<p.Values.Count;j++){
                            long v=p.Values[j];if(v<0)continue;
                            int x=j*plot.Width/p.Values.Count,right=(j+1)*plot.Width/p.Values.Count;
                            for(int k=0;k<8;k++)e.Graphics.FillRectangle(v*8>k*(p.Metric==5?p.Value:10000)?ink:dim,x,height-(k+1)*height/8,Math.Max(1,right-x-2),Math.Max(1,height/8-1));
                        }
                    }
                };
                plot.Invalidate();
            }
            count.Text=String.Format(Lang.T("Замеров  {0}    Windows  {1}    Запуски  {2}    Завершились или исчезли  {3}","Samples  {0}    Windows  {1}    Starts  {2}    Exited or disappeared  {3}"),result.Samples,result.Errors,result.Starts,result.Stops);
            var rows=result.Lines;
            lines.CellValueNeeded+=(s,e)=>{
                if(rows.Count==0){if(e.ColumnIndex==2)e.Value=Lang.T("Событий не найдено","No events found");return;}
                var ev=rows[e.RowIndex];
                e.Value=e.ColumnIndex==0?Freeze.Clock(ev.Time):e.ColumnIndex==1?ev.Type:e.ColumnIndex==2?ev.Subject:ev.Note;
            };
            lines.CellFormatting+=(s,e)=>{
                if(e.ColumnIndex==1&&e.RowIndex>=0&&e.RowIndex<rows.Count)
                    e.CellStyle.ForeColor=rows[e.RowIndex].Id>0?Style.Warn:Style.Mint;
            };
            lines.CellToolTipTextNeeded+=(s,e)=>{
                if(e.RowIndex>=0&&e.RowIndex<rows.Count)e.ToolTipText=rows[e.RowIndex].Subject+" · "+rows[e.RowIndex].Note;
            };
            lines.RowCount=Math.Max(1,rows.Count);
            lines.ClearSelection();
            if(result.Partial)status.Text=Lang.T("Часть данных недоступна. ","Some data unavailable. ")+status.Text;
            graph.Enabled=result.Samples>0;
            Ready=true;
        }
    }
}

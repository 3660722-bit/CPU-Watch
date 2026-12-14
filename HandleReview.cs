using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    sealed class HandleTrend {
        public readonly List<Dot> Points;
        public readonly long Delta,Seconds;
        public readonly int Drops;
        public readonly bool Growing,Cycling,Forecast;
        public readonly double Hour;
        public string Rate {get{return Seconds<110?"—":Hour.ToString("+#,0;-#,0;0");}}
        public string Day {get{return Forecast?"≈ +"+(Hour*24).ToString("N0"):"—";}}
        public string Duration {get{return TimeSpan.FromSeconds(Seconds).ToString(Seconds>=86400?@"d\.hh\:mm\:ss":@"hh\:mm\:ss");}}
        public HandleTrend(List<Dot> samples){
            int start=0;
            for(int i=0;i<samples.Count;i++){
                if(samples[i].Value<0)start=i+1;
                else if(i>0&&(samples[i].Time<=samples[i-1].Time||samples[i].Time-samples[i-1].Time>25))start=i;
            }
            Points=start==0?samples:samples.GetRange(start,samples.Count-start);
            if(Points.Count<2)return;
            var first=Points[0];var last=Points.Last();
            Seconds=last.Time-first.Time;Delta=last.Value-first.Value;Hour=Delta*3600.0/Seconds;
            if(Seconds<110||Points.Count<12)return;
            // Count pronounced releases with hysteresis, ignoring single-handle jitter.
            long peak=first.Value,trough=first.Value,returnedPeak=0;
            long floor=Points.Min(v=>v.Value),ceiling=Points.Max(v=>v.Value);
            long step=Math.Max(100,(ceiling-floor)/5);
            int rises=0;
            bool falling=false;
            for(int i=1;i<Points.Count;i++){
                long v=Points[i].Value;
                if(v>Points[i-1].Value)rises++;
                if(!falling){
                    peak=Math.Max(peak,v);
                    if(peak-v>=step){Drops++;returnedPeak=peak;falling=true;trough=v;}
                }else{
                    trough=Math.Min(trough,v);
                    if(v-trough>=step){falling=false;peak=v;}
                }
            }
            // Compare low watermarks from four equal time slices. A repeated return
            // to the old range is distinct from a rising floor with periodic cleanup.
            long[] lows={long.MaxValue,long.MaxValue,long.MaxValue,long.MaxValue};
            foreach(var p in Points){
                int i=(int)Math.Min(3,(p.Time-first.Time)*4/Seconds);
                lows[i]=Math.Min(lows[i],p.Value);
            }
            long slack=Math.Max(12,(ceiling-floor)/20);
            bool climbs=lows[3]-lows[0]>=Math.Max(80,(ceiling-floor)/4)&&
                lows[1]+slack>=lows[0]&&lows[2]+slack>=lows[1]&&lows[3]+slack>=lows[2];
            Cycling=Drops>0&&!climbs&&last.Value<=returnedPeak+slack;
            // A release right at the last sample does not erase a steadily rising baseline.
            bool risingFloor=lows[3]-lows[0]>=(ceiling-floor)/2&&lows[1]>lows[0]&&lows[2]>lows[1]&&lows[3]>lows[2];
            Growing=!Cycling&&climbs&&rises>=6&&Delta>=200&&(last.Value>=ceiling-slack||risingFloor);
            // A forecast is only reasonable when both halves and the last quarter
            // are still growing. Do not extrapolate a startup burst or a sawtooth.
            long mid=Points[Points.Count/2].Value;
            Forecast=Growing&&Drops==0&&last.Value>=ceiling-slack&&Seconds>=900&&mid-first.Value>=Delta*.25&&
                last.Value-mid>=Delta*.25&&last.Value-Points[Points.Count*3/4].Value>=Delta*.08;
        }
        public string Verdict {
            get{
                if(Seconds<110||Points.Count<12)return Lang.T("Пока мало замеров. Для оценки нужно хотя бы две минуты непрерывной истории.","Too few samples. Allow at least two minutes of continuous history.");
                if(Cycling)return Lang.T("Счётчик возвращается к прежнему уровню. Признаков устойчивой утечки пока нет.","The count returns to its earlier range. No sustained leak pattern so far.");
                if(Growing)return Lang.T("Возможна утечка. Число открытых объектов растёт. Проверьте, продолжается ли рост в простое.","Possible leak. The open handle count is rising. Check whether it keeps rising at idle.");
                return Lang.T("Устойчивого роста не видно. Одиночный скачок ещё не говорит об утечке.","No sustained rise detected. A single jump does not establish a leak.");
            }
        }
        public static Instance Previous(IEnumerable<Instance> runs,Instance current){
            long born=(current.Born-116444736000000000L)/10000000;
            if(born<=0)return null;
            var prior=runs.Where(x=>x.Key!=current.Key&&String.Equals(x.Name,current.Name,StringComparison.OrdinalIgnoreCase)
                &&x.Born>0&&x.Born<current.Born&&x.Last<born).OrderByDescending(x=>x.Last).Take(2).ToList();
            if(prior.Count==0||prior.Count>1&&prior[1].Last>=prior[0].First)return null;
            if(runs.Any(x=>x.Key!=current.Key&&x.First<=current.Last&&x.Last>=current.First&&String.Equals(x.Name,current.Name,StringComparison.OrdinalIgnoreCase)))return null;
            return prior[0];
        }
    }

    sealed class HandleReview:Form {
        readonly Archive db;
        readonly Instance initial;
        readonly ComboBox runs;
        readonly Label verdict,observed,before,after,control,status;
        readonly Label[] values=new Label[4];
        readonly Timeline chart;
        readonly Button refresh,restart,stop,force,back,preference;
        readonly BalancePlanner planner;
        List<Instance> available=new List<Instance>();
        ProcessControl plan;
        ForceStop forcePlan;
        bool updating,acting;
        internal bool Ready;
        public HandleReview(Archive archive,Instance target,BalancePlanner balance=null){
            planner=balance;
            db=archive;initial=target;
            Ui.Setup(this,Lang.T("CPU Watch · Handles и управление","CPU Watch · Handles and controls"),868,610);
            ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;
            Ui.Place(this,Ui.Brand(),18,8,175,40);
            var heading=Ui.Place(this,Ui.Label(Lang.T("Handles и управление","Handles and controls"),15,Style.Ink,true),201,8,475,40);
            refresh=Ui.Place(this,Ui.Button(Lang.T("Обновить","Refresh"),()=>Read(true)),712,11,138,34);
            Ui.Place(this,Ui.Label(initial.Name,13,Style.Ink,true),18,53,384,34);
            runs=Ui.Place(this,Ui.Choice(),410,57,440,32);
            runs.SelectedIndexChanged+=(s,e)=>{if(!updating&&runs.SelectedIndex>=0)Read(false);};
            var names=new[]{Lang.T("Последний замер","Last count"),Lang.T("За период","Change"),Lang.T("В час","Per hour"),Lang.T("За 24 ч при том же темпе","Next 24h at this rate")};
            for(int i=0;i<4;i++){
                Color color=new[]{Style.Mint,Style.Tones[1],Style.Warn,Style.Tones[2]}[i];
                var box=Ui.Place(this,new Panel{BackColor=Style.Panel},18+202*i,95,i==3?226:195,67);
                Ui.Place(box,Ui.Label(names[i],10,color,true),10,2,i==3?207:178,25);
                values[i]=Ui.Place(box,Ui.Label("—",16,color,true),10,26,176,36);
            }
            observed=Ui.Place(this,Ui.Label("",9.5f,Style.Muted),18,164,832,30);
            float dpi;using(var g=CreateGraphics())dpi=g.DpiX/96;
            chart=Ui.Place(this,new Timeline(dpi),18,196,832,142);
            chart.Pick=t=>{chart.Selected=t;chart.Invalidate();};chart.Zoom=chart.Pick;chart.WheelZoom=(t,d)=>{};
            verdict=Ui.Place(this,Ui.Label("",10.5f,Style.Ink,true),18,342,832,47);
            Ui.Place(this,Ui.Label(Lang.T("Сравнение запусков за 24 ч · совпадение по имени","Runs in 24 hours · matched by name"),11,Style.Mint,true),18,391,832,27);
            before=Ui.Place(this,Ui.Label("",10,Style.Ink),18,421,832,27);
            after=Ui.Place(this,Ui.Label("",10,Style.Ink),18,449,832,27);
            before.BackColor=after.BackColor=Style.Panel;
            control=Ui.Place(this,Ui.Label("",9.5f,Style.Muted),18,479,832,33);
            status=Ui.Place(this,Ui.Label("",9.5f,Style.Warn),18,511,832,39);
            back=Ui.Place(this,Ui.Button(Lang.T("← Назад","← Back"),Close,true),18,554,98,37);
            back.DialogResult=DialogResult.Cancel;CancelButton=back;
            preference=Ui.Place(this,Ui.Button("",TogglePreference),124,554,217,37);
            preference.Visible=false;
            if(planner!=null){
                planner.Changed+=ShowPreference;
                Disposed+=(s,e)=>planner.Changed-=ShowPreference;
            }
            stop=Ui.Place(this,Ui.Button(Lang.T("Остановить…","Stop…"),()=>Act(false)),354,554,119,37);
            restart=Ui.Place(this,Ui.Button(Lang.T("Перезапустить…","Restart…"),()=>Act(true)),481,554,144,37);
            stop.ForeColor=Style.Warn;restart.ForeColor=Style.Mint;
            force=Ui.Place(this,Ui.Button(Lang.T("Принудительно завершить…","Force quit…"),ForceQuit),641,554,209,37);
            force.BackColor=Color.FromArgb(61,35,47);
            force.FlatAppearance.MouseOverBackColor=Color.FromArgb(88,37,48);
            force.ForeColor=force.FlatAppearance.BorderColor=Style.PriorityColor(4);
            foreach(var button in new[]{stop,restart,force})button.Paint+=DrawUnavailable;
            force.Enabled=restart.Enabled=stop.Enabled=false;
            Shown+=(s,e)=>Read(true);FormClosing+=(s,e)=>{if(acting&&e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
            ResumeLayout(true);
            var bounds=Screen.FromControl(this).WorkingArea;
            var original=Size;var viewport=ClientSize;
            var elements=Controls.Cast<Control>().ToDictionary(c=>c,c=>c.Bounds);
            MinimumSize=new Size(Math.Min(original.Width,bounds.Width-12),Math.Min(original.Height,bounds.Height-12));
            AutoScroll=original.Width>MinimumSize.Width||original.Height>MinimumSize.Height;
            if(AutoScroll)Size=MinimumSize;
            ClientSizeChanged+=(s,e)=>{
                if(WindowState==FormWindowState.Minimized)return;
                int dx=ClientSize.Width-viewport.Width,dy=ClientSize.Height-viewport.Height,k=0;
                foreach(var pair in elements){
                    var c=pair.Key;var r=pair.Value;
                    if(c==heading&&!TopLevel){r.X=elements[chart].X;r.Width=elements[refresh].X+dx-2*r.X;}
                    else if(c==chart){r.Width+=dx;r.Height+=dy;}
                    else if(c is Panel){
                        k=(int)Math.Round(((double)r.Left/viewport.Width*868-18)/202);
                        r.X+=dx*k/4;r.Width+=dx*(k+1)/4-dx*k/4;
                    }else{
                        if(r.Top>elements[chart].Top)r.Y+=dy;
                        if(c==refresh||c==restart||c==stop||c==force)r.X+=dx;
                        if(c==runs||r.Width>viewport.Width/2)r.Width+=dx;
                    }
                    c.Bounds=r;
                }
            };
        }
        static void DrawUnavailable(object sender,PaintEventArgs e){
            var button=(Button)sender;
            if(button.Enabled||SystemInformation.HighContrast)return;
            var rect=button.ClientRectangle;
            using(var brush=new SolidBrush(Style.Panel))e.Graphics.FillRectangle(brush,rect);
            using(var border=new Pen(Style.Line))e.Graphics.DrawRectangle(border,0,0,rect.Width-1,rect.Height-1);
            TextRenderer.DrawText(e.Graphics,button.Text,button.Font,rect,Style.Muted,
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
        }
        public static void ShowFor(Form form,Archive db,Instance item,BalancePlanner planner=null){
            var host=WorkspaceView.Find(form);
            if(host!=null){host.Process(db,item);return;}
            using(var w=new HandleReview(db,item,planner){Icon=form.Icon})w.ShowDialog(form);
        }
        Instance Current {get{return runs.SelectedIndex<0||runs.SelectedIndex>=available.Count?initial:available[runs.SelectedIndex];}}
        void ShowPreference(){
            if(planner==null||IsDisposed)return;
            var t=planner.Find(Current);
            var r=planner.Suggestion(Current);
            bool active=t!=null&&t.Running;
            preference.Visible=active||r!=null;
            preference.Enabled=!acting&&!updating&&(active||planner.CanStart(r));
            preference.Text=active?Lang.T("Отменить · ","Undo · ")+t.State:r==null?"":Lang.T("Предпочесть ","Prefer ")+r.Hint+Lang.T(" для потока"," for worker");
        }
        void TogglePreference(){
            var t=planner.Find(Current);
            if(t!=null&&t.Running)planner.Undo(Current);
            else{
                var r=planner.Suggestion(Current);
                if(r==null)return;
                planner.Start(r);
            }
            Close();
        }
        void Busy(bool value){
            runs.Enabled=refresh.Enabled=!value;
            stop.Enabled=!value&&plan!=null;
            restart.Enabled=stop.Enabled&&plan.CanRestart;
            force.Enabled=!value&&forcePlan!=null;
            back.Enabled=!acting;ShowPreference();
        }
        static string Caption(Instance run){
            if(run.First<=0)return "PID "+run.Pid+Lang.T(" · Ожидание первого замера"," · Waiting for first sample");
            return "PID "+run.Pid+"   ·   "+Frame.Local(run.First).ToString("dd MMM HH:mm:ss")+" — "+Frame.Local(run.Last).ToString("dd MMM HH:mm:ss");
        }
        static string Describe(string label,Instance p,HandleTrend trend){
            if(trend.Points.Count==0)return "  "+label+"   —";
            return "  "+label+"   PID "+p.Pid+"   ·   "+trend.Points[0].Value.ToString("N0")+" → "+trend.Points.Last().Value.ToString("N0")+
                "   ·   "+trend.Duration+"   ·   "+trend.Rate+Lang.T(" в час"," / hour");
        }
        async void Read(bool reload){
            var chosen=Current;
            if(db==null||chosen.Born<=0){
                refresh.Enabled=false;
                status.Text=Lang.T("Нет замеров этого запуска. Управление недоступно.","No samples for this run. Controls unavailable.");
                runs.Items.Add("PID "+chosen.Pid);runs.Enabled=false;
                return;
            }
            updating=true;Ready=false;plan=null;forcePlan=null;Busy(true);
            status.Text=Lang.T("Читаю историю…","Reading history…");
            try{
                var info=await Task.Run(()=>{
                    long now=Frame.Unix(DateTime.UtcNow),end=chosen.Last>0&&chosen.Last<now-86400?chosen.Last:now;
                    long from=end-86400;
                    var list=reload?db.NamedRuns(initial.Name,from,end):available;
                    var item=list.Find(p=>p.Key==chosen.Key);
                    if(item==null){
                        item=chosen;
                        if(reload)list.Insert(0,item);
                    }
                    var other=HandleTrend.Previous(list,item);
                    var trend=new HandleTrend(db.Plot(from,end,9,item));
                    var prev=other==null?null:new HandleTrend(db.Plot(from,end,9,other));
                    return new {list,item,trend,other,prev,action=ProcessControl.Resolve(item),forced=ForceStop.Resolve(item)};
                });
                if(IsDisposed)return;
                if(reload){
                    available=info.list;runs.Items.Clear();
                    runs.Items.AddRange(available.Select(p=>(object)Caption(p)).ToArray());
                    runs.SelectedIndex=available.IndexOf(info.item);
                }
                var h=info.trend;
                var points=h.Points;
                values[0].Text=points.Count==0?"—":points.Last().Value.ToString("N0");
                values[1].Text=points.Count<2?"—":h.Delta.ToString("+#,0;-#,0;0");
                values[2].Text=h.Rate;values[3].Text=h.Day;
                observed.Text=Lang.T("Непрерывно  ","Continuous  ")+h.Duration+Lang.T("    ·    Замеров  ","    ·    Samples  ")+points.Count+
                    Lang.T("    ·    Заметных снижений  ","    ·    Significant drops  ")+h.Drops;
                chart.LoadData(points,points.Count==0?0:points[0].Time,points.Count==0?1:Math.Max(points[0].Time+1,points.Last().Time),9,0);
                verdict.ForeColor=h.Growing?Style.Warn:h.Cycling?Style.Mint:Style.Ink;
                verdict.Text=h.Verdict;
                before.Text=info.prev==null?Lang.T("  Предыдущий запуск не найден или одновременно работало несколько экземпляров.","  No prior run or multiple instances overlapped."):
                    Describe(Lang.T("Предыдущий","Previous"),info.other,info.prev);
                after.Text=Describe(Lang.T("Выбранный ","Selected"),info.item,h);
                plan=info.action;forcePlan=info.forced;
                control.Text=plan!=null?plan.Label:forcePlan!=null?
                    Lang.T("Нет окна для обычного закрытия и доступной службы для перезапуска.","No window to close normally and no available service to restart."):
                    Lang.T("Управление этим запуском недоступно.","Controls are unavailable for this run.");
                status.Text=plan!=null&&plan.Parent?Lang.T("Остановка и перезапуск относятся к службе. Процесс может продолжить работу.","Stop and restart affect the owner service. The selected process may keep running."):
                    forcePlan!=null&&forcePlan.Razer?Lang.T("После завершения процесса некоторые функции Razer могут временно перестать работать.","Some Razer device features may temporarily stop working if you end this process."):
                    h.Forecast?Lang.T("Прогноз приблизительный. По графику нельзя точно установить причину роста.","This estimate assumes the rate stays the same. The chart cannot establish the cause."):
                    Lang.T("Прогноз доступен при устойчивом росте от 15 минут.","Forecast requires at least 15 minutes of consistent growth.");
                Ready=true;
            }catch(Exception ex){if(!IsDisposed)status.Text=ex.Message;}
            finally{updating=false;if(!IsDisposed)Busy(false);}
        }
        void Act(bool relaunch){
            var target=plan;
            if(target!=null)Confirm(target.Question(relaunch),()=>target.Execute(relaunch));
        }
        void ForceQuit(){
            var target=forcePlan;
            if(target!=null)Confirm(target.Question(),target.Execute);
        }
        async void Confirm(string question,Func<string> execute){
            if(acting||updating)return;
            if(MessageBox.Show(this,question,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            acting=true;Busy(true);
            status.Text=Lang.T("Ожидаю ответа Windows…","Waiting for Windows…");
            try{
                var result=await Task.Run(execute);
                if(!IsDisposed){
                    status.Text=result;plan=null;forcePlan=null;
                    control.Text=Lang.T("Нажмите «Обновить», чтобы проверить доступные действия.","Refresh to check available actions.");
                }
            }finally{acting=false;if(!IsDisposed)Busy(false);}
        }
    }
}

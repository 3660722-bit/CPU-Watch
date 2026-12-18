using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    // Read physical disks only while Performance or Disk & network is visible.
    // The per-process I/O fields in the archive can also include network activity.
    sealed class DiskSample {
        internal readonly Dictionary<string,long[]> disks=new Dictionary<string,long[]>();
        readonly long stamp=Stopwatch.GetTimestamp();
        public static DiskSample Read(){
            try{
                var snap=new DiskSample();
                using(var query=new PdhCounters("PhysicalDisk","Disk Read Bytes/sec","Disk Write Bytes/sec"))
                    query.Read((i,name,total)=>{
                        long[] pair;
                        if(!snap.disks.TryGetValue(name,out pair))snap.disks.Add(name,pair=new long[]{-1,-1});
                        pair[i]=total;
                    });
                return snap.disks.Count>0?snap:null;
            }catch(Exception){return null;}
        }
        public long Rate(DiskSample before,int field){
            if(before==null||before.disks.Count!=disks.Count)return -1;
            double seconds=(stamp-before.stamp)/(double)Stopwatch.Frequency;
            if(seconds<.25||seconds>25)return -1;
            long sum=0;
            foreach(var d in disks){
                long[] prev;
                if(!before.disks.TryGetValue(d.Key,out prev)||prev[field]<0||d.Value[field]<prev[field])return -1;
                sum+=d.Value[field]-prev[field];
            }
            return (long)Math.Round(sum/seconds);
        }
    }

    sealed class TaskCenter:Form {
        readonly Archive archive;
        readonly float scale;
        readonly Button[] tabs=new Button[4];
        readonly IoView io;
        readonly Panel charts=new MonitorPanel(),lists=new MonitorPanel();
        readonly Label summary,footer;
        readonly Button refresh,manage,back,newTask,windows,serviceProcess,actions;
        bool acting;
        readonly DataGridView grid=new DataGridView();
        readonly TextBox search=new TextBox();
        readonly Timeline[] plots=new Timeline[6];
        readonly Label[] titles=new Label[6];
        readonly int[] metrics={0,1,2,3,5,6};
        readonly List<Dot>[] series=Enumerable.Range(0,6).Select(i=>new List<Dot>()).ToArray();
        readonly Func<Frame> latest;
        readonly Action<Instance> focusProcess;
        List<TaskItem> items=new List<TaskItem>();
        int page=-1,request;
        DiskSample previous;
        bool pending;
        long end;
        int S(int n){return (int)Math.Round(n*scale);}
        public TaskCenter(Archive db,float dpi,Func<Frame> current,Action<Instance> focus){
            archive=db;scale=dpi;latest=current;focusProcess=focus;
            AutoScaleMode=AutoScaleMode.None;BackColor=Style.Bg;ForeColor=Style.Ink;
            Font=new Font("Consolas",9.5f);Text="CPU Watch · "+TaskActions.Title;
            ClientSize=new Size(S(1100),S(630));
            string[] names={Lang.T("Производительность","Performance"),Lang.T("Автозагрузка","Startup apps"),Lang.T("Службы","Services"),Lang.T("Диск и сеть","Disk & network")};
            for(int i=0;i<tabs.Length;i++){
                int n=i;
                tabs[i]=Ui.Button(names[i],()=>SelectPage(n));tabs[i].Name="taskTab"+i;
                Controls.Add(tabs[i]);
            }
            windows=Ui.Button(Lang.T("Диспетчер задач","Task Manager"),()=>Open(Path.Combine(Environment.SystemDirectory,"Taskmgr.exe")));
            newTask=Ui.Button(TaskActions.NewTitle,()=>TaskActions.Launch(this),true);
            back=Ui.Button(Lang.T("← Назад","← Back"),Close);
            summary=Ui.Label("",10,Style.Ink,true);
            footer=Ui.Label("",9,Style.Muted);
            io=new IoView(dpi,focusProcess){Visible=false};
            Controls.Add(io);
            Controls.AddRange(new Control[]{windows,newTask,back,summary,footer,charts,lists});
            for(int i=0;i<6;i++){
                int metric=metrics[i];
                var chart=plots[i]=new Timeline(scale){Metric=metric,Pick=SelectPoint,Zoom=SelectPoint,WheelZoom=delegate{},CompactAxes=true};
                titles[i]=Ui.Label("",11,Style.Tones[metric],true);titles[i].BackColor=Style.Panel;
                charts.Controls.Add(chart);charts.Controls.Add(titles[i]);
            }
            refresh=Ui.Button(Lang.T("Обновить","Refresh"),Reload);
            manage=Ui.Button("",()=>Open(page==1?"ms-settings:startupapps":Path.Combine(Environment.SystemDirectory,"services.msc")));
            serviceProcess=Ui.Button(Lang.T("К процессу","Go to process"),FocusService);
            actions=Ui.Button(Lang.T("Действия ▾","Actions ▾"),()=>ServiceMenu(actions,new Point(0,actions.Height)));
            search.BackColor=Style.Line;search.ForeColor=Style.Ink;search.BorderStyle=BorderStyle.FixedSingle;
            search.AccessibleName=Lang.T("Поиск","Search");search.TextChanged+=(s,e)=>Filter();
            lists.Controls.AddRange(new Control[]{search,refresh,manage,serviceProcess,actions,grid});
            grid.ReadOnly=true;grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.AllowUserToResizeRows=grid.AllowUserToResizeColumns=false;
            grid.MultiSelect=false;grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;grid.RowHeadersVisible=false;
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
            grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight=S(32);grid.RowTemplate.Height=S(27);grid.ScrollBars=ScrollBars.Vertical;
            grid.EnableHeadersVisualStyles=false;grid.BorderStyle=BorderStyle.None;grid.GridColor=Style.Line;
            grid.BackgroundColor=Style.Panel;grid.DefaultCellStyle.BackColor=Style.Panel;grid.DefaultCellStyle.ForeColor=Style.Ink;
            grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(32,64,79);grid.DefaultCellStyle.SelectionForeColor=Style.Mint;
            grid.ColumnHeadersDefaultCellStyle.BackColor=Style.Line;grid.ColumnHeadersDefaultCellStyle.ForeColor=Style.Ink;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor=Style.Line;grid.ColumnHeadersDefaultCellStyle.WrapMode=DataGridViewTriState.False;
            grid.CellMouseClick+=(s,e)=>{
                if(e.Button!=MouseButtons.Right||page!=2||e.RowIndex<0||e.ColumnIndex<0)return;
                grid.CurrentCell=grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
                ServiceMenu(grid,grid.PointToClient(Cursor.Position));
            };
            grid.SelectionChanged+=(s,e)=>Selection();
            grid.CellDoubleClick+=(s,e)=>{if(e.RowIndex<0)return;
                if(page==2){FocusService();return;}
                var item=Selected;
                if(item!=null&&item.FileName!=null&&item.FileName.Length>3&&item.FileName[1]==':'&&
                   ProcessMenu.ShowProperties(Handle,item.FileName))return;
                footer.Text=Lang.T("Не удалось проверить путь к файлу.","Could not verify the file path.");};
            Resize+=(s,e)=>Arrange();
            VisibleChanged+=(s,e)=>{previous=null;if(!Visible){request++;io.Reset();}else if(page<0)SelectPage(0);else if(page==0)StartPlots();else if(page==3)UpdatePlots(latest());else Reload();};
        }
        void Open(string path){
            try{using(Process.Start(new ProcessStartInfo(path){UseShellExecute=true})){}}
            catch(Exception ex){footer.Text=ex.Message;}
        }
        void Arrange(){
            int w=ClientSize.Width,h=ClientSize.Height,pad=S(16),gap=S(8);
            int x=pad;
            for(int i=0;i<tabs.Length;i++){
                int width=S(i==0?168:i==1?145:i==2?95:135);
                tabs[i].SetBounds(x,S(10),width,S(34));x+=width+gap;
            }
            int available=w-pad-x-gap;
            int taskWidth=Math.Min(S(158),available*46/100);
            newTask.SetBounds(w-pad-taskWidth,S(10),taskWidth,S(34));
            windows.SetBounds(Math.Max(x,newTask.Left-gap-S(168)),S(10),Math.Min(S(168),available-taskWidth),S(34));
            summary.SetBounds(pad,S(50),w-2*pad,S(26));
            lists.SetBounds(pad,S(83),w-2*pad,Math.Max(1,h-S(140)));charts.Bounds=lists.Bounds;
            io.SetBounds(pad,S(52),w-2*pad,Math.Max(1,h-S(109)));
            back.SetBounds(pad,h-S(44),S(123),S(32));
            footer.SetBounds(back.Right+gap,back.Top,w-back.Right-pad-gap,S(32));
            int cw=(charts.Width-gap)/2,ch=(charts.Height-gap*2)/3;
            for(int i=0;i<6;i++){
                int left=i%2*(cw+gap),top=i/2*(ch+gap);
                titles[i].SetBounds(left,top,cw,S(26));
                plots[i].SetBounds(left,top+S(26),cw,Math.Max(1,ch-S(26)));
            }
            manage.SetBounds(lists.Width-S(241),0,S(241),S(31));
            serviceProcess.SetBounds(manage.Left-gap-S(162),0,S(162),S(31));
            actions.SetBounds(serviceProcess.Left-gap-S(130),0,S(130),S(31));
            refresh.SetBounds((page==2?actions.Left:manage.Left)-gap-S(126),0,S(126),S(31));
            search.SetBounds(0,S(4),Math.Max(1,refresh.Left-gap),search.PreferredHeight);
            grid.SetBounds(0,S(42),lists.Width,Math.Max(1,lists.Height-S(42)));
        }
        internal void SelectPage(int n){
            if(page==n)return;
            request++;page=n;previous=null;
            for(int i=0;i<tabs.Length;i++){
                tabs[i].ForeColor=i==n?Style.Mint:Style.Ink;
                tabs[i].FlatAppearance.BorderColor=i==n?Style.Mint:Ui.ButtonEdge;
            }
            charts.Visible=n==0;lists.Visible=n==1||n==2;summary.Visible=n!=3;io.Visible=n==3;
            if(n!=3)io.Reset();
            actions.Visible=serviceProcess.Visible=n==2;
            Arrange();
            if(n==0){StartPlots();return;}
            if(n==3){
                footer.Text=Lang.T("Выбор устройства меняет графики. Таблица по всем устройствам. Двойной щелчок — история процесса.","Device selectors affect charts only. The table covers all devices. Double-click for process history.");
                UpdatePlots(latest());return;
            }
            items.Clear();search.Clear();grid.Columns.Clear();
            string[] columns=n==1?new[]{Lang.T("Имя","Name"),Lang.T("Источник","Source"),Lang.T("Статус","Status"),Lang.T("Файл","File")}:
                new[]{Lang.T("Служба","Service"),"PID",Lang.T("Статус","Status"),Lang.T("Запуск","Start mode"),Lang.T("Описание","Description")};
            int[] weights=n==1?new[]{25,19,18,38}:new[]{26,9,16,14,35};
            for(int i=0;i<columns.Length;i++){
                var c=grid.Columns[grid.Columns.Add("field"+i,columns[i])];c.FillWeight=weights[i];
                c.Resizable=DataGridViewTriState.False;
                if(n==2&&i==1)c.ValueType=typeof(int);
            }
            manage.Text=n==1?Lang.T("Настроить в Windows","Windows startup settings"):Lang.T("Службы Windows","Windows Services");
            Reload();
        }
        bool Active(int id){return !IsDisposed&&!Disposing&&Visible&&id==request;}
        async void StartPlots(){
            int id=++request;end=Frame.Unix(DateTime.UtcNow);
            foreach(var s in series)s.Clear();
            footer.Text=Lang.T("5 минут  ·  Счётчики физических дисков работают только на этой странице.","5 minutes  ·  Physical disk counters run only on this page.");
            UpdatePlots(latest());
            if(archive==null)return;
            long to=end;
            try{
                var data=await Task.Run(()=>Enumerable.Range(0,4).Select(i=>archive.Plot(to-300,to,i,null)).ToArray());
                if(!Active(id))return;
                for(int i=0;i<4;i++){
                    var s=series[i];long first=s.Count>0?s[0].Time:to+1;
                    s.InsertRange(0,data[i].Where(d=>d.Time<first&&d.Time>=end-300));
                }
                Draw();
            }catch(Exception ex){if(Active(id))footer.Text=ex.Message;}
        }
        static void Add(List<Dot> s,long t,long v){
            if(s.Count==0||s[s.Count-1].Time<t)s.Add(new Dot(t,v));
            s.RemoveAll(d=>d.Time<t-300);
        }
        internal async void UpdatePlots(Frame frame){
            if(!Visible||(page!=0&&page!=3)||IsDisposed||WindowState==FormWindowState.Minimized||
                (TopLevelControl is Form&&((Form)TopLevelControl).WindowState==FormWindowState.Minimized))return;
            if(page==3){io.UpdateSample(frame);return;}
            long now=Frame.Unix(DateTime.UtcNow);
            end=now;
            if(frame!=null&&frame.T>=now-300){
                for(int i=0;i<4;i++)Add(series[i],frame.T,frame.V[i]);
                summary.Text=Frame.Local(frame.T).ToString("HH:mm:ss")+"    "+Lang.T("Процессы","Processes")+"  "+frame.Rows.Count+
                    "    Threads  "+Style.Format(frame.V[7],7)+"    Handles  "+Style.Format(frame.V[9],9)+
                    (frame.TotalKiB>0?"    RAM  "+Style.Format(frame.V[2],2)+" / "+Style.Format(frame.TotalKiB,2):"");
            }else summary.Text=Lang.T("Собираю замер…","Collecting a sample…");
            Draw();
            if(pending||series[4].Any(d=>d.Time==now))return;
            int id=request;pending=true;
            try{
                var disk=await Task.Run(()=>DiskSample.Read());
                if(!Active(id))return;
                for(int i=0;i<2;i++)Add(series[4+i],now,disk==null?-1:disk.Rate(previous,i));
                previous=disk;Draw();
            }finally{pending=false;}
        }
        void SelectPoint(long t){
            foreach(var plot in plots){plot.Selected=plot.Selected==t?0:t;plot.Invalidate();}
        }
        void Draw(){
            for(int i=0;i<6;i++){
                var s=series[i];int k=metrics[i];
                string label=i==4?Lang.T("Диски · чтение","Disk read"):i==5?Lang.T("Диски · запись","Disk write"):Style.Titles[k];
                string value=Style.Format(s.Count==0?-1:s.Last().Value,k);
                if(i>=4&&s.Count<2&&(s.Count==0||previous!=null))value=Lang.T("Ожидаю второй замер…","Waiting for second sample…");
                titles[i].Text="  "+label+"    "+value;
                plots[i].AccessibleName=titles[i].Text;
                plots[i].LoadData(s,end-300,end,k,plots[i].Selected);
            }
        }
        TaskItem Selected {get{return grid.CurrentRow==null?null:grid.CurrentRow.Tag as TaskItem;}}
        void ServiceMenu(Control origin,Point location){
            var item=Selected;
            if(item==null||acting)return;
            var menu=new ContextMenuStrip{Font=Font,ShowImageMargin=false};
            DarkMenu.Apply(menu);
            menu.Closed+=(s,e)=>{
                if(!IsDisposed&&IsHandleCreated)BeginInvoke(new Action(menu.Dispose));
                else menu.Dispose();
            };
            menu.Items.Add(new ToolStripLabel(item.Name.Replace("&","&&")){ForeColor=Style.Mint});
            string denied=Lang.T("Нет прав или требуется управление через Windows.","Unavailable here. Use Windows Services.");
            bool stop=item.CanStop&&item.Run!=null&&ProcessControl.CanControl(item.Name,0x24);
            bool start=item.CanStart&&ProcessControl.CanControl(item.Name,0x14);
            ProcessMenu.AddCommand(menu,Lang.T("Запустить…","Start…"),!item.On&&start?(Action)(()=>ChangeService(item,false)):null,denied);
            ProcessMenu.AddCommand(menu,Lang.T("Перезапустить…","Restart…"),stop&&start?(Action)(()=>ChangeService(item,true)):null,denied);
            ProcessMenu.AddCommand(menu,Lang.T("Остановить…","Stop…"),stop?(Action)(()=>ChangeService(item,false)):null,denied);
            ProcessMenu.AddCommand(menu,Lang.T("Копировать имя","Copy name"),()=>Clipboard.SetText(item.Name));
            menu.Show(origin,location);
        }
        async void ChangeService(TaskItem item,bool restart){
            if(acting||page!=2)return;
            int id=request;
            acting=true;actions.Enabled=false;
            try{
                ProcessControl plan=null;
                string question;
                if(item.On){
                    plan=await Task.Run(()=>ProcessControl.Resolve(item.Run));
                    if(!Active(id))return;
                    if(plan==null||plan.Parent||plan.Service!=item.Name||(restart&&!plan.CanRestart)){
                        footer.Text=Lang.T("Процесс изменился. Обновите данные.","Process changed. Refresh the data.");return;
                    }
                    question=plan.Question(restart)+"\nPID "+item.Run.Pid;
                }else question=Lang.T("Запустить службу?","Start service?")+"\n\n"+item.Name+"  ·  "+item.Cells[4];
                if(!TaskActions.Confirm(this,question))return;
                footer.Text=Lang.T("Обновление…","Refreshing…");
                string outcome=await Task.Run(()=>plan==null?item.StartService():plan.Execute(restart,false));
                if(Active(id)){Reload();footer.Text=item.Name+"  ·  "+outcome;}
            }catch(Exception ex){if(Active(id))footer.Text=ex.Message;}
            finally{acting=false;if(!IsDisposed)Selection();}
        }
        void FocusService(){
            var item=Selected;
            if(item!=null&&item.Run!=null&&ProcessMenu.ImagePath(item.Run)!=null)focusProcess(item.Run);
            else footer.Text=Lang.T("Процесс изменился. Обновите данные.","Process changed. Refresh the data.");
        }
        async void Reload(){
            int id=++request,n=page;
            refresh.Enabled=false;items.Clear();grid.Rows.Clear();summary.Text=Lang.T("Обновление…","Refreshing…");
            footer.Text=n==1?Lang.T("Run и папки автозагрузки. Включение и отключение — в параметрах Windows.","Run entries and startup folders. Enable or disable items in Windows Settings."):
                Lang.T("ПКМ — действия в пределах прав Windows. Двойной щелчок — график процесса.","Right-click for permitted actions. Double-click for the process graph.");
            try{
                var data=await Task.Run(()=>n==1?TaskItem.Startup():TaskItem.Services());
                if(Active(id)){items=data;Filter();}
            }catch(Exception ex){if(Active(id))summary.Text=ex.Message;}
            finally{if(Active(id))refresh.Enabled=true;}
        }
        void Selection(){
            serviceProcess.Enabled=Selected!=null&&Selected.Run!=null;
            actions.Enabled=!acting&&Selected!=null;
        }
        void Filter(){
            grid.Rows.Clear();
            if(grid.Columns.Count==0)return;
            string q=search.Text.Trim();
            grid.SuspendLayout();
            try{
                foreach(var item in items){
                    if(q.Length>0&&!item.Cells.Any(v=>v!=null&&v.ToString().IndexOf(q,StringComparison.CurrentCultureIgnoreCase)>=0))continue;
                    var row=grid.Rows[grid.Rows.Add(item.Cells)];row.Tag=item;
                    row.Cells[2].Style.ForeColor=item.On?Style.Mint:Style.Muted;
                }
            }finally{grid.ResumeLayout();}
            Selection();
            summary.Text=Lang.T("Поиск","Search")+"   ·   "+grid.RowCount+" / "+items.Count+"    "+DateTime.Now.ToString("HH:mm:ss");
        }
    }
}

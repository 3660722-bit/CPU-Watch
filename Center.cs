using System.Text;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    // A 5 x 7 LED readout. Keep the actual text available to accessibility clients.
    sealed class MatrixNumber:Label {
        static readonly byte[][] digits={
            new byte[]{14,17,19,21,25,17,14},new byte[]{4,12,4,4,4,4,14},
            new byte[]{14,17,1,2,4,8,31},new byte[]{30,1,1,14,1,1,30},
            new byte[]{2,6,10,18,31,2,2},new byte[]{31,16,16,30,1,1,30},
            new byte[]{14,16,16,30,17,17,14},new byte[]{31,1,2,4,8,8,8},
            new byte[]{14,17,17,14,17,17,14},new byte[]{14,17,17,15,1,1,14}
        };
        public MatrixNumber(){AutoSize=false;DoubleBuffered=true;ResizeRedraw=true;}
        protected override void OnPaint(PaintEventArgs e){
            int unit=Math.Max(2,Math.Min(Height/8,Width/Math.Max(1,Text.Length*6)));
            int left=1,top=(Height-7*unit)/2;
            using(var lit=new SolidBrush(ForeColor))
            using(var unlit=new SolidBrush(Color.FromArgb(34,51,70))){
                for(int y=0;y<7;y++)
                    for(int x=0;x<Width/unit;x++)
                        e.Graphics.FillRectangle(unlit,left+x*unit,top+y*unit,unit-1,unit-1);
                foreach(char d in Text){
                    if(d<'0'||d>'9'){left+=3*unit;continue;}
                    for(int y=0;y<7;y++)for(int x=0;x<5;x++)
                        if((digits[d-'0'][y]&(16>>x))!=0)
                            e.Graphics.FillRectangle(lit,left+x*unit,top+y*unit,unit-1,unit-1);
                    left+=6*unit;
                }
            }
        }
    }
    sealed class Bars:Control {
        public Incident Group;
        public long LeftTime,RightTime,CursorTime;
        public Action<Signal> Chosen;
        int[] counts=new int[96];
        public Bars(){DoubleBuffered=true;ResizeRedraw=true;BackColor=Style.Panel;Cursor=Cursors.Hand;}
        public void Set(Incident g,long from,long to){
            Group=g;LeftTime=from;RightTime=to;
            Array.Clear(counts,0,counts.Length);
            if(g!=null)foreach(var x in g.Items)counts[Bin(x.Time)]++;
            Invalidate();
        }
        int Bin(long t){return (int)Math.Max(0,Math.Min(95,(t-LeftTime)*96/Math.Max(1,RightTime-LeftTime+1)));}
        protected override void OnMouseDown(MouseEventArgs e){
            if(Group==null||Group.Items.Count==0)return;
            long t=LeftTime+(RightTime-LeftTime)*Math.Max(0,Math.Min(Width-24,e.X-12))/Math.Max(1,Width-24);
            Chosen(Group.Items.OrderBy(x=>Math.Abs(x.Time-t)).First());
        }
        protected override void OnPaint(PaintEventArgs e){
            if(Group==null||Group.Items.Count==0)return;
            var g=e.Graphics;
            int max=Math.Max(1,counts.Max()),bottom=Height-Font.Height-9;
            if(bottom<12||Width<120)return;
            int step=Math.Max(4,Font.Height/3),levels=Math.Max(1,(bottom-7)/step);
            using(var fill=new SolidBrush(Group.Priority>=4?Style.Warn:Style.Mint))
            using(var dim=new SolidBrush(Color.FromArgb(32,48,66)))
            using(var baseline=new SolidBrush(Style.Line)){
                for(int i=0;i<counts.Length;i++){
                    int start=12+i*(Width-24)/counts.Length,end=12+(i+1)*(Width-24)/counts.Length;
                    int level=(int)Math.Ceiling((double)levels*counts[i]/max);
                    for(int k=0;k<levels;k++)
                        g.FillRectangle(k<level?fill:k==0?baseline:dim,start,bottom-(k+1)*step,Math.Max(1,end-start-1),step-1);
                }
                int x=12+(int)((Bin(CursorTime)+.5)*(Width-24)/counts.Length);
                g.DrawLine(Pens.White,x,4,x,bottom);
            }
            for(int i=0;i<5;i++){
                string s=Frame.Local(LeftTime+(RightTime-LeftTime)*i/4).ToString(RightTime-LeftTime<=86400?"HH:mm":"dd MMM");
                int w=TextRenderer.MeasureText(s,Font).Width;
                TextRenderer.DrawText(g,s,Font,new Point(7+(Width-w-14)*i/4,bottom+4),Style.Muted);
            }
        }
    }
    sealed class Center:Form {
        readonly string folder;
        readonly Archive archive;
        readonly Button refresh,report,peak,related,load,mark;
        readonly Label status,headline,analysis,hint,when,details,caption,sub;
        readonly Label[] totals=new Label[4];
        readonly ListBox groups,rows;
        readonly ComboBox days,types;
        readonly TextBox search;
        readonly Bars bars;
        readonly Timeline curve;
        readonly List<string> extra=new List<string>();
        readonly List<Signal> visible=new List<Signal>();
        readonly List<Incident> filtered=new List<Incident>();
        readonly Action<Signal> navigate;
        CancellationTokenSource token;
        Evidence data;
        ContextData context;
        Incident group;
        Signal point;
        int generation;
        bool around,setting;

        internal Func<Evidence> SampleEvidence;
        public bool Loaded;
        public Center(string root,Archive db,Action<Signal> open,string query=""){
            folder=root;archive=db;navigate=open;
            Ui.Setup(this,Lang.T("CPU Watch · Центр диагностики","CPU Watch · Diagnostics"),1196,742);
            Ui.Place(this,Ui.Label("CPU WATCH",16,Style.Mint,true),18,10,155,40);
            Ui.Place(this,Ui.Label(Lang.T("Центр диагностики","Diagnostics"),15,Style.Ink,true),175,10,298,40);
            days=Ui.Place(this,Ui.Choice(Lang.T("24 часа","24 hours"),Lang.T("7 дней","7 days"),Lang.T("30 дней","30 days")),526,18,122,30);days.SelectedIndex=1;
            days.SelectedIndexChanged+=(s,e)=>Reload();
            refresh=Ui.Place(this,Ui.Button(Lang.T("Обновить","Refresh"),Reload),659,13,119,36);
            Ui.Place(this,Ui.Button(Lang.T("+ Журнал","+ Log"),Import),788,13,117,36);
            mark=Ui.Place(this,Ui.Button(Lang.T("Был фриз","Mark freeze"),Mark),915,13,119,36);
            Ui.Place(this,Ui.Button(Lang.T("Система","System"),()=>{using(var w=new SystemView())w.ShowDialog(this);}),1044,13,134,36);
            string[] cards={Lang.T("Сбои служб","Service failures"),Lang.T("Падения приложений","App crashes"),Lang.T("Зависания","Hangs"),Lang.T("Рост ресурсов за час","Resource growth in 1 h")};
            string[] keys={Lang.T("Службы","Services"),Lang.T("Падения","Crashes"),Lang.T("Зависания","Hangs"),Lang.T("Рост ресурсов","Resource growth")};
            for(int i=0;i<4;i++){
                int j=i;var panel=Ui.Place(this,new Panel{BackColor=Style.Panel,Cursor=Cursors.Hand},18+i*292,64,284,68);
                var label=Ui.Place(panel,Ui.Label(cards[i],10,Style.Ink,true),10,4,263,23);
                totals[i]=Ui.Place(panel,new MatrixNumber{ForeColor=i==0?Style.Warn:i==1?Color.FromArgb(255,139,138):i==2?Color.FromArgb(191,168,255):Style.Mint,AccessibleName=cards[i]},10,28,263,34);
                EventHandler choose=(s,e)=>{search.Clear();types.SelectedItem=keys[j];};
                panel.Click+=choose;totals[i].Click+=choose;label.Click+=choose;
            }
            types=Ui.Place(this,Ui.Choice(Lang.T("Все источники","All sources"),Lang.T("Службы","Services"),Lang.T("Падения","Crashes"),Lang.T("Зависания","Hangs"),Lang.T("Рост ресурсов","Resource growth"),Lang.T("Система","System"),Lang.T("Метки","Markers"),Lang.T("Запуски","Starts"),Lang.T("Нагрузка","Load"),Lang.T("Отчёты WER","WER reports"),Lang.T("Предупреждения","Warnings"),Lang.T("Свои логи","Custom logs")),18,148,182,31);
            Ui.Place(this,Ui.Label(Lang.T("Поиск","Search"),9,Style.Muted),210,146,54,31);
            search=Ui.Place(this,new TextBox{BackColor=Style.Line,ForeColor=Style.Ink,BorderStyle=BorderStyle.FixedSingle,Text=query},264,149,155,30);
            Ui.Place(this,Ui.Button("×",()=>{types.SelectedIndex=0;search.Clear();}),425,146,31,30);
            search.TextChanged+=(s,e)=>Filter();types.SelectedIndexChanged+=(s,e)=>Filter();
            groups=Ui.Place(this,Box(51),18,188,438,491);groups.DrawItem+=DrawGroup;
            groups.SelectedIndexChanged+=(s,e)=>{if(!setting)Choose();};
            headline=Ui.Place(this,Ui.Label(Lang.T("Читаю журналы Windows…","Reading Windows logs…"),15,Style.Ink,true),480,139,696,40);
            sub=Ui.Place(this,Ui.Label("",9,Style.Muted),481,179,696,23);
            analysis=Ui.Place(this,Ui.Label("",11,Style.Ink,true),480,207,697,53);
            bars=Ui.Place(this,new Bars(),480,267,698,99);
            curve=Ui.Place(this,new Timeline(CreateDpi()){Visible=false},480,267,698,99);
            curve.Pick=t=>{if(group!=null&&group.Latest.Curve!=null){
                var v=group.Latest;var chosen=new Signal{Time=t,Metric=v.Metric,Run=v.Run,Subject=v.Subject,Pid=v.Pid,Type=v.Type,Note=v.Note,Source=v.Source};
                navigate(chosen);
            }};
            curve.Zoom=curve.Pick;curve.WheelZoom=(t,d)=>{};
            bars.Chosen=x=>{around=false;FillRows(x);};
            peak=Ui.Place(this,Ui.Button(Lang.T("Пик за 5 минут","Peak in 5 min"),()=>{around=false;FillRows(group.Items.First(x=>x.Time==group.PeakTime));}),480,372,155,32);
            related=Ui.Place(this,Ui.Button(Lang.T("Рядом ±2 мин","Nearby ±2 min"),()=>{around=!around;FillRows(point);}),641,372,155,32);
            caption=Ui.Place(this,Ui.Label("",9,Style.Muted),808,372,370,32);
            rows=Ui.Place(this,Box(25),480,411,698,142);rows.DrawItem+=DrawRow;rows.SelectedIndexChanged+=(s,e)=>{if(!setting)SelectSignal();};
            when=Ui.Place(this,Ui.Label("",10,Style.Mint,true),481,557,694,23);
            details=Ui.Place(this,Ui.Label("",9.5f,Style.Ink),481,581,694,48);
            hint=Ui.Place(this,Ui.Label("",9.5f,Style.Muted),481,631,694,47);
            status=Ui.Place(this,Ui.Label(Lang.T("Локальная проверка","Local analysis"),9,Style.Muted),18,685,766,36);
            load=Ui.Place(this,Ui.Button(Lang.T("К графику","View graph"),()=>navigate(point)),798,685,170,36);
            report=Ui.Place(this,Ui.Button(Lang.T("Отчёт и ИИ","Report and AI"),ShowReport,true),974,685,204,36);
            when.TextAlign=details.TextAlign=hint.TextAlign=ContentAlignment.TopLeft;
            caption.TextAlign=ContentAlignment.MiddleRight;
            Disable();Shown+=(s,e)=>Reload();FormClosed+=(s,e)=>{if(token!=null)token.Cancel();};
            ResumeLayout(true);
            Flex.Window(this,1196,742,true);
            if(StartPosition!=FormStartPosition.Manual)WindowMemory.Remember(this,"center");

        }
        ListBox Box(int height){
            return new ListBox{BorderStyle=BorderStyle.None,BackColor=Style.Panel,ForeColor=Style.Ink,IntegralHeight=false,DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=(int)(height*CreateDpi()),Cursor=Cursors.Hand};
        }
        float CreateDpi(){using(var g=CreateGraphics())return g.DpiX/96f;}
        static void Write(DrawItemEventArgs e,string text,int x,int y,int w,int h,Color c){
            TextRenderer.DrawText(e.Graphics,text,e.Font,new Rectangle(e.Bounds.Left+x,e.Bounds.Top+y,w,h),c,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine);
        }
        static void Background(DrawItemEventArgs e){
            bool selected=(e.State&DrawItemState.Selected)!=0;
            using(var b=new SolidBrush(selected?Color.FromArgb(32,64,80):Style.Panel))e.Graphics.FillRectangle(b,e.Bounds);
            if(selected)using(var b=new SolidBrush(Style.Mint))e.Graphics.FillRectangle(b,e.Bounds.Left,e.Bounds.Top,3,e.Bounds.Height);
            using(var p=new Pen(Style.Line))e.Graphics.DrawLine(p,0,e.Bounds.Bottom-1,e.Bounds.Width,e.Bounds.Bottom-1);
        }
        void DrawGroup(object sender,DrawItemEventArgs e){
            if(e.Index<0||e.Index>=filtered.Count)return;
            var g=filtered[e.Index];var it=g.Latest;int w=e.Bounds.Width,h=e.Bounds.Height;
            Background(e);
            Write(e,it.Subject,10,2,w-h*2,h/2,Style.Ink);
            Write(e,g.Items.Count.ToString("N0"),w-h*3/2,2,h*3/2-2,h/2,g.Priority>=4?Style.Warn:Style.Mint);
            Write(e,it.Type+"    ·    "+it.Clock,10,h/2-2,w-20,h/2,Style.Muted);
        }
        void DrawRow(object sender,DrawItemEventArgs e){
            if(e.Index<0||e.Index>=visible.Count)return;
            var si=visible[e.Index];int w=e.Bounds.Width,h=e.Bounds.Height;
            Background(e);Write(e,si.Clock,6,0,w/4-8,h,Style.Ink);
            Write(e,si.Id==0?"—":si.Id.ToString(),w/4,0,w/10,h,Style.Muted);
            Write(e,around?si.Subject+" · "+si.Note:si.Note,w*35/100,0,w*65/100-12,h,Style.Ink);
        }
        void Disable(){peak.Enabled=related.Enabled=report.Enabled=load.Enabled=false;}
        void Mark(){
            try{
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder,"events.log"),DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"   [MARK]"+Environment.NewLine,Encoding.UTF8);
                search.Clear();types.SelectedItem=Lang.T("Метки","Markers");Reload();
            }catch(Exception){status.Text=Lang.T("Не удалось сохранить отметку.","Could not save the marker.");}
        }
        void Import(){
            using(var dialog=new OpenFileDialog{Title=Lang.T("Добавить журнал на время просмотра","Add a log for this session"),Filter=Lang.T("Текстовые журналы|*.log;*.txt","Text logs|*.log;*.txt"),Multiselect=true}){
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                foreach(string path in dialog.FileNames)if(!extra.Contains(path)&&extra.Count<12)extra.Add(path);
                search.Clear();types.SelectedItem=Lang.T("Свои логи","Custom logs");Reload();
            }
        }
        async void Reload(){
            if(token!=null)token.Cancel();
            token=new CancellationTokenSource();var cancel=token.Token;
            int range=new[]{1,7,30}[days.SelectedIndex];
            string[] logs=extra.ToArray();
            refresh.Enabled=false;Loaded=false;status.Text=Lang.T("Читаю события и проверяю рост ресурсов…","Reading events and checking for resource growth…");
            try{
                var snapshot=await Task.Run(()=>{
                    var d=SampleEvidence!=null?SampleEvidence():Evidence.Load(folder,archive,range,cancel);
                    foreach(var path in logs){
                        cancel.ThrowIfCancellationRequested();
                        try{d.All.AddRange(ExtraLogs.Read(path,d.From,d.To));}
                        catch(Exception ex){d.Warnings.Add(ex is IOException&&ex.Message.StartsWith(Lang.T("Выберите","Select"))?ex.Message:Lang.T("Файл не удалось прочитать полностью.","Could not read the entire file."));}
                    }
                    if(logs.Length>0)d.Group();
                    return d;
                });
                if(cancel.IsCancellationRequested||IsDisposed)return;
                data=snapshot;
                string[] keys={Lang.T("Службы","Services"),Lang.T("Падения","Crashes"),Lang.T("Зависания","Hangs"),Lang.T("Рост ресурсов","Resource growth")};
                for(int i=0;i<4;i++)totals[i].Text=data.All.Count(x=>x.Type==keys[i]).ToString("N0");
                Filter();Loaded=true;
            }catch(OperationCanceledException){}catch(Exception ex){if(!IsDisposed)status.Text=Lang.T("Ошибка чтения · ","Read error · ")+ex.Message;}
            finally{if(!IsDisposed&&!cancel.IsCancellationRequested)refresh.Enabled=true;}
        }
        void Filter(){
            if(data==null)return;
            string key=types.SelectedIndex==0?"":types.Text;
            string term=search.Text.Trim();
            setting=true;groups.BeginUpdate();groups.Items.Clear();filtered.Clear();
            foreach(var g in data.Groups){
                var e=g.Latest;
                if(key!=""&&e.Type!=key)continue;
                if(term!=""&&(e.Subject+" "+e.Source+" "+e.Id+" "+e.Type+" "+e.Note).IndexOf(term,StringComparison.OrdinalIgnoreCase)<0)continue;
                filtered.Add(g);groups.Items.Add(e.Subject);
            }
            if(filtered.Count>0)groups.SelectedIndex=0;
            groups.EndUpdate();setting=false;
            status.Text=data.Warnings.Count>0?String.Join(" · ",data.Warnings):Lang.T("Групп   ","Groups   ")+filtered.Count+Lang.T("   /   записей   ","   /   entries   ")+filtered.Sum(g=>g.Items.Count).ToString("N0")+Lang.T("      ·      На этом ПК      ·      Обновлено ","      ·      On this PC      ·      Updated ")+Frame.Local(data.To).ToString("HH:mm:ss");
            Choose();
        }
        void Choose(){
            generation++;Disable();around=false;bars.Visible=true;curve.Visible=false;point=null;group=null;
            if(groups.SelectedIndex<0){
                rows.Items.Clear();visible.Clear();bars.Set(null,0,1);
                headline.Text=Lang.T("Нет подходящих событий","No matching events");caption.Text=analysis.Text=details.Text=when.Text=sub.Text="";
                hint.Text=types.Text==Lang.T("Запуски","Starts")?Lang.T("CPU Watch сохраняет запуски, замеченные при замерах.","CPU Watch records processes seen during sampling."):types.Text==Lang.T("Свои логи","Custom logs")?Lang.T("Нужны строки с датой вида 2026-12-12 16:30:00 и уровнем ERROR, timeout, crash или «ошибка».","Each line needs a timestamp such as 2026-12-12 16:30:00 and a level such as ERROR, timeout or crash."):Lang.T("Увеличьте период или очистите поиск.","Choose a longer period or clear the search.");
                return;
            }
            group=filtered[groups.SelectedIndex];var e=group.Latest;
            headline.Text=e.Subject;sub.Text=e.Type+"    ·    "+group.Items.Last().Clock+"  —  "+e.Clock;
            analysis.Text=group.Verdict;hint.Text=group.Advice;
            bars.Set(group,data.From,data.To);peak.Enabled=related.Enabled=true;
            if(e.Curve!=null){
                curve.Visible=true;bars.Visible=false;peak.Enabled=false;
                long start=e.Curve.First().Time;
                sub.Text=Lang.T("Рост ресурсов    ·    ","Resource growth    ·    ")+Frame.Local(start).ToString("dd MMM HH:mm:ss")+" — "+e.Clock;
                curve.LoadData(e.Curve,start,e.Time,e.Metric,0);
            }
            FillRows(e);
        }
        void FillRows(Signal selected){
            if(group==null||selected==null)return;
            setting=true;visible.Clear();rows.BeginUpdate();rows.Items.Clear();
            visible.AddRange(around?data.All.Where(x=>Math.Abs(x.Time-selected.Time)<=120).OrderByDescending(x=>x.Time).ToList():group.Items);
            rows.Items.AddRange(visible.Select(x=>(object)x.Clock).ToArray());
            int index=visible.IndexOf(selected);rows.SelectedIndex=index;rows.TopIndex=Math.Max(0,index-1);
            rows.EndUpdate();setting=false;
            related.Text=around?Lang.T("К группе","Back to group"):Lang.T("Рядом ±2 мин","Nearby ±2 min");
            caption.Text=(around?Lang.T("Событий рядом   ","Nearby events   "):Lang.T("Всего в группе   ","Total in group   "))+visible.Count.ToString("N0");
            SelectSignal();
        }
        async void SelectSignal(){
            int i=rows.SelectedIndex;if(i<0||i>=visible.Count)return;
            var e=visible[i];point=e;int job=++generation;report.Enabled=load.Enabled=false;
            bars.CursorTime=e.Time;bars.Invalidate();
            when.Text=e.Clock+"   ·   "+e.Source+(e.Id>0?"  #"+e.Id:"")+(e.Record>0?"  /  "+e.Record:"")+(e.Pid>0?"   PID "+e.Pid:"");
            details.Text=Lang.T("Ищу ближайшие замеры…","Finding nearby samples…");
            try{
                var info=await Task.Run(()=>ContextData.Read(archive,e));
                if(IsDisposed||job!=generation)return;
                context=info;details.Text=info.Summary();load.Enabled=info.Points.Count>0;
            }catch(Exception){if(IsDisposed||job!=generation)return;context=null;details.Text=Lang.T("Не удалось прочитать замеры.","Could not read samples.");}
            report.Enabled=true;
        }
        void ShowReport(){
            if(point==null)return;
            var chosen=data.Groups.First(x=>String.Equals(x.Latest.Key,point.Key,StringComparison.OrdinalIgnoreCase));
            using(var w=new ReportWindow(folder,include=>LocalReport.Text(data,chosen,point,context,include)))w.ShowDialog(this);
        }
    }
}

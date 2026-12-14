using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace CpuWatch {
    // Compiled only into the screenshot tool. No measurements or scheduling calls.
    sealed partial class CoreMap {
        internal void WeekExample(int[] loads){
            var cores=loads.Select((value,i)=>new CoreInfo{Number=i,Logical=i,Kind=i<8?"P":"E",Load=value}).ToArray();
            Display(cores,Lang.T("Модель за 7 дней   /   8P + 16E","7-day simulation   /   8P + 16E"),false);
            message=Lang.T("Среднее по P-ядрам","P-core average")+"   "+loads.Take(8).Average().ToString("0")+"%";
        }
    }
    class Gallery {
        static void CoreComparison(){
            int[] before={84,78,10,8,9,7,12,8},target={28,27,26,27,25,29,26,28};
            int[] efficient={4,6,5,6,4,7,4,6,5,4,5,6,7,5,6,4};
            if(before.Sum()!=target.Sum())throw new InvalidOperationException("Load mismatch");
            using(var form=new Form{AutoScaleMode=AutoScaleMode.None,FormBorderStyle=FormBorderStyle.None,BackColor=Style.Bg,ClientSize=new Size(1160,365)}){
                Ui.Place(form,Ui.Brand(),22,10,188,38);
                var note=Ui.Place(form,Ui.Label(Lang.T("ДЕМОНСТРАЦИОННЫЕ ДАННЫЕ   /   два сценария одной недели",
                    "SIMULATED DATA   /   two scenarios for the same week"),11,Style.Muted,true),220,10,916,38);
                note.TextAlign=ContentAlignment.MiddleRight;
                for(int side=0;side<2;side++){
                    int x=20+side*570;
                    var title=side==0?Lang.T("До   /   нагрузка на двух P-ядрах","Before   /   two busy P-cores"):
                        Lang.T("Цель Авто   /   более ровная нагрузка","Auto goal   /   a more even spread");
                    Ui.Place(form,Ui.Label(title,14,side==0?Style.Warn:Style.Mint,true),x+4,57,554,40);
                    var map=Ui.Place(form,new CoreMap(1.15f),x,101,550,242);
                    map.WeekExample((side==0?before:target).Concat(efficient).ToArray());
                }
                Show(form);
                using(var image=new Bitmap(form.Width,form.Height)){
                    form.DrawToBitmap(image,form.ClientRectangle);
                    image.Save(Path.Combine(output,"core-balance.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }
        static string output;
        static void Save(Control c,string name){
            Application.DoEvents();
            using(var b=new Bitmap(c.Width,c.Height)){
                c.DrawToBitmap(b,c.ClientRectangle);
                string title=name=="anomalies"?Lang.T("Какая программа постоянно падает?","Which app keeps crashing?"):name=="history"?Lang.T("Посмотрите, кто занял процессор в момент скачка","See which process was busy during a spike"):Lang.T("Все ядра и видеокарты на одной панели","See CPU cores and GPUs side by side");
                using(var art=new Bitmap(1760,990))
                using(var g=Graphics.FromImage(art))
                using(var titleFont=new Font("Segoe UI",34,FontStyle.Bold,GraphicsUnit.Pixel))
                using(var mark=new Font("Consolas",19,FontStyle.Bold,GraphicsUnit.Pixel))
                using(var mint=new SolidBrush(Style.Mint))
                using(var pen=new Pen(Style.Line))
                using(var back=new System.Drawing.Drawing2D.LinearGradientBrush(new Point(0,0),new Point(1760,990),Color.FromArgb(22,46,60),Color.FromArgb(27,20,52))){
                    g.FillRectangle(back,0,0,1760,990);
                    int x=(1760-c.Width)/2,y=109;
                    g.DrawString("CPU WATCH   /   "+(name=="anomalies"?"01":name=="history"?"02":"03")+"      "+Lang.T("ДЕМОНСТРАЦИОННЫЕ ДАННЫЕ","SAMPLE DATA"),mark,mint,x,15);
                    g.DrawString(title,titleFont,Brushes.White,x-2,42);
                    g.DrawRectangle(pen,x-1,y-1,c.Width+1,c.Height+1);g.DrawImageUnscaled(b,x,y);
                    art.Save(Path.Combine(output,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            Verify(c);
        }
        static void Verify(Control c){
            if(Lang.Code!="ru"&&c.Visible&&System.Text.RegularExpressions.Regex.IsMatch(c.Text,"[а-яА-ЯёЁ]"))throw new Exception(c.Text);
            foreach(Control child in c.Controls)Verify(child);
        }
        static void Show(Form form){
            form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;
            form.Location=new Point(-24000,-20000);form.Opacity=0;form.Show();Application.DoEvents();
        }
        static void ResizeCheck(Form w, Control content){
            var initial=w.Size;
            foreach(var size in new[]{initial+new Size(310,205),initial+new Size(50,35),initial}){
                w.Size=size;w.Refresh();Application.DoEvents();
                if(w.HorizontalScroll.Visible||w.VerticalScroll.Visible)throw new Exception("Extra scroll "+w.Text);
                foreach(Control item in content.Controls){
                    if(!item.Visible)continue;
                    if(!content.ClientRectangle.Contains(item.Bounds))throw new Exception("Clipped "+item.Text);
                    foreach(Control other in content.Controls)
                        if(other!=item&&other.Visible&&item.Bounds.IntersectsWith(other.Bounds))
                            throw new Exception("Overlap "+item.Text+item.Bounds+" / "+other.Text+other.Bounds);
                }
            }
            Console.WriteLine("PASS resize "+content.GetType().Name+" "+w.Text);
        }
        static void Pump(int ms){
            var until=DateTime.UtcNow.AddMilliseconds(ms);
            while(DateTime.UtcNow<until){Thread.Sleep(15);Application.DoEvents();}
        }
        static Evidence Demo(long t){
            var d=new Evidence{From=t-86400+1,To=t};
            Action<string,string,int,string,int> add=(type,name,id,note,age)=>d.All.Add(new Signal{Type=type,Subject=name,Source="Windows",Id=id,Note=note,Time=t-age});
            foreach(int age in new[]{90,155,211,268,305,21800,29000,75200,80500,80600,83800})add(Lang.T("Падения","Crashes"),"FrameStudio.exe",1000,Lang.T("Модуль ","Module ")+"RenderCore.dll"+Lang.T(" · код "," · code ")+"0xc0000005",age);
            foreach(int age in new[]{281,550,580,920})add(Lang.T("Службы","Services"),"Preview Service",7034,Lang.T("Неожиданное завершение службы","Unexpected service exit"),age);
            foreach(int age in new[]{329,4000})add(Lang.T("Зависания","Hangs"),"StudioHost.exe",1002,Lang.T("Приложение перестало отвечать","App stopped responding"),age);
            add(Lang.T("Система","System"),"Display",4101,Lang.T("Видеодрайвер восстановлен","Display driver recovered"),418);
            add(Lang.T("Нагрузка","Load"),"RenderQueue.exe",0,Lang.T("Порог CPU превышен 5 минут","CPU threshold exceeded for 5 minutes"),213);
            d.All.Add(new Signal{Id=1002,Time=t-105,Subject="Studio.exe",Source="Application Hang",Type=Lang.T("Зависания","Hangs"),Note=Lang.T("Приложение перестало отвечать","App stopped responding")});
            var issue=Evidence.Growth(new Entry{Name="PreviewCache.exe",Pid=7020},8,Enumerable.Range(0,120).Select(i=>new Dot(t-1200+i*10,128000+i*3200)).ToList());
            if(issue!=null)d.All.Add(issue);
            d.Group();return d;
        }
        [STAThread] public static void Main(string[] args){
            Program.SetProcessDPIAware();Lang.Init(args);Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            output=args[0];Directory.CreateDirectory(output);
            if(args.Contains("--cores")){CoreComparison();return;}
            var dir=Path.Combine(Path.GetTempPath(),"CPUWatch-Demo-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);var db=new Archive(dir);
            long now=Frame.Unix(DateTime.UtcNow);
            string[] names={"FrameStudio","RenderQueue","PreviewCache","StudioHost","AudioMixer","SyncAgent","PhotoTools","FileManager","System","CPUWatch","PrintService","SearchIndex","Terminal","Desktop"};
            Frame f=null;
            for(int i=0;i<96;i++){
                f=new Frame{T=now-950+i*10};
                double peak=Math.Exp(-Math.Pow((i-58)/5.0,2));
                int cpu=(int)(1700+370*Math.Sin(i/4.0)+250*Math.Sin(i*1.2)+peak*6000+((i%17)==0?1550:0));
                f.V=new long[]{cpu,3840,14802000,4100000,450000,1440000,5800000,8301,11500000,4000+i};
                for(int j=0;j<names.Length;j++){
                    var v=f.V.Select(x=>x/(5+j*j*3)).ToArray();
                    if(j==0)v[0]=(int)(cpu*0.6);
                    if(j==1)v[1]=3840;
                    if(j==0)v[6]=(i%5+1)*508000;
                    f.Rows.Add(new Entry{Name=names[j],Pid=4128+164*j,Born=j+100,First=f.T,Last=f.T,V=v});
                }
                db.Save(f);
            }
            using(var center=new Center(dir,db,x=>{})){
                center.FormBorderStyle=FormBorderStyle.None;center.ClientSize=new Size(1360,850);center.SampleEvidence=()=>Demo(now);Show(center);Pump(650);
                if(!center.Loaded)throw new Exception("Diagnostics not loaded");
                ResizeCheck(center,center);Save(center,"anomalies");
            }
            using(var report=new ReportWindow(dir,include=>"CPU Watch")){
                Show(report);ResizeCheck(report,report);Verify(report);
            }
            using(var response=ReportWindow.Response("CPU Watch")){
                Show(response);ResizeCheck(response,response);Verify(response);
            }
            using(var system=new SystemView()){
                Show(system);ResizeCheck(system,system);
            }
            using(var snap=new Form{AutoScaleMode=AutoScaleMode.None}){
                var board=new Dashboard(db,1,()=>{},()=>{},snap.Close);
                board.SnapshotMode();snap.ClientSize=board.Size;snap.Controls.Add(board);
                Flex.Attach(snap,board,1,1030,640);Show(snap);ResizeCheck(snap,board);Verify(board);
            }
            using(var w=new Form{AutoScaleMode=AutoScaleMode.None}){
                var panel=new Dashboard(db,1,()=>{},()=>{},()=>{});
                w.ClientSize=new Size(Dashboard.PreferredWidth,panel.Height);w.Controls.Add(panel);panel.Dock=DockStyle.Fill;Show(w);ResizeCheck(w,panel);
                panel.UpdateFrame(f,new Snapshot(),Lang.T("Демонстрационные данные","Sample data"),"");Pump(420);
                panel.Controls.OfType<Timeline>().Single().Peak();Pump(360);
                var normal=w.ClientSize;
                w.ClientSize=new Size(1028,normal.Height);ResizeCheck(w,panel);
                using(var narrow=new Bitmap(panel.Width,panel.Height)){
                    panel.DrawToBitmap(narrow,panel.ClientRectangle);
                    narrow.Save(Path.Combine(output,"narrow.png"));
                }
                w.ClientSize=normal;Save(panel,"history");
            }
            using(var w=new Form{AutoScaleMode=AutoScaleMode.None}){
                var mini=new CompactView(1,()=>{},()=>{},()=>{});
                w.ClientSize=new Size(712,832);w.Controls.Add(mini);mini.Dock=DockStyle.Fill;
                mini.SetCores(true);mini.SetWindow(5);Show(w);
                mini.UpdateFrame(f,new Snapshot(),Lang.T("Демонстрационные данные","Sample data"));mini.MarkAlert(true);
                mini.MonitorCores(true);Pump(6500);Save(mini,"hardware");mini.MonitorCores(false);
            }
        }
    }
}

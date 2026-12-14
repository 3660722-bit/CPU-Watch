using System;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Drawing;
using System.Reflection;
using System.Globalization;
namespace CpuWatch {
    class UiChecks {
        static void Verify(bool t,string message){if(!t)throw new Exception(message);Console.WriteLine("PASS "+message);}
        static void CheckBounds(DataGridView grid){
            var a=grid.AccessibilityObject;
            int total=grid.RowCount,columns=grid.Columns.GetColumnCount(DataGridViewElementStates.Visible);
            var timer=System.Diagnostics.Stopwatch.StartNew();
            int visible=0;
            for(int r=0;r<total;r++){
                var row=a.GetChild(r+1);
                if(row==null)throw new Exception("missing accessible row "+r);
                for(int i=0;i<columns;i++){
                    var cell=row.GetChild(i);
                    if(cell==null)throw new Exception("missing accessible cell");
                    if(!cell.Bounds.IsEmpty)visible++;
                }
            }
            timer.Stop();
            Console.WriteLine("Bounds for {0} rows x {1} columns: {2} ms, {3} visible",total,columns,timer.ElapsedMilliseconds,visible);
            Verify(visible>0&&visible<total*columns&&timer.ElapsedMilliseconds<1500,"bounded full accessibility sweep");
            Verify(a.GetChild(1).GetChildCount()>0&&a.GetChild(total).GetChildCount()==0,"enumerate only visible cells");
            var first=grid[0,0].AccessibilityObject;
            var last=grid[0,total-1].AccessibilityObject;
            Verify(!first.Bounds.IsEmpty&&last.Bounds.IsEmpty,"visible and offscreen before scroll");
            grid.FirstDisplayedScrollingRowIndex=total-1;
            Verify(a.GetChild(total).GetChildCount()>0&&a.GetChild(1).GetChildCount()==0,"expose cells after scroll");
            Verify(first.Bounds.IsEmpty&&!last.Bounds.IsEmpty,"accessible last row after scroll");
            grid.FirstDisplayedScrollingRowIndex=0;
            Verify(!first.Bounds.IsEmpty&&last.Bounds.IsEmpty,"scroll back");
        }
        static void Snap(Form f,string dest){using(var image=new Bitmap(f.ClientSize.Width,f.ClientSize.Height)){f.Controls[0].DrawToBitmap(image,new Rectangle(Point.Empty,f.ClientSize));image.Save(dest);}}
        [STAThread] public static int Main(string[] args){
            CultureInfo.CurrentCulture=new CultureInfo("ru-RU");
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string path=args[0];
            var store=new Archive(path);long now=Frame.Unix(DateTime.UtcNow);
            var snap=new Snapshot();
            Frame f=null;
            for(int i=0;i<90;i++){
                f=new Frame{T=now-890+i*10};
                f.V=new long[]{(int)(1100+220*Math.Sin(i/3.0)+(i==38?5400:i%11==0?1800:0)),1750,14802000,4100000,450000,1440000,5800000,8301,11500000,4000+i};
                for(int j=0;j<32;j++)f.Rows.Add(new Entry{Name=j==0?"TestApplication":"Test Worker "+j,Pid=3120+j,Born=j+100,First=f.T,Last=f.T,V=f.V.Select(v=>v/(j+1)).ToArray()});
                store.Save(f);
            }
            using(var form=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-22000,-20000),AutoScaleMode=AutoScaleMode.None}){
                var d=new Dashboard(store,1,()=>{},()=>{},()=>{});d.EventToggle=()=>{};d.Error=s=>{throw new Exception(s);};
                form.ClientSize=d.Size;form.Controls.Add(d);
                form.Shown+=async (a,b)=>{
                    try{
                        d.UpdateFrame(f,snap,"Замер каждые 10 с   ·   30 дней на этом ПК   ·   Порог 0,85 ядра за 60 мин","");
                        await Task.Delay(400);
                        var grid=d.Controls.OfType<DataGridView>().Single();
                        Verify(grid.RowCount==32,"all rows");
                        for(int k=32;k<520;k++)f.Rows.Add(new Entry{Name="Bench"+k,Pid=5000+k,Born=k+100});
                        d.UpdateFrame(f,snap,"","");
                        CheckBounds(grid);
                        f.Rows.RemoveRange(32,488);
                        d.UpdateFrame(f,snap,"","");
                        var plot=d.Controls.OfType<Timeline>().Single();plot.Peak();await Task.Delay(200);
                        Verify(plot.Selected==now-510,"peak timestamp");
                        typeof(DataGridView).GetMethod("OnCellMouseClick",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(grid,new object[]{new DataGridViewCellMouseEventArgs(0,0,4,4,new MouseEventArgs(MouseButtons.Left,1,4,4,0))});
                        await Task.Delay(200);
                        Verify(d.Controls.OfType<Label>().Any(l=>l.Text.Contains("TestApplication")),"individual process");
                        var header=d.Controls.OfType<Button>().Where(x=>x.Top<50&&x.Visible).OrderBy(x=>x.Left).ToArray();
                        var anomalies=header.Single(x=>x.Text=="Аномалии");
                        Verify(header.Length==5&&header[0].Text=="Балансировка"&&header[2].Text=="Диагностика"&&header[3]==anomalies&&header[4].Text.Contains("Короткие запуски"),"anomalies between diagnostics and short runs");
                        foreach(int width in new[]{1000,1560,1222}){
                            d.Width=width;
                            Verify(header.Zip(header.Skip(1),(left,right)=>left.Right<=right.Left).All(ok=>ok)&&header.Last().Right<=d.Width,"no header overlap with process selected "+width);
                        }
                        bool preview=false;d.Balance=()=>preview=true;header[0].PerformClick();Verify(preview,"balance shortcut");
                        bool opened=false;d.Diagnose=()=>opened=true;
                        d.MarkAlert(true);anomalies.PerformClick();
                        Verify(opened&&anomalies.Text=="! Аномалии"&&anomalies.BackColor==Style.Warn,"pending anomaly opens diagnostics");
                        d.MarkAlert(false);
                        Verify(anomalies.Text=="Аномалии"&&anomalies.ForeColor==Style.Mint,"normal anomaly button");
                        Snap(form,Path.Combine(path,"dashboard.png"));
                        d.Controls.OfType<Button>().First(x=>x.Text.StartsWith("GPU")).PerformClick();await Task.Delay(200);
                        Verify(plot.Metric==1,"GPU metric");
                        d.Controls.OfType<Button>().First(x=>x.Text=="CPU + GPU").PerformClick();
                        typeof(DataGridView).GetMethod("OnCellMouseClick",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(grid,new object[]{new DataGridViewCellMouseEventArgs(2,0,4,4,new MouseEventArgs(MouseButtons.Left,1,4,4,0))});
                        await Task.Delay(250);Verify(plot.Metric==0,"CPU cell opens CPU graph");
                        typeof(DataGridView).GetMethod("OnCellMouseClick",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(grid,new object[]{new DataGridViewCellMouseEventArgs(3,0,4,4,new MouseEventArgs(MouseButtons.Left,1,4,4,0))});
                        await Task.Delay(250);Verify(plot.Metric==1,"GPU cell opens GPU graph");
                        d.Controls.OfType<Button>().First(x=>x.Text=="Статистика").PerformClick();await Task.Delay(200);
                        Verify(grid.RowCount==32,"all observed processes");
                        d.Controls.OfType<TextBox>().Single().Text="3121";
                        Verify(grid.RowCount==1,"PID search");
                        d.Controls.OfType<Button>().First(x=>x.Text=="Вчера").PerformClick();await Task.Delay(200);
                        Verify(grid.RowCount==0,"empty yesterday");
                        d.SnapshotMode();Verify(!anomalies.Visible,"no inactive anomaly button in archive snapshot");
                    }catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}finally{form.Close();}
                };
                Application.Run(form);
            }
            return Environment.ExitCode;
        }
    }
}

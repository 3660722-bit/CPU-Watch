using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Globalization;
using System.Windows.Forms;
using System.Drawing;
namespace CpuWatch{
 class ViewChecks{
    static void Check(bool ok,string msg){Console.WriteLine((ok?"PASS ":"FAIL ")+msg);if(!ok)throw new Exception(msg);}
    static T Read<T>(object target,string field){return (T)target.GetType().GetField(field,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(target);}
    static void CheckCompact(Form form,CompactView small,DataGridView grid){
        var host=(Panel)small.Parent;
        var balance=small.Controls.OfType<Button>().Single(x=>x.Text==Lang.T("Оптимизация ядер","Core optimization"));
        var alerts=Read<Button>(small,"alerts");
        Check(balance.Top==alerts.Top&&balance.Height==alerts.Height&&balance.Right<small.Controls["autoBalance"].Left&&small.Controls["autoBalance"].Right<alerts.Left&&
            Read<Label>(small,"status").Right<balance.Left&&TextRenderer.MeasureText(balance.Text,balance.Font).Width<balance.Width,
            "core balancing fits to the left of anomalies");
        Check(!form.MaximizeBox&&form.MinimumSize.Width==form.MaximumSize.Width&&form.Width==form.MinimumSize.Width,"fixed compact width");
        Check(!host.VerticalScroll.Visible&&!host.HorizontalScroll.Visible&&small.Bounds==host.ClientRectangle,"no empty viewport scrolling");
        Check(grid.ScrollBars==ScrollBars.Vertical&&!grid.Controls.OfType<HScrollBar>().Any(x=>x.Visible)&&grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible)<=grid.ClientSize.Width-(grid.Controls.OfType<VScrollBar>().Any(x=>x.Visible)?SystemInformation.VerticalScrollBarWidth:0),"all compact columns fit");
    }
    static void CheckCoreEdges(string dir){
        foreach(float scale in new[]{1f,1.25f,1.5f,2f}){
            using(var map=new CoreMap(scale){Size=new Size((int)(380*scale),(int)(250*scale))}){
                var cores=Enumerable.Range(0,24).Select(i=>new CoreInfo{Number=i,Kind=i%12<2||i%12>9?"P":"E",
                    Threads=new[]{"0,"+i},Load=new[]{0,33,12,1,75,100,0,25,50,98,68,100}[i%12],Seconds=1}).ToArray();
                map.Display(cores,"Intel Ultra 9 275HX",false);
                using(var image=new Bitmap(map.Width,map.Height)){
                    map.DrawToBitmap(image,map.ClientRectangle);
                    var cells=Read<System.Collections.Generic.Dictionary<Rectangle,CoreInfo>>(map,"targets");
                    Check(cells.Count==24&&cells.All(pair=>{
                        var r=pair.Key;
                        int color=image.GetPixel(r.Left,r.Top).ToArgb();
                        int fill=CoreMap.Heat(pair.Value.Load).ToArgb();
                        return color==(pair.Value.Kind=="P"?Color.FromArgb(255,220,135):Color.FromArgb(100,182,248)).ToArgb()
                            &&image.GetPixel(r.Right-1,r.Bottom-1).ToArgb()==color
                            &&image.GetPixel(r.Left+1,r.Top+1).ToArgb()==fill
                            &&image.GetPixel(r.Right-2,r.Bottom-2).ToArgb()==fill;
                    }),"one-pixel P/E outlines and unchanged heat at "+scale);
                    image.Save(Path.Combine(dir,"borders-"+(int)(100*scale)+".png"));
                }
            }
        }
    }
    static void CheckMenu(string dir){
        using(var host=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-2000,-2000)})
        using(var grid=new ProcessGrid{AllowUserToAddRows=false,ReadOnly=true,Dock=DockStyle.Fill})
        using(var self=System.Diagnostics.Process.GetCurrentProcess()){
            host.Controls.Add(grid);grid.Columns.Add("name","Name");grid.Rows.Add("A");
            Instance item=new Entry{Name="Alpha",Pid=self.Id,Born=self.StartTime.ToFileTimeUtc()};
            Instance chosen=null;
            var rules=new AlertRules(dir);
            var menu=ProcessMenu.Attach(grid,i=>item,p=>chosen=p,rules);
            host.Show();Application.DoEvents();
            var cell=grid.GetCellDisplayRectangle(0,0,true);
            Action open=()=>{
                foreach(string trigger in new[]{"OnMouseDown","OnMouseUp"})
                    typeof(Control).GetMethod(trigger,BindingFlags.Instance|BindingFlags.NonPublic)
                        .Invoke(grid,new object[]{new MouseEventArgs(MouseButtons.Right,1,cell.Left+3,cell.Top+3,0)});
            };
            open();
            Check(menu.Items.OfType<ToolStripMenuItem>().Any(m=>m.Text==Lang.T("Свойства файла","File properties")&&m.Enabled)&&menu.Items[3].Enabled&&menu.Items[4].Enabled,"right-click enables live path and folder");
            var old=item;item=new Instance{Name="Beta",Pid=self.Id};
            var options=(ToolStripMenuItem)menu.Items[menu.Items.Count-1];
            Check(((ToolStripMenuItem)options.DropDownItems[1]).Checked,"default alert threshold");
            options.DropDownItems[2].PerformClick();
            Check(new AlertRules(dir).ProcessFactor("alpha.EXE")==2&&rules.ProcessFactor("Beta")==1,"alert rule keeps original row and survives restart");
            menu.Items.OfType<ToolStripMenuItem>().Single(m=>m.Text==Lang.T("Открыть график","View graph")).PerformClick();menu.Close();
            Check(chosen==old,"graph target survives row refresh");
            open();
            Check(!menu.Items[3].Enabled&&!menu.Items[4].Enabled&&menu.Items[1].Enabled&&menu.Items.OfType<ToolStripMenuItem>().Any(m=>m.Text==Lang.T("Проверить с ИИ…","Review with AI…")&&m.Enabled),"history retains name and review without path");
            menu.Close();
            using(var tray=new ContextMenuStrip()){
                rules.AddToTray(tray);
                tray.Show(host,Point.Empty);
                var entry=(ToolStripMenuItem)((ToolStripMenuItem)tray.Items[0]).DropDownItems[0];
                entry.DropDownItems[1].PerformClick();tray.Close();
                Check(new AlertRules(dir).ProcessFactor("Alpha")==1,"restore default from tray for exited process");
            }
            host.Close();
        }
    }
    static void Snap(Control c,string name){using(var image=new Bitmap(c.Width,c.Height)){c.DrawToBitmap(image,c.ClientRectangle);image.Save(name);}}
    static void Hit(Control c,string s){c.Controls.OfType<Button>().Single(x=>x.Text.Contains(s)).PerformClick();Application.DoEvents();}
    [STAThread]public static int Main(string[] args){
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Program.SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        CultureInfo.CurrentCulture=new CultureInfo("ru-RU");
        var dir=args[0];
        Size brief=Size.Empty,full=Size.Empty,expanded=Size.Empty;
        Check(ThermalButton.Valid(null)==0&&ThermalButton.Valid(0)==0&&ThermalButton.Valid(56)==56&&ThermalButton.Valid(255)==0,"sensor range");
        var before=new System.Collections.Generic.Dictionary<string,CoreReader.Counter>{{"a",new CoreReader.Counter(0,0)},{"b",new CoreReader.Counter(0,0)}};
        var after=new System.Collections.Generic.Dictionary<string,CoreReader.Counter>{{"a",new CoreReader.Counter(100000000,20000000)},{"b",new CoreReader.Counter(100000000,90000000)}};
        Check(CoreReader.Average(new[]{"a","b"},before,after)==45,"average two SMT threads");
        Check(CoreReader.Average(new[]{"missing"},before,after)<0,"absent thread not zero");
        Check(CoreReader.Average(new[]{"a"},null,after)<0,"first sample no invented load");
        after["a"]=new CoreReader.Counter(260000000,90000000);
        Check(CoreReader.Average(new[]{"a"},before,after)<0,"sleep invalidates core load");
        before["a"]=new CoreReader.Counter(0,0,0);
        after["a"]=new CoreReader.Counter(10000000,13000000,13500000);
        Check(CoreReader.Average(new[]{"a"},before,after,1)==5,"delayed idle ticks do not invalidate the active time");
        var pair=new[]{new CoreInfo{Threads=new[]{"a"}},new CoreInfo{Threads=new[]{"b"},Package=1}};
        var history=new CoreHistory(pair);
        for(int i=0;i<330;i++){
            pair[0].Seconds=1;pair[0].Load=i>=325?100:10;pair[1].Load=42;
            history.Add(pair);
        }
        Check(history.Average(5)[0].Load==100&&history.Average(30)[0].Load==25&&history.Average(1)[1].Load==42,"5 to 30 seconds instantly across ring wrap and packages");
        Check(history.Average(300)[0].Load==11.5&&history.Values[0].Seconds==300,"five minutes retained");
        pair[0].Seconds=6;history.Add(pair);
        Check(history.Average(30)[0].Load<0,"do not cross sleep gap");
        pair[0].Seconds=1.5;pair[0].Load=80;history.Add(pair);
        pair[0].Seconds=1;pair[0].Load=20;history.Add(pair);
        Check(history.Average(30)[0].Load==56&&history.Values[0].Seconds==2.5&&history.Average(2)[0].Load==50,"partial history, actual duration and weighted boundary");
        var saturated=new[]{new CoreInfo{Load=100,Seconds=0.900002}};
        var fullLoad=new CoreHistory(saturated);fullLoad.Add(saturated);
        Check(fullLoad.Average(1)[0].Load==100,"saturated engine stays at 100 for fractional sample time");
        try{
            CheckCoreEdges(dir);
            CheckMenu(dir);
            using(var evt=new EventWaitHandle(false,EventResetMode.AutoReset)){
                using(var idle=new Watch(evt,true,dir)){
                    idle.ExitThread();
                    Check(Read<Dashboard>(idle,"dashboard")==null,"quit from tray without building views");
                }
                for(int turn=0;turn<3;turn++){
                    var watch=new Watch(evt,true,dir);
                    Check(Read<Dashboard>(watch,"dashboard")==null&&Read<CompactView>(watch,"compact")==null,"tray defers both views");
                    var window=Read<Form>(watch,"form");
                    window.Opacity=0;window.ShowInTaskbar=false;window.StartPosition=FormStartPosition.Manual;window.Location=new Point(-20000,-20000);
                    watch.Show();Application.DoEvents();
                    var small=Read<CompactView>(watch,"compact");var large=Read<Dashboard>(watch,"dashboard");
                    if(turn==0){
                        Check(small.Visible&&!large.Visible,"default compact");
                        var saved=window.Bounds;
                        window.WindowState=FormWindowState.Minimized;Application.DoEvents();
                        Check(!window.Visible,"minimize compact to tray");
                        watch.Show();Application.DoEvents();
                        Check(window.Visible&&window.WindowState==FormWindowState.Normal&&window.Bounds==saved,"restore compact geometry from tray");
                        var second=new Rectangle(-1920,0,1920,1040);
                        Check(WindowMemory.Reachable(new Rectangle(-1850,30,800,640),second),"negative monitor coordinates are valid");
                        Check(!WindowMemory.Reachable(new Rectangle(-1800,-100,800,640),second),"off-screen title bar");
                        Snap(small,Path.Combine(dir,"initial.png"));
                        Check(small.Controls.OfType<Pulse>().Count(x=>x.Text.Contains("—"))==2,"paint CPU + GPU before any sample");
                        var f=new Frame{T=Frame.Unix(DateTime.UtcNow)};f.V[0]=804;f.V[1]=257;f.V[2]=14500000;
                        var sn=new Snapshot();for(int j=1;j<=45;j++){var rd=new Reading{Id=j,Name="Process "+j};sn.Rows.Add(new Load{Process=rd,Cores=0.4/j});var p=new Entry{Name=rd.Name,Pid=j};p.V[0]=1000/j;p.V[1]=j==32?5678:j==44?-1:140/j;f.Rows.Add(p);}
                        small.UpdateFrame(f,sn,"");
                        var table=small.Controls.OfType<DataGridView>().Single();
                        Check(table.RowCount==45&&(int)table[1,0].Value==32,"GPU leader outside CPU top 30");
                        Check((string)table[3,0].Value=="56,78%"&&table[2,0].InheritedStyle.ForeColor!=table[3,0].InheritedStyle.ForeColor,"GPU and CPU tints");
                        var flags=new System.Collections.Generic.Dictionary<int,Incident>();
                        flags[32]=new Incident(new[]{new Signal{Type="Нагрузка",Subject="Process 32",Time=f.T}});
                        flags[1]=new Incident(new[]{new Signal{Type="Зависания",Subject="Process 1",Time=f.T}});
                        flags[2]=new Incident(new[]{new Signal{Type="Рост ресурсов",Subject="Process 2",Time=f.T}});
                        small.UpdateFrame(f,sn,"",flags);
                        Check(table.Columns["Priority"].DisplayIndex==0&&(string)table[6,0].Value=="!"&&(string)table[6,3].Value=="","left priority column only flags affected rows");
                        Snap(small,Path.Combine(dir,"compact.png"));
                        Action clickFlag=()=>typeof(DataGridView).GetMethod("OnColumnHeaderMouseClick",BindingFlags.Instance|BindingFlags.NonPublic)
                            .Invoke(table,new object[]{new DataGridViewCellMouseEventArgs(6,-1,5,5,new MouseEventArgs(MouseButtons.Left,1,5,5,0))});
                        clickFlag();Check((int)table[1,0].Value==2&&(int)table[1,1].Value==1&&(int)table[1,2].Value==32,"high, medium, low priority sort");
                        clickFlag();clickFlag();Check((int)table[1,0].Value==32,"priority sort restores load order");
                        small.UpdateFrame(f,sn,"");
                        window.Size=new Size(window.Width+138,window.Height+90);Application.DoEvents();brief=window.Size;
                        CheckCompact(window,small,table);
                        Hit(small,"Cores");
                        var map=small.Controls.OfType<CoreMap>().Single();
                        var accessible=small.AccessibilityObject;
                        Check(accessible.GetChildCount()==small.Controls.Cast<Control>().Count(c=>c.Visible)&&Enumerable.Range(0,accessible.GetChildCount()).Select(i=>accessible.GetChild(i)).Contains(table.AccessibilityObject),"visible controls are accessible");
                        Check(map.Visible&&small.CoresOpen&&window.Height>brief.Height&&table.Top>=map.Bottom,"map expands compact view");
                        window.Size=new Size(window.Width+40,window.Height+51);Application.DoEvents();expanded=window.Size;
                        CheckCompact(window,small,table);
                        var limit=DateTime.Now.AddSeconds(16);
                        CoreInfo[] cores;
                        do{
                            Application.DoEvents();Thread.Sleep(50);
                            cores=Read<CoreInfo[][]>(map,"packages").SelectMany(g=>g).ToArray();
                        }while((cores.Length==0||cores.Any(c=>c.Load<0))&&DateTime.Now<limit);
                        Console.WriteLine("Live chips: {0}  cores: {1}",cores.Select(c=>c.Package).Distinct().Count(),String.Join("  ",cores.Select(c=>c.Label+"="+c.Load.ToString("0.0"))));
                        Check(cores.Length>0&&cores.All(c=>c.Load>=0&&c.Load<=100)&&cores.Sum(c=>c.Threads.Length)==Environment.ProcessorCount,"live readings and coverage");
                        var box=small.Controls.OfType<SecondsBox>().Single();
                        Check(box.Text=="001"&&box.Top>=map.Bottom&&box.Bottom<=table.Top,"numeric interval layout, leading zeros");
                        Snap(small,Path.Combine(dir,"core-live.png"));
                        var liveCards=Read<GpuFrame[]>(map,"cards");
                        var targets=Read<System.Collections.Generic.Dictionary<Rectangle,CoreInfo>>(map,"targets");
                        var coreSize=targets.Keys.First().Size;
                        int cellHeight=coreSize.Height,oldTableHeight=table.Height,oldHeight=window.Height;
                        window.Height+=120;Application.DoEvents();map.Refresh();
                        Check(targets.Keys.First().Height==cellHeight&&table.Height>oldTableHeight,"vertical resize grows table and preserves core cells");
                        window.Height=oldHeight;Application.DoEvents();
                        Console.WriteLine("GPU count: {0}",liveCards.Length);
                        foreach(var video in liveCards){
                            Console.WriteLine("{0} {1} MHz {2} C {3} W {4}",video.Name,video.MHz,video.Celsius,video.Watts,String.Join(", ",video.Engines.Select(c=>c.Threads[0]+" "+c.Load.ToString("0.0"))));
                            Check(video.Engines.Length>0&&video.Engines.All(c=>c.Load>=0&&c.Load<=100),"engine readings on "+video.Name);
                        }
                        window.Width+=280;Application.DoEvents();map.Refresh();
                        Check(targets.Keys.First().Size==coreSize,"horizontal resize preserves core cells");
                        window.Width=window.MinimumSize.Width;Application.DoEvents();map.Refresh();
                        Check(targets.Keys.First().Size==coreSize,"narrow layout preserves core cells");
                        Snap(small,Path.Combine(dir,"narrow.png"));
                        window.Size=expanded;
                        var reader=Read<CoreReader>(map,"reader");
                        var buffer=Read<CoreHistory>(map,"history");
                        Console.WriteLine("Fast CPU counters: {0}, ring bytes: {1}",reader.Fast,buffer.StorageBytes);
                        box.UpButton();Check(box.Text=="002"&&buffer.Values.All(c=>c.Load>=0),"step second preserves values");
                        box.Value=300;box.UpButton();Check(box.Value==300&&buffer.Values.All(c=>c.Load>=0&&c.Seconds>0&&c.Seconds<300),"max interval");
                        box.Value=1;box.DownButton();Check(box.Value==1,"min interval");
                        box.Text="017";Check(box.Value==17&&Read<CoreReader>(map,"reader")==reader&&Read<CoreHistory>(map,"history")==buffer,"manual seconds");
                        if(args.Contains("--long")){
                            box.Value=5;
                            var until=DateTime.Now.AddSeconds(37);
                            while(buffer.Values[0].Seconds<5&&DateTime.Now<until){Application.DoEvents();Thread.Sleep(20);}
                            var wait=DateTime.Now.AddSeconds(26);
                            while(DateTime.Now<wait){Application.DoEvents();Thread.Sleep(20);}
                            var watchChange=System.Diagnostics.Stopwatch.StartNew();
                            box.Value=30;
                            watchChange.Stop();
                            Console.WriteLine("Live switch 5 to 30 took {0} ms, coverage {1}s, average {2:F2}%",watchChange.ElapsedMilliseconds,buffer.Values[0].Seconds,buffer.Values.Average(c=>c.Load));
                            Console.WriteLine("Same buffer {0}, coverage {1}",Read<CoreHistory>(map,"history")==buffer,String.Join(" ",buffer.Values.Select(c=>c.Seconds.ToString("R"))));
                            Check(buffer.Values.All(c=>c.Load>=0&&Math.Abs(c.Seconds-30)<0.0001)&&Read<CoreHistory>(map,"history")==buffer,"30 seconds available before next tick");
                            Check(Read<GpuFrame[]>(map,"cards").SelectMany(card=>card.Engines).All(c=>c.Seconds>=29.9),"GPU immediately uses 30 second history");
                            Snap(small,Path.Combine(dir,"live-30s.png"));
                        }
                        box.Value=6;
                        map.Display(Enumerable.Range(0,16).Select(i=>new CoreInfo{Package=i/8,Number=i,Threads=new[]{"0,0"},Load=i*100.0/15}).ToArray(),"Mock",false);
                        Snap(small,Path.Combine(dir,"dual.png"));
                        Check(Read<CoreInfo[][]>(map,"packages").Length==2,"two packages");
                        Hit(small,"Cores");
                        Check(Read<GpuReader>(map,"gpu")==null&&Read<CoreHistory[]>(map,"gpuHistory").Length==0,"stop GPU and release its history");
                        Check(!map.Visible&&Read<CoreHistory>(map,"history")==null&&!Read<System.Windows.Forms.Timer>(map,"timer").Enabled&&window.Size==brief,"stop when folded and restore");
                        CheckCompact(window,small,table);
                        Hit(small,"Cores");Check(window.Size==expanded,"remember own map size");
                        Hit(small,"Cores");
                        Hit(small,"Подробнее");
                        Check(!small.Visible&&large.Visible,"expand");
                        var collapse=large.Controls.OfType<Button>().Single(b=>b.Text.Contains("Кратко"));
                        var expand=small.Controls.OfType<Button>().Single(b=>b.Text.Contains("Подробнее"));
                        Check(collapse.BackColor==expand.BackColor&&collapse.ForeColor==expand.ForeColor&&collapse.Top>=large.Controls.OfType<DataGridView>().Single().Bottom&&collapse.Right>large.Width-30,"matching footer switch buttons");
                        large.UpdateFrame(f,sn,"Замеры каждые 10 с","");
                        window.Size=new Size(window.Width+220,window.Height+180);Application.DoEvents();full=window.Size;
                        var grid=large.Controls.OfType<DataGridView>().Single();var chart=large.Controls.OfType<Timeline>().Single();
                        Check((int)grid[1,0].Value==32,"combined sorting in history");
                        Check(grid.Height>300&&chart.Height>200&&large.Width==window.ClientSize.Width,"responsive table and graph");
                        Snap(large,Path.Combine(dir,"wide.png"));
                        window.Width=600;Application.DoEvents();
                        Check(window.Width==window.MinimumSize.Width,"clamp old narrow detailed width");
                        foreach(string view in new[]{"Статистика","Запуски","Снимок"}){
                            Hit(large,view);
                            var host=(Panel)large.Parent;
                            Check(!host.VerticalScroll.Visible&&!host.HorizontalScroll.Visible&&host.ClientRectangle==large.Bounds,"no extra dashboard scroll "+view);
                            int used=grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible);
                            Check(!grid.Controls.OfType<HScrollBar>().Any(x=>x.Visible)&&used<=grid.ClientSize.Width-(grid.Controls.OfType<VScrollBar>().Any(x=>x.Visible)?SystemInformation.VerticalScrollBarWidth:0),"last column visible "+view);
                        }
                        Snap(large,Path.Combine(dir,"minimum.png"));
                        int narrow=grid.Columns.GetColumnCount(DataGridViewElementStates.Visible);
                        for(int change=0;change<6;change++){
                            window.Width=change%2==0?full.Width:window.MinimumSize.Width;
                            Application.DoEvents();
                            int visible=grid.Columns.GetColumnCount(DataGridViewElementStates.Visible);
                            Check(visible==(large.Width>=Math.Round(Read<float>(large,"scale")*1500)?grid.ColumnCount:narrow)
                                &&grid.Columns[14].Visible&&grid.Columns[14].DisplayIndex==4
                                &&grid.Columns["Priority"].DisplayIndex==0&&grid.Columns["State"].DisplayIndex==3
                                &&grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible)<=grid.ClientSize.Width-SystemInformation.VerticalScrollBarWidth,
                                "resize keeps Parent and all active columns in view "+change);
                        }
                        window.Size=full;Application.DoEvents();
                        Hit(large,"Кратко");Check(window.Size==brief,"restore compact after switch");
                        Hit(small,"Подробнее");Console.WriteLine("expected {0}, actual {1}",full,window.Size);Check(window.Size==full,"restore details after switch");
                        window.Location=new Point(-32000,-32000);
                        watch.Show();Application.DoEvents();
                        Check(Screen.AllScreens.Any(x=>WindowMemory.Reachable(window.Bounds,x.WorkingArea))&&window.Size==full,"recover lost detailed window");
                        var normal=window.Bounds;
                        window.WindowState=FormWindowState.Maximized;Application.DoEvents();
                        window.WindowState=FormWindowState.Minimized;Application.DoEvents();
                        watch.Show();Application.DoEvents();
                        Check(window.Visible&&window.WindowState==FormWindowState.Maximized,"restore maximized from tray");
                        window.WindowState=FormWindowState.Normal;Application.DoEvents();
                        Check(window.Bounds==normal,"restore normal bounds after maximized tray cycle");
                        window.Close();Application.DoEvents();Check(!window.Visible,"close to tray");
                    }else if(turn==1){
                        Check(large.Visible&&window.Size==full,"restore mode and detailed size on restart");
                        Hit(large,"Кратко");Check(window.Size==brief,"restore compact size on restart");
                    }
                    if(turn==1){
                        window.Width-=100;Application.DoEvents();
                        Hit(small,"Подробнее");Hit(large,"Кратко");Application.DoEvents();
                        CheckCompact(window,small,small.Controls.OfType<DataGridView>().Single());
                        window.WindowState=FormWindowState.Normal;Application.DoEvents();
                        Check(window.Size==brief,"restore fixed width after switching");
                        Check(small.Controls.OfType<SecondsBox>().Single().Value==6,"persist manual interval across views");
                        Hit(small,"Cores");
                        Hit(small,"Подробнее");
                        var map=small.Controls.OfType<CoreMap>().Single();
                        Check(!Read<System.Windows.Forms.Timer>(map,"timer").Enabled,"stop on switching to details");
                        Hit(large,"Кратко");
                        window.Close();Application.DoEvents();
                        Check(!Read<System.Windows.Forms.Timer>(map,"timer").Enabled,"stop in tray");
                    }else if(turn==2){
                        Check(small.Controls.OfType<SecondsBox>().Single().Value==6,"remember refresh interval");
                        Check(small.Visible&&small.CoresOpen&&window.Size==expanded,"restore map on restart");
                    }
                    watch.ExitThread();watch.Dispose();
                }
            }
            return 0;
        }catch(Exception ex){Console.WriteLine(ex);return 1;}
    }
 }
}

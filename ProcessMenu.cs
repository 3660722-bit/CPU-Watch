using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace CpuWatch {
    // WinForms drop-downs have their own renderer and system text colors.
    sealed class DarkMenu:ToolStripProfessionalRenderer {
        public static void Apply(ToolStripDropDown menu){
            menu.BackColor=Style.Panel;
            menu.ForeColor=Style.Ink;
            menu.Renderer=new DarkMenu{RoundedEdges=false};
        }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){
            e.Graphics.Clear(Style.Panel);
        }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e){}
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
            bool hot=e.Item.Enabled&&(e.Item.Selected||e.Item.Pressed);
            using(var brush=new SolidBrush(hot?Style.Line:Style.Panel))
                e.Graphics.FillRectangle(brush,new Rectangle(Point.Empty,e.Item.Size));
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){
            using(var pen=new Pen(Style.Line))e.Graphics.DrawRectangle(pen,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e){
            int y=e.Item.Height/2;
            using(var pen=new Pen(Style.Line))e.Graphics.DrawLine(pen,3,y,e.Item.Width-4,y);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e){
            e.ArrowColor=e.Item.Enabled?Style.Mint:Style.Muted;
            base.OnRenderArrow(e);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e){
            var r=e.ImageRectangle;
            using(var pen=new Pen(e.Item.Enabled?Style.Mint:Style.Muted,Math.Max(2,r.Height/8))){
                e.Graphics.DrawLines(pen,new[]{new Point(r.Left+r.Width/6,r.Top+r.Height/2),
                    new Point(r.Left+2*r.Width/5,r.Top+3*r.Height/4),new Point(r.Left+5*r.Width/6,r.Top+r.Height/4)});
            }
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e){
            var option=e.Item as ToolStripMenuItem;
            if(!e.Item.Enabled){
                TextRenderer.DrawText(e.Graphics,e.Text,e.TextFont,e.TextRectangle,Style.Muted,e.TextFormat);
                return;
            }
            e.TextColor=option==null?e.Item.ForeColor:option.Checked?Style.Mint:Style.Ink;
            base.OnRenderItemText(e);
        }
    }

    // Read the executable only on demand. The history never stores paths.
    static class ProcessMenu {
        [DllImport("kernel32.dll")]
        internal static extern SafeWaitHandle OpenProcess(uint access,bool inherit,int pid);
        [DllImport("kernel32.dll")]
        static extern bool GetProcessTimes(SafeWaitHandle handle,out long created,out long exited,out long kernel,out long user);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(SafeWaitHandle handle,int flags,StringBuilder path,ref int size);

        internal static string ImagePath(Instance row){
            if(row.Pid<=0||row.Born<=0)return null;
            using(var handle=OpenProcess(0x1000,false,row.Pid)) // PROCESS_QUERY_LIMITED_INFORMATION
                return ImagePath(handle,row.Born);
        }
        internal static string ImagePath(SafeWaitHandle handle,long expectedBirth){
            if(handle.IsInvalid||expectedBirth<=0)return null;
            long born,exit,kernel,user;
            // Both timestamps are Windows FILETIME. Never use a recycled PID.
            if(!GetProcessTimes(handle,out born,out exit,out kernel,out user)||born!=expectedBirth||exit!=0)return null;
            int size=32768;
            var path=new StringBuilder(size);
            return QueryFullProcessImageName(handle,0,path,ref size)&&size>0?path.ToString():null;
        }

        [DllImport("shell32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
        static extern bool SHObjectProperties(IntPtr parent,uint type,string path,string page);
        internal static bool ShowProperties(IntPtr parent,string path){
            return !String.IsNullOrEmpty(path)&&File.Exists(path)&&SHObjectProperties(parent,2,path,null);
        }
        internal static string SearchUrl(Signal item){
            if(item==null||String.IsNullOrWhiteSpace(item.Subject))return null;
            // Subjects can also be marker titles, device identifiers or imported log names.
            string name=Evidence.Clean(item.Subject).Trim();
            if(name.Length==0||name==Lang.T("Неизвестно","Unknown")||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return null;
            bool service=item.Type==Lang.T("Службы","Services");
            if(!service&&item.Type!=Lang.T("Запуски","Starts")&&item.Type!=Lang.T("Рост ресурсов","Resource growth")&&
                item.Type!=Lang.T("Нагрузка","Load")&&item.Type!=Lang.T("Падения","Crashes")&&item.Type!=Lang.T("Зависания","Hangs")&&
                item.Type!=Lang.T("Предупреждения","Warnings")&&
                !(item.Type==Lang.T("Отчёты WER","WER reports")&&name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)))return null;
            string query="\""+name+"\" "+(service?Lang.T("служба Windows","Windows service"):Lang.T("что за процесс Windows","Windows process"));
            return "https://www.google.com/search?q="+Uri.EscapeDataString(query);
        }
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr OpenSCManager(string machine,string database,uint access);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
        static extern bool GetServiceKeyName(IntPtr manager,string displayName,StringBuilder key,ref int length);
        [DllImport("advapi32.dll")]
        static extern bool CloseServiceHandle(IntPtr handle);
        static string ServiceImage(string name){
            var manager=OpenSCManager(null,null,1);
            if(manager==IntPtr.Zero)return null;
            try{
                int size=512;
                var key=new StringBuilder(size);
                if(!GetServiceKeyName(manager,name,key,ref size))return null;
                using(var service=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+key)){
                    string command=service==null?null:service.GetValue("ImagePath") as string;
                    if(String.IsNullOrWhiteSpace(command))return null;
                    command=command.Trim();
                    if(command.StartsWith("\""))return command.Split('"')[1];
                    return command.Split(' ')[0];
                }
            }finally{CloseServiceHandle(manager);}
        }
        // Only resolve an exact instance, a matching local event image, or the registered service binary.
        internal static string DiagnosticImage(Signal item,Frame nearest=null){
            try{
                if(item==null)return null;
                string path=null;
                if(item.Run!=null)path=ImagePath(item.Run);
                else if(item.Born>0)path=ImagePath(new Instance{Pid=item.Pid,Born=item.Born});
                else if(item.Type==Lang.T("Службы","Services"))path=ServiceImage(item.Subject);
                else if(!String.IsNullOrEmpty(item.EventImage)){
                    if(String.Equals(Path.GetFileName(item.EventImage),item.Subject,StringComparison.OrdinalIgnoreCase))path=item.EventImage;
                }else if(nearest!=null&&item.Pid>0&&Math.Abs(nearest.T-item.Time)<=10){
                    foreach(var p in nearest.Rows){
                        if(p.Pid!=item.Pid||!String.Equals(AlertRules.Key(p.Name),AlertRules.Key(item.Subject),StringComparison.OrdinalIgnoreCase))continue;
                        long started=(p.Born-116444736000000000L)/10000000;
                        if(item.Type==Lang.T("Запуски","Starts")?Math.Abs(started-item.Time)<=1:started<=item.Time)
                            path=ImagePath(p);
                        break;
                    }
                }
                if(String.IsNullOrEmpty(path)||path.Length<4||path[1]!=':'||path[2]!='\\'||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return null;
                return File.Exists(path)?path:null;
            }catch(Exception ex){
                if(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException||ex is System.Security.SecurityException||ex is NotSupportedException)return null;
                throw;
            }
        }

        internal static string Summary(Instance row,bool names){
            var b=new StringBuilder();
            b.AppendLine(Lang.T("# CPU Watch · Проверка процесса","# CPU Watch · Process review"));
            b.AppendLine(names?row.Name+" · PID "+row.Pid:Lang.T("Имя и PID скрыты","Name and PID hidden"));
            var sample=row as Entry;
            if(row.Born==0){
                if(row.First>0)b.AppendLine(Lang.T("Запуск  ","Started  ")+Frame.Epoch.AddMilliseconds(row.First).ToLocalTime().ToString("g"));
                if(row.Last>0)b.AppendLine(Lang.T("Завершение  ","Exited  ")+Frame.Epoch.AddMilliseconds(row.Last).ToLocalTime().ToString("g"));
                b.AppendLine(Lang.T("Событие запуска или завершения без показателей нагрузки.","Lifecycle event without resource measurements."));
            }else if(sample!=null){
                b.AppendLine(Lang.T("Замер  ","Sample  ")+Frame.Local(row.First).ToString("G"));
                for(int i=0;i<sample.V.Length;i++)if(sample.V[i]>=0)
                    b.AppendLine(Style.Titles[i]+"  "+Style.Format(sample.V[i],i));
            }else{
                b.AppendLine(Frame.Local(row.First).ToString("G")+" — "+Frame.Local(row.Last).ToString("G"));
                b.AppendLine(Lang.T("Пики за период","Peaks in range"));
                var peaks=new[]{row.CpuMax,row.GpuMax,row.RamMax,row.VramMax};
                for(int i=0;i<peaks.Length;i++)if(peaks[i]>=0)b.AppendLine(Style.Titles[i]+"  "+Style.Format(peaks[i],i));
            }
            b.AppendLine();
            b.AppendLine(Lang.T("Оцени, что в этих данных необычно и что можно объяснить обычной нагрузкой. По одним показателям нельзя установить вредоносность.",
                "Explain which readings look unusual and which could reflect normal work. Resource use alone cannot establish malicious intent."));
            return b.ToString();
        }

        internal static ContextMenuStrip CreateMenu(Control owner){
            var menu=new ContextMenuStrip{ShowImageMargin=false,Font=owner.Font};
            DarkMenu.Apply(menu);
            owner.Disposed+=(s,e)=>menu.Dispose();
            return menu;
        }
        internal static void AddCommand(ContextMenuStrip menu,string label,Action action,string unavailable=null){
            var item=new ToolStripMenuItem(label){ForeColor=Style.Ink,Padding=new Padding(6,4,6,4),Enabled=action!=null};
            if(action==null)item.ToolTipText=unavailable??Lang.T("Не удалось проверить путь к файлу.","Could not verify the file path.");
            else item.Click+=(s,e)=>{
                try{action();}
                catch(Exception ex){
                    if(!(ex is ExternalException||ex is IOException||ex is UnauthorizedAccessException||ex is InvalidOperationException||ex is System.ComponentModel.Win32Exception))throw;
                    MessageBox.Show(menu.SourceControl,ex.Message,"CPU Watch",MessageBoxButtons.OK,MessageBoxIcon.Information);
                }
            };
            menu.Items.Add(item);
        }
        internal static void AddIdentity(ContextMenuStrip menu,string name,int pid,string path,Action<string> copy){
            string title=name.Length>46?name.Substring(0,43)+"…":name;
            if(pid>0)title+="   ·   PID "+pid;
            menu.Items.Add(new ToolStripLabel(title.Replace("&","&&")){ForeColor=Style.Mint,Padding=new Padding(6,5,6,5),ToolTipText=name});
            AddCommand(menu,Lang.T("Копировать имя","Copy name"),()=>copy(name));
            AddCommand(menu,Lang.T("Копировать PID","Copy PID"),pid<=0?null:(Action)(()=>copy(pid.ToString())),
                Lang.T("В записи нет PID.","This record has no PID."));
            AddCommand(menu,Lang.T("Копировать путь","Copy path"),path==null?null:(Action)(()=>copy(path)));
            AddCommand(menu,Lang.T("Показать в папке","Show in folder"),path==null?null:(Action)(()=>{
                if(!File.Exists(path))throw new FileNotFoundException(Lang.T("Файл больше недоступен.","The file is no longer available."));
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                    "/select,\""+path+"\""){UseShellExecute=false});
            }));
        }
        internal static void AddRules(ContextMenuStrip menu,AlertRules rules,string key){
            if(rules!=null&&key!=null){
                var alerts=rules.Menu(key);
                alerts.ForeColor=Style.Ink;
                alerts.Padding=new Padding(6,4,6,4);
                menu.Items.Add(alerts);
            }
        }

        public static ContextMenuStrip Attach(DataGridView grid,Func<int,Instance> lookup,Action<Instance> graph,AlertRules rules=null,Archive archive=null,Func<BalancePlanner> planner=null,Func<bool> readOnly=null){
            // A sample can reorder the virtual grid between clicks. Keep the first lifetime.
            Instance pressed=null;int pressedIndex=-1;
            grid.CellMouseDown+=(s,e)=>{
                if(e.Button!=MouseButtons.Left||e.Clicks!=1)return;
                pressedIndex=e.RowIndex;pressed=e.RowIndex<0?null:lookup(e.RowIndex);
            };
            Action<Instance> controls=row=>{
                if(row==null||row is ProcessGroup||readOnly!=null&&readOnly())return;
                if(row.Born==0)row=new Instance{Pid=row.Pid,Name=row.Name,First=row.First/1000,Last=row.Last/1000};
                HandleReview.ShowFor(grid.FindForm(),archive,row,planner==null?null:planner());
            };
            grid.CellMouseDoubleClick+=(s,e)=>{
                if(e.Button!=MouseButtons.Left||e.RowIndex<0)return;
                var row=pressedIndex==e.RowIndex?pressed:lookup(e.RowIndex);
                pressed=null;pressedIndex=-1;
                controls(row);
            };
            var menu=CreateMenu(grid);
            // Snapshot the target before opening, since a refresh can reorder virtual rows.
            Instance right=null;
            Action<Instance,Point> show=(row,location)=>{
                if(row==null||row is ProcessGroup)return;
                while(menu.Items.Count>0)menu.Items[0].Dispose();
                string path=ImagePath(row);
                AddIdentity(menu,row.Name,row.Pid,path,Clipboard.SetText);
                TaskActions.Add(menu,grid,row,path,readOnly!=null&&readOnly());
                menu.Items.Add(new ToolStripSeparator());
                AddCommand(menu,Lang.T("Открыть график","View graph"),()=>graph(row));
                if((readOnly==null||!readOnly())&&archive!=null&&row.Born>0)AddCommand(menu,Lang.T("Handles и управление…","Handles and controls…"),()=>controls(row));
                AddCommand(menu,Lang.T("Проверить с ИИ…","Review with AI…"),()=>{
                    string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CpuWatch");
                    ReportWindow.Open(grid.FindForm(),folder,names=>Summary(row,names));
                });
                if(readOnly==null||!readOnly())AddRules(menu,rules,AlertRules.Key(row.Name));
                menu.Show(grid,location);
            };
            grid.MouseDown+=(s,e)=>{
                if(e.Button!=MouseButtons.Right)return;
                var hit=grid.HitTest(e.X,e.Y);
                right=hit.Type==DataGridViewHitTestType.Cell?lookup(hit.RowIndex):null;
            };
            grid.MouseUp+=(s,e)=>{
                if(e.Button!=MouseButtons.Right)return;
                var hit=grid.HitTest(e.X,e.Y);
                var target=right;right=null;
                if(hit.Type==DataGridViewHitTestType.Cell)show(target,e.Location);
            };
            grid.KeyDown+=(s,e)=>{
                if(e.KeyCode!=Keys.Apps&&e.KeyData!=(Keys.Shift|Keys.F10))return;
                var cell=grid.CurrentCell;
                if(cell==null)return;
                e.SuppressKeyPress=true;
                var rect=grid.GetCellDisplayRectangle(cell.ColumnIndex,cell.RowIndex,true);
                show(lookup(cell.RowIndex),new Point(rect.Left,rect.Bottom));
            };
            return menu;
        }
    }
}

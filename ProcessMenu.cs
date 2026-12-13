using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace CpuWatch {
    // Read the executable only on demand. The history never stores paths.
    static class ProcessMenu {
        [DllImport("kernel32.dll")]
        static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
        [DllImport("kernel32.dll")]
        static extern bool GetProcessTimes(IntPtr handle,out long created,out long exited,out long kernel,out long user);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr handle,int flags,StringBuilder path,ref int size);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        internal static string ImagePath(Instance row){
            if(row.Pid<=0||row.Born<=0)return null;
            IntPtr handle=OpenProcess(0x1000,false,row.Pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if(handle==IntPtr.Zero)return null;
            try{
                long born,exit,kernel,user;
                // Both timestamps are Windows FILETIME. Never use a recycled PID.
                if(!GetProcessTimes(handle,out born,out exit,out kernel,out user)||born!=row.Born||exit!=0)return null;
                int size=32768;
                var path=new StringBuilder(size);
                return QueryFullProcessImageName(handle,0,path,ref size)&&size>0?path.ToString():null;
            }finally{CloseHandle(handle);}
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

        sealed class DarkMenu:ToolStripProfessionalRenderer {
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
                using(var brush=new SolidBrush(e.Item.Selected&&e.Item.Enabled?Style.Line:Style.Panel))
                    e.Graphics.FillRectangle(brush,new Rectangle(Point.Empty,e.Item.Size));
            }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){
                using(var pen=new Pen(Style.Line))e.Graphics.DrawRectangle(pen,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1);
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e){
                if(!e.Item.Enabled)e.TextColor=Style.Muted;
                base.OnRenderItemText(e);
            }
        }

        public static ContextMenuStrip Attach(DataGridView grid,Func<int,Instance> lookup,Action<Instance> graph){
            var menu=new ContextMenuStrip{BackColor=Style.Panel,ForeColor=Style.Ink,ShowImageMargin=false,Renderer=new DarkMenu(),Font=grid.Font};
            grid.Disposed+=(s,e)=>menu.Dispose();
            // Snapshot the target before opening, since a refresh can reorder virtual rows.
            Action<int,Point> show=(index,location)=>{
                Instance row=index<0?null:lookup(index);
                if(row==null)return;
                while(menu.Items.Count>0)menu.Items[0].Dispose();
                string path=ImagePath(row);
                var heading=new ToolStripLabel((row.Name+"   ·   PID "+row.Pid).Replace("&","&&")){ForeColor=Style.Mint,Padding=new Padding(6,5,6,5)};
                menu.Items.Add(heading);
                Action<string,Action> add=(label,action)=>{
                    var item=new ToolStripMenuItem(label){ForeColor=Style.Ink,Padding=new Padding(6,4,6,4),Enabled=action!=null};
                    if(action==null)item.ToolTipText=Lang.T("Путь недоступен. Процесс закрыт, защищён или известен только по событию.","Path unavailable. The process exited, is protected or has only an event record.");
                    else item.Click+=(s,e)=>{
                        try{action();}
                        catch(Exception ex){
                            if(!(ex is ExternalException||ex is IOException||ex is UnauthorizedAccessException||ex is InvalidOperationException))throw;
                            MessageBox.Show(grid,ex.Message,"CPU Watch",MessageBoxButtons.OK,MessageBoxIcon.Information);
                        }
                    };
                    menu.Items.Add(item);
                };
                add(Lang.T("Копировать имя","Copy name"),()=>Clipboard.SetText(row.Name));
                add(Lang.T("Копировать PID","Copy PID"),()=>Clipboard.SetText(row.Pid.ToString()));
                add(Lang.T("Копировать путь","Copy path"),path==null?null:(Action)(()=>Clipboard.SetText(path)));
                add(Lang.T("Показать в папке","Show in folder"),path==null?null:(Action)(()=>{
                    if(!File.Exists(path))throw new FileNotFoundException(Lang.T("Файл больше недоступен.","The file is no longer available."));
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                        "/select,\""+path+"\""){UseShellExecute=false});
                }));
                menu.Items.Add(new ToolStripSeparator());
                add(Lang.T("Открыть график","View graph"),()=>graph(row));
                add(Lang.T("Проверить с ИИ…","Review with AI…"),()=>{
                    string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CpuWatch");
                    using(var dialog=new ReportWindow(folder,names=>Summary(row,names)))dialog.ShowDialog(grid.FindForm());
                });
                menu.Show(grid,location);
            };
            grid.MouseUp+=(s,e)=>{
                if(e.Button!=MouseButtons.Right)return;
                var hit=grid.HitTest(e.X,e.Y);
                if(hit.Type==DataGridViewHitTestType.Cell)show(hit.RowIndex,e.Location);
            };
            grid.KeyDown+=(s,e)=>{
                if(e.KeyCode!=Keys.Apps&&e.KeyData!=(Keys.Shift|Keys.F10))return;
                var cell=grid.CurrentCell;
                if(cell==null)return;
                e.SuppressKeyPress=true;
                var rect=grid.GetCellDisplayRectangle(cell.ColumnIndex,cell.RowIndex,true);
                show(cell.RowIndex,new Point(rect.Left,rect.Bottom));
            };
            return menu;
        }
    }
}

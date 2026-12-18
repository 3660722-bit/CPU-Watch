using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace CpuWatch {
    // Only opened from a user action. Do not enumerate windows on every sample.
    static class TaskActions {
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window,int cmd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
        [DllImport("kernel32.dll")] static extern bool IsProcessCritical(SafeWaitHandle process,out bool critical);
        [DllImport("kernel32.dll")] static extern uint GetPriorityClass(SafeWaitHandle process);
        [DllImport("kernel32.dll")] static extern bool SetPriorityClass(SafeWaitHandle process,uint value);

        internal static string Title {get{return Lang.T("Задачи","Tasks");}}
        internal static string NewTitle {get{return Lang.T("+ Новая задача","+ New task");}}
        static string Gone {get{return Lang.T("Процесс завершён или недоступен.","Process exited or access denied.");}}
        static void Info(Control owner,string text){
            if(!owner.IsDisposed)MessageBox.Show(owner,text,"CPU Watch",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        internal static bool Confirm(Control owner,string text){
            return !owner.IsDisposed&&MessageBox.Show(owner,text,"CPU Watch",MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        }
        internal static void Launch(Control owner){
            using(var picker=new OpenFileDialog{Title=NewTitle,Filter="Windows (*.exe)|*.exe",
                CheckFileExists=true,RestoreDirectory=true,Multiselect=false}){
                if(picker.ShowDialog(owner)!=DialogResult.OK)return;
                string exe=picker.FileName;
                if(!String.Equals(Path.GetExtension(exe),".exe",StringComparison.OrdinalIgnoreCase))return;
                try{
                    using(Process.Start(new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)})){}
                }catch(Exception ex){Info(owner,ex.Message);}
            }
        }
        static IntPtr Window(Instance row){
            try{
                using(var p=Process.GetProcessById(row.Pid)){
                    uint owner;
                    var hwnd=p.MainWindowHandle;
                    if(hwnd!=IntPtr.Zero&&GetWindowThreadProcessId(hwnd,out owner)!=0&&owner==row.Pid&&
                       ProcessMenu.ImagePath(row)!=null)return hwnd;
                }
            }catch(ArgumentException){}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            return IntPtr.Zero;
        }
        static void Activate(Control owner,Instance row){
            var hwnd=Window(row);
            if(hwnd==IntPtr.Zero){Info(owner,Gone);return;}
            if(IsIconic(hwnd))ShowWindowAsync(hwnd,9);
            if(!SetForegroundWindow(hwnd))Info(owner,Lang.T("Windows не переключила окно.","Windows could not activate the window."));
        }
        static readonly uint[] levels={0x40,0x4000,0x20,0x8000};
        static string PriorityName(uint value){
            switch(value){
                case 0x40:return Lang.T("Низкий","Low");
                case 0x4000:return Lang.T("Ниже среднего","Below normal");
                case 0x20:return Lang.T("Обычный","Normal");
                case 0x8000:return Lang.T("Выше среднего","Above normal");
                default:return "—";
            }
        }
        internal static uint Priority(Instance row,uint expected=0,uint requested=0){
            if(row==null||row is ProcessGroup||row.Pid<=4||row.Born<=0||
               (requested!=0&&Array.IndexOf(levels,requested)<0))return 0;
            try{
                using(var me=Process.GetCurrentProcess())
                using(var handle=ProcessMenu.OpenProcess(0x1000|0x200,false,row.Pid)){
                    bool critical;
                    var path=ProcessMenu.ImagePath(handle,row.Born);
                    if(me.Id==row.Pid||ProcessControl.WindowsFile(path)||!ForceStop.SameUser(handle)||
                       !IsProcessCritical(handle,out critical)||critical||ProcessControl.Admin())return 0;
                    using(var other=Process.GetProcessById(row.Pid))
                        if(other.SessionId==0||other.SessionId!=me.SessionId)return 0;
                    uint current=GetPriorityClass(handle);
                    if(Array.IndexOf(levels,current)<0)return 0;
                    if(requested==0)return current;
                    if(current!=expected||!SetPriorityClass(handle,requested))return 0;
                    return GetPriorityClass(handle);
                }
            }catch(Exception){return 0;}
        }
        static void Priorities(ContextMenuStrip menu,Control owner,Instance row){
            uint current=Priority(row);
            var top=new ToolStripMenuItem(Lang.T("Приоритет CPU","CPU priority")){Enabled=current!=0};
            DarkMenu.Apply(top.DropDown);
            menu.Items.Add(top);
            if(current==0)return;
            foreach(uint value in levels){
                uint target=value;
                var option=new ToolStripMenuItem(PriorityName(target)){Checked=current==target};
                option.Click+=(s,e)=>{
                    if(current==target||!Confirm(owner,row.Name+"  ·  PID "+row.Pid+"\n\n"+
                        top.Text+"   "+PriorityName(current)+" → "+PriorityName(target)+"\n"+
                        Lang.T("Только для этого запуска.","Only for this run.")))return;
                    if(Priority(row,current,target)!=target)Info(owner,Lang.T("Не удалось изменить приоритет.","Could not change priority."));
                };
                top.DropDownItems.Add(option);
            }
        }
        internal static async void ControlTask(Control owner,Instance row,bool restart,bool force){
            try{
                string question;
                Func<string> execute;
                if(force){
                    var plan=await Task.Run(()=>ForceStop.Resolve(row));
                    if(plan==null){Info(owner,Gone);return;}
                    question=plan.Question();execute=plan.Execute;
                }else{
                    var plan=await Task.Run(()=>ProcessControl.Resolve(row));
                    if(plan==null||plan.Service!=null||(restart&&!plan.CanRestart)){Info(owner,Gone);return;}
                    question=plan.Question(restart)+"\nPID "+row.Pid;execute=()=>plan.Execute(restart);
                }
                if(!owner.IsDisposed&&owner.Visible&&Confirm(owner,question))Info(owner,await Task.Run(execute));
            }catch(Exception ex){Info(owner,ex.Message);}
        }
        internal static void Add(ContextMenuStrip menu,Control owner,Instance row,string path,bool readOnly){
            if(row==null||row is ProcessGroup)return;
            ProcessMenu.AddCommand(menu,Lang.T("Свойства файла","File properties"),path==null?null:(Action)(()=>{
                if(!ProcessMenu.ShowProperties(owner.Handle,path))Info(owner,Gone);
            }));
            var url=ProcessMenu.SearchUrl(new Signal{Subject=row.Name,Type=Lang.T("Запуски","Starts")});
            if(url!=null)ProcessMenu.AddCommand(menu,Lang.T("Искать в Google","Search Google"),()=>{
                using(Process.Start(new ProcessStartInfo(url){UseShellExecute=true})){}
            });
            if(readOnly||path==null||row.Born<=0||row.Pid<=4)return;
            bool hasWindow=Window(row)!=IntPtr.Zero;
            menu.Items.Add(new ToolStripSeparator());
            if(hasWindow)ProcessMenu.AddCommand(menu,Lang.T("Переключиться","Switch to"),()=>Activate(owner,row));
            Priorities(menu,owner,row);
            bool canClose=hasWindow&&!ProcessControl.WindowsFile(path)&&
                path.IndexOf(@"\WindowsApps\",StringComparison.OrdinalIgnoreCase)<0&&!ProcessControl.Admin();
            using(var self=Process.GetCurrentProcess())canClose&=row.Pid!=self.Id;
            if(canClose){
                ProcessMenu.AddCommand(menu,Lang.T("Закрыть окно…","Close window…"),()=>ControlTask(owner,row,false,false));
                ProcessMenu.AddCommand(menu,Lang.T("Перезапустить…","Restart…"),()=>ControlTask(owner,row,true,false));
            }
            if(ForceStop.Resolve(row)!=null)
                ProcessMenu.AddCommand(menu,Lang.T("Завершить задачу…","End task…"),()=>ControlTask(owner,row,false,true));
        }
    }
}

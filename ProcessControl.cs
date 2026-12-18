using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Threading;
using System.Windows.Forms;
using System.Security.Principal;

namespace CpuWatch {
    // Actions are bound to a live lifetime. Neither history nor a log entry can supply a command.
    sealed class ProcessControl {
        public Instance Target;
        public string PathName,Service;
        public int ServicePid;
        public bool CanRestart=true;
        [System.Runtime.InteropServices.DllImport("advapi32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr OpenSCManager(string machine,string db,uint access);
        [System.Runtime.InteropServices.DllImport("advapi32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr OpenService(IntPtr manager,string name,uint access);
        [System.Runtime.InteropServices.DllImport("advapi32.dll")]
        static extern bool CloseServiceHandle(IntPtr h);
        static bool Allowed(string name,bool restart){
            return CanControl(name,restart?0x34u:0x24u);
        }
        internal static bool CanControl(string name,uint rights){
            var manager=OpenSCManager(null,null,1);
            if(manager==IntPtr.Zero)return false;
            try{
                // Access check only. Each action requests its own set of rights.
                var handle=OpenService(manager,name,rights);
                if(handle==IntPtr.Zero)return false;
                CloseServiceHandle(handle);return true;
            }finally{CloseServiceHandle(manager);}
        }
        internal static bool Startable(string mode){
            return String.Equals(mode,"Auto",StringComparison.OrdinalIgnoreCase)||
                String.Equals(mode,"Manual",StringComparison.OrdinalIgnoreCase);
        }
        public long ServiceBorn;
        public bool Parent {get{return Service!=null&&ServicePid!=Target.Pid;}}
        public string Label {get{return Service==null?PathName:
            (Parent?Lang.T("Родительская служба ","Parent service "):Lang.T("Служба ","Service "))+Service+" · PID "+ServicePid;}}
        static bool SameTime(int pid,long born){
            return ProcessMenu.ImagePath(new Instance{Pid=pid,Born=born})!=null;
        }
        internal static bool WindowsFile(string path){
            string root=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return String.IsNullOrEmpty(path)||path.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase);
        }
        static int ParentId(int pid){
            using(var q=new ManagementObjectSearcher("SELECT ParentProcessId FROM Win32_Process WHERE ProcessId="+pid))
            using(var rows=q.Get())foreach(ManagementObject row in rows)using(row)return Convert.ToInt32(row["ParentProcessId"]);
            return 0;
        }
        static ManagementObject ServiceFor(int pid){
            using(var q=new ManagementObjectSearcher("SELECT * FROM Win32_Service WHERE ProcessId="+pid))
            using(var rows=q.Get()){
                if(rows.Count!=1)return null;
                foreach(ManagementObject row in rows)return row;
            }
            return null;
        }
        public static ProcessControl Resolve(Instance row){
            try{
                using(var self=Process.GetCurrentProcess())if(row==null||row.Pid<=4||row.Born<=0||row.Pid==self.Id)return null;
                string path=ProcessMenu.ImagePath(row);
                if(WindowsFile(path)||!File.Exists(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)
                    ||path.IndexOf(@"\WindowsApps\",StringComparison.OrdinalIgnoreCase)>=0)return null;
                var plan=new ProcessControl{Target=row,PathName=path};
                using(var process=Process.GetProcessById(row.Pid)){
                    if(process.SessionId!=0&&process.MainWindowHandle!=IntPtr.Zero){
                        using(var current=Process.GetCurrentProcess())
                            if(current.SessionId==process.SessionId&&!Admin())return plan;
                        return null;
                    }
                    int pid=row.Pid;
                    // Only offer the known Razer owner, never a generic parent such as Explorer.
                    if(process.SessionId!=0){
                        if(!Path.GetFileName(path).StartsWith("RzDLLService_",StringComparison.OrdinalIgnoreCase))return null;
                        pid=ParentId(row.Pid);
                        if(pid<=4)return null;
                    }
                    using(var svc=ServiceFor(pid)){
                        if(svc==null||!Convert.ToBoolean(svc["AcceptStop"])||(string)svc["State"]!="Running"||
                            (string)svc["ServiceType"]!="Own Process")return null;
                        string service=(string)svc["Name"];
                        var owner=pid!=row.Pid?Sampler.Read().Find(p=>p.Id==pid):null;
                        if(pid!=row.Pid&&owner==null)return null;
                        long birth=owner==null?row.Born:owner.Start;
                        string image=ProcessMenu.ImagePath(new Instance{Pid=pid,Born=birth});
                        if(image==null&&!Admin()&&owner!=null&&owner.Name.Equals("razer_elevation_service",StringComparison.OrdinalIgnoreCase))
                            image=Convert.ToString(svc["PathName"]).Trim('"');
                        if(WindowsFile(image)||birth>row.Born)return null;
                        if(pid!=row.Pid&&(service!="Razer Elevation Service"||
                            !Path.GetFileName(image).Equals("razer_elevation_service.exe",StringComparison.OrdinalIgnoreCase)))return null;
                        plan.Service=service;plan.ServicePid=pid;plan.ServiceBorn=birth;
                        plan.CanRestart=Startable((string)svc["StartMode"])&&(!Admin()||Allowed(service,true));
                        return plan;
                    }
                }
            }catch(Exception){return null;}
        }
        internal static bool Admin(){
            using(var id=WindowsIdentity.GetCurrent())return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        bool Matches(ProcessControl p){
            return p!=null&&p.Target.Key==Target.Key&&p.PathName==PathName&&p.Service==Service&&p.ServicePid==ServicePid&&p.ServiceBorn==ServiceBorn;
        }
        public string Question(bool restart){
            string msg=Lang.T("Перезапустить","Restart");
            if(!restart)msg=Lang.T("Остановить","Stop");
            msg+=" "+(Service??Path.GetFileName(PathName))+"?\n\n"+Label+"\n";
            if(Parent)msg+=Lang.T("Это затронет работу Razer. Служба запустила выбранный процесс, но он может остаться запущенным.","This affects Razer. The service started the selected process, but it may keep running.")+"\n";
            if(Service!=null)msg+=Lang.T("Функции устройства могут стать недоступны. Тип запуска не изменится.","Device features may become unavailable. Startup settings will not change.");
            else msg+=Lang.T("Сохраните работу. Приложение получит запрос на закрытие.","Save your work. The app will be asked to close.")+
                (restart?Lang.T(" Новый запуск без аргументов командной строки."," Relaunch will use no command-line arguments."):"");
            return msg;
        }
        const int Changed=2,StopFailed=3,StartFailed=4,StillRunning=5,Unavailable=7;
        internal bool SupportsSmartRestart(){
            if(!Parent||Service!="Razer Elevation Service"||!CanRestart||!Allowed(Service,true))return false;
            var expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"Razer\razer_elevation_service\razer_elevation_service.exe");
            string image=ProcessMenu.ImagePath(new Instance{Pid=ServicePid,Born=ServiceBorn});
            return String.Equals(image,expected,StringComparison.OrdinalIgnoreCase);
        }
        internal int SmartRestartService(Func<bool> ready){
            if(!SupportsSmartRestart())return Unavailable;
            return ServiceAction(true,ready);
        }
        int ServiceAction(bool restart,Func<bool> beforeStop=null){
            if(Service==null||!Matches(Resolve(Target)))return Changed;
            using(var svc=ServiceFor(ServicePid)){
                if(svc==null||(string)svc["Name"]!=Service||!SameTime(ServicePid,ServiceBorn))return Changed;
                if(!Allowed(Service,restart)||restart&&!Startable((string)svc["StartMode"]))return Unavailable;
                if(beforeStop!=null&&!beforeStop())return Changed;
                if(Convert.ToUInt32(svc.InvokeMethod("StopService",null))!=0)return StopFailed;
                if(!Wait(svc,"Stopped"))return StopFailed;
                if(restart){
                    try{
                        svc.Get();
                        if((string)svc["State"]=="Stopped"&&Convert.ToUInt32(svc.InvokeMethod("StartService",null))!=0)return StartFailed;
                        if(!Wait(svc,"Running"))return StartFailed;
                    }catch(Exception){return StartFailed;}
                }
                if(Parent&&SameTime(Target.Pid,Target.Born))return StillRunning;
                return 0;
            }
        }
        internal static bool Wait(ManagementObject svc,string state){
            for(int i=0;i<60;i++){
                svc.Get();if((string)svc["State"]==state)return true;
                Thread.Sleep(250);
            }
            return false;
        }
#if !STORE
        public static int ServiceRequest(string[] args){
            int pid,owner;long birth,ownerBirth;
            if(args.Length!=6||!Admin()||!int.TryParse(args[1],out pid)||!long.TryParse(args[2],out birth)||
               !int.TryParse(args[3],out owner)||!long.TryParse(args[4],out ownerBirth)||(args[5]!="0"&&args[5]!="1"))return Changed;
            try{
                var plan=Resolve(new Instance{Pid=pid,Born=birth});
                if(plan==null||plan.Service==null||plan.ServicePid!=owner||plan.ServiceBorn!=ownerBirth)return Changed;
                if(MessageBox.Show(plan.Question(args[5]=="1"),"CPU Watch",MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 6;
                return plan.ServiceAction(args[5]=="1");
            }catch(Exception){return StopFailed;}
        }
#endif
        public string Execute(bool restart,bool allowElevation=true){
            try{
                int result=Changed;
                if(Matches(Resolve(Target))){
                    if(Service!=null){
#if !STORE
                        if(allowElevation&&!Admin()){
                            string request="--handle-service "+Target.Pid+" "+Target.Born+" "+ServicePid+" "+ServiceBorn+(restart?" 1":" 0");
                            using(var helper=Process.Start(new ProcessStartInfo(Application.ExecutablePath,request){Verb="runas",UseShellExecute=true})){
                                helper.WaitForExit();result=helper.ExitCode;
                            }
                        }else
#endif
                        result=ServiceAction(restart);
                    }else{
                        using(var process=Process.GetProcessById(Target.Pid)){
                            var handle=process.Handle;
                            if(!SameTime(Target.Pid,Target.Born))return Lang.T("Процесс изменился.","Process changed.");
                            if(!process.CloseMainWindow()||!process.WaitForExit(15000))
                                return Lang.T("Приложение не закрылось. Проверьте запрос на сохранение.","The app did not close. Check for a save prompt.");
                        }
                        if(restart){
                            try{
                                using(var started=Process.Start(new ProcessStartInfo(PathName){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(PathName)})){
                                    if(started==null||started.WaitForExit(800))return Lang.T("Новый процесс не остался запущенным. Проверьте приложение.","New process exited. Check the app.");
                                }
                            }catch(Exception){return Lang.T("Приложение закрылось. Запустите его вручную.","App closed. Please reopen it manually.");}
                        }
                        result=0;
                    }
                }
                if(result==6)return Lang.T("Запрос отменён.","Request cancelled.");
                if(result==Unavailable)return Lang.T("Служба не остановлена. Проверьте тип запуска и права управления.","Service left running. Check startup type and permissions.");
                if(result==Changed)return Lang.T("Процесс изменился. Обновите данные.","Process changed. Refresh the data.");
                if(result==StillRunning)return Lang.T("Служба обработала запрос, но выбранный процесс всё ещё работает.","Service responded but the selected process is still running.");
                if(result==StartFailed)return Lang.T("Служба остановилась. Проверьте её запуск в «Службах» Windows.","Service stopped. Check its state in Windows Services.");
                if(result!=0)return Lang.T("Не удалось подтвердить остановку. Проверьте «Службы» Windows.","Stop not confirmed. Check Windows Services.");
                return restart?Lang.T("Перезапуск выполнен. После замера обновите список запусков.","Restarted. Refresh the list after the next sample."):
                    Lang.T("Остановка выполнена. Автозапуск не изменён.","Stopped. Startup unchanged.");
            }catch(Win32Exception ex){if(ex.NativeErrorCode==1223)return Lang.T("Запрос отменён.","Request cancelled.");return ex.Message;}
            catch(Exception ex){return ex.Message;}
        }
    }
}

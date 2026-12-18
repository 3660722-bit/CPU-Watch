using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace CpuWatch {
    // Independent of graceful close and service control. Never elevate or follow a parent.
    sealed class ForceStop {
        const uint Rights=0x1000|0x0001|0x100000; // query limited information, terminate, synchronize
        [DllImport("kernel32.dll")] static extern bool IsProcessCritical(SafeWaitHandle handle,out bool critical);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeWaitHandle handle,uint milliseconds);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateProcess(SafeWaitHandle handle,uint exitCode);
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(SafeWaitHandle process,uint access,out SafeAccessTokenHandle token);

        readonly int pid;
        readonly long born;
        readonly string path;
        internal readonly bool Razer;
        ForceStop(int id,long birth,string image,bool razer){
            pid=id;born=birth;path=image;Razer=razer;
        }
        internal static bool SameUser(SafeWaitHandle process){
            SafeAccessTokenHandle token;
            if(!OpenProcessToken(process,8,out token))return false; // TOKEN_QUERY
            using(token)
            using(var owner=new WindowsIdentity(token.DangerousGetHandle()))
            using(var current=WindowsIdentity.GetCurrent())
                return current.User!=null&&current.User.Equals(owner.User);
        }
        static bool IsRazer(string image){
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Razer\RazerAppEngine\User Data\Apps\Common\RzDLLService");
            const string prefix="RzDLLService_v";
            string name=Path.GetFileNameWithoutExtension(image);
            Version version;
            return String.Equals(Path.GetDirectoryName(image),dir,StringComparison.OrdinalIgnoreCase)&&
                name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&Version.TryParse(name.Substring(prefix.Length),out version);
        }
        static ForceStop Inspect(SafeWaitHandle handle,int id,long birth){
            bool critical;
            string image=ProcessMenu.ImagePath(handle,birth);
            if(ProcessControl.WindowsFile(image)||!image.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
                image.IndexOf(@"\WindowsApps\",StringComparison.OrdinalIgnoreCase)>=0||
                !IsProcessCritical(handle,out critical)||critical||!SameUser(handle)||ProcessControl.Admin())return null;
            bool razer=IsRazer(image);
            using(var self=Process.GetCurrentProcess())
            using(var target=Process.GetProcessById(id)){
                if(id==self.Id||target.SessionId==0||target.SessionId!=self.SessionId||
                    (!razer&&target.MainWindowHandle==IntPtr.Zero))return null;
            }
            return WaitForSingleObject(handle,0)==258?new ForceStop(id,birth,image,razer):null; // WAIT_TIMEOUT = running
        }
        internal static ForceStop Resolve(Instance row){
            if(row==null||row.Pid<=4||row.Born<=0||String.IsNullOrEmpty(row.Name))return null;
            try{
                using(var handle=ProcessMenu.OpenProcess(Rights,false,row.Pid)){
                    var action=Inspect(handle,row.Pid,row.Born);
                    if(action==null||(!String.Equals(row.Name,Path.GetFileNameWithoutExtension(action.path),StringComparison.OrdinalIgnoreCase)&&
                        !String.Equals(row.Name,Path.GetFileName(action.path),StringComparison.OrdinalIgnoreCase)))return null;
                    return action;
                }
            }catch(Exception){return null;}
        }
        internal string Question(){
            return Lang.T("Принудительно завершить ","Force quit ")+Path.GetFileName(path)+" (PID "+pid+")?\n\n"+path+"\n\n"+
                Lang.T("Программа закроется без сохранения. Несохранённые данные могут быть потеряны.",
                    "The app will close without saving. Unsaved work may be lost.")+
                (Razer?Lang.T("\nНекоторые функции устройств Razer могут временно перестать работать.",
                    "\nSome Razer device features may temporarily stop working."):"")+
                Lang.T("\n\nЗавершится только выбранный процесс. Службы и автозапуск не изменятся.",
                    "\n\nOnly the selected process will be stopped. Services and startup settings will stay unchanged.");
        }
        internal string Execute(){
            try{
                // Reopen after confirmation. Verify and act on the very same kernel object.
                using(var handle=ProcessMenu.OpenProcess(Rights,false,pid)){
                    var live=Inspect(handle,pid,born);
                    if(live==null||live.path!=path)
                        return Lang.T("Процесс завершён, изменился или стал недоступен. Обновите данные.",
                            "The process exited, changed or became unavailable. Refresh the data.");
                    if(!TerminateProcess(handle,1))throw new Win32Exception(Marshal.GetLastWin32Error());
                    if(WaitForSingleObject(handle,5000)!=0)
                        return Lang.T("Windows приняла запрос. Завершение пока не подтверждено. Обновите данные.",
                            "Windows accepted the request. Exit is not confirmed yet. Refresh the data.");
                    return Lang.T("Процесс завершён","Process ended")+" · PID "+pid+Lang.T(". Автозапуск не изменён.",". Startup unchanged.");
                }
            }catch(Exception ex){return Lang.T("Не удалось завершить процесс. ","Could not end the process. ")+ex.Message;}
        }
    }
}

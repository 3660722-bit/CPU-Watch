using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using Microsoft.Win32;

namespace CpuWatch {
    sealed class TaskItem {
        internal object[] Cells;
        internal Instance Run;
        internal bool On;
        internal string FileName;
        string servicePath,command;
        internal bool CanStop,CanStart;
        internal string Name {get{return (string)Cells[0];}}
        static bool Independent(ManagementBaseObject service){
            if((string)service["ServiceType"]!="Own Process")return false;
            string image=Image(Convert.ToString(service["PathName"]));
            return image.Length>3&&image[1]==':'&&image[2]=='\\'&&image.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&
                !ProcessControl.WindowsFile(image);
        }
        internal string StartService(){
            const uint startAndQuery=0x14;
            string fail=Lang.T("Запуск не подтверждён. Проверьте службу в Windows.","Start not confirmed. Check Windows Services.");
            if(!CanStart||On||!ProcessControl.CanControl(Name,startAndQuery))return fail;
            using(var svc=new ManagementObject(servicePath)){
                svc.Get();
                if(!Independent(svc)||(string)svc["Name"]!=Name||(string)svc["PathName"]!=command||
                   (string)svc["State"]!="Stopped"||!ProcessControl.Startable((string)svc["StartMode"]))return fail;
                if(Convert.ToUInt32(svc.InvokeMethod("StartService",null))!=0||!ProcessControl.Wait(svc,"Running"))return fail;
                return Lang.T("Служба запущена.","Service started.");
            }
        }
        internal static List<TaskItem> Services(){
            var rows=new List<TaskItem>();
            List<Reading> live;
            try{live=ProcessSnapshot.Read();}catch(Exception){live=Sampler.Read();}
            var byPid=live.ToDictionary(p=>p.Id);
            using(var q=new ManagementObjectSearcher("SELECT Name,DisplayName,State,StartMode,ProcessId,ServiceType,PathName,AcceptStop FROM Win32_Service")){
                q.Options.BlockSize=64;q.Options.Rewindable=false;q.Options.Timeout=TimeSpan.FromSeconds(8);
                using(var result=q.Get())foreach(ManagementBaseObject svc in result)using(svc){
                    int pid=Convert.ToInt32(svc["ProcessId"]);Reading process;
                    string state=Convert.ToString(svc["State"]),mode=Convert.ToString(svc["StartMode"]);
                    var item=new TaskItem{On=state=="Running"};
                    if(Independent(svc)){
                        item.servicePath=((ManagementObject)svc).Path.Path;
                        item.command=(string)svc["PathName"];
                        item.CanStop=item.On&&Convert.ToBoolean(svc["AcceptStop"]);
                        item.CanStart=(item.On||state=="Stopped")&&ProcessControl.Startable(mode);
                    }
                    if(state=="Running")state=Lang.T("Работает","Running");
                    else if(state=="Stopped")state=Lang.T("Остановлена","Stopped");
                    if(mode=="Disabled")mode=Lang.T("Отключена","Disabled");
                    else if(mode=="Manual")mode=Lang.T("Вручную","Manual");
                    item.Cells=new object[]{svc["Name"],pid>0?(object)pid:null,state,mode,svc["DisplayName"]};
                    if(pid>0&&byPid.TryGetValue(pid,out process))
                        item.Run=new Instance{Name=process.Name,Pid=pid,Born=process.Start};
                    rows.Add(item);
                }
            }
            return Sort(rows);
        }
        static List<TaskItem> Sort(List<TaskItem> rows){
            return rows.OrderByDescending(r=>r.On).ThenBy(r=>r.Cells[0].ToString(),StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        // StartupApproved is not a public write API. Show only recognized states.
        internal static string State(byte[] flags){
            if(flags==null||flags.Length<12)return "—";
            switch(BitConverter.ToUInt32(flags,0)){
                case 2:case 6:return Lang.T("Включено","Enabled");
                case 3:case 7:return Lang.T("Отключено","Disabled");
                default:return "—";
            }
        }
        internal static string Image(string command){
            if(String.IsNullOrWhiteSpace(command))return "";
            command=Environment.ExpandEnvironmentVariables(command.Trim());
            int stop=command.StartsWith("\"")?command.IndexOf('"',1):command.IndexOf(".exe",StringComparison.OrdinalIgnoreCase);
            if(stop<0)return "";
            return command.StartsWith("\"")?command.Substring(1,stop-1):command.Substring(0,stop+4);
        }
        const string Approval=@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        static void Add(List<TaskItem> rows,string name,string origin,RegistryKey approved,string file){
            byte[] flags=approved==null?null:approved.GetValue(name) as byte[];
            string status=State(flags);
            rows.Add(new TaskItem{FileName=file,On=status==Lang.T("Включено","Enabled"),
                Cells=new object[]{name,origin,status,String.IsNullOrEmpty(file)?"—":file}});
        }
        internal static List<TaskItem> Startup(){
            var rows=new List<TaskItem>();
            foreach(bool mine in new[]{true,false}){
                var root=mine?Registry.CurrentUser:Registry.LocalMachine;
                string source=mine?Lang.T("Пользователь","User"):Lang.T("Все","All users");
                foreach(bool x86 in new[]{false,true}){
                    if(mine&&x86)continue;
                    string key=@"Software\"+(x86?@"WOW6432Node\":"")+@"Microsoft\Windows\CurrentVersion\Run";
                    try{
                        using(var values=root.OpenSubKey(key))
                        using(var approved=root.OpenSubKey(Approval+(x86?"Run32":"Run"))){
                            if(values==null)continue;
                            foreach(string name in values.GetValueNames())
                                Add(rows,name,source+(x86?" · 32":" · Run"),approved,Image(values.GetValue(name) as string));
                        }
                    }catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
                }
                string folder=Environment.GetFolderPath(mine?Environment.SpecialFolder.Startup:Environment.SpecialFolder.CommonStartup);
                try{
                    if(!Directory.Exists(folder))continue;
                    using(var approved=root.OpenSubKey(Approval+"StartupFolder"))
                        foreach(string file in Directory.EnumerateFiles(folder)){
                            string name=Path.GetFileName(file);
                            if(!name.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase))
                                Add(rows,name,source+" · "+Lang.T("Папка","Folder"),approved,file);
                        }
                }catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
            }
            return Sort(rows);
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    sealed class SystemView:Form {
        readonly TextBox text;
        readonly Button refresh,traffic;
        readonly string dir;
        public SystemView(){
            dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CpuWatch");
            Ui.Setup(this,Lang.T("CPU Watch · Оборудование и сеть","CPU Watch · Hardware and network"),856,586);
            Ui.Place(this,Ui.Label(Lang.T("Оборудование и сеть","Hardware and network"),17,Style.Mint,true),20,9,459,44);
            refresh=Ui.Place(this,Ui.Button(Lang.T("Обновить","Refresh"),Read),677,15,158,33);
            text=Ui.Place(this,new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,Font=new Font("Consolas",10.5f),BackColor=Style.Panel,ForeColor=Style.Ink},20,66,814,356);

#if STORE
            traffic=new Button();traffic.Visible=false;Controls.Add(traffic);
            text.Height+=140;
#else
            Ui.Place(this,Ui.Label(Lang.T("Трафик приложений · только объём передачи и PID. Для записи на 60 секунд Windows запросит подтверждение. Адреса и содержимое пакетов не сохраняются.","App traffic records transfer volumes and PIDs. Windows will ask for permission for a 60-second capture. Addresses and packet contents are not saved."),10,Style.Muted),20,430,813,62);
            traffic=Ui.Place(this,Ui.Button(Lang.T("Трафик программ · 60 с","App traffic · 60 s"),Traffic,true),20,510,236,42);
            Ui.Place(this,Ui.Button(Lang.T("Прошлые замеры","Past samples"),Past),268,510,203,42);
#endif
            Ui.Place(this,Ui.Button(Lang.T("Закрыть","Close"),Close),684,510,150,42);
            Shown+=(s,e)=>Read();ResumeLayout(true);
            Flex.Window(this,856,586,false);
            if(StartPosition!=FormStartPosition.Manual)WindowMemory.Remember(this,"system");
        }
        void Past(){
            try{text.Text=NetworkMeasure.Recent(dir);}catch(Exception ex){text.Text=Lang.T("Не удалось прочитать измерения. ","Could not read measurements. ")+ex.Message;}
        }
        async void Traffic(){
            traffic.Enabled=refresh.Enabled=false;
            try{
                text.Text=Lang.T("Ожидаю разрешения Windows…","Waiting for Windows permission…");
                await NetworkMeasure.Request(dir,s=>{if(!IsDisposed)text.Text=s;});
                if(!IsDisposed)Past();
            }catch(Exception ex){if(!IsDisposed)text.Text=Lang.T("Измерение недоступно. ","Measurement unavailable. ")+ex.Message;}
            finally{if(!IsDisposed)traffic.Enabled=refresh.Enabled=true;}
        }
        async void Read(){
            refresh.Enabled=traffic.Enabled=false;text.Text=Lang.T("Читаю датчики и измеряю скорость сети…","Reading sensors and measuring network speed…");
            try{
                string info=await Task.Run(()=>Inspect());if(!IsDisposed)text.Text=info;
            }catch(Exception ex){if(!IsDisposed)text.Text=ex.Message;}
            finally{if(!IsDisposed)refresh.Enabled=traffic.Enabled=true;}
        }
        static IEnumerable<string> Device(string query,Func<ManagementBaseObject,string> desc,string space=@"root\CIMV2"){
            var result=new List<string>();
            try{
                using(var read=new ManagementObjectSearcher(space,query))
                using(var rows=read.Get())foreach(ManagementBaseObject row in rows)using(row)result.Add(desc(row));
            }catch(ManagementException){}catch(UnauthorizedAccessException){}
            return result;
        }
        static string Value(string field,string unit){double v;return double.TryParse(field.Trim(),System.Globalization.NumberStyles.Any,System.Globalization.CultureInfo.InvariantCulture,out v)?field.Trim()+" "+unit:"—";}
        public static string Inspect(){
            var lines=new List<string>{Lang.T("  СИСТЕМА    ","  SYSTEM    ")+DateTime.Now.ToString("dd MMM HH:mm:ss")};
            lines.AddRange(Device("SELECT Name,CurrentClockSpeed,NumberOfLogicalProcessors FROM Win32_Processor",p=>"  "+p["Name"]+"    "+p["NumberOfLogicalProcessors"]+Lang.T(" потоков    "," threads    ")+p["CurrentClockSpeed"]+Lang.T(" МГц"," MHz")));
            lines.AddRange(Device("SELECT Name FROM Win32_VideoController",p=>"  "+p["Name"]));
            var sensors=Device("SELECT Name,Value FROM Sensor WHERE SensorType='Temperature'",p=>"  "+p["Name"]+"   "+Convert.ToDouble(p["Value"]).ToString("0.#")+" °C",@"root\LibreHardwareMonitor").Take(12).ToArray();
            if(sensors.Length>0)lines.AddRange(sensors);
            else lines.Add(Lang.T("  Датчики LibreHardwareMonitor недоступны","  LibreHardwareMonitor sensors unavailable"));
            string smi=Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe");
            if(File.Exists(smi)){
                try{
                    var start=new ProcessStartInfo(smi,"--query-gpu=temperature.gpu,utilization.gpu,clocks.current.graphics,power.draw,clocks_event_reasons.hw_thermal_slowdown,clocks_event_reasons.sw_thermal_slowdown --format=csv,noheader,nounits"){
                        WorkingDirectory=Environment.SystemDirectory,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                    using(var proc=Process.Start(start)){
                        var output=proc.StandardOutput.ReadToEndAsync();proc.StandardError.ReadToEndAsync();
                        if(!proc.WaitForExit(6500)){try{proc.Kill();}catch{}throw new TimeoutException();}
                        if(proc.ExitCode!=0)throw new InvalidDataException();
                        int i=0;
                        foreach(var row in output.Result.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries)){
                            var col=row.Split(',');if(col.Length!=6)continue;
                            lines.Add("\r\n  NVIDIA "+i+++"   "+Value(col[0],"°C")+"    GPU "+Value(col[1],"%")+"    "+Value(col[2],Lang.T("МГц","MHz"))+"    "+Value(col[3],Lang.T("Вт","W")));
                            string state=col.Skip(4).Any(x=>x.Trim()=="Active")?Lang.T("активно","active"):col.Skip(4).All(x=>x.Trim()=="Not Active")?Lang.T("не зафиксировано","not observed"):Lang.T("нет данных","no data");
                            lines.Add(Lang.T("  Тепловое ограничение частоты    ","  Thermal throttling    ")+state);
                        }
                    }
                }catch(Exception){lines.Add(Lang.T("  Показатели NVIDIA не получены","  NVIDIA readings unavailable"));}
            }
            lines.Add(Lang.T("\r\n  СЕТЬ    Средняя скорость за секунду","\r\n  NETWORK    Average rate per second"));
            var adapters=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType!=NetworkInterfaceType.Loopback).ToList();
            var initial=new Dictionary<string,IPInterfaceStatistics>();
            foreach(var n in adapters)try{initial[n.Id]=n.GetIPStatistics();}catch(NetworkInformationException){}
            var timer=Stopwatch.StartNew();System.Threading.Thread.Sleep(1000);
            foreach(var n in adapters)try{
                if(!initial.ContainsKey(n.Id))continue;
                var a=initial[n.Id];var b=n.GetIPStatistics();double dt=timer.Elapsed.TotalSeconds;
                lines.Add("  "+n.Name+"   ↓ "+Style.Format((long)((b.BytesReceived-a.BytesReceived)/dt),5)+"   ↑ "+Style.Format((long)((b.BytesSent-a.BytesSent)/dt),6));
            }catch(NetworkInformationException){}
            if(initial.Count==0)lines.Add(Lang.T("  Нет доступных адаптеров","  No available adapters"));
            return String.Join("\r\n",lines);
        }
    }
}

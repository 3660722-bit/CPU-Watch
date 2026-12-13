using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Management;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    sealed class ThermalButton:Button {
        readonly Timer timer=new Timer{Interval=5000};
        NamedPipeServerStream pipe;
        bool active,busy,denied;
        int generation;
        public ThermalButton(){
            Text=Lang.T("Температура CPU","CPU temperature");BackColor=Style.Panel;ForeColor=Style.Mint;
            Cursor=Cursors.Hand;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderColor=Style.Line;
            timer.Tick+=(s,e)=>RefreshSensor();
            Click+=(s,e)=>{if(pipe!=null){StopPipe();Text=Lang.T("Включить температуру CPU","Enable CPU temperature");}else if(denied)Connect();else RefreshSensor();};
        }
        public static int Valid(object reading){
            int value;return Int32.TryParse(Convert.ToString(reading),out value)&&value>0&&value<=130?value:0;
        }
        static int Lenovo(){
            using(var query=new ManagementObjectSearcher(@"root\wmi","SELECT * FROM LENOVO_GAMEZONE_DATA"))
            using(var rows=query.Get())foreach(ManagementObject row in rows)using(row)
            using(var result=row.InvokeMethod("GetCPUTemp",null,null)){
                if(result!=null&&Valid(result["Data"])>0)return Valid(result["Data"]);
            }
            return 0;
        }
        static int Read(){
            bool restricted=false;
            try{
                int cpu=Lenovo();if(cpu!=0)return cpu;
            }catch(UnauthorizedAccessException){restricted=true;}
            catch(ManagementException m){restricted=m.ErrorCode==ManagementStatus.AccessDenied;}
            catch(Exception){}
            foreach(var ns in new[]{@"root\LibreHardwareMonitor",@"root\OpenHardwareMonitor"})try{
                using(var q=new ManagementObjectSearcher(ns,"SELECT Name,Value FROM Sensor WHERE SensorType='Temperature'"))
                using(var rows=q.Get())foreach(ManagementObject row in rows)using(row){
                    if(!String.Equals(Convert.ToString(row["Name"]),"CPU Package",StringComparison.OrdinalIgnoreCase)||row["Value"]==null)continue;
                    int cpu=Valid(Convert.ToInt32(row["Value"]));if(cpu>0)return cpu;
                }
            }catch(Exception){}
            return restricted?-1:0;
        }
        public void SetActive(bool value){
            if(active==value||IsDisposed)return;
            active=value;generation++;
            if(!active){timer.Stop();StopPipe();return;}
            if(denied){Text=Lang.T("Включить температуру CPU","Enable CPU temperature");return;}
            RefreshSensor();
        }
        async void RefreshSensor(){
            if(busy||!active||pipe!=null)return;
            int id=generation;
            busy=true;
            int value=await Task.Run(()=>Read());
            busy=false;
            if(IsDisposed||!active)return;
            if(id!=generation){RefreshSensor();return;}
            #if STORE
                if(value<0)value=0;
#endif
                denied=value<0;
            Text=denied?Lang.T("Включить температуру CPU","Enable CPU temperature"):value==0?Lang.T("CPU  —  Нет данных","CPU  —  No data"):"CPU   "+value+" °C";
            timer.Enabled=value>0;
        }
        void StopPipe(){
            var old=pipe;pipe=null;
            if(old!=null)old.Dispose();
        }
        async void Connect(){
            if(!active||pipe!=null||busy)return;
            if(MessageBox.Show(FindForm(),Lang.T("Для чтения температуры CPU через датчик Lenovo требуется подтверждение Windows. Отдельный процесс будет читать датчик раз в 5 секунд, пока открыта карта. Нажатие на температуру отключит его.","Windows permission is required to read the Lenovo CPU sensor. A separate process reads it every 5 seconds while the map is open. Click the temperature to stop."),Lang.T("CPU Watch · Датчик Lenovo","CPU Watch · Lenovo sensor"),MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK)return;
            if(!active||IsDisposed)return;
            var token=Guid.NewGuid().ToString("N");
            NamedPipeServerStream channel=null;
            try{
                channel=new NamedPipeServerStream("CpuWatch.Thermal."+token,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
                pipe=channel;Text=Lang.T("Подключение датчика…","Connecting to sensor…");
                using(var helper=Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--temperature "+token){
                    UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory})){
                    var waiting=channel.WaitForConnectionAsync();
                    if(await Task.WhenAny(waiting,Task.Delay(10000))!=waiting)throw new TimeoutException();
                    await waiting;
                    var buf=new byte[1];
                    while(active&&channel==pipe){
                        var pending=channel.ReadAsync(buf,0,1);
                        if(await Task.WhenAny(pending,Task.Delay(15000))!=pending||await pending!=1||Valid(buf[0])==0)throw new IOException();
                        if(channel==pipe)Text="CPU   "+buf[0]+Lang.T(" °C   ·   Отключить"," °C   ·   Disable");
                    }
                }
            }catch(System.ComponentModel.Win32Exception){if(pipe==channel&&!IsDisposed)Text=Lang.T("Включить температуру CPU","Enable CPU temperature");}
            catch(Exception){if(pipe==channel&&!IsDisposed)Text=Lang.T("Датчик недоступен · Повтор","Sensor unavailable · Retry");}
            finally{if(channel==pipe)StopPipe();else if(channel!=null)channel.Dispose();}
        }
        // The helper accepts only a random pipe identifier and only reads Lenovo's CPU sensor.
        public static void Collect(string token){
            Guid id;if(!Guid.TryParseExact(token,"N",out id))return;
            try{
                using(var client=new NamedPipeClientStream(".","CpuWatch.Thermal."+token,PipeDirection.Out,PipeOptions.None,TokenImpersonationLevel.Identification)){
                    client.Connect(4000);
                    while(client.IsConnected){
                        int c=Lenovo();
                        client.WriteByte((byte)c);client.Flush();
                        if(c==0)break;
                        System.Threading.Thread.Sleep(5000);
                    }
                }
            }catch(Exception){}
        }
        protected override void Dispose(bool disposing){
            if(disposing){active=false;timer.Dispose();StopPipe();}
            base.Dispose(disposing);
        }
    }
}

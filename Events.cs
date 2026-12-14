using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Management;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace CpuWatch {
    // Optional, one-way helper. Only sends process name, PID, event type and UTC time.
    sealed class Lifecycle:IDisposable {
        readonly ManagementEventWatcher started=new ManagementEventWatcher("SELECT * FROM Win32_ProcessStartTrace");
        readonly ManagementEventWatcher stopped=new ManagementEventWatcher("SELECT * FROM Win32_ProcessStopTrace");
        public void Start(Action<long,int,string,bool> emit){
            Action<EventArrivedEventArgs,bool> send=(e,start)=>{
                ManagementBaseObject record=e.NewEvent;
                if(record==null)return;
                try{
                    long ms=(Convert.ToInt64(record["TIME_CREATED"])-116444736000000000L)/10000;
                    emit(ms,Convert.ToInt32(record["ProcessID"]),Convert.ToString(record["ProcessName"]),start);
                }catch(Exception){}
                finally{
                    // Call the concrete Dispose to release the native WMI event immediately.
                    record.Dispose();
                }
            };
            started.EventArrived+=(o,e)=>send(e,true);
            stopped.EventArrived+=(o,e)=>send(e,false);
            started.Start();stopped.Start();
        }
        public void Dispose(){started.Dispose();stopped.Dispose();}
        public static void Collect(string token){
            Guid id;if(!Guid.TryParseExact(token,"N",out id))return;
            try{
                using(var client=new NamedPipeClientStream(".","CpuWatch."+token,PipeDirection.Out,PipeOptions.None,TokenImpersonationLevel.Identification)){
                    client.Connect(4000);
                    using(var w=new BinaryWriter(client))
                    using(var listener=new Lifecycle()){
                        object gate=new object();
                        lock(gate){
                            listener.Start((ms,pid,name,start)=>{
                                lock(gate){w.Write((byte)(start?1:2));w.Write(ms);w.Write(pid);w.Write(name);w.Flush();}
                            });
                            w.Write((byte)3);w.Flush();
                        }
                        while(client.IsConnected){Thread.Sleep(2000);lock(gate){w.Write((byte)0);w.Flush();}}
                    }
                }
            }catch(Exception){}
        }
    }
    sealed class EventSource:IDisposable {
        NamedPipeServerStream pipe;
        readonly Archive archive;
        readonly Action<string,bool> update;
        public EventSource(Archive a,Action<string,bool> onState){archive=a;update=onState;}
        public async void Toggle(){
            if(pipe!=null){Dispose();update(Lang.T("Запуски выключены","Tracking off"),false);return;}
            var token=Guid.NewGuid().ToString("N");
            NamedPipeServerStream channel=null;
            try{
                channel=new NamedPipeServerStream("CpuWatch."+token,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
                pipe=channel;
                update(Lang.T("Подключение…","Connecting…"),true);
                using(var child=Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--events "+token){UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory})){
                    var connect=channel.WaitForConnectionAsync();
                    if(await Task.WhenAny(connect,Task.Delay(10000))!=connect)throw new TimeoutException();
                    await connect;
                    using(var r=new BinaryReader(channel)){
                        if(await Task.Run(() => r.ReadByte())!=3)throw new IOException();
                        if(pipe!=channel)return;
                        update(Lang.T("Запуски включены","Tracking on"),true);
                        await Task.Run(()=>{
                            while(channel.IsConnected){
                                byte code=r.ReadByte();if(code==0)continue;
                                if(code!=1&&code!=2)throw new InvalidDataException();
                                long ms=r.ReadInt64();int pid=r.ReadInt32();string name=r.ReadString();
                                if(pid>0 && name.Length<=512)archive.Event(ms,pid,name,code==1);
                            }
                        });
                    }
                }
            }catch(Exception e){
                if(pipe==channel)update(e is Win32Exception?Lang.T("Запуск отменён","Start canceled"):Lang.T("События недоступны","Events unavailable"),false);
            }finally{if(channel!=null)channel.Dispose();if(pipe==channel)pipe=null;}
        }
        public void Dispose(){var old=pipe;pipe=null;if(old!=null)old.Dispose();}
    }
}

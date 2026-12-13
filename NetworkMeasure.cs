using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CpuWatch {
    // Win64 SDK layout (evntrace.h and evntcons.h). The provider's send/receive
    // payload starts with two ULONGs: PID and size. Nothing else is read.
    sealed class NetworkMeasure {
        static readonly Guid Provider=new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");
        delegate void Handler(IntPtr record);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]static extern uint StartTraceW(out ulong handle,string name,IntPtr properties);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]static extern uint ControlTraceW(ulong handle,string name,IntPtr properties,uint op);
        [DllImport("advapi32.dll")]static extern uint EnableTraceEx2(ulong handle,ref Guid id,uint control,byte level,ulong any,ulong all,uint timeout,IntPtr extra);
        [DllImport("advapi32.dll")]static extern ulong OpenTraceW(IntPtr logfile);
        [DllImport("advapi32.dll")]static extern uint ProcessTrace(ulong[] handles,uint count,IntPtr begin,IntPtr end);
        [DllImport("advapi32.dll")]static extern uint CloseTrace(ulong handle);
        readonly Dictionary<int,long[]> totals=new Dictionary<int,long[]>();
        internal static int Direction(int eventId){
            switch(eventId){case 10:case 26:case 42:case 58:return 1;case 11:case 27:case 43:case 59:return 0;default:return -1;}
        }
        void Count(IntPtr record){
            if(Marshal.ReadByte(record,42)!=0||Marshal.ReadInt16(record,86)<8)return;
            int direction=Direction(Marshal.ReadInt16(record,40));if(direction<0)return;
            IntPtr data=Marshal.ReadIntPtr(record,96);if(data==IntPtr.Zero)return;
            int pid=Marshal.ReadInt32(data);uint length=(uint)Marshal.ReadInt32(data,4);
            if(pid<=0||length==0)return;
            long[] pair;
            if(!totals.TryGetValue(pid,out pair)){
                if(totals.Count>=32768)return;
                totals[pid]=pair=new long[2];
            }
            pair[direction]+=length;
        }
        static IntPtr Buffer(int n){var p=Marshal.AllocHGlobal(n);Marshal.Copy(new byte[n],0,p,n);return p;}
        int Record(string name){
            var props=Buffer(1024);var log=Buffer(448);var label=Marshal.StringToHGlobalUni(name);
            var callback=new Handler(Count);
            ulong controller=0,consumer=ulong.MaxValue;bool started=false;
            Task<uint> processing=null;
            try{
                Marshal.WriteInt32(props,0,1024);Marshal.WriteInt32(props,40,1);Marshal.WriteInt32(props,44,0x20000);
                Marshal.WriteInt32(props,48,64);Marshal.WriteInt32(props,64,0x100);Marshal.WriteInt32(props,68,1);
                Marshal.WriteInt32(props,116,120);
                uint code=StartTraceW(out controller,name,props);if(code!=0)return -(int)code;
                started=true;
                Marshal.WriteIntPtr(log,8,label);Marshal.WriteInt32(log,28,0x10000100);
                Marshal.WriteIntPtr(log,424,Marshal.GetFunctionPointerForDelegate(callback));
                consumer=OpenTraceW(log);if(consumer==ulong.MaxValue)return -1;
                var id=Provider;
                code=EnableTraceEx2(controller,ref id,1,5,0,0,3000,IntPtr.Zero);
                if(code!=0)return -(int)code;
                processing=Task.Run(()=>ProcessTrace(new ulong[]{consumer},1,IntPtr.Zero,IntPtr.Zero));
                bool early=processing.Wait(60000);
                code=ControlTraceW(controller,null,props,1);started=code!=0;
                if(early||started)return -2;
                if(!processing.Wait(5000)||processing.Result!=0)return -3;
                return Marshal.ReadInt32(props,88);
            }finally{
                if(started)ControlTraceW(controller,null,props,1);
                if(consumer!=ulong.MaxValue)CloseTrace(consumer);
                if(processing!=null)processing.Wait();
                GC.KeepAlive(callback);
                Marshal.FreeHGlobal(props);Marshal.FreeHGlobal(log);Marshal.FreeHGlobal(label);
            }
        }
        public static void Collect(string token){
            Guid g;if(!Guid.TryParseExact(token,"N",out g))return;
            try{
                using(var client=new NamedPipeClientStream(".","CpuWatch.Net."+token,PipeDirection.Out,PipeOptions.None,TokenImpersonationLevel.Identification)){
                    client.Connect(4000);
                    using(var w=new BinaryWriter(client)){
                        var net=new NetworkMeasure();
                        int lost=net.Record("CPUWatch-"+token);
                        w.Write(lost);w.Write(net.totals.Count);
                        foreach(var kv in net.totals){w.Write(kv.Key);w.Write(kv.Value[0]);w.Write(kv.Value[1]);}
                    }
                }
            }catch(Exception){}
        }
        static string Folder(string root){return Path.Combine(root,"Traffic");}
        public static string Recent(string root){
            string folder=Folder(root);if(!Directory.Exists(folder))return Lang.T("Нет замеров трафика.","No traffic samples.");
            var files=Directory.GetFiles(folder,"traffic-*.txt").OrderByDescending(p=>p).Take(20);
            return String.Join("\r\n",files.Select(path=>File.ReadAllText(path,Encoding.UTF8)));
        }
        public static async Task Request(string root,Action<string> status){
            string token=Guid.NewGuid().ToString("N");
            using(var pipe=new NamedPipeServerStream("CpuWatch.Net."+token,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous))
            using(var helper=Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--traffic "+token){Verb="runas",UseShellExecute=true,WorkingDirectory=Environment.SystemDirectory})){
                var pending=pipe.WaitForConnectionAsync();
                if(await Task.WhenAny(pending,Task.Delay(10000))!=pending)throw new TimeoutException();
                await pending;
                var begin=DateTime.Now;var before=await Task.Run(()=>Sampler.Read());
                var result=Task.Run(()=>{
                    using(var r=new BinaryReader(pipe)){
                        int lost=r.ReadInt32();if(lost<0)throw new IOException(Lang.T("Ошибка ETW ","ETW error ")+lost);
                        int count=r.ReadInt32();if(count<0||count>32768)throw new InvalidDataException();
                        var after=Sampler.Read();var measured=new List<Tuple<long,string>>();
                        for(int i=0;i<count;i++){
                            int pid=r.ReadInt32();long rx=r.ReadInt64(),tx=r.ReadInt64();
                            var a=before.FirstOrDefault(p=>p.Id==pid);var b=after.FirstOrDefault(p=>p.Id==pid);
                            var name=a!=null&&b!=null&&a.Key==b.Key?Evidence.Clean(a.Name):Lang.T("имя не подтверждено","name unverified");
                            measured.Add(Tuple.Create(rx+tx,String.Format("  {0,-28}  {1,7}   ↓ {2,12}   ↑ {3,12}",name.Substring(0,Math.Min(28,name.Length)),pid,Bytes(rx),Bytes(tx))));
                        }
                        string folder=Folder(root);Directory.CreateDirectory(folder);
                        var report=new StringBuilder();
                        report.AppendLine("  "+begin.ToString("dd.MM.yyyy HH:mm:ss")+Lang.T("    TCP + UDP за 60 с    Потери событий ETW   ","    TCP + UDP over 60 s    Lost ETW events   ")+lost);
                        report.AppendLine(Lang.T("  Локальные соединения тоже учитываются. PID может использоваться повторно.","  Includes local connections. Windows may reuse a PID."));
                        report.AppendLine(Lang.T("  Приложение                        PID      Получено       Отправлено","  Application                       PID      Received       Sent"));
                        foreach(var v in measured.OrderByDescending(x=>x.Item1))report.AppendLine(v.Item2);
                        if(count==0)report.AppendLine(Lang.T("  Нет зафиксированных передач","  No transfers recorded"));
                        File.WriteAllText(Path.Combine(folder,"traffic-"+begin.ToString("yyyyMMdd-HHmmss")+".txt"),report.ToString(),Encoding.UTF8);
                    }
                });
                for(int i=0;!result.IsCompleted&&i<78;i++){
                    status(Lang.T("  Приём и передача по процессам    ·    ","  Received and sent by process    ·    ")+Math.Max(0,60-i)+Lang.T(" с до окончания"," s remaining"));
                    await Task.WhenAny(result,Task.Delay(1000));
                }
                if(!result.IsCompleted)throw new TimeoutException();
                await result;
            }
        }
        static string Bytes(long v){return v>=1048576?(v/1048576.0).ToString("0.00")+Lang.T(" МБ"," MB"):v>=1024?(v/1024.0).ToString("0.0")+Lang.T(" КБ"," KB"):v+Lang.T(" Б"," B");}
    }
}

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
    // Win64 SDK layout (evntrace.h and evntcons.h). The callback is rooted
    // until ProcessTrace has drained and the consumer is closed.
    static class TraceSession {
        internal delegate void Handler(IntPtr record);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]static extern uint StartTraceW(out ulong handle,string name,IntPtr properties);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]static extern uint ControlTraceW(ulong handle,string name,IntPtr properties,uint op);
        [DllImport("advapi32.dll")]static extern uint EnableTraceEx2(ulong handle,ref Guid id,uint control,byte level,ulong any,ulong all,uint timeout,IntPtr extra);
        [DllImport("advapi32.dll",SetLastError=true)]static extern ulong OpenTraceW(IntPtr logfile);
        [DllImport("advapi32.dll")]static extern uint ProcessTrace(ulong[] handles,uint count,IntPtr begin,IntPtr end);
        [DllImport("advapi32.dll")]static extern uint CloseTrace(ulong handle);
        static IntPtr Buffer(int n){var p=Marshal.AllocHGlobal(n);Marshal.Copy(new byte[n],0,p,n);return p;}
        internal static int Record(string name,Guid provider,Handler callback,int milliseconds,Action<long> begin=null,Action tick=null){
            var props=Buffer(1024);var log=Buffer(448);var label=Marshal.StringToHGlobalUni(name);
            bool switches=provider==Guid.Empty;
            ulong controller=0,consumer=ulong.MaxValue;bool started=false;
            Task<uint> processing=null;
            try{
                Marshal.WriteInt32(props,0,1024);Marshal.WriteInt32(props,40,1);Marshal.WriteInt32(props,44,0x20000);
                Marshal.WriteInt32(props,48,64);Marshal.WriteInt32(props,64,switches?0x02000100:0x100);Marshal.WriteInt32(props,68,1);
                Marshal.WriteInt32(props,116,120);
                if(switches){
                    // Private session name and GUID. Never take over another kernel logger.
                    Marshal.Copy(Guid.NewGuid().ToByteArray(),0,IntPtr.Add(props,24),16);
                    Marshal.WriteInt32(props,72,0x10); // EVENT_TRACE_FLAG_CSWITCH
                }
                uint code=StartTraceW(out controller,name,props);if(code!=0)return -(int)code;
                started=true;
                Marshal.WriteIntPtr(log,8,label);Marshal.WriteInt32(log,28,switches?0x10001100:0x10000100); // raw QPC for CSwitch
                Marshal.WriteIntPtr(log,424,Marshal.GetFunctionPointerForDelegate(callback));
                consumer=OpenTraceW(log);if(consumer==ulong.MaxValue)return -Math.Max(1,Marshal.GetLastWin32Error());
                if(!switches){
                    code=EnableTraceEx2(controller,ref provider,1,5,0,0,3000,IntPtr.Zero);
                    if(code!=0)return -(int)code;
                }
                if(begin!=null)begin(Stopwatch.GetTimestamp());
                processing=Task.Run(()=>ProcessTrace(new ulong[]{consumer},1,IntPtr.Zero,IntPtr.Zero));
                var timer=Stopwatch.StartNew();
                if(tick!=null){
                    while(timer.ElapsedMilliseconds+2000<milliseconds&&!processing.Wait(2000))tick();
                }
                bool early=processing.Wait(Math.Max(0,milliseconds-(int)timer.ElapsedMilliseconds));
                code=ControlTraceW(controller,null,props,1);started=code!=0;
                if(started)return -(int)code;
                if(!processing.Wait(5000))return -1460;
                if(processing.Result!=0)return -(int)processing.Result;
                if(early)return -995;
                return Marshal.ReadInt32(props,88)+Marshal.ReadInt32(props,100);
            }finally{
                if(started)ControlTraceW(controller,null,props,1);
                if(consumer!=ulong.MaxValue)CloseTrace(consumer);
                if(processing!=null)processing.Wait();
                GC.KeepAlive(callback);
                Marshal.FreeHGlobal(props);Marshal.FreeHGlobal(log);Marshal.FreeHGlobal(label);
            }
        }
    }

    // The provider's send/receive
    // payload starts with two ULONGs: PID and size. Nothing else is read.
    sealed class NetworkMeasure {
        static readonly Guid Provider=new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");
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
        // An explicitly requested, short-lived stream. No endpoints or payloads cross the pipe.
        internal sealed class Batch {
            internal long Since;
            internal bool Done;
            internal int Lost,Seconds;
            internal Dictionary<int,long[]> Rates=new Dictionary<int,long[]>();
            internal bool Lookup(Instance p,out long[] values){
                values=null;
                if(p.Born<=0||p.Born>Since)return false;
                if(!Rates.TryGetValue(p.Pid,out values))values=NoTraffic;
                return true;
            }
            static readonly long[] NoTraffic={0,0};
        }
        internal static void CollectLive(string token){
            Guid id;if(!Guid.TryParseExact(token,"N",out id))return;
            try{
                using(var pipe=new NamedPipeClientStream(".","CpuWatch.Live."+token,PipeDirection.Out,PipeOptions.None,TokenImpersonationLevel.Identification)){
                    pipe.Connect(4000);
                    using(var writer=new BinaryWriter(pipe)){
                        var net=new NetworkMeasure();
                        var timer=new Stopwatch();
                        long began=0;
                        Action<bool,int> send=(done,lost)=>{
                            lock(net.totals){
                                writer.Write(done);writer.Write(lost);writer.Write(began);writer.Write(timer.ElapsedMilliseconds);
                                writer.Write(net.totals.Count);
                                foreach(var kv in net.totals){writer.Write(kv.Key);writer.Write(kv.Value[0]);writer.Write(kv.Value[1]);}
                            }
                            writer.Flush();
                        };
                        int result=TraceSession.Record("CPUWatch-"+token,Provider,r=>{lock(net.totals)net.Count(r);},60000,
                            t=>{began=DateTime.UtcNow.ToFileTimeUtc();timer.Start();},()=>send(false,0));
                        send(true,result);
                    }
                }
            }catch(IOException){}catch(TimeoutException){}catch(Exception){}
        }
        internal static Batch ReadBatch(BinaryReader input){
            bool done=input.ReadBoolean();int lost=input.ReadInt32();
            if(lost<0)throw new IOException(Lang.T("Ошибка ETW ","ETW error ")+lost);
            long began=input.ReadInt64(),elapsed=input.ReadInt64();int count=input.ReadInt32();
            if(elapsed<1||elapsed>90000||began<=0||count<0||count>32768)throw new InvalidDataException();
            var batch=new Batch{Done=done,Lost=lost,Since=began,Seconds=(int)Math.Min(60,elapsed/1000)};
            for(int i=0;i<count;i++){
                int pid=input.ReadInt32();long rx=input.ReadInt64(),tx=input.ReadInt64();
                if(pid<=0||rx<0||tx<0)throw new InvalidDataException();
                batch.Rates.Add(pid,new[]{(long)Math.Round(rx*1000.0/elapsed),(long)Math.Round(tx*1000.0/elapsed)});
            }
            return batch;
        }
        internal static async Task Live(CancellationToken stop,Action<Batch> update){
            string token=Guid.NewGuid().ToString("N");
            using(var pipe=new NamedPipeServerStream("CpuWatch.Live."+token,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous))
            using(var helper=await Task.Run(()=>Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--live-traffic "+token){Verb="runas",UseShellExecute=true,WorkingDirectory=Environment.SystemDirectory})))
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop)){
                timeout.CancelAfter(80000);
                using(timeout.Token.Register(()=>pipe.Dispose())){
                    var connected=pipe.WaitForConnectionAsync();
                    if(await Task.WhenAny(connected,Task.Delay(10000,timeout.Token))!=connected)throw new TimeoutException();
                    await connected;
                    using(var input=new BinaryReader(pipe)){
                        while(true){
                            var batch=await Task.Run(()=>ReadBatch(input),timeout.Token);
                            timeout.Token.ThrowIfCancellationRequested();
                            update(batch);if(batch.Done)return;
                        }
                    }
                }
            }
        }
        public static void Collect(string token){
            Guid g;if(!Guid.TryParseExact(token,"N",out g))return;
            try{
                using(var client=new NamedPipeClientStream(".","CpuWatch.Net."+token,PipeDirection.Out,PipeOptions.None,TokenImpersonationLevel.Identification)){
                    client.Connect(4000);
                    using(var w=new BinaryWriter(client)){
                        var net=new NetworkMeasure();
                        int lost=TraceSession.Record("CPUWatch-"+token,Provider,net.Count,60000);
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
                var begin=DateTime.Now;
                var result=Task.Run(()=>{
                    using(var r=new BinaryReader(pipe)){
                        int lost=r.ReadInt32();if(lost<0)throw new IOException(Lang.T("Ошибка ETW ","ETW error ")+lost);
                        int count=r.ReadInt32();if(count<0||count>32768)throw new InvalidDataException();
                        var measured=new List<Tuple<long,string>>();
                        for(int i=0;i<count;i++){
                            int pid=r.ReadInt32();long rx=r.ReadInt64(),tx=r.ReadInt64();
                            measured.Add(Tuple.Create(rx+tx,String.Format("  {0,7}   ↓ {1,12}   ↑ {2,12}",pid,Bytes(rx),Bytes(tx))));
                        }
                        string folder=Folder(root);Directory.CreateDirectory(folder);
                        var report=new StringBuilder();
                        report.AppendLine("  "+begin.ToString("dd.MM.yyyy HH:mm:ss")+Lang.T("    TCP + UDP за 60 с    Потери событий ETW   ","    TCP + UDP over 60 s    Lost ETW events   ")+lost);
                        report.AppendLine(Lang.T("  Локальные соединения тоже учитываются. PID может использоваться повторно.","  Includes local connections. Windows may reuse a PID."));
                        report.AppendLine(Lang.T("      PID      Получено       Отправлено","      PID      Received       Sent"));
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
        static string Bytes(long v){return v>=1048576?(v/1048576.0).ToString("0.00")+" MB":v>=1024?(v/1024.0).ToString("0.0")+" KB":v+" B";}
    }
}

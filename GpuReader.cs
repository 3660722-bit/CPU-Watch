using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace CpuWatch {
    sealed class GpuFrame {
        public string Name;
        public CoreInfo[] Engines;
        public long Used=-1,Capacity;
        public bool Shared;
        public int Celsius,MHz;
        public double Watts;
    }

    // x64 Windows SDK d3dkmthk.h. Query global scheduler times by LUID,
    // not one performance counter per process. Handles live only while the map is open.
    sealed class GpuReader:IDisposable {
        [StructLayout(LayoutKind.Sequential)]
        struct Adapter {
            public uint Handle,Low,High,Sources,Precise;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Enumeration {public int Count;public IntPtr Adapters;}
        [StructLayout(LayoutKind.Sequential)]
        struct Query {public uint Handle;public int Kind;public IntPtr Data;public int Size;}
        [StructLayout(LayoutKind.Explicit,Size=808)]
        struct Statistics {
            [FieldOffset(0)]public int Type;
            [FieldOffset(4)]public uint Low;
            [FieldOffset(8)]public uint High;
            [FieldOffset(24)]public int SegmentCount;
            [FieldOffset(28)]public int NodeCount;
            [FieldOffset(24)]public long Microseconds;
            [FieldOffset(40)]public long Resident;
            [FieldOffset(64)]public int Aperture;
            [FieldOffset(800)]public int Index;
        }
        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref Enumeration list);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint handle);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref Query query);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryStatistics(ref Statistics query);

        sealed class Device {
            public Adapter Id;
            public string Name;
            public int Segments;
            public long Capacity;
            public bool Shared;
            public string[][] Labels;
            public int[][] Nodes;
            public long[] Last;
            public long Stamp;
            public IntPtr Nv;
            public Statistics Stats(int type,int index){
                var s=new Statistics{Type=type,Index=index,Low=Id.Low,High=Id.High};
                if(D3DKMTQueryStatistics(ref s)!=0)throw new InvalidOperationException();
                return s;
            }
        }

        readonly List<Device> devices=new List<Device>();
        IntPtr data;
        bool nvActive,started;
        int failures;
        long retryAt;
        bool Info(Adapter id,int kind,int size,int index=0){
            Marshal.WriteInt32(data,0,index);
            Marshal.WriteInt32(data,4,0);
            var query=new Query{Handle=id.Handle,Kind=kind,Size=size,Data=data};
            return D3DKMTQueryAdapterInfo(ref query)==0;
        }
        static string Engine(int type,string name){
            switch(type){
                case 1:return "3D";
                case 2:return "Decode";
                case 3:return "Encode";
                case 4:return "Video FX";
                case 6:return "Copy";
            }
            if(name.IndexOf("Compute",StringComparison.OrdinalIgnoreCase)>=0)return "Compute";
            if(name.IndexOf("Encode",StringComparison.OrdinalIgnoreCase)>=0)return "Encode";
            return null;
        }
        Device Describe(Adapter id){
            if(!Info(id,15,4))return null;
            int flags=Marshal.ReadInt32(data);
            if((flags&5)!=1)return null; // hardware with render support
            var d=new Device{Id=id};
            var stats=d.Stats(0,0);
            if(stats.NodeCount<1||stats.NodeCount>256||stats.SegmentCount<0||stats.SegmentCount>256)return null;
            d.Segments=stats.SegmentCount;
            d.Name=Info(id,65,8192)?Marshal.PtrToStringUni(data,4096).Split('\0')[0].Trim():"";
            if(d.Name.Length==0)d.Name="GPU "+(devices.Count+1);
            if(Info(id,3,24)){
                long dedicated=Marshal.ReadInt64(data);
                d.Shared=(flags&32)!=0||dedicated==0;
                d.Capacity=d.Shared?Marshal.ReadInt64(data,16):dedicated;
            }
            var nodes=new Dictionary<string,List<int>>();
            for(int i=0;i<stats.NodeCount;i++){
                if(!Info(id,25,78,i))continue;
                string label=Engine(Marshal.ReadInt32(data,4),Marshal.PtrToStringUni(data+8,32).Split('\0')[0]);
                if(label==null)continue;
                if(!nodes.ContainsKey(label))nodes.Add(label,new List<int>());
                nodes[label].Add(i);
            }
            if(nodes.Count==0)nodes.Add("GPU",Enumerable.Range(0,stats.NodeCount).ToList());
            var names=new[]{"3D","Copy","Decode","Encode","Compute","Video FX","GPU"}.Where(nodes.ContainsKey).ToArray();
            d.Labels=names.Select(x=>new[]{x}).ToArray();
            d.Nodes=names.Select(x=>nodes[x].ToArray()).ToArray();
            d.Last=Enumerable.Repeat(-1L,stats.NodeCount).ToArray();
            if(d.Name.IndexOf("NVIDIA",StringComparison.OrdinalIgnoreCase)>=0&&Info(id,6,12)){
                string pci=String.Format("0000:{0:X2}:{1:X2}.{2}",Marshal.ReadInt32(data),Marshal.ReadInt32(data,4),Marshal.ReadInt32(data,8));
                try{
                    if(!nvActive)nvActive=Nv.Init()==0;
                    if(nvActive&&Nv.Find(pci,out d.Nv)!=0)d.Nv=IntPtr.Zero;
                }catch(DllNotFoundException){}catch(EntryPointNotFoundException){}catch(BadImageFormatException){}
            }
            return d;
        }
        void Open(){
            if(data==IntPtr.Zero)data=Marshal.AllocHGlobal(8192);
            const int max=64;
            var list=new Enumeration{Count=max,Adapters=Marshal.AllocHGlobal(20*max)};
            try{
                if(D3DKMTEnumAdapters2(ref list)!=0||list.Count>max)return;
                for(int i=0;i<list.Count;i++){
                    var id=(Adapter)Marshal.PtrToStructure(list.Adapters+i*20,typeof(Adapter));
                    try{
                        var d=Describe(id);
                        if(d!=null){devices.Add(d);id.Handle=0;}
                    }catch(InvalidOperationException){}
                    finally{if(id.Handle!=0)D3DKMTCloseAdapter(ref id.Handle);}
                }
                devices.Sort((a,b)=>a.Shared!=b.Shared?a.Shared.CompareTo(b.Shared):b.Capacity.CompareTo(a.Capacity));
            }finally{Marshal.FreeHGlobal(list.Adapters);}
        }
        GpuFrame Sample(Device d){
            long now=Stopwatch.GetTimestamp();
            double seconds=d.Stamp==0?0:(now-d.Stamp)/(double)Stopwatch.Frequency;
            var f=new GpuFrame{Name=d.Name,Shared=d.Shared,Capacity=d.Capacity,Engines=new CoreInfo[d.Nodes.Length]};
            for(int i=0;i<d.Nodes.Length;i++){
                double busiest=-1;
                foreach(int node in d.Nodes[i]){
                    long ticks=d.Stats(5,node).Microseconds;
                    long before=d.Last[node];d.Last[node]=ticks;
                    if(seconds>0&&seconds<=3&&before>=0&&ticks>=before)
                        busiest=Math.Max(busiest,Math.Min(100,(ticks-before)/(seconds*10000)));
                }
                f.Engines[i]=new CoreInfo{Number=i,Threads=d.Labels[i],Load=busiest,Seconds=seconds};
            }
            d.Stamp=now;
            if(d.Segments>0){
                f.Used=0;
                for(int i=0;i<d.Segments;i++){
                    var segment=d.Stats(3,i);
                    if((segment.Aperture!=0)==d.Shared)f.Used+=segment.Resident;
                }
            }
            if(Info(d.Id,62,64)){
                int temp=Marshal.ReadInt32(data,56);
                if(temp>0&&temp<1500)f.Celsius=(temp+5)/10;
            }
            if(Info(d.Id,61,56)){
                long hz=Marshal.ReadInt64(data,8);
                if(hz>0&&hz<=Math.Max(Marshal.ReadInt64(data,16),Marshal.ReadInt64(data,24)))f.MHz=(int)(hz/1000000);
            }
            if(d.Nv!=IntPtr.Zero)try{
                uint power;
                if(Nv.Power(d.Nv,out power)==0&&power<2000000)f.Watts=power/1000.0;
            }catch(EntryPointNotFoundException){d.Nv=IntPtr.Zero;}
            return f;
        }
        public GpuFrame[] Read(){
            if(Stopwatch.GetTimestamp()<retryAt)return new GpuFrame[0];
            try{
                if(!started){Open();started=true;}
                var result=new List<GpuFrame>(devices.Count);
                foreach(var d in devices)try{result.Add(Sample(d));}catch(InvalidOperationException){d.Stamp=0;}
                if(result.Count==devices.Count&&result.Count!=0)failures=0;
                else if(++failures>=3)Retry();
                return result.ToArray();
            }catch(Exception){Retry();return new GpuFrame[0];}
        }
        void Retry(){
            Dispose();started=false;failures=0;
            retryAt=Stopwatch.GetTimestamp()+Stopwatch.Frequency*30;
        }
        public void Dispose(){
            foreach(var d in devices)D3DKMTCloseAdapter(ref d.Id.Handle);
            devices.Clear();
            if(data!=IntPtr.Zero){Marshal.FreeHGlobal(data);data=IntPtr.Zero;}
            if(nvActive){nvActive=false;Nv.Shutdown();}
        }
        // NVML supplies watts. Windows' adapter power field is a percentage.
        static class Nv {
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport("nvml.dll",EntryPoint="nvmlInit_v2")] public static extern int Init();
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport("nvml.dll",EntryPoint="nvmlDeviceGetHandleByPciBusId_v2")] public static extern int Find(string pci,out IntPtr device);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport("nvml.dll",EntryPoint="nvmlDeviceGetPowerUsage")] public static extern int Power(IntPtr device,out uint power);
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport("nvml.dll",EntryPoint="nvmlShutdown")] public static extern int Shutdown();
        }
    }
}

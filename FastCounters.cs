using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.IO;

namespace CpuWatch {
    // Same x64 SystemProcessInformation layout used by the thread and disk readers.
    // A single snapshot keeps duplicate image names separate and preserves birth FILETIME.
    internal static class ProcessSnapshot {
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int kind,IntPtr buffer,int size,out int used);
        internal static List<Reading> Read(){
            if(IntPtr.Size!=8)throw new PlatformNotSupportedException();
            for(int size=1024*1024;size<=32*1024*1024;size*=2){
                IntPtr buf=Marshal.AllocHGlobal(size);
                try{
                    int used;
                    int status=NtQuerySystemInformation(5,buf,size,out used);
                    if(status==unchecked((int)0xc0000004))continue;
                    if(status!=0||used<256||used>size)throw new InvalidDataException();
                    return Decode(buf,used,DateTime.UtcNow.ToFileTimeUtc());
                }finally{Marshal.FreeHGlobal(buf);}
            }
            throw new InvalidDataException();
        }
        internal static List<Reading> Decode(IntPtr buf,int used,long stamp){
            var result=new List<Reading>(512);var ids=new HashSet<int>();
            int pos=0;
            while(true){
                if(used-pos<256)throw new InvalidDataException();
                var p=IntPtr.Add(buf,pos);
                int next=Marshal.ReadInt32(p),length=next==0?used-pos:next;
                int threads=Marshal.ReadInt32(p,4);
                if(length<256||length>used-pos||threads<0||threads>(length-256)/80)throw new InvalidDataException();
                int pid=checked((int)Marshal.ReadInt64(p,80));
                if(pid<0||!ids.Add(pid))throw new InvalidDataException();
                int bytes=(ushort)Marshal.ReadInt16(p,56);
                string name=pid==0?"Idle":"System";
                if(pid>0&&bytes>0){
                    long offset=Marshal.ReadInt64(p,64)-p.ToInt64();
                    if((bytes&1)!=0||offset<256+threads*80||offset>length-bytes)throw new InvalidDataException();
                    name=Marshal.PtrToStringUni(IntPtr.Add(p,(int)offset),bytes/2);
                    if(name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))name=name.Substring(0,name.Length-4);
                }else if(pid>4)throw new InvalidDataException();
                result.Add(new Reading{Id=pid,Name=name,ParentId=checked((int)Marshal.ReadInt64(p,88)),
                    Start=Marshal.ReadInt64(p,32),Time=stamp,Threads=threads,Handles=Marshal.ReadInt32(p,96),
                    Busy=checked(Marshal.ReadInt64(p,40)+Marshal.ReadInt64(p,48)),
                    PrivateBytes=Marshal.ReadInt64(p,8),Ram=Marshal.ReadInt64(p,144),CommitBytes=Marshal.ReadInt64(p,200),
                    ReadBytes=Marshal.ReadInt64(p,232),WriteBytes=Marshal.ReadInt64(p,240)});
                if(next==0)break;
                pos+=next;
            }
            if(!ids.Contains(0)||!ids.Contains(4)||ids.Count<3)throw new InvalidDataException();
            return result;
        }
    }

    // One PDH query per object. Pair raw values by instance name from the same collection.
    sealed class PdhCounters : IDisposable {
        [DllImport("pdh.dll")] static extern uint PdhOpenQueryW(IntPtr data,IntPtr user,out IntPtr query);
        [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query,string path,IntPtr user,out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] static extern uint PdhGetRawCounterArrayW(IntPtr counter,ref uint bytes,out uint count,IntPtr data);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
        IntPtr query,buffer;
        uint capacity;
        readonly IntPtr[] counters;
        static void Check(uint status){if(status!=0)throw new InvalidDataException("PDH "+status.ToString("X"));}
        internal PdhCounters(string group,params string[] names){
            if(IntPtr.Size!=8)throw new PlatformNotSupportedException();
            counters=new IntPtr[names.Length];
            try{
                Check(PdhOpenQueryW(IntPtr.Zero,IntPtr.Zero,out query));
                for(int i=0;i<names.Length;i++)
                    Check(PdhAddEnglishCounterW(query,@"\"+group+@"(*)\"+names[i],IntPtr.Zero,out counters[i]));
            }catch{Dispose();throw;}
        }
        internal void Read(Action<int,string,long> receive){
            Check(PdhCollectQueryData(query));
            for(int j=0;j<counters.Length;j++){
                uint size=capacity,count;
                uint status=PdhGetRawCounterArrayW(counters[j],ref size,out count,buffer);
                if(status==0x800007D2){ // PDH_MORE_DATA
                    if(size==0||size>16*1024*1024)throw new InvalidDataException();
                    if(buffer!=IntPtr.Zero)Marshal.FreeHGlobal(buffer);
                    buffer=IntPtr.Zero;capacity=size+8192;
                    buffer=Marshal.AllocHGlobal((int)capacity);size=capacity;
                    status=PdhGetRawCounterArrayW(counters[j],ref size,out count,buffer);
                }
                Check(status);
                if(count==0||count>capacity/48||size>capacity)throw new InvalidDataException();
                for(int i=0;i<count;i++){
                    IntPtr item=IntPtr.Add(buffer,48*i);
                    if((uint)Marshal.ReadInt32(item,8)>1)throw new InvalidDataException();
                    long off=Marshal.ReadInt64(item)-buffer.ToInt64();
                    if(off<48L*count||off>capacity-2||(off&1)!=0)throw new InvalidDataException();
                    int end=(int)off;
                    while(end<=capacity-2&&Marshal.ReadInt16(buffer,end)!=0)end+=2;
                    if(end>capacity-2)throw new InvalidDataException();
                    string name=Marshal.PtrToStringUni(IntPtr.Add(buffer,(int)off),(end-(int)off)/2);
                    if(name!="_Total")receive(j,name,Marshal.ReadInt64(item,24));
                }
            }
        }
        public void Dispose(){
            if(query!=IntPtr.Zero){PdhCloseQuery(query);query=IntPtr.Zero;}
            if(buffer!=IntPtr.Zero){Marshal.FreeHGlobal(buffer);buffer=IntPtr.Zero;}
            GC.SuppressFinalize(this);
        }
        ~PdhCounters(){Dispose();}
    }
}

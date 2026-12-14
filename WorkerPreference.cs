using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CpuWatch {
    // Win64, single processor group. Keep the exact thread handle until rollback.
    // No calls that change process affinity, CPU sets or priority.
    sealed class WorkerPreference {
        const string K="kernel32.dll";
        const int QueryThread=0x40,SetThreadInfo=0x20,QueryProcess=0x1000;
        [StructLayout(LayoutKind.Sequential)]
        struct Affinity {public ulong Mask; public ushort Group,A,B,C;}
        [StructLayout(LayoutKind.Sequential)]
        struct Processor {
            public ushort Group;
            public byte Number,Reserved;
            public bool Same(Processor p){return p.Group==Group&&p.Number==Number;}
        }
        [DllImport(K)] static extern SafeWaitHandle OpenProcess(int rights,bool inherit,int pid);
        [DllImport(K)] static extern SafeWaitHandle OpenThread(int rights,bool inherit,int tid);
        [DllImport(K)] static extern int GetProcessIdOfThread(SafeWaitHandle h);
        [DllImport(K)] static extern bool GetProcessTimes(SafeWaitHandle h,out long born,out long end,out long kernel,out long user);
        [DllImport(K)] static extern bool GetThreadTimes(SafeWaitHandle h,out long born,out long end,out long kernel,out long user);
        [DllImport(K)] static extern bool GetProcessAffinityMask(SafeWaitHandle h,out ulong mask,out ulong system);
        [DllImport(K)] static extern bool GetThreadGroupAffinity(SafeWaitHandle h,out Affinity affinity);
        [DllImport(K)] static extern bool GetProcessDefaultCpuSets(SafeWaitHandle h,IntPtr ids,int size,out int count);
        [DllImport(K)] static extern bool GetThreadSelectedCpuSets(SafeWaitHandle h,IntPtr ids,int size,out int count);
        [DllImport(K)] static extern bool QueryThreadCycleTime(SafeWaitHandle h,out ulong cycles);
        [DllImport(K)] static extern int GetThreadPriority(SafeWaitHandle h);
        [DllImport(K)] static extern int GetPriorityClass(SafeWaitHandle h);
        [DllImport(K)] static extern bool IsProcessCritical(SafeWaitHandle h,out bool critical);
        [DllImport(K)] static extern ushort GetActiveProcessorGroupCount();
        [DllImport(K)] static extern bool GetThreadIdealProcessorEx(SafeWaitHandle h,out Processor ideal);
        [DllImport(K)] static extern bool SetThreadIdealProcessorEx(SafeWaitHandle h,ref Processor ideal,out Processor previous);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window,out int pid);
        delegate bool Visit(IntPtr window,IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumThreadWindows(int tid,Visit visit,IntPtr data);

        struct Sample {public int Id; public long Born,Time; public ulong Cycles;public Processor Preferred;}
        readonly List<Sample> initial=new List<Sample>();
        readonly Instance target;
        readonly Processor desired;
        SafeWaitHandle process,worker;
        Processor original;
        ulong systemMask;
        public bool Applied {get;private set;}
        public int Tid {get;private set;}
        public int Prior {get{return original.Number;}}
        public WorkerPreference(Instance item,int logical){
            target=item;
            if(logical<0||logical>=64)throw new ArgumentOutOfRangeException("logical");
            desired=new Processor{Number=(byte)logical};
        }
        public bool Eligible(out long total){
            total=0;
            int front,count;
            long born,end,kernel,user;
            bool critical;ulong allowed,system;
            if(process==null||process.IsInvalid||process.IsClosed||
                !GetProcessTimes(process,out born,out end,out kernel,out user)||born!=target.Born||end!=0||
                !IsProcessCritical(process,out critical)||critical||
                !GetProcessAffinityMask(process,out allowed,out system)||allowed!=system||
                (systemMask!=0&&systemMask!=system)||(allowed&(1UL<<desired.Number))==0||
                !GetProcessDefaultCpuSets(process,IntPtr.Zero,0,out count)||count!=0)return false;
            int priority=GetPriorityClass(process);
            if(priority!=0x20&&priority!=0x40&&priority!=0x4000)return false; // normal, idle or below normal
            if(GetWindowThreadProcessId(GetForegroundWindow(),out front)==0||front==target.Pid)return false;
            systemMask=system;
            total=kernel+user;
            return true;
        }
        static bool OwnsWindow(int id){
            bool has=false;
            EnumThreadWindows(id,(w,p)=>{has=true;return false;},IntPtr.Zero);
            return has;
        }
        bool Worker(SafeWaitHandle h,int id,long birth){
            Affinity a;int count;long born,end,k,u;
            return !h.IsInvalid&&GetProcessIdOfThread(h)==target.Pid&&
                GetThreadTimes(h,out born,out end,out k,out u)&&end==0&&born==birth&&
                GetThreadPriority(h)<=0&&GetThreadGroupAffinity(h,out a)&&a.Group==0&&a.Mask==systemMask&&
                GetThreadSelectedCpuSets(h,IntPtr.Zero,0,out count)&&count==0&&!OwnsWindow(id);
        }
        public bool Begin(out long total){return Open(false,out total);}
        // A manual hint is limited to the exact TID observed in this sample.
        // The automatic planner retains its separate application allowlist.
        internal static int Preferred(CoreSample.Share row){
            using(var thread=OpenThread(QueryThread,false,row.Tid)){
                long born,end,k,u;Processor ideal;
                if(!thread.IsInvalid&&GetProcessIdOfThread(thread)==row.Pid&&
                    GetThreadTimes(thread,out born,out end,out k,out u)&&end==0&&born==row.ThreadBorn&&
                    GetThreadIdealProcessorEx(thread,out ideal)&&ideal.Group==0)return ideal.Number;
            }
            return -1;
        }
        internal bool ApplyMeasured(int tid,long birth){
            long total;
            if(tid<=0||birth<=0||!Open(true,out total))return false;
            var h=OpenThread(QueryThread|SetThreadInfo,false,tid);
            try{
                Processor current;
                if(!Worker(h,tid,birth)||!GetThreadIdealProcessorEx(h,out current)||
                    current.Group!=0||current.Number>=64||current.Same(desired)||!Eligible(out total))return false;
                return Set(h,tid)&&Confirmed();
            }finally{if(h!=worker)h.Dispose();}
        }
        bool Open(bool manual,out long total){
            total=0;
            if(target==null||target.Pid<=4||target.Born<=0||GetActiveProcessorGroupCount()!=1)return false;
            process=OpenProcess(QueryProcess,false,target.Pid);
            if(!Eligible(out total))return false;
            string path=ProcessMenu.ImagePath(target);
            if(String.IsNullOrEmpty(path)||(!manual&&!BalanceReport.Known(Path.GetFileNameWithoutExtension(path)))||
                !String.Equals(Path.GetFileName(path),target.Name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?target.Name:target.Name+".exe",StringComparison.OrdinalIgnoreCase)||
                path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+"\\",StringComparison.OrdinalIgnoreCase))return false;
            using(var self=Process.GetCurrentProcess())
            using(var p=Process.GetProcessById(target.Pid)){
                if(p.Id==self.Id||p.SessionId==0||p.SessionId!=self.SessionId||(!manual&&p.Threads.Count>256))return false;
                if(manual)return true;
                foreach(ProcessThread t in p.Threads)using(t)
                using(var h=OpenThread(QueryThread,false,t.Id)){
                    long born,end,k,u;ulong cycles;Processor prior;
                    if(!h.IsInvalid&&GetProcessIdOfThread(h)==target.Pid&&GetThreadTimes(h,out born,out end,out k,out u)&&end==0&&
                        GetThreadIdealProcessorEx(h,out prior)&&QueryThreadCycleTime(h,out cycles))
                        initial.Add(new Sample{Id=t.Id,Born=born,Cycles=cycles,Time=k+u,Preferred=prior});
                }
            }
            return initial.Count>0;
        }
        internal static bool Active(long ticks,double seconds){return ticks>=seconds*200000;}
        List<Sample> Rank(double seconds){
            // Rank unchanged thread lifetimes by work actually done during the baseline.
            var ranked=new List<Sample>();
            foreach(var s in initial)using(var h=OpenThread(QueryThread,false,s.Id)){
                ulong cycles;long born,end,k,u;Processor current;
                if(!h.IsInvalid&&QueryThreadCycleTime(h,out cycles)&&cycles>s.Cycles&&Worker(h,s.Id,s.Born)&&
                    GetThreadIdealProcessorEx(h,out current)&&s.Preferred.Same(current)&&current.Group==0&&current.Number<64&&
                    GetThreadTimes(h,out born,out end,out k,out u)&&end==0&&Active(k+u-s.Time,seconds))
                    ranked.Add(new Sample{Id=s.Id,Born=s.Born,Cycles=cycles-s.Cycles,Preferred=s.Preferred});
            }
            initial.Clear();
            return ranked;
        }
        public ulong Preview(double seconds){
            long total;
            if(!Eligible(out total))return 0;
            ulong mask=0;
            foreach(var item in Rank(seconds))mask|=1UL<<item.Preferred.Number;
            return mask;
        }
        public bool Apply(ulong allowedSources,double seconds){
            var ranked=Rank(seconds);
            long total;
            if(!Eligible(out total))return false;
            foreach(var s in ranked.OrderByDescending(v=>v.Cycles)){
                var h=OpenThread(QueryThread|SetThreadInfo,false,s.Id);
                try{
                    Processor current;
                    if(!Worker(h,s.Id,s.Born)||!GetThreadIdealProcessorEx(h,out current)||!s.Preferred.Same(current)||current.Group!=0||
                        current.Number>=64||(systemMask&allowedSources&(1UL<<current.Number))==0||current.Same(desired))continue;
                    if(Set(h,s.Id))return Confirmed();
                }finally{if(h!=worker)h.Dispose();}
            }
            return false;
        }
        bool Set(SafeWaitHandle h,int id){
            Processor value=desired;
            if(Applied||!SetThreadIdealProcessorEx(h,ref value,out original))return false;
            worker=h;Tid=id;Applied=true;
            return true;
        }
        public bool Confirmed(){
            Processor current;long born,end,k,u;
            return Applied&&GetThreadTimes(worker,out born,out end,out k,out u)&&end==0&&
                GetThreadIdealProcessorEx(worker,out current)&&current.Same(desired)&&Worker(worker,Tid,born);
        }
        // Retry failures. A dead thread or a newer third-party preference must be left alone.
        public bool Restore(out bool restored){
            restored=false;
            if(Applied){
                long born,end,k,u;Processor current,previous;
                if(!GetThreadTimes(worker,out born,out end,out k,out u))return false;
                if(end==0){
                    if(!GetThreadIdealProcessorEx(worker,out current))return false;
                    if(current.Same(desired)){
                        if(!SetThreadIdealProcessorEx(worker,ref original,out previous))return false;
                        if(!GetThreadIdealProcessorEx(worker,out current)||!current.Same(original))return false;
                        restored=true;
                    }
                }
                Applied=false;worker.Dispose();
            }
            initial.Clear();
            if(process!=null)process.Dispose();
            return true;
        }
    }
}

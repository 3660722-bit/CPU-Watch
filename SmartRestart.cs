using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CpuWatch {
    sealed class SmartRestart {
        const int Observation = 7200, QuietSeconds = 600, Cooldown = 86400;
        const int MinimumGrowth = 8000;
        readonly AlertRules rules;
        readonly Action<string> log;
        readonly string attemptFile;
        readonly int session;
        readonly Dictionary<string,long> reported=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        long lastSample,quietSince;
        int running;
        volatile bool stopping;
        volatile RestartResult verify;

        sealed class RestartResult {
            public readonly Entry Before;
            public readonly long Since;
            public RestartResult(Entry before,long since){Before=before;Since=since;}
        }
        [StructLayout(LayoutKind.Sequential)]
        struct LastInput { public uint Size, Tick; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput input);
        [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();

        public SmartRestart(AlertRules rules,string folder,Action<string> write){
            this.rules=rules;log=write;
            attemptFile=Path.Combine(folder,"smart-restart.txt");
            using(var self=Process.GetCurrentProcess())session=self.SessionId;
        }
        public void Stop(){stopping=true;}

        static bool MeterQuiet(Frame frame){
            return frame.V[0]>=0&&frame.V[0]<=1200&&frame.V[1]>=0&&frame.V[1]<=1200&&
                frame.V[5]>=0&&frame.V[6]>=0&&frame.V[5]+frame.V[6]<8*1024*1024;
        }
        bool ClearDesktop(Frame frame){
            return session>0&&WTSGetActiveConsoleSessionId()==(uint)session&&!RenderActivity.BlocksMaintenance(frame,rules);
        }
        static bool InputQuiet(){
            var input=new LastInput{Size=(uint)Marshal.SizeOf(typeof(LastInput))};
            return GetLastInputInfo(ref input)&&unchecked((uint)Environment.TickCount-input.Tick)>=QuietSeconds*1000;
        }
        bool Eligible(Entry row){
            return row.Born>0&&row.Pid>4&&row.V[9]>=MinimumGrowth&&!String.IsNullOrEmpty(row.Name)&&
                !rules.IsGame(row.Name)&&rules.ProcessFactor(row.Name)>0&&rules.SmartRestartFor(row.Name);
        }
        public void Observe(Frame frame){
            RecordResult(frame);
            bool quiet=!stopping&&rules.SmartRestart&&rules.Mode(AlertKind.Handles)>0&&MeterQuiet(frame)&&ClearDesktop(frame);
            if(!quiet||lastSample<=0||frame.T<=lastSample||frame.T-lastSample>25)quietSince=0;
            lastSample=frame.T;
            if(!quiet)return;
            if(quietSince==0)quietSince=frame.T;
        }
        internal bool Ready(Frame frame){
            return !stopping&&quietSince>0&&lastSample==frame.T&&frame.T-quietSince>=QuietSeconds&&InputQuiet();
        }
        internal void Consider(Frame frame,List<KeyValuePair<Entry,HandleTrend>> leaks){
            if(leaks.Count==0||!Ready(frame)||Interlocked.CompareExchange(ref running,1,0)!=0)return;
            Task.Run(()=>{
                try{
                    foreach(var key in reported.Where(x=>frame.T-x.Value>=Cooldown).Select(x=>x.Key).ToList())reported.Remove(key);
                    foreach(var pair in leaks.Where(x=>Eligible(x.Key)&&!reported.ContainsKey(AlertRules.Key(x.Key.Name)))
                        .OrderByDescending(x=>RazerCandidate(x.Key)).ThenByDescending(x=>x.Value.Delta).Take(3)){
                        if(!Fresh(frame))return;
                        ReportCandidate(AlertRules.Key(pair.Key.Name),pair.Key,pair.Value,frame);
                    }
                }catch(Exception ex){log(Lang.T("Умный перезапуск · проверка прервана · ","Smart restart · check interrupted · ")+Evidence.Clean(ex.GetType().Name));}
                finally{Interlocked.Exchange(ref running,0);}
            });
        }
        internal static bool Confirmed(HandleTrend trend,long now,long minimum){
            if(!trend.Growing||trend.Seconds<Observation-25||trend.Delta<minimum||
                trend.Points.Last().Time!=now||trend.Points.Count<600)return false;
            const int blocks=12;
            var bands=new List<long>[blocks];
            for(int i=0;i<blocks;i++)bands[i]=new List<long>();
            long start=trend.Points[0].Time;
            foreach(var point in trend.Points){
                int i=(int)Math.Min(blocks-1,(point.Time-start)*blocks/trend.Seconds);
                bands[i].Add(point.Value);
            }
            if(bands.Any(b=>b.Count<45))return false;
            var floors=bands.Select(b=>{
                b.Sort();
                return (double)b[b.Count/10];
            }).ToArray();
            double span=floors[blocks-1]-floors[0];
            // A single jump or a plateau cannot meet the minimum rise in each half hour.
            if(span<minimum*.8||floors[3]-floors[0]<span*.12||floors[6]-floors[3]<span*.12||
                floors[9]-floors[6]<span*.12||floors[11]-floors[9]<span*.08)return false;
            double mean=floors.Average(),xx=0,xy=0,yy=0;
            for(int i=0;i<blocks;i++){
                double x=i-(blocks-1)/2.0,y=floors[i]-mean;
                xx+=x*x;xy+=x*y;yy+=y*y;
            }
            if(xy<=0||yy<=0||xy*xy<.90*xx*yy)return false;
            var recent=trend.Points.FirstOrDefault(p=>p.Time>=now-QuietSeconds);
            return recent.Time>0&&trend.Points.Last().Value-recent.Value>=Math.Max(300,minimum/30);
        }
        bool Fresh(Frame frame){
            long now=Frame.Unix(DateTime.UtcNow);
            return !stopping&&rules.SmartRestart&&rules.Mode(AlertKind.Handles)>0&&now>=frame.T&&now-frame.T<=20&&
                InputQuiet()&&ClearDesktop(frame);
        }
        internal static bool RazerCandidate(Instance target){
            return target.Name!=null&&target.Name.StartsWith("RzDLLService_",StringComparison.OrdinalIgnoreCase);
        }
        void ReportCandidate(string key,Entry target,HandleTrend trend,Frame frame){
            var plan=RazerCandidate(target)?ProcessControl.Resolve(target):null;
            string label=Evidence.Clean(target.Name)+" · ";
            if(plan==null||!plan.SupportsSmartRestart()){
                reported[key]=frame.T;
                log("[WATCH] "+label+Lang.T("Устойчивый рост Handles в том числе в простое, +","Sustained Handles growth including idle, +")
                    +trend.Delta.ToString("N0")+Lang.T(". Проверьте перезапуск в управлении процессом.",". Review restart in process controls."));
                return;
            }
            bool claimed=false;
            int result=plan.SmartRestartService(()=>{
                if(!Fresh(frame)||!Eligible(target)||!ClaimAttempt(frame.T))return false;
                claimed=true;
                log("[WATCH] "+label+Lang.T("Пробую перезапустить службу Razer в простое. Handles перед попыткой: ","Trying a Razer service restart at idle. Handles before attempt: ")
                    +target.V[9].ToString("N0")+".");
                return Fresh(frame)&&Eligible(target);
            });
            if(!claimed)return;
            reported[key]=frame.T;
            if(result==0)verify=new RestartResult(target,Frame.Unix(DateTime.UtcNow));
            else log("[WATCH] "+label+Lang.T("Перезапуск процесса не подтверждён. Проверьте службу Razer и PID в истории.",
                "Process restart was not confirmed. Check the Razer service and PID in history.")+" ("+result+")");
        }
        bool ClaimAttempt(long now){
            if(File.Exists(attemptFile)){
                long last;
                if(!Int64.TryParse(File.ReadAllText(attemptFile),NumberStyles.Integer,CultureInfo.InvariantCulture,out last)||now-last<Cooldown)return false;
            }
            string pending=attemptFile+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllText(pending,now.ToString(CultureInfo.InvariantCulture));
                if(File.Exists(attemptFile))File.Replace(pending,attemptFile,null);
                else File.Move(pending,attemptFile);
                return true;
            }finally{if(File.Exists(pending))File.Delete(pending);}
        }
        void RecordResult(Frame frame){
            var result=verify;
            if(result==null||frame.T<=result.Since)return;
            var target=result.Before;
            var replacement=frame.Rows.FirstOrDefault(row=>RunMatch.SameName(row,target)&&row.Born>target.Born&&
                row.Born>=Frame.Epoch.AddSeconds(result.Since-35).ToFileTimeUtc()&&row.V[9]>=0&&row.Parent!=null&&
                String.Equals(row.Parent.Name,"razer_elevation_service",StringComparison.OrdinalIgnoreCase));
            if(replacement!=null){
                verify=null;
                log("[WATCH] "+Evidence.Clean(target.Name)+" · "+Lang.T("Новый экземпляр после перезапуска. Handles ","New instance after restart. Handles ")
                    +target.V[9].ToString("N0")+" → "+replacement.V[9].ToString("N0")+".");
            }else if(frame.T-result.Since>=120){
                verify=null;
                log("[WATCH] "+Evidence.Clean(target.Name)+" · "+Lang.T("Служба запустилась. Новый дочерний процесс пока не найден.",
                    "The service started. A replacement child process has not been observed."));
            }
        }
    }
}

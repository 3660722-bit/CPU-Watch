using System;
using System.Linq;

namespace CpuWatch {
    // A trial spans one measured process lifetime. The UI timer already ticks every 10 s.
    sealed class BalanceTrial {
        public readonly BalanceRow Row;
        readonly Action<string> log;
        readonly CoreReader reader=new CoreReader();
        readonly WorkerPreference worker;
        long previousTime;
        DateTime previous;
        int samples,hot,high;
        ulong sustainedSources;
        readonly double[] baseline=new double[64];
        readonly double[] outcome=new double[64];
        string source;
        double sourceBefore=-1,sourceAfter=-1,sourceTotal,targetTotal;
        double duration,used,busiest;
        bool retry;
        string final;
        public bool Running {get;private set;}
        public bool Applied {get{return worker.Applied;}}
        public double Before=-1,After=-1,MaxBefore=-1,MaxAfter=-1;
        public BalanceTrial(BalanceRow row,Action<string> logger){
            Row=row;log=logger;worker=new WorkerPreference(row.Target,row.Logical);sustainedSources=row.Sources;
        }
        static string Pair(double a,double b){
            return a<0?"—":a.ToString("N2")+"% → "+(b<0?"…":b.ToString("N2")+"%");
        }
        public string Comparison {get{return Pair(Before,After);}}
        public string State {
            get{
                if(retry)return Lang.T("Повтор отката","Undo pending");
                if(!Running)return final;
                if(!Applied)return Lang.T("Замер до","Baseline")+" "+samples+"/3";
                return Row.Hint+(samples<3?" · "+samples+"/3":" ✓");
            }
        }
        public string Details {
            get{
                string pair=(source==null?"":source+" "+Pair(sourceBefore,sourceAfter)+"   ·   ")+
                    "CPU "+Comparison+Lang.T("   ·   Пик ","   ·   Peak ")+Pair(MaxBefore,MaxAfter);
                if(!Running)return final+(Before>=0?"\n"+pair:"");
                if(retry)return Lang.T("Не удалось вернуть предпочтение. Повторю при следующем замере.","Could not restore the preference. Will retry at the next sample.");
                if(!Applied)return Lang.T("Собираю три замера до изменения. Затем проверю фоновый поток и доступность ядра ","Collecting three baseline samples. Will check a background thread and core ")+Row.Hint+".";
                return "PID "+Row.Target.Pid+"   ·   TID "+worker.Tid+Lang.T("   ·   Предпочтение ","   ·   Preference ")+Row.Hint+"\n"+pair;
            }
        }
        void Note(string message){
            log("[BALANCE] "+Row.Name+" PID "+Row.Target.Pid+"  "+message);
        }
        public void Begin(DateTime utc){
            Running=true;
            try{
                var cores=reader.Read(10,true);
                if(!cores.Any(c=>c.Kind==Row.Kind&&c.Logical==Row.Logical&&c.Label==Row.Hint&&BalanceReport.Allowed(c,BalanceReport.AvailableMask()))||!worker.Begin(out previousTime)){
                    Stop(Lang.T("Процесс или ядро недоступны для фонового режима.","Process or core unavailable for background work."));return;
                }
                previous=utc;
                Note("baseline  "+Row.Hint);
            }catch(Exception){Stop(Lang.T("Не удалось проверить процесс.","Unable to verify process."));}
        }
        internal static bool Sustained(ref int count,bool excessive){
            count=excessive?count+1:0;
            return count>=3;
        }
        internal static bool Regressed(double before,double now){
            return now>before+0.50&&now>before*1.5;
        }
        // Compare the same source, not just whichever core was busiest at each instant.
        internal static bool Improved(double fromBefore,double fromAfter,double toAfter,double peakBefore,double peakAfter){
            return Math.Max(fromAfter,toAfter)<=fromBefore-2&&peakAfter<=peakBefore+1;
        }
        internal static double Spread(double[] loads,CoreInfo[] cores,CoreInfo target){
            var group=cores.Where(c=>c.Package==target.Package&&c.Kind==target.Kind&&c.Logical>=0&&c.Logical<64)
                .Select(c=>loads[c.Logical]).ToArray();
            if(group.Length<2)return 0;
            double mean=group.Average();
            return Math.Sqrt(group.Average(n=>(n-mean)*(n-mean)));
        }
        public bool Tick(DateTime utc){
            if(!Running)return false;
            if(retry){Stop(final);return true;}
            double seconds=(utc-previous).TotalSeconds;
            if(seconds>=0&&seconds<8)return false;
            try{
                long total;
                if(seconds<0||seconds>22||!worker.Eligible(out total)||total<previousTime||(Applied&&!worker.Confirmed())){
                    Stop(Lang.T("Состояние процесса или потока изменилось, либо замеры прервались.","Process or thread state changed, or sampling was interrupted."));return true;
                }
                var cores=reader.Read(15,true);
                var target=cores.FirstOrDefault(c=>c.Logical==Row.Logical&&c.Kind==Row.Kind&&c.Label==Row.Hint);
                if(target==null||target.Load<0){
                    Stop(Lang.T("Нет замера выбранного ядра.","No sample for the target core."));return true;
                }
                double cpu=(total-previousTime)/100000.0/seconds/cores.Sum(c=>c.Threads.Length);
                previousTime=total;previous=utc;
                if(Applied&&(Sustained(ref hot,target.Load>=85)|Sustained(ref high,Regressed(Before,cpu)))){
                    Stop(Lang.T("Три замера подряд с перегрузкой ядра или ростом CPU процесса.","Core saturation or higher process CPU for three consecutive samples."));return true;
                }
                if(samples>=3)return false;
                foreach(var c in cores.Where(c=>c.Kind==Row.Kind&&c.Package==target.Package&&c.Logical>=0&&c.Logical<64)){
                    if(c.Load<0){Stop(Lang.T("Прервался замер группы ядер.","Core group sample unavailable."));return true;}
                    (Applied?outcome:baseline)[c.Logical]+=c.Load*seconds;
                }
                if(!Applied){
                    sustainedSources&=BalanceReport.BusySources(cores,target);
                }else{
                    var original=cores.FirstOrDefault(c=>c.Logical==worker.Prior&&c.Label==source);
                    if(original==null||original.Load<0){
                        Stop(Lang.T("Прервался замер исходного ядра.","Source core sample unavailable."));return true;
                    }
                    sourceTotal+=original.Load*seconds;targetTotal+=target.Load*seconds;
                }
                duration+=seconds;used+=cpu*seconds;busiest+=cores.Max(c=>c.Load)*seconds;
                if(++samples<3)return true;
                if(!Applied){
                    Before=used/duration;MaxBefore=busiest/duration;
                    ulong mask=BalanceReport.AvailableMask();
                    if(target.Load>=(Row.Kind=="P"?35:50)||!BalanceReport.Allowed(target,mask)){
                        Stop(Lang.T("Ядро уже занято. Обновите анализ.","Core is now busy. Refresh the analysis."));return true;}
                    if((sustainedSources&mask)==0){
                        Stop(Lang.T("Разница нагрузки ядер не подтвердилась.","Core load gap did not persist."));return true;}
                    if(!worker.Apply(sustainedSources&mask,duration)){
                        Stop(Lang.T("Нет подходящего потока с нагрузкой от 2% ядра или Windows отклонила запрос.",
                            "No eligible thread using at least 2% of one core, or Windows declined the change."));return true;
                    }
                    source=cores.First(c=>c.Logical==worker.Prior).Label;
                    for(int i=0;i<baseline.Length;i++)baseline[i]/=duration;
                    sourceBefore=baseline[worker.Prior];
                    samples=0;duration=used=busiest=0;
                    Note("TID "+worker.Tid+"  CPU "+worker.Prior+" → "+Row.Hint+" (logical "+Row.Logical+")");
                }else{
                    After=used/duration;MaxAfter=busiest/duration;sourceAfter=sourceTotal/duration;
                    Note(Details.Replace("\n","  "));
                    double beforeSpread=Spread(baseline,cores,target),afterSpread=Spread(outcome,cores,target)/duration;
                    Note(Row.Kind+" σ "+Pair(beforeSpread,afterSpread));
                    if(afterSpread>=beforeSpread||!Improved(sourceBefore,sourceAfter,targetTotal/duration,MaxBefore,MaxAfter)){
                        Stop(Lang.T("Нет заметной разгрузки за три замера.","No clear improvement over three samples."));return true;
                    }
                }
                return true;
            }catch(Exception){Stop(Lang.T("Ошибка измерения.","Measurement failed."));return true;}
        }
        public void Stop(string reason){
            if(!Running)return;
            final=reason;
            bool changed=Applied,restored=false;
            try{retry=!worker.Restore(out restored);}
            catch(Exception){retry=true;}
            if(retry){Note(State);return;}
            Running=false;
            if(changed)final=(restored?Lang.T("Исходное ядро восстановлено. ","Original preference restored. "):
                Lang.T("Поток завершён или предпочтение уже изменилось. ","Thread ended or preference already changed. "))+reason;
            Note(final);
        }
    }
}

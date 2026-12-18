using System;
using System.IO;
using System.Diagnostics.Eventing.Reader;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Threading;

namespace CpuWatch {
    sealed class Signal {
        public const string Wrist="WRIST",CpuFamily="CPU-GROUP",HeavyFamily="CPU-GROUP-HIGH",DiskFamily="DISK-GROUP";
        public string FamilyCode;
        public string WatchMessage(){
            return Subject+" · "+(FamilyCode==null?"":"["+FamilyCode+"] ")+Note;
        }
        internal static Signal Watch(long time,string message){
            var s=new Signal{Time=time,Source="CPU Watch",Type=Lang.T("Предупреждения","Warnings"),
                Subject=Evidence.Clean(message.Split('·')[0]),Note=message};
            int pos=message.IndexOf(" · [",StringComparison.Ordinal);
            if(pos<0)return s;
            int end=message.IndexOf("] ",pos+4,StringComparison.Ordinal);
            if(end<0)return s;
            string code=message.Substring(pos+4,end-pos-4);
            if(code!=Wrist&&code!=CpuFamily&&code!=HeavyFamily&&code!=DiskFamily)return s;
            s.FamilyCode=code;s.Critical=code==HeavyFamily||code==DiskFamily;
            s.Metric=code==DiskFamily?6:0;s.Type=Lang.T("Нагрузка","Load");s.Note=message.Substring(end+2);
            return s;
        }
        public long Time,Record,Stop,Born;
        public string EventImage;
        public List<Dot> Curve;
        public ActivityReview.Finding Review;
        public int Id,Pid;
        public string Type,Subject,Source,Note;
        public bool Recovery, Critical;
        public Instance Run;
        // A counter observation has an exact creation FILETIME. A PID from a log alone is not a lifetime.
        public Instance MeasuredRun {
            get{
                if(Run!=null)return Run;
                if(Born<=0||Pid<=0||String.IsNullOrEmpty(Subject))return null;
                string name=Subject.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?Subject.Substring(0,Subject.Length-4):Subject;
                return new Instance{Name=name,Pid=Pid,Born=Born,First=Time,Last=Stop};
            }
        }
        public int Metric;
        public string Clock {get{return Frame.Local(Time).ToString("dd MMM HH:mm:ss");}}
        public bool Crash {get{return Type==Lang.T("Службы","Services")||Type==Lang.T("Падения","Crashes");}}
        public string Key {get{return Type+"|"+Subject+(FamilyCode==null?"":"|"+FamilyCode)+(Critical&&Metric==6?"|write":"")+(Type==Lang.T("Система","System")?"|"+Id:"")+(Run==null?"":"|"+Run.Key+"|"+Metric);}}
    }
    sealed class Incident {
        public List<Signal> Items;
        public Signal Latest {get{return Items[0];}}
        internal const int StartLimit=50;
        public int Burst;
        public long PeakTime;
        // Explanations are only needed for the selected group and its report.
        IncidentSummary summary;
        public IncidentSummary Summary {
            get{return summary??(summary=IncidentSummary.Describe(this,restarts));}
        }
        public int Priority;
        public int Factor=1;
        int basePriority,restarts;
        int trigger;
        public string PriorityLabel {
            get{
                if(Factor==0)return AlertRules.Label(0);
                return Lang.T("Приоритет ","Priority ")+Priority+"/5"+(Factor==1?"":" · "+AlertRules.Label(Factor));
            }
        }
        public string PriorityTip(){
            var s=Latest;
            string title=s.Subject+" · "+PriorityLabel+Environment.NewLine;
            if(Factor==0)return title+Lang.T("Правило отключило оповещения. Группа остаётся в истории.","Alerts muted by rule. The group remains in history.");
            string reason;
            if(s.Type==Lang.T("Запуски","Starts")){
                reason=Priority==3?Lang.T("Возможные перезапуски в течение минуты","Possible restarts within a minute")+" — "+restarts+" / "+(3*Factor)
                    :Lang.T("Пик запусков за 5 минут","Peak starts in 5 minutes")+" — "+Burst+" / "+((trigger>0?trigger:StartLimit)*Factor);
            }else if(s.Crash){
                reason=Lang.T("Пик сбоев за 5 минут","Peak failures in 5 minutes")+" — "+Burst+" / "+((trigger>0?trigger:3)*Factor);
            }else return title+(Priority==0?Lang.T("Ниже заданного порога. ","Below the configured threshold. "):"")+(s.Note??s.Type);
            return title+reason+Lang.T(" (факт / порог)"," (observed / threshold)");
        }
        public void ApplyRule(AlertRules rules){
            var s=Latest;
            var kind=AlertRules.Kind(s);
            Factor=rules.Enabled(s)?rules.Factor(AlertRules.Key(s)):0;
            Priority=basePriority;
            if(Factor==0){Priority=-1;return;}
            trigger=kind.HasValue?rules.Limit(kind.Value):0;
            if(s.Crash)Priority=Burst>=trigger*Factor?5:Factor==1?3:0;
            if(s.Type==Lang.T("Запуски","Starts"))
                Priority=restarts>=3*Factor?3:Burst>=trigger*Factor?2:0;
            if(s.Review==null&&s.Curve!=null&&s.Curve.Count>0&&s.Curve.Last().Value-s.Curve[0].Value<rules.GrowthLimit(s.Metric)*Factor)Priority=0;
        }
        public static int Repeats(IEnumerable<Signal> events){
            long last=0;int count=0;
            foreach(var item in events.OrderBy(e=>e.Time)){
                if(last!=0&&item.Time>last&&item.Time-last<=60)count++;
                last=Math.Max(last,item.Stop>0?item.Stop:long.MaxValue);
            }
            return count;
        }
        public Incident(IEnumerable<Signal> signals){
            Items=signals.OrderByDescending(x=>x.Time).ToList();
            int j=0;
            for(int i=0;i<Items.Count;i++){
                while(Items[j].Time-Items[i].Time>=300)j++;
                if(i-j+1>Burst){Burst=i-j+1;PeakTime=Items[j].Time;}
            }
            var e=Latest;
            if(e.Review!=null)Priority=e.Review.Level;
            else if(e.FamilyCode!=null)Priority=e.Critical||e.FamilyCode==Signal.Wrist?4:2;
            else if(e.Crash)Priority=Burst>=3?5:3;
            else if(e.Type==Lang.T("Рост ресурсов","Resource growth"))Priority=4;
            else if(e.Type==Lang.T("Запуски","Starts")){
                restarts=Repeats(Items);
                Priority=restarts>=3?3:Burst>=StartLimit?2:0;
            }else if(e.Type==Lang.T("Нагрузка","Load"))Priority=2;
            else if(e.Type==Lang.T("Зависания","Hangs")||e.Type==Lang.T("Система","System"))Priority=e.Id==7?4:3;
            else Priority=1;
            basePriority=Priority;
        }
    }
    sealed class Evidence {
        public List<Signal> All=new List<Signal>();
        public List<string> Warnings=new List<string>();
        public List<Incident> Groups=new List<Incident>();
        public long From,To;
        public static string Clean(string value){
            if(String.IsNullOrWhiteSpace(value))return Lang.T("Неизвестно","Unknown");
            value=value.Trim().Replace('/','\\');
            int cut=value.LastIndexOf('\\');if(cut>=0)value=value.Substring(cut+1);
            return Regex.Replace(value.Substring(0,Math.Min(112,value.Length)),@"[\p{C}\r\n\t]"," ");
        }
        static string Field(IList<EventProperty> fields,int n){
            return fields.Count<=n?"":Convert.ToString(fields[n].Value,CultureInfo.InvariantCulture);
        }
        static int AsPid(object raw){
            if(raw==null)return 0;
            string s=raw.ToString();int v;
            return s.StartsWith("0x",StringComparison.OrdinalIgnoreCase)?Int32.TryParse(s.Substring(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out v)?v:0:Int32.TryParse(s,out v)?v:0;
        }
        static long ProcessStart(string value,long eventTime){
            long stamp;
            bool parsed=value.StartsWith("0x",StringComparison.OrdinalIgnoreCase)?
                Int64.TryParse(value.Substring(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out stamp):
                Int64.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out stamp);
            const long epoch=116444736000000000L;
            return parsed&&stamp>=epoch&&(stamp-epoch)/10000000<=eventTime?stamp:0;
        }
        public static Signal Parse(int id,string provider,IList<EventProperty> fields,long t,long record){
            var e=new Signal{Id=id,Time=t,Source=provider,Record=record,Subject=Clean(Field(fields,0))};
            if(provider=="Service Control Manager"&&(id==7031||id==7034)){
                int ms;
                e.Type=Lang.T("Службы","Services"); e.Recovery=id==7031&&Field(fields,3)=="1";
                e.Note=e.Recovery&&Int32.TryParse(Field(fields,2),out ms)?Lang.T("Назначен перезапуск через ","Restart scheduled in ")+(ms/1000.0).ToString("0.##")+Lang.T(" с"," s"):Lang.T("Неожиданное завершение службы","Unexpected service exit");
            }else if(id==1000&&provider=="Application Error"){
                e.Type=Lang.T("Падения","Crashes");e.Note=Lang.T("Модуль ","Module ")+Clean(Field(fields,3))+Lang.T(" · код "," · code ")+Clean(Field(fields,6));
                if(fields.Count>8)e.Pid=AsPid(fields[8].Value);
                e.EventImage=Field(fields,10);
            }else if(id==1002&&provider=="Application Hang"){
                e.Type=Lang.T("Зависания","Hangs");e.Note=Lang.T("Приложение перестало отвечать","App stopped responding");
                if(fields.Count>2)e.Pid=AsPid(fields[2].Value);
                if(e.Pid>0)e.Born=ProcessStart(Field(fields,3),t);
                e.EventImage=Field(fields,5);
            }else if(id==1001&&provider=="Windows Error Reporting"){
                e.Type=Lang.T("Отчёты WER","WER reports");string kind=Clean(Field(fields,2));
                e.Subject=Clean(Field(fields,5));if(e.Subject==Lang.T("Неизвестно","Unknown")||!e.Subject.Any(Char.IsLetter))e.Subject=kind;
                e.Note=kind;
            }else{
                e.Type=Lang.T("Система","System");e.Subject=provider;
                if(id==4101&&provider=="Display")e.Note=Lang.T("Видеодрайвер восстановлен","Display driver recovered");
                else if(id==41&&provider=="Microsoft-Windows-Kernel-Power")e.Note=Lang.T("Перезагрузка после нештатного выключения","Reboot after an unexpected shutdown");
                else if((id==17||id==18||id==19||id==20||id==46)&&provider=="Microsoft-Windows-WHEA-Logger")e.Note=Lang.T("Аппаратное событие WHEA","WHEA hardware event");
                else if((id==7||id==51||id==153)&&String.Equals(provider,"disk",StringComparison.OrdinalIgnoreCase)){
                    var address=Regex.Match(Field(fields,0),@"Harddisk\d+(\\DR\d+)?",RegexOptions.IgnoreCase);
                    if(address.Success)e.Subject="disk · "+address.Value;
                    e.Note=id==7?Lang.T("Неверный блок","Bad block"):id==51?Lang.T("Сбой операции подкачки","Paging operation failed"):Lang.T("Повтор операции ввода-вывода","I/O operation retried");
                }
                else if(id==129&&(provider=="storahci"||provider=="stornvme"||provider=="iaStorA"))e.Note=Lang.T("Сброс контроллера накопителя","Storage controller reset");
                else return null;
            }
            return e;
        }
        void ReadChannel(string channel,string clause,CancellationToken token){
            string date=Frame.Epoch.AddSeconds(From).ToString("yyyy-MM-ddTHH:mm:ss.000Z",CultureInfo.InvariantCulture);
            var end=Frame.Epoch.AddSeconds(To+1).ToString("yyyy-MM-ddTHH:mm:ss.000Z",CultureInfo.InvariantCulture);
            var q=new EventLogQuery(channel,PathType.LogName,"*[System[TimeCreated[@SystemTime >= '"+date+"' and @SystemTime < '"+end+"'] and ("+clause+")]]"){ReverseDirection=true};
            try{
                using(var reader=new EventLogReader(q)){
                    reader.BatchSize=128;int count=0;
                    for(;;){
                        token.ThrowIfCancellationRequested();
                        using(var row=reader.ReadEvent()){
                            if(row==null)break;
                            if(++count>100000){Warnings.Add(channel+Lang.T(" · показаны последние 100 000 событий"," · showing the latest 100,000 events"));break;}
                            if(!row.TimeCreated.HasValue)continue;
                            var time=Frame.Unix(row.TimeCreated.Value);
                            if(time>To||time<From)continue;
                            var signal=Parse(row.Id,row.ProviderName,row.Properties,time,row.RecordId??0);
                            if(signal!=null)All.Add(signal);
                        }
                    }
                }
            }catch(EventLogException){Warnings.Add(channel+Lang.T(" · журнал недоступен"," · log unavailable"));}
             catch(UnauthorizedAccessException){Warnings.Add(channel+Lang.T(" · ограничен доступ"," · limited access"));}
        }
        void Local(string folder){
            foreach(var file in new[]{"events.log","events.log.previous"}){
                var path=Path.Combine(folder,file);
                if(!File.Exists(path))continue;
                using(var input=new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete),Encoding.UTF8)){
                    string line;
                    while((line=input.ReadLine())!=null){
                        DateTime dt;
                        if(line.Length<20||!DateTime.TryParseExact(line.Substring(0,19),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out dt))continue;
                        long t=Frame.Unix(dt);if(t<From||t>To)continue;
                        var match=Regex.Match(line,@"(?:Длительная нагрузка|Sustained load|Carga sostenida) · (.*?)  PID (\d+)");
                        int pid;
                        if(match.Success&&Int32.TryParse(match.Groups[2].Value,out pid))All.Add(new Signal{Time=t,Pid=pid,Source="CPU Watch",Type=Lang.T("Нагрузка","Load"),Subject=Clean(match.Groups[1].Value),Note=Lang.T("Длительная нагрузка CPU","Sustained CPU load")});
                        if(line.Contains("   [WATCH] "))All.Add(Signal.Watch(t,line.Substring(line.IndexOf("[WATCH] ")+8)));
                    }
                }
            }
        }
        public static long GrowthLimit(int metric){return AlertRules.Limits[(int)AlertRules.GrowthKind(metric)][0]*(metric==9?1L:1024L);}
        public static Signal Growth(Instance p,int metric,List<Dot> series,int factor=1,long limit=0){
            // Examine the contiguous tail only. Never join samples across sleep or PID reuse.
            int start=0;
            for(int i=0;i<series.Count;i++)if(series[i].Value<0)start=i+1;else if(i>0&&series[i].Time-series[i-1].Time>25)start=i;
            if(series.Count-start<12)return null;
            var a=series[start];var b=series.Last();
            long delta=b.Value-a.Value;
            if(b.Time-a.Time<110||factor==0||delta<(limit>0?limit:GrowthLimit(metric))*factor)return null;
            int up=0,down=0;
            for(int i=start+1;i<series.Count;i++){if(series[i].Value>series[i-1].Value)up++;if(series[i].Value<series[i-1].Value)down++;}
            if(up<6)return null;
            if(metric==9){
                if(!new HandleTrend(series).Growing)return null;
            }else if(down>up/3)return null;
            return new Signal{Curve=series.Skip(start).ToList(),Subject=p.Name,Source="CPU Watch",Time=b.Time,Pid=p.Pid,Run=p,Metric=metric,Type=Lang.T("Рост ресурсов","Resource growth"),
                Note=Style.Titles[metric]+"   "+Style.Format(a.Value,metric)+" → "+Style.Format(b.Value,metric)+"   (+"+Style.Format(delta,metric)+Lang.T(") за ",") over ")+(b.Time-a.Time)/60+Lang.T(" мин "," min ")+(b.Time-a.Time)%60+Lang.T(" с"," s")};
        }
        void Scan(Archive archive,CancellationToken token,AlertRules rules){
            if(archive==null){Warnings.Add(Lang.T("Нет доступа к истории","History access denied"));return;}
            var captured=archive.Events(From,To).Where(p=>p.First>0).ToList();
            var review=new ActivityReview(From,To,token);
            var runs=archive.List(From,To,review);
            var matches=RunMatch.Link(captured,runs);
            try{review.Analyze(archive,runs,this,matches);}
            catch(OperationCanceledException){throw;}
            catch(Exception){Warnings.Add(Lang.T("Анализ циклов и перезапусков недоступен","Cycle and restart analysis unavailable"));}
            var observed=new HashSet<string>(matches.Values.Select(p=>p.Key));
            var lastTick=archive.Plot(Math.Max(From,To-300),To,0,null).LastOrDefault().Time;
            foreach(var p in runs){
                if(p.Born<116444736000000000L)continue;
                long started=(p.Born-116444736000000000L)/10000000;
                if(started<From||started>To||observed.Contains(p.Key))continue;
                All.Add(new Signal{Subject=Clean(p.Name)+".exe",Time=started,Pid=p.Pid,Born=p.Born,Source="CPU Watch",Type=Lang.T("Запуски","Starts"),
                    Stop=p.Last<lastTick-5?p.Last:0,
                    Note=Lang.T("Последний замер этого экземпляра ","Instance last sampled ")+Frame.Local(p.Last).ToString("dd MMM HH:mm:ss")});
            }
            foreach(var p in captured){
                Instance observedRun;matches.TryGetValue(p,out observedRun);
                All.Add(new Signal{Subject=Clean(p.Name),Time=p.First/1000,Stop=p.Last/1000,Pid=p.Pid,Born=observedRun==null?0:observedRun.Born,Source="ProcessStartTrace",Type=Lang.T("Запуски","Starts"),
                    Note=p.Last>=p.First?Lang.T("Время жизни ","Lifetime ")+((p.Last-p.First)/1000.0).ToString("0.###")+Lang.T(" с"," s"):Lang.T("Запуск · завершение не записано","Start · no recorded exit")});
            }
            long left=Math.Max(From,To-3600);
            var samples=archive.Plot(left,To,9,null);
            if(samples.Count<12)return;
            var first=archive.At(samples.First().Time);
            var last=archive.At(samples.Last().Time);
            if(first==null||last==null)return;
            var baseline=first.Rows.GroupBy(p=>p.Key).ToDictionary(g=>g.Key,g=>g.First());
            // A new process may already have a sustained rise before the next hourly boundary.
            var origin=baseline;
            long handles=rules.GrowthLimit(9),ram=rules.GrowthLimit(8),vram=rules.GrowthLimit(3);
            foreach(int minutes in new[]{40,20,10,5,2}){
                token.ThrowIfCancellationRequested();
                var newer=samples.LastOrDefault(x=>x.Time<=last.T-minutes*60);
                if(newer.Time<=first.T||!last.Rows.Any(p=>!origin.ContainsKey(p.Key)&&(p.V[9]>=handles||p.V[8]>=ram||p.V[3]>=vram)))continue;
                var shortFrame=archive.At(newer.Time);
                if(shortFrame!=null)foreach(var entry in shortFrame.Rows)if(!origin.ContainsKey(entry.Key))origin[entry.Key]=entry;
            }
            foreach(int m in new[]{9,8,3}){
                long limit=rules.GrowthLimit(m);
                var candidates=last.Rows.Where(p=>origin.ContainsKey(p.Key)&&origin[p.Key].V[m]>=0&&p.V[m]-origin[p.Key].V[m]>=limit)
                    .OrderByDescending(p=>p.V[m]-origin[p.Key].V[m]).ToList();
                if(candidates.Count>12)Warnings.Add(Style.Titles[m]+Lang.T(" · проверены 12 наибольших приростов"," · checked the 12 largest increases"));
                foreach(var item in candidates.Take(12)){
                    token.ThrowIfCancellationRequested();
                    var signal=Growth(item,m,archive.Plot(left,To,m,item),1,limit);
                    if(signal!=null)All.Add(signal);
                }
            }
        }
        public void Group(){
            Groups=All.GroupBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).Select(g=>new Incident(g)).OrderByDescending(x=>x.Priority).ThenByDescending(x=>x.Burst).ThenByDescending(x=>x.Latest.Time).ToList();
        }
        public static Evidence Windows(long from,long to,CancellationToken token){
            var d=new Evidence{From=from,To=to};
            d.ReadChannel("System","EventID=7031 or EventID=7034 or EventID=4101 or EventID=41 or EventID=17 or EventID=18 or EventID=19 or EventID=20 or EventID=46 or EventID=7 or EventID=51 or EventID=153 or EventID=129",token);
            d.ReadChannel("Application","EventID=1000 or EventID=1001 or EventID=1002",token);
            return d;
        }
        public static Evidence Load(string folder,Archive archive,int days,CancellationToken token){
            long now=Frame.Unix(DateTime.UtcNow);
            var d=Windows(now-days*86400+1,now,token);
            try{d.Local(folder);}catch(Exception){d.Warnings.Add(Lang.T("Журнал CPU Watch недоступен","CPU Watch log unavailable"));}
            try{d.Scan(archive,token,new AlertRules(folder));}catch(OperationCanceledException){throw;}catch(Exception){d.Warnings.Add(Lang.T("История замеров недоступна","Sample history unavailable"));}
            d.Group();return d;
        }
    }
}

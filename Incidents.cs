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
        public long Time,Record,Stop;
        public List<Dot> Curve;
        public int Id,Pid;
        public string Type,Subject,Source,Note;
        public bool Recovery;
        public Instance Run;
        public int Metric;
        public string Clock {get{return Frame.Local(Time).ToString("dd MMM HH:mm:ss");}}
        public bool Crash {get{return Type==Lang.T("Службы","Services")||Type==Lang.T("Падения","Crashes");}}
        public string Key {get{return Type+"|"+Subject+(Type==Lang.T("Система","System")?"|"+Id:"")+(Run==null?"":"|"+Run.Key+"|"+Metric);}}
    }
    sealed class Incident {
        public List<Signal> Items;
        public Signal Latest {get{return Items[0];}}
        public int Burst;
        public long PeakTime;
        public string Verdict,Advice;
        public int Priority;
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
            if(e.Crash){
                Priority=Burst>=3?5:3;
                Verdict=(Burst>=3?Lang.T("Повторяющиеся сбои","Recurring failures"):Lang.T("Аварийные завершения","Unexpected exits"))+" · "+Items.Count.ToString("N0",CultureInfo.CurrentCulture)+Lang.T(" за период. Максимум за 5 минут — "," in range. Peak in 5 minutes — ")+Burst+".";
                if(e.Type==Lang.T("Службы","Services")){
                    int plans=Items.Count(x=>x.Recovery);
                    Verdict+=Lang.T(" Назначено перезапусков — "," Scheduled restarts — ")+plans.ToString("N0",CultureInfo.CurrentCulture)+".";
                    Advice=Lang.T("Сверьте код ошибки и версию службы с событиями рядом. Назначение перезапуска не подтверждает, что служба запустилась.","Compare the error code and service version with nearby events. A scheduled restart does not prove the service started.");
                }else Advice=Lang.T("Сопоставьте повторяющийся модуль и код исключения с обновлениями программы. Модуль в отчёте не обязательно причина сбоя.","Check whether the same module and exception code recur after an update. The reported module may be unrelated to the cause.");
            }else if(e.Type==Lang.T("Рост ресурсов","Resource growth")){
                Priority=4;Verdict=e.Note;Advice=Lang.T("Проверьте, спадает ли значение в простое. Устойчивый рост в одном запуске — повод проверить утечку, но не доказательство.","Check whether usage drops at idle. Steady growth during a single run warrants checking for leaks. It does not prove a leak.");
            }else if(e.Type==Lang.T("Запуски","Starts")){
                int repeats=Repeats(Items);
                Priority=repeats>=3?3:Burst>=5?2:0;Verdict=Lang.T("Запусков — ","Starts — ")+Items.Count+Lang.T(". За 5 минут — до ",". Peak in 5 minutes — ")+Burst+Lang.T(". Возможных перезапусков в течение минуты — ",". Possible restarts within a minute — ")+repeats+".";
                Advice=Lang.T("У браузеров и других многопроцессных программ может быть много штатных запусков. Проверьте завершения и аварии рядом.","Browsers and other multi-process apps may start many processes normally. Check for nearby exits and crashes.");
            }else if(e.Type==Lang.T("Нагрузка","Load")){
                Priority=2;Verdict=Lang.T("CPU Watch зафиксировал длительную нагрузку. Эпизодов — ","CPU Watch recorded sustained load. Episodes — ")+Items.Count+".";
                Advice=Lang.T("Проверьте соседние замеры и фоновые задачи.","Check nearby samples and background tasks.");
            }else if(e.Type==Lang.T("Отчёты WER","WER reports")){
                Priority=1;Verdict=Lang.T("Отчётов Windows — ","Windows reports — ")+Items.Count+Lang.T(". Они не суммируются с падениями.",". Counted separately from crashes.");
                Advice=Lang.T("Сравните тип отчёта и время с зависаниями и аварийными завершениями.","Compare report types and times with hangs and unexpected exits.");
            }else if(e.Type==Lang.T("Зависания","Hangs")||e.Type==Lang.T("Система","System")){
                Priority=e.Id==7?4:3;Verdict=e.Note+" · "+Items.Count+Lang.T(" за период."," in range.");
                Advice=e.Id==7?Lang.T("Номер диска в журнале относится к моменту события и может измениться при переподключении. Сначала определите носитель.","Disk numbers can change after reconnecting. Identify which drive had this number at the time of the event."):Lang.T("Сверьте отметку времени с графиком и соседними событиями. Журнал может получить запись позже самого сбоя.","Compare the timestamp with the graph and nearby events. Log entries can appear after the failure.");
            }else{
                Priority=e.Type==Lang.T("Метки","Markers")?4:1;Verdict=e.Note;
                Advice=Lang.T("Проверьте нагрузку до и после отметки. Совпадение по времени не устанавливает причину.","Compare load before and after the marker. Timing alone does not establish cause.");
            }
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
            return s.StartsWith("0x")?Int32.TryParse(s.Substring(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out v)?v:0:Int32.TryParse(s,out v)?v:0;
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
            }else if(id==1002&&provider=="Application Hang"){
                e.Type=Lang.T("Зависания","Hangs");e.Note=Lang.T("Приложение перестало отвечать","App stopped responding");
                if(fields.Count>2)e.Pid=AsPid(fields[2].Value);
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
            var q=new EventLogQuery(channel,PathType.LogName,"*[System[TimeCreated[@SystemTime >= '"+date+"'] and ("+clause+")]]"){ReverseDirection=true};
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
                        var match=Regex.Match(line,@"(?:Длительная нагрузка|Sustained load) · (.*?)  PID (\d+)");
                        int pid;
                        if(match.Success&&Int32.TryParse(match.Groups[2].Value,out pid))All.Add(new Signal{Time=t,Pid=pid,Source="CPU Watch",Type=Lang.T("Нагрузка","Load"),Subject=Clean(match.Groups[1].Value),Note=Lang.T("Порог CPU превышен 5 минут","CPU threshold exceeded for 5 minutes")});
                        if(line.Contains("   [WATCH] "))All.Add(new Signal{Time=t,Source="CPU Watch",Type=Lang.T("Предупреждения","Warnings"),Subject=Clean(line.Substring(line.IndexOf("[WATCH] ")+8).Split('·')[0]),Note=line.Substring(line.IndexOf("[WATCH] ")+8)});
                        if(line.Contains("   [MARK]"))All.Add(new Signal{Time=t,Source="CPU Watch",Type=Lang.T("Метки","Markers"),Subject=Lang.T("Был фриз","Mark freeze"),Note=Lang.T("Ручная отметка зависания","Manual freeze marker")});
                    }
                }
            }
        }
        public static Signal Growth(Instance p,int metric,List<Dot> series){
            // Examine the contiguous tail only. Never join samples across sleep or PID reuse.
            int start=0;
            for(int i=0;i<series.Count;i++)if(series[i].Value<0)start=i+1;else if(i>0&&series[i].Time-series[i-1].Time>25)start=i;
            if(series.Count-start<12)return null;
            var a=series[start];var b=series.Last();
            long delta=b.Value-a.Value;
            if(b.Time-a.Time<110||delta<(metric==9?200:131072))return null;
            int up=0,down=0;
            for(int i=start+1;i<series.Count;i++){if(series[i].Value>series[i-1].Value)up++;if(series[i].Value<series[i-1].Value)down++;}
            if(up<6||down>up/3)return null;
            return new Signal{Curve=series.Skip(start).ToList(),Subject=p.Name,Source="CPU Watch",Time=b.Time,Pid=p.Pid,Run=p,Metric=metric,Type=Lang.T("Рост ресурсов","Resource growth"),
                Note=Style.Titles[metric]+"   "+Style.Format(a.Value,metric)+" → "+Style.Format(b.Value,metric)+"   (+"+Style.Format(delta,metric)+Lang.T(") за ",") over ")+(b.Time-a.Time)/60+Lang.T(" мин "," min ")+(b.Time-a.Time)%60+Lang.T(" с"," s")};
        }
        void Scan(Archive archive,CancellationToken token){
            if(archive==null){Warnings.Add(Lang.T("Нет доступа к истории","History access denied"));return;}
            var captured=archive.Events(From,To).Where(p=>p.First>0).ToLookup(p=>p.Pid);
            var runs=archive.List(From,To);
            var lastTick=archive.Plot(Math.Max(From,To-300),To,0,null).LastOrDefault().Time;
            foreach(var p in runs){
                if(p.Born<116444736000000000L)continue;
                long started=(p.Born-116444736000000000L)/10000000;
                if(started<From||started>To||captured[p.Pid].Any(x=>Math.Abs(x.First/1000-started)<=2))continue;
                All.Add(new Signal{Subject=Clean(p.Name)+".exe",Time=started,Pid=p.Pid,Source="CPU Watch",Type=Lang.T("Запуски","Starts"),
                    Stop=p.Last<lastTick-5?p.Last:0,
                    Note=Lang.T("По счётчикам · последний замер ","Counters · last sample ")+Frame.Local(p.Last).ToString("dd MMM HH:mm:ss")});
            }
            foreach(var p in captured.SelectMany(g=>g)){
                All.Add(new Signal{Subject=Clean(p.Name),Time=p.First/1000,Stop=p.Last/1000,Pid=p.Pid,Source="ProcessStartTrace",Type=Lang.T("Запуски","Starts"),
                    Note=p.Last>=p.First?Lang.T("Время жизни ","Lifetime ")+((p.Last-p.First)/1000.0).ToString("0.###")+Lang.T(" с"," s"):Lang.T("Запуск · завершение не записано","Start · no recorded exit")});
            }
            long left=Math.Max(From,To-3600);
            var samples=archive.Plot(left,To,9,null);
            if(samples.Count<12)return;
            var first=archive.At(samples.First().Time);
            var last=archive.At(samples.Last().Time);
            if(first==null||last==null)return;
            var baseline=first.Rows.GroupBy(p=>p.Key).ToDictionary(g=>g.Key,g=>g.First());
            foreach(int m in new[]{9,8,3}){
                var candidates=last.Rows.Where(p=>baseline.ContainsKey(p.Key)&&baseline[p.Key].V[m]>=0&&p.V[m]-baseline[p.Key].V[m]>=(m==9?200:131072))
                    .OrderByDescending(p=>p.V[m]-baseline[p.Key].V[m]).ToList();
                if(candidates.Count>12)Warnings.Add(Style.Titles[m]+Lang.T(" · проверены 12 наибольших приростов"," · checked the 12 largest increases"));
                foreach(var item in candidates.Take(12)){
                    token.ThrowIfCancellationRequested();
                    var signal=Growth(item,m,archive.Plot(left,To,m,item));
                    if(signal!=null)All.Add(signal);
                }
            }
        }
        public void Group(){
            Groups=All.GroupBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).Select(g=>new Incident(g)).OrderByDescending(x=>x.Priority).ThenByDescending(x=>x.Burst).ThenByDescending(x=>x.Latest.Time).ToList();
        }
        public static Evidence Load(string folder,Archive archive,int days,CancellationToken token){
            var d=new Evidence{To=Frame.Unix(DateTime.UtcNow)};d.From=d.To-days*86400+1;
            d.ReadChannel("System","EventID=7031 or EventID=7034 or EventID=4101 or EventID=41 or EventID=17 or EventID=18 or EventID=19 or EventID=20 or EventID=46 or EventID=7 or EventID=51 or EventID=153 or EventID=129",token);
            d.ReadChannel("Application","EventID=1000 or EventID=1001 or EventID=1002",token);
            try{d.Local(folder);}catch(Exception){d.Warnings.Add(Lang.T("Журнал CPU Watch недоступен","CPU Watch log unavailable"));}
            try{d.Scan(archive,token);}catch(OperationCanceledException){throw;}catch(Exception){d.Warnings.Add(Lang.T("История замеров недоступна","Sample history unavailable"));}
            d.Group();return d;
        }
    }
}

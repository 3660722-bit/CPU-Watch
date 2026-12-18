using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace CpuWatch {
    // Windows ships the SQLite runtime. No external service or managed native package.
    sealed class Db : IDisposable {
        const string D="winsqlite3.dll";
        IntPtr db;
        [DllImport(D,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern int sqlite3_open16(string path,out IntPtr handle);
        [DllImport(D)]static extern int sqlite3_close(IntPtr db);
        [DllImport(D)]static extern IntPtr sqlite3_errmsg16(IntPtr db);
        [DllImport(D,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern int sqlite3_prepare16_v2(IntPtr db,string sql,int n,out IntPtr stmt,IntPtr end);
        [DllImport(D)]static extern int sqlite3_busy_timeout(IntPtr db,int ms);
        [DllImport(D)]static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(D)]static extern int sqlite3_step(IntPtr stmt);
        [DllImport(D)]static extern int sqlite3_bind_blob(IntPtr stmt,int n,byte[] data,int length,IntPtr destructor);
        [DllImport(D,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern int sqlite3_bind_text16(IntPtr stmt,int n,string data,int length,IntPtr destructor);
        [DllImport(D)]static extern long sqlite3_column_int64(IntPtr stmt,int i);
        [DllImport(D)]static extern IntPtr sqlite3_column_text16(IntPtr stmt,int i);
        [DllImport(D)]static extern IntPtr sqlite3_column_blob(IntPtr stmt,int i);
        [DllImport(D)]static extern int sqlite3_column_bytes(IntPtr stmt,int i);
        public static long N(IntPtr s,int i){return sqlite3_column_int64(s,i);}
        public static string S(IntPtr s,int i){return Marshal.PtrToStringUni(sqlite3_column_text16(s,i));}
        public static byte[] Bytes(IntPtr s,int i){var b=new byte[sqlite3_column_bytes(s,i)];if(b.Length>0)Marshal.Copy(sqlite3_column_blob(s,i),b,0,b.Length);return b;}
        void Check(int rc){if(rc!=0)throw new IOException("SQLite "+rc+" · "+Marshal.PtrToStringUni(sqlite3_errmsg16(db)));}
        public Db(string path){
            int rc=sqlite3_open16(path,out db);
            try{Check(rc);Check(sqlite3_busy_timeout(db,3000));}catch{Dispose();throw;}
        }
        public void Run(string sql,Action<IntPtr> row=null,byte[] data=null,string name=null){
            IntPtr stmt; Check(sqlite3_prepare16_v2(db,sql,-1,out stmt,IntPtr.Zero));
            try{
                if(data!=null)Check(sqlite3_bind_blob(stmt,1,data,data.Length,new IntPtr(-1)));
                if(name!=null)Check(sqlite3_bind_text16(stmt,2,name,-1,new IntPtr(-1)));
                int rc;while((rc=sqlite3_step(stmt))==100)if(row!=null)row(stmt);
                if(rc!=101)Check(rc);
            }finally{sqlite3_finalize(stmt);}
        }
        public void Dispose(){if(db!=IntPtr.Zero){sqlite3_close(db);db=IntPtr.Zero;}}
    }
    struct Dot {
        public long Time,Value;
        public Dot(long t,long v){Time=t;Value=v;}
    }
    sealed class Archive {
        public const long Life=30*86400;
        readonly string file;
        long lastClean=-1;
        readonly string root;
        long retryAt;
        volatile bool initialized;
        public Archive(string folder,bool lazy=false){
            root=folder;file=Path.Combine(folder,"history.db");
            if(!lazy)Open();
        }
        void Open(){
            Directory.CreateDirectory(root);
            Initialize();
            initialized=true;
        }
        static readonly string[] Fields={"cpu","gpu","ram","vram","shared","rd","wr","threads","priv","handles"};
        void Initialize(){
            using(var db=new Db(file)){
                db.Run("PRAGMA journal_mode=WAL");
                db.Run("CREATE TABLE IF NOT EXISTS ticks(t INTEGER PRIMARY KEY,cpu,gpu,ram,vram,shared,rd,wr,threads,priv,handles,raw BLOB)");
                db.Run("CREATE TABLE IF NOT EXISTS core_samples(t INTEGER PRIMARY KEY,ms INTEGER,layout INTEGER,loads BLOB)");
                db.Run("CREATE TABLE IF NOT EXISTS series(h INTEGER,p INTEGER,b INTEGER,name TEXT,lo INTEGER,hi INTEGER,data BLOB,cs,cn,cm,gs,gn,gm,rm,vm,PRIMARY KEY(h,p,b)) WITHOUT ROWID");
                db.Run("CREATE INDEX IF NOT EXISTS byprocess ON series(p,b,h)");
                db.Run("CREATE TABLE IF NOT EXISTS events(t INTEGER,p INTEGER,name TEXT,start INTEGER)");
                db.Run("CREATE INDEX IF NOT EXISTS bytime ON events(t)");
                db.Run("CREATE TABLE IF NOT EXISTS parents(p INTEGER,b INTEGER,pp INTEGER,pb INTEGER,name TEXT,first INTEGER,seen INTEGER,PRIMARY KEY(p,b)) WITHOUT ROWID");
                db.Run("CREATE INDEX IF NOT EXISTS parents_seen ON parents(seen)");
            }
        }
        static byte[] Pack(Action<BinaryWriter> write){
            using(var buffer=new MemoryStream()){
                using(var stream=new DeflateStream(buffer,CompressionLevel.Fastest,true))
                using(var w=new BinaryWriter(stream))write(w);
                return buffer.ToArray();
            }
        }
        static void Unpack(byte[] bytes,Action<BinaryReader> read){
            using(var buffer=new MemoryStream(bytes))
            using(var stream=new DeflateStream(buffer,CompressionMode.Decompress))
            using(var reader=new BinaryReader(stream))read(reader);
        }
        static void Put(BinaryWriter w,long value){
            ulong x=unchecked((ulong)((value<<1)^(value>>63)));
            while(x>=128){w.Write((byte)(x|128));x>>=7;}w.Write((byte)x);
        }
        static long Get(BinaryReader r){
            ulong x=0;
            for(int k=0;k<64;k+=7){byte next=r.ReadByte();x|=((ulong)(next&127))<<k;if(next<128)return (long)(x>>1)^-(long)(x&1);}
            throw new InvalidDataException();
        }
        static byte[] Raw(Frame f){
            return Pack(w=>{w.Write(f.Rows.Count);foreach(var p in f.Rows){
                w.Write(p.Pid);w.Write(p.Born);w.Write(p.Name);foreach(long v in p.V)Put(w,v);
            }});
        }
        static void Each(byte[] bytes,long time,Action<Entry> action,Instance only=null,string filterName=null){
            Unpack(bytes,r=>{
                int count=r.ReadInt32();
                for(int i=0;i<count;i++){
                    int pid=r.ReadInt32();long born=r.ReadInt64();string name=r.ReadString();
                    bool keep=(only==null||only.Pid==pid&&only.Born==born&&(String.IsNullOrEmpty(only.Name)||String.Equals(only.Name,name,StringComparison.OrdinalIgnoreCase)))&&(filterName==null||String.Equals(name,filterName,StringComparison.OrdinalIgnoreCase));
                    var item=keep?new Entry{Name=name,Pid=pid,Born=born,First=time,Last=time}:null;
                    for(int j=0;j<Fields.Length;j++){long value=Get(r);if(keep)item.V[j]=value;}
                    if(keep)action(item);
                }
            });
        }
        // Encode each lifetime as rows arrive instead of retaining up to 1,800
        // Entry objects per process until the hour closes. Same on-disk format.
        sealed class HourBlock {
            readonly MemoryStream data=new MemoryStream();
            readonly BinaryWriter writer;
            readonly long[] prev=new long[Fields.Length];
            internal readonly Instance Stats;
            long last;
            int count;
            public HourBlock(Instance p,long hour){
                Stats=new Instance{Pid=p.Pid,Born=p.Born,Name=p.Name};
                writer=new BinaryWriter(data);last=hour;
            }
            public void Append(long t,long[] v){
                if(count>0&&t<=last)return;
                Put(writer,t-last);last=t;count++;
                int mask=0;
                for(int j=0;j<Fields.Length;j++)if(prev[j]!=v[j])mask|=1<<j;
                Put(writer,mask);
                for(int j=0;j<Fields.Length;j++)if((mask&(1<<j))!=0){
                    Put(writer,v[j]-prev[j]);prev[j]=v[j];
                }
                Stats.Include(t,v);
            }
            public byte[] Finish(){
                return Pack(w=>{w.Write(count);w.Write(data.GetBuffer(),0,(int)data.Length);});
            }
            public HourBlock Merge(long hour,byte[] existing){
                // Clock rollback is rare. Reconstruct only this lifetime.
                var rows=new SortedDictionary<long,long[]>();
                Decode(Finish(),hour,hour+3599,(t,v)=>rows[t]=(long[])v.Clone());
                Decode(existing,hour,hour+3599,(t,v)=>rows[t]=(long[])v.Clone());
                var combined=new HourBlock(Stats,hour);
                foreach(var row in rows)combined.Append(row.Key,row.Value);
                return combined;
            }
        }
        static void Decode(byte[] data,long hour,long end,Action<long,long[]> add){
            Unpack(data,r=>{
                var values=new long[Fields.Length];int n=r.ReadInt32();long t=hour;
                for(int i=0;i<n;i++){
                    t+=Get(r);if(t>end)break;
                    long mask=Get(r);
                    for(int j=0;j<Fields.Length;j++)if((mask&(1<<j))!=0)values[j]+=Get(r);
                    add(t,values);
                }
            });
        }
        // Commit each tick immediately. Transpose finished hours for fast per-process queries.
        void Compact(Db db,long h){
            db.Run("BEGIN IMMEDIATE");
            try{
                var blocks=new Dictionary<string,HourBlock>();
                string where="t>="+h+" AND t<"+(h+3600)+" AND raw IS NOT NULL";
                db.Run("SELECT t,raw FROM ticks WHERE "+where+" ORDER BY t",s=>{
                    Each(Db.Bytes(s,1),Db.N(s,0),p=>{
                        HourBlock block;
                        if(!blocks.TryGetValue(p.Key,out block))blocks[p.Key]=block=new HourBlock(p,h);
                        block.Append(p.First,p.V);
                    });
                });
                db.Run("SELECT p,b,data FROM series WHERE h="+h,s=>{
                    string key=Db.N(s,0)+"/"+Db.N(s,1);
                    HourBlock block;
                    if(blocks.TryGetValue(key,out block))blocks[key]=block.Merge(h,Db.Bytes(s,2));
                });
                foreach(var block in blocks.Values){
                    var stats=block.Stats;
                    string numbers=String.Join(",",new long[]{stats.CpuSum,stats.CpuN,stats.CpuMax,stats.GpuSum,stats.GpuN,stats.GpuMax,stats.RamMax,stats.VramMax});
                    db.Run("INSERT OR REPLACE INTO series VALUES("+h+","+stats.Pid+","+stats.Born+",?2,"+stats.First+","+stats.Last+",?1,"+numbers+")",null,block.Finish(),stats.Name);
                }
                db.Run("UPDATE ticks SET raw=NULL WHERE "+where);
                db.Run("COMMIT");
            }catch{db.Run("ROLLBACK");throw;}
        }
        public void Save(Frame frame){
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            if(!initialized&&now<retryAt)throw new IOException(Lang.T("Повторное открытие истории отложено","History retry pending"));
            try{
                if(!initialized)Open();
                SaveTick(frame,now);
            }catch(IOException){
                initialized=false;
                retryAt=now+30*System.Diagnostics.Stopwatch.Frequency;
                throw;
            }
        }
        // One record per lifetime, independent of the original compressed sample format.
        // The writer only touches new lifetimes and refreshes retention once per hour.
        Dictionary<string,Creator> creators;
        long linkHour=-1;
        // Separate layouts if a CPU or BIOS change renumbers cores or changes SMT.
        static long Layout(CoreInfo[] cores){
            unchecked{
                long hash=17;
                foreach(var core in cores){
                    hash=hash*31+core.Package;hash=hash*31+core.Number;
                    hash=hash*31+core.Logical;hash=hash*31+(core.Kind=="P"?1:core.Kind=="E"?2:0);
                    foreach(var thread in core.Threads){
                        foreach(char c in thread)hash=hash*31+c;
                        hash=hash*31-1;
                    }
                }
                return hash;
            }
        }
        static void SaveCores(Db db,Frame f){
            var cores=f.Cores;
            if(cores==null||cores.Length==0||!cores.Any(c=>c.Kind=="P"))return;
            int ms=(int)Math.Round(cores[0].Seconds*1000);
            if(ms<1000||ms>22000)return;
            var data=new byte[cores.Length*2];
            for(int i=0;i<cores.Length;i++){
                double load=cores[i].Load;
                if(!(load>=0&&load<=100))return;
                int n=(int)Math.Round(load*100);
                data[2*i]=(byte)n;data[2*i+1]=(byte)(n>>8);
            }
            db.Run("INSERT OR IGNORE INTO core_samples VALUES("+f.T+","+ms+","+Layout(cores)+",?1)",null,data);
        }
        internal double CoreMeans(long from,long to,CoreInfo[] cores){
            if(cores.Length==0)return 0;
            var totals=new long[cores.Length];long span=0;
            using(var db=new Db(file)){
                db.Run("SELECT t,ms,loads FROM core_samples WHERE t>"+from+" AND t<="+to+" AND layout="+Layout(cores),s=>{
                    var data=Db.Bytes(s,2);
                    long ms=Math.Min(Db.N(s,1),(Db.N(s,0)-from)*1000);
                    if(ms<=0||ms>22000||data.Length!=totals.Length*2)return;
                    for(int i=0;i<totals.Length;i++)totals[i]+=ms*(data[2*i]+256*data[2*i+1]);
                    span+=ms;
                });
            }
            if(span<60000)return 0;
            for(int i=0;i<cores.Length;i++)cores[i].RecentMean=totals[i]/(100.0*span);
            foreach(var group in cores.GroupBy(c=>new {c.Package,c.Kind})){
                double mean=group.Average(c=>c.RecentMean);
                foreach(var c in group)c.ClassMean=mean;
            }
            return span/1000.0;
        }
        static void ReadParents(Db db,long from,long to,IEnumerable<Instance> rows){
            var byKey=rows.Where(p=>p.Born>0).ToDictionary(p=>p.Key);
            if(byKey.Count==0)return;
            db.Run("SELECT p,b,pp,pb,name FROM parents WHERE seen>="+(from/3600*3600)+" AND first<="+to,s=>{
                Instance p;
                if(byKey.TryGetValue(Db.N(s,0)+"/"+Db.N(s,1),out p)){
                    p.Parent=new Creator{Pid=(int)Db.N(s,2),Born=Db.N(s,3),Name=Db.S(s,4)};
                }
            });
        }
        void WriteFrame(Db db,Frame frame,long h){
            bool rollover=linkHour!=h;
            var next=new Dictionary<string,Creator>();
            if(creators==null){
                // On restart, keep verified names for processes whose parent already exited.
                var missing=frame.Rows.Where(p=>p.Parent!=null&&p.Parent.Born==0).ToArray();
                ReadParents(db,frame.T-Life,frame.T,missing);
            }
            db.Run("BEGIN IMMEDIATE");
            try{
                db.Run("INSERT OR IGNORE INTO ticks VALUES("+frame.T+","+String.Join(",",frame.V)+",?1)",null,Raw(frame));
                SaveCores(db,frame);
                foreach(var p in frame.Rows){
                    if(p.Parent==null||p.Born<=0)continue;
                    string key=p.Key;
                    Creator old;
                    if(creators!=null&&creators.TryGetValue(key,out old)&&old.Pid==p.Parent.Pid&&
                       (old.Born>0||p.Parent.Born==0)){
                        p.Parent=old;
                        next[key]=old;
                        if(!rollover)continue;
                    }
                    var link=p.Parent;
                    next[key]=link;
                    string id="p="+p.Pid+" AND b="+p.Born;
                    db.Run("INSERT OR REPLACE INTO parents VALUES("+p.Pid+","+p.Born+","+link.Pid+","+link.Born+",?2,"+
                        "coalesce((SELECT min(first,"+frame.T+") FROM parents WHERE "+id+"),"+frame.T+"),"+
                        "coalesce((SELECT max(seen,"+h+") FROM parents WHERE "+id+"),"+h+"))",null,null,link.Name??"");
                }
                db.Run("COMMIT");
                creators=next;linkHour=h;
            }catch{db.Run("ROLLBACK");throw;}
        }
        void SaveTick(Frame frame,long now){
            using(var db=new Db(file)){
                db.Run("PRAGMA synchronous=NORMAL");
                long h=frame.T/3600*3600;
                WriteFrame(db,frame,h);
                if(lastClean!=h&&now>=retryAt){
                    try{
                    long cut=frame.T-Life;
                    db.Run("DELETE FROM parents WHERE seen<"+(cut/3600*3600));
                    db.Run("DELETE FROM ticks WHERE t<"+cut);
                    db.Run("DELETE FROM core_samples WHERE t<"+(frame.T-7*86400));
                    db.Run("DELETE FROM series WHERE h<"+(cut/3600*3600));
                    db.Run("DELETE FROM events WHERE t<"+(cut*1000));
                    var hours=new List<long>();
                    db.Run("SELECT DISTINCT t/3600 FROM ticks WHERE t<"+h+" AND raw IS NOT NULL",s=>hours.Add(Db.N(s,0)*3600));
                    foreach(long hour in hours)Compact(db,hour);
                    lastClean=h;
                    }catch(IOException ex){
                        retryAt=now+60*System.Diagnostics.Stopwatch.Frequency;
                        throw new InvalidDataException(Lang.T("Замер сохранён. Ошибка упаковки · ","Sample saved. Compression failed · ")+ex.Message,ex);
                    }
                }
            }
        }
        // Load one short interval on the existing snapshot worker, never during painting.
        static CellTrends ReadTrends(Db db,long t){
            long left=t-CellTrends.Seconds;
            var trends=new CellTrends();
            var slots=new Dictionary<long,CellTrends.Slot>();
            db.Run("SELECT t,raw FROM (SELECT t,raw FROM ticks WHERE t BETWEEN "+left+" AND "+t+" ORDER BY t DESC LIMIT "+CellTrends.Limit+") ORDER BY t",s=>{
                long time=Db.N(s,0);
                var slot=trends.Append(time);
                var raw=Db.Bytes(s,1);
                if(raw.Length==0)slots[time]=slot;
                else Each(raw,time,p=>slot.Put(p.Pid,p.Born,p.V));
            });
            if(slots.Count>0)db.Run("SELECT h,p,b,data FROM series WHERE h BETWEEN "+(left/3600*3600)+" AND "+t+" AND lo<="+t+" AND hi>="+left,s=>{
                int pid=(int)Db.N(s,1);long born=Db.N(s,2);
                Decode(Db.Bytes(s,3),Db.N(s,0),t,(time,v)=>{
                    CellTrends.Slot slot;
                    if(slots.TryGetValue(time,out slot))slot.Put(pid,born,v);
                });
            });
            return trends;
        }
        public Frame At(long t,bool withTrends=false){
            var f=new Frame{T=t};
            using(var db=new Db(file)){
                db.Run("BEGIN");
                bool packed=false,found=false;
                db.Run("SELECT * FROM ticks WHERE t="+t,s=>{
                    found=true;for(int j=0;j<Fields.Length;j++)f.V[j]=Db.N(s,j+1);
                    var raw=Db.Bytes(s,11);packed=raw.Length==0;
                    if(!packed)Each(raw,t,p=>f.Rows.Add(p));
                });
                long hour=t/3600*3600;
                if(packed)db.Run("SELECT p,b,name,data FROM series WHERE h="+hour+" AND lo<="+t+" AND hi>="+t,s=>{
                    Decode(Db.Bytes(s,3),hour,t,(time,v)=>{
                        if(time==t)f.Rows.Add(new Entry{Pid=(int)Db.N(s,0),Born=Db.N(s,1),Name=Db.S(s,2),First=t,Last=t,V=v});
                    });
                });
                if(found)ReadParents(db,t,t,f.Rows);
                if(found&&withTrends)f.Trends=ReadTrends(db,t);
                return found?f:null;
            }
        }
        internal Db OpenReview(){return new Db(file);}
        internal static void ReadSeries(Db db,Instance process,long from,long to,Action<long,long[]> add){
            db.Run("SELECT h,data,name FROM series WHERE p="+process.Pid+" AND b="+process.Born+" AND h BETWEEN "+(from/3600*3600)+" AND "+to+" ORDER BY h",s=>{
                if(!String.IsNullOrEmpty(process.Name)&&!String.Equals(process.Name,Db.S(s,2),StringComparison.OrdinalIgnoreCase))return;
                Decode(Db.Bytes(s,1),Db.N(s,0),to,(time,v)=>{if(time>=from)add(time,v);});
            });
        }
        public List<Dot> Plot(long from,long to,int metric,Instance process){
            var dots=new List<Dot>();
            using(var db=new Db(file)){
                db.Run("BEGIN");
                if(process==null)db.Run("SELECT t,"+Fields[metric]+" FROM ticks WHERE t BETWEEN "+from+" AND "+to+" ORDER BY t",s=>dots.Add(new Dot(Db.N(s,0),Db.N(s,1))));
                else{
                    ReadSeries(db,process,from,to,(time,v)=>dots.Add(new Dot(time,v[metric])));
                    db.Run("SELECT t,raw FROM ticks WHERE raw IS NOT NULL AND t BETWEEN "+from+" AND "+to+" ORDER BY t",s=>{
                        Each(Db.Bytes(s,1),Db.N(s,0),p=>dots.Add(new Dot(p.First,p.V[metric])),process);

                    });
                }
            }
            for(int i=1;i<dots.Count;i++)if(dots[i].Time<dots[i-1].Time){
                dots.Sort((a,b)=>a.Time.CompareTo(b.Time));break;
            }
            return dots;
        }
        // Fetch lifetimes only on request. Do not decode every process's compressed history.
        public List<Instance> NamedRuns(string name,long from,long to){
            var runs=new Dictionary<string,Instance>();
            using(var db=new Db(file)){
                db.Run("BEGIN");
                db.Run("SELECT p,b,min(lo),max(hi) FROM series WHERE h BETWEEN "+(from/3600*3600)+" AND "+to+
                    " AND hi>="+from+" AND lo<="+to+" AND name=?2 COLLATE NOCASE GROUP BY p,b",s=>{
                    var item=new Instance{Name=name,Pid=(int)Db.N(s,0),Born=Db.N(s,1),First=Db.N(s,2),Last=Db.N(s,3)};
                    runs[item.Key]=item;
                },null,name);
                db.Run("SELECT t,raw FROM ticks WHERE raw IS NOT NULL AND t BETWEEN "+from+" AND "+to+" ORDER BY t",s=>
                    Each(Db.Bytes(s,1),Db.N(s,0),p=>{
                        Instance prior;
                        if(runs.TryGetValue(p.Key,out prior)){
                            prior.First=Math.Min(prior.First,p.First);prior.Last=Math.Max(prior.Last,p.Last);
                        }
                        else runs.Add(p.Key,new Instance{Name=name,Pid=p.Pid,Born=p.Born,First=p.First,Last=p.Last});
                    },null,name));
            }
            return runs.Values.OrderByDescending(x=>x.First).ThenByDescending(x=>x.Last).ToList();
        }
        public List<Instance> List(long from,long to,ActivityReview review=null){
            var runs=new Dictionary<string,Instance>();
            Action<Instance> merge=p=>{
                Instance a;if(!runs.TryGetValue(p.Key,out a))runs[p.Key]=p;
                else a.Merge(p);
            };
            using(var db=new Db(file)){
                db.Run("BEGIN");
                string span="h BETWEEN "+(from/3600*3600)+" AND "+to+" AND hi>="+from+" AND lo<="+to;
                db.Run("SELECT p,b,name,min(lo),max(hi),sum(cs),sum(cn),max(cm),sum(gs),sum(gn),max(gm),max(rm),max(vm) FROM series WHERE "+span+" AND lo>="+from+" AND hi<="+to+" GROUP BY p,b",s=>{
                    merge(new Instance{Pid=(int)Db.N(s,0),Born=Db.N(s,1),Name=Db.S(s,2),First=Db.N(s,3),Last=Db.N(s,4),CpuSum=Db.N(s,5),CpuN=Db.N(s,6),CpuMax=Db.N(s,7),GpuSum=Db.N(s,8),GpuN=Db.N(s,9),GpuMax=Db.N(s,10),RamMax=Db.N(s,11),VramMax=Db.N(s,12)});
                });
                db.Run("SELECT h,p,b,name,data FROM series WHERE "+span+" AND (lo<"+from+" OR hi>"+to+")",s=>{
                    var p=new Instance{Pid=(int)Db.N(s,1),Born=Db.N(s,2),Name=Db.S(s,3)};
                    Decode(Db.Bytes(s,4),Db.N(s,0),to,(time,v)=>{if(time>=from)p.Include(time,v);});
                    if(p.First>0)merge(p);
                });
                db.Run("SELECT t,raw FROM ticks WHERE raw IS NOT NULL AND t BETWEEN "+from+" AND "+to,s=>Each(Db.Bytes(s,1),Db.N(s,0),p=>{if(review!=null)review.Observe(p);p.Include(p.First,p.V);merge(p);}));
                ReadParents(db,from,to,runs.Values);
            }
            return runs.Values.ToList();
        }
        public void Event(long ms,int pid,string name,bool start){
            using(var db=new Db(file))db.Run("INSERT INTO events VALUES("+ms+","+pid+",?2,"+(start?1:0)+")",null,null,name);
        }
        public List<Instance> Events(long from,long to){
            var list=new List<Instance>();var open=new Dictionary<int,Instance>();
            using(var db=new Db(file))db.Run("SELECT t,p,name,start FROM events WHERE t BETWEEN "+from*1000+" AND "+(to*1000+999)+" ORDER BY t",s=>{
                int pid=(int)Db.N(s,1);long time=Db.N(s,0);string name=Db.S(s,2);
                Instance p;
                if(Db.N(s,3)==1){
                    p=new Instance{Name=name,Pid=pid,First=time};list.Add(p);open[pid]=p;
                }else{
                    if(!open.TryGetValue(pid,out p)||!String.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase)){
                        p=new Instance{Name=name,Pid=pid};list.Add(p);
                    }
                    p.Last=time;open.Remove(pid);
                }
            });
            return list;
        }
    }
}

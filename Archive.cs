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
        static readonly string[] Fields={"cpu","gpu","ram","vram","shared","rd","wr","threads","priv","handles"};
        public Archive(string folder){
            Directory.CreateDirectory(folder);
            file=Path.Combine(folder,"history.db");
            using(var db=new Db(file)){
                db.Run("PRAGMA journal_mode=WAL");
                db.Run("CREATE TABLE IF NOT EXISTS ticks(t INTEGER PRIMARY KEY,cpu,gpu,ram,vram,shared,rd,wr,threads,priv,handles,raw BLOB)");
                db.Run("CREATE TABLE IF NOT EXISTS series(h INTEGER,p INTEGER,b INTEGER,name TEXT,lo INTEGER,hi INTEGER,data BLOB,cs,cn,cm,gs,gn,gm,rm,vm,PRIMARY KEY(h,p,b)) WITHOUT ROWID");
                db.Run("CREATE INDEX IF NOT EXISTS byprocess ON series(p,b,h)");
                db.Run("CREATE TABLE IF NOT EXISTS events(t INTEGER,p INTEGER,name TEXT,start INTEGER)");
                db.Run("CREATE INDEX IF NOT EXISTS bytime ON events(t)");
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
        static void Each(byte[] bytes,long time,Action<Entry> action,Instance only=null){
            Unpack(bytes,r=>{
                int count=r.ReadInt32();
                for(int i=0;i<count;i++){
                    int pid=r.ReadInt32();long born=r.ReadInt64();string name=r.ReadString();
                    bool keep=only==null||(only.Pid==pid&&only.Born==born);
                    var item=keep?new Entry{Name=name,Pid=pid,Born=born,First=time,Last=time}:null;
                    for(int j=0;j<Fields.Length;j++){long value=Get(r);if(keep)item.V[j]=value;}
                    if(keep)action(item);
                }
            });
        }
        static byte[] Vector(List<Entry> entries,long hour){
            return Pack(w=>{
                var prev=new long[Fields.Length];long last=hour;w.Write(entries.Count);
                foreach(var p in entries){
                    Put(w,p.First-last);last=p.First;
                    int mask=0;for(int j=0;j<Fields.Length;j++)if(prev[j]!=p.V[j])mask|=1<<j;
                    Put(w,mask);for(int j=0;j<Fields.Length;j++)if((mask&(1<<j))!=0){Put(w,p.V[j]-prev[j]);prev[j]=p.V[j];}
                }
            });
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
            var blocks=new Dictionary<string,List<Entry>>();
            string where="t>="+h+" AND t<"+(h+3600)+" AND raw IS NOT NULL";
            db.Run("SELECT t,raw FROM ticks WHERE "+where+" ORDER BY t",s=>{
                Each(Db.Bytes(s,1),Db.N(s,0),p=>{
                    List<Entry> list;
                    if(!blocks.TryGetValue(p.Key,out list))blocks[p.Key]=list=new List<Entry>();
                    list.Add(p);
                });
            });
            if(blocks.Count==0)return;
            db.Run("BEGIN IMMEDIATE");
            try{
                foreach(var a in blocks.Values){
                    var p=a[0];
                    var stats=new Instance();foreach(var item in a)stats.Include(item.First,item.V);
                    string numbers=String.Join(",",new long[]{stats.CpuSum,stats.CpuN,stats.CpuMax,stats.GpuSum,stats.GpuN,stats.GpuMax,stats.RamMax,stats.VramMax});
                    db.Run("INSERT INTO series VALUES("+h+","+p.Pid+","+p.Born+",?2,"+p.First+","+a.Last().Last+",?1,"+numbers+")",null,Vector(a,h),p.Name);
                }
                db.Run("UPDATE ticks SET raw=NULL WHERE "+where);
                db.Run("COMMIT");
            }catch{db.Run("ROLLBACK");throw;}
        }
        public void Save(Frame frame){
            using(var db=new Db(file)){
                db.Run("PRAGMA synchronous=NORMAL");
                long h=frame.T/3600*3600;
                db.Run("INSERT OR IGNORE INTO ticks VALUES("+frame.T+","+String.Join(",",frame.V)+",?1)",null,Raw(frame));
                if(lastClean!=h){
                    long cut=frame.T-Life;
                    db.Run("DELETE FROM ticks WHERE t<"+cut);
                    db.Run("DELETE FROM series WHERE h<"+(cut/3600*3600));
                    db.Run("DELETE FROM events WHERE t<"+(cut*1000));
                    var hours=new List<long>();
                    db.Run("SELECT DISTINCT t/3600 FROM ticks WHERE t<"+h+" AND raw IS NOT NULL",s=>hours.Add(Db.N(s,0)*3600));
                    foreach(long hour in hours)Compact(db,hour);
                    lastClean=h;
                }
            }
        }
        public Frame At(long t){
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
                return found?f:null;
            }
        }
        public List<Dot> Plot(long from,long to,int metric,Instance process){
            var dots=new List<Dot>();
            using(var db=new Db(file)){
                db.Run("BEGIN");
                if(process==null)db.Run("SELECT t,"+Fields[metric]+" FROM ticks WHERE t BETWEEN "+from+" AND "+to+" ORDER BY t",s=>dots.Add(new Dot(Db.N(s,0),Db.N(s,1))));
                else{
                    db.Run("SELECT h,data FROM series WHERE p="+process.Pid+" AND b="+process.Born+" AND h BETWEEN "+(from/3600*3600)+" AND "+to+" ORDER BY h",s=>{
                        Decode(Db.Bytes(s,1),Db.N(s,0),to,(time,v)=>{if(time>=from)dots.Add(new Dot(time,v[metric]));});
                    });
                    db.Run("SELECT t,raw FROM ticks WHERE raw IS NOT NULL AND t BETWEEN "+from+" AND "+to+" ORDER BY t",s=>{
                        Each(Db.Bytes(s,1),Db.N(s,0),p=>dots.Add(new Dot(p.First,p.V[metric])),process);
                    });
                }
            }
            return dots;
        }
        public List<Instance> List(long from,long to){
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
                db.Run("SELECT t,raw FROM ticks WHERE raw IS NOT NULL AND t BETWEEN "+from+" AND "+to,s=>Each(Db.Bytes(s,1),Db.N(s,0),p=>{p.Include(p.First,p.V);merge(p);}));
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

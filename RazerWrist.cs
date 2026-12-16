using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace CpuWatch {
    // Synapse rotates lighting-engine*.log rapidly. Inspect bounded tails only
    // while a busy Razer tree is also producing sustained write I/O.
    internal static class RazerWrist {
        const int TailBytes=256*1024;
        const string Event="] info: HardwareEventHandler.onWristRestChange() productId:653, instanceId:";
        const string State="isWristRestConnected:";
        internal static bool Recent(long time){
            try{
                string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if(String.IsNullOrEmpty(local))return false;
                var dir=new DirectoryInfo(local);
                foreach(string part in new[]{"Razer","RazerAppEngine","User Data","Logs"}){
                    dir=new DirectoryInfo(Path.Combine(dir.FullName,part));
                    if(!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0)return false;
                }
                var now=Frame.Local(time);
                foreach(var file in dir.EnumerateFiles("lighting-engine*.log").Take(64)
                    .Where(f=>(f.Attributes&FileAttributes.ReparsePoint)==0&&f.LastWriteTime>=now.AddSeconds(-20))
                    .OrderByDescending(f=>f.LastWriteTime).Take(2)){
                    using(var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                        if(Alternating(stream,now))return true;
                    }
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
            return false;
        }
        internal static bool Alternating(Stream stream,DateTime now){
            int length=(int)Math.Min(TailBytes,stream.Length);
            stream.Seek(-length,SeekOrigin.End);
            var data=new byte[length];int n=0;
            while(n<length){
                int read=stream.Read(data,n,length-n);if(read==0)break;n+=read;
            }
            DateTime start=DateTime.MinValue,last=start;
            string device=null;
            char state='?';int changes=0;
            using(var reader=new StringReader(Encoding.ASCII.GetString(data,0,n))){
                string line;
                while((line=reader.ReadLine())!=null){
                    if(line.Length<120||line.Length>512||line[0]!='['||line.IndexOf(Event,StringComparison.Ordinal)!=24)continue;
                    DateTime t;
                    if(!DateTime.TryParseExact(line.Substring(1,23),"yyyy/MM/dd HH:mm:ss.fff",
                        CultureInfo.InvariantCulture,DateTimeStyles.None,out t)||t<now.AddSeconds(-20)||t>now.AddSeconds(2))continue;
                    int pos=line.IndexOf(State,StringComparison.Ordinal);
                    int index=24+Event.Length;
                    if(pos<=index||pos+State.Length>=line.Length)continue;
                    string id=line.Substring(index,pos-index);
                    char next=line[pos+State.Length];
                    if(next!='1'&&next!='0')continue;
                    if(id!=device||t<=last||(t-last).TotalMilliseconds>150){
                        start=t;changes=0;device=id;
                    }else if(state!=next)changes++;
                    state=next;last=t;
                    if(changes>=20&&(t-start).TotalMilliseconds>=500&&t>=now.AddSeconds(-5))return true;
                }
            }
            return false;
        }
    }
}

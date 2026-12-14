using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
namespace CpuWatch {
    sealed class WindowMemory {
        readonly string root;
        public WindowMemory(string folder){root=folder;}
        public int CoreSeconds {
            get{
                try{
                    int n;
                    if(Int32.TryParse(File.ReadAllText(Path.Combine(root,"core-refresh.txt")),out n)&&n>=1&&n<=300)return n;
                }catch(IOException){}catch(UnauthorizedAccessException){}
                return 1;
            }
            set{
                try{Directory.CreateDirectory(root);File.WriteAllText(Path.Combine(root,"core-refresh.txt"),value.ToString());}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        public bool CoresOpen {get{try{return File.Exists(Path.Combine(root,"cores.open"));}catch{return false;}}}
        public void ShowCores(bool open){
            try{
                Directory.CreateDirectory(root);
                string path=Path.Combine(root,"cores.open");
                if(open)File.WriteAllText(path,"1");else File.Delete(path);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        public bool Detailed {get{try{return File.ReadAllText(Path.Combine(root,"view.txt")).Trim()=="full";}catch{return false;}}}
        public void Mode(bool full){
            try{Directory.CreateDirectory(root);File.WriteAllText(Path.Combine(root,"view.txt"),full?"full":"compact");}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        string FileFor(string name){return Path.Combine(root,"size-"+name+".txt");}
        internal static bool Reachable(Rectangle bounds,Rectangle work){
            var title=new Rectangle(bounds.Left,bounds.Top,bounds.Width,SystemInformation.CaptionHeight+SystemInformation.FrameBorderSize.Height);
            var visible=Rectangle.Intersect(title,work);
            return visible.Width>=Math.Min(100,title.Width)&&visible.Height>=title.Height/2;
        }
        internal static void EnsureVisible(Form form){
            if(form.WindowState!=FormWindowState.Normal)return;
            var bounds=form.Bounds;
            foreach(var monitor in Screen.AllScreens)
                if(Reachable(bounds,monitor.WorkingArea))return;
            var work=Screen.PrimaryScreen.WorkingArea;
            int w=Math.Min(bounds.Width,work.Width),h=Math.Min(bounds.Height,work.Height);
            form.Bounds=new Rectangle(work.Left+(work.Width-w)/2,work.Top+(work.Height-h)/2,w,h);
        }
        public void Save(Form form,string name,float dpi){
            if(form.IsDisposed||form.WindowState==FormWindowState.Minimized)return;
            bool max=form.WindowState==FormWindowState.Maximized;
            var bounds=max?form.RestoreBounds:form.Bounds;
            if(bounds.Width<100||bounds.Height<100)return;
            try{
                Directory.CreateDirectory(root);
                File.WriteAllText(FileFor(name),String.Join(" ",new int[]{bounds.Width,bounds.Height,max?1:0,(int)Math.Round(96*dpi)}));
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        public void Restore(Form form,string name,Size fallback,float dpi,bool keepCenter){
            var work=Screen.FromControl(form).WorkingArea;
            Point mid=keepCenter?new Point(form.Left+form.Width/2,form.Top+form.Height/2):new Point(work.Left+work.Width/2,work.Top+work.Height/2);
            int w=fallback.Width,h=fallback.Height;bool max=false;
            try{
                string[] v=File.ReadAllText(FileFor(name)).Split(' ');int a,b,d;
                if(v.Length==4&&Int32.TryParse(v[3],out d)&&d>=48&&d<=960&&Int32.TryParse(v[0],out a)&&Int32.TryParse(v[1],out b)&&a>=200&&b>=150&&a<32000&&b<32000){
                    w=(int)Math.Round(96*dpi*a/d);h=(int)Math.Round(96*dpi*b/d);max=v[2]=="1";
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
            form.WindowState=FormWindowState.Normal;form.StartPosition=FormStartPosition.Manual;
            w=Math.Min(form.MaximumSize.Width>0?form.MaximumSize.Width:work.Width,Math.Max(form.MinimumSize.Width,w));h=Math.Min(work.Height,Math.Max(form.MinimumSize.Height,h));
            form.Bounds=new Rectangle(Math.Max(work.Left,Math.Min(work.Right-w,mid.X-w/2)),Math.Max(work.Top,Math.Min(work.Bottom-h,mid.Y-h/2)),w,h);
            if(max&&form.MaximizeBox)form.WindowState=FormWindowState.Maximized;
        }
        public static void Remember(Form form,string id){
            if(Application.ExecutablePath.EndsWith("Checks.exe",StringComparison.OrdinalIgnoreCase))return;
            var state=new WindowMemory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CpuWatch"));
            float dpi;using(var g=form.CreateGraphics())dpi=g.DpiX/96f;
            state.Restore(form,id,form.Size,dpi,false);
            form.ResizeEnd+=(s,e)=>state.Save(form,id,dpi);
            form.FormClosing+=(s,e)=>{if(form.TopLevel)state.Save(form,id,dpi);};
        }
    }
}

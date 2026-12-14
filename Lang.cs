using System;
using System.IO;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace CpuWatch {
    internal static class Lang {
        public static string Code {get;private set;}
        static readonly string[] Codes={"ru","es","en"};
        static readonly string[] Names={"Русский","Español","English"};
        internal static string T(string ru,string en){
            if(Code=="ru"||Code==null)return ru;
            string translated;
            return Code=="es"&&Spanish.Text.TryGetValue(en,out translated)?translated:en;
        }
        static string Folder {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CpuWatch");}}
        internal static void Init(string[] args){
            string choice=CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            try{choice=File.ReadAllText(Path.Combine(Folder,"language.txt")).Trim();}catch(IOException){}catch(UnauthorizedAccessException){}
            foreach(var code in Codes)if(Array.IndexOf(args,"--"+code)>=0)choice=code;
            Code=Array.IndexOf(Codes,choice)<0?"en":choice;
            var culture=CultureInfo.GetCultureInfo(Code=="ru"?"ru-RU":Code=="es"?"es-ES":"en-US");
            CultureInfo.DefaultThreadCurrentCulture=CultureInfo.DefaultThreadCurrentUICulture=culture;
            CultureInfo.CurrentCulture=CultureInfo.CurrentUICulture=culture;
        }
        internal static void Save(string code){
            if(Array.IndexOf(Codes,code)<0)throw new ArgumentException("language");
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder,"language.txt"),code);
        }
        static Bitmap Flag(string code){
            var flag=new Bitmap(30,18);
            using(var g=Graphics.FromImage(flag)){
                if(code=="ru"){
                    g.Clear(Color.White);g.FillRectangle(Brushes.RoyalBlue,0,6,30,6);g.FillRectangle(Brushes.Crimson,0,12,30,6);
                }else if(code=="es"){
                    g.Clear(Color.Crimson);g.FillRectangle(Brushes.Gold,0,4,30,10);
                    g.FillRectangle(Brushes.Firebrick,7,7,4,5);g.FillRectangle(Brushes.Sienna,6,6,6,1);
                    g.FillRectangle(Brushes.White,8,8,1,3);
                }else{
                    g.Clear(Color.White);
                    for(int y=0;y<18;y+=3)g.FillRectangle(Brushes.Crimson,0,y,30,1);
                    g.FillRectangle(Brushes.MidnightBlue,0,0,13,10);
                    for(int y=1;y<10;y+=2)for(int x=1+y%3;x<13;x+=3)g.FillRectangle(Brushes.White,x,y,1,1);
                }
            }
            return flag;
        }
        public static void Choices(ToolStripItemCollection items,Action<string> select){
            for(int i=0;i<Codes.Length;i++){
                string code=Codes[i];var flag=Flag(code);
                var option=new ToolStripMenuItem(Names[i],flag,(s,e)=>{if(code!=Code)select(code);}){Checked=code==Code};
                option.Disposed+=(s,e)=>flag.Dispose();
                items.Add(option);
            }
            items.Add(new ToolStripSeparator());
            items.Add(new ToolStripMenuItem(T("Смена языка перезапустит CPU Watch","Changing language restarts CPU Watch")){Enabled=false});
        }
        public static Button Picker(Action<string> select){
            var menu=new ContextMenuStrip{ShowCheckMargin=true,ShowImageMargin=true};
            DarkMenu.Apply(menu);
            Choices(menu.Items,select);
            var b=new Button{Name="language",AccessibleName=T("Выбор языка","Choose language"),
                BackColor=Style.Panel,Cursor=Cursors.Hand,FlatStyle=FlatStyle.Flat,TabStop=true};
            b.FlatAppearance.BorderColor=Style.Line;b.FlatAppearance.MouseOverBackColor=Style.Line;
            var flag=Flag(Code);
            b.Paint+=(s,e)=>{
                int w=b.Width*9/16,h=w*3/5,y=(b.Height-h)/2,x=b.Width/8;
                e.Graphics.DrawImage(flag,x,y,w,h);
                int a=b.Width*13/16,v=b.Height/2;
                e.Graphics.FillPolygon(Brushes.White,new[]{new Point(a-3,v-1),new Point(a+3,v-1),new Point(a,v+2)});
            };
            b.Click+=(s,e)=>menu.Show(b,0,b.Height);
            b.Disposed+=(s,e)=>{menu.Dispose();flag.Dispose();};
            return b;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CpuWatch {
    sealed partial class CoreMap {
        readonly Dictionary<CoreInfo,string> gpuTips=new Dictionary<CoreInfo,string>();
        static readonly Color Violet=Color.FromArgb(192,160,255);
        static readonly Color PerformanceEdge=Color.FromArgb(255,220,135);
        static readonly Color EfficiencyEdge=Color.FromArgb(100,182,248);
        int Split(int width){
            int budget=cards.Length==0?width:Math.Max(0,Math.Min(width-S(234),width*54/100));
            int cols=1;
            foreach(var cores in packages)cols=Math.Max(cols,Columns(cores.Length,budget));
            return Math.Min(budget,Math.Max(S(210),S(26)+cols*S(56)));
        }
        int Columns(int count,int width){
            int n=Math.Min(count,Math.Max(1,Math.Min(16,(width-S(26))/S(56))));
            int rows=Rows(count,n);
            return (count+rows-1)/rows;
        }
        static int Rows(int count,int columns){return (count+columns-1)/columns;}
        public Action BoardChanged=delegate{};
        int CpuHeight(CoreInfo[] cores,int width){
            return S(42)+S(44)*Rows(cores.Length,Columns(cores.Length,Split(width)));
        }
        public int PreferredMapHeight(int width){
            return packages.Length==0?S(192):S(26)+MinimumBoardHeight(width);
        }
        int MinimumBoardHeight(int width){
            int cpu=0;
            foreach(var cores in packages)
                cpu+=CpuHeight(cores,width);
            return Math.Max(cpu,cards.Length*S(166));
        }
        void LayoutMap(){
            int h=packages.Length==0?0:S(26)+MinimumBoardHeight(ClientSize.Width);
            if(AutoScrollMinSize.Height!=h)AutoScrollMinSize=new Size(0,h);
        }
        void Board(Graphics g,Rectangle area,bool video){
            var body=Rectangle.Inflate(area,-S(6),-S(4));
            using(var pin=new SolidBrush(video?Color.FromArgb(118,104,156):Color.FromArgb(91,127,143)))
            using(var board=new SolidBrush(video?Color.FromArgb(29,30,52):Color.FromArgb(15,38,49)))
            using(var trace=new Pen(video?Color.FromArgb(93,78,142):Color.FromArgb(53,111,118))){
                for(int y=body.Top+S(10);y<body.Bottom-S(7);y+=S(11)){
                    g.FillRectangle(pin,area.X,y,S(6),S(4));g.FillRectangle(pin,body.Right,y,S(6),S(4));
                }
                g.FillRectangle(board,body);g.DrawRectangle(trace,body.X,body.Y,body.Width-1,body.Height-1);
            }
        }
        void Cell(Graphics g,Rectangle r,CoreInfo c,string title,bool video){
            if(!r.IntersectsWith(ClientRectangle)||r.Width<1||r.Height<1)return;
            bool horizontal=video&&r.Width>=S(100);
            var ink=c.Load<0?Style.Muted:c.Load<24?Style.Ink:Style.Bg;
            Color outline=video?Color.FromArgb(55,Violet):
                c.Kind=="P"?PerformanceEdge:c.Kind=="E"?EfficiencyEdge:Color.FromArgb(55,Style.Mint);
            using(var brush=new SolidBrush(video&&c.Load==0?Color.FromArgb(43,44,71):Heat(c.Load)))g.FillRectangle(brush,r);
            // Cell dimensions scale with DPI, the outline stays one device pixel.
            using(var edge=new Pen(c==hover?Color.White:outline,1f))
                g.DrawRectangle(edge,r.X,r.Y,r.Width-1,r.Height-1);
            string value=c.Load<0?"—":c.Load.ToString("0")+"%";
            var label=c.Load<5?(video?Violet:Style.Muted):ink;
            if(horizontal){
                PaintText(g,title,small,new Rectangle(r.X+S(5),r.Y,r.Width-S(48),r.Height),label,TextFormatFlags.Left);
                PaintText(g,value,digits,new Rectangle(r.Right-S(48),r.Y,S(43),r.Height),ink,TextFormatFlags.Right);
            }else{
                int h=r.Height*44/100;
                PaintText(g,title,small,new Rectangle(r.X,r.Y,r.Width,h),label,TextFormatFlags.HorizontalCenter);
                PaintText(g,value,r.Height<S(35)?small:digits,new Rectangle(r.X,r.Y+h,r.Width,r.Height-h),ink,TextFormatFlags.HorizontalCenter);
            }
            targets[r]=c;
        }
        void CpuBoard(Graphics g,Rectangle r,CoreInfo[] cores){
            Board(g,r,false);
            int x=r.X+S(13),width=r.Width-S(26),cols=Columns(cores.Length,r.Width);
            string name=packages.Length==1?model.Replace("Intel Core ","Intel "):"CPU "+(cores[0].Package+1);
            string count=logical?cores.Length+Lang.T(" пот."," threads"):CountLabel(cores.Length);
            int badge=S(62);
            PaintText(g,name,modelFont,new Rectangle(x,r.Y+S(5),width-badge,S(27)),Style.Mint,TextFormatFlags.Left);
            PaintText(g,count,small,new Rectangle(x+width-badge,r.Y+S(5),badge,S(27)),Style.Muted,TextFormatFlags.Right);
            int y=r.Top+S(32),left=x+(width-cols*S(56))/2;
            for(int i=0;i<cores.Length;i++){
                int col=i%cols,row=i/cols;
                var rect=new Rectangle(left+col*S(56),y+row*S(44),S(56),S(44));
                Cell(g,Rectangle.Inflate(rect,-S(1),-S(1)),cores[i],cores[i].Label,false);
            }
        }
        static string Bytes(long bytes){
            if(bytes<0)return "—";
            if(bytes<1048576)return (bytes/1024.0).ToString("0")+" KiB";
            if(bytes<1073741824)return (bytes/1048576.0).ToString("0.#")+" MiB";
            return (bytes/1073741824.0).ToString("0.##")+" GiB";
        }
        void VideoBoard(Graphics g,Rectangle r,GpuFrame card,int index){
            Board(g,r,true);
            int x=r.X+S(12),width=r.Width-S(24);
            string name=card.Name.Replace("NVIDIA GeForce ","").Replace(" Laptop GPU","").Replace("(R)","").Replace("(TM)","");
            PaintText(g,"GPU "+(index+1)+"  "+name,modelFont,new Rectangle(x,r.Y+S(5),width,S(24)),Violet,TextFormatFlags.Left);
            var sensors=new List<string>();
            if(card.Celsius>0)sensors.Add(card.Celsius+" °C");
            if(card.MHz>0)sensors.Add(card.MHz+" MHz");
            if(card.Watts>0)sensors.Add(card.Watts.ToString("0.#")+" W");
            int y=r.Y+S(30),h=r.Bottom-y-S(sensors.Count>0?60:41);
            var blocks=card.Engines;
            int rows=blocks.Length>2?2:1,seen=0;
            for(int row=0;row<rows;row++){
                int cols=row==0?blocks.Length/rows:blocks.Length-seen;
                for(int col=0;col<cols;col++){
                    var c=blocks[seen++];
                    var rect=Rectangle.FromLTRB(x+col*width/cols,y+row*h/rows,x+(col+1)*width/cols,y+(row+1)*h/rows);
                    Cell(g,Rectangle.Inflate(rect,-S(1),-S(1)),c,c.Threads[0],true);
                    gpuTips[c]=card.Name+" · "+c.Threads[0];
                }
            }
            int bottom=y+h;
            string mem=Bytes(card.Used)+(card.Capacity>0?" / "+Bytes(card.Capacity):"");
            PaintText(g,card.Shared?"RAM":"VRAM",small,new Rectangle(x,bottom,S(40),S(21)),Violet,TextFormatFlags.Left);
            PaintText(g,mem,small,new Rectangle(x+S(40),bottom,width-S(40),S(21)),Style.Ink,TextFormatFlags.Right);
            int segments=Math.Max(1,Math.Min(32,width/S(7)));
            double fraction=card.Capacity>0?(double)card.Used/card.Capacity:0;
            using(var on=new SolidBrush(Violet))using(var off=new SolidBrush(Color.FromArgb(66,59,96)))
                for(int i=0;i<segments;i++)g.FillRectangle(i<Math.Round(fraction*segments)?on:off,x+i*width/segments,bottom+S(22),width/segments-S(1),S(6));
            if(sensors.Count>0)PaintText(g,String.Join("  ·  ",sensors),small,new Rectangle(x,bottom+S(29),width,S(21)),Style.Ink,TextFormatFlags.HorizontalCenter);
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;int w=ClientSize.Width,top=AutoScrollPosition.Y;
            targets.Clear();gpuTips.Clear();
            if(w<S(320)||Height<S(42))return;
            if(packages.Length==0){PaintText(g,message,modelFont,ClientRectangle,Style.Muted,TextFormatFlags.HorizontalCenter);return;}
            int split=Split(w),height=MinimumBoardHeight(w),cpuY=top;
            int boardWidth=cards.Length==0?split:Math.Min(w,split+S(412));
            int left=(w-boardWidth)/2;
            for(int i=0;i<packages.Length;i++){
                int h=CpuHeight(packages[i],w);
                CpuBoard(g,new Rectangle(left,cpuY,split,h),packages[i]);
                cpuY+=h;
            }
            for(int i=0;i<cards.Length;i++){
                int y=top+height*i/cards.Length;
                VideoBoard(g,Rectangle.FromLTRB(left+split,y,left+boardWidth,top+height*(i+1)/cards.Length),cards[i],i);
            }
            Legend(g,w,top+height);
        }
    }
}

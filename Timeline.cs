using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using System.Globalization;

namespace CpuWatch {
    static class Style {
        static Style(){}
        public static Color Bg=Color.FromArgb(13,20,31),Panel=Color.FromArgb(21,32,48),Line=Color.FromArgb(46,64,83),Ink=Color.FromArgb(230,238,246),Muted=Color.FromArgb(157,178,201),Mint=Color.FromArgb(94,231,201),Warn=Color.FromArgb(255,186,109);
        public static Color PriorityColor(int priority){
            return priority>=4?Color.FromArgb(255,112,121):priority==3?Color.FromArgb(255,217,94):priority>0?Color.FromArgb(101,193,255):Muted;
        }
        public static Color[] Tones={Mint,Color.FromArgb(176,155,255),Color.FromArgb(99,190,255),Warn,Color.FromArgb(250,149,195),Color.FromArgb(156,219,116),Color.FromArgb(255,145,122),Color.FromArgb(255,222,121),Color.FromArgb(128,200,236),Color.FromArgb(247,165,255)};
        public static string[] Titles={"CPU","GPU","RAM","VRAM","Shared GPU","Read","Write","Threads","Private RAM","Handles"};
        public static string[] Help={Lang.T("Доля всех логических ядер","Share of all logical processors"),Lang.T("Самый загруженный движок GPU на всех адаптерах","Busiest GPU engine across all adapters"),Lang.T("Рабочий набор процесса. Для системы — вся занятая физическая память","Process working set or total physical memory in use for the system"),Lang.T("Итог по видеокартам. Процессы могут использовать общие буферы. Прочерк означает, что надёжных данных нет.","Total from GPU adapters. Processes may share allocations. A dash means no reliable reading."),Lang.T("Оперативная память, используемая GPU","System memory used by the GPU"),Lang.T("Чтение через все устройства, включая файлы и сеть","Reads across devices including files and network"),Lang.T("Запись через все устройства, включая файлы и сеть","Writes across devices including files and network"),Lang.T("Число потоков","Thread count"),Lang.T("Частный рабочий набор в физической памяти","Private working set in physical memory"),Lang.T("Открытые дескрипторы объектов Windows. Устойчивый рост может требовать проверки.","Open Windows object handles. Sustained growth may need investigation.")};
        public static string Format(long v,int i){
            if(v<0)return "—";
            if(i<2)return (v/100.0).ToString("0.##")+"%";
            if(i==7||i==9)return v.ToString();
            bool io=i==5||i==6;double k=io?v/1024.0:v;
            string s=k>=1048576?(k/1048576).ToString("0.00")+" GB":k>=1024?(k/1024).ToString("0.#")+" MB":k>=1?k.ToString("0")+" KB":v+" B";
            return s+(io?"/s":"");
        }
    }
    sealed class Timeline:Control {
        public long From,To,Selected;
        internal long BreakAt {get;set;}
        internal bool CompactAxes;
        public int Metric;
        public Action<long> Pick,Zoom;
        public Action<long,int> WheelZoom;
        protected override void OnMouseWheel(MouseEventArgs e){
            if(To>From)WheelZoom(From+Math.Max(0,Math.Min(Span,e.X-LeftPad))*(To-From)/Span,e.Delta);
            var args=e as HandledMouseEventArgs;if(args!=null)args.Handled=true;
        }
        readonly List<Dot> peaks=new List<Dot>();
        List<Dot> all=new List<Dot>();
        long minimum,maximum;
        int hover=-1;
        float scale;
        int LeftPad{get{return (int)((CompactAxes?109:86)*scale);}}
        int Span{get{return Math.Max(1,Width-LeftPad-(int)(16*scale));}}
        int X(long t){return LeftPad+(int)((t-From)*(double)Span/Math.Max(1,To-From));}
        public Timeline(float dpi){
            scale=dpi;DoubleBuffered=true;ResizeRedraw=true;BackColor=Style.Panel;ForeColor=Style.Ink;
            Cursor=Cursors.Cross;Font=new Font("Consolas",9);TabStop=true;AccessibleName=Lang.T("История нагрузки","Load history");
        }
        public void LoadData(List<Dot> data,long from,long to,int metric,long selected){
            all=data;From=from;To=to;Metric=metric;Selected=selected;hover=-1;Rebuild();
        }
        protected override void OnResize(EventArgs e){base.OnResize(e);if(all!=null)Rebuild();}
        void Rebuild(){
            peaks.Clear();minimum=Int64.MaxValue;maximum=0;
            foreach(var d in all){
                if(d.Value<0||d.Time<From||d.Time>To)continue;
                if(peaks.Count>0 && X(peaks.Last().Time)==X(d.Time)){
                    if(d.Value>peaks.Last().Value)peaks[peaks.Count-1]=d;
                }else peaks.Add(d);
                maximum=Math.Max(maximum,d.Value);minimum=Math.Min(minimum,d.Value);
            }
            // With a large baseline even a steady leak looks flat on an axis starting at zero.
            if((Metric==9||Metric==7||Metric==2||Metric==3||Metric==4||Metric==8)&&maximum>0&&minimum>maximum/2){
                long padding=Math.Max(2,(maximum-minimum)/8);
                if(CompactAxes&&(Metric==2||Metric==3))padding=Math.Max(padding,Math.Min(minimum,Math.Max(2048,maximum/100)));
                minimum=Math.Max(0,minimum-padding);maximum+=padding;
            }else{
                minimum=0;
                maximum=Metric<2?Math.Min(10000,Math.Max(500,((maximum+499)/500)*500)):Math.Max(4,(long)Math.Ceiling(maximum*1.08));
            }
            hover=-1;Invalidate();
        }
        public void Peak(){
            if(peaks.Count>0)Pick(peaks.OrderByDescending(d=>d.Value).First().Time);
        }
        int Nearest(int x,bool strict){
            if(peaks.Count==0)return -1;
            int best=0;
            for(int i=1;i<peaks.Count;i++)if(Math.Abs(X(peaks[i].Time)-x)<Math.Abs(X(peaks[best].Time)-x))best=i;
            int tolerance=(int)Math.Max(8*scale,Span*12L/Math.Max(1,To-From));
            return strict&&Math.Abs(X(peaks[best].Time)-x)>tolerance?-1:best;
        }
        protected override void OnMouseMove(MouseEventArgs e){hover=Nearest(e.X,true);Invalidate();}
        protected override void OnMouseLeave(EventArgs e){hover=-1;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){
            Focus();int i=Nearest(e.X,true);
            if(i>=0){if(e.Clicks>1)Zoom(peaks[i].Time);else Pick(peaks[i].Time);}
        }
        protected override bool IsInputKey(Keys keyData){return keyData==Keys.Left||keyData==Keys.Right||base.IsInputKey(keyData);}
        protected override void OnKeyDown(KeyEventArgs e){
            if(peaks.Count==0)return;
            if(e.KeyCode==Keys.Left||e.KeyCode==Keys.Right){
                int current=Nearest(X(Selected==0?To:Selected),false);
                Pick(peaks[Math.Max(0,Math.Min(peaks.Count-1,current+(e.KeyCode==Keys.Left?-1:1)))].Time);
            }
        }
        string Axis(long value){
            if(CompactAxes&&minimum>0&&(Metric==2||Metric==3)&&maximum-minimum<1048576)
                return (value/1024.0).ToString("0.#")+" MB";
            if(minimum>0&&Metric!=7&&Metric!=9&&(maximum-minimum)<4096)return value.ToString()+" KB";
            if(minimum>0&&Metric!=7&&Metric!=9&&(maximum-minimum)<65536)return (value/1024.0).ToString("0.0")+" MB";
            return Style.Format(value,Metric);
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;var ink=Style.Tones[Metric];int top=(int)(15*scale),bottom=Height-(int)(26*scale),hh=bottom-top;
            if(hh<4||Span<5)return;
            using(var pen=new Pen(Style.Line))
            using(var fill=new SolidBrush(Color.FromArgb(43,ink)))
            using(var trace=new Pen(ink,Math.Max(1.4f,1.4f*scale)))
            using(var dots=new SolidBrush(ink)){
                int divisions=CompactAxes&&hh<100*scale?2:4;
                for(int j=0;j<=divisions;j++){
                    int y=bottom-hh*j/divisions;
                    g.DrawLine(pen,LeftPad,y,LeftPad+Span,y);
                    TextRenderer.DrawText(g,Axis(minimum+(maximum-minimum)*j/divisions),Font,new Rectangle(0,y-Font.Height,LeftPad-6,2*Font.Height),Style.Muted,TextFormatFlags.Right|TextFormatFlags.VerticalCenter);
                }
                int ticks=CompactAxes?(Span<420*scale?3:4):6;
                for(int j=0;j<=ticks;j++){
                    int x=LeftPad+Span*j/ticks;
                    string s=Frame.Local(From+(To-From)*j/ticks).ToString(CompactAxes?"HH:mm:ss":To-From>86400?"dd MMM":"HH:mm");
                    int label=TextRenderer.MeasureText(s,Font).Width;
                    TextRenderer.DrawText(g,s,Font,new Point(Math.Min(Width-label-4,x-label/2),bottom+3),Style.Muted);
                }
                if(peaks.Count==0){
                    TextRenderer.DrawText(g,Lang.T("Нет замеров за этот период","No samples for this period"),Font,ClientRectangle,Style.Ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                    return;
                }
                int px=0,py=0;long previous=0;
                g.SmoothingMode=SmoothingMode.AntiAlias;
                foreach(var d in peaks){
                    int x=X(d.Time),y=bottom-(int)(hh*(double)(d.Value-minimum)/(maximum-minimum));
                    if(previous!=0 && !(previous<BreakAt&&d.Time>=BreakAt) && d.Time-previous<=Math.Max(25,2*(To-From)/Span)){
                        g.FillPolygon(fill,new[]{new Point(px,bottom),new Point(px,py),new Point(x,y),new Point(x,bottom)});
                        g.DrawLine(trace,px,py,x,y);
                    }else g.FillEllipse(dots,x-2,y-2,5,5);
                    px=x;py=y;previous=d.Time;
                }
                if(Selected>=From&&Selected<=To){
                    using(var p=new Pen(Style.Warn,2)){g.DrawLine(p,X(Selected),top,X(Selected),bottom);}
                }
                if(hover>=0&&hover<peaks.Count){
                    var d=peaks[hover];int x=X(d.Time);
                    g.DrawLine(Pens.White,x,top,x,bottom);
                    string caption=Frame.Local(d.Time).ToString("dd MMM  HH:mm:ss")+"   "+Style.Format(d.Value,Metric);
                    int w=TextRenderer.MeasureText(caption,Font).Width+20;
                    var rect=new Rectangle(Math.Min(Width-w-5,Math.Max(LeftPad,x-w/2)),2,w,Font.Height+10);
                    using(var b=new SolidBrush(Style.Bg))g.FillRectangle(b,rect);
                    TextRenderer.DrawText(g,caption,Font,rect,ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                }
            }
        }
    }
}

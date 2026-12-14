using System;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CpuWatch {
    class Ui {
        public static Label Brand(){
            var label=Label("CPU WATCH",16,Style.Mint,true);
            label.SizeChanged+=(s,e)=>label.Padding=new Padding(label.Height*4/5,0,0,0);
            label.Paint+=(s,e)=>{
                int u=Math.Max(1,label.Height/16),bottom=(label.Height+9*u)/2;
                int[] bars={3,7,5,9,6};
                for(int i=0;i<bars.Length;i++)
                    using(var ink=new SolidBrush(i<3?Style.Mint:Style.Tones[1]))
                        e.Graphics.FillRectangle(ink,2+i*u*5/2,bottom-bars[i]*u,2*u-1,bars[i]*u);
            };
            return label;
        }
        public static void SetAlert(Button alerts,bool pending){
            alerts.Text=pending?Lang.T("! Аномалии","! Anomalies"):Lang.T("Аномалии","Anomalies");
            alerts.BackColor=pending?Style.Warn:Style.Line;
            alerts.ForeColor=pending?Style.Bg:Style.Mint;
            alerts.FlatAppearance.MouseOverBackColor=pending?ControlPaint.Light(Style.Warn):Color.FromArgb(58,88,112);
        }
        public static readonly Color ButtonEdge=Color.FromArgb(66,94,116);
        public static Button Button(string text,Action click,bool focus=false){
            var b=new Button{Text=text,FlatStyle=FlatStyle.Flat,BackColor=focus?Style.Mint:Style.Line,ForeColor=focus?Style.Bg:Style.Ink,Cursor=Cursors.Hand,UseMnemonic=false};
            b.Font=new Font("Consolas",9.5f,FontStyle.Bold);
            b.FlatAppearance.BorderSize=1;b.FlatAppearance.BorderColor=focus?Style.Mint:ButtonEdge;b.FlatAppearance.MouseOverBackColor=focus?Color.FromArgb(129,249,221):Color.FromArgb(58,88,112);
            b.Click+=(s,e)=>click();return b;
        }
        public static Label Label(string text,float size,Color color,bool strong=false){
            return new Label{Text=text,UseMnemonic=false,ForeColor=color,Font=new Font("Consolas",size,strong?FontStyle.Bold:FontStyle.Regular),AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
        }
        public static T Place<T>(Control parent,T control,int x,int y,int w,int h)where T:Control{
            control.SetBounds(x,y,w,h);parent.Controls.Add(control);return control;
        }
        public static ComboBox Choice(params string[] items){
            var c=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat,BackColor=Style.Line,ForeColor=Style.Ink};
            c.Items.AddRange(items);if(items.Length>0)c.SelectedIndex=0;return c;
        }
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd,int key,ref int value,int bytes);
        public static void DarkFrame(Form f){
            f.HandleCreated+=(s,e)=>{
                int on=1;
                if(DwmSetWindowAttribute(f.Handle,20,ref on,4)!=0)DwmSetWindowAttribute(f.Handle,19,ref on,4);
            };
        }
        public static void Setup(Form f,string title,int width,int height){
            DarkFrame(f);f.SuspendLayout();f.Text=title;f.StartPosition=FormStartPosition.CenterScreen;
            f.Font=new Font("Consolas",10);f.BackColor=Style.Bg;f.ForeColor=Style.Ink;
            f.AutoScaleDimensions=new SizeF(96,96);f.AutoScaleMode=AutoScaleMode.Dpi;
            f.ClientSize=new Size(width,height);f.AutoScroll=true;
        }
    }
    sealed class ReportWindow:Form {
        readonly string folder;
        readonly Func<bool,string> create;
        readonly TextBox report;
        readonly Label status;
        readonly ComboBox models;
        readonly Button ask;
        readonly CheckBox names;
        readonly JavaScriptSerializer json=new JavaScriptSerializer();
        HttpWebRequest current;
        internal static void Open(Form owner,string folder,Func<bool,string> build){
            var host=WorkspaceView.Find(owner);
            var view=new ReportWindow(folder,build,host==null?null:Lang.T("← Назад","← Back"));
            if(host!=null)host.ShowDetail(view);
            else using(view)view.ShowDialog(owner);
        }
        public ReportWindow(string dir,Func<bool,string> build,string backText=null){
            folder=dir;create=build;Ui.Setup(this,Lang.T("CPU Watch · Диагностический отчёт","CPU Watch · Diagnostic report"),914,672);
            if(backText!=null)Ui.Place(this,Ui.Button(backText,Close),20,12,172,36).Name="reportBack";
            Ui.Place(this,Ui.Label(Lang.T("Проверка отчёта","Review report"),17,Style.Mint,true),backText==null?18:206,10,360,40);
            names=Ui.Place(this,new CheckBox{Text=Lang.T("Включить имена программ и служб","Include app and service names"),ForeColor=Style.Ink},575,14,326,32);
            report=Ui.Place(this,new TextBox{Text=build(false),ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,BackColor=Style.Panel,ForeColor=Style.Ink,BorderStyle=BorderStyle.None,Font=new Font("Consolas",10)},20,60,874,366);
            names.CheckedChanged+=(s,e)=>{report.Text=create(names.Checked);status.Text=Lang.T("Предпросмотр обновлён. Отправки не было.","Preview updated. Nothing sent.");};
            Ui.Place(this,Ui.Button(Lang.T("Сохранить .md","Save .md"),SaveReport,true),20,439,160,36);
            Ui.Place(this,Ui.Button(Lang.T("Копировать для ИИ","Copy for AI"),Copy),189,439,195,36);
            AddLink("ChatGPT","https://chatgpt.com/",470);
            AddLink("Claude","https://claude.ai/",614);
            AddLink("Copilot","https://copilot.microsoft.com/",758);
            Ui.Place(this,Ui.Label(Lang.T("Кнопки открывают сайт без отчёта. Текст можно вставить вручную после проверки.","Buttons open the website without sending the report. Review it before pasting."),10,Style.Muted),20,481,875,30);
            Ui.Place(this,Ui.Label(Lang.T("Ollama на этом ПК","Ollama on this PC"),12,Style.Ink,true),20,521,187,34);
            Ui.Place(this,Ui.Button(Lang.T("Найти модели","Find models"),Models),215,521,157,35);
            models=Ui.Place(this,Ui.Choice(),384,525,305,32);
            ask=Ui.Place(this,Ui.Button(Lang.T("Анализ в Ollama","Ask Ollama"),Analyze),702,521,192,35);
            ask.Enabled=false;
            status=Ui.Place(this,Ui.Label(Lang.T("В отчёте по умолчанию скрыты имена. Пути, адреса, исходные логи и дампы не включаются.","Names are hidden by default. Paths, addresses, raw logs and dumps are excluded."),10,Style.Muted),20,564,870,47);
            Ui.Place(this,Ui.Button(Lang.T("Открыть каталог","Open folder"),OpenFolder),20,619,178,35);
            Ui.Place(this,Ui.Button(backText??Lang.T("Закрыть","Close"),Close),722,619,172,35);
            Disposed+=(s,e)=>{if(current!=null)current.Abort();};
            ResumeLayout(true);
            Flex.Window(this,914,672,false);
            if(StartPosition!=FormStartPosition.Manual)WindowMemory.Remember(this,"report");
        }
        void AddLink(string text,string address,int x){
            Ui.Place(this,Ui.Button(text+"  ↗",()=>{try{Process.Start(address);}catch(Exception){status.Text=Lang.T("Не удалось открыть браузер.","Could not open the browser.");}}),x,439,136,36);
        }
        void Copy(){
            try{Clipboard.SetText(LocalReport.Prompt(report.Text));status.Text=Lang.T("Текст скопирован. Проверьте адресата перед вставкой.","Copied. Check the recipient before pasting.");}
            catch(Exception){status.Text=Lang.T("Буфер обмена недоступен.","Clipboard unavailable.");}
        }
        string Reports {get{return Path.Combine(folder,"Reports");}}
        void SaveReport(){
            try{
                Directory.CreateDirectory(Reports);
                string file="CPU-Watch-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".md";
                using(var stream=new FileStream(Path.Combine(Reports,file),FileMode.CreateNew,FileAccess.Write))
                using(var w=new StreamWriter(stream,new UTF8Encoding(true)))w.Write(report.Text);
                status.Text=Lang.T("Сохранено в каталоге отчётов · ","Saved in the reports folder · ")+file;
            }catch(Exception){status.Text=Lang.T("Не удалось записать отчёт.","Could not write the report.");}
        }
        void OpenFolder(){try{Directory.CreateDirectory(Reports);Process.Start(Reports);}catch(Exception){status.Text=Lang.T("Каталог недоступен.","Folder unavailable.");}}
        async Task<Dictionary<string,object>> Call(string method,string input){
            if(current!=null)throw new InvalidOperationException();
            var request=(HttpWebRequest)WebRequest.Create("http://127.0.0.1:11434/api/"+method);
            request.Proxy=null;request.AllowAutoRedirect=false;request.KeepAlive=false;
            current=request;
            using(var timeout=new System.Threading.Timer(s=>request.Abort(),null,input==null?4000:120000,-1)){
                try{
                    if(input!=null){
                        var body=Encoding.UTF8.GetBytes(input);request.Method="POST";request.ContentType="application/json";request.ContentLength=body.Length;
                        using(var output=await request.GetRequestStreamAsync())await output.WriteAsync(body,0,body.Length);
                    }
                    using(var response=await request.GetResponseAsync())
                    using(var reader=new StreamReader(response.GetResponseStream())){
                        var buf=new char[4096];var data=new StringBuilder();int n;
                        while((n=await reader.ReadAsync(buf,0,buf.Length))>0){data.Append(buf,0,n);if(data.Length>1000000)throw new InvalidDataException();}
                        return json.Deserialize<Dictionary<string,object>>(data.ToString());
                    }
                }finally{current=null;}
            }
        }
        async void Models(){
            if(current!=null)return;
            models.Items.Clear();ask.Enabled=false;
            try{
                var list=await Call("tags",null);
                if(IsDisposed)return;
                foreach(Dictionary<string,object> model in (object[])list["models"]){
                    string name=Convert.ToString(model["name"]);
                    if(name.Length>0&&name.IndexOf("cloud",StringComparison.OrdinalIgnoreCase)<0&&!model.ContainsKey("remote_host")&&!model.ContainsKey("remote_model"))models.Items.Add(name);
                }
                if(models.Items.Count>0){models.SelectedIndex=0;ask.Enabled=true;status.Text=Lang.T("Модель получит показанный отчёт только после нажатия «Анализ в Ollama».","The model receives the displayed report only when you click Ask Ollama.");}
                else status.Text=Lang.T("Локальных моделей не найдено.","No local models found.");
            }catch(Exception){if(!IsDisposed)status.Text=Lang.T("Ollama на 127.0.0.1:11434 не отвечает. Доступен локальный разбор CPU Watch.","Ollama at 127.0.0.1:11434 is not responding. CPU Watch local analysis is available.");}
        }
        internal static Form Response(string answer){
            var window=new Form();
            Ui.Setup(window,Lang.T("CPU Watch · Ответ Ollama","CPU Watch · Ollama response"),740,510);
            window.Controls.Add(new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,Font=new Font("Consolas",11),ScrollBars=ScrollBars.Vertical,BackColor=Style.Panel,ForeColor=Style.Ink,Text=answer.Replace("\r\n","\n").Replace("\n","\r\n")});
            window.AutoScroll=false;window.MinimumSize=new Size(360,240);
            window.ResumeLayout(true);
            WindowMemory.Remember(window,"response");
            return window;
        }
        internal void ShowResponse(string answer){
            if(TopLevel){using(var window=Response(answer))window.ShowDialog(this);return;}
            var panel=new Panel{Dock=DockStyle.Fill,BackColor=Style.Bg,Padding=new Padding(18)};
            var text=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
                BackColor=Style.Panel,ForeColor=Style.Ink,BorderStyle=BorderStyle.None,Font=report.Font,Text=answer,Dock=DockStyle.Fill};
            var title=Ui.Label(Lang.T("Ответ Ollama · сверьте с замерами","Ollama response · check against samples"),14,Style.Mint,true);
            title.Height=52;title.Dock=DockStyle.Top;
            var back=Ui.Button(Lang.T("← К отчёту","← Back to report"),()=>{panel.Dispose();report.Focus();});
            back.Dock=DockStyle.Bottom;back.Height=42;
            panel.Controls.Add(text);panel.Controls.Add(title);panel.Controls.Add(back);
            panel.Name="answer";Controls.Add(panel);panel.BringToFront();text.Focus();
        }
        internal bool BackToReport(){
            var answer=Controls["answer"];if(answer==null)return false;
            answer.Dispose();report.Focus();return true;
        }
        async void Analyze(){
            if(current!=null||models.SelectedIndex<0)return;
            ask.Enabled=names.Enabled=models.Enabled=false;
            try{
                status.Text=Lang.T("Анализ в Ollama…","Asking Ollama…");
                string prompt=json.Serialize(new{model=models.Text,prompt=LocalReport.Prompt(report.Text),stream=false,options=new{num_predict=900}});
                var result=await Call("generate",prompt);
                if(IsDisposed)return;
                var answer=Convert.ToString(result["response"]);if(String.IsNullOrWhiteSpace(answer))throw new InvalidDataException();
                status.Text=Lang.T("Ответ модели — гипотеза. Проверьте выводы по измерениям.","Model output is a hypothesis. Verify conclusions against the measurements.");
                ShowResponse(answer);
            }catch(Exception){if(!IsDisposed)status.Text=Lang.T("Не удалось получить ответ Ollama. Проверьте модель и доступную память.","No response from Ollama. Check the model and available memory.");}
            finally{if(!IsDisposed)ask.Enabled=names.Enabled=models.Enabled=true;}
        }
    }
}

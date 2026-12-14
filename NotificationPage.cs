using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CpuWatch {
    sealed class NotificationPage:Form {
        readonly AlertRules rules;
        readonly float scale;
        readonly Label heading,help,foot;
        readonly Button exceptions,automatic,restart;
        readonly ComboBox master;
        readonly ToolTip tips=new ToolTip{AutoPopDelay=12000};
        readonly Label[] headers=new Label[4];
        readonly Panel[] rows=new Panel[AlertRules.Limits.Length];
        readonly ComboBox[] limits=new ComboBox[AlertRules.Limits.Length],modes=new ComboBox[AlertRules.Limits.Length];
        readonly ContextMenuStrip menu=new ContextMenuStrip();
        int S(int x){return (int)Math.Round(scale*x);}
        public NotificationPage(AlertRules settings,float dpi){
            rules=settings;scale=dpi;DarkMenu.Apply(menu);
            AutoScaleMode=AutoScaleMode.None;BackColor=Style.Bg;Font=new Font("Consolas",10);
            ClientSize=new Size(S(1000),S(620));
            heading=Ui.Label(Lang.T("Уведомления","Notifications"),15,Style.Ink,true);
            master=Ui.Choice(Lang.T("Windows · Выкл","Windows · Off"),Lang.T("Windows · По категориям","Windows · By category"),
                Lang.T("Windows · Только важные","Windows · Critical only"));
            master.Name="windows";master.AccessibleName=Lang.T("Уведомления Windows","Windows notifications");
            master.DrawMode=DrawMode.OwnerDrawFixed;master.ItemHeight=S(23);master.DrawItem+=DrawChoice;
            master.SelectionChangeCommitted+=(s,e)=>Change("n:windows",master.SelectedIndex);
            master.AccessibleDescription=Lang.T("За 2 ч в фоне — CPU от 90% ядра, устойчивый рост от 8 000 Handles или запись на диск. Также быстрый рост памяти при нехватке RAM. Один сигнал на программу и причину за 24 ч наблюдения.",
                "Over 2 h in background: CPU at 90% of one core, steady growth of 8,000 Handles or disk writes. Also rapid memory growth with low RAM. One notice per app and cause per 24 h of monitoring.");
            tips.SetToolTip(master,master.AccessibleDescription);
            exceptions=Ui.Button("",ShowRules);exceptions.Name="exceptions";
            help=Ui.Label(Lang.T("Настройки сохраняются сразу. Отключённые категории остаются в истории.",
                "Changes are saved immediately. Disabled categories stay in history."),10,Style.Muted);
            foot=Ui.Label(Lang.T("Для отдельной программы выберите «Предупреждения» в меню правой кнопки по процессу.",
                "Right-click a process and choose Alerts to set a rule for that app."),10,Style.Muted);
            automatic=Ui.Button("",()=>Change("n:auto",rules.AutoRender?0:1));automatic.Name="auto";
            automatic.AccessibleDescription=Lang.T("В полноэкранном режиме или при нагрузке 3D / Compute от 20% два замера подряд сообщения о ресурсах видны только в CPU Watch. Сбои остаются включены.",
                "In full screen or after two samples at 20% 3D / Compute load, resource alerts stay in CPU Watch. Crash alerts keep their settings.");
            tips.SetToolTip(automatic,automatic.AccessibleDescription);
            restart=Ui.Button("",()=>Change("n:smart-restart",rules.SmartRestart?0:1));restart.Name="smartRestart";
            restart.AccessibleDescription=Lang.T("Оценка роста Handles за 2 часа и 10 минут простоя. Автосброс доступен для проверенной службы Razer при наличии прав.",
                "Checks Handles growth over 2 hours and 10 minutes idle. Automatic restart requires the verified Razer service and restart permissions.");
            tips.SetToolTip(restart,restart.AccessibleDescription);
            Controls.AddRange(new Control[]{heading,master,exceptions,automatic,help,foot,restart});
            string[] titles={Lang.T("Категория","Category"),Lang.T("Условие","Condition"),Lang.T("Порог","Threshold"),Lang.T("Где показывать","Show alerts")};
            for(int i=0;i<4;i++){headers[i]=Ui.Label(titles[i],10,Style.Muted,true);Controls.Add(headers[i]);}
            string[] names={Lang.T("Нагрузка CPU","CPU load"),"Handles","Private RAM","VRAM",Lang.T("Падения приложений","App crashes"),
                Lang.T("Сбои служб","Service failures"),Lang.T("Частые запуски","Frequent starts"),Lang.T("Зависания","Hangs"),Lang.T("Запись на диск","Disk writes")};
            string[] conditions={Lang.T("От 0,85 ядра подряд","At least 0.85 cores continuously"),
                Lang.T("Рост за 5 минут","Increase in 5 min"),Lang.T("Рост за 5 минут","Increase in 5 min"),Lang.T("Рост за 5 минут","Increase in 5 min"),
                Lang.T("Сбоев за 5 минут","Failures in 5 min"),Lang.T("Сбоев за 5 минут","Failures in 5 min"),
                Lang.T("Запусков за 5 минут","Starts in 5 min"),Lang.T("Событие Windows","Windows event"),Lang.T("≥1 MiB/s или ≥50 IOPS","≥1 MiB/s or ≥50 IOPS")};
            var colors=new[]{Style.Mint,Style.Tones[9],Style.Tones[8],Style.Tones[3],Style.Tones[6],Style.Warn,Style.Mint,Style.Tones[1],Style.Tones[6]};
            for(int i=0;i<rows.Length;i++){
                var panel=rows[i]=new Panel{BackColor=i%2==0?Style.Panel:Color.FromArgb(25,37,56)};
                Controls.Add(panel);
                var label=Ui.Label(names[i],11,colors[i],true);
                var description=Ui.Label(conditions[i],10,Style.Ink);
                string suffix=i==0||i==(int)AlertKind.DiskWrites?Lang.T(" мин"," min"):i==2||i==3?" MiB":"";
                var limit=limits[i]=Ui.Choice(AlertRules.Limits[i].OrderBy(v=>v).Select(v=>suffix==" MiB"&&v>=1024?(v/1024)+" GiB":v+suffix).ToArray());
                limit.Enabled=limit.Items.Count>1;
                var mode=modes[i]=Ui.Choice(Lang.T("Выкл","Off"),Lang.T("Только в программе","In app only"));
                if(AlertRules.CanPopup(i))mode.Items.Add(Lang.T("Программа + Windows","In app + Windows"));
                foreach(var box in new[]{mode,limit}){
                    box.BackColor=Style.Line;box.ForeColor=Style.Ink;box.FlatStyle=FlatStyle.Flat;
                    box.DrawMode=DrawMode.OwnerDrawFixed;box.ItemHeight=S(21);
                    box.DrawItem+=DrawChoice;
                    box.AccessibleName=names[i]+" · "+(box==limit?titles[2]:titles[3]);
                }
                int index=i;
                limit.SelectionChangeCommitted+=(s,e)=>Change("n:limit"+index,AlertRules.Limits[index].OrderBy(v=>v).ElementAt(limit.SelectedIndex));
                mode.SelectionChangeCommitted+=(s,e)=>Change("n:mode"+index,mode.SelectedIndex);
                panel.Controls.AddRange(new Control[]{label,description,limit,mode});
            }
            rules.Changed+=RefreshRules;
            Disposed+=(s,e)=>{rules.Changed-=RefreshRules;menu.Dispose();tips.Dispose();};
            SizeChanged+=(s,e)=>Arrange();Arrange();RefreshRules();
        }
        static void DrawChoice(object sender,DrawItemEventArgs e){
            var box=(ComboBox)sender;
            if(e.Index<0||e.Index>=box.Items.Count)return;
            bool selected=box.DroppedDown&&(e.State&DrawItemState.Selected)!=0;
            using(var bg=new SolidBrush(selected?Style.Mint:Style.Line))e.Graphics.FillRectangle(bg,e.Bounds);
            TextRenderer.DrawText(e.Graphics,box.Items[e.Index].ToString(),box.Font,e.Bounds,
                selected?Style.Bg:box.Enabled?box.ForeColor:Style.Muted,
                TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
            if((e.State&DrawItemState.Focus)!=0)e.DrawFocusRectangle();
        }
        void ShowRules(){
            while(menu.Items.Count>0)menu.Items[0].Dispose();
            foreach(string key in rules.Exceptions)menu.Items.Add(rules.Menu(key,true));
            if(menu.Items.Count>0)menu.Show(exceptions,new Point(0,exceptions.Height));
        }
        void Change(string key,int value){
            try{rules.Configure(key,value);}
            catch(Exception ex){
                if(!(ex is IOException||ex is UnauthorizedAccessException))throw;
                RefreshRules();MessageBox.Show(this,Lang.T("Не удалось сохранить правило. ","Could not save the rule. ")+ex.Message,"CPU Watch");
            }
        }
        void RefreshRules(){
            master.SelectedIndex=rules.WindowsMode;
            help.Text=rules.WindowsMode==AlertRules.Quiet?
                Lang.T("В Windows только нехватка RAM при быстром росте памяти и длительные проблемы с CPU, Handles или записью на диск.",
                    "Popups for low RAM with fast memory growth, sustained CPU load, Handles growth or disk writes."):
                rules.WindowsEnabled?Lang.T("Настройки сохраняются сразу. Отключённые категории остаются в истории.",
                    "Changes are saved immediately. Disabled categories stay in history."):
                    Lang.T("Всплывающие уведомления Windows выключены. История продолжает записываться.",
                        "Windows pop-ups are off. History is still recorded.");
            tips.SetToolTip(help,master.AccessibleDescription);
            master.ForeColor=rules.WindowsEnabled?Style.Mint:Style.Muted;
            automatic.Text=rules.AutoRender?Lang.T("Авто · Игры и 3D ✓","Auto · Games and 3D ✓"):Lang.T("Авто · Игры и 3D выкл","Auto · Games and 3D off");
            automatic.ForeColor=rules.AutoRender?Style.Mint:Style.Muted;
            automatic.FlatAppearance.BorderColor=rules.AutoRender?Style.Mint:Ui.ButtonEdge;
            restart.Text=(rules.SmartRestart?"✓  ":"□  ")+Lang.T("Автосброс в простое","Auto-restart at idle");
            restart.ForeColor=rules.SmartRestart?Style.Mint:Style.Muted;
            restart.FlatAppearance.BorderColor=rules.SmartRestart?Style.Mint:Ui.ButtonEdge;
            var keys=rules.Exceptions;exceptions.Text=Lang.T("Правила программ","App rules")+"  ("+keys.Length+")";exceptions.Visible=keys.Length>0;
            for(int i=0;i<rows.Length;i++){
                var kind=(AlertKind)i;
                limits[i].SelectedIndex=AlertRules.Limits[i].Count(v=>v<rules.Limit(kind));
                if(AlertRules.CanPopup(i)){
                    bool important=kind==AlertKind.Ram||kind==AlertKind.Cpu||kind==AlertKind.Handles||kind==AlertKind.DiskWrites;
                    modes[i].Items[2]=!rules.WindowsEnabled||rules.WindowsMode==AlertRules.Quiet&&!important?
                        Lang.T("Windows приостановлены","Windows paused"):
                        rules.WindowsMode==AlertRules.Quiet?Lang.T("Программа + важные","In app + critical"):
                        Lang.T("Программа + Windows","In app + Windows");
                }
                modes[i].SelectedIndex=rules.Mode(kind);
                modes[i].ForeColor=rules.Mode(kind)==0?Style.Muted:Style.Mint;
            }
        }
        void Arrange(){
            int pad=S(18),width=ClientSize.Width-2*pad;
            heading.SetBounds(pad,S(7),width-S(722),S(37));
            exceptions.SetBounds(pad+width-S(714),S(8),S(222),S(34));
            automatic.SetBounds(pad+width-S(482),S(8),S(226),S(34));
            master.SetBounds(pad+width-S(246),S(10),S(246),S(32));
            help.SetBounds(pad,S(45),width,S(29));
            int[] stops={S(13),width*28/100,width*57/100,width*73/100,width};
            int h=Math.Max(S(32),Math.Min(S(54),(ClientSize.Height-S(152))/rows.Length));
            for(int i=0;i<4;i++)headers[i].SetBounds(pad+stops[i],S(75),stops[i+1]-stops[i],S(26));
            for(int i=0;i<rows.Length;i++){
                var row=rows[i];row.SetBounds(pad,S(102)+i*h,width,h-S(2));
                for(int j=0;j<4;j++){
                    var c=row.Controls[j];int ch=j<2?row.Height:c.Height;
                    c.SetBounds(stops[j],(row.Height-ch)/2,stops[j+1]-stops[j]-S(12),ch);
                }
            }
            int footY=S(105)+rows.Length*h;
            foot.SetBounds(pad,footY,width-S(252),S(42));
            restart.SetBounds(pad+width-S(242),footY,S(242),S(35));
        }
    }
}

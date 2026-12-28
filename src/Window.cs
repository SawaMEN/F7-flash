using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using Timer=System.Windows.Forms.Timer;
[assembly: AssemblyTitle("Onyx Recovery")]
[assembly: AssemblyProduct("Onyx Recovery for POCO F7")]
[assembly: AssemblyVersion("1.3.0.0")]
namespace Onyx {
internal class View:Form {
    protected static readonly Color Ink=Color.FromArgb(22,31,44),Sub=Color.FromArgb(74,89,109),Page=Color.FromArgb(241,244,248),
        White=Color.White,Yellow=Color.FromArgb(255,208,37),Light=Color.FromArgb(228,234,242),Blue=Color.FromArgb(25,79,157),
        Red=Color.FromArgb(174,49,32),Muted=Color.FromArgb(161,180,200);
    protected static Font Face(float pt,bool bold){return new Font("Segoe UI",pt,bold?FontStyle.Bold:FontStyle.Regular);}
    protected void Setup(Size size,string title){
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;Font=Face(10,false);ClientSize=size;
        Text=title;StartPosition=FormStartPosition.CenterScreen;BackColor=Page;ForeColor=Ink;
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
    }
    protected static Label Txt(Control p,string s,int x,int y,int w,int h,float pt,Color c,bool bold=false){
        var a=new Label{Text=s,Bounds=new Rectangle(x,y,w,h),ForeColor=c,BackColor=Color.Transparent,Font=Face(pt,bold),TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false};p.Controls.Add(a);return a;
    }
    protected static Panel Block(Control p,int x,int y,int w,int h,Color c){
        var a=new Panel{Bounds=new Rectangle(x,y,w,h),BackColor=c};p.Controls.Add(a);return a;
    }
    protected static Button Btn(Control p,string s,int x,int y,int w,int h,Color bg,Color fg,Action click){
        var b=new Button{Text=s,Bounds=new Rectangle(x,y,w,h),BackColor=bg,ForeColor=fg,Font=Face(10,true),
            FlatStyle=FlatStyle.Flat,UseVisualStyleBackColor=false,Cursor=Cursors.Hand};
        b.FlatAppearance.BorderSize=0;b.Click+=(sender,e)=>click();p.Controls.Add(b);return b;
    }
}
internal sealed class Confirm:View{
    internal Confirm(Package rom,bool edl,string info){
        SuspendLayout();Setup(new Size(580,432),"Подтверждение записи");BackColor=White;
        FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=MinimizeBox=false;StartPosition=FormStartPosition.CenterParent;
        Txt(this,edl?"Прямая запись через EDL":"Стирание и прошивка Fastboot",24,15,534,38,16,Red,true);
        Txt(this,"POCO F7  /  25053PC47G  /  "+rom.Build,24,57,534,32,11,Ink,true);
        Txt(this,info,24,92,535,49,10,Sub);
        Txt(this,edl?"Есть риск потери данных и нерабочего телефона. Текущую версию и регион нельзя подтвердить через EDL. Не отключайте USB.":
            "Все данные телефона будут удалены. Процесс нельзя прерывать. Не отключайте USB.",24,144,535,62,10,Red,true);
        var box=new CheckBox{Bounds=new Rectangle(24,213,530,61),Text="Я сверил модель, регион "+rom.Region+" и целостность оригинального пакета Xiaomi. Версия не ниже установленной. Принимаю риск потери данных."};
        Controls.Add(box);string phrase=(edl?"EDL ":"СТЕРЕТЬ ")+rom.Region;
        Txt(this,"Для запуска введите «"+phrase+"»",24,278,520,30,11,Ink,true);
        var input=new TextBox{Location=new Point(24,315),Width=529,Font=Face(12,false),MaxLength=24};Controls.Add(input);
        CancelButton=Btn(this,"Отмена",24,369,161,42,Light,Ink,()=>DialogResult=DialogResult.Cancel);
        var yes=Btn(this,"Начать запись",321,369,232,42,Red,White,()=>DialogResult=DialogResult.OK);yes.Enabled=false;
        EventHandler changed=(s,e)=>yes.Enabled=box.Checked&&input.Text.Trim()==phrase;
        input.TextChanged+=changed;box.CheckedChanged+=changed;ResumeLayout(true);
    }
}
internal sealed class MainWindow:View{
    readonly Timer timer=new Timer{Interval=680};
    readonly Label usb,status,folderText,toolsText;
    readonly TextBox log;readonly ProgressBar bar;
    readonly Panel[] screens=new Panel[3];readonly Button[] tabs=new Button[3];
    readonly Panel options;readonly Button stop;
    readonly ComboBox market;
    CancellationTokenSource active;
    bool writing,scanning;
    string lastUsb,folder,tools,selectedProg;
    readonly Label progText;
    const string Google="https://developer.android.com/tools/releases/platform-tools";
    [STAThread]static void Main(){
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        using(var form=new MainWindow())Application.Run(form);
    }
    static string BuildName {
        get {
            var stamp=Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute),false)
                .Cast<AssemblyInformationalVersionAttribute>().FirstOrDefault();
            return "Onyx Recovery 1.3.0"+(stamp==null?"":"   /   "+stamp.InformationalVersion);
        }
    }
    internal MainWindow(){
        SuspendLayout();Setup(new Size(910,662),BuildName+"   /   POCO F7");
        FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
        var header=Block(this,0,0,910,77,Ink);
        var icon=Txt(header,"F7",24,15,49,47,18,Ink,true);icon.BackColor=Yellow;icon.TextAlign=ContentAlignment.MiddleCenter;
        Txt(header,"Onyx Recovery",91,8,355,36,17,White,true);
        Txt(header,"POCO F7    /    25053PC47G    /    Windows",93,42,370,23,9,Muted);
        usb=Txt(header,"Проверяю USB…",451,16,435,44,12,Yellow,true);usb.TextAlign=ContentAlignment.MiddleRight;
        string[] labels={"Подключение","Прошивка EDL","Прошивка Fastboot"};
        for(int i=0;i<3;i++){
            int index=i;
            tabs[i]=Btn(this,labels[i],24+204*i,92,201,40,Light,Sub,()=>Switch(index));
            screens[i]=Block(this,24,143,862,157,White);
        }
        Txt(this,"1.3.0    /    onyx",766,92,119,40,10,Sub).TextAlign=ContentAlignment.MiddleRight;
        var home=screens[0];
        Txt(home,"Диагностика загрузки и слотов A/B",19,7,535,36,13,Ink,true);
        Btn(home,"Проверить Android (ADB)",560,6,281,39,Light,Ink,CheckAndroid);
        Txt(home,"Android — разрешите отладку по USB. Fastboot — проверьте флаги обоих слотов. Не меняйте слот вручную в OrangeFox. В EDL закройте MiFlash и удерживайте Громкость − при перезапуске.",19,46,825,52,10,Sub);
        Btn(home,"Перезапуск EDL",19,102,200,40,Yellow,Ink,Reset);
        Btn(home,"Сведения EDL",229,102,176,40,Light,Ink,Chip);
        Btn(home,"Проверить Fastboot",415,102,224,40,Light,Ink,CheckPhone);
        Btn(home,"В загрузчик",649,102,192,40,Light,Ink,Loader);
        var edl=screens[1];
        Txt(edl,"Firehose для onyx",19,5,220,36,12,Ink,true);
        progText=Txt(edl,"Автопоиск в ROM и подпапках",238,5,602,36,10,Sub);progText.AutoEllipsis=true;
        Btn(edl,"Найти в ROM",19,48,197,40,Light,Ink,()=>ScanProgrammer(null));
        Btn(edl,"Выбрать файл",226,48,207,40,Light,Ink,PickProgrammer);
        Txt(edl,"Используйте только оригинал Xiaomi. Проверка ELF не подтверждает подпись.",443,40,398,58,9.5f,Sub);
        Btn(edl,"Проверить ROM",19,102,197,40,Light,Ink,()=>DoEdl(0));
        Btn(edl,"Проверить доступ",226,102,207,40,Yellow,Ink,()=>DoEdl(1));
        Btn(edl,"Получить QDL",443,102,171,40,Light,Ink,GetQdl);
        Btn(edl,"Прошить EDL…",624,102,217,40,Red,White,()=>DoEdl(2));
        var fb=screens[2];
        Txt(fb,"Заводская прошивка с удалением данных",19,9,816,34,13,Red,true);
        Txt(fb,"Только для разблокированного загрузчика в Fastboot. До записи программа проверит модель, регион пакета и защиту от отката. Загрузчик повторно не блокируется.",19,42,821,52,10,Sub);
        Btn(fb,"Проверить ROM",19,102,207,40,Light,Ink,()=>DoFast(false));
        Btn(fb,"Проверить Fastboot",236,102,238,40,Light,Ink,CheckPhone);
        Btn(fb,"Стереть и прошить…",484,102,357,40,Red,White,()=>DoFast(true));
        options=Block(this,24,310,862,107,White);
        Btn(options,"Выбрать ROM",14,9,202,39,Light,Ink,PickRom);
        folderText=Txt(options,"Распакованный пакет с папкой images",228,9,364,39,9.5f,Sub);folderText.AutoEllipsis=true;
        Txt(options,"Телефон",590,9,76,39,9,Sub);
        market=new ComboBox{Location=new Point(667,15),Width=177,FlatStyle=FlatStyle.Flat,DropDownStyle=ComboBoxStyle.DropDownList};
        market.Items.AddRange(new object[]{"MI  Global","EU  Европа","RU  Россия","ID  Индонезия","TR  Турция","TW  Тайвань","JP  Япония"});options.Controls.Add(market);
        Btn(options,"Выбрать fastboot.exe",14,58,202,39,Light,Ink,PickTools);
        toolsText=Txt(options,"Не требуется для EDL",228,58,411,39,9.5f,Sub);toolsText.AutoEllipsis=true;
        Btn(options,"Platform-Tools  ↗",651,58,195,39,White,Blue,()=>{try{Process.Start(new ProcessStartInfo(Google){UseShellExecute=true});}catch(Exception e){Note(e.Message);}});
        status=Txt(this,"",25,425,721,50,10,Ink,true);
        stop=Btn(this,"Отмена",755,432,131,35,Light,Sub,()=>{if(active!=null&&!writing){active.Cancel();stop.Enabled=false;}});
        stop.Enabled=false;
        bar=new ProgressBar{Bounds=new Rectangle(24,477,862,6),Maximum=100,Style=ProgressBarStyle.Continuous};Controls.Add(bar);
        Txt(this,"Журнал",24,490,216,34,11,Ink,true);Btn(this,"Сохранить журнал",676,490,210,34,Page,Blue,SaveLog);
        log=new TextBox{Bounds=new Rectangle(24,529,862,113),BackColor=Ink,ForeColor=Color.FromArgb(227,235,244),
            Font=new Font("Consolas",9.5f),ReadOnly=true,Multiline=true,MaxLength=500000,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.FixedSingle};Controls.Add(log);
        Switch(0);Shown+=(s,e)=>{Note(BuildName+". Запись отключена до подтверждения.");timer.Start();Monitor();};
        timer.Tick+=(s,e)=>Monitor();
        FormClosing+=(s,e)=>{if(active!=null){e.Cancel=true;if(!writing)active.Cancel();else MessageBox.Show(this,"Дождитесь завершения записи. Не отключайте телефон.");}else timer.Stop();};
        FormClosed+=(s,e)=>timer.Dispose();ResumeLayout(true);
    }
    void Switch(int index){
        for(int i=0;i<3;i++){screens[i].Visible=i==index;tabs[i].BackColor=i==index?Ink:Light;tabs[i].ForeColor=i==index?White:Sub;}
        bar.Value=0;status.ForeColor=Ink;
        status.Text=new[]{"Сначала попробуйте перезапуск. «В загрузчик» работает из разрешённого ADB или fastbootd.",
            "Выберите ROM и исходный регион. Сначала проверьте пакет, затем доступ. Есть риск потери данных.",
            "Только для режима Fastboot. Полная прошивка удалит пользовательские данные."}[index];
    }
    void Post(Action a){if(IsDisposed||Disposing)return;if(InvokeRequired)BeginInvoke(a);else a();}
    void Note(string s){
        Post(()=>{if(log.TextLength>450000)log.Text=log.Text.Substring(log.TextLength-240000);
            log.AppendText("  "+DateTime.Now.ToString("HH:mm:ss.fff")+"   "+s.Replace("\r","").Replace("\n"," ")+Environment.NewLine);
            log.SelectionStart=log.TextLength;log.ScrollToCaret();});
    }
    void State(string s){Post(()=>{status.Text=s;status.ForeColor=Ink;});}
    void Progress(int n,string s){Post(()=>{bar.Value=n;status.Text=s+"    /    "+n+"%";});}
    void SetBusy(bool busy){
        foreach(var p in screens)p.Enabled=!busy;
        foreach(var b in tabs)b.Enabled=!busy;
        options.Enabled=!busy;stop.Enabled=busy&&!writing;
    }
    async void Monitor(){
        if(active!=null||scanning)return;scanning=true;
        try{
            var state=await Task.Run(()=>Usb.Scan());
            if(active!=null||IsDisposed)return;usb.Text=state.Summary;
            if(usb.Text!=lastUsb){lastUsb=usb.Text;Note("USB   /   "+lastUsb);}
        }catch(Exception e){usb.Text="USB недоступен";if(lastUsb!=usb.Text){lastUsb=usb.Text;Note(e.Message);}}
        finally{scanning=false;}
    }
    async void Run(string label,Func<CancellationToken,string> job){
        if(active!=null)return;
        active=new CancellationTokenSource();SetBusy(true);bar.Value=0;State(label);Note(label);usb.Text="Выполняется операция";
        try{string s=await Task.Run(()=>job(active.Token));State(s);Note(s);}
        catch(OperationCanceledException){State("Операция отменена до записи.");Note(status.Text);}
        catch(Exception e){
            status.ForeColor=Red;status.Text=e.Message.Length>152?"Операция остановлена. Подробности в журнале.":e.Message;
            Note("Ошибка. "+e.Message);
            if(writing)Note("Возможна частичная запись. Сохраните журнал. Не повторяйте прошивку вслепую.");
        }finally{writing=false;active.Dispose();active=null;SetBusy(false);Monitor();}
    }
    void SaveLog(){
        using(var d=new SaveFileDialog{Filter="Текстовый журнал|*.txt",FileName="Onyx-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt",RestoreDirectory=true}){
            if(d.ShowDialog(this)!=DialogResult.OK)return;
            try{File.WriteAllText(d.FileName,BuildName+Environment.NewLine+log.Text,new UTF8Encoding(true));}catch(Exception e){MessageBox.Show(this,e.Message);}
        }
    }
    void PickRom(){
        using(var d=new OpenFileDialog{Title="Выберите misc.txt или flash_all.bat из распакованного ROM",Filter="Файлы пакета Xiaomi|misc.txt;flash_all.bat",RestoreDirectory=true}){
            if(d.ShowDialog(this)!=DialogResult.OK)return;
            folder=null;market.SelectedIndex=-1;selectedProg=null;
            progText.Text="Автопоиск в ROM и подпапках";folderText.Text="Выберите ROM";
            try{
                using(var p=new Package(Path.GetDirectoryName(d.FileName),false)){
                    folder=p.Root;folderText.Text="ROM "+p.Region+"   /   "+p.Build;
                    Note(folderText.Text+"   /   "+folder);
                    State("Укажите исходный регион телефона отдельно. Порт 9008 его не сообщает.");
                }
            }catch(Exception e){State(e.Message);Note(e.Message);}
        }
    }
    void PickProgrammer(){
        if(!NeedRom(false))return;
        using(var d=new OpenFileDialog{Title="Штатный Firehose Xiaomi для onyx",Filter="Firehose|prog*firehose*.elf;prog*firehose*.melf",RestoreDirectory=true}){
            if(d.ShowDialog(this)==DialogResult.OK)ScanProgrammer(d.FileName);
        }
    }
    void ScanProgrammer(string path){
        if(!NeedRom(false))return;
        selectedProg=null;progText.Text="Автопоиск в ROM и подпапках";
        Run("Проверка Firehose на ПК без обращения к телефону.",ct=>{
            using(var p=new Package(folder,false)){
                string file=EdlPlan.GetProgrammer(p,path,Note,ct);
                p.Verify(ct,Progress);
                Post(()=>{selectedProg=path;progText.Text=(path==null?"Авто":"Вручную")+"   /   "+Path.GetFileName(file);});
                return "Структура ELF проверена. Сверьте SHA-256 в журнале с доверенным источником.";
            }
        });
    }
    bool AllowRead(string file){
        return (bool)Invoke(new Func<bool>(()=>!active.IsCancellationRequested &&
            MessageBox.Show(this,"Загрузить в ОЗУ телефона и запросить чтение GPT?\n\n"+file+"\n\nПроверьте источник и SHA-256 в журнале. Используйте только оригинал Xiaomi для onyx. Запись требует отдельного подтверждения.",
            "Доступ к устройству",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes));
    }
    void PickTools(){
        using(var d=new OpenFileDialog{Title="Выберите оригинальный fastboot.exe из Google Platform-Tools",Filter="Google Fastboot|fastboot.exe",RestoreDirectory=true}){
            if(d.ShowDialog(this)!=DialogResult.OK)return;
            string f=Path.GetDirectoryName(d.FileName);
            if(f.StartsWith(@"\\")||!Path.GetFileName(d.FileName).Equals("fastboot.exe",StringComparison.OrdinalIgnoreCase)||
                File.Exists(Path.Combine(f,"toUnlock.bat"))||Directory.Exists(Path.Combine(f,"unlockFolder"))||File.Exists(Path.Combine(f,"flash_all.bat"))){
                MessageBox.Show(this,"Выберите отдельную локальную папку Google Platform-Tools.");return;}
            tools=f;toolsText.Text=tools;
        }
    }
    bool NeedTools(){if(tools==null)PickTools();return tools!=null;}
    bool NeedRom(bool region){
        if(folder==null)PickRom();
        if(folder==null)return false;
        if(region&&market.SelectedIndex<0){State("Сначала выберите исходный регион прошивки телефона.");return false;}
        return true;
    }
    bool QdlConsent(){
        return QdlFiles.Available||MessageBox.Show(this,"Загрузить Qualcomm QDL 2.9.1 с GitHub (2,7 МБ)? Программа сверит SHA-256. Можно положить официальный ZIP рядом с EXE.","Компонент EDL",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    }
    Qdl GetEngine(WorkDir work,CancellationToken ct){
        if(!QdlFiles.Available){State("Загружаю QDL с GitHub…");QdlFiles.Install(ct);}
        string path=QdlFiles.Local;if(!File.Exists(path))path=QdlFiles.Cache;
        string exe=QdlFiles.Extract(path,work.PathName);Note("Qualcomm QDL 2.9.1   /   SHA-256 совпадает.");
        return new Qdl(new Exec(ct),exe,Note);
    }
    void GetQdl(){
        if(!QdlConsent())return;
        Run("Проверяю Qualcomm QDL.",ct=>{using(var w=new WorkDir()){GetEngine(w,ct);return "QDL готов к работе. Аккаунт для запуска не требуется.";}}); 
    }
    void Chip(){
        if(!QdlConsent())return;
        Run("Диагностика Sahara без записи.",ct=>{using(var w=new WorkDir()){
            var q=GetEngine(w,ct);q.Identify(Usb.Wait(ct,Note));return "Ответ Sahara получен. Это не подтверждает доступ к записи.";}}); 
    }
    Android Phone(CancellationToken ct){return new Android(tools,new Exec(ct),Note);}
    void Reset(){
        Run("Удерживайте Громкость −. Жду порт 9008 до 25 секунд.",ct=>{
            Usb u=Usb.Wait(ct,Note);Sahara sh=null;
            if(QdlFiles.Available){
                using(var work=new WorkDir()){
                    var q=GetEngine(work,ct);u.Same(Usb.Scan());
                    try{q.Reset(u);}
                    catch(IOException e){Note("RESET не подтверждён. "+e.Message);}
                    return WaitBoot(ct);
                }
            }
            try{
                using(var link=new Link(u)){
                    sh=new Sahara(link,ct,Note);Note(sh.Reset()?"RESET подтверждён телефоном.":"RESET не подтверждён.");
                }
            }catch(IOException e){if(sh==null||!sh.Sent)throw;Note("Связь прервалась после команды. "+e.Message);}
            return WaitBoot(ct);
        });
    }
    string WaitBoot(CancellationToken ct){
        var watch=Stopwatch.StartNew();string last=null;bool gone=false;int left=-1;long next=0;
        while(watch.ElapsedMilliseconds<23000){
            ct.ThrowIfCancellationRequested();int sec=23-(int)watch.Elapsed.TotalSeconds;
            if(sec!=left){left=sec;State("Проверяю режим USB. Осталось "+left+" с. При появлении Fastboot отпустите кнопки.");}
            Usb u=Usb.Scan();if(last!=u.Summary){last=u.Summary;Note(last);}
            if(u.Edl.Count+u.Fast>1)return "Обнаружено несколько USB-устройств. Результат не подтверждён.";
            if(u.Edl.Count==0)gone=true;
            if(u.Fast>0&&tools==null)return "Возможен Fastboot. Проверьте экран, выберите fastboot.exe и нажмите «Проверить Fastboot».";
            if(tools!=null && u.Edl.Count==0&&watch.ElapsedMilliseconds>=next){
                next=watch.ElapsedMilliseconds+1200;Android a=Phone(ct);
                if(a.Find()!=null){
                    var d=a.Inspect(false);
                    if(d.Mode=="yes")return "Обнаружен fastbootd. Выберите «В загрузчик».";
                    return d.Mode=="no"?"Fastboot подтверждён. Модель onyx. Отпустите кнопки.":"onyx отвечает, тип загрузчика неизвестен.";
                }
            }
            ct.WaitHandle.WaitOne(230);
        }
        if(Usb.Scan().Edl.Count>0)return gone?"Телефон вернулся в 9008. Fastboot не появился.":"Телефон по-прежнему в EDL. Сохраните журнал.";
        return "Fastboot не подтверждён. Проверьте экран и драйвер Android Bootloader Interface.";
    }
    void CheckAndroid(){
        if(!NeedTools())return;
        if(!File.Exists(Path.Combine(tools,"adb.exe"))){State("Выберите папку Platform-Tools с adb.exe и fastboot.exe.");return;}
        Run("Читаю свойства Android без root и перезагрузки.",ct=>Phone(ct).AndroidReport(folder));
    }
    void CheckPhone(){if(NeedTools())Run("Читаю сведения Fastboot без записи.",ct=>Phone(ct).SlotReport());}
    void Loader(){
        if(!NeedTools())return;
        Run("Переход из ADB или fastbootd.",ct=>{
            Guard.Require(Usb.Scan().Edl.Count==0,"Для режима 9008 используйте «Перезапуск EDL».");
            Phone(ct).Loader();ct.WaitHandle.WaitOne(2000);return WaitBoot(ct);
        });
    }
    void CheckRegion(Package p,string region){
        Note("onyx   /   "+p.Build+"   /   anti "+p.Anti);
        Guard.Require(region==null||p.Region==region,"Выбран регион телефона "+region+", пакет ROM "+p.Region+". Проверьте исходную версию.");
        if(!p.HasSums)Note("В пакете нет md5sum.xml. До записи сверьте архив с источником вручную.");
    }
    bool Consent(Package p,bool edl,string info){
        return (bool)Invoke(new Func<bool>(()=>{
            if(active.IsCancellationRequested)return false;
            using(var win=new Confirm(p,edl,info)){
                if(win.ShowDialog(this)!=DialogResult.OK)return false;
                writing=true;stop.Enabled=false;usb.Text=edl?"Запись EDL":"Запись Fastboot";
                State("Не отключайте USB. Ход записи отображается в журнале.");bar.Value=0;return true;
            }
        }));
    }
    void DoEdl(int mode){
        if(!NeedRom(mode!=0)||!QdlConsent())return;
        string region=market.SelectedIndex<0?null:market.Text.Substring(0,2);
        Run("Подготовка EDL.",ct=>{
            using(var work=new WorkDir())using(var p=new Package(folder, mode!=1)){
                CheckRegion(p,region);
                if(mode==1){
                    string prog=EdlPlan.GetProgrammer(p,selectedProg,Note,ct);p.Verify(ct,Progress);
                    if(!AllowRead(prog))return "Чтение отменено.";
                    var reader=GetEngine(work,ct);
                    State("Проверяю разрешение на чтение GPT. Записи нет.");
                    var u=Usb.Wait(ct,Note);u.Same(Usb.Scan());reader.TestAccess(u,prog,work.PathName);
                    return "Firehose разрешил чтение GPT. Возможность записи ещё не подтверждена.";
                }
                var plan=new EdlPlan(p,work.PathName,selectedProg,Note,ct);
                Note("Выбрано разделов для восстановления   /   "+plan.Items.Count+". GPT, FRP, userdata и metadata исключены.");
                Note(string.Join(", ",plan.Items.Select(x=>x.Label)));
                p.Verify(ct,Progress);
                if(mode==2&&!AllowRead(plan.Programmer))return "Чтение отменено.";
                Qdl q=GetEngine(work,ct);State("Симуляция QDL без записи во флеш-память.");
                if(mode==0){q.Dry(plan);return "Пакет прошёл симуляцию QDL. Доступ телефона к записи не проверялся.";}
                q.Flash(plan,Usb.Wait(ct,Note),Usb.Scan,()=>Consent(p,true,"Разметка совпала. Выбрано разделов — "+plan.Items.Count+". GPT и userdata исключены. "+(p.HasSums?"Суммы сверены.":"Нет списка MD5.")),ct);
                Progress(100,"QDL подтвердил запись");return "QDL сообщил об окончании записи. Проверьте загрузку на телефоне.";
            }
        });
    }
    void DoFast(bool flash){
        if(!NeedRom(flash)||(flash&&!NeedTools()))return;
        string region=market.SelectedIndex<0?null:market.Text.Substring(0,2);
        Run("Проверяю пакет Fastboot.",ct=>{
            using(var p=new Package(folder)){
                CheckRegion(p,region);p.FastFiles();p.Verify(ct,Progress);
                if(!flash)return p.Build+(p.HasSums?"   /   Суммы сверены.":"   /   Проверена структура. Списка MD5 нет.");
                Guard.Require(Usb.Scan().Edl.Count==0,"Нужен Fastboot, телефон в EDL.");
                var a=Phone(ct);var phone=a.Inspect(true);phone.Check(p);
                if(!Consent(p,false,phone.Description+(p.HasSums?". Суммы сверены.":". Нет MD5.")))return "Запись отменена.";
                a.Flash(phone,p,Progress);Progress(100,"Готово");return "Команды Fastboot подтверждены. Проверьте загрузку системы.";
            }
        });
    }
}
}

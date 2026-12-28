using System;
using System.IO;
using System.Threading;
using System.Linq;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Collections.Generic;
namespace Onyx {
internal sealed class Phone{
    internal string Id,Mode,Lock,Slot,Crc;
    internal uint? Anti;
    internal readonly Dictionary<string,long> Layout=new Dictionary<string,long>();
    internal string Description{
        get{return "onyx   /   "+(Mode=="no"?"Fastboot":Mode=="yes"?"fastbootd":"режим ?")+"   /   загрузчик "+
            (Lock=="yes"?"открыт":Lock=="no"?"закрыт":"?")+"   /   слот "+(Slot??"?")+"   /   anti "+(Anti.HasValue?Anti.ToString():"?");}
    }
    internal void Check(Package pkg){
        Guard.Require(Mode=="no","Для прошивки нужен Fastboot загрузчика. В fastbootd выберите «В загрузчик».");
        Guard.Require(Lock=="yes","Разблокировка не подтверждена.");
        Guard.Require(Anti.HasValue && Anti.Value<=pkg.Anti,"Индекс защиты от отката неизвестен или выше индекса ROM.");
        Guard.Require(Crc=="0"||Crc=="1","Не подтверждён режим CRC.");
        foreach(string name in Android.Parts){
            long size;Guard.Require(Layout.TryGetValue(name,out size) && size>=new FileInfo(Path.Combine(pkg.Images,name.Substring(0,name.Length-2)+".img")).Length,
                "Размер раздела "+name+" не подтверждён.");
        }
    }
}
internal sealed class Android{
    readonly string folder;readonly IExec exec;readonly Action<string> log;
    internal static readonly string[] Parts={"vbmeta_a","vbmeta_b","pvmfw_a","pvmfw_b"};
    internal Android(string dir,IExec client,Action<string> log){
        if(string.IsNullOrEmpty(dir))throw new InvalidOperationException("Выберите fastboot.exe из Google Platform-Tools.");
        folder=dir;exec=client;this.log=log;
    }
    Reply Tool(bool adb,bool write,params string[] args){
        return exec.Run(Path.Combine(folder,adb?"adb.exe":"fastboot.exe"),args,write,write?log:null,11000);
    }
    internal static string Single(string result,bool adb){
        var lines=result.Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries).Select(l=>l.Trim())
            .Where(s=>s.Length>0 && !(adb&&(s=="List of devices attached"||s.StartsWith("* daemon")))).ToArray();
        if(lines.Length==0)return null;
        Guard.Require(lines.Length==1,"Подключите один телефон.");
        var m=Regex.Match(lines[0],@"^([a-zA-Z0-9][a-zA-Z0-9._-]{0,119})\s+(\w+)$");
        Guard.Require(m.Success&&m.Groups[2].Value==(adb?"device":"fastboot"),adb?"Нет разрешённого ADB по USB.":"Неоднозначный ответ Fastboot.");
        return m.Groups[1].Value;
    }
    internal string Find(){return Single(Tool(false,false,"devices").Must("Поиск Fastboot"),false);}
    internal static string Value(Reply r,string name){
        if(!r.Ok)return null;
        var found=Regex.Matches(r.Text,@"(?im)^[ \t]*(?:\(bootloader\)[ \t]*)?"+Regex.Escape(name)+@"[ \t]*:[ \t]*([a-zA-Z0-9_.-]+)[ \t]*\r?$");
        return found.Count==1?found[0].Groups[1].Value.ToLowerInvariant():null;
    }
    Reply Query(string id,string name){return Tool(false,false,"-s",id,"getvar",name);}
    string Get(string id,string name){return Value(Query(id,name),name);}
    internal Phone Inspect(bool full){
        string id=Find();Guard.Require(id!=null,"Fastboot не найден. Проверьте драйвер Android Bootloader Interface.");
        Guard.Require(Get(id,"product")=="onyx","Fastboot не подтвердил модель onyx.");
        var d=new Phone{Id=id,Mode=Get(id,"is-userspace")};
        if(!full||d.Mode=="yes")return d;
        d.Lock=Get(id,"unlocked");
        if(d.Lock==null){
            string state=Value(Tool(false,false,"-s",id,"oem","device-info"),"Device unlocked");
            if(state=="true")d.Lock="yes";if(state=="false")d.Lock="no";
        }
        d.Slot=Get(id,"current-slot");uint n;
        if(uint.TryParse(Get(id,"anti"),NumberStyles.None,CultureInfo.InvariantCulture,out n))d.Anti=n;
        var r=Query(id,"crc");d.Crc=Value(r,"crc");
        if(d.Crc==null&&Regex.IsMatch(r.Text,@"(?im)unknown variable|variable not found|not supported|variable does not exist|not implemented|^crc:\s*$"))d.Crc="0";
        foreach(string part in Parts){
            string v=Get(id,"partition-size:"+part);if(v==null)continue;long bytes;bool hex=v.StartsWith("0x");
            if(long.TryParse(hex?v.Substring(2):v,hex?NumberStyles.HexNumber:NumberStyles.None,CultureInfo.InvariantCulture,out bytes)&&bytes>0)d.Layout.Add(part,bytes);
        }
        log(d.Description);log("Разделы vbmeta и pvmfw в обоих слотах   /   подтверждено "+d.Layout.Count+" из 4.");
        return d;
    }
    string Prop(string id,string name){
        var r=Tool(true,false,"-s",id,"shell","getprop",name);
        string v=r.Ok?r.Text.Trim():"";
        return Regex.IsMatch(v,@"\A[A-Za-z0-9._-]{1,100}\z")?v:"?";
    }
    internal string AndroidReport(string rom){
        Guard.Require(Find()==null,"Обнаружен Fastboot. Для него выберите «Проверить Fastboot».");
        string id=Single(Tool(true,false,"devices").Must("Поиск ADB"),true);
        Guard.Require(id!=null,"Включите отладку по USB и подтвердите доступ на экране телефона.");
        Guard.Require(Prop(id,"ro.product.device")=="onyx","ADB не подтвердил модель onyx.");
        string suffix=Prop(id,"ro.boot.slot_suffix");
        string slot=suffix=="_a"?"A":suffix=="_b"?"B":"?";
        string build=Prop(id,"ro.build.version.incremental");
        string locked=Prop(id,"ro.boot.flash.locked");
        string boot=Prop(id,"sys.boot_completed");
        string avb=Prop(id,"ro.boot.verifiedbootstate");
        Guard.Require(Single(Tool(true,false,"devices").Must("Проверка ADB"),true)==id,"Изменилось подключение ADB.");
        log("onyx   /   "+build+"   /   запущенный слот "+slot);
        log("Загрузчик по данным Android   /   "+(locked=="0"?"открыт":locked=="1"?"закрыт":"?")+"   /   Verified Boot "+avb);
        log("Загрузка Android завершена   /   "+(boot=="1"?"да":"не подтверждено"));
        var m=Regex.Match(build,@"^OS[0-9]+(?:\.[0-9]+){3}\.[A-Z]OL(MI|EU|RU|TR|ID|TW|JP)XM$");
        if(m.Success)log("Регион установленной сборки   /   "+m.Groups[1].Value+"   /   заводской регион не проверен");
        if(rom!=null){
            using(var pkg=new Package(rom,false)){
                log("Выбранная ROM   /   "+pkg.Build);
                if(m.Success && pkg.Region!=m.Groups[1].Value)return "Регионы установленной и выбранной прошивки различаются. Остановитесь. Слот не меняйте.";
                log(build==pkg.Build?"Номера сборок совпадают.":"Совпадение сборок не подтверждено. Не смешивайте образы.");
            }
        }
        log("Состояние второго слота по этим свойствам Android определить нельзя. Сохраните журнал перед изменениями.");
        return "Запущенный слот "+slot+". Не переключайте слот вручную в OrangeFox. Для проверки флагов A/B нужен Fastboot.";
    }
    internal static string Flags(string successful,string bad,string retries){
        string state=bad=="yes"?"помечен незагрузочным":
            successful=="no"?"успешная загрузка не подтверждена":
            successful=="yes"&&bad=="no"?"есть отметка успешной загрузки":"недостаточно данных";
        return state+"   /   successful="+(successful??"?")+"   /   unbootable="+(bad??"?")+"   /   retry="+(retries??"?");
    }
    internal string SlotReport(){
        var d=Inspect(true);
        if(d.Mode!="no")return "Для чтения флагов A/B нужен Fastboot загрузчика. Слот не меняйте.";
        var rows=new List<string>();
        foreach(string slot in new[]{"a","b"}){
            rows.Add("Слот "+slot.ToUpperInvariant()+"   /   "+Flags(Get(d.Id,"slot-successful:"+slot),
                Get(d.Id,"slot-unbootable:"+slot),Get(d.Id,"slot-retry-count:"+slot)));
        }
        Guard.Require(Find()==d.Id && Get(d.Id,"current-slot")==d.Slot,"Изменилось устройство или активный слот.");
        foreach(string row in rows)log(row);
        return "Активный слот "+(d.Slot??"?")+". Флаги A/B в журнале. Они не гарантируют загрузку. Слот вручную не меняйте.";
    }
    internal void Loader(){
        if(Find()!=null){
            var d=Inspect(false);Tool(false,false,"-s",d.Id,"reboot","bootloader").Must("Перезапуск");
        }else{
            string id=Single(Tool(true,false,"devices").Must("Поиск ADB"),true);
            Guard.Require(id!=null,"Нет доступного ADB. Для 9008 нажмите «Перезапуск EDL».");
            Guard.Require(Tool(true,false,"-s",id,"shell","getprop","ro.product.device").Must("Модель")=="onyx","ADB не подтвердил onyx.");
            Tool(true,false,"-s",id,"reboot","bootloader").Must("Команда ADB");
        }
    }
    internal void Flash(Phone confirmed,Package pkg,Action<int,string> progress){
        var p=Inspect(true);p.Check(pkg);
        Guard.Require(p.Id==confirmed.Id && p.Slot==confirmed.Slot && p.Anti==confirmed.Anti && p.Crc==confirmed.Crc && pkg.Verified,"Изменилось состояние телефона или пакета.");
        Step[] plan=pkg.Steps.Skip(p.Crc=="1"?0:2).ToArray();
        for(int i=0;i<plan.Length;i++){
            Guard.Require(Find()==p.Id,"Изменилось USB-устройство. Запись остановлена.");
            var step=plan[i];var args=new List<string>{"-s",p.Id,step.Op};
            if(step.Target!="")args.Add(step.Target);
            if(step.FileName!="")args.Add(Path.Combine(pkg.Images,step.FileName));
            string msg="Шаг "+(i+1)+" из "+plan.Length+"   /   "+step.Title;
            progress(100*i/plan.Length,msg);log(msg);
            string reply=Tool(false,true,args.ToArray()).Must(step.Title);
            Guard.Require(Regex.IsMatch(reply,@"(?i)\bOKAY\b"),"Нет подтверждения операции "+step.Title+".");
        }
    }
}
}

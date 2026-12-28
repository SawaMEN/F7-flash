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

using System;
using System.IO;
using System.Net;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Text;
using System.Text.RegularExpressions;
namespace Onyx {
internal sealed class Reply{
    internal int Code;internal string Text;
    internal bool Ok{get{return Code==0&&!Regex.IsMatch(Text,@"(?im)^[ \t]*(FAILED\b|fastboot: error|ERR:|error:)");}}
    internal string Must(string op){
        if(!Ok)throw new IOException(op+". "+(Text.Length<500?Text:Text.Substring(Text.Length-500)));
        return Text;
    }
}
internal interface IExec{Reply Run(string exe,string[] args,bool write,Action<string> echo,int timeout);}
internal sealed class Exec:IExec{
    readonly CancellationToken token;
    internal Exec(CancellationToken token){this.token=token;}
    static string Quote(string arg){
        Guard.Require(!string.IsNullOrEmpty(arg) && arg.IndexOfAny(new[]{'"','\r','\n','\0'})<0 && !arg.EndsWith("\\"),"Недопустимый аргумент.");
        return "\""+arg+"\"";
    }
    public Reply Run(string exe,string[] args,bool write,Action<string> echo,int timeout){
        Guard.Regular(exe);
        if(!write)token.ThrowIfCancellationRequested();
        using(var p=new Process()){
            p.StartInfo=new ProcessStartInfo{FileName=exe,WorkingDirectory=Path.GetDirectoryName(exe),
                Arguments=string.Join(" ",args.Select(Quote)),UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
            p.StartInfo.EnvironmentVariables.Remove("ANDROID_SERIAL");p.StartInfo.EnvironmentVariables.Remove("ANDROID_PRODUCT_OUT");
            var buffer=new StringBuilder();
            DataReceivedEventHandler read=(s,e)=>{
                if(string.IsNullOrWhiteSpace(e.Data))return;
                lock(buffer){
                    buffer.AppendLine(e.Data);
                    if(buffer.Length>1000000)buffer.Remove(0,100000);
                }
                if(echo!=null)echo(e.Data);
            };
            p.OutputDataReceived+=read;p.ErrorDataReceived+=read;
            p.Start();p.BeginOutputReadLine();p.BeginErrorReadLine();
            var timer=Stopwatch.StartNew();
            while(!p.WaitForExit(150)){
                if(write)continue; // Do not kill an in-progress flash.
                if(!token.IsCancellationRequested && timer.ElapsedMilliseconds<timeout)continue;
                try{p.Kill();}catch(InvalidOperationException){}
                p.WaitForExit();token.ThrowIfCancellationRequested();
                throw new TimeoutException("Нет ответа "+Path.GetFileName(exe)+". Проверьте драйвер, кабель и состояние 9008.");
            }
            p.WaitForExit();
            lock(buffer)return new Reply{Code=p.ExitCode,Text=buffer.ToString().Trim()};
        }
    }
}
internal sealed class WorkDir:IDisposable{
    internal readonly string PathName;
    internal WorkDir(){
        PathName=Path.Combine(Path.GetTempPath(),"Onyx-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(PathName);
    }
    public void Dispose(){try{Directory.Delete(PathName,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
}
internal static class QdlFiles{
    internal const string Name="qdl-binary-windows-x64-v2.9.1.zip";
    internal const string Url="https://github.com/qualcomm/qdl/releases/download/v2.9.1/"+Name;
    const string Digest="5fdc8adffe46cc4a9f37dbbe91a8c91d0cc26befb3fe67f9609046a254a471d6";
    internal static string Local {get{return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Name);}}
    internal static string Cache {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OnyxRecovery",Name);}}
    internal static bool Available {get{return File.Exists(Local)||File.Exists(Cache);}}
    internal static void Check(byte[] zip){Guard.Require(zip.Length==2656236 && Guard.Hash(zip)==Digest,"Хеш пакета QDL отличается от официального выпуска 2.9.1. Запуск запрещён.");}
    internal static void Install(CancellationToken token){
        var req=(HttpWebRequest)WebRequest.Create(Url);
        req.UserAgent="OnyxRecovery/1.1.1";req.Timeout=30000;req.ReadWriteTimeout=30000;
        using(token.Register(()=>req.Abort()))
        using(var reply=req.GetResponse())
        using(var stream=reply.GetResponseStream())
        using(var mem=new MemoryStream()){
            Guard.Require(reply.ResponseUri.Scheme=="https","Недопустимое перенаправление.");
            var b=new byte[65536];int n;
            while((n=stream.Read(b,0,b.Length))>0){token.ThrowIfCancellationRequested();mem.Write(b,0,n);Guard.Require(mem.Length<=2656236,"Превышен размер ZIP.");}
            byte[] data=mem.ToArray();Check(data);
            Directory.CreateDirectory(Path.GetDirectoryName(Cache));File.WriteAllBytes(Cache,data);
        }
    }
    internal static string Extract(string path,string folder){
        Guard.Require(new FileInfo(path).Length==2656236,"Неполный ZIP QDL.");
        byte[] zip=File.ReadAllBytes(path);Check(zip);
        using(var archive=new ZipArchive(new MemoryStream(zip),ZipArchiveMode.Read)){
            foreach(var e in archive.Entries){
                if(e.Name.Length==0)continue;
                Guard.Require(Regex.IsMatch(e.Name,@"\A(?:qdl\.exe|[A-Za-z0-9._-]+\.dll)\z"),"Неожиданное имя в пакете QDL.");
                using(var input=e.Open())using(var output=new FileStream(Path.Combine(folder,e.Name),FileMode.CreateNew,FileAccess.Write))input.CopyTo(output);
            }
        }
        string exe=Path.Combine(folder,"qdl.exe");Guard.Regular(exe);return exe;
    }
}
internal sealed class Qdl{
    readonly IExec exec;readonly string exe;readonly Action<string> log;
    internal Qdl(IExec exec,string exe,Action<string> log){this.exec=exec;this.exe=exe;this.log=log;}
    internal static string Serial(Usb usb){usb.Only();return @"--serial=\\.\"+usb.Port;}
    internal static string Reason(Reply r){
        if(Regex.IsMatch(r.Text,@"(?i)signature verification failed|image authentication failed|image verification failed|invalid signature|status 0x21\b"))
            return "Телефон отверг программатор. Возможны несовместимая версия, подпись или защита от отката.";
        if(Regex.IsMatch(r.Text,@"(?i)authentication (?:is )?(required|failed)|authorization (?:is )?(required|failed)|only nop and sig|not authorized|need(?:s)? (?:to )?auth|signature (?:is )?required|requires? auth|auth(?:entication)? error"))
            return "Запрошена авторизация производителя. Операция остановлена, обход не выполняется.";
        if(!r.Ok){
            if(Regex.IsMatch(r.Text,@"(?i)access is denied|permission denied|access denied"))return "Доступ к порту или файлу запрещён. Закройте другие программы и проверьте права доступа.";
            if(Regex.IsMatch(r.Text,@"(?i)timed? ?out|timeout"))return "Истекло время ожидания ответа. Код "+r.Code+". Проверьте подключение USB и журнал.";
            if(Regex.IsMatch(r.Text,@"(?i)failed to (?:open|initialize) (?:ufs|storage)|ufs initialization failed"))return "Firehose сообщил об ошибке инициализации UFS. Проверьте совместимость программатора.";
            if(Regex.IsMatch(r.Text,@"(?i)sahara"))return "Не завершён обмен Sahara. Проверьте программатор, питание и USB. Это не доказывает требование аккаунта.";
            if(Regex.IsMatch(r.Text,@"(?i)firehose|NAK"))return "Firehose не подтвердил операцию. Точную причину смотрите в журнале.";
            return "Ошибка QDL. Код "+r.Code+". Подробности в журнале.";
        }
        return null;
    }
    Reply Call(string[] args,bool write,bool dry,int limit){
        var r=exec.Run(exe,args,write,line=>{
            if(!dry||Regex.IsMatch(line,@"(?i)ERR:|WARN:|partition[s]? \("))
                log((dry?"Симуляция   /   ":"")+Regex.Replace(line,@"(?i)(serial(?: number)?|pk hash|hwid|serial_num)\s*[:=].*","$1 [скрыто]"));
        },limit);
        string error=Reason(r);if(error!=null)throw new IOException(error);
        return r;
    }
    internal void Reset(Usb usb){
        Call(new[]{"reset","--backend=qud",Serial(usb)},false,false,24000);
    }
    internal void Identify(Usb usb){
        Call(new[]{"chipinfo","--backend=qud",Serial(usb)},false,false,24000);
    }
    internal string[] Commands(EdlPlan plan,Usb usb){
        var a=new List<string>{"--storage=ufs","--include="+plan.Rom.Images};
        if(usb==null)a.Add("--dry-run");else{a.Add("--backend=qud");a.Add(Serial(usb));}
        a.Add(plan.Programmer);a.Add(plan.Xml);return a.ToArray();
    }
    internal void Dry(EdlPlan plan){
        Guard.Require(plan.Rom.Verified,"ROM не проверена.");
        var r=Call(Commands(plan,null),false,true,180000);
        Guard.Require(r.Text.Contains("dry-run") && r.Text.Contains("flashed"),"QDL не подтвердил симуляцию.");
        log("Локальная проверка QDL окончена. На телефон ничего не записано.");
    }
    internal void TestAccess(Usb usb,string prog,string folder){
        string path=Path.Combine(folder,"check.gpt");
        Call(new[]{"--backend=qud",Serial(usb),"--storage=ufs","--skip-reset",prog,"read","0/0+6",path},false,false,65000);
        Guard.Require(File.Exists(path) && new FileInfo(path).Length==24576,"Нет данных разметки от Firehose.");
        Gpt.Match(File.ReadAllBytes(path),new Region[0]);
    }
    internal void ReadLayout(EdlPlan plan,Usb usb,string folder){
        var args=new List<string>{"--backend=qud",Serial(usb),"--storage=ufs","--skip-reset",plan.Programmer};
        foreach(uint unit in plan.Units){
            args.Add("read");args.Add(unit+"/0+6");args.Add(Path.Combine(folder,"disk"+unit+".gpt"));
        }
        log("Передаю штатный Firehose в ОЗУ. Запрашиваю только первые 6 секторов каждой используемой области UFS.");
        Call(args.ToArray(),false,false,75000);
        foreach(uint u in plan.Units){
            string path=Path.Combine(folder,"disk"+u+".gpt");
            Guard.Require(File.Exists(path) && new FileInfo(path).Length==24576,"Нет полного ответа GPT для LUN "+u+".");
            Gpt.Match(File.ReadAllBytes(path),plan.Items.Where(x=>x.Lun==u));
        }
        log("Таблицы разделов прошли проверку CRC. Все выбранные адреса и размеры совпали.");
    }
    internal void Flash(EdlPlan plan,Usb usb,Func<Usb> scan,Func<bool> confirm,CancellationToken cancel){
        using(var manifest=new FileStream(plan.Xml,FileMode.Open,FileAccess.Read,FileShare.Read)){
            Dry(plan);cancel.ThrowIfCancellationRequested();usb.Same(scan());
            string tmp=Path.GetDirectoryName(plan.Xml);
            ReadLayout(plan,usb,tmp);
            cancel.ThrowIfCancellationRequested();usb.Same(scan());
            if(!confirm())throw new OperationCanceledException();
            cancel.ThrowIfCancellationRequested();usb.Same(scan());
            Guard.Require(plan.Rom.Verified,"Файлы закрыты.");
            log("Запись EDL началась. Не отключайте телефон.");
            var r=Call(Commands(plan,usb),true,false,0);
            Guard.Require(!r.Text.Contains("dry-run") && Regex.IsMatch(r.Text,@"(?i)flashed [1-9]\d* partitions?\b"),"Нет подтверждения записи от QDL. Проверьте журнал.");
        }
    }
}
}

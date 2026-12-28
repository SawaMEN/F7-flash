using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Collections.Generic;
using System.Threading;
namespace Onyx {
internal static class Guard{
    internal static void Require(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    internal static void Regular(string path){
        if(!File.Exists(path) && !Directory.Exists(path))throw new FileNotFoundException("Не найден "+Path.GetFileName(path)+".");
        Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,"Ссылка вместо файла или каталога.");
    }
    internal static string Hash(byte[] bytes){
        using(var sha=SHA256.Create())return Hex(sha.ComputeHash(bytes));
    }
    internal static string Hex(byte[] b){return BitConverter.ToString(b).Replace("-","").ToLowerInvariant();}
    internal static string Text(string file){
        Regular(file);Require(new FileInfo(file).Length<=2097152,"Слишком большой файл описания.");
        return File.ReadAllText(file);
    }
    internal static XmlDocument Document(string file){
        string text=Text(file);var doc=new XmlDocument{XmlResolver=null};
        using(var x=XmlReader.Create(new StringReader(text),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2097152}))doc.Load(x);
        return doc;
    }
    internal static uint Number(string val){
        uint v;Require(uint.TryParse(val,NumberStyles.None,CultureInfo.InvariantCulture,out v),"Недопустимое число в описании ROM.");return v;
    }
    internal static long Sparse(Stream s){
        var b=new BinaryReader(s,Encoding.UTF8,true);
        Require(s.Length>=28 && b.ReadUInt32()==0xed26ff3a && b.ReadUInt16()==1,"Файл sparse повреждён.");
        b.ReadUInt16();int h=b.ReadUInt16(),ch=b.ReadUInt16();
        uint size=b.ReadUInt32(),blocks=b.ReadUInt32(),chunks=b.ReadUInt32();
        Require(h>=28 && ch>=12 && size==4096 && chunks>=1 && chunks<=1000000 && blocks!=0,"Некорректный заголовок sparse.");
        s.Position=h;ulong output=0;
        for(int i=0;i<chunks;i++){
            long pos=s.Position;Require(pos+ch<=s.Length,"Обрезан заголовок блока.");
            int kind=b.ReadUInt16();b.ReadUInt16();uint count=b.ReadUInt32(),len=b.ReadUInt32();
            Require(kind>=0xcac1 && kind<=0xcac4,"Неподдерживаемый тип блока.");
            long payload=kind==0xcac1?(long)count*size:kind==0xcac3?0:4;
            Require(len==payload+ch && pos+len<=s.Length,"Некорректная длина блока.");
            if(kind!=0xcac4)output+=count;s.Position=pos+len;
        }
        Require(s.Position==s.Length && output==blocks,"Неполный sparse-образ.");
        return (long)blocks*size;
    }
}
internal sealed class Step{
    internal string Op,Target,FileName;
    internal string Title{get{return (Op+" "+Target).Trim();}}
}
internal sealed class Package:IDisposable{
    const string PatternHash="3e7cc50eca6f11484f9277bd52189e043d8fce659ea5dca0ee9238a1313de7a1";
    internal string Root,Images,Build,Region;
    internal uint Anti;
    internal Step[] Steps;
    readonly Dictionary<string,FileStream> held=new Dictionary<string,FileStream>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> sums=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    internal bool HasSums{get{return sums.Count>0;}}
    internal bool Verified{get;private set;}
    internal static string Metadata(string doc){
        MatchCollection devices=Regex.Matches(doc,@"(?m)^device=([^\r\n]+)\r?$"), versions=Regex.Matches(doc,@"(?m)^build_number=([^\r\n]+)\r?$");
        Guard.Require(devices.Count==1 && devices[0].Groups[1].Value=="onyx" && versions.Count==1,"В misc.txt не подтверждён onyx.");
        string name=versions[0].Groups[1].Value;
        Guard.Require(Regex.IsMatch(name,@"^OS[0-9]+(?:\.[0-9]+){3}\.[A-Z]OL(MI|EU|RU|TR|ID|TW|JP)XM$"),"ROM не соответствует 25053PC47G. Не используйте CN и IN.");
        return name;
    }
    internal static Step[] Parse(string text){
        var lines=text.Split('\n').Select(l=>l.Trim()).Where(l=>l.Length>0 && !l.StartsWith("::")).ToArray();
        Guard.Require(Guard.Hash(Encoding.UTF8.GetBytes(string.Join("\n",lines)+"\n"))==PatternHash,
            "План flash_all.bat не распознан. Запись отключена. Для диагностики EDL выберите «Проверить доступ».");
        var result=new List<Step>();
        foreach(var line in lines){
            if(!line.StartsWith("fastboot %* ")||line.StartsWith("fastboot %* getvar "))continue;
            string cmd=line.Split(new[]{"||"},StringSplitOptions.None)[0].Trim();
            var m=Regex.Match(cmd,@"^fastboot %\* (flash|erase|set_active|reboot)(?: ([a-z0-9_-]+))?(?: %~dp0images[/\\]([a-zA-Z0-9_-]+\.[a-zA-Z0-9]+))?$");
            Guard.Require(m.Success,"Неизвестная команда.");
            result.Add(new Step{Op=m.Groups[1].Value,Target=m.Groups[2].Value,FileName=m.Groups[3].Value});
        }
        Guard.Require(result.Count==54 && result[0].Target=="crclist" && result[1].Target=="sparsecrclist" && result.Last().Op=="reboot","Неполный план.");
        return result.ToArray();
    }
    internal Package(string root, bool requireFastbootPlan = true){
        Root=Path.GetFullPath(root);Images=Path.Combine(Root,"images");
        Guard.Require(Images.Length<190 && !Root.StartsWith(@"\\") && !Root.Any(c=>c>127),@"Распакуйте ROM в короткий локальный путь латиницей, например C:\Onyx.");
        for(var d=new DirectoryInfo(Images);d!=null;d=d.Parent)Guard.Regular(d.FullName);
        Build=Metadata(Guard.Text(Path.Combine(Root,"misc.txt")));Region=Build.Substring(Build.Length-4,2);
        Steps=requireFastbootPlan ? Parse(Guard.Text(Path.Combine(Root,"flash_all.bat"))) : new Step[0];
        string list=Path.Combine(Root,"md5sum.xml");
        if(File.Exists(list)){
            foreach(XmlElement el in Guard.Document(list).SelectNodes("/root/digests/digest")){
                string name=el.GetAttribute("name"),sum=el.InnerText.Trim().ToLowerInvariant();
                Guard.Require(!sums.ContainsKey(name)&&Regex.IsMatch(sum,"^[a-f0-9]{32}$"),"Некорректный md5sum.xml.");sums.Add(name,sum);
            }
            Guard.Require(HasSums,"Пустой md5sum.xml.");
        }
        string anti=Path.Combine(Images,"anti_version.txt");
        if(File.Exists(anti))Anti=Guard.Number(Guard.Text(anti).Trim());
        else Guard.Require(!sums.ContainsKey("anti_version.txt"),"Отсутствует anti_version.txt.");
    }
    internal FileStream Hold(string name){Guard.Require(name==Path.GetFileName(name),"Недопустимый путь.");return HoldPath(Path.Combine(Images,name));}
    internal FileStream HoldPath(string path){
        string name=Path.GetFileName(path);
        Guard.Require(Regex.IsMatch(name,@"\A[a-zA-Z0-9_-]+\.[a-zA-Z0-9]+\z"),"Недопустимое имя файла.");
        FileStream s;
        if(!held.TryGetValue(name,out s)){
            Guard.Regular(path);
            s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            held.Add(name,s);Verified=false;
            Guard.Require(s.Length>0 && (name!="super.img" || s.Length>=1073741824),"Обрезан файл "+name);
        }
        Guard.Require(string.Equals(s.Name,Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase),"Два разных файла с именем "+name);
        s.Position=0;return s;
    }
    internal void FastFiles(){
        foreach(var op in Steps)if(op.FileName.Length>0)Hold(op.FileName);
    }
    internal void Verify(CancellationToken ct,Action<int,string> progress){
        Verified=false;
        if(File.Exists(Path.Combine(Images,"anti_version.txt")))Hold("anti_version.txt");
        Guard.Require(held.Count>0,"Нет файлов для проверки.");
        long total=held.Values.Sum(x=>x.Length),done=0;int last=-1;var block=new byte[1048576];
        foreach(var p in held){
            ct.ThrowIfCancellationRequested();
            var f=p.Value;f.Position=0;string name=p.Key;
            if(name=="boot.img" || name=="vendor_boot.img" || name=="init_boot.img"){
                var head=new byte[8];
                Guard.Require(f.Length>=1048576 && f.Read(head,0,8)==8 && Encoding.ASCII.GetString(head)==(name=="vendor_boot.img"?"VNDRBOOT":"ANDROID!"),"Повреждён заголовок "+name);
            }
            if(name=="super.img")Guard.Sparse(f);
            f.Position=0;
            if(HasSums){
                Guard.Require(sums.ContainsKey(name),"В списке MD5 отсутствует "+name);
                using(var hash=MD5.Create()){
                    int n;while((n=f.Read(block,0,block.Length))>0){
                        ct.ThrowIfCancellationRequested();hash.TransformBlock(block,0,n,block,0);done+=n;
                        int pc=(int)(done*100/total);if(last!=pc){last=pc;progress(pc,name);}
                    }
                    hash.TransformFinalBlock(block,0,0);
                    Guard.Require(Guard.Hex(hash.Hash)==sums[name],"Не совпала сумма "+name);
                }
            }
        }
        ct.ThrowIfCancellationRequested();Verified=true;
        progress(100,HasSums?"Суммы MD5 совпали":"Проверена структура. Списка MD5 нет.");
    }
    public void Dispose(){Verified=false;foreach(var f in held.Values)f.Dispose();held.Clear();}
}
}

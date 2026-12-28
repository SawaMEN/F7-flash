using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Globalization;
using System.Collections.Generic;
namespace Onyx {
// Validate the existing primary UFS GPT. No GPT, LUN provisioning or patch writes.
internal sealed class Region{
    internal string Label,FileName;
    internal uint Lun,Start,Count;
    internal bool Sparse;
}
internal static class Gpt{
    internal static uint Crc(byte[] b,int at,int len){
        uint v=0xffffffff;
        for(int i=at;i<at+len;i++){
            v^=b[i];for(int j=0;j<8;j++)v=(v>>1)^((v&1)==1?0xedb88320u:0);
        }
        return ~v;
    }
    static uint U32(byte[] b,int p){return BitConverter.ToUInt32(b,p);}
    static ulong U64(byte[] b,int p){return BitConverter.ToUInt64(b,p);}
    internal static void Match(byte[] data,IEnumerable<Region> required){
        const int h=4096,entries=8192;
        Guard.Require(data.Length==24576 && Encoding.ASCII.GetString(data,h,8)=="EFI PART","Не получена основная GPT UFS.");
        uint length=U32(data,h+12);
        Guard.Require(length>=92 && length<=4096 && U64(data,h+24)==1 && U64(data,h+72)==2,"Неизвестный формат GPT.");
        byte[] head=data.Skip(h).Take((int)length).ToArray();Array.Clear(head,16,4);
        Guard.Require(Crc(head,0,head.Length)==U32(data,h+16),"Неверная CRC заголовка GPT.");
        uint n=U32(data,h+80),stride=U32(data,h+84);
        Guard.Require(n>=1 && n<=128 && stride==128 && Crc(data,entries,(int)n*128)==U32(data,h+88),"Ошибка CRC или размера таблицы GPT.");
        ulong first=U64(data,h+40),last=U64(data,h+48);
        Guard.Require(first>=2+(n*128+4095)/4096 && last>=first && last<U64(data,h+32),"Некорректные границы UFS.");
        var ranges=new List<Tuple<ulong,ulong>>();
        var names=new Dictionary<string,Tuple<ulong,ulong>>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<n;i++){
            int p=entries+i*128;
            if(data.Skip(p).Take(16).All(b=>b==0))continue;
            string name=Encoding.Unicode.GetString(data,p+56,72).TrimEnd('\0');
            ulong start=U64(data,p+32),end=U64(data,p+40);
            Guard.Require(start>=first && end>=start && end<=last && !ranges.Any(x=>x.Item1<=end&&start<=x.Item2),"Ошибка расположения разделов GPT.");
            var range=Tuple.Create(start,end);ranges.Add(range);
            if(name.Length==0)continue;
            Guard.Require(!names.ContainsKey(name),"Повтор раздела "+name);names.Add(name,range);
        }
        foreach(Region r in required){
            Tuple<ulong,ulong> range;
            Guard.Require(names.TryGetValue(r.Label,out range) && range.Item1==r.Start && range.Item2+1==(ulong)r.Start+r.Count,
                "Разметка телефона отличается от ROM. Остановлено до записи раздела "+r.Label+".");
        }
    }
}

internal sealed class EdlPlan{
    internal readonly List<Region> Items=new List<Region>();
    internal readonly string Programmer;
    internal readonly Package Rom;
    internal readonly string Xml;
    internal IEnumerable<uint> Units {get{return Items.Select(x=>x.Lun).Distinct().OrderBy(x=>x);}}
    internal static Dictionary<string,string> Allowed(IEnumerable<Step> steps){
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var step in steps){
            if(step.Op!="flash" || new[]{"metadata","userdata","crclist","sparsecrclist","misc","logfs","rescue","countrycode_ab","xbl_sc_test_mode"}.Contains(step.Target))continue;
            if(step.Target.EndsWith("_ab",StringComparison.Ordinal)){
                string label=step.Target.Substring(0,step.Target.Length-2);
                result.Add(label+"a",step.FileName);result.Add(label+"b",step.FileName);
            }else result.Add(step.Target,step.FileName);
        }
        return result;
    }
    internal static Region Select(XmlElement e,uint u,Dictionary<string,string> allowed){
        string name=e.GetAttribute("filename"),label=e.GetAttribute("label"),known;
        if(name.Length==0 || !allowed.TryGetValue(label,out known))return null;
        Guard.Require(name.Equals(known,StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(label,@"^[a-zA-Z0-9_-]+$"),
            "Образ не соответствует разделу "+label+".");
        Guard.Require(e.GetAttribute("file_sector_offset")=="0" && e.GetAttribute("SECTOR_SIZE_IN_BYTES")=="4096" &&
            Guard.Number(e.GetAttribute("physical_partition_number"))==u,"Несовместимый сектор или LUN.");
        string sparse=e.GetAttribute("sparse").ToLowerInvariant();
        Guard.Require(sparse=="true"||sparse=="false","Нет описания типа образа.");
        var item=new Region{Label=label,FileName=known,Lun=u,Start=Guard.Number(e.GetAttribute("start_sector")),
            Count=Guard.Number(e.GetAttribute("num_partition_sectors")),Sparse=sparse=="true"};
        Guard.Require(item.Start>=6 && item.Count>0 && (ulong)item.Start+item.Count<=uint.MaxValue,"Повреждён диапазон раздела.");
        return item;
    }
    static bool IsProgrammer(string path){
        return Regex.IsMatch(Path.GetFileName(path),@"\Aprog_(?:ufs_)?firehose(?:_ddr)?\.m?elf\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }
    static string Discover(string root,Action<string> log,System.Threading.CancellationToken token){
        var pending=new Stack<string>();pending.Push(root);
        var found=new List<string>();int count=0;
        while(pending.Count>0){
            string dir=pending.Pop();Guard.Regular(dir);
            foreach(string path in Directory.EnumerateFileSystemEntries(dir)){
                token.ThrowIfCancellationRequested();
                Guard.Require(++count<=20000,"Слишком много файлов. Выберите папку одной прошивки.");
                var flags=File.GetAttributes(path);
                if((flags&FileAttributes.ReparsePoint)!=0)continue;
                if((flags&FileAttributes.Directory)!=0){pending.Push(path);continue;}
                if(IsProgrammer(path)){
                    found.Add(path);if(log!=null)log("Кандидат Firehose   /   "+path.Substring(root.Length));
                }else if(log!=null && Regex.IsMatch(path,@"(?i)\.m?elf\z"))
                    log("Другой ELF   /   "+Path.GetFileName(path));
            }
        }
        Guard.Require(found.Count>0,"В ROM и подпапках не найден prog_firehose*.elf или .melf поддерживаемого имени. Выберите штатный Firehose для onyx отдельно.");
        Guard.Require(found.Count==1,"Найдено несколько программаторов. Сверьте список в журнале и нажмите «Выбрать файл».");
        return found[0];
    }
    internal static string GetProgrammer(Package pkg,string selected=null,Action<string> log=null,System.Threading.CancellationToken token=default(System.Threading.CancellationToken)){
        string path=selected==null?Discover(pkg.Root,log,token):Path.GetFullPath(selected);
        Guard.Require(IsProgrammer(path),"Нужно штатное имя prog_firehose или prog_ufs_firehose с возможным суффиксом _ddr и расширением .elf или .melf.");
        Guard.Require(!path.StartsWith(@"\\") && path.Length<250 && !path.Any(c=>c>127),"Поместите программатор в короткий локальный путь латиницей.");
        for(var dir=Directory.GetParent(path);dir!=null;dir=dir.Parent)Guard.Regular(dir.FullName);
        var elf=pkg.HoldPath(path);
        if(log!=null)log("Firehose   /   "+path+"   /   "+elf.Length+" байт");
        Guard.Require(elf.Length>=4096 && elf.Length<=67108864,"Размер Firehose вне диапазона 4 КиБ – 64 МиБ.");
        var h=new byte[64];
        Guard.Require(elf.Read(h,0,h.Length)==64 && h[0]==127 && h[1]==69 && h[2]==76 && h[3]==70,"Нет заголовка ELF.");
        bool wide=h[4]==2;
        Guard.Require((wide||h[4]==1)&&h[5]==1&&h[6]==1,"Неизвестный класс, порядок байтов или версия ELF.");
        Guard.Require(BitConverter.ToUInt16(h,18)==(wide?183:40),"Ожидается ELF для ARM или AArch64.");
        long pos=wide?BitConverter.ToInt64(h,32):BitConverter.ToUInt32(h,28);
        int size=BitConverter.ToUInt16(h,wide?54:42),n=BitConverter.ToUInt16(h,wide?56:44);
        Guard.Require(pos>=(wide?64:52) && size==(wide?56:32) && n>0 && pos<=elf.Length-(long)n*size,"Повреждена таблица сегментов ELF.");
        if(log!=null){
            log((wide?"ELF64 AArch64":"ELF32 ARM")+"   /   сегментов "+n+"   /   подпись и совместимость не подтверждены");
            elf.Position=0;
            using(var sha=System.Security.Cryptography.SHA256.Create())log("Firehose SHA-256   /   "+Guard.Hex(sha.ComputeHash(elf)));
        }
        elf.Position=0;return path;
    }
    internal EdlPlan(Package pkg,string temp,string selected=null,Action<string> log=null,System.Threading.CancellationToken token=default(System.Threading.CancellationToken)){
        Rom=pkg;Programmer=GetProgrammer(pkg,selected,log,token);
        var allowed=Allowed(pkg.Steps);
        for(uint u=0;u<6;u++){
            string input=Path.Combine(pkg.Images,"rawprogram"+u+".xml");
            Guard.Require(File.Exists(input),"Неполный EDL-пакет. Нет "+Path.GetFileName(input)+".");
            XmlDocument d=Guard.Document(input);
            Guard.Require(d.DocumentElement.Name=="data","Неизвестный тип rawprogram.");
            foreach(XmlElement e in d.SelectNodes("/data/program")){
                Region r=Select(e,u,allowed);if(r==null)continue;
                Guard.Require(!Items.Any(s=>s.Label.Equals(r.Label,StringComparison.OrdinalIgnoreCase) ||
                    (s.Lun==r.Lun && (ulong)s.Start+s.Count>r.Start && (ulong)r.Start+r.Count>s.Start)),"Повтор или пересечение "+r.Label);
                FileStream image=pkg.Hold(r.FileName);
                long expanded=r.Sparse?Guard.Sparse(image):image.Length;
                Guard.Require(expanded<=(long)r.Count*4096,"Образ больше раздела "+r.Label);
                Guard.Require((r.Label!="super" || r.Sparse) && (r.Sparse || image.Length<4 || !IsSparse(image)),"Неверный формат образа "+r.Label);
                Items.Add(r);
            }
        }
        foreach(string name in new[]{"super","xbl_a","abl_a","boot_a","init_boot_a","vendor_boot_a","vbmeta_a"})
            Guard.Require(Items.Any(x=>x.Label==name),"Не хватает заводского образа для "+name+".");
        // Only reconstructed, verified fields are sent to QDL. Ignore patch, erase and arbitrary XML directives.
        Xml=Path.Combine(temp,"firmware.xml");WriteXml(Xml,Items);
    }
    static bool IsSparse(Stream s){s.Position=0;return new BinaryReader(s,Encoding.UTF8,true).ReadUInt32()==0xed26ff3a;}
    internal static void WriteXml(string path,IEnumerable<Region> items){
        using(var w=XmlWriter.Create(path,new XmlWriterSettings{Indent=true,Encoding=new UTF8Encoding(false)})){
            w.WriteStartElement("data");
            foreach(var r in items){
                w.WriteStartElement("program");w.WriteAttributeString("filename",r.FileName);w.WriteAttributeString("label",r.Label);
                w.WriteAttributeString("SECTOR_SIZE_IN_BYTES","4096");w.WriteAttributeString("file_sector_offset","0");
                w.WriteAttributeString("physical_partition_number",r.Lun.ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("start_sector",r.Start.ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("num_partition_sectors",r.Count.ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("sparse",r.Sparse?"true":"false");w.WriteEndElement();
            }
            w.WriteEndElement();
        }
    }
}
}

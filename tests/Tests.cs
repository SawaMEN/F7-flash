using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using Onyx;

internal class Tests{
    static int count;static readonly CancellationToken None=CancellationToken.None;
    static void Check(bool ok,string msg){if(!ok)throw new Exception("FAIL "+msg);Console.WriteLine("OK  "+msg);count++;}
    static void Reject<T>(Action a,string msg)where T:Exception{
        try{a();}catch(T){Check(true,msg);return;}throw new Exception("Not rejected: "+msg);
    }
    static Usb Port(){var d=new Usb{Port="COM17",Id="MOCK"};d.Edl.Add("MOCK");return d;}
    sealed class Wire:ILink{
        readonly Queue<byte[]> frames;
        internal List<byte[]> sent=new List<byte[]>();
        internal Wire(params byte[][] data){frames=new Queue<byte[]>(data);}
        public void Write(byte[] data){sent.Add(data);}
        public int Read(byte[] data){
            if(frames.Count==0)throw new IOException("USB lost");
            byte[] b=frames.Dequeue();Buffer.BlockCopy(b,0,data,0,b.Length);return b.Length;
        }
        public void Dispose(){}
    }
    static bool Reset(Wire w){return new Sahara(w,None,s=>{}).Reset();}
    static void Transport(){
        var h=Sahara.Packet(1,48,3,1,4096,0,0,0,0,0,0,0);var ready=Sahara.Packet(11,8);var ack=Sahara.Packet(8,8);
        var w=new Wire(h.Take(5).ToArray(),h.Skip(5).ToArray(),ready.Concat(ack).ToArray());
        Check(Reset(w),"Sahara fragmented and queued frames");
        Check(w.sent.Count==2 && w.sent[0].SequenceEqual(Sahara.Packet(2,48,3,1,0,3,0,0,0,0,0,0)) && w.sent[1].SequenceEqual(Sahara.Packet(7,8)),"Handshake and reset only");
        var mem=new Wire(Sahara.Packet(1,48,2,1,4096,2,0,0,0,0,0,0),Sahara.Packet(16,24,0,0,0,0),ack);
        Check(Reset(mem)&&mem.sent[0][20]==2,"Crash mode without memory read");
        var race=new Wire(ready,Sahara.Packet(3,20,1,2,3),ack);
        Check(Reset(race)&&race.sent.Count==2&&race.sent.All(x=>x[0]==7),"In-flight request bounded retry");
        var err=new Wire(h,Sahara.Packet(4,16,2,42));
        Reject<InvalidDataException>(()=>Reset(err),"Sahara error");
        Check(err.sent.Count==1,"Stop on refusal");
        Reject<InvalidDataException>(()=>Reset(new Wire(Sahara.Packet(1,0xffffffff))),"Oversized length");
        Reject<InvalidDataException>(()=>Reset(new Wire(Sahara.Packet(1,8))),"Short HELLO");
        Reject<InvalidDataException>(()=>Reset(new Wire(Encoding.ASCII.GetBytes("<?xml version"))),"XML not parsed as Sahara");
        Reject<InvalidDataException>(()=>Reset(new Wire(Sahara.Packet(101,8))),"Unknown packet");
        var sh=new Sahara(new Wire(ready),None,s=>{});
        Reject<IOException>(()=>sh.Reset(),"Disconnect not success");Check(sh.Sent,"Reset sent before disconnect");
        Reject<OperationCanceledException>(()=>new Sahara(new Wire(ready),new CancellationToken(true),s=>{}).Reset(),"Cancelled reset");
        Check(Usb.IsEdl(@"USB\VID_05C6&PID_9008\5")&&!Usb.IsEdl(@"USB\VID_05C6&PID_900E\5")&&!Usb.IsEdl(@"USB\VID_05C6&PID_90080\5"),"Exact EDL ID");
        Check(Usb.GoodPort("COM17")&&!Usb.GoodPort("COM0")&&!Usb.GoodPort(@"\\.\PhysicalDrive0"),"COM validation");
        Check(Qdl.Serial(Port())==@"--serial=\\.\COM17","QUD port including COM numbers above 9");
        var d=Port();d.Edl.Add("two");Reject<InvalidOperationException>(d.Only,"Two devices");
        d=Port();d.Port="COM8";Reject<IOException>(()=>d.Same(Port()),"Changed port");
        d=Port();d.Id="swapped";Reject<IOException>(()=>d.Same(Port()),"Changed USB identity");
        Check(Qdl.Reason(new Reply{Text="ERROR authorization required",Code=1}).Contains("авторизац"),"Report auth");
        Check(Qdl.Reason(new Reply{Text="Sahara error",Code=1}).Contains("Sahara"),"Sahara distinct from auth");
        Check(Qdl.Reason(new Reply{Text="timeout",Code=1}).Contains("Код"),"No false auth inference");
        Check(Qdl.Reason(new Reply{Text="ERR: problem",Code=0})!=null,"Fail on explicit ERR");
        Check(Qdl.Reason(new Reply{Text="success",Code=0})==null,"Normal response");
    }
    static void Put(byte[] b,int at,byte[] v){Buffer.BlockCopy(v,0,b,at,v.Length);}
    static byte[] Map(IEnumerable<Region> items){
        var b=new byte[24576];int h=4096,offset=8192;
        Put(b,h,Encoding.ASCII.GetBytes("EFI PART"));Put(b,h+8,BitConverter.GetBytes(0x10000));Put(b,h+12,BitConverter.GetBytes(92));
        Put(b,h+24,BitConverter.GetBytes(1L));Put(b,h+32,BitConverter.GetBytes(9999999L));
        Put(b,h+40,BitConverter.GetBytes(6L));Put(b,h+48,BitConverter.GetBytes(9999993L));
        Put(b,h+72,BitConverter.GetBytes(2L));Put(b,h+80,BitConverter.GetBytes(128));Put(b,h+84,BitConverter.GetBytes(128));
        foreach(var r in items){
            b[offset]=1;Put(b,offset+32,BitConverter.GetBytes((long)r.Start));Put(b,offset+40,BitConverter.GetBytes((long)r.Start+r.Count-1));
            Put(b,offset+56,Encoding.Unicode.GetBytes(r.Label));offset+=128;
        }
        Put(b,h+88,BitConverter.GetBytes(Gpt.Crc(b,8192,16384)));Put(b,h+16,BitConverter.GetBytes(Gpt.Crc(b,h,92)));return b;
    }
    static void Geometry(){
        var one=new Region{Label="boot_a",Start=10,Count=4};var data=Map(new[]{one});
        Gpt.Match(data,new[]{one});Check(true,"Valid UFS primary GPT");
        Check(Gpt.Crc(Encoding.ASCII.GetBytes("123456789"),0,9)==0xcbf43926,"CRC32 reference");
        var bad=(byte[])data.Clone();bad[4096+30]^=1;
        Reject<InvalidDataException>(()=>Gpt.Match(bad,new[]{one}),"Broken GPT header");
        bad=(byte[])data.Clone();bad[8400]^=1;Reject<InvalidDataException>(()=>Gpt.Match(bad,new[]{one}),"Broken GPT entries");
        one.Start++;Reject<InvalidDataException>(()=>Gpt.Match(data,new[]{one}),"Mismatch against ROM");
        Reject<InvalidDataException>(()=>Gpt.Match(Map(new[]{one,one}),new[]{one}),"Overlapping partitions");
        Reject<InvalidDataException>(()=>Gpt.Match(new byte[10],new[]{one}),"Short disk read");
        var sparse=Sahara.Packet(0xed26ff3a,1,0x000c001c,4096,1,1,0,0xcac2,1,16,0);
        Check(Guard.Sparse(new MemoryStream(sparse))==4096,"Sparse file");
        Reject<InvalidDataException>(()=>Guard.Sparse(new MemoryStream(sparse.Take(43).ToArray())),"Short sparse data");
        sparse[16]=2;Reject<InvalidDataException>(()=>Guard.Sparse(new MemoryStream(sparse)),"Invalid block count");
        Check(Package.Metadata("device=onyx\r\nbuild_number=OS3.0.2.0.WOLRUXM\r\n")=="OS3.0.2.0.WOLRUXM","ROM region");
        Reject<InvalidDataException>(()=>Package.Metadata("device=other\nbuild_number=OS3.0.2.0.WOLRUXM"),"Wrong ROM model");
        foreach(string region in new[]{"CN","IN"})Reject<InvalidDataException>(()=>Package.Metadata("device=onyx\nbuild_number=OS3.0.2.0.WOL"+region+"XM"),"Reject "+region+" for 25053PC47G");
        Reject<InvalidDataException>(()=>Package.Parse("arbitrary script"),"Unrecognized script never runs");
        Reject<InvalidDataException>(()=>QdlFiles.Check(new byte[4096]),"Wrong QDL archive");
    }
    static void FastTests(){
        Check(Android.Single("ABC\tfastboot\r\n",false)=="ABC","Fastboot serial");
        Check(Android.Single("",false)==null,"No USB phone");
        Reject<InvalidDataException>(()=>Android.Single("ABC fastboot\nXYZ fastboot",false),"Multiple phones");
        Reject<InvalidDataException>(()=>Android.Single("ABC&test fastboot",false),"Invalid identifier");
        Reject<InvalidDataException>(()=>Android.Single("List of devices attached\nABC unauthorized",true),"Unauthorized ADB denied");
        Check(Android.Single("List of devices attached\r\nABC\tdevice",true)=="ABC","ADB USB");
        Check(Android.Value(new Reply{Text="(bootloader) Device critical unlocked: true"},"Device unlocked")==null,"Do not confuse critical lock state");
        Check(Android.Value(new Reply{Text="product: onyx\nproduct: other"},"product")==null,"Ambiguous product");
        Check(!new Reply{Text="FAILED (remote: unknown command)"}.Ok,"Fail on explicit FAILED");
    }
    sealed class Mock:IExec{
        internal EdlPlan Plan;internal string Failure="",Id="ABC123",Crc="1";
        internal int Writes,DryReads,LiveReads;
        internal List<string[]> History=new List<string[]>();
        public Reply Run(string exe,string[] a,bool write,Action<string> echo,int timeout){
            History.Add(a);
            if(exe.EndsWith("fastboot.exe")){
                if(a[0]=="devices")return new Reply{Text=Id+"\tfastboot"};
                if(a[0]!="-s"||a[1]!=Id)throw new Exception("Expected serial");
                if(write){Writes++;return new Reply{Code=Failure=="flash"&&Writes==3?1:0,Text="OKAY"};}
                string key=a[3];
                if(Failure==key)return new Reply{Code=1,Text="FAILED unknown variable"};
                string v=key=="product"?"onyx":key=="is-userspace"?"no":key=="unlocked"?"yes":key=="current-slot"?"a":key=="anti"?"1":key=="crc"?Crc:"0x800000";
                return new Reply{Text=key+": "+v+"\r\nFinished. Total time: 0.001s"};
            }
            if(a.Contains("--dry-run")){
                if(write||a.Contains("--backend=qud"))throw new Exception("Live flag in dry mode");
                DryReads++;return new Reply{Code=Failure=="dry"?1:0,Text="dry-run flashed"};
            }
            if(!a.Contains("--backend=qud")||!a.Contains(Qdl.Serial(Port())))throw new Exception("No binding to COM17");
            if(a.Contains("read")){
                if(write||a.Contains("write")||a.Contains("erase")||!a.Contains("--skip-reset"))throw new Exception("Unsafe probe");
                LiveReads++;
                if(Failure=="auth")return new Reply{Code=1,Text="authorization required"};
                for(int i=0;i<a.Length;i++)if(a[i]=="read"){
                    uint unit=uint.Parse(a[i+1].Split('/')[0]);
                    if(!a[i+1].EndsWith("/0+6"))throw new Exception("Outside primary GPT");
                    var data=Map(Plan.Items.Where(x=>x.Lun==unit));if(Failure=="gpt")data[8192]^=1;
                    File.WriteAllBytes(a[i+2],data);
                }
                return new Reply{Text="read successfully"};
            }
            if(!write||a.Last()!=Plan.Xml)throw new Exception("Unexpected action");
            Writes++;return new Reply{Text=Failure=="write"?"NAK":"flashed 7 partitions",Code=Failure=="write"?1:0};
        }
    }
    static void Fixture(string root,string script){
        File.WriteAllText(Path.Combine(root,"flash_all.bat"),script);
        File.WriteAllText(Path.Combine(root,"misc.txt"),"device=onyx\nbuild_number=OS3.0.2.0.WOLRUXM\n");
        string dir=Directory.CreateDirectory(Path.Combine(root,"images")).FullName;
        File.WriteAllText(Path.Combine(dir,"anti_version.txt"),"1");
        var steps=Package.Parse(script);var allowed=EdlPlan.Allowed(steps);
        Check(steps.Length==54 && steps.Last().Op=="reboot" && !steps.Any(x=>x.Title.Contains("lock")),"OEM sequence recognized without relock");
        Reject<InvalidDataException>(()=>Package.Parse(script+"\nextra command"),"Changed OEM script rejected");
        foreach(string s in new[]{"frp","metadata","userdata","persist","PrimaryGPT","devinfo","modemst1","misc"})
            Check(!allowed.ContainsKey(s),"EDL excludes "+s);
        foreach(var step in steps.Where(s=>s.FileName!="")){
            using(var f=File.Create(Path.Combine(dir,step.FileName))){
                byte[] h=Encoding.ASCII.GetBytes(step.FileName=="vendor_boot.img"?"VNDRBOOT":"ANDROID!");
                if(step.FileName=="super.img")h=Sahara.Packet(0xed26ff3a,1,0x000c001c,4096,262144,1,0,0xcac1,262144,1073741836);
                f.Write(h,0,h.Length);f.SetLength(step.FileName=="super.img"?1073741864L:1048576);
            }
        }
        using(var f=File.Create(Path.Combine(dir,"prog_firehose_ddr.elf"))){WriteElf(f);}
        var names=new[]{"super","abl_a","xbl_a","boot_a","init_boot_a","vendor_boot_a","vbmeta_a"};
        for(uint lun=0;lun<6;lun++){
            uint sector=6;
            var items=new List<Region>();
            foreach(string name in names.Where(x=>(x=="super"?0:4)==lun)){
                var item=new Region{Label=name,Lun=lun,FileName=allowed[name],Start=sector,Count=name=="super"?262144u:256u,Sparse=name=="super"};
                sector+=item.Count;items.Add(item);
            }
            items.Add(new Region{Label="frp",FileName="never.bin",Start=600000,Count=1,Lun=lun});
            EdlPlan.WriteXml(Path.Combine(dir,"rawprogram"+lun+".xml"),items);
        }
    }
    static void Integration(string manifest){
        using(var romdir=new WorkDir())using(var work=new WorkDir()){
            Fixture(romdir.PathName,File.ReadAllText(manifest));
            string scriptPath=Path.Combine(romdir.PathName,"flash_all.bat");
            string original=File.ReadAllText(scriptPath);
            File.WriteAllText(scriptPath,"unknown script");
            using(var diagnostic=new Package(romdir.PathName,false)){
                Check(diagnostic.Steps.Length==0,"EDL access independent of Fastboot script");
                EdlPlan.GetProgrammer(diagnostic);
            }
            Reject<InvalidDataException>(()=>{using(var rejected=new Package(romdir.PathName)){}},"Write plan still rejects unknown script");
            File.WriteAllText(scriptPath,original);

            using(var p=new Package(romdir.PathName)){
                var plan=new EdlPlan(p,work.PathName);
                Check(plan.Items.Count==7 && !File.ReadAllText(plan.Xml).Contains("never"),"Construct bounded XML, filtered targets not exported");
                p.Verify(None,(n,s)=>{});
                var mock=new Mock{Plan=plan};
                var q=new Qdl(mock,"qdl.exe",s=>{});
                Action flash=()=>q.Flash(plan,Port(),Port,()=>true,None);
                foreach(var e in new[]{"dry","auth","gpt"}){
                    mock.Failure=e;
                    if(e=="gpt")Reject<InvalidDataException>(flash,"Corrupt device map stops session");
                    else Reject<IOException>(flash,e+" error stops session");
                    Check(mock.Writes==0,"No write after "+e);
                }
                mock.Failure="";q.TestAccess(Port(),plan.Programmer,work.PathName);
                Check(mock.Writes==0 && mock.LiveReads>=1,"Read-only access test");
                Reject<OperationCanceledException>(()=>q.Flash(plan,Port(),Port,()=>false,None),"Explicit refusal");
                var other=Port();other.Id="OTHER";
                int scans=0;
                Reject<IOException>(()=>q.Flash(plan,Port(),()=>++scans==3?other:Port(),()=>true,None),"Phone changed at confirmation");
                Check(mock.Writes==0,"Zero writes before consent on same device");
                flash();Check(mock.Writes==1 && mock.History.Last().Last()==plan.Xml,"One simulated EDL job after all gates");
                mock.Failure="write";Reject<IOException>(flash,"No automatic retry after NAK");
                Check(mock.Writes==2,"Only one additional attempt");
                string linux=Environment.GetEnvironmentVariable("ONYX_DRY_QDL");
                if(!string.IsNullOrEmpty(linux)){
                    var dry=new Qdl(new Exec(None),linux,Console.WriteLine);dry.Dry(plan);Check(true,"Native QDL dry run with generated XML and synthetic UFS files");
                }
                var f=new Mock();var android=new Android(romdir.PathName,f,s=>{});var phone=android.Inspect(true);
                p.FastFiles();Reject<InvalidDataException>(()=>android.Flash(phone,p,(n,s)=>{}),"No writes until rechecked");
                p.Verify(None,(n,s)=>{});
                foreach(string key in new[]{"unlocked","anti","partition-size:pvmfw_b","is-userspace","product"}){
                    f.Failure=key;Reject<InvalidDataException>(()=>android.Flash(phone,p,(n,s)=>{}),"Fail closed on missing "+key);
                }
                f.Failure="";f.Id="XYZ";
                Reject<InvalidDataException>(()=>android.Flash(phone,p,(n,s)=>{}),"Serial changed");
                Check(f.Writes==0,"No fastboot writes on failed check");
                f.Id=phone.Id;android.Flash(phone,p,(n,s)=>{});
                Check(f.Writes==54 && f.History.Last()[2]=="reboot","54 mock Fastboot operations");
                f.Writes=0;f.Crc="0";phone=android.Inspect(true);android.Flash(phone,p,(n,s)=>{});
                Check(f.Writes==52,"52 mock operations without CRC");
                f.Writes=0;f.Failure="flash";Reject<IOException>(()=>android.Flash(phone,p,(n,s)=>{}),"Fastboot error stops session");
                Check(f.Writes==3,"No Fastboot retry after error");
            }
        }
    }
    static void WriteElf(FileStream f){
        var b=new byte[4096];b[0]=127;b[1]=69;b[2]=76;b[3]=70;b[4]=2;b[5]=1;b[6]=1;
        b[18]=183;b[32]=64;b[54]=56;b[56]=1;f.Write(b,0,b.Length);
    }
    static void DiagnosticPackage(){
        using(var work=new WorkDir()){
            string root=work.PathName;
            string meta=Path.Combine(root,"misc.txt");
            File.WriteAllText(meta,"device=onyx\nbuild_number=OS3.0.2.0.WOLRUXM\n");
            var dir=Directory.CreateDirectory(Path.Combine(root,"images")).FullName;
            string prog=Path.Combine(dir,"prog_firehose_ddr.elf");
            using(var f=File.Create(prog)){
                WriteElf(f);
            }
            foreach(string kind in new[]{"missing","unknown"}){
                if(kind=="unknown")File.WriteAllText(Path.Combine(root,"flash_all.bat"),"unrecognized");
                using(var p=new Package(root,false)){
                    Check(p.Steps.Length==0 && EdlPlan.GetProgrammer(p)==prog,"EDL probe with "+kind+" BAT");
                    p.Verify(None,(n,s)=>{});
                    Check(p.Verified,"Programmer checked with "+kind+" BAT");
                }
            }
            Reject<InvalidDataException>(()=>{using(var p=new Package(root)){}},"Write rejects unknown BAT");
            Check(Qdl.Reason(new Reply{Text="image authentication failed",Code=1}).Contains("подпись"),"Image rejection before account inference");
            Check(Qdl.Reason(new Reply{Text="failed to initialize UFS",Code=1}).Contains("UFS"),"UFS failure");
            string nested=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"service","ufs")).FullName,"prog_firehose.melf");
            File.Move(prog,nested);
            File.Copy(nested,Path.Combine(dir,"XblRamdump.elf"));
            using(var p=new Package(root,false)){
                string logs="";
                Check(p.Region=="RU","ROM region");
                Check(EdlPlan.GetProgrammer(p,null,x=>logs+=x)==nested && logs.Contains("SHA-256") && logs.Contains("AArch64"),"Recursive scan and ELF details");
                Reject<InvalidDataException>(()=>EdlPlan.GetProgrammer(p,Path.Combine(dir,"XblRamdump.elf")),"Reject unrelated ELF");
                Reject<OperationCanceledException>(()=>EdlPlan.GetProgrammer(p,null,null,new CancellationToken(true)),"Cancel scan");
            }
            File.Copy(nested,prog);
            using(var p=new Package(root,false)){
                Reject<InvalidDataException>(()=>EdlPlan.GetProgrammer(p),"Ambiguous Firehose");
                Check(EdlPlan.GetProgrammer(p,prog)==prog,"Manual selection");
            }
            File.Delete(prog);
            using(var outside=new WorkDir()){
                string manual=Path.Combine(outside.PathName,"prog_firehose_ddr.elf");
                File.Move(nested,manual);
                using(var p=new Package(root,false)){
                    Reject<InvalidDataException>(()=>EdlPlan.GetProgrammer(p),"Absent Firehose");
                    Check(EdlPlan.GetProgrammer(p,manual)==manual,"External ELF");
                    p.Verify(None,(n,s)=>{});
                    Check(p.Verified,"External structure verified");
                }
                string sums=Path.Combine(root,"md5sum.xml");
                File.WriteAllText(sums,"<root><digests><digest name='prog_firehose_ddr.elf'>"+new string('0',32)+"</digest></digests></root>");
                using(var p=new Package(root,false)){
                    EdlPlan.GetProgrammer(p,manual);
                    Reject<InvalidDataException>(()=>p.Verify(None,(n,s)=>{}),"Reject external checksum mismatch");
                }
                File.Delete(sums);
                byte[] bad=File.ReadAllBytes(manual);
                foreach(int i in new[]{56,18,4,0}){
                    byte orig=bad[i];bad[i]=0;File.WriteAllBytes(manual,bad);bad[i]=orig;
                    using(var p=new Package(root,false))
                        Reject<InvalidDataException>(()=>EdlPlan.GetProgrammer(p,manual),"Reject malformed ELF at "+i);
                }
            }
            File.WriteAllText(meta,"device=other\nbuild_number=OS3.0.2.0.WOLRUXM\n");
            Reject<InvalidDataException>(()=>{using(var p=new Package(root,false)){}},"EDL probe rejects wrong ROM");
        }
    }
    sealed class AdbMock:IExec{
        internal string Model="onyx",Slot="_b";
        public Reply Run(string exe,string[] a,bool write,Action<string> echo,int timeout){
            if(write)throw new Exception("Unexpected write");
            if(a[0]=="devices")return new Reply{Text=exe.EndsWith("adb.exe")?"List of devices attached\nSERIAL7\tdevice":""};
            if(!exe.EndsWith("adb.exe")||a.Length!=5||a[0]!="-s"||a[1]!="SERIAL7"||a[2]!="shell"||a[3]!="getprop")
                throw new Exception("Unexpected ADB operation");
            string v=a[4];
            return new Reply{Text=v=="ro.product.device"?Model:v=="ro.boot.slot_suffix"?Slot:
                v=="ro.build.version.incremental"?"OS3.0.301.0.WOLEUXM":v=="ro.boot.flash.locked"?"0":"1"};
        }
    }
    static void Slots(){
        var adb=new AdbMock();var lines=new List<string>();
        var app=new Android("test",adb,lines.Add);
        Check(app.AndroidReport(null).Contains("слот B"),"Running Android B");
        Check(lines.Any(x=>x.Contains(" EU "))&&!lines.Any(x=>x.Contains("SERIAL7")),"Installed region and privacy");
        using(var w=new WorkDir()){
            Directory.CreateDirectory(Path.Combine(w.PathName,"images"));
            File.WriteAllText(Path.Combine(w.PathName,"misc.txt"),"device=onyx\nbuild_number=OS3.0.2.0.WOLRUXM\n");
            Check(app.AndroidReport(w.PathName).Contains("различаются"),"Region mismatch offline");
        }
        adb.Slot="x";Check(app.AndroidReport(null).Contains("слот ?"),"Unreported slot");
        adb.Model="zorn";Reject<InvalidDataException>(()=>app.AndroidReport(null),"Reject other Android");
        Check(Android.Flags("yes","yes","0").Contains("незагрузочным"),"Bad flag wins");
        Check(Android.Flags(null,null,null).Contains("недостаточно"),"Unknown flags");
        Check(Android.Flags("no","no","3").Contains("не подтверждена"),"No previous success");
        var fb=new Mock();lines.Clear();
        new Android("test",fb,lines.Add).SlotReport();
        Check(lines.Count(x=>x.StartsWith("Слот "))==2 && fb.History.Count(a=>a.Last().StartsWith("slot-"))==6,"Both slots queried");
        Check(fb.Writes==0 && fb.History.All(a=>a[0]=="devices"||a[2]=="getvar"),"Fastboot read only");
    }
    public static void Main(){
        Slots();
        Transport();Geometry();FastTests();DiagnosticPackage();
        var zip=Environment.GetEnvironmentVariable("ONYX_QDL_ZIP");
        if(!string.IsNullOrEmpty(zip))using(var d=new WorkDir())Check(File.Exists(QdlFiles.Extract(zip,d.PathName)),"Verified official QDL Windows release archive");
        var manifest=Environment.GetEnvironmentVariable("ONYX_TEST_MANIFEST");
        if(!string.IsNullOrEmpty(manifest))Integration(manifest);
        Console.WriteLine("TOTAL "+count);
    }
}

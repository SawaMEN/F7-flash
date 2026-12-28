using System;
using System.IO;
using System.Linq;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Onyx {
internal sealed class Usb {
    internal readonly List<string> Edl=new List<string>();
    internal int Fast;
    internal string Port, Id;
    internal string Summary {
        get {
            if(Edl.Count+Fast>1)return "Несколько устройств";
            if(Edl.Count==1)return "EDL 9008   /   "+(Port??"нет COM-порта");
            return Fast==1?"USB   /   возможен Fastboot":"Ожидание телефона";
        }
    }
    internal void Only(){
        if(Edl.Count!=1 || Fast!=0 || !GoodPort(Port)) throw new InvalidOperationException("Оставьте один телефон в 9008 с драйвером Qualcomm QDLoader и портом COM.");
    }
    internal void Same(Usb other){
        Only();other.Only();
        if(Port!=other.Port || Id!=other.Id)throw new IOException("USB-устройство изменилось. Запись запрещена.");
    }
    internal static bool GoodPort(string s){return s!=null && Regex.IsMatch(s,@"\ACOM[1-9][0-9]{0,3}\z");}
    internal static bool IsEdl(string s){return Regex.IsMatch(s,@"^USB\\VID_05C6&PID_9008(?:[&\\]|$)",RegexOptions.IgnoreCase);}
    [StructLayout(LayoutKind.Sequential)] struct Info { public int size;public Guid cls;public int dev;public UIntPtr reserved; }
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr SetupDiGetClassDevs(IntPtr cls,string en,IntPtr hwnd,int f);
    [DllImport("setupapi.dll",SetLastError=true)]static extern bool SetupDiEnumDeviceInfo(IntPtr set,int i,ref Info info);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode)]static extern bool SetupDiGetDeviceInstanceId(IntPtr set,ref Info info,StringBuilder id,int length,out int need);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode)]static extern bool SetupDiGetDeviceRegistryProperty(IntPtr set,ref Info info,int p,out int t,byte[] b,int length,out int need);
    [DllImport("setupapi.dll")]static extern IntPtr SetupDiOpenDevRegKey(IntPtr set,ref Info info,int scope,int profile,int type,int access);
    [DllImport("setupapi.dll")]static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]static extern int RegQueryValueEx(IntPtr key,string name,IntPtr r,out int kind,StringBuilder sb,ref int length);
    [DllImport("advapi32.dll")]static extern int RegCloseKey(IntPtr key);
    static string Prop(IntPtr set,ref Info info,int p){
        byte[] b=new byte[4096];int t,n;
        return SetupDiGetDeviceRegistryProperty(set,ref info,p,out t,b,b.Length,out n)?Encoding.Unicode.GetString(b,0,n):"";
    }
    static string GetPort(IntPtr set,ref Info info){
        IntPtr key=SetupDiOpenDevRegKey(set,ref info,1,0,1,1);
        if(key!=new IntPtr(-1)){
            try{
                var s=new StringBuilder(64); int t,n=128;
                if(RegQueryValueEx(key,"PortName",IntPtr.Zero,out t,s,ref n)==0 && t==1 && GoodPort(s.ToString())) return s.ToString();
            }finally{RegCloseKey(key);}
        }
        var m=Regex.Match(Prop(set,ref info,12),@"\((COM[1-9][0-9]{0,3})\)");
        return m.Success?m.Groups[1].Value:null;
    }
    internal static Usb Scan(){
        var v=new Usb();IntPtr set=SetupDiGetClassDevs(IntPtr.Zero,"USB",IntPtr.Zero,6);
        if(set==new IntPtr(-1))throw new Win32Exception(Marshal.GetLastWin32Error());
        try{
            var info=new Info{size=Marshal.SizeOf(typeof(Info))};
            for(int i=0;;i++){
                if(!SetupDiEnumDeviceInfo(set,i,ref info)){
                    int err=Marshal.GetLastWin32Error();if(err==259)break;throw new Win32Exception(err);
                }
                var name=new StringBuilder(512);int need;
                if(!SetupDiGetDeviceInstanceId(set,ref info,name,name.Capacity,out need))continue;
                string id=name.ToString().ToUpperInvariant();
                if(IsEdl(id)){v.Edl.Add(id);v.Id=id;v.Port=GetPort(set,ref info);}
                else if(id.StartsWith(@"USB\VID_18D1&PID_D00D\") || Prop(set,ref info,2).IndexOf(@"USB\Class_FF&SubClass_42&Prot_03",StringComparison.OrdinalIgnoreCase)>=0)v.Fast++;
            }
        }finally{SetupDiDestroyDeviceInfoList(set);}
        return v;
    }
    internal static Usb Wait(CancellationToken ct,Action<string> log){
        Stopwatch w=Stopwatch.StartNew();string last=null;
        while(w.ElapsedMilliseconds<25000){
            ct.ThrowIfCancellationRequested();var s=Scan();
            if(s.Summary!=last){last=s.Summary;log(last);}
            if(s.Edl.Count>1 || s.Fast>0)throw new IOException("Проверьте режим USB. Для этой команды нужен один телефон в 9008.");
            if(GoodPort(s.Port)){s.Only();return s;}
            ct.WaitHandle.WaitOne(200);
        }
        throw new TimeoutException("9008 с доступным COM-портом не появился за 25 секунд. Проверьте драйвер QDLoader.");
    }
}

internal interface ILink:IDisposable { int Read(byte[] data); void Write(byte[] data); }
internal sealed class Link:ILink{
    [StructLayout(LayoutKind.Sequential)]struct Dcb{
        public uint Size,Baud,Flags;public ushort Reserved,On,Off;public byte Bits,Parity,Stop,Xon,Xoff,Err,Eof,Event;public ushort Reserved2;
    }
    [StructLayout(LayoutKind.Sequential)]struct Times{public uint Interval,Factor,Read,Other,Write;}
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]static extern SafeFileHandle CreateFile(string p,uint access,uint shared,IntPtr security,int disposition,int flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetCommState(SafeFileHandle h,ref Dcb settings);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetCommState(SafeFileHandle h,ref Dcb settings);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetCommTimeouts(SafeFileHandle h,ref Times t);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool ReadFile(SafeFileHandle h,[Out]byte[] b,int n,out int count,IntPtr a);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool WriteFile(SafeFileHandle h,byte[] b,int n,out int count,IntPtr a);
    readonly SafeFileHandle h;
    static void Check(bool ok){
        if(ok)return;int n=Marshal.GetLastWin32Error();
        throw new IOException(n==5||n==32?"Порт занят. Закройте MiFlash, Phoenix и другие утилиты.":"COM "+n+" — "+new Win32Exception(n).Message);
    }
    internal Link(Usb d){
        d.Same(Usb.Scan());h=CreateFile(@"\\.\"+d.Port,0xc0000000,0,IntPtr.Zero,3,0,IntPtr.Zero);
        Check(!h.IsInvalid);
        try{
            var dc=new Dcb{Size=(uint)Marshal.SizeOf(typeof(Dcb))};
            Check(GetCommState(h,ref dc));dc.Baud=115200;dc.Flags=0x1011;dc.Bits=8;dc.Stop=0;dc.Parity=0;
            Check(SetCommState(h,ref dc));
            var t=new Times{Interval=uint.MaxValue,Factor=uint.MaxValue,Read=160,Write=1200};
            Check(SetCommTimeouts(h,ref t));d.Same(Usb.Scan()); // Preserve any pending HELLO.
        }catch{h.Dispose();throw;}
    }
    public int Read(byte[] data){int n;Check(ReadFile(h,data,data.Length,out n,IntPtr.Zero));return n;}
    public void Write(byte[] data){int n;Check(WriteFile(h,data,data.Length,out n,IntPtr.Zero));if(n!=data.Length)throw new IOException("Неполная передача команды.");}
    public void Dispose(){h.Dispose();}
}

// Maintenance operation only. No programmer or images required for a normal Sahara reset.
internal sealed class Sahara{
    readonly ILink wire;readonly CancellationToken ct; readonly Action<string> log;
    readonly List<byte> buf=new List<byte>();internal bool Sent{get;private set;}
    internal Sahara(ILink w,CancellationToken cancel,Action<string> report){wire=w;ct=cancel;log=report;}
    internal static byte[] Packet(params uint[] words){var b=new byte[words.Length*4];Buffer.BlockCopy(words,0,b,0,b.Length);return b;}
    static uint Word(byte[] b,int k){return BitConverter.ToUInt32(b,k*4);}
    byte[] Frame(int limit){
        var watch=Stopwatch.StartNew();byte[] part=new byte[4096];
        for(;;){
            ct.ThrowIfCancellationRequested();
            if(buf.Count>=5 && buf[0]=='<')throw new InvalidDataException("Порт отвечает XML. Возможно, уже запущен Firehose. Закройте утилиты и перезапустите телефон.");
            if(buf.Count>=8){
                uint len=Word(buf.Take(8).ToArray(),1);
                if(len<8 || len>4096 || len%4!=0)throw new InvalidDataException("Неверная длина Sahara.");
                if(buf.Count>=len){var b=buf.GetRange(0,(int)len).ToArray();buf.RemoveRange(0,(int)len);return b;}
            }
            if(watch.ElapsedMilliseconds>=limit){
                if(buf.Count>0)throw new InvalidDataException("Обрезан пакет Sahara.");return null;
            }
            int n=wire.Read(part);if(n==0)Thread.Sleep(10);else buf.AddRange(part.Take(n));
        }
    }
    static void Ready(byte[] b){
        uint c=Word(b,0);int n=b.Length;
        if(c==4 && n==16)throw new InvalidDataException("Отказ Sahara 0x"+Word(b,3).ToString("X"));
        if(!((c==11&&n==8)||(c==9&&n==16)||(c==16&&n==24)||(c==3&&n==20)||(c==18&&n==32)))
            throw new InvalidDataException("Неожиданный пакет Sahara 0x"+c.ToString("X"));
    }
    internal bool Reset(){
        byte[] f=Frame(1400);
        if(f==null || Word(f,0)==1){
            uint v=2,m=3;
            if(f!=null){
                if(f.Length!=48 || Word(f,2)<1 || Word(f,2)>3 || Word(f,3)>Word(f,2) || Word(f,5)>3)throw new InvalidDataException("Неизвестный HELLO.");
                v=Word(f,2);if(Word(f,5)==2)m=2;log("Sahara HELLO   /   версия "+v);
            }else log("HELLO не получен. Проверяю командный режим.");
            ct.ThrowIfCancellationRequested();wire.Write(Packet(2,48,v,1,0,m,0,0,0,0,0,0));f=Frame(1700);
            if(f==null)throw new TimeoutException("Нет ответа Sahara. Проверьте порт и питание телефона.");
        }
        Ready(f);
        for(int i=0;i<3;i++){
            ct.ThrowIfCancellationRequested();wire.Write(Packet(7,8));Sent=true;f=Frame(850);
            if(f==null)continue;if(Word(f,0)==8&&f.Length==8)return true;Ready(f);
        }
        return false;
    }
}
}

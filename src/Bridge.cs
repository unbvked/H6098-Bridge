// Everyday bridge with 50 groups. The tray menu picks who runs the light: this app (reads the screen) or SignalRGB.
// SignalRGB colours arrive on 127.0.0.1:46098 (153 bytes, H6098Canvas.js).
// No arguments: supervisor with the tray icon (Tray.cs). It restarts the worker after every session or fault.
// One worker = one session: wait for SignalRGB, connect, follow the screen, release Bluetooth, exit.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

static partial class BleLab {
 static Func<bool> keepGoing=()=>true;static int drawLimit=3000;static bool everyday;static string endReason;
 static double progress;
 static double simOffAt=double.MaxValue;

 static long lastCanvas=-100000;static volatile int[][] canvas;
 static bool CanvasLive(){return clock.ElapsedMilliseconds-Interlocked.Read(ref lastCanvas)<2500;}
 static void Packet(byte[] b,int n){
  if(n==153&&b[0]==0x48&&b[1]==0x35&&b[2]==0x30){
   canvas=Enumerable.Range(0,50).Select(i=>{var c=new int[]{b[3+i*3],b[4+i*3],b[5+i*3]};return c.Max()<=11?new[]{0,0,0}:c;}).ToArray();
   Interlocked.Exchange(ref lastCanvas,clock.ElapsedMilliseconds);
  }
 }
 static bool Wanted(){return !Prefs.Paused&&(Prefs.Source==Prefs.App||CanvasLive());}
 static string Following(){return Prefs.Source==Prefs.Signal?"Following the SignalRGB canvas":"Following the screen";}
 static string Waiting(){return Prefs.Paused?"Paused":"Waiting for H6098 Canvas in SignalRGB";}
 class Stamped:TextWriter{
  readonly StreamWriter w;
  public Stamped(string path){
   var f=new FileInfo(path);if(f.Exists&&f.Length>2000000){File.Copy(path,path+".old",true);File.Delete(path);}
   w=new StreamWriter(new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete)){AutoFlush=true};
  }
  public override System.Text.Encoding Encoding{get{return w.Encoding;}}
  public override void WriteLine(string s){lock(w)w.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ")+s);}
  public override void WriteLine(string s,params object[] a){WriteLine(string.Format(s,a));}
 }

 // args: worker <supervisor pid> [sim <port> <power-off second or 0>]
 static int Worker(string[] a){
  string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"logs");Directory.CreateDirectory(dir);
  bool test=a.Length>2&&a[2]=="sim";int port=test?int.Parse(a[3]):46098;
  Console.SetOut(new Stamped(Path.Combine(dir,test?"bridge-test.log":"bridge.log")));
  Process parent;try{parent=Process.GetProcessById(int.Parse(a[1]));}catch(ArgumentException){return 4;}
  Socket s=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){ExclusiveAddressUse=true};
  try{s.Bind(new IPEndPoint(IPAddress.Loopback,port));}
  catch(SocketException){Console.WriteLine("Port "+port+" is in use, so another bridge is running. Waiting.");Thread.Sleep(20000);return 3;}
  new Thread(()=>{
   var b=new byte[2048];
   for(;;)try{Packet(b,s.Receive(b));}catch(SocketException){Thread.Sleep(50);}
  }){IsBackground=true}.Start();
  bool connected=false;progress=clock.Elapsed.TotalMilliseconds;
  new Thread(()=>{
   for(;;){
    Thread.Sleep(500);Prefs.Load();EdgePercent=Prefs.Edge;Rate=Prefs.Speed;Palette.Budget=Prefs.Detail;
    if(connected)Status(Following());
    if(parent.HasExited)Environment.Exit(4);
    if(clock.Elapsed.TotalMilliseconds-progress>(connected?15000:60000)){Console.WriteLine("No progress, restarting");Environment.Exit(2);}
   }
  }){IsBackground=true}.Start();
  Action<Func<bool>> hold=until=>{while(!until()){progress=clock.Elapsed.TotalMilliseconds;Thread.Sleep(200);}};

  Prefs.Load();EdgePercent=Prefs.Edge;Rate=Prefs.Speed;Palette.Budget=Prefs.Detail;RichCells=true;Func<bool> active=Wanted;
  hold(()=>{if(active())return true;Status(Waiting());return false;});Status("Connecting");
  timeBeginPeriod(1);SetProcessDPIAware();smooth=noWait=everyday=true;drawLimit=int.MaxValue;keepGoing=active;
  // Check that the screen can be read before taking the Bluetooth link. It cannot while Windows is locked.
  for(bool told=false;Prefs.Source!=Prefs.Signal;){
   progress=clock.Elapsed.TotalMilliseconds;
   try{using(var g=new GpuEdges())if(g.WarmUp()!=null)break;}catch(Exception e){if(!told)Console.WriteLine("Waiting for the screen: "+e.Message);told=true;Status("Waiting for the screen");}
   Thread.Sleep(3000);if(!active())return 0;
  }
  try{
   if(test){sim=true;int off=int.Parse(a[4]);if(off>0)simOffAt=clock.Elapsed.TotalMilliseconds+off*1000;}
   else{
    Connect(Address(Prefs.Light),true);
    var on=Read(0xAA,1);if(on==null)throw new Exception("The light is not answering");
    if(on[2]==0){Console.WriteLine("Turning the light on");Write(Seal(new byte[]{0x33,1,1},20));Thread.Sleep(300);}
   }
   progress=clock.Elapsed.TotalMilliseconds;connected=true;
   Console.WriteLine("Connected. "+Following());Status(Following());
   LiveScreen(600);
   connected=false;progress=clock.Elapsed.TotalMilliseconds;
  }catch(Exception e){
   while(e.InnerException!=null)e=e.InnerException;
   Console.WriteLine("Session ended: "+e.Message);Status("Reconnecting: "+e.Message);return 1;
  }finally{connected=false;Close();}
  if(endReason=="off"){
   Console.WriteLine("The light was switched off elsewhere. Bluetooth released until the colour source restarts or the lights are paused and resumed.");
   Status("Light is off. Pause and resume to reconnect");hold(()=>!active());
  }else Console.WriteLine(endReason==null?(Prefs.Paused?"Paused, Bluetooth released":"The colour source stopped, Bluetooth released"):"Session ended: "+endReason);
  return 0;
 }
}

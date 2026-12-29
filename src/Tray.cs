// Settings, black bar logic and the tray icon.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using Forms=System.Windows.Forms;

static partial class BleLab {
 // Written by the tray, read by the worker twice a second, so changes apply without reconnecting.
 static class Prefs{
  // File words match older builds, so a backup still understands this file.
  public const int App=0,Signal=1;public static volatile int Source=App;static readonly string[] sources={"always","canvas"};
  public static volatile bool Paused,Gaming,Bars=true;
  public static int Ease{get{return Gaming?0:Smooth;}} // Gaming shows colours at once, Cinematic fades them
  public static volatile int Brightness=100,Colour=100,Edge=16,Smooth=45,Speed=20,Detail=9; // Detail: Bluetooth frames per drawing, about 4 more colours each
  public static volatile string Light=""; // Bluetooth address, empty to find the light by its name
  static string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"settings.txt");static DateTime seen;
  public static string StatusFile{get{return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"logs","status.txt");}}
  static int Limit(string v,int low,int high,int normal){int n;return int.TryParse(v,out n)?Math.Max(low,Math.Min(high,n)):normal;}
  public static void Defaults(){Brightness=100;Colour=100;Edge=16;Smooth=45;Speed=20;Detail=9;Bars=true;Gaming=false;Source=App;}
  public static void Load(){
   try{
    if(!File.Exists(file))return;var t=File.GetLastWriteTimeUtc(file);if(t==seen)return;
    foreach(var line in File.ReadAllLines(file)){
     var p=line.Split('=');if(p.Length!=2)continue;var v=p[1].Trim();
     switch(p[0].Trim()){
      case "paused":Paused=v=="1";break;case "source":Source=Math.Max(0,Array.IndexOf(sources,v));break;case "mode":Gaming=v=="gaming";break;case "bars":Bars=v!="0";break;
      case "brightness":Brightness=Limit(v,5,100,100);break;case "colour":Colour=Limit(v,50,200,100);break;
      case "edge":Edge=Limit(v,5,40,16);break;case "light":Light=v;break;case "speed":Speed=Limit(v,20,24,20);break;case "detail":Detail=Limit(v,7,11,9);break;case "smooth":Smooth=Limit(v,0,1000,45);break;
     }
    }
    seen=t;
   }catch(IOException){}catch(UnauthorizedAccessException){}
  }
  public static void Save(){
   var text=new[]{"paused="+(Paused?1:0),"brightness="+Brightness,"colour="+Colour,"edge="+Edge,"smooth="+Smooth,"detail="+Detail,"speed="+Speed,"light="+Light,"bars="+(Bars?1:0),"mode="+(Gaming?"gaming":"cinematic"),"source="+sources[Source]};
   for(int i=0;i<5;i++)try{File.WriteAllLines(file+".new",text);if(File.Exists(file))File.Replace(file+".new",file,null);else File.Move(file+".new",file);return;}catch(IOException){Thread.Sleep(40);}
  }
 }
 static string statusNow;
 static void Status(string s){if(s==statusNow)return;try{File.WriteAllText(Prefs.StatusFile,s);statusNow=s;}catch(IOException){}}

 // Brightness and colour strength. Black stays black.
 static int[][] Adjust(int[][] cells){return Adjust(cells,Prefs.Brightness,Prefs.Colour);}
 static int[][] Adjust(int[][] cells,int b,int s){
  if(cells==null||(b==100&&s==100))return cells;
  return cells.Select(c=>{double l=.2126*c[0]+.7152*c[1]+.0722*c[2];return c.Select(v=>(int)Math.Round(Math.Max(0,Math.Min(255,l+(v-l)*s/100.0))*b/100.0)).ToArray();}).ToArray();
 }

 // One axis of black bars. a and b are the black depths seen on the two opposite sides, -1 when the whole picture is black.
 class BarAxis{
  public int Now;int before=-1,cand=-1;double candSince,openSince=-1;
  public void Reset(){Now=0;before=cand=-1;openSince=-1;}
  public bool Update(double t,int a,int b,int size){
   if(a<0||b<0){cand=-1;openSince=-1;return false;} // black screen says nothing about bars
   int lo=Math.Min(a,b),hi=Math.Max(a,b),was=Now;Func<int,int> tidy=v=>v<size*3/100?0:v;
   // Picture inside the bars on both sides: a full-screen scene. On one side only: probably player controls or subtitles, so be patient.
   if(lo<Now-1){if(openSince<0)openSince=t;if(t-openSince>=(hi<Now-1?1500:6000)){before=Now;Now=tidy(lo);openSince=-1;}}else openSince=-1;
   if(lo>Now+1&&hi-lo<=2&&lo>=size*3/100&&lo<=size*27/100){
    if(cand<0||Math.Abs(lo-cand)>1){cand=lo;candSince=t;}else if(t-candSince>=(Now==0?(Math.Abs(lo-before)<=1?1000:2500):8000)){Now=lo;cand=-1;}
   }else cand=-1;
   return Now!=was;
  }
 }
 // Black depth from both ends over several lines. Lines that are black throughout are ignored.
 static int[] BlackEnds(Func<int,int,int> pixel,int lines,int width,int length){
  int a=int.MaxValue,b=int.MaxValue;Func<int,int,bool> lit=(line,at)=>{for(int k=0;k<width;k++){int v=pixel(line*width+k,at);if(((v>>16)&255)>12||((v>>8)&255)>12||(v&255)>12)return true;}return false;};
  for(int l=0;l<lines;l++){
   int f=0;while(f<length&&!lit(l,f))f++;if(f==length)continue;
   int e=0;while(!lit(l,length-1-e))e++;a=Math.Min(a,f);b=Math.Min(b,e);
  }
  return a==int.MaxValue?new[]{-1,-1}:new[]{a,b};
 }
 // Percent positions of the sampled lines. Columns stay away from the middle, where subtitles sit.
 static readonly int[] BarColumns={8,16,24,76,84,92},BarRows={20,30,40,60,70,80};

 class Tray:IDisposable{
  public readonly Forms.ContextMenuStrip Menu=new Forms.ContextMenuStrip();readonly Forms.NotifyIcon icon;readonly Forms.Timer timer;Icon on,off;
  readonly Forms.ToolStripMenuItem status,pause,bars;Forms.ToolStripMenuItem fade;readonly List<Action> ticks=new List<Action>();public Action Quit=()=>{};
  public Tray(bool visible){
   status=new Forms.ToolStripMenuItem("Starting"){Enabled=false};pause=new Forms.ToolStripMenuItem("Pause lights",null,(s,e)=>Toggle());pause.Font=new Font(pause.Font,FontStyle.Bold);
   Menu.Items.Add(status);Menu.Items.Add(new Forms.ToolStripSeparator());Menu.Items.Add(pause);
   Pick("Lights run by",new[]{Prefs.App,Prefs.Signal},v=>v==Prefs.App?"This app":"SignalRGB",()=>Prefs.Source,v=>Prefs.Source=v);
   Pick("Mode",new[]{0,1},v=>v==0?"Cinematic (smooth fades)":"Gaming (no smoothing)",()=>Prefs.Gaming?1:0,v=>Prefs.Gaming=v==1);
   Pick("Brightness",new[]{100,80,60,40,25},v=>v+"%",()=>Prefs.Brightness,v=>Prefs.Brightness=v);
   Pick("Colour",new[]{100,120,140},v=>v==100?"Natural":v==120?"Richer":"Vivid",()=>Prefs.Colour,v=>Prefs.Colour=v);
   Pick("Speed",new[]{20,22,24},v=>v+" updates a second"+(v==20?" (safest)":""),()=>Prefs.Speed,v=>Prefs.Speed=v);
   Pick("Detail",new[]{7,9,11},v=>v==7?"Fewer colours at once (quickest)":v==9?"More colours at once":"Most colours at once (slowest)",()=>Prefs.Detail,v=>Prefs.Detail=v);
   Pick("Edge size",new[]{8,12,16,20,25,30,35,40},v=>v+"% of the screen"+(v==16?" (normal)":""),()=>Prefs.Edge,v=>Prefs.Edge=v);
   Pick("Smoothing",new[]{45,120,250,500},v=>v==45?"Normal":v==120?"Soft":v==250?"Very soft":"Slowest fade",()=>Prefs.Smooth,v=>Prefs.Smooth=v);fade=(Forms.ToolStripMenuItem)Menu.Items[Menu.Items.Count-1];
   bars=new Forms.ToolStripMenuItem("Ignore black bars",null,(s,e)=>{Prefs.Bars=!Prefs.Bars;Changed();});Menu.Items.Add(bars);
   Menu.Items.Add(new Forms.ToolStripSeparator());
   Menu.Items.Add("Reset settings",null,(s,e)=>{Prefs.Defaults();Changed();});
   Menu.Items.Add("Open log folder",null,(s,e)=>{try{Process.Start("explorer.exe","\""+Path.GetDirectoryName(Prefs.StatusFile)+"\"");}catch(Exception){}});
   Menu.Items.Add("Quit until next sign-in",null,(s,e)=>Quit());
   Menu.Opening+=(s,e)=>Refresh();on=Draw(true);off=Draw(false);
   if(visible){
    icon=new Forms.NotifyIcon{Icon=on,Text="H6098 backlight",ContextMenuStrip=Menu,Visible=true};icon.DoubleClick+=(s,e)=>Toggle();
    timer=new Forms.Timer{Interval=2000};timer.Tick+=(s,e)=>Refresh();timer.Start();
   }
   Refresh();
  }
  void Pick(string name,int[] values,Func<int,string> label,Func<int> get,Action<int> set){
   var top=new Forms.ToolStripMenuItem(name);
   foreach(int v in values){int x=v;var i=new Forms.ToolStripMenuItem(label(x),null,(s,e)=>{set(x);Changed();});top.DropDownItems.Add(i);ticks.Add(()=>i.Checked=get()==x);}
   Menu.Items.Add(top);
  }
  void Toggle(){Prefs.Paused=!Prefs.Paused;Changed();}
  void Changed(){Prefs.Save();Refresh();}
  public void Refresh(){
   string s="Starting";try{s=File.ReadAllText(Prefs.StatusFile);}catch(Exception){}
   if(Prefs.Paused)s="Paused";status.Text=s;pause.Text=Prefs.Paused?"Resume lights":"Pause lights";bars.Checked=Prefs.Bars;bars.Enabled=Prefs.Source==Prefs.App;Menu.Items.OfType<Forms.ToolStripMenuItem>().First(i=>i.Text=="Edge size").Enabled=bars.Enabled;fade.Enabled=!Prefs.Gaming;fade.Text=Prefs.Gaming?"Smoothing (Cinematic only)":"Smoothing";foreach(var t in ticks)t();
   if(icon!=null){var x="H6098: "+s;icon.Text=x.Length>63?x.Substring(0,63):x;var want=Prefs.Paused?off:on;if(icon.Icon!=want)icon.Icon=want;}
  }
  [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
  // A small TV with a coloured glow, grey while paused.
  static Icon Draw(bool lit){
   using(var b=new Bitmap(32,32)){
    using(var g=Graphics.FromImage(b)){
     g.SmoothingMode=SmoothingMode.AntiAlias;
     using(var glow=new LinearGradientBrush(new Rectangle(0,0,32,32),lit?Color.FromArgb(255,70,120):Color.Gray,lit?Color.FromArgb(50,140,255):Color.DimGray,20f))g.FillEllipse(glow,0,2,31,28);
     using(var dark=new SolidBrush(Color.FromArgb(18,20,28)))g.FillRectangle(dark,5,9,22,14);
    }
    IntPtr h=b.GetHicon();try{return (Icon)Icon.FromHandle(h).Clone();}finally{DestroyIcon(h);}
   }
  }
  public void Dispose(){if(timer!=null)timer.Dispose();if(icon!=null){icon.Visible=false;icon.Dispose();}Menu.Dispose();on.Dispose();off.Dispose();}
 }

 // Main process: tray icon on one thread, and one to restart the backlight process. Test mode uses the simulated light and ends by itself.
 static int Supervise(bool test){
  bool first;int code=0;
  using(var one=new Mutex(true,test?"Local\\H6098Bridge50Test":"Local\\H6098Bridge50",out first)){
   if(!first)return 0;
   string me=Process.GetCurrentProcess().MainModule.FileName;Process current=null;bool quit=false;object gate=new object();
   Directory.CreateDirectory(Path.GetDirectoryName(Prefs.StatusFile));Prefs.Load();
   string job="worker "+Process.GetCurrentProcess().Id+(test?" sim 46198 0":"");
   var loop=new Thread(()=>{
    while(!quit){
     try{
      var i=new ProcessStartInfo(me,job){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(me)};
      Process p;lock(gate){if(quit)return;p=current=Process.Start(i);}
      p.WaitForExit();
     }catch(Exception){}
     for(int k=0;k<35&&!quit;k++)Thread.Sleep(100);
    }
   }){IsBackground=true};loop.Start();
   var ui=new Thread(()=>{
    try{
     SetProcessDPIAware();Forms.Application.EnableVisualStyles();
     using(var tray=new Tray(true)){
      tray.Quit=()=>Forms.Application.ExitThread();
      if(test){var end=new Forms.Timer{Interval=9000};end.Tick+=(s,e)=>tray.Quit();end.Start();}
      Forms.Application.Run();
     }
    }catch(Exception){code=1;if(!test)loop.Join();} // no tray is better than no lights
   });
   ui.SetApartmentState(ApartmentState.STA);ui.Start();ui.Join();
   lock(gate){quit=true;try{if(current!=null&&!current.HasExited)current.Kill();}catch(Exception){}}
   loop.Join(3000);
  }
  return code;
 }

 [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool SetViewportOrgEx(IntPtr dc,int x,int y,IntPtr old);
 [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct Throttle{public uint Version,Control,State;}
 [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr p,int kind,ref Throttle t,int size);
 [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
 // Windows 11 may ignore precise timers in programs without a visible window. Ask it not to, and not to slow this process.
 static bool KeepPrecise(){var t=new Throttle{Version=1,Control=5,State=0};return SetProcessInformation(GetCurrentProcess(),4,ref t,12);}
 static double NapMs(){double t=clock.Elapsed.TotalMilliseconds;for(int i=0;i<40;i++)Thread.Sleep(1);return (clock.Elapsed.TotalMilliseconds-t)/40;}
 static void NapTest(){
  Console.WriteLine("1 ms wait really takes: start "+NapMs().ToString("0.0"));
  timeBeginPeriod(1);Console.WriteLine("  after asking for precise timers "+NapMs().ToString("0.0"));
  SetProcessDPIAware();var dc=GetDC(IntPtr.Zero);ReleaseDC(IntPtr.Zero,dc);Console.WriteLine("  after a screen handle "+NapMs().ToString("0.0"));
  using(var g=new GpuEdges()){g.WarmUp();Console.WriteLine("  during GPU capture "+NapMs().ToString("0.0"));}Console.WriteLine("  after GPU capture "+NapMs().ToString("0.0"));
  for(int i=0;i<4;i++)using(var g=new GpuEdges())g.WarmUp();Console.WriteLine("  after four more captures "+NapMs().ToString("0.0"));Thread.Sleep(3000);Console.WriteLine("  3 s later "+NapMs().ToString("0.0"));
  Console.WriteLine("  protection accepted: "+KeepPrecise()+", now "+NapMs().ToString("0.0"));Thread.Sleep(3000);Console.WriteLine("  3 s later "+NapMs().ToString("0.0"));
 }
 static int[][] BlendOld(int[][] target,ref double[][] state,double ms){
  if(state==null){state=target.Select(c=>c.Select(v=>(double)v).ToArray()).ToArray();return target;}
  double k=1-Math.Exp(-ms/Prefs.Smooth);var o=new int[50][];
  for(int i=0;i<50;i++){
   double far=0;for(int j=0;j<3;j++)far=Math.Max(far,Math.Abs(target[i][j]-state[i][j]));
   for(int j=0;j<3;j++)state[i][j]=far>=90||far<1.5?target[i][j]:state[i][j]+k*(target[i][j]-state[i][j]);
   o[i]=state[i].Select(v=>(int)Math.Round(v)).ToArray();
  }
  return o;
 }
 delegate int[][] Easer(int[][] t,ref double[][] s,double ms);
 // A bright shape sweeps past at 24 pictures a second. The lights take 20 samples a second.
 static void EaseTest(){
  Func<double,int[][]> scene=t=>{double q=Math.Floor(t*24)/24;return Enumerable.Range(0,50).Select(i=>{double d=Math.Abs((i+100-q*30)%50-25),v=Math.Exp(-d*d/60);return new[]{(int)(20+225*v),(int)(20+150*v),(int)(30+20*v)};}).ToArray();};
  foreach(int soft in new[]{45,250,500}){
   Prefs.Smooth=soft;double was=0;
   foreach(bool now in new[]{false,true}){
    Easer e=now?(Easer)Blend:BlendOld;double[][] st=null;var o=new List<int[][]>();
    for(int s=0;s<800;s++){var c=e(scene(s*.01),ref st,10);if(s%5==0&&s>100)o.Add(c);}
    double big=0,rough=0;int m=0;for(int k=2;k<o.Count;k++)for(int i=0;i<50;i++){big=Math.Max(big,Gap(o[k][i],o[k-1][i]));rough+=Math.Abs(o[k][i][0]-2*o[k-1][i][0]+o[k-2][i][0]);m++;}
    Console.WriteLine("Smoothing "+soft+(now?" new":" old")+": biggest step "+big.ToString("0")+", unevenness "+(rough/m).ToString("0.0"));
    if(!now)was=rough/m;else if(soft>45)Check(rough/m<was*.7,"smoother than before");
   }
  }
  var dark=Enumerable.Range(0,50).Select(i=>new[]{10,10,10}).ToArray();var bright=Enumerable.Range(0,50).Select(i=>new[]{230,220,200}).ToArray();
  double[][] x=null;Prefs.Smooth=45;Blend(dark,ref x,10);Check(Blend(bright,ref x,10)[0][0]==230,"a cut is instant on Normal");
  foreach(int soft in new[]{120,250,500}){
   x=null;Prefs.Smooth=soft;Blend(dark,ref x,10);int now=Blend(bright,ref x,10)[0][0],ms=10;Check(now<120,"a cut fades");while(now<210&&ms<3000){now=Blend(bright,ref x,10)[0][0];ms+=10;}
   Console.WriteLine("Smoothing "+soft+": scene cut 90% done in "+ms+" ms");Check(ms<=400,"a cut must still be quick");while(now!=230&&ms<9000){now=Blend(bright,ref x,10)[0][0];ms+=10;}Check(now==230,"fade finishes");
  }
  Prefs.Smooth=500;Prefs.Gaming=true;x=null;for(int s=0;s<200;s++){var c=scene(s*.01);var g=Blend(c,ref x,10);for(int i=0;i<50;i++)Check(Gap(c[i],g[i])==0,"gaming must not smooth");}Prefs.Gaming=false;Console.WriteLine("Gaming mode shows every colour unsmoothed");
  Prefs.Smooth=45;x=null;Blend(dark,ref x,10);easeNext=true;Check(Blend(bright,ref x,10)[0][0]<230,"bar change glides");easeNext=false;Prefs.Defaults();
 }
 static void FilmTest(){
  EaseTest();
  // 1. Black depth on drawn pictures, 480x270 like the shrunken 4K screen.
  Func<int,int,int,bool,int[]> depth=(barY,barX,seed,subs)=>{
   var r=new Random(seed);var p=new int[480*270];
   for(int y=barY;y<270-barY;y++)for(int x=barX;x<480-barX;x++)p[y*480+x]=(60+r.Next(150))<<16|(40+r.Next(150))<<8|r.Next(200);
   if(subs)for(int y=250;y<262;y++)for(int x=150;x<330;x++)p[y*480+x]=0xFFFFFF;
   var v=BlackEnds((k,at)=>p[at*480+BarColumns[k/4]*480/100+k%4],6,4,270);var h=BlackEnds((k,at)=>p[(BarRows[k/4]*270/100+k%4)*480+at],6,4,480);return new[]{v[0],v[1],h[0],h[1]};
  };
  Check(depth(35,0,1,false).SequenceEqual(new[]{35,35,0,0}),"2.39 film depth");Check(depth(35,0,2,true).SequenceEqual(new[]{35,35,0,0}),"subtitles inside the bar");
  Check(depth(0,60,3,false).SequenceEqual(new[]{0,0,60,60}),"4:3 depth");Check(depth(0,0,4,false).SequenceEqual(new[]{0,0,0,0}),"full picture");Check(depth(135,0,5,false)[0]==-1,"black screen");
  // 2. Behaviour over time, two looks a second.
  var a=new BarAxis();double t=0;Action<double,int,int> run=(sec,x,y)=>{for(double e=t+sec*1000;t<e;t+=500)a.Update(t,x,y,270);};
  run(2,35,35);Check(a.Now==0,"not before it is steady");run(2,35,35);Check(a.Now==35,"film bars found");
  run(20,-1,-1);Check(a.Now==35,"black scene keeps bars");run(4,35,3);Check(a.Now==35,"player controls keep bars");run(5,60,58);Check(a.Now==35,"dark scene keeps bars");
  run(1,0,0);Check(a.Now==35,"brief overlay keeps bars");run(1,35,35);run(2.5,0,0);Check(a.Now==0,"full-screen scene opens");run(2,35,35);Check(a.Now==35,"bars return");run(8,35,0);Check(a.Now==0,"one-sided picture wins in the end");
  a.Reset();run(20,4,60);Check(a.Now==0,"uneven black is not a bar");run(20,90,90);Check(a.Now==0,"too deep is not a bar");run(20,5,5);Check(a.Now==0,"thin black line ignored");
  Console.WriteLine("Black bar logic passed");
  // 3. Graphics capture inside forced bars must match a slow capture of the same area. Nothing is stored.
  SetProcessDPIAware();int sw=GetSystemMetrics(0),sh=GetSystemMetrics(1);
  foreach(var f in new[]{new[]{0,35},new[]{60,0}}){
   GpuEdges.Force=f;int bx=f[0]*8,by=f[1]*8;
   using(var g=new GpuEdges())using(var e=new Edges()){
    var c=g.WarmUp();var dc=GetDC(IntPtr.Zero);SetViewportOrgEx(dc,bx,by,IntPtr.Zero);int mid=255;
    for(int k=0;k<10&&mid>5;k++){var s=e.Read(dc,sw-2*bx,sh-2*by);mid=Enumerable.Range(0,50).Select(i=>Gap(c[i],s[i])).OrderBy(v=>v).ElementAt(25);if(mid>5)c=g.Read(20);}
    SetViewportOrgEx(dc,0,0,IntPtr.Zero);ReleaseDC(IntPtr.Zero,dc);Console.WriteLine("Capture inside bars "+bx+"x"+by+": median difference "+mid);Check(mid<=5,"capture inside bars");
   }
  }
  GpuEdges.Force=null;
  // 4. Edge size changes while running.
  using(var g=new GpuEdges()){Check(g.WarmUp()!=null,"capture");foreach(int e in new[]{40,25,8,16}){EdgePercent=e;for(int k=0;k<12;k++)Check(g.Read(20)!=null,"edge size "+e);}}
  // 5. Colour settings.
  var one=new[]{new[]{200,100,50},new[]{0,0,0}};Prefs.Brightness=50;var dim=Adjust(one);Check(dim[0].SequenceEqual(new[]{100,50,25})&&dim[1].Max()==0,"brightness");
  Prefs.Brightness=100;Prefs.Colour=140;var rich=Adjust(one);Check(rich[0][0]>200&&rich[0][2]<50&&rich[0].Max()<=255&&rich[1].Max()==0,"colour strength");Prefs.Defaults();
  Console.WriteLine("Edge size and colour settings passed");
  // 6. The power check must not hold up drawings.
  smooth=noWait=sim=true;double z=clock.Elapsed.TotalMilliseconds;simStatus=0;var lines=Console.Out;
  Live(16,()=>Wheel((clock.Elapsed.TotalMilliseconds-z)/2500));Check(simStatus>=3&&fallbacks==0,"power checks sent");Check(lateGaps<=2,"power check held up drawings");
  simOffAt=clock.Elapsed.TotalMilliseconds+1500;Live(20,()=>Wheel((clock.Elapsed.TotalMilliseconds-z)/2500));Check(endReason=="off","switched off while running");
  simOffAt=double.MaxValue;sim=false;Console.WriteLine("Pause-free power check passed, "+simStatus+" checks");
 }
 // Receives one packet from the real plugin code. Red carries the canvas column, green the row.
 static void CanvasTest(int port){
  using(var s=new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,port))){
   s.Client.ReceiveTimeout=15000;Console.WriteLine("ready");var from=new System.Net.IPEndPoint(System.Net.IPAddress.Any,0);var b=s.Receive(ref from);Packet(b,b.Length);
   Check(canvas!=null&&CanvasLive(),"canvas packet accepted");
   for(int i=0;i<50;i++){
    double x=i<9?0:i<25?(i-9)*2+.5:i<34?31:30.5-(i-34)*2,y=i<9?17.5-i*2:i<25?0:i<34?1.5+(i-25)*2:19;
    Check(Math.Abs(canvas[i][0]-(20+x*6))<=1&&Math.Abs(canvas[i][1]-(20+y*10))<=1,"canvas zone "+i);
   }
   var old=canvas;Packet(new byte[144],144);Packet(new byte[153],153);Packet(new byte[10],10);Check(ReferenceEquals(old,canvas),"other packets carry no colours");
   Console.WriteLine("Canvas zones: all 50 land on the right part of the strip");
  }
 }
 // Menu clicks reach the settings file. Saves a picture of the menu for checking by eye.
 static void TrayTest(string picture){
  Exception bad=null;var t=new Thread(()=>{try{
   Prefs.Defaults();Prefs.Paused=false;Forms.Application.EnableVisualStyles();
   using(var tray=new Tray(false)){
    Func<Forms.ToolStripItemCollection,string,Forms.ToolStripMenuItem> find=(c,n)=>c.OfType<Forms.ToolStripMenuItem>().First(i=>i.Text.StartsWith(n));
    find(find(tray.Menu.Items,"Brightness").DropDownItems,"60").PerformClick();find(find(tray.Menu.Items,"Edge").DropDownItems,"20").PerformClick();find(find(tray.Menu.Items,"Smoothing").DropDownItems,"Soft").PerformClick();find(tray.Menu.Items.OfType<Forms.ToolStripMenuItem>().First(i=>i.Text=="Colour").DropDownItems,"Vivid").PerformClick();find(find(tray.Menu.Items,"Speed").DropDownItems,"24").PerformClick();
    find(find(tray.Menu.Items,"Mode").DropDownItems,"Gaming").PerformClick();Check(Prefs.Ease==0&&Prefs.Smooth==120&&!find(tray.Menu.Items,"Smoothing").Enabled,"gaming mode");find(tray.Menu.Items,"Ignore").PerformClick();find(find(tray.Menu.Items,"Lights run by").DropDownItems,"SignalRGB").PerformClick();Check(!find(tray.Menu.Items,"Edge").Enabled,"screen settings are off for the canvas");find(tray.Menu.Items,"Pause").PerformClick();
    Check(Prefs.Paused&&find(tray.Menu.Items,"Resume")!=null,"pause");Prefs.Defaults();Prefs.Paused=false;Prefs.Load();
    Check(Prefs.Brightness==60&&Prefs.Edge==20&&Prefs.Smooth==120&&Prefs.Colour==140&&Prefs.Speed==24&&!Prefs.Bars&&Prefs.Paused&&Prefs.Gaming&&Prefs.Source==Prefs.Signal,"settings survive a reload");
    find(tray.Menu.Items,"Resume").PerformClick();find(tray.Menu.Items,"Reset").PerformClick();Check(!Prefs.Paused&&Prefs.Speed==20&&Prefs.Brightness==100&&Prefs.Edge==16&&Prefs.Bars,"reset");Check(!Prefs.Gaming&&Prefs.Ease==45&&find(tray.Menu.Items,"Smoothing").Enabled,"cinematic mode");Check(Prefs.Source==Prefs.App&&find(tray.Menu.Items,"Edge").Enabled,"reset source");
    tray.Menu.CreateControl();tray.Menu.PerformLayout();var size=tray.Menu.GetPreferredSize(Size.Empty);tray.Menu.Size=size;
    using(var b=new Bitmap(size.Width,size.Height)){tray.Menu.DrawToBitmap(b,new Rectangle(Point.Empty,size));b.Save(picture);}
   }}catch(Exception e){bad=e;}});
  t.SetApartmentState(ApartmentState.STA);t.Start();t.Join();if(bad!=null)throw bad;Console.WriteLine("Tray menu and settings file passed");
 }
}

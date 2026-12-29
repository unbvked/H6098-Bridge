// 50-group live trial: screen edges -> colour grouping -> A3 drawing at full link speed.
// live     : bounded run on the light
// livetest : offline checks and a simulated light, no Bluetooth
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

static partial class BleLab {
 [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr w);
 [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr w,IntPtr dc);
 [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
 [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
 [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
 [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
 [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr o);
 [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc,int mode);
 [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr dc,int x,int y,IntPtr old);
 [DllImport("gdi32.dll")] static extern bool GdiFlush();
 [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr d,int x,int y,int w,int h,IntPtr s,int sx,int sy,int sw,int sh,int rop);
 [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc,ref Header h,uint use,out IntPtr bits,IntPtr section,uint offset);
 [StructLayout(LayoutKind.Sequential)] struct Header{public int Size,Width,Height;public short Planes,Bits;public int Compression,ImageSize,X,Y,Used,Important;}

 // 32-bit top-down bitmap. Pixels are 0x00RRGGBB.
 class Canvas:IDisposable{
  public readonly IntPtr Dc;public readonly int W,H;readonly IntPtr bmp,old,bits;
  public Canvas(int w,int h){
   W=w;H=h;Dc=CreateCompatibleDC(IntPtr.Zero);
   var i=new Header{Size=40,Width=w,Height=-h,Planes=1,Bits=32};
   bmp=CreateDIBSection(Dc,ref i,0,out bits,IntPtr.Zero,0);
   if(bmp==IntPtr.Zero)throw new Exception("Could not create a bitmap");
   old=SelectObject(Dc,bmp);SetStretchBltMode(Dc,4);SetBrushOrgEx(Dc,0,0,IntPtr.Zero); // 4 = averaging
  }
  public int[] Pixels(){GdiFlush();var p=new int[W*H];Marshal.Copy(bits,p,0,p.Length);return p;}
  public void Set(int[] p){GdiFlush();Marshal.Copy(p,0,bits,p.Length);}
  public void Dispose(){SelectObject(Dc,old);DeleteObject(bmp);DeleteDC(Dc);}
 }
 // Depth of the tracked edge, percent of screen height, same on all four sides. Was 8.
 static int EdgePercent=16;
 // Averages a strip on each edge into 9/16/9/16 cells, clockwise from the bottom left.
 class Edges:IDisposable{
  // Windows scaling blends across cell borders, so capture 16 steps per cell and average here.
  readonly Canvas row=new Canvas(256,4),col=new Canvas(4,144);
  int[] Grab(Canvas c,IntPtr s,int x,int y,int w,int h){
   if(!StretchBlt(c.Dc,0,0,c.W,c.H,s,x,y,w,h,0xCC0020))throw new Exception("Screen capture failed");
   var p=c.Pixels();bool across=c.W>c.H;int n=across?16:9;var o=new int[n];
   for(int i=0;i<n;i++){
    int r=0,g=0,b=0;
    for(int k=0;k<16;k++)for(int j=0;j<4;j++){int v=across?p[j*c.W+i*16+k]:p[(i*16+k)*c.W+j];r+=(v>>16)&255;g+=(v>>8)&255;b+=v&255;}
    o[i]=(r+32)/64<<16|(g+32)/64<<8|(b+32)/64;
   }
   return o;
  }
  public int[][] Read(IntPtr s,int w,int h){
   int d=Math.Max(8,h*EdgePercent/100);
   var left=Grab(col,s,0,0,d,h);var top=Grab(row,s,0,0,w,d);
   var right=Grab(col,s,w-d,0,d,h);var bottom=Grab(row,s,0,h-d,w,d);
   return left.Reverse().Concat(top).Concat(right).Concat(bottom.Reverse()).Select(p=>{
    var c=new[]{(p>>16)&255,(p>>8)&255,p&255};
    return c.Max()<=11?new[]{0,0,0}:c; // same black threshold as calibration.json
   }).ToArray();
  }
  public void Dispose(){row.Dispose();col.Dispose();}
 }

 static readonly double[] linear=Enumerable.Range(0,256).Select(i=>{double x=i/255.0;return x<=0.04045?x/12.92:Math.Pow((x+0.055)/1.055,2.4);}).ToArray();
 static double[] Lab(int[] c){
  double r=linear[c[0]],g=linear[c[1]],b=linear[c[2]],t=1/3.0;
  double l=Math.Pow(.4122214708*r+.5363325363*g+.0514459929*b,t),m=Math.Pow(.2119034982*r+.6806995451*g+.1073969566*b,t),s=Math.Pow(.0883024619*r+.2817188376*g+.6299787005*b,t);
  return new[]{.2104542553*l+.793617785*m-.0040720468*s,1.9779984951*l-2.428592205*m+.4505937099*s,.0259040371*l+.7827717662*m-.808675766*s};
 }
 static int Gap(int[] a,int[] b){return Math.Max(Math.Abs(a[0]-b[0]),Math.Max(Math.Abs(a[1]-b[1]),Math.Abs(a[2]-b[2])));}
 static int FrameCount(int bytes){return 1+Math.Max(1,(bytes-14+16)/17);}
 static int Cost(List<List<int>> groups){
  int big=groups.Max(g=>g.Count);
  return FrameCount(7+4*Math.Max(1,groups.Count-1)+Math.Max(1,50-big));
 }
 // Merge similar colours only when that saves a whole write. Every cell stays within both tolerances
 // of its source, and each group shows one real input colour. The largest group becomes the background.
 // Stops merging as soon as the drawing fits in budget frames, so colours are never merged for nothing.
 static byte[] Compress(int[][] cells,double maxLab,int maxChannel,out int colours,int budget=2){
  var labs=cells.Select(Lab).ToArray();
  var d=new double[50,50];
  for(int i=0;i<50;i++)for(int j=0;j<50;j++){
   double x=labs[i][0]-labs[j][0],y=labs[i][1]-labs[j][1],z=labs[i][2]-labs[j][2];
   d[i,j]=Math.Max(Math.Sqrt(x*x+y*y+z*z)/maxLab,Gap(cells[i],cells[j])/(double)maxChannel);
  }
  var groups=Enumerable.Range(0,50).GroupBy(i=>cells[i][0]<<16|cells[i][1]<<8|cells[i][2]).Select(g=>g.ToList()).ToList();
  Func<List<int>,double[]> centre=g=>{ // {representative, squared cost}, or null when out of tolerance
   double[] best=null;
   foreach(int r in g){double sum=0;bool ok=true;foreach(int k in g){double v=d[r,k];if(v>1){ok=false;break;}sum+=v*v;}if(ok&&(best==null||sum<best[1]))best=new[]{(double)r,sum};}
   return best;
  };
  var best0=groups;int cost=Cost(groups);var work=groups.ToList();
  var info=work.Select(g=>centre(g)).ToList();
  while(work.Count>1&&cost>budget){
   int a=-1,b=-1;double inc=double.MaxValue;double[] merged=null;
   for(int i=1;i<work.Count;i++)for(int j=0;j<i;j++){
    if(d[(int)info[i][0],(int)info[j][0]]>2)continue;
    var c=centre(work[i].Concat(work[j]).ToList());if(c==null)continue;
    double v=c[1]-info[i][1]-info[j][1];if(v<inc){inc=v;a=i;b=j;merged=c;}
   }
   if(a<0)break;
   var u=work[a].Concat(work[b]).ToList();
   work.RemoveAt(a);info.RemoveAt(a);work.RemoveAt(b);info.RemoveAt(b);work.Add(u);info.Add(merged);
   int n=Cost(work);if(n<cost){cost=n;best0=work.ToList();}
  }
  colours=best0.Count;
  var ordered=best0.OrderByDescending(g=>g.Count).ToList();
  var back=cells[(int)centre(ordered[0])[0]];
  var body=new List<byte>{9,0,100,(byte)back[0],(byte)back[1],(byte)back[2],(byte)Math.Max(1,ordered.Count-1)};
  if(ordered.Count==1){body.AddRange(new byte[]{1,(byte)back[0],(byte)back[1],(byte)back[2],0});return body.ToArray();}
  foreach(var g in ordered.Skip(1)){var c=cells[(int)centre(g)[0]];body.Add((byte)g.Count);body.AddRange(c.Select(v=>(byte)v));body.AddRange(g.Select(v=>(byte)v));}
  return body.ToArray();
 }
 static int[][] Expand(byte[] b){
  var o=Enumerable.Range(0,50).Select(i=>new int[]{b[3],b[4],b[5]}).ToArray();int at=7;
  for(int g=0;g<b[6];g++){int n=b[at];var c=new int[]{b[at+1],b[at+2],b[at+3]};at+=4;for(int k=0;k<n;k++)o[b[at++]]=c;}
  if(at!=b.Length)throw new Exception("Body length mismatch");
  return o;
 }

 static bool sim;static int simWrites;
 // simFault: 0 accepts overlapping drawings, 1 rejects them, 2 never answers them. The real light's behaviour is unknown.
 static int simFault,simOpen;static bool simOverlap;
 // Simulated light. 3.75 ms per write and a 30 ms reply, both fitted to the ladder run.
 static void SimWrite(byte[] f){
  double end=clock.Elapsed.TotalMilliseconds+3.75;while(clock.Elapsed.TotalMilliseconds<end)Thread.Sleep(end-clock.Elapsed.TotalMilliseconds>1.5?1:0);
  simWrites++;if(f[0]==0xAA)simStatus++;
  if(f[0]==0xA3&&f[1]==0)simOverlap=Interlocked.CompareExchange(ref simOpen,0,0)>0;
  byte[] reply=f[0]==0xA3&&f[1]==0xFF?new byte[]{0xA3,3,0}:f[0]==0xAA?new byte[]{0xAA,f[1],(byte)(clock.Elapsed.TotalMilliseconds<simOffAt?1:0)}:null;
  if(reply==null)return;
  bool drawing=f[0]==0xA3;
  if(drawing&&simOverlap){if(simFault==2)return;if(simFault==1)reply[2]=1;}
  if(drawing)Interlocked.Increment(ref simOpen);
  ThreadPool.QueueUserWorkItem(_=>{Thread.Sleep(30);if(drawing)Interlocked.Decrement(ref simOpen);lock(notes)notes.Add(new Note{At=clock.Elapsed.TotalMilliseconds,Data=reply});arrived.Set();});
 }
 static string Spread(List<double> v){
  if(v.Count==0)return "-";var s=v.OrderBy(x=>x).ToList();
  return string.Format("median {0:0}, 95% under {1:0}, max {2:0} ms",s[s.Count/2],s[Math.Min(s.Count-1,s.Count*95/100)],s[s.Count-1]);
 }
 [DllImport("avrt.dll",CharSet=CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristicsW(string task,ref uint index);
 static double presented; // when Windows showed the newest captured image, 0 for synthetic sources
 class Shot{public int[][] Cells;public byte[] Body;public int Colours;public double Seen,CaptureMs,ColourMs,Step,Lag;}
 // Captures and compresses on its own thread. Only the newest picture is kept, so a slow capture never blocks sending.
 // The screen source itself waits for the next picture, so it needs only a short gap and is read the moment it appears.
 // Sources that answer at once keep the 16 ms gap.
 static volatile int feedGap=16;
 class Feed:IDisposable{
  readonly Func<int[][]> source;readonly Thread thread;readonly AutoResetEvent ready=new AutoResetEvent(false);
  volatile bool stop;volatile int[][] sent;volatile Exception error;Shot slot;readonly Palette palette=new Palette();
  public Feed(Func<int[][]> s){source=s;thread=new Thread(Run){IsBackground=true,Priority=ThreadPriority.AboveNormal};thread.Start();}
  void Run(){
   int[][] made=null,madeFor=null;double[][] state=null;double before=0,due=0,shownLast=0,step=0;
   try{
    while(!stop){
     while(clock.Elapsed.TotalMilliseconds<due&&!stop)Thread.Sleep(1);
     double a=clock.Elapsed.TotalMilliseconds;var c=source();due=a+feedGap;
     if(c!=null){c=Blend(c,ref state,a-before);before=a;if(made!=null&&Change(c,made)==0)c=made;}double b=clock.Elapsed.TotalMilliseconds;double shown=presented>0?presented:a;if(shown!=shownLast){step=shown-shownLast;shownLast=shown;}var prev=sent;
     if(c==null||(ReferenceEquals(c,made)&&ReferenceEquals(prev,madeFor))||Change(c,prev)<3){if(c!=null&&!ReferenceEquals(c,made))Interlocked.Exchange(ref slot,null);Thread.Sleep(1);continue;} // drops a waiting picture that is out of date
     int k;var body=palette.Encode(c,out k);
     Interlocked.Exchange(ref slot,new Shot{Cells=c,Body=body,Colours=k,Seen=shown,CaptureMs=b-a,ColourMs=clock.Elapsed.TotalMilliseconds-b,Step=step,Lag=clock.Elapsed.TotalMilliseconds-shown});
     made=c;madeFor=prev;ready.Set();Thread.Sleep(1);
    }
   }catch(Exception e){error=e;ready.Set();}
  }
  public Shot Next(int[][] last,int ms){
   sent=last;var q=Interlocked.Exchange(ref slot,null);
   if(q==null){ready.WaitOne(ms);q=Interlocked.Exchange(ref slot,null);}
   if(error!=null)throw new Exception("Capture stopped: "+error.Message);
   return q!=null&&Change(q.Cells,last)>=3?q:null;
  }
  // The send rhythm can settle just ahead of each new picture and then always send an old one.
  // When the next picture is due within 8 ms, wait for it. Never makes sending faster.
  public Shot Freshest(Shot q,int[][] last){
   double now=clock.Elapsed.TotalMilliseconds,due=q.Seen+q.Step+q.Lag;if(q.Step<=0||q.Step>60||due<now-3||due>now+8)return q;
   for(double end=due+4;;){
    int left=(int)Math.Ceiling(end-clock.Elapsed.TotalMilliseconds);if(left<=0)return q;
    ready.WaitOne(left);var n=Interlocked.Exchange(ref slot,null);if(n!=null)return Change(n.Cells,last)>=3?n:q;
   }
  }
  public void Dispose(){stop=true;thread.Join(2000);}
 }
 // Colour groups that persist between frames. A cell changes group only when that is clearly better,
 // and each group shows the average of its cells, so slow scenes move smoothly instead of jumping.
 class Palette{
  public static volatile int Budget=7;public static double Stick=.9;int[] own;
  static double Far(int[] c,double[] m){double x=c[0]-m[0],y=c[1]-m[1],z=c[2]-m[2];return x*x+y*y+z*z;}
  static double[] Mean(List<int> g,int[][] c){return new[]{g.Average(i=>c[i][0]),g.Average(i=>c[i][1]),g.Average(i=>c[i][2])};}
  static double Worst(List<int> g,int[][] c){var m=Mean(g,c);return g.Max(i=>Enumerable.Range(0,3).Max(j=>Math.Abs(c[i][j]-m[j])));}
  public byte[] Encode(int[][] c,out int colours){
   var exact=Enumerable.Range(0,50).GroupBy(i=>c[i][0]<<16|c[i][1]<<8|c[i][2]).Select(g=>g.ToList()).ToList();
   if(Cost(exact)<=Budget){Remember(exact);colours=exact.Count;return Body(exact,c);}
   var black=Enumerable.Range(0,50).Where(i=>c[i].Max()==0).ToList(); // black stays exactly black
   var lit=Enumerable.Range(0,50).Where(i=>c[i].Max()>0).ToList();
   List<List<int>> g1;
   if(own==null)g1=new List<List<int>>{lit};
   else g1=lit.GroupBy(i=>own[i]).Select(g=>g.ToList()).ToList();
   Func<List<List<int>>,int> cost=g=>Cost(black.Count>0?g.Concat(new[]{black}).ToList():g);
   for(int round=0;round<3;round++){
    var m=g1.Select(g=>Mean(g,c)).ToList();var next=m.Select(x=>new List<int>()).ToList();
    for(int g=0;g<g1.Count;g++)foreach(int i in g1[g]){
     int best=g;double at=Far(c[i],m[g])*Stick; // must be clearly closer to move
     for(int q=0;q<m.Count;q++)if(q!=g){double f=Far(c[i],m[q]);if(f<at){at=f;best=q;}}
     next[best].Add(i);
    }
    g1=next.Where(g=>g.Count>0).ToList();
   }
   while(cost(g1)>Budget&&g1.Count>1){ // too long: join the closest pair, unless that would show
    int a=0,b=1;double near=double.MaxValue;var m=g1.Select(g=>Mean(g,c)).ToList();
    for(int i=1;i<m.Count;i++)for(int j=0;j<i;j++){double x=m[i][0]-m[j][0],y=m[i][1]-m[j][1],z=m[i][2]-m[j][2],f=(x*x+y*y+z*z)*g1[i].Count*g1[j].Count/(g1[i].Count+g1[j].Count);if(f<near){near=f;a=j;b=i;}}
    var u=g1[a].Concat(g1[b]).ToList();if(Worst(u,c)>22)break;g1.RemoveAt(b);g1[a]=u;
   }
   for(;;){ // room left, or a visible error: split the group with the largest error
    int w=-1;double e=1;for(int i=0;i<g1.Count;i++){double x=Worst(g1[i],c);if(x>e){e=x;w=i;}}
    if(w<0)break;
    var m=Mean(g1[w],c);int far=g1[w].OrderByDescending(i=>Far(c[i],m)).First();
    var p=new[]{(double)c[far][0],c[far][1],c[far][2]};int other=g1[w].OrderByDescending(i=>Far(c[i],p)).First();
    var q2=new[]{(double)c[other][0],c[other][1],c[other][2]};
    var one=g1[w].Where(i=>Far(c[i],p)<=Far(c[i],q2)).ToList();var two=g1[w].Except(one).ToList();
    if(two.Count==0)break;
    var trial=g1.ToList();trial[w]=one;trial.Add(two);
    if(e<=22&&cost(trial)>Budget)break;
    g1=trial;
   }
   if(black.Count>0)g1.Add(black);
   Remember(g1);colours=g1.Count;return Body(g1,c);
  }
  void Remember(List<List<int>> g){own=new int[50];for(int k=0;k<g.Count;k++)foreach(int i in g[k])own[i]=k;}
  static byte[] Body(List<List<int>> g,int[][] c){
   var s=g.OrderByDescending(x=>x.Count).ToList();Func<List<int>,byte[]> tone=x=>Mean(x,c).Select(v=>(byte)Math.Round(v)).ToArray();
   var back=tone(s[0]);var b=new List<byte>{9,0,100,back[0],back[1],back[2],(byte)Math.Max(1,s.Count-1)};
   if(s.Count==1){b.Add(1);b.AddRange(back);b.Add(0);return b.ToArray();}
   foreach(var x in s.Skip(1)){b.Add((byte)x.Count);b.AddRange(tone(x));b.AddRange(x.Select(v=>(byte)v));}
   return b.ToArray();
  }
 }
 static volatile bool easeNext; // set when black bars change, so the glow glides instead of jumping
 // Eases colours. The further behind a cell is, the faster it catches up, without a sudden snap.
 // A real scene cut, many cells jumping within one picture, is instant up to Normal and a quick fade on the softer settings.
 // state holds the eased colour and the previous target of each cell.
 static int[][] Blend(int[][] target,ref double[][] state,double ms){
  if(state==null){state=target.Select(c=>new double[]{c[0],c[1],c[2],c[0],c[1],c[2],0}).ToArray();return target;}
  int jumps=0;for(int i=0;i<50;i++){double j=0;for(int k=0;k<3;k++)j=Math.Max(j,Math.Abs(target[i][k]-state[i][3+k]));if(j>=70)jumps++;}
  bool cut=jumps>=12&&!easeNext;if(jumps>=12)easeNext=false;var o=new int[50][];
  for(int i=0;i<50;i++){
   double far=0;for(int j=0;j<3;j++)far=Math.Max(far,Math.Abs(target[i][j]-state[i][j]));
   double pace=Prefs.Ease/(1+far*far/14400),share=Prefs.Ease<=0||far<1.5||(cut&&Prefs.Ease<=60)?1:1-Math.Exp(-ms/pace);
   if(cut&&share<1)state[i][6]=Prefs.Ease/4.0;                        // quick fade until this cell has arrived
   if(state[i][6]>0){if(share>=1)state[i][6]=0;else share=Math.Max(share,1-Math.Exp(-ms/state[i][6]));}
   for(int j=0;j<3;j++){state[i][j]+=share*(target[i][j]-state[i][j]);state[i][3+j]=target[i][j];}
   o[i]=new[]{(int)Math.Round(state[i][0]),(int)Math.Round(state[i][1]),(int)Math.Round(state[i][2])};
  }
  return o;
 }
 static int Change(int[][] a,int[][] b){return b==null?255:Enumerable.Range(0,50).Max(i=>Gap(a[i],b[i]));}
 static byte[] Compress(int[][] cells,int[][] last,out int k){
  bool moving=last==null||Enumerable.Range(0,50).Count(i=>Gap(cells[i],last[i])>=3)>=9;
  return Compress(cells,moving?.065:.035,moving?30:16,out k);
 }
 static bool smooth;
 static double Live(int seconds,Func<int[][]> source){
  if(!smooth)return Live(seconds,source,null);
  using(var feed=new Feed(source))return Live(seconds,source,feed);
 }
 // Filmed on the real light 2026-12-27: glow followed within about 0.2 s at 10, 15 and 20 a second, but froze at 27.
 // Rate is the tray setting. 20 is the safe default. 27 froze the light it was tested on.
 static volatile int Rate=20;static double PaceMs{get{return 1000.0/Rate;}}
 static int simStatus,lateGaps,powerReply=-1;static readonly byte[] AskPower=Seal(new byte[]{0xAA,1},20);
 static int fallbacks,doneLast,settleMs=20000;static bool noWait;
 // Takes replies that have arrived. Returns false when a drawing was rejected or its reply is overdue.
 static bool Collect(Queue<double> open,List<double> reply){
  lock(notes){
   foreach(var n in notes.Where(x=>x.Data.Length>=3&&x.Data[0]==0xA3&&x.Data[1]==3)){
    if(n.Data[2]!=0){notes.Clear();return false;}
    if(open.Count>0)reply.Add(n.At-open.Dequeue());
   }
   foreach(var n in notes.Where(x=>x.Data.Length>=3&&x.Data[0]==0xAA&&x.Data[1]==1))powerReply=n.Data[2];
   notes.Clear();
  }
  return open.Count==0||clock.Elapsed.TotalMilliseconds-open.Peek()<400;
 }
 static bool WaitOpen(Queue<double> open,List<double> reply,int allowed){
  for(;;){if(!Collect(open,reply))return false;if(open.Count<=allowed)return true;arrived.WaitOne(20);}
 }
 static double Live(int seconds,Func<int[][]> source,Feed feed){
  bool fast=noWait;var open=new Queue<double>();fallbacks=0;
  var capture=new List<double>();var shrink=new List<double>();var write=new List<double>();var turn=new List<double>();double nextStart=0,lastPlay=0,settled=clock.Elapsed.TotalMilliseconds;
  Console.WriteLine("Mode: "+(fast?"no reply wait, at most 2 unanswered drawings":"wait for each reply")+(feed==null?", single thread":", separate capture thread"));
  Action giveUp=()=>{fast=false;fallbacks++;open.Clear();Console.WriteLine("  Overlapping drawings failed, back to waiting for replies");Thread.Sleep(700);Clear();};
  var send=new List<double>();var age=new List<double>();
  double start=clock.Elapsed.TotalMilliseconds,report=start,contact=start,power=start;
  int done=0,prior=0,skipped=0,misses=0;long writes=0,colours=0;int[][] last=null;
  // 3000 drawings is the same ceiling the earlier trial used. Storage endurance is unknown.
  endReason=null;double asked=0;powerReply=-1;
  while(clock.Elapsed.TotalMilliseconds-start<seconds*1000.0&&done<drawLimit&&keepGoing()){
   double now=clock.Elapsed.TotalMilliseconds;progress=now;
   // Replies carry no number, so a silent loss only shows when all are due. Settle the count every second.
   bool settle=now-settled>(feed==null?1000:settleMs);if(settle)settled=now;
   if(fast&&!WaitOpen(open,send,settle?0:1)){giveUp();last=null;continue;}
   // Ask between drawings and pick the answer up later, so the colours never pause for it.
   if(fast&&feed!=null){
    if(powerReply>=0){if(powerReply!=1){endReason="off";Console.WriteLine("Stopped: the light is off");break;}power=now;asked=0;powerReply=-1;}
    else if(asked==0&&(now-power>5000||now-contact>3000)){asked=contact=now;Write(AskPower);}
   }
   if(fast&&feed!=null?asked>0&&now-asked>1500:now-power>5000||now-contact>3000){
    if(fast&&!WaitOpen(open,send,0)){giveUp();last=null;continue;}
    var alive=Read(0xAA,1);
    if(alive==null||alive[2]!=1){endReason=alive==null?"no answer":"off";Console.WriteLine("Stopped: the light is off or not answering");break;}
    power=contact=clock.Elapsed.TotalMilliseconds;asked=0;powerReply=-1;
   }
   if(now-report>=5000&&!everyday){Console.WriteLine("  {0,3:0} s  {1:0.0} frames/s",(now-start)/1000,(done-prior)*1000/(now-report));report=now;prior=done;}
   double seen,capMs,colMs;int[][] cells;byte[] body;int k;
   if(feed!=null){
    // Even spacing looks smoother than bursts, and keeps the queue in the light short.
    while(clock.Elapsed.TotalMilliseconds<nextStart)Thread.Sleep(1);
    var q=feed.Next(last,15);if(q==null){skipped++;continue;}if(Rate<=20)q=feed.Freshest(q,last); // waiting would eat into the higher rates
    cells=q.Cells;body=q.Body;k=q.Colours;seen=q.Seen;capMs=q.CaptureMs;colMs=q.ColourMs;
   }else{
    seen=clock.Elapsed.TotalMilliseconds;cells=source();capMs=clock.Elapsed.TotalMilliseconds-seen;double began=seen;if(presented>0)seen=presented;
    if(Change(cells,last)<3){skipped++;Thread.Sleep(5);continue;}
    body=Compress(cells,last,out k);colMs=clock.Elapsed.TotalMilliseconds-began-capMs;
   }
   var f=Frames(body,20);nextStart=Math.Max(nextStart+PaceMs,clock.Elapsed.TotalMilliseconds+PaceMs-5);
   if(!fast)Clear();double t=clock.Elapsed.TotalMilliseconds;
   foreach(var x in f)Write(x);
   capture.Add(capMs);shrink.Add(colMs);write.Add(clock.Elapsed.TotalMilliseconds-t);
   if(fast){
    open.Enqueue(t);Write(Play);contact=clock.Elapsed.TotalMilliseconds;
    if(lastPlay>0)turn.Add(contact-lastPlay);lastPlay=contact;
    last=cells;done++;writes+=f.Count+1;colours+=k;age.Add(contact-seen);continue;
   }
   var n=WaitFor(d=>d.Length>=3&&d[0]==0xA3&&d[1]==3,1000);
   if(n==null||n.Data[2]!=0){
    if(++misses>=3){endReason="drawings not accepted";Console.WriteLine("Stopped: 3 drawings were not accepted");break;}
    last=null;continue;
   }
   Write(Play);contact=clock.Elapsed.TotalMilliseconds;
   if(lastPlay>0)turn.Add(contact-lastPlay);lastPlay=contact;
   last=cells;done++;writes+=f.Count+1;colours+=k;send.Add(contact-t);age.Add(contact-seen);
  }
  if(fast&&!WaitOpen(open,send,0)){Console.WriteLine("  Last replies missing or rejected");misses++;}
  doneLast=done;lateGaps=turn.Count(v=>v>80);
  double total=(clock.Elapsed.TotalMilliseconds-start)/1000,fps=done/total;
  Console.WriteLine("Drawings {0} in {1:0.0} s = {2:0.0}/s, unchanged screens skipped {3}, not accepted {4}",done,total,fps,skipped,misses);
  if(done>0)Console.WriteLine("Average {0:0.0} colours and {1:0.0} writes per drawing",colours/(double)done,writes/(double)done);
  Console.WriteLine("Stages: capture "+Spread(capture)+" | colours "+Spread(shrink)+" | writes "+Spread(write));
  Console.WriteLine("Time between drawings: "+Spread(turn)+"; over 80 ms: "+turn.Count(v=>v>80)+"; fallbacks "+fallbacks);
  Console.WriteLine("Send + reply: "+Spread(send));
  Console.WriteLine((presented>0?"Shown on screen":"Screen read")+" to play command: "+Spread(age)+" (excludes the light's own delay)");
  return fps;
 }
 static void LiveScreen(int seconds){
  SetProcessDPIAware();int w=GetSystemMetrics(0),h=GetSystemMetrics(1);
  if(smooth){
   try{System.Diagnostics.Process.GetCurrentProcess().PriorityClass=System.Diagnostics.ProcessPriorityClass.High;Thread.CurrentThread.Priority=ThreadPriority.Highest;uint ix=0;AvSetMmThreadCharacteristicsW("Games",ref ix);}catch(Exception x){Console.WriteLine("Priority unchanged: "+x.Message);}
   System.Runtime.GCSettings.LatencyMode=System.Runtime.GCLatencyMode.SustainedLowLatency;
   for(int i=0;i<30;i++){int k;Frames(Compress(Wheel(i*.03),null,out k),20);} // compile the hot path before the first frame
  }
  Console.WriteLine("Main display "+w+"x"+h+", up to "+seconds+" s. Press Ctrl+C to stop early.");
  if(everyday){ // the screen is opened only when it is the colour source, so switching needs no reconnect
   GpuEdges g=null;Func<int[][]> pick=()=>{
    if(Prefs.Source==Prefs.Signal){feedGap=16;presented=0;return Adjust(canvas);}
    if(g==null){g=new GpuEdges();if(g.WarmUp()==null)throw new Exception("no first frame");}
    feedGap=8;return Adjust(g.Read(10));
   };
   int length=60;try{do{Live(length,pick);length=seconds;}while(endReason==null&&keepGoing());}finally{if(g!=null)g.Dispose();}
   return;
  }
  GpuEdges gpu=null;try{gpu=new GpuEdges();if(gpu.WarmUp()==null)throw new Exception("no first frame");}
  catch(Exception x){Console.WriteLine("GPU capture unavailable ("+x.Message+"), using the slower method");if(gpu!=null)gpu.Dispose();gpu=null;}
  if(gpu!=null){using(gpu){int f0=gpu.Fresh,span=seconds;feedGap=8;Live(span,()=>gpu.Read(smooth?10u:0u));Console.WriteLine("New screen images captured: "+(gpu.Fresh-f0));}return;}
  var dc=GetDC(IntPtr.Zero);
  using(var e=new Edges())try{Live(seconds,()=>e.Read(dc,w,h));}finally{ReleaseDC(IntPtr.Zero,dc);}
 }

 // Slow read sandwiched between two GPU reads: separates screen motion from a capture fault.
 static void CaptureTest(){
  SetProcessDPIAware();int w=GetSystemMetrics(0),h=GetSystemMetrics(1);var dc=GetDC(IntPtr.Zero);
  Func<int[][],int[][],int> mid=(a,b)=>Enumerable.Range(0,50).Select(i=>Gap(a[i],b[i])).OrderBy(v=>v).ElementAt(25);
  var motion=new List<double>();var diff=new List<double>();int[][] a1=null,s1=null;
  using(var e=new Edges())using(var g=new GpuEdges()){
   for(int i=0;i<40&&a1==null;i++)a1=g.Read(50);
   for(int k=0;k<25;k++){
    a1=g.Read(0);s1=e.Read(dc,w,h);var b1=g.Read(0);
    motion.Add(mid(a1,b1));diff.Add(Math.Min(mid(a1,s1),mid(b1,s1)));Thread.Sleep(60);
   }
   ReleaseDC(IntPtr.Zero,dc);
   Console.WriteLine("Main display "+w+"x"+h+", displays "+GetSystemMetrics(80)+", GPU source "+g.Size);
   Console.WriteLine("GPU to GPU (motion): "+string.Join(" ",motion));
   Console.WriteLine("GPU to slow:         "+string.Join(" ",diff));
   foreach(int i in new[]{0,4,8,9,16,24,25,29,33,34,42,49})Console.WriteLine("  cell "+i+": GPU "+string.Join(",",a1[i])+"  slow "+string.Join(",",s1[i]));
  }
 }
 // How far each step of the shown colours departs from the same step of the source, in levels.
 static void Tune(){
  foreach(int budget in new[]{6,7})foreach(double stick in new[]{.6,.75,.9,1.0}){
   Palette.Budget=budget;Palette.Stick=stick;Console.Write("budget "+budget+" stick "+stick+": ");
   try{JitterTest();}catch(Exception e){Console.WriteLine("  -> "+e.Message);}
  }
 }
 static void JitterTest(){
  var rnd=new Random(50);double z=0;int[][] src=null,o0=null,n0=null;var pal=new Palette();double oe=0,ne=0;int nm=0;double od=0,nd=0;var ow=new List<double>();var nw=new List<double>();int count=0;
  for(int f=0;f<300;f++){
   z+=1/30.0;var c=Enumerable.Range(0,50).Select(i=>{double p=i/50.0*6.283;return new[]{(int)(110+70*Math.Sin(p+z*.7)+rnd.Next(4)),(int)(100+60*Math.Sin(2*p-z*.5)+rnd.Next(4)),(int)(90+60*Math.Cos(p+z*.4)+rnd.Next(4))};}).ToArray();
   int k;var a=Compress(c,.065,30,out k);var b=pal.Encode(c,out k);var o=Expand(a);var n=Expand(b);
   for(int i=0;i<50;i++){oe+=Gap(c[i],o[i]);ne+=Gap(c[i],n[i]);nm=Math.Max(nm,Gap(c[i],n[i]));}ow.Add(FrameCount(a.Length)+1);nw.Add(FrameCount(b.Length)+1);
   if(src!=null)for(int i=0;i<50;i++)for(int j=0;j<3;j++){int s=c[i][j]-src[i][j];od+=Math.Abs(o[i][j]-o0[i][j]-s);nd+=Math.Abs(n[i][j]-n0[i][j]-s);count++;}
   src=c;o0=o;n0=n;
  }
  Console.WriteLine("Colour jitter per step: before "+(od/count).ToString("0.0")+", now "+(nd/count).ToString("0.0")+" levels; writes per drawing before "+ow.Average().ToString("0.0")+", now "+nw.Average().ToString("0.0"));
  Console.WriteLine("Colour error per cell: before "+(oe/15000).ToString("0.0")+", now "+(ne/15000).ToString("0.0")+", worst now "+nm);
  Check(nd<od*.6&&ne<oe&&nm<=30,"colour jitter");
  // Hard cases: random colours, half-black scenes and cuts must stay legal and within tolerance.
  double slow=0;for(int r=0;r<300;r++){
   var c=Enumerable.Range(0,50).Select(i=>r%3==0?new[]{rnd.Next(256),rnd.Next(256),rnd.Next(256)}:r%3==1?(i<25?new[]{0,0,0}:new[]{100+i*3,60+rnd.Next(20),40}):Wheel(r*.13)[i]).ToArray();
   int k;double t=clock.Elapsed.TotalMilliseconds;var b=pal.Encode(c,out k);t=clock.Elapsed.TotalMilliseconds-t;if(r>10)slow=Math.Max(slow,t);var x=Expand(b);
   Check(Frames(b,20).Count<=16,"drawing too long");
   for(int i=0;i<50;i++){Check(Gap(c[i],x[i])<=30,"palette tolerance");if(c[i].Max()==0)Check(x[i].Max()==0,"black must stay black");}
  }
  Console.WriteLine("Hard cases within tolerance, slowest "+slow.ToString("0.0")+" ms");
 }
 static void FastTest(){
  JitterTest();settleMs=2000;
  smooth=true;sim=true;double z=clock.Elapsed.TotalMilliseconds;Func<double> sec=()=>(clock.Elapsed.TotalMilliseconds-z)/1000;
  Func<int[][]> rainbow=()=>Wheel(sec()*.4);
  Func<int[][]> scene=()=>{double q=sec();return Enumerable.Range(0,50).Select(i=>{int b=(int)(i/5);double v=.5+.5*Math.Sin(q*3+b);return new[]{(int)(30+200*v),(int)(40+15*b),(int)(210-170*v)};}).ToArray();};
  Console.WriteLine("--- 10-colour scene, waiting");noWait=false;double slow=Live(6,scene);
  Console.WriteLine("--- 10-colour scene, no wait");noWait=true;double quick=Live(6,scene);Check(quick>18&&quick<=20.5&&quick>slow&&fallbacks==0,"steady 20 a second");
  Console.WriteLine("--- rainbow, no wait");Live(5,rainbow);Check(fallbacks==0,"rainbow fallbacks");
  Console.WriteLine("--- still picture, no wait");int w0=simWrites;Live(3,()=>Wheel(0));Check(simWrites-w0<=20&&doneLast==1,"a still picture must be drawn once");
  Console.WriteLine("--- light rejects overlap");simFault=1;Live(5,scene);Check(fallbacks==1&&doneLast>30,"recovery after rejection");
  Console.WriteLine("--- light ignores overlap");simFault=2;Live(5,scene);Check(fallbacks==1&&doneLast>30,"recovery after silence");
  simFault=0;sim=false;Console.WriteLine("No-wait self-test passed. The real light may still behave differently.");
 }
 static void LiveTest(){
  // 1. Mapping: each edge cell of a synthetic screen gets its own colour, including the corners' owners.
  const int W=1600,H=900;int depth=H*EdgePercent/100;
  using(var c=new Canvas(W,H))using(var e=new Edges()){
   var p=new int[W*H];
   Func<int,int> tag=i=>(40+i*4)<<16|(240-i*4)<<8|(i%2==0?60:180);
   // Sides and top/bottom overlap at the corners, so each pair is painted and checked on its own. All 50 cells count.
   int worst=0;
   foreach(bool sides in new[]{true,false}){
    for(int y=0;y<H;y++)for(int x=0;x<W;x++){
     int i=-1;
     if(sides){if(x<depth)i=(H-1-y)*9/H;else if(x>=W-depth)i=25+y*9/H;}
     else{if(y<depth)i=9+x*16/W;else if(y>=H-depth)i=34+(W-1-x)*16/W;}
     p[y*W+x]=i<0?0:tag(i);
    }
    c.Set(p);
    foreach(var got in new[]{e.Read(c.Dc,W,H),BoxCells(p,W,H)})for(int i=0;i<50;i++){
     if((i<9||(i>=25&&i<34))!=sides)continue;
     int t=tag(i);worst=Math.Max(worst,Gap(got[i],new[]{(t>>16)&255,(t>>8)&255,t&255}));
    }
   }
   Console.WriteLine("Mapping: all 50 cells at "+EdgePercent+"% depth, worst channel error "+worst);Check(worst<=6,"edge mapping");
  }
  // 2. Grouping keeps every cell within tolerance and never costs more than exact colours.
  var rnd=new Random(6098);double slow=0,sum=0;int runs=240;
  for(int r=0;r<runs;r++){
   int kind=r%4;double ph=rnd.NextDouble();
   var cells=Enumerable.Range(0,50).Select(i=>
    kind==0?new[]{rnd.Next(256),rnd.Next(256),rnd.Next(256)}:
    kind==1?Wheel(ph)[i]:
    kind==2?new[]{Math.Min(255,60+i*3),40+rnd.Next(6),90+rnd.Next(6)}:
    i<20?new[]{0,0,0}:new[]{200,120+i,30}).ToArray();
   bool m=r%8>=4;int k;double t=clock.Elapsed.TotalMilliseconds;
   var b=Compress(cells,m?.065:.035,m?30:16,out k);t=clock.Elapsed.TotalMilliseconds-t;if(r>8){slow=Math.Max(slow,t);sum+=t;}
   var back=Expand(b);
   for(int i=0;i<50;i++){
    var x=Lab(cells[i]);var y=Lab(back[i]);double dl=Math.Sqrt(x.Zip(y,(u,v)=>(u-v)*(u-v)).Sum());
    Check(Gap(cells[i],back[i])<=(m?30:16)&&dl<=(m?.065:.035)+1e-9,"colour tolerance, frame "+r);
   }
   var joined=Frames(b,20);Check(joined.Count<=16&&joined.Count==FrameCount(b.Length),"frame count");
  }
  Console.WriteLine("Grouping: "+runs+" frames within tolerance, average "+(sum/(runs-9)).ToString("0.0")+" ms, worst "+slow.ToString("0.0")+" ms");
  // 3. Real screen read speed. Values are not stored or printed.
  SetProcessDPIAware();int sw=GetSystemMetrics(0),sh=GetSystemMetrics(1);var dc=GetDC(IntPtr.Zero);var cap=new List<double>();
  using(var e=new Edges()){for(int i=0;i<20;i++){double t=clock.Elapsed.TotalMilliseconds;e.Read(dc,sw,sh);cap.Add(clock.Elapsed.TotalMilliseconds-t);}}
  int[][] slowCells;using(var e=new Edges())slowCells=e.Read(dc,sw,sh);
  using(var g=new GpuEdges()){
   int[][] c=g.WarmUp();Check(c!=null,"GPU capture gave no frame");
   var off=Enumerable.Range(0,50).Select(i=>Gap(c[i],slowCells[i])).OrderBy(v=>v).ToList();
   for(int k=0;k<8&&off[25]>5;k++){ // moving content: retry with a slow read taken next to a GPU read
    using(var e=new Edges())slowCells=e.Read(dc,sw,sh);c=g.Read(0);
    off=Enumerable.Range(0,50).Select(i=>Gap(c[i],slowCells[i])).OrderBy(v=>v).ToList();Console.WriteLine("  capture comparison retried");
   }
   Check(off[25]<=5,"GPU and slow capture disagree");
   Console.WriteLine("GPU and slow capture differ by median "+off[25]+", max "+off[49]+" levels (the screen can change between the two)");
   var gt=new List<double>();double from=clock.Elapsed.TotalMilliseconds;int seen=g.Fresh;
   while(clock.Elapsed.TotalMilliseconds-from<4000){int n=g.Fresh;double t=clock.Elapsed.TotalMilliseconds;g.Read(0);if(g.Fresh>n)gt.Add(clock.Elapsed.TotalMilliseconds-t);else Thread.Sleep(1);}
   Console.WriteLine("GPU capture: "+(g.Fresh-seen)+" new frames in 4 s, "+Spread(gt));
  }
  ReleaseDC(IntPtr.Zero,dc);Console.WriteLine("Slow screen read at "+sw+"x"+sh+": "+Spread(cap));
  // 4. Whole loop against the simulated light.
  sim=true;double z=clock.Elapsed.TotalMilliseconds;Func<double> sec=()=>(clock.Elapsed.TotalMilliseconds-z)/1000;
  Console.WriteLine("Simulated: moving full rainbow, 50 colours");double worstCase=Live(7,()=>Wheel(sec()*.4));
  Console.WriteLine("Simulated: moving two-colour scene with a dark background");
  Live(7,()=>{int at=(int)(sec()*20)%50;return Enumerable.Range(0,50).Select(i=>{int q=(i-at+50)%50;return q<10?new[]{210,60,20}:q<18?new[]{30,80,200}:new[]{0,0,0};}).ToArray();});
  Console.WriteLine("Simulated: still picture");int before=simWrites;Live(4,()=>Wheel(0));
  Check(simWrites-before<=20,"a still picture must be drawn once");Check(worstCase>5,"simulated speed");
  sim=false;Console.WriteLine("Live self-test passed. Simulated speeds are estimates, not light measurements.");
 }
}

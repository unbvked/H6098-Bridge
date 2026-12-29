// H6098 Bluetooth lab. Lighting frames and documented reads only.
// selftest : offline framing checks
// info     : read-only. Link parameters, characteristics, versions, Wi-Fi function list
// ladder   : same 50-colour drawing at decreasing write gaps, stops at the first failure
// mtu      : one 20-byte drawing, then one drawing cut into longer frames
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Foundation;
using Windows.Storage.Streams;

static partial class BleLab {
 static readonly Guid Svc=new Guid("00010203-0405-0607-0809-0a0b0c0d1910");
 static readonly Guid Wr=new Guid("00010203-0405-0607-0809-0a0b0c0d2b11");
 static readonly Guid Nt=new Guid("00010203-0405-0607-0809-0a0b0c0d2b10");
 [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);

 // Encoded link, ported from govee-toolkit ble/encode.rs (MIT, see THIRD-PARTY-NOTICES.md): AES-128 per 16-byte block, RC4 for the tail.
 class Codec{
  readonly ICryptoTransform enc,dec;readonly byte[] table=new byte[256];
  public Codec(byte[] seed){
   var a=Aes.Create();a.Mode=CipherMode.ECB;a.Padding=PaddingMode.None;a.Key=seed;
   enc=a.CreateEncryptor();dec=a.CreateDecryptor();
   for(int i=0;i<256;i++)table[i]=(byte)i;
   for(int i=0,j=0;i<256;i++){j=(j+table[i]+seed[i%16])&255;var t=table[i];table[i]=table[j];table[j]=t;}
  }
  public byte[] Encode(byte[] d){return Apply(d,enc);}
  public byte[] Decode(byte[] d){return Apply(d,dec);}
  byte[] Apply(byte[] d,ICryptoTransform x){
   var o=new byte[d.Length];int n=d.Length/16*16;
   lock(x)for(int at=0;at<n;at+=16)x.TransformBlock(d,at,16,o,at);
   var s=(byte[])table.Clone();
   for(int at=n,i=0,j=0;at<d.Length;at++){i=(i+1)&255;j=(j+s[i])&255;var t=s[i];s[i]=s[j];s[j]=t;o[at]=(byte)(d[at]^s[(s[i]+s[j])&255]);}
   return o;
  }
 }
 static readonly Codec Base=new Codec(Convert.FromBase64String("TWFraW"+"5nTGlm"+"ZVNtYX"+"J0ZQ=="));
 static volatile Codec codec; static bool encodedLink;
 static byte[] Hello(byte kind){
  var b=new byte[19];new Random().NextBytes(b);b[0]=0xE7;b[1]=kind;return Seal(b,20);
 }
 static void Handshake(){
  codec=Base;
  Clear();Write(Hello(1));
  var n=WaitFor(d=>d.Length==20&&d[0]==0xE7&&d[1]==1,2000);
  if(n==null)throw new Exception("The light did not answer the handshake");
  var next=new Codec(n.Data.Skip(2).Take(16).ToArray());
  Clear();Write(Hello(2));
  if(WaitFor(d=>d.Length==20&&d[0]==0xE7&&d[1]==2,2000)==null)throw new Exception("The light did not confirm the handshake");
  codec=next;Console.WriteLine("  encoded link established");
 }

 static BluetoothLEDevice dev; static GattSession session; static GattDeviceService service;
 static GattCharacteristic wr,nt;
 static readonly Stopwatch clock=Stopwatch.StartNew();
 class Note{public double At;public byte[] Data;}
 static readonly List<Note> notes=new List<Note>();
 static readonly AutoResetEvent arrived=new AutoResetEvent(false);

 static T Await<T>(IAsyncOperation<T> op,int ms){
  var w=Stopwatch.StartNew();
  while(op.Status==AsyncStatus.Started){
   if(w.ElapsedMilliseconds>ms){op.Cancel();throw new TimeoutException("Bluetooth call timed out");}
   if(w.ElapsedMilliseconds<3)Thread.Yield();else Thread.Sleep(1);
  }
  return op.GetResults();
 }
 static byte[] Bytes(IBuffer b){var d=new byte[b.Length];using(var r=DataReader.FromBuffer(b))r.ReadBytes(d);return d;}
 static IBuffer Buf(byte[] f){using(var w=new DataWriter()){w.WriteBytes(f);return w.DetachBuffer();}}
 static string Hex(byte[] b){return BitConverter.ToString(b).Replace('-',' ');}
 static byte[] Seal(byte[] body,int size){
  if(body.Length>size-1)throw new ArgumentException("Frame too long");
  var f=new byte[size];Array.Copy(body,f,body.Length);
  for(int i=0;i<size-1;i++)f[size-1]^=f[i];
  return f;
 }

 // Same body layout as drawing.cjs: effect 9, speed 0, brightness 100, background, groups.
 static byte[] Body(int[][] cells){
  var groups=new List<KeyValuePair<int[],List<int>>>();
  for(int i=0;i<cells.Length;i++){
   int[] c=cells[i];
   var g=groups.FirstOrDefault(x=>x.Key[0]==c[0]&&x.Key[1]==c[1]&&x.Key[2]==c[2]);
   if(g.Key==null){g=new KeyValuePair<int[],List<int>>(c,new List<int>());groups.Add(g);}
   g.Value.Add(i);
  }
  var b=new List<byte>{9,0,100,0,0,0,(byte)groups.Count};
  foreach(var g in groups){
   b.Add((byte)g.Value.Count);b.AddRange(g.Key.Select(v=>(byte)v));b.AddRange(g.Value.Select(v=>(byte)v));
  }
  return b.ToArray();
 }
 static List<byte[]> Frames(byte[] body,int size){
  int head=size-6,piece=size-3;
  var parts=new List<byte[]>{body.Take(head).ToArray()};
  int at=head;
  do{parts.Add(body.Skip(at).Take(piece).ToArray());at+=piece;}while(at<body.Length);
  var f=new List<byte[]>();
  for(int i=0;i<parts.Count;i++){
   byte[] pre=i==0?new byte[]{0xA3,0,1,(byte)parts.Count,3}:new byte[]{0xA3,(byte)(i==parts.Count-1?0xFF:i)};
   f.Add(Seal(pre.Concat(parts[i]).ToArray(),size));
  }
  return f;
 }
 static readonly byte[] Play=Seal(new byte[]{0x33,5,0x0A,0x20,3},20);

 // 50 distinct colours, a hue wheel rotated by phase. Worst case for transfer size.
 static int[][] Wheel(double phase){
  return Enumerable.Range(0,50).Select(i=>Enumerable.Range(0,3)
   .Select(k=>(int)Math.Round(100+95*Math.Cos(2*Math.PI*(i/50.0+phase-k/3.0)))).ToArray()).ToArray();
 }
 // Physical map: 0-8 left, 9-24 top, 25-33 right, 34-49 bottom.
 static int[][] Sides(int[] l,int[] t,int[] r,int[] b){
  return Enumerable.Range(0,50).Select(i=>i<9?l:i<25?t:i<34?r:b).ToArray();
 }

 // 0 means: use the first H6098 that announces itself.
 static ulong Address(string s){return System.Text.RegularExpressions.Regex.IsMatch(s,"^([0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}$")?Convert.ToUInt64(s.Replace(":",""),16):0;}
 static void Connect(ulong address,bool fast){
  bool search=address==0;
  var seen=new ManualResetEventSlim(false);
  var type=BluetoothAddressType.Random;string name="";short rssi=0;int flags=-1;
  var w=new BluetoothLEAdvertisementWatcher{ScanningMode=BluetoothLEScanningMode.Active};
  w.Received+=(s,e)=>{if(address==0&&e.Advertisement.LocalName.StartsWith("Govee_H6098",StringComparison.OrdinalIgnoreCase))address=e.BluetoothAddress;if(address!=0&&e.BluetoothAddress==address){type=e.BluetoothAddressType;if(e.Advertisement.LocalName!="")name=e.Advertisement.LocalName;rssi=e.RawSignalStrengthInDBm;
   foreach(var m in e.Advertisement.ManufacturerData){var d=Bytes(m.Data);if((m.CompanyId>>8)==0x88&&d.Length>=4&&d[0]==0xEC){flags=m.CompanyId&255;if((flags&0x40)!=0)encodedLink=true;}}
   seen.Set();}};
  w.Start();
  bool ok=seen.Wait(20000);if(ok)Thread.Sleep(search?1000:400);
  w.Stop();
  if(ok&&search)Console.WriteLine("Using the light at "+string.Join(":",Enumerable.Range(0,6).Select(i=>((address>>(40-8*i))&255).ToString("X2")))+". To always use this one, set light= in settings.txt");
  if(!ok)throw new Exception("Light is not advertising. Something else holds the Bluetooth link, or it is out of range.");
  Console.WriteLine("Found "+name+" at "+rssi+" dBm, link flags "+(flags<0?"not seen":"0x"+flags.ToString("X2"))+(encodedLink?" (encoded)":""));
  dev=Await(BluetoothLEDevice.FromBluetoothAddressAsync(address,type),10000);
  if(dev==null)throw new Exception("Windows could not open the light");
  session=Await(GattSession.FromDeviceIdAsync(dev.BluetoothDeviceId),10000);
  session.MaintainConnection=true;
  var sr=Await(dev.GetGattServicesForUuidAsync(Svc,BluetoothCacheMode.Uncached),15000);
  if(sr.Status!=GattCommunicationStatus.Success||sr.Services.Count==0)throw new Exception("Lighting service: "+sr.Status);
  service=sr.Services[0];
  var cr=Await(service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached),10000);
  foreach(var c in cr.Characteristics){
   Console.WriteLine("  characteristic "+c.Uuid.ToString().Substring(32)+"  "+c.CharacteristicProperties);
   if(c.Uuid==Wr)wr=c;if(c.Uuid==Nt)nt=c;
  }
  if(wr==null||nt==null)throw new Exception("Expected characteristics are missing");
  nt.ValueChanged+=(s,e)=>{var n=new Note{At=clock.Elapsed.TotalMilliseconds,Data=Bytes(e.CharacteristicValue)};if(codec!=null)n.Data=codec.Decode(n.Data);lock(notes)notes.Add(n);arrived.Set();};
  var st=Await(nt.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify),10000);
  if(st!=GattCommunicationStatus.Success)throw new Exception("Notifications: "+st);
  if(encodedLink)Handshake();
  Link("initial");
  if(fast)Fast();
 }
 static BluetoothLEPreferredConnectionParametersRequest request;
 static void Fast(){
  try{
   request=dev.RequestPreferredConnectionParameters(BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
   Console.WriteLine("  throughput-optimised link request: "+request.Status);
   Thread.Sleep(1500);Link("after request");
  }catch(Exception e){Console.WriteLine("  link request unavailable: "+e.Message);}
 }
 static void Link(string label){
  string p="unavailable";
  try{var c=dev.GetConnectionParameters();p=(c.ConnectionInterval*1.25)+" ms interval, latency "+c.ConnectionLatency;}catch(Exception e){p=e.Message;}
  Console.WriteLine("  link "+label+": "+p+", max ATT PDU "+session.MaxPduSize);
 }
 static void Close(){
  try{Thread.Sleep(400);if(request!=null)request.Dispose();if(service!=null)service.Dispose();if(session!=null)session.Dispose();if(dev!=null)dev.Dispose();}catch{}
 }
 static void Write(byte[] f){
  if(sim){SimWrite(f);return;}
  var s=Await(wr.WriteValueAsync(Buf(codec==null?f:codec.Encode(f)),GattWriteOption.WriteWithoutResponse),3000);
  if(s!=GattCommunicationStatus.Success)throw new Exception("Write: "+s);
 }
 static void Clear(){lock(notes)notes.Clear();arrived.Reset();}
 static Note WaitFor(Func<byte[],bool> match,int ms){
  double end=clock.Elapsed.TotalMilliseconds+ms;
  for(;;){
   lock(notes){var n=notes.FirstOrDefault(x=>match(x.Data));if(n!=null)return n;}
   int left=(int)(end-clock.Elapsed.TotalMilliseconds);if(left<=0)return null;
   arrived.WaitOne(Math.Min(left,50));
  }
 }
 static byte[] Read(params byte[] cmd){
  for(int k=0;k<2;k++){
   Clear();Write(Seal(cmd,20));
   var n=WaitFor(d=>d.Length>=2&&d[0]==cmd[0]&&d[1]==cmd[1],1200);
   if(n!=null)return n.Data;
  }
  return null;
 }
 // Real light: does a drawing with fewer packets get confirmed sooner? Sizes alternate, so drift affects all alike.
 static void SizeTest(){
  var sizes=new[]{1,5,17,25,33};var ack=sizes.Select(x=>new List<double>()).ToArray();var packets=new int[5];var bad=new int[5];int step=0;
  for(int i=0;i<275;i++){
   int m=(i*2+i/5)%5,n0=sizes[m];var wheel=Wheel(step++*.01);var cells=Enumerable.Range(0,50).Select(z=>wheel[z*n0/50*50/n0]).ToArray();
   var f=Frames(Body(cells),20);packets[m]=f.Count+1;Clear();double t=clock.Elapsed.TotalMilliseconds;foreach(var x in f)Write(x);Write(Play);
   var n=WaitFor(d=>d.Length>=3&&d[0]==0xA3&&d[1]==3,1000);if(n==null||n.Data[2]!=0)bad[m]++;else ack[m].Add(n.At-t);
   while(clock.Elapsed.TotalMilliseconds<t+70)Thread.Sleep(1);
  }
  for(int m=0;m<5;m++)Console.WriteLine(sizes[m]+" colours, "+packets[m]+" packets: light confirmed "+Spread(ack[m])+", not accepted "+bad[m]);
 }
 static bool Alive(){var d=Read(0xAA,1);return d!=null&&d[2]==1;}
 static string Ascii(byte[] d){return d==null?"no answer":Encoding.ASCII.GetString(d,2,d.Length-3).TrimEnd('\0');}

 static void Info(){
  var on=Read(0xAA,1);var lv=Read(0xAA,4);
  Console.WriteLine("Power "+(on==null?"no answer":on[2].ToString())+", brightness "+(lv==null?"no answer":lv[2].ToString()));
  var seg=Read(0xAA,0x0F);var ic=Read(0xAA,0x40);
  Console.WriteLine("Segments "+(seg==null?"no answer":seg[2].ToString())+", ICs "+(ic==null?"no answer":(ic[2]*256+ic[3]).ToString()));
  Console.WriteLine("Hardware "+Ascii(Read(0xAA,0x20))+", software "+Ascii(Read(0xAA,0x21)));
  var mode=Read(0xAA,5);Console.WriteLine("Mode "+(mode==null?"no answer":Hex(mode)));
  var rtt=new List<double>();
  for(int i=0;i<15;i++){Clear();double a=clock.Elapsed.TotalMilliseconds;Write(Seal(new byte[]{0xAA,1},20));var n=WaitFor(d=>d[0]==0xAA&&d[1]==1,1000);if(n!=null)rtt.Add(n.At-a);}
  if(rtt.Count>0){rtt.Sort();Console.WriteLine("Read round trip: "+rtt.Count+"/15, min "+rtt[0].ToString("0")+" median "+rtt[rtt.Count/2].ToString("0")+" max "+rtt[rtt.Count-1].ToString("0")+" ms");}
  Functions();
 }
 // Documented read: ble.md section 10.
 static void Functions(){
  Console.WriteLine("Wi-Fi function list (AB 03):");
  Clear();Write(Seal(new byte[]{0xAB,3},20));
  if(WaitFor(d=>d.Length==20&&d[0]==0xAB&&d[1]==0xFF,3000)==null){
   lock(notes)foreach(var n in notes)Console.WriteLine("  partial: "+Hex(n.Data));
   Console.WriteLine("  No complete answer. The light does not report the list, which proves nothing about LAN by itself.");return;
  }
  List<byte[]> f;lock(notes)f=notes.Select(n=>n.Data).Where(d=>d.Length==20&&d[0]==0xAB).ToList();
  foreach(var d in f)Console.WriteLine("  raw: "+Hex(d));
  var first=f.FirstOrDefault(d=>d[1]==0);if(first==null){Console.WriteLine("  first frame missing");return;}
  int total=first[2]+256*first[3],tail=first[4];
  var data=new List<byte>(first.Skip(6).Take(13));
  for(int i=1;i<total-1;i++){var d=f.FirstOrDefault(x=>x[1]==i);if(d==null){Console.WriteLine("  frame "+i+" missing");return;}data.AddRange(d.Skip(2).Take(17));}
  data.AddRange(f.First(d=>d[1]==0xFF).Skip(2).Take(Math.Min(tail,(byte)17)));
  int at=1;bool found=false;
  for(int e=0;e<data[0]&&at<data.Count;e++){
   if(data[at]==1&&at+1<data.Count){
    int len=data[at+1];var ids=data.Skip(at+2).Take(len).ToArray();at+=2+len;found=true;
    Console.WriteLine("  function ids: "+string.Join(", ",ids));
    Console.WriteLine("  LAN API (function 4): "+(ids.Contains((byte)4)?"LISTED":"NOT LISTED"));
   }else if(data[at]==2&&at+3<data.Count){Console.WriteLine("  Wi-Fi protocol type "+(data[at+1]+256*data[at+2])+", code "+data[at+3]);at+=4;}
   else{Console.WriteLine("  unknown entry "+data[at]);break;}
  }
  if(!found)Console.WriteLine("  no common-function entry");
 }

 // One drawing. Returns ms from first write to the light's acknowledgement, or -1.
 static double Draw(int[][] cells,int size,double gap,out int status){
  var f=Frames(Body(cells),size);Clear();
  double start=clock.Elapsed.TotalMilliseconds,next=start;
  foreach(var x in f){
   while(clock.Elapsed.TotalMilliseconds<next)Thread.Sleep(next-clock.Elapsed.TotalMilliseconds>2?1:0);
   Write(x);next=Math.Max(next+gap,clock.Elapsed.TotalMilliseconds);
  }
  var n=WaitFor(d=>d.Length>=3&&d[0]==0xA3&&d[1]==3,1500);
  status=n==null?-1:n.Data[2];
  if(n==null)return -1;
  Write(Play);
  return n.At-start;
 }
 static void Ladder(){
  Console.WriteLine("50 cells, 50 colours, 16 frames + play. 6 drawings per step.");
  Console.WriteLine("gap ms | acks | ack ms min/median/max | period ms | drawings/s");
  int shift=0;
  foreach(double gap in new[]{22.0,15,11,7.5,5,3,0}){
   var ms=new List<double>();string fault=null;double t0=clock.Elapsed.TotalMilliseconds;
   for(int i=0;i<6;i++){
    int st;double m=Draw(Wheel(shift++*0.08),20,gap,out st);
    if(m<0||st!=0){fault=m<0?"no acknowledgement":"status "+st;break;}
    ms.Add(m);
   }
   double period=(clock.Elapsed.TotalMilliseconds-t0)/Math.Max(1,ms.Count);
   ms.Sort();
   Console.WriteLine("{0,6} | {1}/6  | {2} | {3,8:0} | {4:0.0}",gap,ms.Count,
    ms.Count==0?"-":string.Format("{0:0}/{1:0}/{2:0}",ms[0],ms[ms.Count/2],ms[ms.Count-1]),period,ms.Count==0?0:1000/period);
   if(fault!=null){Console.WriteLine("Stopped: "+fault);break;}
   Thread.Sleep(500);
   if(!Alive()){Console.WriteLine("Stopped: no status reply after this step");break;}
  }
  Thread.Sleep(2500);int s;
  double last=Draw(Sides(new[]{200,0,0},new[]{0,200,0},new[]{0,0,200},new[]{200,200,200}),20,22,out s);
  Console.WriteLine("Final picture (ack "+s+", "+last.ToString("0")+" ms): LEFT red, TOP green, RIGHT blue, BOTTOM white. Held 6 s.");
  Thread.Sleep(6000);
 }
 static void Mtu(){
  int usable=session.MaxPduSize-3;
  Console.WriteLine("Usable write payload: "+usable+" bytes");
  int s;double m=Draw(Sides(new[]{200,0,0},new[]{200,0,0},new[]{200,0,0},new[]{200,0,0}),20,22,out s);
  Console.WriteLine("20-byte frames: all RED, ack "+s+", "+m.ToString("0")+" ms. Held 4 s.");Thread.Sleep(4000);
  if(usable<=20){Console.WriteLine("The link carries 20-byte frames only, so longer frames are impossible.");return;}
  int size=Math.Min(usable,100);
  m=Draw(Sides(new[]{0,200,0},new[]{0,0,200},new[]{0,200,0},new[]{0,0,200}),size,30,out s);
  Console.WriteLine(size+"-byte frames: "+(m<0?"no acknowledgement":"ack "+s+", "+m.ToString("0")+" ms")+". If they rendered: sides GREEN, top and bottom BLUE. If not: still RED. Held 6 s.");
  Thread.Sleep(6000);
  Console.WriteLine("Still responsive: "+Alive());
 }
 static void Check(bool ok,string what){if(!ok)throw new Exception("Self-test failed: "+what);}
 static void SelfTest(){
  Check(Hex(Play)=="33 05 0A 20 03 00 00 00 00 00 00 00 00 00 00 00 00 00 00 1F","play frame");
  var body=Body(Wheel(0));Check(Wheel(0).Select(c=>string.Join(",",c)).Distinct().Count()==50,"50 distinct colours");
  Check(body.Length==257&&body[6]==50,"body length "+body.Length);
  foreach(int size in new[]{20,100}){
   var f=Frames(body,size);
   Check(f.All(x=>x.Length==size&&x.Aggregate(0,(a,v)=>a^v)==0),"checksum "+size);
   Check(f[0][3]==f.Count&&f[f.Count-1][1]==0xFF,"count "+size);
   var back=f.SelectMany((x,i)=>i==0?x.Skip(5).Take(size-6):x.Skip(2).Take(size-3)).Take(body.Length).ToArray();
   Check(back.SequenceEqual(body),"reassembly "+size);
   Console.WriteLine(size+"-byte frames: "+f.Count+" + play");
  }
  Func<string,byte[]> hx=t=>t.Split(new[]{(char)32}).Select(v=>Convert.ToByte(v,16)).ToArray();
  // Recorded device traffic from the toolkit tests.
  var p1=hx("e7 01 40 3c 92 24 d5 0c 2f 34 5c 71 ee 3b 8a 91 93 48 0d db");var w1=hx("62 50 d9 65 7e 67 28 e3 d9 84 b1 78 90 23 de 6e fb a6 4d 84");
  Check(Base.Encode(p1).SequenceEqual(w1)&&Base.Decode(w1).SequenceEqual(p1),"handshake vector");
  var c2=new Codec(hx("d1 ff 2c 59 86 b4 e1 0e 3c 69 96 c4 f1 1e 4b 79"));
  Check(c2.Encode(Seal(new byte[]{0x33,1},20)).SequenceEqual(hx("56 09 fb 54 ae 00 14 77 61 7a 47 b3 4b 10 11 0f 46 03 93 b6")),"session vector");
  Check(c2.Decode(c2.Encode(Frames(body,100)[1])).SequenceEqual(Frames(body,100)[1]),"long frame round trip");
  Console.WriteLine("Self-test passed, encoding matches recorded traffic");
 }
 // One power cut tells three cases apart. RED is held long enough for a delayed save, BLUE is new when power goes.
 // Back in blue: saved at once. Back in red: saved after a delay. Neither: this drawing was not kept.
 static void WearTest(int hold){
  if(!Alive())throw new Exception("The light is off or not answering");
  Func<int,int,int,int[][]> all=(r,g,b)=>Enumerable.Range(0,50).Select(i=>new[]{r,g,b}).ToArray();
  int st;double m=Draw(all(200,0,0),20,0,out st);if(m<0||st!=0)throw new Exception("RED was not accepted");
  Console.WriteLine("RED accepted "+DateTime.Now.ToString("HH:mm:ss")+", holding "+hold+" s");
  double end=clock.Elapsed.TotalMilliseconds+hold*1000;
  while(clock.Elapsed.TotalMilliseconds<end){Thread.Sleep((int)Math.Max(1,Math.Min(3000,end-clock.Elapsed.TotalMilliseconds)));if(!Alive())throw new Exception("The light stopped answering during RED. Do not judge this run.");}
  m=Draw(all(0,0,200),20,0,out st);if(m<0||st!=0)throw new Exception("BLUE was not accepted. Do not judge this run.");
  double blue=clock.Elapsed.TotalMilliseconds;Console.WriteLine("BLUE accepted "+DateTime.Now.ToString("HH:mm:ss")+". Cut the power now.");
  while(clock.Elapsed.TotalMilliseconds-blue<30000){
   bool up;try{up=Read(0xAA,1)!=null;}catch{up=false;}
   if(!up){Console.WriteLine("Link lost about "+((clock.Elapsed.TotalMilliseconds-blue)/1000).ToString("0.0")+" s after BLUE (detection can lag by a few seconds)");return;}
   Thread.Sleep(200);
  }
  Console.WriteLine("Power was not cut within 30 s, so this run cannot show an immediate save.");
 }
 // Deep edges and richer colours: flat areas stay exact, a coloured object stands out from grey, and more detail gives more colours.
 static void RichTest(){
  const int W=480,H=270;var p=new int[W*H];
  foreach(int e in new[]{8,25,40}){
   EdgePercent=e;for(int i=0;i<p.Length;i++)p[i]=0x5A8232;RichCells=true;Check(BoxCells(p,W,H).All(c=>c[0]==0x5A&&c[1]==0x82&&c[2]==0x32),"flat colour at "+e+"%");
   for(int i=0;i<p.Length;i++)p[i]=0;Check(BoxCells(p,W,H).All(c=>c.Max()==0),"black at "+e+"%");
  }
  for(int y=0;y<H;y++)for(int x=0;x<W;x++)p[y*W+x]=(x/6+y/6)%4==0?0xD02020:0x808080;
  RichCells=false;var plain=BoxCells(p,W,H);RichCells=true;double t=clock.Elapsed.TotalMilliseconds;for(int i=0;i<50;i++)BoxCells(p,W,H);t=(clock.Elapsed.TotalMilliseconds-t)/50;var rich=BoxCells(p,W,H);
  Func<int[][],double> tint=c=>c.Average(v=>v.Max()-v.Min());Console.WriteLine("Colour kept at 40% edge: plain "+tint(plain).ToString("0")+", rich "+tint(rich).ToString("0")+" levels, "+t.ToString("0.0")+" ms per picture");Check(tint(rich)>tint(plain)*1.4,"richer colour");
  double before=0;foreach(int b in new[]{7,9,11}){
   Palette.Budget=b;var pal=new Palette();double n=0,err=0,w=0;int most=0;
   for(int f=0;f<200;f++){int k;var c=Wheel(f*.01);var body=pal.Encode(c,out k);var o=Expand(body);n+=k;w+=Frames(body,20).Count+1;for(int i=0;i<50;i++){int g=Gap(c[i],o[i]);err+=g;most=Math.Max(most,g);}}
   Console.WriteLine("Detail "+b+": "+(n/200).ToString("0.0")+" colours, "+(w/200).ToString("0.0")+" writes, average error "+(err/10000).ToString("0.0")+", worst "+most);Check(n/200>before,"more colours");before=n/200;
  }
 }
 static int Main(string[] a){
  KeepPrecise();
  if(a.Length==0)return Supervise(false);
  if(a[0]=="worker")return Worker(a);
  noWait=a.Contains("nowait");smooth=a.Contains("smooth");
  try{
   if(a[0]=="selftest"){SelfTest();return 0;}
   if(a[0]=="screensim"){timeBeginPeriod(1);sim=true;RichCells=true;foreach(var x in a){if(x.StartsWith("edge="))EdgePercent=int.Parse(x.Substring(5));if(x.StartsWith("rate="))Rate=int.Parse(x.Substring(5));if(x.StartsWith("detail="))Palette.Budget=int.Parse(x.Substring(7));}LiveScreen(Math.Min(20,int.Parse(a[2])));return 0;}
   if(a[0]=="richtest"){RichTest();return 0;}
   if(a[0]=="capturetest"){timeBeginPeriod(1);CaptureTest();return 0;}
   if(a[0]=="livetest"){timeBeginPeriod(1);SelfTest();LiveTest();return 0;}
   if(a[0]=="wearsim"){timeBeginPeriod(1);sim=true;WearTest(4);return 0;}
   if(a[0]=="naptest"){NapTest();return 0;}
   if(a[0]=="filmtest"){timeBeginPeriod(1);FilmTest();return 0;}
   if(a[0]=="canvastest"){CanvasTest(int.Parse(a[1]));return 0;}
   if(a[0]=="traytest"){TrayTest(a[1]);return 0;}
   if(a[0]=="supervisetest")return Supervise(true);
   if(a[0]=="tune"){Tune();return 0;}
   if(a[0]=="fasttest"){timeBeginPeriod(1);FastTest();return 0;}
   timeBeginPeriod(1);
   Connect(Address(a[1]),a[0]!="info");
   if(a[0]=="info"){Info();Fast();}
   else if(a[0]=="all"){
    Console.WriteLine("=== info");Info();
    if(!Alive())throw new Exception("The light is off or not answering, so no drawing was sent.");
    Console.WriteLine("=== ladder");Ladder();
    if(!Alive())throw new Exception("No reply after ladder, so mtu was skipped.");
    Console.WriteLine("=== mtu");Mtu();
   }
   else{
    if(!Alive())throw new Exception("The light is off or not answering. Turn it on first.");
    if(a[0]=="sizetest")SizeTest();else if(a[0]=="ladder")Ladder();else if(a[0]=="mtu")Mtu();else if(a[0]=="weartest")WearTest(60);else if(a[0]=="live")LiveScreen(int.Parse(a[2]));else throw new Exception("Unknown command");
   }
   return 0;
  }catch(Exception e){
   while(e.InnerException!=null)e=e.InnerException;
   Console.WriteLine("FAILED: "+e.Message);return 1;
  }finally{Close();}
 }
}

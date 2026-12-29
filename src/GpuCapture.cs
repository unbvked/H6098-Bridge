// Desktop Duplication capture. The GPU shrinks the desktop 8x, then only that small copy is read back.
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

static partial class BleLab {
 // Rich: strong colours and pixels near the edge count for more, so a deep strip does not turn into grey mush.
 // Off for the self-tests that compare with a plain average. The everyday worker switches it on.
 static volatile bool RichCells;
 // side: 0 left, 1 top, 2 right, 3 bottom. Grey pixels weigh 48, a pure colour 303. Depth weight falls from 4 to 1.
 static int[] RichBox(int[] p,int w,int x0,int y0,int x1,int y1,int side){
  long r=0,g=0,b=0,n=0;int deep=side%2==0?x1-x0:y1-y0;
  for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++){
   int v=p[y*w+x],cr=(v>>16)&255,cg=(v>>8)&255,cb=v&255;
   int hi=cr>cg?cr:cg;if(cb>hi)hi=cb;int lo=cr<cg?cr:cg;if(cb<lo)lo=cb;
   int at=side==0?x-x0:side==1?y-y0:side==2?x1-1-x:y1-1-y;long k=(48+hi-lo)*(256-192*at/deep);
   r+=cr*k;g+=cg*k;b+=cb*k;n+=k;
  }
  var c=new[]{(int)((r+n/2)/n),(int)((g+n/2)/n),(int)((b+n/2)/n)};
  return c.Max()<=11?new[]{0,0,0}:c;
 }
 // Averages a strip on each edge into 9/16/9/16 cells, clockwise from the bottom left.
 static int[][] BoxCells(int[] p,int w,int h){
  int d=Math.Max(1,h*EdgePercent/100);
  if(RichCells){
   var q=new int[50][];
   for(int i=0;i<9;i++){int a=i*h/9,b=(i+1)*h/9;q[8-i]=RichBox(p,w,0,a,d,b,0);q[25+i]=RichBox(p,w,w-d,a,w,b,2);}
   for(int i=0;i<16;i++){int a=i*w/16,b=(i+1)*w/16;q[9+i]=RichBox(p,w,a,0,b,d,1);q[49-i]=RichBox(p,w,a,h-d,b,h,3);}
   return q;
  }
  Func<int,int,int,int,int[]> box=(x0,y0,x1,y1)=>{
   long r=0,g=0,b=0;int n=Math.Max(1,(x1-x0)*(y1-y0));
   for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++){int v=p[y*w+x];r+=(v>>16)&255;g+=(v>>8)&255;b+=v&255;}
   var c=new[]{(int)((r+n/2)/n),(int)((g+n/2)/n),(int)((b+n/2)/n)};
   return c.Max()<=11?new[]{0,0,0}:c;
  };
  var o=new int[50][];
  for(int i=0;i<9;i++){int a=i*h/9,b=(i+1)*h/9;o[8-i]=box(0,a,d,b);o[25+i]=box(w-d,a,w,b);}
  for(int i=0;i<16;i++){int a=i*w/16,b=(i+1)*w/16;o[9+i]=box(a,0,b,d);o[49-i]=box(a,h-d,b,h);}
  return o;
 }
 [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter,int driver,IntPtr sw,uint flags,IntPtr levels,uint n,uint sdk,out IntPtr dev,out int level,out IntPtr ctx);
 delegate int GetPtr(IntPtr me,out IntPtr o);
 delegate int EnumOut(IntPtr me,uint i,out IntPtr o);
 delegate int Duplicate(IntPtr me,IntPtr dev,out IntPtr o);
 delegate int Acquire(IntPtr me,uint ms,IntPtr info,out IntPtr res);
 delegate int Simple(IntPtr me);
 delegate int MakeTex(IntPtr me,ref TexDesc d,IntPtr init,out IntPtr o);
 delegate int MakeView(IntPtr me,IntPtr res,IntPtr desc,out IntPtr o);
 delegate void GetTexDesc(IntPtr me,out TexDesc d);
 delegate void CopyRegion(IntPtr me,IntPtr dst,uint ds,uint x,uint y,uint z,IntPtr src,uint ss,IntPtr box);
 delegate void Mips(IntPtr me,IntPtr view);
 delegate int MapTex(IntPtr me,IntPtr res,uint sub,int type,uint flags,out Mapped m);
 delegate void UnmapTex(IntPtr me,IntPtr res,uint sub);
 [StructLayout(LayoutKind.Sequential)] struct TexDesc{public uint W,H,Levels,Array,Format,Samples,Quality,Usage,Bind,Cpu,Misc;}
 [StructLayout(LayoutKind.Sequential)] struct Mapped{public IntPtr Data;public uint Row,Depth;}
 static T Fn<T>(IntPtr o,int slot){return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o),slot*IntPtr.Size),typeof(T));}
 static void Ok(int hr,string what){if(hr<0)throw new Exception(what+" failed, 0x"+hr.ToString("X8"));}
 static IntPtr Cast(IntPtr o,string iid){var g=new Guid(iid);IntPtr r;Ok(Marshal.QueryInterface(o,ref g,out r),"Interface query");return r;}
 static void Free(ref IntPtr o){if(o!=IntPtr.Zero){Marshal.Release(o);o=IntPtr.Zero;}}

 class GpuEdges:IDisposable{
  const int Level=3;
  IntPtr dev,ctx,dup,small,view,read,small2,view2,read2;readonly IntPtr info=Marshal.AllocHGlobal(64);
  int w,h;int[] pix;int[][] last;
  public int Fresh;public string Size{get{return (w<<Level)+"x"+(h<<Level);}}
  public GpuEdges(){try{Open();}catch{Dispose();throw;}}
  delegate int SetPriority(IntPtr me,int p);
  void Open(){
   int lv;Ok(D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out dev,out lv,out ctx),"Graphics device");
   IntPtr dx=IntPtr.Zero,ad=IntPtr.Zero,ou=IntPtr.Zero,o1=IntPtr.Zero;
   try{
    dx=Cast(dev,"54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    if(smooth)Fn<SetPriority>(dx,10)(dx,7); // best effort: ask the GPU to serve this small job promptly
    Ok(Fn<GetPtr>(dx,7)(dx,out ad),"Adapter");
    Ok(Fn<EnumOut>(ad,7)(ad,0,out ou),"Display");
    o1=Cast(ou,"00cddea8-939b-4b83-a340-a685226666cc");
    Ok(Fn<Duplicate>(o1,22)(o1,dev,out dup),"Desktop duplication");
   }finally{Free(ref o1);Free(ref ou);Free(ref ad);Free(ref dx);}
  }
  // Only the four edge strips are shrunk: one texture holds top and bottom, the other left and right.
  // Test hook: fixed bars {left and right, top and bottom} in shrunken pixels.
  public static int[] Force;readonly BarAxis barsY=new BarAxis(),barsX=new BarAxis();IntPtr pv,pvView,pvRead,ph,phView,phRead;double probed=-1000;int edge;
  // Looks at six thin columns and rows twice a second. Cheap, and enough to see letterbox and pillarbox bars.
  void Probe(CopyRegion copy,IntPtr tex){
   for(int i=0;i<6;i++){Strip(copy,pv,i*4,0,tex,BarColumns[i]*w/100,0,4,h);Strip(copy,ph,0,i*4,tex,0,BarRows[i]*h/100,w,4);}
   Fn<Mips>(ctx,54)(ctx,pvView);Fn<Mips>(ctx,54)(ctx,phView);copy(ctx,pvRead,0,0,0,0,pv,Level,IntPtr.Zero);copy(ctx,phRead,0,0,0,0,ph,Level,IntPtr.Zero);
  }
  void Judge(){
   var v=new int[24*h];var r=new int[24*w];double t=clock.Elapsed.TotalMilliseconds;
   Fetch(pvRead,m=>{for(int y=0;y<h;y++)Marshal.Copy(m.Data+y*(int)m.Row,v,y*24,24);});Fetch(phRead,m=>{for(int y=0;y<24;y++)Marshal.Copy(m.Data+y*(int)m.Row,r,y*w,w);});
   var a=BlackEnds((k,at)=>v[at*24+k],6,4,h);var b=BlackEnds((k,at)=>r[k*w+at],6,4,w);
   if(barsY.Update(t,a[0],a[1],h)|barsX.Update(t,b[0],b[1],w)){easeNext=true;Console.WriteLine("Black bars: top and bottom "+barsY.Now*100/h+"%, sides "+barsX.Now*100/w+"%");}
  }
  int d;readonly IntPtr box=Marshal.AllocHGlobal(24);
  void MakePair(int pw,int ph,out IntPtr t,out IntPtr v,out IntPtr r){
   var m=new TexDesc{W=(uint)pw<<Level,H=(uint)ph<<Level,Levels=Level+1,Array=1,Format=87,Samples=1,Bind=0x28,Misc=1};
   Ok(Fn<MakeTex>(dev,5)(dev,ref m,IntPtr.Zero,out t),"Texture");v=r=IntPtr.Zero;
   Ok(Fn<MakeView>(dev,7)(dev,t,IntPtr.Zero,out v),"View");
   var s=new TexDesc{W=(uint)pw,H=(uint)ph,Levels=1,Array=1,Format=87,Samples=1,Usage=3,Cpu=0x20000};
   Ok(Fn<MakeTex>(dev,5)(dev,ref s,IntPtr.Zero,out r),"Readback");
  }
  void Prepare(IntPtr tex){
   TexDesc t;Fn<GetTexDesc>(tex,10)(tex,out t);
   if(t.Format!=87)throw new Exception("Unexpected screen format "+t.Format);
   w=(int)t.W>>Level;h=(int)t.H>>Level;edge=EdgePercent;d=Math.Max(1,h*edge/100);pix=new int[w*h];
   MakePair(w,2*d,out small,out view,out read);MakePair(2*d,h,out small2,out view2,out read2);MakePair(24,h,out pv,out pvView,out pvRead);MakePair(w,24,out ph,out phView,out phRead);
  }
  void Strip(CopyRegion copy,IntPtr dst,int dx,int dy,IntPtr src,int x,int y,int cw,int ch){
   Marshal.Copy(new[]{x<<Level,y<<Level,0,(x+cw)<<Level,(y+ch)<<Level,1},0,box,6);
   copy(ctx,dst,0,(uint)dx<<Level,(uint)dy<<Level,0,src,0,box);
  }
  void Fetch(IntPtr r,Action<Mapped> use){
   Mapped m;Ok(Fn<MapTex>(ctx,14)(ctx,r,0,1,0,out m),"Readback map");
   try{use(m);}finally{Fn<UnmapTex>(ctx,15)(ctx,r,0);}
  }
  // Returns the previous cells when the desktop has not changed.
  public int[][] Read(uint wait){
   if(small!=IntPtr.Zero&&edge!=EdgePercent)CloseAll(); // edge size changed: start again at the new size
   // The desktop is unreachable during a lock screen or admin prompt. Keep the last colours and retry.
   if(dup==IntPtr.Zero)try{Open();}catch{CloseAll();if(last==null)throw;Thread.Sleep(250);return last;}
   IntPtr res;int hr=Fn<Acquire>(dup,8)(dup,wait,info,out res);
   if(hr==unchecked((int)0x887A0027))return last;                       // timeout, nothing new
   if(hr==unchecked((int)0x887A0026)){CloseAll();return last;}           // display mode changed, reopen next time
   Ok(hr,"Screen frame");
   long qpc=Marshal.ReadInt64(info); // LastPresentTime, 0 for pointer-only updates
   if(qpc!=0)presented=clock.Elapsed.TotalMilliseconds-(System.Diagnostics.Stopwatch.GetTimestamp()-qpc)*1000.0/System.Diagnostics.Stopwatch.Frequency;
   // Only the mouse pointer moved: the picture is the same, so skip the work unless a black bar check is due.
  if(qpc==0&&last!=null&&!(Prefs.Bars&&clock.Elapsed.TotalMilliseconds-probed>=500)){Marshal.Release(res);Fn<Simple>(dup,14)(dup);return last;}
  int bx=0,by=0,aw=0,ah=0;bool look=false;
   try{
    var tex=Cast(res,"6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    try{
     if(small==IntPtr.Zero)Prepare(tex);
     var copy=Fn<CopyRegion>(ctx,46);
     if(Force!=null){bx=Force[0];by=Force[1];}
     else if(Prefs.Bars){bx=barsX.Now;by=barsY.Now;look=clock.Elapsed.TotalMilliseconds-probed>=500;}else{barsX.Reset();barsY.Reset();}
     if(look){probed=clock.Elapsed.TotalMilliseconds;Probe(copy,tex);}
     aw=w-2*bx;ah=h-2*by;
     Strip(copy,small,0,0,tex,bx,by,aw,d);Strip(copy,small,0,d,tex,bx,h-by-d,aw,d);
     Strip(copy,small2,0,0,tex,bx,by,d,ah);Strip(copy,small2,d,0,tex,w-bx-d,by,d,ah);
     Fn<Mips>(ctx,54)(ctx,view);Fn<Mips>(ctx,54)(ctx,view2);
     copy(ctx,read,0,0,0,0,small,Level,IntPtr.Zero);copy(ctx,read2,0,0,0,0,small2,Level,IntPtr.Zero);
    }finally{Marshal.Release(tex);}
   }finally{Marshal.Release(res);Fn<Simple>(dup,14)(dup);}
   Fetch(read2,m=>{for(int y=0;y<ah;y++){Marshal.Copy(m.Data+y*(int)m.Row,pix,y*aw,d);Marshal.Copy(m.Data+y*(int)m.Row+d*4,pix,y*aw+aw-d,d);}});
   Fetch(read,m=>{for(int y=0;y<d;y++){Marshal.Copy(m.Data+y*(int)m.Row,pix,y*aw,aw);Marshal.Copy(m.Data+(y+d)*(int)m.Row,pix,(ah-d+y)*aw,aw);}});
   if(look)Judge();
   Fresh++;return last=BoxCells(pix,aw,ah);
  }
  // The first duplicated frame can be blank or stale. Drain for 400 ms and keep the newest.
  public int[][] WarmUp(){
   double end=clock.Elapsed.TotalMilliseconds+400;
   while(clock.Elapsed.TotalMilliseconds<end)Read(20);
   return last;
  }
  void CloseAll(){Free(ref pvRead);Free(ref pvView);Free(ref pv);Free(ref phRead);Free(ref phView);Free(ref ph);Free(ref read2);Free(ref view2);Free(ref small2);Free(ref read);Free(ref view);Free(ref small);Free(ref dup);Free(ref ctx);Free(ref dev);}
  public void Dispose(){CloseAll();presented=0;}
 }
}

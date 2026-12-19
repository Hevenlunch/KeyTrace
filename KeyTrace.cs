using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("1.3.2.0")]
class Book {
 public SortedDictionary<DateTime,long[]> days=new SortedDictionary<DateTime,long[]>();
 public long[] run=new long[256];
 public HashSet<Tuple<IntPtr,int>> held=new HashSet<Tuple<IntPtr,int>>();
 public bool dirty;
 public int layout;
 public string path;
 public Book(string file){
  path=file;
  if(!File.Exists(path))return;
  var lines=File.ReadAllLines(path);
  layout=int.Parse(lines[0]);
  if(layout<0||layout>6)throw new InvalidDataException();
  foreach(var line in lines.Skip(1)){
   var v=line.Split(',');
   var a=v.Skip(1).Select(long.Parse).ToArray();
   if(a.Length!=256||a.Any(n=>n<0))throw new InvalidDataException();
   days.Add(DateTime.ParseExact(v[0],"yyyyMMdd",System.Globalization.CultureInfo.InvariantCulture),a);
  }
 }
 public void save(){
  if(!dirty)return;
  Directory.CreateDirectory(Path.GetDirectoryName(path));
  using(var w=new StreamWriter(path+".tmp")){
   w.WriteLine(layout);
   foreach(var d in days)w.WriteLine(d.Key.ToString("yyyyMMdd",System.Globalization.CultureInfo.InvariantCulture)+","+string.Join(",",d.Value));
  }
  if(File.Exists(path))File.Replace(path+".tmp",path,path+".bak");
  else File.Move(path+".tmp",path);
  dirty=false;
 }
 public void press(IntPtr dev,int k,bool up,DateTime date){
  if(k<=0||k>=255)return;
  var id=Tuple.Create(dev,k);
  if(up){if(held.Remove(id)||k!=112)return;}
  else if(!held.Add(id))return;
  if(k==19||k==44)held.Remove(id);
  count(k,date);
 }
 public void count(int k,DateTime date){
  date=date.Date;
  if(!days.ContainsKey(date))days.Add(date,new long[256]);
  days[date][k]++;run[k]++;dirty=true;
 }
 public long[] sum(DateTime from,DateTime to){
  long[] a=new long[256];
  foreach(var d in days)if(d.Key>=from&&d.Key<to)
   for(int i=0;i<256;i++)a[i]+=d.Value[i];
  return a;
 }
}
// Raw Input stays authoritative. A sampled press can be handed off to a
// physical device without counting it twice. Only totals go into Book.
sealed class InputCounter {
 readonly Book book;
 readonly bool[] sampled=new bool[256], confirmed=new bool[256], maybeUp=new bool[256];
 readonly int[] devices=new int[256];
 public long added{get;private set;}
 public int pending{get;private set;}
 public InputCounter(Book data){book=data;}
 // Omit ambiguous virtual keys, e.g. main vs keypad Enter, NumLock-dependent
 // keypad/navigation keys, generic Shift/Ctrl/Alt and the F1 release special case.
 public static readonly int[] keys=Enumerable.Range(1,254).Where(k=>
  k==8||k==9||k==20||k==27||k==32||k>=48&&k<=57||k>=65&&k<=93||
  k>=113&&k<=123||k>=160&&k<=165||k>=186&&k<=192||k>=219&&k<=222).ToArray();
 public bool held(int k){return sampled[k]||devices[k]>0;}
 void clear(int k){
  if(confirmed[k])pending--;
  confirmed[k]=sampled[k]=maybeUp[k]=false;
 }
 public void reset(){
  book.held.RemoveWhere(p=>p.Item2!=112);
  Array.Clear(devices,0,devices.Length);
  foreach(int k in keys)clear(k);
 }
 public void unplug(IntPtr dev){
  book.held.RemoveWhere(p=>{
   if(p.Item1!=dev)return false;
   int k=p.Item2;
   if(devices[k]>0&&--devices[k]==0)clear(k);
   return true;
  });
 }
 public void raw(IntPtr dev,int k,bool up,DateTime day){
  if(Array.BinarySearch(keys,k)<0){book.press(dev,k,up,day);return;}
  var id=Tuple.Create(dev,k);
  if(up){
   if(book.held.Remove(id))devices[k]--;
   if(devices[k]==0)clear(k);
  }else if(book.held.Add(id)){
   devices[k]++;
   if(!sampled[k])book.count(k,day);
   sampled[k]=false;
  }
 }
 public bool sample(int k,bool down,bool allowNew,DateTime day,bool altDown=false){
  if(down){
   bool fresh=!held(k);
   if(fresh&&!allowNew&&!(k==9&&altDown))return false;
   if(fresh){book.count(k,day);sampled[k]=true;added++;}
   if(!confirmed[k]){confirmed[k]=true;pending++;}
   maybeUp[k]=false;
   return fresh;
  }
  // Zero may also mean unavailable. Only infer a missing release after a
  // positive sample and two consecutive up samples for a raw press.
  // With Alt positively down, a single Tab-up sample can be the entire
  // gap between two taps, even when the first tap ended before polling.
  bool tabUp=k==9&&altDown&&held(k);
  if(confirmed[k]||tabUp){
   if(!tabUp&&!sampled[k]&&!maybeUp[k]){maybeUp[k]=true;return false;}
   if(devices[k]>0){book.held.RemoveWhere(id=>id.Item2==k);devices[k]=0;}
   clear(k);
  }
  return false;
 }
}
class KeyForm:Form {
 [StructLayout(LayoutKind.Sequential)] struct Device{public ushort page,usage;public uint flags;public IntPtr window;}
 [StructLayout(LayoutKind.Sequential)] struct Packet{public uint type,size;public IntPtr device,param;public ushort scan,flags,reserved,key;public uint message,extra;}
 [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(Device[] devices,uint n,int bytes);
 [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h,uint cmd,out Packet data,ref uint size,uint header);
 [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
 Book b;
 bool paused,preview,failed,refresh=true;
 NotifyIcon tray;
 Timer timer=new Timer();
 DateTime anchor=DateTime.Today,last=DateTime.Today;
 int period=1,ticks;
 string[] modes={"本次","日","周","月","年"};
 string[] layouts={"104 键 · 全尺寸","87 键 · TKL","84 键 · 75%","68 键 · 65%","61 键 · 60%","98 配列 · 照片款","98 键 · 紧凑款"};
 ToolStripMenuItem toggle;
 static int normalize(int k,int scan,int flags){
  bool e=(flags&2)!=0;
  if(scan==15&&(flags&6)==0&&k==0)return 9;
  if(scan==59&&(flags&6)==0&&k==0)return 112;
  if(k==16)return scan==54?161:160;
  if(k==17)return e?163:162;
  if(k==18)return e?165:164;
  if(k==13&&e)return 232;
  if(!e&&scan>=71&&scan<=83&&(k>=33&&k<=40||k==45||k==46||k==12))
   return new int[]{103,104,105,109,100,101,102,107,97,98,99,96,110}[scan-71];
  return k;
 }
 [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out Rect rect);
 [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window,ref Point point);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder name,int length);
 [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
 [StructLayout(LayoutKind.Sequential)] struct Rect {public int left,top,right,bottom;}
 readonly Timer inputTimer=new Timer();
 readonly InputCounter input;
 ToolStripMenuItem inputInfo;
 // In-memory totals only. Count notifications separately from actual presses.
 long fullPolls,fullPackets,fullAdded,fullCount,screenStartCount;
 string fullSummary(){
  if(fullPolls==0&&fullPackets==0)return "尚未检测到全屏";
  return "全屏 · 通知 "+fullPackets+" · 补计 "+fullAdded+" · 共计 "+fullCount+" 次";
 }
 void updateScreen(){
  bool active=checkFullScreen();
  if(active!=fullScreen){fullScreen=active;screenStartCount=fullCount;refresh=true;}
 }
 void acceptRaw(IntPtr device,int code,bool released,DateTime day){
  long before=b.run[code];
  input.raw(device,code,released,day);
  if(fullScreen)fullCount+=b.run[code]-before;
  refresh=true;
 }
 void acceptState(int k,bool down,DateTime day,bool altDown=false){
  if(!input.sample(k,down,fullScreen||forceCompatibility,day,altDown))return;
  if(fullScreen){fullAdded++;fullCount++;}
  refresh=true;
 }
 bool fullScreen,forceCompatibility;
 IntPtr lastWindow;
 int lastCheck;
 static bool covers(Rectangle client,Rectangle screen){
  return client.Width>0&&client.Height>0&&client.Contains(screen);
 }
 bool checkFullScreen(){
  var window=GetForegroundWindow();
  if(window==IntPtr.Zero||window==Handle){lastWindow=IntPtr.Zero;return false;}
  int now=Environment.TickCount;
  if(window==lastWindow&&unchecked((uint)(now-lastCheck))<200)return fullScreen;
  lastWindow=window;lastCheck=now;
  return isFullScreenWindow(window);
 }
 static bool isFullScreenWindow(IntPtr window){
  Rect r;var origin=Point.Empty;
  if(!GetClientRect(window,out r)||!ClientToScreen(window,ref origin))return false;
  if(!covers(new Rectangle(origin.X,origin.Y,r.right,r.bottom),Screen.FromHandle(window).Bounds))return false;
  var name=new StringBuilder(128);
  return GetClassName(window,name,name.Capacity)>0&&name.ToString()!="Progman"&&name.ToString()!="WorkerW";
 }
 void pollInput(){
  if(paused||preview)return;
  updateScreen();
  if(fullScreen)fullPolls++;
  pollKeys(keyDown,DateTime.Today);
 }
 static readonly Func<int,bool> keyDown=k=>GetAsyncKeyState(k)<0;
 void pollKeys(Func<int,bool> down,DateTime day){
  bool allowNew=fullScreen||forceCompatibility;
  // Keep checking Tab between presses even when the switcher receives
  // subsequent key messages. VK_MENU covers both left and right Alt.
  bool altDown=down(18);

  foreach(int k in InputCounter.keys){
   if(!allowNew&&!(altDown&&k==9)&&!input.held(k))continue;
   acceptState(k,down(k),day,altDown);
  }
  inputTimer.Interval=allowNew||altDown||input.pending>0?15:150;
 }
 void bindInput(){
  HandleCreated+=delegate{input.reset();registerInput();};
  if(IsHandleCreated)registerInput();
 }
 void registerInput(){
  if(!RegisterRawInputDevices(new[]{new Device{page=1,usage=6,flags=0x2100,window=Handle}},1,Marshal.SizeOf(typeof(Device))))
   throw new Exception("无法注册键盘设备，统计未启动。");
 }
 protected override void WndProc(ref Message m){
  if(m.Msg==0xfe&&input!=null&&m.WParam.ToInt64()==2)input.unplug(m.LParam);
  if(m.Msg==0xff&&!preview&&b!=null){
   if(!paused){updateScreen();if(fullScreen)fullPackets++;}
   Packet r;uint n=(uint)Marshal.SizeOf(typeof(Packet));
   if(GetRawInputData(m.LParam,0x10000003,out r,ref n,(uint)(8+2*IntPtr.Size))==(uint)Marshal.SizeOf(typeof(Packet))&&r.type==1&&r.key!=255&&r.scan!=255){
    int code=normalize(r.key,r.scan,r.flags);
    if(code<=0||code>=255){base.WndProc(ref m);return;}
    bool released=(r.flags&1)!=0;
    if(paused){
     if(code==112){
      var id=Tuple.Create(r.device,112);
      if(released)b.held.Remove(id);else b.held.Add(id);
     }
    }else{
     acceptRaw(r.device,code,released,DateTime.Today);
     if(!released&&Array.BinarySearch(InputCounter.keys,code)>=0){
      input.sample(code,GetAsyncKeyState(code)<0,false,DateTime.Today);
      inputTimer.Interval=15;
     }
    }

   }
  }
  if(m.Msg==0x11&&b!=null)flush();
  base.WndProc(ref m);
 }
 void flush(){
  if(preview)return;
  try{b.save();if(failed)refresh=true;failed=false;}
  catch{if(!failed&&tray!=null)tray.ShowBalloonTip(5000,"键迹","写入失败，数据暂存在内存，请检查磁盘权限。",ToolTipIcon.Warning);failed=true;refresh=true;}
 }
 void pause(){
  paused=!paused;input.reset();refresh=true;
  if(paused)inputTimer.Stop();else inputTimer.Start();
  toggle.Text=paused?"继续统计":"暂停统计";flush();Invalidate();
 }
 string startupLink;
 bool autoStart;
 static void changeStartup(string file,bool enable){
  if(!enable){File.Delete(file);return;}
  if(File.Exists(file))throw new IOException("启动快捷方式已存在，请重新打开窗口。");
  dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
  try{
   dynamic link=shell.CreateShortcut(file);
   try{
    link.TargetPath=Application.ExecutablePath;
    link.WorkingDirectory=Application.StartupPath;
    link.Description="键迹 KeyTrace";
    link.Save();
   }finally{Marshal.FinalReleaseComObject(link);}
  }finally{Marshal.FinalReleaseComObject(shell);}
  if(!File.Exists(file))throw new IOException("未能创建启动快捷方式。");
 }
 void toggleStartup(){
  if(preview)return;
  try{changeStartup(startupLink,!autoStart);}
  catch(Exception ex){MessageBox.Show("无法更改开机自启。"+ex.Message,"键迹");}
  autoStart=File.Exists(startupLink);Invalidate();
 }
 bool exiting;
 void reveal(){Show();if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;Activate();Invalidate();}
 string sizeFile{get{return b.path+".size";}}
 void restoreSize(Rectangle area){
  try{
   if(!File.Exists(sizeFile))return;
   var parts=File.ReadAllText(sizeFile).Split(',');
   int w,h;
   if(parts.Length==2&&int.TryParse(parts[0],out w)&&int.TryParse(parts[1],out h)
      &&w>=MinimumSize.Width&&h>=MinimumSize.Height)
    Size=new Size(Math.Min(w,area.Width),Math.Min(h,area.Height));
  }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 void saveSize(){
  if(WindowState!=FormWindowState.Normal||Width<MinimumSize.Width||Height<MinimumSize.Height)return;
  try{
   Directory.CreateDirectory(Path.GetDirectoryName(sizeFile));
   File.WriteAllText(sizeFile,Width+","+Height);
  }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 public KeyForm(Book data,bool demo){
  b=data;input=new InputCounter(data);preview=demo;Text="键迹  ·  按键统计";DoubleBuffered=true;
  StartPosition=FormStartPosition.CenterScreen;
  var area=Screen.PrimaryScreen.WorkingArea;
  float s=Math.Min(1.25f,Math.Min((area.Width-32)/1080f,(area.Height-56)/760f));
  ClientSize=new Size((int)(1080*s),(int)(760*s));MinimumSize=new Size(760,550);
  restoreSize(area);
  ResizeEnd+=delegate{saveSize();};
  ResizeRedraw=true;setTheme(readTheme(),false);
  if(demo)return;
  var folder=Environment.GetFolderPath(Environment.SpecialFolder.Startup);
  if(!string.IsNullOrEmpty(folder))startupLink=Path.Combine(folder,"KeyTraceCN.lnk");
  autoStart=File.Exists(startupLink);
  Activated+=delegate{autoStart=File.Exists(startupLink);Invalidate();};
  Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
  bindInput();
  inputTimer.Interval=150;
  inputTimer.Tick+=delegate{pollInput();};
  inputTimer.Start();
  var menu=new ContextMenuStrip();
  menu.Items.Add("打开键迹",null,delegate{reveal();});
  toggle=new ToolStripMenuItem("暂停统计",null,delegate{pause();});menu.Items.Add(toggle);
  var compatibility=new ToolStripMenuItem("窗口模式也补计"){CheckOnClick=true};
  compatibility.CheckedChanged+=delegate{forceCompatibility=compatibility.Checked;pollInput();};
  menu.Items.Add(compatibility);
  inputInfo=new ToolStripMenuItem(){Enabled=false};menu.Items.Add(inputInfo);
  var summary=new ToolStripMenuItem{Enabled=false};menu.Items.Add(summary);
  menu.Opening+=delegate{
   summary.Text=fullSummary();
   inputInfo.Text=(paused?"已暂停":forceCompatibility?"全部窗口":"全屏自动")+" · 本次补计 "+input.added+" 次";
  };
  menu.Items.Add("退出并保存",null,delegate{exiting=true;Close();if(!IsDisposed)exiting=false;});
  tray=new NotifyIcon{Icon=Icon,Visible=true,Text="键迹 · 正在统计",ContextMenuStrip=menu};
  tray.MouseClick+=(o,e)=>{if(e.Button==MouseButtons.Left)reveal();};

  timer.Interval=500;
  timer.Tick+=delegate{
   if(last!=DateTime.Today){if(anchor==last)anchor=DateTime.Today;last=DateTime.Today;refresh=true;}
   if(++ticks%60==0)flush();
   if(refresh){tray.Text="键迹 · "+(paused?"已暂停":"本次 "+b.run.Sum().ToString("N0")+" 次");if(Visible)Invalidate();refresh=false;}
  };timer.Start();
 }
 protected override void OnFormClosing(FormClosingEventArgs e){
  flush();
  saveSize();
  if(!exiting&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();base.OnFormClosing(e);return;}
  if(failed&&e.CloseReason==CloseReason.UserClosing&&MessageBox.Show("保存失败，退出会丢失尚未保存的统计。仍然退出？","键迹",MessageBoxButtons.YesNo)!=DialogResult.Yes)e.Cancel=true;
  base.OnFormClosing(e);
 }
 protected override void OnFormClosed(FormClosedEventArgs e){inputTimer.Dispose();timer.Dispose();if(tray!=null)tray.Dispose();base.OnFormClosed(e);}
 static DateTime start(DateTime d,int p){
  if(p==2)return d.AddDays(-((int)d.DayOfWeek+6)%7);
  if(p==3)return new DateTime(d.Year,d.Month,1);
  if(p==4)return new DateTime(d.Year,1,1);
  return d.Date;
 }
 static DateTime move(DateTime d,int p,int n){return p==4?d.AddYears(n):p==3?d.AddMonths(n):d.AddDays(n*(p==2?7:1));}
 Graphics g;
 float sx,sy;
 Dictionary<RectangleF,Action> clicks=new Dictionary<RectangleF,Action>();
 Dictionary<RectangleF,string> tips=new Dictionary<RectangleF,string>();
 ToolTip tip=new ToolTip{InitialDelay=150,ReshowDelay=50};
 string hover="";
 PointF point(MouseEventArgs e){return new PointF(e.X/sx,e.Y/sy);}
 protected override void OnMouseMove(MouseEventArgs e){
  var p=point(e);Cursor=clicks.Keys.Any(r=>r.Contains(p))?Cursors.Hand:Cursors.Default;
  updateTip(p);
 }
 void updateTip(PointF p){
  var t=tips.FirstOrDefault(x=>x.Key.Contains(p)).Value??"";
  if(t!=hover){tip.SetToolTip(this,t);hover=t;}
 }
 protected override void OnMouseDown(MouseEventArgs e){
  if(e.Button!=MouseButtons.Left)return;
  var a=clicks.FirstOrDefault(x=>x.Key.Contains(point(e))).Value;
  if(a!=null){a();Invalidate();}
 }
 const int ink=0x1F1F1F,muted=0x444746,white=0xffffff,light=0xE9EEF6;
 static Color color(int i){return Color.FromArgb(i>>16,(i>>8)&255,i&255);}
 void box(float x,float y,float w,float h,int c,float r=10){
  using(var brush=new SolidBrush(color(c)))using(var path=new GraphicsPath()){
   float d=Math.Min(Math.Min(w,h),2*r);
   path.AddArc(x,y,d,d,180,90);path.AddArc(x+w-d,y,d,d,270,90);path.AddArc(x+w-d,y+h-d,d,d,0,90);path.AddArc(x,y+h-d,d,d,90,90);path.CloseFigure();g.FillPath(brush,path);
  }
 }
 void label(string t,float x,float y,float w,float h,float size,int c=ink,bool bold=false,int align=0){
  using(var f=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
  using(var brush=new SolidBrush(color(c)))using(var fmt=new StringFormat{Alignment=(StringAlignment)align,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter})
   g.DrawString(t,f,brush,new RectangleF(x,y,w,h),fmt);
 }
 void button(string t,int x,int y,int w,Action a,bool active=false){
  box(x,y,w,34,active?tint:white,17);label(t,x,y,w,34,14,active?deep:ink,true,1);
  if(a!=null)clicks[new RectangleF(x,y,w,34)]=a;
 }
 static string name(int k){
  if(k>=48&&k<=57||k>=65&&k<=90)return ((char)k).ToString();
  if(k>=96&&k<=105)return "Num "+(k-96);
  if(k>=112&&k<=135)return "F"+(k-111);
  switch(k){
   case 8:return "Backspace";case 9:return "Tab";case 13:return "Enter";case 19:return "Pause";case 20:return "Caps";case 27:return "Esc";case 32:return "Space";
   case 33:return "PgUp";case 34:return "PgDn";case 35:return "End";case 36:return "Home";case 37:return "←";case 38:return "↑";case 39:return "→";case 40:return "↓";case 44:return "PrtSc";case 45:return "Ins";case 46:return "Del";
   case 91:return "L Win";case 92:return "R Win";case 93:return "Menu";case 106:return "Num *";case 107:return "Num +";case 109:return "Num -";case 110:return "Num .";case 111:return "Num /";case 144:return "Num";case 145:return "ScrLk";
   case 160:return "L Shift";case 161:return "R Shift";case 162:return "L Ctrl";case 163:return "R Ctrl";case 164:return "L Alt";case 165:return "R Alt";
   case 186:return ";";case 187:return "=";case 188:return ",";case 189:return "-";case 190:return ".";case 191:return "/";case 192:return "~";case 219:return "[";case 220:return "\\";case 221:return "]";case 222:return "'";case 232:return "Num Enter";
  }return ((Keys)k).ToString();
 }

 long[] counts;
 long peak,total;
 float unit,origin,top,rh;
 static readonly string[] themes={"蓝色","红色","粉色","绿色","紫色","鹅黄色"};
 // Accent, selection, text, background, seven heat levels, four summary cards.
 static readonly int[][] palettes={
  new[]{0x0B57D0,0xC2E7FF,0x004A77,0xF8FAFD, 0xEEF2F8,0xD3E3FD,0xA8C7FA,0x7CACF8,0x4285F4,0x1967D2,0x0842A0, 0xD3E3FD,0xC4EED0,0xFFEFC3,0xFCE2E1},
  new[]{0xBB261C,0xFFDAD5,0x820D07,0xFFF8F7, 0xF8EEEE,0xFFDDD9,0xFFB4AB,0xFF897D,0xD53B32,0xB3261E,0x880E08, 0xFFDAD5,0xFFE4D3,0xFFECCC,0xF7DFE3},
  new[]{0xB11665,0xFFD8E8,0x790041,0xFFF7FB, 0xF8EEF4,0xFFD9E7,0xFFAFD1,0xF988B7,0xCF397B,0xAA145F,0x800040, 0xFFD8E8,0xF1E0FF,0xFFE4D9,0xF9DCEF},
  new[]{0x087647,0xBDF0D1,0x00522F,0xF5FBF7, 0xEBF4EF,0xCEF2DD,0x99DEB7,0x62C995,0x188558,0x086A43,0x004D30, 0xC4EED0,0xC7F0EB,0xE7F2C8,0xD9EEE2},
  new[]{0x7042BD,0xE9DDFF,0x49218A,0xFBF8FF, 0xF2EFF9,0xE9DDFF,0xD1BAFF,0xB39AEE,0x895ACD,0x6839AF,0x48217D, 0xE9DDFF,0xDFE4FF,0xF7DBF2,0xE8E0F5},
  new[]{0xFFCF38,0xF1EB93,0x272A33,0xFCFCF7, 0xF2F4F6,0xFFFBD8,0xFFF5A3,0xFFEC70,0xFFDF44,0xFFCC32,0xFFB443, 0xF1EB93,0xDDF4EA,0xFFF2BC,0xFFE3D9}
 };
 const int yellowTheme=5;
 int theme,accent,tint,deep,onAccent;
 int[] scale,cards;
 string themeFile{get{return b.path+".theme";}}
 int readTheme(){
  int value;
  try{if(File.Exists(themeFile)&&int.TryParse(File.ReadAllText(themeFile),out value)&&value>=0&&value<palettes.Length)return value;}
  catch(IOException){}catch(UnauthorizedAccessException){}
  return 0;
 }
 void setTheme(int index,bool save){
  theme=index;var p=palettes[index];
  onAccent=index==yellowTheme?ink:white;accent=p[0];tint=p[1];deep=p[2];BackColor=color(p[3]);
  scale=p.Skip(4).Take(7).ToArray();cards=p.Skip(11).ToArray();
  if(save){
   try{Directory.CreateDirectory(Path.GetDirectoryName(themeFile));File.WriteAllText(themeFile,index.ToString());}
   catch(Exception ex){MessageBox.Show("本次已切换配色，但无法保存偏好。"+ex.Message);}
  }
  Invalidate();
 }
 HashSet<int> shown=new HashSet<int>();
 void key(int k,float col,float row,float width=1,float height=1){
  if(k==0)return;
  shown.Add(k);
  if(b.layout==0&&col>=19)col+=0.5f;
  float x=origin+col*unit,y=top+row*rh,w=unit*width-4,h=rh*height-4;
  long n=k==-1?0:counts[k];int level=n==0?0:(int)Math.Ceiling(6*Math.Sqrt((double)n/peak));
  box(x,y,w,h,scale[level],8);
  string t=k==-1?"Fn":name(k);
  if(k>=96&&k<=111||k==232)t=t.Replace("Num ","");
  if(k>=160&&k<=165||k==91||k==92)t=t.Substring(2);
  if(k==232)t="Ent";
  label(t,x,y,w,h,Math.Min(14,Math.Max(10,w/(t.Length*.68f+1))),level>=4?onAccent:ink,true,1);
  tips[new RectangleF(x,y,w,h)]=k==-1?"Fn · 键盘内部功能键，不单独统计":name(k)+"    "+n.ToString("N0")+" 次    "+(total==0?0:n*100.0/total).ToString("0.0")+"%";
 }
 void row(float y,float x,params int[] keys){foreach(int k in keys)key(k,x++,y);}
 void board(){
  shown.Clear();
  int l=b.layout;bool is98=l>=5,fn=is98||l<=2,compact=l==2||l==3;
  unit=984f/(is98?20.5f:l==0?23.5f:l==1?18.5f:compact?16:15);origin=50;
  rh=246f/(is98?6.48f:fn?6.24f:5);top=298;
  if(fn){
   key(27,0,0);
   for(int i=0;i<12;i++)key(112+i,l==2?1+i:2+i+i/4*.5f,0);
   if(is98){key(46,15.25f,0);if(l==5)row(0,16.5f,44,45,36,35);else key(36,19.5f,0);}else if(l==2)row(0,13,44,145,19);else row(0,15.5f,44,145,19);
   top+=rh*1.24f;
  }
  row(0,0,fn?192:27,49,50,51,52,53,54,55,56,57,48,189,187);key(8,13,0,2);
  key(9,0,1,1.5f);row(1,1.5f,81,87,69,82,84,89,85,73,79,80,219,221);key(220,13.5f,1,1.5f);
  key(20,0,2,1.75f);row(2,1.75f,65,83,68,70,71,72,74,75,76,186,222);key(13,12.75f,2,2.25f);
  key(160,0,3,2.25f);row(3,2.25f,90,88,67,86,66,78,77,188,190,191);key(161,12.25f,3,compact?1.75f:2.75f);
  key(162,0,4,1.25f);key(91,1.25f,4,1.25f);key(164,2.5f,4,1.25f);key(32,3.75f,4,6.25f);
  if(is98){
   key(165,10,4,1.25f);key(-1,11.25f,4,1.25f);key(163,12.5f,4,1.25f);
   key(33,15.25f,0);key(34,15.25f,1);
   key(38,15.25f,3.24f);row(4.24f,14.25f,37,40,39);
   row(0,16.5f,144,111,106,109);row(1,16.5f,103,104,105);
   row(2,16.5f,100,101,102);row(3,16.5f,97,98,99);
   key(107,19.5f,1,1,2);key(232,19.5f,3,1,2);row(4,17.5f,96,110);
  }else if(compact){
   row(4,10,165,93,163,37,40,39);key(38,14,3);
   key(46,15,0);key(33,15,1);key(34,15,2);key(35,15,3);
  }else{
   key(165,10,4,1.25f);key(92,11.25f,4,1.25f);key(93,12.5f,4,1.25f);key(163,13.75f,4,1.25f);
   if(l<=1){row(0,15.5f,45,36,33);row(1,15.5f,46,35,34);key(38,16.5f,3);row(4,15.5f,37,40,39);}
   if(l==0){
    row(0,18.5f+0.5f,144,111,106,109);row(1,19,103,104,105);row(2,19,100,101,102);row(3,19,97,98,99);
    key(107,22,1,1,2);key(232,22,3,1,2);key(96,19,4,2);key(110,21,4);
   }
  }
 }
 void render(Graphics graphics,int w,int h){
  g=graphics;sx=w/1080f;sy=h/760f;g.ScaleTransform(sx,sy);g.SmoothingMode=SmoothingMode.AntiAlias;
  g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
  clicks.Clear();tips.Clear();
  var today=DateTime.Today;var from=start(anchor,period);var end=move(from,period,1);
  counts=period==0?b.run:b.sum(from,end);
  peak=counts.Max();total=counts.Sum();
  var ranked=Enumerable.Range(1,255).Where(k=>counts[k]>0).OrderByDescending(k=>counts[k]).ToArray();
  int days=b.days.Count(d=>d.Key>=from&&d.Key<end);
  box(30,23,44,36,accent,11);
  for(int i=0;i<5;i++)for(int j=0;j<2;j++)box(36+i*6.7f,31+j*6.7f,5,5,onAccent,1);
  box(42,46,20,4,onAccent,2);
  label("键迹",85,15,100,50,25,ink,true);
  box(175,27,9,9,failed?0xB3261E:paused?0xF9AB00:0x188038,5);
  label(preview?"示例数据":failed?"保存失败":paused?"已暂停":fullScreen?(fullCount==screenStartCount?"全屏 · 等待输入":"全屏 · 已计 "+(fullCount-screenStartCount)+" 次"):"统计中",189,19,148,24,13,muted);
  label("本次 "+b.run.Sum().ToString("N0")+" 次",173,40,166,22,13,muted);
  box(356,19,368,44,light,22);
  for(int i=0;i<5;i++){
   int j=i,x=360+i*72;bool active=i==period;
   if(active)box(x,23,72,36,tint,18);
   label(modes[i],x,23,72,36,15,active?deep:muted,active,1);
   clicks[new RectangleF(x,23,72,36)]=delegate{period=j;anchor=DateTime.Today;};
  }
  label("开机自启",731,24,64,34,13,muted,true,1);
  box(797,31,36,20,autoStart?accent:0x74777C,10);
  box(autoStart?815:799,33,16,16,autoStart?onAccent:white,8);
  var startupHit=new RectangleF(731,23,104,36);
  clicks[startupHit]=toggleStartup;
  tips[startupHit]=autoStart?"已开启 · 点击取消登录时启动":"已关闭 · 点击在登录 Windows 时启动键迹";
  button("导出 CSV",840,24,100,export);
  button(paused?"继续统计":"暂停统计",948,24,106,pause,true);
  string title=period==0?"本次启动以来":period==1?from.ToString("yyyy 年 M 月 d 日"):period==2?from.ToString("yyyy.MM.dd")+" – "+end.AddDays(-1).ToString("MM.dd"):period==3?from.ToString("yyyy 年 M 月"):from.ToString("yyyy 年");
  label(title,28,80,300,37,20,ink,true);
  if(period!=0){
   button("‹",322,81,36,delegate{if(from.Year>1900)anchor=move(from,period,-1);});
   button("›",364,81,36,delegate{if(end<=DateTime.Today)anchor=end;});
   button("今天",406,81,64,delegate{anchor=DateTime.Today;period=1;});
  }
  label("配色",496,80,45,36,14,muted);
  for(int i=0;i<themes.Length;i++){
   int x=542+i*34,j=i;
   if(theme==i){box(x,83,30,30,theme==yellowTheme?deep:accent,15);box(x+2,85,26,26,white,13);}
   box(x+5,88,20,20,i==yellowTheme?palettes[i][1]:palettes[i][0],10);
   var hit=new RectangleF(x-1,82,32,32);
   clicks[hit]=delegate{setTheme(j,true);};tips[hit]=themes[i];
  }
  label("− 到任务栏    × 到托盘    右键托盘图标退出",750,80,304,36,14,muted,false,2);
  string[] titles={"按键总数",period==0?"使用键位":"日均按键",period==0?"最常用键占比":"有记录的天数","最常用键"};
  string[] values={total.ToString("N0"),period==0?ranked.Length.ToString():days==0?"—":((double)total/days).ToString("N0"),period==0?(total==0?"—":(peak*100.0/total).ToString("0.0")+"%"):days.ToString(),peak==0?"—":name(ranked[0])};
  for(int i=0;i<4;i++){
   int x=26+i*260;
   box(x,130,248,94,cards[i],22);
   label(titles[i],x+19,141,210,25,14,muted);
   label(values[i],x+18,165,215,48,29,ink,true);
  }
  tips[new RectangleF(286,130,248,94)] =period==0?"本次按过的不同键位数":"按键总数 ÷ 有按键记录的天数";
  box(26,240,1028,322,white,24);
  label("键盘热力图",47,248,200,42,18,ink,true);
  label("少",540,248,32,42,13,muted);
  for(int i=0;i<7;i++)box(566+i*23,261,20,15,scale[i],5);
  label("多",734,248,30,42,13,muted);
  button(layouts[b.layout]+"   ▾",825,252,204,delegate{
   var menu=new ContextMenuStrip();
   for(int i=0;i<layouts.Length;i++){int j=i;var item=new ToolStripMenuItem(layouts[i]);item.Checked=i==b.layout;item.Click+=delegate{b.layout=j;b.dirty=true;flush();Invalidate();};menu.Items.Add(item);}
   menu.Closed+=delegate{BeginInvoke(new Action(menu.Dispose));};menu.Show(this,new Point((int)(825*sx),(int)(285*sy)));
  },true);
  board();
  box(26,577,632,163,white,24);box(674,577,380,163,white,24);
  label(period<=1?"近七日按键":period==4?"每月按键":"每日按键",46,587,210,30,17,ink,true);
  label("常用键排行",694,587,200,30,17,ink,true);
  int bins=period==4?12:period==3?end.AddDays(-1).Day:7;
  var first=period<=1?anchor.AddDays(-6):from;
  long[] series=new long[bins];DateTime[] dates=new DateTime[bins];
  for(int i=0;i<bins;i++){
   var d=dates[i]=period==4?first.AddMonths(i):first.AddDays(i);
   series[i]=b.sum(d,period==4?d.AddMonths(1):d.AddDays(1)).Sum();
  }
  long max=series.Max();
  label(max==0?"暂无记录":"峰值  "+max.ToString("N0")+" 次",352,587,282,30,13,muted,false,2);
  for(int i=0;i<bins;i++){
   float step=590f/bins,x=46+i*step,bw=Math.Min(40,step*.68f),bh=max==0?0:series[i]*70f/max;
   box(x+(step-bw)/2,698-Math.Max(3,bh),bw,Math.Max(3,bh),series[i]==0?light:series[i]==max?accent:scale[2],7);
   if(bins<13||i%5==0)label(dates[i].ToString(period==4?"M月":bins>12?"%d":"M/d"),x-5,701,step+10,25,12,muted,false,1);
   tips[new RectangleF(x,625,step,98)]=dates[i].ToString(period==4?"yyyy-MM":"yyyy-MM-dd")+"   "+series[i].ToString("N0")+" 次";
  }
  if(peak==0)label("还没有按键记录",694,635,332,52,15,muted,false,1);
  for(int i=0;i<Math.Min(5,ranked.Length);i++){
   int k=ranked[i],y=618+i*22;
   label(name(k),694,y,100,22,13,ink,true);
   box(800,y+7,142,8,light,4);box(800,y+7,Math.Max(5,142f*counts[k]/peak),8,accent,4);
   label(counts[k].ToString("N0"),944,y,88,22,13,muted,false,2);
  }
 }
 protected override void OnPaint(PaintEventArgs e){render(e.Graphics,ClientSize.Width,ClientSize.Height);var p=PointToClient(Cursor.Position);if(ClientRectangle.Contains(p))updateTip(new PointF(p.X/sx,p.Y/sy));}
 void export(){
  using(var dlg=new SaveFileDialog{Filter="CSV 文件|*.csv",FileName="键迹-"+(period==0?"本次":start(anchor,period).ToString("yyyyMMdd")+modes[period])+".csv"}){
   if(dlg.ShowDialog()!=DialogResult.OK)return;
   try{
    using(var w=new StreamWriter(dlg.FileName,false,new UTF8Encoding(true))){
     w.WriteLine("日期,键位编号,键位,次数");
     if(period==0)write(w,"本次",b.run);
     else{var f=start(anchor,period);foreach(var d in b.days)if(d.Key>=f&&d.Key<move(f,period,1))write(w,d.Key.ToString("yyyy-MM-dd"),d.Value);}
    }
   }catch(Exception ex){MessageBox.Show(ex.Message);}
  }
 }
 static void write(StreamWriter w,string day,long[] a){
  for(int k=1;k<255;k++)if(a[k]>0)w.WriteLine(day+","+k+",\""+(k==187?"等号":k==189?"减号":name(k))+"\","+a[k]);
 }

 static void check(bool value){if(!value)throw new Exception("test failed");}
 static void testAltTab(string path,DateTime day){
  foreach(int alt in new[]{164,165}){
   var book=new Book(path);
   var dev=new IntPtr(1);
   using(var window=new KeyForm(book,true)){
    bool altDown=true,tabDown=true;
    Func<int,bool> down=k=>k==18||k==alt?altDown:k==9&&tabDown;
    window.acceptRaw(dev,alt,false,day);
    window.acceptRaw(dev,9,false,day);
    window.pollKeys(down,day);
    window.acceptRaw(dev,9,true,day);
    tabDown=false;window.pollKeys(down,day);
    // First Tab reached Raw Input. The task switcher owns the next four.
    for(int i=0;i<4;i++){
     tabDown=true;window.pollKeys(down,day);window.pollKeys(down,day);
     tabDown=false;window.pollKeys(down,day);
    }
    if(book.run[alt]!=1||book.run[9]!=5)throw new Exception("Alt + five taps: Alt="+book.run[alt]+", Tab="+book.run[9]);
    check(window.input.added==4&&book.run.Sum()==6);
    // Sample first, then delayed raw down and typematic repeats.
    tabDown=true;window.pollKeys(down,day);
    for(int i=0;i<30;i++){
     window.acceptRaw(dev,9,false,day);window.pollKeys(down,day);
    }
    check(book.run[9]==6);
    // A single observed release separates taps even without a raw up.
    tabDown=false;window.pollKeys(down,day);
    tabDown=true;window.pollKeys(down,day);
    check(book.run[9]==7);
    tabDown=false;window.acceptRaw(dev,9,true,day);
    // A very short first press may be over before the first poll.
    window.acceptRaw(dev,9,false,day);window.pollKeys(down,day);
    tabDown=true;window.pollKeys(down,day);
    check(book.run[9]==9);
    tabDown=false;window.pollKeys(down,day);
    altDown=false;window.acceptRaw(dev,alt,true,day);
    tabDown=true;window.pollKeys(down,day);
    check(book.run[9]==9&&book.run[alt]==1&&window.input.pending==0);
    window.acceptRaw(dev,9,false,day);window.acceptRaw(dev,9,true,day);
    check(book.run[9]==10&&book.days[day][9]==10);
   }
  }
 }
 static void testInput(string path,DateTime day){
  check(normalize(0,15,0)==9&&normalize(0,15,1)==9&&normalize(0,15,2)==0);
  testAltTab(path,day);
  var book=new Book(path);
  var input=new InputCounter(book);
  var dev=new IntPtr(1);var second=new IntPtr(2);
  const int w='W',a='A',shift=160;
  check(!input.sample(w,true,false,day)&&book.run.Sum()==0);
  // A missed press followed by delayed raw events, repeats and a chord.
  check(input.sample(w,true,true,day));
  input.raw(dev,w,false,day);input.raw(dev,w,false,day);
  input.sample(w,true,true,day);input.sample(shift,true,true,day);
  input.sample(w,false,true,day);input.sample(w,true,true,day);
  check(input.added==2&&book.run[w]==1&&book.run[shift]==1);
  // Lost release, even after leaving full screen, then a fresh press.
  input.sample(w,false,false,day);input.sample(w,false,false,day);
  input.raw(dev,w,false,day.AddDays(1));input.sample(w,true,true,day.AddDays(1));
  check(book.run[w]==2&&book.days[day.AddDays(1)][w]==1);
  // Unavailable state must not inflate repeats. Short raw taps still count.
  input.raw(dev,a,false,day);input.sample(a,false,true,day);input.sample(a,false,true,day);
  input.raw(dev,a,false,day);input.raw(dev,a,true,day);
  input.raw(dev,a,false,day);input.raw(dev,a,true,day);
  check(book.run[a]==2&&input.added==2);
  input.raw(second,w,false,day);input.unplug(dev);
  check(input.held(w)&&book.run[w]==3);
  input.unplug(second);check(!input.held(w));
  input.reset();check(input.pending==0&&!input.held(shift)&&book.held.Count==0);
  input.raw(dev,112,true,day);check(book.run[112]==1);
  for(int i=0;i<50;i++){
   input.sample(w,true,true,day);input.sample(w,true,true,day);input.sample(w,false,true,day);
  }
  check(book.run[w]==53&&input.added==52&&input.pending==0);
  // Exercise real window geometry and handle recreation without activating a window.
  using(var window=new KeyForm(book,true)){
   check(window.fullSummary()=="尚未检测到全屏");
   window.fullScreen=true;window.fullPolls++;
   window.acceptState(68,true,day);window.acceptRaw(dev,68,false,day);
   window.acceptRaw(dev,68,true,day);window.acceptRaw(dev,68,false,day);
   window.acceptRaw(dev,68,true,day);
   window.fullScreen=false;window.acceptRaw(dev,68,false,day);window.acceptRaw(dev,68,true,day);
   check(window.fullAdded==1&&window.fullCount==2&&book.run[68]==3);
   window.FormBorderStyle=FormBorderStyle.None;
   window.StartPosition=FormStartPosition.Manual;
   window.Bounds=Screen.PrimaryScreen.Bounds;
   window.bindInput();
   check(isFullScreenWindow(window.Handle));
   window.input.raw(dev,w,false,day);
   window.RecreateHandle();
   check(!window.input.held(w)&&isFullScreenWindow(window.Handle));
   window.Bounds=Screen.PrimaryScreen.WorkingArea;
   window.Height-=80;
   check(!isFullScreenWindow(window.Handle));
  }
  var screen=new Rectangle(-1920,0,1920,1080);
  check(covers(screen,screen)&&!covers(new Rectangle(-1920,0,1920,1040),screen));
 }
 static void test(){
  string dir=AppDomain.CurrentDomain.BaseDirectory;
  var now=DateTime.Today;
  var b=new Book(Path.Combine(dir,Guid.NewGuid()+".test"));
  testInput(b.path,now);
  var dev=IntPtr.Zero;
  b.press(dev,65,false,now);b.press(dev,65,false,now);b.press(dev,65,true,now);
  b.press(dev,65,false,now.AddDays(-1));b.press(new IntPtr(2),65,false,now);
  check(b.run[65]==3&&b.sum(now,now.AddDays(1))[65]==2);
  var probe=new Book(b.path);
  probe.press(dev,112,false,now);probe.press(dev,112,false,now);probe.press(dev,112,true,now);
  check(probe.run[112]==1);
  probe.press(dev,112,true,now);probe.press(dev,112,true,now);
  probe.press(dev,65,true,now);
  check(probe.run[112]==3&&probe.days[now][112]==3&&probe.run.Sum()==3);
  check(normalize(0,59,0)==112&&normalize(0,59,1)==112);
  check(normalize(13,28,2)==232&&normalize(16,54,0)==161&&normalize(45,82,0)==96);
  check(start(new DateTime(2025,1,1),2)==new DateTime(2024,12,30)&&move(new DateTime(2024,2,1),3,1).DayOfYear==61);
  b.layout=5;b.save();b.dirty=true;b.save();var copy=new Book(b.path);check(copy.layout==5&&copy.days.Count==2&&copy.days[now][65]==2&&copy.run.Sum()==0);
  File.Delete(b.path);File.Delete(b.path+".bak");
  var rng=new Random(24);
  using(var logo=new Bitmap(64,64))using(var canvas=Graphics.FromImage(logo)){
   canvas.SmoothingMode=SmoothingMode.AntiAlias;
   canvas.FillEllipse(new SolidBrush(color(0x0B57D0)),0,0,64,64);
   for(int i=0;i<5;i++)for(int j=0;j<2;j++)canvas.FillRectangle(Brushes.White,11+9*i,19+10*j,6,7);
   canvas.FillRectangle(Brushes.White,19,39,26,6);
   using(var icon=Icon.FromHandle(logo.GetHicon()))using(var file=File.Create(Path.Combine(dir,"keyboard.ico")))icon.Save(file);
  }
  using(var form=new KeyForm(b,true))using(var bmp=new Bitmap(1080,760)){
   for(int i=0;i<90;i++){
    var a=b.days[now.AddDays(-i)]=new long[256];
    foreach(int k in new[]{8,9,13,160,162,188,190,186,37,39,49,50,51})a[k]=rng.Next(3,120);
    for(int k=65;k<=90;k++)a[k]=rng.Next(5,260);
    a[32]=rng.Next(350,660);a[69]=rng.Next(250,420);a[65]=270;a[13]=225;
    if(i==0)Array.Copy(a,b.run,256);
   }
   for(int i=0;i<form.layouts.Length;i++){
    b.layout=i;form.period=i%5;
    using(var g=Graphics.FromImage(bmp)){g.Clear(form.BackColor);form.render(g,1080,760);}
    if(form.shown.Count!=new[]{104,87,84,68,61,101,98}[i])throw new Exception(i+" count "+form.shown.Count);
    if(i>=5){
     var keys=form.tips.Keys.Where(r=>r.Top>=298&&r.Bottom<=545).ToArray();
     check(keys.Length==form.shown.Count);
     foreach(var r in keys)check(keys.Count(q=>q.IntersectsWith(r))==1);
    }
    if(i==2||i==0||i>=5)bmp.Save(Path.Combine(dir,"preview"+i+".png"));
   }
   check(form.theme==0);
   b.layout=5;form.period=0;
   for(int i=0;i<themes.Length;i++){
    form.clicks.First(pair=>pair.Key.Contains(557+i*34,98)).Value();
    check(form.theme==i&&form.readTheme()==i);
    using(var g=Graphics.FromImage(bmp)){g.Clear(form.BackColor);form.render(g,1080,760);}
    bmp.Save(Path.Combine(dir,"theme"+i+".png"));
   }
   check(form.tint==0xF1EB93&&form.onAccent==ink);
   using(var reopened=new KeyForm(b,true))check(reopened.theme==5);
   File.Delete(form.themeFile);
   var close=new FormClosingEventArgs(CloseReason.UserClosing,false);
   form.OnFormClosing(close);check(close.Cancel);
   var shutdown=new FormClosingEventArgs(CloseReason.WindowsShutDown,false);
   form.OnFormClosing(shutdown);check(!shutdown.Cancel);
   form.exiting=true;close.Cancel=false;form.OnFormClosing(close);check(!close.Cancel);
   using(var window=new KeyForm(b,true)){
    window.Opacity=0;window.Show();
    window.Size=new Size(780,560);window.OnResizeEnd(EventArgs.Empty);
    using(var reopened=new KeyForm(b,true))check(reopened.Size==window.Size);
    window.WindowState=FormWindowState.Minimized;
    Application.DoEvents();
    check(window.Visible&&window.ShowInTaskbar&&window.WindowState==FormWindowState.Minimized);
    window.saveSize();check(File.ReadAllText(window.sizeFile)=="780,560");
    window.WindowState=FormWindowState.Normal;window.Size=new Size(770,555);window.Close();
    check(!window.Visible&&!window.IsDisposed);
    window.reveal();check(window.Visible);
    window.Close();window.exiting=true;window.Close();check(window.IsDisposed);
   }
   using(var reopened=new KeyForm(b,true)){
    check(reopened.Size==new Size(770,555));
    File.WriteAllText(form.sizeFile,"9999,9999");
    reopened.restoreSize(new Rectangle(0,0,900,650));check(reopened.Size==new Size(900,650));
    File.WriteAllText(form.sizeFile,"invalid");
    reopened.restoreSize(Screen.PrimaryScreen.WorkingArea);check(reopened.Size==new Size(900,650));
   }
   File.Delete(form.sizeFile);
   string testLink=b.path+".lnk";
   check(!File.Exists(testLink));
   try{
    changeStartup(testLink,true);
    dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
    dynamic link=shell.CreateShortcut(testLink);
    check(string.Equals((string)link.TargetPath,Application.ExecutablePath,StringComparison.OrdinalIgnoreCase));
    Marshal.FinalReleaseComObject(link);Marshal.FinalReleaseComObject(shell);
   }finally{changeStartup(testLink,false);}
   check(!File.Exists(testLink));
   GC.Collect();GC.WaitForPendingFinalizers();
   using(var proc=System.Diagnostics.Process.GetCurrentProcess()){
    File.WriteAllText(Path.Combine(dir,"test-result.txt"),"PASS. Left/right Alt + 5 Tab taps (1/5), held Tab, lost release, duplicate delivery, fullscreen totals, input recovery, deduplication, multi-device, native fullscreen geometry, handle recreation, simulated data, 7 layouts, 6 themes, window size restore, close/tray exit/shutdown, isolated startup shortcut. Working set bytes: "+proc.WorkingSet64+" Private bytes: "+proc.PrivateMemorySize64);
   }
  }
 }
 [STAThread] static int Main(string[] args){
  SetProcessDPIAware();Application.EnableVisualStyles();
  bool demo=args.Contains("--test");
  try{
   if(demo){test();return 0;}
   bool first;
   using(var mutex=new System.Threading.Mutex(true,"Local\\KeyTraceCN_614AC1",out first)){
    if(!first){MessageBox.Show("键迹已在运行，请点击托盘图标。");return 0;}
    var file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KeyTraceCN","daily.csv");
    Application.Run(new KeyForm(new Book(file),false));
   }
   return 0;
  }catch(Exception ex){
   if(demo)File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"test-error.txt"),ex.ToString());
   else MessageBox.Show("启动失败，原有数据未改动。\n"+ex.Message,"键迹");return 1;
  }
 }
}

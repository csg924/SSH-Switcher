// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Security.Principal;
using System.Security.AccessControl;
using System.ComponentModel;

[assembly:AssemblyTitle("SSH Switcher")]
[assembly:AssemblyProduct("SSH Switcher")]
[assembly:AssemblyCopyright("Copyright (C) 2026 SSH Switcher contributors")]
[assembly:AssemblyVersion("1.6.0.0")]
[assembly:AssemblyFileVersion("1.6.0.0")]

static class SwitchEntry {
 const string ShowName=@"Local\SSH-Switcher-V1-show";
 // Elevate the UI itself once through the normal Windows consent prompt.
 // Login remains a per-user opt-in, with no background service or task.
 static int RequestAdministrator(bool quiet,bool checkNetwork){
    string sid;
    using(var who=WindowsIdentity.GetCurrent())sid=who.User.Value;
    var info=new ProcessStartInfo(Application.ExecutablePath,(checkNetwork?"--check-network ":quiet?"--tray ":"")+"--user "+sid){
      UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory,
      WindowStyle=(quiet||checkNetwork)?ProcessWindowStyle.Hidden:ProcessWindowStyle.Normal
    };
    try{
      using(var p=Process.Start(info)){
        if(p==null)return 2;
        if(!checkNetwork)return 0;
        p.WaitForExit();return p.ExitCode;
      }
    }catch(Win32Exception e){
      if(e.NativeErrorCode==1223)return 1223;
      if(!quiet)UI.TextError(null,"无法以管理员身份启动。");return 2;
    }
 }
 static bool ActivateExisting(bool tray){
    try {
      using(var ev=EventWaitHandle.OpenExisting(ShowName,EventWaitHandleRights.Modify)){
        if(!tray)ev.Set();return true;
      }
    }catch(WaitHandleCannotBeOpenedException){return false;}
     catch(UnauthorizedAccessException){return false;}
 }
 [STAThread]static int Main(string[] args){
  if(args.Length>0&&!args[0].StartsWith("--",StringComparison.Ordinal)){
    if(args.Length==1&&args[0]=="status")return LocalCli.Run("status",false,true);
    if(args.Length==2&&args[0]=="use"&&System.Text.RegularExpressions.Regex.IsMatch(args[1],@"\A[A-Za-z0-9_][A-Za-z0-9._-]{0,63}\z"))
      return LocalCli.Run("use "+args[1],true,true);
    return LocalCli.Print("Usage: SSH-Switcher.exe status | use HOST",2);
  }
  if(args.Length==1&&args[0]=="--help")return LocalCli.Print("SSH-Switcher.exe status | use HOST | --tray | --version | --check-config | --check-package | --check-network",0);
  if(args.Length==1&&args[0]=="--version")return LocalCli.Print("SSH Switcher "+typeof(SwitchEntry).Assembly.GetName().Version.ToString(3),0);
  UI.SetProcessDPIAware();
  Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
  if(args.Length==1&&args[0]=="--check-package"){
    try{return EmbeddedEngine.VerifyEmbedded()?0:4;}catch{return 4;}
  }
  if(args.Length==1&&args[0]=="--check-config"){
    try{var all=Entry.Load();Entry.Validate(all);Entry.CheckSystem(all[0]);return 0;}catch{return 5;}
  }
  var quiet=Array.IndexOf(args,"--tray")>=0;
  bool checkNetwork=Array.IndexOf(args,"--check-network")>=0;
  int owner=Array.IndexOf(args,"--user");
  if(!LocalRoute.IsAdministrator()){
    if(owner>=0)return 5;
    if(!checkNetwork&&ActivateExisting(quiet))return 0;
    return RequestAdministrator(quiet,checkNetwork);
  }
  if(owner>=0){
    using(var who=WindowsIdentity.GetCurrent()){
       if(owner+1>=args.Length||who.User.Value!=args[owner+1]){
          if(!quiet)UI.TextError(null,"请使用当前 Windows 账户确认。");
          return 5;
       }
    }
  }
  bool first;
  using(var m=new Mutex(false,@"Local\SSH-Switcher-V1",out first))
  using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset,ShowName)){
    if(!first){if(checkNetwork)return 18;if(!quiet)wake.Set();return 0;}
    if(checkNetwork)return LocalRoute.VerifyLifecycle();
    try{
      UI.ProtectFolder(Entry.Root);
      EmbeddedEngine.Reap();
      var prefs=new Preferences(Entry.Root,new UserLoginEntry(),Application.ExecutablePath);
      using(var f=new Switcher(wake,quiet,prefs)){
        try{Application.Run(f);}finally{f.Cleanup();}
      }
      return 0;
    }catch(Exception error){if(!quiet)UI.TextError(null,UI.Msg(error));return 1;}
  }
 }
}

sealed class RouteTable:ListView {
 internal int ActiveIndex=-1;
 internal bool Failed;
 internal int Side;
 readonly Color light=SystemColors.ControlLight;
 public RouteTable(){
   DoubleBuffered=true;View=View.Details;BorderStyle=BorderStyle.Fixed3D;HeaderStyle=ColumnHeaderStyle.Nonclickable;
   FullRowSelect=true;MultiSelect=false;HideSelection=false;ShowItemToolTips=false;UseCompatibleStateImageBehavior=false;
 }
 // Only the current-route marker and the divider are custom drawn.
 internal void Setup(){
   Side=UI.Px(this,14);
   var images=new ImageList{ColorDepth=ColorDepth.Depth32Bit,ImageSize=new Size(Side,Side)};
   using(var empty=new Bitmap(Side,Side)){images.Images.Add(empty);var ptr=images.Handle;}
   SmallImageList=images;
 }
 protected override void WndProc(ref Message m){
   base.WndProc(ref m);
   if((m.Msg!=0x0f && m.Msg!=0x0318)||!IsHandleCreated||IsDisposed||Side<1||Items.Count==0)return;
   using(var g=m.Msg==0x0f||m.WParam==IntPtr.Zero?CreateGraphics():Graphics.FromHdc(m.WParam)){
     int top=TopItem==null?0:TopItem.Index;
     if(top==0){
       var row=GetItemRect(0);
       if(row.Y>0 && row.Bottom<ClientSize.Height){
          using(var p=new Pen(SystemInformation.HighContrast?SystemColors.WindowText:light))
             g.DrawLine(p,0,row.Bottom-1,ClientSize.Width-1,row.Bottom-1);
       }
     }
     if(ActiveIndex<top||ActiveIndex>=Items.Count)return;
     var rc=GetItemRect(ActiveIndex,ItemBoundsPortion.Icon);
     if(rc.Top<=0||rc.Right<=0||rc.Top>=ClientSize.Height)return;
     int radius=Math.Max(4,(Side*3+5)/10);
     int x=rc.Left+(rc.Width-2*radius)/2,y=rc.Top+(rc.Height-2*radius)/2;
     g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
     bool selected=SelectedIndices.Contains(ActiveIndex)&&Focused;
     var color=Failed?SystemColors.GrayText:Color.FromArgb(22,163,74);
     using(var b=new SolidBrush(color))g.FillEllipse(b,x,y,2*radius,2*radius);
     using(var p=new Pen(selected?SystemColors.HighlightText:SystemInformation.HighContrast?SystemColors.WindowText:Color.FromArgb(25,106,58),1))
         g.DrawEllipse(p,x,y,2*radius,2*radius);
   }
 }
 protected override void Dispose(bool disposing){
    if(disposing){var images=SmallImageList;SmallImageList=null;if(images!=null)images.Dispose();}
    base.Dispose(disposing);
 }
}

sealed class Switcher:Form {
 LocalCli cli;
 readonly RouteTable table=new RouteTable();
 readonly NotifyIcon tray=new NotifyIcon();
 readonly ContextMenu routes=new ContextMenu();
 readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
 readonly MenuItem outlet,inputs,automatic,onCloseExit,onCloseTray;
 readonly MenuItem connect,test,cancel,add,edit,remove,sep;
 List<Entry> list=new List<Entry>();
 DateTime lastConfigWrite;
 readonly Dictionary<Entry,Stats> stats=new Dictionary<Entry,Stats>();
 readonly Preferences prefs;
 Controller control;
 bool busy,exiting,allowClose,closing,editorOpen,layoutLive,building;
 int focus=-1,lastFit=0;
 CancellationTokenSource run;
 string progress="",warning="";
 Stats partial;
 Entry stableRoute;
 int Index{get{return table.SelectedIndices.Count==0?-1:table.SelectedIndices[0];}}
 Entry Current{get{return stableRoute??(control==null?null:control.Current);}}
 internal Switcher(EventWaitHandle wake,bool quiet,Preferences preferences){
  prefs=preferences;
  UI.Frame(this,"SSH Switcher",657,149);
  if(quiet){Opacity=0;ShowInTaskbar=false;}
  MinimumSize=new Size(452,134);
  outlet=UI.Item("出口 SSH(&O)…",()=>Edit(ConfigMode.Outlet,0),Shortcut.CtrlO);
  inputs=UI.Item("入口 SSH(&I)…",()=>Edit(ConfigMode.Inlets,-1),Shortcut.CtrlI);
  automatic=UI.Item("开机自启(&A)",()=>ChangeLogin());
  onCloseExit=UI.Item("退出程序(&E)",()=>ChangeClose(false));onCloseExit.RadioCheck=true;
  onCloseTray=UI.Item("最小化到托盘(&T)",()=>ChangeClose(true));onCloseTray.RadioCheck=true;
  var settings=new MenuItem("设置(&S)",new MenuItem[]{automatic,new MenuItem("-"),new MenuItem("关闭窗口时(&C)",new MenuItem[]{onCloseExit,onCloseTray})});
  settings.Popup+=(s,e)=>PreferencesMenu();
  Menu=new MainMenu(new MenuItem[]{
    new MenuItem("文件(&F)",new MenuItem[]{inputs,outlet}),settings
  });
  PreferencesMenu();
  connect=UI.Item("接通(&C)",()=>ActionFor("switch"));connect.DefaultItem=true;
  test=UI.Item("测速(&T)",()=>ActionFor("measure"),Shortcut.F5);
  cancel=UI.Item("取消(&X)",Cancel);
  sep=new MenuItem("-");
  add=UI.Item("新建(&N)…",Add,Shortcut.CtrlN);
  edit=UI.Item("编辑(&E)…",EditRow,Shortcut.F2);
  remove=UI.Item("移除(&D)…",Remove,Shortcut.Del);
  table.ContextMenu=new ContextMenu(new[]{connect,test,cancel,sep,add,edit,remove});
  table.ContextMenu.Popup+=(s,e)=>RefreshCommands();
  table.Dock=DockStyle.Fill;
  string[] names={"线路","地址","端口","状态","延迟","下载","上传"};
  for(int i=0;i<names.Length;i++)table.Columns.Add(names[i],80,i<2?HorizontalAlignment.Left:i==3?HorizontalAlignment.Center:HorizontalAlignment.Right);
  table.SelectedIndexChanged+=(s,e)=>{if(!building)RefreshCommands();};
  table.MouseDown+=(s,e)=>{
    if(e.Button!=MouseButtons.Right)return;
    var row=table.GetItemAt(e.X,e.Y);
    if(row==null){table.SelectedItems.Clear();return;}
    row.Selected=true;row.Focused=true;
  };
  table.DoubleClick+=(s,e)=>{if(Index>=0&&Index<list.Count)ActionFor("switch");};
  table.KeyDown+=(s,e)=>{
   if(e.Modifiers==Keys.None&&e.KeyCode==Keys.Enter){
     e.Handled=true;e.SuppressKeyPress=true;ActionFor("switch");
   }
  };
  Controls.Add(table);
  KeyPreview=true;
  KeyDown+=(s,e)=>{
   if(e.KeyCode==Keys.Escape&&busy){e.Handled=true;e.SuppressKeyPress=true;Cancel();}
   if(e.KeyData==Keys.Insert||e.KeyData==(Keys.Control|Keys.N)){e.Handled=true;e.SuppressKeyPress=true;Add();}
  };
  tray.Icon=UI.small;tray.DoubleClick+=(s,e)=>UI.ShowWindow(this);tray.ContextMenu=routes;
  timer.Interval=2500;
  timer.Tick+=(s,e)=>{
   if(!busy&&!closing&&control!=null&&control.Gate!=null&&!control.Enabled)Begin(0,"restore");
  };
  FormClosing+=(s,e)=>{
    if(allowClose||e.CloseReason!=CloseReason.UserClosing)return;
    e.Cancel=true;
    if(prefs.TrayOnClose)Hide();else BeginInvoke((Action)ExitApp);
  };
  try{
   lastConfigWrite=File.GetLastWriteTimeUtc(Entry.SystemConfig);
   list=Entry.Load(true);
   if(list.Count>0){control=new Controller(list[0]);Entry.FirstRun(list);}
  }catch(Exception ex){warning=UI.Msg(ex);}
  Activated+=(s,e)=>{
    if(!layoutLive||closing||busy||editorOpen||list.Count==0)return;
    try{
      var stamp=File.GetLastWriteTimeUtc(Entry.SystemConfig);
      if(stamp!=lastConfigWrite){
        RefreshHosts(Index);
        lastConfigWrite=stamp;
      }
    }catch(Exception ex){UI.TextError(this,UI.Msg(ex));}
  };
  Shown+=(s,e)=>{
    UI.Wake(wake,()=>BeginInvoke((Action)(()=>UI.ShowWindow(this))));
    table.Setup();SetWidths();layoutLive=true;Rebuild(-1);
    if(!quiet&&warning!="")UI.TextError(this,warning);
    if(!quiet&&list.Count==0&&warning=="")Edit(ConfigMode.Outlet,0);
    table.Focus();
#if !QA
    tray.Visible=true;
#endif
    cli=new LocalCli(HandleCommand);
    if(quiet){Hide();Opacity=1;}
  };
  ResumeLayout(true);
 }
 void PreferencesMenu(){
   try{automatic.Checked=prefs.AutoRun;automatic.Enabled=true;}catch{automatic.Enabled=false;}
   onCloseExit.Checked=!prefs.TrayOnClose;onCloseTray.Checked=prefs.TrayOnClose;
 }
 void ChangeLogin(){
   try{prefs.SetLogin(!prefs.AutoRun);}catch(Exception e){UI.TextError(this,UI.Msg(e));}
   PreferencesMenu();
 }
 void ChangeClose(bool trayOnClose){
   try{prefs.SetClose(trayOnClose);}catch(Exception e){UI.TextError(this,UI.Msg(e));}
   PreferencesMenu();
 }
 void SetWidths(){
   int[] widths={155,122,56,68,70,89,89};
   for(int i=0;i<widths.Length;i++)table.Columns[i].Width=UI.Px(table,widths[i]);
   FitWidth();
   table.SizeChanged+=(s,e)=>{if(layoutLive&&!building&&WindowState!=FormWindowState.Minimized)FitWidth();};
 }
 bool resizing;
 void FitWidth(){
   if(resizing)return;
   resizing=true;
   try{
    int free=table.ClientSize.Width-table.Columns.Cast<ColumnHeader>().Skip(1).Sum(c=>c.Width)-1;
    var w=Math.Max(UI.Px(table,131),free);
    if(table.Columns[0].Width!=w)table.Columns[0].Width=w;
   }finally{resizing=false;}
 }
 void FitRows(){
   if(!layoutLive||WindowState!=FormWindowState.Normal||table.Items.Count==0)return;
   if(lastFit!=0&&Math.Abs(lastFit-ClientSize.Height)>3)return;
   var rc=table.GetItemRect(0);
   // Keep a real blank area below the last entry, not a selectable item.
   int height=rc.Top+(Math.Min(9,table.Items.Count)+1)*rc.Height+UI.Px(table,9);
   if(height>0)ClientSize=new Size(ClientSize.Width,height);
   lastFit=ClientSize.Height;
   FitWidth();
 }
 void Rebuild(int index){
   building=true;
   table.BeginUpdate();table.Items.Clear();
   while(routes.MenuItems.Count>0){var old=routes.MenuItems[0];routes.MenuItems.Remove(old);old.Dispose();}
   routes.MenuItems.Add(UI.Item("打开(&O)",()=>UI.ShowWindow(this)));
   if(list.Count>0)routes.MenuItems.Add("-");
   foreach(var entry in list){
     if(!stats.ContainsKey(entry))stats.Add(entry,new Stats{Status=entry.Problem==null?"":"失败"});
     table.Items.Add(new ListViewItem(new[]{entry.Name,entry.HostName,entry.Port>0?entry.Port.ToString():"—","","","",""},0));
     var row=entry;
     var item=UI.Item(row.Name,()=>{if(!busy&&!editorOpen&&Current!=row){UI.ShowWindow(this);SelectLine(list.IndexOf(row));Begin(list.IndexOf(row),"switch");}});
     item.Tag=row;routes.MenuItems.Add(item);
   }
   routes.MenuItems.Add("-");routes.MenuItems.Add(UI.Item("退出(&X)",ExitApp));
   table.EndUpdate();building=false;
   FitRows();
   SelectLine(Math.Min(index,list.Count-1));ShowState();
 }
 void SelectLine(int i){
    if(i<0||i>=table.Items.Count)return;
    table.Items[i].Selected=true;table.Items[i].Focused=true;table.EnsureVisible(i);
 }
 bool Editable(int n){
   if(n<0||n>=list.Count||busy)return false;
   if(control==null||!control.Enabled)return true;
   return n!=0&&list[n]!=Current&&(control.Output==null||control.Output.OtherConnections==0);
 }
 void RefreshCommands(){
   int n=Index;bool valid=n>=0&&n<list.Count;
   outlet.Enabled=!busy&&(control==null||!control.Enabled);
   inputs.Enabled=!busy&&list.Count>0;
   add.Enabled=!busy;add.Visible=!busy&&!valid;
   edit.Enabled=Editable(n);remove.Enabled=n>0&&edit.Enabled;
   connect.Enabled=valid&&!busy&&list[n]!=Current;
   test.Enabled=valid&&!busy;
   connect.Visible=test.Visible=valid&&!busy;
   edit.Visible=valid&&!busy;remove.Visible=valid&&n>0&&!busy;
   sep.Visible=valid&&!busy;
   cancel.Visible=busy;cancel.Enabled=busy&&run!=null&&!run.IsCancellationRequested;
 }
 void ShowState(){
   RefreshCommands();
   foreach(MenuItem m in routes.MenuItems)if(m.Tag is Entry){m.Checked=m.Tag==Current;m.Enabled=!busy&&!editorOpen;}
   Entry active=Current;
   string tt="SSH Switcher"+(active!=null?" - "+active.Name:"");
   tray.Text=tt.Substring(0,Math.Min(tt.Length,62));
   table.BeginUpdate();
   table.ActiveIndex=active==null?-1:list.IndexOf(active);
   table.Failed=active!=null&&stats.ContainsKey(active)&&stats[active].Status=="失败";
   for(int i=0;i<list.Count;i++){
     var it=table.Items[i];var row=list[i];
     bool updating=busy&&focus==i;
     var st=updating&&partial!=null?partial:stats[row];
     bool blank=st.Status==""||(st.Status=="已连接"&&row!=active);
     it.SubItems[3].Text=updating?progress:blank?"—":st.Status;
     it.SubItems[4].Text=st.Latency;it.SubItems[5].Text=st.Download;it.SubItems[6].Text=st.Upload;
   }
   table.EndUpdate();table.Invalidate();
   if(control!=null&&control.Enabled&&!closing)timer.Start();else if(!busy)timer.Stop();
 }
 void Step(string step,Stats sample=null){
    var owner=run;
    try{BeginInvoke((Action)(()=>{
       if(!busy||run!=owner||owner==null||owner.IsCancellationRequested)return;
       progress=step;partial=sample;ShowState();
    }));}catch{}
 }
 void Cancel(){if(run!=null){run.Cancel();progress="取消中";ShowState();}}
 void ActionFor(string action){
   int n=Index;
   if(n<0||n>=list.Count||busy||editorOpen||action=="switch"&&list[n]==Current)return;
   Begin(n,action);
 }
 void EditRow(){if(Editable(Index))Edit(Index==0?ConfigMode.Outlet:ConfigMode.Row,Index);}
 void Add(){if(!busy&&!editorOpen)Edit(list.Count==0?ConfigMode.Outlet:ConfigMode.New,-1);}
 void Remove(){
   int i=Index;if(i<=0||!Editable(i))return;
   if(MessageBox.Show(this,"移除 "+list[i].Name+"？","SSH Switcher",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
   try{var next=new List<Entry>(list);next.RemoveAt(i);Apply(next,false,i);}catch(Exception ex){UI.TextError(this,UI.Msg(ex));}
 }

 // No polling. Re-read OpenSSH settings when returning to a changed config
 // and before manual switching/measurement. Keep an active route pinned
 // to its actual endpoints until the user switches away.
 void RefreshHosts(int highlight){
   if(list.Count==0)return;
   var next=Entry.ResolveAll(list.Select(e=>e.Name),true);
   ConfigEdit.Reuse(list,next);
   if(control!=null&&control.Enabled){
     next[0]=list[0];
     int live=list.IndexOf(control.Current);
     if(live>0)next[live]=list[live];
   }
   if(!next.SequenceEqual(list))Install(next,highlight);
 }
 void Apply(List<Entry> next,bool output,int highlight){
   if(output)Entry.SaveOutput(next);else Entry.SaveInputs(next);
   Install(next,highlight);
 }
 void Install(List<Entry> next,int highlight){
   if(control==null||list.Count==0||next[0]!=list[0]){
     if(control!=null)control.Dispose();
     control=new Controller(next[0]);stats.Clear();
   }
   foreach(var old in list.Where(e=>!next.Contains(e)))stats.Remove(old);
   list=next;Rebuild(highlight);
 }
 void Edit(ConfigMode kind,int idx){
   if(busy||closing||editorOpen)return;
   if(kind==ConfigMode.Outlet&&!outlet.Enabled||kind!=ConfigMode.Outlet&&list.Count==0)return;
   editorOpen=true;ShowState();
   try{
     using(var dialog=new SshEditor(kind,ConfigEdit.TextFor(list,kind,idx),content=>{
         bool running=control!=null&&control.Enabled;
         var next=ConfigEdit.Parse(list,kind,idx,content,Current,running);
         int removed=list.Count-next.Count;
         if(kind==ConfigMode.Inlets&&removed>0&&MessageBox.Show(Form.ActiveForm,"移除 "+removed+" 条入口？","入口 SSH",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return false;
         if(next.SequenceEqual(list))return true;
         int position=kind==ConfigMode.New?next.Count-1:kind==ConfigMode.Inlets?next.IndexOf(Current):idx;
         Apply(next,kind==ConfigMode.Outlet,position);
         return true;
     }))dialog.ShowDialog(this);
   }finally{editorOpen=false;ShowState();table.Focus();}
 }
 string Summary(){
    if(Current==null)return "ERROR no configured outlet";
    return "active="+Current.Name+"  mode="+(Current==list[0]?"direct":"relay")+
       "  connections="+(control.Output==null?0:control.Output.Connections)+
       (busy?"  busy":"")+"\r\nroutes="+String.Join(" ",list.Select(r=>r.Name));
 }
 async Task<string> HandleCommand(string cmd){
    if(cmd=="status")return Summary();
    if(!cmd.StartsWith("use ",StringComparison.Ordinal))return "ERROR invalid command";
    if(closing||busy||editorOpen||!Enabled)return "ERROR switcher busy";
    if(list.Count==0)return "ERROR no outlet; open the window to configure an SSH host first";
    string name=cmd.Substring(4);
    int i=list.FindIndex(r=>String.Equals(name,r.Name,StringComparison.OrdinalIgnoreCase));
    if(i<0)return "ERROR unknown host";
    if(list[i]==Current)return Summary();
    string err=await ApplyAction(i,"switch",true);
    return err==null?Summary():"ERROR "+err;
 }
 async void Begin(int index,string action){await ApplyAction(index,action,false);}
 async Task<string> ApplyAction(int index,string action,bool fromCli){
    if(busy||closing||control==null||index<0||index>=list.Count)return "not ready";
    if(action=="switch"&&index==0&&control.Output!=null&&control.Output.Connections>0){
      if(fromCli)return "active connections; close them first or confirm in the window";
      if(!ConfirmLeave())return "cancelled";
    }
    bool release=index==0&&action!="measure";
    if(!release){
      try{RefreshHosts(index);}catch(Exception ex){if(!fromCli)UI.TextError(this,UI.Msg(ex));return UI.Msg(ex);}
    }
    var row=list[index];
    stableRoute=control.Current;
    busy=true;focus=index;run=new CancellationTokenSource();var token=run.Token;
    progress=action=="measure"?"检测中":"切换中";partial=null;ShowState();
    try{
      if(release){
        await Task.Run(()=>control.Release(),token);
        stableRoute=null;
        RefreshHosts(index);
        if(action=="restore")UI.TextError(this,"网络引擎已退出。");
      }else if(action=="measure"){
        Entry.Validate(index==0?new[]{list[0]}:new[]{list[0],row});
        await Task.Run(()=>Entry.CheckSystem(list[0]),token);
        var measured=await Task.Run(()=>Ssh.Measure(list[0],row,token,v=>Step(v.Status,v)),token);
        token.ThrowIfCancellationRequested();stats[row]=measured;
      }else{
        await Task.Run(()=>control.Switch(row,s=>Step(s.Contains("路径")?"验证中":"切换中"),token));
       if(index!=0){stats[row].Status="已连接";}
      }
    }catch(OperationCanceledException){return "cancelled";}
    catch(Exception e){
       if(action=="measure")stats[row]=new Stats{Status="失败"};
       else if(!(e is System.ComponentModel.Win32Exception))stats[row].Status="失败";
       if(!exiting&&!fromCli)UI.TextError(this,UI.Msg(e));
       return UI.Msg(e);
    }finally{
       run.Dispose();run=null;busy=false;focus=-1;partial=null;stableRoute=null;ShowState();if(exiting)ExitApp();
    }
    return null;
 }
 bool ConfirmLeave(){
   return MessageBox.Show(this,"断开正在使用的连接？","SSH Switcher",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)==DialogResult.Yes;
 }
 async void ExitApp(){
    if(closing)return;
    if(busy){exiting=true;Cancel();return;}
    if(control!=null&&control.Output!=null&&control.Output.Connections>0&&!ConfirmLeave()){exiting=false;return;}
    closing=true;busy=true;timer.Stop();table.Enabled=false;RefreshCommands();
    try{if(control!=null)await Task.Run(()=>control.Release());}
    catch(Exception ex){UI.TextError(this,UI.Msg(ex));}
    allowClose=true;tray.Visible=false;Close();
 }
 public void Cleanup(){if(cli!=null)cli.Dispose();timer.Dispose();tray.Visible=false;tray.Dispose();if(control!=null)control.Dispose();}
}

// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

static class UI {
 [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
 public static int Px(Control c,int value){
  using(var gr=c.CreateGraphics())return (int)Math.Round(value*gr.DpiX/96f);
 }
 // Use the exact ICO subimage for each native handle. The shell also reads
 // the multi-resolution Win32 group icon embedded in the executable.
 static readonly System.Reflection.Assembly program=System.Reflection.Assembly.GetExecutingAssembly();
 static readonly Stream images=program.GetManifestResourceStream("SSH-Switcher.ico");
 static readonly Icon master=images==null?Icon.ExtractAssociatedIcon(Application.ExecutablePath):new Icon(images);
 internal static readonly Icon large=new Icon(master,SystemInformation.IconSize);
 internal static readonly Icon small=new Icon(master,SystemInformation.SmallIconSize);
 public static void Frame(Form f,string title,int w,int h,bool dialog=false) {
  f.SuspendLayout();
  f.Text=title;f.Icon=large;
  f.StartPosition=dialog?FormStartPosition.CenterParent:FormStartPosition.CenterScreen;
  f.BackColor=SystemColors.Control;f.ForeColor=SystemColors.ControlText;
  f.Font=SystemFonts.MessageBoxFont;
  f.AutoScaleDimensions=new SizeF(96,96);
  f.AutoScaleMode=AutoScaleMode.Dpi;
  if(dialog){f.MinimizeBox=false;f.MaximizeBox=false;f.ShowInTaskbar=false;f.FormBorderStyle=FormBorderStyle.FixedDialog;}
  f.ClientSize=new Size(w,h);
 }
 public static MenuItem Item(string text,Action action,Shortcut key=Shortcut.None){
  var m=new MenuItem(text,(s,e)=>action());m.Shortcut=key;return m;
 }
 public static Button Btn(Control parent,string text,int x,int y,int width,Action action){
  var b=new Button{Text=text,UseVisualStyleBackColor=true,FlatStyle=FlatStyle.System};
  b.SetBounds(x,y,width,26);b.Click+=(s,e)=>action();parent.Controls.Add(b);return b;
 }
 public static Button BarButton(Control row,string text,int x,int width,Action action,bool right=false){
  var b=Btn(row,text,x,7,width,action);
  b.Anchor=AnchorStyles.Top|(right?AnchorStyles.Right:AnchorStyles.Left);
  return b;
 }
 public static Label LabelAt(Control parent,string text,int x,int y,int w,int h){
  var label=new Label{Text=text,AutoSize=false,TextAlign=ContentAlignment.MiddleLeft};
  label.SetBounds(x,y,w,h);parent.Controls.Add(label);return label;
 }
 public static void TextError(IWin32Window form,string text){
    var parts=text.Split(new[]{'，','。','\r','\n'},StringSplitOptions.RemoveEmptyEntries);
    MessageBox.Show(form,parts.Length>0?parts[0]:"操作失败","错误",MessageBoxButtons.OK,MessageBoxIcon.Warning);
 }
 public static void ShowWindow(Form f){f.Opacity=1;f.ShowInTaskbar=true;if(!f.Visible)f.Show();f.WindowState=FormWindowState.Normal;f.Activate();}
 public static void Save(string dest,string value){
  var tmp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{File.WriteAllText(tmp,value,new UTF8Encoding(false));if(File.Exists(dest))File.Replace(tmp,dest,null);else File.Move(tmp,dest);}
  finally{if(File.Exists(tmp))File.Delete(tmp);}
 }
 public static void ProtectFolder(string dir) {
  var acl=new DirectorySecurity();
  acl.SetAccessRuleProtection(true,false);
  foreach(var who in new SecurityIdentifier[]{WindowsIdentity.GetCurrent().User,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
    acl.AddAccessRule(new FileSystemAccessRule(who,FileSystemRights.FullControl,InheritanceFlags.ObjectInherit|InheritanceFlags.ContainerInherit,PropagationFlags.None,AccessControlType.Allow));
  if(!Directory.Exists(dir))Directory.CreateDirectory(dir,acl);
  if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new IOException("数据目录不能是文件链接。");
  Directory.SetAccessControl(dir,acl);
 }
 public static string Arg(string path){
  if(String.IsNullOrEmpty(path)||path.IndexOfAny(new[]{'"','\r','\n','\0'})>=0||path.EndsWith("\\"))throw new InvalidDataException("路径格式错误。");
  return "\""+path+"\"";
 }
 public static void Wake(EventWaitHandle ev,Action action){
  ThreadPool.RegisterWaitForSingleObject(ev,(s,t)=>{try{action();}catch{}},null,Timeout.Infinite,false);
 }
 public static string Msg(Exception e){
  if(e is System.ComponentModel.Win32Exception&&((System.ComponentModel.Win32Exception)e).NativeErrorCode==1223)return "已取消管理员确认。";
  if(e is InvalidDataException||e is InvalidOperationException||e is TimeoutException||e is IOException||e is ArgumentException)return e.Message;
  return "操作未完成，请检查程序文件与权限。"+e.GetType().Name;
 }
}

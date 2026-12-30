// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors
// Built with QA. All files are created under the test executable's directory.
#if !QA
#error These tests require an isolated QA build.
#endif
using System;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Text;

static class SwitchUITests{
 static readonly BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Public;
 class Login:ILoginEntry {public string Read(){return "";}public void Save(string s){throw new Exception("unexpected registry write");}}
 static void Check(bool p,string label){
  Console.WriteLine((p?"PASS ":"FAIL ")+label);
  if(!p)throw new Exception(label);
 }
 static T Field<T>(object f,string name){return (T)f.GetType().GetField(name,flags).GetValue(f);}
 static void Invoke(object obj,string name,params object[] args){obj.GetType().GetMethod(name,flags).Invoke(obj,args);}
 static void ContextAt(RouteTable table,int x,int y){
  Invoke(table,"OnMouseDown",new MouseEventArgs(MouseButtons.Right,1,x,y,0));
  Invoke(table.ContextMenu,"OnPopup",EventArgs.Empty);
 }
 static string[] Captions(RouteTable table){
   return table.ContextMenu.MenuItems.Cast<MenuItem>().Where(m=>m.Visible).Select(m=>m.Text).ToArray();
 }
 [STAThread]static int Main(){
  UI.SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
  var expected=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"isolated-profile");
  Check(Entry.Root==expected&&Entry.SystemConfig==Path.Combine(expected,"ssh_config"),"isolated settings");
  Directory.CreateDirectory(Entry.Root);
  var key=Path.Combine(Entry.Root,"test-file");File.WriteAllText(key,"placeholder");
  var cfg=String.Join("\n",new[]{"lab","lab-relay","vpn-entry","spare"}.Select((s,i)=>
     "Host "+s+"\n HostName 198.51.100."+(41+i)+"\n User tester\n Port 22\n IdentityFile \""+key.Replace('\\','/')+"\"\n"));
  File.WriteAllText(Entry.SystemConfig,cfg,new UTF8Encoding(false));
  Check(Entry.Load().Count==0,"first start does not pick a host, even when aliases are present");
  Check(!File.Exists(Entry.Output)&&!File.Exists(Entry.Inputs),"reading an empty profile creates no routes");
  var primary=ConfigEdit.Parse(new List<Entry>(),ConfigMode.Outlet,0,"lab",null,false);
  Check(primary.Count==1&&primary[0].Name=="lab","create first outlet");
  var more=ConfigEdit.Parse(primary,ConfigMode.New,-1,"lab-relay",null,false);
  Check(more.Count==2&&more[0]==primary[0],"new adds inlet");
  var changed=ConfigEdit.Parse(more,ConfigMode.Outlet,0,"spare",null,false);
  Check(changed.Count==2&&changed[0].Name=="spare"&&changed[1]==more[1],"one outlet can be replaced");
  try{ConfigEdit.Parse(more,ConfigMode.Outlet,0,"lab\nvpn-entry",null,false);throw new Exception("accepted two outlets");}
  catch(InvalidDataException){Check(true,"reject two outlets");}
  try{ConfigEdit.Parse(more,ConfigMode.Outlet,0,"spare",more[1],true);throw new Exception("changed active route");}
  catch(InvalidOperationException){Check(true,"protect outlet during active relay");}
  Entry.SaveOutput(primary);
  var entries=ConfigEdit.Parse(primary,ConfigMode.Inlets,-1,"lab-relay\nvpn-entry",null,false);
  Entry.SaveInputs(entries);
  Check(Entry.Load().Select(r=>r.Name).SequenceEqual(new[]{"lab","lab-relay","vpn-entry"}),"save and reload names with unrelated prefixes");
  Check(File.ReadAllText(Entry.SystemConfig)==cfg,"OpenSSH config preserved");
  Check(!File.ReadAllText(Entry.Inputs).Contains("IdentityFile"),"Switcher stores aliases only");
  try{ConfigEdit.Parse(entries,ConfigMode.New,-1,"lab-relay",null,false);throw new Exception("duplicate accepted");}
  catch(InvalidDataException){Check(true,"reject duplicate host");}
  var rule=EmbeddedEngine.Policy(primary[0]);
  Check(rule.Contains("198.51.100.41/32")&&rule.Contains("19509")&&!rule.Contains("@TARGET@")&&!rule.Contains("@PORT@"),"route template resolves only the selected address");
  Check(!EmbeddedEngine.Present,"test has no network engine");
  using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset))
  using(var form=new Switcher(wake,true,new Preferences(Entry.Root,new Login(),Application.ExecutablePath))){
    try{
     form.Show();Application.DoEvents();form.PerformLayout();Application.DoEvents();
     var list=Field<List<Entry>>(form,"list");
     var table=Field<RouteTable>(form,"table");
     Check(list.Count==3&&table.Items.Count==list.Count,"three routes, no synthetic add row");
     var stats=Field<Dictionary<Entry,Stats>>(form,"stats");
     stats[list[0]].Status="已连接";stats[list[1]].Status="已连接";
     Invoke(form,"ShowState");
     Check(table.Items[0].SubItems[3].Text=="已连接"&&table.Items[1].SubItems[3].Text=="—","connected text on active route only");
     Check(table.ActiveIndex==0&&!table.Failed,"selection marker intact");
     var bottom=table.GetItemRect(2).Bottom;
     var free=table.ClientSize.Height-bottom;
     Check(free>3,"blank footer height "+free+" px");
     foreach(int i in new[]{0,1,2}){
       var rect=table.GetItemRect(i);
       ContextAt(table,45,rect.Top+rect.Height/2);
       string[] menu=Captions(table);
       Check(table.SelectedIndices.Count==1&&table.SelectedIndices[0]==i&&!menu.Any(x=>x.Contains("新建"))&&menu.Any(x=>x.Contains("编辑"))&&menu.Any(x=>x.Contains("测速")),"route "+i+" context menu");
     }
     ContextAt(table,table.ClientSize.Width/2,bottom+free/2);
     var blank=Captions(table);
     Check(table.SelectedIndices.Count==0&&blank.Length==1&&blank[0].Contains("新建"),"footer right click exposes only New");
     list.Clear();Invoke(form,"Rebuild",-1);
     Check(table.Items.Count==0&&Field<MenuItem>(form,"outlet").Enabled,"empty setup safe");
     Invoke(table.ContextMenu,"OnPopup",EventArgs.Empty);
     Check(Captions(table).Length==1&&Captions(table)[0].Contains("新建"),"empty list New remains");
    }finally{form.Cleanup();}
  }
  File.WriteAllText(Entry.Output,"Host lab\n  HostName 198.51.100.99\n  Port 2222\n");
  File.WriteAllText(Entry.Inputs,"Host lab-relay\n  User ignored\nHost vpn-entry\n  User ignored\n");
  var legacy=Entry.Load();
  Check(legacy.Count==3&&legacy[0].Port==22&&legacy[0].HostName=="198.51.100.41","legacy config uses current OpenSSH values");
  Entry.FirstRun(legacy);
  Check(File.ReadAllText(Entry.Output).Trim()=="lab"&&File.ReadAllLines(Entry.Inputs).Length==2,"upgrade old settings in isolated profile");
  return 0;
 }
}

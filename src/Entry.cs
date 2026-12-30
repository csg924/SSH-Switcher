// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;

internal sealed class Entry {
 public string Name,HostName,User,Identity;
 public int Port;
 public string Problem;
 public string FullKey {
  get {
   string token=Identity.Replace('/','\\');
   if(token.StartsWith("~\\"))token=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),token.Substring(2));
   if(!Regex.IsMatch(token,@"^[A-Za-z]:\\")||token.IndexOfAny(new char[]{'\0','\r','\n','"','<','>','|','*','?'})>=0||
      token.Substring(2).Contains(":")||token.Contains("%")||token.EndsWith("\\"))throw new InvalidDataException("IdentityFile 请使用本机路径或 ~/.ssh/ 下的路径。");
   return Path.GetFullPath(token);
  }
 }
 public string HostTrust {get{return Port==22?HostName:"["+HostName+"]:"+Port;}}

 public static string Root {get{
#if QA
   return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"isolated-profile");
#else
   return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SSH-Switcher");
#endif
 }}
 public static string SystemConfig {get{
#if QA
   return Path.Combine(Root,"ssh_config");
#else
   return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),@".ssh\config");
#endif
 }}
 public static string Output {get{return Path.Combine(Root,"exit.conf");}}
 public static string Inputs {get{return Path.Combine(Root,"entries.conf");}}
 static string Settings {get{return Path.Combine(Root,"lines.conf");}}
 public static string SshExe {get{return Path.Combine(Environment.SystemDirectory,@"OpenSSH\ssh.exe");}}
 public bool Same(Entry other){
   return other!=null && Name==other.Name && HostName==other.HostName && User==other.User &&
     Port==other.Port && Problem==other.Problem && String.Equals(Identity,other.Identity,StringComparison.Ordinal);
 }

 static string HostNameOnly(string value){
   if(!Regex.IsMatch(value,@"\A[A-Za-z0-9_][A-Za-z0-9._-]{0,63}\z"))
      throw new InvalidDataException("每行只填一个 Host 名称。");
   return value;
 }
 public static List<string> Names(string text){
   return text.Split('\n').Select(s=>s.Trim().TrimStart('\uFEFF')).Where(s=>s.Length>0).Select(HostNameOnly).ToList();
 }
 public static string OneName(string text){
   var names=Names(text);
   if(names.Count!=1)throw new InvalidDataException("请填写一个 Host 名称。");
   return names[0];
 }
 public static string Blocks(IEnumerable<Entry> rows){
   return String.Join(Environment.NewLine,rows.Select(e=>e.Name));
 }
 static string Lines(IEnumerable<Entry> rows){
   var s=Blocks(rows);return s.Length==0?"":s+Environment.NewLine;
 }

 // Accept the old layout only on disk. Addresses, users and keys are never
 // imported from those blocks: OpenSSH supplies the current effective values.
 static List<string> SavedNames(string path,out bool legacy){
   var raw=File.ReadAllLines(path).Select(x=>x.Trim()).Where(x=>x!=""&&!x.StartsWith("#")).ToArray();
   legacy=raw.Any(x=>Regex.IsMatch(x,@"^Host\s+",RegexOptions.IgnoreCase));
   if(!legacy)return raw.Select(HostNameOnly).ToList();
   var found=new List<string>();
   foreach(var line in raw){
     var m=Regex.Match(line,@"^Host\s+(\S+)\s*(?:#.*)?$",RegexOptions.IgnoreCase);
     if(m.Success)found.Add(HostNameOnly(m.Groups[1].Value));
     else if(found.Count==0||!Regex.IsMatch(line,@"^(HostName|Port|User|IdentityFile)\s+",RegexOptions.IgnoreCase))
       throw new InvalidDataException("旧版线路格式无法识别。");
   }
   return found;
 }

 static IEnumerable<string> DeclaredNames(){
   if(!File.Exists(SystemConfig))yield break;
   foreach(var raw in File.ReadLines(SystemConfig)){
     var m=Regex.Match(raw,@"^\s*Host(?:\s*=\s*|\s+)(.+)$",RegexOptions.IgnoreCase);
     if(!m.Success)continue;
     foreach(string name in Regex.Split(m.Groups[1].Value.Trim(),@"\s+")){
       if(name.StartsWith("#"))break;
       yield return name.Trim('"');
     }
   }
 }

 // Use ssh -G rather than maintaining a second implementation of OpenSSH's
 // configuration rules (including defaults, Include files and Host patterns).
 static Entry Resolve(string name){
   HostNameOnly(name);
   string args="-G ";
#if QA
   args+="-F "+UI.Arg(SystemConfig)+" ";
#endif
   var info=new ProcessStartInfo(SshExe,args+name){
     UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
     RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
   string output;
   using(var p=Process.Start(info)){
     var read=p.StandardOutput.ReadToEndAsync();
     var errs=p.StandardError.ReadToEndAsync();
     if(!p.WaitForExit(8500)){
       try{p.Kill();}catch{}
       throw new TimeoutException("读取 "+name+" 超时。");
     }
     output=read.Result;
     errs.Wait();
     if(p.ExitCode!=0)throw new InvalidDataException("无法读取 "+name+" 的 SSH 配置。");
   }
   var fields=output.Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries);
   Func<string,string> field=key=>{
     string line=fields.FirstOrDefault(x=>x.StartsWith(key+" ",StringComparison.OrdinalIgnoreCase));
     return line==null?"":line.Substring(key.Length+1).Trim();
   };
   string h=field("hostname"),user=field("user");
   if(h.Equals(name,StringComparison.OrdinalIgnoreCase) && !DeclaredNames().Contains(name,StringComparer.OrdinalIgnoreCase))
     throw new InvalidDataException("SSH 配置中找不到 "+name+"。");
   if(!Regex.IsMatch(user,@"\A[A-Za-z0-9_][A-Za-z0-9._-]{0,62}\z"))
     throw new InvalidDataException(name+" 的 User 不可用。");
   int port;
   if(!Int32.TryParse(field("port"),out port)||port<1||port>65535)
     throw new InvalidDataException(name+" 的 SSH 端口无效。");
   if(field("proxyjump")!=""||field("proxycommand")!=""||field("hostkeyalias")!="")
     throw new InvalidDataException(name+" 含有与直连转发不兼容的 SSH 选项。");
   IPAddress ip;
   if(IPAddress.TryParse(h,out ip)){
     if(ip.AddressFamily!=AddressFamily.InterNetwork||ip.ToString()!=h||ip.GetAddressBytes()[0]>=224||ip.GetAddressBytes()[0]==0)
       throw new InvalidDataException(name+" 需要单播 IPv4 地址。");
   }else if(h.Length>253||!Regex.IsMatch(h,@"^[A-Za-z0-9][A-Za-z0-9.-]*$")||Uri.CheckHostName(h)!=UriHostNameType.Dns)
     throw new InvalidDataException(name+" 的地址无效。");
   var row=new Entry{Name=name,HostName=h,Port=port,User=user};
   foreach(string line in fields.Where(x=>x.StartsWith("identityfile ",StringComparison.OrdinalIgnoreCase))){
     row.Identity=line.Substring("identityfile ".Length).Trim().Trim('"');
     try{if(File.Exists(row.FullKey))return row;}catch(InvalidDataException){}
   }
   throw new InvalidDataException(name+" 未找到可用的 IdentityFile。");
 }

 public static List<Entry> ResolveAll(IEnumerable<string> names,bool allowMissing=false){
   var list=new List<Entry>();
   var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(string name in names){
     if(!unique.Add(name))throw new InvalidDataException("线路名称重复。");
     try{list.Add(Resolve(name));}
     catch(Exception e){
       if(!allowMissing)throw;
       list.Add(new Entry{Name=name,HostName="—",Problem=UI.Msg(e)});
     }
   }
   return list;
 }
 public static void Validate(IList<Entry> lines){
   if(lines.Count==0)throw new InvalidDataException("请先设置出口 SSH。");
   foreach(var e in lines)if(e.Problem!=null)throw new InvalidDataException(e.Problem);
   var first=lines[0];IPAddress ip;
   if(!IPAddress.TryParse(first.HostName,out ip)||ip.AddressFamily!=AddressFamily.InterNetwork||IPAddress.IsLoopback(ip)||first.HostName.StartsWith("192.0.2.")||first.HostName.StartsWith("169.254."))throw new InvalidDataException("出口需要真实 IPv4 地址。");
   var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var dests=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(var line in lines){
    if(!names.Add(line.Name))throw new InvalidDataException("线路名称重复。");
    if(!dests.Add(line.HostName+":"+line.Port))throw new InvalidDataException("该地址和端口已存在。");
    if(line.Port==19509&&line.HostName.StartsWith("127."))throw new InvalidDataException("本机 19509 已保留给切换器。");
    if(line.User!=first.User||!String.Equals(first.FullKey,line.FullKey,StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException("入口和出口的 User、IdentityFile 需一致。");
   }
 }

 public static List<Entry> Load(bool allowMissing=false){
   bool old;
   if(!File.Exists(Output)&&!File.Exists(Inputs)){
     // On first run the owner chooses an outlet. Host prefixes have no meaning.
     if(!File.Exists(Settings))return new List<Entry>();
     return ResolveAll(SavedNames(Settings,out old),allowMissing);
   }
   if(!File.Exists(Output))throw new InvalidDataException("未设置出口 SSH。");
   var names=SavedNames(Output,out old);
   if(names.Count!=1)throw new InvalidDataException("出口只允许一个 Host 名称。");
   if(File.Exists(Inputs))names.AddRange(SavedNames(Inputs,out old));
   var rows=ResolveAll(names,allowMissing);
   if(!allowMissing)Validate(rows);
   return rows;
 }
 public static void FirstRun(IList<Entry> rows){
   if(rows.Count==0||rows.Any(x=>x.Problem!=null))return;
   Validate(rows);
   bool old;
   if(File.Exists(Output)){
     SavedNames(Output,out old);
     if(old)UI.Save(Output,Lines(rows.Take(1)));
     if(File.Exists(Inputs)){
       SavedNames(Inputs,out old);
       if(old)UI.Save(Inputs,Lines(rows.Skip(1)));
     }
     return;
   }
   UI.ProtectFolder(Root);
   UI.Save(Output,Lines(rows.Take(1)));
   try{UI.Save(Inputs,Lines(rows.Skip(1)));}
   catch{if(!File.Exists(Inputs))File.Delete(Output);throw;}
 }
 public static void SaveOutput(IList<Entry> rows) {
   Validate(rows);
   if(!File.Exists(Output)&&!File.Exists(Inputs)){FirstRun(rows);return;}
   UI.Save(Output,Lines(rows.Take(1)));
 }
 public static void SaveInputs(IList<Entry> rows) {
   Validate(rows);
   bool old;
   var current=File.Exists(Output)?SavedNames(Output,out old):new List<string>();
   if(current.Count!=1||current[0]!=rows[0].Name)
     throw new InvalidDataException("出口已变更，请重新打开程序。");
   UI.Save(Inputs,Lines(rows.Skip(1)));
 }
 public static void CheckSystem(Entry primary) {
   if(!Resolve(primary.Name).Same(primary))
     throw new InvalidDataException("出口参数已变更，请先切回直连。");
 }
}

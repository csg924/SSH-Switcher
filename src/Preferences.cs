// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using Microsoft.Win32;
using System;
using System.IO;
using System.Windows.Forms;

internal interface ILoginEntry {
  string Read();
  void Save(string value);
}
internal sealed class UserLoginEntry:ILoginEntry {
  const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
  const string Key="SSH Switcher";
  public string Read(){
    using(var k=Registry.CurrentUser.OpenSubKey(Run,false))
      return k==null?null:k.GetValue(Key,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
  }
  public void Save(string value){
    using(var k=Registry.CurrentUser.CreateSubKey(Run)){
      if(value==null)k.DeleteValue(Key,false);
      else k.SetValue(Key,value,RegistryValueKind.String);
    }
  }
}

// No installer changes autostart. Only the checkbox handler writes this
// user's Run value. An automatic launch always starts in the tray on direct.
internal sealed class Preferences {
  readonly string file;
  readonly ILoginEntry login;
  readonly string command;
  public Preferences(string folder,ILoginEntry store,string exe){
    login=store;file=Path.Combine(folder,"window.ini");
    command=UI.Arg(exe)+" --tray";
    TrayOnClose=true;
    if(File.Exists(file))TrayOnClose=File.ReadAllText(file).Trim()!="close=exit";
  }
  public bool TrayOnClose{get;private set;}
  public bool AutoRun {get{return String.Equals(command,login.Read(),StringComparison.OrdinalIgnoreCase);}}
  public void SetClose(bool tray){
    if(tray==TrayOnClose)return;
    UI.Save(file,tray?"close=tray":"close=exit");
    TrayOnClose=tray;
  }
  public void SetLogin(bool run){
    string current=login.Read();
    if(!String.IsNullOrEmpty(current)&&!String.Equals(current,command,StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException("已有其他同名启动项。");
    if(run&&command.Length>260)throw new InvalidDataException("程序路径过长。");
    if(run||!String.IsNullOrEmpty(current))login.Save(run?command:null);
    if(AutoRun!=run)throw new IOException("启动项保存失败。");
  }
}

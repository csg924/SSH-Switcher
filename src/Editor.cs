// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
enum ConfigMode { Outlet, Inlets, Row, New }
static class ConfigEdit {
 internal static void Reuse(IList<Entry> original,List<Entry> next){
    // Keep the current marker and measurements when parameters did not change.
    for(int i=0;i<next.Count;i++){
       Entry same=original.FirstOrDefault(t=>t.Same(next[i]));
       if(same!=null)next[i]=same;
    }
 }
 internal static List<Entry> Parse(List<Entry> original,ConfigMode kind,int index,string text,Entry live,bool inUse){
    var names=original.Select(row=>row.Name).ToList();
    if(kind==ConfigMode.Outlet){
       if(inUse)throw new InvalidOperationException("请先切回直连。");
       string host=Entry.OneName(text);
       if(names.Count==0)names.Add(host);else names[0]=host;
    }else{
       if(names.Count==0)throw new InvalidDataException("请先设置出口 SSH。");
       if(kind==ConfigMode.Inlets){
          names=names.Take(1).Concat(Entry.Names(text)).ToList();
       }else if(kind==ConfigMode.New){
          names.Add(Entry.OneName(text));
       }else{
          if(index<1||index>=names.Count)throw new InvalidDataException("该行不可编辑。");
          names[index]=Entry.OneName(text);
       }
    }
    var next=Entry.ResolveAll(names);
    Entry.Validate(next);
    Reuse(original,next);
    if(inUse&&(!next.Contains(live)||original[0]!=next[0]))throw new InvalidOperationException("不能修改正在使用的线路。");
    return next;
 }
 internal static string TextFor(List<Entry> rows,ConfigMode kind,int index){
    if(kind==ConfigMode.Inlets)return Entry.Blocks(rows.Skip(1));
    return kind!=ConfigMode.New&&index>=0&&index<rows.Count?rows[index].Name:"";
 }
}
sealed class SshEditor : Form {
 readonly TextBox text=new TextBox();
 internal SshEditor(ConfigMode mode,string initial,Func<string,bool> save) {
    bool multi=mode==ConfigMode.Inlets;
    int width=multi?505:462,height=multi?316:80;
    string title=multi?"入口 SSH":mode==ConfigMode.Outlet?"出口 SSH":mode==ConfigMode.Row?"编辑入口":"新建入口";
    UI.Frame(this,title,width,height,true);
    if(multi){FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(335,195);}
    text.Multiline=multi;text.AcceptsReturn=multi;text.AcceptsTab=false;text.WordWrap=false;
    text.ScrollBars=multi?ScrollBars.Both:ScrollBars.None;text.BorderStyle=BorderStyle.Fixed3D;
    text.Font=new Font("Consolas",10f);text.Text=initial;
    text.SetBounds(9,9,width-18,height-53);
    text.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Top;
    if(multi)text.Anchor|=AnchorStyles.Bottom;
    Controls.Add(text);
    var ok=UI.Btn(this,"确定",width-173,height-35,78,()=>{
      try{if(save(text.Text))DialogResult=DialogResult.OK;}catch(Exception err){UI.TextError(this,UI.Msg(err));text.Focus();}
    });
    var cancel=UI.Btn(this,"取消",width-87,height-35,78,()=>DialogResult=DialogResult.Cancel);
    ok.Anchor=cancel.Anchor=AnchorStyles.Right|AnchorStyles.Bottom;
    AcceptButton=ok;CancelButton=cancel;
    text.KeyDown+=(s,e)=>{
      if(e.Control&&e.KeyCode==Keys.A){text.SelectAll();e.SuppressKeyPress=true;}
      if(e.Control&&e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;ok.PerformClick();}
    };
    Shown+=(s,e)=>{text.Focus();if(multi)text.Select(0,0);else text.SelectAll();};
    ResumeLayout(true);
 }
}

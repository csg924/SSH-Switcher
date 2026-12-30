// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Net;
using System.Security.Cryptography;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;

internal sealed class Stats {
  public string Status="",Latency="—",Download="—",Upload="—";
  public Stats Copy(){return (Stats)MemberwiseClone();}
}

internal static class Ssh {
    const int Sample=1000000,Block=62500;
    const string Echo="printf R; while IFS= read -r q; do test x$q = xP || break; printf A; done";
    // Stream test: time short echo frames on an idle SSH channel before
    // asking the same shell for the download, then the upload.
    const string MeasureCommand="printf R; while IFS= read -r q; do case $q in P) printf A;; D) head -c 1000000 /dev/urandom || exit 2;; U) printf U; i=0; while test $i -lt 16; do n=$(head -c 62500 | wc -c); test $n -eq 62500 || exit 3; printf A; i=$((i+1)); done; break;; *) exit 4;; esac; done";
    static string BaseCommand(Entry main,Hop to){
        const string opt="-T -o BatchMode=yes -o StrictHostKeyChecking=yes -o UpdateHostKeys=no -o ForwardAgent=no -o ClearAllForwardings=yes -o PermitLocalCommand=no -o ControlMaster=no -o ControlPath=none -o ConnectionAttempts=1 -o ConnectTimeout=15 -o ServerAliveInterval=8 -o ServerAliveCountMax=2 -o Compression=no -o LogLevel=ERROR ";
        if(to==null)return opt+main.Name;
        return opt+"-F none -o IdentitiesOnly=yes -o HostKeyAlias="+main.HostTrust+" -l "+main.User+" -i "+UI.Arg(main.FullKey)+" -p "+to.Port+" 127.0.0.1";
    }
    static string Explain(string err){
        if(err.IndexOf("Host key verification failed",StringComparison.OrdinalIgnoreCase)>=0||err.Contains("HOST IDENTIFICATION"))return "主机密钥不匹配或未受信任。";
        if(err.IndexOf("Permission denied",StringComparison.OrdinalIgnoreCase)>=0)return "SSH 登录失败。";
        if(err.IndexOf("timed out",StringComparison.OrdinalIgnoreCase)>=0)return "SSH 登录超时。";
        return "SSH 未应答。";
    }
    static string Rate(int bytes,double duration,bool partial){
        double mb=bytes/1000000.0/Math.Max(.0001,duration);
        return (partial?"≈":"")+(mb<1?(mb*1000).ToString("0.#",CultureInfo.InvariantCulture)+" KB/s":mb.ToString("0.00",CultureInfo.InvariantCulture)+" MB/s");
    }
    sealed class Channel : IDisposable {
        readonly Process ssh;
        readonly Hop link;
        readonly CancellationToken token;
        readonly CancellationTokenRegistration cut;
        readonly Task<string> errors;
        readonly Stream send,read;
        readonly Timer limit;
        int expired;
        internal Channel(Entry main,Entry row,bool via,bool speed,CancellationToken cancel){
            token=cancel;token.ThrowIfCancellationRequested();
            if(!via)link=new Hop(row,true);
            try{
                var info=new ProcessStartInfo(Entry.SshExe,BaseCommand(main,link)+" "+UI.Arg(speed?MeasureCommand:Echo)){
                  UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                ssh=Process.Start(info);errors=ssh.StandardError.ReadToEndAsync();
                send=ssh.StandardInput.BaseStream;read=ssh.StandardOutput.BaseStream;
                cut=token.Register(Kill);
                limit=new Timer(_=>{Interlocked.Exchange(ref expired,1);Kill();},null,22000,Timeout.Infinite);
                if(read.ReadByte()!='R')throw new IOException();
            }catch(IOException){var e=Failure();Dispose();throw e;}
             catch{Dispose();throw;}
        }
        void Kill(){try{if(ssh!=null&&!ssh.HasExited)ssh.Kill();}catch{}}
        Exception Failure(){
            if(token.IsCancellationRequested)return new OperationCanceledException(token);
            if(expired!=0)return new TimeoutException("超时");
            return new IOException(Explain(errors!=null&&errors.Wait(400)?errors.Result:""));
        }
        void Send(byte op){send.WriteByte(op);send.WriteByte(10);send.Flush();}
        public string Latency(){
            try{
                token.ThrowIfCancellationRequested();limit.Change(18000,Timeout.Infinite);
                var values=new double[5];
                for(int i=0;i<values.Length;i++){
                    var sw=Stopwatch.StartNew(); Send((byte)'P');
                    if(read.ReadByte()!='A')throw new IOException();
                    values[i]=sw.Elapsed.TotalMilliseconds;
                }
                limit.Change(Timeout.Infinite,Timeout.Infinite);
                Array.Sort(values);return Math.Max(0.1,values[2]).ToString("0.#",CultureInfo.InvariantCulture)+" ms";
            }catch(IOException){throw Failure();}
        }
        public bool Usable{get{return expired==0&&!ssh.HasExited;}}
        public string Speed(bool down){
            int got=0;Stopwatch watch=null;
            try{
              token.ThrowIfCancellationRequested();
              var buffer=new byte[down?65536:Sample];
              if(!down)using(var gen=RandomNumberGenerator.Create())gen.GetBytes(buffer);
              limit.Change(10000,Timeout.Infinite);
              watch=Stopwatch.StartNew();
              if(down){
                  Send((byte)'D');
                  while(got<Sample){
                      int n=read.Read(buffer,0,Math.Min(Sample-got,buffer.Length));
                      if(n==0)throw new EndOfStreamException();
                      got+=n;
                  }
              }else{
                  Send((byte)'U');
                  if(read.ReadByte()!='U')throw new EndOfStreamException();
                  var sender=Task.Run(()=>{
                     try{send.Write(buffer,0,buffer.Length);send.Flush();send.Close();}catch{Kill();}
                  });
                  while(got<Sample){
                      if(read.ReadByte()!='A')throw new EndOfStreamException();
                      got+=Block;
                  }
                  sender.Wait(500);
              }
              return Rate(got,watch.Elapsed.TotalSeconds,false);
            }catch(IOException){
                token.ThrowIfCancellationRequested();
                if(expired!=0&&got>0&&watch!=null)return Rate(got,Math.Max(10,watch.Elapsed.TotalSeconds),true);
                throw Failure();
            }finally{limit.Change(Timeout.Infinite,Timeout.Infinite);}
        }
        public void Dispose(){
            if(limit!=null)limit.Dispose();cut.Dispose();
            if(ssh!=null){
               try{ssh.StandardInput.Close();}catch{}
               try{if(!ssh.WaitForExit(1000))Kill();}catch{}
               ssh.Dispose();
            }
            if(link!=null)link.Dispose();
        }
    }
    public static string Detect(Entry main,Entry row,CancellationToken token,bool via=false){
       using(var channel=new Channel(main,row,via,false,token))return channel.Latency();
    }
    public static Stats Measure(Entry main,Entry row,CancellationToken token,Action<Stats> report){
       var result=new Stats{Status="检测中"};
       report(result.Copy());
       using(var channel=new Channel(main,row,false,true,token)){
          result.Latency=channel.Latency();
          token.ThrowIfCancellationRequested();
          result.Status="下载中";report(result.Copy());
          try{result.Download=channel.Speed(true);}
          catch(TimeoutException){result.Download="超时";}
          catch(IOException){result.Download="失败";}
          token.ThrowIfCancellationRequested();
          result.Status="上传中";report(result.Copy());
          try {
              if(channel.Usable&&result.Download!="失败")result.Upload=channel.Speed(false);
              else using(var retry=new Channel(main,row,false,true,token))result.Upload=retry.Speed(false);
          } catch(TimeoutException){result.Upload="超时";}
            catch(IOException){result.Upload="失败";}
          token.ThrowIfCancellationRequested();
          result.Status=(result.Upload.EndsWith("/s")&&result.Download.EndsWith("/s"))?"已连接":"未测完";
       }
       return result;
    }
}
internal sealed class Controller : IDisposable {
 internal LocalRoute Gate;
 internal Hop Output;
 internal Entry Master;
 internal bool Enabled{get{return Gate!=null&&Gate.IsUp;}}
 internal Entry Current {get{return Enabled&&Output!=null?Output.Selected:Master;}}
 public Controller(Entry direct){Master=direct;}
 internal void Switch(Entry line,Action<string> note,CancellationToken token){
   Entry.CheckSystem(Master);token.ThrowIfCancellationRequested();
   if(line==Master){Release();return;}
   Entry.Validate(new []{Master,line});
   note("正在测试所选入口");
   Ssh.Detect(Master,line,token);
   token.ThrowIfCancellationRequested();
   Entry old=Current;
   bool fresh=!Enabled;
   if(fresh){
     if(!Routes.CheckOne(false,Master))throw new IOException("检测到已存在的专用路由，请先退出旧版切换器。");
     if(!EmbeddedEngine.Present)
       throw new IOException("网络引擎资源缺失。");
   }
   try{
     if(fresh){
       Output=new Hop(line,false);
       Gate=new LocalRoute();
       note("正在启动网络引擎");
       Gate.Start(Master);
       for(int n=0;n<30&&!Routes.CheckOne(true,Master);n++)Thread.Sleep(115);
     }else Output.Select(line);
     token.ThrowIfCancellationRequested();
     if(!Enabled||!Routes.CheckOne(true,Master))throw new IOException("目标路由未生效。");
     int hits=Gate.Hits,seen=Output.Total(line);
     note("正在确认新连接路径");
     Ssh.Detect(Master,line,token,true);
     for(int i=0;i<10&&Gate.Hits<=hits;i++)Thread.Sleep(60);
     if(!Enabled||Gate.Hits<=hits||Output.Total(line)<=seen)throw new IOException("新连接未命中所选端口，已取消切换。");
   }catch{
     if(fresh)Release();else if(Output!=null)Output.Select(old);
     throw;
   }
 }
 internal void Release(){
   var gate=Gate;var proxy=Output;
   Gate=null;Output=null;
   try{if(gate!=null)gate.Dispose();}finally{if(proxy!=null)proxy.Dispose();}
   if(gate!=null&&(!Routes.CheckOne(false,Master)||LocalRoute.OnMachine()))throw new IOException("请检查系统路由是否已恢复。");
 }
 public void Dispose(){try{Release();}catch{}}
}

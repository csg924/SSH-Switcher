// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

// Local, single destination byte relay. No user-supplied protocol and no proxy login.
internal sealed class Hop : IDisposable {
 sealed class Pair:IDisposable{
   internal readonly TcpClient Left,Right=new TcpClient(AddressFamily.InterNetwork);
   internal readonly Entry Destination;
   internal Pair(TcpClient client,Entry dest){Left=client;Destination=dest;}
   public void Dispose(){try{Left.Close();}catch{}try{Right.Close();}catch{}}
 }
 readonly object sync=new object();
 readonly TcpListener server;
 readonly bool single;
 readonly HashSet<Pair> pairs=new HashSet<Pair>();
 readonly Dictionary<Entry,int> totals=new Dictionary<Entry,int>();
 Entry selected;
 bool disposed;
 internal int Port{get;private set;}
 internal int Connections{get{lock(sync)return pairs.Count;}}
 internal int OtherConnections{get{lock(sync)return pairs.Count(p=>p.Destination!=selected);}}
 internal int Total(Entry e){lock(sync){int n;return totals.TryGetValue(e,out n)?n:0;}}
 internal Entry Selected{get{lock(sync)return selected;}}
 internal void Select(Entry value){lock(sync){if(disposed)throw new ObjectDisposedException("Hop");selected=value;}}
 internal Hop(Entry value,bool temp){
   selected=value;single=temp;
   server=new TcpListener(IPAddress.Loopback,temp?0:19509);
   server.ExclusiveAddressUse=true;
   try {server.Start(temp?1:32);}catch{server.Stop();throw new IOException("本机 19509 端口被占用。");}
   Port=((IPEndPoint)server.LocalEndpoint).Port;
   Task.Run((Func<Task>)AcceptLoop);
 }
 async Task AcceptLoop(){
   try{
     while(true){
      var client=await server.AcceptTcpClientAsync().ConfigureAwait(false);
      Pair pair;
      lock(sync){
        if(disposed||selected==null||pairs.Count>=96){client.Close();if(disposed)return;continue;}
        pair=new Pair(client,selected);pairs.Add(pair);totals[selected]=Total(selected)+1;
      }
      Serve(pair);
      if(single){server.Stop();return;}
     }
   }catch(ObjectDisposedException){}catch(SocketException){}catch(InvalidOperationException){}
 }
 static async Task Transfer(TcpClient source,TcpClient target,Pair pair) {
   try{
     await source.GetStream().CopyToAsync(target.GetStream(),32768).ConfigureAwait(false);
     try{target.Client.Shutdown(SocketShutdown.Send);}catch{}
   }catch{pair.Dispose();}
 }
 async void Serve(Pair pair) {
   try{
     Entry e=pair.Destination;
     pair.Left.NoDelay=pair.Right.NoDelay=true;
     IPAddress ip;
     if(!IPAddress.TryParse(e.HostName,out ip)){
       var resolution=Dns.GetHostAddressesAsync(e.HostName);
       if(await Task.WhenAny(resolution,Task.Delay(6500)).ConfigureAwait(false)!=resolution)return;
       ip=(await resolution.ConfigureAwait(false)).FirstOrDefault(x=>x.AddressFamily==AddressFamily.InterNetwork);
     }
     if(ip==null||(IPAddress.IsLoopback(ip)&&e.Port==19509))return;
     var conn=pair.Right.ConnectAsync(ip,e.Port);
     if(await Task.WhenAny(conn,Task.Delay(11000)).ConfigureAwait(false)!=conn)return;
     await conn.ConfigureAwait(false);
     await Task.WhenAll(Transfer(pair.Left,pair.Right,pair),Transfer(pair.Right,pair.Left,pair)).ConfigureAwait(false);
   }catch{}finally{pair.Dispose();lock(sync){pairs.Remove(pair);}}
 }
 public void Dispose(){
   lock(sync){
    if(disposed)return;
    disposed=true;server.Stop();
    foreach(var p in pairs.ToArray())p.Dispose();
    pairs.Clear();
   }
 }
}

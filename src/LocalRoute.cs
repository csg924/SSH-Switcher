// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.IO;
using System.Threading;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Linq;

// Runs in the elevated SSH Switcher process. Only the actual TUN engine is external.
internal sealed class LocalRoute : IDisposable {
    internal const string Device="SSH-Switch";
    EmbeddedEngine image;
    EngineProcess engine;
    volatile bool ready,failed;
    int ending;
    internal int Hits;
    internal static bool IsAdministrator(){
        using(var identity=WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
    internal static bool OnMachine(){
        return NetworkInterface.GetAllNetworkInterfaces().Any(n=>n.Name.Equals(Device,StringComparison.OrdinalIgnoreCase)&&n.OperationalStatus==OperationalStatus.Up);
    }
    internal bool IsUp {
        get{
            var child=engine;
            return ready && !failed && ending==0 && child!=null && !child.HasExited;
        }
    }
    void Line(string text){
        if(text.Contains("sing-box started"))ready=true;
        if(text.Contains("outbound/direct[ssh-selected]"))Interlocked.Increment(ref Hits);
        if(text.Contains("FATAL"))failed=true;
    }
    internal void Start(Entry target){
        if(!IsAdministrator())throw new InvalidOperationException("需要管理员权限。");
        if(engine!=null||ending!=0)throw new InvalidOperationException("网络引擎状态异常。");
        if(OnMachine())throw new InvalidOperationException("已有同名临时网卡。");
        string policy=EmbeddedEngine.Policy(target);
        try{
            image=new EmbeddedEngine();
            engine=new EngineProcess();
            engine.Start(image,policy,Line,false);
            for(int i=0;i<300;i++){
                if(failed||engine.HasExited)throw new IOException("网络引擎启动失败。");
                if(ready&&OnMachine()){Thread.Sleep(400);return;}
                Thread.Sleep(100);
            }
            throw new TimeoutException("等待临时网络超时。");
        }catch{Dispose();throw;}
    }
    internal void Stop(){
        if(Interlocked.Exchange(ref ending,1)!=0)return;
        ready=false;
        try{if(engine!=null)engine.Dispose();}
        finally{
            engine=null;
            if(image!=null){image.Dispose();image=null;}
        }
        for(int i=0;i<50 && OnMachine();i++)Thread.Sleep(100);
    }
    public void Dispose(){Stop();}
    // Explicit maintenance check: a single TEST-NET-2 route, never the user's SSH target.
    // No sockets are dialled, and the test takes no external configuration.
    internal static int VerifyLifecycle(){
        var probe=new Entry{Name="test",HostName="198.51.100.42",Port=22};
        if(!IsAdministrator())return 19;
        if(!System.IO.Directory.Exists(Entry.Root)||!Routes.CheckOne(false,probe)||OnMachine())return 20;
        int code=21;
        try{
            using(var r=new LocalRoute()){
                r.Start(probe);
                code=22;
                for(int i=0;i<30;i++){
                    if(r.IsUp&&Routes.CheckOne(true,probe)){code=0;break;}
                    Thread.Sleep(110);
                }
                if(code==0)Thread.Sleep(1250);
            }
        }catch(Exception){return 23;}
        if(OnMachine()||!Routes.CheckOne(false,probe))return 24;
        return code;
    }
}

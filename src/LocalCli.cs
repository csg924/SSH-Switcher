// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// A command is one request to this user's existing desktop instance. The pipe
// accepts only the short verbs parsed again by the application, never a shell line.
internal sealed class LocalCli : IDisposable {
    static readonly int Session = Process.GetCurrentProcess().SessionId;
    static readonly SecurityIdentifier Owner = WindowsIdentity.GetCurrent().User;
    static readonly string Name = typeof(LocalCli).Assembly.GetName().Name + ".ctl.v1." + Owner.Value + "." + Session;
    static readonly Encoding Utf8 = new UTF8Encoding(false,true);
    readonly Func<string,Task<string>> dispatch;
    readonly PipeSecurity acl = new PipeSecurity();
    NamedPipeServerStream next;
    bool closed;

    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint id);
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int handle);
    [DllImport("kernel32.dll")] static extern bool GetConsoleMode(IntPtr h,out uint mode);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool WriteConsoleW(IntPtr h,string text,int len,out uint count,IntPtr reserved);

    internal static int Print(string line,int code){
        // WinExe has no console of its own. Preserve redirected stdout for
        // PowerShell pipelines and process callers, attach only for a terminal.
        IntPtr output=GetStdHandle(-11);
        if(output==IntPtr.Zero||output==new IntPtr(-1)){
            AttachConsole(-1);output=GetStdHandle(-11);
        }
        string text=line+"\r\n";
        uint mode,written;
        if(GetConsoleMode(output,out mode))WriteConsoleW(output,text,text.Length,out written,IntPtr.Zero);
        else try{
            byte[] bytes=Utf8.GetBytes(text);
            using(Stream s=Console.OpenStandardOutput()){s.Write(bytes,0,bytes.Length);s.Flush();}
        }catch(IOException){}
        return code;
    }
    internal static int Run(string command,bool start,bool admin){
        try{
            using(var pipe=new NamedPipeClientStream(".",Name,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)){
                try{pipe.Connect(350);}
                catch(TimeoutException){
                    if(!start)return Print("stopped",0);
                    string args="--tray";
                    var info=new ProcessStartInfo(typeof(LocalCli).Assembly.Location){
                        WorkingDirectory=Environment.SystemDirectory,UseShellExecute=true,
                        WindowStyle=ProcessWindowStyle.Hidden};
                    if(admin){
                        args+=" --user "+Owner.Value;
                        if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))info.Verb="runas";
                    }
                    info.Arguments=args;
                    using(var app=Process.Start(info)){pipe.Connect(18000);}
                }
                var request=Exchange(pipe,command);
                if(!request.Wait(120000))return Print("ERROR command timed out; check status",3);
                var result=request.Result;
                return Print(result,result.StartsWith("ERROR ",StringComparison.Ordinal)?1:0);
            }
        }catch(TimeoutException){return Print("ERROR application not ready",3);}
        catch(UnauthorizedAccessException){return Print("ERROR access denied; use the same Windows account and elevation",5);}
        catch(System.ComponentModel.Win32Exception ex){return Print("ERROR Windows "+ex.NativeErrorCode,2);}
        catch(Exception){return Print("ERROR unable to contact application",1);}
    }
    static async Task<string> Exchange(Stream s,string command){
        await Send(s,command).ConfigureAwait(false);
        return await Receive(s,262144).ConfigureAwait(false);
    }
    static async Task Send(Stream s,string value){
        var bytes=Utf8.GetBytes(value);
        var size=BitConverter.GetBytes(bytes.Length);
        await s.WriteAsync(size,0,size.Length).ConfigureAwait(false);
        await s.WriteAsync(bytes,0,bytes.Length).ConfigureAwait(false);
    }
    static async Task<byte[]> ReadBytes(Stream s,int len){
        var b=new byte[len];
        for(int used=0;used<len;){
            int n=await s.ReadAsync(b,used,len-used).ConfigureAwait(false);
            if(n==0)throw new EndOfStreamException();
            used+=n;
        }
        return b;
    }
    static async Task<string> Receive(Stream s,int max){
        int n=BitConverter.ToInt32(await ReadBytes(s,4).ConfigureAwait(false),0);
        if(n<1||n>max)throw new InvalidDataException();
        return Utf8.GetString(await ReadBytes(s,n).ConfigureAwait(false));
    }
    internal LocalCli(Func<string,Task<string>> handler){
        dispatch=handler;
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(Owner,PipeAccessRights.FullControl,AccessControlType.Allow));
        Listen();
    }
    // Created on the form's Shown event, so dispatch always runs on its UI thread.
    async void Listen(){
        while(!closed){
            try{
                next=new NamedPipeServerStream(Name,PipeDirection.InOut,16,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,1024,4096,acl);
                await next.WaitForConnectionAsync();
                if(closed)return;
                var current=next;next=null;
                Serve(current);
                continue;
            }catch(Exception){
                if(next!=null){next.Dispose();next=null;}
            }
            if(!closed)await Task.Delay(600);
        }
    }
    async void Serve(NamedPipeServerStream pipe){
        using(pipe)try{
            uint id;
            if(!GetNamedPipeClientSessionId(pipe.SafePipeHandle,out id)||id!=Session)return;
            var read=Receive(pipe,256);
            using(var timeout=new CancellationTokenSource(4000))
            using(timeout.Token.Register(pipe.Dispose)){
                string cmd=await read;
                timeout.CancelAfter(Timeout.Infinite);
                if(closed)return;
                string response;
                try{response=await dispatch(cmd);}
                catch(Exception){response="ERROR command failed";}
                await Send(pipe,response);
            }
        }catch(Exception){ /* Caller disconnected. */ }
    }
    public void Dispose(){
        closed=true;
        if(next!=null)next.Dispose();
    }
}

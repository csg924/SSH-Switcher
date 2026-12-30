// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.IO;
using System.IO.Pipes;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;

// Isolate sing-box's console so CTRL_C can be sent on shutdown even from a
// desktop application. No separate elevated launcher or command shell.
internal sealed class EngineProcess:IDisposable {
    [StructLayout(LayoutKind.Sequential)]
    struct Startup {
        public int cb;
        public IntPtr reserved,desktop,title;
        public int x,y,w,h,cols,rows,attrs,flags;
        public short show,padding;
        public IntPtr startupData,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Handles { public IntPtr process,thread;public int pid,tid; }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcessW(string exe,StringBuilder line,IntPtr pa,IntPtr ta,bool inherit,uint flags,
                                      IntPtr env,string cwd,ref Startup start,out Handles child);
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr CreateJobObject(IntPtr sa,string name);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetInformationJobObject(IntPtr job,int kind,IntPtr data,uint len);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool AssignProcessToJobObject(IntPtr job,IntPtr child);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")]static extern bool GenerateConsoleCtrlEvent(uint kind,uint group);
    [DllImport("kernel32.dll")]static extern uint GetConsoleProcessList([Out]uint[] list,uint count);
    [DllImport("kernel32.dll")]static extern bool AttachConsole(uint id);
    [DllImport("kernel32.dll")]static extern bool FreeConsole();
    [DllImport("kernel32.dll")]static extern bool SetConsoleCtrlHandler(IntPtr fn,bool add);
    IntPtr job;
    AnonymousPipeServerStream output;
    Task drain;
    Process engine;
    public bool HasExited{get{try{return engine==null||engine.HasExited;}catch{return true;}}}
    internal int Pid{get{return engine.Id;}}
    static IntPtr Guard(){
        if(IntPtr.Size!=8)throw new PlatformNotSupportedException();
        IntPtr h=CreateJobObject(IntPtr.Zero,null);
        if(h==IntPtr.Zero)throw new Win32Exception();
        byte[] data=new byte[144];BitConverter.GetBytes(0x2000u).CopyTo(data,16);
        GCHandle gc=GCHandle.Alloc(data,GCHandleType.Pinned);
        try{
            if(!SetInformationJobObject(h,9,gc.AddrOfPinnedObject(),(uint)data.Length)){
                int e=Marshal.GetLastWin32Error();CloseHandle(h);throw new Win32Exception(e);
            }
        }finally{gc.Free();}
        return h;
    }
    static IntPtr CleanEnv(){
        var env=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string name in new[]{"SystemRoot","windir","SystemDrive","USERPROFILE","APPDATA","LOCALAPPDATA","TEMP","TMP","ProgramData","ProgramFiles","COMPUTERNAME","USERNAME","PROCESSOR_ARCHITECTURE","OS"}){
            string v=Environment.GetEnvironmentVariable(name);
            if(!String.IsNullOrEmpty(v))env[name]=v;
        }
        env["PATH"]=Environment.SystemDirectory+";"+Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        env["ComSpec"]=Path.Combine(Environment.SystemDirectory,"cmd.exe");
        return Marshal.StringToHGlobalUni(String.Join("\0",env.Select(kv=>kv.Key+"="+kv.Value))+"\0\0");
    }
    internal void Start(EmbeddedEngine image,string policy,Action<string> receive,bool validate){
        if(job!=IntPtr.Zero)throw new InvalidOperationException();
        job=Guard();
        output=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
        using(var input=new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable)){
            var st=new Startup();
            st.cb=Marshal.SizeOf(typeof(Startup));st.flags=0x101;st.show=0;
            st.input=input.ClientSafePipeHandle.DangerousGetHandle();
            st.output=st.error=output.ClientSafePipeHandle.DangerousGetHandle();
            var line=new StringBuilder(UI.Arg(image.FileName)+(validate?" check":" run")+" --disable-color -c stdin");
            IntPtr env=CleanEnv();
            Handles handles;
            try{
                if(!CreateProcessW(image.FileName,line,IntPtr.Zero,IntPtr.Zero,true,0x410,env,Environment.SystemDirectory,ref st,out handles))
                    throw new Win32Exception();
            }finally{Marshal.FreeHGlobal(env);}
            try{
                engine=Process.GetProcessById(handles.pid);
                if(!AssignProcessToJobObject(job,handles.process))throw new Win32Exception();
                // Acquire a durable .NET process handle while the child is
                // still waiting for its policy. ExitCode then survives exit.
                if(engine.Handle==IntPtr.Zero)throw new InvalidOperationException("无法获取网络引擎状态。");
            }finally{
                CloseHandle(handles.thread);CloseHandle(handles.process);
                input.DisposeLocalCopyOfClientHandle();output.DisposeLocalCopyOfClientHandle();
            }
            drain=Task.Run(()=>{
                try{
                    using(var r=new StreamReader(output,Encoding.UTF8,false,4096,true)){
                        string lineText;
                        while((lineText=r.ReadLine())!=null)receive(lineText);
                    }
                }catch(IOException){}catch(ObjectDisposedException){}
            });
            byte[] bytes=Encoding.UTF8.GetBytes(policy);
            input.Write(bytes,0,bytes.Length);
        }
    }
    internal bool WaitForCheck(){
        if(!engine.WaitForExit(15000))return false;
        return engine.ExitCode==0;
    }
    bool Graceful(){
        if(!AttachConsole((uint)engine.Id))return false;
        try{
            var ids=new uint[6];
            uint count=GetConsoleProcessList(ids,(uint)ids.Length);
            if(count!=2||!ids.Contains((uint)engine.Id)||!ids.Contains((uint)Process.GetCurrentProcess().Id))return false;
            if(!SetConsoleCtrlHandler(IntPtr.Zero,true))return false;
            if(!GenerateConsoleCtrlEvent(0,0))return false;
            return engine.WaitForExit(4800);
        }finally{FreeConsole();}
    }
    public void Dispose(){
        try{
            if(!HasExited&&!Graceful()&&!HasExited)engine.Kill();
        }catch(InvalidOperationException){}catch(Win32Exception){}
        finally{
            if(job!=IntPtr.Zero){CloseHandle(job);job=IntPtr.Zero;}
            if(engine!=null){try{engine.WaitForExit(3500);}catch{}engine.Dispose();engine=null;}
            if(drain!=null)try{drain.Wait(2100);}catch{}
            if(output!=null){output.Dispose();output=null;}
        }
    }
}

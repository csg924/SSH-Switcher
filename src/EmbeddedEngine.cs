// SPDX-License-Identifier: LicenseRef-MITNC-1.1
// Copyright (C) 2026 SSH Switcher contributors

using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

// Runtime resources have fixed names, fixed hashes and no dependency on cwd.
internal sealed class EmbeddedEngine : IDisposable {
    const string Expected = "221A7ECB4E3CAA723F77976ED4E085D625F54D776D1425492AEEF4A90CB814D6";
    const long ImageSize=73859584;
    static readonly Assembly Package=typeof(EmbeddedEngine).Assembly;
    internal const string Leaf="sing-box.exe";
    const string DirPrefix="engine-";
    internal readonly string FileName;
    readonly string folder;
    FileStream held;
    internal static bool Present {
        get {return Package.GetManifestResourceInfo("network-engine.gz")!=null&&Package.GetManifestResourceInfo("route.json")!=null;}
    }
    static bool DigestMatches(Stream file){
        using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(file)).Replace("-","")==Expected;
    }
    internal static bool VerifyEmbedded(){
        if(!Present)return false;
        using(var zip=Package.GetManifestResourceStream("network-engine.gz"))
        using(var obj=new GZipStream(zip,CompressionMode.Decompress))return DigestMatches(obj);
    }
    internal static string Policy(Entry target) {
        System.Net.IPAddress addr;
        if(target==null||!System.Net.IPAddress.TryParse(target.HostName,out addr)
          ||addr.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||addr.ToString()!=target.HostName
          ||target.Port<1||target.Port>65535)throw new InvalidDataException("出口格式无效。");
        var octets=addr.GetAddressBytes();
        if(octets[0]==0||octets[0]==127||octets[0]>=224||(octets[0]==169&&octets[1]==254)||addr.ToString().StartsWith("192.0.2."))
            throw new InvalidDataException("不支持的出口地址。");
        using(var r=new StreamReader(Package.GetManifestResourceStream("route.json"),Encoding.UTF8)){
            return r.ReadToEnd().Replace("@TARGET@",addr.ToString()+"/32")
                 .Replace("@PORT@",target.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }
    static bool Plain(string path){
        return (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;
    }
    static DirectorySecurity Security(){
        var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);
        foreach(var role in new[]{WellKnownSidType.BuiltinAdministratorsSid,WellKnownSidType.LocalSystemSid})
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(role,null),
                FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,
                PropagationFlags.None,AccessControlType.Allow));
#if QA
        acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User,FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
#endif
        return acl;
    }
    public EmbeddedEngine(){
        if(!Plain(Entry.Root))throw new InvalidDataException("临时目录不可用。");
        folder=Path.Combine(Entry.Root,DirPrefix+Guid.NewGuid().ToString("N"));
        FileName=Path.Combine(folder,Leaf);
        if(Directory.Exists(folder)||File.Exists(folder))throw new IOException("运行目录冲突。");
        Directory.CreateDirectory(folder,Security());
        try{
            if(!Plain(folder))throw new IOException("运行目录无效。");
            using(var zip=Package.GetManifestResourceStream("network-engine.gz"))
            using(var obj=new GZipStream(zip,CompressionMode.Decompress))
            using(var file=new FileStream(FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                byte[] chunk=new byte[131072];long len=0;int n;
                while((n=obj.Read(chunk,0,chunk.Length))>0){
                    len+=n;if(len>ImageSize)throw new InvalidDataException("网络引擎损坏。");
                    file.Write(chunk,0,n);
                }
                if(len!=ImageSize)throw new InvalidDataException("网络引擎不完整。");
            }
            if(!Plain(folder)||!Plain(FileName))throw new IOException("运行路径异常。");
            held=File.Open(FileName,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(!DigestMatches(held))throw new InvalidDataException("网络引擎校验失败。");
        }catch{Dispose();throw;}
    }
    // Only remove this program's own random, single-file directory.
    // A previous abrupt termination can leave a file until the next launch.
    static bool SafeName(string dir){
        Guid token;
        var n=Path.GetFileName(dir);
        return String.Equals(Path.GetDirectoryName(Path.GetFullPath(dir)),Path.GetFullPath(Entry.Root),StringComparison.OrdinalIgnoreCase)
         &&n.StartsWith(DirPrefix,StringComparison.Ordinal)&&Guid.TryParseExact(n.Substring(DirPrefix.Length),"N",out token);
    }
    static void RemoveOwn(string dir,bool stale){
        if(!SafeName(dir)||!Directory.Exists(dir)||!Plain(dir)||!Plain(Entry.Root))return;
        var path=Path.Combine(dir,Leaf);
        if(File.Exists(path)){
            if(!Plain(path))return;
            if(stale){
                using(var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)){
                    if(f.Length!=ImageSize||!DigestMatches(f))return;
                }
            }
            File.Delete(path);
        }
        if(Directory.GetFileSystemEntries(dir).Length==0)Directory.Delete(dir,false);
    }
    internal static void Reap(){
        try{
            if(!Directory.Exists(Entry.Root)||!Plain(Entry.Root))return;
            foreach(var dir in Directory.EnumerateDirectories(Entry.Root,DirPrefix+"*"))
                try{RemoveOwn(dir,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    public void Dispose(){
        if(held!=null){held.Dispose();held=null;}
        for(int i=0;i<6;i++){
            try{RemoveOwn(folder,false);return;}catch(IOException){}catch(UnauthorizedAccessException){}
            System.Threading.Thread.Sleep(100);
        }
    }
}

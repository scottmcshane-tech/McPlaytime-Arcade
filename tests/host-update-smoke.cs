using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using McPlaytime;

static class HostUpdateSmoke {
    static void Reject(Action action) {
        try { action(); }
        catch(IOException) { return; }
        throw new Exception("Invalid update was accepted.");
    }
    static byte[] Encode(object value) {
        return Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(value));
    }
    static void Main(string[] args) {
        byte[] bytes=Encoding.UTF8.GetBytes("installer fixture");
        string hash;
        using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        var files=new Dictionary<string,string>();
        foreach(string file in HostUpdates.Files)files.Add(file,hash);
        var m=new HostUpdates.Manifest{version="1.0.4",commit=new string('a',40),files=files};
        if(HostUpdates.Parse(Encode(m)).version!="1.0.4")throw new Exception("Manifest rejected.");
        HostUpdates.Verify(bytes,hash);
        Reject(()=>HostUpdates.Verify(Encoding.UTF8.GetBytes("altered installer"),hash));
        m.commit="main/../";Reject(()=>HostUpdates.Parse(Encode(m)));m.commit=new string('a',40);
        m.version="../evil";Reject(()=>HostUpdates.Parse(Encode(m)));m.version="1.0.4";
        files.Remove("Install.cmd");files.Add("../Install.cmd",hash);Reject(()=>HostUpdates.Parse(Encode(m)));
        Console.WriteLine("Verified exact file allowlist, pinned commit, valid versions and checksum enforcement.");
        if(args.Length==2&&args[0]=="--online")Online(args[1]);
    }
    static void Online(string expected) {
        HostUpdates.Manifest offered=null;
        // GitHub's public raw endpoint may briefly serve the prior manifest.
        for(int n=0;n<8;n++){
            try{
                offered=HostUpdates.Check("1.0.3",true).GetAwaiter().GetResult();
                if(offered!=null&&offered.version==expected)break;
            }catch(Exception e){Console.WriteLine("Waiting for published update: "+e.Message);}
            Thread.Sleep(3000);
        }
        if(offered==null||offered.version!=expected)throw new IOException("The new Windows release is not available at its public update endpoint.");
        var expectedMenu=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText("release.json"));
        foreach(bool manual in new bool[]{true,false}){
            var menu=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(HostUpdates.ReadManifest("release.json",manual).GetAwaiter().GetResult()));
            if(!Object.Equals(menu["version"],expectedMenu["version"])||!Object.Equals(menu["sha256"],expectedMenu["sha256"]))
                throw new IOException("A fresh menu manifest check did not return the published version.");
            Console.WriteLine("Fresh "+(manual?"manual":"automatic")+" menu check found "+menu["version"]+".");
        }
        string root=Path.Combine(Path.GetTempPath(),"McPlaytime-Online-Smoke-"+Guid.NewGuid().ToString("N"));
        try{
            string folder=HostUpdates.Prepare(offered,"1.0.3",root).GetAwaiter().GetResult();
            foreach(string path in HostUpdates.Files)HostUpdates.Verify(File.ReadAllBytes(Path.Combine(folder,path)),offered.files[path]);
            using(var proc=Process.Start(new ProcessStartInfo{
                FileName=Path.Combine(Environment.SystemDirectory,"cmd.exe"),
                Arguments="/d /c Install.cmd --build-only",WorkingDirectory=folder,
                UseShellExecute=false,CreateNoWindow=true
            })){
                proc.WaitForExit();
                if(proc.ExitCode!=0)throw new IOException("Downloaded installer failed.");
            }
            Console.WriteLine("Verified live update endpoint, all downloaded installer hashes, and installation from the staged update.");
        }finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}

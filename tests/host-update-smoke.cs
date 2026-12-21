using System;
using System.Collections.Generic;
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
    static void Main() {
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
    }
}

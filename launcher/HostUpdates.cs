using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace McPlaytime {
    // Native updates are separate from the automatic HTML updates. This class
    // does not run an installer: the UI must receive explicit approval first.
    // Trust root = the owner's GitHub repository; checksums bind exact bytes,
    // not an independent code signature. No arbitrary download URLs or paths.
    internal static class HostUpdates {
        const string Repo="https://raw.githubusercontent.com/scottmcshane-tech/McPlaytime-Arcade/";
        const string Api="https://api.github.com/repos/scottmcshane-tech/McPlaytime-Arcade/contents/";
        internal static readonly string[] Files={
            "Install.cmd","launcher/Launcher.cs","launcher/HostUpdates.cs",
            "launcher/Upgrade.cs","launcher/Launcher.manifest",
            "launcher/McPlaytime-arcade-v2.ico","releases/1.0.0/index.html"
        };
        internal sealed class Manifest {
            public string version{get;set;}
            public string commit{get;set;}
            public Dictionary<string,string> files{get;set;}
        }
        internal static Manifest Parse(byte[] data) {
            var m=new JavaScriptSerializer().Deserialize<Manifest>(Encoding.UTF8.GetString(data).TrimStart('\uFEFF'));
            Version v;
            if(m==null||m.version==null||!Regex.IsMatch(m.version,@"^[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}$")||!Version.TryParse(m.version,out v)
                ||m.commit==null||!Regex.IsMatch(m.commit,@"^[0-9a-f]{40}$")||m.files==null||m.files.Count!=Files.Length)
                throw new IOException("Invalid Windows update manifest.");
            foreach(string file in Files) {
                string hash;
                if(!m.files.TryGetValue(file,out hash)||hash==null||!Regex.IsMatch(hash,@"^[0-9a-fA-F]{64}$"))
                    throw new IOException("Missing or invalid Windows update checksum.");
            }
            return m;
        }
        static HttpClient Client() {
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            var c=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false});
            c.Timeout=TimeSpan.FromSeconds(25);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("McPlaytimeArcadeUpdater/1.0");
            c.DefaultRequestHeaders.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue{NoCache=true,NoStore=true,MaxAge=TimeSpan.Zero};
            c.DefaultRequestHeaders.Pragma.ParseAdd("no-cache");
            return c;
        }
        static async Task<byte[]> Read(HttpClient c,string url,int max) {
            using(var response=await c.GetAsync(url,HttpCompletionOption.ResponseHeadersRead)) {
                response.EnsureSuccessStatusCode();
                long? length=response.Content.Headers.ContentLength;
                if(length.HasValue&&length.Value>max)throw new IOException("Windows update exceeds its size limit.");
                using(var stream=await response.Content.ReadAsStreamAsync())
                using(var output=new MemoryStream())
                using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30))) {
                    byte[] buffer=new byte[8192];int n;
                    while((n=await stream.ReadAsync(buffer,0,buffer.Length,timeout.Token))>0) {
                        if(output.Length+n>max)throw new IOException("Windows update exceeds its size limit.");
                        output.Write(buffer,0,n);
                    }
                    return output.ToArray();
                }
            }
        }
        internal static async Task<byte[]> ReadManifest(string name,bool interactive) {
            if(name!="release.json"&&name!="host-release.json")throw new IOException("Unsupported release manifest.");
            string nonce=Guid.NewGuid().ToString("N");
            // Manual checks use GitHub's repository Contents API first, avoiding
            // a stale response from the public raw CDN. No token is required for
            // the public repository. Fall back to a cache-busted raw request.
            if(interactive) {
                try {
                    using(var c=Client()) {
                        c.Timeout=TimeSpan.FromSeconds(10);
                        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github.raw+json");
                        c.DefaultRequestHeaders.Add("X-GitHub-Api-Version","2022-11-28");
                        byte[] data=await Read(c,Api+name+"?ref=main&check="+nonce,8192);
                        var obj=new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(data).TrimStart('\uFEFF')) as Dictionary<string,object>;
                        if(obj==null||!obj.ContainsKey("version"))throw new IOException("Unexpected repository manifest response.");
                        return data;
                    }
                }catch(Exception){/* public API rate limit, network issue, or unsupported response: use raw CDN */}
            }
            using(var c=Client())return await Read(c,Repo+"main/"+name+"?check="+nonce,8192);
        }
        internal static async Task<Manifest> Check(string installed,bool interactive=false) {
            var m=Parse(await ReadManifest("host-release.json",interactive));
            return new Version(m.version)>new Version(installed)?m:null;
        }
        internal static void Verify(byte[] data,string expected) {
            using(var sha=SHA256.Create()) {
                string actual=BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();
                if(!String.Equals(actual,expected,StringComparison.OrdinalIgnoreCase))throw new IOException("Windows update checksum mismatch. Nothing was installed.");
            }
        }
        internal static async Task<string> Prepare(Manifest m,string installed,string root) {
            if(new Version(m.version)<=new Version(installed))throw new IOException("Only a newer Windows version can be installed.");
            string folder=Path.Combine(root,"host-updates",m.version+"-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                using(var c=Client()) {
                    foreach(string file in Files) {
                        byte[] data=await Read(c,Repo+m.commit+"/"+file,4*1024*1024);
                        Verify(data,m.files[file]);
                        string dest=Path.Combine(folder,file.Replace('/',Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        File.WriteAllBytes(dest,data);
                    }
                }
                return folder;
            } catch {
                try{Directory.Delete(folder,true);}catch{}
                throw;
            }
        }
        internal static void LaunchInstaller(string folder) {
            // No manifest-provided commands/arguments. Run only the verified
            // installer in its unique working directory, with no elevation.
            Process.Start(new ProcessStartInfo{
                FileName=Path.Combine(Environment.SystemDirectory,"cmd.exe"),
                Arguments="/d /c Install.cmd",
                WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=false
            });
        }
    }
}

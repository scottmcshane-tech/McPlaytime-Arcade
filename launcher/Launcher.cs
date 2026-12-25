using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace McPlaytime {
    static class Program {
        // Use the executable's embedded multi-resolution arcade cabinet icon everywhere.
        internal static readonly Icon AppIcon=LoadAppIcon();
        static Icon LoadAppIcon(){
            try{return Icon.ExtractAssociatedIcon(Application.ExecutablePath)??SystemIcons.Application;}
            catch{return SystemIcons.Application;}
        }
        [STAThread]
        static void Main(string[] args) {
            bool owns;
            using (var mutex = new Mutex(true, @"Local\McPlaytimeArcade", out owns)) {
                if (!owns) {
                    Native.PostMessage((IntPtr)0xffff, Native.ShowMessage, IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try { Application.Run(new MenuForm(Array.IndexOf(args, "--setup") >= 0)); }
                catch (Exception ex) {
                    MessageBox.Show("McPlaytime could not start:\r\n" + ex.Message, "McPlaytime", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }
    static class Native {
        internal static readonly uint ShowMessage = RegisterWindowMessage("McPlaytimeArcade.Show.v1");
        [DllImport("user32.dll")] internal static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
        [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr hwnd,int id,uint mods,uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd,int id);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("xinput1_4.dll", EntryPoint="XInputGetState")] internal static extern uint XInputGetState(uint n,out XState s);
        [StructLayout(LayoutKind.Sequential)] internal struct XState {
            public uint packet; public ushort buttons; public byte lt,rt; public short lx,ly,rx,ry;
        }
        [DllImport("winmm.dll")] internal static extern uint joyGetNumDevs();
        [DllImport("winmm.dll")] internal static extern uint joyGetPosEx(uint id,ref JoyState s);
        [StructLayout(LayoutKind.Sequential)] internal struct JoyState {
            public uint size,flags,x,y,z,r,u,v,buttons,buttonNumber,pov,reserved1,reserved2;
        }
    }
    sealed class LocalSettings {
        internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"McPlaytimeArcade");
        internal static readonly string UiRoot=Path.Combine(Root,"ui");
        internal string RetroBat="",LumoPlay="",Playnite="",Display="";
        internal bool Controller=true,AutoUpdate=true;
        internal string Ini {get{return Path.Combine(Root,"settings.ini");}}
        internal string StartupLink {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),"McPlaytime Arcade.lnk");}}
        internal bool Startup {get{return File.Exists(StartupLink);}}
        internal LocalSettings() {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(UiRoot);
            try {
                foreach (string line in File.ReadAllLines(Ini)) {
                    int i=line.IndexOf('='); if(i<0)continue;
                    string k=line.Substring(0,i),v=line.Substring(i+1);
                    if(k=="retro")RetroBat=v;else if(k=="lumo")LumoPlay=v;else if(k=="playnite")Playnite=v;else if(k=="display")Display=v;
                    else if(k=="controller")Controller=v!="0";else if(k=="autoupdate")AutoUpdate=v!="0";
                }
            } catch {}
            if(!File.Exists(RetroBat))RetroBat=Discover("RetroBat",new string[]{@"C:\RetroBat\RetroBat.exe",@"C:\Games\RetroBat\RetroBat.exe",@"D:\RetroBat\RetroBat.exe"});
            if(!File.Exists(Playnite))Playnite=Discover("Playnite",new string[]{@"C:\Playnite\Playnite.FullscreenApp.exe"});
            if(!File.Exists(LumoPlay))LumoPlay=Discover("lumoplay",new string[0]);
        }
        static string Discover(string term,string[] paths) {
            foreach(string p in paths)if(File.Exists(p))return p;
            var roots=new string[]{Environment.GetFolderPath(Environment.SpecialFolder.Programs),Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)};
            for(int i=0;i<roots.Length;i++) {
                try {
                    foreach(string p in Directory.GetFiles(roots[i],"*.lnk",i<2?SearchOption.AllDirectories:SearchOption.TopDirectoryOnly)) {
                        string name=Path.GetFileNameWithoutExtension(p);
                        if(name.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0 && name.IndexOf("uninstall",StringComparison.OrdinalIgnoreCase)<0 && name.IndexOf("update",StringComparison.OrdinalIgnoreCase)<0)return p;
                    }
                }catch{}
            }
            return "";
        }
        internal void Save() {
            File.WriteAllLines(Ini,new string[]{"retro="+RetroBat,"lumo="+LumoPlay,"playnite="+Playnite,"display="+Display,"controller="+(Controller?"1":"0"),"autoupdate="+(AutoUpdate?"1":"0")});
        }
        internal void SetStartup(bool enable) {
            if(enable) Shortcut(StartupLink,"Open McPlaytime when Windows signs in");
            else if(File.Exists(StartupLink))File.Delete(StartupLink);
        }
        internal void DesktopShortcut() {Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"McPlaytime Arcade.lnk"),"Open McPlaytime Arcade");}
        static void Shortcut(string p,string description){
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            Type type=Type.GetTypeFromProgID("WScript.Shell");
            if(type==null)throw new InvalidOperationException("Windows shortcut service not available.");
            object shell=Activator.CreateInstance(type),link=null;
            try{
                link=type.InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{p});
                Type t=link.GetType();
                t.InvokeMember("TargetPath",BindingFlags.SetProperty,null,link,new object[]{Application.ExecutablePath});
                t.InvokeMember("WorkingDirectory",BindingFlags.SetProperty,null,link,new object[]{Path.GetDirectoryName(Application.ExecutablePath)});
                t.InvokeMember("Description",BindingFlags.SetProperty,null,link,new object[]{description});
                // A versioned icon filename also refreshes Explorer's cached shortcut artwork on upgrade.
                string iconPath=Path.Combine(Path.GetDirectoryName(Application.ExecutablePath),"McPlaytime-arcade-v2.ico");
                t.InvokeMember("IconLocation",BindingFlags.SetProperty,null,link,new object[]{(File.Exists(iconPath)?iconPath:Application.ExecutablePath)+",0"});
                t.InvokeMember("Save",BindingFlags.InvokeMethod,null,link,null);
            }finally{
                if(link!=null&&Marshal.IsComObject(link))Marshal.FinalReleaseComObject(link);
                if(Marshal.IsComObject(shell))Marshal.FinalReleaseComObject(shell);
            }
        }
        internal Screen TargetScreen(){foreach(Screen s in Screen.AllScreens)if(s.DeviceName==Display)return s;return Screen.PrimaryScreen;}
    }
    // Updates contain only the local HTML interface, never arbitrary executables.
    // The public GitHub repository is the trust root; HTTPS and SHA-256 protect
    // transport/integrity, not against a compromised repository owner account.
    sealed class UpdateStore {
        internal const string HostVersion="1.0.6";
        internal const string BundledVersion="1.0.0";
        const string BaseUrl="https://raw.githubusercontent.com/scottmcshane-tech/McPlaytime-Arcade/main/";
        readonly string root=LocalSettings.Root,ui=LocalSettings.UiRoot;
        internal string Current{get;private set;}
        internal string Previous{get;private set;}
        internal string Blocked{get;private set;}
        string StateFile{get{return Path.Combine(root,"ui-state.json");}}
        internal class State {public string current{get;set;}public string previous{get;set;}public string blocked{get;set;}}
        internal class Manifest {public string version{get;set;}public string sha256{get;set;}public string minimumHost{get;set;}}
        readonly JavaScriptSerializer json=new JavaScriptSerializer();
        internal UpdateStore(){
            Current=BundledVersion;Previous="";Blocked="";
            try {
                var state=json.Deserialize<State>(File.ReadAllText(StateFile));
                if(state!=null){
                    if(Installed(state.current))Current=state.current;
                    if(Installed(state.previous)&&state.previous!=Current)Previous=state.previous;
                    if(ValidVersion(state.blocked))Blocked=state.blocked;
                }
            }catch{}
            if(!Installed(Current))throw new IOException("The bundled interface is missing. Run Install.cmd again.");
        }
        internal static bool ValidVersion(string v){
            Version parsed;
            return v!=null&&Regex.IsMatch(v,@"^[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}$")&&Version.TryParse(v,out parsed);
        }
        internal bool Installed(string v){return ValidVersion(v)&&File.Exists(Path.Combine(ui,v,"index.html"));}
        internal string Url(string v){return "https://mcplaytime.local/"+v+"/index.html";}
        void WriteState(string current,string previous,string blocked) {
            string temp=StateFile+".tmp";
            File.WriteAllText(temp,json.Serialize(new State{current=current,previous=previous,blocked=blocked}),new UTF8Encoding(false));
            if(File.Exists(StateFile))File.Replace(temp,StateFile,null);else File.Move(temp,StateFile);
            Current=current;Previous=previous;Blocked=blocked;
        }
        internal bool CanRollback{get{return Installed(Previous)||Current!=BundledVersion&&Installed(BundledVersion);}}
        internal bool Rollback(){
            string v=Installed(Previous)?Previous:BundledVersion;
            if(v==Current||!Installed(v))return false;
            string failed=Current;
            // Do not auto-reinstall the version the user rolled back from.
            WriteState(v,"",failed);return true;
        }
        static async Task<byte[]> ReadLimited(HttpClient client,string address,int max){
            using(var response=await client.GetAsync(address,HttpCompletionOption.ResponseHeadersRead)){
                response.EnsureSuccessStatusCode();
                long? length=response.Content.Headers.ContentLength;
                if(length.HasValue&&length.Value>max)throw new IOException("Update exceeds allowed size.");
                using(var stream=await response.Content.ReadAsStreamAsync())
                using(var output=new MemoryStream()){
                    byte[] buffer=new byte[8192];int count;
                    using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25))){
                        while((count=await stream.ReadAsync(buffer,0,buffer.Length,timeout.Token))>0){
                            if(output.Length+count>max)throw new IOException("Update exceeds allowed size.");
                            output.Write(buffer,0,count);
                        }
                    }
                    return output.ToArray();
                }
            }
        }
        static string Digest(byte[] data){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();}
        internal async Task<string> DownloadUpdate(bool manual){
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            using(var handler=new HttpClientHandler{AllowAutoRedirect=false})
            using(var client=new HttpClient(handler)){
                client.Timeout=TimeSpan.FromSeconds(30);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("McPlaytimeArcade/"+HostVersion);
                client.DefaultRequestHeaders.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue{NoCache=true,NoStore=true,MaxAge=TimeSpan.Zero};
                client.DefaultRequestHeaders.Pragma.ParseAdd("no-cache");
                byte[] raw=await HostUpdates.ReadManifest("release.json",manual);
                var m=json.Deserialize<Manifest>(Encoding.UTF8.GetString(raw).TrimStart('\uFEFF'));
                if(m==null||!ValidVersion(m.version)||!ValidVersion(m.minimumHost)||m.sha256==null||!Regex.IsMatch(m.sha256,@"^[a-fA-F0-9]{64}$"))throw new IOException("The update manifest is invalid.");
                if(new Version(m.minimumHost).CompareTo(new Version(HostVersion))>0)return "A new Windows launcher installer is required.";
                if(new Version(m.version).CompareTo(new Version(Current))<=0)return "Menu "+Current+" is up to date.";
                if(ValidVersion(Blocked)&&new Version(m.version).CompareTo(new Version(Blocked))<=0)return "That version was rolled back; waiting for a newer update.";
                byte[] data=await ReadLimited(client,BaseUrl+"releases/"+m.version+"/index.html?check="+Guid.NewGuid().ToString("N"),4*1024*1024);
                if(!String.Equals(Digest(data),m.sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("The update checksum did not match. Current version retained.");
                string folder=Path.Combine(ui,m.version);
                Directory.CreateDirectory(folder);
                string dest=Path.Combine(folder,"index.html"),temp=dest+".download";
                File.WriteAllBytes(temp,data);
                if(File.Exists(dest))File.Replace(temp,dest,null);else File.Move(temp,dest);
                WriteState(m.version,Current,"");
                return "Updated to "+m.version+" — ready to play.";
            }
        }
    }
    sealed class MenuForm:Form {
        readonly LocalSettings settings;
        readonly UpdateStore updates;
        readonly WebView2 view=new WebView2();
        readonly System.Windows.Forms.Timer poll=new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer watchdog=new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer auto=new System.Windows.Forms.Timer();
        NotifyIcon tray;
        bool coreReady=false,pageReady=false,configuring=false,checking=false,active=false,hotkey=false;
        bool xinputAvailable=true,winmmAvailable=true,armed=false;
        int lastPad;
        string status="",shownVersion="";
        readonly bool setup;
        Panel fallback;
        internal MenuForm(bool firstRun){
            setup=firstRun;settings=new LocalSettings();updates=new UpdateStore();
            Text="McPlaytime Arcade";BackColor=Color.FromArgb(9,16,29);FormBorderStyle=FormBorderStyle.None;
            StartPosition=FormStartPosition.Manual;Bounds=settings.TargetScreen().Bounds;
            ShowInTaskbar=true;Icon=Program.AppIcon;KeyPreview=true;
            view.Dock=DockStyle.Fill;
            Controls.Add(view);
            poll.Interval=85;poll.Tick+=Poll;poll.Start();
            watchdog.Interval=10000;watchdog.Tick+=delegate{watchdog.Stop();if(!pageReady)PageFailed("The interface did not finish loading.");};
            auto.Interval=60*60*1000;auto.Tick+=async delegate{
                if(settings.AutoUpdate&&!configuring&&!checking&&active&&WindowState!=FormWindowState.Minimized)await CheckUpdate(false);
            };auto.Start();
            Activated+=delegate{active=true;armed=false;Post("resume");};
            Deactivate+=delegate{active=false;armed=false;Post("pause");};
            Resize+=delegate{if(WindowState==FormWindowState.Minimized)Post("pause");};
            tray=new NotifyIcon{Icon=Program.AppIcon,Text="McPlaytime Arcade",Visible=true};
            var menu=new ContextMenuStrip();
            menu.Items.Add("Open menu",null,delegate{ShowMenu();});
            menu.Items.Add("Settings",null,delegate{ShowMenu();OpenSettings(false);});
            menu.Items.Add("Check for updates",null,async delegate{ShowMenu();await CheckUpdate(true);});
            menu.Items.Add("Exit",null,delegate{Close();});tray.ContextMenuStrip=menu;tray.DoubleClick+=delegate{ShowMenu();};
            Shown+=async delegate{await Init();};
        }
        protected override void OnHandleCreated(EventArgs e){
            base.OnHandleCreated(e);hotkey=Native.RegisterHotKey(Handle,77,0x0001|0x0002|0x4000,(uint)Keys.M);
        }
        protected override void OnHandleDestroyed(EventArgs e){
            if(hotkey)Native.UnregisterHotKey(Handle,77);base.OnHandleDestroyed(e);
        }
        protected override void WndProc(ref Message m){
            if((m.Msg==0x0312&&m.WParam.ToInt32()==77)||(uint)m.Msg==Native.ShowMessage){ShowMenu();return;}
            base.WndProc(ref m);
        }
        protected override void OnFormClosed(FormClosedEventArgs e){
            auto.Stop();poll.Stop();watchdog.Stop();auto.Dispose();poll.Dispose();watchdog.Dispose();
            tray.Visible=false;tray.Dispose();base.OnFormClosed(e);
        }
        async Task Init(){
            try{
                var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(LocalSettings.Root,"webview-profile"));
                await view.EnsureCoreWebView2Async(env);
                var web=view.CoreWebView2;
                web.SetVirtualHostNameToFolderMapping("mcplaytime.local",LocalSettings.UiRoot,CoreWebView2HostResourceAccessKind.DenyCors);
                web.Settings.AreDevToolsEnabled=false;web.Settings.AreDefaultContextMenusEnabled=false;
                web.Settings.AreBrowserAcceleratorKeysEnabled=false;web.Settings.IsStatusBarEnabled=false;
                web.Settings.AreHostObjectsAllowed=false;web.Settings.IsWebMessageEnabled=true;
                web.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){
                    if(!String.Equals(e.Uri,updates.Url(shownVersion),StringComparison.OrdinalIgnoreCase))e.Cancel=true;
                };
                web.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e){e.Handled=true;};
                web.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e){e.State=CoreWebView2PermissionState.Deny;};
                web.DownloadStarting+=delegate(object sender,CoreWebView2DownloadStartingEventArgs e){e.Cancel=true;};
                web.WebMessageReceived+=MessageReceived;
                web.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e){if(!e.IsSuccess&&e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)PageFailed("The menu could not load.");};
                coreReady=true;NavigateCurrent();
            }catch(Exception ex){
                Fallback("Microsoft Edge WebView2 Runtime is required. Install it from Microsoft and reopen McPlaytime.\r\n"+ex.Message);
            }
            if(setup){
                bool configured=File.Exists(settings.Ini);
                try{
                    if(!configured){settings.SetStartup(true);settings.Save();}
                    else if(settings.Startup)settings.SetStartup(true);
                    settings.DesktopShortcut();
                }
                catch(Exception ex){status="Startup shortcut could not be created: "+ex.Message;}
                if(!configured)OpenSettings(false);
            }
            if(settings.AutoUpdate&&coreReady)await CheckUpdate(false);
        }
        void NavigateCurrent(){
            if(!coreReady)return;
            pageReady=false;shownVersion=updates.Current;watchdog.Stop();watchdog.Start();
            view.CoreWebView2.Navigate(updates.Url(shownVersion));
        }
        void Post(string text){
            if(!coreReady||IsDisposed)return;
            try{view.CoreWebView2.PostWebMessageAsString(text);}catch{}
        }
        void SetStatus(string s){status=s;if(pageReady)Post("status:App "+UpdateStore.HostVersion+"  •  Menu "+updates.Current+"  •  "+s);}
        void MessageReceived(object sender,CoreWebView2WebMessageReceivedEventArgs e){
            if(!String.Equals(e.Source,updates.Url(shownVersion),StringComparison.OrdinalIgnoreCase))return;
            string cmd;
            try{cmd=e.TryGetWebMessageAsString();}catch{return;}
            if(cmd=="ready"){
                pageReady=true;watchdog.Stop();
                if(fallback!=null){Controls.Remove(fallback);fallback.Dispose();fallback=null;view.Show();}
                SetStatus(String.IsNullOrEmpty(status)?(hotkey?"Ready":"Use the taskbar or tray to return"):status);
                if(active&&WindowState!=FormWindowState.Minimized){view.Focus();Post("resume");}
                else Post("pause");
                return;
            }
            if(!pageReady||configuring||!active||WindowState==FormWindowState.Minimized)return;
            // Explicit allowlist: interface messages cannot run shells or arbitrary paths.
            if(cmd=="launch:0")Launch(0);else if(cmd=="launch:1")Launch(1);else if(cmd=="launch:2")Launch(2);else if(cmd=="launch:3")Launch(3);
            else if(cmd=="settings")OpenSettings(false);else if(cmd=="desktop")ToDesktop();
        }
        void PageFailed(string reason){
            if(IsDisposed)return;
            watchdog.Stop();pageReady=false;
            try{
                if(updates.CanRollback&&updates.Rollback()){
                    status=reason+" Restored "+updates.Current+".";NavigateCurrent();return;
                }
            }catch{}
            Fallback(reason+" Use the buttons below or reinstall the launcher.");
        }
        void Fallback(string message){
            if(fallback!=null){Controls.Remove(fallback);fallback.Dispose();}
            fallback=new Panel{Dock=DockStyle.Fill,BackColor=Color.FromArgb(16,28,48)};
            var title=new Label{Text="McPlaytime Arcade",Font=new Font("Segoe UI",32,FontStyle.Bold),ForeColor=Color.White,AutoSize=true,Location=new Point(35,32)};
            var sub=new Label{Text=message,ForeColor=Color.LightSteelBlue,Font=new Font("Segoe UI",12),MaximumSize=new Size(720,0),AutoSize=true,Location=new Point(40,105)};
            fallback.Controls.Add(title);fallback.Controls.Add(sub);
            string[] names={"STEAM","ARCADE","WALL PLAY","MODERN ARCADE","Settings","Desktop"};
            for(int i=0;i<6;i++){
                int n=i;
                var b=new Button{Text=names[i],Font=new Font("Segoe UI",15,FontStyle.Bold),Size=new Size(225,65),Location=new Point(40+(i%3)*245,230+(i/3)*85)};
                b.Click+=delegate{if(n<4)Launch(n);else if(n==4)OpenSettings(false);else ToDesktop();};fallback.Controls.Add(b);
            }
            view.Hide();Controls.Add(fallback);fallback.BringToFront();
        }
        void ShowMenu(){
            if(configuring)return;
            WindowState=FormWindowState.Normal;Bounds=settings.TargetScreen().Bounds;Show();BringToFront();
            TopMost=true;Activate();Native.SetForegroundWindow(Handle);TopMost=false;
            if(coreReady&&pageReady){view.Focus();Post("resume");}
            armed=false;
            if(coreReady&&shownVersion!=updates.Current)NavigateCurrent();
        }
        void ToDesktop(){Post("pause");WindowState=FormWindowState.Minimized;}
        void Launch(int n){
            if(configuring||WindowState==FormWindowState.Minimized)return;
            string p=n==1?settings.RetroBat:n==3?settings.Playnite:settings.LumoPlay;
            if(n!=0&&!File.Exists(p)){
                MessageBox.Show(this,"Configure "+(n==1?"RetroBat":n==3?"Playnite":"LUMOplay")+" in Settings first.","Application not configured",MessageBoxButtons.OK,MessageBoxIcon.Information);
                OpenSettings(false);return;
            }
            try{
                if(n==0){
                    string xoutput=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads","XOutput","XOutput.exe");
                    if(!File.Exists(xoutput))throw new FileNotFoundException("XOutput was not found. Expected: "+xoutput);
                    if(Process.GetProcessesByName("XOutput").Length==0)
                        Process.Start(new ProcessStartInfo(xoutput){WorkingDirectory=Path.GetDirectoryName(xoutput),UseShellExecute=true});
                }else if(n==1||n==3){
                    foreach(var process in Process.GetProcessesByName("XOutput")){
                        using(process){
                            if(!process.HasExited){
                                process.CloseMainWindow();
                                if(!process.WaitForExit(2500))
                                    throw new InvalidOperationException("Exit XOutput from its system tray, then select the arcade tile again.");
                            }
                        }
                    }
                }
                var psi=new ProcessStartInfo(n==0?"steam://open/bigpicture":p){UseShellExecute=true};
                if(n!=0)psi.WorkingDirectory=Path.GetDirectoryName(p);
                ToDesktop();Process.Start(psi);
            }catch(Exception ex){ShowMenu();MessageBox.Show(this,"Could not launch the application.\r\n"+ex.Message,"Launch failed",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        }
        async Task CheckUpdate(bool manual){
            if(checking){if(manual)MessageBox.Show(this,"An update check is already running.");return;}
            checking=true;
            SetStatus("Checking for updates...");
            string before=updates.Current,message="";
            try{
                try{
                    message=await updates.DownloadUpdate(manual);
                    SetStatus(message);
                    if(updates.Current!=before&&coreReady&&active&&!configuring&&WindowState!=FormWindowState.Minimized)NavigateCurrent();
                }catch(Exception ex){
                    message="Interface update unavailable — current menu retained. "+ex.Message;
                    SetStatus("Interface update unavailable — version retained.");
                }
                HostUpdates.Manifest host=null;
                try{host=await HostUpdates.Check(UpdateStore.HostVersion,manual);}
                catch(Exception ex){
                    if(manual&&!IsDisposed)MessageBox.Show(this,message+"\r\n\r\nWindows app update check unavailable: "+ex.Message,"McPlaytime updates",MessageBoxButtons.OK,MessageBoxIcon.Information);
                    return;
                }
                if(IsDisposed)return;
                if(host==null){
                    if(manual)MessageBox.Show(this,message+"\r\n\r\nWindows app "+UpdateStore.HostVersion+" is up to date.","McPlaytime updates",MessageBoxButtons.OK,MessageBoxIcon.Information);
                    return;
                }
                SetStatus("Windows app "+host.version+" is available — open Settings to update.");
                if(!manual)return;
                if(MessageBox.Show(this,"Windows app "+host.version+" is available. Your games and settings will be kept.\r\n\r\nDownload the verified installer from your McPlaytime GitHub repository and install it now? The installer is not digitally signed and will reopen McPlaytime when complete.","Update McPlaytime Windows app",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                configuring=true;Post("pause");SetStatus("Downloading Windows app "+host.version+"...");
                try{
                    string folder=await HostUpdates.Prepare(host,UpdateStore.HostVersion,LocalSettings.Root);
                    if(IsDisposed)return;
                    HostUpdates.LaunchInstaller(folder);
                    SetStatus("Installer started. McPlaytime will reopen after the upgrade.");
                }finally{configuring=false;armed=false;Post("resume");}
            }catch(Exception ex){
                SetStatus("Windows update not installed — current app retained.");
                if(manual&&!IsDisposed)MessageBox.Show(this,"Could not prepare the Windows update.\r\n"+ex.Message,"McPlaytime updates",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }finally{checking=false;}
        }
        void OpenSettings(bool unused){
            if(configuring||IsDisposed)return;
            configuring=true;Post("pause");armed=false;
            int action=0;
            try{
                using(var dialog=new SettingsDialog(settings,updates.Current,updates.CanRollback,checking)){
                    if(dialog.ShowDialog(this)==DialogResult.OK){action=dialog.Action;Bounds=settings.TargetScreen().Bounds;}
                }
            }finally{configuring=false;armed=false;Post("resume");}
            if(action==1){var task=CheckUpdate(true);}
            if(action==2){
                try{if(updates.Rollback()){SetStatus("Restored version "+updates.Current);NavigateCurrent();}}
                catch(Exception ex){MessageBox.Show(this,ex.Message,"Rollback failed");}
            }
            if(action!=2&&coreReady&&shownVersion!=updates.Current&&WindowState!=FormWindowState.Minimized)NavigateCurrent();
        }
        void Poll(object sender,EventArgs e){
            if(!settings.Controller||!active||configuring||!pageReady||WindowState==FormWindowState.Minimized){armed=false;lastPad=0;return;}
            int command=0;
            if(xinputAvailable)try{
                for(uint i=0;i<4;i++){
                    Native.XState s;if(Native.XInputGetState(i,out s)!=0)continue;
                    if((s.buttons&0x1000)!=0){command=3;break;}
                    if((s.buttons&0x0005)!=0||s.lx<-17000||s.ly>17000)command=-1;
                    else if((s.buttons&0x000a)!=0||s.lx>17000||s.ly<-17000)command=1;
                }
            }catch(DllNotFoundException){xinputAvailable=false;}catch(EntryPointNotFoundException){xinputAvailable=false;}
            if(command==0&&winmmAvailable)try{
                for(uint i=0;i<Math.Min(16u,Native.joyGetNumDevs());i++){
                    Native.JoyState s=new Native.JoyState();s.size=(uint)Marshal.SizeOf(typeof(Native.JoyState));s.flags=255;
                    if(Native.joyGetPosEx(i,ref s)!=0)continue;
                    if((s.buttons&1)!=0){command=3;break;}
                    if(s.x<12000||s.y<12000||s.pov==0||(s.pov>=22500&&s.pov<=31500))command=-1;
                    else if(s.x>53000||s.y>53000||(s.pov>=4500&&s.pov<=18000))command=1;
                }
            }catch(DllNotFoundException){winmmAvailable=false;}catch(EntryPointNotFoundException){winmmAvailable=false;}
            if(command==0)armed=true;
            if(armed&&command!=0&&lastPad==0)Post(command==3?"accept":command<0?"left":"right");
            lastPad=command;
        }
    }
    sealed class SettingsDialog:Form {
        readonly LocalSettings settings;
        readonly TextBox retro,lumo,playnite;
        readonly ComboBox display;
        readonly CheckBox startup,controller,update;
        readonly Screen[] screens;
        internal int Action{get;private set;}
        internal SettingsDialog(LocalSettings s,string version,bool rollback,bool checking){
            settings=s;Text="McPlaytime Arcade Settings";Icon=Program.AppIcon;Font=new Font("Segoe UI",10);StartPosition=FormStartPosition.CenterParent;
            FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;MinimizeBox=false;AutoScaleMode=AutoScaleMode.Dpi;ClientSize=new Size(720,512);
            Controls.Add(new Label{Text="McPlaytime Arcade",Font=new Font("Segoe UI",17,FontStyle.Bold),AutoSize=true,Location=new Point(22,14)});
            Controls.Add(new Label{Text="Windows app "+UpdateStore.HostVersion+"  •  Interface "+version+"  •  Steam Big Picture",AutoSize=true,Location=new Point(24,52)});
            retro=AddPath("ARCADE — RetroBat executable or shortcut",s.RetroBat,79);
            lumo=AddPath("WALL PLAY — LUMOplay executable or shortcut",s.LumoPlay,145);
            playnite=AddPath("MODERN ARCADE — Playnite fullscreen executable",s.Playnite,211);
            Controls.Add(new Label{Text="Menu display",AutoSize=true,Location=new Point(24,280)});
            screens=Screen.AllScreens;display=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Location=new Point(163,277),Width=526};
            display.Items.Add("Primary display (automatic)");foreach(Screen sc in screens)display.Items.Add(sc.DeviceName+"  "+sc.Bounds.Width+" × "+sc.Bounds.Height+(sc.Primary?" (primary)":""));
            display.SelectedIndex=0;for(int i=0;i<screens.Length;i++)if(screens[i].DeviceName==s.Display)display.SelectedIndex=i+1;Controls.Add(display);
            startup=new CheckBox{Text="Start McPlaytime when Windows signs in",AutoSize=true,Location=new Point(24,318),Checked=s.Startup};
            controller=new CheckBox{Text="Enable arcade controller navigation",AutoSize=true,Location=new Point(24,347),Checked=s.Controller};
            update=new CheckBox{Text="Automatically check for approved interface updates",AutoSize=true,Location=new Point(24,376),Checked=s.AutoUpdate};
            Controls.Add(startup);Controls.Add(controller);Controls.Add(update);
            var check=new Button{Text="Check for updates",Location=new Point(24,415),Size=new Size(182,34),Enabled=!checking};check.Click+=delegate{Save(1);};Controls.Add(check);
            var back=new Button{Text="Restore previous version",Location=new Point(220,415),Size=new Size(201,34),Enabled=rollback&&!checking};back.Click+=delegate{if(MessageBox.Show(this,"Restore the previous interface and skip the current update?","Restore previous version",MessageBoxButtons.YesNo)==DialogResult.Yes)Save(2);};Controls.Add(back);
            var cancel=new Button{Text="Cancel",Location=new Point(464,463),Size=new Size(105,34),DialogResult=DialogResult.Cancel};Controls.Add(cancel);
            var save=new Button{Text="Save",Location=new Point(582,463),Size=new Size(105,34)};save.Click+=delegate{Save(0);};Controls.Add(save);AcceptButton=save;CancelButton=cancel;
        }
        TextBox AddPath(string name,string value,int y){
            Controls.Add(new Label{Text=name,AutoSize=true,Location=new Point(24,y)});
            var box=new TextBox{Text=value,Location=new Point(24,y+23),Width=546};Controls.Add(box);
            var browse=new Button{Text="Browse...",Location=new Point(584,y+21),Size=new Size(105,28)};
            browse.Click+=delegate{using(var fd=new OpenFileDialog{Title="Choose application",Filter="Windows application or shortcut (*.exe;*.lnk)|*.exe;*.lnk",CheckFileExists=true,DereferenceLinks=false}){if(File.Exists(box.Text))fd.InitialDirectory=Path.GetDirectoryName(box.Text);else fd.InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);if(fd.ShowDialog(this)==DialogResult.OK)box.Text=fd.FileName;}};
            Controls.Add(browse);return box;
        }
        void Save(int action){
            string r=retro.Text.Trim().Trim('"'),l=lumo.Text.Trim().Trim('"');
            foreach(string p in new string[]{r,l,playnite.Text.Trim().Trim('"')})if(p!=""&&(!File.Exists(p)||!(p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||p.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)))){
                MessageBox.Show(this,"Choose an existing application or shortcut, or leave it blank until installed.","Check application path");return;
            }
            try{
                settings.SetStartup(startup.Checked);settings.RetroBat=r;settings.LumoPlay=l;settings.Playnite=playnite.Text.Trim().Trim('"');
                settings.Display=display.SelectedIndex>0?screens[display.SelectedIndex-1].DeviceName:"";
                settings.Controller=controller.Checked;settings.AutoUpdate=update.Checked;settings.Save();
                Action=action;DialogResult=DialogResult.OK;Close();
            }catch(Exception ex){MessageBox.Show(this,ex.Message,"Settings could not be saved");}
        }
    }
}

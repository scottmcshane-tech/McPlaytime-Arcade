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
        internal const string HostVersion="1.0.7";
        internal const string BundledVersion="1.0.0";
        // Approved menu built into the native host so a confirmed Windows update
        // can activate the four-tile interface even if the CDN is unavailable.
        internal const string IncludedMenuVersion="1.0.12";
        const string IncludedMenuSha="ce4a0d39faf7b457b5636ec6cc00fcec179608ef9d2a2085cef5faf7ca856e0c";
        const string IncludedMenuGzip=
            "H4sIAAAAAAACA71925LbuJLgu7+Cow73SCWSJgBeVZY9bnefce+WT3fbPj5zpqJigxeoxLZKkkmqSurqep3njX3YiN3X/Yh530+Z" +
            "L9nMBHjTpewzZ2a7wyUQBBKJRCKRmUiAz/8uW6XVbi2NeXWzePHkOf4Yi3h5PR3I5QAzZJy9eH4jq9hI53FRymo6+NOHP1jhQOcu" +
            "4xs5Hdzm8m69KqqBka6WlVxCqbs8q+bTTN7mqbTowcyXeZXHC6tM44WcMoRPMOZVtbbk501+Ox28VvWt9zLdFHm1s35eLfJ01wGc" +
            "yVm8WVRWWaTG3y9XS/n350aZFvlaZ22WZTyTVr5c5OpdtVvI46/ym2t6kcVVPDnHJpYy7UNeJb/uZyVxKS1ArsmYrYobK06rfLXU" +
            "edi1Kq8W8sXb9OdFvKvyG2m8KtI4k8+fqRdPnhNiL56c3SerrVXmv+XL60myKjJZWJDzYEyK1aq6T1eLVQEkm8sbOcni4tO5ZW0m" +
            "N/lyCFRMh0PmOLd3hmUwfjsfGc8M5rrOyLSZIzwBOeczoJs1i2/yxW4yeC+vV9L4048D81UBI2GW8bK0Slnks4cnySrb3d/ExXW+" +
            "nDjn6zjLECH/dn4OjVlzmV/Pqwm2Nj9P4vTTdbHaLLPJN47jnBOOk29m3iyczc43ABCALoBuE6TGQ7KpqtXyHjGZ5Ms5NFedw+iW" +
            "UGe9ymFYi4cnz86M9/kyk0ujKgA6NG0oWkwM8dRIFpBnrDZQVGebBn9qlMAbmXE3zytZZz8xDOMur+ZGbLC6Xg7lYhqdJF5mRr4s" +
            "80zaxoe5LKVBrFkagLRRzaVRc7KhOkzwlquK3sVFdbcqPhkwVlD91WIBHFMsZVEahbyJ86VRft7EBZSDRpBd8+VmtSkXOwBa5skC" +
            "6pw9e2KX1E1L4Xu/XpU5ojaZ5VuZnQNusgLy/2Zhqe2EO+eaDDCYur9Eck04S97CpCgVnfdgTyaJBNaU93rqTAaD86a5OAFgQM+m" +
            "RV2Ht83MYCyJNedxtrqbUEHDof8ZlHoEjVkBUuG+wzZhCFxTsxTxLRPGmXEbF0Pg5tGoy1E4N+PCui7iLAegQ8a9TF6b3/BZls5i" +
            "8xs3CYDLDC6emt/IyIsyabiYns0S4UnDdyHtM5lmjhFivgizYDbrNoGTTQJpnacGC5yn5/EyvyH+mCzlavkHRN5gYWlInOjQCeA7" +
            "YJoZii95nCLMWW+Nb2Q2S2az0Hl48g+f5I6IUBoNyHvnqQnT5+l9B5FmOAAV4T198E68xnoGoPqAYzyXi0WXuERPpDBIAe73yNon" +
            "edR9Z1Cexw7z9mHUSBQSZ9GtPF/dymK2AALM8wzY7TzLyzUIuclsIbfn+MfK8kKSPJyAaNjcLGvuIvhur8mapz0nZq4uZ+HYb0pV" +
            "nPNTnIKlYDlpOAXokq9hHseVAYQ0HBz8iIdiZn7DXJYJZogQ8pzQmbHMQJqOgJ5zWP+Kch2n8v707CApQcNw3krCp03Pk8Uq/XRs" +
            "MjQT2XmwcS0FCWVX+UKWpj0D6d4VAA156yqsHux6Hjcvzr9iRiuu6JNODQIDXtVUj1nCZzPhHKP73gw9PtNVn+57HBAv8uulBXPl" +
            "BiBJrHT+66as8tnOqvHW2V83lgIkvctxtmdunAjmmbBELGHECihoeN7TkflI7UDo2q6fgdxgyUHtBxCb18t7NcSq6yx0ep2/ibfW" +
            "IQto9vR6RWf5Aro2yYrVWsuJoZYPnKOQAKkZ6yZhui1v4/L+a5gLaE1805D6usizc/xjAaEhp5KWmmslcNJaxtXQNUFIAOZDx2Sz" +
            "AlC7jte6f+Fe73DRt6rV+tiM0y3fW6Di4LhNvgkcpKRe9Wn1PSIkUECpjjk9egmXHxVRzteIkUpuK4v4a7KQs6qniDCXCxH0JA0/" +
            "JmlcEDV+cFTS9IThgZiDZQDXJjWvO8uAo8TmEenKe3SmsffOif0UsSiJ2qNhs6A0NUpE1zqnboWe9VBcor5q5dl0wAZXnXGBFdDx" +
            "soe9MrxXxhPSS4L9MqJXJptF2WymG7OVJiczJbgms1W6KS2t0dx3qS2OUFs9K8CjPtE02XjQpxupuzf5doj6VHGdmD0QKAy6E7jm" +
            "zskcR+u+S8HJl9sWzl/Xtn+87XiGgrwjk7v87u6JYFCFb4DZkX3hp6CCzhEp3mHtHhbQKOihR5aNU/KJ8Ue5miZaOS/y5SdcpAD2" +
            "XyOWzrV9NMuhOQSt0DskySOK52nVzyHFjzmwSklczruSm4VPTy1KoKut7rFfsFL2NSB+OEeP5oVfrZyGXRzhNwR9Qx5Tmr5Cun39" +
            "wtmRgyoHer2IE7m4P8EFbn8x743asgLbpc5qEG/gZrJMyXZTavMRVbK2/xInhZXhYDkJ9laTuChWd0d0LT03VAO9SnqaHIrZ86Mz" +
            "vR2uL81oJvoz+ryjBIj+ut5bw7wjelW9lHidOUKLNKRS2R/WPXLuqxD49k615zsOGlRKV+xQNt5Uq/MvqV3tgn90ze2s+GJvjOYw" +
            "r+oppEc35omfOfuos76xgPOj8RXYvgeKThVXm/KAgcQxBgrSyIljaH4DcjWvdve99R0QcJ0jSqzw3Mz3ahgynnEyXA+W9z7ntPqJ" +
            "plBwcrj3Js/e8BxQJNyjpe6MWqLM5nFvIe30VDhu5KP2jxVgfE85CerhJ4Xk64VHbUZ4jXDkoJ72nTqek7IoSymTVFmt1iaLTTGM" +
            "1lvQYDVydt2DLjOi2ACFfHXdH8GEpy4/MoKe8KOQt+gEiE5vABm0qScnur48BzAma3pvYeceQI0crWhHRwWlwsyY88bbhRY8KOed" +
            "kUQUHuqS6/s9tm4EnkhFFp13wUQ9MMxDMOsihyJ9bvYi6cnGc+YkwN1hTZnW+4ZYKZh9cjStaDYMUEr8w40EhIfrQs7AoLUKmW1S" +
            "mVk3K70Q4ePoXinzHSWUFk3tsul4QjC3gdnaPz7yyohcXMNVgWugKo8+syLOq9G9cluik5Jh5xXgukNEVuXBaPoYYR8F9OiET4O5" +
            "0GJNAIUFJzCt1dZd70gyxuUaV7MCkZsweP2MC+9Bm1DHrSawkUhgEid0JC0LsTGiWs0BHLHdW8NhTdvnWRcrorKmkHTDniL10FGU" +
            "HtEwIlIwOotUrWxwDpOQVJ2GkkRwpQfohnjYzBvV5t5qzrjCEVfkrjh5qJcc6uVdAXTBP72Vg1PdZqWwkrjMSzUU+w0cLAJoED80" +
            "Yr6VxQwndrc60LAmmvChzsOT58+U4/z5M9qcePIcHdfwk+W3RrqIy3I66LlBB0Zc5LGl1N3poCo2cgCVoXi/EjEqbmugJ7cGhJyK" +
            "znylEtfZrctoYKD51H1W+x4DdMMPtBN5Ogg95wQaCrDeaZFF0wI9QYFer66XA6NYLeR0kN9ca4A03NPBwT4DOR4N4OPPG4kt6R4g" +
            "uvimQZRzp4Ooy50OVopKitCywC0Lxew1RjSd+ni8nq9W6HhZGvF6vchTkg5IQbUJ0K1p1JblwGgMUacP7ae1XBrvKxnf6HwQbmUp" +
            "s4Z+QPQGJkynfj9LrPgKd6V0X8NuVz2331UE1QeIk6uFqDMJs0EL/0I96xb8bgsRf3zQ6zafKdocJVKHNuwIbdRY7xNnFi/KL1In" +
            "pqr/ieRRDfwt9Om2hoJr8MK1UETBPIn1Zpqm4F9FSH6EkH+OFwsDp9C/i5Z3UPs/kZII/j+Wjj+iLoRblrfSQOj/PkKKI4R8uwJR" +
            "8Tcx5g1B+E8kp2rgP5agutuKLY1r3Po5SdNnWoy+eK4W2WYFoqe+0MfldfDi3/7lvxv/9i//w3hPEtP4dpmU63Pj//5rnfoBh9N4" +
            "ZrwiFj58/7oqFsbYeLWo4O9b452sNsWyt7bQAl2LNZVWK41+atYC+tvnCr2M69qyqkBDKL+rQOz/2//+XxqF9zq7IcNjMICkn0DD" +
            "UCD+5//RIL5XuS2EZ4pgSFFctI8t6tpIUWDrhxf765jS8+se10/EAcAr8aJhgDlX+FGJD7iPj4SZ8xfP190XYHRg/nq/k9oQUNgU" +
            "NAjURzUeRrUy2mW8082GXXT/VLTDiycD3LQuqyJPq8H5E7Dyysr4vMllNQUlPp2/JdV9cMogMLRFMBjZVFyWNYwleaymd6BFre7s" +
            "dF6sbuS33/Ye7TuZ4Fb5+ZPZZqlpiVbmthrm2ehewUmnGdi4N6Cz2tey+mEhMfnd7scMy2DWa11lwLPB6Dy1gXc+1C7xITcd+J/+" +
            "4jvUi1/Ha6AbqskDnfNfVvmyyVIUNdIH3Q9an6c1Xq06MDLVNG1ftWvhyERx2L6pJfvIVFKjfdOKqZGJGlX7hvSrUYc069ViN0zN" +
            "dVWaYEcvTBiz1Sdp3k0ZkMpOJJgaP8fVfDg6hyKgeRc/xOl8OLzcmrsrMx9NX+QvVXc/rIaQN5qk9g0ws35C6qQL0Lo0jHw2xFYQ" +
            "NP6+R215iqlzlTEcPUARhQMWUilVTKU1cf9MovHuvC4CFR/aTmEJ3SmyYv8ju9NFiYCfxqhFSG/6AU4Axiy2ZrH7ErlTu67UVkGu" +
            "ewuv7Z9/POP/36iZ5kW6aHA/xHuvc/tFunRAi1SXuzPneyXLo1SoyT8uYADgGeYDPd4BDPo7Bjh7LyBre/Cizt7LVEBU5n8iq5an" +
            "qIvWtCbJlps7rji2rAXV9RTQKmRcyQuyvv+xNr6bCtpF2eFmeCZevrbBJH6NL9/D4jTMnw11yYVcXldzi42wMfRhK+l03UVrsbpr" +
            "RpSqHWL0jra2exixmsJ7bTsaxn4+MwfoDaP/SM62tL7WT++QZ7YWDD/8K844/uvy1BrHKzWzIxOK8F1Pl/LOwFHl3w+zrxjY9b97" +
            "2qxxZFWr6CeY3j8xXk0uBw5jzBmYA/jLWO+X7T13f6/MJ8ZrXVvnOs5X/KryWPt7qM1Otn3qF8tj7R907eNtN1AP8lXbP3ZqOw5T" +
            "mH3ht619QbW/rr+Hbb/F2pB5lNbQlvp1jvxi7T/qtut+69pOv3YNzen8Yu2fHh3v479OQ/OfHx2xUzTHX6z97qtq17R2OuWw9vtH" +
            "eK3ukaP7W/+23PLh3zHe6hdr/7k7Yge/zDk6W5oR+4sasT2aOuzr2h4YA+y5zv3S36snDx3tCZUqkgJDTJkgtbUopWe7XIPhMByA" +
            "GqsU2uEwNtM5SOZ4jPLhMp1fXTpXWhyPGWiTIJPPyo5wS/LqJl6DeCP4KFtrPY22FUb3IPSHWqWdG6sZYdRK6roVELvN6lCs7sxf" +
            "AYdL27YhfdW+WedbqVaOexCA9DSdonNnhM91i12xqfJ6gnqcn5Xj8szmHiy4v6q0a5Zjm9Of0cMJsdvWVvW6VR5gjdqOp8PrLrWQ" +
            "UB1Kof1PdjNo8Ipac7CYF2g1t0p/xxAwyympUrhn45s8cp/tDSbT2issuoQbKl/CcUzXJzWQek4L2bRpqMn/brEppsF5f/SGUNs6" +
            "4JjRM24OXd8KzkpMlrAgzvgsmM0GuDQGLOLJYNQH7Dw8MZ49M15vymp1g8ZNJpelzEwVnywz41qCHYTGl7EA2xajgMkvnaEZl65W" +
            "RZaDHSVVMDJGD5MbEx2yn2yC/H0R3y2NuKS1tTQK+As2fDWPl0Ym13KJfnYDaB7TModRyxXYIgAfxwHgYZj135fGz6/tdnzIxPkz" +
            "tI3NDEewNO4PStdpeZr0db3rxW49L6eXTwzjcvCWe4b7JvyFG67BDeZ8ZAGkuTBC+PMGHliET/jX+yg4PgrXYAH8fcM/uuwNi37h" +
            "geEyA/4K8ZF7+AjvuQN/3zD2C8OEgX+9j0zQIzMYtMXecO+fByYPUJYgKg5gwoOPjEO7tofAI/iBR6dXjGEx/yNjtvcm+shC+OHQ" +
            "sA8PQuCDT3hhHb+pQ5WcCwG/0C63+QUgKKAlx/YuQpuynX823jJue9DVNyy8YJ4NWAqbAyTBukhGFwzIAyCg428ENcdDoBxmCwAH" +
            "Hf5I8KCif/XEuGppD8auZ3tmtYJxn6qRaERcubkxr0GGwO/4+hJadEZjqHA21OUa5bMBV26nzGbA+7upHYXI6/GtJOWf9pZwK2yo" +
            "Jg+2d1ZucaIwmhR4XGNYbqEqgeuIFphG7iyCabQ3WQff+F4Sd/NpTrlQvZWlFH5m3l2hRFVo13Jv2FUmodDIHGCEzypTboIW4Tvs" +
            "NPT9AdEqJEzVAvv05OHJ3kw4byVXzy9tDl69e/3q+x9QDqjwuUGvbOt5NQd/fnVxYfx88eovWFjF0fULd/2K5uDtT9//8O6PRgtf" +
            "hdWhY0CPCG4YnXSRdDeVjjhLnoDQURDeS5lNWRQErLNm0pt38TJb3YAYaMsNSRznN5vFsMk0me+7HvdGY1jOReS4nIvRixcvnNpk" +
            "aUo+c0GER37AI/+h24n3VVyU01dFEe/sWQFN3iv+w93iB3P432i5G4I0ipfXCznpIXfW2Nrmeh6Xe29NvZdqi2jcr2YHPkyzcg1o" +
            "TWxHePuvQaqbtIVo+87eO2YLnFZLOcmfhrD4Oi8H38g4weUAcoTOCURKOfDOAy6fDZ7gCqm7nUm5PtlrHnjQa+rydq+zuC1o7vYy" +
            "Q8/RqB52I/TMeAGEmdh8vxu2xwmjZtAzWFHeNFwzrLryn7LQYkME5lNsMt1O7wAIJHbTOegPAU3u/oJwZ85xzj9D1zIePjKSxUZa" +
            "t/kK2S/LYUlaptKYx79Jsz52U97gMlUY6S5eWqCaGbfxMi/nuJpRuB6sflj5pIWbbgEhkyN+mAi4gxgcmLqDb1gsmBcFaNLuvcXx" +
            "hfeS+57nR0feB5zWfSfhXnTkPRnMwvEZS1Av6Mu8nsncoVEr2IAqBQq1hklQroGtn8SLVziWUyxg07Ce96VpNpNamvb9MyCyhlQJ" +
            "hDD+7NQPMk3fW9W4TY7h085V5AwcVHowMBoORgy1ldWmuouLzEB+Vueh+oN3bpSrGRjeIEBLY55n6tAUhgbAsGpm+zxVuNJ0Hldn" +
            "ClWcqKOnzMymtsO88eezzzAPXW5Wcb7QSmK8HdqO45mZBb/MpzI2Ez4yeQ38dqsKp6tStUIiZXQGnOz7qiklMszbnSpZgu7ZLTnH" +
            "SdUt2QKfb6fpdny7PcvM+W6a7sa3O0hWdS6ialb1C3zCqqC1z7fPrdD5/ff59sXdmBI7nbF7MYeMkT4NJtumkIKtbszMz2eROWTW" +
            "ZxARfKSmfEsVx8TiZ0PQ98fNwJ/ZgnUpgz6uU36sagt4m/MtdItqYNn9CUWAUSqOB+QmOixj+0G3VHi8FGvLKOx6rF9zfdffgzB6" +
            "3p6h3e0nMEHkHdsCIOBHHZnU37oKPOuet85BVbdjY9UoH516VN203T2s/ONzD2CTPtLtNkOdBCbcO8QcrYgc9PvbPNuArNwZCQY0" +
            "X+MekVFtEphZN1CsUqp+bMCALqzFakWHIvHA7KIO67D1aoSV/lGp6vfKM/PWNULnY/CLa6B6Hl4I0EXdX4QwXFDKfUhfeJD9i8/h" +
            "PfwJPsJgmr5vXl66pu9emZc+V79CgEFwdVX7yd76DKCBkh4C6BANAfHR9zANujpAdN74DAB5BMjlAMDjZqh/HAUH/S9vPcQvfON6" +
            "v/gOAII/AEm4+OQCXLA0wjeehuTBD6LiKUgRKvhXtQcLIX30w188QiEgFHhTkWMNN2jaRk/hWyCJc8HRNEEDBPRwyPhFRNgf0OKD" +
            "Cx8LgH7vGR574zFNGMZML8D2PfULlAkV0L9ogl9wgCCQyh4YDKDwiwugbWi8Jbq3JGYCljdFE84VJF+D+qDxewM4YLWwU4up7isq" +
            "YB1P1UEv4FvA/o0XNHUMzHAgp67c1HJxVGHRrynyA40qx+ofiXYGUNR133hcV/XINqoHwVNYuFED4N3p4eQ0nAENZ/DGA+xcSCj6" +
            "NtB7YxuYgVBgv9dgwWj6BZnOgD9gNHrqyUEuxg7+cwOHuM131K9gCj90JKk5oqfMzzFZ6zhP1njk4X4eL1YTVP5FFgPD0SykZz+B" +
            "xd+cryp6mnkzeJLZtYTHMGXCTQdmlt9M0BRwpAgHD4A0akcNSMdJZuhhqEH6TkbPCiQs9Ck+aZBO4CWhqEE6oQjciEBerxZZB8s4" +
            "4WEXy4wHvINllMkGZJS4M+bWIN2UJ4wNHg4o8h2s0q0VopYPbYgMByrgAXc/VeGLvPpiWdBIW9VjU8xA6UDt47LTXgfcFZgnqpCt" +
            "QjEwIO28ztIRGS7YERprPH0/7YA6MI1M0DmnLfwjplPHnUeIIUisdUUbEX/THnTHV1bjuFrUu3FgANseKeWt8d23mtH52WT+NJsB" +
            "Mn+Z8r4RLVAf7e0WjpnSZiNyxuJZ15BDCtScfZ/WAWznAJhZ75XpzSDaE4R/l6Cd8izMyGXmRT73M0xxj8fCxVSYRCLKBlcjRCFk" +
            "KfcBBd/D5VBvFV9eAlA0WxDwmY3zFKCrjDFlXGFdxjwGsJl9pC6IclV3zOramDXWWVg/ZWmQxp6nW9/zC7TDg0vs60W+1h1fK8Fg" +
            "3u0NUOts2Kq90YMRS/aH7J+mzI4OSO0d+kL0Tq2FyitXP+YdqMXcpZ8ARC90SDggDDh5KiNH4oy2Q2WUPDK0/3RisDtNwkJKP9QW" +
            "C1XLHtA9rHnAuiPzxsHBh0GJODr9v4n8WMSSBj8DzAQM+ajLRlAFVGwXAPlQJg4TlsQ9vnxkVJR+9gH0GQwt6A8KqE8/ouszLw0V" +
            "A4imRyFnKohUnd6DX3ISm0ahNC2tVqFINI31fFXCv4JgYQj7kiKf0YuQbhZgJEHzMv5k4CUOaNzmgBXdE6EukpDLBh5UJiDr+a7M" +
            "U9DI8JCEoY9qzoF3jHgBoDLU7SRun+Zan6tWhDapcXZfEnQ0Yt1vG8X+Hsv1Xu2rmTYP+1zGg/426tjrbqQe1nf36jO+Vx9m5QGE" +
            "PTbs673Hd3H73cTROYDaqQbsJE5UpeF4vK4bnKLuqnqcGl5v/lvoVrC0VG1baG1XH6cSGKz7o0kr8+CgqUfkksxoCnQmgJli/Mf0" +
            "8krPhFdpBbYDaf5o3y+z0lgDy2e0PYUMC/xK5xvUbSRxWSHTwlsUBZpRgf9w6atZkNJtd4XNTQ/nqirTjrHXzemtXCq/13M8bI0S" +
            "kl51GQnAd8sjUeixQxWD+rwXQDSavmhFN63cfemN9Q56tYeT74ROdgSnA4xqUEeYB7SqAwBf7FBHvIG+0RNwfSZQugP6r4d38Ae3" +
            "JNH/bqK7+66u9QeMF6ldfEp5wsKP7Yi2liLti7KrM4Bb7x1Q5e7OAfrpttMhblCr8xmjZ7zvws8BMDnwcaMT61/ZoAsWuSyHI3Iy" +
            "1a5+M85u0Veo+Phq2kfE7MWPkHW+Rq8CWeG9yBITn77/6S3MuiLfDi8RffgfSEPMQVWPTiEg1jAf1RPJxi3D4WVsJshQoEjESIjd" +
            "ODkrayjb8VTjDK+QQGTXd7eNN/kie6tGqrfXhsOunKbfNbMQFi1YudJPQLwFLktlJeXCNi5Wd7J4Rsdba125uU1IH6wzCdLdHE9M" +
            "4MyuYKEp8huY0xS0qda7c3pFqja0pC6maXx4ibyVuNjocCMO1l/kgunp0aYHD6NQoJtTvw7BwoyYyV3ysQowUmYiGLQbSfoahOkl" +
            "WmsRaGHM4XUiBJHh1Cnm+pQUgckizAVDTSXAAGZuqBIeaH0N7EyugYl1C3qM9KSHMfJhgJi4QlR0RCWVr7UVxwRwoK0z0ldcaMET" +
            "pHcEoIwGWn9KMJQCVVQQTAEIplrN1AAvW9xabNse9PoVhibzVL9dtOgFJAOuEywymY8KaYuc6yF2jkDsBAfNibQp0Og4I/2IMNIK" +
            "NGCaYogF66nABF3h4bImGQKiXkC6rx8GTpC5HnaLd7qlKdoiEyJCEREqjhMvkVqrZ75S7ARPwKRV2njAyaxwZ57vc42eD8YGoMdb" +
            "tkDeA56ANZAFiilYnQK0Pb9OgRaoaAqvQ0wGdYIj5blKYH9a9BF2h5CEfMgQeZ5xX/ga0Zh7A2V8xJxMEid1ZixsKJow0KK5IkxH" +
            "8er6+8jo/FsDcPEJFie9cfIHqGYkxaacw7RX7jvoCsxvXJhBxdwZTWhDacIMqGRxky9R+0ypCAbg56neNSlxE8/z8OAoEh0W62yK" +
            "O0335f7u3ldt7O3t6WnZjg3loMrlzyNoKR+PR/eYtdtNWTDGJnEjy3fN7RaM9SYD2NeExWPKvCaLOeet+QaU2qHNth1DKUxfmarc" +
            "C9t7CcYly3zpONFgUgcrMjQg3QYaxqi0MkxwMwAZJgTJMFfGOPiNDAvA/AgCUygZFmRsNmNp+9pzcXYCE3mO2vdNhODO4EAta2ce" +
            "WGTk9EP2Dhv2VqmAHINkerpZJGc+TT+2X1/xdsPtnRlAIHBeIIzEAdVNoGywo/62EnEjrbUoeT1XyQFHpSAHBEydVSfBgMSXUaQT" +
            "mMMCobMwdTU68FNovn1Ngf7AYvnC0NfmAROoy2lI7aQDk2rXb4Unf37FDaIS71zCRUdfjQd8212OO2v54K3wDCacj757EfgGj94I" +
            "GP3G06QddTZ66UwBNuklOgmVFIbOchS8PKQErQinW+EhAocRcy4YCC7Ddz9Cs4ctofOubimIVAuB46hE5PsqgSAQjS80GhgwBhcB" +
            "9NAP3/DAOdkxjmsOR35EbuJuSKnHoYfCIbjQJw/65IXY2MkOYQuwFOoWIpTBdQtkUtcbEXSPJRrQKpxpAlZ2cY0WNiitnWinNF6X" +
            "St0oNwndZUlwyhzGnvYrapt4sUNvA538Mhao54C0kwUyREe7Hbx9jSEVH358+8PAFOh9cEKcPcjDZgSDkYPwfc5fHiHe5Eh3R62L" +
            "Q/i0npiw0Jq4gPPuUsxoCaH1D1UCFmkHhV44tFerWeucrFlRmyktQMCwIKBF36UUTV83dVIuvHr69vpax4Iw1zXR44MGJeDl2hGF" +
            "C+z1Bz2/9eZ7UVmZTFdK2VvSRtCqymewYJS7Gz0wOEmh76vrZf5bDIojzsR6i/6xaRhww/feMCYuIteIGKTCiwBYSrgXYWQAj73x" +
            "w0PmQuxMF1nLVS58FCiO9wXOBWg+thaFyLgOtReFODExCAxahEzVJshH55FWYcx0u1BDtC234nJLopKHKqoN5DusCrjtAf+4czU6" +
            "jeNgvB0PDFDt3gzGwy2snaPjaAhiiIcnfTtgLx7jj3K17Edi4Omgg8A7NLFQc1VLEFb88Sa+lsOuz3y/HPDFP4KxhWZB7bCGObbe" +
            "LMD6MJYrGns64wncgoZnQgGFhUH3kACnfN7kBbnu7QPHRyTGthOcNfvnFcXMoGZzgNoF2LF9zI7vfKrwxwQXcxXtNTH+gHGNr+5k" +
            "ievMHwopjcAWNjON16+N7/5iuLZjtzXBrImxo5nEiC4c24/x4lbaxvfq2gLyroHIqVZGnkGn8tlOXdq6XoMBRF1fowPP7h4Og1H7" +
            "NO0Nvgc8yT0/RW4MLFAqbW6AULbgn+1SCiaKHRqOxZ3I9q3At4XFRWSBNLHdRYSBgCKyRepDccFtZgiY3oaHj35Yp6AENxwjYHZk" +
            "QSHXCBybW4GwvUXo2p7lw2PqYW2guwFAQ8t1oDKlIigG7XsMmnc5PeKfgFIlJQ2VHxiYtYC+AHQP2ww9O0gt5kEVbNqBIsJ2LRdB" +
            "MmjvAmM5fZu9ZiFGNDrYacY9GzfguOfZPm6XRhwIEBpIKsYiQ5Pst7fMxyYF9EAsELZnAUg/xVpAR/jjQWe4A5V5gGT1MOVDt4jK" +
            "XgB9w2J+ZHFs1wPEmDAQVygvDJshEcR7zoCADkLlDpDXQVphS5GFNQBgAAluCaC2ZfsLwbBvImURYo3tIiEEkpPjHw+IYIU2Bq4i" +
            "SRi9tzxCk/32VoiAaAO1Y5/buF0Of4Ck8D9eG+Mixvv5FuX/doMD6ESx6wMw+uNQLQcHxzcOsnG4/N/aCMHbeL0qjkWYhd2wOuXT" +
            "mwzzM9sHLhQiCsPAw1ib7WQIuYGAtMOgS6NndaQZKOnwBsyBp8I16yA6N4LMpwEGzzmRjsaDQraIosg3FzEFzPGXbGKxw8AzmqXD" +
            "ylSHynuhZ/jmQOK5KC4C5yC6ql6jmxJ6jQ447TexxMUgTVyXE+6JGNbo/XisDuTaWoAcxkNUeNHMncVSci5bewBdBmhRsADtgZBl" +
            "eCmqP9BC9iOOglHkpQQRtFjRzdSg8+Il0rQRAN3PZ6D8JHKeo0m3H+tdy8PXqxu6yEn+tJZ0Mc1yOihTEHtLDGWhsW5MzzWYdHj1" +
            "NNpdIGynw7Wthnlcna3bYKpyjZsMUx6NodAZqKiEyjTg9CzC8xoGWGqOM17bOIhnVAgetmeq/riR81grhDd16Jbtjs6GzCFoLBiZ" +
            "uykPmUWwudMAL6ZrFRMztENVFKwfHcM0VPzw0ub+xOZs1K4pdeQMVBg1oE5GBeLAFsCYglijUDUOgwKL6yQecgbauwv6uueZgzHh" +
            "MR6MBkfr2EJXYmCDcTDqQPWDSkOqdWYH0eh0VT+s6zI0C0PgoaBTVzBd9zC6kGrhFhkYosh8Tt3EYxuPxarCp4aAnWFiHCat3wZr" +
            "2wGNgx3WWqtxOoTRKszOmb/+zpzxMOr4BJB5SKmywFy9GvVdBUI5CvoMR+w29N0xyRolUqaAbwAZsLLRe43d8QOpMJED5aP5DWyH" +
            "15tCZVvCb5mWoI7OOLnezO1YeHvv8BgLB2Xdw7eEEo6Xw0ZN0z3gqojn7EMBGqMbwDG3FpWABllYQwTpYjG3GcTufoPmSRd40iWe" +
            "BEnrjQa9TSTGgSJib+8tONhtjp1M4g3jg34o28PJXbijMme1KVJpoRY4UBIOVCiYdOilXiw2N3RuJVP6cVeoqWv0MXhts7xZZfks" +
            "Rz92vpivNqQUd7aASeAK+Oe4KLM5z1xy0gVJ5pM7uXa7noyEANE+Ozg/oGUJC8duVzflownrBTLUzUfY+syfxRR2v0cibLydY1DF" +
            "AiUGZm2IVet0Z0rBC8o4uV45pgfG3KVamVzlPXW9LEzIooyjOHPa1WrY6J8HXic1JJIuT5LGDIZjYdyBklsa8801jYSypnHXlNwv" +
            "eD/9PKfzQurt9aq/tfw1609/Ngc0m/XyKHD+At9yLxx3yG774xzDVXFKaDnoowmAvqYAmBx0kMFjO52oNahrYo6qDeqYxt+mN/CA" +
            "c0ERK4K7wlfbAT6Tgj+uNzS7AZCP0W6O+hW0J4AJF3+v1OZCItzBkUqqjPoNMQOgc5cqcYdH6LDpVjpsAxNh3XxdlSUg5ILBye6j" +
            "U6NDANfzHF9FX0gOmuFBt+vykTPqMYHFgAuY8v62XkycVwE6EvMzn2EbhFOcRVy6ot6uqIHspiwS57vnPGDnu/GUhS0gB/3q1K9d" +
            "BwJPNYSO2hZGgCJuVAW+KzPXCztaG5EFhDDXXlzXC0irU34tNFJxT/xXFR6ibuoDA5FiMGK69chEM3mzVttvaQwGMqANut6Hj3Yr" +
            "UWuJFATSPymRonFPHp25EyZaV5QLiPrkgmAiopie2JWelMeEUl1FmDwyBawaTAiT1b4rnY3eXp+rsBwuXLVnA2MdUArvB3R5HZZz" +
            "fKMDJyU01Gumt3PRlwcuV8u7dq1MyVQ4CxjYD7Dm7qaCj9HUEAy0kaE3zp+6I9BPOaok3egysC7odA1I/wn69p6Kl4NvUglrWjyg" +
            "AMY0C0HvfmikAF2lML3EV0Ea0xrie3RGgoY8Y8oWCF1Ig3Q9xLvVSmrUQwbSLOgPGAqyCLrBoAPdfFBRUFHxR2dBvbJ3eEJhd5lf" +
            "9UcxoqLNxIZ+gxlL0WoeJN06pSPYGJBvHFESU+hPxI1oRtFxVpNlteWsprKlAF6ZDSajHpqaqeoLQSwMvPNM0GFMphbGmTqPpnU2" +
            "vMBzMYWR7fp9QPaPUIFyz9seEVrMaZBWSUgQhLGSjDAhZ4Grwdej8iug8+tzfv5rZ1Mp8qwhtCSQ1tH4V1CyRk99PupsHemdI/gZ" +
            "93pLWsQD6T91A5+ggU/P/fNPdQPbqe+NP5157rjnzXLHn0ZnPgy51x9xzPa6XQ1N3bYVUn+b53GoHL6wwM9IwsqAjjzSocku03Mi" +
            "huRI64eueBQOSEfmC5SObiscYU7uKCQ60NIx9SUAxs1LOzjco8KtGpkvlE8YVbZY62szDDoDuTeb4T1RWhKCdEtA8bDrGZbQFUnH" +
            "T42QuGdKm3IxEAgrHhzDShL86pMrBscKIJ/FPEtnM8fpr3cs0ltpJILUL8g03fE2pTZ6nAALX5nYQn9jTS+b+OsTtSI/9lOglRjV" +
            "jI9rnG/StpiJGmGWggShPe0gDhOM+mZt2Sg0cTPGDE30FYB4jVw26IwooSJMgYbjN1Gip1DntY8ufWAwU4V91bvAoHTXdxfOQOei" +
            "mC06ViUzfIC1yA2tfJnOLTpGjvE8MGhgWsCbFdhd6vpiFY/0pHPXEXfQZgWDDP8hTk7oJCwL0z1yo8lDu2c87KZAVcMUEpo2ODFK" +
            "QaeUIqe0DsEi5X8JMDCddkPcPnzcA4kIVuDXKR8h0M6/UKkmHEIXN7EwmuoYEgGgPVYHbAihdl/cEFa1WOsFnSANMLYd8v77TSoC" +
            "RqI9Voa6qquiiYPIjeOgTwscQlWHI14q5dW1lfdA1eZx4ifRHiUxLNehXoEFr1IE0VVxHyGlSAK6ifDZoLMnxUIwUllEG12BYjAH" +
            "WIzWtSiJYNnu8yIqOAKtTKEk9iz1vLRmqT/T8bsYlHlQb4hT1GZsHfmqPpdWf6JMfZSMNm+LHOd/06EAJx6pnmgkqxTtc9P5H9yQ" +
            "pNH0uE4I9a4ZS3wGxZ/qwJBeoqqE4QSkdrtCR+FAynNTNajST5jMDmNvRN1q21bTfAclakip1ug+4epYikoI9e6qZiNiKOnFke9g" +
            "e6InPFDkRJ7aPVdsINBEVykvpJcISWaBkwiMHRGd6YxnuOiiBjy9VUrc/pwZv652GLnxyRiDabw11B1+5blxk2eZ2qlJP4EttmgE" +
            "cKku0AYl5347AaV6N2FBiEucOoQShHLwYMIrBowA70JHv/NTXBTUO+6y3jvUo/xEvSP9rAMzdOUsSQcPVxSOqNpuI15KdTMJLtmt" +
            "iCltXOZLGxZ6kI2CRBtIBJ+HHeUh204766jSm4LRGYZ5NvRuAAF9KT3OtvhoMWVISFcGMxfpXHtSarHaL81Mz0Y4eAcXmnZcouDA" +
            "qPheBdZUEMhqSiDP8Jj/Ua3Eb7WS7RTrc2c8/PWpGJ3Bmj9FOEKpCrPFCir++kzUaiEdAu28qs4C0Jqe+qDr/kpnSjpKI2G9d4fJ" +
            "gwLSv+MN6cxxh7juJ9g6AYZ22YF3xG4wUAsid113bXDIegKCYSi+A+oyJ29EGqRCKlmzX5qbAZDKI3KBYh7QEtYWQvmGjMZtn04K" +
            "tIvcvr0UBjI+aS85E69lCxS9jprPAaVoGc+kN4v0nN3vLe0oYnAlHjA3DaA8jFqedrxR/QtV0NeFHmqMhC6qFd63N49xb5QiVBqP" +
            "BN32kN8kgFVsJuYdM++4ugkIfS1oRmhOTy6dKyuGP2a2gweGD6CRY/gTscF8t15VQ+C+bDf6/XdmLrdTK9s9w8Cn5W6abTHVFXwI" +
            "arzcnkGLCGi83EESCJLU+dxM6nyu860236rz4zpfwbEUnCvqA44RsCn1pCH9X9fwFdFBHT956JPtZ1Jt6rM0q7LjysFjtVPMogO2" +
            "pvr2ispQaaBbvFQZmPr9dzyMLNcqB1OQ08QZpotVNa/9HRasoiA8aIm0gI0uqQVaVSMeql0i5nLy9tQAYKWsyhaACxVRhVCnXHgk" +
            "hIrLhKmCUUL1Et0DUX7Kl30UuKNQcCmiMgzTkA7s+MJLfQLnxq4LQuqqP0HJNkQL3Ffxnynz47j1cOBrjuurotN40ASpfXGXAAnZ" +
            "IvxpKeXF9BIE4RjpaVp4LjZeflqoXF/nwuqKJd9NQcGyVJZwdEHM9K26HEDuTJZLC/seqNoXpm8HFNNClG5wd7OunkwlcQKpBPAc" +
            "1iD/ViDQNdYBr6AqdKkYisY+cE9507o4dVB6dwIl4eyj9K5G6d2XUXqnCfM4SiCoLlZ3FphfM7rzHiysTyB19HUZ+vgSXsNN7txM" +
            "4rUCZVc9U/3GiQ2sippQkwFrqeX3MpgDI7afw7oZFqh4WjvijloMQP/EADVtXPbbfbff7rv9dt8dtPtuv913X9NuK5IaVP0+6uNI" +
            "g/D9MIkiWr36td7t1Xp3ohaNyntYKRYZDQVYxeWKNGQdnd8sKLM4KfIU9Ldyk2Sb+pRZqW3sfImR+BYFZXWHzCKphCuaBUYUJFFt" +
            "tTgzLdI2YcKZFqmyIDiAtoxSruJXNZeQmPUvvaHQQyxMOQA/JKsFQZIpQs1glm76yiRBqQRZ65tt6KUR49R01CAGTYUqDyD7aLDV" +
            "7JyQ/sy8Ds0VCEIo1BAIQLea79fHFTtNA7eQ/o5dDUJqDllKWU0ZKoHc1QpdUwtwDEhVh4JKWwzSKE1cHh82EKFMx5A0+iVDzhWJ" +
            "GzdxuTD8H7ThVC6kvJXABJv1mr4rcFNqTigkPah4bDrDsVSX2xhzPG8FA36p16xZRUueTY7kzl1/UL/Vp3UQb6nZzpSLZHVnIqir" +
            "KRQ8p/Du+aqopk0ZYF+81mRMRekBozXql6z7ktHLK1IEO3KqaY0gk1rnguameKMeo6jWh/sVobzC0bXR3+GbuOy1lcRgT0evsTRr" +
            "jKgSLYKJ7x420RIACqLJDtzVbyN2OgbG7XaKZXGKNy3d7lQeq/MOlbDbLZRCJez0/rpt2whlf489ruIlH97uzNvtaKyjFZ7xxjq3" +
            "OBDTQmdqoI+6RkkYh6BV1+iHjXAjAyEHc4B9+63WhDbpfHTf2RAhxzD8aK8ii1lEp1O6c0CXEiiP+6UoNt4wjmze19i6iC3DoFoT" +
            "o12I0HV0KXD36kaH7MJChd9yAr1OYjhpXDRLF34FxjTwRqfmZJF2KkLhnk/KQY2ImyHaCI6tB5VEvyvahUZdKTx4a4UGxksZvwB6" +
            "kBK+YXH89YxfAvylGwGhRGRcRPjrqHyMAsMfblzgaxYYF5avEv88aE4wo6xB7xP9MjozAjaOwK0mUg45d/RGSSs+cCuf7rwgOS5I" +
            "PHNMIfHdOoGlhNMRdejx2I/7J1CeLq0u/UA8tKcyTvzUCQJtup7YJsUZ8wEjsavuVdFmRRfSt1r2bBEXcmp7Y9vr7Y3b/nh7Zjvu" +
            "yIQBq2KMvvBDymLtThuBPUN7DkCDmtk97zWX26NXuzURaJfbcXMlU15f5/ZMNFPGH53hFQINUqfKdA92QaMKFfR6U8IP6/XnZNTA" +
            "gWHtjYkqZ97BvpCOVjl22Y+ihR1EimDjvL2h7pk4ljemQT+4tL4f32GHXu/W+sOAjd7B196VDGe2G5rLDZihihJefbfDXilYx6lA" +
            "qjyWIHKQRfB22bRYleVAR+f0L1Tgaj8D00xtOCB3YfB6W3Bcv6yvXOC9gn2o6oIGcqXqNAuOQlXXNrB6x0tV6kJ92J8GP96s4+Zu" +
            "eywH8ucavy2DPcPbdPXjc+f33+v0iykbqeNODUfHU2bVrzumlunycZ19xvRUcNXC1SN12BZzmRqYOv7BpdOVOvAMb0HACDB045zF" +
            "Yx3x0oXktpB4Z4iJuciNO4zPWOSMYL14XxX58hqaGNnrOMOL26ohNwcYI69jvPocztz25BbdfDbtMi1zAR0zw7ijBoMhdzH+U+BZ" +
            "rhEe7urMa313WmbudtPOVK6ze/d0tAe99qsPAyADG+E+3j4I/UqNf58AIKK/SACsjU7Dh/0AE/yuUz/+Hhnpb4sqYQ5LBVc7FTxx" +
            "hTpqyFzuPR5VQgc5Uvxeegr8iJdG0PFVdbmEEaerDR36QwSVDhobiCXeB5xRMFDWWXDVbX72I7Eqjik8ysDfKx0XoG7AOazUlFXe" +
            "b0cHd/QIYMJIUP8BinaSOCzmmV5Aj4SyaLCYUHA1NVrIVNakAhq4T2G9yl0ZwEqkgPeZ22t5ewtSPj8LunIFmBrWN7q+bAtzMbK2" +
            "uOFLJAhFkmV0DrRrPAISVq+ayjhaFc0glN+d3tY7Bge9PEJHKGC24UkCrJJEEzLl6b4mcgD6is7hhnGUoV3FDgkT9QN2XAdo00Cx" +
            "OJLK85vAnZCnfiZYehC4w1lEgTsOBe74pwN3gCgso+NT+4E7HOOtXZ92flI3DXjniDkeR+S+GVK09SyIZzPt2IIZ8nMTsZNTBI++" +
            "7boO16k6B8zANFtIPCUP6qfxmmYKHqWl790WMV2hfCONP/14JJjHj6Q3E3vOaebVuj2IdRGYguFhPBUsEbiZL/3HA3aEjqTxWS9g" +
            "R6iAHSTKpVKCXXXcjAtfb3g6PG7v0flSwE7bTC9gR5+gxztgQWNTagxoZ///VLeafYrVHQadrO6e+/gX+LG/z8J4d6PFdTHkIxzj" +
            "lflPOd6Qi+FE4Rgez3gTdKK7pT5/4o/0ovuNFyUy485MK0QP+9OBi66gcIOxPg4hHAz9gPUenl02eso8t69N2YFeCm26JSFxgV08" +
            "9GCqW+E/oOunjS3704/1NqtpZHl8vcKQTQnP1zuazLU0r51I9ZKLx8HpRORx6dbsj2BwMJ5eUOdPPfUUKbeWK1IvE7y2PdrjiY5D" +
            "5Tx1w6BPD74SZYnAm6iVU+ihI2881lzyR1cgBAJ/1Tb6zMedub49KnikCuJGbJPwvcMq/UbUEWRMREw1U/fmVDuhLorwO6nAPdbU" +
            "niKkQtfqPXUXyYfYmj7tqufPOxt3wVh0jScAN3qJQm4WSYkBar4fhnFQ64R6dwMs+eklw71kdKdVZKpNLzn0KgQjUse8PxU2aufL" +
            "ChTYY1ZaULuvG1MvBAEJMJH94jSmuwIrs9bk9wsTFugRUQkgEA/Q9RID5uFjFbnj0nFYLiiWKfa/0A4lqCGVwpYo1CVKM7RkT1cV" +
            "zFdBKrhp6HmpnHmPFceLNvDQsqDYz0Tg+PZKg76v6fnCDqNRzz44JAcAYbMZ7nnWtSys9cxm7EzfUqfGMycYUxq2F3hD8bffUvo5" +
            "t53gnPw4VGKvwSN0oQDFOITVVR0gsBAatKha64SB0Vrr0ForHgkDSxy8htyJ8GK7o2FgeFEZ+aJBOVmp49x4aFLFgaUYRESOm9hQ" +
            "F9VDFqFvpDp8rAkR05dNfDE2TC1qLBKnYsOiSAYgaKLTsWG0SeyI/dgwV92MSqudjhGj2070QqpT9I4zukb1C7FhSoz5PAjCGcWG" +
            "tY2BGkJweP0b6otL8KS8crR5WcBD3M+ppUhAM9NzMdZLNEFNKpdzjGuiCxNTGUkKVfVnYRglKvpFuG5KbvGg45/jdDMDTg4VeMZ9" +
            "EbpxL7IMQTMKYAscmcxk/yXGrdQ78lxHpbWeerzPgK6aiChBCwf3kkB0XeJ/jJVZgh/UhsEo4Uma6ANM5/XmCOhvVjUHy+x6bhtq" +
            "z7e5r6iU65guEd93D+KteaCJaa5Cd/k/TRkL9wIyRygFTWpt2s5Rb3QWatHQbDETBDqodU+3+CNJvcCPas/rBCe7DPAqVFQKJ5YN" +
            "Qg53LifQTP9QczgynxBGE9yXCPRuigXKqUWrrQXCzaJ7fMi3P7mkvRcV3YaePBWd6I8JbdxNRn4hoTPBT4Y+1LdoIc3u/mnKQ9Ff" +
            "YTACysQvayqB89z2+UtKgZjgE5XHbOcls7QMgWwQISKcOKYaDi2ppvCillTM5i+bNnr1vLBW4EaTdkudkAMB8Kq4meoOUlCbO3bP" +
            "EDf0WPKxR2maF+OI0pZgZwoJcoWOA5XLuM69utofOUWG3tB50nO8WWfoIpGEGFBLQ2c7IrRs5tTt0CjuUZCNzCMj6Or9Igt0lO4I" +
            "djr7oPn+3SZJKLRysTDw4BleoIX3boNlAVIxLtTVCgleDYmv6PiAEvNQZr1eIGej96kewd9/V2PCUdSTz414YL6dqv6POzhccvw6" +
            "FV43D0TZf8GuLFHbTOoOcqaimDIeJqInHdRrj6JSZRhLFXQHK56Ig73QqPkWViIBxS1GBwR9FcTjpOrsxINclLLtDy1abSc20x5D" +
            "hedKtRYOGw+bRdCCx9HZBgPqmd/kQ2/gEfIt4R0eA90oP2InkNs7//TCOf9kWUp//9y9D39jfUKnNkzfz8cb/2x+Pt7656Otf+7Q" +
            "5/MW6qJPaTwELW3oWZ9Go/pkKW5TYXivYHjQE+9IGPr4ng56qjCujkORqSDgLIlc3x/sOWw9WwXhp46f6rGaZaG6N6QtaGHg2o7+" +
            "NjHFoeSD2j8K7PsTMDYdErvpfYO6WK1uJr0Tfet4uSriG7rDRZ11oful0I9kFPCnFwuFFpf6qPXR01mqrb/xVHcMGjNF6QgH9FC3" +
            "ideJvupUNwa2ofYqUNMIMhcPbXfugBLMQUeDes046Js+V1/zOHbUTZuIsCrh0aauN0mdbahDQeM4yGYek+TweOg50kAP0r6RNnXC" +
            "C4Sxyq07MYIuq2Cl2Jmx7KjHKzo4iQUGqoWLpqeba7Mip/HwuJnvxZnn7Xt41N0oDkYj+6D7hyb3w6vTbh4/9kTMRaLBdGMGMWxa" +
            "KFXdU98ZjQbNvuL1go6I1gflizgvm0vQyjmAMZRy2eqkFPau2bPr3HQD08W11gf1SFm0TCc8V905SGHBvgojRMUt1ClON18hN3C6" +
            "+x7PaatL8EN0UqmELu6pq5Ea5w0od3iBkEO3IWKMOuhu6sQRWDIeJzcO3iXKtGoH6RivLeN9f+ge7j5eHOh126MZgHc4oZof+GTs" +
            "7UfYP9pjvEvM015elydqLrkz6c3iBpLWNH0XI8o4Krdg9EV1X1W2EGikhXR0MBbSi7RvG4rSPAUz14tVX5MAdFCHWKsHP3BNOkPA" +
            "aXYST0Q1rShmue3b466uwDcxHhQjwB2n7+o6FC2qsKB71kj3BhEdCPKtuj5etqjuf2Sp6+wJl71mDnYK3a58CEJ0GYVi9BQPc+/0" +
            "OTgRjJ7iLcPHPUhAVnXQLYkyOUvpi1IcZro6DtS4TBlKK/owUcwCMPSE+JKw0jMeN2yinv/bcVp5gOHLbsMcnp9JCbaIGoIDf5nf" +
            "gv9tOsyf+Xi5gMC7RM71iU4A+tvZb2dex+EOBCRDFWivDdUkAlsbG7HD8W+HrXj9Vs5sLugSg5DuLIFusa7HUdgc3wYjaJaR3y4K" +
            "AAcYr7upgERw3jtqd0eblHfNKS16tu4INfIa4hUmuIxGbsZwLAJXnSfUQRT1MUEkX0/NBN2BheqMYH/jnDwtYZABFFrl+yf/PHV6" +
            "L2yOyVlAprHfO+Y3brLGdUGKhIplqE46emGWHJMJ6ixgVAPrmVQRrA3NWUMVUy0jxXan7znEu9JIoOB5VVUpmynnE1f7l/XBk65i" +
            "QQ73Fe5npZ/0By/vVs1RiNKsj0GoQyh4QTDKf9zBU+dWuoIeb21TwhEvbVMpv3YZCoHuP6QUZlECc/Aew87i6nm0xNKpIrCjhZvp" +
            "C0ITdYZJMDHzPCXFPOGn6KI5OBri6ZPOvqtPS4nmFljheY3rMXOJpDV1Tp5z3G5p7vx6hges6CZN1omqpz3TMV0G56lI4JAFXQN+" +
            "qw8/4rYqnr7EQxD65HTig+KOHo1W/NRFuOmbv77E5ZtYHJg9S8JUsZTET5rMlGlw7MxsF7kxR085eecJcO8cRP4M8x1AHGNg1ewK" +
            "6MQiSbo0zPRnViXj3Kv1ps7RPOZFJo0r+TZIAVQflOCRm+ARk2OhG01nYUjwrIlj0kkw8n+kYP5oNm/ZquGXhoUwdVI5wOPt3O3r" +
            "bPi9JxT7l3SCP9Mbv5GDd4uqz17gZQC1rnXyaos0DKKTByO8SdiRrHjSDN026A9Ta7/j1ymYofiSmDAI6eTpwfUtrQOIVD1yVuAB" +
            "NX15QeBFUZLW2uHDk70PCMJq2Fxhp9Pqlif8HhkYiSpLX+HQy6Ndd11FGxHNe/XlSqm+2jB1TLqODlIWMz/JXbKKiwyrTKk4BjnF" +
            "C51exxtQH/XDIgZLBT9Mp57rK7NSqF5O8Tby5jM1nzey2L2nBlfFK0BsYONHOwejKxObXsS70x/h1AXaK7mW8Y3EA+nvP/zw6m33" +
            "86Hdr4P2P/151X40skyLfK2Pew3UJVHf5dfGzzkGBEi6oa40dni27OfXavdykSdFXOxsgPoOL+L8Lq50MbpkFb9+gFc/KpOvU/ji" +
            "T29/wuOmXZj4DYpCMRq5ZbAcumaWedVru29HaqDoE5nB+qluDLGxV42tmM5XKxAVy9F9M67D5ZiGQt8nP3rafTpXD02cLD6qQFlM" +
            "2dSri7ys7Gp1DSbEcFCDHZhNA9NpPiI4+MWeV1VV5LDISPy6ax5b64KuHe0XfzlAlxwIJWIYUL5G3Q+PzFd3PxfyNpd3Q7rU1FQf" +
            "+T7JGXg71er6AxYdjGwsTF8ZWlZTqn7+pYpQYb8epM8VvyOi55r3OuSIM6ivr4UHljzZhIp3+q5aQgszKFQOu12lq6rfYjvD0f1h" +
            "I4VEH1i3nc4cVCN3WZP16gj4Ui5BYN5k9D1z0A/QcaB+bPQpv4WRwesjsUSnlprOyEJQq5nbdeRWw2DnLcz7VgIQuajdgcqcDMZQ" +
            "Fj/llN/I1aYa4vWqexIDPQPOSHm7uqNPM/xyeWV2pys8jwfq8zOy8ynuP+dLEOAlXjJpqi/T3IFepDujv08Dqg68ptt8MFBh0KdV" +
            "hddzAgE7xFIdqV/R6bs9FAfv65cgd3I6h4Bt9bABkTPLr1Gq0JzuoKA+OG622z2m0sU2qhZqcgsJmbRnvalWN3j/uLFZZ6DrlX38" +
            "gUSfcCvnEH395ij23+t35uBDj5qKbBIEUL7Mb/LfMCo/RrcvumGXq+IGSFn3EVaCPirL+Da/xtjtTC6qeHTfW0uIQTQT1bw7VgVP" +
            "c/TjQgrm4g+3MONwzuBW/3BAH0iFpQz/DOhC3/t6bcvPD5e2By2+TgJaSNAfNCD8yKiGhYKvXTNPQwFrOf2kquvJlY9OFqZOq8Ka" +
            "TFAY/eNfJWNWS2ps2kqW07Kp5ut+zTr3EbGpmKZfTWd20DzsGlAeOGY5MKWiI0kzYlhpwzsMj/2hTOO1HPz+O2SlVbH4r3L37bfS" +
            "jheVTkE5WIvoYx2vYyDOCGvdDEajexBqBX6bvPpezuLNokJ9ryNfHxSZHqC1y8Er/NjUhZxVqDdg+k/rOvUO9ybqh+8R3Ss7h05u" +
            "oIcKz+NtNVzf9KVt5Pff+5nQ2kuLTdio8fA37//AB0fBt/LpsM4PxOffftuSnjQLPWgv7Sq+/iOI0r+Dot/96cOHn/54vAnNm/X8" +
            "O9aQGp2jtRsB9IDM2lkcnugl55AfbtQCBPyA+Tid1dcQy+upDjGlFzZ9eB7XG3wDaOAe02DUENxiWrS1JWiDqVPksARucq2hyH6n" +
            "98uRpgs91hovia+95ethv3FZwjC0ddRyva8lnxJ2HWA2LQYlriswW6u42pQT4PTTE5qK7OkyBAemqBwGJEbUokBfRENdWrX314Ec" +
            "fAc8XOIN12odMf7vvxolfuuCXBB67SgHyr6gMqtNCfYFKDbVH/BTBSAtHfX4c4yGR5lfL1E/mNZf04CJm34CzVxd5ud0NdwYFiQc" +
            "0uUKP0WHfLa6sxrIL6auU9+NlVXtZ53xLvsak5dUpX4aPQNcnAmYSA2m8Pq8xZWecIeGJtWP2ZTEFs7feiF4MXVe6uSku7q8rEd3" +
            "Qh9xAlz/7vMml9W33/4dwYBfxSKQaEZgnmeZRP1d02Q8zapzRQ88QwlPZ8MGFXWDl5jQrqIqww7LsJdsQmf3VQl+WIK/xAMdEwqI" +
            "2TM9azw6Fmg/SxmiDYZmF7meXdog2C3COmZqg1+DqjhEVQCqvMVU27RN+S5sAbKIqK4kUEt2LRdWBfL7P8Igr+OsVN4hUIaBC9u7" +
            "66/XuEFztAJ+VwuhX6/br4rD8/Xa1k42oMZLWxtAwJQAWZzT3vVDvxhz23K//959wfdexFuJUJ9btt8+M3oeIXyLNfKrC8Y7BV8c" +
            "h/+iD/6Fhs4Qb0h8+209dXGI71Um0fu4NG3EMFkadV14eHiCd9/LsnpFkxqmN025oZ7joy+9P3/y/JmyDF48f4axMvAzr24WL578" +
            "P7aTrvVQtwAA";
        internal string IncludedMenuError{get;private set;}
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
            try { ActivateIncludedMenu(); }
            catch(Exception ex) { IncludedMenuError="Included menu could not be activated: "+ex.Message; }
        }
        private void ActivateIncludedMenu(){
            if(new Version(Current)>=new Version(IncludedMenuVersion))return;
            if(ValidVersion(Blocked)&&new Version(Blocked)>=new Version(IncludedMenuVersion))return;
            byte[] data;
            using(var input=new MemoryStream(Convert.FromBase64String(IncludedMenuGzip)))
            using(var gzip=new System.IO.Compression.GZipStream(input,System.IO.Compression.CompressionMode.Decompress))
            using(var output=new MemoryStream()){
                gzip.CopyTo(output);data=output.ToArray();
            }
            if(data.Length>4*1024*1024||!String.Equals(Digest(data),IncludedMenuSha,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Included menu checksum mismatch.");
            string folder=Path.Combine(ui,IncludedMenuVersion);
            Directory.CreateDirectory(folder);
            string dest=Path.Combine(folder,"index.html"),temp=dest+"."+Guid.NewGuid().ToString("N")+".download";
            try {
                File.WriteAllBytes(temp,data);
                if(File.Exists(dest))File.Replace(temp,dest,null);else File.Move(temp,dest);
                WriteState(IncludedMenuVersion,Current,"");
            } finally { if(File.Exists(temp))File.Delete(temp); }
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
            if(!String.IsNullOrEmpty(updates.IncludedMenuError))status=updates.IncludedMenuError;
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

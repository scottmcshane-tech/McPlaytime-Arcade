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
    // Shared four-direction input reader for the launcher and native settings.
    sealed class PadReader {
        bool xinputAvailable=true,winmmAvailable=true,armed=false;
        int last;
        internal void Reset(){armed=false;last=0;}
        internal int Next(){
            int command=Read();
            if(command==0)armed=true;
            int result=armed&&command!=0&&last==0?command:0;
            last=command;return result;
        }
        static int Axes(int x,int y,int threshold){
            if(Math.Abs(x)>=Math.Abs(y)&&Math.Abs(x)>threshold)return x<0?-1:1;
            if(Math.Abs(y)>threshold)return y<0?-2:2;
            return 0;
        }
        int Read(){
            int command=0;
            if(xinputAvailable)try{
                for(uint i=0;i<4;i++){
                    Native.XState s;if(Native.XInputGetState(i,out s)!=0)continue;
                    if((s.buttons&0x1000)!=0)return 3;
                    if((s.buttons&0x2000)!=0)return 4;
                    if((s.buttons&0x0004)!=0)command=-1;
                    else if((s.buttons&0x0008)!=0)command=1;
                    else if((s.buttons&0x0001)!=0)command=-2;
                    else if((s.buttons&0x0002)!=0)command=2;
                    else {int direction=Axes(s.lx,-(int)s.ly,17000);if(direction!=0)command=direction;}
                }
            }catch(DllNotFoundException){xinputAvailable=false;}catch(EntryPointNotFoundException){xinputAvailable=false;}
            if(command==0&&winmmAvailable)try{
                for(uint i=0;i<Math.Min(16u,Native.joyGetNumDevs());i++){
                    Native.JoyState s=new Native.JoyState();s.size=(uint)Marshal.SizeOf(typeof(Native.JoyState));s.flags=255;
                    if(Native.joyGetPosEx(i,ref s)!=0)continue;
                    if((s.buttons&1)!=0)return 3;
                    if((s.buttons&2)!=0)return 4;
                    if(s.pov<36000){
                        uint sector=((s.pov+4500)/9000)%4;
                        command=sector==0?-2:sector==1?1:sector==2?2:-1;
                    }else{
                        int direction=Axes((int)s.x-32767,(int)s.y-32767,20500);
                        if(direction!=0)command=direction;
                    }
                }
            }catch(DllNotFoundException){winmmAvailable=false;}catch(EntryPointNotFoundException){winmmAvailable=false;}
            return command;
        }
        internal static string Message(int command){
            return command==-1?"left":command==1?"right":command==-2?"up":command==2?"down":command==3?"accept":"back";
        }
    }
    sealed class LocalSettings {
        internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"McPlaytimeArcade");
        internal static readonly string UiRoot=Path.Combine(Root,"ui");
        internal string RetroBat="",LumoPlay="",Playnite="",Display="",XOutput=DefaultXOutput();
        static string DefaultXOutput(){
            string p=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads","XOutput","XOutput.exe");
            return File.Exists(p)?p:"";
        }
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
                    else if(k=="xoutput")XOutput=v;else if(k=="controller")Controller=v!="0";else if(k=="autoupdate")AutoUpdate=v!="0";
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
            File.WriteAllLines(Ini,new string[]{"retro="+RetroBat,"lumo="+LumoPlay,"playnite="+Playnite,"xoutput="+XOutput,"display="+Display,"controller="+(Controller?"1":"0"),"autoupdate="+(AutoUpdate?"1":"0")});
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
        internal const string HostVersion="1.0.11";
        internal const string BundledVersion="1.0.0";
        // Approved menu built into the native host so a confirmed Windows update
        // can activate the four-tile interface even if the CDN is unavailable.
        internal const string IncludedMenuVersion="1.0.13";
        const string IncludedMenuSha="e6d745436810c5e92f5d6df017ff5e716c804dec3867d8f490b8aacaaf69c717";
        const string IncludedMenuGzip=
            "H4sIAAAAAAACA71925LbOJbgu7+CowrXSCmSJgBelZY9LldVu3bTXVW22909GRkbFEmlaCslmaScysrK133e2IeN2H3dj9j3/ZT5" +
            "kj0X8CYp0+7ume1qp0AQOAAODs4NB+DTf0rXSXWzyYxFdbV89ugp/hjLeHU5HWSrAWZkcfrs6VVWxUayiIsyq6aDP7370QoHOncV" +
            "X2XTwec8u96si2pgJOtVla2g1HWeVotpmn3Ok8yiBzNf5VUeL60yiZfZVCB8grGoqo2Vfdrmn6eDl1zfepsl2yKvbqxf1ss8uekA" +
            "TrN5vF1WVlkkxj+v1qvsn0+NMinyjc7arsp4nln5apnzu+pmmR1/lV9d0os0ruLJKTaxypI+5PXsw37WLC4zCzrXZMzXxZUVJ1W+" +
            "Xuk8HFqVV8vs2evkl2V8U+VXmfGiSOI0e/qEXzx6Sh179ujkdrbeWWX+W766nMzWRZoVFuTcGZNiva5uk/VyXQDKFtlVNknj4uOp" +
            "ZW0nV/lqCFhMhkPhOJ+vDcsQ8vNiZDwxhOs6I9MWjvIU5JzOAW/WPL7KlzeTwdvscp0Zf/ppYL4oYCbMMl6VVpkV+fzu0Wyd3txe" +
            "xcVlvpo4p5s4TbFD/ufFKTRmLbL8clFNsLXF6SxOPl4W6+0qnXzjOM4p9XHyzdybh/P56RYAAtAl4G2C2LibbatqvbrFnkzy1QKa" +
            "q05hdkuos1nnMK3F3aMnJ8bbfJVmK6MqADo0bTAuJoZ6bMyWkGest1BUZ5uGfGyUQBupcb3Iq6zOfmQYxnVeLYzYEHW9HMrFNDuz" +
            "eJUa+arM08w23i2yMjOINEsDOm1Ui8yoKdngARO81bqid3FRXa+LjwbMFVR/sVwCxRSrrCiNIruK85VRftrGBZSDRpBc89V2vS2X" +
            "NwC0zGdLqHPy5JFd0jAt7u/tZl3m2LXJPN9l6Sn0LasA/b9ZWGo3kc6pRgNMph4voVwjzso+w6IoGc97sCeTWQakmd3qpTMZDE6b" +
            "5uIZAAN8Ni3qOrJtZg5zSaS5iNP19YQKGg79J6DUA92YF8AVbjtkE4ZANTVJEd0KZZwYn+NiCNQ8GnUpCtdmXFiXRZzmAHQopJdm" +
            "l+Y3cp4m89j8xp0FQGWGVI/Nb7LIi9LMcDE9n8+Ulxm+C2lfZEnqGCHmqzAN5vNuE7jYMkCt89gQgfP4NF7lV0Qfk1W2Xv2InTdE" +
            "WBoZLnQYBNAdEM0c2Vd2HCPC2eyMb7J0PpvPQ+fu0b98zG4ICaXRgLx1HpuwfB7fdjrSTAd0RXmP77x7XmM9A7p6h3O8yJbLLnIJ" +
            "n4hh4ALS76G1j/Ko+86gPE8c5u3DqDtRZLiKPmen689ZMV8CAhZ5CuR2mublBpjcZL7Mdqf4x0rzIiN+OAHWsL1a1dRF8N1ekzVN" +
            "e04sXF3OwrnfllxcyvsoBUuBOGkoBfCSb2Adx5UBiDQcnPxIhmpufiNckSphqBDynNCZi9RAnI4AnwuQf0W5iZPs9v7VQVyCpuG0" +
            "5YSPm5HPluvk47HF0Cxk585GWQocyq7yZVaa9hy4e5cBNOitq4h6sut13Lw4/YoVzVTRRx1PggBa1ViPxUzO58o5hve9FXp8pfOY" +
            "bnsUEC/zy5UFa+UKIGVY6fTDtqzy+Y1V91tnf91cKuD0rsTVnrrxTAnPBBGxghkroKDheY9H5gO1A6Vru34KfEPMDmrfAdu8XN3y" +
            "FPPQRej0Bn8V76xDEtDk6fWKzvMlDG2SFuuN5hNDzR+kRCYBXDPWTcJyW32Oy9uvIS7ANdFNg+rLIk9P8Y8FiIacKrN4rZVASZss" +
            "roauCUwCej50TDEvoGuX8UaPL9wbHQp9q1pvjq043fKtBSoOztvkm8BBTGqpT9L3CJNABsUDc3r4Uq48yqKcr2EjVbarLKKvyTKb" +
            "Vz1FRLhSqaDHaeQxTuMCq/GDo5ymxwwP2ByIAZRNvK47YsBhtnmEu8oenmnuvVMiP0YWJVF7NGwRlKbuEuG1zqlboWc9Feeor1p5" +
            "Oh2IwUVnXkACOl56t1dG9sp4KvNmwX4Z1SuTzqN0PteN2azJZSkzrsl8nWxLS2s0t11sqyPY5mcGPOojTaNNBn28kbp7le+GqE8V" +
            "lzOzBwKZQXcB19Q5WeBs3XYxOPly28r529r2j7cdz5GRd3hyl97dPRYMqvAVEDuSL/wUVNA5wsU7pN3rBTQKeugRsXEffxLyQaqm" +
            "hVYuinz1EYUUwP5b2NKpto/mOTSHoLl7hyh5QPG8X/VzSPETDkipDMV5l3OL8PF9Qgl0tfUtjgskZV8Dkodr9Ghe+NXKadjtI/yG" +
            "oG9kx5Smr+BuXy84O3yQc2DUy3iWLW/voQK3L8x7s7aqwHaps5qON3DTrEzIdmO1+YgqWdt/MycByXAgToI9aRIXxfr6iK6l1wY3" +
            "0Kukl8khmz09utLb6frSihaqv6JPO0qA6sv1ngzzjuhVtSjxOmuEhDSkkqw/rXvo3Fch8O01t+c7DhpUrCt2MBtvq/Xpl9SuVuAf" +
            "lbkdia/25mgB66peQnp2YznzU2e/66JvLOD6aHwFtu+BolPF1bY8ICB1jICCJHLiGJrfAl/Nq5vbnnyHDrjOESVWeW7qezWMLJ5L" +
            "MlwPxHufclr9RGMouHe69xbP3vQcYCTcw6UeDIsos3ncE6SdkSrHjXzU/rECzO99ToJ6+kkh+XrmUZsRXsMcJainfaeO5yQiShPK" +
            "JFVWq7Wz5bYYRpsdaLC6c3Y9gi4xItsAhXx92Z/BmUxceWQGPeVHoWy7E2B3ehMooE29ONH15TnQY7Km9wS79ABq5GhFOzrKKLln" +
            "xkI23i604EE578wkduGuLrm53SPrhuGpRKXRaRdM1AMjPASzKXIo0qdmL8q8rPGcOTOg7rDGTOt9w14xzD46mlY0GQbIJf7lKoMO" +
            "DzdFNgeD1iqydJtkqXW11oIIH0e3rMx3lFASmtpl0/GEYG4Ds7V/fKSVEbm4husCZSCXR59ZEefV6JbdluikFDh4BlwPiNDKHoxm" +
            "jBGOUcGI7vFpCBdarBHAvZAEprXauvKOOGNcblCaFdi5iYDXT6Ty7rQJddxqAhuJGCZRQofTihAbI6zVFCCxt3syHGTaPs26WBGV" +
            "Ne6kG/YUqbuOovSAhhGRgtERUrWyISUsQlJ1GkwSwlkP0A3JsFk33OaeNBeS+4gSuctO7mqRQ6O8LgAv+KcnOSTVbSSFNYvLvOSp" +
            "2G/gQAigQXzXsPmWFwtc2N3qgMMaacqHOnePnj5hx/nTJ7Q58egpOq7hJ80/G8kyLsvpoOcGHRhxkccWq7vTQVVsswFUhuL9SkSo" +
            "uK2BntwaEFIqOvNZJa6zW5fRwEDzqfvM+x4DdMMPtBN5Ogg9555uMGC905IVTQv0BAV6o7pcDYxivcymg/zqUgOk6Z4ODvYZyPFo" +
            "AB1/2mbYkh4BdhffNB2V0ul01JVOp1eMJUZ0VuCWBRN73SNaTv1+vFys1+h4WRnxZrPME+IOiEHeBOjWNGrLcmA0hqjTh/bzJlsZ" +
            "b6ssvtL5wNzKMksb/AHSG5iwnPrjLLHiC9yV0mMNu0P13P5QEVQfIC6uFqLOpJ4NWvhn/Kxb8LstRPLhSa/bfMK4OYqkDm7EEdy8" +
            "yapijdO9j595vCy/iKCYKOU/EEPcwD+Com5ryLsGz17iQ54YroXcCpbMJfrZG1z+TSiVR1D653i5NHAx/V0ovYba/4EIRfD/vuj8" +
            "CbUi3Lz8nBkI/e9DpDqCyNdrYBorzY7+LmReEYT/QHRyA/++CNXDZtL/AnE+0Qz12VMWt40soqc++0dBO3j2b//1vxn/9l//u/GW" +
            "eKfx7WpWbk6N//t/6tQPOJ3GE+MFkfDh+5dVsTTGxotlBX9fI//YFquelCFRXTM4TrPM0U+NVKC/farQAl3XzqoKdIXyuwoEwL/9" +
            "r/+pu/BWZzdoeAgGoPQj6BoM4n/8bw3ie85tITxhhCFGUXwfE+/aXGGw9cOzfYnGGn894vqJKABoJV42BLCQ3D8q8Q539BExC/ns" +
            "6ab7AswPzN/sD1KbBNybgiaBxsjzYVRroxXonWE25KLHx3EPzx4NcPu6rIo8qQanj8DeKyvj0zbPqimo88niNSnxg/tMA0PbBoOR" +
            "TcWzsoaxIt/V9Br0qfW1nSyK9VX27be9R/s6m+Gm+emj+XalcYn25q4a5unoluEk0xSs3SvQXu3LrPphmWHyu5ufUiyDWS91lYFM" +
            "B6PTxAbaeVc7x4fSdOA/+ovvUEN+GW8Ab6gwD3TOf1rnqyaLMWokd3ocJKmndb9axWBk8jJtX7UicWQiO2zf1Jx9ZDLXaN+0bGpk" +
            "om7VviFNa9RBzWa9vBkm5qYqTbColybM2fpjZl5PBaDKnmVgdPwSV4vh6BSKgA5e/BAni+HwfGfeXJj5aPosf87DfbceQt5okthX" +
            "QMz6CbGTLEH/0jDy+RBbQdD4+xb15immTjljOLqDItwHLMQpLsZpjdw/E2u8Pq2LQMW7dlBYQg+K7Nl/z+F0u0TA7+9R2yG9/Qd9" +
            "AjBmsTOLmy+hO7HrSm0VpLrX8Nr+5acT+f8Nm0leJMum74f93hvcfpEuHtA21eWuzcVeyfIoFmr0jwuYAHiG9UCP1wCD/o4Bzt4L" +
            "yNodvKiz9zIZCGf+B5JqeR920a7WKNlJ80YyxZY1o7qcQreKLK6yM7LD/1Cb4U0F7azsUDM8Ey1f2mAcv8SXb0E4DfMnQ11yma0u" +
            "q4UlRtgYerOZO112u7VcXzczStUOe/SGNrl7PRI1hvfadjSM/XxhDtAvRv8jPtvi+lI/vUGa2Vkw/fCvOJH4r0tTG5yvxEyPLCjq" +
            "72a6yq4NnFX5/TD9iond/N3LZoMzy62ix2B6+8h4MTkfOEIIZ2AO4K8QvV+x99z9vTAfGS91bZ3rOF/xy+Wx9vdQW9zb9n2/WB5r" +
            "/6BrH2+7gXqQz23/1KntOIJ79oXftvYZ1f668R62/RprQ+ZRXENb/Osc+cXaf9Rt1+PWtZ1+7Rqa0/nF2j8/ON/Hf50G5788OGP3" +
            "4Rx/sfabr6pd49rplMPabx+gtXpEjh5v/dtSy7u/Y775F2v/uTtjB7/CObpamhn7K8/YHk4d8XVtD4wBjlznfunvxaO7jvaEShVx" +
            "gSGmTODampXSs11uwHAYDkCNZYV2OIzNZAGcOR4jfzhPFhfnzoVmx2MB2iTw5JOyw9xmeXUVb4C9EXzkrbWeRhsMo1tg+kOt0i6M" +
            "9Zx61HLquhVgu410KNbX5gfow7lt25C+aN9s8l3GkuMWGCA9Tafo5hnhc91il21yXo9Rj/OTclye2NIDgfuB065Zjm1Jf0Z397Dd" +
            "tjbX61a5Axm1G0+Hl11sIaI6mEL7n+xm0OAZWwuwmJdoNbdKf8cQMMspqVK4e+ObMnKf7E2m0NorCF3qGypfynFM1yc1kEZOgmza" +
            "NNTkf7fcFtPgtD97Q6htHVDM6Ik0h65vBSclJksQiHM5D+bzAYrGQERyNhj1ATt3j4wnT4yX27JaX6Fxk2arMktNjlTOUuMyAzsI" +
            "jS9jCbYtxgOThzpFMy5Zr4s0Bzsq47BkjCMmhya6Zj/aBPn7Ir5eGXFJsrU0CvgLNny1iFdGmm2yFXrcDcB5TGIO45crsEUAPs4D" +
            "wMOA638ujV9e2u38kInzZ2gbmxmOQDTuT0rXfXk/6ut6l8ubzaKcnj8yjPPBa+kZ7qvwV2m4hjSE814EkJbKCOHPK3gQET7hX++9" +
            "kvioXEME8PeVfO+KVyL6VQaGKwz4q9R76eEjvJcO/H0lxK8CEwb+9d4LRY/CENCWeCW9fx2YMkBegl1xoCcyeC8ktGt7CDyCH3h0" +
            "esUEFvPfC2F7r6L3IoQfCQ378KAUPvjUL6zjN3WoknOm4BfalbY8gw4qaMmxvbPQpmznX43XQtoeDPWVCM+EZ0MvlS0BkhLdTkZn" +
            "AtADIGDgrxQ1J0PAHGYrAAcDfk/woKJ/8ci4aHEPxq5ne2a1hnmf8kw0LK7cXpmXwEPgd3x5Di06ozFUOBnqco3y2YArd1NhC6D9" +
            "m6kdhUjr8eeMlH/aZcJNsSEvHmzvpNzhQhG0KPDgxrDcQVUC12EtsIzceQTLaG+xDr7xvVnczac15UL1lpdSIJp5fYEclbtd871h" +
            "V5mEQiNzgLE+65TdBG2Hr3HQMPY77FaRwVItcEyP7h7trYTTlnP13NPm4M0P7978/PLF9z8gK+BYukGveOt8NQd/fnF2Zvxy9uKv" +
            "WJiD6vqFu65Fc/D65+9/ePNH48WbGj7H2KFvQE8K7h7d6yXp7jAd8Zc8Ar7DEN5mWToVURCIjtikN2/iVbq+Ak7QlhsSR86vtsth" +
            "k2kK33c96Y3GINFV5LhSqtGzZ8+c2mppSj5xgYtHfiAj/647iLdVXJTTF0UR39jzApq8ZRLEreM7c/hfSOINgSHFq8tlNul17qQx" +
            "t83NIi733pp6Y9VW0bhfzQ58WGnlBro1sR3l7b8Gxm7SfqLtO3vvhK1wZa2ySf44BPnrPB98k8UzlAiQo3ROoBLKgXceEPp88AiF" +
            "pB52mmWbe0ctAw9GTUPe7Q0W9wjNm73M0HN0Vw+HEXpmvATETGy5Pwzbk9SjZtJTECqvGqoZVl0RQFlotGEHFlNsMtlNrwEIJG6m" +
            "C1AhAlrffZlwbS5w2T9B7zKeRDJmy21mfc7XSH5pDlJplWTGIv4tM+szOOUVSqrCSG7ilQXamfE5XuXlAgUaxe6BAMTK9xq5yQ46" +
            "ZErsHyYC6WAPDqzdwTciVsKLArRq997i/ML7TPqe50dH3geSRL8zk1505D3ZzMrxhZihatBnez2ruYOjlrcBVgrkaw2RIGsDc38W" +
            "L1/gXE6xgE3TetpnqOk80wy176IBrjWkSsCH8eeGf5Bo+g6rxnNyrD/tWkXKwEmlBwND42DGUGFZb6vruEgNpGc+HNWfvFOjXM/B" +
            "9gYeWhqLPOUTVBgnANOqie3TlPtKy3lcnXBXcaGOHgszndqO8MafTj7BOnSlWcX5UuuJ8W5oO45nphb8Cp/K2EL5SOQ18M87Lpys" +
            "S26FWMroBCjZ97kpZhnm5xsuWYL62S25wEXVLdkCX+ymyW78eXeSmoubaXIz/nwDyarOxa6aVf0Cn7AqKO6L3VMrdH7/fbF7dj2m" +
            "xI3OuHm2gIyRPhqWtU0hBlv1WJifTiJzKKxPwCLkiJd8ixXHxOInQ1D5x83En9hKdDGDbq77XFnVDvptLnYwLKqBZfcXFAFGrjge" +
            "kKfosIztB91S4fFSoi3DveuRfk31XZcPwug5fIZ2d5xABJF3bBeAgB/1ZdJ46yrwrEfe+ge5bsfMqrt8dOlRddN293rlH197AJtU" +
            "ku6wBaolsODeYM/RkMhBxf+cp1vglTfGDKObL3GbyKi2M1hZV1CsYm0/NmBCl9ZyvaYTknh6dlnHeNhaGmGlP7C2fsvOmdeuETrv" +
            "g19dAzX08EyBOur+qpThgl7uQ/rMg+xffQnv4U/wHibT9H3z/Nw1fffCPPcl/yoFNsHFRe0qe+0LgAZ6egigQ7QF1HvfwzSo6wDR" +
            "eeULAOQRIFcCAE+aof5xGA66YF572L/wlev96jsACP4AJOXikwtwwdgIX3kakgc/2BWPIUWo41/UTiyE9N4Pf/WoCwF1QTYVJdZw" +
            "g6ZtdBa+BpQ4ZxKtE7RBQBWHjF9VhOMBRT4487EAqPie4YlXntCIEcL0Amzf41/ATMhA/6oRfiYBgkIse2AzgM6vzgC3ofGa8N6i" +
            "WCgQb4wTKRmSr0G90/17BX3AamGnluDhMxawjsd10BH4Gnr/yguaOgZmOJBTV25quTirIPRrjPxAsyqx+nvCnQEYdd1XntRVPTKP" +
            "6knwuBdu1AB4c/90SprOgKYzeOVB71xIMH4b6L25DcxAMdjvNViwm35FojPgD9iNHj85SMU4wH9t4BC1+Q7/KsH9Q18SrxG9ZH6J" +
            "yWDHdbLB8w+3i3i5nqDyr9IYCI5WIT37MxD+5mJd0dPcm8NTll5m8BgmQrnJwEzzqwmaAk6mwsEddBq1owak48zm6GSoQfpOSs8M" +
            "EgR9gk8apBN4s1DVIJ1QBW5EIC/Xy7TTy3gmw24vUxnITi+jNGtARjN3LtwapJvImRCDuwOMfAdSurVCWHxoQ2Q44JgH3ADlwmd5" +
            "9cWyoJG2qse2mIPSgdrHeae9DrgLME+4kM3RGBiddlpn6aAMF+wI3Ws8ij/tgDowjUzQOact/COmU8ejRx1DkFjrgvYi/qFt6I67" +
            "rO7jellvyIENbHuklLf2d99wRv9nk/nzfA6d+etU9u1ohfpob8NwLFibjcgfiwdfQwkpUHP23VoHsJ0DYGa9Xab3g2hbEP6dg3Yq" +
            "0zAlr5kX+dJPMSU9GSsXU+EsUlE6uBhhF0KRSB+64HsoDvVu8fk5AEWzBQGf2LhOATpnjCnjAusK4QmALewjdYGVc92xqGtj1lhn" +
            "Yf1EJEESe55ufc810E4PitiXy3yjB75hxmBe701Q62/Y8fbowYzN9qfsL1NhRweo9g7dIXqz1kLlVfKPeQ1qsXTpJwDWCwNSDjAD" +
            "Sc7KyMlwRdshGyUPTO1f7pnsTpMgSOmH2hIht+wB3sOaBqxrMm8cnHyYlEii3/+byI9VnNHkp9AzBVM+6pIRVAEV2wVAPpSJw5mY" +
            "xT26fGBWWD97B/oMRhf0JwXUp5/Q+5mXBkcBoulRZHOOKOWjfPBLfmLTKFjT0moVskTT2CzWJfwrCBbGs68oDBq9CMl2CUYSNJ/F" +
            "Hw280QGN2xx6RZdG8K0S2aqBB5UJyGZxU+YJaGR4YsLQ5zYXQDtGvARQKep2Ge6g5lqfq9bUbVLj7D4n6GjEetw2sv09kuu92lcz" +
            "bRn2qUwG/Z3UsdfdSz2s7+7VF3KvPqzKAwh7ZNjXe49v5PaHibNzALVTDchJ3VOVpuPhum5wH3bX1cPY8Hrr30K3gqW5attCa7v6" +
            "uJTAYN2fTZLMg4OmHuBLWUpLoLMAzARDQKbnF3olvEgqsB1I80f7fpWWxgZIPqUdKiRYoFc67MBXk8RlhUQLb5EVaEIF+kPRV5Mg" +
            "pdvhKluaHq5VLtPOsdfN6Ukuzu+NHE9eI4ekV11CAvDd8ogUeuxgxaAx78UQjabPWtZNkrvPvbHewaj2+uQ7oZMe6dNBj2pQR4gH" +
            "tKoDAF8cUIe9gb7RY3B9ImDdAV3Yw2v4g7uS6II30eN9Xdf6EUNGahcfK09Y+KFN0dZSpK1RcXECcOvtA6rc3TxAP91uOsQ9aj6s" +
            "MXoi+178HACTDx/3OrH+hQ26YJFn5XBETqba22/G6Wf0FTIdX0z7HTF7ISRknW/Qq0BWeC+4xMSn739+DauuyHfDc+w+/AeoIeKg" +
            "qkeXECBrmI/qhWTjruHwPDZnSFCgSMSIiJvx7KSsoezGU91neIUIIru+u3O8zZfpa56p3nYbTjs7Tb9rViEILZBcyUdA3hLFUlll" +
            "2dI2ztbXWfGEzrrWunJztZA+ZWcSpOsFHp/AlV2BoCnyK1jTFLfJ8u6UXpGqDS3xLTWND2+Wfc5Q2OiIIwnWX+SC6enRpocMo1Ch" +
            "m1O/DsHCjIQpXfKxKjBS5ioYtHtJ+k6E6TlaaxFoYcKRdSIEluHUKeH6lFSBKSLMBUONE2AACzfkhAdaXwM7zTZAxLoFPUd60cMc" +
            "+TBBQl1gV3RQJZWvtRXHBHCgrQvSV1xowVOkdwSgjAZaf5phNAWqqMCYAmBMtZqpAZ63fWt7246gN64wNIXH43bRoleQDKROiMgU" +
            "PiqkbedcD3vnKOydkqA5kTYFGp0UpB9Rj7QCDT1NMMpC9FRggs79cEWTDKGjXkC6rx8GTpC6Hg5LdoalMdp2JsQORYSoOJ55s0xr" +
            "9cJnxU7JGZi0rI0HkswKd+75vtTd88HYgO7JliyQ9oAmQAaKgIlC1CnotufXKdACGafwOsRkUCckYl5yAsfTdh9hdxBJnQ8Fdl6m" +
            "0le+7mgsvQEbH7Ekk8RJnLkIG4zOBGjRkhHTUby6/j4yOv/RGFx8AuGkN05+hGrGrNiWC1j27L6DocD6RsEMKuaN0UQ3lCasgCor" +
            "rvIVap8JFcEY/DzRuyYlbuJ5Hp4iRaSDsE6nuNN0W+7v7n3Vxt7enp7m7dhQDqpc/jSClvLxeHSLWTc3UxGMsUncyPJdc7cDY73J" +
            "API1QXhMhddkCee0Nd8AUzdos+3GUArTFyaXe2Z7z8G4FKmfOU40mNTxigINSLeBhmEqLQ9T0gyAhylFPMzNYpz8hocFYH4EgamY" +
            "hwWpmM9F0r72XFydQESew/u+M6WkMzhQy9qVBxYZOf2QvMOGvDkVkGOQTE83jbK5T8tP7Ndn2m6ovbMCCASuC4Qxc0B1U8gb7Ki/" +
            "rUTUSLIWOa/nMh9wOAU5wGDqrDoJBiS+jCKdwBwRKJ2FqYvRgZ9C0+1LivUHEsuXhr5DD4iAb6ohtZNOT/Ku3xoP/3zADaISL2BC" +
            "oaPvyQO67YrjjiwfvFaeIZTz3nfPAt+Q0SsFs994mrSjzkYvnanAJj1HJyFzYRisRMYrQ0qQRLi/FRkicJgx50wA4zJ89z00e9gS" +
            "Ou/qloKIWwgchxOR73MCQWA3vtBoYMAcnAUwQj98JQPn3oFJlDkS6RGpSbohpR6GHiqH4MKYPBiTF2Jj9w4IWwBRqFuIkAfXLZBJ" +
            "XW9E0KWWaEBzRNMErOziEi1sUFo7AU9JvClZ3Si3M7rYkuCUOcw97VfUNvHyBr0NdPjLWKKeA9wuK5AgOtrt4PVLDKl499PrHwam" +
            "Qu+DE+LqQRo2I5iMHJjvU/n8CPImR4Y7al0cyid5YoKgNVGAy64oFiRCSP6hSiAi7aDQgkN7tRpZ56SNRG2WtAIGI4KAhL5LKVq+" +
            "buIkUnn18u2NtY4FEa5roscHDUrol2tHFC6wNx70/Nab70VlpVmyZmVvRRtB6yqfg8Aob670xOAihbGvL1f5bzEojrgS6y36h5Zh" +
            "IA3feyWEOotcIxKQCs8CICnlnoWRATT2yg8PiQt7Z7pIWi678JGhON4XKBeg+dhaFCLhOtReFOLCxDgwaBEyuU3gj84DrcKc6Xah" +
            "hmpbbtnljlilDDmwDfg7SAXc9oB/0rkY3d/HwXg3Hhig2r0ajIc7kJ2j491QRBB3j/p2wF48xh+z9aofiYEHhA5i79DEQs2VRRBW" +
            "/OkqvsyGXZ/5fjmgiz+AsYVmQe2whjW22S7B+jBWa5p7OuYJ1IKG54xiCguDLiUBSvm0zQty3dsHjo9IjW0nOGn2zyuKmUHN5qBr" +
            "Z2DH9nt2fOeTIyBnKMw54Gti/IihjS+usxLlzI9FlhmBrWxhGi9fGt/91XBtx25rglkT40DTDIO6cG7fx8vPmW18z3cYkHcNWE61" +
            "NvIUBpXPb/gG180GDCAa+gYdeHb3fBjM2sdpb/I9oEnp+QlSY2CBUmlLA5iyBf9sl1KwUOzQcCzpRLZvBb6tLKkiC7iJ7S4jjAVU" +
            "ka0SH4oraQtDwfI2PHz0wzoFJaThGIGwIwsKuUbg2NIKlO0tQ9f2LB8eEw9rA94NABpargOVKRVBMWjfE9C8K+kR/wSUKilpcH5g" +
            "YNYSxgLQPWwz9OwgsYQHVbBpB4oo27VcBCmgvTMM5/Rt8VKEGNTo4KCF9GzcgJOeZ/u4XRpJQEBoIKqEiAyNst9eCx+bVDACtUTY" +
            "ngUg/QRrAR7hjweDkQ5UlgGi1cOUD8MiLHsBjA2L+ZElsV0POiaUgX2F8sqwBSJBvZUCEOggVOkAeh3EFbYUWVgDAAaQkJYCbFu2" +
            "v1QCx6YSEWGvsV1EhEJ0SvzjARKs0MbYVUSJoPeWR90Uv71WKiDcQO3YlzZul8MfQCn8h3fIuNjj/XyL8n+7wgl0otj1ARj9caiW" +
            "g5PjGwfZOF3+b22E4Od4sy6ORZiF3bA69ulNhvmJ7QMVKhWFYeBhrM1uMoTcQEHaETCk0ZM60gyUdHgD5sBj5Zp1EJ0bQebjAIPn" +
            "nEhH40EhW0VR5JvLmALm5HMxscRh4Bmt0mFl8rnyXugZvjngeC6yi8A5iK6qZXRTQsvoQNJ+k5i5GKSJcnkmPRWDjN6Px+pArq0F" +
            "yBEyRIUXzdx5nGVSZq09gC4DtChEgPZAKFK8IdUfaCb7HmfBKPIyAxa0XNM11aDz4o3StBEAw8/noPzMskWOJt1+uHfND1+ur+hW" +
            "p+znTUa31KymgzIBtrfCUBaa68b03IBJh/dQo90FzHY63Ng8zePqZNMGU5Ub3GSYymgMhU5ARaWuTANJzyo8rWGApeY4442Nk3hC" +
            "heBhd8L1xw2fx1ohvKlDt2x3dDIUDkETwci8mcpQWARbOg3wYrrhmJihHXJRsH50DNOQ6eG5Lf2JLcWolSl15AxUGDWg7o0KxIkt" +
            "gDAVkUbBNQ6DAovLWTyUArR3F/R1zzMHY+rHeDAaHK1jK11JgA0mwagD1Q8qDanWiR1Eo/ur+mFdV6BZGAINBZ26Sui6h9GFVAu3" +
            "yMAQReJz6iYe2ngs1hU+NQjsTJOQsGj9Nl7bDmge7LDWWo37Qxitwuwc++vvzBl3o45PAImHlCoLzNWLUd9VoNhR0Cc4Ireh746J" +
            "1zBLmUJ/A8gAyUbvde+On0mFhRywj+Y3sB1ebgvOtpTfEi1BHZ1Icr2Zu7Hy9t7hSRYJyrqHb6lLOF+OGDVN94BzEc/ZhwI4RjeA" +
            "Y+4sKgENirCGCNzFEm4zid39Bk2TLtCkSzQJnNYbDXqbSEICRtTe3ltwsNscO2mG140P+qFsd/fuwh3lOettkWQWaoED5nCgQsGi" +
            "Qy/1crm9oqMrKevHXabGd+pj8Np2dbVO83mOfux8uVhvSSnubAETw1Xwz3GRZ0uZuuSkC2apT+7k2u16byQEsPb5wRECzUtEOHa7" +
            "uqkcTUQvkKFuPsLW5/48prD7PRRh4+0agyoWKDGwakOsWqc7SwpeUMa98soxPTDmzlkyuew9db00nJFFGUdx6rTSatjonwdeJ56S" +
            "jG5Syow5TMfSuAYltzQW20uaCbamcdeU3C94Wf0ipyND/PZy3d9a/hr501/NAa1mLR4Vrl+gW+mF4w7abX+cY7gqLgnNB300AdDX" +
            "FACRgw4yeGinE7UGvinmqNrAJzX+Mb1BBlIqilhR0lU+bwf4IlPyYb2h2Q2AfIx2c/hX0Z4AJlz8veDNhZlyB0cqcRn+DTEDoEuX" +
            "KklHRuiw6VY6bAMTYd18XVXMgMkFg3uHj06NDgJcz3N8jr7IJGiGB8Ouy0fOqEcElgAqEOz9bb2YuK4CdCTmJ77ANqhPcRrJzFX1" +
            "dkUN5GYqInV681QG4vRmPBVhC8hBvzqN66YDQSYaQkdtCyPoIm5UBb6bpa4XdrQ2QgswYam9uK4XkFbHfi00UnFP/AOHh/C1fWAg" +
            "UgxGTBcfmWgmbze8/ZbEYCBDt0HXe/febjlqzZGCIPPv5UjRuMePTtyJUK0ryoWO+uSCECqimJ7YzbwsO8aU6irKlJGpQGoIpUxR" +
            "+650Nnp7fclhOVK5vGcDcx1QCi8LdGUdlnN8owMXJTTUa6a3c9HnB65k8a5dK1MyFU4CAfYDyNybqZJjNDWUAG1k6I3zx+4I9FOJ" +
            "Kkk3ugysCzpdA9x/gr69x+r54JskA5kWDyiAMUlD0LvvGi5AtylMz/FVkMQkQ3yPzkjQlKeCbYHQhTRw18N+t1pJ3fVQADcL+hOG" +
            "jCyCYQgYQDcfVBRUVPzRSVBL9g5NcO/O84v+LEZUtFnYMG4wYylazYOkW6d0BJsA9I0jSmIK/Ym4ES0oOs5qsqy2nNVUthjghdn0" +
            "ZNTrpiaq+k4QCwPvPBN0GFOwYJzzeTSts+FtnsspzGzX7wO8f4QKlHvajoi6JZym05yEBEEYM2eEBTkPXA2+npUP0J0PT+Xph86m" +
            "UuRZQ2hJIa6j8QdQskaPfTnqbB3pnSP4GfdGS1rEHek/dQMfoYGPT/3Tj3UDu6nvjT+eeO64581yxx9HJz5Mudefccz2ukMNTd22" +
            "FdJ4m+dxyA5fEPBz4rBZQKce6dxkl+glISOTiOu7LntUDnBH4Svkjm7LHGFN3lBIdKC5Y+JnABg3L+3gcI8Kt2qyfMk+YVTZYq2v" +
            "zTHoDPjefI5XRWlOCNxtBoqHXa+wGd2SdPzUCLF7wdqUi4FAWPHgGNZshp+ActXgWAGks1imyXzuOH15JyK9lUYsiH+Bp+mBtyne" +
            "6HECLHxhYgv9jTUtNvHXJ2xFfuwngCs1qgkfZZxv0raYiRphmgAHoT3tIA5nGPUt2rJRaOJmjBma6CsA9hq5YtCZUeqKMhUajt9E" +
            "M72EOq99dOkDgZkc9lXvAoPSXd9eOAedi2K26FhVluIDyCI3tPJVsrDoJDnG88CkgWkBb9Zgd/FdxhyP9Khz3ZF00GYFgwz/YZ+c" +
            "0JmJNEz20I0mD+2eybCbAlUNU4ho2uDEKAWdYkWOtQ4lIva/BBiYTrshbh8+7oFEBCvw65SPEGjnX3GqCYfQxU0sjKY6hkQAaE/U" +
            "ARtK8e6LG4JUi7Ve0AnSAGPbIe+/36QiICTaYxWoq7ocTRxEbhwHfVzgFHIdif3ilFfXZu8B15bxzJ9Fe5jEsFyHRgUWPKcIostx" +
            "HyGliAO6M+WLQWdPSoRgpIqINroCJjAHSIzkWjSLQGz3aREVHIVWpmKOPU88L6lJ6s90/C4GZR7UG6IU3oytI1/522n198r4C2W0" +
            "eVvkuP6bAQW48Ej1RCOZU7TPTed/cEOSZtOTOqH4XTOX+AyKP9WBKT1HVQnDCUjtdpWOwoGU5yY8qZk/E1l6GHuj6lbbtprmO12i" +
            "hli1RveJ5GMpnFD87qImIyKozIsj38H2VI95IMuJPN49ZzJQaKJzygvpJULK0sCZKYwdUZ3ljGe46K4GPL1VZrj9OTc+rG8wcuOj" +
            "MQbTeGfwNX7lqXGVpynv1CQfwRZbNgy45Nu0Qcm53U1Aqb6ZiCBEEceHUIIwG9yZ8EoAIcC70NHv/ASFAr+Trui9Qz3Kn/E70s86" +
            "MEM3m8+Swd0FhSNy223ES8mXk6DIbllMaaOYL20Q9MAbFbE24Ai+DDvKQ7qbduQo603B6ATDPBt8N4AAv5Qepzt8tAQbEpmbBXMX" +
            "8Vx7Umq22i8tTM9GOHgNF5p2MkPGgVHxvQqiqaCQ1Jghz/GY/1GtxG+1kt0U60tnPPzwWI1OQOZPEY5iVWG+XEPFD09UrRbSIdDO" +
            "q+okAK3psQ+67gc6U9JRGqnXe9eY3DGQ/jVviGeJO8T1OMHWCTC0yw68I3aDgVoQueu6ssEh6wkQhqH4DqjLkrwRSZCojHnNfmlp" +
            "BoAqj9AFinlAIqwthPwNCU3aPp0UaIXcvr0UBll8r73kTLyWLJD1OryeA0qRGE8zbx7pNbs/WtpRxOBKPGBuGoB5mLU86Xij+neq" +
            "oK8LPdQYCV1Ua7xybxHj3ihFqDQeCbrtIb+aQa9ic2ZeC/Na8mVA6GtBM0JT+uzcubBi+GOmN/Ag8AE0cgx/IjJY3GzW1RCoL70Z" +
            "/f67MFe7qZXePMHAp9XNNN1hqsv4ENR4tTuBFhHQeHUDSUDIrM6X5qzOlzrfavOtOj+u8xmOxXAuaAw4R0CmNJIG9X9bwxeEBz5+" +
            "ctdH2y+k2tRnadZlx5WDx2qnmEUHbE3+EAtncBrwFq84A1O//46HkbMN52AKcpo4w2S5rha1v8MCKQrMg0SkBWR0Ti2QVI1kyLtE" +
            "wpXk7akBgKSsyhaACxVRheBTLjJSiuMyYalglFAtonsgyo/5qt8F6XAXXIqoDMMkpAM7vvISn8C5sesCk7roL1CyDdEC9zn+MxF+" +
            "HLceDnwtUb4ynsaDJkjti7sEiMi2wx9XWXY2PQdGOEZ8mhaei41XH5ec6+tckK5Y8s0UFCyLs5SjC2Kmb9XlAHJnsZxbOPaAa5+Z" +
            "vh1QTAthuum7m3b1ZCqJC4gTQHNYg/xbgULXWAc8Q+XuUjFkjX3gHnvTun3qdOnNPV1Szn6X3tRdevPlLr3RiHm4S8CoztbXFphf" +
            "c7oAHyysj8B19HUZ+vgS3sRN7tw0w2sFyq56xuPGhQ2kippQkwGy1PJ7GcKBGdvPEd0MC1Q8rR1Jh4UB6J8YoKaNy367b/bbfbPf" +
            "7puDdt/st/vma9ptWVLTVb/f9XGkQfh+OIsikl79Wm/2ar25pxbNyluQFMuUpgKs4nJNGrKOzm8EyjyeFXkC+lu5naXb+pRZqW3s" +
            "fIWR+BYFZXWnzCKuhBLNAiMKkqi2WlKYFmmbsOBMi1RZYByAW0Epl+mV1xIis/6lNxR6iIUpB+CHZLUgSDJFqBnM0k1fmMQomZG1" +
            "vtkGX7pjkpqOmo5BUyHnAWQfDbaanGekPwuvg3MGQR0KNQQC0K3m+/VxxU7TQC2kv+NQg5CaQ5JiqylFJVC6WqFrakEfA1LVoSBr" +
            "i0ESJTNXxocNRMjTMSSNfsmQc9XMjZu4XJj+d9pwKpdZ9jkDIthuIMOIi6tSU0KR0QPHY9MZjhVfbmMs8LwVTPi5llnzikSeTY7k" +
            "znV/UL/Vp3UQb6nJzsyWs/W1iaAuplDwlMK7F+uimjZlgHzxWpMxFaUHjNaoX4ruS0EvL0gR7PCppjWCTGqdC5ob00Y9R1GtD/cr" +
            "Qnnuo2ujv8M3Uey1ldRgT0eve2nWPaJKJARnvnvYRIsAKIgmO1BXv43Y6RgYn3dTLItLvGnp8w3niTrvUAn7vINSqITdv79u2zZC" +
            "2d9jj6t4JYefb8zPu9FYRys8kY11bklApoXO1EAfdY1mYRyCVl13P2yYGxkIOZgD4ttvtSa0TRaj286GCDmG4Ud7FUUsIjqd0l0D" +
            "upRCftwvRbHxhnFk877urYu9FRhUa2K0CyG6ji4F6l5f6ZBdEFT4YSfQ6zIMJ42LRnThJ2FMA290ak4WaaciFO75pBzUiKQZoo3g" +
            "2HpSifW7qhU0fKvw4LUVGhgvZfwK3YOU8g1L4q9n/BrgL10KCCUi4yzCX4fzMQoMf6Rxhq9FYJxZPif+ddCcYEZeg94n+hV0ZgRs" +
            "HIVbTaQcSunojZKWfeBWPt15QXxcEXuWmELku3UCSymnw+rQ47Ef90+gPF2aL/3AfmhPZTzzEycItOl6zzYprph3GIlddW+LNiu6" +
            "k77VsufLuMimtje2vd7euO2Pdye2445MmLAqxugLP6Qs0e60EdgTtOcANKiZ3fNei2x39Gq3JgLtfDdurmTK6+vcnqhmyfijE7xC" +
            "oOnUfWW6B7ugUe4Ker0p4Ye1/Lk3auDAsPbGhJUT72BfSEerHLvsh3FhBxEjbJy3N9Q9UcfyxjTpB/fW9+M77NDrXVx/GLDRO/ja" +
            "u5LhxHZDc7UFM5Qx4dV3O+yVAjlOBRL2WALLQRLBC2aTYl2WAx2d079QQfJ+BqYFbzggdWHweltwXL+sr1yQvYJ9qHxBA7lSdVoE" +
            "R6HytQ2i3vHiSl2od/vL4KerTdxcb4/lgP9c4udlcGR4oa5+fOr8/nudfjYVIz7u1FB0PBVW/bpjapmuHNfZJ0IvBZcFVw/VYVvM" +
            "FTwxdfyDS6crdeAZ3oKAEWDoxjmJxzripQvJbSHJzhQTcZEbdxifiMgZgbx4WxX56hKaGNmbOMWL26qhNAcYI69jvPoULtz25Bbd" +
            "fDbtEq1woTtminFHTQ+G0sX4T4VnuUZ4uKuzrvXdaal5czPtLOU6u3dPR3vQa7/6MAA0iBHu4+2D0K94/vsIABb9RQRgbXQa3u0H" +
            "mOCnnfrx90hI/1hUiXBEoiTvVMiZq/iooXCl93BUCR3kSPDj6QnQI14aQcdX+XIJI07WWzr0hx1kHTQ2sJd4JXBKwUBpR+DybX72" +
            "A7Eqjqk8ysDfCx0XwDfgHFZqyrL329HBHT0EmDATNH6Aop0kjohlqgXokVAWDRYTDFdjo4VMZU0qoIH7FNbL7soAJBED7xO319L2" +
            "Drh8fhJ0+QoQNcg3ur5sB2sxsna44UsoCNUsTekcaNd4hE5YvWqccbQqmkHIvzujrXcMDkZ5BI9QwGzDkxRYJTONyEQm+5rIAegL" +
            "OocbxlGKdpU4REzUD9hxHcBNA8WSiCrPbwJ3Qpn4qRLJQeCOFBEF7jgUuOPfH7gDSBEpHZ/aD9yRGG/t+rTzk7hJIDtHzPE4ovTN" +
            "kKKt50E8n2vHFqyQX5qInZwiePSF13W4TtU5YAam2TLDU/KgfhovaaXgUVr6+G0R0y3KV5nxp5+OBPP4UebN1Z5zWni1bg9sXQWm" +
            "EngYj4MlAjf1M//hgB2lI2l80QvYURywg0g5ZyXY5eNmUvl6w9ORcXuPzpcCdtpmegE7+gQ93gELGhurMaCd/f9T3WryKdbXGHSy" +
            "vn7q41+gx/4+i5DdjRbXxZCPcIy35j+WeEMuhhOFY3g8kU3QiR4WfwHFH2mh+40XzbJUOnOtEN3tLwepuozCDcb6OIRyMPQD5D08" +
            "u2L0WHhuX5uyAy0KbbolYeYCuXjoweSL4d+h66eNLfvTT/U2q2mkeXy5xpDNDJ4vb2gx19y8diLVIhePg9OJyOPcrdkfweBgPL3A" +
            "5089forYreWqxEuVrG2P9nii41A5j28Y9OnBZ1Y2U3gTNTuF7jr8xhPNJX90BUKg8Je30ec+7sz17VElIy6IG7FNwvcOq/Qb4SPI" +
            "mIgEN1OP5r52Ql0U4XdSgXusqT1FiEPX6j11F9GHvTV92lXPn3Y27oKx6hpPAG70HJncPMoyDFDz/TCMg1on1LsbYMlPzwXuJaM7" +
            "rSJTbXouYVQhGJE65v2xslE7X1WgwB6z0oLafd2YeiEwSICJ5BcnMd0VWJm1Jr9fmHqBHhFOAIJkgK6XGHoePlRROi4dh5WKYpli" +
            "/wvtUIIa4hS2RKEuUZKiJXt/VSV8DlLBTUPPS7K591BxvGgDDy0riv2cKZzfXmnQ9zU+n9lhNOrZB4foACBiPsc9z7qWhbWe2EKc" +
            "6FvqeD5zgjGlaXuGNxR/+y2ln0rbCU7Jj0Ml9ho8ghcKUIxDkK58gMBCaNAit9YJAyNZ65CsVQ+Egc0cvIbcifBiu6NhYHhRGfmi" +
            "QTlZ83FuPDTJcWAJBhGR4yY2+KJ6yKLuG4kOH2tCxPRlE1+MDWOhJiJ1X2xYFGUBMJro/tgw2iR21H5smMs3o5K00zFidNuJFqQ6" +
            "Re+koGtUvxAbxmzMl0EQzik2rG0M1BCCI+vfUF9cgifl2dHmpYEMcT+n5iIBrUzPxVgv1QQ1ca6UGNdEFyYmWZRRqKo/D8NoxtEv" +
            "ynUTcosHHf+cpJsZcHFw4Jn0VejGvcgyBC0ogC1wstk867/EuJV6R17qqLTWU4/3GdBVExElSHBIbxaorkv8jzGbJfh1bZiMEp4y" +
            "E32AyaLeHAH9zaoWYJldLmyD93yb+4rKbBPTJeL77kG8NQ80MU1V6C7/y1SIcC8gc4Rc0KTWpu0a9UYnoWYNzRYzQaCDWrd0iz+i" +
            "1Av8qPa8TnCxZwFehYpK4cSygcnhzuUEmukfag5H5iPq0QT3JQK9m2KBcmqRtLWAuVl0jw/59ifntPfC0W3oyePoRH9M3cbdZKQX" +
            "YjoT/GroXX2LFuLs+i9TGaq+hMEIKBM/rskM56nty+eUAjYhJ5wnbOe5sDQPgWxgISqcOCZPh+ZUU3hRcyphy+dNG716XlgrcKNJ" +
            "u6VOnQMG8KK4muoBUlCbO3ZPsG/osZRjj9K0LsYRpS0lTrgT5AodB5wrpM69uNifOUZDb+q8zHO8eWfqIjULMaCWps52VGjZwqnb" +
            "oVncw6AYmUdm0NX7RRboKN0Z7Az2TtP9m+1sRqGVy6WBB8/wAi28dxssC+CKccFXK8zwakh8RccHmM1Dmc1miZSN3qd6Bn//nedE" +
            "IqsnnxvRwGI35fGPO304l/iBKrxuHpCy/0JcWKq2mfgOcsFRTKkMZ6rHHfi1R1GpWRhnHHQHEk/FwV5o1GIHkkhBcUvQAUGfg3ic" +
            "hM9O3GXLMmvHQ0KrHcR22iOo8JRVa+WI8bARghY8jk62GFAv/CYfRgOPkG8p7/AY6Jb9iJ1Abu/04zPn9KNlsf7+qXsf/tb6iE5t" +
            "WL6fjjf+yfx0vPVPR1v/1MHPpx3URZ/SeAha2tCzPo5G9clS3KbC8F4l8KAn3pEw9PE9HfTkMK6OQ1FwEHA6i1zfH+w5bD2bg/AT" +
            "x0/0XM3TkO8NaQtaGLh2Q3+bmOIwk4PaPwrkq78+nV9dYZATXj3K36HerFPbOKM7XDC2wKrWFsUY8Jkvs38nlYmQ4uoKL0jN8DYR" +
            "sp1BsG0WecL2y5s/fKfVC/zs8KbUV6RebvNyYdS7Qs3X6e2+H447efSgF2sj/+ABcQx69vTxLu2cg7yEbv/68gHxgI8qColrIQg8" +
            "Zz6j89/1ATg8G45BhPRdEcedBXOhHWkHPr2zH77nYFy0BfGmiubCWNRvcsI4jJzOW3Ysv97BiPqoyofnygsnrqT7ENsjCZLVGgxQ" +
            "1AkkySjkcyKcvGjvcabYJiqsXRAghRzX5SAnEctIIysVkVZQItf1mm31+3ZbPjxHLQVD+9Eymvm+cxDtJ1TXLeeRP05EqKthZT/M" +
            "Qq6cqEig3SH5DHNvD7Pnq8TK7H5qU/c42qCA2fXY+nwFoHRl4jr85Tcnxg8z9tyLPA0eTUNXjxwPP1hydOJHuuE2i848an+a5/si" +
            "SGXYXBbUD67EQHe8u4osILo4es/f07+KV9bkRzergI1GtxNEoQIbze9Sp6P4NX30JsALG31vsI9Icq1lV/n2ircD0ubAG5Ak+tau" +
            "cvrAHF0WyfQK8Mvyhi460CTddTer0KSr/LyIz3EoV9+Ihhcv0Ru8eUn4TRR5qNgTAbYmFRP16YPmGAJunyhfx39TcViQwu/EmnOc" +
            "ncIAVNejA47SnfmOPjUwbxZ+yjc6SY8ovb7w0cd7nGQ/5HxvFPjrRsdadtEDzq/ZjwdLZ1ZHtns+7ydDwzE350t/Fnr7BxceRpKg" +
            "ttvAepdHyyXojETiOwFfd+hKpZR2HYfkJqeQqgBkjW70YN22Nzr3naHAOWe4dlvT0zXp2IZCepX6Lkzt1pmFgd9Zq31I0knDHiTl" +
            "+TUoV8NSeCBWA/NmFCN8bOEjvcardRFfgTDSBmvKV/1MQO0Ck4SOqq+3eBv4Ki2TeJPRdxKzmC5B5mvL6BObTy6LPAWpiDFa2tyi" +
            "T2+YMoJxqcBsLjznbKJWj2Y5lHh+hEgJI0PrkFKhr8T0vSTQB1VAJUh45Xsds84jU1DiFZ3w6zIZzoQ+8DELUrc91PWQ2xc/egL/" +
            "R6eI7J/TPCoboSzebihr3sd3eSrPjSO+wj0LvJjO82ThzAlJ//D8UEVzvkBTzlS6Jzj3esDnzpbrbVo7N5vp2OCFCBW5H3AHC0jh" +
            "Cm+wpCup8Zr0zk20GCQi9DH9eZLGbj9IVPqBicG5FIvupiIjvKX+3ME7G5vPC9zHQaXqRrdrWMrEmM6ZjJJk1jWRkZ/4Sl8q6HOA" +
            "RoCfB1N8oq9HnHsObb8vtn2UDSehGj3G28dupsrFZyVGj/Eq8p6b2fP0EQMbTwlmEpcDRgDf7bcRdn3mPvrMQT50A4kDtL8avfYD" +
            "nb4wQW/RKmiQ4Vd7yUXeMCNkZuRLodsy+So18lme42U5Ph+lAnzRzZEBffEFJR86OglRwB4CMhSBl7FJHEb6q0FC8FWNyNMooJCY" +
            "G61/bNXj41Wu40XB3uEs6hQyYIAVUWwhhpLyCS/8Sgx5MVAOC/ZnuFyKDoLTMVu8ZYMDGyWyLTqbqhyoGdTd0GcNjnQIvS6eONIh" +
            "T3eIcOLUMOhQnXQ0njhmSKCbsxEpXucKYA/rk/gQLLsC13N90kpcR871VlCMm4L7O6rYWT7xhF8BijSqBZ144iVJF+giaBloGuY7" +
            "QOthdoQKTg2FKQiXT2tFoLXELMlcjw9UU9BoprtBNsZn8hACE82BfPWaX/UuDEni1Q1o++RJN+I05Y8z8g1JuNFdX2GLuRiG5MlD" +
            "X33Y7tf8Nh3mT0Q4ri87OtV3Cgh3/NvJb0D+5scppQXewkLXzXT2qaStYFV97IWbkKo8RIXYwTuufDxHLQEALvb8sfsc/ZVpBNqT" +
            "w4fRszBNQrTIYJX+dkIqHW///Fzkl3QtBwaPfoQR3yBykiKeVybdrV9bVUs8k1Jf601OhOUWb/EGy4uPnjSn0nvd1/4wPPIN8lrs" +
            "3S0gv+4EQA+azwPumDwY4Yu2QkCHE+agf/OXELXKefRlN8QZ7/1A90rEzlIroC/vnlvKDFpiw/A7jFUGucH+UHJMIqUBt++mHGef" +
            "5DV8DV5D7wEn2H8PaAwF9LnvVqRdRBTkh9eEKh21HfGgqCDeHkadEDrWmpaiLqwrE6x24ApDB326eJROtwYymLN0zbK5z/3zgEGF" +
            "tOqTeZplpEy6iTcLtDYHNourkn0VEnvvcefY8GH8sAWCzIMPnPj8KUkdStUGN+JtEkKP0ecYbPZxh05G38RGYukocLq4Ln208JGt" +
            "iLfbGV5MuSnW6ZacAPpU86s/fc+7+KSY6atmYfHwFn3vKw2ZRDxFTv+iJDs43b/iE+weJb2LzoYpntrXAWj1D/v/U5WlRMv92PId" +
            "TrTiQLT2Vxyp0t0tFUG9AyFpm4JOMIq5R9aZeWwrMuhHZwQRRmforVZOe9xonOHkdU8r0I4zuxLqMyMUdNsVU3w/satvLMZ7xVjA" +
            "4RnpWsLxCUgnGBydth+X65juC6UQijVGKCUfKe4ds7U7qMpMYHlbdPp0uT/X6JmIaMbRze+sUfu1uRPwlwVD7bTwa+8F2lyB27Pi" +
            "PZ9seVrjoQvKOH91SspEJfra9xkH85Lw0geMPeV7wWz/FvxzaslXdeOc8toOoW2GqEP1ghKu3+wxgygH9YwVZd/Hi1aarzAdv8HK" +
            "lw+cf1STTsQSGkTkq6aDzSS1VZNCHSbQO+pemrK1JB9WSN2OsribhhK0RSABur/d6yqNfKMGMlKyTFwnEE5XJ+YCdHcJpnRseuKB" +
            "Jq70Kd1WnaUSkYlx5h8ey+d0UUus/Ts+XpRATk4H1wfvYB69qQUz/jLd7cbous0xICQy/zoFyLJ79jZ/IvHsbTuUv5h/pau7cQtJ" +
            "tz4j/oete7Hi1kG58ulqZrC47liUv022yw3S77zA22j5GD1KajxDX6A0tPfoJwp7xMsODaIk4dcODbfr0FAtQXN9E2tLVr6Ajn03" +
            "HtRnFjkYLNH2FwfBgaW/LwMC3AUltVqqOoWt0+cuMbiFXSy4jUoJ7JDk2XNiAMjWqweUnN5Lx/d5C2LXT3o2Phi3HF+GFzAwDxJo" +
            "aGl/QRR5HaLtw1IBfRKxsxREc/4er1TQt7zLBpqfsdx5YAloTXKP14LaDQwWesoivH6SbOi5wGfwO4r735zDUwyS9GgZhJSiTjhB" +
            "Fjt1BN7do73vbjuj0+bmZ53my1HxM77LMuMsffNZL4+CVXUV7TBv3vMH3zP+2NnUMekWZ0hZwvyY3czWcZFilSkVx7MB8VKnN/G2" +
            "hIL8sIy3qwS/58zP9U2zCVQvp/gRn+brjp+2WXHzlhpcFy+gYwMbv3U/GF2Y2PQyvrn/2/W6QHuT7Sq+yvAep7fvfnjxGojvzQ/v" +
            "3vzMl6EP/vzi7MzAS+Ah/frn739480dDX5R+0X5uvUyKfKMvShjw9arf5ZfGLzm63TO627k0bvBWhl9e8t7FMp8VcXFjY2voC/ou" +
            "rnQx+jwBilK8NJ33SjqFz/70+mf0MnVh4tfbCubdtKGJ5XBTc5VXvba1n6oPFOXnfLtc8r6LjaNqtkaSxXoNDGw1um2mdrga02zo" +
            "LzGNHnefTvmhOWGGj3zEDFM2jeosLyu7Wl9eAl8e1GAHZtPAdJqPCA5+6/JFVRX5bAv2wiAu8tjaFHRhf7/48wFuZgMvJZoZjO5G" +
            "3U/2LdbXvxTZ5zy7HtLnAEz81ubo9l7iwHtd15fvsOhgZGNh+j7nqppS9dMvVYQK+/Ugfcokjx091eTXQQeYo8OB/qASUOW9TfBJ" +
            "ge+qFbQwh0LlsDtU+sjLa2xnOLo9bKTIcPe4205nGfLMnddovTgCvsxWICSu0tFtPh+CVoX7ZPxjYzTGa5gZvHgdS3Rq8YpGEoJa" +
            "zfKuzzw0BHbawrxtmQChi9odcOZkMIay+BHU/Cpbb6shfphgj2ngBZnOiPeJu7NPi/x8dWF2lys8jwf84Ub2z8a0zfDnfAVyoMTr" +
            "2U3+puM1aJN6MPrLjmBgw2u6BxOV3UEfVxUqqoDADrJ4IPUrurdir4uDt/VL4Ds5neDFtnq9AZYzzy+Rq9Ca7nSBzqyVZhsoZeIV" +
            "KkW15Vqo/y4zyCTnyLZas99zu0lBQy77/QcUfcQgqMPu6zdHe/+9fmcO3vWwyWjLgAHlq/wq/w3Ps8YYMIG6/GpdXAEq6zGCMOh3" +
            "ZRV/zi/RY5Bmyyoe3fbECRGIJqKadsdc8H6KfphJwVr84TOsOFwzGCQ7HGzWxGDphqsBfQrjthZv+emhdLvT7OteQMsMVBkNCNBb" +
            "w0LG14rN+6EkMN8fubpeXPno3sI0aC6s0QSFMbLkq3jMekWNTVvOcj9vqum6X7POfYBtMtH0q+nMTjcPhwaYB4pZDcyM8UjcjAg2" +
            "s+EdHiz7gfZdBr//DllJVSz/c3bz7beZHS8rnYJyIIvoM3cvY0DOCGtdDUajW2BqQNbQ4PfZPN4uK1Q9O/z1jtF0B62dD17gZ1rP" +
            "snkFlE/pP23q1BuMSKgfvsfuXtg5DHILI+R+Hm+rofpmLG0jv//ez4TWnltiIkZNbEzz/kc5OAq+5U+HdX4gOv/22xb1pFnoSXtu" +
            "V/HlH4GV/hMU/e5P7979/MfjTWjarNffsYZ4do7WbhjQHRJrRzg80iLnkB6uWAABPWA+Lmf+jnh5OdWHs+iFDewuJnmDb6AbGJ01" +
            "GDUIt4RmbW0JCs3qFDksgeFhGyiyP+j9cqTswoi10kvsa0983e03npUwDW0dFtf7ivJ9zK4DzCZhUKJcgdVaxdW2nACl37+gqcie" +
            "LkNwYIlmw4DYCAsF+pYwqtPc3t8GcvAd0HCJ34ZhOWL83/9jlPiVOHLcaNlRDtjEoDLrbQkmBig21Y/4kS/glg4//hKj7VHmlyvU" +
            "D6b1d+hg4SYfQTPna7CdroYbg0DCKV2t8SPOSGfra6uB/GzqOvXGWVrpCK98NcSvQNU9eU5V6qfRE+iLMwErqekpvD5t+0pPeOiR" +
            "FtVP6ZTYFq7fWhA8mzrPdXLSlS7P69md0OdPoa//9GmbZ9W33/4TwYBfJhFINDOwyNM0Q/1d42Q8TatTxgfePgJPJ8OmK3z3rZpQ" +
            "PB6XEYdlxHMxoVuvuIQ8LCGf41HoCe1/7lmfdT86Rmg/i23Rpodmt3M907TpYLeI6FiqTf+arqrDriroqmx7qs3apnwXtgJeRFhn" +
            "DtSiXfOFdYH0/geY5E2cluwrAmUYqLB1CV9u0Cd8tAJ+kRahX25GqKzlK2AN8Hy5sfUtfYCN57Y2gIAoAbI6pajPu34x4bblfv+9" +
            "+0LuvYh3GUJ9atl++yzoeYTwLdHwry4Y7z746jj8Z33wzzR0gf2GxLff1ksXp/iWMwnfx7lpw4bJ0qjrwsPdI/xqVFZWL2hRw/Km" +
            "JTfUa3z0pfenj54+Ycvg2dMnGGUOP4vqavns0f8DpHaHcJfCAAA=";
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
    // Physical station identity is established by one real Xbox BACK (coin) press.
    // XInput slots are runtime identities; do not guess the cabinet colour from names.
    internal sealed class CoinCalibration {
        internal readonly int[] Slots={-1,-1,-1,-1};
        internal int Count {get;private set;}
        internal int Connected {get;private set;}
        internal string Hint {get;private set;}
        internal long DropAt {get;private set;}
        internal bool Complete {get;private set;}
        bool armed;
        const int All=15;
        internal const int DropDuration=680, FinishDuration=900;
        internal CoinCalibration(){Reset();}
        internal void Reset(){
            for(int i=0;i<4;i++)Slots[i]=-1;
            Count=0;Connected=0;Hint="Waiting for four Xbox controllers...";
            DropAt=-1;Complete=false;armed=false;
        }
        internal void Disarm(){armed=false;}
        internal void Update(int connected,int coins,long now){
            Connected=connected&All;
            if(Connected!=All){
                if(Count!=0||Complete){Reset();Connected=connected&All;}
                armed=false;Hint="Waiting for all four Xbox controllers. Check XOutput.";
                return;
            }
            if(Complete)return;
            if(DropAt>=0&&now-DropAt<DropDuration){armed=false;return;}
            if(Count==4){
                // Do not reveal the menu while the last coin is still being held.
                if(coins==0&&now-DropAt>=DropDuration+FinishDuration)Complete=true;
                Hint=coins==0?"All four players are ready.":"Release the final coin button.";
                return;
            }
            if(coins==0){
                if(!armed){Hint="Press and release the "+CoinScreen.Names[Count].ToLowerInvariant()+" coin button.";}
                armed=true;return;
            }
            if(!armed){if(Hint.StartsWith("Waiting"))Hint="Release all coin buttons, then press the requested coin.";return;}
            armed=false;
            coins&=All;
            if((coins&(coins-1))!=0){Hint="One coin at a time, please. Release all coin buttons.";return;}
            int slot=0;while(slot<4&&(coins&(1<<slot))==0)slot++;
            if(slot==4)return;
            for(int i=0;i<Count;i++)if(Slots[i]==slot){
                Hint="That station is already ready. Use the "+CoinScreen.Names[Count].ToLowerInvariant()+" coin button.";return;
            }
            Slots[Count++]=slot;
            DropAt=now;
            Hint=Count==4?"All four players are ready.":"Coin accepted!";
        }
    }

    // A native, double-buffered screen covers the entire menu even when the HTML
    // is updating or unavailable. It cannot be completed by a mouse or keyboard.
    internal sealed class CoinScreen:Panel {
        internal static readonly string[] Names={"BLUE","RED","GREEN","YELLOW"};
        static readonly Color[] Colours={Color.FromArgb(53,155,255),Color.FromArgb(255,72,97),Color.FromArgb(66,231,142),Color.FromArgb(255,207,72)};
        readonly CoinCalibration state;
        readonly Stopwatch clock;
        internal CoinScreen(CoinCalibration s,Stopwatch t){
            state=s;clock=t;Dock=DockStyle.Fill;BackColor=Color.Black;DoubleBuffered=true;
            SetStyle(ControlStyles.ResizeRedraw|ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint,true);
            AccessibleName="Insert a coin at each of the four arcade stations";
        }
        static Color Alpha(Color c,int a){return Color.FromArgb(a,c);}
        static void TextAt(Graphics g,string text,float x,float y,float w,float h,float size,Color colour,bool bold){
            using(var font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using(var brush=new SolidBrush(colour))
            using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter}){
                g.DrawString(text,font,brush,new RectangleF(x,y,w,h),format);
            }
        }
        static void Fill(Graphics g,Color c,float x,float y,float w,float h){using(var b=new SolidBrush(c))g.FillRectangle(b,x,y,w,h);}
        static void Line(Graphics g,Color c,float width,float x,float y,float w,float h){using(var p=new Pen(c,width))g.DrawRectangle(p,x,y,w,h);}
        static void Coin(Graphics g,float x,float y,float size,float squeeze){
            float w=size*Math.Max(.18f,squeeze);
            using(var b=new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(x-w/2,y-size/2,w,size),Color.FromArgb(255,241,158),Color.FromArgb(170,96,16),45f))
                g.FillEllipse(b,x-w/2,y-size/2,w,size);
            using(var p=new Pen(Color.FromArgb(255,215,95),3))g.DrawEllipse(p,x-w/2,y-size/2,w,size);
            if(w>size*.55f){using(var p=new Pen(Color.FromArgb(117,63,12),2))g.DrawEllipse(p,x-w*.36f,y-size*.36f,w*.72f,size*.72f);
                TextAt(g,"1",x-w/2,y-size/2,w,size,size*.52f,Color.FromArgb(113,61,15),true);}
        }
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);Graphics g=e.Graphics;
            g.Clear(Color.Black);
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            float scale=Math.Min(ClientSize.Width/1600f,ClientSize.Height/900f);
            if(scale<=0)return;
            g.TranslateTransform((ClientSize.Width-1600*scale)/2,(ClientSize.Height-900*scale)/2);
            g.ScaleTransform(scale,scale);
            long elapsed=clock.ElapsedMilliseconds-state.DropAt;
            bool dropping=state.DropAt>=0&&elapsed>=0&&elapsed<CoinCalibration.DropDuration;
            bool allReady=state.Count==4&&!dropping;
            int connected=0;for(int i=0;i<4;i++)if((state.Connected&(1<<i))!=0)connected++;
            TextAt(g,"McPLAYTIME ARCADE",0,55,1600,65,32,Color.FromArgb(116,140,168),true);
            TextAt(g,allReady?"LET'S PLAY!":"INSERT COIN",0,119,1600,112,82,Color.White,true);
            string prompt=allReady?"All four players ready":dropping?"Coin accepted":state.Connected!=15?"Connect all four controllers":("Press the "+Names[state.Count].ToLowerInvariant()+" coin button");
            TextAt(g,prompt,0,229,1600,48,31,allReady?ColourReady:Color.FromArgb(185,201,224),false);
            for(int i=0;i<4;i++){
                float x=89+i*367,y=304,w=321,h=400,cx=x+w/2;
                Color c=Colours[i];
                bool animated=dropping&&i==state.Count-1;
                bool ready=i<state.Count&&!animated;
                bool current=i==state.Count&&!dropping;
                bool lit=current||animated||ready;
                Color accent=lit?c:Alpha(c,100);
                if(lit)for(int a=18;a>=3;a-=3)Line(g,Alpha(c,11),a,x,y,w,h);
                Fill(g,Color.FromArgb(13,19,29),x,y,w,h);
                Line(g,accent,lit?3:1.5f,x,y,w,h);
                Fill(g,accent,x+1,y+1,w-2,5);
                TextAt(g,Names[i],x,y+22,w,42,29,accent,true);
                TextAt(g,"PLAYER "+(i+1),x,y+66,w,36,25,Color.FromArgb(198,209,224),true);
                // Brushed-metal coin door and dark beveled slot.
                float sx=cx-84,sy=y+155;
                using(var b=new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(sx,sy,168,94),Color.FromArgb(98,108,123),Color.FromArgb(26,31,42),90f))g.FillRectangle(b,sx,sy,168,94);
                Line(g,Color.FromArgb(134,142,151),1.6f,sx,sy,168,94);
                Fill(g,Color.FromArgb(5,8,14),sx+29,sy+30,110,28);
                Line(g,lit?c:Color.FromArgb(51,60,78),2,sx+29,sy+30,110,28);
                Fill(g,Color.FromArgb(4,6,9),sx+35,sy+37,98,14);
                // Screw heads and a small indicator underneath the slot.
                using(var b=new SolidBrush(Color.FromArgb(28,34,43))) {
                    g.FillEllipse(b,sx+9,sy+10,8,8);g.FillEllipse(b,sx+151,sy+10,8,8);
                    g.FillEllipse(b,sx+9,sy+76,8,8);g.FillEllipse(b,sx+151,sy+76,8,8);
                }
                if(animated){
                    float t=Math.Min(1,elapsed/(float)CoinCalibration.DropDuration);
                    if(t<.79f){
                        float p=t/.79f;
                        Coin(g,cx,sy-42+86*p*p,56*(1-.34f*p),Math.Abs((float)Math.Cos(t*Math.PI*3)));
                    }else{
                        using(var b=new SolidBrush(Alpha(c,(int)(150*(1-t)/.21f))))g.FillEllipse(b,cx-64,sy+15,128,60);
                    }
                }else if(current&&state.Connected==15){
                    float pulse=(float)(.65+.35*Math.Sin(clock.ElapsedMilliseconds/220.0));
                    Coin(g,cx,sy-36,48,pulse);
                }
                string label=ready?"READY PLAYER "+(i+1):animated?"COIN ACCEPTED":current?"INSERT COIN":"WAITING";
                TextAt(g,label,x+8,y+267,w-16,55,ready?25:23,lit?c:Color.FromArgb(108,123,142),true);
                if(ready)TextAt(g,"✓  READY",x,y+329,w,42,24,c,true);
                else if(current)TextAt(g,"Press coin",x,y+329,w,42,22,Color.FromArgb(190,201,215),false);
            }
            TextAt(g,state.Hint,60,734,1480,54,23,Color.FromArgb(206,215,229),false);
            TextAt(g,connected+" / 4 Xbox controllers connected     •     "+(state.Count-(dropping?1:0))+" / 4 coins inserted",0,799,1600,38,21,Color.FromArgb(135,151,174),false);
            TextAt(g,"Coin = Xbox Back / Select     ·     F2 Settings     ·     Esc Desktop",0,850,1600,30,17,Color.FromArgb(123,136,156),false);
        }
        static readonly Color ColourReady=Color.FromArgb(101,244,174);
    }

    internal static class ControllerOrder {
        static readonly string[] Names={"Blue","Red","Green","Yellow"};
        internal static void Save(int[] slots){
            if(!Valid(slots))throw new InvalidOperationException("Four distinct controller slots are required.");
            string root=LocalSettings.Root;
            // The authoritative file is only committed after all four coins were accepted.
            var json=new StringBuilder("{\r\n  \"version\": 1,\r\n  \"players\": [\r\n");
            var retro=new StringBuilder("# McPlaytime player order; XInput joypad driver only.\r\n");
            var mame=new StringBuilder("<?xml version=\"1.0\"?>\r\n<mameconfig version=\"10\"><system name=\"default\"><input>\r\n");
            for(int i=0;i<4;i++){
                json.Append("    {\"player\": "+(i+1)+", \"color\": \""+Names[i]+"\", \"xinputSlot\": "+slots[i]+"}"+(i==3?"":",")+"\r\n");
                retro.Append("input_player"+(i+1)+"_joypad_index = \""+slots[i]+"\"\r\n");
                mame.Append("  <mapdevice device=\"XInput Player "+(slots[i]+1)+"\" controller=\"JOYCODE_"+(i+1)+"\" />\r\n");
            }
            json.Append("  ]\r\n}\r\n");mame.Append("</input></system></mameconfig>\r\n");
            WriteText(Path.Combine(root,"retrocade-player-order.cfg"),retro.ToString(),null);
            WriteText(Path.Combine(root,"mcplaytime-mame-ctrlr.cfg"),mame.ToString(),null);
            WriteText(Path.Combine(root,"controller-order.json"),json.ToString(),null);
        }
        internal static bool Valid(int[] slots){
            if(slots==null||slots.Length!=4)return false;int mask=0;
            foreach(int slot in slots){if(slot<0||slot>3||(mask&(1<<slot))!=0)return false;mask|=1<<slot;}
            return mask==15;
        }
        static void WriteText(string path,string text,string backup){
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllText(tmp,text,new UTF8Encoding(false));
                if(File.Exists(path))File.Replace(tmp,path,backup);else File.Move(tmp,path);
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        internal static string ApplyRetroArch(string retroBat,int[] slots){
            if(!Valid(slots))return "Retrocade: controller order not verified.";
            if(String.IsNullOrEmpty(retroBat)||!String.Equals(Path.GetExtension(retroBat),".exe",StringComparison.OrdinalIgnoreCase))
                return "Retrocade: select RetroBat.exe in Settings to apply player order.";
            string path=Path.Combine(Path.GetDirectoryName(retroBat),"emulators","retroarch","retroarch.cfg");
            if(!File.Exists(path))return "Retrocade: RetroArch config not found; order saved separately.";
            foreach(var p in Process.GetProcessesByName("retroarch")){using(p){if(!p.HasExited)return "Retrocade: close RetroArch before applying player order.";}}
            string original=File.ReadAllText(path);
            string changed;
            if(!TryUpdateRetroArch(original,slots,out changed))
                return "Retrocade: XInput driver/config not confirmed; order saved, no emulator settings changed.";
            if(changed!=original){
                // Unique backup plus atomic replacement. No remaps, buttons, hotkeys, guns or mouse settings touched.
                string backup=path+".mcplaytime-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".bak";
                WriteText(path,changed,backup);
            }
            return "Retrocade: RetroArch XInput player order saved (auto-configure must be off).";
        }
        internal static bool TryUpdateRetroArch(string original,int[] slots,out string changed){
            changed=original;
            if(!Valid(slots))return false;
            // Do not change drivers, invent indices for a different backend, or edit included configs.
            var driver=Regex.Matches(original,@"(?m)^\s*input_joypad_driver[ \t]*=[ \t]*""xinput""[ \t]*\r?$",RegexOptions.IgnoreCase);
            if(driver.Count!=1||Regex.Matches(original,@"(?m)^[ \t]*input_joypad_driver[ \t]*=").Count!=1||Regex.IsMatch(original,@"(?m)^\s*#include\s+"))return false;
            int seen=0;
            for(int i=0;i<4;i++){
                string pattern=@"(?m)^([ \t]*input_player"+(i+1)+@"_joypad_index[ \t]*=[ \t]*"")([0-3])(""[ \t]*\r?)$";
                var matches=Regex.Matches(original,pattern);
                if(matches.Count!=1){changed=original;return false;}
                int old=int.Parse(matches[0].Groups[2].Value);
                if((seen&(1<<old))!=0){changed=original;return false;}seen|=1<<old;
                string replacement=slots[i].ToString();
                changed=Regex.Replace(changed,pattern,m=>m.Groups[1].Value+replacement+m.Groups[3].Value);
            }
            return seen==15;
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
        bool coreReady=false,pageReady=false,configuring=false,checking=false,active=false,hotkey=false,launching=false;
        readonly PadReader pad=new PadReader();
        string status="",shownVersion="";
        readonly bool setup;
        Panel fallback;
        CoinScreen coinScreen;
        readonly CoinCalibration coins=new CoinCalibration();
        readonly Stopwatch coinClock=Stopwatch.StartNew();
        bool orderVerified=false;
        int[] playerSlots;
        const ushort CoinButton=0x0020; // XInput BACK / Select, mapped to the cabinet coin button in XOutput.
        static void ReadXboxCoins(out int connected,out int pressed){
            connected=0;pressed=0;
            try{
                for(uint i=0;i<4;i++){
                    Native.XState state;
                    if(Native.XInputGetState(i,out state)!=0)continue;
                    connected|=1<<(int)i;
                    if((state.buttons&CoinButton)!=0)pressed|=1<<(int)i;
                }
            }catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
        }
        void BeginCalibration(bool startXOutput){
            if(IsDisposed||coinScreen!=null)return;
            orderVerified=false;coins.Reset();pad.Reset();Post("pause");
            view.Hide();if(fallback!=null)fallback.Hide();
            coinScreen=new CoinScreen(coins,coinClock);
            Controls.Add(coinScreen);coinScreen.BringToFront();coinScreen.Focus();
            if(startXOutput)try{EnsureXOutput();}catch(Exception ex){SetStatus("Controller startup: "+ex.Message);}
        }
        void FinishCalibration(){
            try{
                ControllerOrder.Save(coins.Slots);
                playerSlots=(int[])coins.Slots.Clone();orderVerified=true;
            }catch(Exception ex){
                coins.Reset();MessageBox.Show(this,"Could not save the controller order. Try the four coins again.\r\n"+ex.Message,
                    "Controller calibration",MessageBoxButtons.OK,MessageBoxIcon.Warning);return;
            }
            Controls.Remove(coinScreen);coinScreen.Dispose();coinScreen=null;pad.Reset();
            if(fallback!=null){fallback.Show();fallback.BringToFront();}
            else {view.Show();view.BringToFront();if(pageReady&&active)view.Focus();else if(coreReady){watchdog.Stop();watchdog.Start();}}
            string order="P1 Blue • P2 Red • P3 Green • P4 Yellow — ready.";
            // Apply only to a verified RetroArch XInput config while the emulator is closed.
            // Repeat at launch in case RetroBat regenerated the config after calibration.
            try{order+=" "+ControllerOrder.ApplyRetroArch(settings.RetroBat,playerSlots);}
            catch(Exception ex){order+=" Retrocade configuration not changed: "+ex.Message;}
            SetStatus(order);
            if(active&&pageReady&&WindowState!=FormWindowState.Minimized)Post("resume");
        }
        // Add a native-host action to the existing menu without duplicating its embedded artwork or playlist.
        // The existing navigation arrays are extended so joysticks and keyboard can select it, too.
        async void AddCalibrationButton(){
            if(!coreReady||!pageReady)return;
            try{await view.CoreWebView2.ExecuteScriptAsync(@"
                (() => {
                  if(document.getElementById('controllerOrderBtn'))return;
                  const footer=document.querySelector('.footer');
                  if(!footer)return;
                  const b=document.createElement('button');
                  b.id='controllerOrderBtn';b.className='utility';b.textContent='Controller setup';
                  b.title='Insert four coins to reassign player colors';
                  b.style.whiteSpace='nowrap';b.style.padding='0 .7em';
                  footer.appendChild(b);
                  if(typeof utilities!=='undefined'&&typeof choices!=='undefined'&&typeof choose==='function'){
                    utilities.push(b);choices.push(b);
                    b.addEventListener('focus',()=>choose(choices.indexOf(b)));
                    b.addEventListener('click',()=>choose(choices.indexOf(b)));
                  }
                  b.addEventListener('click',()=>window.chrome.webview.postMessage('calibrate'));
                })();");}catch{}
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData){
            if(coinScreen!=null){
                if(keyData==Keys.F2){OpenSettings(false);return true;}
                if(keyData==Keys.Escape){ToDesktop();return true;}
            }
            return base.ProcessCmdKey(ref msg,keyData);
        }
        internal MenuForm(bool firstRun){
            setup=firstRun;settings=new LocalSettings();updates=new UpdateStore();
            if(!String.IsNullOrEmpty(updates.IncludedMenuError))status=updates.IncludedMenuError;
            Text="McPlaytime Arcade";BackColor=Color.FromArgb(9,16,29);FormBorderStyle=FormBorderStyle.None;
            StartPosition=FormStartPosition.Manual;Bounds=settings.TargetScreen().Bounds;
            ShowInTaskbar=true;Icon=Program.AppIcon;KeyPreview=true;
            view.Dock=DockStyle.Fill;
            Controls.Add(view);
            poll.Interval=33;poll.Tick+=Poll;poll.Start();
            watchdog.Interval=10000;watchdog.Tick+=delegate{watchdog.Stop();if(!pageReady&&coinScreen==null)PageFailed("The interface did not finish loading.");};
            auto.Interval=60*60*1000;auto.Tick+=async delegate{
                if(settings.AutoUpdate&&!configuring&&!checking&&active&&WindowState!=FormWindowState.Minimized)await CheckUpdate(false);
            };auto.Start();
            Activated+=delegate{active=true;pad.Reset();if(coinScreen==null&&orderVerified)Post("resume");else Post("pause");};
            Deactivate+=delegate{active=false;pad.Reset();coins.Disarm();Post("pause");};
            Resize+=delegate{if(WindowState==FormWindowState.Minimized)Post("pause");};
            tray=new NotifyIcon{Icon=Program.AppIcon,Text="McPlaytime Arcade",Visible=true};
            var menu=new ContextMenuStrip();
            menu.Items.Add("Open menu",null,delegate{ShowMenu();});
            menu.Items.Add("Controller setup",null,delegate{ShowMenu();BeginCalibration(true);});
            menu.Items.Add("Settings",null,delegate{ShowMenu();OpenSettings(false);});
            menu.Items.Add("Check for updates",null,async delegate{ShowMenu();await CheckUpdate(true);});
            menu.Items.Add("Exit",null,delegate{Close();});tray.ContextMenuStrip=menu;tray.DoubleClick+=delegate{ShowMenu();};
            BeginCalibration(false);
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
            // With HidHide enabled, the menu itself needs the virtual controllers.
            try{EnsureXOutput();}catch(Exception ex){SetStatus("Controller startup: "+ex.Message);}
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
                if(fallback!=null){Controls.Remove(fallback);fallback.Dispose();fallback=null;}
                AddCalibrationButton();
                if(coinScreen==null){view.Show();view.BringToFront();}
                else {view.Hide();coinScreen.BringToFront();}
                SetStatus(String.IsNullOrEmpty(status)?(hotkey?"Ready":"Use the taskbar or tray to return"):status);
                if(coinScreen==null&&orderVerified&&active&&WindowState!=FormWindowState.Minimized){view.Focus();Post("resume");}
                else Post("pause");
                return;
            }
            if(!pageReady||configuring||!active||WindowState==FormWindowState.Minimized||coinScreen!=null||!orderVerified)return;
            // Explicit allowlist: interface messages cannot run shells or arbitrary paths.
            if(cmd=="launch:0")Launch(0);else if(cmd=="launch:1")Launch(1);else if(cmd=="launch:2")Launch(2);else if(cmd=="launch:3")Launch(3);
            else if(cmd=="settings")OpenSettings(false);else if(cmd=="desktop")ToDesktop();else if(cmd=="calibrate")BeginCalibration(true);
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
            string[] names={"STEAM","RETROCADE","WALL PLAY","MODERN ARCADE","Settings","Desktop","Controller setup"};
            for(int i=0;i<names.Length;i++){
                int n=i;
                var b=new Button{Text=names[i],Font=new Font("Segoe UI",15,FontStyle.Bold),Size=new Size(225,65),Location=new Point(40+(i%3)*245,230+(i/3)*85)};
                b.Click+=delegate{if(n<4)Launch(n);else if(n==4)OpenSettings(false);else if(n==5)ToDesktop();else BeginCalibration(true);};fallback.Controls.Add(b);
            }
            view.Hide();Controls.Add(fallback);if(coinScreen!=null){fallback.Hide();coinScreen.BringToFront();}else fallback.BringToFront();
        }
        void ShowMenu(){
            if(configuring)return;
            WindowState=FormWindowState.Normal;Bounds=settings.TargetScreen().Bounds;Show();BringToFront();
            TopMost=true;Activate();Native.SetForegroundWindow(Handle);TopMost=false;
            if(!orderVerified&&coinScreen==null)BeginCalibration(true);
            if(coinScreen!=null){coinScreen.BringToFront();Post("pause");}
            else if(coreReady&&pageReady){view.Focus();Post("resume");}
            pad.Reset();
            if(coreReady&&shownVersion!=updates.Current)NavigateCurrent();
        }
        void ToDesktop(){Post("pause");WindowState=FormWindowState.Minimized;}
        bool EnsureXOutput(){
            // Reuse the exact existing process; never terminate XOutput when switching apps.
            bool running=false;
            foreach(var process in Process.GetProcessesByName("XOutput")){
                using(process){if(!process.HasExited)running=true;}
            }
            if(running)return true;
            string path=settings.XOutput;
            if(String.IsNullOrWhiteSpace(path))return false;
            if(!File.Exists(path))throw new FileNotFoundException("XOutput was not found. Choose its executable in Settings: "+path);
            if(!String.Equals(Path.GetFileName(path),"XOutput.exe",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose XOutput.exe in Settings.");
            using(var process=Process.Start(new ProcessStartInfo(path){
                WorkingDirectory=Path.GetDirectoryName(path),Arguments="--minimized",UseShellExecute=true
            })){}
            return true;
        }
        static int ConnectedXboxControllers(){
            int connected,pressed,count=0;ReadXboxCoins(out connected,out pressed);
            for(int i=0;i<4;i++)if((connected&(1<<i))!=0)count++;
            return count;
        }
        async void Launch(int n){
            if(configuring||launching||WindowState==FormWindowState.Minimized)return;
            if(coinScreen!=null)return;
            if(!orderVerified||ConnectedXboxControllers()!=4){BeginCalibration(true);return;}
            string p=n==1?settings.RetroBat:n==3?settings.Playnite:settings.LumoPlay;
            if(n!=0&&!File.Exists(p)){
                MessageBox.Show(this,"Configure "+(n==1?"RetroBat":n==3?"Playnite":"LUMOplay")+" in Settings first.","Application not configured",MessageBoxButtons.OK,MessageBoxIcon.Information);
                OpenSettings(false);return;
            }
            launching=true;pad.Reset();
            try{
                if((n==0||n==1||n==3)&&EnsureXOutput()){
                    SetStatus("Waiting for arcade controllers...");
                    var timer=Stopwatch.StartNew();
                    int count=ConnectedXboxControllers();
                    while(count<4&&timer.ElapsedMilliseconds<8000){
                        await Task.Delay(200);
                        if(IsDisposed)return;
                        count=ConnectedXboxControllers();
                    }
                    if(count<4||!orderVerified){BeginCalibration(true);return;}
                    SetStatus(count+" Xbox controllers detected.");
                }
                if(IsDisposed)return;
                if(!orderVerified||ConnectedXboxControllers()!=4){BeginCalibration(true);return;}
                if(n==1){
                    try{SetStatus(ControllerOrder.ApplyRetroArch(settings.RetroBat,playerSlots));}
                    catch(Exception ex){SetStatus("Retrocade: player order could not be applied — "+ex.Message);}
                }
                var psi=new ProcessStartInfo(n==0?"steam://open/bigpicture":p){UseShellExecute=true};
                if(n!=0)psi.WorkingDirectory=Path.GetDirectoryName(p);
                ToDesktop();Process.Start(psi);
            }catch(Exception ex){if(!IsDisposed){ShowMenu();MessageBox.Show(this,"Could not launch the application.\r\n"+ex.Message,"Launch failed",MessageBoxButtons.OK,MessageBoxIcon.Warning);}}
            finally{launching=false;pad.Reset();}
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
                }finally{configuring=false;pad.Reset();coins.Disarm();if(coinScreen==null&&orderVerified)Post("resume");else Post("pause");}
            }catch(Exception ex){
                SetStatus("Windows update not installed — current app retained.");
                if(manual&&!IsDisposed)MessageBox.Show(this,"Could not prepare the Windows update.\r\n"+ex.Message,"McPlaytime updates",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }finally{checking=false;}
        }
        void OpenSettings(bool unused){
            if(configuring||launching||IsDisposed)return;
            configuring=true;Post("pause");pad.Reset();
            int action=-1;
            try{
                using(var dialog=new SettingsDialog(settings,updates.Current,updates.CanRollback,checking)){
                    if(dialog.ShowDialog(this)==DialogResult.OK){action=dialog.Action;Bounds=settings.TargetScreen().Bounds;}
                }
            }finally{configuring=false;pad.Reset();coins.Disarm();if(coinScreen==null&&orderVerified)Post("resume");else Post("pause");}
            if(action==0){try{EnsureXOutput();}catch(Exception ex){SetStatus("Controller startup: "+ex.Message);}}
            if(action==1){var task=CheckUpdate(true);}
            if(action==2){
                try{if(updates.Rollback()){SetStatus("Restored version "+updates.Current);NavigateCurrent();}}
                catch(Exception ex){MessageBox.Show(this,ex.Message,"Rollback failed");}
            }
            if(action!=2&&coreReady&&shownVersion!=updates.Current&&WindowState!=FormWindowState.Minimized)NavigateCurrent();
        }
        void Poll(object sender,EventArgs e){
            int connected,pressed;ReadXboxCoins(out connected,out pressed);
            // Any observed disconnect invalidates the session. Do not interrupt a running game;
            // require the coins again when the launcher is brought back.
            if(orderVerified&&connected!=15){orderVerified=false;SetStatus("Controller connection changed — recalibration required.");}
            if(!orderVerified&&coinScreen==null&&active&&!configuring&&!launching&&WindowState!=FormWindowState.Minimized)
                BeginCalibration(true);
            if(coinScreen!=null){
                if(!active||configuring||WindowState==FormWindowState.Minimized){
                    if(connected!=15)coins.Update(connected,0,coinClock.ElapsedMilliseconds);
                    coins.Disarm();return;
                }
                coins.Update(connected,pressed,coinClock.ElapsedMilliseconds);coinScreen.Invalidate();
                if(coins.Complete)FinishCalibration();
                return;
            }
            if(!settings.Controller||!active||configuring||launching||!pageReady||WindowState==FormWindowState.Minimized){pad.Reset();return;}
            int command=pad.Next();if(command!=0)Post(PadReader.Message(command));
        }
    }
    sealed class SettingsDialog:Form {
        readonly LocalSettings settings;
        readonly TextBox retro,lumo,playnite,xoutput;
        readonly ComboBox display;
        readonly CheckBox startup,controller,update;
        readonly Screen[] screens;
        readonly PadReader dialogPad=new PadReader();
        readonly System.Windows.Forms.Timer dialogPoll=new System.Windows.Forms.Timer();
        readonly System.Collections.Generic.List<Control> nav=new System.Collections.Generic.List<Control>();
        internal int Action{get;private set;}
        internal SettingsDialog(LocalSettings s,string version,bool rollback,bool checking){
            settings=s;Text="McPlaytime Arcade Settings";Icon=Program.AppIcon;Font=new Font("Segoe UI",10);StartPosition=FormStartPosition.CenterParent;
            FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;MinimizeBox=false;AutoScaleMode=AutoScaleMode.Dpi;ClientSize=new Size(720,578);
            Controls.Add(new Label{Text="McPlaytime Arcade",Font=new Font("Segoe UI",17,FontStyle.Bold),AutoSize=true,Location=new Point(22,14)});
            Controls.Add(new Label{Text="Windows app "+UpdateStore.HostVersion+"  •  Interface "+version+"  •  Steam Big Picture",AutoSize=true,Location=new Point(24,52)});
            retro=AddPath("RETROCADE — RetroBat executable or shortcut",s.RetroBat,79);
            lumo=AddPath("WALL PLAY — LUMOplay executable or shortcut",s.LumoPlay,145);
            playnite=AddPath("MODERN ARCADE — Playnite fullscreen executable",s.Playnite,211);
            xoutput=AddPath("XOutput — executable (starts with McPlaytime; optional)",s.XOutput,277);
            Controls.Add(new Label{Text="Menu display",AutoSize=true,Location=new Point(24,346)});
            screens=Screen.AllScreens;display=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Location=new Point(163,343),Width=526};
            display.Items.Add("Primary display (automatic)");foreach(Screen sc in screens)display.Items.Add(sc.DeviceName+"  "+sc.Bounds.Width+" × "+sc.Bounds.Height+(sc.Primary?" (primary)":""));
            display.SelectedIndex=0;for(int i=0;i<screens.Length;i++)if(screens[i].DeviceName==s.Display)display.SelectedIndex=i+1;Controls.Add(display);nav.Add(display);
            startup=new CheckBox{Text="Start McPlaytime when Windows signs in",AutoSize=true,Location=new Point(24,384),Checked=s.Startup};
            controller=new CheckBox{Text="Enable arcade controller navigation",AutoSize=true,Location=new Point(24,413),Checked=s.Controller};
            update=new CheckBox{Text="Automatically check for approved interface updates",AutoSize=true,Location=new Point(24,442),Checked=s.AutoUpdate};
            Controls.Add(startup);Controls.Add(controller);Controls.Add(update);nav.Add(startup);nav.Add(controller);nav.Add(update);
            var check=new Button{Text="Check for updates",Location=new Point(24,481),Size=new Size(182,34),Enabled=!checking};check.Click+=delegate{Save(1);};Controls.Add(check);nav.Add(check);
            var back=new Button{Text="Restore previous version",Location=new Point(220,481),Size=new Size(201,34),Enabled=rollback&&!checking};back.Click+=delegate{if(MessageBox.Show(this,"Restore the previous interface and skip the current update?","Restore previous version",MessageBoxButtons.YesNo)==DialogResult.Yes)Save(2);};Controls.Add(back);nav.Add(back);
            var cancel=new Button{Text="Cancel",Location=new Point(464,529),Size=new Size(105,34),DialogResult=DialogResult.Cancel};Controls.Add(cancel);nav.Add(cancel);
            var save=new Button{Text="Save",Location=new Point(582,529),Size=new Size(105,34)};save.Click+=delegate{Save(0);};Controls.Add(save);nav.Add(save);AcceptButton=save;CancelButton=cancel;
            Controls.Add(new Label{Text="Joystick: move  •  A: select  •  B: cancel",AutoSize=true,Location=new Point(24,536),ForeColor=Color.DimGray});
            dialogPoll.Interval=85;dialogPoll.Tick+=DialogPoll;
            Shown+=delegate{if(settings.Controller){check.Select();dialogPad.Reset();dialogPoll.Start();}};
            Activated+=delegate{dialogPad.Reset();};
            FormClosed+=delegate{dialogPoll.Stop();dialogPoll.Dispose();};
        }
        TextBox AddPath(string name,string value,int y){
            Controls.Add(new Label{Text=name,AutoSize=true,Location=new Point(24,y)});
            var box=new TextBox{Text=value,Location=new Point(24,y+23),Width=546};Controls.Add(box);
            var browse=new Button{Text="Browse...",Location=new Point(584,y+21),Size=new Size(105,28)};
            browse.Click+=delegate{using(var fd=new OpenFileDialog{Title="Choose application",Filter="Windows application or shortcut (*.exe;*.lnk)|*.exe;*.lnk",CheckFileExists=true,DereferenceLinks=false}){if(File.Exists(box.Text))fd.InitialDirectory=Path.GetDirectoryName(box.Text);else fd.InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);if(fd.ShowDialog(this)==DialogResult.OK)box.Text=fd.FileName;}};
            Controls.Add(browse);nav.Add(box);nav.Add(browse);return box;
        }
        void DialogPoll(object sender,EventArgs e){
            if(Form.ActiveForm!=this){dialogPad.Reset();return;}
            int command=dialogPad.Next();if(command==0)return;
            if(command==4){DialogResult=DialogResult.Cancel;Close();return;}
            Control current=ActiveControl;
            if(command==3){
                Button button=current as Button;if(button!=null){button.PerformClick();return;}
                CheckBox toggle=current as CheckBox;if(toggle!=null){toggle.Checked=!toggle.Checked;return;}
                if(current==display&&display.Items.Count>0){display.SelectedIndex=(display.SelectedIndex+1)%display.Items.Count;return;}
                return;
            }
            if(current==display&&(command==-1||command==1)){
                if(display.Items.Count>0)display.SelectedIndex=(display.SelectedIndex+display.Items.Count+command)%display.Items.Count;
                return;
            }
            int index=nav.IndexOf(current),delta=(command==-1||command==-2)?-1:1;
            for(int j=0;j<nav.Count;j++){index=(index+delta+nav.Count)%nav.Count;Control next=nav[index];if(next.CanSelect){next.Select();return;}}
        }
        void Save(int action){
            string r=retro.Text.Trim().Trim('"'),l=lumo.Text.Trim().Trim('"');
            foreach(string p in new string[]{r,l,playnite.Text.Trim().Trim('"')})if(p!=""&&(!File.Exists(p)||!(p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||p.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)))){
                MessageBox.Show(this,"Choose an existing application or shortcut, or leave it blank until installed.","Check application path");return;
            }
            string x=xoutput.Text.Trim().Trim('"');
            if(x!=""&&(!File.Exists(x)||!String.Equals(Path.GetFileName(x),"XOutput.exe",StringComparison.OrdinalIgnoreCase))){
                MessageBox.Show(this,"Choose the existing XOutput.exe, or leave it blank to disable automatic startup.","Check XOutput path");return;
            }
            try{
                settings.XOutput=x;settings.SetStartup(startup.Checked);settings.RetroBat=r;settings.LumoPlay=l;settings.Playnite=playnite.Text.Trim().Trim('"');
                settings.Display=display.SelectedIndex>0?screens[display.SelectedIndex-1].DeviceName:"";
                settings.Controller=controller.Checked;settings.AutoUpdate=update.Checked;settings.Save();
                Action=action;DialogResult=DialogResult.OK;Close();
            }catch(Exception ex){MessageBox.Show(this,ex.Message,"Settings could not be saved");}
        }
    }
}


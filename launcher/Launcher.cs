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
        internal const string HostVersion="1.0.15";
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
    // Offline Foley sample, timed to the token meeting the coin slot. No audio
    // service, WebView permission, network request or extra installer file needed.
    internal sealed class CoinDropSound:IDisposable {
        readonly MemoryStream wave;
        readonly System.Media.SoundPlayer player;
        internal CoinDropSound(){
            try{
                wave=new MemoryStream(WaveBytes(),false);
                player=new System.Media.SoundPlayer(wave);
                player.Load();
            }catch{/* Audio is optional; never block the controller gate. */}
        }
        internal void Play(){
            try{if(player!=null&&player.IsLoadCompleted)player.Play();}
            catch{/* Missing or unavailable audio output must not affect input. */}
        }
        public void Dispose(){
            if(player!=null){
                try{player.Stop();}catch{}
                player.Dispose();
            }
            if(wave!=null)wave.Dispose();
        }
        internal static byte[] WaveBytes(){return Convert.FromBase64String(WaveBase64);}
        const string WaveBase64=
            "UklGRsZ/AABXQVZFZm10IBAAAAABAAEAwF0AAIC7AAACABAATElTVBoAAABJTkZPSVNGVA0AAABMYXZmNjEuNy4xMDMAAGRhdGGAfwAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAD/////AAD/////" +
            "//////////////////////////////////////////////////////////8AAAAAAAAAAAAA/////////////////////wAA//8AAP//AAD//wAA//8AAP//" +
            "AAD//wAA//8AAP//AAD//wAA//8AAAAAAAD//wAA//8AAP////8AAP//AAD//wAAAAD//wAAAAD//wAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAQAAAAEAAAABAAEAAQAAAAEAAAABAAAAAQAAAAAAAQAAAAEAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAABAAAA" +
            "AAAAAAAAAQAAAAEAAQABAAEAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAQAAAAEAAAABAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAEAAAABAAAAAQAAAAEAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAEAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAQAAAAAAAAAAAAAAAAAAAAEA" +
            "AQAAAAAAAQABAAEAAQABAAEAAAAAAAAAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAAAAQAAAAEAAAABAAEA" +
            "AQAAAAEAAQABAAEAAQABAAEAAQAAAAEAAAABAAAAAQAAAAEAAAABAAAAAAAAAAAAAAAAAAAAAQABAAEAAQAAAAEAAAABAAAAAQAAAAAAAQABAAAAAAAAAAAA" +
            "//8AAAEAAQABAAEAAQABAAAAAQABAAAAAAABAAAAAAAAAAEAAQABAAEAAAAAAAEAAQAAAAAAAAAAAAAAAQD//wAAAQAAAAAA//8AAP//AAAAAAEAAQAAAAEA" +
            "AAABAAAAAAD/////AAAAAAAAAAAAAAEAAgABAAEAAQABAAEAAQACAAEAAQABAAEAAQABAAAAAQACAAAAAQABAAAAAQABAAEAAAABAAIAAAABAAIAAQACAAAA" +
            "AQAAAAAAAQD/////AAAAAAEAAQAAAAEAAAD//wAAAAAAAAAAAAAAAAAAAQAAAAEAAQABAAEAAQACAAIAAQAAAAAAAQACAAEAAQAAAAAAAAABAAEAAQABAP//" +
            "AAAAAAEAAgACAAAAAAD//wQABAD///z//f8EAAIA//8CAPv/+f8KAAgAAgD4//7//P/7/wYA8//z/xIAEAAWAAAA9v/3/+r/AgD3/wgAHgAVAAcA8P/v//X/" +
            "/v8SAOf/+f8TAAEA3f8FAMT/CQBmAPf/EQD5/zoACAD9/7//tP8CABgAPQC0//P/PAA9AFwA7v+x/5H/vf+T/3UAhgBFAL8Ag/9JAFP/EP8Z/yABmwC//7sB" +
            "H/8AAOz/wf42/y8A7v+/AFb/ZQBWAYYBEQKg/hT+Pv0IAKj/hP8aAqUAiACYAc39Sv/PA8786v0SA/L9Rv8Z/+YA8AAUAP8B2f7CABMCbAHN/QP8G/6wAKf/" +
            "dgM0/kUAXAKj/58AOP6KAb8AhQIl+2//rv7O/OkBGANwBHb+zPsL/vwCpgD4AC7/I/62AJ4AgABB/nIB2wILAtL+TvvZ/tL/MgL2/yb9mwD0A/D+Lf/LA1n8" +
            "R/9CAdP/PAIx/9H/Z/+7AbIDK/ua/a0AxAAJA07/+QFS/sT+jwLB/WoA+QDF/wkA9f5aAXEGTgT6/fn9j/11ANICiQIWARf8ZwBTAK//wgJVAr0C/QFcA/0E" +
            "y/y6+jX7KAEQA07/twOlAM4ExAKu/Fn4PxSDDl/3xORUAx4FOxvqDjLfYRZK9rIU/PSC6abxv+bFFRAPdPjrCD8MUBJT+LD/Zfn++7QOCP6t7Dr3X/Qr/TgI" +
            "pA0/IRMAXvgc+NLqh/Wi/bj/pA15Azf78PruAQn/jf/P/1j5KvrdBnz+4PzTCZAEB/w7/Iz7wgNQC14N+AnpAor8iPgZAhsEw/5c+R/14PqW/ov+DvuQ/fD9" +
            "+ACeArkIhBFGAvP5xPYF/If9RAS0CC4Jmw7uAzMAp/83/nEB7f+j+2f1AfuI/98BpAm+AzX9B/9d/QAC+QJ4ARQBfvrY/LD7e/nT/QUB2v1J/TT0GPZgByoI" +
            "fQD6+/L/rwSaBxAGwAMV/8b+9gCu+kn5GP3iBaICUP5iA5ABWgPK/ZECSwLUAnoKEv308MTz0/v1A7oBwP3m+Sj46/qeAFsG2wkoCLECEAJWAZ74cfoj/34B" +
            "XAKH/ecB3AYPBWEBeP2Y+bn3WvnN/P3/nftM+v/40PrjAp4J1gY4BiQDQQBuBFwJUQT6AH7+P/1NA3P+l/6cA/n80f0b/dj7XAHG/bj7If4l+lT5/v51/uX+" +
            "PwFhA1cDJwIU/zv91gDsAfkD7P8C+zL6Af3HA1oE1wEH/bT5af1RAOf85/v4AM0CVQMBASr6J/2fAccEhAgjAxz+Fv8l/+YBGwOwAAYAYQXQBKgA/P4o/bL+" +
            "v/18/54AwPxc/Hf/WPu7+hb/qf4f/p8Aqf5yAXj/pPulADYBLP/u/h37V/+VAYj+ivtk+Nb64f8TAT4CjAQYBckDVQDsAPkImge8/1r/SwRoB9UBJgB7/eP8" +
            "jQQ8BmsAR/8nAKb9WPrm/HT/hf9Z/ub6bv5D/Db4Lf0O/Gb+JgNZ/vb9vfz2/TkBoQBJ/3gAN/7g/ScCUwV/Bcz/Yv6B/RwEdAagAhYATf6w/on+FAHv/rn9" +
            "0AAWA+0BS/7J/+T9uPpP/oj+hAGRBhX+Ff4jA+H/GALeBOEC3/+o/hv+c/u5/dEBnQJQA2EBk/6w/Hz7fQHd/8H+ZwBX+1L6EfnF+iP9c/5vAgsAAf1U/mD/" +
            "VQAKACn+SQGuAcoBLwNQAtUCZQRhBYAGsAZHBsgD5AKaBCYDBQQ0BV4BYAFRAi8DQgGC/SP8kfsg/lH/m/rc+G/7/vo4+Wb6Rvk++RD7IvpB/Ir8l/v0/Er9" +
            "jv/2/7QAzwGYAbEC+AIzBBQE3AKLA2sFGAWJBGMGjQaPBFABgQIXAocBqwNPAZ0AG/7j/Mn+AP5s/nT+7/7S/8D9U/wc/Fv74/00AK7/tf46/kr/eQDuATYC" +
            "lwC//5L+5P4YAAgAzwDHAFz/N/3H+nr7rP2x/jUA2QCiAckCDgEC/yH/5f9VAVQD4ARTBNECPgLIAv4DDQWRBQEElQKAArsCRwOtAwgDtwFDAPP/YP9y/fr8" +
            "Xv+u/0b8m/vr+S35Jfve/P799/wq/VP++v6P/h/+9v3r/bj+Uv6J/7z/Lv+8AAsCwgIgA/oDUAOcAc0Awv/KAHACdAK6AOv+8f6SAcUEDgXSAzADYQJcAQUA" +
            "EP82/8wAqAFAAAMCuQE3/zf/r/48/tT9J/6D/dz8WP2j/gD9q/q3/X3/9f+pACz/yf1j/gP//v8bAkkCvQHYAc8B4AFnAbsAowAFAHYAcgGMAdYBmQG7AacB" +
            "0AF7ALkAiwEZAGf/r/5r/7L/tf/+/6YAFACj/vD/9gCB/83+mv4T/nv//P8w/1T/6f9uAGoA+ABuACUAQv/O/ZX+tP4R/nD/Wv98/nr+Yf39/cT94/0YAMb/" +
            "Iv5v/Qj+y/7TAHsC8AFfAaYA9f/2AOUBcQLRAqUCvALYAl4DHgTgA48C3AEAAmIBXAAK/0H+vP7B/vL+Bf9u/sb9nP3k/IP8Ev0v/Qn+Jf7i/e799P0W/y4A" +
            "nADOAOn/k/99/4AARAGNAYACTAJrAsQC5QKJAl0BzQDZAHoAEADA/zUAegDD/yX/Hv/6/t3+W/8P/9n+fv93ACYBhAFyAbgARQCuABEBxABMAJ3/fP8GAC8A" +
            "fv8z//X+Ef89/1r/hf5E/vH+wf6i/vj9O/6g/pH+ev+c/9n+y/40/7z/zAAJAYwAjP+U/1QADwFrAdIBgAJBA2MDNAJ0AfABCgITAqEB7gCrABwBmgE9AXUA" +
            "BP8u/hj+lP6E/2T/s/7R/uT+rf7z/Y79FP5S/vP+P//w/rL+8/4z/4gARAGuAIAAEABr/xb/9P6H/s3+oP9nANYA9wAAAbAAMwEHAv0B+gFKAjsCoQLsAucB" +
            "0wDaAO4A0QC9AD8A6P+B/3L/2/+cAK4AqP+e/vH9Tv7K/hf/Rv+Z/jH+A/7M/ln/0f7l/sL/h/8w/3b/df/b/08ANAAbAJgADQFnAAMA///N/2X/l/9qAFAA" +
            "0P+3/17/h/8MAHgAnwCGAEQA5v8kAMEAcwGmAYABFQG3APgAngE9AtUBXgEZAc4AmgDn/37/pv8gAF8ADwBY//z+JP+a/sj9pP3Y/c39zP0K/hH+Pv5U/iv+" +
            "i/4m/1P/Xf9+/yoAhwCTAAgBMgEqAQABSAHNAf4BKAL/Ac4BDgI1AsoBeQF3AVcBrwA/AOv/l/91/0X/QP9L/zb/7v4B/9f+jf6R/or+D/8i/xH/RP/C/zwA" +
            "OwAHAOv/5P/N/wkACADQ/7T/vP/S/7j/pP/S/+n/rP/N/6z/WP8f/x//nf/i/9H/y/+t/9//GgAeAFkA8gBDAdkAmADgACIBlgG3AbkBtQFBAUYBbQFDASkB" +
            "4AA7AMP/qv9R/zn/6f6w/n7+GP4o/mr+cP4I/hL+RP5Q/of+uv4B/2L/e/+V/5r/sv/H/zoAtwC4AJgAfADOACcBbAF3AUgBJQHJALMAwgCXAHAArgChAG8A" +
            "kACxAFYA0P/R/7L/tP8aAEUAUgCIAFkASACEAFAAyP9w/2T/M//f/gH/OP8y/xX/Av8k/zL/K/9H/1r/G//V/gD/P/8P/9/+Of+p/7b/wv/a/xIAXwC9AA8B" +
            "WgGNAbYBkgFpAVsBaAFeAWwBjgGjAaQBXwEDAcAAlwBPABcAEQD//+f/lf9//6L/lP9W/x7/1v7B/sL+zv77/hL/B/8P/zf/R/90/1//N/8r/y3/Lv9g/7b/" +
            "4f/f//f/+//j/wYAOwA4AIYA9wDQAKsA9wBMAX4BlAF5AT8BKwE4AXMBfQFwATQBsQBIABoAOABZAF4AVQAhAL3/xP/Z/5D/OP/o/qL+dP5j/j/+4f25/eL9" +
            "+/0W/iL+HP5f/sv+Gf8t/4P//P9ZAJEAnAB6AI8AsQC/ABUBSwFAAVABeQGUAasBwwG2AXcBJAHiAJ8AsQD8AOkAfwAwAA0A1//O/5X/Ov8U//3+rv6u/gP/" +
            "KP8r/0D/Vf8b//T+8P4M/z//Yf9a/y3/R/+B/4X/hv+B/0j/Nv9w/8H/FABNAJ0ArwCUAI8ApwDeAP0AHAE2ARQBCgEZASwBaQGcAYkBMQEbATsBNQEPAf0A" +
            "xQBzAFkAMgDP/6L/kf83//j+zP56/lf+ev6L/nD+Rv5W/nP+v/4X/yv/Hf8t/1//nP8EADAAUAB/AIYAvgAJASIBFAH9AOwA6wD5ABsBMgEzARoB7gDhAKwA" +
            "kgCIAG8ASwDt/7j/f/9s/5r/xv+h/3X/e/+P/67/pv/D/73/n/+b/43/gP+o/+b////k/+H/1/+v/7b/pf+e/6P/pf+0/7z/u/+2/8X/1/8FADwARgBjAJEA" +
            "jwC2AP0AGwELAfcA0gDaAOgAkQBuAIMAfABbACwA/v/d/97/x/+d/33/Wf9Y/3b/kP92/1r/ZP9g/1z/Zf9y/4f/mv+b/8v/AgATAB4AFgAWABgAMgBgAIIA" +
            "mQCMAHIAdgBaAEwAYABgAF4ATgBFADUALgAyADYAOAAmAAwA3P/M/9v/4P/a/+f/6f/h/wEABwAAAAUA9v/w/97/0v/Y/9X/4v8MACAAEAAPABQAJwBLAFEA" +
            "PAA9AB4AEAAbAAUAFAAYAP//5//L/8b/yP/U/+z/8f8LAAQA7P/l//j/EQAAAAcA+f/k//j/AQDz//D/8P/7//P/5v/w//L/CwAeACcAIwAeACYAGwAxAEMA" +
            "VwBgAF0AXABcAG0AbwB7AIYAdwCEAJYAegBiAFkAPQAiACIA8P/D/8//yf+x/4P/ff96/4L/k/+L/33/Vv9N/1r/aP+V/67/v//U/+L/7v/u/+X/AgA0AFYA" +
            "bQBtAHAAiQCiALkAxgC1AI8AfwB4AH0AZAA7ADUANAA0AEYAVQBNAFQAcgBtAGcAUQAqAC8AMQAaAAAA6P/C/7D/l/+N/5v/fP9g/07/O/8y/yX/Iv8x/0b/" +
            "bP+X/6v/vv+8/73/1v/v////AQAVAEMASQBOAH8AlwC+AOQA7QD8AAAB/gD5AOMA6wD1AOAA2wDYAMIAmACBAF0AEADU/6H/ff9U/zv/Kf8E/+f+4v7W/t/+" +
            "9/7//g7/If83/1H/cv+Z/8X/5v8AAB8ALwBDAEgASgBNAF8AawBoAHgAkwCtAL8AzgDYANsA8ADwAN4A3QDfAN0AwgCpAK4ApQCMAG0AOAAQAPT/8P/f/6r/" +
            "gv9m/1X/Sf9G/zn/Kv8r/yT/Ef8H/wb/Df8o/z//Wf9p/3b/kP+o/8P/4P/2/wMAEwAvAGIAgwCkALkAygDqAPsAAwENAQ4BBAH4AOgAyQCmAKYAlACHAIIA" +
            "cABLAD0ALQAWAO//vf+m/6z/pP+S/4f/Z/9L/zj/Lv8r/xz/Df8F/w7/Ff8h/0H/Tf9r/5L/q//D/9f/5v8MADYAUwBkAIYApACrALkAywDUAMsA2gDvAPkA" +
            "8QDwAN8AwgC6AKEAlQCFAG0AUQAzAAgA9//3/9v/yf+4/5L/cP9h/1n/S/8+/zz/Pv9R/1X/Vv9i/2j/YP9z/3z/h/+e/7n/3v8AABwANABOAGgAeACNAJkA" +
            "nACqALkAvgDEALgArwCqAKoApQCIAH4AaABNADcAKgAaABsAGgAEAPX/4f/J/8T/v/+2/7r/uv+0/7n/uv/D/9T/zf/A/6//p/+d/5L/l/+b/5j/kv+c/6z/" +
            "wv/V/+D/5v/z/wgAEQAqAD0AUgBmAHQAfQCHAJUAkACSAJMAiwCAAHwAfgCBAIUAfwB9AG8AYABQAEcANAAZAP3/3P/O/8X/u/+s/6D/jv+J/37/ef91/3j/" +
            "cf9n/3H/c/+A/5H/rf/H/9f/7v8CABQALwBIAFMAYwBnAG0AcgB2AIAAdwByAGsAbABpAF8AUgBEAEIAPwA4ACUAGwAeABcADAD4//L/6v/d/9L/xP/O/97/" +
            "2P/R/8n/xf+8/7j/yf/U/9n/2P/N/87/1v/d/93/6v/2//b/9/8AAAwADQAXAB8AJwAyADEAMwAyACwANwA6AEEASgBLAFQAWABWAFcASwA/ADAAIwAdACAA" +
            "KwAsAC0AKQAeAB4AFQALAP7/6f/d/9T/yP+5/7L/sv+y/7H/ov+Z/5r/n/+p/6n/uf/H/9P/7P8AAAYACgANAB0AKgAwADkAQABFAFMAXQBfAGcAaQBiAFYA" +
            "RABDAD0AMQAeABwAIQAXABsAEQAYACEAEgANAAAA9P/3//P/7f/s/+n/4//b/9T/zv/J/73/vP++/8P/1//T/9T/3P/b/+j/9v/v/wAACAAGAAwAEQAUABEA" +
            "FgAXABQAEwANABAAEAAVABEACQD8/wkADwAMABkAHwAtACwAJwAoAC8ALgAyADwAQAA5AD0AOgA3ADUAMQA5ACsAJgAqACMAFAAIAAUABQAJAAMAAQD+//7/" +
            "+//y/+//5f/T/87/yP/E/8H/vf/C/7//wf/J/8z/1v/k//P//v8DAA8AGwAgAC4AMgA4AEIASABXAFsAUgBXAFAATgBQAEgAPwA7ADUAKQApACEAFQAQAAcA" +
            "+f/3/+v/4P/b/9b/1f/V/9P/0P/d/+T/5P/o/+v/7P/y//D/9P8BAPv//v8FAAwACwATABUAFgAaABEAEgAUAA8ABQALAA0ADAAUABwAFQARAA8AIAAmACcA" +
            "MAAtADUAPwBAAEQARgBDADsANQA8ADEAJQAcABUAFgAMAAcA/f/w/+7/6P/b/9H/v/+z/6j/p/+Y/53/pf+j/6T/ov+u/7L/xP/Q/9j/8f8FAAwAGwAuADcA" +
            "QABIAFoAYQBgAGYAYQBjAGgAawBkAF8AVQBHAD0ANwAsAB8AEgADAPX/4//S/8v/v/+8/7n/rP+r/7D/q/+y/7v/w//E/8r/yv/I/9L/4//s//L/7//q//T/" +
            "+//+/wgAFwATABIAFQAYAB8AJAAtADIAMgA2ADsAPgBFAEQAPwA/AD4AQwBEAEQASgBEAEMAOgA0ACoAHAAYABEACQD//+3/4v/h/9P/zf/K/8j/vP+1/7P/" +
            "rf+p/6j/oP+l/6v/tP+y/7n/v//L/9n/4P/0////DwAiADQAPwBFAFMAXABfAF8AXABbAGMAZwBjAF4AVABOAEUAPQA2ACwAHAANAPz/9v/u/+j/4f/Y/9P/" +
            "y//C/7z/w//B/73/v/+//8X/x//D/8//1v/l/+//9v/6//j/9f/6/wIADAALAAgAEgAdACEAHAAhACgAKAAsAC8AMgAyADwAPwA1ADMAMAAmACEAJwAeABkA" +
            "EwAEAPn/7f/w//z/7//r/+//5f/U/8X/yf/I/83/zP/H/8P/yf/Q/8f/x//N/8z/zv/R/9v/4f/g/+T/6v/y//r///8EAA8AIAAsADgAQQBEAEUATgBPAFAA" +
            "SABGAD8ANQA5AD0AMgApABwADAANAAUACAD+//D/4v/g/97/y//F/7v/sf+y/7j/w//B/7v/vf+5/7n/wv/K/8b/0P/Z/9n/3//h//L//P8EABIAGAAnADEA" +
            "NgA6AEsASQBKAFcAVwBRAE8ARQBEADUAKgAlACkAKAARAAUA9v/r/9n/2P/O/8T/w/++/8v/y//F/8P/wf/C/8H/wP/H/8r/xv/U/9j/4//v//v/AQD//wsA" +
            "DgAVABoAHQAiACUAIQAiACAAHQAgABUAGgAcABsAHwAmACIAHQASAA0AFAANAAcA///0//H/5v/n/+T/3//l/+f/4v/a/9H/zf/I/8//xf/E/8r/x//E/8P/" +
            "xf/K/9P/0f/V/97/5//o//L//P8HABUAFQAZACEALAA0ADMANAA7ADUAKgAyADMALwApADEAJwAbAB0AGAAJAAcA9f/x/+7/3//V/9D/zf/G/8f/xf++/7v/" +
            "sf+5/73/u//A/8T/yP/P/83/1f/f/+v/9//1//3/BAARABgAGQAgAB8AJwAsAC8AKwAfABsAIAAdABsAJwAjABwAGwAQAA8AEQAOAAoABAALAA0ADQAIAPv/" +
            "AAABAPj/7//l/+v/6f/v/+n/4v/f/9r/4//l/+L/4//m/+P/3//v//P/8//2//L/8P/z//b/AQALAAkACQAVABIAFAAVABQAEQAXABUAGAATAA0AEQAUABIA" +
            "GgAQAAwAFAALAAoABgAGAAEA/v8BAPv/9v/0/+7/7v/q/+f/5f/h/9//4//Z/+H/4P/e/+P/6P/v//b//v/+//r/+v/+//f/+f8LAAoABgALAAsAEwASABEA" +
            "EgAYACAAEwATABIACwAPAA4ADwAMAAcAAwD+/wcAAAD1//L/7f/r/+n/4v/f/+D/2f/Y/9v/4//n/+n/9f/6//b/+f/1/+//9f/v/+//8//x//7////8//3/" +
            "//8FAAcADwAPAAsAEQAZAB0AHgAgACUAKQAkACEAHgAeACQAIgAPAA0ACgAGAAAABAABAPz/+//0//H/8//y//P/7P/o/+j/4v/d/+P/3//h/+X/4P/q//D/" +
            "8//2//L/8P/r//P/+P/z//L/7v/u//b/+f/+/wUACQASABYAHAAgAB8AHAAfABcAFgAaAB0AGQAXABoAEgATABMACgAEAAQA///8/wIA/v/4//z/9//7/+z/" +
            "7f/6//L/9//3//b/8f/y//X/9v/2//j//f8DAAYA+/8AAAsACQALABAAGgASABMABwAJAPz/CwARABMAIwAhACgAFgAnACMACgAPAOn//f8FAOP/AAAhABgA" +
            "9//8//v/AwAaABMAFQD//wYAAgATAC0AHQAaAPP/BAARAAQACAAHAAUACgAKABIAIQA1ACwA+v8SABUAGwAmAAoA7v/c/+j/+v/t/9z/+//o/+X/6P/u/xwA" +
            "IgAaABsACwDy//L/9P/0/+7//f8JAO7/BwD+//T/AwARAB8ABwD2//r/EAAjABAAAQACAAoADgABAAYAFQACAAwAEQAAAAMABQAOAAAA9f8HABMAEQAiADwA" +
            "NQBBAEUALwApABAACwAPABEACQAKACUANwA8AEcAOAAuABgADQDq/9z/AAARADAAAgD8/xMAGAASAPr/7//O/+r/7//5/wcA8P/n/+T/8f8CAPv/+//w/+n/" +
            "+v/x/+7/+P8BAPT/6v/0//3/EwAXACUALAAbAA0ABAAKADMARgBjAGQAMQAsAA4A9/8iAGMAiQBsADYABgAKACAAIwBJAE0ASgBJABsA+P8BAAQABAAoAAcA" +
            "tf+h/8//EgAJAP7/mP+K/wYAAQDK/9b/7P8qAPr/lf98//z+Xv/e/xcAKwADAOb/1f/y/xUAbAC/AKMAFQC//0v/iP/6/58AZQGwASIBTQCv/2b+gP69/sz/" +
            "eQHlAYgBpf+D/8/+lf6qAIkAuwEhAQ/+Of5p/z4ASwAdASsBYACn/0/+Zv7E/gYATwG+AqsD6QHF/+P8l/ye/fz9Tf8vAegCHgSvA9kBzQA4AokB9P1X/if/" +
            "Tf+9ART+n/jD+hz8KwLO/7oA2QBf/i3+Fv8zAg8DNAJ7BrsHvAIF/rz86v/S/soAfwHTAGEABwBg/N38M/xX/en5Fvms/24BfwWxBE8BAwL9A8oAHPrf+GgA" +
            "Wf9u/YYATv1vAU0ARAH0AiMG5QggBzQCsPwp/+X6ofaU93P/1QNmA1L8a/mY9mz1ef5iBxkKkQdwAdT5Cvee+Ib8MgEuCLEJgQpKCfoDzvrJ+LH8M/rNAE8D" +
            "awJrA+b7FfwWA1YJmwt1CRUHEAbNBv0AtveK92f46vzI+uL5xPtn+oP+HgD9+3b6ZPxFAZUFGgRw/Df2HPVB+f38h/wqAKoEPQmnCR8BB/xz/ngBOv82/Lr3" +
            "E/3pBYsG/AZaCkoHGgJw/23+Xf6j/Nf6nP1lAG4BJv7d+zAAyQFv/kb9ivuj+pT9I/6p+7v9W/2H/V/87/ks/EX7hf5wAjQEKwTtA2IC5AHOAkEChgZGCbsG" +
            "UAAx/d36Cf2gAgoGGgi3BCQCeQHLAsH9Jv1a/JMAVgomDNULyv1w+yX1J/AC/e77OQj6CEL11PXH+rH9VPstAKb8vPWX96b2Iv+NAB4EiwElAaQIJgnvCd8B" +
            "/f82BOoCGv+j/f77a/9wBUsFMQOZAJz4evX6A4cItAg2BE77uPcv+Pj65gQTCMn++gGm/Af5nfkb+zwGPgbk+1P/kP/C+Lb70/pZ+476q/8YAw/1b/ssACz6" +
            "RQGXA4IB+ACd/FH6iwEmB4ECqP85B/sHsQSoAP779gO8A9MC/gUV/Ff7Kv5QAgkHaAXjBZMD8P1VA0sJLwSJAA79r/5VBIv/RP3lAM3/LP2p/dj/ef6v/Zf+" +
            "Dfhi/twB6QFz/Pb5+QATAI0KWQEe+hX+3/5TA44EhAau+5P6X/zI/dUEUAhTCVIBffBG7OD+qTZNELrZr/Ex+KUYDx3b/n77uOfA1NsIIByo+jcIlRNr5rnx" +
            "GAIi+HsH1jEMEw7v0Nx+5LAXYgTb3mQCiCliK2Dk9Lvy/78JaAMZDqIJ6xSD7fLiZfElAkokCP0nAgMQ9hSBGGvsBelP+7EEd+UD14ITERy57InunQ/gIEUU" +
            "WQ3Q8bfP4uE3EJgoD/4rBI8Sbh4SBrrivAHAHEMW7ecn4zD1/xJqF2YUzwDi5CHu8graHuoM6QUV6eXmjhDsFaYb5fwd+Q4c3fdHAL8SABQaBUPSF+Pd/1US" +
            "oBfaHMX1Yspk1WIESzQ8Gy391N9P4bTtBfLgAlsMLgNAG2EhzP2D6H/rvAI2/agE/AsTDX0Jewcu+gHvcgIBFA0iHhBD+WD2wPk3BZL7QPyIEM0GRvWG9qzw" +
            "NPoT+JX+gPex40n1if3bDZz2ifM9Asv6ogsKCbAETQDk+Tj6Kv8mC+4BywLpGFEYQQt6+o0IBBIBC5UASAEx+Lf/yQO0/iAPlhBPDegAVepO8HryJf21BODw" +
            "merJ9+z8EhBMD3z6J+3I9SUMxwSy+yPmnvCkAO0KVAuJ9DMAGA5jCTz94Pe67273kfzRANH+3wQoDcsHnAruAcT/nQmFEDgZNgXq71D/nRC2FhYGvvf2A10H" +
            "1gvzAa/rcP7pBR/uO+1Z9UwASAQ2/H34TugW8tEAFQPLAMHvku6w9075Jv41+bP1/QAVBSUFTgEW+Tn9EAYKD/sE0/G399b7/PoeAtYNdRKpB2L/yQRzCZ0G" +
            "NQ2vE8cMswQn+kf7JQJm/lb6+Ab8BNf+zgOh+9b5xvx+Bgj5uOnV9MT0nPv8Asv8s/0z/6AB5f+i8OTwn/QF/HcEzQJWA5cECQgnCN4CtwNvAq31vPjL/Zb/" +
            "6Ae8Am4El/4YAWkDTwU4DqT+Evou9bnnP/q9EnoTEwhYAIT9LAB+DGMI4Pps9er2Rf7KB0MFzfpO9Db5iwN1/4b5xPHz9U4FtgRoCXkMmQPv+r/wpfStBHkI" +
            "kQT/+Qr4JQS1CQ0Hwf/KALv+J/qKBNoL9QgZA97/SgTZCVUJXwVT+zD6ePzn9xv9SApmC2v/Jfgc8vf2rvif+kr+xP0v+Qz2oveaAOsKZAKc+oH1Xf+3A6j3" +
            "RvrG9zr9IAnECngMdQcfAu76dfmFBV0HuQO2AA756fYNAawEMghMDbcJS/5I8vj3Y/1o+fn6GvyFBUgHWf9OAroIVAv8/lDw3PJR+An+IQAFA0EGqQJRAGX8" +
            "Fvyp/ToCggQnAdoBiQBG/5cHRgYCARgAmQQLDAIDu/hi+H76WQAJ+mb1J/6wAbAH6wjZARQCcwG6AaYH+AiZA54AkP7m/Wr+LQIuB/8F0AcJAtf43Ptd/lMA" +
            "z//z/Q4AqgJUBSr9y/hH+3n8mwHS/6wDXgffBsYFAwe6CNUJHwPb+Wr9VgLaAXv8I/sNAoX7e/ujAR0APALyAZH09fPD/6r+yv8C/7H+NAVcBPkDJAYKACf+" +
            "Df3F+YT7ufxG/r7+QgDj/Zf4qPud+WTw+/GN++0BcwJ1AK/6BPYm/QH+hwFGB8cBX//K+zv2T/roBPAE6/x9+d70S/pfApIEjQFG/vcC1gMzCMsJ0gAw+aX0" +
            "l/cM+6oBIwQaBUYJoAfCBSAHEwYUAf36e/ts/W/9RQLfBUcEagaXCE8EgAW5B3T9tvnj/br7uPuA/q8D6QSTBT4FXACo/vYAP/7/+KT5dPzM/ov/6f4MANsB" +
            "ZAPcALABlwGc/ZX6MvgX/rYB6QFBAaMC4wITBr8IYAeIBx4DKgA8/QL8EABLAjIB8AJ0BZYDzARrAZEAngM4BMYBrAAlBEYDXwEb/zwDwgY9AzUDwwGLAaAA" +
            "YP0K/iMDcgOT/rz6QfxXAJ8CKQL+AAL+nPuT+6j7RvoC/RH/H/+vAHQCUgJaAX7/FvtR+SP7Jf56AOcAlAJyApD+G/7K/Ub9HwFtAWT+/fus+hP85f4RAIP/" +
            "cv9ZAs0EigRaAHv9JQAbAq4A0fmP903/kgM1Aar7zPg0+uT7nf8cAEn/qvwS92r4Gfmk/Ij/0wDIAFD+pv/9/sz6xfpF/4ECtwCf/Jf7OfzH+lf62vzFAF4C" +
            "0f8q/zj+cf61/3T9jP3EAbgE4QdaBlECYQIQAiIBtf99/9f/2f46/6EAlQNjBOACBQRQA7AB1f/7/mwBrANvAyQC+P/S/1sD2AIsArIB0ACqAcoB+gRFBvwA" +
            "0f4FAeYBLQUIBFEDjQXtA4UBIQCKAtYF8AcdA2n8cf7OBe8IPwWaAmQB3AByAEYCUwOFAq8Bg/+4AY4CCQICAUcC3wPE/x3+3/92APD+If0s/OP8GP+T/8T8" +
            "8Put/w3+jvrE+hD9rf94/6b+EwDBAS4CPwC8/k//oQBvAFUAov92/Bj7APwiAH8ChgGY/9b+GP77/lUAYv/5/Pb4m/ol/0oCMAIo/yX8U/qD/H3/bv4n/Lz4" +
            "HPiJ+hP7HPs1/N/8TvzV+yT+W/55/f79H/49/JT7oP3HAIwALP5N/Qr+xP+z/iH+e/wF+1D7r/tI/rIAMABX/xoAQQBmAjYCkQAfAIf//v/kAe4BVACM/yP/" +
            "JwFaAZX/iQDqAboDgwP8AGQBmwPbAFT+kP72/5cBsQJ4AnIAJwG9AkwEWwSiAhQB0/8yAUYCgQLWAl8DKQXlBA8DkgFFA+QFiQaeBdAE8ANkAgUBjAHNA30E" +
            "kwMNAk0B/gEZAab/Ff84ANoBdQKxAn0B0ADHADoAOQHuAiQDRQIDAjACzAGoAVUB4AEIAvED5wNnAh4DhAECADYAe/9sAN4BWAEZ/+78VftV/AD/7v7B/dH8" +
            "w/1J/4EAFwAO/sL8Bf1r/ir++v5I///9wP4uAPf/wP9R/8v9z/3H/Pv8zPyA/Bn9F/wo+1r74vzs/Vf+kP5N/Cz78vvH/Aj9pPs2/Jb89/xA/r/9gP2a/g3/" +
            "qP4x/3X+lf1R/RP9h/03/gH+WP1X/fP9o/3e/u3/7v9W/8j+9v5u/Xn99/2H/g7/2/4a/yz/DwCP/zz/jP8X/+L+If+u/0n/gf+XAIMBiAGUAQkCnAGkAdwB" +
            "ywJrA/ECqgKCAYkB5AHJArIDJgM/A+sCMANYAzwDeQMwA3kDrAIdAmoDowNVA+IDQgNRAsgC7QIYAtUBjALRAu8BKwIxA7ECEQJdAs8C1gE9AfkAnQAkAaoB" +
            "fwItAtABgwJgAuQBLALgATgCyQIUAnUBGQEyAVUBkAE3ASABgQF6APT/5f9RAEIBxQESAY8AxwD7/8T/VwBtAEsAo/+C/v39Fv6M/pv+Pf75/Yj96f2o/bX9" +
            "sf3L/Pr8Kv3U/Bb9Av0i/Hz80Pw//NL7JfwW/Nj7u/yR/Iv8z/z7/CD94vw6/RT93fyp/Xv+Jf+W/sz9SP7l/uj+of7H/pz+b/7u/oj+4v52/gz+4f6m/tL+" +
            "wv6k/q7/2P9w/3L/3f8ZAEwAjP+s/bj+AQBSAGIBywB2AHsAbf9M/8oASwAMAPj/pgBeAqEBvADi/3z/BgLwAaT/Ev+Z/xkEbQTyAG3/t/8oAeYAXAF5AkUD" +
            "PQPaAn8ChAI9Au0C3gSkBC0DcgF/AqcEJwOIAbsAyQH/Al0BRQEPAUABwwETAagA8P9qAQQCxwHqAb4ALQHoATACjgFhADEBKQJgAx8CEQB+AYECnQKtAigC" +
            "LwJHAM7/QAF+AacBtwCwAJQBRwCj/h/+uv8aAXYAwf61/Wz+dP93/xr+Sf0f/qH/uAC5/wP/Yf8i/8H+1f6F/kn+PP/N/iH/7v65/gcAg/+t/pT+ov+A/x3/" +
            "ff9f/hP+7P5+/tb9ev79/er9gfxF/Lz9+v3w/bD8EP1b/kX+2f1L/YH86Pyd/cf9u/0T/iL+G/4M/g7+S/4h/iv+Mv6b/an9sv0H/on+cv5o/R/+0v6w/hH/" +
            "nP6O/ir/N/80/xH/3/7J/pX/jv9r/8z/LwBeAO//7f8BADwALAE6AdgAsgCYANMAOQFlAecBXgLBAq8ClQLPAZsBjQIbAv4BGwLvAWYCNwKTAVEB4AEPAvIB" +
            "qAIeA6UCGgLmAnQCKgLRAgQCcwIyAooBQQIfAmICYQJFAk0CNQJvAgkCAAK0ASoBdwG2AQUCDwLrARQB1QAcAQ8BXAB0AM4AVwAkAYYAmgB1AF/+0/60AGcA" +
            "NQCWAPP/JQDP//3/4f9WAGwAGf/t/nn+Av+b/5f/Vv/E/Sz+Uf+W//H/CP/Z/VH90/0i/yL/Kv4v/uL9+P2R/pv+m/4s/r79YP7Q/n3+sf41/zX/Gf5K/tP+" +
            "Gv/f/4//fP7n/TD+d/79/iL/bv47/vX98v0l/un+//5A/gP+rP3X/SD+UP7p/uP+Wv6T/qX+j/4R/3T/V/8x//P/vP9u//j/z/99/yD/v/46/7D/g/+C/9L/" +
            "/v/L/9r/TgBvALUAagDg/7MAlwDp/9MA3gBgALQA9QD3AJsAKQFTAb0AxwBbAO0AOwErAsECtwE9AVsByQFEAsYCYAKoASgBGQFBAY0B/wHYASsCGAJoAZQB" +
            "IgGWAIEBFwKaAVYBXgFtAX0BlwH6ADoBkAF3ALEAHQGBAVYBjgCcAJgA0AAnAYsAzP/P/zAAWQAnABEA/v/H/wAARQAKAD//Of92/6T/rv9C/33/FQBvAHX/" +
            "sP4M/pr+jv9k/2L/8P6r/kL+rP4Q//X+x/9o/zH+Q/5X/2//Jf+P/7T+uP7E/zD/8f7w/Q/+t/9dAOIAIf+Q/Qn+i/68/2r+mv5T/6H+eP9S/6j+Xv4b/0H/" +
            "w/+6/0j/pf5a/0j/Av47ANb/5QFKAPf5lP0zBHkF9/tS+NcDtQat+Tr3Rf8rA98Izv+19/b1ZPkuB/MS2QaT9lv2ef7Y/bH+5gqrBWz96/Wq/OoLfQdA/ev7" +
            "FAduCEsAVPZj+pECUQxpAGz9twqvB6sE2P0q9mn0W/c+C5QRkgJ3/bf37/p1BDwLqAVy/wT7bfI2+V8Dng5KETMCVPX6/HIEjQFl/of8fAGPAjIBqAWHC8wB" +
            "PPpU+RQC+wjmAib9JfhE/JUBuQj0C+0Drvng+a8CS/7++lsExwZxAOX2YP40BJgDwwBW/n4C5gLI/1f6WP0s/6n+FASWBk8Fmv31+Ff+Vf06/tj/pgEqAdb8" +
            "Yvmk+Y8BrQPSAZv+rPzF+wz+BAFG/dX5+fk0AJAEMP9L/eb+nAF7ALf8BPwnAg4EYP65+Aj42P6OA/4CFv8F/Mr9LwHuAlwB8/sF+/H7of4KBEUD9AHKACcB" +
            "dwCO+pj6RgHBAg8B4v8M/mIEEQfCAML+L/3x/rsC7QMj/8z5Bvlz/n8EiQThA3QBUP2O+wf+/AI9AYX8PP6cA54CpQAoAKb/U/83/wz/VwNOAoX9vf5I/hkC" +
            "MQQWBBYDxP/f/Cv6G/2gAGwFyAR+AZH+fQAPBEkAnv4rAMgAdgH7BP0C6f6t/s38iwGDBVb/kf/+AXEATf8X/4oBkgPNAjcBFgE/Acb/wP8pAEv+Vf6RAf0C" +
            "YwFH/HD6xf7TAeQB6/3d/LT+HwE2AVj+N/1B/n7/EwBmAccC3QDR/Rb9Af6J/qH+MAAnArEB6v5T/PH75P4OA0EB5vu0+6UAqwKEAUwB1f2//LH9DQDvAJsA" +
            "WgGD/2QAlgCi/8YAjwCv/Vb8c/6SAJMCCwJr/+z8j/3s/vP/of+c+2j7pf/IA9wDEv+N/MD+kQFsAxsCQP4n/hr/IQGEAWICOAJ0ADoAUP+p/g7/9ACY/x3+" +
            "jAApArwBrQDy/1X+2/2KAfoDowDh/S396/0hABMBCwE9ABwAqv96/uT+Dv/EADMCnwBDACz/H/+CAVMDuQOyAP3/ZgCyADAAJ/5U/mv/MAHp/4j+LgBMAX4B" +
            "ZAHNAVgA6f8S/9v+4wCQAdAAIf8q/qb/FgGtAoYCnwCu/2P/BQDO/1X/NP+P/z8BlwLcAccA5/+M//f/AwLZA4sC9P8O/V393/+pAZUBFgHz/3P9g/0y/rv+" +
            "i//K/04AYf9l/0L/4f5M/9n+5/8ZAGL/MP54/uD/M/+B/4v/FQCdAKP/0P4O/pn+3P9+AIkAngBzAIT/rP7o/dT+Qv/j/2AAagBkAeMAxABnAc3+Vf5eAKIB" +
            "gQK+AFX+wv7g/ycB/ABUAPQA7QByACEApf8O/3n/7ACAAW0B1gB0/yn/RQDsABUACv///kH/pf/FAIoBKgEGADP/vv+1/3D/ZP/e/q/+xP80AQYB1v+5/or+" +
            "OP8HAHr/wP5p/jf/dQDnAF4BVgCL/sL9D/9t/97+s/7n/rv/of8iAOYA7wAbAFD/Zv/S/1kAlwBxAP//TAAHAZMBBwJqAdAA/v/G/9sABgFXAPX/HwDoANYB" +
            "uAFTAdoA7P8c/5H/zQAqARwB2wAaAZkBAAJYAW4AEAC7/y3/Xv/j/8v/3P+DANkBLgI2ARwAXf8u/0L/fv+m/3kAfAFKAcsAWgDE/5v/+/9EAPz/yP9L/1P/" +
            "RADgAB4BOAGhADkADwC5/2r/NgBsAOv/eAD9AEgBCwGAANf/9f8bAIj/w/5t/in/1f8vAHcAKwCy/9r/MP9//oL+k/7R/jL/MP/r/lH/Yv9F/9L+iP4i/9T+" +
            "3/7p/pv+xf61/nn/AgC9/7b/ZP/8/vT+Yf/j/+n/uf/u/z4AOAB/ADEAXf86/6L/yP+i/w0A9f/i/68A5ACcACkAjf94/9r/mgCjADIA+v/3/ywAUABfABQA" +
            "x/+A/z7/nv9NACsANgCrAIMAXgA6AND/DABGAMv/s//n/9X/x/8WAHQAZACFANcAmgBvADgA6f+2/+f/ggC4AI8AmgDJANwA8QAsATEBkQD5/9b/YwDaAOcA" +
            "0QDZAMUAeQBMAE0AZQBnADwATgCZAHsAcQCHALUAnQBdAD8AFQAdAAIA3P/l/wgACQBFALUAqgA+AMr/mf/m/0YAIgA1AAkA6//7/8P/w//8/xsAEwAvAAYA" +
            "6v/S//7/aAAnAAkABQAXAC4A+/+d/4b/xf/R/8j/7//n/5v/Zf9q/3b/uv/g/5H/n/+L/2v/nf/1/y0AIAAMAOP/wv+U/4H/u//x/+j/rv+9/+7/+v/c/4P/" +
            "gP+3/67/qP+6/8H/vf/X/xQAHwADAAQAEADp/8D/5f8lABoA4v+8/77/9v8bAAIAqv9T/zL/Zf/A/wIA9P/K/7X/wv+t/5z/7/8KALj/SP8b/2P/oP/j/z0A" +
            "QAA9AE0ANQAZAPb/6f/f/wUAEQAZAFwAWgAwAAAAFgByALAA7gDGAEEAJwCdAPUA/wACAaMAYABfADoAVQBHAD4AMgAvABAAEAAyAA0ACwDt//T/4P/y/3sA" +
            "UQAZAE4AGgDT/9z/3f+6/7v/2f8lAA4ADADc/6H/xf/3//H/tv8lAAUAlf+t/1r/t/8BANb+FP/i/6P/2P8LAI3/m//0//X/nP9t/97/w//N/8P/w/+3//b/" +
            "UQCg/+b/dwDx//3/CgDg/1YA7f83/53/zv9E/2r/5P/Q/3D/Rv9w/07/m//i/3v/b/8mAJEAZwBLAAQAJQCrAFYA0//K/ykAHgBLAFYAtv/j/5L/Y/9r/9n/" +
            "GgDJ/xAA4v+u/7j/pP+h//r/j/9f//D/OABtAPT/FAB0AB0A9/8YADAAfQCkAFgANwBPADgAJgDCAPEAoAB3AGEAngCUAC4AkwCYABsARQBRAHMA1QDqAN4A" +
            "fQAZACsAYgANAA8AlAC5APEA9QDUAEkASgClAG4AoADKADQBzwAQAD4AGQBoADgBhAAA/zL/CwBWAOD/Lf9LAqUBV/58/m7/SQBYAMX/Xv/SAM7/Of5V/20C" +
            "EwKYAaX+vvvc/tgB8QFh/jD/NAHSAnoA5PwP/10DwACx/vD/m/9rAKMAKgAnAOEBzQGmAGf++/y7/jYBuf6c/Ij/9v/Z/8UCyALF/rb9R//3//YB2wD0/ncA" +
            "6gEjAK//tP/H/5kAbv+X/g4AdwEMAFv/IP0C/dIBfQJA/0P+C/7d/Rj+ff6W/uEADQLMALX+UP7H/5P/d/92/08AgQA9AqIBIQHZAB3+u/9cAh//0f1MABUA" +
            "DP9gAGsA1gE7Au0Aaf/W/3oBSf/S/nEAOAGJAeQC7wCR/tX/QAFNAV0Asv+w/2sBmwH1APIAAwHjAU0CVgEOABX/Pv+BANEAGwCi/8v/DAD6/6b/ZwArAS0A" +
            "lP+4/1D/bv/w/4L/J/+I/6QADQHh/+D+S/+mAGwBzQGTAaoAiv8N/3z/AQCrAOgAWQDh/17/Kf/O/zYAJgBj/2b+df5x/yUAAACJ/17/OADbAKQA4f+M/sH9" +
            "9P3S/4EBkQHo/1D+wv7S/pH//gCLAGH/af8N/1D+//5kAIoAjgDsAMz/JP+PAHsBEQA+AJUAN/95/2IAx/+n/vj+Wf9e/woAdQD4/3j/NP81/3n///+ZAGAA" +
            "sv/u/1EAtACtAHP/mv56/70AHAE+ACv/Ef8WAGQA5P+v/4n/iwCiAGX/m/8fANL/KQCRAIQAyAD7AAgBeADO//P/OwBpAIEAdQDX/57/1ABoAR8B3gALAND/" +
            "6ADBANn/aP+t/7IAvwC8ABEBrADK/0AAZAFYARMBOQBv/wQAXgBDANgAwgDm/0YA+AAqAaEB3gCu/xgAbQC/AOgA+f9T/wgArwAVAX0B6ACMACcAj/8tAF4B" +
            "JwFEABkA1f9oABUBhQATAL7/YAC6AKr/Yv+g/6r/FQDdABcBwwD7/1X/Wf/s/6oAigACAFX/Cf8g/y//e//g//H/uf+Z//X/zP+v//z/b/9O/9z/qP9m/6z/" +
            "d/8U/xD/QP+y/zoAdADQ/xH/xP7X/ir/q//N/zT/5/5o/wQAAwDX//L/d/8Q/3z/5f/I/5T/mP+y/zUAYADk/63/0f/Q//v/7P+J/+f/XgBCACwARgBKAFUA" +
            "hABJAKH/dP/r/3MAhgBaAA4ABQB9ALsAVAAGAC4ArQAwAd8A9P+Y/1sABwHMAH0AagAtABsAwQADAaUAZQBuAGgAQgCfAPoA6ADcAIgAMACAAIwAnQDbAHEA" +
            "SgD0AD8B+wDCAG0APACHAO8AJgFJAfEAiADZAAcBFAFnATgBxACiAHYAcACcAGgAbQCUAHcAmQDsANwAogCLABkANACJAHUAcwBNACQAGQBxAJgAYAASAAYA" +
            "QgAzABAANgBEAOL/of+k/8P/6/+6/0b/U/+2//f/GQALAMX/e/9h/xj//v5d/6P/kv9E/xH/U/+I/4T/bv82/xH/G/9K/3H/Yf9I/yL/Jv98/7z/Vv+2/rn+" +
            "/f6I/+7/nP8v/3X/2f+0/5T/WP9S/4j/nv9T/0T/ff9u/2v/l//l/9D/s/+j/2f/rv/u/9X/BwAiAN3/lf+q/wcAJgDl/8X/pv/B/yoARAAEANX/x/+7/+v/" +
            "MQAZAOH/sf/Y/3sA0QCJAAMAtP/f/1EAeQB/AJMAdgBRAG0AxwDrAMgAfQBBAEsAqQDbALMAZgBWAIEApgDHANIAzgCPAGwAaACAAIQAhQCwAJwAeQCOAJ0A" +
            "igCCAEoAMwBWAFQAXgBiADwAMABfAIoAhgBjACQAHABbAIwAsQCGACoAMgBvAHgAawBKACQATgBzAFYANgBGAFQAJwAaAEQAVQAyACoAHwAUAPr/AwBEAEoA" +
            "GgAeADYAKgAsACsAFQD5/wUAGgAUAA0AHQBJAFEAMQAPAAEACAABAP7/8f/w/yIATQA1AB4AOABTAFwAOQAJAAoALAAjAP7/6v/y/xsAMwA0ACgABgAAABQA" +
            "MgAuAPz/1//h//X//v/n/8P/5/8GAPr/6//d/+r//f8EAP7/9f/m//r/EAAHABkAGgDw/+D/DwAlACIAAADo/xEAIwAoACUABQAcAGEAfQBNABMAFwBCAFgA" +
            "PwAlABkALABFACsAFQAmAB8A/P8EACcAEQDf/+X/8f8CABIAAwABABcAHwAPACsASQA2AAUA7P///w8AEgAQAPr/8v8QACEABQAAAPf/+f8EAPH/AgAUAAAA" +
            "6P/2//7/9/8EAA4ABAD3//j/+//x//D/AAABAPr/8v/p//L/FAASAPP/1P/M//X/BQDu/9L/wv/P/+7/AAD0/+r/5P/0/xMAIAAQAPz/BAApADEAKgAnACEA" +
            "HgAiACwANgBBADYAOgBIAEgASwBdAHoAeABoAGgAYwBfAFEATABPAFAARAA+ADQAQABPADsAJQAlAD0ATABAAB4AFwArACYAGwAxAEwAXQBYADwALgAsADYA" +
            "PgA4ABUAAAD1/wgAIQAPAP3/7//r/+7/5f/R/67/qv/E/9X/zf+3/5n/mf+p/7P/mP96/3b/e/+C/3r/ff+Z/6f/lf+A/3L/bP91/43/lv+Q/4D/df+C/4L/" +
            "df9y/3D/dP+B/4D/d/+K/53/m/+f/7D/ov+S/5T/lP+N/4r/iv+W/6T/r/+v/6j/pv+t/7v/xv/V/+v/9v/5/+n/5P/v/wAABAD1/+z/9v8HACYAQQAxACQA" +
            "KAAjABwAIgAvACsAMgBJAFkAaQB2AHoAgwCHAIAAfwCDAIMAiACFAIYAlQCnAKEAhgB6AHoAgwCOAIcAewBxAG8AdgCEAJAAewBYAFIAXwBmAGIAWQBbAGAA" +
            "cAB4AHAAdQB8AGMAUQBiAH4AkgCTAGoAWQBnAGcAdwCDAGsAZQB3AHsAhgCTAIgAggBtAFsAagB6AHIAaQBYAFAAXABiAGgATgApABkAIAAmABkACgAEAAoA" +
            "FwAlACMAGAAJAPz/DAATAAUABQANAA8ABAAFAA0ACgD+/+3/3f/b/9b/0P/K/8H/w//H/9P/1f/E/7r/vP/B/7r/s/+q/6j/lf+L/5L/jf+O/5f/of+b/5//" +
            "s/+z/6j/qf+r/6z/rP+3/7r/wP/G/9D/2//g/+D/1f/d/+b/6//g/9j/4P/o//f/CgACAPf/BAASACMAKgAkABQACgAXACQAKAAxADcAMAAyADsARgBTAFcA" +
            "TwBQAFcAVgBNAFQAUQBLAE0AUQBQAEwARgBFAFEATQBEAEgARQBGAEsAVwBfAFUAQgA4ADsAPgBRAFYAUwBSAFQAWwBeAFgAVgBFADAAMQA9AD0AKAAZAB4A" +
            "JQAhACAAIAASAAoAAAAEAAMAAQD0/+3/8v/7/wIA/v/1/+//5f/o//b/+P/4/+//6v/s//b///8AAAAAAwD+////CQAOAA0A/f/j/+j/AQAEAPn/6P/e/+H/" +
            "4P/j/+H/z//E/8T/yP/M/9v/3v/Y/9L/0f/f/+T/6//r/9X/1//o//f/9//v/+X/6/8CAPz/9v/+/wYACwADAPr/+f/8//j/8v/s//H/8//2//L/6P/j/+z/" +
            "9f/t/+j/4f/R/8z/zv/N/8//zf/K/9L/1f/T/9X/5f/s/+f/1//b/+3/8//0/+b/5v/5/wUA9//0//j/+v8AAAgACwAGAAsAEAAZABQAEgADAO//+v8PABkA" +
            "FAAUAAcACgAYACQAJAAYAB8AEwAIAAgADQAQAAoACgAUABYAEQAEAAAADwARAAcA+f8BABIACQDu/+z//P8BAAAA+f/v//b/CwALAA4AFgAEAAAADwAhAB0A" +
            "BwACAAIADQAcAB8AIwArADIALQA5AEAAPwA7ACYAHgAoACkAIQAfACYAIgAdACMAJgApACkAKwAzADMAOgA8AEMATABJAEkARQBIAFwAcQB1AHkAfwCHAI8A" +
            "hgCDAIMAiwCbAJQAfQB5AH0AgwCKAJMAhwBrAG8AcgBtAF4ARwBLAFMASwBGAEMAMgAsAEUAVABQAEIAMgBFAGAAYgBTAE8ASQBFAEQAMAA2AD8APQBCAEcA" +
            "SgA9ADEAKwAjABYABAAJABQAFgAFAPL/8v/q/+j/5f/i/9v/zf/B/8n/1v/O/8r/x//K/8z/yv/O/83/z//T/9X/1//D/8D/1f/e/97/zv/C/7z/y//N/8P/" +
            "yP/V/+D/2P/X/9T/0P/c//P/+P/x/+3/6P/p/+n/5//r/+v/8P/3//X/8f8AAA8ACwAGAAgAAwABAAcACAAAAPP/9P8GABAAIQAiABYAFgASABgAHgAWABkA" +
            "HwAwAD0AQgBEAEQARwBAAEEASQBOAE4AUABOAE4AWwBxAG8AbQBsAGIAawBzAHUAXwBKAEkARQBRAFMATABEAEMAQwBAAEIANwAuACwAKgApADQAKQAXABwA" +
            "JQAlAC0ALQAoACkALAA7ADwASABKAEcATQBbAGAAUABNAEsASABRAEoAQwBBAEgAPwA0AC8ALAAtADAAJQASAAgAAgAAAP3/8//p/+D/5f/q/+r/3f/J/8//" +
            "1//M/8z/yP/B/8j/zv/N/8f/wv/A/87/0P/O/8v/zv/F/7j/sf+s/7L/sf+n/6H/mv+b/6f/pf+f/5H/h/+b/6H/mf+R/43/j/+d/6P/of+o/6//qf+k/63/" +
            "rv+4/8T/w//G/8r/xP+//8H/x//U/9P/3//x//D/6//3/wEAAAACAP3/BAALABUAIwAfACgAMAArADoARQBFAEcASgBOAE8AUABRAFkAWQBaAGAAXwBaAFAA" +
            "SgBIAEoASwBDAEEASABMAE0ATQBHAD0ARwBNAEYASQBPAFkAWABUAFgAYABnAGoAYQBjAGQAbgBzAGYAXABZAGIAYwBiAFwATwBOAEwAQQAzACsAIgAkACcA" +
            "KwAjABgAFAAQABAADwAOAAQA9//z//n/+v/z/+z/7v/5//f/8v/6//3//v8AAAAACAAJABMAEgATABIAEwAQABcAHAAZABMADQANABMAEwAPAA8ABwACAAAA" +
            "AQADAP3/8f/t//b/+//7//7/8//w//n///8AAP7/9f/2//j/+v/8/wMACwAHAAoAFQAaABUAFwAfACIAIwAsADMAMwA0ADAANwA4ADwANwAxAC4ANgA8ADUA" +
            "NwA6ADUANgA6AD4AOQAwADAALwA1ACwAJAArADIAMgA6ADsAMgAxADMAOQA+ADwANwA3AD0APQBBAD8ANgA1ADgAOgA7ADQALgAoACwALQApAC4AMAAxADIA" +
            "MwA2ADwAOgA0ACsAIwAgACUAKQAsACUAHgAYABUADgALAAwABwAAAPj/8v/u/+//8v/0//L/7f/r/+3/8P/t/+f/4v/g/+n/6f/w//T/9f/6//z//P/6/wMA" +
            "/f/8/////v/+////AwAEAAMAAwAGAAYAAwAAAAAAAQACAP3/8f/s/+z/7v/x//L/8//1/+z/6v/z//7/AQAAAAAA//8AAAQACQAOABEAEwAVABoAIQAnACQA" +
            "JwAnAC4AMQAvADQALAAqACcALAApACgAJwAgACMAJQAmACIAIAAhAB8AGAATABoAGgAaABkAEwAbACEAGgASAAwADgAVABMAFgAQAAkADAAJAA0AEgATAAsA" +
            "EAASAA0ACQAHAAcAAwACAAEAAwAEAAEA/v/6//T/9//z//H/7v/o/+n/6v/o/+b/3//e/93/3P/W/9X/1v/T/9D/z//P/9L/0v/Q/9D/zP/K/83/zf/L/8n/" +
            "yf/J/87/zP/K/8n/zv/R/9D/0f/M/87/1f/a/93/3//b/9//4//g/+H/4f/g/+X/5//n/+r/7P/u/+r/6P/r//D/8//x//T/+f/5//7///8CAAoADAANABMA" +
            "FQAbABwAHAAfACUALQAyADkAQABDAEMASABNAFAAWABbAFsAXQBeAGAAYwBhAGYAawBtAGsAagBpAGkAaABmAGEAXgBbAFYAUwBUAFAATgBMAE8ATwBJAEgA" +
            "RQBEAEEAPwA/AEAAOgA4ADoAOAA0ADYANAAwAC4AKgArACYAIwAlACIAHAAYABUAFQAUAA0ACQAFAAMAAAD9//z/+P/z//T/8f/w/+r/5v/n/+H/4P/i/+D/" +
            "3//g/+H/3v/b/9z/2//b/9//2//b/9v/3P/i/+D/3v/i/+P/5//p/+n/5//q/+v/6v/u//D/8P/w//H/8v/4//j/+f/6//z//v8AAAAAAAAHAAgACAAKAAsA" +
            "DQAPAA4ADwATAA8ADwARABQAFQAYABYAGQAeAB0AIAAhACAAIAAjACQAKAAqAC4ALAAsACwAMAAyADEAMwAvADIANQA0ADUANAAyADEAMAA0ADIALgAqACsA" +
            "LAAsACsAKAAmACYAJwAlACYAJAAjACMAJAAiACAAHwAdAB0AGwAcABwAHwAcABsAHQAdAB0AHAAcABoAGAAWABYAFwATABMADwANAA4ADQAKAAgABgADAAIA" +
            "AgAAAP///P/8//r/9v/z//P/8v/w//H/7v/u//H/7//u/+//7//u/+3/7P/p/+n/6v/r/+v/6P/l/+b/5v/m/+f/6P/n/+X/4//k/+P/4//l/+L/4f/j/+P/" +
            "4//j/+D/3v/e/93/3v/e/93/3f/f/+H/4P/h/+H/4f/l/+b/5//m/+X/5v/p/+n/6//u//H/8P/v//P/9f/2//j/9//4//v//v/+//7///8BAAIAAwAGAAcA" +
            "CAAKAAsADAAMAA4ADwAPAA8ADgAOABAAEAATABMAEgASABIAEwAUABUAFQAVABQAFQAVABcAFwAWABgAGAAWABYAGAAWABQAFAAVABYAFwAVABYAFQAVABYA" +
            "GAAYABUAFQATABUAFQATABEADwAQAA4ACgAJAAkACQAHAAYABAADAAMAAgAAAAAAAAD+//v//P/6//n/+v/5//n/+P/6//z//P/8//7//f/9//3//v///wAA" +
            "AAAAAAAAAAABAP//AAAAAAAA/////wEAAAD//////////wAA///+//7//////wAAAAD/////AAAAAAEAAQABAAAAAQAEAAYABgAGAAgABgAIAAkACwALAAsA" +
            "CwAMAA4ADAANAA4ADQAOAA8AEwATABIAFAATABUAFQAVABQAFQAXABYAFgAVABYAFwAXABcAFwAXABkAGAAXABgAFwAWABYAFwAXABcAFgAYABYAFQAWABcA" +
            "GAAXABYAFQAXABYAFwAXABYAFgAWABcAFwAVABUAEwAUABQAEgASABEADwAQAA8ADgAPAA4ADQAKAAoACAAGAAUABAADAAMAAQABAAAA/v/9//z//P/8//v/" +
            "+//7//v/+v/5//j/+P/4//j/9//2//b/9v/2//X/9f/3//f/9v/3//f/9v/2//f/9//3//b/9v/3//b/9v/2//f/9v/3//f/9//3//j/+P/5//r/+v/6//v/" +
            "/P/9//3//v8AAAAAAAAAAAIAAwAEAAcABwAIAAoADAALAAwADQAOABAAEAAQABEAEgASABMAEwATABQAEwAVABUAEwAUABMAFAAUABMAEwAUABQAFAATABMA" +
            "FAAUABMAEgASABEAEgASABIAEgARABEAEQARAA8AEAAPAA4ADgANAAwADAALAAoACQAIAAgABgAFAAMAAwADAAIAAAAAAP///f/9//z/+//5//f/9v/2//X/" +
            "9P/y//H/8P/x//D/7//u/+7/7f/t/+z/7P/t/+z/7P/s/+z/7P/s/+3/7f/u/+3/7v/u/+3/7//v/+//8P/x//D/8v/y//P/8//0//T/9P/1//X/9v/2//b/" +
            "9//3//j/+P/4//j/+f/5//r/+//7//z//P/9//7//v/+////AAAAAAAAAAABAAIAAgADAAMABAAEAAQABQAGAAYABgAGAAYABgAHAAgACAAIAAgACAAIAAgA" +
            "CAAIAAgACAAJAAkACAAIAAkACAAJAAkACAAJAAkACQAJAAkACQAJAAkACQAJAAkACQAJAAkACQAJAAkACQAJAAgACAAIAAgACAAIAAcACAAIAAcABwAHAAcA" +
            "BgAGAAYABgAFAAUABAAEAAQABAADAAMAAgACAAIAAQABAAEAAQABAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAD/////AAAAAAAA/////wAA" +
            "////////AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQABAAEAAAAAAAEA" +
            "AQABAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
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
        internal event Action Accepted;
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
            var accepted=Accepted;if(accepted!=null)accepted();
        }
    }

    // A manual troubleshooting bypass lasts for this launcher session only.
    // Skipping never establishes an observed player order or writes a mapping.
    internal sealed class CalibrationAccess {
        internal bool Verified {get;private set;}
        internal bool Skipped {get;private set;}
        internal bool MenuAllowed {get{return Verified||Skipped;}}
        internal void Begin(){Verified=false;Skipped=false;}
        internal void Verify(){Verified=true;Skipped=false;}
        internal void Skip(){Verified=false;Skipped=true;}
        internal bool CanLaunch(int count){return Skipped||(Verified&&count==4);}
        internal bool ObserveConnections(int connected){
            if(!Verified||connected==15)return false;
            Verified=false;return true;
        }
    }

    // A native, double-buffered screen covers the entire menu even when the HTML
    // is updating or unavailable. Normal completion requires four physical coins.
    internal sealed class CoinScreen:Panel {
        internal static readonly string[] Names={"BLUE","RED","GREEN","YELLOW"};
        static readonly Color[] Colours={Color.FromArgb(49,150,255),Color.FromArgb(255,53,78),Color.FromArgb(51,231,136),Color.FromArgb(255,204,47)};
        static readonly Color ColourReady=Color.FromArgb(101,244,174);
        readonly CoinCalibration state;
        readonly Stopwatch clock;
        readonly Button skipButton;
        internal event Action SkipRequested;
        // This original nickel token face is embedded so upgrades still use the same seven
        // verified installer files. The renderer adds the reeded edge and spin dynamically.
        static readonly Bitmap TokenFace=LoadTokenFace();
        const string TokenPng=
            "iVBORw0KGgoAAAANSUhEUgAAAYAAAAGACAQAAAAOzn00AACAAElEQVR42uz9abRleXrWB/6ePZ/5njtG3BtjZkbO81iVVaUaKIFBQ7dZFqiRF7SkJYNsAwKM" +
            "WrJBSEICTQhkwMMyiNV4NQbcDG6MhUBIJamqVJOycs6KzMiYhzuec+6Z9rzf/rB3lr94LRtbJVWV4v8xckXkvef8373f4Xl/D9w9d8/dc/fcPXfP3XP33D13" +
            "z93zu+no7kfwlTp36PEp97I/izI/95ftqo3vBGrl7aqVu77neKZQCS5mbm5JsQxjr8jLKvXnYRylaRam2/k95QerjPDux3k3AL66j/FrbPNZ/1ZYrJSb8YZ/" +
            "It8sN/y1aj0eEjqR9bxW7LqO67i+eYU8OfIQJRUBVqkqizR3LSe0alksLcmW4XFwrElx5I2cW86t4MAZd2YX0j9avcsQsLtf5N0A+J0+n+Fxft6/09NWcZZ7" +
            "0lP+tm1V2+46XULPc50KR2YdHDzzMVx8iyiISMjxiMgxClyMBAcHX6VyMnKJlAKRW1kWGUuNy4l7s7peXHav+/vtvXC0NftI8Un+w7tfw90A+O191v+3bOlK" +
            "63gtO52cy+7jXuc+b9tbdSLXQyGBtYisvtxdesAaLSqgRYQRUuGzIMDFJceoqCgpcCnMxZQqpyBjZiUpMTkZS2KlyqmsKKqsXDoT3fau8Hb6TnA5vLk1/t7i" +
            "Omfvfjl3A+Aref46Xe3156eLh/1neCC5x07QdXw5HbXNsR4hbTbwrK0OHXqAi4+Dg4NJVCYgB0qJ3IwIUwa4uBiBQWwtOYISo0SYLZlbqQULUo5JWTBlSaFM" +
            "UJRZWk503S56r9ir3tvd/e/Kvsi33P2q7gbAb92Z0ud/8N5ZmZ0qH+JJPaX7bd1rteRaxyL61mKFNVW2QlttQkDIBCoQOQscwYKEOS1bsMSY4anAJaLFkIKE" +
            "jgUETJhbR75CSjwKPAbm4dZBJKMktyVTJsyYsLARpVLlKojzYurcLN/k5dbr4aXh7v3zpX3bl+uEu1/z3QD4P3F+Hl93Vpf3ZU/HT+ePume8oRuJrq1bnw5r" +
            "9BjQxyM0yahwgAqIWZITU5IoJ2WCkeGRWETLTDdpc0IlSxascA+VJWTELDErNKelAMNHuHRwzcElVIeANq4JaMkorWDB2GIdc8CSJZkz16wqFrbvXQq/GH4+" +
            "fH3lxh+P3+H+u1/l3QD4dzv/Ja5zZzV/rPw99kHdz2oQhKzYivmssMoGfTwiXJUUdsyAmCOWCm2PlkSKTMxIMFV4zHAJaNOzA5ZW0JcLGtoBOTO2SEiocInp" +
            "cswmGxqzwPCoCHBJmNIhxKGkj8OQTvNf1s1nAaDCjtljyYh9LZSTmxvbrfzz/CqfjC4naYe/dPdrvRsA/3vn7/Amm15+Kn06/lD+PPeHKy2na21bY0Mdtmlb" +
            "Vy4FUDHCV0FORosFM5vxrlaoiCgo8YnNp1BKYR3mdBWS2QLDoaSkr44lLLnDKgkAOav4ZLRxVZDjUZAzJSInZ8CSdQoqjPN4ZCRsERqIDTK1zSXEmLLPARMm" +
            "JEyVs0izW+7n9SvO59xL37v4Av/B3S/5bgD8b5+/Ste9s5O+oI87H+Cs0/ZZt1Vrs8W61ulhLDBaJErIgTkOBWPmlBR07CqFNpiTEhOS41FitAmtR1J3e9S1" +
            "GDNTgcc5SrupAh+XNhNyIrk2J6LFmLZy5rTISIjp0WGGxxoRKSukVIzoE1iXCsNnoDYdHOvhk2GMWHKbkc0Yae7EabnHF/1P2K+3L/7o4u/zx+5+3XcD4H89" +
            "38+mN9mJn3U+ygfs3qDTx7eTrHGSHXxaQEalhAUVPodUZCR4HDNhjBiR0qaNh0tKCxfhmofJ8PEILcany1iRzWjRY59MobW5Rk5Ejscxxooigz4d7nBCLd5L" +
            "hBLOs0dKxSoRKT3G7BExxbchFYbHmgpiGzCkQ5c+FT4OCYe2zx1GzLTUsij2nC/YL3uf7L39F5af4gN3L8Hv9gD4rxno3Y3kheoPLD/onG+3e7ZmG7apNTZp" +
            "YZQkOFqS4LDkCAhJ2SejIOCAAmgzw6gY0qLAYQ1YUpjDUg45MSlLCktIFFpGxAE5UmopJY5Kq6jkWqSIgIQeHTzatHBwEQERRmanCJUyr+cFJLhkQMtE2Pw7" +
            "Hi0y+qyQ2RpDBbQpgdJGHHGFpUZaapZnu/pN719Hv3LuyvdkNzn1u7pX9Ls2AP4B/yNPh8sH+Kbsm/Ro0OuwYStss02XHoZpSUzOFKNiyRFTCjYIuEHKGpDg" +
            "EgAuKQMcjCUHuBwBE/ZJzCUmVYlHyhIHD2EmjFxQIXwKUhxcPHwcjJKKAgef+u2xoE3XAkKGnJQD9OkxZ5WIA0K6pJQYjh3j4LJkk4CblGwSsSKsz0mMNilH" +
            "7HObCUdaKE2LK/xq8K/cT754dJPvvRsAv5vOTxFovpF+aP7N1TeEZ0J3tdrgLKcJ6RFYoZhclS2oGGlKwZwOI5YsKRkyoMRhwYxtYjIqxvQZc8ABOTETcsAD" +
            "qwdgJR4+FSU5OTJhMipcBvjAnIQcBwdwEC4hARUxkOHg41iG8GS4eKzgUXGKFl1CTtJhwoDEMkaUOJzAuEWFR1cFHo6do09Emy6OCtvjNhP2GelY+dR5yfun" +
            "7r/devfd7Fv59+4GwNf7+c9og58+oG/hm6rHsu7QTnGaLTYZ4JLZNZZ4ugYUeHRpySflkAEL3kFsEzClj8cVCubsEpMzosClpKCgxIAKB2HNEz3CJSOnZImL" +
            "cDCMHAcfoeZvVIBwcKnwiTBclpT4zd8JADWKIY8Slx6bOHSIeICIES1bYUpIQcKKjCUOu/j4DFgnZYNVVvAJmdiEa1xjppnSrLqhX9E/bH3mcPkc33k3AL5e" +
            "zz/mIf5/q8nz6f/NPu6ci9xOdYodTnPCAhlz9liyxz4OJRkpLuvE8vAQpzliSs4qE25zB3GLGSUZ4FDi4GJ4uMCcGQUVokJA1lz5+nL7uPiUjf7Hwa1LZipK" +
            "KqAka94gDiUVBs2ALaRPiI9LToGPkQJgFLSIGLJl9xCxYIO2UpaUpICPNWO1Dqv0COjQo4fZHre4zQFLjUgP9MvuP+n+6kcOb/BH7wbA19v5eb6J/3or/9bq" +
            "2/WUtxLaqp3kBPfSp2DJASMKHA24wb4VZOTKzeOUSlLapIQ4zLnBhF3mLCgoMECUQEFFRQFNBg8BPi4uPmqe8wEBPdo4uLQJ8XAwHCCgTUrd+c+ZkjKmwogp" +
            "SUkoyChJqPVBLj5QEeA1X179zjBcutYm5yQP0RK0CDBgzhRjA5HisUlIxRCfHm1A3OI6Y5swdeK587L7z51/vnplbj90NwC+Xs5P03dunk1/X/qHOi+4rZXq" +
            "HKucZVMhc5Z2k5ktFQNjQvkcExHi49uYjowxCQn7jEjZp8SpZ8BAzJiCDCPHbcLBxaNDlxX6DIgYENFtkpy6ZJ5TsUQIB5ETUlLhASUOoo2DgJIOLikzCo4Z" +
            "M2dGzIQ5MUYBtcSOCo91BjiorlLM1YA+sMp5VugxpiKmT4cEY4CxS0zAkFW26RIiDm3EHgccOnGWv+H+w9Y/43JW/eTdAPhaPz9M4KaPlH84++bqgSA4WZ22" +
            "e7VtgQJmOuaIPRbWZopLj0NVOCzos4ZPaXuUTPQqu8woCM2hVEFFq2lDppRUOM3Tvs0qA9YYsE4LB4+i6QctcahwmXJARk5GQYFLgMOAkgkFYI0wuk9Al5CI" +
            "AI8QD582PkMCAmYsOeKQMWPm1AqiFKNFmw4BSzKgwkf4hKywwylOktPH44CKARMOMUL6FPRxOMEOHbvFkD0u25QjzYrinfSfuv/flbemxc9+nV+Rr+Pf7scI" +
            "3PED5bfr/+Gdr5zV6gIP2w6ujIRj3lZOxZjSQnwCUm5oyBYjVqgsY48bXOaWUlxEhWMFhSpKKyU88wgU0ecEW0T0GeBRIFLm7HHMlISsmQBHrBIxY04MTW3g" +
            "ssIWJ1iwT0xKSklORYs2ESExOXMyoMQlwqfDDjt4hPQBh4LrjDjgkDHLJv2qawafEGEIn4AeLbY4yQVESM6EYzxKuuRM2KBrXSKG7NBln5Fd4SZTHZZ2Vf/M" +
            "/wedN4vix7+Or8rXaQD8BL1g9MTy25Jvbd0TuW17gEfYwqdkbPukuknGQm1WicnNmJFxQiUtcq5z0Y6YM8MhkMgomFKCuYCI6LLBKTZ0khCPlDscckhMQuvL" +
            "eXxOgYMR0OEcW7QY43CbAzI8jAFnGHI/GTc45phREyxbrLPGKneouMk1cioSjICINh1K5hS0GbDFKieAiBk3OeIW+03YqRFQ91mnYEqBxyprXEDcy4CEGJcl" +
            "AAEja9GnjctJ69LG0SW7yW3mOq6ya/xz/38YvLaX/9zX6XX5OgyAn6bnHDyQfE/xH2g71Hq1rXu5Vy536NmChLFd4VAtcrWIgK61KDhkoClvc4NdKqsoiGiR" +
            "asIUw3Bp07cV1tnhBB4hBzpij2MWpBRUOAw4zUkqMhbcZoGD0WebIQ9zgjE3ucMux3iIdXye5334XOSz3MblEMNhlTWeZIcFN3iTI25hpDiscR8uJUv2uMmU" +
            "AocWPi1OcpoT9IAJt7nCIbskZBgOEUMGGBMqwMPjDGc5SbspukMS9g0i6+GoT8QWZ/GYccP2mHDgjK24mf9P9nc2Xn/L/t9fh1fm6ywA/hrneGUn/fbqj3kP" +
            "+s7QHuGMNmlpRM4tjpDVufGcCTMZq+bKsxa3eIdbOmCJ4VtO0bQlC1W4tBlwgrOcsDXmjLlJwpKEmeJGc+PhMuAcp9gylwkzTbhBissGHi/yfjokXOIXOaZg" +
            "zpApD/AtnKLgiFf4JBBT0aHgY3yQFnP2+RdcI6akoscqpzmDw5gDrnKNWb0vTNW0NX0L2WCdrkKmXOU2txiRAB0cwJqGa2XSmg25R2c4gThgYTEjWvQIcFjB" +
            "Y4M2PdqMuc4ee5rY8qLz33X+4V/e/fq7NPp6uvyvcG6t+oPF/7N6ygu2bJun2MZUMlJqU25zQwGhOYgOXQ6Y08XjkNe4pXHTr4fEarlziU9XQ06zwTnaHLHP" +
            "od1hQUWfVTxKTSkQLj4hA3p8nMfNZZ9P6woetxElm3wTDwJLUv4lr9HiGI+Uh3jUzmkMdk2fZk4HD5d1PsJ9VOTkfILP4ZOxyiriIzyAayN9kc8QMyLGgA4r" +
            "tDGu2QEFDgOtsc0mK+Tc4QrXGJGQQTNQ88wDPNra4SSPknPSDglIqYiJqdSxHRacoUebDvu8ysT2nXmSf7b8e73/5TNH38SfvRsAX33nP8drpx/L/2N9g9va" +
            "qE5yHxcIiDWh5FAzW9BlogCHMSUuLbbtDr+sQ2KmeITAjIwEMxeXLkOd5j52qHiXfW4xxSjxaLHNkG18ZjamYiRw8HG5YH9QmxTEXOYXWLKgZMJ5NjlDikh5" +
            "i3do4XNAxmlWOMVt4NBuS2xTMuEcF+iTYkw45CptIhxzeJzfqy1LlXOLf8lVSjIcttlklR4Zt+wGN2yiglIuHQbscJ5tllzlTW6wJCenNNFhgJHKwWfIFvdy" +
            "1oZMKVUwJSWwiCVrKjnBQ3iMbc5bdotDLRd8kr/V+eVR+of56N0A+Oo5f5GWN38m/xP5NzurAzttz3EOnwULHdpc4kgZENFGVCzoccAuF5mzzxJYoUXMLjHg" +
            "0GdoZ3iAdYUccsAtrjGnIiTEoc1JupzmQ6xykze4SMuOJXLLeYxzbCmjYsEvcYVVCq4zoE+LemXyiDsMaTNhRIceLrJEDjfosAUcUQuaSzJm5Bxzgg1mFvMY" +
            "53SGkpIxb/IWq/j4bDDkOc6ScdFeYtemOqTQkoySgAEX2GYNkXGNy1y3GTFGyDa+jCk5BQO2eMQ2WFGHY0TKnpUU6nKCk6ywQWT77HGDPfa1PEz/SfDfrr62" +
            "rH7i6+L6eF/rv8DPcYHfuGf03XyHd7pnO9XDulddcsYcIhJNMTwbMCeR0SFnxGtcZ8wMyBEw4YCMgi4rbPEoJ+TbHb3EHRJaiJ51MP2vhAfZs9wrnxYtFlxl" +
            "nSObsuANrgEBLjHXOSagJGFGRKuZFyzqdwwiZ0JBRCWfY1L6lDgk5GR4FFS4HBGzyoy5ZrzLLi8RWKYZM+ZErDFkzlm26JNxD2NuKqRLRUCGTxeXXW5Q0eE8" +
            "G9zDPu+yyy7Huk6XFjkObWLuMNOANe5lizYekRIC1vDY45g97qPLhk7Za3Sq8dre9/Cx+O+F/z23f+7uG+B3Ou1xcQazb9WfLJ/sOWfsvE5xHuOGpjbmiKG5" +
            "KszRkjVmVEhjvsQlDknxcEhZkJMhQgac4gIX8NnjOjcZk9LmXs7jWYJHol1mjWDtjH2YM8owZvw6rzLA7DpHdGgjBbh4HJCyhbHPEV0CfHwqZoSsElGxzz4O" +
            "PVwylhbqDANgl5vmsaaSipxDVjlBiykHdOmTU2L4zCjYoUNKn0d5lj5j4LJ9gpyIBEcnabGGz5JDrnFEis8m5+wsETd4h3eZKsOgnnrjmPDY0WNsso3HiAVw" +
            "yJxVNhEOPduR2YhbdsRYo6z4Dfdvu79QxT/zNX6JvoZ/9r9A4MbPZX8m+/cG3dXqXh7VFh5HOrAvEWjFxnhUVOaqS4HDHm9rxDUWOBSk5NRXIGKFbZ7lLAve" +
            "5RK7TAnxaHGWe3iAs2TscYljrjJHxKxygn4z1T3iFgOLdGi3KVgFOUSUzOixhcsxeyQYDhUlXTZYoUfGjEOOKPHM05AefXzExG5xRKWQCqPLKgMiRhwgOhgF" +
            "HjOOWWGbkFu02OEsfWLGzO0aPkNytoj0AI8xZJc3uMod7pBiVDbgBBe0aQsu6UvssqQkwCGwgJJKq7bKvdqhy4Cci5R2XhGvmylgm8c5bSMmdoV3GSudlP8o" +
            "+psbF3/V/uXX8EX6Gk2BfpRrlNuT7+a7dOa0nbQndI4WCw64yEwtK5mobRUpuSJSYvb5LDcoCVml5BYZENJjnQvcg4PxRa5ziwyPNj4h6/ic4kV6lOyQckSf" +
            "GSmHOCQEVCwslRHTB+sy5Ig5omJGTo91+ogWLaYsyHDpscEKISGybTY1Ywnq02PNIMVnjQEHmlLg0mLAECjpUTLiEHDIWdJnA4+CggkiRqQkVIxo08cjZpXH" +
            "eBCPAS6HuAzIiMk1ZsI+Z3SSF3iIy1ziNksSCmX06LPkGrdsRRd4lISTpMqZUcknwOPIUvqc5zQBd+xgZe8/Kj9w+HNP/5M/M925+wb47Tw/QLc1/lj55+yD" +
            "bfe8PcMqO+QccYexxhhtxJQuQ0vJucNFrrMgkUcfmDAhJ2SVUzzEBi5vcpOKiJrqU+sv6+767+cR2kyJeJd/xG2EuI0ImtUVzw7VZtMCIGWqMSklPqtssEGf" +
            "Fm0SUmJKoM0WHTpkJiISDskRfYyIGJeIJRXHGpMQ1gkVGSlLZow5YsIS0eMkXUTOIbsMWWNMhsvMUk6ySQk8rRd4EBjh8Et8ihZps2k2aKR2JdvssMIe73CN" +
            "O+S4tFnHbMpcISd4lJP06XKbki6i4pCSrt3HBXyb8DaXmTmzBf8q/KmTXxjwA8CduwHwlTsGGAJ+6L70T2Xf7q0NuceeZgOj1Jg9jinxmbLKnC4JsgNe4yYZ" +
            "GZVqHX1Mic+Qs5xji12uc8CUgAc5T0lMgXGbCRUZHR5jjYIcOOA1SgJCRnYbU8cElDJO25AVSoxQU+ZU9OjSZcAKLbosG2V/Rc4KBSFLqxOamJAlKWBktIlI" +
            "SQEJjLAZXlWN5O2AMSNKIgJ8IOOYQ0a0KfGIiW2dkxgxGds6xzYVGUeM2WVAQkGfe+ljZCS8w23EKe5hDXiFdxiR4+ESNKlWm5PscAqIaCE7Zq6K89YGTuAj" +
            "rnCTY42Uf8l+JvofF7P/mAfuBsBXNgDEj7bm32rfx9Ohe4IneFADEo64QwQcM8VlgU9oHW7qXa7aPhkooyAhxyVkiyd4kC4vc9V2SXDV5yQP8TibzHiHA2Ku" +
            "MOcIWCHivT2sETWxwWyXA5a4QFc79NkgwrM+nuqr7NKijYdPRkVAH6goMAJmhBbRbjZ+YxJbaE5muTw8QyUujlwKjJIQERJTNksyKREekHDMhGOOOWjALC6b" +
            "DK1HxhEjWmyqIqRiTklOm1X6DFnnKU4x4TJv8Aa7gMdJ7ud+Yt7iTQ6YkePUy6FAi3M8zL10uMWImG0iLtGiZ2ucY8gVbmrfRprPin/GX+u9nvFXv8YCwP1a" +
            "uv4f4D88Nf0v9Bece4c8yot6RB6XucMhe5REpLicICLCeJvP6U07IidVTEyKQ4uTvMAH2eE6n+JNOwA8WlphlWd4ni1WaHGTfeYULDmiIGZEgrFkQpshIQ4h" +
            "kQZaZZsTOsk9nKVLiwEDrdJmlS1WCBvWgo/XKPwdUmKiZjsgJkHWVqEK0aJPJFfUq/OqRdAOTrP/BTAgJKSDQ8YKG3hssEGXLn1WOcEqmxQkOMzIMRWMWVAy" +
            "JrFAwqfHAzzLOgM8rjAnAIwpl7mEx8M8TkRBStZMokXKIYdMSChpk+LzNgvaJCqEUm3pDCIzBfnjyYeLefD2i8Wn7gbAV+Z8Ltz4xuwnnW8LWzv2YT2jLea6" +
            "wg0SEjqETEhx8Cl5g8/ri9zB6FIwUQkMOMMzfIgdjvhNLnKAEdXyAxVs8RhDUnJ8rvI6MT4wYdrsdxXsEjGgT5tIHW2yxWlt6zzb9IiIaMlTC7/5CUoSXGvj" +
            "ETRpW6UKnx4DQlXKlZERMNBMOSUZVb0aqZKcjgI8KkraFuHRlkOnCZwFJT4FYxx8epziJH02OU273hITdR2jnJyMGce0tYIY4fAwA4w9XG5zlRyfELfZitvD" +
            "4xyP0aGgICUlw6HDkj1uMWdI0Owpt5o/nTFnnQ1W5VChrfRjSbd45bHlt/Fv76ZAv5Xn7/Gd/Nj52Z8uvz1YH9oZntR5cm6w1LuN1KtLG1hQ8QpX2eOYyjxS" +
            "YqagNqd5knNUvMSckAyHGKM0UahgzFPcy5AYnwXXeBWXASXH3CbBpzKjrVNsssomLVy6VPgUuDhUZECb3HwCkFvn0NalpASmTe3iKcInABa4GJW9zUO8zCon" +
            "KS2WR9Y87yVhdDELcFhQqZ5V1NvC9ZpljotTU3/ImVAR4piR6IBjdrnDCFHi0mUHh5Apa5xghxYxKXfYJaNPSkmLQbNIE3Mv95DzCpeawnjISSYcI87wAA+S" +
            "kNNjyS4uIWcJOWHbGF/kto21nyW/FP702d/49eIffo1crq+Bn/HH8d35Nyb/RfG+lnPWnrB75NiBHHbV4wo+fQrzKAl1h9e5xDEVWJ/UbqjE0xoPcj9rvMI7" +
            "zDjB/awhJpaz0BiYc0SPTaaETUNxlz6bhCyZs6DCMZ+uTrPJgA45Hg7gsSQmxCGhZREuPgGlxgT0LCND5jcFpSeBKlw6GB4lpU30af6QfZqlHrEcB5HQU90x" +
            "cijxcC0iJ6ajCuFRMKOig0OJaFMSNz4CNXPCw7W2xiwYccSuZfh4uBpiTJjQpkMXyChwEAtWcRiwzilKCha8wh0iHuAC4iXe5qBpHPc4omCDFTY4xYApY3Pl" +
            "sUlJwLadJuQyt+2YfS1v8t90/7vbRx/iO+6mQP/Xz1/G+rM/kfwV55EBj/Mi58i4rF1uqUWKIWSeUt3Rb/Jpu6QZhkPOPkcK2OZp/V4e5l1+nUtM2OQs53mG" +
            "J2yThFQbLEmZMWLMgjFTchKWrNLHZcAKQxuyxlkusKHIfC3IGhZERUFAF5+OebSBErHEI1RetxVVKKdQWxFzFqormRzILOY38fQBzfQFpDV8PHxVlpNgcppa" +
            "oKSgS0/CNU/v9cHq5MTFxSGiljp3CMyvORVKLGKddTYYMmSoOn2aM8Vn1iC+JuzTo8WAE7bGk3qME0yIKdjlDvuEPM0FHGIWHJPTIWDGjDEJPjmFVnHI8MnZ" +
            "VSW0Tku+sHKQfSA+Hb3yqcnP8A/uBsD/lfPznMQ/n/yV7D9tr5619+kZujbWde2TyScgYA1jzkyXucSbHMrImbJgqpIBj/JRHtItfplXWSC6DOnyPI8yUIeA" +
            "q7pJRcKUI+bkZDgsOKTFpg0VMGDAOhucZEhJSosA4atDVM9P8fCQGR0Cc9XCwSHAVaFCRgm4Ao8KcNXGo4twKBRzmVM8TaLXcTmnQqiyCg8fVyFGjOHjY2TM" +
            "SWtykIywgavAkiVzAlxEy6x+MymzgIEZLfVZY4CrjJISY8QYSHGZMqbDGm0qSt7HowwV0GKXMQ4lC66xS5/HOEfBnGMmDfO6YGoTrfA4JxmTUBJSkTMl1zku" +
            "0NeSwps/Gj/Zf7t38wl+7W4A/J89P0zi6qP5z9o3D/zzPKdHKewmdzQjkTiFERBTcoexLnKR1FzNWZDgscq9elHPa6rP8HkOcOkQ0aVikwdwWRDL9DZvkzU9" +
            "ppSE2GJKVjjNRrPlGzIQqjBCNgiocHDk4ltBSoUhIlqAEGhJiSjkEtDWQKEiteXJlSe/EV0nLDi2S0x4kkcodY0DegwoLAWwTIVadHHxaSkUgoKcFi6V1oCi" +
            "efq7+Dg2ZYqoL3la47PMka/KTB4RfVbVIWAIzJmwIKZijXVcYsb0OYWvmCM8rnG14VVUTLjNHps8Q7/hm2aURBQsVFHWxFJaGD4TjjhmJtN5VolxlZ/LPnh4" +
            "5LzzvvLTdwPg373l+cPsM1iZ/6fZT0SPrvM4j7GmzPaVaI5LKAeXHn0ucZFbvKvLJOTKSKgYcC/P8A24vMyr7FLSokOAQ0VOyB5XucSbvMwlbuIS0KFDaB4R" +
            "PXY4x2nWWWEDl5SSDkMqYhJy6yrCpSRrNmp9QqDCzJFJ9ahMESEFBQ4FM2rGaH3xCxYYjs15kzYfYI2FCt7E5QEzMnKrZBi+RElBjlHaAiPAJ0OqzKWkxFNF" +
            "iXBUY7VcEubU8MRKDi4Blep2ayKfFh49OrQJ6XOCE/iUJEyBfa7rKld4iWvcxkF4+AhImLDkPh4FYkoKfIaqZd1HuKywhsMeKRExJRnSKhu1C8J69THbiL60" +
            "dvy3+Pt3i+B/l+v/J7jNk2fzv5R/ezs8axdsC0+JlQo4wijlmk8l8RK3OOAWcwbAHhkeQx7mGSouso/DBjktRsQkDV9NGDl9SpYcM2GNIS4RZhm+hQzpEAHI" +
            "pcClywozpqwQmqmelRa4dGg1OKqCECFyIFVBQEmK8HCo8M1T0OyXZbhW4hDyDp/iWf7vdNhnqn/Mgt9jPimYlODQEjgExGQENiajRUROrMC6FOS4SEZJYSVt" +
            "llQWkCmDWh1kvhzLCMkFqMQQBQtmxCyaDlLFAUf4DJt3WIKYEdLCaLHBCiLhgIwT3MsRr3KFJUZgLVwFuDzCE+QkwAoJE7qcYkjJ0Ma8yUTHtvi3fF/5Vouf" +
            "uPsG+D96uvwe0ufzv1F+S+Q/wKM8KFdL5qqo5GhDAwrG3OEmN3WZOzi0bKYjCjo8zMd5gD0+w7tNBrvDNn6j8RF77BEzY0ZJyRzoEdKnR48thlpRW56klipi" +
            "PNqsk5DSw8dU4RLRpsWQgRUqDZCRkZNSAo6iBlrSokLmEFKBliSUTJljBEx4hZD3c4qKEWLKuwrYQGYqzFFApveIcwEloSGPEiF5iMqqut2vglJBTQtVqoAA" +
            "F0cRXc0srfl1cpo3QkHe/K4r9OhbRaKUjARImHFMzoScFTqc5AHWeIiTRBhzu8yetnicDaYsWJLiI6WMOCLiFDExOdcZE3NAwaruVU9Ty6R7eKR6/a0738xn" +
            "7gbA/5HzI5TOu9+c/c3q2b4e5AWdAw4tUoivEp8ubTJGvMXb3NQCrMshS3m2o/fzjcz5DC9xTJdNzvEcT7KNNYlIQcWYBSCMY1LWWWHY2N1BQIRQfY3o0iIi" +
            "ITEpYYpHmxV6CFEy0dhSVTIyKoyehfII5bJsACcuGRVzInyVtGqijzbwuckVzvMsaxhHFARc04w1HCSftkJMNWzXaWjSOS4lRiWjIJFroQxH9YgtaSCMMTEF" +
            "rkwFLTnklDgyKqW0zJEoKOlA834K5JI3PsQlCQsSOtSleo/neYp7CRkzZsG+bhLzIA+QslBKhcOaKsZMG7fLGTE9WuSNjGODEzqwEuds9v71/f47H6h+/W4A" +
            "/O8lPzOKdv5d1V8t7xnaC3qGRC4prlq01cHDZ8wV3uQib7FHqQVzxhjrekTfSp+X+TX2KQlZsVU+rAtEVGzyLq9RYkTAnJQFMwI22eYsLSocTD1FqniP0ebh" +
            "kjV4EaOrDQa4GMYhCRk5oQIL1MVjQI+WXCBXRZs2GSWVefRZIaClIRt0iPDMJeMmIx7mfjoYIzLaTLgG3ENPAzrq4GlAQA+RUDVe8iEejoIaxKsUh0olZgE5" +
            "JQUBRgefsvEZqOfiUR0odkyKi7FkieFi5PgM8fFYasacFJdV1vBxmHOW51htdEFvqZDIOeA24mlOkihnRqEWEHNAzDoRK4TEVOQs2KeyTS6Qs7RqK/tQmrmv" +
            "vr/46iuI9dVy9QG+ixMniu+Pv9Prn6vexylcJeYJAkSugJgF7/Aat+0GBR5jYko6nOf92rZ3eIk7VAoJiWjZfXxUXVwKKj7Hv8anRY8xc5YUtGyNLdaJFOMR" +
            "ISDFoYOswgdKPDzaBI2ze9V4fpW45qpiSIgaRy7fCqV1f0YBGTNcCzhBSMERy2bdfEpi4LPNUg/bg3SJeYOSDgf8Giu0KSiAAZWGtC2gRUncIHI9vHrFB4+S" +
            "BUIyKqvIG76oa6UAigbNXpkoFSBSYrIvKz1TMoJmo8DIOeRYU1x8IhxcEmQv8pDWiIlZ8knu4JCQUCDO8Dwen+cdJmQNritnnedZ43ozpXYIzeM8T+Hwql1i" +
            "rMNF8Hd7P5aP/vLdAPjfDoCf4Af5wUfLH7Xf7/pneIrHmONaRaCkHjop5wY3uM4ulynJySxGrPAQH8HXJ+01YkSgFgE5OSdsm1ALQo6ZcI2AdgMnr4hoWZeg" +
            "RtHKZdGgrwyf0lwiahFwbqXqeatvYSOdczGiRuJWsbCKFhGmohGXhZRkJBQqzaXkmFgQEuISIuvQY6gBLRwm9iUcfMIGj5iZqaRQhWMewmPaXNvKascxqJp1" +
            "TodCFR6OOU0SUzKzWn4nKpkFyinwzRQ365RmASHGgoxCBY61FLDgWDFpg15PGJPbNgMF1FvTS/abt1FKDJzkSVbY5SVuMsVljRDR4xxnmNOtCyOMdc6zyiqv" +
            "8RqZnHz8d9K/aOOf/KrqvnyV/Bw/RIH7YvHXeDbiAZ7WGTnMbcGEkACXgrne4TK32WVGzoyK3Fqc5H2c1x4XObIOImCh+om4R2gegQqgS8IBHht0WCUiwrGc" +
            "0jqq3bXqp2pAiEOFh2cZESWJ5SqwGlBrnlq0SIkxAqC0jtwGXls3LK2xvjAqckb6RTZ4ys5zQh0iHAwXzGm0PhUFY3uXDh36tq7aJEMUVKqY2BXe5hIHvEBf" +
            "obk4xIBHgaF6yVKGi2sOy4YtXVlBTIwjD7fB+BakpOY1ZXRORcsySqWUFkqU1GXygpyUlJw9jug0VOsEB1GyhZrPqPYt3uRxxrzKRaYERISUbPEgO2yzT2kz" +
            "SsQK62xzmVdZQdpN7B+lf/nTV176Krp6XxU1wI/zJDc+nP5c9fQKT/Cc1ih0m6lSClKMETGXdZmL7BHTZ8mcii6P8HHaepXP4/GgHmaLFfXokLEk5lCZUlIc" +
            "KnaBTfpsssIKHYOQrjwrlSM5X3blKqloG3X2b3NFzZ5Ui0gBJVMyHCLajeytQ4RPzLwBlmOVaux5TqoJX+Al3mBPS9zmSe9IAplUMWXOLg4rbOGptsTLmLOr" +
            "V/mf9At8ntt6TCckpAzDsXqO66nEJyJSRklWM+KsUGpFQ5TwZY0mtail2CqbPpWHRykJAvOUI0yVXIJG1rGkpCBlQUDGAmPEiD4RPe5hi3s4Rx/jNu/S43lg" +
            "1oiwfRYcMCej3UzJSwJSdkn1HKc1ttyzx5MnT138pps/8lXDFfoqCIDvJ/Ov/xF+unx4x97Ho6zJ0x3mGKEgoSJlj0t6i10KuhwzImTDXuBpDvkkV+iyo4d4" +
            "QY+ry4hRPbSxJTMVFOTs4nKSk5y0PgFOYzcdk1IqxCWUR0BgmTwC80iIazSiWjagJ2zCsWI889S3jnx8CxVRD8VyQgLChvkcqI0LBPTVIeOG9jnglt7mErss" +
            "SchwkUow2GOPDn08lhoz5hJf4PN8Tp/jCgcq9BgPN9m6T4hPIRSotFweCVOZ1Ws3GabKCoXNtDaSUYFVyhvqtNNMQNQQiiqTHDw8QYqRk+PQIbAujjw71hEx" +
            "M46J6dOnzQoVT/I+7iVkRsIRt0i5YNvEmpMCp8kZkeOwplwVEWJAzJOc0wlOMSNRcrZ8/l+/615+hs/eDQCAv0DQTb6v/JHw1H32Ie7FU8ah5hg5gByOucTL" +
            "vKERRs4Bczqc5UM8xhf5NAeIHbb0jZwlpIPHKxxhRPQxZSSktDjDaU4Tkjf5eYpDZZ48gpqZKc9m+EgZC3IzfFpq4yjXlAUeJzTEk0+oEtFSRWwZsVLcZohk" +
            "dHDr4RSOPMVMCWgxZUqsjIrb7HORKXfYZd8WHPAKEypyLuoyr/My7+q6bmiXQ45xucDDDOixztC65JTya4qBAgtFk3TVT3UheVaqEJhyCoSvAGtWIGs9af2O" +
            "y8hJZZRUSnAIais+6velR5c2HgslQMAaawR45Jzng5wioEWXqxQ2Zp8lT3CehWakVHhYw1ga0NaqEg4Y0WVXY3ydwaMydyt5f3H77NsXbcyP/O4OgL/NY7gr" +
            "9pfKP9ft3W/v0wX58jjWsilIU3Ju6g29okuCjJwJJQOe4/dR6Zf0Fkva+ObpnE6y5Ig5E97hNkYkFFmfvrY4zw6biFS1pYVR4Jsvl4rSCnIVCCEyKnxahAQE" +
            "LJTj0ee0NkFTYvOVW0zGmKkqeQoI1QMSi+hgKoBQbiNkcFmzk0Q6YkKqioClHeiA21ytXV9sVzXn/02NdaRjlRRMGbFPyIM8jtcIEFJSFlbKxyVjQUUljxbd" +
            "puMTYiwp8STsy+Lpeo3Sp065WkBpVR0YFsrBlFLVkj1cOiwRlTw58hWqRYcVhqwSIkoSNoko2GNMwnV2ychszK66PCGHBVOWhHQZMyUhpMuRUkUsFNBiRKYz" +
            "eIrNVvMPHB8+8tq/tt/4HQ+A31Esyi3ctezHqz/W9u+vnlAt1pqyRE23PkXc5jVGiGNyUhy2eZEHuManODSHLgIdc5ljQiBnwR4VDhmBtREBPUJcKxCujIqU" +
            "Nh1CFaR45DI8ehTkljTOWlJqBVKfHj4Bc6YqzVdbDnPcWtNpLYHhWNV4tFRk+JTMCaiY4lFPjs8R8zIjcnI28a2Si8NUnh1oSdw4vpeqiFky55AjOlzgLCvU" +
            "vpH19pcrw7FKRoBUsiTAxRqf4KLeXrZI9QJ+WutSyaiQtXCslHBUUVDiySWiAmqTv7zZEai7VXVVscUacfPOzFggrjLFo8QB7jARFqlijyOe54Ns8CmmjKiX" +
            "eO7gEDKwinOassKUJbcJ9JyVSsi2kx9Ls8E//jPV77QDze/YG2AXI1zPf4zvXPEftOc4pS6F5uziaEZMzDG3uMJb7OMgjsjxeYBvZYfP8kWmhLQICCg4JtMR" +
            "N9jjDjOOWTKkQ0s9bWiVHgUBAoqmgSmqGoplhXI6hCQk5His4JMoBgKt0KXkmDElDivqsmRBoVADRWrLSJWRUlsSuSrlYEgBIXndUbcWHhUr6pAz1hEpoTqc" +
            "pUeXiH0KMlZYYUeQc4cJBxyzysPc2xBFDZfQ+rQaFX75no+YZar9H8GjQ0GCp4kWFI2tqgcUlIAJMkyiUt1nskYk4eBiVrsRS0aFyJpNsj4BAS1ESkXGnJwx" +
            "I3Y5ZMKCOT3V+tiKkY64wAUOWDAnxcdnzJwT9LmXhXaZsE9JzlAncVha1S+eL28P3vwFPvW7MQD+Kr9A61z+V/iOrv8oL2hNDiMVjZwrlVjhiDd5jREZCcek" +
            "DHmWb6biFcYEbLMtH4dMjqaqB/k5FSXHdNmgR58NKjIKE5CDoQiHDKGa668ch4BMeU1ykJQhBhriKqUgI2ZIB5cxI1K6DGnhs6ybhvI1IKJDKB8RmqnCUYrw" +
            "TSBPKRUdrcqUMSPWKZ7iHjoMOdCepkIBA0K2tc6MW0wYcoZ76dFrvCXDhnTUaE/NUQoEoknblpSN/CKiZUs5YAWFDB8Z9ZtPCZXKBrNSYZKMwkrqLQKHtHkv" +
            "lE1D16WoxXy0qLffpsxos6Qg5Zh9Ajq4GmibU6wx1QFD7iNhSUFGF4c5MSuU7GrEEo8dPFJ8naKvkTEoXoj3srdetM/87kqBKoT44SdnP+V8ZFX38QwdHHLG" +
            "HCFWadFhziV+k6vMm7mtzw5P8iKXeIU2z1MSYCw55BIxPnu4dIGSY0Ib0GeTDgfM1bESCPFMMnI69M1TToI1qxwpGYE8QzkdPDlUjKkIAM8GKhg3un+/8XnM" +
            "yGnRbYpFYRRMyXEVYWRWKjcPSC1ERBhLtpmQYDzJE2SscoU9ciIKjukxJGTAM4yA09xLt1micagorWSMS2gStGUUiAUiJadF1DjUeJRU9M3qebJVX/60XSsk" +
            "YZVSDI8ugU2VfNmdPiStHc6sIpCHWEBTHRgVAwuVYdziGtDmmJgeEbDDQ3TUspLbXOc3eICP0uVtJuyzRcE1Yh6moldjI7nNPhnndcFMX+L66cXPulHn739z" +
            "+S9+xyYDv+0BYHwLG/zF5+P/0nt23R7lMVYFU0pCInaZ6iwz3uQ1bhEzI6Gky2lepMsvskebNTZ4lIgDXtU+Q1La0Fi/hXTsDDts4pIhhhYRU3MdCgqLcFSR" +
            "Wj0hyMACXHm4JHh0yBtvr/dmAh3NzFM9F+7jU5DhsoVDSCkhErnICipChEdKB8dSjMAWKnBVP0sDNhhhrCHEPnukeLjkzHQbuJ8uq2xxg4CKCK8WN+BQqjJI" +
            "SRU0zImkyfB9idisSTlKrG7xWtnoP0VGbqonD5RyrC6RExZgDh4BpdU7zhGoAEQIlJZRA1tCPCsJbFMr+NxhTIbDOsNGLGg8wQnNeJk94NOMeB+bfJbD2qNe" +
            "OSXn6DBETCkwDrjDI7pgMDJtzn9sbu//72th7e+KFMilS++R8m+VL2zyqB5VG085I7xGq1Oxyztc4zJGjykFfe7jG+nxabtISV/38g3sENHC5SUmxHj0aBPQ" +
            "ZYPTnKaDIRJK/KbDUVEqsJYcJZZQYnhyKJFcFRS46tEmsVQ+AS3zVD9HYzJ1qPstFTMSoFvPRpVilPgEpsYu1TVHDg45BRlLJRSYMsDwyDhkhQcJ8HiHMTEL" +
            "JsTU5Wytyl+wxzr9RpKQMG/MWCt8XDwCZJ5KcyjIVcoxhwgXl7hBHibNYMsjo8Qhkk/Z9IUckINT60qxRjLhqFAsgURFqczq5mqp2inHxaXViMFbdBk0eBgR" +
            "EfAij9KlTZd9LjcspWcYcswxaQN9hFU2KDggpmSBz5QVbXPEyKJu8sLs8A++9t32J39HmqK/zQHwn5Gge/XX9eE+j/Io61TaY8p1jAklDgsu8hoXcTjBmBkD" +
            "HuXjzPlFu4LhI11glSUHxDi8xTVEB2ixwipbbMvBaOM345+EkpI2AYUSUt5DTmUyQgtkVHIUUSkjUAsfD1NlppKAtnqKiGowoQXy8KmUK1PeFIgZM5WNAC9Q" +
            "PX0tgZwSyaeUT0pOzrssOM0jtLnBLSaMmDAhJaDdYNd3CLjNgi0GDbEnwaFDpoqYwgotyVWaQ0RXdV+/RvG6TdhVjRQ5aXSs9U5BqbLuV6miAEMOLg5CVqgG" +
            "C7jyKXHk48klR0SqN83qd0mpDhFDVugRoUY0N6AHLLlCxj7XqMjY5w7neYhjYnIMnwVjKowObVx2MFocgp5iRUfmdPPn0/2Pvv5v7BNf7wHw3/AWg4ezn+Ub" +
            "N/Qo76enRG8z4ZA5d4hZ8hpv8E5jKH3IhC7P8XHe4LN20CzqlfR0nZe5zDVe5joTug3tc50hAwqQYcyhyfFrsvGcjMLqnkbBRD5dAkoVuJhK6vltQsyCxESo" +
            "NqsE5FoyIafPhtYoMRIgIgBmEl1ajf+LMWKJNavzEDb1QUypkorrlvMwG9zmLd3kBmOmTCxGVEQ4SljhBFeJ6eEBLg49NgitoEufiFiV5cyYk+i4abJWuFbI" +
            "bfC7RUMMcpsRWaVKkupkSj5uo0jy5DTK0koOOZlyMkyu5eTyhKQazOhZ7T7sqE6Peni4iJySGTkxN3mFS3yR6xxR86snjLiXh5kwp6IkJOGIgPNMaZGyoFYs" +
            "ret+Ko2s7GXPjm6svvUsn/z6rQEM+BNsP5z+bfvQkAd4llAVE+oBl/BZ4V0uc4OEiBlLSrb4EI/xeV7jSL45zXP1nUbxXiGOScjosU6bFh0WzSu7XlrJKOgh" +
            "KhJLJTqSJarMYZ0Qt8FMeRR4FLYAzEoirSqgYyhhSWEBa4SAmJBQZ861Od3MchwSZbg4FNQbWSkZIscjx6HAxfCImdHnHBUXucw+MTEZMQ5jUgqWHLPODme5" +
            "wnGDsK2IqWzZXNtQXXyMXMeIgtwWKvDtvWmwi09M0OyNheY0mwQdAqpGpVohCuUElFQsKBTXrVBqeqkoqOoGq1mzFVHXMJ75OibHJ2r2hZcYM65znZp/4TCv" +
            "BRuWM+UTfEjfCLzbPIpKrhJzAY9jcjJCptzA5SFGEken45/aX/6T/8V4lT9NyC9+vQWAAX+c4QPpz3kf2uARnmBFR41ZRUpOSMQdXmeXhJI5czw27OPco0/z" +
            "MmIVR1Xjnk7zvI3wmBPRZYcWYCyafLWt1FzmVirAZ4JnrjwiuizxrYvbKEYzFebJxawgw8PFw1On/nqVW8BQtQPwuPYTUEBoIb6FMvZY0Caql0vkmItHzpIc" +
            "TyEy1zwSpYSETIitYoN1XuMmE+YsWQIRsGhK74o73GYbn1qhGX2Z+w+poamJXAk+GQF9IqU2Vq7KgvqnN8NTRA8XD1cdC1VgtHGVAg712r1h1tZUgTkccsRc" +
            "Zh4hFTMzfKrmAWONQNrFJ6PEp82ClCVtVnCAgDkL2qRf7qi1aFtNQl3wyzzL7+MTvM2CjBZL9hnwCDBgTIzLiJs8wBMyC218dvzj//7kkU9/gR+Dr78A+CHm" +
            "9E6XP2MfXeERniPUERNGtImZ02FJyivcICFlQUXEOT7ACb7AHmdZoc2UQ4yAlH0C6rfBDJ+TrNHHb76yCg+zuM5hcQmIyfEackI9JMrkU1gHU2WeggY9W5d0" +
            "kkNCgU8LybH6LVKS49EhMlcFSxwKy+UTSrYkI8PDl09mBdDBt0AZmTwgJaYgZknJNi/pk4wZc0xKi212SLnGiLGKZub6UVY4Zr15aFRmNaZE4MplZrkSSipi" +
            "S5E8PCQfWUmLLrKQFhELStpMuEmFQ9H85nXPf4mpS2QDtcylzRKptBI16/wVLolFDXixaAiisRaETRJa4tAnILGRFiTmKGdMwSptXIZsU7HkJl9kyu+hx2sc" +
            "M6dFzrtEPNtspfW5yZGgz/v5LIuq9Uj6kx//U8MvHmNfXzWA8cP8C6L18ifs3+/pSR5lg5luM2KCy5wAj2Ne5caXd586nOP3MdBvaskTXOAk/UarnxECCxYU" +
            "5EScYYvtpiRzSMlo06Go1fGCypaUsi8DqUqlchmar0ypOYLEHAmfSEEtHbNUPr2G3z+vp8J0CTCSep3QekIFWd1DkgEDHFwCtRRIKlRRqFCqRB4RjnyWmum8" +
            "fpV9YmZ4nOIxznNKq1pToLgpWo8wNrnCqcaTskbCl4pJlZOTqzQpJGw6PAEBGwzZ0Ek5aqvQWCPd0TVd13Xtc0ymBbFKWgR0GXBCp7nAFlsUek2fZakWDiZh" +
            "tccBEaWEi6+Qgoga1V5TdzuN5rUelzl0lbJQTG6O1hgQsK6TbHOKDTpqcQXxDA7jZkBmjDloLrixpEOPFI8nSZlR7WSPPv2b//P+Z34bp8Peb0fy86eIhosf" +
            "cf5Q27mXZ+hrzGViHDyOCAiZcJFrVNTYkx738QIxv0rK42zxEBuM+QLXEB4em/SZUzBgnVXaxPjkTcEZUrKgRpOUGKUcOrRpNf4oDn1OkpCQNJ1zXyUQSkTm" +
            "kBpaxyVjxIxSa/TxLVPG1CK1CRkQM6HCJ1dORWgeOQs8HDJyfDpKyRuNpUslB5+YXU7xWa6SkrPBfZzFwafCOEOfk+yzxwiHz/BBVhmSg1kT2BmOcnK5FjbN" +
            "yZIVtVgnkIPPhF1LGddyiEbR0yaiQ18tHA1o0abVQCPnWvAZrthl7rCqdctxgIwWHjmZAnwKFeS08Vg2EEaXhJykWRGtmsl0ixZHHPMeUMDFtQ4Pcz8Fr/JZ" +
            "VnmDhOdY8gqHHFKRsiTgkaZD5RIwoSfHnlbBl5S8v/iZ9n+SXPrB3zafAe8rf/3/E9Z6ix/kOzvBQ7zIiowRc3JKSoZ02eUNLpGxwi4Ofe7no4z4BMecwmGD" +
            "swjxiF3THoFJXgOzGjZEn6LJWV3qlMNBFCZ5VFaoZW05VMzIGj7cEVMZXQyHgA5jSozMauGZZ4s6c7YtlbSZUsmxFjtyMHKOGpWlySOkbe/NpF1WER4lx2aA" +
            "yRoQide8aA95h2MiHuQC63TJCMksJmKDAV3WdY1bXOcztsUlrdFXxxbkmNJmJisZbeuxwwoFd1iyz5w5GamwLuv49OkppE/b6sl1nRqWlPjsUvIuF7nGmF1N" +
            "6dgZtRpxW9gsdJYWq8eABTmxWuYRm6N6nhIQUyBCkrrPpC18IgYsBDlGj1zn7QwRc85zm3dJeYmKR8h4udkhFreobQEh5RrCp0vEBZUY44/lP93+k4ub9ts0" +
            "F/4KB4D4QYat5Z/X93b8bXtMJzThBrv4dJmQY9zmdd7CcLlGSpcH+Qb2+CSHwIIlBZfJrFL9eWSqfUu26NDCAYubtp417J+QLimpsFymdVyN0XuIERZkVqnm" +
            "npkCk5Z1kYnIEY7eMyvylJDZEV316Sm3tFkgr92CI9YpSc1p1JiRdWTEVIS08Zsl9ZaFEgk5U66zR8n9nOMsAxxiPFLLGsFDh5Ocsk3O6SoHlAwpWFIoN6if" +
            "+B4dTtJhlRELRtxiD+TQoss66/Tos6bIAgxI8BFzLcEKKnXIucGUV3mFGWJKTJcz2iIkx7GKpQr6ippwqR2VUwq51pFD2ojueiQkzZJqjktKxwIiefWOMkva" +
            "jLhEpgWr5BRWkeoLLHkah1eZMaGHx+c4ywN0mbJKSMVIa/TtGVIVJH8gvxN+/5+b//a8Ab7CYfZnWdD7j/KfjHoX7FE9gKsjrhGT0GGOIV7jVVJWuUFKwKP8" +
            "fq7xqxzhAh22OYmRma+S6xxYoBYR6wxoU1JQWolHRUcFGTk9OqSWEzfCBJd5s6znEZCZiyMRmKOc2AIZqDLhK7WAPhEeKTDDocJhSESFMSfHodeIxlxWKLQk" +
            "sjY5hTn0FdPBx6VeiKlFCZDJoQLmvM117mGLNsLBmJvVmkzrM6/X4GlRMFGMQxtZD2SUeKwS0iajYpeMcW2mbRtsaZN1+oSEeAaJfIwlaVPKLqjwLCBSyRGf" +
            "4w2uU5KRkjDgFH3WqCynMo9SLo5CgmYPI2yuRm4F4BIpsBSXQkkDhMwpkYmKFnMdMSHmmDbbtCiJiEntOhmuSlye4QG+xBcYUbCFWGOHU/is4RERM2KVF1ja" +
            "LzBjvkx+LPzrVf5TX+sB8J9zSOcj/D33zLnqGT1FzFXtMidniU+9CvIuUwYcc0jEw3yYK7zOYdO7qJWYVZ3aWMWBTrFCh3XUoMETCosJ8WWNpVyGWUXACkuO" +
            "MURpNe4qpSWPHHCQLcnVJUBKcBFmLhFG3Q0xjBYrLG2E8PGlunlqIsGlT6mM0Dr4yAIFpITArP7XawcAPHwFFFTUNhZqeu4xDmYOYm4lptTq+a4rj0xQUZjR" +
            "pq0WXRZUwB6HzT7yKn22WbchHXkNOKumlbrmaNmIJ0pKYlzaDDBu83m+yASXGSNS+tzDSXyrjTpQYZVcIpW4RM0MRSYFVMyt1hrVSqkulXwWVs8WIMLDSFSw" +
            "y5TbzGkRNiDGlo1oq0NORsATPMZv8lkmrBGS177DtLnBBAeXLo9xnjftM8Qk4+z7fun/8wf46a/dADA+xkP0ns//VvnMSfsIj5NwhduCfXbp0CPkMpcY47Fg" +
            "yoY9yLM65hNMiTAqSvYJ2CQloYNxhMODbNKl7mlUVjSjpohMUBJSmIF8GxIzISAi4IgeLkWzFhg1r/iSNl3EHEcLfDwyzNog13wCc7WsacsW4cshZYkrCK0O" +
            "jkqhtRtfmgRo4eKTENBGzeJi1wK5VMyANh4pC6LG2be0CoeShBlGYokqk3xKYlrq4tGnzT77HLDAQayywnkGnCTEx3nvc7aixuhqZiDVgKs2FRN8hgwYccBn" +
            "eIsEY8Y+ORH3sUnLHFJ8sOI9wK7e8xoIG7Ciqw5zK0gwWnRq1al8ChMFFRFBPT5TQcy+XeW2AkLKBhYQs9Gs7VS0uMBD/AYvM0OsEbHOB00caU6XFusWsa51" +
            "u85bHGr+Nt/70ic+wjbf87VYAxhwjt4j5V+vnl6vntJ5StVS2CMKIroE7HKdY8QeBUMe4QWu8SYl60BMikuPOTfxmyljxQn6RO+lIBzi111s8qYwswZsCEcc" +
            "49PCWBA04q8BeSMFcwxa9Ik1tlxqWPsuHbrMSBvXrJSQDSol5Dh138OcRgAX4lpOTGJSic8KoqRihYg+jjwDFxMsmZOz4ICSPWCVYxas4CuihWs9OngsdEyl" +
            "uh+zyoAVbvMuEyY4RJxmyGlO0WkAXu/JnGuGXU5FjEOpgpR6CTLGCOnRZcE1foM38clJOCRmwBm2GdTVk7nQ1CldiRLeM/moe0M2AzqIjISIkEo5CSElAeA2" +
            "4vYaItPiBDl3iHEx5hR0cQGnQbNfxucJEt5gQYHPEa/oYSstIlMXjzGOrepBy5lbdX/ys+/74+PP/96vzTfA3+Rd/M3yv3K+taXn9TSZZtwkI2FJizZd3uJ1" +
            "jsjJOGTIczzFPm/TZ4hPyk3GxKQsGJEBPj12OEGHNpGB2FfbVkjIcOTSxmGByInMaTYIrCkeRYiHqTZQhZyALmXtnU4LD2uYOz4lIjTIrUMgl5QlBubLN1/W" +
            "oK0kkRDQb9IdI1RgIREOS1IlxMzImFMwBxyOSZuN4x5GgkgJEB4rrNqAFfZo47BKRcKYPR3iELLJDudZp12X7V/+0vJm7bOksgKxJKeQa0auek/AY0CfmEt8" +
            "gssYczKmpETscAbHuojKShmu+YIEVy55nZGbR4hHTg4UeERklqigR4UjB9/qz7YLLKCRY49ZMtJtbhLj0GWVIXO63Mdmo7N6m1Ue5Iu8Q0xAG491e5RTzDWk" +
            "4I4Zp3QPA/slbpGp+Dfld9qdv/a1+AY4YNiK/3zxB3o6y1N02ecdxhSU9MnweYdLjBiRUzDkYZ7nFpc4zSnWCKhtjvYRIe2GAbRFny4yU9yMzwLmlJSSCZeR" +
            "PEpcazNrOuxuk9EPaFMws3pl0WGFDguW5ATN80lWUpHIJ0L4VPiKKFkSI0JMIZ6qRlWTqqbIrTTMzjYtfCY64tAyMh2TNDMHhxKXAI8z9ImRtQlwlTRP7SU5" +
            "BUvN7Sop0KbimNvNpTnJSbboNu3JZjLcvOVKUlwSKqtIgZK4LqkJSXAYMMBljy/wOrcBkTElp8cOa0SUzKlrjopURf28t0o1dy6QrJ5teAiXOQUR/cZp2cG3" +
            "euHSzFQ2tL0ax9KiXqVfENPGA1unqy4XWOeA6yy4TsSHEe8wJWeDETfp0LMe15gy5JDKHuQ5JbZv5UeK7/P+0p9NfvZrLQD+X8wU/TH77tDf4WOs8a5GjWCq" +
            "Q5+AO7zFO7QoyVnhfj7Cu7zEJiE7PEbEIRk36TMB+oQE9BnQosJTgkfEgMxqJWcHkbCPWcCK5hqzZI3SjMIqRfjmaUFOvf/UpcOCAwrCRtMYWo5RAJENKOvi" +
            "1RxNa3MKegqtwKHVTILrU89pa8PrmGva54isIbU5+HQY0KdLRI8+vZrLaZ4CHI4tVkWfhMrmZHJsSUXOqww5ZE7IeT3IGVza5mCYrGF9lg15M8csIaLimC4u" +
            "MVBQWktOs+zZoss13uQlblLikRNT0mKNTVzzqAhrEwuEY55Kc1U13jAJubmUYJl8IKBNQqHAWiQqCSykBPOFXErcekJhbhN8a7SYMSWlsAqH1Hb0GKvM6LHH" +
            "CleJ7H2U+hILUhxdpbRnuELMQgl9E6/xJB/hExx45fck75z4u3/efvprJQAM+A4mDD+e/YDbH9rjdHWNt9ljSd1imxPzFnfwgZQ+D/McV/gcMQM6PEiLjB6P" +
            "8CZvE5BRMaBLlwjXYlV4dOgyxaUioVVvuNKiRcWhGaX6LK1VN0kJ8ZmQERJQWodIS2bNKoisoEVWm1lYW2LWMKGXqu2H6lZqRQuXY2Xm0yLCUWVDNgnJGPEm" +
            "KGaGcOgwZIUBa2wC7eZN5DQFqxpMyTqVpSwVMaVi18BjnzvE+JzkWdYb7G5F7RZT4RpqRmF1k9VSHBYUdOTanGMGdGoPMTxahIS8y0v2GY0aQMoxSzx6rFlA" +
            "REmIa5Vq5WpLZaMqGhM0Yz4fBxqPhIo+LRIWCq1HQorokFEYalEj111aSsxvtonBQxxjJMzYYZ2a17HDKm8x53V6vJ8RV7lNhxX2dJENMgISjhEo5oxetF+2" +
            "qp/+4MGNL/ziV24y/FscACmwz5kn0r/inF61D+o8c/Yp6dOhwvDJeIurLMmZ0OICH2bEZznAZ0HCpYZjMOaIOR3KZrW9S06sNmaZSo6oFJHj0SbH5OJR2hKr" +
            "tSrmkZOBApNKWVO47rBgTgz0rFKF4bCksC5GpdriwqcipMPSavR3CrjUwrYhEZKsZeu02NXUrjOlqJ0WGbLBgHV8XAQYWVNKl81CJoqsi0OqsR0R24I9xnh4" +
            "JKzwIOc4SRdPdX9F5JY1SVuNc6mlaSVGzpKSgDaZ5U1JXD99A1xahNzm07ysY4yckGNiPNY5zZCMAhcw1T+TZ/XcApBrFa5cTMK1vJFJO6QWqMXSMkGbdY5Z" +
            "sqqyafCGlAifpYomcJf0MDLLqRgz5BJzYELBFWZUzPV5vsFeZKFaUbvgCi4Dmh09Btwk4BzP6POk58qf+cBk/Nm/wZ/+ihSsv8UBEPJtPLeT/Xj+5LY9onvs" +
            "kDvsad6s0DksuMQ1SlxmeJzjRQ74depZ7YiXuUxEQsmMCVNc1unj0G/6HYavmIV8PEpchmRN2y5lKo+AgswicrC22swp676IhepTkGEEtK3ENWvMTodyOLLU" +
            "QrVoUy9CZlYQ4RHjSpjCxh1SDFkl1pS3uEahiEEj/Oo3soP6Mk5JOWbBnATe0+jTZkUBxpFdbsAiUOEQ8RhnGRA2LYma3FNSElGSUVq9qF+QW0qLpXIVFuIz" +
            "pQIKOg3jpzCXFRlX+HW+yJKKFHHAlIgNtuhbXeZ75BbiqqqtlDDMBBZgRCbF9t7jzEGYVWTmsSqxIMdpcFzgI/WIqTByggatWzsZ9MgpSZjYTc3pUZAxp2JJ" +
            "YD77+jU+wof4BFMSXA6BJ7iPA1atxRvyyZlo286T2OTh/Id633Vt72tCDTpnJSx+oPgjPeeCnuJQV/WuUlxKRmQsuMXrxGyxJOUU34jLJ9inxEXMyBhzh0Mm" +
            "JEwwVhlSE5nrJfCgyeTr5XSIm82sJTE+LSrLcKiocLVCxkwFJa4NFbFgjFghJGoMJSCgR8GMRIE26IOlyqwStOkpB1oKmwnvgA1OIV7TG9wgoc8FHuNxHmCH" +
            "gfmgmBSAI3bZZ5cj9hgRk7Fo0sMTBBxxlSvEHJHgaYfHeZrzdHAbvWXVyMRyMrlkxPhyKUiZU6jGewFNAzQjY05WG+jRYg3pLX6Vz7Ns5B0pMwI22GQdnxzH" +
            "jFI0jCAHgWQONOj1Dg7Cb5qbIqeUKw9hcogwElUEjVdxgVdrQ0VToRTU/gQulUpyRpri6JAJE3IqFkSEuFow4kENGDV8jhlix3y2OGKikDmu9XnURpqRnSuy" +
            "wSf/5+rTX4Gt4d/SAPjz3MPhH8l/MGjdw0fVZ6Jj8ppEZpEi3uQiE1xiJmzycVJe4daXlwgXJFRkpIQcs2DICbqEOE1XKMK1qtFHFnJwqYiafduADrE5NU8U" +
            "10IqZioQq7ZDoZiUkK0mG55Q4ltbMFcmqUWHFjMmVPTI5Tc8nxBX9S5An4Alr/M6x7S5lwd5jAfYYQWX0lIttGCKh8M+V7nKjeZpmJKayOSyyjo9jnmDI6VK" +
            "5emsPsjzOq02UAE5tci6Tndc2jgmXNXjsprV75FyIIdcNZG5xKeFgytfnnoKdZFXeIV5UwG5jIEVNlmn3VDdXBkuCHPkkjTzaY/Caq5SLPBp49mSUHW7s5Ij" +
            "w1jBxZFLSURAqXoJs8MMD1QnFB4ebvPpZVRMmCtjiUfGCI++2hKFRip4ioB9Fvj0GDHlfmbcoUVfZhUZJ1jllkrXHp6/MX3nZX7ltzwEfssC4FNscMT0xepv" +
            "uNtn7X1s6zYTZaTIKtq0FXOFvWY5ZJOPcorf5AZFQ+J08DgmISdlQcaQbU4iHDJcXAubPama7Onhq8ChJMUIcDm2mu9pRIRCc6Xma52hDjXB6DOwTGOgpEMX" +
            "VwnHpPJsFZdJbRGkSLEifBY4dHBI1OM0MOfz7FJymod5ggucZhWPipyYBXPNSIjosMdNxrYgoQA2mkoAbXIPq5bzqmKM2Hb4sJ7hRJOB1nVPSaH6+le4BMgM" +
            "F0eQADkplU1Z4qiFvow6rzWsrkIG+LzDr/A5YtTAXUYUDFllSIei7lCpaGa4nmoYoho6UFuhcpkASkq6kgrryTMTpBaqT6JIFVKFYYhQnmqFaIBD3CyHGmkT" +
            "xIYHHGtJQkzSuC27zZ52zUlacsSYFJe50BoOo0ZZOyLhHKXmpJ3lBfc33j3ocokdbn01BsDP8yydU9nP2TPb9iSnmeht7XNMQo+YLiNe5zqOElKGvI/HeZ1d" +
            "1jnNemMe4SOShuKzyTbrzfXwKYhokZLRsYpcPi02tGjmlsInbWZ6DiEusCDDYVVDjlgQENIi0TEejrXVbeTYofpWCzGK2lyagpwA6BHgE+gEfd7iIkes8yBP" +
            "8CjnGBDhUJCwYMHc5pows0BdxjbiiCkJnaYznuAR0tZJdkh5HUdzEk7wAqdUL6WXZDWYpTG7dlXr7WsHsEq1cMOYARkVfQX13LcGvZtU4RBqgMcd/hVfIMEl" +
            "I6diQsIm2wwIG1trB8B8GZU5yjEC5aqTKafZny7wcEiomqrEx5GPg1TU2DCjkZLTVBTvgVtEpaCpg+qBoyOHLq4CHEJWWCWgwxlOcz9DPI6IeYAphxSEeKSs" +
            "aYucmbkcyaOvWIGlyiw/WW5uf+IPLf8xLa5+9QXAEWIQTn/Q/nBXT/E+FrrCgWpz5x6+7eotrmLMlLDKc7zAS0x4jIe4hz7CpUuKS5c+PTbY5oTVJkSBKvOI" +
            "amcTKplaFLWyR6ImFdQXpiRiWI+HWODSwVdMaYF8ClxyXCJqDlCLOp+dKyevOz/yKAlp4dImJNJQxpTXmbLDczzPA5ygTb05VVpGrIwFiVIKYq0z5wZ75BiV" +
            "BaQUZHIJ6bKq+0ntVSruKOMePqC1Gk5O0ewp0Cz0uIBU4lFYpkRzg0xmJblcQw4ZC9XAE5cciRoFL/G2/QqfIW+UOSVTKk6wyTn8ZjrRUv3/kHwqHAWAq7qH" +
            "VKEvTxwcAjk4hAJw1XjbSA1O15qU1Gs6Pi4uOTkdjKLBtXgEtUxCHbXxiejTpkWLFU7wAKcZECFu4HA/Y2KgS8oEX21iBepYVyX77OgCh2SW35PGb3/Gqd7P" +
            "v/nqC4CCWzh/OP9Br30/H8B4Qzc4UMC4biTqFtcQS8bq8yzv5yKX2GKTp3iIHQJmxM2HG9Bllb7VaEC34S0ILKJQSkRmJshrIC0hITMKE6u0rNCcom6QWkfG" +
            "Ele1H2IJ8B41WvUOwAxTQAe38Xv3CHBw1JWjgH2uMGObJ3mK++jhNRNYKKwkJqu3aUnI2CTgOmOVpCwp5OAoUo0EWeeszF4mYcJCj/AC/XqYxZLYJsrokBI1" +
            "HB/wyJTYkqqx6avFBqipE3AUUjYLQCVVvaKuV/kUr5KRE+CpNpbaYqeGgrFkQZfeexhfRIgjGipeUM89VAERDp5cM1xaclVQsmQIVFKzDuk3VntBvTVghq+A" +
            "EpmvVNT7G4ZmBHiWEapFRYiDwwbiLC9wgTUKDphxlTPscMiSqiHv+ZyjoiTRlAyxRcguuZc8MH3r777zMb6Tf/rVFAB/lB/mCquPVT/jnN3mG7XJRW6pIFCF" +
            "R0WX603xeEikh/kwe/wGhsdDPEIHMWCPtxuFi8sqPaIaPd5sU5WYSaUqSlvIVZeYghCTR2opuUJtUpIoJzfkMaCtBWMCQlvS1nteLmauMiVkLEgQ0KKgNENy" +
            "CYgYMiBTzB4JGzzIE9xHt1Hi5GRWkFIxJ2ZEhikjps0JFmSWUimreyGqmn7OgPvo8iaHXGHO43ofXXISSgoq82jTUyVXJVXz+wtXUkaLNk691E+Aq1SpcmWq" +
            "rAaYCKyU0WVFF/kVLjaQ8xJHLe5lwEnWGDLAJyVlhyMCtQlwzaUikJE1s2tHUcOxqztEoqBQSUhbHjGldTF1GlGgS8FJxJyKDiJVYQ4dcgJlxHiIBFf1CmVB" +
            "JZ+QhJyMhCEvcB8eBV2uc5kJM+5lwAGHJETEePgNwMVlRkZoEegY+tz79K8cTn6AH/1qmgN8B/8SZz39ofyxgT2lDbvKRA4BE9aI2OBLfIlDXHZxOc03MOLX" +
            "2aPDCh6H+OzRb3xMKiI6dImAXI55zeWv5CjFxcdVRadh9LsqLQFKIttiyRSXEk8hDj4zFnTwmKqNz5IMIwRVhPgc4SEiotpWAocQhxZ95iTctIoznNYJNgka" +
            "y1QalX1FRkVuSzy9x+PZ4shucIxRmL5slCdEn3N0+aIO7CY9HudZOhQcN0O3XDWJ0ye2DJq2Y0FAaRUJJSkJLZYc4TQIxdwcKmpCUKVa8H2Z3+CaWYOsKoAz" +
            "tHmRLiEeRyw4xwF3mOBwPy6hCkSKGDClIiRjQYuiqUqwulAtmdHGpUWsCd3mkVEQ0uaoWWmMracU8EkJwNaUN45hPissmOORmoPUsyUFc9a5pLIp9hck5Nzm" +
            "Eu/jiAX7HLLOZQX2ImPN8CjVsYlO2Q5LvYs9x/d1v/9PpYfA+lfHG+Bl/hkDL/5zxXe7zhP6Bkb6kvZVydERPmLGRY1wqIg5o4/Q4xPcwrM6HXlVl7nKF7jE" +
            "LZaE9OlTM8tqTF+NtTX55klWyKFFokSeQpkZJRkRQzLmdZfIWgqhcXIMzNEKLSYszNcaUNA2R8dkeHSsTUaOo0gtfK0QcoldSlZ5gmc5q1WCpqATEJOYUbC0" +
            "hEoFviTDYUjILhOMVDVGpQbbduhyH6e5zG1NWOEZnqatKcdk7znJW0VbtWNZhSNX9TZx1ihHU3JKpjUtQwUVMxMOLUM5Di16RBrpE7xEjWcpyUk14BTrbLPG" +
            "aXbYJCLgBDXiccGYzYY2Udt6u2TmUaogrNmjmBx5qt2TRYxrtU+ZKx8XZI0pay0HRB4pok3JESGAMkBSw63m/8/cn8dqmp75edh1v/v77Wc/p6pOndqXXqoX" +
            "kk1ySGoWiZmxR87IkG0lsWIZMRQbiCEnShRIMuwkcBxYjiNbWaHICqQAgSFbQeJMkhlpLHE27mx2s9lLde3r2c/51ndf7vzxPFWeODOahbMEAxBDNFmsqvO9" +
            "7/c89/37XZdtYmC2LkzlKXf4hHs85RQX4QSPtzniiAzBJZQ1QUpR+tJDaMSTLTmW0nGuNp/uf/KzNPzq78s06Ed+ALYZo3+i+Xe84Rl+BuRjHlBgUH0eHvd4" +
            "RikiqSzLl9jmOzxF8UiYc8IxexzLc1KO8OkzpItDbE+CtdE1iKMtIkijkVR2MqFa42IQJwmFqpgulkjNHJeIIaEY6yL0pWc3pjNJcDSUSFsKKcW3LeNGnnNH" +
            "hB1u8iYXpSe+/ZgYfWlGoxULHC0lEA8RqEgEQu5xIimFgfGjBLTiEzPgPA95xqH0eZtbBCwksWPHFhePCGOkNBMhsZXGxhLzGku+m9DSEWhZo0+ESkasy9LF" +
            "YVe+wbsYFV5FQSUOQ8xo95iMFJ8NVumzyjYrtCSywCcUX3wcGjzrnnSpxLXXfEfQ1iaZBCSwUBnBIZDQtttqQqbSo1WflApHG6kRcWmpyUXJtaCxN4cQVwtO" +
            "pKKSPfY4ZM6cCTEOBXMibnDADMWjpsAnois9zspcdsnZJmcGcbHd/drXJ/8e/P/DA3DKL+Jv6v+qvTXSH9dtucdzSRB6tpH7lKfkwBSfz/F53ucHtATqUTND" +
            "mZPK3EZ1V1hmQGs7RiG+GmqmmP2vtISiNIiE1s3Y0MdhIRWIEJo5htaioBUqPgtSYEgfwdFSphSE9AVz3pYQnxhfx3KfnAvymtzkEgOJ7TtY7Nm/IbcXvy6l" +
            "ZFTk1JQUcoaUYwxMPCI2fhURBnQ5R8ZjHjCUa7xBKIlMrbrUkOx8UjypLObRwRPDcDNlHIcpihISs0YsfUZEpqqiHgMJKPmh3Ob7zGwNsqYkkBFbRuOqYxlz" +
            "wIyMkiEdltigJ0uUTJlYAZRraUAtLb40uJbAZOZMDh5i/ZENjbRWpOS+/M8oJX2UmgW1GNBMoY1UqDSW51q9OOJKLSlHJLQkYh5YoW9DknOuMLLFzz45sa5R" +
            "SM2YB7TiypANpuRanmnF+eWt5mf4+T/qByDh3yRym39D/9sib/EKT+QZM/HsblaoecoJQzKUm3yVY77FnJgACEhJNZfMdqZW2ZRVIhoaXBVRe5IOtaGVWDIi" +
            "BmTaSEwjNR5Ch4CZtAgNEYqh6Pt0KMUXj5QpfWJUBGEqM0K6hKTmYiYByoA+t5nICq/wmlymL31xaLW2cNjWZoagkdyCdAub1VGGEnLIIea9X9Hii0irLh2u" +
            "0LDPDwnlOm9JLAmpXRj59kOk0kpLLYiKK66AgyutjMQTxWNOy5ARHSJCEWJUcoz1dyB9Et6X9zkhtaCqAo+RLBMxwicSA1xccMAhGS0RfUJWGYhIYV3AyxqQ" +
            "iEqMIxDojIrYlm9aHEtFrYnpk+HgSo0H1m4f0ANSG5yoqBFptRWXBhWPVipRXFMzksKSiU6ZUUpORsAyniUKFcx4HY8Tcjo0ZKxxUfaoGBEzA5a5wBMyp7pS" +
            "fODcfcI7fO+P8gH4NT7H68jPFP8zb3iNn2Ihn3JIIWYpssyM9zilz4yMK3yVll9nzoguIiItPrnkduFylrN0ZUiO4mrHbhArXG0lEfvRIqcyxUHxKFE8ptaQ" +
            "6OHiqkpJRMCcPks6F5eQSAIiMsaU+ASUZIi2ROLjaEcec59AXuFzvCLLjOhQ6JREPHx1paVBTG4dByEjhZcXOF9WOWZiQ3ZCSY3iKgy5SMse79GRt3ibniGf" +
            "UVIBJcbabgqOXXv0qwmpKZnj41AJQIyPUOFTiumAKQ45SMiY7/AdOQISdcRMMyKWGIrZmpQWEuCRUbLglFNKugzpErNMwT6JlnToW1OkECDktPh0qKkV6eDS" +
            "4JBRgziiFOSMqKzEHEVcJnRoWEMpxBWPioDW7JzVcIcyETxyArMwwxGfAWtEBHTYxIwqlFdomHJMRSgLaVkloTCiV+mzSSgHFN3mnHzNmfb4ab72R/UA/H0S" +
            "MtbOtX+9enVbb0nGKTMSVHq0rCpyj2eUZCQs8UVGfEDGW2zSZ4BDI7506TFipBuyzQpd63UPEZQAn5oOJR1pcDQQF0VwZAmVDE+6FIZbTEaAoyoZHiElroay" +
            "kAIIpabHjAkeHl26upCQDoIrES2P5IQN3uJ1OSM9IipKncpUHCJiEatQMtBx89Z6seVUkHPUHJNa+4wH4iLa0mWNIQfyXSI+I68wsPkjtRvUDgERMREBxj+/" +
            "yz7Puc17fI+7+OwQMiWyWUyRFqQyAQgR6UgPY6Gf0SWiz45sS0d8caWRjBPGTCl1IaUl/AdUlkc9xidmiREjYk45JCa2EBTzN+wTUqlDRE0gqnMRAsF+73ao" +
            "qGgYEZHhIuLiSCAlLlNcXMkVKajwzetDPGpiMq0kIqAAenQZyJItO62zyjUbJj/BZ5tTUkpCq49KDOVaU1L6nOeQOfW51ol/xW++y70/mjHoMf8R/3v+svvs" +
            "X2m+0NcrvM4d7lqmTESHWB7ygJoZNct8jmt8m4pXOcuAnAdUxOzjS0CgvgxM3VobqfCAhV1LKTNx8ezxwuw4fTKL4a6p8VAyCzl8QUMIEclUxUVEcJlIpgEh" +
            "HkMcGeJR4VJRc4DyKjfkFQYISsEBhwT0cDUUtcE08+43MTtfam1IDEpca9njhMJyngtajaUm4AKbPOM9SnmbGzoklcJuElpCQky6J2HGMWOes0/CgpKMAo8b" +
            "rOKRUpPj4+CKQ4UoFLSi+Diksss+27pjIVaRuvaeopIrtLKglYQJHjN6bLBGSs4jWva4xjYrNLj0uMdMj+UmAx0bkYaC2ipMlwIVVxtcCUm1khJ0KHMqpgzo" +
            "mIi2eDiaEeIY0L2k+CxsffKFsMMRNBMMe5QOc4tXXGGFM9wg5pi7zLnLO/wYC3Y5ZhmH53Q4z5QKIeVDOrzDmMKVP1t9bfb//GP8wh/VHuC/zxMOvuz8d9Rb" +
            "17clZY+MliXmlOrJKQ9pNZSCLtd5g9vssqoDXpVNajb5Lh/RZ2yt4yERpVV4xgoOAWJAtHTIgNCIPnEsB78hp6WDMCE0b1bBbkZDWxdpUTI8zfCJCIiY4+CS" +
            "4tHlCXOW5RKvsEkfpSFlxi5juajnEMFydYwI1UfJTbxLakoNcVhmzDPT/dWWkLlh7LDKJoe8S61vyyuMaMgILRSwYJ+ME2bMuc8RNYpBtSdkNJzhMl/iIiUT" +
            "PJmrywolU1tNCckZkZMx5DWu8uJMHRCQmHoPjrZUzCjwKKmsiiKiIiChpOII5YQLbBIwosNtSbnD27KscxoaUUJcMlJiMfzOmOolOL0mpWcx8CFDjiWnT2LG" +
            "1dYwIPZS7tHoC+Nki4ohPIW2kGk80ILLK9yyZ/8nNLzHO9xgzIQxAXu8TpeEJTpMmfAJX+QGM12s6r8efXP3pH0JiPlDfAAiVvkfsLHc/MXq3Gb7eQI+kJQQ" +
            "KCmIqbjNEyLGxFzky5zwLQwDcxWHlvMc8i5zIKQnIa2d/jpWFtTYD0Zs/wm2I+VY9KuHIeu3JPafVtoRY2PsYFpULS7QkNjqe80UCCnp48gpKTv6ilxiGQ+l" +
            "ZMoee/S4xYaYOn1pIVcute1RueqRIvgkDIl4SourDg6BIc9RsCTbesIHZFyXz7COI2LLkyec8oRdMjJyS2iDloqSQhtUlvQ6N+VtHE6YEtORQFsp1MWXGux3" +
            "nYewoM8IVwRBVWhZtx8nsSbgHGFORsQphzzlffrsUCEIJ8w55gI3CeWKOjQ85hO2ZKgJQ1nQaE9abWzorxZPSzIx6dNKKhoGFGQ4mtGIakIHD2WMQ4GDp40E" +
            "FDjETClECdV2BdSRUrtS0cOlwGfMBh4FGQ2v8SH7HNLlVZ5TkDFXlWf0cTgQl7luUfCIVzmRRzr9cv0v/LX/w1/ia/zkH/Yd4O9R89/k3p8v/9W++yafkSfc" +
            "l4lFPDW4TOQuFalUbPLT9PiH7OEyYlMm7PKUUx7wKQtG9hzcJaJGLcrVNIsdcV6S1ABdEIlPSYlLJQMqahE7M4YeIkYV6rAg1kAC68V17HxIMaiPbSK+T8M1" +
            "3uQSfYlAKsbc4RkdbrCJZy+rrn13CSWlhnY1ZZZTPkucMJWUkIoaH5dSCwlYly7fYJ83+RzLknLM93mPr/NNvsmH3GFMTa0lqSQk5CSk2kqO0pcrfIEvyoBj" +
            "Q2BD6FHRSlcMk1+IKPClpiEDSuZaUHFCbn0xFQsaiXBpcUi5z3f4Jr/EuxRcJMChAzTqUpJQSw+PLkMcjnlCJCOpNZRAKmJRMTzVkIVUVqIdvkzCdumh0orQ" +
            "xSUTtYLtRjJiGnNbklI8qQhxJKWhSyUOSivQSIeMOVMCFjxgnwfc5wm7LEhY1W0OpdSKgEQGdDily7qM5ACHTZbYI/Orq7/0jcXe5/ngR9gIeL+X8/81fpZf" +
            "fKX+V93wil6RA56TUJEQ0rDFqdxVJZAZPc6zxbvs0VBwIu9ipjRTFkxQ48bCw8enoMYlw8VHxacBaVRwSYjIbQbd4BADLSxauyRHGTBiSqk+Lq4EuKYTjPna" +
            "zvG0oCMBPn0+ZZ9lrnODVRmoUpLoQh7ylMu8wuClndextKAFHjMiUlIbiPBY0EVIqQlsf7am0QqXAas8Y5fP8AYN7/KIjzmwv5vaemCMa1LtoLHVhlYDWdIN" +
            "XpdXWWfGDHBJiUjFYLzAV5UuBSkODiUdrUgwWMeGgLmYFJRDB4c5E97nE06ZkzClx2WE1EYlhAZhwg/1kFuyiaddHB7wCV3OyB4xGUqHyvovQ0px7EbEw8Fn" +
            "wZwVHFIC9aSlohafAtEG5VR8AlpqNa2FShxiybUioFJPWnwrkirIecqMgAaHmgVjfCb6Hl/lln6bGUjOA0ICAoTHlKzwhLNcoVSuLP7C+r/+4QLe4Tt/eN8A" +
            "CW+zHKV/RX+myxtc5DF7NBISsMJAO/JUDxjJBIcr/ASP+C4pETUTUhYcsccxGVOGrNGz1pKZGbzpEIPrC+0pvLAHkVp8UFdcKvUkxrFv+8wExUBKFWklFAel" +
            "lhIXVxpU1a7kAss9OOKMfEFuyDoRucxI2OMpDdflhpm6GB4DxhRT23N2QEFrGHNag6yRcEglLoGadKSIyoANUvlVucYa7/Nr8j0+ZI8ZOTlzpiwotKSSQhqp" +
            "tLHxY4eAAWu8yVu8IsqJcT2qsez6JNKKRyNmNl/SSK4+U0vD9qhpKfFxCQklpCcHfI//gg+ZMeOEnBXeZIuIGp9WA5RaC3GAhlMZ6ghhWURmPGKJdZNzpVJP" +
            "ElGpRSXUWoxXstBafEt+c/DwpKDBU5WGBhGHCqWkVNf+6VpcaYkwXKaMEKTCM+5iDIDymDlTKsY0dp8Q61WZM5HckiouExtHkOQylY5cll0Kqgv5Jx98PGGd" +
            "O39YD4Dwbf4mvX+6+SvdzjafY59PmOCKuQT2OeBDSlJJWeWPE/ENTgiIaZmRUDGhRDjEYYMVC6KqaPDVZMpdKiLbe5qhqPri4tDYCZBpBeRElEwBhwFGL+SK" +
            "KS62tkHciqMhPoqKQ0siRyy4KDfZYZWQnBkJuzygzwU2pItjj1+uRQEa17ADFJTWvJtJISEu+zKREl8hxKERB4cz+HxdItblm3ybZ3LAmJSUgjm5oSnTomJq" +
            "PD0GMmAgXXyWeI23uUkkh+S4ZNoSUjOy3uFSwBwADSEoBYkwg9EGxaerAX0ZoHwgv8C7nNBwypSWTW6xYr83wBGo6Ila6XbBVAKGEjCkkVPZlXWWqPEIJbLD" +
            "aMeS9UQbHHzx7feXR4RDjoNIa5V/JqzeUovzcvBbm+I9ubgE0tJKgwjENBQcWfOYkDNhiQ4eLVNGcpWnktrmg8c6DgkePRqW2GCPhCLKR6N/sJl+kf/3H84D" +
            "cMx/zAM2NvhrvLLCj7HMx+TMWUhAxDnm8j0WzJjKiDe5xbf5FCHCw8FhQmL/z+E8mwS0NPhaE1DhgXo09MSlJUakxSUQpcBTFQ+PlqHUssBDSEFjWUalosCV" +
            "JfU4EUuPwMOVCEO2dzRmg6e0cpVbbMsIj1KOZcxzTvDlhizTxREAsVvojFZFKnWpWaCiojYLH9NlxlwaOralVVAL0pVt+Z6ELPjHPJOZzEnI7LHHbFV7DGQo" +
            "awxY5pxclg026GiXiot6S8ydIaMmIZDAoNplimqHCF8cWeDhiyMGvlvSUBIQEODRl760fMzP80uyS0vFKQsCdrhsBU8GJ+ChNnheW4xKJQbUFRBypHNyVhGt" +
            "BEocfKlQPHHVE1/Mqb/Bw9FaPPtzLTWwGdCKylDmxLUNvYaCQCpCQhsPL0A8KjEc6kBLxmLccBkrLOHiSotKzQUC2SVhZOs2OSl9RizINOB1Jky0PiMHl77z" +
            "gH+Gf/wHfwc4Zgr8pPOdf6n6kq9nZcDHJHS4wFMW9Kl4RipoTsQOr/MB9wiJiKiJ6OBygiCEep4dYnGotCSga0U8rZhe1xoDHjLFEdGWghBfHCClp66kdpgZ" +
            "MCJnQq4OygiRxKzKcBAWiAaEJsspc/bocJNrjBioyzGnZJxygs91zuLZADM23SLEhExwyUlp6CiSS6suBSJKadG7IpFOaQkIdY19OeWAPQ5JqaxeNKCjqzj4" +
            "LJu4tzjErNLaJduCGQU78gZLzMlxtQZpDa2aUkV6Uqr51WJqVMEkQSG3yclAu3g85vu8y4GYve2cOUMuc4muChW1KIGqqDaUuIQ0qmJEfAv2RNhglS/zbR7z" +
            "LX5cShJ8cvsNPacvaIkQUoii6oqJrbQEZJxqID4FMY4sEPt4uogNRnva4EhEy4xAZvjWWhPScIYOhxRAlyG+eaBlzhEPuMVT7jFniQX3eNPikmtKPiDkTU6l" +
            "jMt/7dnXwg//3h/OJfgd/hTvvSb/CsEZfQcl45iQgBERXeY8oWEmyhqvIXrEEluyypSKgj2WbAgs4AweoZYiRKgWhFRiuMaOhhLiUhjIn7hqsiiu5iLqcopL" +
            "lzmVdqSgRXEtgNvMRXyJybVC6OAYgB8OCzq8xTUG6olwyoyZzqnZkPOct9Vy8wSY7w+oKajV5FLNl7JrHJaySUqKS6otgTQ2K5Oxx7c44JDkJZE0YoinI3xT" +
            "SDS/sjoypENpqQ6tJFzjLV2nkcbebTwq5pY4LSglHh6JnQQF+FSA0KWlSwRyynv6XY6YS0tLSULLEle4iGsK9ngaUpOpGuSiGJtCRPByRx1wVtf5LAt2+TV+" +
            "nGNZqEjLgJqQRiNilJqWrjZS0CNFqdQVR9DaNs8cPBI8whd+TkUKRqzQ55CJGJ9OJSZv5ONLpKsqZm8PrLPONh5jHrLHBq8wY5eMLikzPGuOWJeYA32DG0xo" +
            "rzf/3eR/+KXqr/PVP+gj0J8kZ9vL/2L5Tw/5AjvyIY+klZE44rLClE84ZMqMAT/GTb1Lwue5ynlZoqWkT0lDjwEjevRoQQztx6fBF2gJEHZlwDofy5KBFlr1" +
            "hYgS2km7sKAntYkIAJHlOs+BjpRa4mjHUg8aqTmRkXyGy6wRi0+iJzJBZSYDucaIUDAlKLHxZzGF9Byxs/qGgoWUlFKJ4HBKpin5S4l0DVKLL8fs0mGLC1zl" +
            "IhfZYkO3WcPkOFdZYgmfoTj49rbRcMAyP8Hr4siEDJgL8iKLaf78Jk0TSquFudHQWpp1R7oSyikf8Q/4lhxKgU8uBQnCOtfZpg800uLYv9vWkiFaPHwRhEaR" +
            "GM+0t2SIT8QJ+xKxg4cjJVCyokpi8qBS4UmGqE8oETNpCVBpKUx80f7+DcBGxRfBpyeXZMAMJbGNY8/moQzmxsWRCGGFJS5yk7N4ODQcc4GcMTngMuNthjT0" +
            "6HPCVGLO84RK2m39Nk+OeIdv/MF+A3xCyPRN558LZVuvcYcDcekSE3HCmGc8x6GlwwVeY48nnKHhKmtayyq/wpi+XY4McchxRfFp6JCwoIdj8U5z1lhnQcyI" +
            "mWWq5Yi6tJREOMzoInhaSovLiNI2viqG+DYEptIABWNyVnidLRniaEPGPgkTGjZYscVsLHdT7DXf6vJIRXC0sbMWs03ok5OoUhMKagqIOSY+fYMzdBACTDAh" +
            "ZyitKjGiLT1x7CYbIjIyfI7o6ptcl5AJi5eyPyiJTPhCUMWjILCBu9xi1XusAIc84n3usyAnpMMxU2p6bHGFkT31m4VTageYGYpQEOHiaCO+GAxLTMonXKPH" +
            "Njdlwh06rJGqj1nBtbYcYxaNMTNrWvM0pZRQ1RqXa2p1qPG1ERD1xCXgDI94i0esE5lBgMnOKrgSCTqk0ZquDOnzGjeBLqc84pCQN9jlOYcsUXObK/SZssec" +
            "LvdkQy9wqv6Z4i/4Pzidbf3BfgP8eTLEK/5HzldDfZuY92VGC1Jb/8pD5pxSMeLHWNavM0H0slwnpJYOKfdoqOjR18hekExQVpiJZ6JuOmeOI19hST4hYZkW" +
            "ISbghYU9oEeCkdqJ5DjE2koupgjv4VqQiIOIaEHGVFZ4R15jjQ6VTJgwZy5jurLMWTqWx/big/9f/j8VpuE7p8KnJZGGFlByFrZC2UgrjoBrhH04Nm5t3oA1" +
            "S6A5HqUiPiI5C1P9tyaYgoxN3madRAo7fXK0lpqSVgqpJaARk0MSWYhjgYQdYulJIXf5Bt/gMaXJOXEocxFGnGWHZfuwubiUUtjEbG7jJYH5d2LKKgtRewvK" +
            "pC89WSdll1yvSGsTQ76d5yALArr4BFrRSEUrtdQUohR0LKepJlCHUhSPWBoG1Mz5Ij+kZoncoLYQAlubEtsCaSThCm8Q2q3QDzjlmA2GHJCQE5GzRckBMcvE" +
            "ALLDCYmW5+qPsk+ukPyukSnu7/Tsf5YDXDpfkn+r7V/nHXksD5mRkeLKgIr3OaLiBJ9X+BI/kA+pQNbxOOWJpOxyhwld1ungMrO3gdi43CVCEUpxZSErfJGB" +
            "7PEJ6yxRq1DQaMuCCJeckBglIkdlhFJKQCEqgcGkSEtBgCuJLGQmG3yB67KEx5xDDpiRyhSfa6zj4iEi/z8ff0XxKKWisYXIBIMKd3A4JpCe+c6REKNpMg+y" +
            "WNlGS4VjXFtiOrotIo1N5YBSMJaABT2+yAUqMinMW14zchAXl9ZiB1WUkEhqAit6XSZij2/xS3KbU1z6ROQ8I8dnxE0uM7SaIsfSMF4gZCKJxJdGGnoIraFk" +
            "S8dyHlwyFqzgMOSYPfE5S4hPSiuOKWGKAcyjMYIngkNKSftymZmbsbaoCF08RDw2+ZSr3OIhn9Ilx6eDkAAxCsRai0tOIQtCap5zlwN2ecgJBQWvsOCUkgif" +
            "LhEOa8xx6eNyFYeHKmE96P+Dh9kvscu//wdxBFonZ8ZOd/Hn3TPd9m1R9vAJNZANe4hIKMgIWeE6T/ghubiM9R6PeJEhP6JlCY/QmLLUoaUV8AlVJNBaGobM" +
            "2aErLjf5Ngf46uGilNLoCobI4OFajk2XlBqXBa1dX6kISKhdOWVOIWv6tlylxxQh01RSqfB0JEONCfFx4TcR0oqa6ndJIaFUWtJaNFVog3oTyWyuvcuUitDK" +
            "KdRCohpK24XCOMOkS4XDkD4p4LDKBI/rXBaX3KZTFwyAgNB+kPr26FGLaItLS4cYj6f6ntzlgRVUd/E4JUPpssE2y/ay6tDQ4lIYmqqkVtbh42hrU/+xLIjU" +
            "ERMoERpydrnABp8l5RMauaoGgBXjUomPq56EasqXDRURiKpHSUmXRkNafGnxUfUkYkKXY8Yso5zh25yyypSWQM3PzKHSSLqURMxIuMfM6kVyDijxeMpVPsch" +
            "+xRUPKdix/YynrDOp5zlLA/b4EvNz/2t/9O/x+EfzB3gr7HBT5L8pP6Mr6sCd7WiK610qOiqxz2ZM6diwOe5zD9kik9OKh/hgz2VTxlaGxeMtJCGEAeXiq4Y" +
            "8U5gyRERGats8oQVYgVPUPMGy2hoqGi0loCGUlvp22qdoyGqhtMwRqhZ5w25xKqWpBQkhHS0wGWkXRYM8ax1SPmvuKJEqLUhJNdKAhKz2Efp2GVPS8xAUjNO" +
            "tNZ7g9zNgQ4VKzRkRCr0KaQhJbThvpaKgF0c+tzCJ6FgZj+AlWTWxeWbfSoRjZpQXs0SwhGP+HV5bkamDBiQcIIhmUYMgCfakgtExDQoOV2LsDLYWx8Vj1pd" +
            "XAkRFqJ0qME2wSaMOcNlOdB3ecJ5UjrUWkgrUNNKiU/NXEwkIqdG8WjwCRBJVUXpqieVNEBfB9yRDS7RcpYzLAhtpyBAqYxJWQ0MzCdnwozaYsJOgS4V7/NP" +
            "8SozxvgIK8SMGVCQ8IxIBvomx2Td7M/9xV+c7t74g3kAvs93+dO943+Z5Y6+IikzMSHjEljiGc/sRe0Kr/F9du15eI4QGiciCQFn6eGQskRlIgdq4EwQ0VDj" +
            "kbPNNgIEXOA+Y1YksYisnBwYEOiC3HJ+QkkYEyO4iFXEOeRaSEaXm9xgiYYjm05PNaXlDCEuQwL0v7wAvDz/mIROqT6RljJFdUGOR05Ol4zxS6n2TEvxtDSA" +
            "KlFV5vi4RHi2c+zZBprZ1YaYa7wS8hgP+CxD5oytxjsjZk7HBr5LGoVGRGsqIpYImPEDvslz25sNGbLCUxYYW6XZ6xYMiAlwiBlZSVMXxzrrfRYEtGTkYhaS" +
            "hYpMONFMXGI8BiwoqNjgOo94wANeY4pKB3O3aogAnzkuJY3UKipSakZIhm9pco5UeLTkdCiouMAyNSHX+SYTRpQ2bujSqksJCB4dAp4R4ZvQBpklsO7zATd4" +
            "xIyUEbsMaF42RiZ6m3e4wKfafKb55//23/h3+ervihz3O3oAlH+fjNmX5I95eo0r7GkpPh4LCnzmPCLQhFo2+DI+z5ib+QADJkxsn8phnTUT48InkQ4BSIJj" +
            "9ENai8cpDpdkGZPfeY33GFPhqlDjiK8FPXqUYv66avFNQVAgwtOMjB5KTkClQ7kor7IBnDAmpyZiwVS2NSCj5Dy1tIR2tq4v/6xmJuKLaCsZgV3nzEip8JiT" +
            "EFMguPigLTNLNfWIbLjPsR9dk1RNCIgl0ICSEphYcmfA21wkJTFoWS3wxHjCAnPvUGNgRDqEhOS8x4dyhyMSNYrXJWoeUXOedRyW6bDCGiu4UjPEtQ+caw33" +
            "LTENHo0ausOU2iacGlJSFsyZkpAwYayPGMoNXuWpfsI5VjlgRpeFuuIyZygtESkJsVbSEOhMXKDUGpfQVmFcbQlYkrt0eY0+GbDDhySctZGGFkfMN0FGH5WY" +
            "FeZMrHOmwyo9PFwK9rjG6xxySk7KPl9hwpiMLiEOBTflOXmU/7m/8PPJg/+Ynd/vB+B/wyNWuos/x8qg3WSPx0yt8yvC5S63yTkh1Ctylu8xtfMHcy0c0wAj" +
            "VjhrhNT4slDzPhRdEo+akES6jDngDJfwgJyGJb3M93nOmwIFCZ70CRhTa4RDKQ0ehTiWbVDQ0MFnTsue+FzjDR2Jp8dMSchVpKDPOpG0KqzhS205mPIbDkCt" +
            "/T22tCw4tTuAwuZQA2pifAJmOOR2kh8T0KhvvxkcGmpqfO2KkIqnARGx5OS6zwEOK+QscYW3UBIm9qHDzsRqEzNTz8YEA/q03ONXuKcT5tRAnxW6JORsMeIG" +
            "bxOhhHiInZA1uBjLWYaJpxlyv+LRYWabFUqAKw4DHUhNTUNCyUxPeM6RTjnHMgs+5HNsc0zGkpxoKz5ji+zKaPA0lx4RiksjHRoVK1BtpEtMw7Fc5xzQ2k7I" +
            "A1KWNaWx4MuGARU1PXK2EPZJqOjRJcYlwCei4RG3OMuUCQEHPMcYgkKUCY/li3qNU+Q198/+6X/n7+r/gr/6+/sABExwv8JXPb3BppxoRq0hXRnRkHMfZaGt" +
            "bPIZ9rhHyTahZbN5jGhx8FiizxClpmEkEX0NqcVhGUcqPUGZE8l1tnEs4KPlOk+Ah/SI6BDiE9DFFZcTnqHkojh4Co20EmrEBJEUXy/zChsS6j6n5u0ty0Q0" +
            "JIQgMUaIZC5hwYsdgKrNqtda0JAR0GoiJa40BES4VsxtYl6OFSq5FoJekWvDCh6N+BbquIQnFXOOOcZB2WCVI5ZlhbdQ5iyocSnxRax1paaiUQ/F11h8Ah7x" +
            "gX7Ic+YUNHiMGFJySl+W2eYdNsg4obSN3sAGAgM7NpzRxyHFw8OjJpSZVRg1LOgCNQs5NTQOQjqMuMRnSTiRqV5nQcwxM1ak0lJDWWAUTr6WeLTi02glkZVJ" +
            "dfFF6aopMwV0+VA8rtADMkpctnnIU96SZRI8KnwSKpZtq8JnhEtKg49PQJ8RDi77HDLhJrvMWKLhI94mpCAlklR/wIZc4mNar/7nf/n/Utw/4Ph3zI37HTwA" +
            "f5f3OR+nf9ZdXm9fkS4fScCB6a/Kij4jZcCBjHiDi3wbl8+yhUvLIc85tRqLkJjQpmyWuEoNcqIw5xm1quQoHT7LawztpbTGkR39pzhmTiXjly2vhr4u40uf" +
            "CRUdShrDJ1OflIZUKzkvr3BOHU3YJ7fmeV8rGVJqRk8cE2BmQQeX3LIozYIowVODGJkTkcgpOWhLIH1OLKNIpaNquXcROb52KFDxpUOtNZ4GYh6skhObebnK" +
            "kE1yvk6N8jYxORMKIkztpDGocRUiQkpiRhJywK/zPZ6RUlGADmWEsKDHkHO8yjka7tK8PMi5OLTa0pGGlowKc3bv2n6DixKx0ApfAhyEYxIWuASoHWZG0rCm" +
            "I4YscCgkYV8fcsA5GnHUkTkNlQoVgRQm8KCerNGnR0OHGREFhQinOHS4ynXLmHPJOccme3xKwDIjPHtP8vE4QkltMqDAY50VemxQUzLglOdc5xKf0NJjTM0q" +
            "NTV75NLTu7zDsixUr5Z/8m/8jb/6+3sEcsiQz/HVgIvS17uyx7K42hDTwWPBgBNcNnhLHnPALbY4Q5eWj1jQ5TkRMT08HBI61JzQcIGIc1KxrID0baZlQM9G" +
            "C2bEuPi8IzUlFaINlZgP5pHc4+vErODjqVKJQTs1JBTAGb3MDYk4ZcJECylodSipxKTEUumLYjp4NtTroqZyb5xcKAsqclr2aW2iNMBlxBSIUDIMHcesc1Qa" +
            "KsvW9F4Wchb4dNhkwArreASk8p8z1yX5DGdYMGdGYPOkFSkhPpDj0pGBhsz5dW7zKScUBLT0WBKhpM+IkbzJFUrGFKgtShpzGtT4OFoQiDmIuoYjSmqD1AY1" +
            "VrBKwQkLIEDJcWwCaorLDGSZQmJGnGWdTbnHEQ0RkXUrtOQS2stoDazToWDKoXlFoEBERI+LbCIIUyo8lDe5zIKcjMxaOEtiljiLzwN8BigJFQMidrhJyCPu" +
            "kLPPmFc54JAFHb7PTZMnYEggeyz4Mj+vid/8N/7S32+e/7u/fw/A3+c9zrvP/llnzWvPk8hTPIFlKekw1NscSsIBXS7j8l1ySta4hk9JyyG72hVeRg2Mxu5T" +
            "djnLq3yWq/RFrPVF7DCyfinE62gsDqFBdkhDqoc8k9t8n/vANSpVCstLQGImLKhkmfN6kQixX6RKy5Kk+GpWUZ6YkaxPjIdjjIk2ZQ85aGLpni3HCENSKdSg" +
            "wVNmtBgXomkyq51QZbS0hFpLhzkpAyJGDDjLkAgXJWci7zJhQ3Z4xVbsIxrG+HQo8XAo8RjgSUTG+3yXx5yaKr74uopHTcCQUG7wFh77tLiE1LYFBg2VxrYx" +
            "7di9xAxBiW2UwUxeBtLDt+D0GIPzzbSwCdUaRxrxLDZ4j56eZU2XZZdDSlHti8tUwEFVpaOJtOzrHXmT17iJR0YjQ4OpJLKkOez+JiDnCqsWLQYlJYGWUjDj" +
            "hzzWviUeeYTMWLEzwQDhmR7Lgp/gAicsqFDGukkfB5UxqxzwJhf5SOVW+jOP//b4N1vv/N4egH2OSV91/useF+SMPkNotZYWF9WEPeZ6KBWrXOMOz4hYMMAg" +
            "Yof0eS4RXZZJCehgdHYDDnmXu3zEJW5ynnW6dBCbEWkoeE5Jj0g8y4YuOWKf+/KMZzqWAwJ2CNSxLGVz/ZtKQU9LXZcbsobHLhNyHHEx8eGOZRoY2cYhfXsg" +
            "aGzHt8KVWiuOxNUGIbPO2zk1gZgqecvQIqdEQi3to1sQ4JnFmkwYU8pZbuoSPXwcy5ZrKXnOIzLOcQuH1MashQgfB8/iBbv0aPiE7/GIU8a0VvsRS0WtSwRc" +
            "4w26zDhBLNjQJyWkS222IYBvfo/MqTDI2w41ygi1gvCQyOzLWVCQIFpbFo8xknVfmAqACXOWOKNX2OYODyVSVwzrs5ZKT8Ukn57xPpd5nVe4wQadl3G/1k7Y" +
            "GioCYoas2F/dDB0WHMsd3uee7rNjPtCE9kIOc55QMaOjDQudy3Ne4z67JAyZcY2aMRkFBT7XuM6nWof6L976f/3N/RXGLP3oD0DCX+ZPOv/wzzQ7XV3jkTyl" +
            "qxmVKl0R9jkkoWDETQI+YUrGY75JD6HkhHtM2LIIvY4lO/j0KVEOuMcJ91njHH3O09sgK2oAAIAASURBVGeJmAafA+6jzMgIyPVE9jjSsRSyz1wXMtFYLjOy" +
            "cQVzdQpYsKDFZYu32GKoY2aWluzggw7EdJY6KDPARyjt5dCIKBoqzchFqKUlp8JHKXBQWjyWUE7o24NLo419p0b4hLTS5ZSMPtdlQ9eJXgpPhdo2ge9wzBav" +
            "MyBnZgQfNhR2SJ+IEMGXY36ZH3AqiVaiCENGCC5rwDq32GLMLuBZqUdEaq1bJi3b4pIALi3mKn4O4YgBQzxyUu1LTaKlNASsMsAnZ0yGaEgtDX0SImoyTMqp" +
            "JeeIqayzrTcJeSInpITSaIkImkkEcoaGO5zwAWc5yxW2WGKV8GX7OefUtgd8cmqEOUfs85A7POeEhDOMrBBrmWMSZvyQPToIFTnPyFC9Ixe5yAklmc64r9tS" +
            "klo/zWMuc1V+oOlni//a6f/5X/oNj9mP8AD8hwi/dqX8U67s6JY1/QUIETFTHpCzADa5yqccUZMS8C4ZHRI8Jozp0rMIjBcG8po+l/DZ1YWkZDT43NY+Q1km" +
            "pkfJjJQFT5kgUmLoCVOdkFLRYYcRjta4FKoiwIxGjeLzCqsEOucZx0BII7UGRqikifiIJvgSsWS406Y4g1KSkaMUVkSdofhWpeRREBKQ0QU8hnjEQG3VfsqC" +
            "kIYdtlmSGERQbazk2sDPE26zR4+bXKThlAlKQGJC4YxwCIiZ8y4fcZcTChCXmAGCwzI+a1yRayQcq6dDs0+R2oQd1MOTF8ykIa29UZWakiCyT82YCSNMU6xL" +
            "TSsxC1zAZ2RJPRekT84pNR1MWC8nIcVHmBCTU8s53tBNPuA2tb10t+IwxyPmDMqUkpxdPmaLTZZZYdWyYU/ZB5ZYsG8b0idMmHHKCSkL1mRLQyq7U/GYc8CU" +
            "XXy6LEhRciIO9QE3uSvPyUhJZIl9BJcROR9zhhs8xumc/Nxf+b9N5//Jj/4A/D3u87/m3/jZ5vKgfVVWOGJBS0QHlQn7MiakYMANujyhIqSySO4Knw4Zgo+H" +
            "EFiGggnX9tXHl4DHekhBLcsEUmqiB9LH164cU1Fwal1gLo1MOeZYHZblgvWURBT4iHpSWz2Dy0Wu0adljykZDbE4tEBAgWM/Ii2e+jLDAUKG2pj8vAqNvHDf" +
            "GgpcQW71zxEBQmb7rx61BnbWnjIhI2aLawwlsO+7HEdcbaWm1YyYVm7zEWO+yC1cTsjwbfH+RXFwQMm7/IA7nGIm5DFdIruxXuI1LtlizMBAAvBo8GwzzqUg" +
            "IqaiT5+IOY3uy5zUHmN8fByOgCG+9EnwEEY26BegtFJozsxmhbq4zIioWWVBQ0Mfl4CMCR05x5yCUxrJEHWsKC9G2cRhTE3AiJIFMQ59thhh9OEdZuxRMGaG" +
            "S0JGy4wTas6wRSRKraUxEtBDmTC3YPWQCTGhFHqbL3GBMZXM9IBHdA03lCkZH/AOqyzU++LpZ2a/nP/oD8BDJvzba0c/h7/RxlZx0zCjz0Vt5SMbDD7Hmzxh" +
            "DPhEHJMRUFMzpeUCQ1yL4PZUaKTFVRefUDcQdjkh1QVbjAiMj1dOzfhOt6g5lgphzjEH1HKOM/TVoxaD3HPEJaOiRHBZ4RodHCaSaEoBLDAsskBaGvWltdbG" +
            "QDMycUEX4pNoY1f7jtWyZgxJWdDYqk3FMiFruGTklHSlotA5D2m5zJussCYeokiDSIOjYnVFprCTcsiYV/kcfeY0NkJS2h9uTMZ32OX7nNheQ48hPWo6dBlw" +
            "nRvEzGwgbSEtEZHWiCIuAYhPj5AGn4xTHpBTSY1PTCRKRoxLhhLRsNCJVMyorUvNeVH8kUBdBJ8Ilx4tQ/sNF8vAlh9rUqascIOKhvuEqBSk+ARkeKwQ4XHA" +
            "nJQlGrYRpsxYZ5MVTnlMwoLK3soyCiac0rDNNl1aepRimKDCgHXuktNB6LAQpY+LsM+hXOE+MwqpONRXmCBMia0a9lWeqLPa/pkz37hdfp5v/2gPwIDbrHyZ" +
            "N7vtLQImtIzw7G8qJaOkZMhNHB5T4+HRMy1dy/dZ4wI9Wio7azERBghoie1kACbsktvtQY9Y93Ho0dIlpo/DPZ5xTM0GW8S4tIg61NIgmtuJ0VhWdZt16TLj" +
            "mJSSCl+w2UqlwpeIlgJhTIAvjVUQDcgYUJLQJ8UhocCz3zwmLS4W3NVoRkBEKBVPOCVjkxvcpIeKa0OkLarmcp2LeQPFKJ+yxypvscyCE2K70wjoonR5znvc" +
            "YZ8xCwSPPqsIHe1Jl6tcYWiZoSu0JDRmniauujaAgQ1rTKiYiUPAkiouJQuOGXNKwpSx3RKXUtrMqtpdrDmk1SbcISaHZQ2ddInY4Cx9hpylwoivl7hGzi5H" +
            "hLaHkVg+xADF44AFlVYyZEtfaMg/4jklA7aI2SPlRFM54UR92eYMPbvFjm2+16FhiR2eUtJyTJ9NYmp8Gp7wFS7yEQ0L3WOHiJyIFTaJZV835BwzqX+2+Lvz" +
            "b/3cj/YA/Of8gGvh8Z9y+iutcEBJQ00fRyom+kwLyWhY4zK77FHjEqGsEVpDyzLnGFkWfmsqKhbXXVISkzIiRAh0LqvscElKddnliNxGvyICQt7hkENGnGGI" +
            "EEuiEJGqTyuVLXIMOC+X6JJwxJSClp6JOahnXfVGteEQoVLgEeNRS6Un4siJvQbnODbDdEplM6wVaoSg1lg24TE1C87KdS7QsduABlGktZjCjIZGYhoCcp5x" +
            "B+WzXKAmw7Mfo4YhEVO+zvd4zpgFDj49BkQsq4vPK/qW9MiALikhZhvd2iOKDTdoRiMJtWWPhprzjEOZM9cxZlxRSU5p42UgVDQWE2mOYK1FCSCexYlhYZJK" +
            "SI8HuAh91rjKFmcZ09LjCgnfoaJr4Szg2dvhGg7PSCVnylnZpMuQEw6YEdOyaWgXnMoRR3TlHKu2tlOR0kUMeRuI2bRbh46dknkE0jBhzJs85YhCEk7YpsVl" +
            "iYbbpPxxznFbw7PNn7n13SfNAy793h+AXVL869VXHL2KiMMRjcQ6IaJDwREVDT1ucpZ/zJw+K3Zp1GOGCywTv5x1KGhIwEwcWgoiWlvyWwbpcp0bDHH5lE8s" +
            "g22ZKR5rDPDYJiEiMoEubQktsDZBrXXqIjdYJbChrlQa7VLSo0ODY8eDCSnLQKGNZNS01HSkYW7xLCWNlW4vqC2JrKGia6uFMJMf6lMcrvIZLtHDQVRN/0sM" +
            "ijYQY5MJtEPDRAMy7nDEG7wOjJlQGScNypQP+Y75QWqNLzF9Ivps0GWdV2XNcugMedTItDvakQCXXFtqUj2mxKVW5ZAjOdQjmVGwwCi2X3BTxUJuPfPCwVGH" +
            "UkyHzXs5mzGZpJYGtbYxJWduc10BT7lNnxHnuaTnuSLbHPHUviI8cm3ooARS02ObOcu8xQX6KDMe2MpqzgEbxOxQMkNYYRUfh5LeS6K0otR2XBsQUuDjscoF" +
            "ShJK9tjn82xyitLjMZusM8ThKUdkckZXpUMGf+Lpdvno7/wo3wC7TBn+tJ7r6FmW+ZiFwMImMPcoSag4yyZP2ec8r9FhQkbKsb329l5wZ+w1y9HUrMNFES3w" +
            "jHeKHnCWJXJO+JSUAGEZZUouPXpscUHvMxQ1TVN7w3ABXytpcOhxgS16pOyRW5B6an/8GGS3IUu8qGCQG7kDc3vVTPAsrjahsV2qnIAOPh2WcTiSu3pba27w" +
            "OtsMX247K3uNxd4CXLM5J9eGiIB7PGeVN+gxsbUdV1eoOeS78kPuk6F4rBGhDNgkZJvrsqyuGra+IpS4RCbyJ+aO0pKQUDCWY470lDkTFlpSUpOY6QzgS6RC" +
            "z5IhQny69PDpMhVTOg8x2g1T7m9JrcIVEnJ7SCxIbEjQVCwf68dc4idYY4cTq3GKLJPDQFKEHiMcdlijz4Q95pS2k7CLcJMh1/iYETEdy7tryQlRIkzAXFF6" +
            "KC4TYJtlNvGZkdNhzIQdnjLHpyXQHT6QOSURLXf5Cp/lm6oXqi8Uj05+7w/Av0lKfy3/ucK92a6xR8EZpuR24f5ElFNizrHFx0TcYodVCu7zQ9bpcYoPNpCr" +
            "tixhYgc+CQGFCH3NqICFRJzTmExvc2K9iA4xKi0THcmIK7yL4tDRFzJpsT+2igU1r1gr1kQLczcwEmibrxwT0aWyEHbXLrgKE3ZjzAChthSCPgUJtUVIBbbn" +
            "NOMh79Nynre4JH17qGtQHCk1FNcqkxor0vZwpdacPgvukPI5Nm1MI2JAxRHf54cc6KFkKubYI30iAs7yGhtUZETEL8MaYo8rDUrKgpp9nrHHAS/2HYXdrSou" +
            "PgEhATEbanA1QyIGrNs6fl8/5H11pAIWdPkxtgioSUltGKSi4JDMqvdOObYHy8JO1FISnvMFvsAn3GGEY+WtBS25OmKaIiNGePT5iFM7p+tg8L05ATts6C4d" +
            "cfAtE86x5gRHayJ8SSyj1RyEd7jFMhmfktDwgGvc04x9lnlkGNRE9HE5K6G+wl2dxdk/6//8OPnv8b/9J+6Ef8sH4Ay3ib5U3+q3N0kkNX9MXEZE/DrPaVEG" +
            "3GTGc3bocoVlagYUfEJEB4eurWjYsjcFNR4JDhEJAQlgpiZ9BlLoE06l1IwTEo5ZYoWu7jMi1z5dnnFGX/h3XRtgbqTBZ4NzLGkgBQtOWKD0rM22BzLWDn1a" +
            "Kx01MJaCDh4VLV18Zvg4TPBpMYl8Q5QbElMz5IhfZ48bvMkW6zg0VEBBqyIurojl4iulmK0GjAnE05qP5FBv8aZCJqjSEYdn/CMecyxzuxbs0mFZ12TIFc6Q" +
            "MEPpiqMiFQGeXfiZLtwuz3nMcw5kqjk5JSUqrbo4xHSkzwod7UiPgBKHHptsyGVCOvjU1KjusUtDro4JncsNllBaZrh2AKwseM4BES4xZ7hIRsZzjtnFhOzm" +
            "UvF1q/tOiNUnthIRzyZRzfByiQ+5x4KEGQUxIwIW3GONZd3iEY2GKD59puIa/hAdanJUu1LbVZxLyTbn8PC4wT0+xOWyXuOIqVVorODSkhJTc8gZNkhVvyLv" +
            "PPraL5P+E2MRv8UD8L/kEcv+9Ge1u9HGzMypXSNElCMOyUjpssUGd0l4zk1CSnKGLDFljjK0H7IGY+MVagmpKGxQ1rNI7RRlyIxj+ZhTnTJhwRyHijnrrHKi" +
            "d9hiUw6Mq0otwBATVxizxhrnWRXhkLFUJHQpqYiI8VD1KZnhWZRUa48QJUvsMLcAdBMXCMkZ08HHfJxC+kz4kNts8tO8xdCAd40IQhd0yWziM7LNK8UjUs/e" +
            "fJBnPGJHPktHD/A0xOGUr/E+uyQ4dtI/YsAyK1xlaA9USkiIL+7LjGbOhF2ec4+nzFmQsSC3SC6PrhrXVpcOoWGwkesJLV0KLstFVuzhT/A14UOOFFoZ4QGv" +
            "MsKlBrr26NSS84QjUnJbpHTxOctncRlzyD05ZWbpzhfokOPT4oOqDKilpKHLlC2GHPMx+xTMWFAQkLJJwIL79NjmPQtIaXGItJKW0obSXSp8bS3cJsXhCX0c" +
            "GyCfAfe4wrIuJCHjKddQjhGUYzYl0i2e4601f+pf+HWq7m+oO/2OH4BDSpqL7ZdFN1nmDsdkrNNnYct6QslIXkW5z4SS+2SYsd8jTihZJ6IBKoamHK4G45dJ" +
            "hz4JvpY2k7LAkU1GfI9d5hwzNsFfcptuqcn4cdnmEyocHHExIlSjUPVQllkloiWhoLBEHjPGy7XCwVdHYP5ytLcwVGR8OuQkLAhesteULgEeOSEpd3hKjy9z" +
            "nU06tHZ2XhJqgWeDx4EF8+Z4xLTUUmtOjU/OXRpeY1lneLhUfMx3+FBPqPDpMmTAhqxonyv0zVxHIZTYjiHN7/JUD3nGU3nKKYkd8LY4+KzRZ4kVYmDZWoUT" +
            "VEQd9eiiEtp97IvGm4sy4SG1VHYitcUbBFS2LdxYP0PCPeY4Fl9oklKmGHqNH+cf8n0OSS0LtGd9oBVClw4ZqgWHLMk2ygfskzPlmIQpHRpghR4HHMqa9g0x" +
            "Qx0RTK+gpy2NvTmaxzFgzC4xNR/aW92YGb4+5So78pyEmWUtCcvMqTlgn0Y6mkj11XuXe7f193IHKEgJv8J5T89SyYScEJ+SELhPSUHIGpd4znMaUt7nA4KX" +
            "JhTYwKdWQcWlptWSioHdvjZq8HaulWIMWeMu7zImF1PvHuFpIgkpGSkT6fAZ1phJRx0izURsknKivhj9c62n8sLBVdKwzFkKTvFt4KACFRypMUqdEo8KxWeO" +
            "UtIhoCYktoC+IQfcYcY273CVDlDRkBlcrOb2byJCKaiJwJpkcpvvcXG4zy6vcNkyLJ7xTX7IISkuI2KGrLHEOa4wlIYSxSfAITQQABbs85zH+oRjTsi0ltzq" +
            "+kJW9Dzr9PCloSYXyHC1tX9aoW9lIxUrnLcTdrXH0AfM7YtCWOHzDNRFaSRCrRM454SDl02FwFZlCloWPGWHLzHG5dR2/Rb0ia3UvMYAgwOGss0Kj7nDmBmH" +
            "zFiow0xaCjJmLBHwRdnimYaU0qradoJJE3SoKGROz8bAKxYs8IHG0lpXmPGM87zPnESEZ7yCMqYlxOGYV/D4lmaX6j+5uD1g8rt9AL7G32e1O/3pNrysWxwz" +
            "JCQlp88aJbn6NAzkKjn3TAnF0AvMppIx64Rklj1ZU2uHFh+X3Ia3OjgEarBMsM6YX+OAhc4QGbKiA4RU92Umx6o0vMdlNjhRISST1mqbT1lwli22iFhIwsxG" +
            "zBx6dPFZEJOQUYqrKj4irpVfV/j2HeuyyoyY0u6xbSSax9znDG9zibMENCQkhLRa4Yvh4pv1kUeriDIxZnv1aMXFweEJd1jmTSIqZnyDb/CAHNEuy7osfUZ6" +
            "Vi7qsuEK6RBXRDvikmvOnj6V+/qIPWYUFrTb4LHKCussa0RMQc5CkQafVXUZ49HTWjqEUtGoOaLu0PsN51/lgKeEpEAfhy5n8WkRXCvrLnCY8x1yC6+piREa" +
            "O0j2UY54nddprc29QnB1iRBwxOy/HXERXeNQ/hG7NBwxQVinz5SUE1IMA+kcF3lKgQO20eGqR2nnb4E6Ett6Z8AzfJaozDCaPr6UPNUtNuSYFmVCRkWBT8mQ" +
            "hbh6Q36gR37zs//jv/Onj3/td/sAfEJKdIsfi/UKnngGri0FQsb7JNKoSJ/LTHlChdAysTI4lxkey3jUCC4djohxX0rr1nFoxVUhYG4EczLkV9lnyoQOZ1ll" +
            "YLk4feacSMGElv87t6ip6CD0cZmTkSCyxjmWcFjY7qvZM0fUPLfSbbGO28byCRwgJ6LGpSHDs/89Qyd2cTnlPgt9m1us2Wh3KomttDcUGtjeQqWOOCAlSkRN" +
            "SWKu+yI65hMKvsIKCR/L1/VDDikJGLLMjmywxXm6akqMPTPxVmWh++zzgMfsMqHARAWFiBGbbLCpESHKMUd4uPQRKvo6Yp9GXfHJtZYZrf0OOsOO3cGr9bvc" +
            "lUNtiWhRelymZ3FerR1JZ0QvD7Om/PkitCF2fjYn4bPsU9HlPg4pfUk1IAQ8KbWipaBLj6/zlJQJCSFrbOFSccohMztvCvgpBhJTGusAxgdhNtI1PRaYA2aP" +
            "JQYcWf5dg88Ij5JDmXCJR+S0nAI9nllwZsKYHiPZVXmteS3+5a/97h6AY/4D/qf8Rz9drS+zxIw9XUhtq4MtR2ScSMAWQz5mZhUXcxYoc0qWOKd9ehIyf/nV" +
            "niA2RxoyxVcfh0QCGgpRZnaYtynnWSbQ2HChGTBni6k+5EgyGu3JikJIJKkac0yfM1yjR24tuBEpJT4d+uSULGw+3pEGl5rIIvcGpLgY90hDTIljpdIOOd9m" +
            "g69yk2Vgbo8+rvnRiKqaEB6hzsWEBkZ4zPHJNZMOPh61nHDI59jmKd/l6zyVuYasyqpus8EFtulT0+CpK8balbDHMe/ziBP7TZZRoYSsssE2K0CpyimrLCgs" +
            "e660ZciaHFcqHVJIV1txCEFWuETXTkCM7HXOIwwcfZVc1rmhYv+52OR+l5RPGKMEVoyRamv1HOYEX3DEddZ4zgYlzyzB1BxdGlwpqcnZkId8xJQ5DsusMiSS" +
            "ACVmyDGHTIFP6bPOCUhLTE2lrnW+qZgqTWm9wpu0uEwombPCkAGGTbTPFc7wlIaUZ1xlCfPwL1MSyI4+Il2SP/7FX9793T0Af4s5/8e15k94bqet5YmKuJyw" +
            "RotywoKCGWe4gpDgWNrYwOoYVlhjnTUiYIDLRF0pKTSUnNYw3NSYfV1ikH3G3OMEj+usGwqAOGrOno66EtMj4pBDbnNGz9AhILeb5piLnKNvVabm8RN7vTQn" +
            "1kQG1GpuHrmYww1qLt8iNTMifIQhc4sOec4JV/gK5+zxaUFjT6YtyolieMv2Iu5oJUZKGlAxZUk7AjDhh1zmGt/Vb3CHuQhLssmO7rDGDl3LePMJpKVgjwM+" +
            "5D57zEml0IxKVD1W2OCCDNQsqEr1jAyQlsSOKmN8lgmlVo8RB7KvHh59EzzXHVm2b23BVVAe8EzMZdgj5io9UQRVS1NFcDjggASf0sqiGqv3aHDxKVAWdNjh" +
            "U1rOcUxAn6761IgU9Kjp0mHGPY4oCNlmZOd+gf21eqxywphdfpU3COwl3LXj7QEZrhq8cUGujjja55wIE2oilnFskN1hTsQ2B2S43GOVMxwzouWI94h1mQ6p" +
            "U//EeyvNyV/nL/7OH4Axx3TfaG94epNr+oEcIPQpWabHJxR4BCxzlTkLQhx6eIDPktVgdKRrll9aixJpiidiCTU+EVNcYkox8YSH5JzhHBsmiqDGai5Aha+u" +
            "9HEYcIYDln7DauqQKWsMdIWATMYYtLjg4bNBTcbcKkFLqdVIHkyj2AirzZTGKFlLKjpk1HxEyhd4lW0iFlZrlDHDJyYkp6QnsQpjErrqvtyhmlyNI5566siC" +
            "D/F4Q+/wCzwnJ9Szss0O52WTkUKjIj1cKdllzEfs8ZwDmTE3Ugkx78xNlmRLUwqUQluJ7EvlhAUerbmCS4CrCSkBBQ0lsXVmtjLgqq2E2LmxnvABjeFgSMEV" +
            "rr1QQkljN70NGXf1KSK1PeF7FBLY+VBDSMaYmIYr+h7PZJmzVBrjUNPg41HgkLPLKTM8zrBCH7EbpAplSIHPiDXGPOOYH7LOJQJKOlQSaEmuvlS4UqqjI6aI" +
            "Bjh0tScxOS4jzlJxiMOcmoSrfMqclpIDhozwmNCwx0M+r+c40eam81r1K+Hv9BvAjIz+H/JrP9UO+7rBPdmnoiJigHLMKSVTQrbpcY85O/Zyk5AxRRCGDLTB" +
            "FWhBQ3HVNRZ1PDqEdsubkRHisUFFh2UCOjZ5Y+Rr5gfj2nfDMit6jhBBBF3mUBYaMmKTJVxO9Ig5hRicXoeCmfk6xmfysp7tW8C5iKMVEwa2+tLQ4hMy52M6" +
            "/CRvsErJnswpVe1WVbSmkiUyCUGOdEFHchwKuhixgwFPedR4PGKPa/wXfJ9DVIdync+xzRoxtTlGSMkBOZ/wCcfsMSORWoVCoMc6y2yxJF1qciuDUjEsug6H" +
            "pKjEWlIiYlrWOSGtjLUlkq61BUd6nZG8GH+2CK3c04KAWIyl4Sqdl+NR04xeIJxyl9zaFgJ70GpQYsQa01otyDnDJs+1kE1y463BpVZXTCwkJ2eddSLbTTaK" +
            "bd/0jfHUkx5dVth7WTJyCMi0pUMrkf2JVVT4NMQoLX0SQkL6bBKwAuTcZY9brHNMTMgxlxjaAccGObls8rGypH/8X/6V/yu/yM/89g/Ai5jBX11vfhxnvfX5" +
            "lByRmJiMkY5lrkN2ZYNtFjznKjeICFjwhAU9xnisaUyJqBEgOCT4tr3v45DRSohwjKsCMuAaSmFV2KoCVphQWxNKhWc9WGqwKlKSM6Bhi216trpXkNoQQkBO" +
            "Qk1DYN9Mrbjmn6qDZxkMgbgUdG1PuMOYj1jic5xnqJmMmdNaSIdqIJDgcIpYD29XfTsubRFEFPDxacTlmA9w+XXukDFgm9d4k2VcOhgY8IJTbrPLIU9ZMGNB" +
            "ToNPxCoD1tihw0USjnFx6FJJoi2+CbepCUOU4qkBeK2gUmhgd+3CFKFDwQrn6dgfqqICMz5mZqPQAUvsWBSB0FLbMWbGRxwLVnVhVoQ+jRkv6wtbTc4Rm1zn" +
            "IxZ6QR7S2Ea30tjo2jnOGIGeqqiaqKBYt02jDmiHRiJjcrO5n4ZQWro6B3xBfTJR9RAaQlwaXErWCOhxHZfHPGGTCSUjQmb2znKOj3ApOSDhiJvc5aE4f+I/" +
            "+99lB9/+LfbB3m8Wgqjf5kbcnie10Vso8TUmVWGOsM4Oh2RcsyXEgi4f4lPYy1Zr47SCaCk+jUa4uGRASAR0cHApKHFNv1UTCdWRXF0iGpQAX0saGgnU18Ju" +
            "WnMdyIKFQp9LnAUWnPKMjEbNWHImGRP7Xm/AJpFa2pdX4VSUkYoE+JSgFc/liQ25ORxIQYli8LkVmVSqUuMypU+XnAiVGWs0FnMLJX374LZ8yIwxd3HY4TN8" +
            "Vs6+pF5knPCIuzzhGQkLG2Ro7Q53lVVWuEqE4OJQgM4oxQMxqNwAR0oroaikR2DnNrlMCBAMoT8QYcQ1WTYvNFUbgX7AgZhSKgS8ZjkR2G6AeQVNeKhKSybh" +
            "y+lRjdo/pwIdWjwSWi6yyac4dKVQK3uVwgZfBiR4Vi7u2ei22d6rCpU6YjqDK8yJbX/ZqKEQo/NAcnsrcMhQYrrUBOSsc4sztAS0PGLOHc7zCUeMtcOuvA6I" +
            "tuZkIENW9KDNbzRvJb/4P+Hf/p0cgQoi/lPnuz+lw66ep2aBa4gJ9GnYZ04qXdZo+AEZz7nMJj7wOod8REAFNLZHqxJqjWpjab81BQFdy+lsKO2Hpka0oNIQ" +
            "0cj+SFwCS+kUCzgp6ZIhtDoR7K4BRGZ6QEvD3DSHOCInRagJyKhxKV40m+jioyyjHBOrZ9ZItDznPLe4hMucBad4JngrodYUGPeJ2UvO6dGgDIHCciV8XMvW" +
            "cbnLU+4z5QzX5fNc1dCGjKc84Afs8YwJcxaktsvbl1VWEEZynrOcoaGmZMYEIaWiYkbIkNJiDl08OtZXL/QodU5DJb6m9KkpCfHYZIkX9UwFERbcpqAixKfP" +
            "BpeNpk6VRhxKKvrUfKRjXIRKW/HtS8QYJQv1EDuXcdhjTsQZdpnTIbWdiUZdMYlPM1oIJNWawth8LAUutAQmCKgs+jAnILJgGLPxELuuFFF1qAjsPeuEOTtk" +
            "zMlpCVhwjHKV88yoKHnKNqt6iofKhA+5xBk+oe03P/6lf/B3tP5NvwO8/2828r/FX+b9lfbHamfQDOQJSkpIxIhluceYgpINznDMI6BLziMcWmKm7NNlBRVo" +
            "NLB7RYjEYF4NSS3CZ4FS4ElGaLFNwgExPrnlM5sQc6OeVHY86REQkRFYMvyATbYImbArGc/J1AQHZhhG54gWz2bNE1w8TpnTMEXJKVWIaVWlxZEDLnOLS4Qc" +
            "MyaltP+LDioLdYkJCGROl5CMhAElCxwCs8a3h7oGlwmfcp+Mz/JjXGQI1KSc8IwfcJsxCSULa5zvsco6Iw0IZI0zbFnl6It6SspC1H6gJwQW4LIgpCRRQ1pD" +
            "DAolUvMq6UlDyipdu/4SajGq6occWJVHScgbdpqkLx28Ssqh3iexKy7fgt7N5rnV+iV60cEkuDZ4jQeccpYn1HTMS08R87MziK5ATHjFbInNjE6NfoGICocu" +
            "Sp8UXx17gIXSfu8EuOQSaoYQkpBzSsptjunTIsysYXiXyzxmJhVCQUnIiDuE9Ck5T8Tc4Uu31/65w/+Qv/TbfwNs8hHRjfpa256XlqcU8mIBUvKcVEugR1/u" +
            "M8HlgF+29K8DHnLAGsuEQCg+JRGhzCgJKSiJqRiA5YsBhAgeDSETAjzGMtQKV9CKEKERBTz1pFQTOTDV9AWNbOsmPVI5ZMKcVHMyajZZQtnhMusEhLgEBNSU" +
            "ZCyY8ZxdnjOma+fwoqE8YYNrnMfhMQU1rUX15ZQIfYlJLT6lsYD0hi4Vpj+LnSuZC9sH3GeD/xY79HCo2ZePeaS7HHFqsLOUOBozYsAAVwIdsM0GfRocrcRU" +
            "QE7JgRxloOYG0xAyYEJFaWf65pDmciqq5qcT45Gbn46eZYBIS4NqQykpHzIzR1JcBqzaq61Ko6qeKD4nfMyJtQnHlv9pbjaFljYpa/iiGaFm4rHJgANt6ZNa" +
            "ydGLQHYLqLbi4aiKEKJGcI4jjbpUtPaI2mdOZiNxSkNuFSQlilJRsSKihTFBUDIWZReI7XyupuGIWwxJSIl5xiX70+rgMdZLXNBTlZv1Z9pf+Eu/aSjuv3IJ" +
            "/td4xPUvlEtDrjBjTsMQZUyMsqcVOSFLIuxpS8EzSYjsV9bc5gM9KmKbvcxorWKnbxIzYtbVjpXKCdClQSTWithy/mfia0tl8ysujjqWnuyJMNeKmA3ZpOSE" +
            "A/YZa0JFyA3Os8wSXWJqApKXPYSR7ZQWnPKQ23qPE7r4JDJjjc9wEYfnHNNYy0GHkjktazhklDbjE9m0ZokPJCZcJxAhxMScUPDHeJMOFVPu8Yi7PGVGJgm5" +
            "7d322WKdmBZPYta5SE1MrC41jbbSMLM2+Kka3pxoiy8DPAs0r2lxRelrRKFdlJlZhompcMZcYRUX1YrSDG/1mYxtqLpErchPbdQtswe5A/YlIcNDtZXGcuSU" +
            "iFpMyMMknoRa5zLVTHzWuEfOkpbiqUqOZ2dAjrpUNOoTUWgrjp1h5dRGYIgQ4pLQN4+ONcwMqGlJaM2qS2DBnFgqde09YU5C1/rKfDJ8PMZ4rPCcOSH7rElL" +
            "yjINE6a07PBDmmHx01/5Jer3f7sHYMEeb8bzL+AOmooTCrrUOIzocawLGtO+RVnYhIzaFHhLgU8fx06pa8t8bHUgLxHkkhr2vjYCDpF6TMU3XSQJ8DF/VYYM" +
            "hl3Qm3eRQ4EvLQmudOizyRoLjviIE0rpcl4vc5YehdTWRG9UbDNqa/4NCfBZZZkbPOFdPsJUMd5gB+E5GbUd0BaWM7Fid8smnSgsYT7IPdsVM1tYMwWPyHjO" +
            "51mh4CHP9bvck5kWpDITE2cIWWfVSEqpWZc1zoH0dI6nkcnQWB+jg2tdw+bmYWh5ZiUn9kfWoUtr2ZpibGQaSsuQISsvw3vmXw/5gMT2eycs86qd7zS0NGIm" +
            "OxUPOMQ3F1VxtaRABBpyu501l1+fJVoiMnHocw7hVLdk194kopdxFIhJaKjo0OiLnU+AgyM+PRZU2iGXqcVM+vSZqSc1SmwfI1c7RFa9Z3yTIR0OqWiBVWaW" +
            "z5TTcJ67LGiAdeBTlklpmPGcER0Wjn7+6eq/uP9Tv90D8IuMSM7oK067yjKPiUiJjPJYdykpcVnhIk9IxbR3xgQUCAkxa3ToAo4W5MS4eJS4empQutKiKF19" +
            "sTyCBkcbSjHEOMf+LyginkJgs+gFRjQXkDMloWKdLRzuc5dnLPEqV9nCZcoBE+1KQ2198al1nTcWgSvM6NKTm5xhVW9zxA3OErHLDIcCj7kqmTgW0JVyYhFa" +
            "EDO1PTQh1dJE5yTEpWJAB4c3mfKrHHKbA6ZkOifDTK+WWWHNxvA81ihYZYUhsRbELNEysdlL8wZ0mCEE1LgaSMVQfQ4lxQMrIxIafBYvvcE1PTLtSoctVnCp" +
            "yHCpaEjZ55g5Dh7CGq+xZCo3tBSEFkW/y5F9TUGjjR0Qi9l6U9LQkhJQc8iyFJySGbqzFhLQt1GXjEBbaQnFRxVKAivpaPCpLZu6suHwHJdCB+JoabsaDT4F" +
            "sZZiZCQegTQq1CyIyFgmp+XAviz6jOhS0bLPOTrMqcj5gCsM8elRcsIuO2zxUOVidTnaP/rtHoDHCM2rzhnRTVJNpLAjUBdfSvXI6HKeJT56yWJQu3Htsckm" +
            "XXxVfEvfcRBjAdSOqN24Cg41ISkddS1gBXw8YtvTNVYrX2ot8CkVaQipccVI+ISCIT2+xceE3ORVztKSyJyxmqBbawgOYqZMrhVxKjUpp3hE9BlyHWXADivM" +
            "aPBJaMgYoMS2h2tGjx3M6NFE4bDT+ZjEtgsiAiJS9rjDYx5SMSel5sQQSXWZZemRs0DxWGFJfJbYZERGRUSfE3UlJpQpDQtc1nhGgZJoRiSijXQY8QClw9R8" +
            "96jQ2KRTiUNjeR1oTy4woKQStKQkI+XZSwxtny0CC4wsyHC1oqaRirs8xqUmo1aIqDSQBLGbggAVJdDA/veEAqVlxECekTPiuXH2UONTUiNqAoKt3cU4uIQ2" +
            "XNFSaFdKCXSgExztcUylrXhUdMgpJdBWTEfbV4+KyO5qhE0cYlIgpkdMS4eSAy6zxZyULhN8ajKUkIIJ59jgqbqj8p3HXz/72z0AT3lD7n1Zu0ucZyozGoQG" +
            "j/OaMKFGGHKBU6Z4NLgM6FhSWYeBrsnIpkVaPJvO7DKTQI3zpUIIKKQD2qULpFJojeLjUVFRMSKjVbGXTKOrMJWT2NCLJdMtBvI1lGuss0PACSea84IB1Ghr" +
            "fwQFAzFKI5/CSufMZjdjn38kIW9zSU/lhJTAQkkaMTwC8JkBLhN7DKlQAiJ6VIQixGq6qiEV97nDpzxiTknBghwhYJ1NYioWekqALz0ilhgxZJ2eAanQsCAU" +
            "B18KHFqEnAMyAlWmIrRkEnPEc8NK0g45KV0iKhIc+yOsGdifx44uSW0DzI0FDZ8ysQevgDXO2ENrSq2e1fqN2QcKVM3OIiWSmtBCFs1RN6KhNRwOqYi0xWGF" +
            "bZ4xY51dKW3K1CEiBzw8QjJSHPviMonUWhuUVh1yenjMWCLCkZqAkjm+huLZP0OLT2oZdamMLHjdLNuwkJiWhjELzvDQUi0CrvKQI2BETsIGjoivX3n7b+bp" +
            "RR7+1g/AAf9zDjeCn8idURvKU6PRtDfnIzKpcXXIEgkZDgEd9Sgko8DF1z6hRlLgkltqpGfHmaEY7HZkB24uJaU0tDQMpMKzbzHFR1XokdNS4Nq5RUOrrVQ2" +
            "mVPgUXDCl9lhmVOekqA4lihjvkM8iwuvXtL/CwsiDCyl9HuM+Yru0PJcjUZ6DgxtT9lBMJD0gMJON15INEq6OLh0xaNLy30e8C4pJyzIyKlUiGRFd+hKoVOa" +
            "F/cPDaRncqQ49oTumNUVjpi4gaH7d4FSUo2tUGTEgrlEdkLVRenQ4QCfmkZqdRFKDcVnwBY9HCmpNLUJnqdMLWrKY5kbuPZVVLMgxKOw3NICV0sUV0xwDjuH" +
            "MVd+D+PqVPtiSq0b8gweFQMCCjw6zO0tz7fU/x4pI6PmUKEUh9CCfF2Sl5uUjrYyt8bNRlqUVoVIEmpicumoef2MJGMJyOkRsE2XY6YETNnnLANOGJGSsk5B" +
            "Rp+KMQfyGiNmOG9WO80nf5r/4Ld+AP4WNfmrXHHbDatsKKiBVRJ5RkufQpbwyMjZ4nUVWZBQcMQpXXomVSKOOpamVuJKq476NJIDXRYWP4iY9dCGlQu59kbQ" +
            "U8ewCLQlFNeygxoaQSsKKVkwkIaEz3OJZQ45YoZrD2rm4xIYWjMFoRhiaEFo1Uw+kOGzzwMusEOX5ywsO2Jo35gNrSVGG2aOEtoDkasNHRwcRHr4esrH8oS7" +
            "jFmQkTCjxGeJc0Qa03JKS8d2xTp0iAisZd3MZwIRXcGnFPONUZEzJ6ewe+K+RQ6WtOLQqEvEAp+QhmMyefH97ONSS0jEOh1KlFwTlDlzJoytmcHgYzoUtKRa" +
            "2RGuSXqe0FBqYN/RIrndLDvElqbXENnWbWSVV0Zkt8EycwKGnIgYYLFh99kgukeER1dbcV+4L8XBxdEMLCqrIBBTpPfomL20ZhIRoywY4Kq8SJNpn1x8hEss" +
            "WNazrMoeKY/xWWaFBEG4Q8+8AtXsBXxGHGux0dw6/uRL/6Qj0AEHnP2c9kM2ONZUDNOhi9ClIeYA1/4Vr7Kjq7JEwR5PdFN8WvF1hYDU/vGN89XVyv771ooY" +
            "BJ/S5ntaInbxiEhseaXLIRWu1vjiW1dYTM2MwAgZKPFQLvAaMSfsktiIhCm6BOqIT0VXVHM8lA4OmZl3WNPLgoK7DLnCReYUeJxavKChSHsoFT3LJxP75e2r" +
            "T0OPHgE9anK+wROeMmVMQmrDG+ts67KkmjCXmA4qvoYoLh18esQU1i9jlKDCkmGc4tlOxIvhpINKSqANAzq0hBTSamXsXNTUoCFdqe3j1EFYY4uQKR4pc0vY" +
            "fMSc3Ib0umyQU1icbopQSKABz5gRUtqZk2//8yYyZxgQrj28ZHiUhDQWAxnoEjFTJizrAZUU9lsywLHomNqmihrjY1ZPAjIyuuJpQUNERUEHpaMJjSgOoXUB" +
            "WWwvLmNWSKmM5kk9Ikk5z9tylpT7fECPlA4bPOAJ68zZp8uMnJyIR1xgi7vqRtVn/8p/+gv6Wz4AZ/C5FiS3cOMmEp8OPWo7+HzCmFYnrMg5PI5Zx2eLSwi7" +
            "KA/ZZKIBnkCASqitdCgsKUbs7NcYcj3bBu7gWQ1dlwSh1pSQigWuOmL4/Sf2PZIR4KojDn1qVnmFL+AzJsXBp8SIKkwvwYQtSnwx0euACavs4xOysOfkfeZc" +
            "5oZmPGFBzUh7UpLhgvoS2YlFY8nWrTYEouKqTwh0Kfg+d3giCTOmdtDaY5NtPBr2NLYBr5aAWAzdrE9NbKNfnnUOzBnIhNg2sjw66lhRdo2Hq43MJKDHjPyl" +
            "QQeUnnosxAhZPaAAMQ9u16pPS4QFsM+YFpeMhprLrNAgpKi05EBLIE+4S4artc3km+BKbfWpnp3dmw+KWKaoAjENjYTEChldHHxtxLUTfqyDMiSjtKJuocDX" +
            "mEYaMvpiUkgdxix02eoHQyoLpyzsi7OxrzDPQrcaWinY4xXdEhePde1KwpznrOEywaeHS4cRC1lwxJLmbBBKLvLmf9IvZj/PP/ObPwB/m/+M/nr7ilgZT6si" +
            "gmk4dejzkIYlhtxjTM4FOaueZCxzST5gbIvfBX1KPBGMZgIcjXAIqCnw7I/R1N9KWmYIE1BzJvZY2IBXhJJYyprasERGRsN51tmmoymFmDdlxBAHh5IxRzJm" +
            "iunJJvgMWGHAiJaRzTuGJOyywUVGPGNu+TWZTs3KH7HR5haH0OKyzMcuZokeCz7kOzxmQcXCOn5H7LBOw5ySkAE9CmqN6OBKSYhvJRqNfTAaHDrqi6ddhEJc" +
            "+szoaMSY0m5NG9uTfYH2rWlwBHWAwo4GsWrSAp+cy7xKh4aahVbM8VFOOZFQPWpiVrlg5iPqsDAsO1oyecgYWNBQ05UUQZhbf7L38m9A8EHQFhclxdgFQgL6" +
            "QG03AD7gUttdsKC2JFrjURATWRGfQ6Nifsp4RCLSqitGxuHgUBHZX8GMIyrTHEYJKFhwwAZT+QCfnIgJY3IesU2MQ0FJxjmLTI/xOWKNARPV6+WF8oNPfqtv" +
            "gHu01JfkLLqFox/LgoaQgB5d7tNQSMAyLh8zZcYzHkmjOa58zAkL1iUkoUtKRYhjzVktPRzp0lqiXEDAFP4/bP1Zky1pdp6JPctn9z3HfOZzMvPknFkTqlAA" +
            "CgBJgKQESdSFzPoX9J26rf+AZG3Wdy0zST9BJlObaaJaxhalJgmQmFGoIauyqrJyzpNnjjlijz67L118KwIgDYaLKivkECf2dv/Wt973fV5SIkoKehJ8w424" +
            "bbH7FQXai0hg5mbHlhOEASN2uENES6KtCDEBBSc84ZAFa1pyw9TWZrXwmDDjPre5S8yaZ5zwFnf0iDMaevUopMbFTSJa7cTVdWLjRkROxJhthBf8iF9zTE1L" +
            "RUnChB1uETNnTU3GyEx8EwuHBIxMlXBbmEg9EYYamTjnuiRbEi2sf+ySBRWxTfcTVmzwzddaMmREwkZCQ4q5jnmY8lAPpKdi5RIB2ssxT6VjKdAxYI9doNI5" +
            "Y8tDK76ccYTbrvmqsqEmUuhQEYMYJwSUJAQUtCBXDD33CKbsy5gNCSPtxY1nnr00UKxGL5epRggxLaEolV75kEKrZBqKpx0bJlQsiRlS40tLpxkbw1C2+LZJ" +
            "bDnjx/xCIaCUBUcoL3mTHY4pWbNGWOD4r5Wcac99Xqjste/nv+z+4QdA+T9Qkb0pI193aSSz5ln3RrxkQ8UWAxYcconwiJf0ErJgySke23a8V9YL5UgDPb70" +
            "hJybrSEySldm2VylY5czBszxCRyhU3xUUu2lQfEVCUBVFCWUnBnKRhpdkWssh3zCc85lQU2vPY249ZirHlJKWha84HPG3OF1DviKATcIuKTEU0989Q1w0psu" +
            "0dvuZ0hLxKkkTJkx56/4NYfkNOLuCnvcYxch55yAAWPEaEgBPSlDptpITOGMvkQkKvS6hUdMrZGLjWorlVaEhNT4OgZWAqoDmQKXdskPiYhkpAPDDfQS4FOo" +
            "4kvCLlvS0BrkqyGXii+sFzLFIzRtNEdYXWvKMee6oJYen05chwMoCb02eO5/d7ZkTVijhOr+14GNtInhvGK25MzwjU7ua5nQEpKxloGdqwMuqNQ9fKUG0mon" +
            "zjS5wRcUuzhnlPTS46tQolb46tLPQkbNBQ0qORDhMydjScd9vuaSkgse45PREdGwkYZ9DWki/eZ//t/9S07Y+4dOgM/5gffxu20wVk8KOiLAkd0rako6IvZZ" +
            "sKJjw5cmCq2BFQcu/kBnFUgJHTGBrd/cGz4xV7wbiS7pTUtwVJ2WhEo6HSCoetJJjZLRiJoaUdNKzTY7BHQsZa1zfs2HnFGbbWsmGRHbDI1B2dCwYcXKdlUL" +
            "PuEVJhxwQ9dEDNmIp6WMzObbEhJY/3uKhzDAY8aYMT/kV/JIL2nMkDbiFR6yzTEdQ0L7eJyNrsFnTOQiMnTGZPZJVPEZMkSsBjqRSH3LTBXskjFim4qCDQvJ" +
            "GHKhKgGeIh4+I4YiLO2E8IloiPB1wraMnG1NclsXn7OSnI4RAQNusUtrczU2kKaUeuqCodrT0YlqgNpV3KXEGlrt8PDoqIx814vjg7uhJCHUglrGvCSxtbNv" +
            "BB/XQ5mpihJQUBghtLOvnQtdhiRU1nnW0tPTSmUMKdfCWaPqW9tDScCAM44Nf5lTkpDRcGZmj5INBVt2nsS0HHJbYq1F3vv/joLV//kfOgH+b/h8MeANFV9H" +
            "zGllgM+alXkzXC52l0d2JTokxqMEc945XIfDn1RWcBCQWB/vDoV1U13lizAiw1R9fApRjVmqhzKklJj82iQRs1HPhqrEgjQrDvml/IqXrPBImTDhJrfZ4iZj" +
            "YgOxuJ3PS57wnBM2XLDiM77LA0KOaCnx1N1WhhpQS8SAip4ECBmw1JhMxjrnj+VzPWVNgdIyZJ83+CY9NSNaa2DBPPCigYU8fHpx4D+fzNaHEwZkJNaB6YNc" +
            "pR48fBKEngWqEbUoPWPZo6ERpaAChuR4RERASIonnkZMuEmkC1lKheJJqz5n0jGxTgefieMLqS+RY8KpD1xwZOXanb3QhmxMv+koDGqfE1rdXoTQExgsvqBF" +
            "NCSmodIpDZVEhnL3SGkkMJJ3oKXTeK1vJ6G1L7SLYxZakxLSsCEkEVep2l//9J5WMlBPoCJlw4Q9XlIZqyNil4yOI94hNb5pzD1+xJqRbiRgTcYNir67n+/V" +
            "q4f/0ANwm4Zwz7un3AFycaVkjsH/wjI5W8ZH6BiQ20Wox+OAXRKcdrchwoUhFxTmk2ytHimgB2kYsKbWzAUemBO6d746WoFVr6mIGqcyECjY0DNki21KPuMv" +
            "+YJzhZns8ioPeZWpBenVLmmejugYcI9vcy5PecExn1LwgD3OaNnQ0kiL0GolOa35UyP7eAPGRAz5lB/ywhh1JQNe4Za+zfsypuORCXOdmZR7MjxpNGMoTknZ" +
            "ZmhNCVMgpTUI4IYzcja0lCzopMDXwq6bATUDptpLS8iUjAEhBR1DGnPFV0BDRQ4IQ2bU0rGhxqcnNThXaea5sfUS9/ja0IiLnIrM1bdyboBQh9KpO3EtOqIe" +
            "Ylfd3k50NX2g0ppCBswIUc65Z3qHb5KhUBAS0li+o1WR3rY8KbUUDM2fFDCgMii7+wx9xhQ0NOIjqvigHYHWkjMkZsgOHhemu8xMB5qTsMMzWlpeMiQg1TWo" +
            "Ty3KFl+p7unD+qvlP/QAPAK813Qv011x5q+YkpApCS0XRPQ6ZsShgE/CATkVIyJSDmzo8CyQXFtsIrBSm5jO2sXAc5cia1tJVWlItJeMlJU1nggVLWKqbaSe" +
            "9IAvbn/U8D/yI56Tss0N7vMWrxKx5sgqTZWBSyXbHiGmIeEbvM9LtviCVxCW+NQaimOBioHLu+s3a0hASCrCx/rHHNKxYkPPTR6wxy532SOwTNdAFjonEycA" +
            "BXiE4sSpCTFTJoT4WrCi4JRTzlnQyIaG3ur4nEin4s65no5AQ9sXufM3IiVgxjYzxmxzQGaKSs0FFxzI2HXXa+ncnDxjSW9b+6H9tC1IrwGqHj0d5zyRlYYo" +
            "rcR6hVvxLISfUV2Vl6ujerhwZA94xCzoEfVJCdSTDUNzqDrN2ZGma1ISanJATQHqUI0ksFoNEFqNTUCLtBHnIi5whYUuFu9JohtaCfC0lEAdOH4gnd1GXNRn" +
            "Q8k+KRtbjE+4pAYKztgwQfEG/Te++jfjf+gB+JqK0Vv+EA0kpyZniw09I6acU1AzlpkurHYuJGVkHr+IjAEtPpHOGYkYjCMmoGHgLjTamLkgVR8VV8gckBHS" +
            "00pDiIhoRiA5GUJNaitTt65raIgYs8W/5UccErHDO3yHHUqesTKqTUxgNUdD4/+HpvQqKWfk3GGHubacs5YDfNybUjWQlJ7eiod8PELN+Av5GS/ZMKeTTO+y" +
            "Q8erbMmEIcI52yitNly43xBDBggjJkyIGZJzwRc854wNHbnkZvBQ++L3Zg7rzQjiRDE3PYudhldLBQ/PVO6IjB2rIN1mKjfx6Rm5e4uENPblT2iJUM0Yibuy" +
            "zqgocR0LnZyxJBQoVGkI6CmI5AqTGGhnq0xPXPoZo8hFDHVg2ydISCWgRZkYhaKx/dsAj5XjSYinpcRm/3MYyhrf8mpq/xci0lMQay/OUebZCrUHEUJr9QkM" +
            "nuu0hpQtSlbMqRAOrJbF1aM4Xl9OzaHeYcTc79/4neBftX8/GhkA/JfUPPTmr+LHfUNNxC4lwg2mBCwp6RmwI65LPMLhqiqTojJ1YY8CuVqvGdNrqaG9Oxsm" +
            "CJ142lNqzdCZpUQ0Iqci1kJEJuraeC+vU6EJczehyootMn7M33DOiLf5Hq9TcMrSfkWuOHRIjNBziudWraIKLS0X/A2XfIdQc0pWZC5uAlTXGrDrGPGpGOHz" +
            "I36iTyhYS80urzGlZkxDR0VNAwy4tOVnz4ABu6RsEWotT3jMJS9ZsTbfTykFENndpLE9mSDWJhnY3Uho6MVXzxp01IQ594Em5rJ9aXWDHilTbukt2WKXLdkl" +
            "oORMEdjY+njb9vIBa5u6hZILzszs4eHTS69IRmt8vFB7i8V7ZlZciGjnIJkMSSgRWkGFCGhI7cyOaYwh6OA3V1q6a2nr8QgkJ8Vjo75AR2fGC6Fmw9jUcOwS" +
            "LlRk5PSINtKKT6ut+ET0msguHjepmLPhkGe8zog1PhWn7HJpjOuSudzVBJ/24Xry/vkP/9MTIKRjOehfE1Luay0dJSEtFyTMWZAjpMx4QcwO7xJQUrJkhwsa" +
            "2+a6dFeqG+lVZIPQaEdndaM+OUqvTujxRFnRqa8FvYSaiQuCiDgJJtKQHTZaCsSEzKlIGfCMryi4yW/xm4x4JudUdoyKyfVuD+W7Tb50eIjUVPSccMI+rzFn" +
            "SU9KiM/YvWdEqLXFx5deezxJSPgZf8tXrGlpdZdv0cqGIUP1paehJiFiyV3W5MRM2SFCuODH+phnuhGHNuwoKSmlNf5DQq0NYnyGwHqTxfYlpf33RHftbdcb" +
            "jrCzxvmNQQxDWy94JBzyWDKNJWbKDR5wC583uEOjS3I23OaczoXgqURVLd7pIlCRKTZOPsQEwMZEKBeMTPGI3UyviDCQkjlbRCABA4SNgs85+/hAidiZ4dkb" +
            "W6RWoddKhvR4dHhaSwzGpBiyosOXVD1CGu3EZR/Qht6yg4KnkZPwNJYGn9tE3OAV1jyhZkLLgCFrAvYoGRKT4cnQoMwRot4d7+bo/L83m8v1A/BNfoq3xd1a" +
            "x3isqSxaPqKhxBVRZ3hsuMcbTDhAOORLSrY5stJP1+ZR0GlAo84OHdoBD9CQUFISUokApU4JWeJpapE5F5PI6NRD6Kmkp0El5VzcNPkJIe/zkLdZcWkLS3U9" +
            "M0R0OJBWJo5n77ynHg09IZfE3GbAmV36AhGdk0qPXC9u3Zsr00S+5Ic8QWmpOOA7LGmce0cqcmZmacjE0zWQU/KcT3nGqV5QG1NoYwF36Mk44AEvOKQgZaAB" +
            "ocSEpDQWVewIaJizodWOlgO21fXVd/SSU9NRsLH+4Ybc1FzfZRIkIuKUx/yUAVMmbPMae9wjFmWLDZtrTxQoFWs7U2IiqdwlGJ+G1t6/Dljo0UlEpI2JgoH4" +
            "9IQUlNrSSmOr7E46JrwgR4jppdFAHJtJ1RVT9YL2Uth+p0elIDO0cmD2C3Ul37R46kuNqPtEe0IqkAFrM2zU9Gyz5D1+k11qtviABo+QKT7VdYi1p8JjwHPO" +
            "ZaZPVWbdGx/+6q/+0xPgYwT/oN1pmHHJMbW1+KZMeUEG6osDgezjc4t7BIxI+DEx21RE9OrLxljCvYFWHSWsZsTKhDAhZZtTi8vsW9wxtGM2oSYjpJONdlKq" +
            "809F0ptJ4YwJD3id91ibdQtLLHVX7Ye2475aLLqxKCLiggtG3CShlR73Idbi6Gc5ikhKqKIBFUNyfqovaKjoGciYAvAYMcWn4IAUHyVWkULO9HO+kC9Z0tCz" +
            "cu3J4uDpCTEDIgZsc481z4AhB4zYIkaJrKm9ozFy9YYjLihYaSwlKVMG3GCIkjsiMhtyzqnt69yypMYZGHyNmBJSyFx6lH8vY2bc5VXu6YhbFOL8oStWcmqS" +
            "JZbRvmL3pKg2+KJX/39xS9cSoZdWewYkjMi1MqBXa+6gxio9OpRGI0JUe1zMxQd6cvF1aKVPGQscmqwAi8I3Bj8r3EikgahBi1tTgjJ7THqERirtrD245IBX" +
            "+QXKI7bwKdm4MhE5I7H8RM8+Pl2i7/6X/33bR//xA5CwRG/3w1R9ZqI84pSMjBGwoqKUISM2rNgwYYZHyYAJPU8NRo7Zo5wTtKTUwPychTZSkNkwILKkBXLd" +
            "JmCDkFCbfzyWksRdb2TbALmddDQ09CwoeIPXeJuMnAEXNDj6dMaAwMxrHbH9qtTaIiGl5YI5rzDhKec6J8EVpYa292jsOBRaBgR8qIeUzFHGpjGUlGyhCBNC" +
            "w3Z8Lo/4mk/kyFZ4NQW1dHZiThgwYIt9Zmwz54QnLBmyzQFjdokIDT4YWAx+Q8uaiJQLLjlhakrqKcqALSJC7nNBwBxlQ86KM85YsAQVGlpxRroxPgEeC475" +
            "nL9kV25zwB29LXs8kEseM7dE8ZqhRTEFodfQVgY+sXmbPCssVbsSD0hJuXAF2dpIhY9PyTk+MYXhTlz/JLbvdy+5wC6nIaDilCAloFZPeoTa4p4JPqVNIe51" +
            "6uA4jTQEJKzVjYZfyIRfc0JAS8ycggXH3CJhzZIbROxyTmKraitt8fSVT+K2+E8egHN85J5ECdvS8lIKJghLZixpOKQlYkrFM2CXX9hseMEzPZUtUuPHXIUg" +
            "XNGOr77Rj3MwH0drv9ZSp3gWmh6x0sQFKtT5woUpHnMGFGb9belZcIvXeJdtzikpUFynydpcMhG+QbAGpidG5l7s8DhCSEjM/xlTUlAyoiMi1IqYVjxBI6a8" +
            "5Gsu2dCTMZNdpvjMOKUjY8ZDtlnxgX4kn7GhcCEYy8268Ms2EVO2Sdkn4XW2+AmPWPKSkH3ucEDAlAyfnhkrXvIFcx6wh8fEFORazumIyHnJLifMULPGxcRM" +
            "yEgoSPmCv8CjU9dukOCzouTcLsgBoUaSUvCcyKC0r3CHA3a45AlP6MxI6Nob3AqjRUACjaiMBGE+XnUmkzmiR6zx8GiJyOipSKloyfAV6xxGUu3ptSF1i2xt" +
            "Ea0kIgcNxfU8N/Qiltt241mOq8uDWhJEc7dSl5KKim1UOm1pOGdJwdQNifQcI1xynyEbOtZsCK33DFoKnbqlw+1qkBX/0Qh0xn9DSXjH89t+TiVLRsTW9hu7" +
            "hC5j4JI1NR/xjNKMyEeyIKGhdakwZyeQTl1fSI9oJSKJdqJWtxMYtlY5YnBdSxezISWTKySSWPMIonjiVmExt4mciEbLhpqWjpbUIB8Baghu324krSH/hA1H" +
            "9Nx0x68je2olQ7KrkmvdMNRWQsl0m59bTCZlSMw2B4Q0zBjzNjNW/C0f8LVswI5aNwTEpAwZMWPExP77TUYEfMFzNhxRsc+r3BaPGUNjORzzcz5jg8+abd7m" +
            "DlOGkmkArFmijOWcIT01+6TETAGPnJaeKX/Imh9TkdCRcJcd1vics6alJKeUWlciRKRkrDnklwTc5jVe530e8jXHnNoFW2256IS9RlpCa2oIZG4nwZQID+UU" +
            "31abLuLU2ygzVmdhjkA7iSRUD8+Rju2632gv7jMJzJLRmGRW4KGiCo149m8uiMURY0PXMaodKr04DeEcWFJZ6rsm5pKAG5wBLac8ZMITAjKEEw6YUtPeaLb/" +
            "8dm/uMalB/D/omGQNq/04mjrtcUZV+wZccAJUIe0LFiSgcnxRwQEKBUqLSXChs6J566HXEpiTaTUVhwYqVPFk4wGn4gFPjUZCxq2bAfhvrodMciVmNUzZhuY" +
            "khsP02V8e5SMqaW2HK48J2FIRcwGuMCj5AkLXmWHF6xIKKRSRywu7YLumk8CAra5ZMVKVEO2GTDlFiNmCDMGzPkTfskZK3JtUakoAJ+YiQlUIQkDRsREbHGT" +
            "FV/xM05YsWbKLrcYkZFaq9Yv+BmnFPh4rDnlkHdc470MEH3JHHcRXEmoDSWl7JEQUdv+Z0DA91lozsIKjwbU3OYddnnOOeesKGSpK6nYEIhPSExMxdd8wC3e" +
            "5xXeZs4znnOGUgrq3sONOjtCh0ppdRkiPh6dDnUuK400QTWXCYIQkps3yCkKanWFLsDe2QsqoJde11bt4UZAMWZgb1h8MULIVS9BA6IU9FRkQG7u4JQxa04J" +
            "EIYsyBmRkLOw9IHLDjSEKnSSc8QDDjiG7WZ/+7Pq758A21T4E73bEdJJa/7zxDKeBf5146t/LUD7dCypdSoBrSQqKInOxSMTVI0o1FDhSUMvEIinjUGzcoSI" +
            "JYWILePchXFIwAJhYKxiIRIX1KivcSCYEcB5YVzW6pSvOWRDQW8oLhgw5hZTa/2acI8hp7aBdxFNT0NxFqxOrsSnXi5ZkVKTkEjClCm7PGDNS37IL1mYKaIA" +
            "ehWJGTFkhzEZuyRGKpgwZMiYYz7jQz2kl1N8HvAOU0YkDPGo+GM+orbeBEUJWPFLTniDmwxJZMjXumRpkUyfxDpobjOhI6Lggow9HvKcheXKnG1tyBvcpaJk" +
            "wZJzecGZq7bVQtweP6XkjC/Y4j6v8G3e4yuecKoLA9CI1dFBbH3tvWV5Sxlrqw0RE3HneWIlVBliqa3eSnNjWhFtyDRg40LwUlscSknYUJIZfuuKKKQytIEy" +
            "sFdcaCH71GAwVwrKlJYXLIkQFmRk+AgVYzI2lFScaiNqwaFEQlV6+kF/I+bi7x6A7/EIH7bZ9vsUuMkJBT0zbjBjbn6Sbcb0hEyoWZLisQT2ZY+EzMxtKgEx" +
            "HaUIPrW63UZkLklPK0FDJ66IZz2NGR45Hh5rVlrji/vDXXWkhwyBiEO2aa0x0DlPXZfUKT/liDMuaP6j3JS72g/Y4ybbdMy4Qc2ckiFjAqYcIxITE9FpjYji" +
            "MyBlyRYVpfQIE24wBT7g1zzhhBUNlatKlUhTZuyyy5BtImICUiJ6dpmxjcdzfsJnHNFygXKbb3CD2LxST/j3fGwIFsyKFliL4ym/wZtm6TvmkCNGtJJpT22R" +
            "o7vsuslcj9lnj7ucWYVqRsAuGcfM2KJni545b/CSC870gmOWbFiwYUxMyZLHfMBt3uU1bnFoV/WQXlR9AnxiAjNd+EQINRHnJOLTUdNRs0aNlKo2grqld6qB" +
            "rCgl0FZcqD2gpheHSr4u3lPHhHYDdEZrO5+O2HIHQkqEE2hbCYisCNdZGs7JqZlcPwAwYMicnE73ED2TDYGG+FIwEF/9oL/5Cd/5+yfAPh8TzPysxWPAKTkJ" +
            "GcIpEReW4ZlRGiY35pw1PSMmDIjJCKicwmsDS0DFhFxSVds592680drWZc7Y4ABWje3yC9vGQ4xPKb0GzgOqHojLEwd09IYAObYyOfdObo37oNd/lfMsnfE5" +
            "ETPe5TZzSpSOCya4X+OYghVqQcCWbRJqpjQ8oiHjPR5wwV/xFbUFVXqbkreZss0BI2bEFnZ0F7c9dsnw+YJf8CkbEg4pmfEeY5tTPY75D3xqdGzMLObuMRUR" +
            "a37EJb/BAzzJUF5yyIBGPA2pyOnZsOIGU3p6atnRu7zkORW11lIg3LT0dGnGugFDOo5krjWXPOaMFSUtG9vgbHjKFq/whnxDv8MveM5CryoyEmJ80/yd5lvJ" +
            "XH0dSEpPiUdvzcXO3eqpAo0E6ktJaAktjxGu7cYzAqtaok2pSGjw7eLe4Zu+URjFoyZgzoiays6akAg3zu2gjInp8S3T0bJHQAjUnOOLh4fHmHNO2cUDv3vl" +
            "P/dPr3MxwRZzLokOJFVNqcm5R4uvPVMZA65aNGRNYN72hMrgHh4JrVslSqhiwpf7T3dNdnC+0JihV83fYlKRAi2hXXsrSWjoHBGNTlRdtiynRGns4PTJWfGY" +
            "D3nKGZU5MUNiV119rT/09k/vqMgYEnDmwCsmxAhDXUhJRCQOwT5gwoqU+5zhk7BDz5/zEZcUVM6dSEfKgG32NJZtErZJyRhR0LNFijBjRsHHfMRXLKlZ0TDi" +
            "XW4yI6VDOOPf8YSAASW9huKAs05BdejEik+55Lvc1YkkxPpM1njMESackzPmkufc1C3ZpmLKPY61lTkxosJGYm24lBUBJYWhZgXYlZSW7/CYx8xZsqCgZk3M" +
            "mCWH/Jr3+D6/x2M+lScKIblkeFzQ0RNf3z6EELShlo7cMItiTiqV2L3UxOXBPTppzR+GusVnTGMB1RWNQGl5YFUhEA9PhUCc2DcEFkTX6Yea1m5NDiU8omdq" +
            "K5Y1HpWdHAWdTCy42bIyWc9DhbufxZr/Af/ePQCX/Dk/449ud6HPhBIlo75W30ozK8GG1A6YHXorHk0cldK8+pZR1V56SrrrYcQnMEU4JtCaXJzL58oue+WA" +
            "gQUASyvK7Nim0BUNaCxCanCmT/mExxyxYk2Lz5CY+Dpc2eNraLpAxpSpZOTcRukYkVNY1UOIyMC04o6eUKe00nMDYaC7As/0qVyyJKdWh1xxl92pzHRkfQOu" +
            "TcxnYs6lHWY85TO+4jmnNGbReoPX2Lc+lCX/lq8s5H2TfbnFhIhjnvOEBUJpWYoTfsxS7vMKIxnyFUtKYiods5BSx9TkxOxwl4T7HMkjAkaEzHhHewoa7WRA" +
            "ZdOw4/S7N+0ue/otzvmcl8zlhAsqTolIqVjxJXd5n9/ldb7kiISeMzO7eKbVLpiLr2MSO0E2xDiOW07OEA8xBsfU7gRqMmgngWLIRve98akZOE1fO8eiptGA" +
            "iLVG4lHTEpiFbmWdQWov2gifNQN28BgCQy55xgohRBAqOkZknBNLQEBFTMy5dAc67PPfvnoAVI50ju6rH+iATFdygUcqbkF1QU5nX66CkNeYMOGcBTWXtj9J" +
            "aHHHc0tIIAW5TXTu9h+RqYoLli/Nl+H8IsKKhgSPio4Y1RYRJ9Hn9HiyVM/11qpKwIycv+QXzHnBGhgT45OQEZPQ0dBRWrZ4m3e4yw67dHzKEY/Iac2S7Rny" +
            "I6dWSMSxL8bMtSeRMe/Kis94KT1raovwpAwYMWTARDMCxpoYdyi2t+OMMSEf8wGPuGCDOhy6POTbbBG4ejr+hMe0pNzgfe6DxU7v8Q3O+JxPubA0lvCCMw55" +
            "lwOElCecS65igHKlYEHEioqN7Otttmz+nuIzsB7Jig6PkjkePTELxnimjH6TW5yy4TmP+IpTFlQoIi+55Ave0N/in/CS59YJATEDAnwyZzKWSrEuoISEFM+M" +
            "JGt2LMPc2TcgoaewQTOSBohYW29xb5kApx1V9IRao3QaiOiIUnptJLbReWMO2YiNsV4Htn27yZozKrYpDMS+byNRQWRLh1wCjUXUn8m4P9m5vgNoy//W+3Kn" +
            "9/xuSMEpIKysF7ix4PaABXCf++ywz4IXHJEyt5CybyXRja2yhg4jLiUeoh1zcfHAhROmVHGUsM6UvpCQNaiTkko8cnrtONSNIaM2JCiX/C0/Y0VOwYgZE0sz" +
            "OfttbspFKjf0Ia9zm8TkEp9en5uvJUTJCanUYyBiPSmIo6DlRCS8woKX5mN1v6QJu+xZhMNji9QBsqitqjQkYMaGn/Ilz7jg3Kri4BW+bzSzjJpf8HMKtvku" +
            "3yN2QBg83HXzFjd5m5/zKQVrlIY1c5b8HneZMeaMl3LCKT4JOREhCTlzznnBPW7wSxYM5SYDFWpK6ek5pWJjfW0dLRPpdUpGxQmHXLCmBTY4s15BoimZJJzJ" +
            "E76pb/Nd5nzMCT0JNT0eG7sQ+1JdQestB7IhZ2zFeg2tneWRDU2+OUuVhoiUjbXABfik2uLszs2V9UGcQzbSwnQGN8Q5C0yjnXSI+jJkqLfk95mw5BG/cik1" +
            "q4uaMucdKh5RMkEonOlcq0k17Xj2d5fg3+U4CMa9RkT4ImyxImeLGzympyZiyJRLtvAY8A4ZDVuUHBNQEBEZzENJHQ5Vezrxrq6tEqhvDng3DA2BCsGnJTCX" +
            "ophNC1kCCb26CEbCisqF/wj5IT/hmIKQXQ6YkVwb4hwG1qdln+/xHiktp5yzFI+SmlxC7c0fpAbv8IypkOGzYoSQs2aLjpq7POALCjpii5RMyejwgIEj6tg1" +
            "G3wmpKTM+Rt+zRmXFETmDXqVH3DHdlaxnvBXsuQm/5x9equVSMxB70qhDvhD3uJv+YrO+ZT0M1nwT/VAIvbZ4ynPmLMAMjb4hKR0nHDMHQ5YGKl6Y4a8tZ2K" +
            "nlXMjVmRkbJmwUuecEGjtTyz5UCPT05NrmNJecGh/Ey/ybf4Ax7ztcVaAtvwuyvogp6IpXGZOlI8u8V0JKg6UmjNRsYuZEpoyJPOvqSRJcbUPFkxld0whZ6K" +
            "HhXfYGUuFF8R0AsU+FJSEcoBQzoibvOEjxEqtvFZMDSS0ZqOiAUHCFOe4CVs12z/3QNQ04ZMrqIHN3hmVc5HOCNDQoRwyYrYBPySGTM2pvm1NHiS6gak1167" +
            "Ky3Q/OaJNKqo1BoQIc62IFcxiNa2ILVdcSqGFMT0BEw5opRaZ+TS85SnHFNY2fTY4KkVrc2fEPMqP+AtFjznhIVceVgi3aKSkMyCgS0dIo5m7AxpM0ai6hPL" +
            "hWst5z0+tt7JEWNJNXJxcondV1OVTkVQn13ZJecTPuAxJ8yNRrGi5wHfYoa6Ijyt+BEnvMM/YstSc5hjySGFEzzDut8zt36LCFzy5/J93iYjYMAOx/qUJTke" +
            "vZayIdcRFTkdE8mY0sicNZkxQMETVSFkzICAERlPOOaFHGpDz0s9lxKfsftNSk+jrhVgyEs553N+g/e4x2eu7IOalhRh3961xXXar7ZdVscQ1coMiSVCoC6D" +
            "0NMSSa4BEa141kyQmgDqBFU0uC7o8+noVPCtY0Gu0WI1PR0Vcwq+oLMmhzOO6DkjJiInN2wuDDinJVR1S/2w3/GvruUEcJ9Hw2ZXNGUoS+ZWMNEiLMlZMWSG" +
            "cMkcn2eEdhR+zili2+Tenko1wnFljV5u2VhpR0ygQsM5Phn7HP39Jkk6OrNXFIT05IRSaMSaXGo6WbFCeMGCmtd4j8CI9Z1p1AE1JRPe5fsc8DHPpEU0UFhK" +
            "SIXH0ByuKQAta1xffUrPkhm7KBvJtLcivIp7vM8xHqnuEEoijfaiCCUYa2DAHhOG3GbJD/mIC1Za0IuDCWR6m2+zx0BCMxd/zjO+xT82A9wVrvDSDNMuxfYj" +
            "fsoTFiRmIHPstzN+gvKQXVKmHHDAIc8dhVodS3ROzD47bJNyTkmC47aK29BLqGP28BjqTc44NVWjZcGcJTE7OqXjRAoKAuMLNUzo+JIjPuE7vMer/IQTW3Zn" +
            "DAyBopYVbshZMnZcEHXwRven9NygKakuiOnU3RB8rUWsKUKvC8d77S2RJ1aL0uPskC4A714RvWXpGpZ0/A2fGEz5QucOQiCh/XSu4S2wR3XBNopG1Y1jbvzd" +
            "A3CbZ1OdFAzoOWNhofaUGseCbI2UuaDlV3wCxOS85JiM2H603ibano5WHOoPOveesqIF8MkQfNaWIFBaEkqzUcc253XOKCDOyTNmbZeZAPh97lNS0FFT4dsV" +
            "dUPFLd7hm8CHnFECDUvWnLmpUIb49v58yJiOCo8MJachpWNNQcNQHDy2ZEbNN/iYL66OdZ1aWAfnbBR3IR7JgI/5kK9Zk7OgpqQhJ9V7vM020XXtRCif8S6/" +
            "T3xVRKctiTSkNhkHrPj/8SMuzcU6soJyVzN0KT+i5U3G1Iwk1QkzjtmwYW4qyFS28LjPHics2VDZ1hwyWoYyYkCiM77gU3lkjTRLTsVt+BWPMVscs7CEWmnl" +
            "qAEtH/Kcr/in/D6/4hEpSqIhIj4rlAs8YjI6UjJSjZ0arBnKFnM6RRobynxtyAldd4P69tIMWFs4qCKj1ytWeCBCKLk1DzhLpVukJlziE9BxRs+p9kYWbJix" +
            "YZeENeKYqrYMCKilplGh9/2Df83/5uoBuMNP0AFpoy3PKQ2sFLI2cpdvk3tNwwv7wiXEXLI0gMiaFIwc4VgvvnG8aq4CDTUBNaFGokCOaiO1xedaSluiNjYV" +
            "5xQUBFRUqC1ll8S8yT/mBQ1CaeSf0mSYW7zOu5xwTkHJhhPmbCgtDeYzN9pEytfc5U2GJrc0kmiIW5IVtrnqaVBW7PAdzglENVS1lWtMYkJfwox9nfOhfMSS" +
            "gp4Lcko6bRnKHd7kJim+5Z9avibk+3bT6alo8XC2gBqPhGP+H3xMy5CIkpp9vs9zvqKg1oBOz+VnLPgWIT0jiRjriJxzxixYEnPALlMGLDi7LoZya+yYlC3u" +
            "sMuaL/g5z7gkIqSWioohIZ0KuUTscYsXHNqawX0Jl5rIDmf8NS/5Aa8z4IwjhsSsdUPBBZWUJBRsDEjvOFA+MWO2WdC6FLC6pshGEjp8bQV6DUXN4OCux4kL" +
            "zotoTy+V4SldfXpn6lJlzqFWI8Y84xgxKFvO1IC6mUWSHKarRompESaSaIU//a/9wqSw4H/N/45XE41iPAaELA1uEjGkNhd3YHz/U74mJaFhxcLC54qzNYTO" +
            "iSFq0RTPIt09QueynYbcCiwF1RlHaE2loYR4rmJTGzoJbafvGJ0V0OiMhEDcG7QyS1RJT8yYN3mXC47pqTniSzb0RERsE1lj/JoNC0rmvOQpN3mDGyxItKUm" +
            "5EiRlJoapWdDzA4e7/MRwpDcgb0pyWyYitnmtr7gxzzlAs91A2jFkp5dXtVvcccyctha0+MP8FAKYGhYKY+NcTM2/AmfoAyJXQicnJj/uT6Tv+K5IeQv+Qkv" +
            "+Z/aXi6iYiITPSNlTM4E4Sb9FTtNSwpx/p0R+9xgyAU/lSd8bW9cjwVrZuzrmbR4qFYsJOG7rPglR+SsyKlBXDGKx+cc8zu8xbd5RkdBwZxdcnJCMlIqZ3eU" +
            "Vt3tZm0CZSaXeEQUeCAdJRGNuPxFr5402hmUzGF3WokJxDHEKwrTorHvk6kM2iKkjJlyYrHLkoxtImk1suLvgtLuDiEtWzQ0xFQ008bvur/md4DgXXJ00EXQ" +
            "M+QxS5QJASkpjeNM4tFQETPiDAgQzgi5wYyUiDWtzX4OxBHgqTK3xuDWNgyFOvpBqyIOROL2ug2+Tgx+59FaTU+GSkdIQEtDzETXdqUuWbNx/DBqWq1I5RXe" +
            "5JCnRFzyJce07LMtD7jHNkNTfue84Eu+4oyCr7ngjNd5k7EsqTXFpyKgJkK1JhbIUG7wDn/JRsbaWrdhSsKAMXfY5mP5uR6zNOR4QUluztm3uCehutRpq4hP" +
            "xx4C9kZuNcYXR8F0xR0/43NLVns4RLjia8o7usOfykdmIWgoDSsLrUxIaCTWmoqx3GSHewqF+JRa0RmMcsoO2wx5zqf8mksaetaa04qS8Sr7XKrbwtU0bAj4" +
            "Du/xQx5xwZILC2WWDMlY8Ke84De5Y4H7jksRTdSXKYWL9Whu5gWXCTiiZoTHiISMuVVWOQ+oazar1aMxI4UYv6hgaq+KQrA7AFZPheFi3H8PmeGzoNFMZgyc" +
            "MCsRqIcnNRsGtmoOdcGSGxIA3dYiTur/izsBPHIkFd+jZqOXEltzb2a1QL2pwj6wQ2K64owtJsRk6psNLqdiaEdVd5UF1sYCbREqaG1VzcE1Hy5BCIhZUuNK" +
            "edS2vajjI3fagsyskmFub83WJuscj9f4Nsec4LHic54x5QHf4zVuOwqNKau7vMHv8Dkf8pTHHJrE9ZuMuKRhI46x78B7rpNgRMUb/JKVKwolAIaM8blPz7/l" +
            "a85kbfbrSxaUKAlDYqYEIKF2lGSiZgZ2BzfqlnmhBmYLb3jGT5nxDRY8tWSUT4AvDane4Z/olL+gE4+I+9xgSUODMnWikAw0J2GXdxlzxDkLdc27ASk77HGT" +
            "go/4nGe40OqFtZ5t8Srf4Fg60J7A3vUVS3b5Ax7yBV9Q6YZWVGtyGbFPza95xrf5hhyoA6kvqYCUS2prjVMEUbfVb6kFCnIGRAyJVCUk0EZKhF439NJYlNX1" +
            "g7qFZ2Egdk9bq6RyBpuW2O6KDkXZ0+NJopFE+CAOwjm0hoOIKUckdNTaELC2Wg9GYdqs3nAPwEu28Ae9p9wCHvIlcw6ZsEVoC0G3Q3Y8sJHpdTj3n7pmlkA9" +
            "qQzl1KiIW2+Khtc1E1bwqb2I+FqJQ6eEbvdPw8DwUIlD6dljd0UbdqbY6hqZ4mKOLQ2JvMZrzI2E/5gFb/KbvM+2QVNbm9lDhAE77PIan/FTPuI5T6jIeZ+B" +
            "hKxIEEQDBJ/yeoV4i7f4gI7sWtUec8A5P+VrTuhQDSTAnQPIkClDy7kKIsLU/lyRzcW9Hc0pgbj4aEDHX1Dyv+Q3ecS/5MgYCIFTyaXTG3yLNT+nM6xvb+2L" +
            "amiUXBoe8gpbrDg384VHx4gdvUfMCZ/xBafkwEqWKK0E7HCDhI4VSiAeER4zDoioeM4O9yj5tSttMkLQGmVCygl/Sc4fyhZrIlrZYknGygElxVOh0042V0YY" +
            "ddivFS0+Y2LLQYe6xqWzPVWp8TQgEkfYi8She1uNCFnY9yShMQNFr54tF3LxiYhlYPztCyfNaYQnvvMQkDDkghiHqq8FokEfu0U9BB+wQztQT9STiGM9ZSUD" +
            "Y4q5rUzExNaVwoDY9kGxqaSWJrVAA6p0enVXv2LLjFFyIompCUmksiupUwJ6cd3hAT29+pSgvXhArSm9iMVFEqM+OrpET0fHHu8w5UtOOGZOyVv8Hq8wpSdi" +
            "ZRCvkhKfKSkdLUO+yyu8wi/5JS8Rcv7QDNaVadJqm5yQKSFvOWoeGQ0Zt5jxCR/zBWtyPGLQJStaYhLJmFjgPqC2t3tgbB8BMsuqxSiFRoBIxGO+4m3eYsWM" +
            "bdfUiU/IDjetx3HCd2l5RszoKh9LoyFCSy4lM31FHgALGkItJNaEEQNNKPmII855SkODA0CWDNllnyml0SFiA5UN6IExHcJz/ZxTqcXXK8W+Y0nOjAEVPwF+" +
            "hwMWXHJMh/LcvL0BCtJpIYlt7IcmemWodlJY2iQic/wR7UTpKGViVbG5acQuZOqcPT7ddSOCqKNtt6h4dHpDDlAuuU3P51zQa8jIvrsBexxTkSFkxHgas9E+" +
            "6aKSf2YjkBzqaCS+MCNmxZqR+uJqpnNiPLue+MTs8xoNG1IGvHAbY11aiBpKA+N2Jjb1TO3SsWBoeqSh92htieWyUG53FFkI3+kDzjLbXL833d/rdveXNBRA" +
            "wB0O+IwT1pzQ8Q7fZ2pJo87Qqu7Qm5DYvkgp2OUPGRHwKcdU/CnfZeQiGNKhWpPZOrOj5Rav8kuUIR436flrPuMlOR0NEciuTnjGCQmpDiQwJIdzDznLl9i1" +
            "zbfj3SngzkDta8+PZMFDYySMbUmgjhWkrVsYyIxvsyRjm0vbheD223IBfE/uo1zomsZcs3fY4ZIv+dKGs561YaqGvM7EBLGEbQOQXTV41SS0pFpyyiGFejKw" +
            "8aQyZO45NVvUfEHJP7IBNyVhY5kAT2pticRXEZcNyIFQE3pB3DweiZqrMwXx7TeiNFbN0etUEgp108HVSt0VIObUMtKr4iWPKds8ICNhwRHbDEgNxxJLxoqU" +
            "gILa/Gw9KR515IUt4dUI9ITXEl9aPdXbsmYkQzacM2RitdCOtNxzh1d4HY8lZ+TMeEqBJ0Odc5shLrpc0uDh3uiilfgmqRUWZIFKKvWIpLlGddc25HiUlvZp" +
            "bB3ZS0ttvSGRuVlSckJiSjq2uMMRG3oOaXmb32WLMTMS1pyzsQaCmC1iF9ekpCXBJ+R3EEJ+oWcCHb/PjAU5MUsbV2JylF0i3uYjzgm4Qc6fc0aLz4jQ+oZf" +
            "k3v6J0DDGEG1JeQUXxwuGO1tSddbD3Jg42NNh8+Ql3zJAbepULtHgGgnyhinNLvS0F1mDqEigQYmBXWyRHmTe9Y6HFPgy5AxUx7Jh3rJJQscWnhDQysZHjvs" +
            "ExOZyHZhj6jjUsy4RY6w5IwzOvfF1UASWz0rsCZjwCkban6PCc9JryvBPXp6KVXw3W4JBDp89UkMsl/T4Kl/HbEpEW0lImJpRouaWhMRq00PaNSXQj3AF18d" +
            "d9A9rj1bjPUmr0vMBY9puMCXsUYkjImZWWzWNcVkPCDCJwg0Tvg/uQfAl4/1vwo9TbjBioZtLlBSQlaWsnFP5wEPmHGXLToO+ZTnvMIXNHTEsnF7YdsYOTZj" +
            "gC8+aGPPuFtFQoOTP8SAF4EFYobc44iVEdFCwzN5rgMRjyEbWs65ZZapiJ57ZDxlxZyab/E77BGRckjJBQnbbCHMSQ29594mMQOEjgG/qyk1v9Q1z/iI38ET" +
            "J8jnpAgxSxxFeZcDPicAPqdm1/yPGQNSthlzi9c45ZKckXaG2WrNh+KsAZEBCLEcRUeHJx2F+vycFa9ZSaBQI9rh0WhLLNBLaPsZj1cYE2h3DabvDcz4Pe5R" +
            "sdBKfN0mBj3nhxzrBQU5nV17FaHRhVQ0/HNusaHHo7AWMV99UhJuSUhIK484ptFAfPVIBUpGBKzsbL80btyXxHyLIUPOUUZmQ8bYnSFXAHRQ6SnoiaxpJpFe" +
            "A0prgfEJGXBTltpZyV5B61yhV7QndVBeT3ubRxpaGiIW3OAOKQ3CqzzjM0a2Z+q1lAVjbnBkKXEHsexVvSApr4QwX/47L0gUNJKKtTHHMkJ2qBkboaFnizPu" +
            "MAY6trnFp7bN2YhPzlojfHF0hA5VlQ7VRgJxl+WOVlDP0vwdWJt7o417Q9DxnABfVN1D1NOjKoI5CQPDgVdkLO1CdocLlpxyyCt8n4dc8AGfcU5DxYA9bvMd" +
            "7pjhbkWpCSMR28YoCd+lpuUJSz5jxk1ndxOPBpire0AnsuENnrDhNg+5YXVHzrke4dNrw/s8o7fW8lp9UQsAiTWCOdtGT6w9jYRGWO1JpeMxHntWA9pSGF0f" +
            "q0B1N52EhoIHzDihxgdiYl5ywZzv8jZrDnXOUAfS67l+xDNWtJTSWnOxam/9ix4ZNY+4BeSkxmUN7VGfsq2nAkuW9BQCAbHRQt39r7Bswdyd5vycmC0mfGx0" +
            "oYYEH6QjUte24Ny+aCeqLmMW09KKJ44ZjV7xuZ9oIbY60Vhm9Czw1Rff9PfetOAeoaFVkZAVKyb8hLG5SF+y5oJLiTXgQrYY8IIjKnxJFWMeQhCQbHjdPQA5" +
            "sWiggrZkxlFw68aEOUd0hPic85ySbSIC1kz4Fc9YMWALjxSfkoJWW3FDjCetuv32gE4LCcQDesHwKY0NAb4KvrYSuCAEsfkEA+nw8LQmcc1UJNbLlaPULGho" +
            "eR3hBae8ZI9vcIdf8Wd8zvoarpox4qe8w/d5E9cYOyakZ0Vmp1rCt9nQ8IhLPiLmjhVV1FbVVhu3YpuZw7MSXHXdaExIJa3WLNnhbVayQYh0IjU9axIaVH0S" +
            "9WikJiKhkcheKGrJuUe8QGipqFFyjlxpAkpGoj2+uDptdzYtr4kJMeecUOo9+T7KCTVDzuVzzjlkIbnWUtESUdKRshbXluZwu50eccmMjAFnlqP2xWfAXd3j" +
            "jIKXLDmmICB2uBlFPHUrgpKVuGSFI3f/iu8w5ojKugE8ehVi40H50iLqIRJRSUB9jcmtjXjdiqceoivpxOFNrhjZav3RHpiRQsxX2xFagYjThE7J8AlZ8Jwl" +
            "ARs86Si1JpQdTunYsGCN8pSSnt7zwqHRVYMUxAvUjLVKiWcq8EtyVjaxnvOMEnhinowLTinNZb5iB6RXtyh1u1w35gTUdNLbZdTZJSLr9UUCba8wttcMzZrA" +
            "cOA9KpGVil5RpytKYstVTbnNHOGUmHvM+Gv+gpcoO0zNu1Qw5wlHfMH/hN8kJBQxprNjwve0DPg+BWuOOOVjbpCxdHtoFUR9qVgxYsguTzlnSEJHS6Q9SwYM" +
            "tadmwwH3+NwNCNJpLmuWdu5AJK1lYcXwU64g1lV6P2WDUJLSE/DUGsE88Rlocg0E76xCeo1n6kzLJSX7/CNijvHJ5dc8oqGTkppCanIaQjLGeo7iMeABPYc0" +
            "+JRcsEOIzyU+ItCQMeJAYi455pScc9dLIL4KLSMKMy+HqC7ppKZgxIYRGw5ZUll4nesCvUZCwNfUPln36fb0gtaW4K6MQtFKaea/GsWTwhomIgq15knxrVqp" +
            "J7HhEvF1Q8EhqbnWVrhXaoGgDFEmPOSMl4SSMGDooD4+oc+5ewBqOtEQkFKcZrdBEUK2eGxHcE1qBqsX1r+VszIIqU9EpTWNuOoFj5JYHe2r0UQiClDwpVdE" +
            "qFUE7UA8CbV1Bciq+OJrZQELFbeNj7RGxadGJVJ3DT6ioqVmjM85p5Tc5y1O+Hecs8Ob/Aa3yeiAOZ/xBZ/rC/6NrPk9JmbJSK4wH+Ij7PAexzR6DHzFPXPR" +
            "KB7bUlMwZciQW3xOyTYbVesQCCzkEtGxYou7PHP+RYE5QoiPJ40W1PgaimtamRvx3keBFU+p8LikZMCGn5PrGJepHbJFRGNM6MBCo4GkWuOzYsE2v0XKJzzh" +
            "GR+xtBXkmsaVZZBxW7f5ADXzxDeI5Zifc0llF9oBa9MSBGXGbR5xxDk1K0pSYjNsDMTtiNz13+3kriDpNedcsCY21lFCJnN12k+DaE1ljjIXnoJGfQQfX1sR" +
            "hEoyG3ACUKUltZeHjxBJf71BdBmyXgtxu6FGQ0n0GMWxSOGCm/iETFCQmJCcjk9QZmRM2CKmxfO8CDL3ACwl8cRvzdjq/qaIhB1DD3Y0VnO0Yc7Y3aI5oWWf" +
            "yOClnSm4hbTq0dJLryIegdQaOE0I6MS3D9KjxlOPmhBPHMm/VM8UhcqsS75D52pHL4G6kGVuNZkh+xQsWDLiIQF/wZIH/IDXgGfaksgeN7jHAw74ikt+Qsrv" +
            "myfHu8b3OoX2Fb7Diay45Bds4RMwpTb+XEBJTsI+U0544Pz7UmhjAtuK2BXfyU1mHJuSKUav6Szy54SmzloLr3jRAcdWBr7igls85gurmGu0lW3x1RfPFqoR" +
            "G1p855in1S/Y47dp5P/Dlxya7atBLG07ZsCEAa/zgd00BgzUw+MBDX+FopRkFJzZaZsy4hXWfExNySFzElJis0KKXdFd5QQyJeQGCU9RKk5IaUkZmLGvsfNO" +
            "tTEIuW/ypned1orx8MS1JXQUdCriXY88A3xyhz2WgJrKQAfOZ+Bf08R7xqqsmBMQ6zkNIwKUUDsRApQxEafGL/HxWXFJS+gR+ry4skN32qNS6dKaXAsumLFm" +
            "y7K2Pcf4CEPNKWVIwREdM+t99GmJBCpgQkGivbR0+JrQi1jsAQ2lo9dUWoRAAnWEBiQkAoFIK5tvndujINQBlYvka8iIteRUPKeiZcI+KwpyXmebP+OcB3yX" +
            "GZ+y1oKOQCPZZpt3uC8/5kOO+XMG/JZtJq7MWo5LnfA+L9nwjEM+5ht4rIjEs7TBEo8RE/ZYsLD1rRv20IRGFOVCptzlNhe01vTSW845lIBYry7BzVWGWpxD" +
            "/ZwNIcoz/hVjnpAzwCdFaBmCuJdBeA1vacwJ+0xSBvwZv+SENZ1xhRpXaa4zJhLogD2eciH/lK85pEVE2WHDqzzn3JSSM5ZE7qxil30eUTHnuRWi2LZJIgJV" +
            "O+tjInZ0W+4Q8OfUDEhYcUHNlpkcXXFrz4CNKr7UGplR0jkKamd801YEzwRPnw2CaiixCBvmTvVV9+j5kqJ0+OpeXIGmstZAHNg2YUcSKkpmpOY2Fjbai2/V" +
            "X5AxpeUl29SM3KbSg5GNQOr32kCLMmdpK7yW3ookYjJ2yRkDIxZcUhGypROZELi8D4ldEB2wdcgprYhZnKCn0tg1/8mGDF9r8a77n7DGFN8tRtWjF88uQEKI" +
            "aiNYnU6nC1JJgS0GnLAh4jYf8Gsm/CYDHtu/swFKXVGDPOD3yfhzDvlLtnnHHKqgDGxz0BDyJp9xwRmPeMCEiooxFSG1CVsHTKl4yU0KFE9QoRK3mivpWfIK" +
            "D/jMSBdwyS16VHtEAqm1tUgoQClYmvgFFRHCkp/RETJjQk+DSGrG3tjaGpVaHbKy5Ewa4F9zTk9N7rBUmsmIEVOGJIzImCD8Nb/F97jJv2dO7dYVWnOTufXx" +
            "nlMyIiFkwttUHPKSC9NnuM7L+QxNKJsRMWNbGk75jMaVWemanqm4WlxV1zbsFKHGZvrwqhTD9n1CJyU+gfQ4FkQkrhwkVpXCVBJI6aTWWkNxomgsnrYgrVU0" +
            "ueVyopF0jgEo0GssheE9J7zKIcckekQvG7YIEBJ61ba/egBEp3rWuvZ2ny2WhCi7QEfAwC7BHhFDCRnQuPCijExK6e3HFfNuzMnNw10TUpqU5twpjf31nkKj" +
            "gfxdEaaoSqcdgUSqVKqS0F4TiN1l20edqojPLTrWLLmD8piAd5lwbBSjltRGrYpCa2n4Lht+wiP+A9ts2/x+hfuurMztVb4mZM0L7tm9B0oiFXE//R6pMfA9" +
            "QjZUDOlYEYBUVJxyly2e4CO0rPWcsXj21nc3tsg1pRtmqqXkjIYBnqnUzhwQSEpOxp79lT0eog01MQk5n/CYZywNRtORMWLEjkyI6JmSSEDIUPb5mBHfQplS" +
            "I4RMrwOYoSTq0fJYnGV7zF1mPOKEkpYBPVuUeIyJiJmSCHqbXWaErPmcz6ipGdHoig0eMUMii3m6tzwkeBLgoeJpa5DFjkw26nJgnroGH9VealI2dFJrS6CO" +
            "C9JraxpwQqudNAylIpNQOwayUYfd6aXVgEQTGUhNrbWNcxm+9pKSa85Sai4ZE7Ex7KPXa+PxxD0AESn0Yp3grSuSYUnHWDKWuD3HwByKGY1BjYZmT+2IEY3o" +
            "xcWWa7prq1ZrtAYxZltHo6HtdWs8OteXLqqBkSB9KsEIxc40K+KEME8HnFFJSUXGhAU5PXt8xZL7HOAo/YHZtX18Om2l4lBLhvw2FyzlY/0T/oV4tm/IKamt" +
            "BrzhDT6jYsMLcvtZOmqQlJAJIVN2OKG6CvBJyxxPA3xpaXUBcsA9fYpIS6lXkEYfNBa9JuUIvfVJKmvmVkvhkTB15gkRVrTMuEnIhl47Awp41hA/YULPrrVH" +
            "RkQaMXaDCsqUDnFN9PycWwzoLFbkXnBCzIhMpyQEnFkXzD5v0fKIl6xoWfOAA15QsE/KNgc6wmcXn2M+4msuEY0QybmwKt2UkbrVdUeC0Nj9LSDEA2nw9Srg" +
            "KOI7PUAsbyY+Qy7AnFML6fFIdYkVo4ioZzc/7KF3JVvgkWvIbbnJiBNahvKFLhkQ0iC0quI2aBU+S40kt32kZ7KoewA0gLbTlloT+/B6Ahbmznd9YT0RFRkH" +
            "rFmTEbK+rpVoNCLBU5cFcwyxVhvULjnoFU3AGd5csCGSjoaeElWfkFhDGpN5fMkoUEHFrj+uw2TKueai3CTjFyxJ8HnBmLsuJ+W0ZqnV1XG44uuWJb/mbb7P" +
            "S/2cD3iob4ujlhYUrLm0L+qYd/WItZzwhDc5YQMElPTkeDSMmfEFF+yYGxNafGkNrbUmIeIOY4eHkZrkSvGl0VY6EXXwALmuf9tYAsKz2NGVV6onYo8JHa26" +
            "1d6GBKHUtSj3eY2S2sZFBxdxawGhxLdbzi5f84JvGoXP+aFSckLpiFQYSKK1VXwPuIfya45pWFEz47d4i58g7HOPLYQ1x3zIC9amDwkrFlySS6IxE/aYuU9V" +
            "veurckxES2UrB09aPI0EFTy72TWEbpdDSS0dEMqpLSZaehBPK0I6wahuri3at3nDo5ROH3DANkNucMGSd/m17JNSq8qAVCPWFBoToLIipNYlvYggQnF1Cd5T" +
            "bTwafAZG4o3UE0GN8Vaz4oCUIXeZMmZJAaz5ip4aqEW0xzMXkGHLxadUBCISKVwFnQXTGzrtSAilJxBo1aOhMOiRELIm14ZQumuvuueuq5rKgpiYOTkbblHR" +
            "MOKW2czcLyqz960rr1tQ8YKIh/KWHnLGBzwkYM3CEsHe1b6BOxzQsOJrtvBxrfUrOqNX7zElYc7udZVqZfYv3731WbEnd/jaRK3+mnTphPtQxFxSam/dOaWN" +
            "eB4+Mb71sWfAQ2Kz+9WuTlZLMim0l44NQoCnOZCapSQy6ExsdRHwGS0DhJALS/2G+FQaSiZTQjw5piZmpAcy5td8SkFBhc9AC+7JLk8QjvmcYzlnqS7bHUjP" +
            "klKWrFAyhDEThuLjg2sNNr1WLfKCaduxIi7c2ElDQkWKagXE4qCbHp6OWElJgIhnzZp6bZ90NugIMctlS0siMR6vchfhmK/4RLbVpyOUjh0y2dZ7FCxlRqhu" +
            "nduhqurhszEyHP973u08IJaYhEugFDFOw4Rjw5DHvMke27yKzxG/4oQb1vbV0omnbgkX4dOqAgM68fEdKEnE/Du+lERsnNkZD089AmrL95S2pGwdfUdX4pPS" +
            "SqkpLaq+KKVmIlzQ0TDjmJ4Des5QYEnEkEQWNOrjUbJBCKl4zh3e5yk/5wmf8iqXukFw1OKYEI+UgFd4pjWn8oxXnWXZKJRLekYIQ1YmxvtGPovxCVTpZE2p" +
            "+9zkc+noWVNravbq2vgELsbogAGuHhVbzvXmf4pJKIjxnC9fAXqtpECE6+rQloG2lJY+84HEOnKcrbsnoeUrIKOm44X2EjMg1wkluWbcopSIE5QRt3lHX/CB" +
            "VFSc47HLbZQLTvmAp9bBLnQSa8CataEWXe/XkF3GZI7bqREevXmMsNCSb0qGr6G7iYgjhruz1Rdf3UMessE3ulRPbwuSlAIlpqF2DcVSaHBt3nOgxjX7ZNY7" +
            "vMcjVhSUzBGQilYC7Qn1DEgYWfksrZS9EUICoaPrRGOWTICRdMTqEVEhGsmInp5zep6S8k0yeva4a8qnA5R4+OJEDGcEHlhsTcxPisEsPANnJbbgS6warwUy" +
            "rSSw6jrs/Soq0klvs58vMTErQy/1ROzzFOHAJtwVezSEzK3lvqPRmeTqi4/yWF/hrnzCnEfc05ylCV4JI4bEWpPxKj/jnHO9kHt4tKqIuHdniDIlpSA2H3tF" +
            "SwLkOHe66Blj9sm0lIyeQiaqBvdw1ocr8oVPZaYPdVlqRRJLI/gMdcOEG7JxnCT18DSS0hWpSk9MrO1Vv7mkdhl0o1ZDIM5o/TVnZjeveCGuoesKmuizTaeJ" +
            "nBMw5J58pb8i1xMp8NnnPu/wkOc8NzCZ++IWzOlZSkVOQ8eQAVtMGcsV99WjY2Al3D4+zgnsRCxHf601lTW+7d7cudVLS2XKsQPBhFclTYZPi2yR4kKWgSkS" +
            "Si81NTWnpLzgnDmQc8wz8biPR8MFaz6kka+YaImoyvyqkrZpCuHYPQCN9CqF9uq1VFQEVLbevCfbCL0hSFesuM9jtpiTMOfUNfteN6y4K3DsPBoa0IhPRCAb" +
            "9Y3nWNmewCOgtS8VRkYLtXE7AXp1rswAiGlUJLy+DURMaCWyf+uUnDkBAWcE1BQIM06t3qImEccsqsjwmHPOa/oTecYhKyJqUjwapgSMCVmzJOMWj7jkFA+l" +
            "JWTHyfBMcOUeAWNuM+eY1qzfztINKRWnDNiSx7YKEBMQ1UYZaCz8PbQ1c0umIRmxNoj7U2tIyENmuHhiKR0lrTbSMkTwVeTKZ1kQK6IKHZ06RLiqihBzSIOy" +
            "5oCfc0lIy4SJKyyhJESYc86E15nojznjQgpSJuxwW79Fx4fMdZsbsuaclc5ppJDaqrBS9piyTWZf8A6lVM88S4FJZmIPhRIgpLJWhzaPDKguxITGgWus0c0X" +
            "Nfy82mW+sYYy3yBZCRtr1yy1R+Wcjs85IcanY8Elaw5YmXFG2eExHZd0BFLTmz3c6/rKZ3lFh75HsKLdhBsJSDnGYyFDfAoiQko6agLW5PyKFwypqbjkkBX7" +
            "+IyN3uAMVaIRjaVLHd5IZKDubedo0b2u7QCriW3sETPBJdKqJ0KsDhUeAAWZMf+FkN5Wp+4ALqwwwuXPXItVgEdiJ0BPY43wFcoJr7LP13zFY3nITY0QKvWl" +
            "13NKlpSkPOCvaLnkGTdpBdsVxAZPf5UzPuQl3+Meh3xNRWMbhw4VEH1gbJ2cnE5CFXxyYkQdO6kRF/+8osK5cqccH08FpKUi5D0JzSLn/DA+MblZzHs8FVEz" +
            "VJSE4msD9jCKuSVPibjkxxzxc1RFPHYYscATRRQy+YJz3uSAv5UjNlpqKAOmpNxlwiGiPqd8rufU0lPi3tNTUuvDcZ+7W31GRs6+ojopiIPiO1OfW4C6gTgk" +
            "JicjZUVgrcRKTYIwZlef4BrEPGuJdBfejVHzAmk0tJ5gpzG7dOIJEFJeF+z5Nn0MGTFlj7l02hscv8STsvMqt+qHQNin22jnhSl7vAQyc8ts01HRakkhFRsu" +
            "EI6obZ9/pj1bElDYtdfta3rx8LQjkojCDtHeslUtHimNdNYn6VuXum8c/46USjwNafCsbTJEVYlExAWkW+3ERfR786EmZseIDdyq9m+LyVkSEkmvgdQstZU9" +
            "7vEpOV9zj0A6bTTn3LDcC3o6puzRSKcBvjjHqiIUeKS8pfcEHvGYJ7zNe/yAU57S0toC8AJPhNscsqFiQ00iHWJmsNDaGH3Tun0iQg0J1JfQzNO11ng84BUS" +
            "llpeY2ZFjBNBQ3hdmTShEUEJJVDP/rkZQs2FbfQ/4CN8RuJkL5GEWmtXW6TPRKn5DxyRAyMyhkzYZ8ySNS0RhzxnYRfKgCEjMk1kxMi8VljOosEnkhGFupR3" +
            "R6ye+GY3ceOLGh0vNu6HZ1fkGiFl5Cp09YIKIVCfRnxL1CXOvWPnKNLZoO0jBMw459Lgio4Ud4uZ2S4TJgalifAlUJ+32HI1ro2W/ZUXaMZf80bhFkIhSsSS" +
            "ngnnnLNl1uKGBww447kR+n0a1uzbQONMWKVmVnDTirOCxVSkrKmlUbcWc+pgYPx/iKnpCa7jc7064HYjtbozqLdantAmdojB6BEdNRseMrY3lIvgWxGCoEOW" +
            "QMWFDFTFl4hzthhyyDlneHqBsGBDYEWAFR5bbPGSnBdMEBJjJPVurSoZ/4InfMHP+QW/4m3e4X1WPGFNTE3BmnNmJtn1DO0/WyJ68VFNiOisJabUfVJnHifR" +
            "kFSUJdDzFjPQhoqEioIATz1RHUhNZOOFO098IsMFqPvdiwMAPOOcgIH12/vmjPQJSVgTqUioCzKOmNMSMJSAMUN2eZ87vOQCKFkREBIRMyA1a4SvKb64JIRH" +
            "Q8+IcyJiKm1NyelppbffmlvPhngMbcFZmt28t39GTMCaSzKWxHiMNKc0K7daJccWLR5rPBLW145aIaZgwEuWpAxY0rHNQqVyrAAAgABJREFUtqXFwLfKXOUW" +
            "KcfSqfuNdRLWbe3ziXsAAt2iXvtdLBcsCciANZfMDLKUSmDiyZhDWTOjp8FFJ12mX+glUjfjurPAlVVH1GTkRARSWAtWjWhDSMvQBLLoygJrFcoVFaqxTc2x" +
            "sYZbexQDcc6XioqU0oqWnBfdBXQSShoy0wE6chI8UWI2KHcYUug5S0lYGnKxp5SOhEsmqN7iS81lzR4lJaVdyuCCM/ZQXucub/BrPuUxT7nNA97hjBUnRIgu" +
            "eMBILujN3heIL7WZ/ALJqDVAZUNMzx3e4sL4nh4DbYkkYUu+SaAr1uQaSq0+pagEdOIRaE8hkXh24orZAfR6/nYP3BNqIjIGNmI1ZOxrQy5rF0vUXHJWLBEy" +
            "howYkjHhDndYccSRhY96dmRIwJiAgETFFHTPRtqChIKEq9+u83KJYJpPZ+TQ2E7mniudwEVVXS63sDd8Lj5qyH23Ds6N/+Ocpa4QF/E1No4IKBP7ewoyJuwy" +
            "IGBJQGIKw4gbZOQM6cVp60hf+Y0wu7JD3yJfUvWjjpyRseDXKFN22OWCipKhutLsOWtqQg6YkZJY+VGnPZl9TTtR7WjEp6JnQWOLNNc3ENE7Z6QKUFjn08CG" +
            "DegIaa/FG9cY1lpwshJnJigpGROavUqp2adkY1uZBgGtqek1kxyfESWt+tJZ303AipWDj5OTk4kgbDTEYyIFMTk1z9lx3GtalJqUjwkZUdBxi9t8m4/5mEd8" +
            "xn2+z122eakb1qxItEWl1IoY0UauwE+etmTWteX6a/4FP+YTWRNQsSEgYsj/jF1aKjoSeu2lI1JPOjr1RSS3ifmqIEhR7fi7FWlKT86FcTo744s6rcQJa27Q" +
            "e86GpdUCDokYMOOAV6l4Ioe6oGbJuUSM2SalRtimpzWgWUNGi69CKkJrN8UOjwYkQq2EJLTo5FWduWnjDCkt89YjbFGwsKwW1prpTDMVAcNrbVnxOMc3B1CJ" +
            "4GsgMdsMzDmUMCBhbGacDI8lz1DOABjS8DUrgDyo4H3+n0DwS/5X/HCtZSm9RuLWlxEDLpmTkRngI2LKiWwT2OgyJMTNtql0uHZZM5mpS3WKOd/VRI7auJhi" +
            "rCFPO/ERGvFoxdcQj1pjufLb9GbK8ilJ7NhzrImG3MaLxH6dG/NndhbMdleyDT69huIsuLU2UnGkN3gkJXO2cAzkzvAuTjc4ZGYqb0ZJSYzPxuhEHRfs0FFS" +
            "MuMOuzzkC37Cr3jKO3yL7/GSBR079NJZMk3MAuITa0lESCq+RUcG7MttPeSIIw7Z4LEj39COL5lJq0IvaIOSuEWwYH8u10vgIpaO1Q8+iUQWOffJ8QktT+tp" +
            "RC0HjOzTKPHwOdVe9oz+6tDpM+7zKo95yUaUQs+lZZcJA4TEufml04ZIfDvra3wyXdBLpq6poZNeQ1KW+MSUVCS0RLT22TtsOXSUVqTqERGyQRjbYkQMpxNR" +
            "EzIBVoZTqFESGyBze5zcsDO02lynhOzzDEUYMCC3f5pPT0JkNS71Ki4DPnAnwB/zf+SHm74UqXWDuKsoS6s+nuDTmCc+0pqRuFBDZHz7CrXDKDFXt08orUaq" +
            "4q49zt0/NF3AgY/Q1MoxOhESWxsOmFGoiuLbnl9RfOlsC4Ttzisq++Jvk1lQpzHfkW8uotrmbk9Ec2rxRLSn5sQ8+S29nOkZMzpRciNOtsS6LSPOqFkxpbCH" +
            "z+2lLzlhyogInw09KQ+5y9t8wK/4iGd8m9c5oKNhygklJftURBpJi2hrb21RlYaSSHx6EnlDX7PbTCk1z+UROSk3ZKQjVixtU5apSG+7c7HKUN+s1w0BEaot" +
            "mfhMrgzH+MQ65pKASCfX8h3ARl4CQ2Ja8/JE7HKfIz5l6VRuyUFFRnh46uOxwRePmAEdjct9SaQ9Pa12dASENOpUDne6u9Bnce1iAh8ltqZNsdyEK0aM7WTu" +
            "LH3Qm8MY1nSo8+Dia4lv1bIYam2XofgsXdpMG1JJXWOoTsmIJKWgp2AXcSFIBbnIq4SXVyPQQ5qVLAJqCamvFdmMhorUSuxVdvVLYMYdIi7YJuSQC6Oe9YQI" +
            "sSV8ShUqfO0Fo984P3xspUJuLizEN3W4IkVpaViKh6eBOLRiQkMjC+cN0Rq1/Y8L0qRsGOGzYUlqtcqgxCzU2a6GNExZmoN/Lcq2M5DpWi5Z0MpQa9OdfWI5" +
            "J1S1QaomZ0ZEYZnkASvmPGPKe2wxoSSx0tO77PI2n/ExfyZ/q2/yPSBTV/GjCIHExBTSUmsMPOeMN0gJiR0tGSUgIGaIx116FpzyNV8wYN9Osp7cICOB1co6" +
            "ilBtN6fAIJNOS3VrgoBUfSrHxJYdjQzVJURsOLes9xhB2eU+7+LzOY9pdSgFSyp2r7/+DlCb6SWhCEpGxw5rQnITOXO5ynnFFNoRi288QSwu75y60BFfpwN8" +
            "2425299V4KUx60MNrGnxCExzKqXVWETdn6ogZI/vUZKTc0nEglMiCk4oiUgQ1rgrtW9wYydbydmt9pwfX3WEAaWcCxtq9vmSJRE5IQFTloauFlLpmfImtwio" +
            "8FhREHFETEArtUbU4qDYjZ0RlyT4DFm45m9N6OSq2cOFGnPbPfn2aGD7odp2ua47q3ZvaMuEJqxYURFRMyJjQ2Y/r2hEII3GRIQUoD0re/xa8eg4ZUYM1LoR" +
            "yDgUz5oqL124QzwqQzYFxCglMREbCgJ6VvyUI+7yDtvX4K2amIfc4x0+5Cv5kE/0FjO+opIGpVWlQdQjkE7gQ/6YGQ+J6fiImJtsJDKAQOEgGAx1zH1ZcsrG" +
            "hUWpUFF7ObmdW2D+KLluGPa5EhATcxbF166ujFviyESOR/GSwnp/fHwSDniTKT/kI9Z4hvkN2WJqEdfEVgtKSINvlIqSTDbaGzonvvLsaHetCHjExs/rjRAR" +
            "4oG6pUNIa8uNyN0er1+XroDXswFSrTHIlfg1iNR4GtEwkdt03GEX5SlfMpddJkxsIE4Q5sxZAzHnCPc51xa0P/uv+//i7woyYFBXF1DzjJYBDTBlTIdHRsac" +
            "NRtaOu5wizvcZMgZn3Joh2hHRCO++lYk7XSBhl43lBJex9wxS0OMSqOeZUQ7J0cZG1loTTDpyZxfhIy1Kp5zxohHR06oGefiM+RzjnidlMYNPuqKdQoqcsNy" +
            "NagOXMWGdMTkoKiKQ2QlLFgYvrG3xkel4pIdUtaM8EAHIHs84hFzXvKYh7zDiMSqqAt8XuEmj/kJv5Rf6H2Z0nLGDVKJqdXHRxnyGf+aif4RE1byx3zEN/hf" +
            "ENLIoQ5J6PG0BXI6fHoOqE3uD61B2De3lfsiVYYLCOzS6WvNilqUEQ1jV8Mhbgtzi4QSwSMgZkHJgIYRMSFb3GPCh3xFgVCJcEHJTcZqpnT1RQkJSIm1RSUH" +
            "RFPb3jh7S2A/pVNtnQqU0BgAprOTqkPUIXGmsqEydQBjTYtF5WujQzioZEtEY1b31j4lkYLa4Ok3GRtQ7QWu6rfG4z4HBExIyJmg1NwkpCQi77vz/8zM0BDA" +
            "/5Xfrv/krJehhuzwNXNGbHNCxpwhWzyhIGfKNiXKHcZ0zHiFXzG3nW5HiyceooiPak9DTGwN4WsaVKEHjWhdFbK4Oc4d4qkNRqWKhET2NmioxfjO0qlrH+yY" +
            "MKfnghGdnsltfsgxr6KkBFJTaURuVq0IFXG95RRAJzEth9T0xFxSkDMmtzzzmoY1QzJCM3VXrBjah1ESI4S8Rc4RL/mMx9znPd0mohBo2eBxlxn3+FBegBPG" +
            "iOm0R4gQfSz/jl3+iDeo+B/4hHf4vopc8q/4nP+M16xKxDEwPVUqoKZ2GF117ijfmrPcAlnx1JfYcC3PeckxBRkjLvDwpFefgELuMmNJaONIxImZ8wZk7PA+" +
            "W3zOx1wYdXpOrjEHEroGUA0lsuirI/j1NjakDnuoqRQgvjrH7oA1NZWGbMSnIUHMK+B4so4MkRJxYYUjatkzsU/Y+Qqq65J2z9rmPEsvdPYTCGueco+SgBVr" +
            "QpQ1kTmKd2Xo+pJJiTghJ0NYEdA1/nFE8ncPwF+yJjqma1nKkjGnVJRsMyAhYERAzZIZPhec8tT4X4854ZShMXbFgvEpIZ2Tt5gioAml/eJrqxiqNJAROUp0" +
            "7RfpqOm1l9gatELEBoBWVEOExnbCHQNajsVXnwXvscsp5zohFNe6snG/HEldS6306lxFJQUNUzpickmYsKTTMxoZ0GtCQE5HxY4sSK21paJxtxkCfBpgj3s8" +
            "4UuO+TO2+Ijv8jq7xKY+Kym/xdt8yK/wqDkjwxF1Cnr+kh3+GXflUv8tj/Q78gdM5ET/73LID+QVS1PUFg/36OjUk45YOnW5YN+SdZEJTgYe1EZiKr5iTsJ7" +
            "skdEywu+5oREAgrGvGXa+5qQgJ6Nffw9Y77DLf6UT3SJ0onPig0q+zhvUYiKj6eFxObJb0F9+wlcbH/MKYlGVDT05FpLSGi1JmjmTn8JjXea2erk0v6czoze" +
            "0HP1VwTE18NPTAlaAoEE1kgv1HTUlKz0BTVPpUcpyXnJSiNepyPgmNdFaChY8oKcjEZbEtZQ9ydXkXgIcLVnZ/SF77azu3TkVAR8zatmuz3jQM/l1JqrKoSX" +
            "nLIARlTEJnt5ouYNdNmwlgEFnS1Fc0AEhcYxIxhyYcaAGNS/Do3XBmJN8And6IMnaGtH5IY5O7bkepMP9IwprRbS0UinlV3V/OvKHiS3xJFjJDtis+faEFVl" +
            "Rm7h6cZVTxMyJqOlUncJbhhyQQOseMC7POIDTnXFETf5Nm+yZaV3PS0TfsArfMGKL8h5gI9S8DeM+T326fg38rH+Y36blK/4H2TNH/BNVjRmUiskwydHKCSm" +
            "J1Y3TASmwTutOyKg0UAqQmvqeof7RI62AKx4zt/yGRXKPR4aZtiNTo2BRzKG/AYT/jWfUUungQTUrOg5YF8F37xMDSU+mV7K2Pbxjv3TaSkxsXhm8iuc/0dc" +
            "cUXLhJGW1s/raUcssa2dPVKHzxe51os9oz8H5i3ISa/Ltioye+xbSxX3hORsKHnCCZ2FVXNqbuNT4dMQayMrIKMjxNOKpRsWy3auf78lcs4EfU6pg4oRTyjo" +
            "2dg1orXd+hofX3MeyzNbbTaumo3+uheso1en/3m0rAi0Y00ijTbiGajWV2fYUg3Es7SX67J1VyehsgCgh6prGOyMPuFLQKWdRHjkXMrrLFnyXT6TCxV6Sxn3" +
            "AmsrdirpdXVtZ85oERYUDEjJtQc27FJSWM9tSUWstXRW2KYKKTXIjJqcUvflgs+4wZv6gI/5NYecyjGf8Cqvc9PaqHxiHnKXR8AhGXdoOWGXbzGj4094zA/k" +
            "+6Sc86/I+V2+RUcruboMVUbD2qKdDb202hKqikckziqi4mvvnLvqIDV7cospInBVPutzlwWfI0z5Fik1Ib3GBBJzyoaemAlvMeNHfEJOSygdzVUcU52VUaVB" +
            "NLFuG9/2NKKRK0ORipRaa3HyVqYNA8E2fnNu2JW2tpTHPmtKEjxiDSW/xsBHbIjUoxIn6lXEMqa6nhBcS/1GRVyaMLfMWUsj56xICLVFUKnYkQloREfCLpes" +
            "2TDGZ8CYXSbaEnjhwp9faQcQwJod+hf9wht2vTDmhJ5b+CzIEdknJueCSmYa8BWprbcSlgxsjeRZ+68LHYcUKlIylohCJ3iSq0hPpOpMXdqJw+JV9ng1eITS" +
            "aUZpNjePBE86kz88AkR7enwCTVE2bKQCzvkNXuNj+Vq3HPTO1OCAiLnZ70qEDqcJOyNViq9LKhoCnhMT0zBmdN290mogYwqjUadcsNCKE0mIdUFPIb9mzLu8" +
            "xad8xnOO+ZKnvM9D92amo8TnIXv8j3yIL7f0TRsCPuI5/4S3KTnn/62X8ke84XQG9a/ZeCWpfdiV5co25AhDFUtXqATa4YmYqSyip3A4WBDYoKw4pecH/Ca9" +
            "fkktsfrE9DaixuzxTRL+VB8ZrbShYg6M2deIxPAFASkeiKJMzXPkVhFXJvEaF/ev8cWn59LGHI+ShUTqIpsdnfTkxGyxsE8kQrQXn06dya9Td7UPEF0KVtt0" +
            "xYFKKK5yITa+CSNyFoimlAScM2PGjDMWdExYSY7PkJLO/u5PXc/8JcvQ1GEI4Ic8ZHMsh3qr4ZyJbahP6DhmR2MLaxRsyQ4nHJIy5ZwLJmyTENq72zg/DqUh" +
            "/lXflXT4iOQaiYqHr55UeIzZGDTFp1Ol07G00hPSi6+gWktLw9C1BprZtjW22IgFc84Zc07FN/VTXsiu8/kRus4TU4Zrk8Qq9SQhoaWiJyVnSSm1urrsgITM" +
            "dhWFXODLgBE1FbAmZkAjnqrusKKipEA55JwD+Tbf4Cd8zDMWPOE+7/MGE1PL4SZ/xL/kI/ZEUUJyzvT3eCgg/DtC+SN917DiIRUhnSKisYjUVjoi1o3bqC8b" +
            "W312hpoK7UvasEAIRLSltCtnwy95xikLYoRXWWkunQbixKeQjNdZ8CFnePTaWp9WzYx9ElMVnAAYykZDOlJRSgIUn1I9kMqMh70OpTetJ2RAxJTzq/Sa9EZJ" +
            "gjkVIStaAmk1kdCyYp3JnAG+w6iZURzLU3RmQRJrhfbVsTZ8GXJV6tSwkSFbjIg5x53hOcesCTkjomFMYGHZ7kW07vmbqwYbqPlv+VT55/pmpxljTikpqOiZ" +
            "cpNejimIuMX0uqK0IGTETabXCdQWTx1iz9NI3PssEk9b8UhoaMUDMnwJyfFlTC1r404PQWvJ8LQVTP8VxxEym3BPi6+OOOpiFBs6PHakJ9dvccJj0WvwuKPK" +
            "n1PTUosxBIxVuuYM4QGR+JKwkUwzCXWL0DVREpMwl4Jd3qanE5GanJUIHkd2nXSXXY+Sczkh5B3exOeMQ071GaeSsU1MRUtORM3XZMTEBIS8JlOpEb7mc/4Z" +
            "D8wpFdPR0mkuSyIJESorDzUvjfgysOywh08v7vFw2PmKilrQNSty5uSy4Ak/44Sat3iFxmEZpRPrOOYRgsc5K106/w4b5qjs8pBQM1tDe9TE4tOJR8uIkkBc" +
            "drwTlU4LCfG1k0SEioFddj1BOhYklpnuxOX3XDvAkJaWkEiGbm0tzsIgBIiKqIi2EtJLa0YUl3VIpJXebm6ZUah8POnJiCWWVCZsMeMm/3/a/ixW1zQ9z8Ou" +
            "+5u/f1zzWnveu/ausau62a1mi5RIUbIsUbLgSIgQy0lsxAhyGMAIcpAjB8lBzoLAgI5iAxYsxQNCy5IhiaamSCIpkc3urp5YXdOuPQ9rXusfv/l7cvC+e4ui" +
            "mhJbQx1VgV3s3mv93/+97/Pc93W9zX2dE/IGAc848xvogHuMecKCQs3f+dlfXvA3f+ce4N/h3yt3nkW+rd9R+6p1y0oZG5zTsGSPTQrGzAmIiBlhno8gUmpa" +
            "MtYOku5T22M5kwrmZgmtIoyBOlp6awg0pKB2wCPJ92Ur/5FPiWhILJBREOiVVM9F4xrmLIjtkAv+MM/5nJQDCv/AdL7N2vhIbQMkVByyZMQmKRe8tMrDXC8J" +
            "achZkxGyICDzMbyenJCOAZdqbZeSM8TQ/19FaJ/pgjE/z9f4De7zgJc85xvsc0ZGwg4jOj7hijegBLS+0/QXiKlxMnC3U27l2sI9vYH7WaVUHjv8qodcv44B" +
            "BD63JUyVNax8gaTimPve43iFxjpeAcZDjCXbXOGHZN6c6yLqMzo27YBE5selI9akjFhTWUfkLGje4uZ+S2OHLSHya8nGZwhiFuDbD+7hC2kZck5IxKm2zQHi" +
            "a08ccQe/0FqNMM+R6H2oxW3qB9RUrmlm8uPggIDj1/06UREx5ToZBSFbbLHLKRe0jHynw1hj9H3/4r+1b8DvfADgF/qPH1m/pRjYpLAGY0LPml0y1qTMGLHF" +
            "wtPxt9ij4JTaRxxCT36MfAWhkv+A0AIosVCJamSbaphT+iJ1T4wLB3cWSX5S0fkoV09ngRxSO/Y9ITBNbcYFa87ZoOG3+UP8Uf4mn9Iw8v3U1l96IxotPT3B" +
            "mDGjYZdNPueUggE1t+ycS4wxM2IZJZAzIWXGmoBSMSNiloRyRvPAakpCTZGdYnbGkhV39Od4wT/mUx4S8xZnDGxbDSsOfcDO6JkrscgCDXz3ovfBixUbBNap" +
            "JmDogIvWkrNSbzFuxGhequfwvG5+HssRlVutzDW0FjziBUt6W3OXTcrXh6aQ3u9d7vE5nae1LliYy2ReZ4POXmVxZtYx0oqWiQd5Sbk507FZI5TR0srMzX0q" +
            "p1O1mFitQp/XaT3dDv+wdmQM1VhHo9K7ehYEDF9TxHtfb+zouSBlxKUPARZgMQkrC71Vbs+LMdbUxIgRe54u2zFhzRktJTEZsQ2YMadFdfL0Noe/+wG4JHpK" +
            "VSVrKr16xpZq2WKHbWJ6TrlkQETIHjepucMlO1zwhJYcI1BEYS73kVgkR0hLrVVJ6BdfqUUqaagtwEjkdsEVIYEcbN2ZPM5IcQepSqHbq9vKqzJaAusYMafg" +
            "iDEpDxjwVc74ezzlDd8QMAKf43GpJjf4e86anFs0HFJSUZKzIGRMRMcmKwK/vrrzeivpwrcLjoErPKFEVAQCWcc2Cx/3+thWeoP/mN/gQ246wrYiEn6dJVt+" +
            "OiQyF5J+rc0I/IMxoqdVTkhirWQRHYUqWnIKHjFirNTwrLTe8B/gloKE0Ae7W2qe6JySBWu2+YCGym/mI1vT0ail4gYbXJJjzFiwJmWXN3xlpfXG9kByBw41" +
            "wkI6sMqRVRWTWC+sAg08Q3DgDW4bNPQc4MBW1eus5wII6dknZOljERFwqdBySgs0RL4E05DS0fiflEv21wCqLSKR8x4MuM0EOPRlyEtGbHLBEmMTceKzZiIh" +
            "4yrP3bxx3b9I+NP81//sA3CF86fdqkpP7R3mXsvg1hKb7DJlRkPKHp8w5C3e84GoB5RsM6dnSEFLqsQ6Gss0IuSMyB+SOr/XQ+5kWyi0mNhiGuEnwFcZc0Qn" +
            "Z18J/cXIKNyqTRPEyk9ZAnIGzFVwohtW8jE7/CIl/4jPuUPquW6lF0s4Os+aNcf07DDlyP+xM4fGUGkdAamG1MwIOGDChZ/r91RssmTFDmJFSCR5a8vKBohI" +
            "OS0FD+1SgZ1ynR2O2SRkTEhJSkZOxyWyHRIigbGmZEzA2hc6z317ai1Z4oVTbjJ0zF8j4Sq39ZZtMFTjDgJqLfLHIiNgU7nNQGuWFHRs8we57aHqvf9YxyyJ" +
            "eUTJFie0rChp2dYWO3aFkoZekXVEllHjdjVmHSN6NqmYg5liDJPRyGHme5N6WgqTtoGll3rnVJ7VlFuJaUjujzZjRRR+WtcxfF2cDD21tfSbBvkDV0vo/s46" +
            "KsXIRKTbDNnmJh0vOOKInDEj7jOnJWHoITQhI1ILGVhFRCtdxkdb/Ae/+w3wDj98ofN+qydkjxObM/DQuksmDOyEpc6ZMGGTgCkH3j5yxDYVtQ+xObtAIVdG" +
            "TwlpFRtKfX28w5gxJDX5LcOrhdUBd5gq4ITKl6hd/bG3Qm4j2Fqg4HVV35jSWq0LYm1ap98g40/R8o/5EbeY+hN66T5CFtJS8Jxa+7zHjMcscVs5bCBHNxY9" +
            "G461wBSxsDkTTG6Bdk7JO8AQ8xLU1FYMfQDNeWRWjHihF/wCI2/BTF+PUl2m6VJLjM4H0RJ6XxFt/G3DZdedGDamMSnH2MV0n8d8zHd1hW3e4IrGZHSq/JcU" +
            "JAQkCmn4GmvOGHGdLcY+bdmyplcOfJM1P8NjdrnPe7zBdynYZMhISye2sJiQkUToB97uhlITYAzc4c+39Bz/1cHLDCRF9BR05qgXsRpSImv8oqvzf/Ir7PGQ" +
            "Z2QkFAyJqckx/zaO/ZtiYrUCUnrLqFQjWhMhtSVq1TLmJe/yHlsYE0Y8p2abmEtiJtwEOv+1fELHlE91Zi2R6pfR2f8TfvcD8Cf462fNE71Z2TNLvQS0IeEx" +
            "Q/bY4wkVl2z4mmMKLGjZpeMpHR2Fv/YsfSvJBaNCAuv9lSagk+ENYJL5/aGlcrmOkg0uGLL08LvWXakUkTlCsnJfcEkoiBlQccTKzkgZ2LH+Dn+SP0vCr/IZ" +
            "W9wlJvNB6sJbD0vd5GuM+YSG3gN811pb8GrphFFjjNmn93Lt0jIJmDHlOseE1IgFYxfmlbuWDjDWjIlpGHOD2KdlQp5TUpN7itDIp+U7Zw0AbwZzkJeIy9ey" +
            "0t56ITf3GXOFExoOOeZjcra5yhWucY0xUzrEmtSDsVy/6m1wOlAaejLvYVky4Ev8dU74Gt9EHPJ1el56R/AaEftNco+RkXlaX0NrrWO0ySHYKx89b4hZIE/6" +
            "D8j8SDxlzoCKFftW+waGWUAoMaUk4iG598E0NvR/19OAZcKbMBcW4KZ3UBNY4wcuDT0Np0Qeq9JiJKR2SaCOjpg9Dnwwo3W9BNVmnjbevJgWP/t6COofgP8e" +
            "8Z+uugfhv7ti9VqGFrLBmI6MA2WsOeE9Os4JGZIwIyfgBS8YklDT0ZP711XnI1s9qVJrzDSgIXbNLZWWUFKQ4DYMmQU64gPtc8KWmwNY7mMRgWVqrcHJ8kQq" +
            "VyupSMkFS8QZARFn/E3+OP8+t/lHfMFvkRH5WPY5K9aE3LFvsKvPOWZGT+JDvzEdkvxk65whV7nicYxuN73FC17yUyS0JAaxIi+Fbf2fOmXJVAMuWHCbjFMi" +
            "ckTnCQu5F9QlFIycXpvWSzQyRKPa8HHwuaNlyCxiKSFlXOMxIQUNJTMuecGIERtc411u2DVvb4mFx2+JARkdAaUNlbOW+23M2Odtvsd1dn2b96f5NUoHrUW4" +
            "RWRKYym5FphJU3ensloJlQWM1ZCSqKKjwUweh1la73Iurw86biTRMfJZzoyYETUv+VmgZETtiztGSWomM9SzJCTyQN/K0wJDj8Vyb9YVFQtCfsgJu8CKY3vI" +
            "jD9gtS6pmZDaFR7JjUIKRmxSsKQBCx4FVSx/R3/1APyHQNm1PwpaU2MpEy4UMEQsqHye240nAw4RC//ROeeMS5d1RGS+hSVkGTWxhXrldmqpCa0Ghi4XSkVP" +
            "TKMS1LDSFTZIOWSTtUGJEZGCOmrFtIz9H9zxBGDBwLY5Ys0pOVOrtOBv8w5/iFt8n2/xkBMXqdDKYq7zPnfJ+CEPWfrOVO5bS73M3wfmrLjFmxbznFYDi+nU" +
            "csEzItwZeeHq4f4j8wrwNAUqy7Vmi3uvz7NQ8JKaMRsYiUdSdf7rAgS+rgmNGrfHMOc3SGhU8Mpo+Qa/QcqWx5vXLFnYjBc80hfsss+b7LBJamsESknIPbDL" +
            "VPiJkVgT0/AOP+Qz9gioqXmTEaekLEiJfTC5JZYbPJoCFkSECkiQxXLTtEi9n7M5/k/kJFb+FiMKUnIG1Fb48EKE5AQXX3CXLW7z67zpmn0qrCFQTmG9YhLV" +
            "NjCjpHNDAE39b9IdGUOW1qpjTYF47ulDay7IiXjJmV9eXlIRMiNhh20m9Hyhzpq1fXjSfv7PH4HA4LN2ZaNSLYU5RcYFQ1pghyG1P+vOKHwiLyBgRuepPo7p" +
            "FXuJTeby/hYooqFTa6/qzi7u2stVoIeAUWmDIeImP/BmqJAA2UBrekvVs8WMyodxe98WaNik5pSII0LllJzy6zzhD/PzfIlnPOCQmphOB3yJIS/tQ15S+MNJ" +
            "6UN7rWJ6fxW7ZMxVrrMgkuhVAwFznrDJdS6ATMYMaMkEMhEgb1UrWJGyz4qeioINGioaJv4qF1AyQdQUHt4VeY5OxJAlCStqmbnUVPXaZLPmCpt07LLHBQUJ" +
            "KyrOmFPwlGM9so/Y5ArXucPIKyA6UOe5mqcYQ98IPmPMbT5mSMiKCwLe5NC3BJyQPHN1fAoGlqrALFLjj1Rrasfk92++gEqy1CepjJiVhm58YZIjcI9YMqCi" +
            "p1LCghnXCdmn45yJi02qs5iOSgM2qH0SISKwACmzUBFmkquVBgTKWdMyp2JE4yJzam1KqxVrUibkWjG3l8Q6sCWnuqPHViB1Mz7HlyH/mQfgL/IFFw+Cs2C8" +
            "7E+0SUPJmQ0ZyNkBDnjCGTM2SDny1YwxJRVjRt4V0HgQbUdIidHoVaHdhbhqMhJqeobmlv2hxVoxo+JLRPTc5iMumBC42rxqGjNV/sXurswDCjUWet3dLnN6" +
            "1pxxlQ1KlnzGS+7xNnf5stU0cm74+3zIM5XEjFgw9OX80CJaejmO/RnGVd5izZLWoFOAaHlGzNcRBbkv8jUeG2AKbUjhtpXqaRkx4JKKjJyWpxRUTEl9hjJ2" +
            "oTRcKsflWluPyB1Re8VsTWw1OS0VSw2p2eQtnrLLhGvMaSiZK2FCScWac53acx6ywS5XuMUuFRsWEaihJfHZLQFzhqx5h/uexH1Jy9t8nzMS72iXn8MXhLQK" +
            "yCxWQU9Ma5FC74J0gwA3FM1JaehlDOiJGFBYTkhrjUyJ1Ri1eovNyPWSCbfo2GQPY0ANzAnk8sSi44JWtdXUDAhpLKI0R4Zu1VnkK58xQ9bMCa0mZK6OfW2w" +
            "yzEQMaLmEcZNOltzTsoFaxqk/mX/IuDP8dd/9wPw1/njzI/7Z3ZnTmYTlSxI6XmBeAexyX0anvEGW6y58Gf+giFT3zLt/anYhRYaP8Zy9QkXaDMizNbKaJVY" +
            "pA7UWa6KmDtMWXONbU7IKcAaRaxe1+JmSIF1dKyQtX70F7PBNS5ZckzNbYZckjLnUx4Qs03GkDkX1Fz6qkRPwACzVqmbWDg5NkNKCibc4T3u64LMXlHY3HfW" +
            "LeZU1HRsUmD+jhS4cIZlvPBz/TfIPMMsoeGIJT3b/gjZ4a7vIw89hMqQKzq6o4dLW/ZWOJ4DgReTp7zDETlQMCGhoXhNKF3QcKSFVVxywkO+wwa73OWAkI4J" +
            "Y4yaygNpHWbq676x0XHGNbaYk1lBropQEZFdyiwhYsH41aEIx/AImRKzsoRSrSXqLfHtv1CuBlVTk/v+rYh94yvwPYaOm2zSkHPAx0zYZUlGTUBktS/eBB6O" +
            "M/D7qIKEikCx1UTUcnDhjl2MS7dNsZH22aLhmI6aK7idgsv63BbAOWDSJ+G5/Y6P/+sH4O/zF3g5n3/S/XzDnC0KV2VQYoGecMCYkI4LNvgSLUNmrIiZssGA" +
            "ke9zuZegmVeduoCTsP7VSxkI5XqfxshWSIUierbY8wClGzxiQY4IrKfTQC6iVnqmmlcqKDZXBonZI6FmjnDn4dqFKzjnqSIf6HC7hd46AkW05igNkQJ15gJ0" +
            "BXNG3ObLPOGCmFCvWrUvMd6mZkFLATxhzBDRkdJQEjFXSEzIkn3uMkdE5MTAjCUdY887bn1haIHD0AeYF1h7cJYfiLY+RhAr8ZfTFff4Dism5NaoI/EhhRvM" +
            "OeSChKVWVBTM6AgZ8okmGO/wx/yjNgRvtxEZOQ8oyEk55x4b3l1TEdPTUsrF01oGdPTWyNHnEr/NdXHjyBIaGxA5BoP/uospyRRa4NM/phElNaES9jm1QLcs" +
            "U0nBFT6j9DD3FHPbB7l9UUpFpJk54VJMAwqp/W8kBF+W3WJASMmQjC3eoOeElm3GnLKmkBFaxpypvzuGXfD9m43gx90B/jC/2fHt8H+ncMYzMgbqzJHaAkbs" +
            "ssEhczre5ZwXXpiWMvDAI8cpiwlMfnHf0bFmbCsCZ+2SW2REmELL5SzyuY6Z8xW2aVnzkikD5gxxbElHsWmRBg6/S+1ynrYko7OEmpQhe46hTMsmYxpqzshd" +
            "58uZpAg9NcHdbeSI/Rb7m0jFkpwr/BybPKM34SAkLUeccJcbdqxTXC7+GjEXXJD7qLKjSFR0DLiG7BGxEpaMOWNOzZChn2NE3nYf+Nd94Fd2OF4ZsYeCOcpa" +
            "T2R433CvIXf5lBuMObWACRkFE6Y6YI/HPPVTl46aGTVLOob8Wb7OjJUXzla+Up+wtiXHrPQKUDlmTqrMGiom/osrUW8dsFbitYMBIDZoWTFGXHjg+hwIGWrJ" +
            "ijEpLSmVUtujpbKAEgjkRK+HSu22oOCCTSYcsk3vUSkdLWvm7gPpWseMPPCmwszFyY3YQjW0vnk8BToSIqbc4JCaEbeY0HHpQ9AzMq6ztFNy6rV9fMT5j38A" +
            "/q8M4Ae6bLfX3GbMwA7VUmpuW9rigJuc03HKPTa4oKNlh3veIPvSM2BaYioicgpiMmvl0v0TdRgtidwSRcqtIiZSyUoj3iagYkXIFtd5pJEFrAj8vESvPU/G" +
            "0OEVvX/X5T5TbdPYET0XqjG2aZh7k9jSozncnaJn7LEqnXdSpgo5sTm5dviAbT6lJPBhjUg19wm4bRWVjRyQ0FoSvZIiOTJdzpwJMRcMWHmUbkLHMyoC9thg" +
            "ycDjXbvXnqvE06vXHhTeUzH32KqETkblpRJQ24qv6jPWBMosJ2Pi2ZwNu8QMecSYBaUvngds8Wf4k34L0XnIiMtprS1ig4I1mwwpWPjZeqzQP6jODRyoZ+ll" +
            "th5PaZkSVkREXPo/ReWD2W7P4b6QQlIG1LQeX+YyYilzW+kDbdHRMmOPq5xSsM3KkOTwW+7dE3vpdsDIlrJXZVAlFvhQScymd+ocscLUs80WH9ETss2AQ2ek" +
            "o1dHwwHPWDJUedR/Xv3Tj/w/+wBACE/bl7aztNKmekTJDo0NaS1gyq4GhBzxNls8IeEr7LPBCTkhCS+9BcU8vqL2f5zitY0xYkhORMQmRk5Lr9YuOeYmB7jo" +
            "RcyQL3HBTLfZ9c3gjpKaiIqCczpK6wkU+WiFm9Yn7JHwjIoFLRV7TJkTMPAF8MDcoDGmYmAbJCz9v1ey4IKQbT7g6zzhmIbMG+yH9plW/BTv6JGVaoktoeaS" +
            "tYlYzk7SEZMyoOeUjCFLJUQWgAJO6Wi5zuiVcZc1IakZsVrWBOY+nJGcb7KgREAs875FV8135oU93uYl7xMxJGDlAsuWEDLUNbZ4wiMGrCnpiHmfn+XyNR7A" +
            "/O/FecQizjkhZuJDZwHmDoeWEBNRkioks4ZY2Cu1aWONXEl/wtJ/HUU21AkxAUvP5+7IaRgxEhZbwMAi9V72/QNyrhHSWKeIhms85JgD7hFaJYcAGBB5JXhg" +
            "AwKWPnQS+TljSkhJwLu8wZKapWJb89wyucWoMWCbNS8JmBCxpiZlYZ/T00v305evJLD/3ANwwSbhefNp/0FpR8rY4pSl55It2GaXIQWF/ybZYJcbHPBlCh5z" +
            "xC5HuFFWaG5WnVGrNed6atjjDhnizItvVhQYM8F1vsoGxpoFGTU3eYs1xwRA7g8tKTlbtEQ8xeROgLWvZmT0MkbEGC+59MroTXJfMJxw6dOhAR01Q2FDYpYY" +
            "x6ypGHKHn+FtvuAFA4/szVjzCYe8ydc5dwspCoYO0kINlkkeQdVQEXLGV0g5IWdARcaSOQ0ZV70R0nWo3MeptFYQEXi1T0nBwmOFXfa1J6GjIXShZUvU8A1+" +
            "hcKmyCplnq8kUjJgQI5x6HvD2/wiu7zwI2NoqF5DdIPXpJ1tQga0LN2NwwvuKnfwtBUhO9aoMVEhq7UFLAi8VTOxUI66mfjkrnHBlIwrZASUtKxp5QLOFQXG" +
            "l7hGhlEgajbZ45JTGsWMcJ74Hbe+45C52wALK5wzyAo/yhV7XGeHdzGe8FwntkfELisWBOywwwYpp4S0lORMrKBwEMUf/O+X/xX/Lf/dj3sA/n/8Qb5VXv2w" +
            "/XMENTFbmtH4acFMQ8YMWHJJScaYgAu+ylVCKlqecm45vVYYoWoiEzWBVWQ+TwIZKaeeFT+gV0LEAbtM2EDU9H6qNODfZcHylQeExoeZV3xPM3tlHnEaiNYc" +
            "8E8Eym2bIU+49BvTmAE5KdtkLORkQW6qPlBlFWes1RJzjff0FTb4lCN6UnJzzOhjjti2r1Br4SmnKQ0rv+1+tZIfkjL3hq4t1g6WpZSEIzrWbPltZuePFu7d" +
            "kFhmtUJP1QlofAAk87INEZGw8t+/iUU0LG1b7/MRU9aSuXdfRktEbaUG5Nyg5YIBEX+UN3nBJWsv7havlpGGafD6BC+DBS9p3djB35Dw3SlxytRE6vaulurS" +
            "Ag1fOc+0yYLeQtXUpFZpjdFy6kkipc+6RkiQsGN7usWUkF6thYoJ+RlWrAms0aX3S6xJfLapo7elWsYsyFw5XmauHVjT8xYbwIQBzxWzzxt8Sk3ONTY45unr" +
            "oha2y4TAQnUl3/1Lr/VLP+YItOCA8FvdnM0LHfkfQceAkhccsc8uDwk44RoP7ZKMgJWgYkhsp4jMOn8+c+RKKSYiJaXiN/iIP8AH3GHk1zudR2AIY4VRkxIx" +
            "JWfM/muOsNEw5ynf4UMecEW7JsxvNt0E3zxjeKghCdcZcsaKlpg1GQsbsMdQa1qPDSw4Y86aNaHtco+f1luc8wkXFpDKEQo6PueSK/wc4iUFnfUEGnjnefKa" +
            "VdBTeY5+aUP2WbHBmYwhPS9Y0XCFhAZ5C07LkNa/o0J/Ne1fMc98Gl6eflMSeZDhWgUBIwre5RM9sauE8g+OxSrpyS2iUs5VEjqu8Ie4ZObTTr23SroweQUm" +
            "numSMRNbsM8FL/yHv5eZ+b5HQUxhoQr3SFimgX9IXRK2s1i99USKrBOe5peytuf8pt7jq7zBVfdh1ivmc+hvYzVLasYY19mjp1Prp10hPTM+4SN+aPeQajKG" +
            "qn1yoCSTS/muGCCfZh3R0XODmOcYY0aIMy4cr8ogZcIxHaGqMz7lFR7xxz0AH/IB7ac86bZbm2iTYwtY2EIt163QFa6xxZozvkrGjEN+m4iCAYc84SVDf1Jr" +
            "/byjJ3NpGLkz3G/z29zkS3zAm+x4M2PgZ+Aha+bMidhw3xH+o3/JUx7wiOc85IQDNkjVGCyZ8uqHHliCyXwbKmOTERec0NDiRKIrcn87cA1aM5Gzzz5f4i6y" +
            "BzqjdPMiyxjo1L7QJe/bzxNxIodRz/1GI/Uqosp/T/cEjGiIuA7MmXohxYITlhij17G4V/3d2M9ZaiJ1Fnp6XceQ2oTplQe3ITOpoLLMcY9VE/HH+BvKbEu1" +
            "peSkuP5WSY8ZDEEX/BHEhRfKDbyxy8WWc3XEJDxixV0GRAw4psXkfg+tIKOyltQHISJCElolTJiRKHH7aS9pSmmt9mNqIyeiIue5/W2+oyt6my9zj23/ne5m" +
            "haiwihVrm3CbfTkxVE/KkmNe8JzPeMgp+7Q+O3qqjg0aCnfroGRFw3c5ZZ+GUzouvMnzlMiuaIfGm+PcPHJqnZ5SE6n+LH4cvSbC/ZgH4J/wU7THfDv4as8p" +
            "I/b0uYX+ffGAPcZMaDmlIuUFS57Ll0Ws5wyzSLxG1Lo7vYgozJSwyU2e8JAFD9jlOle4xQZj/55pOOeCNbknrC1YcMlLnvCCYwrOWXPAXdcD9dDUiIQxczMS" +
            "WjOMXpk/VU8YcsmStUd0GHNW1ESkJIzY5qpn+TzlEBhQWIDRcMyCJxrwR/mqzu1UKwom9PQevV37VH3HmNpnekJKYq5Rejlbj5hzyZwxY1oPJAx9Jaalx+Tq" +
            "kIECn9hPfCQsspjEJ+0jAusJ6JSTMKOjtz3+hP6OQnaIfHHcQSsduf+SFX+cPZ6w8EklPKK3s4QKs16xHvOZJezL4WuOKFWwBQR+LOqUqFDTY5YSUivzKaje" +
            "lR4FwmQURBSkJDQ4itBQ98w4YsYLPuEaN7jODtsMSIiBOZesNLGWipmJnpJTXvCAQ045YkXBdXbpHQxRIQmpR/AaFR1zLqg4oyKhBM6ZsOLQVkRMGfGSUxoa" +
            "hkSE5PRckFOYvjW9LF4DsX7MAwDP2Wy7Xw3/ozY/Yp/Wc9/WfK5rFFxhkyNe8pgtRfbI5yUho2LNpjoHwhPmwBWdOkpLaE2CPSKec0zDihnP+IyEMVcJgA1W" +
            "FByyz2ek9pJTVaxYWcOFzjin5yZX/X0iUmD+0aKzzK/5jZDcSgUkhCREjCg44wIjYJtrHNIzZJsdBrrLiJKnHDPzoI9QkZXMeETNG/wcV3nBsdxuw4hUkoIq" +
            "//hl5mBfjstwQcpV7dsLYr/zzvgR51TsMvG7TXw+1pU03KjTQWcXmHcjm0JriViTuSu7ejoLia1US0RmNefcsX9Pv0yj21aTylGVHFltzVp/jHscsaJF1L4N" +
            "1tH64aiIWPIdTrjJPqHG9Jyw8JO6yPexIkydOXXTkCVLNq0XhHQqbEJMb2uZBVSKKZ0blMhcV3lCqiv0XHBIwYJjPmaLhF0dsMHA5qyYU+uqPeeEM8455Zya" +
            "mgteMsO4zhUG8PqdCSurPSG0dRZmqzmTvAoPbjK1EzpSEpvKKQdDNiWOiFm7UuZav7m0Cd/8Fz0Ab3BG8GH30u4urWXChdyJ6yZXadjlGp9R8jnf4KpeONwc" +
            "U85Zs+V+1FqTkMitwpw0NbYWCEhtXwlPOLU5K1X0ZJzzGQOu8IwJNT33yVhyhJmbsL/kgjMirnLHxZY9RTilcuw0r2mLrQeJ1GofABMj5ZZpwAUVc+7wVTM2" +
            "5JZen+LYOZCw9t/sz/TEanb447zHivvMfbA3IyY0MfJok01EpA75ja5xlxd8YC0Fpc/Rx5yzxtgj9wnGgP51tTvyU/+AimP/b7SIISUxrV8gNqwUgmoLMQKT" +
            "v3mcc41f5O9ayzY9Eb0NOFXEmpI/zU2esnAeTRMDVqCOhJwzTCGbfIv7xNojI2DME44598zsyqf/RcKSlJBABbVF9F62URKQsySVmVwe1joNLJAhChtSK7Re" +
            "UzKe89TtY9kjJOaMH7Ftm35Y3NtzakpmrKjoKag44pKe61xjiNRbRMWaLQZ2hjMQ9b7in3LBiAErAoxb3LVNPqFhxIDO5vQUjLhgzRZv6ZssLFX/PPxhygW/" +
            "+6/wd/7DIe/SrPm54N3WrnCTh8zJmLJHi9hlxUM6at4l4tR7wxeYNjXBQfLcU+m4xc6p3qhXa6kPDktiRiHz362uaxUwYEnIOS0z1Z7lecKFjmi5wy1GJN7V" +
            "VZoLHvzTX1eNKVDox4KulJ/6+ENMT8FCl5Yx5qE+5wFPmDP3742AmAFPuc+KPX1Df4QdnTHHmDAkImbAGTERM526F69dslDvr/AQcpUN8NC/ENOULzhkQcU3" +
            "GBOSegC8c1c6/FVDT0rmNySJJXSqGahVR0wkgFiB60Z7tmpoRimj0DXe4wlfsGZNrzMdccQuv8imHvtDWvMKRauOkIhzSRkjjvknnLHLBwwZMuL73KdkhynR" +
            "6xZGR02kTClQ0ClRDar9T7b1ldSaShGVZIlKEnoPzHLVmkQRAZU/imVsMqBkLVOsWueO0iz3ris1Z8mcJcZtrpJYKoEk05RdCu/EdHGNmt4ytaxVUxKzz23u" +
            "0fJdCq5wj3Oe8JQxMZeasEXDfVoImn+gv2ztX/GRnN/jDfCIknadfjP4swFnbDIgZswWpUEouMMWT7nkmFscADPWOGYCyogIyehJWJOQMvcyeye1dN/cWxZT" +
            "c2rHoI5dIjaYsM+CJRU9Q2LGqlnZkgudIO6xT8cFQwaejdnTkNjAbWYVE5n3i1mqlBk1sSWUoBEpDTFHnPIhZ7rGmILeKzUjBhaAnvOI63yDt1jwRC0XHvJU" +
            "sKR1GRqZZ010lsqxnmuF5FbTEikm1g7v275iUpY8pKHkgCmRR5I4XUbjKRkhIUNzE/LAbwlqS6kVE0pEdHITp5KEWGa9RwZG5LR2xjZ/nid8xBkzGvb4Otcp" +
            "9dy7uDqMWviLupvcR8QUfMhLInY4ACacckzLlo1fBd7oPSEpISRmpYbMQiJVFrFQQs6EhZU0OC6DLFFFQEZjnW8GOxfxlloLOdLM36Cus0cAnDKjtYqAXQvV" +
            "03HBkjkLUq6xh8z1LZx83R1+AmLrSFgT+GrNmLUt1DHiGtvc5AvmDNhjg0s2uEPBghGhQg6tIcBa/eqwfOFH8r/nA+AnwN/plvEoIOJNLtjjksJ37G9xwHOM" +
            "z/gD7LMiYEpOwhQjc0+nr7pUmCf7lKTOkUWJSEi5Sso5p2QcsMsGOTBnwZKejOu0wH21XBBwi2tsUCPWvk6SqTKzRmaleiD2qBCQzBZKMBrlpKwoCNkko7cj" +
            "LuhsxS2us1BJa1AhQi54zm3ucsp9zpnTUHlLWE/ikeCRf/u47+KIil61x3i7cmPEEY+0wXWmfMoxF3RMeUzPLkZDRYSRkFFQExCaC463hKyIXh+MMlY+kWM0" +
            "JKSudM6AwHq5q2lLRcmQO7xJR0hNivFcpT/79xQmern/xSUZ+ALmd/mcgD3e97X1TzmisRGh2ye8drlAy8DmrG3K1AunnHktoLLWY9wbixQoZEFipRrhr9CZ" +
            "v3hPyAh5zoqUM65ynYDCw7sGCixkk8oWdFpyxoADthiYA6mZ9yJ3HuSSqLU1tXqGvuuW+/5CyBYJz+iZco+cS0Y6taeEXlS7oLZQy/PuW+vXSPR/wQOwZkz/" +
            "af+see+wH3GNIcd2SsGEE1KWvMEnLJmRc8A50LHFTe6yZsWpByzhe6//lA0TaGkbtJhlqtggI2DOhJ/xZsHnLFmTAjO22KHjXXpOGHCVgU+FRF4UXQGtYjO5" +
            "zrHRM6Zm7cdmHROWNBZoyIqWgIwJHWfMWHPGm1yjpubcz1DmXCPnRyx83aZgiXlziWsNvPrg574xJf/R7zAv83CKojmXPCRjixPOcHmhkpINhl5G11D5qVBN" +
            "RerJFy6UkYAij+lt6ehtDGq8nBQzdT7iG5EhAo6pEUN6xJK5B0qV5hZakSEXICy9Q/EpP+CCbd7hKmuGnPCQgshztuUdXqH7QrE5DTGwdIs0YQP/Jec64yVj" +
            "z/we+Rpm4MbC1qhloKWNfAbrkm2+xi5b1MzpSBkqYKHIhgS6Zol9yFr7bDF9fYSOvRnSucJKQosUYFxhjw2eUerCKbnZ5IALLggYM2HBY506pKVKRsRWkNAG" +
            "/ef2hf3THuTv/QC8ywuiw/rb/Xtzm3OTlU7ZcB0pg0RXuMIDSs54m+csydhnh30GHBHTE3NJ4dYq/owce+tTScRatUWKqBgS8gZ7zDCOOfRWlFfp74yQczaZ" +
            "eL12yYAhtYtVW0OCqbcQKSJj5XlwAQ2hBaDcewjHWpoRevvLGUtqRMEdWjXW0lEQ2FAzLqlYU1FQ+2GbeFVXlL9ZlK+PL1Bb4I8YLiXZWUxIpM7Lq42Oc4yK" +
            "GSOm5FxlDN58HNCT+ntP581endtSW0yttWVyFuTYVxVN8mX6xD8GJWvHXiOhp5XTyeFtCBXG2lOEREvKjG/zmDH73CUjoOdjLinZ9A92TuVJFa8scSOPbHRR" +
            "506RBZif/89JGGjhRqVkcmiAFRBJNFramhEtue2SsqmbTDFOOOOSFSkRhzS6YRn7XOEJsMOIiN5P0njNBBe1CVRZrdvsc5UdbfCcASOeM+IKd/g2LTHXmeqR" +
            "Qx9rk8QSbbLmjJCmt9+cnCf8Nz/mAQj/2X/8B7xB35P2fyqIxQEbHHKdmICYGVtsaOFDp1eZUbLNHu9xm102EV/Q0bIk85JUgI7cYndeJKOX+9CMaPRT3rp7" +
            "yKVfTyTeYzUmIOLZ67ZxSeO3muYHkdAiubxpQE/gTPMKFCggQOqRElq1foEVeLlnQamS2DN7OlIiXXDBGSUzSj9Vd6JWeWYP9IzYJmOkgeXkDJUxJnPfxR4m" +
            "7t4KnTqm3OYWHUtbMeeEhRYsPTxmQE5Hr8hXPF/tToRkr61fGc6iI1Ap90Eu/B0pVejP6Il/NAtvEXMY896QS0JmGD1GzBG/wWf0HPCHeZOAEd/lh5z77KS7" +
            "jjvxn+RgLiMPJq8xMxkZqdYSKSkrajJVvkoasaaxjkKdXxQOFRAwpKAnIeVA12hZseTEs5ozetZ0GgNjFhxrEzmXmvtCkNty9IJWsVxLYcIub3BV15gQcEHA" +
            "G9xli29zxIg/zJ5mnLCgoLUxd5XzgDW92gX/efXZz/M//MvfALBgTPMbuq8vL/uX2iLnlDPLMMFzTbjCVe7zgDfZ5gUFEybkQMBVNvgmsfsm88aYyPeFXVfs" +
            "1cAPOsbEnNBzyAUdIStahsTMaRhynT12WWBu7u4lnxUJOUZFTKuWVqI3kFoCteaava0PSgypyMxNkjN/kFlpyQUrzripXTaYE/kNduUz5kbskVz4KJl7M6Uc" +
            "OBu73C2g8mq31goMWfjasRmwwQ7XeIdPecAFombNzI48vvWKIEYyOmsILEMCiKz3XxsZiTdBOshIpNAHztZ0RCSKLPSshJaWtfcrpN7Q3lqjiIiSFrNcaz7m" +
            "McYm2yxY0XLCA1bU7DEloiOjUmwtMZGV4DbtJiJMkToCxsysUEbPuc8OdVQkEo21BCRqmHrFXWhzBpSvB9dbbLLilIdcUJNxQUgGnLOrXVZsOVKpNeQEnjJe" +
            "+T9dqIE5uH2uGQ2bJHRsEfB9jIQxT3immn32KPiCU5bUBgNCavfWDtov+N6UvwL/8jcAnPAB7Sr8sn2tZoNdTZhR6kQBIza5poSSE5bsccuOOCKgVc0RKw75" +
            "Hk/8+S3xhwhHJ3DMHQe9c47ZGQf6gIhDXtJzzimXrLyYtaNnh5QVTyxi6FfxvR96ZtS0FhLJDTJ7VYTq6DSkZ+2OIYo8rKMlZGDu4zZgQKCQnjkzLr1txOFG" +
            "Cn/6HZD6YLaz5yZ+jRWQcIsh+2wydiNEc9LrARGR5cotINQGA2Vscp23uMdtSRUFleZW0lCy4pSZKvdOst4lphT6fGboD1QYMgKl/hs29V8b4WvddOdS8mbq" +
            "bUWrpXpCSiuIMVWYxpjWNEw45fu6z5wRWxhHQMMPuGDNkB0b0BF5jmvjT/lbrqSiQKFGdIjUGgrFHmk7IaPVnJihAltiJIKMmhoUsPAPY+MDzneUccJnuMjJ" +
            "iguK15fUCSNLeCIjV+ytzL0WHlMTsqZSrU6tTjjjCgENRxxxyOfMeZt9fo1zNvka9/iYb9Gbg/EWwJoXjjL3V/VXd+3vOEv8v+wNMMPoW/29/n+r/ClT28KU" +
            "kZFozRO7wR4bpDS84C1GnBAy4ztedPoFJ4zJeXVXLyktYknuGM3WyAhsRawR19ngQx5RsuSYOQt61mz7kstzRmx7lEfGyFa0EkMqF4OWi8S5q+rQxQKsICdn" +
            "beZnNiGJR2pl1Mg65ew5WTILljzknAHX2EHeGeAs5g2x03l6TG+P0TJgTM9VWoyCBZnnXpoyWyk1qcbIacjYYcKUCdtssKPvcsY5l240p4xTUiZcZcdfjx1c" +
            "KzSXf0qVm/keb06O4wW5/L0Y+OJRDsQEai3xDh2np+0IrBIENF5R+JLv6CWX7sG1lISER5ywJGdDU6e28jTwmJo1sX+jRCYFxNarplVF4njN6mmtlxEzIrCS" +
            "COfsWfmDU03DjhNbA2tu8AbiB5zRsKKmZk5Pw9ijHz9gn13OiNxP30Il5N4rKv/VmXLBGS0/4BkZITMW1J4QviRnxB4FTykJNDSIldtVHrqp/zL6+303/2dY" +
            "EP+CBwCGFPCd5ungnbZ/oZEngRktuZ6zyzWGXPCUU+VmfE5uopdoWbNiSOUMUDSEFEzoaC0UFqgmoVJkY+AqD/iMQxbMWFLiwrRr9hgR8JgdrjBWBdaSeKxi" +
            "7/P6eJWyQyX1JIycW9hCVXT0Zi7DyIBaFWtCc0s6s0ybFiqlouaSGQu7rjukTJlz6olBnXfxOo86hKyIidl27yMWjJDv37ZkrPzADhpi22SXiUoKpmxxlV2+" +
            "yUhzWzBnSWhDRrrklIF2bJsJ22xZqEauK9baUjLHTXZ/KrGygFiOugMQIAsoSZBaUtYMPHAm8XvnhhmQMOcHemAFI00Z2Yh3afiQJXNgwhYD9ZbSmDm8lxoy" +
            "xhRExFwqs4JKOYnNNGJCzwWQMNXCSg38sMO1ll20u1YHGljEkkilZZRs0vHcrwaXFKy5RJgh6GntU/00N5lZ7/tvIZ0lCqymVutRAE78dMEnjJG/5PcMmHLC" +
            "ioYd9jil4iohMzWENqHmAUYctA/4sP9xH/QffwSCd4mJ1+3X7CtmmSaMtVKtngGiYJdtznlORcpVHvPMcd5VkLGkZ5PYlxndN6hLaaYK1HuXYqqMbV3lOzxg" +
            "wQVzKmIvOF572EZDx1uccGpjP5foPB06fXVGt1AipaNSzSYxldVyRySR0ZvUqlNFRozUSq89izGRUmJgbTOONadnjz3v93IMg8jDrJzJHQbc45r3FCYMiRXJ" +
            "GBDRa8hQgYlcIRvEJEwljA1SWvYYUVApcwQ1LllpRWsNK+ZcckFNrIQAY0SmEGfdCmR+nOByOCkpjrdhFvqp2asVV6vaqWDp1blcEbGO+Rb3KQiYKuMWb1Py" +
            "XV5wScUuV9hRYw01qSKFquTrmDZwiFvFyhwDThEDCgo1Ltdql0qZUlCyIMeF4iIylRgpI2qWmHpEzju80Ie8ZMmCM9Z0bquv1gE4VTJkk8fkdM4Eo+53QBVK" +
            "/+U7w3y8saJAFNS8xfv8gAt2+SmucsozDu0YE9xgiyMeGZjaX2r/quwr/PLv9wH4Hu9RdkHe/ekohl1NmdNyi0tr2NCETXpesKTmuqS1TrVSQeERIBNiWhIi" +
            "ehvipgYS/ipcugW53uGYT5gxYw7scJ19pgwQK2Zeep2yzQtC1YplcqbeJQNJHT2xWuvV+te3zJF5jJyc0Bq1MmpryUjlcuyRe5kTkTMgcohzQcOaQoe8cGM8" +
            "X92MiZA3pUDEJm8zoSOi9x3e3NdyHBLAFClhRGQoJdGIEW6NVDJhl4aVEsWKFKimshUr1rZizQXHOuWQJQlDTG65h3ICWhfiFnKiv4qc3NxgMqKjF0LOttNS" +
            "CCJq6+glXugHPKQi1ogpb3BHD/V9zqnobYMDTbyeOmRA6M2T5i1va1o/ZC7VEEiqVWvNgC1iZnLSitJqRcS+zeZ+LjUi5BIIFLFmyg0e6FMWzJlhjDhghzEp" +
            "KxaU7szPPTvmgswij9hNALNEolDnyRZ43LED1LTc5Q8y4FOMW7xLzQ+5tIyURlhExA9YE6m9tP9H8MWa/9fv/w0AbzNB8+4XuYIVmhBZjrSUc38NiXjEOQ37" +
            "vGGnhDRyoYer7PkaR09gLiQbWqDaI0xzGlomhNrktzjjiAtCDrjBJhOGpLgD15wK6Mk599w2kbEkZczCbztbpNaDd6EmJCRnTaAlmVrM20SE9ApEGCLL5cxW" +
            "BQUVKCUjJdKaM0oWtJQYFUZoNYEK/0ba56ukXtwZeeVq4ihDbKj3KPiYkXKmhASkjIn8waVjl4QLlgSkDAm8Dq/QnEIrlhRccMoxDbGGmijxirjAjJRQkbfd" +
            "jKwi9v9+L2dD6ylpSA1GlJQKNOULPtMDKnKu23tskvEd3WelioRdXdGer6obsSVyRde111O5t16kAWtqpaRKrVdjOSERa2BEwMoib+91GJiUjpqcjDUtEZFQ" +
            "qE1O+aGOuWBFzD7XmbLFrr8lLimRD9mdMCQU1CYS9XQKqWnUE3rtocOuVAQMuMY9vsKPeEHMXe7xko/M2YY6TJvAI3Is7L8V/OdJecH9n+QBeMpf5PuL5p79" +
            "bGep9tnQUs/cIM5SrTig4Tkh4i3/zZ6Ra4sNtj1r2Jl+sUSlIuvUexlRTEtKqBc84CXmXsRMX0uJUoZMgZI5M+YMGPodcORRga5e2fm+mvtvy6z2NfKYXgUV" +
            "B7akUU6slEY9kHOVXTY1sktMASEbXNVN7uiWrukq+1zngD02GHthRkNJo8JvOTd5iwk1tUc3mk/QOwZxpdBfATtPLe49vSdRQkDhfYtLenJiC5j4qGCtkoLC" +
            "r+HOeMpLTnXpFXk5MUM6KkEMFvilX4fTjEoBy1cEBEIqBQqp+YIf8UINO3yJ92n4XD/UEQvMpuxyQO5D2dAylNutvLII19Zrog6pZ6XMLeI8cTPx4oqEEmmE" +
            "qaImIyVnycoS5a+3NigjJNYPdJ8LAva4wQFjEgYYQzIGjBBLat8mzujkpv/u5w+m0A+lE0Im/mc6YZdd/gBX+SFzdrjHDp+z4oReMS3YJp9RWEAPf/lv/sqX" +
            "+e/5vf76sXeDBT/Nf9DHv9z/J2wuWZAzIzBUE+mSmID3ecAFp5xzi7nN5LKNB7xDz4qO57bwh4yATrJYvROg2lALVjzyoYcdlyL0/iZXG5kQM+eSM1paW2mT" +
            "mJaGgTlhUUijCKwgIKexUp0CX325IGDAgnNSIlqloJ6aG9qwISsOkN4mJ6BB3PS0oYq1b/ougM5OyXTKQmesqFmzZEXIwjsRHOm+w1gxZkRFQkCtlMgCSiIK" +
            "YqZALWF0linHCLlHxOcsWWhkHSG5GhYUNPSUXDJiQMqcE0s0tF2mDNhjxIjYejV0ZASqLKSh8yDCjpjGtQLkNOOtPuO+HTLgS0xY8Q85prWVxIA9dpiQ+W1H" +
            "aYlSehoL1ZETsCC3RlBSyyxQzoBGrfUUbCDOCBm8pkvUaq0hllgSUligKYWhxM9uKjp7zkMt2GafHU9HilmCGQl72rEVpzrmKWKXawoQnUL/9itJLSDRiE02" +
            "WQAvcD/hKe9yjye429ttzmgIFJPykoSrZM4UqvqIX/lTnMBP9gDA/4oY+7D7dvqL6+5Mm+xTqiKk4glDLrjNPb7Lkhe8T66ENbvsMCTFmNCxyadc0rDCldBS" +
            "C9USUyjlgkcEdlNb5Iy8W6D38I0QIUZkTNjlBYe64x+MylclXdYosAETt+bwPiq3MhtQEzCgUuao89ar5qYiy9jmNtcZMkKUKsyobM1SKy64oPJtIw+7sgZT" +
            "RErkVzbGBjG5e0T8dyHeO7z2cNgAyNWa44cOiZ2mWWLKioaeG4TcpwKVJv/GK7j0R0QXIXeI2RUzjJQt7rCtLRJSHzIu1VjgkkRa0/hlY0hNz4Alv8VTLuUk" +
            "cp/Z0tdTNxizTyqZO1Z1clxsoyCSAWtaH0NxidlGIWO1rz0rDiYzYsqaEwaWqqRWzphzaks0ktE6CwQRDTGX9gVnRHZXewxIaD0YPjARsyaxMTkbNvEtrok/" +
            "HIJZp+gVeMBuck3GLisa3/kecMCAhxRMuU3MM+bMGTFhiDHRc1sbNGp/NfjBkL/9kz8Av8T/gaPL4a90fzzSiY34ij7jgpSaIT1n7PMeLzA+501ucUapa1zh" +
            "Om+SUPGMj3STkrXJUcXUUVmkiN4abRF5W7iTZIR+eBfS+e6UETFmi02H0WLmitpys/2e2JbkONt3AxaqVUNvhszk0jGOZtYJJkQMucsdthXSsOKIp1zojKX1" +
            "VH42Hbwuptc+huWSl7XHijieW+pHr24ynzm/IVMajN4iMjXUCrxj95KMa6xZUPjjX8QdRvw2p6DWar/WimltqcLPr0wlKyK57ckZL9lghxEDdhmyQYjkSNvy" +
            "UbrAp5amnPAtnjBjhZj5NvLAhuQaWqqxk0lYp9IJsA0yuU5ZT8TYA9gT3AMSU762+CQm0DY5YokY+LyO4/hEGiIaV8UhsV4RrQ05YMyUTUICg06vElYZWOpV" +
            "JxFX2Xn98DX0DKh830uW6Qo1U26ScsGYj8gRG2zznOf03OM6a455wowbVqsgt1jHrElo19HfyNb/Bf/lT/4AwJwdun9QvQyvtdbrEQt/Sep5TMk+V7jCS874" +
            "mD/CpSc67rGFEXOLh3zGmloBieXMcZnyhEQBIduGe/EihX6u0nn15Zhz/x4wf1YMGbEkobXSlzISJvQkttKYwP0aTGoRgdxVsaClICOloOGMGxxQqqXnCT/i" +
            "hLnN6f3usvKJzoTK4VjVWU2DkHVIbvAZMyZnSeYN9461WRExoMFwBsUFHSuLGFFr4RVJCQNSxIrO/9M7fMEJtTtJkxEhOY9ujcOLuE1qSELNknNekvoHeZMt" +
            "JuwwIPOWLb02FnzM5zxlQWkBgTJkA0IbaGQRA7+wAlPgA98mEYJ1anxUJKZVQKgaGPltS2KOFHFJbg29VtSMaFXSW6KIgowJPUvHd7VYazpyIkaErBwVzzrf" +
            "X3OflJRQzh3j/JIZASg0o6elYe3/FwaKOGNbG2xilNzkAcbU3tE+f5+GMQds8wlLKhoucXGUY44YIHWfdr8+5F/81+/5AHzIn+fy0/rX2v91YEsL5D7uvecM" +
            "XHKNm3yXXg/5ht3RM47IWHHEJTkNMw7xP1TVDOisZ6ClE2LSePpv+zvIomPWRERURD4RLuvVU5H67WtERusx6QNa6xR51+6akKmtqejITKyQE29Yyw5LbXJX" +
            "haU844KPObPGG+edt3EqMbdYPQUtMSWmHqMgICLxXtyYHxCTMvHn2NDnRI21oxfT0VAZGhGQgxVKCLgk9UeKATElBREjbhNwJmflijwqMZaDrbgLcWliKmj8" +
            "Aj8mIWZE6tExA0aMfVxjyMKOONMnPKC1moyMgdNNkGviUV8BMYGVdMicPcDFrx3y1vwtr/d4w8irRh1Ka2hnaq1k6PlsrtGXSRR+MVWSsbJAUkGpgJqBWmvZ" +
            "8Gsro6G1iMhvqSOvRTIf6QP3ZdMZ1J7qINYs6DWh4ZAlBa2VKrmpa5xyiHGL29QcsSa0kBmxXWFP990gpufvZM/+Eyb/ag/AfX6da6X+v/yZcHTO0GINqIgY" +
            "WU7NjAW3ONCCOZ/q6wz4DHFJ7h2/zzj3c4/mtQew9aXsxlK5b65YjomQWaeazkTkfgXmmPaRmV8ChTQu3WMNA+aKmejSw2QT1ZiXMxfUinEdpYJA2Ock3OG3" +
            "mesGG3yPxnof/3XqhYFaUrtFZa1C3ytwQLCaWqKjYM2AE17SkCDGbLHDJjUJuf+otPQyOkswc3P8gAHbiJaMpT+qvKJcVoy5R8QMY67GhS+sBD87GlBZ4ZZJ" +
            "BETWu8GsAjsnUcyAKannPGekxFar4oE9U0vOkG0GtJS+2ZURyugJWVMrMQjlxNudAnPf9caS1iNdwKzS0N8qEhISzqktYsxaNROwDsiVsCTxNIkNKqTMvxUn" +
            "9PRWOCqUjEBLw1skHO8vprdQUGP0hNapt8yH/YzaJLNaPQsVPOSX/U/50ueFjftWK+UttnjAQ078QXCuTWb2kgTUvrT/qer/6x+bAPp9PACwQwa/uv5m8Sfa" +
            "7lQDu02uJxjOJ7jLe3yFE9Z8wftsUfEUeehrRc85O/7E3FORKMSsZuR3gLF3l4uU3ozGIKOhNyeOmLCg8GO6DMzIqaktUefJog0jn+R0M2zHlgmpPXuhJweL" +
            "qNRzRMmIzNa69L72xCqZDtjikG2+xlVqQgv8UaDCOdVqKkpq1qw4Z8EJTx2yxT4mV0dGzCZXSH14eK3OWl+sgRWPuMWEiok/KlWvKXIRCXe5T82EgoyQSAFm" +
            "0JEptYyMWEtemnk5UIcs8qrrJUv/wYwYuqUeh7xQb9e4qw3bJpfR2pI1FWJET8iKleszWKOaTD2pP8evrJODxtQYQ1J6S0AFCZk5j0KOWKpmSMZaHSExpcVy" +
            "3blcrUHuW39T16ImAC4k1wxwCVvLybSyRFMu1RObq/Gkgg0frHAISodOM3qb8YUOgSEttSJ6BhjPJK6xATyioCEUNEyRPaEitiZofr39QfY7dHg/8QNQk3B0" +
            "MfhrzR/poxND1zm3XC0VDQNbqOYun/IjDvmcq4z5jMwXOwbM6Yh8ejPGFbMTmTVONYdZoJaKnNCcO9h8HnHkr16Zo86bNPMaIaNnQocxYvFa+eCAVmslQGKR" +
            "HN0+8ihaV7FwlM5elx5KviJWTEvJ59rjHgNe0HmARkJGaxEBm9Rmcvmb2k+HZiw4Z8acM46Yc8ELntAQs8kmW2yQk3iZtFOIHHHAkISenIbEd8FqCxnxjj7i" +
            "2NcNAybmMvSZtXQkmpg4xPzMv/dJUbd9XjvRK7GbUqm2glpb5FxhX9cYeWaoseCCkgt1XKPlmDN6mS9bmk2ouUASm+RqzPzWInAHWBt4MVaqkVUUlihwg10y" +
            "1koVUikiBdZqiM18LK9mSUBERWBD4cmszhW6REpYs0ZERHSWq7K1clur872/kIBasJSs4ZQWOCVkwhm37JaeMGfLbrDJcw5lJmW0JDb2iBbRLPu/mhdn/Na/" +
            "+gPwP/MXGBD8ve6L4J21VXakBSOLqNlA+pwx7/M2D7jg+/xJ3uAFzz0G5IyUK6TeJYY/CLVMWGMkdBapN1Nu+Ax74ONOPa2ZUiqLJRJqBR7tLSJaXTIht1KJ" +
            "b2a5mslQEFiPyUjtVQkmpNMxK3dCtYFOWFOw0MCMmhEdc074gIq/xdwp/liRELPNASG9rQjJiIkYs0FCxC7X6Tyg95KCM45ZccIxM57zGLRlU6YaMPbHn9xZ" +
            "rKwnkov4Jq8ZOjG3iDlzJjOcB37IDqVqSjb8hAzrqQnVOsfJ66K9MK8aNHqBY1p/1yLl7LNpV9niNvdI6TVnzgtOuUXOiWNmEiCVVvsQBJxbp00P/wqAwDJa" +
            "3N5H/s3s4fLK/fymoDd3FIoRkXpLgFZr60l9t2FopQrL/Z4YKlJ6b/9p6RiqoWBArcZXWF3To6UkotcWx5yQ0NCx5ICva8A/5JIdDuj5Aec2I6e2CNjhkHOL" +
            "1ar6Vv0P9XskQH+fDwAMaIkf2q+0b7th10/zQifWU7Mk5QHXucceS17ykJ9hTsAZPWLAFgfUvlXlqhwxEaV6a8kwmUmuNlmQUSITFUN1LDT1jsiEzpDTqHb+" +
            "u1tEIEea7M3x59DaFxF7ImrF3rXb+ZhES0+vHseWd5vNmjOMJ2Q85JwLyeZavZZYryiYcsapOlpaBozImdCxa7uKmZKTch24S4loWHHKGQUPee7F2z0TJrTc" +
            "YeCHncdmeiVlanzlco8RnzGj8UTQOTGtMrbIGGhtGWBysozOg6JaxyoFmedtuHZYphGpuU7esY8n3OIt9tnnOjtc5ZwjHw5fsXRWH60t0cAauRaYQw/CppWK" +
            "neLPGkVIl9YyYczKTFMKr7WQL0C5Cr9zguYUFNo0l4811qwIGXFOj0kWkrAmFw4P8GrsbJ066wiJVRPSE5Ow8LmsBXNCMg74gC9zSGFDbbJHQUFL6MfYRs05" +
            "A1X0Db90cPaY7/7rPQB/if8jJ13yPzR/PryxssdMEAUhI2ZsEnLIl/hpjpjxKe/x0/S8ZO57OlOmZMxwBxjX2K0YkLJGrDSwVM4eFZJSqSUgsUYRrYVqVCI6" +
            "taQ4xHpHbkZDKccn6Ai8xX3AmoJMCREtMRNizK9/HpEgCxQQvfrw0Cgg9JkS56INWeuV6sE1sDJLKLSyCmGquCQgs4hPiWyLoQZE7DFgzBYxmZdrQ8mMigWH" +
            "POQl53zHfkSiDe7plm0yoqFiQe95olirnHt8yhEhvXpLmGpFTsqQEbFvAYhIrb+emmcyhGCtQm8ahsCBJiUv4F5rTcKSR2xwhWv2Jne4qatc40c8cpxoW9GT" +
            "MqWmoWOqCZWXVFcKWNNZhHnaQ6SxZVqQKGZNTEJAS0VGawEDZcyICYnJmZGTs/JOecCGnLMgsVaBnNQ7sEaR/2SEtFoTkCrEqBEdPRMSNumYscMFayDlGu8S" +
            "8DGl9nkD+CFrF4BhoKntcmYrhRYFi0/tby9+lwvmX+EBgO9xi9V3gl/q/9MgbDhkyo6XZK/oEfu8yV0+4ZxPeYM9SkTLgFvcJqdkm45HnJIRUlERqTXHhHYl" +
            "RzPTisg/w6WGVNbrlQYh9HkVkdJZq7FztyggsFYB4pKIkE063GwkZMrQT+kjllwS2VPWVuqIEaW34zqvTcmaLRIuWVmn3setIgKflGl9qqWzRgM6W9EwYc2M" +
            "hJYpn5IRsMWQMTuM2SQj92SDnoIZp5zyjC845pGN2dQON9n17YLOOVTMyHQHmNEgxVZbqpCUkJ5OA49FSagtk5NGx5SvtuYWeg23KfF24sjX7B2upeUlpxQs" +
            "eMw9vmFXdI0xS14yZu78lLZ2UFyLVdGQItYMMGpL1fvmcsSEXuc+Bhh5j4DYoqQjYYNTLx2fcAZs0PoTQIUxpqBgj9K3nlNC1nTEfmNf0/klmCNkhypti6/Q" +
            "q6GkYuFBC1OucocHzMh4i9scsfaKV7HBFgueKDaj7/XXnj2+97tA6D9BGO6f/vWEI97vu/PgzwTTkBEbqjmnIKJVpZYxV4FD1ix4C7ikIOEWY67wJjvklJ7j" +
            "3BOT0RoUjIkNdURIzqfovjucfttkIBQRElogebFDqB4xpgdVNEpp5DIf+1xnnzvsYMQ655QlpyyIuU6tW0zVULHihDU9ovbs6J4x+ywoVQCRPzYFxPQqtbaZ" +
            "Tz+mSk1AZy29ALml15yCCxY85hlP+YIj5iwofZl+yj539La+wnvcVKRDvuBTjunZVI1ZpYaMJZVyxvSsaEAoI2XKmAnPeYYIFfBKphcroSMidy4DEnICclLl" +
            "frwYMXZrJVJyMjoalnQELDklV0ZIbeecswZDnYyIXImPVFdqGXqpa6jMb2aHwIqE1CrFDOW24SNatxnS0vndLVXD2gZKbUZNRE5DjjFj03s0c1pFMiq5BvaI" +
            "xjOuO9/KFlKkNxjoDm/hyA5ua/MmX2PEh1xyi68y4iENZzZTQ82ObvAxz8wIVT/m/zY92vmxJfif8A0AX6Un/Lj/lt1oba2lDXVhMR0tCSuec5OrXGHGBS94" +
            "jxktSyK2uMUNQs6pOWOfx46KaaFP1IdqgMZE7IIDNlZBZEvFPhAhC/wpvqdnQKnQOjWMtclLz4fLQPvEFpKzoFTpukZMGXKDAxIS9kENF6xZ8pC5V1B3buSo" +
            "hgsqGkrP5RctI1o6Nm1OS0JrA42cuZxUjQMOMqR/LTed07KmoOMFOwRsMGXEBnuMCW2gAVu8w4pDHvIRj/iHTOxd7qol4BVnAd4m5TE1ExK33Xg9RROdQjNF" +
            "lknWKCC2hqEXbIReQJT6EUMKJP6bPGZFwIA1FQOPGHQzlgEX3ssb+t9AT+7JpZk/HAYSlW8Ji4AJHbVrYlvvv90DUgJyP/GPaa1RjNkcIyOhZEDOBZs20gW9" +
            "B8v3lBpaxhyzlew1lld0tDJCtgm0xxukbJDQcJ8NQq5znQ95wT532eI+nxCzUktCwEf0LB2zz7q/VX2c8zn8678B4AveI2iU2J+yqKDhGoXTlar38aabGC+o" +
            "mXOXXeaUtNzmLZ/GMb7g2DMiQ4zES7LdHzZQbb16UEhELSwgVeExS4Ehx/nM6DFNaCkwYrdm0r6cXT2hpyUi1A5XeIO3uc1ddhgTM2FAxh5bXOdNbnOHAyYk" +
            "GBvkEubMhBYgRUQk7mxtQw5ZObi6HC+tpmVATqnAZ99DRq/JER0dPWtWXNgRxzzhsZ6wVENAqEiFtrjKB9yzTZ3zKSnXMLWEdF6GEfsEUc2EKdvAAw69si70" +
            "eR9zpnRl2vQVEbetzvSK6Zb7fO2r0kxORMgb+gpb+hrXlDKzEz7mzGF/FdHT0JnoaRWR0nnI78jzjRL3n/RCv7HFrHSO0bsUE7EF6gjYBErEQLUc7Deidlt9" +
            "m2ppNSaxzVoFsm0qGlK5IGRHSGRSTy/RsMT4EjvWqyThkvv07PEW8GusuctNBvyWZpwx54CQFzznKReIVOVL+7/nj0c/lgL0r/AGgEOu0f0Kv9b/idZKXjLx" +
            "2qPUWpaaseQen7PknMf8QT4iY8GMf8yAnpxjDnlKRs+IFig08M2myPmr1Dmqv3YNFqoYulkuAbF6emQ1ldxsJqamIGNfGcY5Y66wi9H54HD0+lLoauWln/c4" +
            "I1fKLsZ1Ypacc8EZJ3zGnBEJGVNPQG3pbenNYkMLVAIBNQMPoepsSK41Mdv0OHB3zZiKFQGdbdByQcKFtfqCDdvTVbvmdyMD7uoOX9Zf5yMbcg3zm/CWnpx3" +
            "9IInDHz8bOyjIqEhCImF24eYEDP1BKQy60joLFZATcCc1KNoutd4ry0+4Lau2hZwyoLnHHvVVeuooJaqpWDoAgnEZORUXpcUUZNQY4wQjQoq2yJyDW8GFmhJ" +
            "Tk/BJSEDzAxjKDNji4q10+opZM2QJT0xE/W2JCGztToCMgvVCj9VmlGS8pAjOQDNKR0577LN91iSssEec0JqDeySCzJETcLQKRX/RvftjA/h38wbAI74KWzd" +
            "XwZ/yrLOQjYZslZLjYi5ZKzrdBxSseIOQ55wxIKnPOKEz/kRR8xJCchM3heeE5hRCiI3ZcYIVPnyBUxZWUsoyImpMDLfihI5E/boWJBwVTe5yQ7buuZOqVpS" +
            "csKcuZfN5YwYu0UNOY4nXDJixI6u6x3e4AZTf4QxOgJ1Ln5hG7QqaeRUzbVf5DiVExSuJCJnnVkCOTUdKZm2/Oi0c9Y0ndihnvojylOOWfEGV3nMnC05ULpj" +
            "EkGunJiehgEpEfc5JLaQBClQQOznP7G/PcXkCvweOUWYN+8Y5qGRNQMd8PO8y202Jb3gPp/plAVnhASKiczk5myBd7m0/p7k3tOBVcro6Nhmgxk1HWMNtWTo" +
            "m9crJsQsWZsxZqoZLVMZFQM6CraJmCn0LYSeXjEj/5ZZa2GdIjJ6NUQ06ilZsqLnkE/5hIc84YIZd/kS5/waC27xATt8n0dApZLMH6gjQsJg/dL+s+zx3+Oj" +
            "3+cD8Pt4AxR8n/ewX7V/bP9+1Z3JeJsNS3SJsWSfc865zZt8xDm/yjeYAI/JWHvD46XPwKyVWUzA3CUuvSLJGRwnqljSa2oVFZVtyrGl5+Skan2WMEKMGHPB" +
            "lNvk2iJmxdKWLLVk7UNWLkjr0p1Tplxlnx1aGioKOiYeUi5gg/f5MiUv+ILHvODMeqbkhDo1M4c6nHi5UuI4DH7+IfA9r4U3vbcuRuzM6BRA4C6FOiWj5Wdp" +
            "bCYnLt3lZ/TL/Ij3/f/fgAy0RuyTMMco2CBA5kahqSVqFZqLCw4VU1inHllAwxAsUec3yqX1dNQ0ZNzgTf4ANxmR0HLCY56ysJRIKzYMjFClW0ASqSI0AbFJ" +
            "+JYvcq6YER1H1qonZ8Ilobn3d+xxWDElU2W2oGVAbxUD9dQ2IubQ81CnLJxOnRW1BpZxgTt0ud1voMSvPVueMKWlAbbJPBbme1Ts8w57POKElktCxkro6RSZ" +
            "ITp1v7L+sOcNnv2bewPAS95gp6pkv0iCSVuUlGpZkJLzTDk3iXjOjAt2mfKYp3QsfBJl4Y8mHbES/1ExKiRnxDLWZMpo/QdsScBYATAgtEa++qiSwG6qYc5t" +
            "3ueqcsQhn7hvCF3iphilN042LG2tJRf2UGfMiRkxYsjQ1fXofaHFSEnY5x5f4jYDCs0oaRhqqm0ChrTOfOlbAoEnfIqGjlidv8BViIDAk0wbb/dtXW+Kjo4d" +
            "xnLpnJaGKc95yYEX4fUObCuYEjGwWikDuy835kWxotdrvYRQ0Clh4j9ObmfumMwOMTNkmzf5Q/wxfY3rDDFOeMLHfMGaBHHGsYaaeMWpY6Emfi6fgJznJmVF" +
            "ZbECIkRptVpiP9nbUaG1BkxpKeiJSdVbq9Ik1xsZqTAYcEQg+YZGpVANrVWESlgyYChzzFNBrYqVZzHNfYWooeKSG3ydmm8T8A5fQnzOMQUr5jQsEANWCmnV" +
            "Hdl/Nn74Ob8J/+beAC5zMsP+bvAt/mhva1bEOmMCCjhjzQOucYO3OWPJE/4I9zjnKQs6oOQqKYGXRNRKzFHeInX0IJkY6JxtQhuyZMyWLTizRDG9oYjQIhqJ" +
            "fWrus80H3JRxxDkvOAJKOTj76ndcCyv/C23IVCDOecEO18nYeM0Wqsgs9J4uR798nzf5OR7oQ454YSF32VXESy7pPbWnoQdCT+Uxz9WXuQlSp4qx1XQUZDTm" +
            "YtWJtURytIQ1LR0LKvbY5VNm3GVhAeY/fLGTUGtKTe114BGxSQUBkUoTbq3X0FlNK9ekqHyHeMAGU13jOlc4YMu14liy5BEPOWZlY3pF5rRKlcxCRRbTkBKw" +
            "JvV9Zld8XNKRydkDIkoFlihgTmo7qlmSYMyJNbQTQnJLBGsijJQBp9Rc4ZwRhb+ZLRSTvy5W1opsg8rD152yu6YjomLAPi98nE5c4yvc45s0XOc6U77LfY4t" +
            "ZkMTepa2TUtOS6fuf65/K/3nTJD/Bh6AX+I/ZnGa/L/5ajypec473GDB2JaM2dAJLzjgK7zgU57wKT9NwMiltNkhZczEC6EbAgUW+Fl2hVFrxJqEwtyAbslE" +
            "KVCzQauCCa0aevZJKfUlbpPqiEdcMqNi5Vzq5uLLK89zc8il3pcrQ9ZMqXjBE/a5zXUmBE53TU1nYzX+NVySs8c+H3DK5/otvkvMdTa5SUhDwBFL1k7gDK/A" +
            "3dRmzkJFb4HnLA/Y8MqkpUMyWqeXbPlOQ0/NmhHGc7Z9wb5/BQMhtpKcLTq1Zq+KQlar9d/ejg7dYKpp6WnJ2daUPba5wZScDSJiX2eZc8IZxyxZ+HJpZEMl" +
            "nmJhiv27raUlsdRHsnMq5rRsun01phkxscQasanK5hqxAHbp7dwF+jS0UIVik8ZcUtg1LjxqeCjzt7CKip4rrKjNKYs6SxUzx+gt1RVaGlb03KKkJmHMl/iD" +
            "HPMjcq7wJnNeWMmQESsCCg40sxk1Rv3c/qtR9fT3ff7/CR4A+Cv8X3j0y/Xf6v83xsJXUJ76InnIIS+5xVscU/CA27zFhWchRGzxFhssCJhzyJJImLtUJtYz" +
            "V0piRseY1h9ipszorSRV7hWlu4QseY/bBPptnrIk8JilFaXfPxstjes1WageDM5J5fajOQNyjikRVxiSk9BT0csBFmMfpCjoGLPBDd7l+3zIZ1yQsMstbnON" +
            "zNHkPFCq8L2t3rPq3R629jenDhGpNBcYyA2V3tnimlAJ4oKYRC0RJZm/Gjq34xJDPvL8iphWUinCgXHH5GzZmKkO2GHPRkxIibzNxm1UG+YccsYlh0TWESoQ" +
            "Pn2b8S5y9A7hTe8RjTtiUViloR+D1qw9vDdUQGApaK4poTskaWW5rzK2WpHTEFqtgh0uCRhwQQasrGBCwkK1xf6k31GCBYTWysy0w11CThhS8ZjnTDz97WfI" +
            "+HV69nmPIZ8zJ2LTo+5DSrsEC1n17X9XfzP4F1bg/zUeAPg/839a9v8f/Wk2K55wDccyOyci4ZiPGfE2R3zGcz7jq1xQECD2ucUW10g4pmOHnjkTRXTWAQOm" +
            "XDAh9ozKyFwKfcOP+WK11jKhYa137DoXPOQhLY0ds+KSmjWFauFgiH49JQIDd3JNbKCQlpCUjAtmXPBV7jCmp1DiYeTmQbqvckYG7PILfJnv8B0+5zMeMmDI" +
            "VfbZ4E0SZpzpEhhTOTMKJYkN5VwrEFGoJCRRYxE1aw5oCawjkLvQN4gzfpWpt7kbIQtSFuos4oSeUPfM/Eh4w0KFRAzZ0JCR5QwZKSEjVkZkblTrjl4Va5Ys" +
            "mWtFR09lcpoMixT6kfBdNjA6hmxinLKgxtSba0Cj0J/AMyQxpqZTS0uk1BrGdBRsYcws8fcYsaIlsVIhK4YEPlwREtNa5DfVgWXABbUNaQiIlLCislAbXGHX" +
            "ct1hxiekHNgcacBbXOF7vCTnTa7zCUcUrDhmypJzMlyhKFT/hP8mbfOf6Pv/J3oA7vAf0v0T/nH3v6Bfc8Y9bvJMTlN3RsdbvMW7HHHGD7nLLV6yIiKzTgfc" +
            "JWeXkB+yzYrla3poQ2COSuyoCIli3+aNqAlJcPl0eIvr3OdTltbqnAvO6SgonCQa1BNY6O8AsTqz15mc3iJFrClIWLJixSFv8xW7ooSlRYowGmISv4x3f+ce" +
            "gutc5X3+CT/gJQULnhEwZZ8b7LLHFjPEMRUTxyPVqVdalCqtp3cjVsUmAg2YMsdBwlzsLmBAxQUBNSMaREXLgFSJvaEcY8RVhsQkJMoJiJyRjUAy+SKQ+fdN" +
            "RckFja044oKSSi13uM4ZtWQumD4hUui14GPepOUII2DIJgvWrKnpzY0c5Dfjrr7UWajOE4igomBKwwk5oVP40QOZuTdoSETGM3oCy9UT+pi1fP1ySUqnpQ1I" +
            "KFn68MiKAW8Rs7Seb6ojIWKD9znjPhO2eZeG+/yQVgNLkbcUrxnTWdP1/2Px0cD3JP6tPAArzhkt2r+kX2DcW0lBKPwfP6LmBwx5g0ec0/Ob/EneZknFjCts" +
            "+9L7He7zmMJJ0DQAQnMCzgyj9LWPlIKSzIueQ01txpvc5SmfMOOcilPOVVHSWuf/nZABmSIyT+Sp1BOYW6MUrBwkm5qUgFMuecEj/TT32NaSQ0beIeOCF43/" +
            "8OMpETf4X/Iu/5AvqClZcMYZT5SyzQHXuMaIkoWVWvtLpzn4twJgRoyRauktXCtVrgWlBSEHjPhDTBnTEOFoOJARkag3N9bcUEBISElvuQPAaEVBrMIqWuYK" +
            "rWRJzyVLZj7lZPRkrvhOS2xi6dDz1stYccKchF2+xrs8w+mGYnbpeE4vsQISQWyVv0g3qj0wLGQBbFBznymRhaCc1pCxlrhqvRbkHKllBFpSM0ZEVCyJGHHh" +
            "NvtMlDO3GghZUDHS2AcV7/EFh4qZ8j4Dvk1Jyj3GfMghIFbqyLhpIR+ro7RU1Sf2l6dtwf/4b+8BgEe8T/R32/+p/496lhyz6+SX/gxcs8EVvsIJD3jME97g" +
            "lGdcasWnzKh8OPcFCYFFrkxBTMTKEhZKSFlZyERrYME+IWtkYz3U+3aXB3ysC5tzwpwVpVU0MsU20ICYIWMSthh6vn/tLnUkRKyZsbBLVqxlfr85tzkn+jIf" +
            "sEfP59xkTEtES0BC6QXgkT/epHyVq/w632PFNTKOOOWCC57yiH32dMu2vKm3p/T67NJzQyGxBQJVHLGmsxbISVnQM2fKOx7w7pJFr3zAna8rBrYgoHPoJwrm" +
            "dNZrbg1rejUsrCNhRUdDQMuakCEdHWfcsQOVDK2koyP3KqYRK44RU8RHvMk7dLbUEYfMWWvHtnlJ5LrdVnkfWg1sEFpBzjkhKUsS7lJbSaEdSmptsqTmbVo9" +
            "JeXVfqJVw5iUC0IaUo8ISJkTWsbcf31ecEHPwH5DO0zpFHDJnLu8x10eckrILd5kyTPOrSV2PFfGnDG3DLEsm//yi4++zrfh3+YD8F2+ztkq+Iv2c93t2o5I" +
            "3LctATUtDc94xFU+4JhLfsgGb/KIU67wj8w0Bua84JwNC2j8zjLHmNCoY8WEVC0rQnasZEVMoIYzbnNXL/mYQxYsOPccH6d/nmrKiE1GxGwx8RejltRXMlPb" +
            "Vcw2lRr7VI8555IFHQFzSlvrEV/iS1zhIQPuEjB4BQfxvJ3I/33IVf4ce/waR1znF3jERxyz5IwZj/mYA+7wBmea+0aw23kPfb5UbHiMYmIJNQWBxYqoWPE9" +
            "hmx60nJDy9xCwYmvaIZ0XBBSO/0roiJSaY3jI1viSdoVgQUEKk2EvoI4ZSyzletAEJIqIiAm5cL7n4d8i6d8jXuakHKLNUd8wnNGus0hJSsEJNTEJJTWKrJK" +
            "OVgnY8SaUsYmgdeW17rGuR0TsmGuttRpzYCcuZdkpR6RWfqwXkUILDASFtzXGZGv8oCxz1dY8UM6dniXkIcc01LTMiRhyIQnDjcQVN9sf+kmX+W/+IkfgPAn" +
            "+4/PucfF0fCK/UwNqjXypsOUIRkhHXtsc8aaBStu84CHXLLWC57yjIqSgqFHcEuRP8C4KXvjy36bBCSc4QxZS76M8aHOmduCMzWqgVAb3ORAd7jNTe5wg21i" +
            "ehJkEQmpthhzwA5XdYOpNrmjD+wN7ip3bGFBTaOKU1puEPCAko3XB5+QmIq1l+91flp9wJSCZzT8Ce6xyYSEhqXNOeM5xwq4wcSPNFtyIkpyCkVqFTAhNOdP" +
            "C4mIdckjaq5zlTFLCi4546XNmPFMn3PECSc845hjzpizpvVbhEIFDb2ZYlc3QQyIFQpiQkKF9IzptM2I1s+VEk8zSmj5VM8Zc48LjpnzlDUHJMTkbHFDY5UU" +
            "jJg6Rhut29hbqI5AKSkLpYjGKnINSZhZIGiZqjInz611QswmawKmFNSWyYXnCjqMzOL/P3v/FWxLmqfnfb9/Lm+23/t4V+6U66pqPz0WAxCgAQmCpBgCJfJW" +
            "wQgSCooYgA4SNCAhkSCHAYIMGgBiSEFNgByBMGMBAeBwPNpM+/JVx9TxZ5+z7fJrZeani8xu8UYRImampxtEdkRfdPfea3Xt/DI/877PU0tP1bd0ihPzOHHq" +
            "qccWFgY+66zf8EjP6573vt90KjSrGHYaxsyhDItx8eOtL3b816a/0wPg0E+5m44fFX+gsVtoRccQJ3JbphXR3TV9D42MXLbugfuW8jowcGLNIOrzLxVNrBVL" +
            "S93UiipRGam0qg9fWnHGrhv2Y2rk0NQqcj279lx2Oa667pq2plmVXFHYsK4Xm/ouOBPr9mxFz5qGXVedj4364GhuGYW5Q8cu6zgwta1Ru7WqIv63mrqrasvO" +
            "pg3ccOwzPuaiXVsasTIzNouRw9TXjbCsVVFLPS1hZmGYmMrqDFU/brlr6UVXbTg2NpZSspAbV1CYbxnZrQxqF06jwqModaKazzdNlch0zYkyMpWJoBHrLspk" +
            "pgpj42//ud+OE7t6iXkszRxac7FeAXVtOy8cO5Wiou+VMlk06wX3WCXDKyJsRMOJqk60IY8TpR3hWCvtmsfMtplxakeZWvH/5UH3oiAqqNmJlXZ0LBzGslr3" +
            "OVZ6wSfse1N4xRtKv+FmrVYKR+jE/SrYni3+ZvETjcU33eZ3egDwU37czz/pDts/Eo2Fwjk7jmqg4J5TpXUXrOybGHtF36lHDo1MTKzbw1pd3VjKlBVnQBHt" +
            "FCJaTqsnudxYFnsm8WGcemQUk1hGGDrjqiuuOu9ctJ2amdeG9I5WNDW0I7Mde3aiF/1oVgdIUcQ0CpvpfAyJcVQ/2XDsyFkdBxrO1quApq5Zbadf1sv0FbZd" +
            "NvKB+551VsuGPRuxFauYGqfDuBfLdDGu1XrtZmorI7O07qWoDLit6iArHnosXHfGwMTcIrG0SMuYa0YejUiOdaIX1d78SrPW5CWZfkrRTHlU6K5FbdCpQg0T" +
            "zSiinXYNo4zczFzTnNSLNSfxgYky3ZFryiIsja3blNWl0aZzLlg5MLehEFEtTVNKUVra1jBW6te3fKGThjEziSy6wkyRNmMRE+sa6cgwGpY24lSlu9h2il4U" +
            "spjEsjI+a0RhVOMVu+m6H4iBzztxzmds+IZ75rp6MY0TfRfiYcVbiuVh/id7bx/7e3wnBsDUX/Z7zW7kn45ny7SKTRsyIysDc1Vp76I1h04t9LxhXLPgBvZs" +
            "6brqgnO2tSrPbSSFViqDoVJbiuW3ZuCxqx1vm5gaGSn1bdv1rFddiefsmjkwiWpSkSxMZXb1rMe283pR1eiratwyLWNpmqZSnHdGmDkwrwsyS1dTy0m0NNzx" +
            "psceOnDfkaW5qSMT45pguevEbWPX7dagxvOuGrrjME498Shy53Vqo9nSaZTOuKLCQE3TIkqduO+xLS87r6WjWftxGzEVdSv5wEjfVMu6WX1+XWoamqdT9GRR" +
            "WCm0q0O0aEQZrdiMIIUzzpk7cKSwEDrRdd8ND6OolYTVkRzzOHLGJvJUSjETLttxFE+jGc9YxVxhFWWqHD1jLWvyKFIeFRa+jKlWrAlTK4NIRtZkHkc/Wukk" +
            "sijSUVSQybmV9ejIFdF2xUasRTs69ex/aMezXvdq/D0HGj7uuo/Slz2QjKNthoHCE23J0uwnm3+hl/+y2d/XAGj+z/+Rhb/gjzxc/Udey3ZXPrRw2V0rjOWS" +
            "hp30go97Ek98w67XlFpOrLT0nfdynT7cjaGnspTrakRRZ/9m0TGIiV5qOrTrqZnc1NjKjnV7dl3wop4Thw6xVql2VK/+TBlL52zrVV4Y31LOLaMwTjNz01Rq" +
            "xBvWZB7W769SI77Pmgeke/ELTirmmraWZpVTSQvt6Mj0FArv+VV/0K7SwMyOi47iq2lqFQ/MPPCaKw5iVlObK3F2YaLQ06sRu5UYtrRmJVnGLIVC39jKqIZp" +
            "TVM/qhJnBRXuWRko6ud1nlIsdCyjqDmpQ10jhQ1rFmbVP/lopbaFmz40jp7rJk5MPXDisk2FG/rW01CqfWeFsfN+n6+46dAFKZ6mygPTcmpZdyFEaaDnKCrL" +
            "WCmPSvm9SOsyJxrWnERSEK3U1IqVVO8SzeqV1IFxbYTYsqFt2xWfjRvuafuYl0zTh54ojXXqoXfZV6sVSszfLf+rxvw9B3xn3gDwp70h3YuXik80ymUstOs4" +
            "QLMGKuXWXZVH1RG4Xgux8zRwIbZd8wlXdeKpUlcFqypr+kIRRb3vMItGnOrHU6cO0oE8Np1xySsuu6zpJB2YplF0pDipyUJVQGBg23YlPE0JuVnMTZyYmSms" +
            "qnPSmFqzZ2VmhK6ZluccGMdVhx5XP2ni1MSpQ0dOncSRQ3cc6qQtRxFekGvppqZ+9J3EJMo6hnAsc1HXuKpYOmMac6WyCrPFsUcGPlXHOEZW0aj3dETFPBpp" +
            "pggR5lKtiW1GJZptVHzoKGNSK5p8uwlWKK0ZumDspHIHyB35wA2nNmLXc160JzNXONFTREqLYKvSEUZRv7taXrDnrn2zSv8R5AobigpjGE1tdXnUIKr6etdU" +
            "FmfiNKbRqG3z6v7ZKuZ1huDUecM47xmX7Zq4q5Tp2fWia1H4stJZn7HufTeM0iDWzGNTO101dtcqZbFc5H92+LP/vX/ZL34nBwAzzxWro/SPt4eNtFLGVl2o" +
            "IDNXaroa2+YeOdX2Ujoyi9KGQTyTXrVrqBPhhoVppHofI5NENOvn29yJs4Zxz4lTK2dciD2XPeuMjrEjJ4jIzKNpIGlYt2HDjl29+hio2pScx0oupUk8tTQz" +
            "MraMpYWhTcmp6txzrHDGAptpK37YK17zoue96EXPuuwFV+NZ5110PZ2XW8SxTTvaqRuryFIvKmlnJcPLHTq1Y8tc6Zwdx5aRR0THhnZ86Miu87YrL7xS2zQC" +
            "8yhSxcxsR3Vq0Pq2G2GlEblZ3e7NamhJq2YHRVTh6I6WNVvGMda3tO+2d91R2rYTz3o+XTOwEWUcmMr0dRQOrekbKONbkfKlmV17jjyxYyCXRauWMuU60akD" +
            "6F3rWqYxryZo2HVq9G3HcbOmhZSWkeqGXW47Wl513lBX26G5ZOiSK1p+zdLQJz3jVvp7DsxNYiHp2zX1vlyTbPl34t/7l6Z/y5tOvrMD4KzzVg/SmfS5qku6" +
            "YdPcxERHlf3uxwVdD00d2nFJFrnCaVxySdNIFnNvuadIFduslVoynehgYWWmdM1+3HdSazDPx2XXXdBw6jRV561ZLKOlL1JDL4YpokxDGxqVfD1KgWkszNPE" +
            "1MqRSawixfRbEL50IVam9ZHMwsCGedqKuR2fcNEZl11y2UXPx7PxMc+75vmaQfFhHHjiujymVZs3hlbGhpqWxk6cmllzTVjXdKys1NuxEXPvG6crcZkayMLC" +
            "0iIOI08dbaWVhq6eFN2Ya5ujUxPwMkW0o0JRNqQIrQpXFd1UyoM9zdgXsYpbMXLHSMezXozXPG9Hy8rQFaM4iiLKiIiYWLkWm1E1rJOTdByPjNO5OGfsUSxt" +
            "a9Y2Soa6kVVVlhjqmMbKhm1ji3RW6Ul9FsKptarLnWaWwTCNY+HUcVx0VsPSqbZ9dzSd84wXvOeJno/5hCNf99gqFZEJy7QX4evGstSK2aP0b+28+cfM/r5v" +
            "/7/vAfDUG2ZlfJC+r3E5pcwkNvSNJH2hNIu5LRet3BHpwFVnHZs60o778cBdH8SH3rX/bT96UkSlDGqZO7WIvmZ86MjSph1n4znPOW/qtO76hu0oNaNiOvRs" +
            "Bw3rzspMo0IuroyNTGPlyERuZmYWeU3QaZgpbLoUpcfpRCsKHRvWdaLvK0ZanlgYObWQO3ZkYeI4TS1tKOJNIzvp2ZgKnSjTenQ81DLQwtjEVO6sszaNHdYR" +
            "6Y7MTXdTuOysljwaKaxiaSxSt3bcV/sheeQxkxQxCzIpFrGeWOpGUXdhq6LOSksZmdyxTpyJ8zF2ZOmOBzUbdNMPx/e7ZFM3mlGhVq47iWOllJrCWNteqGvq" +
            "s3hqZRkju54z9yDORjKOoi7ojGOpVQdRjoie8FSZNpSORY32mtTU1V0HEREaJjG1MnUSTcfed9MtN4wc2fWql+z7gqlnfZ+Vb7htalULODbikg89lqXSslj+" +
            "p/P/5ifLP+23cjX+fn9w7jmd4/wo/SNZLyIZxgVHyqoGE8myXhhOav3bdQ0PPbYWt3wYH8R77jg014620DGIhcK2kaWICIYxdax00V48H1dddUXHE2PTGq0c" +
            "tGlGAABePUlEQVQ6sjCOplxUO9POuaITTR0pxmYps3BiEmOHURg7NTOOmXHd2Qodx3p24rFTkxha6KezcV7PMt2I7bQpi0VaKmJpISxUFcKWpbPxyIHCuRha" +
            "fks5GgtHWnoaGhbGwsw155x4YmlgILPtjjtanvWclpaOmadRaJpKwiLlZprRilyYKU2wFmU1fKKtFVndI1jW8YlSR7KMhjWX4oKVh4499g0Tr3oxPha7MfOC" +
            "YXUqnZaSlYarcWw/5ejrmbliLU7rc5WVVRqbmMXQdeGbpjEUGmam0ZIUqR89K3MdjTjQSFtKY0tVMuuRplJTO/IaXtkystKIeUwsPHbDXXd8ZGriVZ808Xkt" +
            "533KnkfechIzXbNYRRFnHPlAO2Vky19f/cnWyZ9393dnABz4Ecey28Wl7JON4DQa1uqDnuzbcLsr1h2ZeIzX4mnciocKd+0bycx1DDQiRQUXmdTEuBSVrLpi" +
            "9pxxznWXbevVJ8xLohXdCrYVpVzLReG8bg1RLZSyyGvX5CKWaW7usVkFAK/pooVCEbmp7diOJzFN3WjpijjvA+LI0pVaz92MlqFuzSjtayutReFBWsjiksJM" +
            "ilY0dd1XVRubtTI8OfLYJRtaNbCq500HsRHX40pUR0EzpSyWhpqmsmjEUhaCvN4fy1KrpjZ0FFGhxkKrLpmu6m2ITqzbNoyRxx556EMHuj7nj9hxzj0nnpNE" +
            "yi21rGnYcsaDeCKTtE2t24xe/Recp1MrKyvL2LBl7oFmbHlqpRcNCy39WNSIw0mktK60stLXSmUcS5rRDkERKTaijFnMIo+5VL+V9+0baxnb8EP2/Lp7+j7r" +
            "WXf8httG1gycxEjHli9o6EQRq6Pi385+s+lv8rszAPiiH3WSxwfpBxqXql+1ZleukOkqZBbWXLbwRG7f+dh13x2P6k7wSDirV7EWokry53Ksagj7SuUXfNYL" +
            "zth06ijNHMZSlqImvDW0orSmwJYLulGYy+VGMTczlnvoRGlmphMrmW6NUG9IIvWRxZZJOo2FhkZ0na33tY7c8a7bnrgf9z3ywKEjx7E0VjjVc+SpcD42zVMr" +
            "kqW2fSus6RoYmptquO/Ulh1saft6+tAiXvC6ngWVq1gjcqWZlsK0oiV/26r1LVxsWW/rVmSlCj+7ITQNrBvYiYWR/dh34IY7jutBct5LBtbcdejz3vfYgalD" +
            "o5jJNeJ+jdXqOXUttoyVkrFkrpTFwtSunsKNVHWTG7HUtRWrtKzeBbXVbGUsDKXaerYeeSXH1dEzkmvVqYGlY6P6GG+h49Ne9La7Wl72ipmvu2chN4ssFnqu" +
            "eRKPDEWamf+36T/v5T9t9VscAM3fyg9vuWnjg9WfK/6rck06Dp6vSg/GmAlvWvNGTHzZ1Bd8n8+Ye8+JpTBwTsOavfr4v1LjTWqEXlVY33HR8z7pkqZcMxUm" +
            "mvrpQKYTZWppWRiYR0c7NZRxotQwx5GZsYlUY6ySttK6ccy165ZVJplFkzSO74tFesc0Tjx22wtW2r7upo6+Uqmpp6j34/vRtrJMlcnwI2/btYrSKkW0XPer" +
            "+ta09ZyaO/LYxLF3XdTVsXLPgXXH6W9p6NqwXdvau3UwOdOyZSHJTW3UyJZOmkpStFIV207R0BGOU0/b3MrIQ7NYKdJpVNj1TVMrB37JBZu2bPnb9hXRSC39" +
            "GhM8NdSQzI1tOnEzDaNpaUl0JB0ryVOZV22ZxI30rMwyhYGZScUL0k0TA4w19FIeC6sUUeGQO5Jk6FTpopnM3KEtDfdVZf6zXvW6h97FNa9qeKs2AvSdOlT4" +
            "uJV3q8lblF+PP7c1+7992xz9u/IG4Ff9C+5zM11rfjyZ156WlXkUMqWxhaFL9ozsO3TsYzpWaSPWbVnXddGa152zZzPqoFTKoxWFqUlq24hnvOGyTkpGcagw" +
            "sorqwKxdP0m2o6NnaM+6MgrLGEdubl9T6cRK37I2ki8jryvlA7Oab7m0rmPdizGM+zFNzWhoe6GCYEWlxUsicqtUPY+WlmbVekLHlrnkjN2YK6LUSsN4omdN" +
            "W2iktn5MnBqlqYM48Mih/chj4a7b7rrjQx9617tuxFs+jHtuO3BiZGYSRV1MmSmsYhEpFk6r4opTY8sYOfHUfUfpQTxw30P7DiwN41KqOKHzCOs2XDbWdWzH" +
            "mp4N69HXl0VPw9lI5vr6tozsxjnLGj4+N9GoKRhd5zQ9tG87smjFOBbRjLImM2TCqb5tnZiaKKKt5TgWGkLHkYVnPadjXTf1ZFaxZcuWa170GR1fFLZ9whm3" +
            "fWBuXAfUC12Z90ktK8Wj1b/5mV/7D33utzj//y2/Afgz/hndafkT+RutjzdTilNd5zyqj+yb5t7W9YY3PPLYI9/0CUXc8bTWMFzWs2fT2CN5dL2TUjRNhE0P" +
            "bbrodVd0k2hoK2Jk4SSFXXMzSQNzVd0uiypCVmoY1QHt6gjoiWksUydSLYaYy0xNVA3XnqG2Z5TaLjqxcOyuD100cUHLq0ZypUmqhHJVRyq3Mo9cR0oP3HXL" +
            "uZRF0kmljis+1LCWepVYL607F4+N5NWJr4FtmdzERJHmMann3M0aKJ5VddAa1dupCW+rmqkdtUF3JpSpIh4V6VtOtU6sW7fjbKpCiE0LS0c+8qJtpZcNXKmU" +
            "GtXZu6UkT2/61ZgapXOm8bYLkoW2pgrC2E8nJnFT1yWf9htmBrUdtH7m156EdW2rWFikedqKXn0Lhw2PcUXTjivm3jOum9ht65510Rm/rLDueee8602P9axM" +
            "tHUNbLjhUJs0n6X/LP+5b/A/A37yOzYAaFjI3vEfpP+y3Jymlln07bpgbISZ93Vsu+z7/LqRD9Mz8UlNLY9k9hz4Edf1zG0YeaDjVEsjraKVLnnGc67oYSw5" +
            "MDLW0a/TnNU5ZKptuGuS0thUSJYxT6VTczOlImhEYaWja1GbcFOdPNmyoeeWLzqoWUZDI/fsVqiQGHjZSKkw05LrWYla0Jfw1KGpW6654NjCTCddiFuqVvKm" +
            "ij+6XQ+xsdzKju1Uyk0cKmJsEmOFmVxuHkuRKixiVK6WehVQJSWL1Ki7zxVcrMpHdmJTT1fXJed0XLHwnpmhoaVTIx99m9fxoa4rTusIY5hJel73tlvacaJp" +
            "3w1XRL0Sa9b49olluuG1+HSMfclSS8s4VcdcK2NLnZRZxjLNhOo9XprZsPTQVM9x+r44r53yaMfIsTUzW6675qLPm1j3oleVHjuq22MtI1M9I49lKZey9D8U" +
            "/7XiL/rLfDcMgL9q6A/yc6sfzP4V2bHC0st2PHXb2MyOJ76q6UVjX5TiKz7rGZmFiVxHX25hbKjrvlklmIsyJWfteFZPqRVr6VARc0vbxtFJBxa69W55S0cu" +
            "r2zyqZBbxrx6Ztcrinld5MusYduRlZ5NHRvxTOq64Ws+cpxOTYi2QnjkWM/C3C/7US0TCyJPmU7NgEuShULHutJj+85Y1GS6nk1FqoRzhSyGaUs31uxqSr6l" +
            "pp44NrOSG3vipMZjLUyVMasJp8xrdlyVnG9oRTvlFf5FW9Qw866BgXVtF5yxp+mhdW19Txxbmdv3tsv6utq+5pzMRG6immTl1uI1j03t2zVz3wUNU10rS42q" +
            "MJ9mnnrPJ9M1N+PYWYeJJE9No0iahlGZFzJ9pbGu0mYqYqzh1EwjwlLEiY6hmZWeK16z6W137LjmFZlvuG+pac3cib5nfeRNjYRscT/7c+ngf+ui356r8Vv/" +
            "FUtv+Wfzpx/4XPNSwyoWIjLve2CuVRN3SldsOnZqae5jNTZpZsfMgbsOHHjXu1Yh2pF06pOE8y7EBGIcjxyn3MypVRTRSkuraGsqlLZrc+SRUpJbGliYWmpY" +
            "WNVGxGqwTCwkTUNv2PbQL/m6u/Y9juOYx1JXUas2rplZum3HWWMpShG9CLmqWF61dhvRjQ8jjzPxccnCpr5GlG7p2FJYmljFWuoJKbrOuOKCM9GPvj1927rC" +
            "IDZtpi1rsW67Ovqz7oxdA2fsWrftjHXbtuzaslNL+batWbceZ+wYxmacibOxFxFHUe3/tDQtY2VsmZqx6byltpu6LhihIbMZrWhGYcedNJb0o23gBf26AbAy" +
            "1koTUx0ri+i4aOnArO5N9KgjGC2V+LavZ57KaKROzCxkMXbiWFPyyG33feSuh8JlL3nGI+9IznnVhre8X3s2V8ZWGo49qE875sviPyn/cqS/48PvngEAv+KN" +
            "o+Xd4kdam4Ukxdy2rgK5sZWk74quJ0ZOHbuqk3gcTR95330PvOUjTzTr3ei5wrqxj5yLXQ1T7xspYm5W29FPa7lmpm9QSzhzM0ycyswdaNfYvlxYYMMwjm3p" +
            "6Tvvgokv+bW47ZF9xxaR1xRTVWbGWaWu+5Yua9c8hoa1ek+joa2no6nvjhPbnjVM89qI3POmZF2VoKye92NzmVIvqhByPzKbdvU1dWQx0JVFq1afdqzp6zlr" +
            "w7odbRt27Ni0ZcewvvX7unrWYxCD6Dtr4Iye+x4pzGu0lBinY4WmYTxTJ3EeOnbbI8cWaerI1LE8Fp5WnOVo2rDn1IEpZqnSUaU6oPGsdXfcr0ilVpF0Ux4N" +
            "eW0EbcjNtHRimiYR8pjUcqhDNzxxx3uWRs55w7Pu+LLSRZ90zl03TOxYaWiYWej60GlqySxj+bPl/zkmf9tNvrsGAG/6odujPH5PqxWK2HPGqVwht2GnbiW9" +
            "aMMjTz1NTS8Jt93S9SDuO3RqZGStxuQNU4qxwkO37NiIfccKpXENoW0QneibG+rJDJVmFtSLyIajtCBKpzUFdFppj2Kq44wLBr7pS97x0GFMYiGLjnV7emaS" +
            "pg1hQ8fM1Imb3veRAw/d88AjR44dOnXkyImpkacKTZsemWtqK51Sd4EbCutG1mWpjGbMzc2sC30NjWhb17GlG40YWDqTdnV1Y6ideoZaNqwFHVt6utZCtLT0" +
            "ZHWVcSdCMrBlYMORucJUz9a3HZxLMzRj16apzK+lX/dufOhGuult7/imd7wVB1ZpGclWrJTOW9YVlZnSMg20ouE0ldG3ZmS/Zl2sSGVkGk6quHZ0TBSxHinl" +
            "xNw0WjJTh0orDzw10DD1Cd9n7O9ZWfe68+6759Ch3Xqzoe8NTz3SQh6Lt9If6938K7/lvf/f1jXA/wSbUmY/mf9o859rllO3jG3JtW058FjhWNdlV3zMUuFd" +
            "5zznLTd9oJsKx7FmqqVroGtmpZPKmCl8lP47v6+SJCuVsUzzmuxZKnV0ZLa1jMz0lOY1FGQWmbmRwpqK1pPpe6rhoh1v19j2UyeVoie29PWFhcys/qM/9nEn" +
            "mr5krKulFFayumBTObmqGmbX1BOPXI2NVC2NB57zvrmIZgodh2kZS62YKJw6Z9fy2872pomWto6znupYCT3JKnV0rMxMdVMrupapqRV56tQQ9blcp2oCy2wr" +
            "LT1GW0rLukXWVGpbc2Rm6o7zwtAFpZkk9KxMJbmkZ9f9WkNSKViz+snfkpnHXCZi7Ja+l9yJe6llWds7SxNdLYtomOgY1h60hrZ2WsVM37GJuZaGuxo+4yW5" +
            "ryic8Xx6xjQ+8K6nuh4a1wHst9ysPdLzw/LP/NxXfztv/t/WN0B40w/OZ3eL39vZTmnmNM7qpNI8KrZBbu7AeRdSYRFL95yx6cSBAzPzmOo5p2fNjm3rVaAh" +
            "VpZxEE+cs21cF2YiwjIqLnJHzxUzM5GSSZS1smJhhSNjnVqYnenr6cQz+r7sKx44dWxioWndWefsOWMDyUyWOobRt2al60MVFblZNxdKhYXCXGlpIVWeW+vO" +
            "2olMBbrteuAo+pWOL831g6lDy+jUmwAdefQ1NaMZw+hGWBgn9VRvEXmF/sZcX1RdYBFJtzanNdIyGkpiVXMeLrmi4zQda1hKOjbNqpyphW5sOqtjZBGvxee8" +
            "5uX4pNe95DkvxYte0fAgJnqxJbeh6cC0bmwUsZQp00bMLXWcsYo7oU5eNcystCwjqzdqm7qKuOhiXJLqpkfTKE1jYqHhVT/sit90oO81L8l8Jd51aqotpbnD" +
            "6Gv6clqG1DJbLf8Tf+ntIrQV341vgIRX/cbnl//R9D/sDFtpmr4Rn7DhVsr1I1k6VqQv+P0+G1laGfu8N/yItgeO0dHRccm2LVtGsZOeuinTk7vtf/T92lX4" +
            "TaYReVrTjJmkkfaJVC/HV/UG4VTXUldpYCHXqQ/prhr5RfcdmlQcZnv69mopXUPSMU+VpGKSuhYRGl61o2mQGkp5VPiqKvKR6ndRcuwdE4VZqlDqazLdOKgn" +
            "IO2osbgxqM+Cl6n6hnN9y7oDnXTsmpCy6KUnactTbe3UUESulRoiFpYakdLKRJn6sawJFqyjpyd3ksKWI33NqvUca5YOU9UzO/KMO1oeedGOsYmmbavqJMGe" +
            "t5yYpYUiTlywaVL7ZhqaaRmtGGkr3XdGX9fIIGapRKuiTUtONWKoTDOX04bnzEQ0DNK+ln6NNbnsM553w76ma56T4pveqV1kld70+bTygcw89azkP5f+s39x" +
            "+TdqRtF34RsA/rZXLN+2ln2qzLoxtYgLEZqWUZoLHaEX5+04cWps5A0X6whXR7KDiz7lgp5ZLKJlWktzjj204UJtP8mrAHC0NDWMrKLCfpRxrFMlaaJhYSY0" +
            "hBSFlXO23Ytf9pGxiROFLbu2nbeXtmJb11BIRmbyOrW5Fx2lhbbP2nXJOefinAue8ZJLrnjBc8665EVL96R03rPGkkpmNIq7tjUtUxFNhVwRQ23z1NGqkjZR" +
            "TTOadQRirS4VlVpWFpZmpjGNZQ1rLGubTeVEbsZSR8NMckbfwEZMTZSOHaUiMmNR66vbDmIaub41ZxwqPLC07rF7jj1y6MSxYxFj+xouy6PtWaVHFsRSKGOR" +
            "1Kf8hU178dh9pX4MohV5tPXi1JzoyNOpgWFcj6u2YlfHAzOhY+hsvOATnvWOWzLP+RTecssTh5bGmMbZOOcdD1JTO61Mf3P1x3of/bjf/qvx2/vr3vZTefq6" +
            "6+WLdKIjYj2yGFloGlgo4gBXYj2O48S+sZf1Io+xuYazzvuEK9YN9d11bFojvatM/rZmzUTIohUDLU0dAxtaUcQqSDGLiJMozSLFPPJoRBlJO87HetyLb7hv" +
            "5ShNIrPmfP2vS7FtaKirkKwsjWobzVYMTDxyUyni0EOPYt9YRQJ66tgTd0yszN2z0rSjRxVQjoYbuoYKjejVKJgK0LiliCxSVJ+aajZzSPVCMVlppnaoEe4R" +
            "UW/wVjDfrCY3N0kplvrOKbRtG8aJuzKLiFSlapsasdD4nxh0LmmZODB21czUXEUabWlom7ljFVt6kdt14kCZejVCprSMUFro6dqIljuSjrAvyUxE9KOTmOul" +
            "PPa8Zk0rwrqxe3pJDFyKN1zxlnt6LnpDxy3fsK9QTZ/2DJxJ99xMjdRMLG4s/rX4zfn/n97H39UBMPCBmHiv+QNxnrnHseGKhZWkbRJTs5TbjUs2PDH11Mob" +
            "0ayRsUvnPG/N0sKam96uUSSNWp322Ja2jkxbWIpUyA1lDiPVaf2Gol4gT6m5/k1ZOuueb8bdtIjjtIi+PRfsedFz9mwbaFvI68zJ2Il2DVRf047CfWect/iW" +
            "h9DCSqYwlevpGTn2KB3qOFtL5UopmulOtFIms4yGtqWOljJSrOI0za1F39yTKgptUXuSmxp6ujWbYaAnxUBXEpUfLBXRlCxSNaBaInoaNlzUsxEpVe/F6r8N" +
            "vUohJLdyinW7dsy1HLmkaawhi3a0Yi3akaIXH8VIVzO6du06TIXMOBZW8qi6wqWVtn6EJ0Y1dKtrJTfUk4zNLWKpoReNmLrv0G335dFxyefiihtum3vW69bc" +
            "8gVPzE1FCo3I09DKN4RMmE1Wf3b0Vzt+3u/E1fzt/XX/hg3/pMbXT/90/EW7WUrpfiRbpnU1pC038rU0iAu+z9jMXe94wcLCYzMHvmLNWNvcLSfVOapmhebz" +
            "yK/7hGeUkmmdmEnuWxdpLcJYoSWvl6ffgvo1da3HR+mGh2kcU2w5Y8f51I9dPaFMZRT1JKOZijoD00hFTGR1CPlEYRr91Lf49oSlpSG3VFg5oxNdc7lBOnSq" +
            "YcNI30M9XQ3L+kiw4mJPNK08dSTpp3NCinUhk9em4pW+gZSKmNpV1qDGCkybpUa0LWOuqRcdJWkSF3R0THR07Sv16izUSqaZWtY9VsTM3KxKb+pXQfFop6UL" +
            "FaA2BomupZErcmM9WaR6HdAQCm0jXTMPbFq341hS1la0ikG9jEKkubEiJs4KIyfakVLmWdfjrPd8YOW816275ZseWUiKlGvopG3JV0RKekbF4ifL/+Yz6Sf4" +
            "XhgAnPh5f8TsF/K/mP54r9UySTe8FJcdVV5C/ThIpZR+0HNyX/bY1zRcM5O7ZeVdeT2lODCxpYukqWkgPPUlfVeNqjJgNNJCW27lqYVC35y07SRyFXW4qWHd" +
            "gW/ESRqZCRtx3jnnqq1IKyFipdCo8SUb1uIohVZ8ayqSoiVZKbWjoaFfWYJTIenKozQ0sOmBmZlWNNJS4UjEXnogyYNkrltZ21Mui0YszJzTTxXFotRUOE4L" +
            "S+PI5Wlk6TRaaRGF0mkMZGlV2dSjkmnnksK6woGOp85IknWb2vUxZKahkdoa0TG1ZpCOHcVTz9RL55820tHQlmlFR24VyTw1jJxaN6taZlYy7ZikTGaW2rHE" +
            "yJM6ejithLc2LGqTZShi5cDIyK360fKchRe94pLb7kmue92We94xFRrajiNLbdcd+42aLrFM5U8X//4fGv2rNa/7e2AAcOJNWys/kTaa/7t2s1DEw9SLs5K5" +
            "ZKaME7dT2+dcl/tS9b/3irkH3pFZKOUaVjUrOZMr9Osn/olf8hnXdYzrYzBmKNMiVrX2qGdlnnqxlIShB95zbB5zya7LnnHeemUxtLAlmdUEoVymry2LSdqo" +
            "ZW0tLV37fkGytF7vMjUNrWqgVctaBUfU9NhUO1Jamtu2qTRyXqMiD6nqm5lmakep72za1jFyO0ZOHTh0JItSkebKkBaKWEjKaCKPIiVLKWUi8qQ+Rci0ommg" +
            "rSStedVr2h7VTeFlrGk7ETo2HZunRSz00XNsaqQZFZWilFvqpcwgVSL0hcK6xxWTIi1rh0O1wZocO/ao/s2VrrVT+8CWNfU5N6o9ag23bcSL6ZKn3ja141Ub" +
            "bvmSUwtqDchaDNOpr5qnRnRw+kvFvzN4+C//NuT+v4MDgN/AHzop/73sQv6HK4tM7qJtD+UyLUemMUoTP+plefyiU1/0gz7roa+YyJQ4UtjUV9q0pzTz1ERf" +
            "z6HPK3y/zKl+NMztpEo+ukxiKYtqflwpfAYaHpopTZX2XHDJFZupQihmFlaa2rJa1LaMwkDPMpKWlHrGMdTzPyhF/ade1kOzoSHVpf5v8UyrCdEiZjIrw+jU" +
            "UbyVnlGqSoxVAbLa/3nL+x6bWFXZ+5imRgqZRYULVFrI4lsO31WsUidWlsqUR5N6LZLVnseQ63iiSK8Y1LP1aSqjqZlyPVm0rOT2rQnbfkTD1NBKXq+BKhHg" +
            "Kh5Z6KBdV4CWlZs5dWNkXVQ+nnQa981drDeEc30XdBVmHlvZ9NhjLQ1h6QVvuB77vip3zht23PVVt+S1g3lZp2y/4knqaaUU8w/yP9W79ZFvmX++ZwYA/Kz/" +
            "zZOTH88u9z+VpWWMdaw5rDOboW0cN9PQD3kpncSXnfpFP+qHHPnNWnHNpi1DW6657NSpYc2fS4583srrnjdxqu3Emm7kqXCalrFQWEZfy8TQhq/bt3Rs6aKL" +
            "nvWCZ92NptxTzbrHnGorbjsleZzIZMLUrlxm38xWLfWubPEzVWa06hxUT+FdI+HEvG43554aahpTs3oq5dtpWkRmbOCyX4qvOVYKrVRoCRt6trV09IimTir1" +
            "NBRadV+6IIVmzJUVuj1OrBJzU1OnRp74TUuXa0h7Ecu0iFZ0hLaG5Gm6YAc9Z+JzGpJKql3BGTMLf9dUbmnskVOZY12FhmF91Fgotd1z28qOTGklc9YLztXy" +
            "wmpLpOnYTG7oOa/6QWNvGTvn084be89HUs2zCGGgmR461JJrxniU/uz5L9z/+2R+/q4PAP5bP/7mF//txX/Veq6Zmm5LXvNNSw0dbQ0Ld3zRj8RnrHzd1C/5" +
            "nB9Q2DfBAB1Dey7ZteXEyKZDTR2bDnzRU9/nWT1LJzHFwthSmZpKu8oYm2i76bGpkcJll130qnO6hpKVgYaRgbyGeRUpq7NGVfi4bTNWLio1veKZOnczV1Qw" +
            "95CSeb1+mGi46amFqQ2hpbSUGXhSm2ZOUTqubcJhw5F33MWWbediI23r27ahET0dLU1JI6qpk3oVkmr8YAgtUhX8KCNkZk4cedNX032ZrrO14rsbK3kqlDGo" +
            "QyW5ppGp99KanTjV0rOwqIn9PbmRQc3AaNa1nDy6aRW50mlqKx16YGFoUNt1NpyR2XTJyoN6KPYNEM57wecsfMnEpjecs+9rPqxtanO0ta1buqHQ0I3ZIv8v" +
            "+j914Gf5Xh0A/Lh/6n8s/nT25/tby3TqA/OomJBTa55ox31jbZ/1SaX3zH3J9/vDftMjExS6dUPorHBo5L6hQ5meLU+868A/4QWFgbFpvS9TONQ0t3RqzciB" +
            "I1MLZz3jOeftWjipLfaZpWaNHQyL1NWLE21NXWSp465rUVTeRM/bqVEnlTWgsqovUxDVyfGDumJSEHMDKyu7nlYOBN20VKZWXXMZ2PS2Uy+47kVnnTHUVmjV" +
            "erpZvSc0E6nQiEqPOtWspx9zI10R1U5PaKBvzZodc++6o+UfjTWTVK1rprEUerrpMErLNIvKaXnXupGZrrDUgSgMaxx821SFYhxpKaN60vcjc5BuRrLx7bg7" +
            "K1PPumAo6Ru5q9TRMrDtGZ8w9paR895w1iNfdc9JzYIbKO1qpvs+0tBITfOi+MnsJ+azL/K9PADop9n/K784+ZP9QZ4m8Xa6HntODJwis3JPz47rPqtwy9wX" +
            "/H6/zxfccmxi6ayLBpjbcM3X3KtpEz3bRh762wqvadaUy6p/sKxq1qkT6+nESYws7HjGiy542V3HGua1EKmpa1o7JOdWWnqkvlY0U8Ncy9iBsdK+rzpvIllp" +
            "aytS2/Jb2dTUkkXPwrR++TeszK3V5J6Fnsq7tbKKjpmmTSc+tO4f9Tl7Nep2YapT30wTPUVNyWjKzWuMy6pGozzRt/BEp16BLBW6cuz5x0y863Z81WetKUwc" +
            "GRhaoBfNlCuqdL3CXLNeB2W1Q6yo6/8jhSw1rMeJrN68DW09DU/djok9wzoEU+WVxpp1k7i0rS3X1ve8F1z20JtGNr3mvH2/5qGmtTq31dWVeeymZQVAL/O/" +
            "Gn+qcfTX/M5fjd/ZX/+Wl0pfjWHjM+3GEo/jonNaltgWppZGGi44a+nIxInLztaUm5mGdQv77jnyvncd1xQ0+jqYuqtwSUtuFhMjT6xsJVHl4m87iFMt1513" +
            "ydCJkZWmVb3r0TFGW89YGT1JLxb1Fuy6hqH1yKysjO3Zqvn5oZW+dUTXS6VlUEbLXceadpwxqVYiWpZu29U1Sw29imgk13El3nLHa161bWqqZR7N6MaigrVo" +
            "1g7IlpXMKlIdSgt5ncIfWNY+gOrIrzoZmadTQ+ccO4ypYbpsYpGyCEmkZF7be1sxcygk52JmS1umnTLdmvD2vnA17UryOFBamUuV8s+RG5b2DHTr6EaqtR6l" +
            "u276wPs+MDKz6QWvuuK2D9Kp8z7jbOx71/tm2vVpRW5g3aN0sy63rsz/Zv6vFw9+xnfiav5Of8DP+Gem/uzsQv4vNIPMTVeVVlrmxnVb9WZad81nYuYtHzj1" +
            "/T4u16ipyb8okxkpPDbTrPZ7NPS1nHji7zr2Q84YW4tZGpg5jaaZhoeemqaui67FM66bO5AJK/M6pjvV1Utl5NZSla/MtGM79S1imtqK6Fsaa2hWIh8L6qVv" +
            "oWduqqi7r6WphYWpWY1mz01lWuYyHV2H8uiaKW049r5tL7pcW81WKas0U5HqCs9SrrCoHcrdiipqmVrRlMwdStoqZVxbpq3UkGKV9l30WRPHvmnNQCtWZrYt" +
            "okFqmzryopZjpbFfMtGuFuJRGCgNtLXqUvwqlmbmNeO5K9x1X9iypq0tV+rIJQcOndY4+YkLVta85KrL7vmGPC74pD376fNxsy6rVkec65oO3Nau35DzXyn/" +
            "eOPu/8kvfEcGQON3/iPe9fwsfTm90niuFYWJmZetmVqYaxhKjhUaLjobEyOFuy45b27psdxddz1xJHkiM9BR1v7gygU8cd8Dm7ZrrMpSGavUjcIDp5JNV122" +
            "Hs1amFrdmC1NecpqKk2KXgUuD1YW8SCe6NnUin6tqDvWt2dSd4GbSjnyVOhECGUM43Ec6brqrJNoKTX0nfjItpbMaRItvZRH17NuxT0veEPXwkKhEd1q0fut" +
            "A6naKj/QiRTVsjkSY2VUT/5KDJ5p1R75lVndHmiauyLFfSNlXJOZa9S87NM4UtqOPYWZzBfjlqceOrJf133uuee2hr7Lmpoxd1y7L5vabvtIsqFroKlr005t" +
            "pi+sLCQTx7oy+17xmuc88G4axzmfdtZ9X46bjs0NjOXOaHvOoQ/SVEmaZ7M3/dHWN3P/Bv+gDABe1DnxlfLjzauZIjG1Fh3HwqY8FdZN050oPRPnzJ1YeeSy" +
            "qyae+kgYp8LM0yht6ep4xjPW64Obrq65ffcMnTU0izIKm7HnQZxEHlnsuuiqM1GmkSImZobaOjqpoaNUaNiKbpQ2zeM9d/ym+5Y242xUHsuuAwc2bdcV9KF1" +
            "TW1NzciiraUXoWnf4+i66KJxfOsGbbgvGVY19kgmEfbw5dj2Q85bOali3KmIgUwRKzNtFUKxI+qcVIc6jNCKlqW5cWI7Go4UiXAcXQ2HVTBZeCYOPYxRajhf" +
            "W3KWcsdOiV1b2mZRxr5Mt/YyVtGSliw19eW2oxEzydxcQ1v4wD1DOwa6+q644pLz8voga+RQ0kwNeUw844ddc8sNuWvxaVvuescD89SLJNMz0NPy1Ntpy0yW" +
            "VjH/qPyx2S83f8f3fr7DA+B9n3P0NPta/kZ2oaGhiGNrsZ3EiaSHhcOYxaaLzpg5tXRoy3kr9zyuedARmzbs2faCZ2QGdpRm9Rx04r6mM1Ed/myaexC5sO66" +
            "c3qWsRTyeFq55HXMtGqcU0szhiZu+UK85S23PLRuw6ZW7cmdmlrzoZGRIzNPouo2L5w4MXISc1MzB3pxxXnzQFrqxdwDmTWhpS03j4GL3ouHrvuY3NJSlhq1" +
            "AilJMdbQqY+kFpZpGVE961NGnbVZoq2DRUhtDVOFbvTSLLKahNGPsx44NLHmrIlJrMfSyDRYN5RZxNzAZ7zi4173uhc8n16Oj3khLgvHBvrRSaVFrGziPfs6" +
            "zhpo67lq18t2ZHVkXa2CXVrox4t+n/PedUvpUrxuI931JTfjxHFsOKMh9HHim5XrJpUxu736E+s/1/A3fOeu5nfmY/7v/kX3vjr8V4r/rPW5Qm7hK+n365jY" +
            "cqKd5hGe+LLCsz4ueTs9NI9P+LSFd+xbaUUv9azFeQ1nXbDrsQ/smDuuD2+O/YoPfTquuGvuwNJK31lXY2hd4TjGMg3NGlibaUu6utG2TN/wkZseOjE20bNU" +
            "6GvKa5DfXV+vGw3NyjwT3zrLLeX11mZXU9RKubGGzKqGoHSRiWhZtxljt3Q9Y92kqr9oSiaRDKvjILmWiYZWWmmkFE1J08rCXMtKqSVFnpby1JDMJJmUJpqJ" +
            "llUUHnvG9/uVmKQ7ntG2cKgt07CsAV9FKmPqml1LyUKeMv20ikIZT5UpM3SktNLx2B0n1qxrySoVqm1X7Fn6wFe09K1sKlJmx7Nes+EtH9nwimc00k1f9oGR" +
            "ro7SzEjPhgfeT5X7JsXJ3fgTF/76gb/mO3k1vlMf9E2fsnwU7/l+e0VqRUuKHWtpbIq5PMoIEwsXndeJJzFKD2LPi+hYtx5dbRErn/SKC9Y1jN2WTOrFVMPE" +
            "sQeaXjBJh7GwsOG6La00dlQtYaMyE3fNkVek5hj7oi96Lx7ESSX+MdR11m7VddaXqoyPVCN5p4pY1UXPuYW5hbA0FC5bSwvjaMYymgqPtA2NzaPU1LYTb7rj" +
            "Vd+H41RqWlbwwVjJEr2ojr0yjcS8nvhkUaFCWjUCvRR1QKHagFxpaZvWlc4ypnWyfpHGjnRta8fKaYxjbGHLRR2nsXBPy9j73rXvicceeRCH9t3yxFmXogpp" +
            "3Il9cz3bhpqStobcZ13VMDUw96YVWoYuesHHYstbPsJrXhbe9DUfSVFqpiLamk7MTH2QVnrVu+jJ8t+c/vcTP+M7ezW/cx/11/xzFr9R/Mn8v+ien6aleTrw" +
            "A/b8ZlrFst5R+NBE8rpPavp6jHzJaz5ny0OPjSO31NbRtjKvl1/TuthdNU6P09P4Ze/Zsmem45w9DfP6wL1XJ2xCw8BKJ9rW3fEbPohH5lZCX/vbzLe5oYmm" +
            "03QYQ3t1K3gqj6VS89ublCwkLeoucrJrYq7UQ+6shnYMJGFP6YaOl/TSRGZRTR5SGQVmUaZeEtWeS7XvUlaU0rrdllvpyNJcbhBjy1Ra6VpZt6+TRlG56ZOx" +
            "cOT1OPGBt1LH+RRRan3bJD8UdfghOapbv0kvjbEuaRtY2PWu2w51DW0YCLnCyMyOe5qaJprmOk4MDZ3zrGfxVY+d85znhG94Mx6nKlw31U6zCC097zrQU5rF" +
            "clT8X5s/tZZ+mn9wBwB/zR+0+rlsc/nvN89lZRkz77hkPZ5K1uUOtTwwNfKD6bUY+ooTH+r6dNyWeeTEwtw7RrqWmt71yEzXXENYtxSRGXkoxRWZHef1ZHW6" +
            "qBJxNNEzh9jGm77sQ499q3zSlszNFNb000AjDtKpUToT/5gN3XrWXp0IN+uK/EqSWfrAFy0xjpGVkLtZD4s8krF1DQ1vmXvDhkOluUgdooiVUdqs95cIpbae" +
            "lVxfoZQrY55KYxGL2sLwMC2Epr6OkLlqGZmn5nZ0JD0lvs+xB3HTuVSkRnW8FnMHAi1tKwtRVSer/++pE01drdhMT9PblcbE0EBPXpOBOmYOfcmX605Ez0I4" +
            "63kX4pwTXzW25mMuW3nHuw6JLD2xXlXzXXHqS2mupZdSzA7KP9v4S43ir/MP9gDgF/yTZf6T2Wz17zevSisfxVOXXYjDOlcelpUPOF71nJavOvJlh17X1HNT" +
            "qemxGzUcduSRrp5+/edrpqGmlqXH8SWfdMlFhYVxDR3sR8NMs867dPV85O95x2lNfRha0/r2yXAFBewm6HvqnlSHIFbatT67o9Srq4oDj51qCtse2rV0qlRq" +
            "1JqMqYlzTr1vy0u20kRLmYrIU7MOYxQWkjBIXe2YGcV90zR15DQKp6bRTKVFWimjVKakjerfm9bsuaJvqBcrDYWpcOqSj3nshm1XpJikIpKFU10tLaFdA68K" +
            "zbSqi5dNA01b3ncYc23nailIOFXUA+XQoUwDbdeM7bnuJetueEvDOR93ztTb3ndoLjePJOnYtuuhr6WlzFpKcXp38X/s/FSe/wz/4A8Aft4/UZ7+9xuL9BON" +
            "Z0osPYzP6XhUR4lbFo59xcTrLun6otvec+LTPoH3PdG277Tev+/WjrE156Q0NjYzMDFz5IZzusJRfQuKee0EaOro6rnhl92qp0Vb1vQ0axTgwoaudk3FX/fA" +
            "wgP7xhp1WK5Rb3PmzpiZ68jccWRoblS/E/rWPTKxpa2nbU3XbckrnqkJz6JiVYeuyv1YcdsmvpluuOckFjFRKBUqgWyojJdRlSHrqnxPqWM9Hrmib1Llker0" +
            "6gPXvOLr3oyeTREhaetoKFNPu1KGaMgMMDPVMrDhBV+Lj7BraN2eqzXB6KFjM137ZtraetYd2vIJL+r7wFva6XnP2Iun3vGBI091TaxZMyXW3E3vWkjW5DH5" +
            "aPXHe39jmX7W787V+M5/5Ife0HxveS/9YLkeaRliVh1LCQ0nGgqnxubOOW+zRpgcueBSmjiKu1XvS/Ua39W07aKXbGto6tRnmi2nbrinpW8gM4tlLZ5b1hOX" +
            "8A13HVhp2HLWroaWbr0j8oI9M0dKzMwtYsPEvC62qFOSSWFmoWml5ZGJoXOSYxMNC7mRYy1tQ337vuCBqz5pLS3knlaajlCnIkvtFFbxVX/Xr3rPY0dx4MRp" +
            "vdl6WrGM0jym5nXy6NSoRrwcG8dEac16/ZReM3VqqelceuipiA2Zp6Z2XCIV5k5lcduhYzNLY3OFzTjwyNQjYVcXF1x11ba2NS3jCqhuZi7TMDL0o97Q8DVP" +
            "9L3uOesO401vOjGqgWKVY/5cmnnfShikPFvcLX5s+jci/Rz/yxkAvOc53nNQ/qBh2yImSldtOKyfcaUwdWKh64IzViae+sCu56Q48tiJsUWlYvCsHeueccWa" +
            "sVMbxsqoIFZP3fJEGVtRVQALfZnCum3vuO2xsZ4dl2zWhZe+lSN9V615qCWiGRFPo3C+2jpU1iy4Qf30LesNz47bJtZd1arB4gVOzFy0LrztSx7a9DmvS06E" +
            "pk5qmonIKjNY6sZR/IrP+8C+kblllDq6htZS5ZrctOd8nLNjzabNGNq2LpOp2mNLLWe0pTriVq0EpnY8sh8NQ48tnZV0jSzd9bW4bd8TTzx0x1NrTrzlgbmB" +
            "YVSp3HW86DVX7Rh5ZCDXtCbTsO267/dpE1+xb9vHXYlW3I8v+LojmZWmhrF2WteKR941I3UV2fRe+WPpr7d/F2//36UBwPueU75V7sdnm+tZWsrd14uOsbxO" +
            "+1RH6k9tuOqShX1NT2Ijnq/NK+s2nTE0tLDnh7xoO7ZkPorDmEVDS0NLofKwzC1taNYnln1DR75u3yMNGy7YUnlj+pZOzK05a9dplJHLHXmka7ee9WdpQGSp" +
            "ypKmaGtqa5n4yMy6y9bMa5vXlhNTz/rA59019Al/wGUTMw2rlCkjj2ZUz8iGXpz6ui954FjLnkteiFdcs2ErDfRrdOQwNmo1aVfbQN+6i9a0LWOaMs1ou5yY" +
            "1A2vFDPzuBwdN4yjZypzxrq+kbncbuxZ09XR0nfBjjc90okdA43I6orjC96oB1rHTSeShqZdz3jGD/qUfV+x8JxXnDf2oa+4X79xK+Dweloz8CRuC5E6VjH/" +
            "sPix+BuRfob/5Q0APnS9bHwj3So+3drqpDwmjmOgpZBqnnRVkat2n6/o2TdxrHTdhTpc1qy1a+uu21KYaXs3bupaaWkqqOyFHjlSWJPVcKm+t+3bl9twyaZq" +
            "GbpSODa1su45zZoSWigdOWdQ19oHerpyTR0hKaL6yaaPtJ1zzcRcbmViZejAB97V9ZI/4EedE3X7qqFPTHVFxTuKLO77vKfGrvqUV10xiLmFiVlkWppaqR2Z" +
            "hpREWBOa2vr1JKs0VkjYsF7XfHKFMhqaznjsOBoK4ZIdTWMjK/9YfMpZZ11zOc459mHMYs+2niwymawG1rTl7tp33z2PNbX0Ped5r3mm9vy+7g1bjv2md33k" +
            "WEVByqysG2i5FR9aKbQtYv7l/F+d/p2Gn+V/mQOAD1xMX3rn6gc+Xe42U0SYxSVrSlmFJZEpalvWRZdsGyuceOwFZ2Q1r2BsYcfModvu+YoP4kjSE0JDrpFa" +
            "WpEc+siHChecNzB3y8hI25Y9Wb2x2RNyczN7rloaOzCqImSmbtp35JGjuB8PnHhi3xMPHLsXJ07lToWL1h2nVCuPijh038Q1v8fv9YKGfcv6No04jqSpoymL" +
            "sO5J/KZ7RnG98qJFIyZmloZ62oa62nqVHzgy/dTRiI6m3ELoKrStkFfbqKkXzapCE6VCGXuOjC1i3XlhGsdxEA+iY2WhdN4jX47D6No1rM6uo6FRT+cWbnvH" +
            "DV/1vmUlU3XFqz6h5WvuaPu0F2We+pKbpvXmcNKzpuWCMu44VURD2yIWv774owdfPOOn/W5fzd/ND/8f/X4/8zf/0Dz+fHo10lLphue96H1jmS2FIz03PdH0" +
            "sucNfMltE7/hEz7ptp7Hnjp0031zhKlkol/nJMO2RX1GysITI3e96LoHVarf0IaZUtNGXW/J6ylCz9hTHbmlzNx7Uu1/rzL5aoZEQyhlSXSUNg3rk4GOnmNP" +
            "ndj0KT/oUiriobIm26WYpSSlPGhaKlNFQroRI9d8PLZSxyqVkWnVbLlDlaGsJVdZjkV1RLbQ0DfVtKeFExOP9G3K0yxadbdrYeGMV/xaNJR6Mid1gOKJmYYH" +
            "Pu8Aa7Weo8rpjE3r/a2llrkmzplr2PCK67Y98J6JgU+5pPSBd7xrrl8fAk7QsmuZPnAqlxFjy19Kf7T9zrq/6nf/avzufvxN/5R0O/tm+el0ti1ZmTqKrg1N" +
            "IxO9Gvw6caLtovM4NfbYuufqgsqJE033HTqOiqa2ZqDpist27VqzjLxeE4QjH7lnVL0d7BrIa3pC5d6dWOl5RtfUoUxuIDfR0bOpZ0NfS0dTt05RtnWiHa3U" +
            "i7Dhkg3HUeBR3IpDOz7n97noNPZNUopCrmWhHbSjkOvJNbTi3XjLQxtetpY6FhUsJLoyq7TU1qihi1kNG+zILUxTNzJNC80YRCtWMYsjpb5Nw1hqyKOhrZea" +
            "5nE2VmnT3NVIHmkLhTOe2vfISt+6gaELno+96EerJkMszYytaqjjytJL3vApfe+7LdnzCRdNve0Dt2pg8ELSM7Bt6L4bVpUYKhZp8Xez/0PxTu93ffLzXTEA" +
            "eN8rDu+0v1q83LjctpSbiFivC4vqavkiPfFUMy46r+PYwj0nLtozEx5LmpYGTp0645x1W7ZdtalpqhULuaG+vqaxIwfCpjUbKVdaRkPHmnk92HZcd+yWQikZ" +
            "pYVr8ZxLnve8a15yxUXPuuKaiy55Li664JIzMbPpfFW2jLtxz8RzfsTnlJ4aq1RBCyPT+h0SdbBtTcfIu/G+pZc9m4b1GcNKSYRCR+hoaEYWohkrQXVSEf0k" +
            "ci1ZdFKmITeuyNUx1LOKVWprU7N82lZWrsTK0poNJx65ZWRo06aONXvaLnvDC9ZN6zdrMnaqkJlYedknfdbI5z02dMmrdjz2FW/Zx2Zamgn9KAx1fORhWpiR" +
            "ymw6Lf4f5b85+/C74+n/XTEAeM8fcnA/+/Xikhc6WVKaO4k955X1H6BMawpPPSU2PZf2TMwdxi0XvaZUuOfQyJG5MzZ1XVK45lOet2nlJNqm2pp6Mh0NI3O7" +
            "PmE9ZtXxfrTqZXdb7qqzHphWoMIqfuB6nHXV8zY963K66KornnfNdc/Hc+lF5+JduW27dTHwjtyr/hEfk6fjmJsK7ajiwgOZeU1MrU4QsnjXjbjvkuvOGpqm" +
            "qgg5tZBHU0srtSPVmf1SZpDEXFOr5lK0qwV5zS06lbRsO+v023mfJSaOLa3rxYdKj912al+z3hVq156vMz7jkr6BttsWFpp6eloG1n3KP+6yW96S2/Ci5w3d" +
            "9nl36z28A0cauppxQZ7edWhurJ3E7Gn+78Z/0Hz6t7zju+Vqfjd8if8cv//95h+Nw/QvdVop5SE9jjVbtf1xwxSlA19zkD4RFw285Xbaj1/3cnrJRnTdTweW" +
            "0bGlIfeRay7b0LAdr/nANA1jriV0NbV15B74my6mHbvG5mkZlXl4adezHtZd5SxVeyWlmxYG2uZ1K7lQWNOI0NCM5NRNLX2FkQ891U6f8EOx5sgkckVqWIvM" +
            "TJ7WKs5Z9NFGKNx0Mx4Zum69xg22Y5qW+jXbc6WlEFKEblpaCmVq18G3LikL1p2KtBG7mDt1MwZpTSK1Y1rbWsaeeD2e+NDYUs/Q2dovE7LaKXxJblJ7Ypae" +
            "6Oro27Zuz46PCV93auWs6y7IvenNyttQI7raWhrW08R7VmaytGYVk1v+1PSvtPP/t++mq/Hd8kVuemXs15Ytb3Q6lWLtqS52NGMVK1OZhuRxjBUuOKcT4zSN" +
            "Dx17xseip2M9+jWX7NCeXW2HxvbddD8yTWUtqetoaVsTjh0p9JwjODTS8LK+e8YWWonMyMRZ12JqWrd0V1EYWSlNIq85/vcc6HvRoQ/s6/usf6TexCwt9GIW" +
            "lVR1ZVHxfaKIMrIoY2jhg/jIsWc9by1lRpaxVCoiojCwI2owSorSKpLQina0NWs8Y6+WhExVFLgUC/PIpdipJj9Bqa9t4Ly78SVHGtbt1qK9vp4kU5qaaTlw" +
            "0w3vu+HQsZ6udVd92vNedOxNR9qe90k993zDNx1bONUwFE5iqK/tsVtO5Sk0LEy/WfzY2k9n5c/zDwfA/6+p0LPz3q/nxz6ZrbXSWG7f1DXtONGORaxCtBUx" +
            "9tDMnivOyuLEyB0Nr8RO9DRV/bCFlofe9pb3vON+LehcaTvripYhVAXEOIqjOI22tqWma66ZuqdaG5RReKLnfDSMlBqKVGEIq4bXPHJJV9sTUxdte8eB7fQD" +
            "fjg4MI12PYvONVSwra5c3ypaqk3KdtyOt+3retmOfn3C3HQcScQgFhqWmjo6kSls2NSsRSANZQwsLevTiKSZmnFGEccx1lC4EBuWMdBJg+i4Gw/jo7ivYWjD" +
            "hh3PeFnbtjNmdahv39Ijtzx0z8jC1LYLXvGKq0q3PLGy4ROel9zxtofCqHYfr0v2tSLFvqmygqbHKl/9/Opfm//Gynfb7f9dNQD40Et568vLW/kr9lqWqWEZ" +
            "E1lsKK0w0DOLpYlDE33nnI2+haX9mLjuWh0kTg713feg7jGdmDujI3PZNdvoOiM3R1Nf28QTE5u2bUrmHsp1TE2UUcYwhkYWWnUFZqvmgp7qRFupZ+SRwhX3" +
            "3bHjh/0ebUuFZiwsrVtXrSSqE+5c0o8cDV3H3vTQLF12UaalkoWsasfmaR29a8r1gqaeRjSDlp4iuooIXd0o6wGx0opQxMxY5qwr1jQ8ind8ybsx0baR+oYG" +
            "Bi7rxZZnbVtWDW1jJ07rfZy11HXPhXjNa+klPbd9NQ61POeTdSPvIyMTQw19mbnTGm2/MrM0T22rmI7yv1T+ycGNn/9tc/v+AzsAeNeltP/24Ffz3eyFTraS" +
            "R2EreoZOLS20Y5WqgPPMoUXsuBxrCqtYuKvjqj2ZhQNT26pT1F339A1suqDtWS+6bOhUw6oONjdrfOvEQx961wN0zVVMuFXajb4kWda0zUh5VDXzIgoNLacO" +
            "bFu556zPuBbhyCKSRqQ65lxo6+rIo4h+VAG4hq6B991wauBlW2lgEKPKcqmwSkEkq1jEIoooFXqG1VlEFDGLUqanI4uVMjVCShEidaMRczO75t5302/6pruW" +
            "1mNT27fCG2dsOOMT8TFX9I3TKOaWWtX0T1vmoat+2Mddlvu6Dw1jz6ueV7rjPR868kRLKXdYbzFsVNJDC0VKVjG/U/x7nT/XPPorvjuvxnfbF7rpDe19v2w9" +
            "fzVrM4/T9DSGenUOs4gsNuMkRjGJB6YGLsVudBx66r5jl1zUMLXwUFl7ZXou1XvoL/s+F+3ZMHMHC826aZXVB1gjIwdGTq2su2Qhj03NNItcrim0q/R8LORE" +
            "leI88FTL2At+0OuG5nLjKGNZL5gX5gqTamEtV7kO+0oH3vTUygsuaUXEqblFmsVEqYwKEj6wZi/O2dTTq6WhWX2LhrZJhROOqne2pasbA40obbnnXjyMsaYt" +
            "a7ajVy92GzInVvFGPG+olJnGN+SpHR0DCzNLXPEZ36/thq975LLnXI+zjr3pG255aMO60sTKA5ltHXeMJbNUys1T8eX4sfRXiuVf5x8OgP85cenl1K+uRumN" +
            "bC1Lq6p8GBs2DbUlx2ZWVppO3Ze76JIzSlMjjy1dc0lubuwE/VogN7bwknPaJhpG3jLWqOGFmUxLVsunK9rQ1FieNuK8dfMo0yT6mkqlRZTKmItqwiE8kGu7" +
            "4DUX65p8HqWOhnWdeoitNDGv65ZVvzj3oYdODDxbb2AukhjFQpZ62tEySBeiZ8tQEQunRqa1n7KehMks9fRtWLNnT9emRew7jGP3zDSt6cZWDGM7NqxpK2qR" +
            "6SqSdT2H7nrkho9MYk1bx55rrno+vt+rjn3RXS2v+5g9KW77mjcd1hKqJLerbdfSUR1cKYRVzOfpp8o/9s0vbqRf8N17xXfrF/uDopn+V/5M77lOWaY8Smfj" +
            "OU3JQWXqMjDW1rXnoudcNXXXew7MDHzCmofe9lCSV5MVj1x02WUDYepD37Cyq5pEXNQUnjgyMVI5GWcWcsPUjbBhM/WCTJmmllqSQhZNyVWHvmFo1+ueM9NR" +
            "ppWhWSRV3aWCV83QMJEb1HjbjvAl98w845nUpcawLFWAxEYS5+WWKYtSN06lGpTelVtpaVnXEJqpoXBi4tBHTtKhcYSedix09GQaznhV26GphUNTHCtd1K/N" +
            "m2U6iYXzhjI7rhjYsUgfeayRzsfzLgiP3Y6bHqWxnlUsrJvVdvp1H7htYqFMDdMsf5T+XPzFjZP/xnf3Fd+9X+0flUX6ofjx/g+1soUyuoauxwVPPZGs6aQb" +
            "2tGpJdgv+7RdT73rAxMN6z5mzT13zU2dmntQd3p7qXAUuRMDuxb2XLSrbWZfct8jK21hXoPETy2lJPo2XbCrSEuNioYZbNr0fnoc573i9SSWxrLUtGkalTxj" +
            "VoMH5992gBWaxtaU9r3pofNet50WtYJ75jhl0VWkMjo1sHZTxyS6SjOZfp1IXZcMLBylOx479MiBaVpFVWgMPZksSDrO2/Kcs0r33XVi6cDYPWtVrkjXdTes" +
            "u+SMMy4768QtD1NoecVlA0c+cDfGDixSyzFym7XzoOehpxHGqZTFKM2+kf149vPd4q/4br8a371f7YaXze/ELxaN4sVWr5GKWBg5ioYNJ6oZeTKNXMvIzErT" +
            "OecNLCzMPZJ73iU9fbmx3IFeWvjIU7NYOrGn7Zw14VXXXLTyRG69tjxWGMaujq5MbmLikUdxGKuIaMZarMl0PfIwdr3iJY2YoKkXg5hFUU98ktJIx1xSJJqx" +
            "VGjrO3LbTR2vpqGWUpbGMTdNSTNCVu3u6Mcl25rR0tOx67IL9mwoPPGhr/uSX/VNX3HXqdwwejW0tqWtkKIh6Vm361OuO2fdyiMrY3MTC2umNl3wUOFlz/uY" +
            "a5o+csO+tis+5hpxwxd86GEcmZjX9s6mTTtGxm44VJpI8pjO5v9d8a//vl+/m/667/4rvtu/4D8hevk/3/q3Wi920jwyDWvxqpXCSCOx7U5kVrVZ5eMu2jPy" +
            "Qd3g3fKSC8Jdt9JtYwd2HcXExEjbFVs2hB/yhnXJQ1/0BT2HqqxNfDu7v0iVfWyqiKWwrYdtTeseO/EDXjHQtRS1tKhC++aSsVad62nJUkPpKHrapj7yoUcu" +
            "ei11tKtJVSpiqltb43uaevqGDg1jXVdu4dShex56YiSZWSo1U8OaVrRTBVVcj15i4lCuatm14/f6nF0zY7f9HTdqLOSBmbAtXHTdx1zV8ZGPlFLqei6uaHro" +
            "thuepIZVzEkTY30butatHNnXNFJomGbLB/Gf+gvFyc9+999a3xsDgH/R8774SX+q+483WlJhLfrOOKPlw7Sw5VFUbuCB6j9/xVU9h+551zG2vOSsMr3rrm/G" +
            "Q7OaGXfOmo5Tm/6Al+xYKHzdz8q1Vcdb2wbGTo3MU8Udyk0sY4WVwlyh5ZqPuaShZ91SoaGnLbfQk8vMDc1qu/si5cIyOqbedeJDTS85kyrPWFtf0xL0dWKg" +
            "oUxLRwoRJw49MKoy/SpD5bcmO43U0tGORsp1XXBFw1MrE4+NqyO++LgLNZH/ljs+sGloUDcq2na96pPWPXDXUth1JZ3Rjon3ve/EvmlqGMZSJxVG+loGwl0L" +
            "HRORptm8WP5a+r8Uv7T2PTD1+R4aAPxBid3W/96/0tkpylKmHXvO6hjruW1dw4mOlVZq2/N8vGxX3wPv2Te1MvCqy+be8qEbpujrW2p4bM0F56xXstX0jjx2" +
            "U7JpI3r6Zh6ZaXmgmTJNc5PIhTAzU9R0+yTVrYOmNVsa2ratW3NsrzZgLS00naSkFRXl6J6Hnnct9Q1NtAx1TRWR11yHlfsOTdIcS7NYyFMp04xOvSHb0q5P" +
            "v5samsqUuRLJS+mqpY88tB+rNDY1iWdM6s3eUt9tu9Zs6dnSk7viipXbjpTaLnhOx8ot73rk0EKhWdvpSw0DwzRyS1PPPIUU05g+jf9n+vOzu3v+Mv9wAPx2" +
            "X39Yo734p7J/p/lGO2aVzSQuuvTtzbihI4Vheqqt70yc97pzkkPvuW2lbceeyxY+cOAJqsLHQwMDIw1hqpsOrbkk09OPT3nG0vvecmLpuPI0Kmsdd6UC9W1+" +
            "85J6btypdHaaNvW0NQ0t6ypLodQzs9K2aeiCQbolS7OYyS1FVEaalanSUkoNWbRTVrObKyp1RwRh3YZCaSIHpZ6hj/uhtKWM/fSeL0TH2N30UDP6daTivAML" +
            "55x30SV7Ns1N64b00FnXDM185Kb7Rqbm2qLWYIQ1R2loLBlpmqRkGdO8/NX8P27+Yrn8Gd9bV3zvfNV/2p5Hz/sTjT/SHkaKKKTY9KI9+x6mLZsRKbmtYaEX" +
            "l2x5wfPWlO550325XNcrnq0JPqf2PTFzz46F05px/NildM6Wppfih21IDn3D53U8rquBZ2qY7NixQiazMlcoBPK6h5usaj1qo1Y4VU/fRSqjovq39GwqUzK2" +
            "TGWs5JbR1NTQQkPoaKUQ0UxVWlOKaMp0hNJ2nDP0QGEljOuNgIY/5BMGxsI9P2uMw3TPiTMx0LBnZul55111xea386tNG67ZMbR04CPve1wR6Sxl8lrb108t" +
            "h0YKCzPNNLWSP178pfgLzUfHfol/OAB+567LPqkYxP86+2ONlzpRSFGJNXbM0q5xnKSZ3EBXGUvJwFWvOOMCHrmR7jqKpr7LnjVw6rFbdaly25GlYyNrzmpa" +
            "WfcHvWrD0spHfs6hllLTwLZdI0ly6qlSyC1qu0ylq1vV+/yl3ErUUg1WmmlppYikqV9NXlJDskrV3lAZXR2ZMjU1I6v5GE0p9WpHWC5SUwQ9W7HhWQ1H7jmW" +
            "TBUWep6zpW2Bsbcc2ZAZpQeWUZGTLvi4V1zWNPfQU21P9DznmoGVm+45snRqalVHqAu5ro6mdnpUv+vyyjG2WP1K9hONXylWP+178YrvtS/8tn81hh8r/3jn" +
            "D3fWyjSLTCv1XLJmah5HqWPN0irGujLb1qy5ll5yNlJ67E7cdKwwdMYV66YeeuSODxyZYN2uruRU12s2deXCIw+NrVm6qOms56059I57lrXLZYGzBvoOjeV1" +
            "LX2JUtNcs0alh1XKI9U066VMQ1dKK00R1cQpCUVqagYNpcLAhbRnamRpbJpEoamvF7/XJzTMvOlLpo6sHOjoqxh4K0MNT53VtkohYqpl6OOuO+fIw/TYJNbt" +
            "OmNPz8wD97xnrFPvYM3lWmmsr4wdHKWlqUrTNzGJ/Jb/Mv3k33u873v1iu+9r5z7Z3XWZv98+rHOy21lmgst2160buXdmKV+rOlZOapLjcP0jJfj5bQe4bF7" +
            "Hjg0TW178YxzCjd86K5xjTth7FjY9khLZqppJVyyYWbPD3tF18y7fsUUR+Y6zhjasFDhGfc1qIy3toWlU6u00IxSrqUjr6USSaGTcg2rKDXtWTM3MU2UkVLS" +
            "thc7ejadpMeWVkY1jP35+KddlpnL/W2/oKvvoQO7llUDzQVz4YKWTRfsmcmct+XYoQfKtB5dZ521buqufQ89sEwrQyeRKstwoq9rJIwt9CRzjLLJJPtb2X/c" +
            "/eIPlH/U9+7V+N77yv+u911fZl9f/UrRXF7tDDJlasTEfUt9oh3VHsqJ8luaupj6yCNPDGPPZRetK2ROPfRAEVc975JzzhlYr/+RPDLAU8cK6441dJXmnvGc" +
            "bayseepNK5mGNV0ved1lpYWWurPlnLPO2K6f9A3VDD7s1I6DStk9VyqDdS+6ZlMmbOrU8++hnl1vxKueiUEsHelKIsbRFxYeeui+993U0NUxtdK3I7PpQOGK" +
            "S6657gUXXUxb8dTX3bS04XI847o9pftuuuNuHQfM6mdjQ9O2krSM3IGG9dQxNo+T/PTL6c/En23f+O++q5M+/0C+AarrX/BAt+MPNP9E4zPtdpYgi6GqEPiw" +
            "xnJUNci5lqS04QW7XrarbeRpeuCOZBUNm67a0HPgqbFDj9300DkdE2NP9VxLfSemLvhk7GmbmXvPm7Z0bP5/2juzX8mu6oz/1j5zjbfqVt+hb7e7224wk2WG" +
            "YLCTKIoAAbaDhISIEEHwQKKQvPAS5R+I8pC8Jg8gFAkiBGQgIYMySMYMEYGYiNkE2+3udg93rLnOfM5eeahDBilSlIng7vu9VUkl1dq7llT77PV9P2a8kp9l" +
            "D+GIf+QfSEkwRIR0eZDzjHma23isWOHS4wyGM/jMOaIgZkxNyGWUy7wCZZ8rXMHXKcqIgDfwoHSoifm+PsECj6kcskmXPhXr1IwbjNjGIeWIBT4OIS19OZfl" +
            "AUJtY9nnGmMysWxzgT36WI454jZTYoQbtHWONqFjFYJIpAsWmotqmw4nJCxt/nz9e/ZTzs1f5jFe7JIX85d/K8dsnavf537QvxCQqSMurnTp0mdtxDvGJaGL" +
            "IcayyYKQXS6zxwX6WB3zAvtym5g2Pc5zjhaWGVd5nltcp6SkoMU2A3U54ZguoQg9YqaUFFzGV0sub9KHpEuhuTzH50jZoqZLzCM8RJuCZ/gyz9OjJCAk4WFe" +
            "Q5sZ3+QpMiosLUIu81NsY4j5Ln+HaM2EkhZv5KwMWFFzUz/PASNSOaDQISmuuGwQcIULnGkS8QpWuOzxSr1ISzzmTPQWE3J2GNCVc/RImXLEFSYkJBgMK0TX" +
            "4FhfPAxKlylTXdJFyMiYUo7tnzgfqb71/x1peNoAjR7HmPIN+mHvbX7XWjDi4RDRYZMVax/viBUuisXBYhngssf9XNItHDK5yfMcU1EQMWCLTdrMuM7zHFNS" +
            "E9KlVmHCFRyGMm0MLlNcLtHRGbW8lh67LMlIeJYpZ6lwOMPPci8BK2Z8g6eJWNDCcpY3ci/CmCVPco0WMS5jHuUBtiiImfMlbuiAMVfocJlACkoqLdjnmD2M" +
            "TDnWEdARQ5sJG2wypEufDhU5Q84ScahzickotWBD9vQeWhjJGfNPzJkxJyZvKMQeC43x6a8ZkswYU+GpI6WmspR4ZZ/Uj/hPaubzB9wZcl/sBfwF77D6997T" +
            "1ePFr0av8z20UI+cMTN2JeIeJsS0G1j1ggjLCcKKA56Rc7xUz+h9ci9jrnGblBlHlAy4xCt5kBlzClbAXBI8texTsEfJiooJIwIKKYi5Rk5ARoaywiWh5oSS" +
            "ZziiaKJbDjAMOWFOn0P6pJTMUaYIDgeseA7FNo63A25KrlBzJLWiiQgOfVJcvPXfKzlgPZmacIH7OMcGZwhxUBWWcsgxaWOe3JU9RnhScsILesAVqQh0Lj8c" +
            "10vokHMOlzZT2eC6HmHpAZnMic0qL78hHwn/7IXZa/kId47kzijjF3mEz+zpzzsf8F/hibGAGJSh7FHiEhOjxIT4VCzwCBF8Ojpgjz25RA9DwooJtzkgIaRm" +
            "iz4X2EKZc8SElAWHPM2KihmGbc7gY1mxzyWOWQABG7xAlx0s+/TZABRIEW4zYpeEW1ykTQ+wLBlzm7MEHDFjS420SEgaCv1ZAuZcY0d7TMVlSMVNtrVPV0I8" +
            "FsTMaXGRB9hlF19LUsZMmZBKRZsuA/q02EBIeY4jnTBlSoLiktGTCMOCmhCfrg5ZcJ0CaOFqzJKVievyO/XHvD+9tH/AZ7izJHdOKe+kL8cvqX/JfVdrzwBW" +
            "BEspG+wyZMWSFRWqjmQIASltIvUo5QJbjDjPNh0MGSfcYp8lORAwYocNugg1t5hzwBHHJAy0hYIUpBywzw5hk0R6zC49ao4o6LOgxNIm4lkuMaTmOgMqMgIs" +
            "DisKzuNjeV5bOMRS0OE+Dki5SI+KmxzS0i4hU6nZ5iwhQzY4Q0kGDNlmg4q5TthnhSUgIZIh5xnQw2HCATOWXNcbOLQ1llqFUiwhbVmRMWCDvt7CJWWMZURG" +
            "xgmZLZ8rP+V8svN89iPl9542wH9Lj6GeeY28l3eE97hUmhLhSUSfHj3GXFcHEYtQY+iSUNJVr0me2OIS24zYQsg45ogZKyweloA2bbbYIGWB5YRS22QIKxkz" +
            "5pir1NQoPQZ0cBHG3CBiRE1JxTGG86yfxmSMmAOWgBmWe+lRsa9jukTiYLAccpFdfErsmg2jFV25n2322KGNy5CcFGXBhIyUQgsc+vQI6DCUNsKUm1RMuc4S" +
            "j0RPqHUoy+ZMpOyATBlymRO9SUamHTHE1Cwl1uS681nv497Tlf0j7kzJnVfSmym86LXmQ87jwdBRZe3NrQjpY3XJrljGJHSIuIVDV13a5GK5wIoWI84w4hI9" +
            "PHJWHBNzQkFGTBcXn4guHRzt40vJipgF1zliTE1Ely41UDHjkOtYhihzBuw0aUJLrpKwxYAZM0rOMqKDUukNxrKmhHlc4CJnCAnxqJkR4zFimzYdfBISEmLm" +
            "xGSURGwS6hYDWrjiqDKVuY7lGscYhDEOHgWpgrIiokNNwS4dSTkGVA1QUmslscw0uaGfdT7hfs9Wf8adK7kTi3qILepW/dPO+81b2psGsZYQv4ntHkmPgutE" +
            "jbFe8NRDqCQgRhAi2mxykW222MRHSZlwwpwlk8ZjbOnRwadPn44aUgrJmQEdXAparDhiqTc4pJSILlsEzYxoxYpnmaAE9LjELoYQn5IlMUdYCva4lw59WmxS" +
            "kjcmeMuMJRlLUhIqDCWb9PAZsdVEBsQcsWLMbbWsJMPF131SaTEnpKurxp4/osSjzaEc0tEIlwUVNYlZZMUz/CV/6H6vKh/kN+G0AV6Megtuyz5s3uO/zT3r" +
            "2lo9EIeSmk0uUErMmAphg0wL2iTSxrDC4jbklS73MGCXPfpEKDU1J8y5yQwoyBEiBE+FkDN0BTp0CVAEJdOMk38BhI5wKZr7iYQDVqR0cRhwDxEQNIRMF5eM" +
            "Lm0ATBNUNSal4ARDjYeLQ0SXM7To0cXBklMw5oRbHOIyIdMWhVTaIaamZEHFeYRU+3KWfUIqTlg2obcVKxJSM0+qr9tPmr9t33DtJ7nzJXd2eW8Hn9cX7+s8" +
            "6u0EptYKxZc1WfeiBFg9pKaixYBDfDJJmoHjHA+Pc5ywwRYbnGNAmzYOIRU1GQlLxsRYrZmT4CO4uOLTo6U1Ph2cdSaE9BEMNaLSBGppwwZeBy26oColGULG" +
            "CiioibFYTaQEYnzAo8sGXQZ4tPEwCAVTFtwgxrIk5hY1Q5bq8DKOOcBlRYtYM3EJKBjpWUmZaCKJDiSjTa05icylWFRfSj8dPPGho0/zCe4OyZ1e4Hs4IQjM" +
            "q+t36qPB/Z4ntgJCDJsyZ0dbQC2VrsF1FQl1cznSkjY+PgtAaANDumww5Bw9IiLWcbS5WmIm1GQsWUhMgKfrICwXHyGUFjERAdIYyjsoDt2GM5njaoqDlSMM" +
            "lgiHkoI+oiEdQnHx6THAABEuNXNWZCw4YU7GrGETr4lcFRGVhvRYktDVTDrkauUcG1wlpavXZUhXb8iIhcaSSUx+LF9wPuV94Yn5r/Ab3D2Su6PMx1g60X36" +
            "buddwWUTeVpT44lHSIlPl5amDRRvHYgY4xLK2h28prIMKFiHkXucp8WATVx6BKzDBh2t15g9WTKmUpeaKZk41DhkzIlUpKDENpzidVD7eijaaElLcgocfLp0" +
            "aOFriE+Ij4iDUmIpiMlJmZFxwoL1nfQO+8wI6RCxYkYLq4vmlYOqS1vOayFzKiZYVKFNIg6JrCQu8yvmCfNH7lOz5By/z90luXtKHfMBY8/XP8XbvZ+Rs5EY" +
            "dbBa4+I2wbmQUJGQqFCIK20SeiwpGZIjOCRYwMfQb54H9fFpscmIgi0EjxYKTdrOOhjRAiVWS7FkCAUoYnHwCdeuMnUREAeDp44ISq1rX3DCidRMKVRlSqKp" +
            "GCZATKUOQ4wca4gnCzICAlxyzRCEipDL9LlCTLs5dLfwNSEmlcyUmh7br1Z/7TzRvhpUz/BV7j7J3VXuZS4ShcUD9nH37c4ro5Zv1ZbrwV8JSMg5T5c2Q26w" +
            "kDW/PccSMGGIZYHBJUJp4zBnSERJwg4ZXQSfgGEzTtxhhDRsX5eAQmtZA1FrjFopG0M7VJo2qdaWgpRSCoyWTFixJF5D7iQiZ4HHvJnzV51Ts4XPDVx8LJYx" +
            "rvRJNGAEKGc0k2OOcQi1RUDBkppUVprOq2f4ovMX5pufiz/Ix7hbJXdj0Y8iUmzrz5jHnIej846rWgMtjLiUKCG7jMhxGEuLYwqm+ATUWFwKIpQBKQuGtJlT" +
            "EOHSUSVtLPNWYtpNe6xpBBtMEI3w1nwwgQVKl5pNXZDiNll0eUOCTDCNVX9FjhKKwZAglKARXfoklJqRyAq3iVs0GBmxrbdRfE4o8IFIAyqWKKWszKKIr/E3" +
            "8uf+t0cnC/vH3N2Su7Xw9/JlXhLIZefN5jF9IBx6rqMeNRYfpaJHiWGHl2PkWWpcxuRUWGyDEipxaOOQ0wL8Bg3XZoEQsRKXFgL4xBgqOkBOHyjXqFRKwKfQ" +
            "ANRSEElOD0tBjcdKS8nZIiChJsGV9fHZZ6EJPgajmXjqiktIQMycTUJZEegEB9GWKI7mFNTkUkpSZgf26/J5nvSfs+X3+QGnkru7/EeJWA3rl8tPmjeZ1wcb" +
            "AaqO/jC/uSCRLVpUjLiXGWNcCmZUDeYiosMlxozp0tZjIubaZyWWgFrK5iFot6FxOZjGPF8iRLisSQBnOaPXKPAahFOfpSqGXBxSutQYXBIJiEjVpydjXdPA" +
            "OmKJ8dc2embAnIhQPPXwmGMBJZaMuNQTvl39tXzRf/Zy8lunv/vTBvi3eisBxaD6CX2zPOLd7w18J1JV1VwsLiEZSocK5SECElkzxGpqNjRiyYIRPwCGmoto" +
            "n0oqrBg9y1SWGC3wyUXokZHTwrDgHEFjqdnVHoesj61rYkGqbZRSLCKBLunjoUScZ8ySkoQhDr62mLIEOcZDMGyyjnPMmz9RuclIsvyqPsXXgqc6z/bmsxdV" +
            "aNVpA/xI9TiupAP7MvtG96fdVwc7ge9QW0OxhlFITUqfCk9q9ljDp/tMmJNRk1BpJY6KKG1KSXVASksssU5osYGVnJj1IF5I1ByfHTz1KZrsUL9BnbpYhAmR" +
            "9NRjjq8qeyzwmmdLbWYaN1dlPpYOLRZ4QE4qipWkyqbF1fqb+kW+Ftz8XPnb/NrpFp82wH+uX+B1/FVLL5mHeURe413w2oHjoGqxiIQYrATU5LjaxcPBBboI" +
            "hcbiErJgCRRsYMlIRXQddxLhiGhbuigZaRNmBfX68IroOiloHUIoIupIH1FDpTGebGi1vnkmlpyQoZaElESMEQKtJZdcUkuaHRTf1a+4XzHPOpOv1b/Oh0+3" +
            "9bQB/mv6OVLEk237CnnQvMp5iXvJ3fRcg6e1KrV4WtEWozUOqpkYPGoiQvrkSHM+MChjOvSIqQRt47Apt4jpklHi0yPFo0DwEE0pZBOwpKz0mIILMtUKowlI" +
            "D5eKEENMQoirFtVSMqmloCrLZXFon+Fb7rec77s33xhf5XdPN/K0Af5nej/neMov+85L9RHvNdxvz7obfuCKo566WFR9SkrCdWqcdmTNAPYoNcBhTg+HDqtm" +
            "cG4A4lKxoNIuIbAi5Jh7uE0sBYqLVSElxqFPjktLlZCl1BhKfC2Z40hXYsm1qrOSRX3Nfptv6dPuNf9olOR8/HTjThvgf/uY7FCEZmj3eKm8yrzMuUd3Td8J" +
            "XQnxsAqV+qi6ODgCDi0KUnXxRBrAqmDp4iNMSRkhpA1VPSWjh8WyvkFuU5Cp4rKSEtTBEouDKyWVFLWtyMq5vVp+v37OveFeM9fcyTfqx/md0406bYD/a72F" +
            "kDLUQb3DRXOf3OecN2fNUPpeiOeKWY9BqMFRAHRtzrQqBKI4DSt4jeSrSTAEDTQJoGrGKJSSWqxUAlbU1mWesqxXeljedp+Xa1zjtrOfLfbsZ1mebsppA/x/" +
            "6O0EFEajsuONih1vz55jx5wptv0tt21abuC4jmOMQURFEXFwqETWB14MFVYtUOMJGGpKHKWu6rqutcqcZbayMzMrT8xNeSG/7h/XM+a9ZL8IefJ0+U8b4MdL" +
            "D/Ewz5jCK6Kw73TzbjAwQ7OhfdpOhw6hCWzodsS3GGsxjhi0tti6cnLyOnVyU5QlC8bMZFGv6onMqpldtQqnWNWWJ06X+LQBfmzXUCGS13PC0/qvbysf5d18" +
            "XL5hjkwplXiu73kOUqgnjlnbKtVqbau0KuuAPXxt1SsrfPR0TU8b4EW1gnpe3sAOK77CdfKmCV4mj9Ol5qv8rf77j3yHV3EDg5JgeAkAAz4gx2LxpdANXP08" +
            "39X/YJf0dMH/d/XP8KBQT8AAw6cAAAAASUVORK5CYII=";
        static Bitmap LoadTokenFace(){
            try{
                using(var stream=new MemoryStream(Convert.FromBase64String(TokenPng)))
                using(var image=Image.FromStream(stream))return new Bitmap(image);
            }catch{return null;}
        }
        internal static bool HasTokenArt {get{return TokenFace!=null;}}
        internal CoinScreen(CoinCalibration s,Stopwatch t){
            state=s;clock=t;Dock=DockStyle.Fill;BackColor=Color.Black;DoubleBuffered=true;
            SetStyle(ControlStyles.ResizeRedraw|ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint,true);
            AccessibleName="Insert a coin at each of the four arcade stations";
            skipButton=new Button{
                Name="skipButton",Text="Skip",AccessibleName="Skip controller calibration for this session",
                FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(19,26,39),ForeColor=Color.Gainsboro,
                Font=new Font("Segoe UI",12,FontStyle.Bold),TabIndex=0,TabStop=true,Cursor=Cursors.Hand
            };
            skipButton.FlatAppearance.BorderColor=Color.FromArgb(101,116,139);
            skipButton.Click+=delegate{var requested=SkipRequested;if(requested!=null)requested();};
            Controls.Add(skipButton);LayoutSkip();
        }
        protected override void OnResize(EventArgs e){base.OnResize(e);LayoutSkip();}
        void LayoutSkip(){
            if(skipButton==null)return;
            float scale=Math.Min(ClientSize.Width/1600f,ClientSize.Height/900f);
            int w=Math.Max(1,(int)(180*scale)),h=Math.Max(1,(int)(45*scale));
            int top=(int)((ClientSize.Height-900*scale)/2+817*scale);
            skipButton.SetBounds((ClientSize.Width-w)/2,top,w,h);
        }
        internal static bool InsertCoinVisible(long now){return now%1200<850;}
        static Color A(Color c,int a){return Color.FromArgb(Math.Max(0,Math.Min(255,a)),c);}
        static Color C(int r,int g,int b){return Color.FromArgb(r,g,b);}
        static Color Mix(Color a,Color b,float t){t=Math.Max(0,Math.Min(1,t));return Color.FromArgb((int)(a.R+(b.R-a.R)*t),(int)(a.G+(b.G-a.G)*t),(int)(a.B+(b.B-a.B)*t));}
        static System.Drawing.Drawing2D.GraphicsPath Round(float x,float y,float w,float h,float radius){
            var p=new System.Drawing.Drawing2D.GraphicsPath();float d=Math.Min(radius*2,Math.Min(w,h));
            if(d<=0){p.AddRectangle(new RectangleF(x,y,w,h));return p;}
            p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
            p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);p.CloseFigure();return p;
        }
        static void Solid(Graphics g,Color c,float x,float y,float w,float h,float r){
            using(var p=Round(x,y,w,h,r))using(var b=new SolidBrush(c))g.FillPath(b,p);
        }
        static void Outline(Graphics g,Color c,float weight,float x,float y,float w,float h,float r){
            using(var p=Round(x,y,w,h,r))using(var pen=new Pen(c,weight))g.DrawPath(pen,p);
        }
        static void Gradient(Graphics g,float x,float y,float w,float h,float r,float angle,Color[] colors,float[] stops){
            using(var p=Round(x,y,w,h,r))
            using(var b=new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(x,y,w,h),colors[0],colors[colors.Length-1],angle)){
                var blend=new System.Drawing.Drawing2D.ColorBlend();blend.Colors=colors;blend.Positions=stops;b.InterpolationColors=blend;g.FillPath(b,p);
            }
        }
        static void Stroke(Graphics g,Color c,float width,float x1,float y1,float x2,float y2){
            using(var pen=new Pen(c,width)){pen.StartCap=System.Drawing.Drawing2D.LineCap.Round;pen.EndCap=System.Drawing.Drawing2D.LineCap.Round;g.DrawLine(pen,x1,y1,x2,y2);}
        }
        static void Oval(Graphics g,Color c,float x,float y,float w,float h){
            using(var b=new SolidBrush(c))g.FillEllipse(b,x,y,w,h);
        }
        static void Glow(Graphics g,Color c,float x,float y,float w,float h,int opacity){
            if(opacity<=0||w<=0||h<=0)return;
            using(var p=new System.Drawing.Drawing2D.GraphicsPath()){
                p.AddEllipse(x-w/2,y-h/2,w,h);
                using(var b=new System.Drawing.Drawing2D.PathGradientBrush(p)){
                    b.CenterColor=A(c,opacity);b.SurroundColors=new[]{A(c,0)};g.FillPath(b,p);
                }
            }
        }
        static void TextAt(Graphics g,string text,float x,float y,float w,float h,float size,Color colour,bool bold){
            using(var font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using(var brush=new SolidBrush(colour))
            using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter}){
                g.DrawString(text,font,brush,new RectangleF(x,y,w,h),format);
            }
        }
        // Extruded, beveled chrome lettering rather than a flat heading.
        static void MetalText(Graphics g,string text,float x,float y,float w,float h,float size,Color tint){
            using(var path=new System.Drawing.Drawing2D.GraphicsPath())
            using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
            using(var family=new FontFamily("Segoe UI")){
                path.AddString(text,family,(int)FontStyle.Bold,size,new RectangleF(x,y,w,h),fmt);
                RectangleF bounds=path.GetBounds();if(bounds.Width<=0||bounds.Height<=0)return;
                var save=g.Save();
                g.TranslateTransform(0,6);
                using(var p=new Pen(C(3,6,11),6))g.DrawPath(p,path);
                using(var b=new SolidBrush(C(8,12,18)))g.FillPath(b,path);
                g.Restore(save);
                using(var b=new System.Drawing.Drawing2D.LinearGradientBrush(bounds,Color.White,C(116,130,149),90f)){
                    b.InterpolationColors=new System.Drawing.Drawing2D.ColorBlend{
                        Colors=new[]{Mix(Color.White,tint,.18f),Mix(C(212,227,241),tint,.25f),C(91,107,130),Mix(C(238,247,255),tint,.22f),Mix(C(138,158,183),tint,.24f)},
                        Positions=new[]{0f,.35f,.49f,.56f,1f}};
                    g.FillPath(b,path);
                }
                using(var p=new Pen(A(Color.White,92),.8f))g.DrawPath(p,path);
            }
        }
        static void Screw(Graphics g,float x,float y){
            Oval(g,C(8,11,15),x-5,y-4,10,10);
            using(var b=new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(x-4,y-5,8,8),C(215,222,228),C(57,64,74),45f))g.FillEllipse(b,x-4,y-5,8,8);
            Stroke(g,C(24,28,35),1.3f,x-2.1f,y-2.6f,x+2.1f,y+.8f);
            Stroke(g,A(Color.White,90),.8f,x-2,y-.7f,x+1.8f,y+2.1f);
        }
        // Polished silver: a continuous extruded silhouette, reeded sidewall,
        // and moving environment reflections on the engraved relief.
        internal static void Coin(Graphics g,float x,float y,float diameter,float angle,float tilt,Color accent,float lightPhase){
            float rx=(float)Math.Cos(angle),sin=(float)Math.Sin(angle);
            float face=Math.Max(.045f,Math.Abs(rx))*diameter;
            float edge=diameter*.11f*Math.Abs(sin)+2;
            float direction=sin>=0?1:-1;
            float left=-face/2,top=-diameter/2;
            float offset=direction*edge;
            var front=new RectangleF(left,top,face,diameter);
            var hull=new RectangleF(left+Math.Min(0,offset),top,face+edge,diameter);
            float lighting=angle*1.3f+lightPhase;
            // A broad cool reflection and a much tighter, whiter specular band.
            float sweep=.5f+.40f*(float)Math.Sin(lighting);
            float intensity=.76f+.24f*(float)Math.Cos(lighting-.35f);
            var save=g.Save();g.TranslateTransform(x,y);g.RotateTransform(tilt);
            using(var rim=new System.Drawing.Drawing2D.GraphicsPath()){
                // Tangents connect the two round ends into a single silver disc.
                rim.AddArc(left+Math.Min(0,offset),top,face,diameter,90,180);
                rim.AddArc(left+Math.Max(0,offset),top,face,diameter,270,180);
                rim.CloseFigure();
                using(var body=new System.Drawing.Drawing2D.LinearGradientBrush(hull,C(239,247,255),C(59,67,83),90f)){
                    body.InterpolationColors=new System.Drawing.Drawing2D.ColorBlend{
                        Colors=new[]{C(77,87,104),C(236,245,255),C(132,151,174),C(38,47,64),Mix(C(221,235,250),accent,.16f),Color.White,C(100,117,139),C(40,47,59)},
                        Positions=new[]{0f,.075f,.22f,.43f,.60f,.69f,.83f,1f}};
                    g.FillPath(body,rim);
                }
                if(edge>2.5f){
                    var clip=g.Save();
                    g.SetClip(rim,System.Drawing.Drawing2D.CombineMode.Intersect);
                    for(int i=0;i<38;i++){
                        float v=(i+.5f)/38f,yy=top+diameter*v;
                        float half=(float)Math.Sqrt(Math.Max(0,1-(2*v-1)*(2*v-1)))*face/2;
                        float tip=direction*half+offset;
                        float start=tip-offset;
                        // The chrome band travels across each alternating raised ridge.
                        float shine=(float)Math.Exp(-Math.Pow((v-sweep)/.115f,2));
                        Stroke(g,A(C(9,17,28),145),.83f,start,yy,tip,yy);
                        Stroke(g,A(C(240,249,255),100+(int)(140*shine)),.68f,start,yy+.9f,tip,yy+.9f);
                    }
                    g.Restore(clip);
                }
            }
            // The engraved character and beadwork remain the original nickel art.
            if(TokenFace!=null){
                g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(TokenFace,front);
            }else{
                using(var b=new System.Drawing.Drawing2D.LinearGradientBrush(front,C(242,248,255),C(88,97,112),45f))g.FillEllipse(b,front);
                if(face>diameter*.45f){
                    Oval(g,C(111,121,134),left+face*.19f,top+diameter*.23f,face*.62f,diameter*.54f);
                    Oval(g,C(206,214,225),left+face*.29f,top+diameter*.32f,face*.42f,diameter*.23f);
                }
            }
            if(face>diameter*.10f){
                var clip=g.Save();
                using(var path=new System.Drawing.Drawing2D.GraphicsPath()){
                    path.AddEllipse(front);g.SetClip(path,System.Drawing.Drawing2D.CombineMode.Intersect);
                    // Dark surroundings add silver contrast instead of whitening
                    // the whole texture. Light bands slide with the rotation.
                    using(var shade=new System.Drawing.Drawing2D.LinearGradientBrush(front,A(C(12,22,37),13),A(C(12,22,37),60+(int)(34*(1-Math.Abs(rx)))),118f))
                        g.FillEllipse(shade,front);
                    const int samples=33;
                    var colors=new Color[samples];
                    var stops=new float[samples];
                    for(int i=0;i<samples;i++){
                        float u=i/(float)(samples-1);stops[i]=u;
                        double distance=u-sweep;
                        double core=Math.Exp(-Math.Pow(distance/.055,2));
                        double soft=Math.Exp(-Math.Pow(distance/.19,2));
                        int alpha=(int)((core*120+soft*43)*intensity);
                        colors[i]=A(Mix(C(244,251,255),accent,(float)(.10*(1-core))),alpha);
                    }
                    using(var reflection=new System.Drawing.Drawing2D.LinearGradientBrush(front,colors[0],colors[samples-1],-20f)){
                        reflection.InterpolationColors=new System.Drawing.Drawing2D.ColorBlend{Colors=colors,Positions=stops};
                        g.FillEllipse(reflection,front);
                    }
                    // A fine raised outer rim catches a bright moving highlight.
                    float inset=Math.Min(.8f,face*.06f);
                    var raised=new RectangleF(left+inset,top+inset,face-2*inset,diameter-2*inset);
                    using(var rimLight=new System.Drawing.Drawing2D.LinearGradientBrush(front,A(C(246,251,255),225),A(C(40,52,69),155),lighting*57.29578f)){
                        using(var p=new Pen(rimLight,1.15f))g.DrawEllipse(p,raised);
                    }
                    float arc=210f+65f*(float)Math.Sin(lighting+.35f);
                    using(var p=new Pen(A(Color.White,(int)(215*intensity)),1.35f)){
                        p.StartCap=System.Drawing.Drawing2D.LineCap.Round;p.EndCap=System.Drawing.Drawing2D.LineCap.Round;
                        g.DrawArc(p,raised,arc,42f);
                    }
                }
                g.Restore(clip);
            }
            g.Restore(save);
        }
        static void Slot(Graphics g,float cx,float sy,Color accent,bool lit,bool ready,float flash){
            // Smaller 118 x 70 virtual-pixel metal acceptor, recessed into a black
            // cabinet panel. A narrow, perspective-beveled slit catches the coin.
            float x=cx-59,y=sy;
            if(lit)Glow(g,accent,cx,y+25,195,105,53+(int)(flash*65));
            Solid(g,A(Color.Black,210),x-5,y+8,128,74,9);
            Gradient(g,x-2,y-1,122,73,8,90,new[]{C(152,164,181),C(60,70,85),C(9,12,18)},new[]{0f,.16f,1f});
            Gradient(g,x,y,118,69,7,90,new[]{C(191,202,216),C(91,103,120),C(40,48,62),C(72,81,94)},new[]{0f,.12f,.66f,1f});
            Outline(g,A(Color.White,112),.9f,x+.7f,y+.7f,116.6f,67.6f,6);
            // A finely brushed steel strip and black inset, with bright upper bevel and dark lower edge.
            for(int i=0;i<14;i++){
                float yy=y+9+i*3.4f;Stroke(g,A(i%2==0?Color.White:Color.Black,12),.6f,x+12,yy,x+106,yy);
            }
            Gradient(g,cx-43,y+18,86,24,5,90,new[]{C(13,17,24),C(28,32,42),C(137,150,169)},new[]{0f,.65f,1f});
            Solid(g,C(2,4,8),cx-35,y+25,70,10,2);
            Stroke(g,lit?Mix(accent,Color.White,.5f):C(101,112,127),1.25f,cx-33,y+24,cx+33,y+24);
            Stroke(g,A(Color.Black,240),1.1f,cx-33,y+35,cx+33,y+35);
            Screw(g,x+10,y+11);Screw(g,x+108,y+11);
            Screw(g,x+10,y+58);Screw(g,x+108,y+58);
            // Small glass LED indicates the slot is ready / already credited.
            if(lit)Glow(g,accent,cx,y+53,40,18,ready?118:70);
            Gradient(g,cx-14,y+51,28,5,2,90,new[]{lit?Mix(accent,Color.White,.7f):C(63,71,83),lit?accent:C(18,22,29)},new[]{0f,1f});
        }
        static void Cabinet(Graphics g,float x,float y,float w,float h,Color c,bool lit,bool current,bool ready,float pulse){
            Color active=lit?c:Mix(c,C(34,43,57),.55f);
            // Deep cast shadow and beveled case, lit only by the active station LEDs.
            for(int i=20;i>=3;i-=4){
                if(lit)Outline(g,A(c,12+(int)(pulse*8)),i,x,y,w,h,24);
            }
            Solid(g,A(Color.Black,200),x-4,y+12,w+8,h+6,24);
            Gradient(g,x,y,w,h,23,126,new[]{C(83,96,117),C(32,40,55),C(8,12,19),C(27,34,47)},new[]{0f,.18f,.65f,1f});
            Outline(g,A(Color.White,64),1.2f,x+.8f,y+.8f,w-1.6f,h-1.6f,22);
            Gradient(g,x+7,y+7,w-14,h-14,18,90,new[]{C(11,16,25),C(23,31,44),C(10,15,24),C(4,7,12)},new[]{0f,.20f,.64f,1f});
            Outline(g,A(Color.Black,200),1,x+8,y+8,w-16,h-16,16);
            // Thin inset LED channel, physically embedded in the case edge rather than a thick outline.
            Solid(g,C(5,9,15),x+14,y+11,w-28,7,3);
            if(lit)Glow(g,c,x+w/2,y+15,w-8,45,62+(int)(pulse*18));
            Gradient(g,x+19,y+13,w-38,3,1,0,new[]{Mix(active,C(10,15,25),.35f),Mix(active,Color.White,lit ? .48f : .13f),Mix(active,C(10,15,25),.35f)},new[]{0f,.5f,1f});
            if(lit)Glow(g,c,x+w/2,y+h*.43f,w-22,h*.62f,ready?18:28);
            // Interior bevel lines and status window.
            Stroke(g,A(Color.White,23),1,x+19,y+100,x+w-19,y+100);
            Stroke(g,A(Color.Black,145),1,x+19,y+101,x+w-19,y+101);
            Gradient(g,x+20,y+h-85,w-40,62,11,90,new[]{C(3,6,10),C(13,20,31),C(9,14,22)},new[]{0f,.24f,1f});
            Outline(g,lit?A(c,current?133:85):C(41,50,66),1,x+20,y+h-85,w-40,62,11);
            if(ready)Glow(g,c,x+w/2,y+h-55,w-43,48,45);
        }
        static void Burst(Graphics g,float x,float y,Color c,float t){
            if(t<0||t>1)return;
            float ease=1-(1-t)*(1-t);int alpha=(int)((1-t)*220);
            Glow(g,Mix(c,Color.White,.35f),x,y,174*ease+24,85*ease+18,alpha/2);
            for(int i=0;i<9;i++){
                double a=Math.PI+(i+1)*Math.PI/10;
                float dx=(float)Math.Cos(a),dy=(float)Math.Sin(a);
                float near=8+35*ease,far=near+10*(1-t);
                Stroke(g,A(Mix(c,Color.White,.72f),alpha),1.6f,x+dx*near,y+dy*near,x+dx*far,y+dy*far);
            }
        }
        protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);DrawFrame(e.Graphics,ClientSize,clock.ElapsedMilliseconds);}
        // Deterministic rendering entry also used by the Windows smoke test for the
        // opening, mid-spin, accepted coin, and completion frames at different sizes.
        internal void DrawFrame(Graphics g,Size size,long now){
            g.Clear(Color.Black);
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            float scale=Math.Min(size.Width/1600f,size.Height/900f);
            if(scale<=0)return;
            var transform=g.Save();
            g.TranslateTransform((size.Width-1600*scale)/2,(size.Height-900*scale)/2);g.ScaleTransform(scale,scale);
            // Almost-black arcade interior; overhead light and subtle floor reflection.
            Glow(g,C(58,79,115),800,85,1500,490,62);
            Glow(g,C(24,42,71),800,720,1500,310,45);
            long elapsed=now-state.DropAt;
            bool dropping=state.DropAt>=0&&elapsed>=0&&elapsed<CoinCalibration.DropDuration;
            bool allReady=state.Count==4&&!dropping;
            Color focus=allReady?ColourReady:Colours[Math.Min(3,dropping?Math.Max(0,state.Count-1):state.Count)];
            Glow(g,focus,800,145,780,170,26);
            // A slow arcade-style flash (less than one cycle per second).
            if(allReady||InsertCoinVisible(now))MetalText(g,allReady?"LET'S PLAY!":"INSERT COIN",0,76,1600,117,84,focus);
            string prompt=allReady?"All four players ready":dropping?"Coin accepted":state.Connected==15?("Press the "+Names[state.Count].ToLowerInvariant()+" coin button"):"";
            TextAt(g,prompt,0,204,1600,45,29,allReady?ColourReady:C(198,211,229),false);
            for(int i=0;i<4;i++){
                float x=89+i*367,y=312,w=321,h=388,cx=x+w/2,sy=y+207;
                Color c=Colours[i];
                bool animated=dropping&&i==state.Count-1;
                bool ready=i<state.Count&&!animated;
                bool current=i==state.Count&&!dropping;
                bool lit=current||animated||ready;
                float pulse=current?(float)(.45+.35*Math.Sin(now/265.0)):0;
                float t=animated?Math.Min(1,elapsed/(float)CoinCalibration.DropDuration):0;
                Cabinet(g,x,y,w,h,c,lit,current,ready,pulse);
                // Labels retain full legibility even for stations waiting on their turn.
                Color label=lit?Mix(c,Color.White,.14f):Mix(c,Color.White,.25f);
                TextAt(g,Names[i],x,y+26,w,41,32,label,true);
                TextAt(g,"PLAYER "+(i+1),x,y+67,w,28,23,C(180,194,214),true);
                float flash=animated&&t>=.64f?Math.Min(1,(t-.64f)/.12f)*(1-t)*3:0;
                Slot(g,cx,sy,c,lit,ready,flash);
                // Shadow just above the aperture makes height and travel legible.
                if(current&&state.Connected==15){
                    float hover=(float)Math.Sin(now/260.0)*4;
                    Glow(g,c,cx,sy-64,105,120,27);
                    Glow(g,Color.Black,cx,sy+12,86,19,120);
                    // Floating silver token tilts slowly; not a US coin or denomination.
                    Coin(g,cx,sy-59+hover,85,(float)(Math.Sin(now/660.0)*.38),-9+(float)Math.Sin(now/400.0)*4,c,(float)(now%12000/1900.0));
                }
                if(animated&&t<.81f){
                    float p=t/.81f;
                    float falling=p*p*(3-2*p);
                    float coinY=sy-59+110*falling;
                    float spin=(float)(Math.PI*2.5*p); // finish edge-on as token meets the aperture
                    float diameter=85-12*falling;
                    Glow(g,c,cx,coinY,100,100,25);
                    Glow(g,Color.Black,cx,sy+12,80-25*falling,15,150);
                    // Once the silver disc's lower edge reaches the slit, it is
                    // occluded by the acceptor, rather than sliding visibly over it.
                    var clip=g.Save();
                    g.SetClip(new RectangleF(x+6,y+104,w-12,Math.Max(1,sy+30-(y+104))),System.Drawing.Drawing2D.CombineMode.Intersect);
                    Coin(g,cx+(float)Math.Sin(p*Math.PI)*9,coinY,diameter,spin,-9+20*p,c,(float)(state.DropAt%12000/1900.0));
                    g.Restore(clip);
                }
                if(animated&&t>=.64f)Burst(g,cx,sy+29,c,(t-.64f)/.36f);
                Color status=ready?Mix(c,Color.White,.25f):lit?Mix(c,Color.White,.10f):C(133,148,170);
                string statusLabel=ready?"READY PLAYER "+(i+1):animated?"COIN ACCEPTED":current?"INSERT COIN":"WAITING";
                TextAt(g,statusLabel,x+22,y+h-80,w-44,51,ready?24:23,status,true);
            }
            // Display actionable coin errors only; the normal progress is shown by the slots.
            if(state.Connected==15&&!allReady&&!state.Hint.StartsWith("Press and release")&&!state.Hint.StartsWith("Waiting")&&state.Hint!="Coin accepted!")
                TextAt(g,state.Hint,60,721,1480,38,23,C(212,222,236),false);
            TextAt(g,"Coin = Xbox Back / Select     ·     F2 Settings     ·     Esc Desktop",0,773,1600,30,17,C(129,144,166),false);
            g.Restore(transform);
        }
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
        readonly CoinDropSound coinDropSound=new CoinDropSound();
        readonly Stopwatch coinClock=Stopwatch.StartNew();
        readonly CalibrationAccess calibrationAccess=new CalibrationAccess();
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
            calibrationAccess.Begin();playerSlots=null;coins.Reset();pad.Reset();Post("pause");
            view.Hide();if(fallback!=null)fallback.Hide();
            coinScreen=new CoinScreen(coins,coinClock);
            coinScreen.SkipRequested+=SkipCalibration;
            Controls.Add(coinScreen);coinScreen.BringToFront();coinScreen.Focus();
            if(startXOutput)try{EnsureXOutput();}catch(Exception ex){SetStatus("Controller startup: "+ex.Message);}
        }
        void FinishCalibration(){
            try{
                ControllerOrder.Save(coins.Slots);
                playerSlots=(int[])coins.Slots.Clone();calibrationAccess.Verify();
            }catch(Exception ex){
                coins.Reset();MessageBox.Show(this,"Could not save the controller order. Try the four coins again.\r\n"+ex.Message,
                    "Controller calibration",MessageBoxButtons.OK,MessageBoxIcon.Warning);return;
            }
            RevealMenu();
            string order="P1 Blue • P2 Red • P3 Green • P4 Yellow — ready.";
            // Apply only to a verified RetroArch XInput config while the emulator is closed.
            // Repeat at launch in case RetroBat regenerated the config after calibration.
            try{order+=" "+ControllerOrder.ApplyRetroArch(settings.RetroBat,playerSlots);}
            catch(Exception ex){order+=" Retrocade configuration not changed: "+ex.Message;}
            SetStatus(order);
            if(active&&pageReady&&WindowState!=FormWindowState.Minimized)Post("resume");
        }
        void SkipCalibration(){
            if(coinScreen==null||configuring||launching||IsDisposed)return;
            calibrationAccess.Skip();playerSlots=null;coins.Reset();
            RevealMenu();
            SetStatus("Controller setup skipped for this session. Use Controller setup to calibrate.");
            if(active&&pageReady&&WindowState!=FormWindowState.Minimized)Post("resume");
        }
        void RevealMenu(){
            coinScreen.SkipRequested-=SkipCalibration;
            Controls.Remove(coinScreen);coinScreen.Dispose();coinScreen=null;pad.Reset();
            if(fallback!=null){fallback.Show();fallback.BringToFront();}
            else {view.Show();view.BringToFront();if(pageReady&&active)view.Focus();else if(coreReady){watchdog.Stop();watchdog.Start();}}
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
            Activated+=delegate{active=true;pad.Reset();if(coinScreen==null&&calibrationAccess.MenuAllowed)Post("resume");else Post("pause");};
            Deactivate+=delegate{active=false;pad.Reset();coins.Disarm();Post("pause");};
            Resize+=delegate{if(WindowState==FormWindowState.Minimized)Post("pause");};
            tray=new NotifyIcon{Icon=Program.AppIcon,Text="McPlaytime Arcade",Visible=true};
            var menu=new ContextMenuStrip();
            menu.Items.Add("Open menu",null,delegate{ShowMenu();});
            menu.Items.Add("Controller setup",null,delegate{ShowMenu();BeginCalibration(true);});
            menu.Items.Add("Settings",null,delegate{ShowMenu();OpenSettings(false);});
            menu.Items.Add("Check for updates",null,async delegate{ShowMenu();await CheckUpdate(true);});
            menu.Items.Add("Exit",null,delegate{Close();});tray.ContextMenuStrip=menu;tray.DoubleClick+=delegate{ShowMenu();};
            coins.Accepted+=coinDropSound.Play;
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
            coins.Accepted-=coinDropSound.Play;coinDropSound.Dispose();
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
                if(coinScreen==null&&calibrationAccess.MenuAllowed&&active&&WindowState!=FormWindowState.Minimized){view.Focus();Post("resume");}
                else Post("pause");
                return;
            }
            if(!pageReady||configuring||!active||WindowState==FormWindowState.Minimized||coinScreen!=null||!calibrationAccess.MenuAllowed)return;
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
            if(!calibrationAccess.MenuAllowed&&coinScreen==null)BeginCalibration(true);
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
            if(!calibrationAccess.CanLaunch(ConnectedXboxControllers())){BeginCalibration(true);return;}
            string p=n==1?settings.RetroBat:n==3?settings.Playnite:settings.LumoPlay;
            if(n!=0&&!File.Exists(p)){
                MessageBox.Show(this,"Configure "+(n==1?"RetroBat":n==3?"Playnite":"LUMOplay")+" in Settings first.","Application not configured",MessageBoxButtons.OK,MessageBoxIcon.Information);
                OpenSettings(false);return;
            }
            launching=true;pad.Reset();
            try{
                if(!calibrationAccess.Skipped&&(n==0||n==1||n==3)&&EnsureXOutput()){
                    SetStatus("Waiting for arcade controllers...");
                    var timer=Stopwatch.StartNew();
                    int count=ConnectedXboxControllers();
                    while(count<4&&timer.ElapsedMilliseconds<8000){
                        await Task.Delay(200);
                        if(IsDisposed)return;
                        count=ConnectedXboxControllers();
                    }
                    if(!calibrationAccess.CanLaunch(count)){BeginCalibration(true);return;}
                    SetStatus(count+" Xbox controllers detected.");
                }
                if(IsDisposed)return;
                if(!calibrationAccess.CanLaunch(ConnectedXboxControllers())){BeginCalibration(true);return;}
                if(n==1&&calibrationAccess.Verified){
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
                }finally{configuring=false;pad.Reset();coins.Disarm();if(coinScreen==null&&calibrationAccess.MenuAllowed)Post("resume");else Post("pause");}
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
            }finally{configuring=false;pad.Reset();coins.Disarm();if(coinScreen==null&&calibrationAccess.MenuAllowed)Post("resume");else Post("pause");}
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
            if(calibrationAccess.ObserveConnections(connected)){playerSlots=null;SetStatus("Controller connection changed — recalibration required.");}
            if(!calibrationAccess.MenuAllowed&&coinScreen==null&&active&&!configuring&&!launching&&WindowState!=FormWindowState.Minimized)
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


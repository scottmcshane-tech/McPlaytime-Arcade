using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

// Run only from the user-started installer. Never download or run updates here.
static class Upgrade {
    static readonly string[] Payload = {
        "McPlaytime.exe",
        "Microsoft.Web.WebView2.Core.dll",
        "Microsoft.Web.WebView2.WinForms.dll",
        "WebView2Loader.dll",
        "McPlaytime-arcade-v2.ico"
    };

    static int Main(string[] args) {
        if(args.Length != 2) {
            Console.Error.WriteLine("Run Install.cmd to install or upgrade McPlaytime.");
            return 1;
        }
        try {
            using(var installLock = new Mutex(false, @"Local\McPlaytimeArcade.Install")) {
                bool locked;
                try { locked = installLock.WaitOne(0); }
                catch(AbandonedMutexException) { locked = true; }
                if(!locked) throw new IOException("Another McPlaytime installer is running. Wait for it to finish.");
                try { Install(args[0], args[1]); }
                finally { installLock.ReleaseMutex(); }
            }
            return 0;
        } catch(Exception e) {
            Console.Error.WriteLine("ERROR: " + e.Message);
            return 1;
        }
    }

    static void Install(string payload, string bundledUi) {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "McPlaytimeArcade");
        string bin = Path.Combine(root, "bin");
        string app = Path.Combine(bin, "McPlaytime.exe");
        string id = Guid.NewGuid().ToString("N");
        string staged = Path.Combine(root, "bin.install-" + id);
        string previous = Path.Combine(root, "bin.previous-" + id);
        Directory.CreateDirectory(root);
        bool upgrade = File.Exists(app);
        Console.WriteLine(upgrade ? "Existing McPlaytime detected. Preparing upgrade..." : "Preparing new McPlaytime installation...");
        Directory.CreateDirectory(staged);
        try {
            foreach(string name in Payload) {
                string source = Path.Combine(payload, name);
                if(!File.Exists(source) || new FileInfo(source).Length == 0)
                    throw new IOException("The new application payload is incomplete: " + name);
                File.Copy(source, Path.Combine(staged, name));
            }
            if(!File.Exists(bundledUi)) throw new IOException("The bundled interface is missing.");

            // Only the bundled fallback is seeded; never change UI state, rollback
            // folders, preferences, WebView2 profile, or external game files.
            string fallback = Path.Combine(root, "ui", "1.0.0", "index.html");
            if(!File.Exists(fallback)) {
                Directory.CreateDirectory(Path.GetDirectoryName(fallback));
                File.Copy(bundledUi, fallback);
            }

            CloseInstalledApp(app);
            // Block new launcher instances for the short, same-volume directory swap.
            using(var appLock = new Mutex(false, @"Local\McPlaytimeArcade")) {
                bool locked;
                try { locked = appLock.WaitOne(5000); }
                catch(AbandonedMutexException) { locked = true; }
                if(!locked) throw new IOException("McPlaytime is still running. Exit it from the system tray and retry.");
                try {
                    if(Directory.Exists(bin)) {
                        if((File.GetAttributes(bin) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("The application folder is a redirected link. No files were replaced.");
                        Directory.Move(bin, previous);
                    }
                    try { Directory.Move(staged, bin); }
                    catch {
                        if(Directory.Exists(previous) && !Directory.Exists(bin)) {
                            try { Directory.Move(previous, bin); }
                            catch { throw new IOException("Could not restore the old application automatically. Its files are safe at " + previous); }
                        }
                        throw;
                    }
                } finally { appLock.ReleaseMutex(); }
            }

            // Delete only installer-owned files, and only from the replaced app folder.
            // Unexpected files (including subdirectories and links) are kept intact.
            if(Directory.Exists(previous)) {
                try {
                    bool known = true;
                    foreach(string path in Directory.GetFileSystemEntries(previous)) {
                        FileAttributes attrs = File.GetAttributes(path);
                        if((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                           !Array.Exists(Payload, name => String.Equals(name, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)) &&
                           !String.Equals("McPlaytime-arcade-v1.ico",Path.GetFileName(path),StringComparison.OrdinalIgnoreCase)) {
                            known = false;
                            break;
                        }
                    }
                    if(known) {
                        foreach(string path in Directory.GetFiles(previous)) File.Delete(path);
                        Directory.Delete(previous);
                    } else Console.WriteLine("Preserved unrecognized old application files at " + previous);
                } catch(Exception e) { Console.WriteLine("New app installed; old app cleanup could not finish: " + e.Message); }
            }
            Console.WriteLine(upgrade ? "Upgrade complete. Settings and game paths preserved." : "Installation complete.");
        } finally {
            // Staging is private to this installer and contains only our copied payload.
            if(Directory.Exists(staged)) {
                try { Directory.Delete(staged, true); } catch {}
            }
        }
    }

    static void CloseInstalledApp(string app) {
        foreach(Process process in Process.GetProcessesByName("McPlaytime")) {
            using(process) {
                string running;
                try { running = process.MainModule.FileName; }
                catch { continue; } // Never close an inaccessible or unidentified process.
                if(!String.Equals(Path.GetFullPath(running), Path.GetFullPath(app), StringComparison.OrdinalIgnoreCase)) continue;
                if(process.HasExited) continue;
                Console.WriteLine("Closing the existing McPlaytime launcher...");
                try {
                    bool requested = process.CloseMainWindow();
                    if(!requested && !process.HasExited)
                        throw new IOException("The launcher has a dialog open. Close it and exit McPlaytime from the system tray, then retry.");
                    if(!process.WaitForExit(12000))
                        throw new IOException("McPlaytime did not close safely. Exit it from the system tray and retry.");
                } catch(InvalidOperationException) {
                    if(!process.HasExited) throw;
                }
            }
        }
    }
}

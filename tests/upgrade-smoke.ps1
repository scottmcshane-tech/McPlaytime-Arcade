$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = Split-Path $PSScriptRoot -Parent
$root = Join-Path $env:LOCALAPPDATA 'McPlaytimeArcade'
$bin = Join-Path $root 'bin'
$app = Join-Path $bin 'McPlaytime.exe'
$temp = Join-Path $env:TEMP ("McPlaytime-Upgrade-Test-" + [guid]::NewGuid().ToString('N'))
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$bundled = Join-Path $repo 'releases/1.0.0/index.html'
$proc = $null
New-Item -ItemType Directory $temp | Out-Null
try {
    $payload = Join-Path $temp 'payload'
    Copy-Item $bin $payload -Recurse
    $expected = (Get-FileHash $app).Hash
    $helper = Join-Path $temp 'McPlaytimeUpgrade.exe'
    & $csc /nologo /target:exe /platform:x64 "/out:$helper" (Join-Path $repo 'launcher/Upgrade.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Upgrade helper compilation failed.' }

    # Compile the actual launcher plus a deterministic hardware-free test entry point.
    $coinTestSource = Join-Path $temp 'CoinCalibrationSmoke.cs'
    @'
using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using McPlaytime;
static class CoinCalibrationSmoke {
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    static int Frame(CoinScreen screen,int w,int h,long now){
        using(var bitmap=new Bitmap(w,h))
        using(var g=Graphics.FromImage(bitmap)){
            screen.DrawFrame(g,new Size(w,h),now);
            int hash=17,visible=0;
            for(int y=0;y<h;y+=12)for(int x=0;x<w;x+=12){
                Color pixel=bitmap.GetPixel(x,y);
                unchecked{hash=hash*31+pixel.ToArgb();}
                if(pixel.R+pixel.G+pixel.B>120)visible++;
            }
            Check(visible>100,"Rendered coin screen blank");
            return hash;
        }
    }
    // Compare the exact same coin geometry at different lighting phases.
    // The highlights must visibly move without hiding the engraving.
    static Bitmap ShinyCoin(float angle,float phase){
        var bitmap=new Bitmap(180,180);
        using(var g=Graphics.FromImage(bitmap)){
            g.Clear(Color.Black);
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            CoinScreen.Coin(g,90,90,138,angle,-8,Color.DodgerBlue,phase);
        }
        return bitmap;
    }
    static void TestShine(){
        using(var first=ShinyCoin(0.25f,-1.1f))
        using(var second=ShinyCoin(0.25f,2.1f)){
            int changed=0,bright=0,dark=0;
            for(int y=40;y<140;y++)for(int x=40;x<140;x++){
                Color a=first.GetPixel(x,y),b=second.GetPixel(x,y);
                if(Math.Abs(a.R-b.R)+Math.Abs(a.G-b.G)+Math.Abs(a.B-b.B)>35)changed++;
                if(a.R>220&&a.G>220&&a.B>220)bright++;
                if(a.R<115&&a.G<115&&a.B<115)dark++;
            }
            Check(changed>250,"The silver reflection does not travel across the coin");
            Check(bright>5&&dark>25,"Polished coin lost its tonal contrast");
        }
        // Exercise both directions, the reverse face, and the nearly edge-on disc.
        foreach(float angle in new[]{0f,1.5707963f,-1.5707963f,3.1415926f,7.6f})
            using(var frame=ShinyCoin(angle,.8f)){
                int visible=0;
                for(int y=0;y<180;y++)for(int x=0;x<180;x++){
                    Color c=frame.GetPixel(x,y);if(c.R+c.G+c.B>120)visible++;
                }
                Check(visible>150,"Coin disappeared during its spin");
            }
        Console.WriteLine("Verified moving specular reflections, tonal contrast and edge-on coin rendering.");
    }
    static void TestArtwork(){
        Check(CoinScreen.HasTokenArt,"Embedded nickel token did not decode");
        var art=new CoinCalibration();art.Update(15,0,1000);
        using(var screen=new CoinScreen(art,Stopwatch.StartNew())){
            int opening=Frame(screen,800,450,1000);
            art.Update(15,4,1100);
            int falling=Frame(screen,800,450,1320);
            int impact=Frame(screen,800,450,1660);
            art.Update(15,0,1800);
            int ready=Frame(screen,800,450,1800);
            Check(opening!=falling&&falling!=impact&&impact!=ready,"Coin animation frames do not change");
            Frame(screen,1920,1080,1800);
            Frame(screen,1024,768,1800);
            art.Update(15,1,1810);art.Update(15,0,2510);
            art.Update(15,8,2520);art.Update(15,0,3220);
            art.Update(15,2,3230);
            Frame(screen,1600,900,3480);
            art.Update(15,0,4900);Check(art.Complete,"Final coin did not complete");
            Frame(screen,1600,900,4900);
        }
        Console.WriteLine("Decoded embedded token and rendered idle, spin, insertion burst and all-ready frames at three display ratios/sizes.");
    }
    static void TestSkip(){
        var access=new CalibrationAccess();
        Check(!access.MenuAllowed&&!access.CanLaunch(4),"Unverified session unlocked");
        var state=new CoinCalibration();
        using(var screen=new CoinScreen(state,Stopwatch.StartNew())){
            screen.SkipRequested+=access.Skip;
            var button=(Button)screen.Controls["skipButton"];
            Check(button!=null&&button.Text=="Skip","Skip button missing");
            foreach(var size in new[]{new Size(800,450),new Size(1920,1080),new Size(1024,768)}){
                screen.Size=size;
                Check(button.Width>0&&button.Height>0&&screen.ClientRectangle.Contains(button.Bounds),"Skip button clipped");
                Check(button.Top>=size.Height/2,"Skip button is not at the bottom");
            }
            button.PerformClick();
            Check(access.Skipped&&access.MenuAllowed&&!access.Verified&&access.CanLaunch(0),"Skip did not bypass missing controllers");
            Check(!state.Complete&&state.Count==0,"Skip fabricated coin presses");
            Check(!access.ObserveConnections(0)&&access.CanLaunch(0),"Disconnect interrupted troubleshooting");
        }
        access.Begin();
        Check(!access.Skipped&&!access.MenuAllowed&&!access.CanLaunch(4),"Explicit calibration did not restore coin gate");
        access.Verify();
        Check(access.Verified&&!access.Skipped&&access.CanLaunch(4)&&!access.CanLaunch(3),"Verified flow changed");
        Check(access.ObserveConnections(7)&&!access.MenuAllowed,"Disconnect did not invalidate verified order");
        Check(!new CalibrationAccess().MenuAllowed,"Skip persisted across new sessions");
        Check(CoinScreen.InsertCoinVisible(0)&&!CoinScreen.InsertCoinVisible(1000)&&CoinScreen.InsertCoinVisible(1200),"Insert Coin flash timing failed");
        Console.WriteLine("Verified manual Skip, session reset, connection gating and flashing prompt.");
    }
    [STAThread] static void Main(){
        TestSkip();
        TestArtwork();
        TestShine();
        var wave=CoinDropSound.WaveBytes();
        Check(wave.Length>1000&&System.Text.Encoding.ASCII.GetString(wave,0,4)=="RIFF"&&System.Text.Encoding.ASCII.GetString(wave,8,4)=="WAVE","Coin sound missing or invalid");
        using(var stream=new System.IO.MemoryStream(wave))
        using(var player=new System.Media.SoundPlayer(stream)){
            player.Load();
            Check(player.IsLoadCompleted,"Coin sound failed to load");
        }
        var c=new CoinCalibration();
        int acceptedSounds=0;
        c.Accepted+=delegate{acceptedSounds++;};
        c.Update(7,0,0);c.Update(7,1,10);Check(c.Count==0,"Missing controller accepted");
        c.Update(15,4,20);Check(c.Count==0,"Held-at-connect coin accepted");
        c.Update(15,0,30);c.Update(15,5,40);Check(c.Count==0,"Simultaneous coins accepted");
        c.Update(15,0,50);c.Update(15,4,60);Check(c.Count==1&&c.Slots[0]==2,"Blue slot mismatch");
        c.Update(15,4,900);Check(c.Count==1,"Held coin repeated");
        c.Update(15,0,910);c.Update(15,4,920);Check(c.Count==1,"Duplicate station accepted");
        Check(acceptedSounds==1,"Rejected or held coin replayed sound");
        c.Update(15,0,930);c.Update(15,1,940);Check(c.Count==2&&c.Slots[1]==0,"Red slot mismatch");
        c.Update(15,0,1700);c.Update(15,8,1710);Check(c.Count==3&&c.Slots[2]==3,"Green slot mismatch");
        c.Update(15,0,2500);c.Update(15,2,2510);Check(c.Count==4&&c.Slots[3]==1,"Yellow slot mismatch");
        c.Update(15,0,3000);Check(!c.Complete,"Skipped final animation");
        c.Update(15,2,5000);Check(!c.Complete,"Unlocked while final coin held");
        c.Update(15,0,5010);Check(c.Complete&&ControllerOrder.Valid(c.Slots),"Did not unlock all four");
        Check(acceptedSounds==4,"Expected exactly four accepted-coin sounds");
        string cfg="input_joypad_driver = \"xinput\"\r\ninput_player1_joypad_index = \"0\"\r\ninput_player2_joypad_index = \"1\"\r\ninput_player3_joypad_index = \"2\"\r\ninput_player4_joypad_index = \"3\"\r\ninput_player1_b_btn = \"7\"\r\n";
        string changed;
        Check(ControllerOrder.TryUpdateRetroArch(cfg,c.Slots,out changed),"XInput config not applied");
        Check(changed.Contains("input_player1_joypad_index = \"2\"")&&changed.Contains("input_player2_joypad_index = \"0\"")&&changed.Contains("input_player3_joypad_index = \"3\"")&&changed.Contains("input_player4_joypad_index = \"1\""),"Incorrect RetroArch mapping");
        Check(changed.Contains("input_player1_b_btn = \"7\"\r\n"),"Button mapping changed");
        Check(!ControllerOrder.TryUpdateRetroArch(cfg.Replace("\"xinput\"","\"dinput\""),c.Slots,out changed),"Other driver modified");
        Check(!ControllerOrder.TryUpdateRetroArch(cfg.Replace("index = \"3\"","index = \"2\""),c.Slots,out changed),"Duplicate config index accepted");
        Check(!ControllerOrder.TryUpdateRetroArch(cfg+"input_joypad_driver = \"sdl2\"\r\n",c.Slots,out changed),"Ambiguous driver accepted");
        Check(!ControllerOrder.TryUpdateRetroArch(cfg,new int[]{0,0,1,2},out changed),"Duplicate slots accepted");
        c.Update(11,0,5100);Check(c.Count==0&&!c.Complete,"Disconnect failed to invalidate order");
        c.Update(15,0,5200);c.Update(15,1,5210);c.Disarm();
        c.Update(15,2,6000);Check(c.Count==1,"Unfocused input was accepted");
        Check(acceptedSounds==5,"Recalibration coin sound count incorrect");
        using(var screen=new CoinScreen(c,Stopwatch.StartNew())){
            screen.Size=new Size(800,450);
            using(var bitmap=new Bitmap(800,450)){screen.DrawToBitmap(bitmap,new Rectangle(0,0,800,450));}
        }
        Console.WriteLine("Verified coin sequence, equality, duplicate/held/missing/simultaneous inputs, reconnect, XInput-only mapping and native drawing.");
    }
}
'@ | Set-Content -Encoding utf8 $coinTestSource
    $coinBin = Join-Path $temp 'coin-test'
    New-Item -ItemType Directory $coinBin | Out-Null
    Copy-Item (Join-Path $bin 'Microsoft.Web.WebView2.*.dll') $coinBin
    $coinExe = Join-Path $coinBin 'CoinCalibrationSmoke.exe'
    & $csc /nologo /target:exe /platform:x64 /main:CoinCalibrationSmoke /codepage:65001 /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll "/reference:$coinBin/Microsoft.Web.WebView2.Core.dll" "/reference:$coinBin/Microsoft.Web.WebView2.WinForms.dll" "/out:$coinExe" (Join-Path $repo 'launcher/Launcher.cs') (Join-Path $repo 'launcher/HostUpdates.cs') $coinTestSource
    if ($LASTEXITCODE -ne 0) { throw 'Coin calibration test compilation failed.' }
    & $coinExe
    if ($LASTEXITCODE -ne 0) { throw 'Coin calibration test failed.' }

    $mockSource = Join-Path $temp 'Legacy.cs'
    @'
using System;
using System.Windows.Forms;
static class Legacy {
    [STAThread] static void Main() {
        Application.Run(new Form { Text = "McPlaytime legacy upgrade test", ShowInTaskbar = true });
    }
}
'@ | Set-Content -Encoding utf8 $mockSource
    $mock = Join-Path $temp 'McPlaytime.exe'
    & $csc /nologo /target:winexe /platform:x64 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/out:$mock" $mockSource
    if ($LASTEXITCODE -ne 0) { throw 'Legacy app compilation failed.' }
    Copy-Item $mock $app -Force
    $oldHash = (Get-FileHash $app).Hash
    $protected = @{
        'settings.ini' = "retro=C:\Games\RetroBat\retrobat.exe`nlumo=C:\Lumo\Lumo.exe`nautoupdate=0"
        'ui-state.json' = '{"current":"9.9.9","previous":"1.0.0","blocked":"9.9.8"}'
        'ui/9.9.9/index.html' = '<html>Previous approved menu</html>'
        'webview-profile/keep.txt' = 'Local webview data'
    }
    $hashes = @{}
    foreach ($name in $protected.Keys) {
        $path = Join-Path $root $name
        New-Item -ItemType Directory (Split-Path $path -Parent) -Force | Out-Null
        Set-Content -Path $path -Value $protected[$name]
        $hashes[$name] = (Get-FileHash $path).Hash
    }
    $fallbackHash = (Get-FileHash (Join-Path $root 'ui/1.0.0/index.html')).Hash

    # An invalid new build must not touch the current executable.
    $incomplete = Join-Path $temp 'incomplete'
    New-Item -ItemType Directory $incomplete | Out-Null
    & $helper $incomplete $bundled
    if ($LASTEXITCODE -eq 0 -or (Get-FileHash $app).Hash -ne $oldHash) { throw 'Incomplete upgrade modified the existing installation.' }

    # A running older launcher should close normally before being replaced.
    $proc = Start-Process -FilePath $app -PassThru
    for ($i = 0; $i -lt 40; $i++) {
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { throw 'Legacy test window was not ready.' }
    & $helper $payload $bundled
    if ($LASTEXITCODE -ne 0) { throw 'In-place upgrade failed.' }
    if (-not $proc.WaitForExit(5000)) { throw 'The older application did not exit.' }
    if ((Get-FileHash $app).Hash -ne $expected) { throw 'New application was not installed.' }
    foreach ($name in $hashes.Keys) {
        if ((Get-FileHash (Join-Path $root $name)).Hash -ne $hashes[$name]) { throw "Upgrade changed protected file: $name" }
    }
    if ((Get-FileHash (Join-Path $root 'ui/1.0.0/index.html')).Hash -ne $fallbackHash) { throw 'Bundled fallback changed.' }
    if (Get-ChildItem $root -Directory -Filter 'bin.previous-*') { throw 'Known older binaries were not cleaned up.' }

    # Unknown files in the old application folder must not be deleted.
    Set-Content (Join-Path $bin 'user-owned.txt') 'Do not remove'
    & $helper $payload $bundled
    if ($LASTEXITCODE -ne 0) { throw 'Upgrade with unexpected file failed.' }
    $backups = @(Get-ChildItem $root -Directory -Filter 'bin.previous-*')
    if ($backups.Count -ne 1 -or -not (Test-Path (Join-Path $backups[0].FullName 'user-owned.txt'))) { throw 'Unexpected file was not preserved.' }
    Remove-Item $backups[0].FullName -Recurse -Force
    Write-Host 'Verified graceful close, replacement, cleanup, and settings preservation.'
} finally {
    if ($proc -and -not $proc.HasExited) {
        # Only a CI-owned mock process can ever be stopped by this test.
        Stop-Process -Id $proc.Id -Force
    }
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}

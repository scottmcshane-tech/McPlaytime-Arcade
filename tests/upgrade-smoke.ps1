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

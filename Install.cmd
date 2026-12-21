@echo off
setlocal EnableExtensions
title McPlaytime Arcade - Install
cd /d "%~dp0"
echo.
echo  McPlaytime Arcade - Windows 10 / 11 x64
echo  Installs for your Windows account; no administrator rights required.
echo.
set "BUILDONLY="
if /i "%~1"=="--build-only" set "BUILDONLY=1"
if not exist "launcher\Launcher.cs" (
 echo ERROR: Extract the complete GitHub ZIP before running Install.cmd.
 goto failed
)
if not exist "releases\1.0.0\index.html" (
 echo ERROR: The bundled interface is missing.
 goto failed
)
if not exist "launcher\McPlaytime-arcade-v1.ico" (
 echo ERROR: The bundled arcade icon is missing.
 goto failed
)
if /i not "%PROCESSOR_ARCHITECTURE%"=="AMD64" if /i not "%PROCESSOR_ARCHITEW6432%"=="AMD64" (
 echo ERROR: This installer is for x64 Windows, including your AtomMan.
 goto failed
)
set "ROOT=%LOCALAPPDATA%\McPlaytimeArcade"
set "BIN=%ROOT%\bin"
set "APP=%BIN%\McPlaytime.exe"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
 echo ERROR: Windows .NET Framework compiler not found.
 goto failed
)
tasklist /FI "IMAGENAME eq McPlaytime.exe" /NH | find /I "McPlaytime.exe" >nul
if not errorlevel 1 (
 echo ERROR: Exit McPlaytime from its system tray menu and retry.
 goto failed
)
set "SDKVER=1.0.2903.40"
set "SDK=%TEMP%\McPlaytime-WebView2-%RANDOM%-%RANDOM%"
mkdir "%SDK%" || goto failed
echo Downloading Microsoft WebView2 SDK...
curl.exe --fail --location --proto "=https" --tlsv1.2 --retry 2 "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/%SDKVER%/microsoft.web.webview2.%SDKVER%.nupkg" -o "%SDK%\webview2.nupkg"
if errorlevel 1 goto failed
tar.exe -xf "%SDK%\webview2.nupkg" -C "%SDK%"
if errorlevel 1 goto failed
set "LIB=%SDK%\lib\net462"
if not exist "%LIB%\Microsoft.Web.WebView2.WinForms.dll" set "LIB=%SDK%\lib\net45"
if not exist "%LIB%\Microsoft.Web.WebView2.WinForms.dll" set "LIB=%SDK%\lib\net48"
if not exist "%LIB%\Microsoft.Web.WebView2.WinForms.dll" (
 echo ERROR: The downloaded SDK does not contain the expected .NET Framework files.
 goto failed
)
set "LOADER=%SDK%\runtimes\win-x64\native\WebView2Loader.dll"
if not exist "%LOADER%" set "LOADER=%SDK%\build\native\x64\WebView2Loader.dll"
if not exist "%LOADER%" (
 echo ERROR: The SDK does not contain the expected x64 WebView2 loader.
 goto failed
)
if not exist "%BIN%" mkdir "%BIN%" || goto failed
if not exist "%ROOT%\ui\1.0.0" mkdir "%ROOT%\ui\1.0.0" || goto failed
echo Building Windows application...
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll /reference:"%LIB%\Microsoft.Web.WebView2.Core.dll" /reference:"%LIB%\Microsoft.Web.WebView2.WinForms.dll" /win32manifest:"launcher\Launcher.manifest" /win32icon:"launcher\McPlaytime-arcade-v1.ico" /out:"%SDK%\McPlaytime.exe" "launcher\Launcher.cs"
if errorlevel 1 goto failed
copy /y "%LIB%\Microsoft.Web.WebView2.Core.dll" "%BIN%\" >nul || goto failed
copy /y "%LIB%\Microsoft.Web.WebView2.WinForms.dll" "%BIN%\" >nul || goto failed
copy /y "%LOADER%" "%BIN%\WebView2Loader.dll" >nul || goto failed
copy /y "launcher\McPlaytime-arcade-v1.ico" "%BIN%\" >nul || goto failed
copy /y "%SDK%\McPlaytime.exe" "%APP%" >nul || goto failed
copy /y "releases\1.0.0\index.html" "%ROOT%\ui\1.0.0\index.html" >nul || goto failed
rmdir /s /q "%SDK%"
echo.
echo  Installation complete.
if defined BUILDONLY exit /b 0
echo  Opening McPlaytime settings...
start "" "%APP%" --setup
exit /b 0

:failed
echo.
echo  Installation did not complete. Please note the error above.
if not defined BUILDONLY pause
exit /b 1

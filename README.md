# McPlaytime Arcade

Full-screen Windows launcher for Steam Big Picture, RetroBat, and LUMOplay, with animated artwork, retro pixel typography, and a neon marquee.

## Install on your x64 Windows arcade PC

1. Download [the project ZIP](https://github.com/scottmcshane-tech/McPlaytime-Arcade/archive/refs/heads/main.zip).
2. **Extract all files** to a folder, then double-click `Install.cmd`. It builds the local Windows app using the .NET Framework compiler included with Windows and downloads Microsoft's pinned WebView2 SDK. No administrator privileges are required.
3. Choose the installed RetroBat and LUMOplay executable or shortcut, select your projector under Menu display, and save. Steam opens through its registered Big Picture protocol.
4. Leave automatic startup and interface updates checked if desired.

Requires Windows 10/11 x64 (designed for AtomMan) and Microsoft Edge WebView2 Runtime. Windows 11 normally includes the runtime; if missing, [download the Evergreen Runtime from Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/#download-section).

The installer is source-based and is not Authenticode-signed. It does not disable Windows security settings. Review the source and install only from this repository. If the installer reports an error, copy the error rather than disabling security protections.

## Update the Windows app icon (host 1.0.1)

![McPlaytime mini arcade icon](launcher/McPlaytime-arcade-preview.png)

The app, desktop shortcut, taskbar, and system tray now use a custom neon miniature arcade cabinet icon. If you already installed McPlaytime, exit it from the system tray, download and extract the current project ZIP, and run `Install.cmd` again. Existing settings and startup preference are retained. This native-host update cannot be delivered by the HTML-only interface updater.

## Daily use

- Arrow keys, mouse, or compatible arcade controller: choose a tile. Enter, A, or the first joystick button: open it.
- **Ctrl + Alt + M** returns to the launcher. The desktop shortcut, taskbar, and system tray also restore it.
- **F2** or Settings opens the settings dialog. Esc or Desktop minimizes the launcher.
- To avoid competing for a projector, controls, or camera, exit the game or activity normally before opening another.
- Controller support depends on the USB encoder's Windows mapping; disable controller polling if a device causes unwanted selections.
- Disable Steam and LUMOplay's own automatic startup if they compete with the launcher. Windows sign-in is required; the installer does not change sign-in settings.

## Automatic updates

The native host and the interface are separate. At sign-in/launch (and periodically while the menu is active), the host reads the repository's trusted HTTPS `release.json` manifest and downloads **only** the versioned HTML interface. The SHA-256 checksum must match before it switches versions. It preserves the prior version and all local settings; if offline or a checksum fails, the installed version remains usable. Settings includes Check for updates and Restore previous version. A restored version is not automatically reinstalled until a newer release is published. The interface has no external network access and can call only a fixed set of launcher actions.

**New artwork, animations, typography, layout, and other interface changes** can be released automatically. A change to the native Windows host itself requires downloading and running a newer installer; automatic replacement of executable code is intentionally not enabled. The public repository is the update trust root: secure the GitHub account with 2FA, review approved commits, and restrict write access. Checksums verify integrity, not independence from the repository owner.

Local storage: `%LOCALAPPDATA%\McPlaytimeArcade` (application, UI version folders, settings, WebView2 profile). ROMs, games, controller settings from the other programs, and personal data are not uploaded. No telemetry.

## Development and release workflow

The current published interface is `releases/1.0.0/index.html`. Open the HTML in a browser for a simulated preview; no real programs will launch in browser mode.

To publish an approved interface:
1. Make a new version folder, e.g. `releases/1.0.1/index.html`. Do not overwrite published version folders.
2. Test the HTML in a browser and, when possible, on Windows.
3. Generate the manifest: `python tests/make-release.py 1.0.1` (or compute SHA-256 manually).
4. Commit the new folder and `release.json` together. The next update check receives that version.
5. Keep the initial bundled interface and prior releases available for recovery.

The native host is in `launcher/Launcher.cs`. Any host contract change should raise `minimumHost` in the manifest and be delivered with a new installer.

## Remove

Disable startup in Settings, exit McPlaytime from the tray, remove its desktop shortcut, and delete `%LOCALAPPDATA%\McPlaytimeArcade`. This does not delete game libraries.

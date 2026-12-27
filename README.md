# McPlaytime Arcade

Full-screen Windows launcher for Steam Big Picture, RetroBat, LUMOplay, and Playnite fullscreen, with animated artwork, retro pixel typography, an animated hyperspace starfield, and a neon marquee.

## Install on your x64 Windows arcade PC

1. Download [the project ZIP](https://github.com/scottmcshane-tech/McPlaytime-Arcade/archive/refs/heads/main.zip).
2. **Extract all files** to a folder, then double-click `Install.cmd`. It builds the local Windows app using the .NET Framework compiler included with Windows and downloads Microsoft's pinned WebView2 SDK. No administrator privileges are required.
3. Choose the installed RetroBat, LUMOplay, and Playnite executable or shortcut, select your projector under Menu display, and save. Steam opens through its registered Big Picture protocol.
4. Leave automatic startup and interface updates checked if desired.

Requires Windows 10/11 x64 (designed for AtomMan) and Microsoft Edge WebView2 Runtime. Windows 11 normally includes the runtime; if missing, [download the Evergreen Runtime from Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/#download-section).

The installer is source-based and is not Authenticode-signed. It does not disable Windows security settings. Review the source and install only from this repository. If the installer reports an error, copy the error rather than disabling security protections.

## Upgrade the Windows app (host 1.0.15)

![McPlaytime four-player pedestal icon](launcher/McPlaytime-pedestal-preview.png)

The app, desktop shortcut, taskbar, and system tray use a custom neon miniature arcade cabinet icon. To upgrade, download and extract the current project ZIP, then run `Install.cmd` again. The installer detects the existing app, builds the replacement, asks only the installed McPlaytime process to close normally, and swaps its application folder. No separate uninstall is needed. Existing settings, startup preference, game paths, interface history and WebView2 profile are preserved; Steam, RetroBat, and LUMOplay are not closed or modified. If a dialog or an unresponsive launcher prevents a normal close, exit McPlaytime from its tray and retry. Unexpected files in the old application folder are kept in a recovery folder, and a failed swap attempts to restore the previous application. Install 1.0.3 once to enable future in-app Windows updates. After that, select **Settings → Check for updates** and confirm a newer Windows version if offered. The app downloads an exact commit's fixed installer files from GitHub, checks each SHA-256 digest, and runs the verified installer locally with your existing Windows permissions. No manual ZIP download is needed for future versions. Native installation is never unattended; the source-based installer is unsigned and the repository remains the trust root. Interface updates continue automatically.

[Preview the upgraded neon marquee (previous three-tile menu)](previews/McPlaytime-1.0.10.jpg)

Menu 1.0.13 renames the classic RetroBat tile **RETROCADE** and refreshes the **MODERN ARCADE** artwork with a contemporary immersive arcade pod. Modern Arcade opens Playnite fullscreen; all launch mappings are unchanged. It requires Windows host 1.0.6 or later. Host 1.0.8 also includes the approved four-tile interface and activates it locally during startup, without a separate menu download.

The menu includes a continuous white Sinden tracking rectangle (2% of the viewport height), a black outer margin (3%), and a black separation band (1%). The border uses the launcher display only and does not intercept pointer input. Run and calibrate the Sinden software separately. RetroBat, Steam and LUMOplay have their own display and lightgun configurations; the launcher's border does not overlay those applications.

## Steam icon attribution

The Steam selection tile uses the [Steam brand glyph from Font Awesome Free 7.3.1](https://github.com/FortAwesome/Font-Awesome/blob/7.x/svgs/brands/steam.svg) (Fonticons, Inc.; [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)), with a blue color treatment. Steam and the Steam logo are trademarks of Valve Corporation. The Steam tile's text uses custom geometric lettering rather than a proprietary font. McPlaytime is a personal launcher and is not affiliated with or endorsed by Valve.

## Daily use

- Joystick or arrow keys: left/right moves along a row; down jumps from a game tile to Settings, and up returns to the game row. From Settings, left selects Music and right cycles through Desktop and Controller setup. A or the first joystick button opens or toggles the highlighted control. B or the second button returns from the footer.
- In Settings, move between fields using the joystick; A selects buttons or toggles checkboxes, and B cancels. Windows file-picker and confirmation dialogs may still require mouse or keyboard.
- **Ctrl + Alt + M** returns to the launcher. The desktop shortcut, taskbar, and system tray also restore it.
- **F2** or Settings opens the settings dialog. Esc or Desktop minimizes the launcher.
- To avoid competing for a projector, controls, or camera, exit the game or activity normally before opening another.
- **MODERN ARCADE** defaults to `C:\Playnite\Playnite.FullscreenApp.exe`; choose the correct fullscreen executable in Settings if it is installed elsewhere.
- XOutput starts with McPlaytime and is reused before Steam, Retrocade (RetroBat), and Modern Arcade (Playnite). It stays running across app switches and launcher exit; Wall Play does not require it. The default path is `%USERPROFILE%\Downloads\XOutput\XOutput.exe` if present; use Settings → XOutput to choose a different existing executable or clear the field to disable automatic startup. Enable automatic startup for all four mappings in XOutput itself, and keep XOutput allowed in HidHide. The launcher normally requires four separate XInput coin presses before showing the main menu; the startup screen also has a session-only Skip option for troubleshooting. It does not change HidHide or XOutput mappings.
- Controller support depends on the USB encoder's Windows mapping; disable controller polling if a device causes unwanted selections.
- Disable Steam and LUMOplay's own automatic startup if they compete with the launcher. Windows sign-in is required; the installer does not change sign-in settings.

## Four-player coin-in calibration (Windows host 1.0.15)

At every McPlaytime startup, the black coin-in screen flashes INSERT COIN and asks for **Blue → Red → Green → Yellow**, in that order. Each accepted coin drops into the corresponding illuminated slot and displays READY PLAYER 1–4. The coin doors feature recessed brushed steel, beveled dark cabinetry, illuminated color accents, and a custom silver arcade-pilot token with a reeded edge, spinning insertion animation, moving chrome reflections across the engraved face and reeded rim, and brief impact glow. The artwork is embedded in the Windows host and requires no additional downloads. Each valid coin press plays a short metallic arcade coin-drop sound timed to the insertion animation. The effect is embedded in the host and works offline, independent of the background music setting; rejected or held coin presses do not play it. Every station must be a different XInput controller. A held coin, simultaneous presses, and repeated presses from the same station cannot fill additional slots. After the fourth coin is released, the menu opens. Use **Controller setup** in the main menu or system tray to repeat the process; a detected controller disconnect also requires recalibration when returning to the launcher.

In XOutput, the cabinet's physical coin button on each station must be mapped to the virtual Xbox **Back / Select** button (not Start). Keep all four virtual controllers started. Close other physical or virtual Xbox pads so the four XInput slots belong to the four cabinet stations. If the screen cannot detect all four, press F2 for Settings (check the XOutput executable and controller mappings), or Esc for the Windows desktop. Select **Skip** at the bottom of the coin-in screen to enter the main menu and launch apps without waiting for four controllers. Skip is for troubleshooting only: it lasts until McPlaytime is restarted or Controller setup is selected, does not record an unverified player order, does not modify previous mappings, and bypasses the four-controller prelaunch check and per-launch XOutput startup/wait. Existing automatic XOutput startup at McPlaytime launch is unchanged.

The current session's confirmed color order is saved to local `%LOCALAPPDATA%\McPlaytimeArcade\controller-order.json` (XInput slots are zero-based). Steam's join order is unchanged. For Retrocade, McPlaytime attempts to apply only the four player-index settings in the existing `emulators\retroarch\retroarch.cfg`, when the configured executable points to the RetroBat folder, the driver is explicitly XInput, all four current indices are unique and valid, and RetroArch is not running. A uniquely named backup is saved before an atomic replacement; no buttons, remaps, mice, guns, or hotkeys are changed. RetroBat's controller autoconfiguration must remain off for this order to take effect, and game/core overrides can supersede the base configuration. If these checks fail, no emulator config is edited. Check the status message for the result. The order is also saved as a standalone MAME controller configuration (`mcplaytime-mame-ctrlr.cfg`, for use with MAME's XInput provider and `-ctrlr`) and RetroArch index fragment (`retrocade-player-order.cfg`) in the same local folder. Standalone MAME and TeknoParrot profiles are **not automatically modified** until their input providers and configuration paths are verified on the arcade PC. See the [MAME stable controller IDs documentation](https://docs.mamedev.org/advanced/devicemap.html) and [RetroBat controller configuration](https://wiki.retrobat.org/controllers/controller-configuration).

The coin screen determines the station identity you enter; it cannot independently know the physical colour of four identical devices. Press the prompted station, not another station's coin button. If the order was entered incorrectly, repeat Controller setup.

## Automatic updates

Version 1.0.5 bypasses cached manifest responses by adding a unique request identifier. Manual update checks first query the public GitHub repository Contents API and fall back to a fresh raw download, so recently published menu or Windows releases are less likely to be hidden by an older CDN response. No GitHub credentials are stored or required.

The native host and the interface are separate. At sign-in/launch (and periodically while the menu is active), the host reads the repository's trusted HTTPS `release.json` manifest and downloads **only** the versioned HTML interface. The SHA-256 checksum must match before it switches versions. It preserves the prior version and all local settings; if offline or a checksum fails, the installed version remains usable. Settings includes Check for updates and Restore previous version. A restored version is not automatically reinstalled until a newer release is published. The interface has no external network access and can call only a fixed set of launcher actions.

The menu includes an offline background playlist: Arcade Background 1, followed by Coin Op Chaos and Press Start to Play, repeating in order at 35% volume. Music pauses when the launcher is minimized, another app is active, or Settings is open, and resumes on return. Use the Music button to turn it off or on; the preference is saved locally. If the runtime blocks automatic audible playback, press the Music button or interact with the menu to start it.

**New artwork, animations, typography, layout, and other interface changes** can be released automatically. Native host updates are detected and offered through the in-app update check; installing one requires an explicit confirmation. The public repository is the update trust root: secure the GitHub account with 2FA, review approved commits, and restrict write access. Checksums verify integrity, not independence from the repository owner.

Local storage: `%LOCALAPPDATA%\McPlaytimeArcade` (application, UI version folders, settings, WebView2 profile). ROMs, games, controller settings from the other programs, and personal data are not uploaded. No telemetry.

## Development and release workflow

The current published interface is `releases/1.0.16/index.html`. Open the HTML in a browser for a simulated preview; no real programs will launch in browser mode.

To publish an approved interface:
1. Make a new version folder, e.g. `releases/1.0.14/index.html`. Do not overwrite published version folders.
2. Test the HTML in a browser and, when possible, on Windows.
3. Generate the manifest: `python tests/make-release.py 1.0.14 1.0.6` (or compute SHA-256 manually).
4. Commit the new folder and `release.json` together. The next update check receives that version.
5. Keep the initial bundled interface and prior releases available for recovery.

The native host is in `launcher/Launcher.cs`. Any host contract change should raise `minimumHost` in the interface manifest. For a Windows release, commit the complete installer source first, then publish `host-release.json` with its version, exact commit SHA, and SHA-256 hashes of all seven files listed in `HostUpdates.Files`. Never change a published source commit. The installer is always built locally and confirmed by the user.

## Remove

Disable startup in Settings, exit McPlaytime from the tray, remove its desktop shortcut, and delete `%LOCALAPPDATA%\McPlaytimeArcade`. This does not delete game libraries.


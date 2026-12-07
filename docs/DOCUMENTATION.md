# Controller Console - Full Documentation

Welcome to the complete user and technical documentation for **Controller Console - The Gaming Device Manager** for Windows.

---

## Table of Contents

1. [Overview](#1-overview)
2. [System Requirements & Installation](#2-system-requirements--installation)
3. [Running, Privileges & System Tray Behavior](#3-running-privileges--system-tray-behavior)
4. [User Interface Walkthrough](#4-user-interface-walkthrough)
5. [Live Telemetry & Hardware Previews](#5-live-telemetry--hardware-previews)
   - [Game Controllers (XInput & WinMM)](#51-game-controllers-xinput--winmm)
   - [Multiplayer Light Gun Hub & Raw Input](#52-multiplayer-light-gun-hub--raw-input)
   - [VR Headsets, Motion Controllers & OpenXR Status](#53-vr-headsets-motion-controllers--openxr-status)
   - [Live Microphone Monitor](#54-live-microphone-monitor)
   - [Live Webcam & Capture Preview](#55-live-webcam--capture-preview)
6. [Driver Control, Handle-Lock Resolution & Safety Warnings](#6-driver-control-handle-lock-resolution--safety-warnings)
   - [How Enabling & Disabling Works](#61-how-enabling--disabling-works)
   - [Critical Hardware Safety Warnings](#62-critical-hardware-safety-warnings)
   - [Resolving Locked Device Handles ("Applications Using Controller")](#63-resolving-locked-device-handles-applications-using-controller)
7. [Settings, Persistence & CLI Options](#7-settings-persistence--cli-options)
8. [Building & Packaging a GitHub Release ZIP](#8-building--packaging-a-github-release-zip)
9. [Troubleshooting & Recovery](#9-troubleshooting--recovery)
10. [Architecture & Source Code Reference](#10-architecture--source-code-reference)

---

## 1. Overview

**Controller Console** is a native Windows desktop utility built with **.NET 10** and **Avalonia UI 12** that combines:

- **Gaming-first device enumeration** (gamepads, racing wheels, flight sticks/HOTAS, arcade sticks, multiplayer light guns, keyboards, mice, and full system hardware).
- **40Hz live input telemetry** without needing third-party drivers or background bloat.
- **Instant PnP / USB driver toggling** with built-in kernel handle inspection to close locking apps and avoid Windows reboots.
- **On-demand microphone & webcam hardware previews** with strict resource teardown so capture hardware never stays active after deselection.

---

## 2. System Requirements & Installation

### Requirements
- **OS:** Windows 10 (1809+) or Windows 11 (x64)
- **Permissions:** Administrator privileges (requested via UAC) for enabling/disabling Windows device drivers and inspecting open process handles.
- **Runtime:** Included automatically if using a self-contained GitHub Release ZIP, or [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) for framework-dependent builds.

### Installing from the GitHub Release ZIP
Controller Console is shipped as a portable `.zip` archive on the GitHub Releases page:

1. Download `ControllerConsole-<version>-win-x64.zip` from **[Releases](https://github.com/johnearnshaw/ControllerConsole/releases)**.
2. Extract the entire archive to a permanent directory (e.g., `C:\Tools\ControllerConsole\`).
   > **Important:** Do not run `ControllerConsole.exe` directly from inside the temporary ZIP preview folder in Windows Explorer. Always extract all files first so settings and the optional "Start with Windows" task point to a permanent path.
3. Launch **`ControllerConsole.exe`**.
4. *(Optional)* Create a Start Menu or Desktop shortcut to `ControllerConsole.exe --show` if you want double-clicking the shortcut to always open the main window immediately.

### Updating
1. Right-click the Controller Console tray icon and choose **Exit**.
2. Extract the new release `.zip` over your existing folder (your settings live in `%LocalAppData%\ControllerConsole\settings.json`, so they are preserved automatically).
3. Launch `ControllerConsole.exe`.

### Uninstalling
1. If you enabled **Start with Windows**, uncheck it in the system tray menu first (this removes the scheduled task / startup entry).
2. Click **Exit** in the tray menu.
3. Delete the extracted folder and optionally remove `%LocalAppData%\ControllerConsole\`.

---

## 3. Running, Privileges & System Tray Behavior

### Single-Instance System Tray App
- Controller Console enforces a **single running instance** using a local Windows mutex.
- Starting `ControllerConsole.exe` without arguments launches silently into the **system tray** so it never flashes a window when starting with Windows.
- Launching `ControllerConsole.exe` a second time signals the existing instance to bring its main window to the foreground.
- Closing the main window (`X`) **hides** it back into the tray (and immediately stops all live polling, Raw Input monitoring, microphone listening, and webcam streaming to save CPU/battery). Use **Exit App** or tray → **Exit** to terminate the process.

### Administrator Privileges
- The application manifest (`app.manifest`) uses `asInvoker`, so Controller Console launches normally without forcing a UAC prompt at startup.
- When opened without Administrator rights, Controller Console displays a startup message box (with a **"Don't ask again"** option) and an amber **Elevation Banner** with a one-click **Restart as Admin** button.
- You can inspect hardware, live controller telemetry, and GPU sensors without admin rights; non-elevated driver toggles invoke an elevated one-shot helper (`--set-device`) via UAC.

### Start with Windows
- Right-click the tray icon → **Start with Windows**.
- On Windows, `StartupRegistrationService` registers an elevated logon Task Scheduler entry (with a Registry `Run` key fallback) so Controller Console starts cleanly in the system tray at sign-in without a UAC prompt on every boot.

---

## 4. User Interface Walkthrough

### Header Toolbar & Overflow Menu (`⋮`)
- **Refresh Icon Button:** Compact circular-arrow icon button that triggers a full PnP + Raw Input hardware rescan. Controller Console also listens for Windows PnP arrival/removal notifications (`CM_Register_Notification`) and refreshes automatically when USB devices connect or disconnect.
- **3-Dot Menu (`⋮`):** Houses the search filter box (`Filter devices, VID/PID...`), **Show disconnected** toggle, **Dark Mode** toggle (both saved automatically to `settings.json`), and **Exit Controller Console**. When a search filter is active, the 3-dot button highlights subtly with a cyan outline.

### Selected Device Inspector Menu (`⋮`)
- Next to **← Back to Overview**, a dedicated **3-dot menu (`⋮`)** provides per-device actions:
  - **Try Disable on Close** *(game controllers only)*: Marks one or more gamepads to be disabled automatically whenever Controller Console exits or Windows restarts/shuts down (via `WM_QUERYENDSESSION` / `WM_ENDSESSION` + `ShutdownBlockReasonCreate`). Requires Administrator rights; skipped cleanly if non-admin so shutdown is never blocked by a UAC prompt.
  - **Windows Driver Details…**: Launches the native Windows Device Properties dialog (`rundll32.exe devmgr.dll,DeviceProperties_RunDLL /DeviceID`) for the exact selected device, providing direct access to **Update Driver**, **Roll Back Driver**, **Disable**, **Uninstall**, and full driver event logs.

### Responsive Layout, Scaling Scrollbars & Window Memory
- The window uses a **resizable horizontal split layout**: drag the center grip bar to give more vertical space to either the top device list or the bottom live inspector.
- When resized to compact widths (`≤ 760` DIPs), the header automatically hides the `"Gaming Device Manager"` badge so the title and compact icon buttons stay uncluttered.
- All truncated text across the app displays an ellipsis (`…`) and automatically reveals the full text in a tooltip on hover.
- All scrollbars use a sleek custom theme whose track width, thumb thickness, and minimum thumb length **dynamically scale down** as the window shrinks (down to `640×460`).
- App windows (**Main Window** and **Applications Using Controller**) automatically remember their last size, screen position, maximized state, and split-pane ratio in `settings.json`, validating against currently connected monitors so they always reopen in the same form factor unless that screen space is no longer available.

### Device Tabs
1. **Game Controllers** - Curated list of XInput, Xbox GIP, PlayStation DualSense/DualShock, Nintendo Switch, DirectInput/HID gamepads, racing wheels/pedals, flight sticks/HOTAS, and arcade fight sticks. Includes a **Set Default** button to assign the tray menu's quick-toggle target.
2. **All Input Devices** - Combines Light Guns, Game Controllers, Keyboards, Mice/Trackballs/Spinners, Touchpads, Drawing Tablets, Stream Decks, and Head Trackers, with category filter chips.
3. **All Devices** - Comprehensive view of system and gaming hardware: GPUs, CPUs (grouped cleanly by model with logical thread counts), Controllers, Light Guns, Displays/Monitors, Audio/Microphones, Keyboards, Mice, Storage/NVMe, Network/Wi-Fi, Bluetooth, Cameras/Webcams, USB Controllers/Hubs, and System/Chipset devices.
4. **⚠ Unknown Devices** *(conditional)* - Matches Windows Device Manager's **"Other devices"** / Unknown class and missing-driver entries (e.g., Code 28, Code 43 descriptor failure). **Automatically hidden** when zero unknown devices exist; when present, displays Hardware IDs and a one-click **Copy Hardware IDs** button for quick driver lookup.

### Bottom Hardware Telemetry Status Bar
- Displays live **temperatures** (color-coded cyan/amber/red with a persistent **°C / °F** toggle) and **fan speeds** (RPM and/or %) along the bottom edge of the window while visible.
- Supports **Intel CPUs, chipsets/PCH & Intel Arc/iGPUs**, **NVIDIA GeForce/RTX/Quadro GPUs**, **AMD Ryzen CPUs/APUs & Radeon GPUs**, **Motherboard SuperIO / Laptop EC & USB fan controllers**, and **NVMe/SATA SSDs** via in-process **LibreHardwareMonitorLib**, native **AMD ADL2** (`atiadlxx.dll`), native **NVIDIA NVML** (`nvml.dll`), **HWiNFO64 shared memory**, and Windows WMI. Hovering the bar displays a full breakdown of every detected sensor and its source.

### Clicking a Device Row
- **Click any device card** to open the **Selected Device Inspector** in the bottom half (hero visual/live preview on the left, full driver & hardware metadata table on the right, plus **Copy Instance ID** and **Inspect Locking Apps** buttons).
- **Click the selected card again** or click **← Back to Overview** to return to the tab's overview dashboard.

---

## 5. Live Telemetry & Hardware Previews

All live monitors run **only while the main window is visible**. Hiding the window to the tray or closing it halts every live loop and releases every device handle.

### 5.1 Game Controllers (XInput & WinMM)
- Polled at **40Hz (25ms)** via `xinput1_4.dll` (with `xinput9_1_0.dll` fallback) and `winmm.dll` (`joyGetPosEx` / `joyGetDevCapsW`).
- Automatically deduplicates Xbox controllers that appear in both XInput and WinMM while enriching the XInput slot with exact VID/PID metadata.
- Displays custom vector artwork per controller style (`Xbox`, `PlayStation`, `Nintendo Switch`, `Racing Wheel`, `Flight Stick`, `Arcade Stick`, `Generic Gamepad`) showing:
  - Live left/right analog stick deflection & deadzone-filtered coordinates
  - Analog trigger pressure bars (`LT/RT`, `L2/R2`, `ZL/ZR`)
  - Real-time button & D-pad highlights
  - Battery level (for supported XInput controllers)
  - **Rumble / Test Rumble** pulse button to physically identify which controller corresponds to which player slot.

### 5.2 Multiplayer Light Gun Hub & Raw Input
- Uses the Windows **Raw Input API** (`GetRawInputDeviceList` + `HWND_MESSAGE` `WM_INPUT` sink) across Mouse/Pointer, Keyboard, Digitizer/Pen/Stylus/Touchpad/Touchscreen (`0x0D`), Multi-axis (`0x01/0x08`), and Consumer Control (`0x0C/0x01`) HID usages-matching both USB VID/PID and Bluetooth/BLE device addresses-to provide live reactive motion, click, contact, and button feedback for:
  - **Steering Wheels & Sim-Racing Gear** (Logitech, Thrustmaster, Fanatec, MOZA, Simagic, Simucube, Asetek, Cammus, PXN, Heusinkveld - rotating wheel angle, spoke buttons, paddle shifters, and 3-pedal Clutch/Brake/Gas meters)
  - **Styluses, Drawing Tablets, Precision Touchpads & Touchscreens** (Wacom, Surface Pen, Huion, XP-Pen, Xencelabs - live nib/touch coordinate tracking, tip contact, and barrel button feedback)
  - **Bluetooth Pointers, Presenters, Air Mice, Trackballs, Spinners, Macro Decks & 3D Controllers**
  - **Smart Rings, Wearables, Bluetooth Remotes, HID Sensors/IMUs & IoT Bridges** (Oura, Galaxy Ring, Ultrahuman, RingConn, BLE scroll rings, Zigbee/Matter/ESP32/Arduino nodes)
- Recognizes major light gun hardware automatically and assigns distinct **Player 1–4** badges and colors:
  - **Sinden Lightgun** (Black, Blue, Red, Recoil, P1–P4 variants)
  - **GUN4IR** (Arduino Leonardo / Pro Micro custom PIDs)
  - **Ultimarc AimTrak** (Gun IDs 1–4)
  - **OpenFIRE** (RP2040 IR light guns, P1–P4)
  - **RetroShooter / RS3 Reaper / Blamcon / EMS TopGun / Act Labs**
  - **Mayflash DolphinBar / Nintendo Wiimote IR**
  - Generic HID Game Controls Gun Devices (`Usage Page 0x05`, `Usage 0x03`)
- Selecting a light gun, mouse, or keyboard displays live Raw Input aim reticle movement, trigger/click states, and event counters.

### 5.3 VR Headsets, Motion Controllers & OpenXR Status
- Controller Console automatically recognizes connected VR hardware and groups composite USB interfaces into clean hardware entries while keeping individual motion controllers, trackers, and base stations distinct:
  - **Meta / Oculus:** Quest 2 / Quest 3 / Quest 3S / Quest Pro (Link), Rift CV1, Rift S, Touch Controllers, Rift Sensors
  - **Valve / SteamVR:** Valve Index HMD & Knuckles Controllers, Watchman Dongles, Lighthouse Base Stations, Tundra Trackers
  - **HTC Vive:** Vive, Vive Pro / Pro 2, Cosmos, Focus / XR Elite, Vive Ultimate Trackers, Link Box
  - **Sony PlayStation VR / VR2:** PS VR2 Headset, Sense Left/Right Controllers, PC Adapter, PS VR1
  - **Windows Mixed Reality & Enthusiast HMDs:** HP Reverb G2, Samsung Odyssey/Odyssey+, Bigscreen Beyond, Pico, Pimax, Varjo, SlimeVR, and Windows `Holographic` / `MixedReality` devices
- **Low-Key By Default:** When no VR headset or VR controller is connected, all VR UI (the header badge, VR Hub card, VR summary card, VR filter chip, and VR tray submenu) remains **completely hidden** so the interface stays clean and uncluttered.
- **Active VR Hub:** As soon as VR hardware is connected, Controller Console surfaces a violet **VR Hardware Hub** with bespoke vector artwork (Headset, 6DoF Motion Controllers, Base Station/Tracker), detects your active **OpenXR runtime** (`SteamVR`, `Meta Quest Link`, `Virtual Desktop VDXR`, `Windows Mixed Reality`, `PimaxXR`, `Varjo`, etc.) and running VR services, and adds a quick-toggle **VR Devices** submenu to the system tray.

### 5.4 Live Microphone Monitor
- Audio capture endpoints (identified via WASAPI `{0.0.1.00000000}` endpoint IDs and microphone hardware descriptors) are labeled **Microphone / Audio Input**.
- When you **select a connected, enabled microphone**, `AudioInputMonitor` opens the exact matched WinMM `waveIn` capture device (matching via `DRV_QUERYFUNCTIONINSTANCEID` with fuzzy name fallback) and renders a **16-bar live spectrum visualizer, Peak VU meter, and real-time dB readout** at 40Hz.
- **Guaranteed Deactivation:** The microphone is strictly released (`waveInStop` → `waveInReset` → `waveInUnprepareHeader` → `waveInClose`) the instant any of the following occur:
  - You click the selected row again or click **← Back to Overview**
  - You select a different device or switch tabs
  - You click **Stop Listening**
  - You disable or unplug the microphone
  - You hide the window to the system tray or exit Controller Console
- Selecting speakers or playback-only outputs never opens a microphone capture stream.

### 5.5 Live Webcam & Capture Preview
- When you **select a connected, enabled camera/webcam** (`DeviceCategory.Camera`), `CameraPreviewService` uses **Windows Media Foundation** (`MFEnumDeviceSources` + `IMFSourceReader` with `MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING`) to match the exact camera via its symbolic link / VID-PID / friendly name.
- Captures lightweight preview frames (preferring ~640px width converted to BGRA/RGB32 at ~24 FPS) and renders them live inside the bottom inspector panel with a `● LIVE <width>×<height> <FPS>` overlay.
- **Guaranteed Deactivation:** Just like microphones, the camera stream immediately tears down (`IMFSourceReader` release → `IMFMediaSource.Shutdown()` → `IMFActivate.ShutdownObject()` → `MFShutdown()`) whenever you deselect the camera, switch devices/tabs, click **Stop Camera Preview**, disable the camera, hide the window, or exit-turning the camera's hardware LED off right away.

---

## 6. Driver Control, Handle-Lock Resolution & Safety Warnings

### 6.1 How Enabling & Disabling Works
Controller Console manages devices using Windows' native **Configuration Manager (`CfgMgr32`)** and **SetupAPI** interfaces:
- **USB Unplug Mode:** For eligible dedicated USB game controllers (where no sibling keyboard, mouse, audio, network, camera, or storage interface shares the USB composite parent), Controller Console targets the physical USB device node so disabling behaves identically to physically unplugging the controller-hiding it completely from games and `joy.cpl`.
- **Clean Handle Release:** Before disabling a currently selected microphone or webcam, Controller Console automatically stops its own preview stream so it never blocks its own disable request.

### 6.2 Critical Hardware Safety Warnings
To protect you from accidentally locking yourself out of your PC, Controller Console displays a clear **warning confirmation dialog** before disabling critical hardware:

- **Primary Display Adapter (GPU) & Monitors:** Detected via `EnumDisplayDevicesW` (`DISPLAY_DEVICE_PRIMARY_DEVICE`) and active GPU/monitor counts. Warns you that disabling it may cause your screen to go black or fall back to basic Windows display mode.
- **Primary Input Devices (Keyboards, Mice, Touchpads):** Warns you that disabling a physical keyboard, mouse, or laptop touchpad may cause loss of typing or cursor control-and explicitly alerts you if it appears to be your **only active** keyboard or pointing device.
- **USB Host Controllers / Root Hubs, Storage Drives, CPUs & System Devices:** Warns about disconnecting downstream USB devices or affecting system stability/bootability.
- **Zero Friction for Gaming Devices:** Game controllers, light guns, arcade trackballs, arcade spinners, flight sticks, racing wheels, macro pads/Stream Decks, and head trackers are explicitly excluded from primary input warnings so you can toggle them with a single click.

### 6.3 Resolving Locked Device Handles ("Applications Using Controller")
If a running process holds an open kernel handle to a device, Windows vetoes the PnP disable (`CR_REMOVE_VETOED`) or marks it as **Handle Locked (Code 14 / Restart Pending)**.

When this happens-or whenever you click **Apps** / **Inspect Locking Apps**-Controller Console:
1. Scans system handles (`NtQuerySystemInformation` / `ProcessLockService`) against the device's kernel PDO names and PnP veto metadata.
2. Presents the **Applications Using Controller** dialog listing every locking process (while protecting critical OS processes).
3. Lets you click **Close Selected & Disable**:
   - Captures the normal desktop user token before closing apps.
   - Gracefully closes selected apps (if `explorer.exe` is selected, pauses the taskbar for ~1 second, disables the device while zero handles are held, and immediately reloads Explorer and restores the tray icon).
   - Optionally auto-relaunches all other closed apps-or shows a **Relaunch Apps** banner in the main window so you can reopen them later.
4. Also provides **Restart Driver**, **Disable Parent USB** (when a safe fallback exists), and **Restart PC…** (with confirmation).

---

## 7. Settings, Persistence & CLI Options

### Settings File Location
```text
%LocalAppData%\ControllerConsole\settings.json
```

### Schema
```json
{
  "DefaultControllerId": "USB\\VID_045E&PID_02EA\\...",
  "ShowDisconnectedControllers": true,
  "UseDarkMode": true,
  "DisableOnCloseControllerIds": [
    "USB\\VID_045E&PID_02EA\\..."
  ],
  "MainWindowPlacement": {
    "X": 180,
    "Y": 120,
    "Width": 1060,
    "Height": 780,
    "IsMaximized": false,
    "TopPaneRatio": 0.52
  },
  "LockingAppsWindowPlacement": {
    "X": 300,
    "Y": 200,
    "Width": 660,
    "Height": 500,
    "IsMaximized": false
  }
}
```
- `DefaultControllerId`: PnP Instance ID of the controller targeted by the tray menu's quick toggle and tray status icon.
- `ShowDisconnectedControllers`: Whether unplugged/ghost devices are shown in the device lists.
- `UseDarkMode`: `true` for Dark Mode, `false` for Light Mode, or `null` to follow the Windows system theme.
- `MainWindowPlacement` / `LockingAppsWindowPlacement`: Saved window coordinates, size, maximized state, and split-pane ratio (validated against available monitor working areas on restore).

### Command-Line Arguments
| Argument | Description |
| :--- | :--- |
| *(none)* | Starts Controller Console hidden in the system tray (or shows the window of an already-running instance). |
| `--show` | Starts Controller Console and immediately opens the main window. |
| `--set-device <enable\|disable> "<DeviceInstanceId>"` | Internal one-shot elevated helper mode used when a non-elevated instance requests a device toggle. Returns exit code `0` (success), `2` (locked/restart needed), or `1` (failure). |

---

## 8. Building & Packaging a GitHub Release ZIP

### Development Build
```powershell
dotnet build ControllerConsole.csproj
dotnet run --project ControllerConsole.csproj -- --show
```

### Self-Contained Release ZIP (Recommended for GitHub Releases)
Produces a folder containing `ControllerConsole.exe` and all required .NET/Avalonia binaries so end users don't need to install the .NET 10 Runtime separately:

```powershell
dotnet publish ControllerConsole.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=false `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o publish\ControllerConsole-win-x64

Compress-Archive `
  -Path publish\ControllerConsole-win-x64\* `
  -DestinationPath publish\ControllerConsole-win-x64.zip `
  -Force
```

Upload `publish\ControllerConsole-win-x64.zip` as a release asset on GitHub Releases.

---

## 9. Troubleshooting & Recovery

### "Running without Administrator privileges" banner
- Click **Restart as Admin** in the banner, or right-click `ControllerConsole.exe` → **Run as administrator**.

### Microphone or Webcam preview shows an error or won't start
- **Windows Privacy Settings:** Open **Settings → Privacy & security → Microphone** and **Camera**, and verify **Let desktop apps access your microphone / camera** is enabled.
- **Device in use:** Some webcams only support a single exclusive stream at a time. Close other apps (Zoom, OBS, Discord, Browser tabs) using the camera and click **Start Camera Preview**.
- **USB audio hubs / non-endpoint nodes:** On the **All Devices** tab, select the **Microphone / Audio Input** endpoint entry (`AudioEndpoint`) rather than the parent USB controller node for live level monitoring.

### Controller shows "Handle Locked" after attempting to disable
- Click the **Apps** button on the controller card to inspect which process is holding the handle, then use **Close Selected & Disable** or **Restart Driver**.

### Recovering if you accidentally disabled your primary display, mouse, or keyboard
- **Lost Mouse/Touchpad:** Press `Tab` / `Space` to toggle the switch back on with your keyboard, or press `Win+X` → `U` → `R` to restart Windows, or plug in a secondary USB mouse.
- **Lost Keyboard:** Use your mouse to toggle the device back to **Enabled** in Controller Console, or open the Windows On-Screen Keyboard (`osk.exe`).
- **Lost Display:** Wait a few seconds to see if Windows falls back to Microsoft Basic Display Adapter. If the screen stays black, press the PC power button briefly (graceful shutdown) or reboot into **Safe Mode** and re-enable the display adapter in Device Manager (`devmgmt.msc`).

---

## 10. Architecture & Source Code Reference

| File | Purpose |
| :--- | :--- |
| `Program.cs` | Entry point, single-instance mutex/event signaling, `--show` and `--set-device` CLI handling, Avalonia bootstrap. |
| `App.axaml` / `App.axaml.cs` | Application resources, responsive scaling `ScrollBar` styles, saved Dark/Light theme switching, system tray icon/menu, and PnP hot-plug watcher. |
| `MainWindow.axaml` / `MainWindow.axaml.cs` | Main split-pane UI, compact responsive header, device tabs/filtering, 40Hz live polling coordinator, live mic & webcam preview lifecycle, responsive scrollbar scaling, and primary hardware disable confirmation dialog. |
| `LockingAppsDialog.axaml` / `LockingAppsDialog.axaml.cs` | Installer-style dialog for inspecting open handles, closing/relaunching locking apps (including Explorer), restarting drivers, and confirming critical disables. |
| `WindowPlacementHelper.cs` | Multi-monitor & DPI-aware persistence and screen-space validation for window position, size, maximized state, and split-pane ratio. |
| `Controls/TruncatedTextTooltipHelper.cs` | Global `TextBlock` hover helper that detects collapsed/truncated text (`TextLayout.TextLines`) and automatically shows full-text tooltips. |
| `ControllerDeviceService.cs` | Domain models (`ControllerDevice`, `DeviceSnapshot`, `DeviceToggleResult`), high-level device operations, and JSON `ControllerSettings` persistence. |
| `Native/WindowsDeviceApi.cs` | SetupAPI & CfgMgr32 PnP device enumeration, USB parent selection, device enable/disable/restart, and `PnPDeviceWatcher`. |
| `Native/WindowsDeviceApi.AllDevices.cs` | Full-system device classification, multiplayer light gun P1–P4 detection, Raw Input endpoint enumeration, microphone identification, and primary display/input safety classification. |
| `Native/ControllerInputService.cs` | 40Hz XInput (`xinput1_4` / `xinput9_1_0`) and WinMM (`joyGetPosEx`) controller polling, battery lookup, and rumble pulses. |
| `Native/RawInputActivityMonitor.cs` | Background `HWND_MESSAGE` Raw Input listener for real-time light gun aiming/triggers, mouse clicks, and keyboard activity. |
| `Native/AudioInputMonitor.cs` | WinMM `waveIn` real-time microphone audio capture with 16-bar spectrum/VU calculation and guaranteed handle teardown. |
| `Native/CameraPreviewService.cs` | Windows Media Foundation (`IMFSourceReader`) webcam/capture live preview with BGRA frame delivery and explicit `IMFMediaSource.Shutdown()` teardown. |
| `Native/HardwareTelemetryService.cs` | Live temperature & fan speed telemetry via AMD ADL2 (`atiadlxx.dll`), NVIDIA NVML (`nvml.dll`), LibreHardwareMonitor/OpenHardwareMonitor WMI, and Windows thermal/fan WMI. |
| `Native/ProcessLockService.cs` | Kernel handle enumeration (`NtQuerySystemInformation`), veto resolution, desktop user token capture, and graceful app close/relaunch. |
| `Native/StartupRegistrationService.cs` | Windows Task Scheduler / Registry Run startup registration. |
| `Controls/ControllerVisualizerControl.cs` | Vector live controller renderer (Xbox, PlayStation, Switch, Wheel, Flight Stick, Arcade Stick, Gamepad). |
| `Controls/DeviceArtworkControl.cs` | Bespoke vector hardware artwork renderer for Light Guns, GPUs, CPUs, Keyboards, Mice, Live Microphones, Cameras, Monitors, Storage, Network, Bluetooth, and USB devices. |

<div align="center">

<img src="docs/images/banner.jpg" alt="Controller Console - The Gaming Device Manager" width="100%" />

# Controller Console

**The Gaming Device Manager for Windows**

Live 40Hz controller telemetry, multiplayer light gun detection, instant driver-level hardware toggling without reboots, and real-time audio/camera diagnostics - all from a lightweight system tray app.

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D6?style=for-the-badge&logo=windows)](https://github.com/johnearnshaw/ControllerConsole/releases)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/UI-Avalonia%2012-0EA5E9?style=for-the-badge)](https://avaloniaui.net/)
[![Release](https://img.shields.io/badge/Download-GitHub%20Release%20ZIP-22C55E?style=for-the-badge&logo=github)](https://github.com/johnearnshaw/ControllerConsole/releases)

[Features](#-key-features) • [Installation (ZIP)](#-installation) • [Basic Usage](#-basic-usage) • [Full Documentation](docs/DOCUMENTATION.md) • [Build from Source](#-building-from-source)

</div>

---

## 🎮 What Is Controller Console?

Many PC games grab the first connected gamepad or fight with flight sticks, wheels, or arcade setups-forcing you to crawl behind your desk to unplug USB cables or dig through Windows Device Manager.

**Controller Console** solves this with a modern, gaming-first hardware control center that lives quietly in your Windows system tray:

- **One-click enable/disable** at the Windows PnP driver / USB level - including automatic **handle-lock resolution** so you don't need to reboot when Steam, games, or Windows Explorer hold a device open.
- **Live 40Hz controller visualization** for Xbox, PlayStation, Nintendo Switch, Racing Wheels, Flight Sticks/HOTAS, Arcade Sticks, and generic HID gamepads (with XInput battery & rumble testing).
- **Multiplayer Light Gun Hub** with automatic Player 1–4 tracking for **Sinden, GUN4IR, AimTrak, OpenFIRE, RetroShooter, and Mayflash DolphinBar**.
- **Live Hardware Previews** for microphones (real-time VU & spectrum meter) and webcams/capture devices (live Media Foundation video preview) that **automatically deactivate** the instant you deselect them or hide the window.
- **Smart Safety Guards** that warn you before disabling critical hardware like your **primary display adapter, primary keyboard, mouse, or touchpad**-while keeping gaming peripherals completely friction-free.

---

## ✨ Key Features

| Feature | Description |
| :--- | :--- |
| **🎮 Live 40Hz Controller Telemetry** | Real-time interactive vector visuals for analog sticks, triggers, D-pad, face buttons, player slot order, battery status, and XInput rumble testing. |
| **🎯 Multiplayer Light Gun Hub** | Automatically identifies Sinden, GUN4IR, AimTrak, OpenFIRE, RetroShooter, and DolphinBar light guns with Raw Input aim reticle & trigger tracking across P1–P4. |
| **🥽 Connected VR Headsets & Controls** | Auto-detects Meta Quest/Rift, Valve Index, HTC Vive, PS VR2, Bigscreen Beyond, WMR/Reverb, Pico, Pimax, Varjo, 6DoF motion controllers, trackers, and active OpenXR runtimes-staying completely hidden and low-key whenever no VR gear is connected. |
| **⚡ Instant Driver Toggle & Lock Resolver** | Enable or disable drivers cleanly via SetupAPI / CfgMgr32. If an app locks the handle, Controller Console identifies the locking process(es), lets you close & disable in one click, and auto-relaunch them (including safely reloading Explorer). |
| **🎤 Live Mic & 📷 Webcam Previews** | Select a microphone to see a live dB / spectrum visualizer or a webcam to see a live video preview. Hardware streams **immediately shut down** when deselected, switched, paused, or hidden. |
| **⚠ Primary Hardware Safety Warnings** | Displays a clear confirmation warning before disabling your primary GPU/monitor, primary keyboard, mouse, touchpad, USB controller, or storage-never interrupts gaming devices. |
| **❓ Conditional Unknown Devices Tab** | Lists unknown and missing-driver hardware (Code 28 / Code 43 / Device Manager's "Other devices") in a dedicated tab that stays hidden unless unknown devices are detected, with one-click Hardware ID copy. |
| **🌡 Live Temperatures & Fan Speeds** | Built-in bottom status bar showing live Intel/AMD CPU & chipset temps, NVIDIA/AMD/Intel GPU temps & fans, motherboard/laptop EC fan RPMs, and SSD temps (°C/°F toggle) via LibreHardwareMonitorLib, AMD ADL2, NVIDIA NVML, HWiNFO shared memory, and Windows WMI. |
| **🌙 Persistent Dark / Light Mode** | Toggle Dark Mode from the top bar or system tray; your choice is saved automatically. |
| **📌 System Tray & Auto-Start** | Stays lightweight in the tray with quick-toggle for your default controller, live status icon (enabled/disabled), and optional **Start with Windows**. |

---

## 📦 Installation

Controller Console is distributed as a portable **`.zip`** archive on GitHub Releases - no installer required.

1. Go to the **[GitHub Releases](https://github.com/johnearnshaw/ControllerConsole/releases)** page and download the latest `ControllerConsole-*.zip` release file.
2. Right-click the downloaded `.zip` file → **Extract All…** and choose a permanent folder (for example, `C:\Tools\ControllerConsole` or `%LocalAppData%\Programs\ControllerConsole`).
3. Open the extracted folder and run **`ControllerConsole.exe`**.
   - If Windows SmartScreen appears on an unsigned build, click **More info** → **Run anyway**.
   - Controller Console launches **without forcing Administrator privileges**. When you open the main window without admin rights, a prompt (plus an in-window banner) lets you click **Restart as Admin** anytime for full driver toggling and handle-lock scanning.
4. Controller Console launches into the **Windows System Tray** (bottom-right taskbar). **Left-click** the tray icon-or run `ControllerConsole.exe` again-to open the main window.

> **Tip:** To launch directly into the main window on startup, run `ControllerConsole.exe --show`.

---

## 🚀 Basic Usage

### 1. Quick-Toggle Your Default Controller from the Tray
- Right-click the **Controller Console** tray icon.
- Open **Controllers** → choose your controller → **Set as Default Controller**.
- You can now click **Disable Default** / **Enable Default** directly at the top of the tray menu. The tray icon visually updates to reflect whether your default controller is enabled or disabled.

### 2. Inspect Live Hardware Across Three Tabs
- **Game Controllers** - Shows all connected and previously connected gamepads, wheels, flight sticks, and fight sticks with a live 40Hz visualizer in the bottom panel. Press buttons, move sticks, or click **Rumble** to identify which physical controller is P1, P2, etc.
- **All Input Devices** - Adds keyboards, mice, touchpads, drawing tablets, and the **Multiplayer Light Gun Hub** with live Raw Input tracking.
- **All Devices** - Full gaming rig hardware overview (GPUs, CPUs, displays, audio/microphones, webcams, storage, network, Bluetooth, USB controllers) with quick category filter chips.

### 3. Live Microphone & Webcam Previews
- In **All Devices**, click any connected **Microphone** to view a live 16-bar audio spectrum and dB meter, or click any **Camera / Webcam** to view a live video preview.
- Click the selected row again, click **← Back to Overview**, switch tabs, or click **Stop Listening / Stop Camera Preview** to immediately deactivate the device and release the hardware handle.

### 4. Disable Locked Devices Without Rebooting
- Toggle any device switch to **Disabled**.
- If Windows reports that another application (like a game, Steam, or Windows Explorer) is holding an open handle, the **Applications Using Controller** dialog opens automatically.
- Review the checked apps and click **Close Selected & Disable** - Controller Console closes them, disables the device cleanly, and automatically relaunches them.

### 5. Theme, Search Menu & Auto-Disable on Shutdown
- Click the top-right **Refresh icon** to rescan hardware, or open the **3-dot menu (`⋮`)** next to it to filter devices, toggle **Show disconnected**, toggle **Dark Mode** (saved automatically), or **Exit Controller Console**.
- When inspecting a device, click the **3-dot menu (`⋮`)** next to **← Back to Overview** to open native **Windows Driver Details** (Update Driver, Roll Back, Disable, Uninstall)—and for gamepads, enable **Try Disable on Close** so Controller Console automatically disables the controller when exiting or when Windows restarts (requires Administrator privileges).
- Drag the center divider bar to resize the top device list and bottom inspector panel. Closing the window hides Controller Console to the system tray.

---

## 📖 Full Documentation

For in-depth guides covering architecture, multiplayer light gun configuration, handle-lock internals, CLI arguments, settings file reference, release packaging, and troubleshooting, read the **[Full Documentation](docs/DOCUMENTATION.md)**.

---

## 🛠 Building from Source

### Prerequisites
- Windows 10 or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### Build & Run
```powershell
git clone https://github.com/johnearnshaw/ControllerConsole.git
cd ControllerConsole
dotnet build -c Release
dotnet run -- --show
```

### Package a Release ZIP
```powershell
dotnet publish ControllerConsole.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o publish\ControllerConsole-win-x64
Compress-Archive -Path publish\ControllerConsole-win-x64\* -DestinationPath publish\ControllerConsole-win-x64.zip -Force
```

---

## 📄 License

See the repository for license details. Contributions, bug reports, and light gun / controller VID/PID additions are welcome via GitHub Issues and Pull Requests!

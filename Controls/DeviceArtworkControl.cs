using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ControllerConsole.Native;
using System;
using System.Globalization;

namespace ControllerConsole.Controls;

/// <summary>
/// Renders bespoke, gaming-first vector hardware illustrations for all device types:
/// Light Guns (with live aim reticle & trigger flash), Keyboards, Mice, GPUs, CPUs,
/// Monitors, Headsets/Audio, NVMe Storage, Network, Bluetooth, USB Hubs, Cameras, and System chips.
/// </summary>
public sealed class DeviceArtworkControl : Control
{
    private DeviceCategory _category = DeviceCategory.Other;
    private string? _brandHint;
    private string? _subTypeHint;
    private int _playerIndex = 1;
    private bool _isConnected = true;
    private bool _isEnabled = true;
    private bool _isMicrophone;
    private string? _vrRole;
    private RawInputLiveActivity? _activity;
    private AudioInputSnapshot? _audioSnapshot;

    public DeviceCategory Category
    {
        get => _category;
        set { if (_category != value) { _category = value; InvalidateVisual(); } }
    }

    public string? BrandHint
    {
        get => _brandHint;
        set { if (_brandHint != value) { _brandHint = value; InvalidateVisual(); } }
    }

    public string? SubTypeHint
    {
        get => _subTypeHint;
        set { if (_subTypeHint != value) { _subTypeHint = value; InvalidateVisual(); } }
    }

    public int PlayerIndex
    {
        get => _playerIndex;
        set { if (_playerIndex != value) { _playerIndex = value; InvalidateVisual(); } }
    }

    public bool IsDeviceConnected
    {
        get => _isConnected;
        set { if (_isConnected != value) { _isConnected = value; InvalidateVisual(); } }
    }

    public bool IsDeviceEnabled
    {
        get => _isEnabled;
        set { if (_isEnabled != value) { _isEnabled = value; InvalidateVisual(); } }
    }

    public bool IsMicrophone
    {
        get => _isMicrophone;
        set { if (_isMicrophone != value) { _isMicrophone = value; InvalidateVisual(); } }
    }

    public string? VrRole
    {
        get => _vrRole;
        set { if (_vrRole != value) { _vrRole = value; InvalidateVisual(); } }
    }

    public void UpdateAudioSnapshot(AudioInputSnapshot? snapshot)
    {
        _audioSnapshot = snapshot;
        InvalidateVisual();
    }

    public void UpdateRawActivity(RawInputLiveActivity? activity)
    {
        if (!Equals(_activity, activity))
        {
            _activity = activity;
            InvalidateVisual();
        }
    }

    private bool IsRecentlyActive =>
        _activity is not null && (DateTime.UtcNow - _activity.LastEventUtc).TotalMilliseconds <= 550;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = Bounds;
        if (bounds.Width < 32 || bounds.Height < 24)
        {
            return;
        }

        const double vw = 300.0;
        const double vh = 190.0;
        double scale = Math.Min(bounds.Width / vw, bounds.Height / vh);
        double offsetX = (bounds.Width - vw * scale) * 0.5;
        double offsetY = (bounds.Height - vh * scale) * 0.5;

        double opacity = (_isConnected && _isEnabled) ? 1.0 : 0.48;
        using var op = context.PushOpacity(opacity);
        using var tx = context.PushTransform(
            Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY));

        var accent = ResolveAccentColor();

        switch (_category)
        {
            case DeviceCategory.LightGun:
                RenderLightGun(context, accent);
                break;
            case DeviceCategory.VrDevice:
                RenderVrDevice(context, accent);
                break;
            case DeviceCategory.Gpu:
                RenderGpuCard(context, accent);
                break;
            case DeviceCategory.Keyboard:
                RenderKeyboard(context, accent);
                break;
            case DeviceCategory.Mouse:
                RenderMouse(context, accent);
                break;
            case DeviceCategory.Processor:
                RenderProcessor(context, accent);
                break;
            case DeviceCategory.Monitor:
                RenderMonitor(context, accent);
                break;
            case DeviceCategory.HeadsetAudio:
                RenderHeadset(context, accent);
                break;
            case DeviceCategory.Storage:
                RenderNvmeStorage(context, accent);
                break;
            case DeviceCategory.Network:
                RenderNetworkCard(context, accent);
                break;
            case DeviceCategory.Bluetooth:
                RenderBluetoothModule(context, accent);
                break;
            case DeviceCategory.UsbHub:
                RenderUsbController(context, accent);
                break;
            case DeviceCategory.Camera:
                RenderCamera(context, accent);
                break;
            case DeviceCategory.TouchPen:
                RenderTouchTablet(context, accent);
                break;
            case DeviceCategory.SmartIoT:
                RenderSmartIoTDevice(context, accent);
                break;
            case DeviceCategory.Unknown:
                RenderUnknownDevice(context, accent);
                break;
            default:
                RenderSystemChip(context, accent);
                break;
        }
    }

    private Color ResolveAccentColor()
    {
        if (_category == DeviceCategory.LightGun)
        {
            return ControllerVisualizerControl.GetPlayerAccentColor(_playerIndex);
        }

        string brand = _brandHint ?? string.Empty;
        if (brand.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || brand.Contains("GeForce", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#76B900");
        if (brand.Contains("AMD", StringComparison.OrdinalIgnoreCase) || brand.Contains("Radeon", StringComparison.OrdinalIgnoreCase) || brand.Contains("Ryzen", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#EF4444");
        if (brand.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#0EA5E9");
        if (brand.Contains("Razer", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#22C55E");
        if (brand.Contains("Logitech", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#38BDF8");
        if (brand.Contains("Corsair", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#FACC15");
        if (brand.Contains("Meta", StringComparison.OrdinalIgnoreCase) || brand.Contains("Oculus", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#0EA5E9");
        if (brand.Contains("Valve", StringComparison.OrdinalIgnoreCase) || brand.Contains("Index", StringComparison.OrdinalIgnoreCase) || brand.Contains("SteamVR", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#8B5CF6");
        if (brand.Contains("PlayStation", StringComparison.OrdinalIgnoreCase) || brand.Contains("PSVR", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#3B82F6");
        if (brand.Contains("HTC", StringComparison.OrdinalIgnoreCase) || brand.Contains("Vive", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#10B981");
        if (brand.Contains("Bigscreen", StringComparison.OrdinalIgnoreCase) || brand.Contains("Pimax", StringComparison.OrdinalIgnoreCase))
            return Color.Parse("#EC4899");

        return _category switch
        {
            DeviceCategory.Gpu => Color.Parse("#22C55E"),
            DeviceCategory.VrDevice => Color.Parse("#8B5CF6"),
            DeviceCategory.Processor => Color.Parse("#38BDF8"),
            DeviceCategory.Keyboard => Color.Parse("#A855F7"),
            DeviceCategory.Mouse => Color.Parse("#06B6D4"),
            DeviceCategory.HeadsetAudio => Color.Parse("#EC4899"),
            DeviceCategory.Monitor => Color.Parse("#6366F1"),
            DeviceCategory.Storage => Color.Parse("#F59E0B"),
            DeviceCategory.Network => Color.Parse("#10B981"),
            DeviceCategory.Bluetooth => Color.Parse("#3B82F6"),
            DeviceCategory.UsbHub => Color.Parse("#14B8A6"),
            DeviceCategory.Camera => Color.Parse("#F43F5E"),
            DeviceCategory.TouchPen => Color.Parse("#8B5CF6"),
            DeviceCategory.SmartIoT => Color.Parse("#14B8A6"),
            DeviceCategory.Unknown => Color.Parse("#F59E0B"),
            _ => Color.Parse("#64748B")
        };
    }

    private void RenderLightGun(DrawingContext dc, Color accent)
    {
        bool triggerDown = _activity?.PrimaryDown == true;
        bool active = IsRecentlyActive || triggerDown;

        // Arcade Light Gun Profile (Left side)
        var gunFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#334155"), 0),
                new GradientStop(Color.Parse("#111827"), 1)
            }
        };

        var slide = StreamGeometry.Parse(
            "M 28,58 L 166,58 L 174,66 L 174,88 L 116,88 L 106,102 L 88,162 L 46,162 L 58,104 L 36,104 L 24,84 L 24,66 Z");
        dc.DrawGeometry(gunFill, new Pen(new SolidColorBrush(active ? accent : Color.Parse("#64748B")), active ? 2.4 : 1.6), slide);

        // Glowing Player Color Slide Accent Stripe
        dc.DrawRectangle(new SolidColorBrush(accent), null, new RoundedRect(new Rect(36, 65, 126, 7), 3));

        // Optical IR / Camera Sensor Lens at muzzle
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#0B1120")), new Pen(new SolidColorBrush(accent), 1.4), new RoundedRect(new Rect(170, 65, 12, 18), 3));

        // Trigger Guard & Trigger
        var guard = StreamGeometry.Parse("M 92,88 L 122,88 L 116,112 L 84,112 Z");
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#64748B")), 2.2), guard);
        dc.DrawLine(
            new Pen(new SolidColorBrush(triggerDown ? Color.Parse("#FACC15") : accent), 3.5, lineCap: PenLineCap.Round),
            new Point(106, 91),
            new Point(triggerDown ? 98 : 104, 106));

        // Muzzle Flash / Laser Beam when trigger pulled!
        if (triggerDown)
        {
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, 250, 204, 21)), null, new Point(188, 74), 16, 12);
            dc.DrawLine(new Pen(new SolidColorBrush(accent), 2.5), new Point(182, 74), new Point(230, 74));
        }

        // Mini Target Reticle Screen (Right side)
        var screen = new Rect(198, 28, 86, 134);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#0B1120")),
            new Pen(new SolidColorBrush(active ? accent : Color.Parse("#334155")), 1.8),
            new RoundedRect(screen, 8));

        double rx = screen.X + 14 + (_activity?.AimX ?? 0.5) * (screen.Width - 28);
        double ry = screen.Y + 20 + (_activity?.AimY ?? 0.5) * (screen.Height - 40);
        var aimPt = new Point(rx, ry);

        // Crosshair reticle
        var retPen = new Pen(new SolidColorBrush(triggerDown ? Color.Parse("#FACC15") : accent), 1.8);
        dc.DrawEllipse(null, retPen, aimPt, 14, 14);
        dc.DrawEllipse(new SolidColorBrush(triggerDown ? Color.Parse("#FACC15") : accent), null, aimPt, 3, 3);
        dc.DrawLine(retPen, new Point(aimPt.X - 20, aimPt.Y), new Point(aimPt.X - 8, aimPt.Y));
        dc.DrawLine(retPen, new Point(aimPt.X + 8, aimPt.Y), new Point(aimPt.X + 20, aimPt.Y));
        dc.DrawLine(retPen, new Point(aimPt.X, aimPt.Y - 20), new Point(aimPt.X, aimPt.Y - 8));
        dc.DrawLine(retPen, new Point(aimPt.X, aimPt.Y + 8), new Point(aimPt.X, aimPt.Y + 20));

        DrawBadgeText(dc, $"P{_playerIndex} GUN", new Point(241, 146), 10, accent);
    }

    private void RenderVrDevice(DrawingContext dc, Color accent)
    {
        if (string.Equals(_vrRole, "Motion Controller", StringComparison.OrdinalIgnoreCase))
        {
            RenderVrMotionController(dc, accent);
            return;
        }

        if (string.Equals(_vrRole, "Tracker / Base Station", StringComparison.OrdinalIgnoreCase))
        {
            RenderVrBaseStation(dc, accent);
            return;
        }

        // Futuristic VR Headset (HMD) Vector Illustration
        var visorGlow = new Rect(60, 44, 180, 96);
        dc.DrawRectangle(
            new SolidColorBrush(Color.FromArgb(46, accent.R, accent.G, accent.B)),
            null,
            new RoundedRect(visorGlow.Inflate(8), 32));

        // Side head-strap arms
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), new Pen(new SolidColorBrush(Color.Parse("#475569")), 1.6), new RoundedRect(new Rect(28, 72, 38, 30), 8));
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), new Pen(new SolidColorBrush(Color.Parse("#475569")), 1.6), new RoundedRect(new Rect(234, 72, 38, 30), 8));
        // Top strap anchor
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#334155")), null, new RoundedRect(new Rect(134, 28, 32, 18), 6));

        // Main Sculpted HMD Shell with nose bridge cutout
        var hmdFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#2B3548"), 0),
                new GradientStop(Color.Parse("#111827"), 1)
            }
        };
        var hmdShell = StreamGeometry.Parse(
            "M 84,44 L 216,44 C 236,44 246,58 246,82 L 246,112 C 246,130 232,142 214,142 L 176,142 C 166,142 162,126 150,126 C 138,126 134,142 124,142 L 86,142 C 68,142 54,130 54,112 L 54,82 C 54,58 64,44 84,44 Z");
        dc.DrawGeometry(hmdFill, new Pen(new SolidColorBrush(accent), 2.2), hmdShell);

        // Front reflective visor plate
        var faceplate = new Rect(70, 56, 160, 62);
        var visorGrad = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(95, accent.R, accent.G, accent.B), 0),
                new GradientStop(Color.Parse("#0B1120"), 0.55),
                new GradientStop(Color.FromArgb(60, 56, 189, 248), 1)
            }
        };
        dc.DrawRectangle(visorGrad, new Pen(new SolidColorBrush(Color.FromArgb(140, accent.R, accent.G, accent.B)), 1.4), new RoundedRect(faceplate, 18));

        // Dual optical pancake / Fresnel lens rings
        var leftEye = new Point(114, 87);
        var rightEye = new Point(186, 87);
        var lensPen = new Pen(new SolidColorBrush(accent), 1.8);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)), lensPen, leftEye, 20, 18);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)), lensPen, rightEye, 20, 18);
        dc.DrawEllipse(new SolidColorBrush(accent), null, leftEye, 4, 4);
        dc.DrawEllipse(new SolidColorBrush(accent), null, rightEye, 4, 4);

        // Inside-out tracking sensor dots on corners
        var camBrush = new SolidColorBrush(Color.Parse("#94A3B8"));
        dc.DrawEllipse(camBrush, null, new Point(78, 66), 2.8, 2.8);
        dc.DrawEllipse(camBrush, null, new Point(222, 66), 2.8, 2.8);
        dc.DrawEllipse(camBrush, null, new Point(78, 108), 2.8, 2.8);
        dc.DrawEllipse(camBrush, null, new Point(222, 108), 2.8, 2.8);

        DrawBadgeText(dc, "VR HEADSET", new Point(150, 162), 10, accent);
    }

    private void RenderVrMotionController(DrawingContext dc, Color accent)
    {
        // Pair of ergonomic 6DoF VR Motion Controllers (Left & Right)
        DrawSingleVrWand(dc, centerX: 104, isRight: false, accent);
        DrawSingleVrWand(dc, centerX: 196, isRight: true, accent);
        DrawBadgeText(dc, "6DoF VR CONTROLS", new Point(150, 168), 9.5, accent);
    }

    private static void DrawSingleVrWand(DrawingContext dc, double centerX, bool isRight, Color accent)
    {
        // Tracking Halo Ring
        dc.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(26, accent.R, accent.G, accent.B)),
            new Pen(new SolidColorBrush(accent), 3.4),
            new Point(centerX, 62),
            34,
            26);

        // Grip stem
        double tilt = isRight ? -8 : 8;
        var grip = new Rect(centerX - 13 + tilt * 0.25, 76, 26, 68);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#181E29")),
            new Pen(new SolidColorBrush(Color.Parse("#475569")), 1.8),
            new RoundedRect(grip, 12));

        // Top thumbplate with thumbstick & face buttons
        dc.DrawEllipse(
            new SolidColorBrush(Color.Parse("#1E293B")),
            new Pen(new SolidColorBrush(accent), 1.6),
            new Point(centerX, 74),
            19,
            15);
        dc.DrawEllipse(new SolidColorBrush(accent), null, new Point(centerX + (isRight ? -5 : 5), 72), 6, 6);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#E2E8F0")), null, new Point(centerX + (isRight ? 8 : -8), 69), 2.8, 2.8);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#E2E8F0")), null, new Point(centerX + (isRight ? 6 : -6), 78), 2.8, 2.8);

        DrawBadgeText(dc, isRight ? "R" : "L", new Point(centerX, 126), 9.5, Color.Parse("#94A3B8"));
    }

    private void RenderVrBaseStation(DrawingContext dc, Color accent)
    {
        // Lighthouse / Tracking Base Station cube
        var cube = new Rect(96, 36, 108, 102);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#111827")),
            new Pen(new SolidColorBrush(accent), 2.2),
            new RoundedRect(cube, 14));

        // Glossy IR emitter faceplate
        var window = cube.Deflate(12);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#090D16")),
            new Pen(new SolidColorBrush(Color.FromArgb(120, accent.R, accent.G, accent.B)), 1.4),
            new RoundedRect(window, 8));

        // IR Laser Sweep Arcs
        for (int i = 1; i <= 3; i++)
        {
            double r = i * 14;
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(170 - i * 40), accent.R, accent.G, accent.B)), 1.6), cube.Center, r, r);
        }
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#22C55E")), null, new Point(cube.Center.X, window.Top + 10), 3.5, 3.5);
        DrawBadgeText(dc, "VR TRACKING", new Point(150, 160), 9.5, accent);
    }

    private void RenderGpuCard(DrawingContext dc, Color accent)
    {
        // PCIe Gold Connector Fingers at bottom
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#D97706")), null, new RoundedRect(new Rect(58, 146, 134, 12), 2));
        for (int i = 0; i < 16; i++)
        {
            dc.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#FDE047")), 1.6), new Point(64 + i * 8, 148), new Point(64 + i * 8, 156));
        }

        // I/O Bracket on left
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#64748B")), null, new RoundedRect(new Rect(24, 34, 10, 128), 2));

        // GPU Shroud Body
        var shroud = new Rect(34, 38, 242, 110);
        var shroudFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#27303F"), 0),
                new GradientStop(Color.Parse("#111827"), 1)
            }
        };
        dc.DrawRectangle(shroudFill, new Pen(new SolidColorBrush(accent), 2), new RoundedRect(shroud, 10));

        // Glowing top RGB Accent Strip
        dc.DrawRectangle(new SolidColorBrush(accent), null, new RoundedRect(new Rect(48, 44, 214, 5), 2.5));

        // Dual / Triple Cooling Fans + Exposed GFX Silicon Die Window
        DrawCoolingFan(dc, new Point(92, 98), 34, accent);
        DrawCoolingFan(dc, new Point(220, 98), 34, accent);

        // Central Silicon GPU Die
        var dieRect = new Rect(136, 72, 40, 40);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#0B1120")), new Pen(new SolidColorBrush(accent), 1.6), new RoundedRect(dieRect, 5));
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(65, accent.R, accent.G, accent.B)), null, new RoundedRect(dieRect.Deflate(7), 3));
        DrawBadgeText(dc, "GPU", dieRect.Center, 10, accent);

        DrawBadgeText(dc, "PCIe GRAPHICS", new Point(156, 132), 9, Color.Parse("#94A3B8"));
    }

    private static void DrawCoolingFan(DrawingContext dc, Point center, double r, Color accent)
    {
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#0B1120")), new Pen(new SolidColorBrush(Color.Parse("#334155")), 2), center, r, r);
        for (int i = 0; i < 7; i++)
        {
            double ang = i * (Math.PI * 2.0 / 7.0);
            var p1 = new Point(center.X + Math.Cos(ang) * 9, center.Y + Math.Sin(ang) * 9);
            var p2 = new Point(center.X + Math.Cos(ang + 0.35) * (r - 4), center.Y + Math.Sin(ang + 0.35) * (r - 4));
            dc.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#475569")), 4.5, lineCap: PenLineCap.Round), p1, p2);
        }
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#1E293B")), new Pen(new SolidColorBrush(accent), 1.6), center, 10, 10);
    }

    private void RenderKeyboard(DrawingContext dc, Color accent)
    {
        bool active = IsRecentlyActive;
        var board = new Rect(20, 44, 260, 108);

        // RGB Underglow
        dc.DrawRectangle(
            new SolidColorBrush(Color.FromArgb(active ? (byte)95 : (byte)45, accent.R, accent.G, accent.B)),
            null,
            new RoundedRect(board.Inflate(5), 14));

        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#141923")),
            new Pen(new SolidColorBrush(active ? Colors.White : accent), 1.8),
            new RoundedRect(board, 10));

        // 5 Rows of mechanical keycaps
        double startX = 32;
        double startY = 56;
        for (int row = 0; row < 5; row++)
        {
            int cols = row == 4 ? 8 : 13;
            double keyW = row == 4 ? 22 : 16;
            double x = startX;
            double y = startY + row * 17;

            for (int col = 0; col < cols; col++)
            {
                double w = keyW;
                if (row == 4 && col == 3) w = 78; // Spacebar
                if (row == 3 && col == 0) w = 26;

                bool isWasd = (row == 1 && col == 2) || (row == 2 && col is 1 or 2 or 3);
                bool isGlowKey = isWasd || (active && ((row + col) % 3 == 0));

                var keyFill = isWasd
                    ? new SolidColorBrush(Color.FromArgb(190, accent.R, accent.G, accent.B))
                    : (isGlowKey ? new SolidColorBrush(Color.FromArgb(110, accent.R, accent.G, accent.B)) : new SolidColorBrush(Color.Parse("#242C3A")));

                dc.DrawRectangle(keyFill, new Pen(new SolidColorBrush(Color.Parse("#374151")), 0.8), new RoundedRect(new Rect(x, y, w, 13), 2.5));
                x += w + 2.5;
                if (x + 12 > board.Right - 10) break;
            }
        }
    }

    private void RenderMouse(DrawingContext dc, Color accent)
    {
        string sub = _subTypeHint ?? string.Empty;
        if (sub.Contains("Pointer", StringComparison.OrdinalIgnoreCase) ||
            sub.Contains("Presenter", StringComparison.OrdinalIgnoreCase) ||
            sub.Contains("Air Mouse", StringComparison.OrdinalIgnoreCase))
        {
            RenderBluetoothPointer(dc, accent, sub.Contains("Air Mouse", StringComparison.OrdinalIgnoreCase) ? "AIR MOUSE" : "BT POINTER");
            return;
        }

        if (sub.Contains("Trackball", StringComparison.OrdinalIgnoreCase))
        {
            RenderTrackball(dc, accent);
            return;
        }

        if (sub.Contains("Spinner", StringComparison.OrdinalIgnoreCase))
        {
            RenderArcadeSpinner(dc, accent);
            return;
        }

        bool lmb = _activity?.PrimaryDown == true;
        bool rmb = _activity?.SecondaryDown == true;
        bool mmb = _activity?.MiddleDown == true;
        bool active = IsRecentlyActive || lmb || rmb || mmb;

        var body = new Rect(106, 20, 88, 150);
        if (active)
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(65, accent.R, accent.G, accent.B)), null, new RoundedRect(body.Inflate(7), 48));
        }

        // Main ergonomic shell
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#181E29")),
            new Pen(new SolidColorBrush(active ? accent : Color.Parse("#4B5563")), 2),
            new RoundedRect(body, 42));

        // Left & Right Click Zones
        var lRect = new Rect(110, 24, 38, 56);
        var rRect = new Rect(152, 24, 38, 56);
        dc.DrawRectangle(
            new SolidColorBrush(lmb ? accent : Color.Parse("#252E3D")),
            new Pen(new SolidColorBrush(lmb ? Colors.White : Color.Parse("#475569")), 1),
            new RoundedRect(lRect, 24, 4, 4, 4));
        dc.DrawRectangle(
            new SolidColorBrush(rmb ? accent : Color.Parse("#252E3D")),
            new Pen(new SolidColorBrush(rmb ? Colors.White : Color.Parse("#475569")), 1),
            new RoundedRect(rRect, 4, 24, 4, 4));

        // Glowing RGB Scroll Wheel (pulses on middle click / wheel scroll)
        bool wheelLit = mmb || (IsRecentlyActive && (_activity?.WheelDelta ?? 0) != 0);
        dc.DrawRectangle(new SolidColorBrush(wheelLit ? Colors.White : accent), null, new RoundedRect(new Rect(145, 36, 10, 26), 5));

        // Side thumb buttons
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#334155")), null, new RoundedRect(new Rect(101, 74, 5, 18), 2));
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#334155")), null, new RoundedRect(new Rect(101, 96, 5, 18), 2));

        // Rear RGB logo glow arc
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, accent.R, accent.G, accent.B)), new Pen(new SolidColorBrush(accent), 1.6), new Point(150, 128), 16, 16);
        DrawBadgeText(dc, "DPI", new Point(150, 128), 8.5, Colors.White);
    }

    private void RenderBluetoothPointer(DrawingContext dc, Color accent, string badgeLabel)
    {
        bool primary = _activity?.PrimaryDown == true;
        bool secondary = _activity?.SecondaryDown == true;
        bool active = IsRecentlyActive || primary || secondary;

        // Handheld wireless presenter / Bluetooth pointer wand (tilted clean horizontal profile)
        var wand = new Rect(44, 62, 164, 50);
        if (active)
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(55, accent.R, accent.G, accent.B)), null, new RoundedRect(wand.Inflate(6), 28));
        }

        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#181E29")),
            new Pen(new SolidColorBrush(active ? accent : Color.Parse("#475569")), 2),
            new RoundedRect(wand, 24));

        // Glowing laser / pointer emitter lens on right tip
        var tipPt = new Point(208, 87);
        dc.DrawEllipse(new SolidColorBrush(primary ? Color.Parse("#FACC15") : accent), null, tipPt, 5, 5);
        if (active)
        {
            var cone = StreamGeometry.Parse("M 212,87 L 280,58 L 280,116 Z");
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(58, accent.R, accent.G, accent.B)), null, cone);
            dc.DrawLine(new Pen(new SolidColorBrush(primary ? Color.Parse("#FACC15") : accent), 2.2), tipPt, new Point(280, 87));
        }

        // Control buttons along wand body (Prev / Action-Laser / Next)
        dc.DrawEllipse(new SolidColorBrush(secondary ? accent : Color.Parse("#252E3D")), new Pen(new SolidColorBrush(Color.Parse("#64748B")), 1.2), new Point(92, 87), 11, 11);
        dc.DrawEllipse(new SolidColorBrush(primary ? Color.Parse("#FACC15") : accent), new Pen(new SolidColorBrush(Colors.White), primary ? 1.5 : 0.8), new Point(130, 87), 14, 14);
        dc.DrawEllipse(new SolidColorBrush(active && !primary && !secondary ? accent : Color.Parse("#252E3D")), new Pen(new SolidColorBrush(Color.Parse("#64748B")), 1.2), new Point(168, 87), 11, 11);

        // Wireless signal arcs above wand
        for (int i = 1; i <= 2; i++)
        {
            double r = 16 + i * 10;
            var arc = StreamGeometry.Parse($"M {130 - r * 0.65:F1},{54 - i * 8:F1} A {r:F1},{r:F1} 0 0 1 {130 + r * 0.65:F1},{54 - i * 8:F1}");
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(active ? (byte)220 : (byte)100, accent.R, accent.G, accent.B)), 2.2, lineCap: PenLineCap.Round), arc);
        }

        DrawBadgeText(dc, badgeLabel, new Point(150, 146), 10, accent);
    }

    private void RenderTrackball(DrawingContext dc, Color accent)
    {
        bool lmb = _activity?.PrimaryDown == true;
        bool rmb = _activity?.SecondaryDown == true;
        bool active = IsRecentlyActive || lmb || rmb;

        var baseRect = new Rect(64, 34, 172, 126);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#181E29")),
            new Pen(new SolidColorBrush(active ? accent : Color.Parse("#475569")), 2),
            new RoundedRect(baseRect, 34));

        // Left & Right side buttons
        dc.DrawRectangle(new SolidColorBrush(lmb ? accent : Color.Parse("#252E3D")), null, new RoundedRect(new Rect(74, 48, 22, 46), 8));
        dc.DrawRectangle(new SolidColorBrush(rmb ? accent : Color.Parse("#252E3D")), null, new RoundedRect(new Rect(204, 48, 22, 46), 8));

        // Central rolling trackball sphere with live motion offset highlight
        var center = new Point(150, 94);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#090D16")), new Pen(new SolidColorBrush(accent), 2.2), center, 40, 40);
        double dx = ((_activity?.AimX ?? 0.5) - 0.5) * 24;
        double dy = ((_activity?.AimY ?? 0.5) - 0.5) * 24;
        var ballSpot = new Point(center.X + dx, center.Y + dy);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(145, accent.R, accent.G, accent.B)), null, ballSpot, 14, 14);
        dc.DrawEllipse(new SolidColorBrush(Colors.White), null, new Point(ballSpot.X - 4, ballSpot.Y - 4), 4, 4);
        DrawBadgeText(dc, "TRACKBALL", new Point(150, 172), 9.5, accent);
    }

    private void RenderArcadeSpinner(DrawingContext dc, Color accent)
    {
        bool active = IsRecentlyActive;
        var center = new Point(150, 92);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#181E29")), new Pen(new SolidColorBrush(active ? accent : Color.Parse("#475569")), 2.4), center, 56, 56);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#0B1120")), new Pen(new SolidColorBrush(accent), 2), center, 42, 42);

        double angle = ((_activity?.AimX ?? 0.5) * Math.PI * 4.0);
        var knobDot = new Point(center.X + Math.Cos(angle) * 26, center.Y + Math.Sin(angle) * 26);
        dc.DrawLine(new Pen(new SolidColorBrush(accent), 3, lineCap: PenLineCap.Round), center, knobDot);
        dc.DrawEllipse(new SolidColorBrush(active ? Color.Parse("#FACC15") : accent), null, knobDot, 6, 6);
        DrawBadgeText(dc, "ROTARY SPINNER", new Point(150, 166), 9.5, accent);
    }

    private void RenderProcessor(DrawingContext dc, Color accent)
    {
        var pkg = new Rect(86, 28, 128, 134);
        // Gold pins around perimeter
        var pinPen = new Pen(new SolidColorBrush(Color.Parse("#F59E0B")), 2.2);
        for (int i = 0; i < 10; i++)
        {
            double offset = 40 + i * 11;
            dc.DrawLine(pinPen, new Point(74, offset), new Point(86, offset));
            dc.DrawLine(pinPen, new Point(214, offset), new Point(226, offset));
            double xoff = 98 + i * 11;
            dc.DrawLine(pinPen, new Point(xoff, 16), new Point(xoff, 28));
            dc.DrawLine(pinPen, new Point(xoff, 162), new Point(xoff, 174));
        }

        // Substrate + IHS Heat Spreader
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#065F46")), new Pen(new SolidColorBrush(Color.Parse("#10B981")), 1.5), new RoundedRect(pkg, 8));
        var ihs = pkg.Deflate(14);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), new Pen(new SolidColorBrush(accent), 2), new RoundedRect(ihs, 10));

        // Glowing core grid
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                dc.DrawRectangle(
                    new SolidColorBrush(Color.FromArgb(140, accent.R, accent.G, accent.B)),
                    null,
                    new RoundedRect(new Rect(112 + c * 20, 56 + r * 20, 15, 15), 3));
            }
        }
        DrawBadgeText(dc, "CPU", new Point(150, 138), 10, Colors.White);
    }

    private void RenderMonitor(DrawingContext dc, Color accent)
    {
        var bezel = new Rect(34, 22, 232, 126);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#0F172A")), new Pen(new SolidColorBrush(accent), 2.2), new RoundedRect(bezel, 10));
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(32, accent.R, accent.G, accent.B)), null, new RoundedRect(bezel.Deflate(10), 4));

        // Stand
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#334155")), null, new Rect(136, 148, 28, 20));
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#475569")), new Pen(new SolidColorBrush(accent), 1.4), new RoundedRect(new Rect(102, 166, 96, 8), 4));

        // Refresh rate wave
        var wave = StreamGeometry.Parse("M 56,94 L 92,94 L 110,60 L 130,116 L 154,54 L 176,104 L 196,84 L 244,84");
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(accent), 2.6, lineCap: PenLineCap.Round), wave);
        DrawBadgeText(dc, "DISPLAY", new Point(150, 128), 9, Color.Parse("#CBD5E1"));
    }

    private void RenderHeadset(DrawingContext dc, Color accent)
    {
        if (_isMicrophone || _audioSnapshot is not null)
        {
            RenderLiveMicrophone(dc, accent);
            return;
        }

        // Headband arc
        var band = StreamGeometry.Parse("M 84,104 C 84,36 216,36 216,104");
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#334155")), 14, lineCap: PenLineCap.Round), band);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(accent), 2.5, lineCap: PenLineCap.Round), band);

        // Earcups
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), new Pen(new SolidColorBrush(accent), 2.2), new RoundedRect(new Rect(66, 92, 32, 62), 14));
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), new Pen(new SolidColorBrush(accent), 2.2), new RoundedRect(new Rect(202, 92, 32, 62), 14));

        // Equalizer bars between earcups
        double[] heights = [18, 36, 52, 28, 44, 24];
        for (int i = 0; i < heights.Length; i++)
        {
            double h = heights[i];
            dc.DrawRectangle(new SolidColorBrush(accent), null, new RoundedRect(new Rect(116 + i * 12, 122 - h * 0.5, 7, h), 3));
        }
    }

    private void RenderLiveMicrophone(DrawingContext dc, Color accent)
    {
        bool live = _audioSnapshot?.IsActive == true;
        double peak = _audioSnapshot?.PeakLevel ?? 0;
        double db = _audioSnapshot?.Decibels ?? -60.0;
        var bars = _audioSnapshot?.Bars;

        // Left: Studio Condenser Microphone Capsule & Stand
        var capsule = new Rect(32, 28, 46, 74);
        if (live && peak > 0.04)
        {
            byte glowAlpha = (byte)Math.Clamp(40 + peak * 130, 40, 175);
            dc.DrawRectangle(
                new SolidColorBrush(Color.FromArgb(glowAlpha, accent.R, accent.G, accent.B)),
                null,
                new RoundedRect(capsule.Inflate(7), 28));
        }

        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#181E29")),
            new Pen(new SolidColorBrush(live ? accent : Color.Parse("#475569")), 2.2),
            new RoundedRect(capsule, 23));

        // Grille horizontal lines
        for (int g = 0; g < 6; g++)
        {
            double gy = 40 + g * 8;
            dc.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#334155")), 1.6), new Point(40, gy), new Point(70, gy));
        }

        // U-mount & desk stand
        var mount = StreamGeometry.Parse("M 22,76 C 22,120 88,120 88,76");
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#64748B")), 3.2, lineCap: PenLineCap.Round), mount);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#64748B")), 4), new Point(55, 112), new Point(55, 146));
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#334155")), new Pen(new SolidColorBrush(live ? accent : Color.Parse("#475569")), 1.4), new RoundedRect(new Rect(30, 144, 50, 10), 5));

        // Right: Live Audio Spectrum & Peak VU Meter Screen
        var meterBox = new Rect(106, 22, 174, 142);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#0B1120")),
            new Pen(new SolidColorBrush(live ? accent : Color.Parse("#334155")), 1.8),
            new RoundedRect(meterBox, 10));

        // Live 16-bar spectrum / waveform visualizer
        int count = bars?.Length ?? 16;
        double barAreaX = meterBox.X + 12;
        double barAreaW = meterBox.Width - 24;
        double barStep = barAreaW / count;
        double barW = Math.Max(4, barStep - 3);
        double baselineY = meterBox.Y + 98;
        double maxBarH = 68;

        for (int i = 0; i < count; i++)
        {
            double val = (live && bars is not null) ? Math.Clamp(bars[i], 0.04, 1.0) : 0.08;
            double bh = Math.Max(4, val * maxBarH);
            var barColor = val > 0.82
                ? Color.Parse("#EF4444")
                : (val > 0.58 ? Color.Parse("#F59E0B") : accent);

            dc.DrawRectangle(
                new SolidColorBrush(live ? barColor : Color.Parse("#334155")),
                null,
                new RoundedRect(new Rect(barAreaX + i * barStep, baselineY - bh, barW, bh), 2.5));
        }

        // Horizontal Peak VU Meter Track
        var vuTrack = new Rect(barAreaX, meterBox.Y + 110, barAreaW, 10);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), null, new RoundedRect(vuTrack, 5));
        if (live && peak > 0.01)
        {
            var vuBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#22C55E"), 0),
                    new GradientStop(Color.Parse("#F59E0B"), 0.72),
                    new GradientStop(Color.Parse("#EF4444"), 1.0)
                }
            };
            dc.DrawRectangle(vuBrush, null, new RoundedRect(new Rect(vuTrack.X, vuTrack.Y, vuTrack.Width * Math.Clamp(peak, 0, 1), vuTrack.Height), 5));
        }

        string readout = live ? $"LIVE MIC  •  {db:F0} dB" : "MIC STANDBY";
        DrawBadgeText(dc, readout, new Point(meterBox.Center.X, meterBox.Y + 146), 9.5, live ? Color.Parse("#22C55E") : Color.Parse("#94A3B8"));
    }

    private void RenderNvmeStorage(DrawingContext dc, Color accent)
    {
        var stick = new Rect(32, 54, 236, 82);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#111827")), new Pen(new SolidColorBrush(accent), 2), new RoundedRect(stick, 6));
        // M.2 gold pins on left
        for (int i = 0; i < 6; i++)
        {
            dc.DrawRectangle(new SolidColorBrush(Color.Parse("#F59E0B")), null, new Rect(36, 62 + i * 11, 14, 7));
        }
        // Controller & NAND flash packages
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), new Pen(new SolidColorBrush(accent), 1.4), new RoundedRect(new Rect(66, 70, 42, 50), 4));
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), new Pen(new SolidColorBrush(Color.Parse("#475569")), 1.2), new RoundedRect(new Rect(122, 66, 58, 58), 4));
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), new Pen(new SolidColorBrush(Color.Parse("#475569")), 1.2), new RoundedRect(new Rect(192, 66, 58, 58), 4));
        DrawBadgeText(dc, "NVMe / STORAGE", new Point(154, 152), 9.5, accent);
    }

    private void RenderNetworkCard(DrawingContext dc, Color accent)
    {
        var center = new Point(150, 126);
        for (int i = 1; i <= 3; i++)
        {
            double r = i * 26;
            var arc = StreamGeometry.Parse($"M {center.X - r * 0.72:F1},{center.Y - r * 0.7} A {r:F1},{r:F1} 0 0 1 {center.X + r * 0.72:F1},{center.Y - r * 0.7}");
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(accent), 4, lineCap: PenLineCap.Round), arc);
        }
        dc.DrawEllipse(new SolidColorBrush(accent), null, center, 10, 10);
        DrawBadgeText(dc, "NETWORK / WI-FI", new Point(150, 160), 9.5, Color.Parse("#CBD5E1"));
    }

    private void RenderBluetoothModule(DrawingContext dc, Color accent)
    {
        var center = new Point(150, 95);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)), new Pen(new SolidColorBrush(accent), 2.2), center, 56, 56);
        var rune = StreamGeometry.Parse("M 134,74 L 170,112 L 150,130 L 150,60 L 170,78 L 134,116");
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(accent), 4.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), rune);
    }

    private void RenderUsbController(DrawingContext dc, Color accent)
    {
        var chip = new Rect(64, 52, 172, 86);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#111827")), new Pen(new SolidColorBrush(accent), 2), new RoundedRect(chip, 10));
        // USB-C & USB-A port graphics
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#0B1120")), new Pen(new SolidColorBrush(accent), 2), new RoundedRect(new Rect(86, 78, 52, 20), 10));
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#0B1120")), new Pen(new SolidColorBrush(accent), 2), new RoundedRect(new Rect(156, 76, 58, 24), 4));
        dc.DrawRectangle(new SolidColorBrush(accent), null, new Rect(162, 84, 46, 6));
        DrawBadgeText(dc, "USB CONTROLLER", new Point(150, 120), 9, Color.Parse("#CBD5E1"));
    }

    private void RenderCamera(DrawingContext dc, Color accent)
    {
        var body = new Rect(78, 36, 144, 114);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#181E29")), new Pen(new SolidColorBrush(Color.Parse("#475569")), 2), new RoundedRect(body, 20));
        var lensCenter = new Point(150, 93);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#090D16")), new Pen(new SolidColorBrush(accent), 3), lensCenter, 36, 36);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(80, accent.R, accent.G, accent.B)), null, lensCenter, 18, 18);
        dc.DrawEllipse(new SolidColorBrush(Colors.White), null, new Point(140, 82), 5, 5);
    }

    private void RenderTouchTablet(DrawingContext dc, Color accent)
    {
        string sub = _subTypeHint ?? string.Empty;
        if (sub.Contains("Touchpad", StringComparison.OrdinalIgnoreCase) || sub.Contains("Trackpad", StringComparison.OrdinalIgnoreCase))
        {
            RenderTouchpad(dc, accent);
            return;
        }
        if (sub.Contains("Touchscreen", StringComparison.OrdinalIgnoreCase) || sub.Contains("Digitizer", StringComparison.OrdinalIgnoreCase))
        {
            RenderTouchscreen(dc, accent);
            return;
        }
        if (sub.Contains("Stream Deck", StringComparison.OrdinalIgnoreCase) || sub.Contains("Macro", StringComparison.OrdinalIgnoreCase))
        {
            RenderMacroDeck(dc, accent);
            return;
        }
        if (sub.Contains("Dial", StringComparison.OrdinalIgnoreCase) || sub.Contains("3D Controller", StringComparison.OrdinalIgnoreCase))
        {
            RenderMultiAxisDial(dc, accent, sub.Contains("Dial", StringComparison.OrdinalIgnoreCase) ? "ROTARY DIAL" : "3D CONTROLLER");
            return;
        }

        // Reactive Stylus / Pen & Drawing Tablet
        bool tipDown = _activity?.PrimaryDown == true;
        bool barrelDown = _activity?.SecondaryDown == true;
        bool active = IsRecentlyActive || tipDown || barrelDown;

        var pad = new Rect(28, 30, 214, 126);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#111827")),
            new Pen(new SolidColorBrush(active ? accent : Color.Parse("#475569")), 2),
            new RoundedRect(pad, 10));

        // Active drawing canvas inside tablet
        var canvas = new Rect(52, 42, 178, 102);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#0B1120")), new Pen(new SolidColorBrush(Color.FromArgb(80, accent.R, accent.G, accent.B)), 1), new RoundedRect(canvas, 5));

        // Express shortcut buttons on left bezel
        for (int i = 0; i < 4; i++)
        {
            dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), null, new RoundedRect(new Rect(35, 50 + i * 22, 10, 15), 3));
        }

        // Live stylus nib tracking (AimX, AimY)
        double nx = canvas.X + 12 + (_activity?.AimX ?? 0.52) * (canvas.Width - 24);
        double ny = canvas.Y + 12 + (_activity?.AimY ?? 0.62) * (canvas.Height - 24);
        var nibPt = new Point(nx, ny);

        if (active)
        {
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(tipDown ? (byte)110 : (byte)55, accent.R, accent.G, accent.B)),
                new Pen(new SolidColorBrush(tipDown ? Color.Parse("#FACC15") : accent), 1.6),
                nibPt, tipDown ? 18 : 12, tipDown ? 18 : 12);
        }

        // Stylus pen barrel angled from live nib position
        var tailPt = new Point(nibPt.X + 74, nibPt.Y - 62);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#E2E8F0")), 7.5, lineCap: PenLineCap.Round), nibPt, tailPt);
        // Side barrel button indicator
        var btnPt = new Point(nibPt.X + 26, nibPt.Y - 22);
        dc.DrawEllipse(new SolidColorBrush(barrelDown ? Color.Parse("#FACC15") : accent), null, btnPt, 3.5, 3.5);
        dc.DrawEllipse(new SolidColorBrush(tipDown ? Color.Parse("#FACC15") : accent), null, nibPt, 4.5, 4.5);
        DrawBadgeText(dc, tipDown ? "PEN CONTACT" : "STYLUS / PEN", new Point(141, 170), 9.5, accent);
    }

    private void RenderTouchpad(DrawingContext dc, Color accent)
    {
        bool clickL = _activity?.PrimaryDown == true;
        bool clickR = _activity?.SecondaryDown == true;
        bool active = IsRecentlyActive || clickL || clickR;

        var pad = new Rect(42, 28, 216, 134);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#141923")),
            new Pen(new SolidColorBrush(active ? accent : Color.Parse("#475569")), 2),
            new RoundedRect(pad, 12));

        // Subtle left/right bottom click zones
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(75, 148, 163, 184)), 1), new Point(pad.X + 12, pad.Bottom - 26), new Point(pad.Right - 12, pad.Bottom - 26));
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(75, 148, 163, 184)), 1), new Point(pad.Center.X, pad.Bottom - 24), new Point(pad.Center.X, pad.Bottom - 6));

        if (clickL)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(90, accent.R, accent.G, accent.B)), null, new RoundedRect(new Rect(pad.X + 6, pad.Bottom - 24, pad.Width * 0.5 - 8, 20), 5));
        if (clickR)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(90, accent.R, accent.G, accent.B)), null, new RoundedRect(new Rect(pad.Center.X + 2, pad.Bottom - 24, pad.Width * 0.5 - 8, 20), 5));

        // Live touch ripple
        double tx = pad.X + 24 + (_activity?.AimX ?? 0.5) * (pad.Width - 48);
        double ty = pad.Y + 20 + (_activity?.AimY ?? 0.45) * (pad.Height - 58);
        var touchPt = new Point(tx, ty);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(active ? (byte)90 : (byte)32, accent.R, accent.G, accent.B)), new Pen(new SolidColorBrush(accent), 1.6), touchPt, active ? 18 : 13, active ? 18 : 13);
        dc.DrawEllipse(new SolidColorBrush(accent), null, touchPt, 5, 5);
        DrawBadgeText(dc, "PRECISION TOUCHPAD", new Point(150, 174), 9, Color.Parse("#CBD5E1"));
    }

    private void RenderTouchscreen(DrawingContext dc, Color accent)
    {
        bool touched = _activity?.PrimaryDown == true;
        bool active = IsRecentlyActive || touched;

        var frame = new Rect(34, 24, 232, 134);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#0F172A")), new Pen(new SolidColorBrush(active ? accent : Color.Parse("#475569")), 2.2), new RoundedRect(frame, 10));
        var inner = frame.Deflate(10);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(24, accent.R, accent.G, accent.B)), null, new RoundedRect(inner, 4));

        double tx = inner.X + 16 + (_activity?.AimX ?? 0.5) * (inner.Width - 32);
        double ty = inner.Y + 16 + (_activity?.AimY ?? 0.5) * (inner.Height - 32);
        var pt = new Point(tx, ty);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(active ? (byte)160 : (byte)70, accent.R, accent.G, accent.B)), 1.6), pt, 22, 22);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(active ? (byte)120 : (byte)45, accent.R, accent.G, accent.B)), new Pen(new SolidColorBrush(accent), 1.8), pt, 12, 12);
        dc.DrawEllipse(new SolidColorBrush(touched ? Color.Parse("#FACC15") : accent), null, pt, 4, 4);
        DrawBadgeText(dc, "TOUCHSCREEN", new Point(150, 172), 9.5, accent);
    }

    private void RenderMacroDeck(DrawingContext dc, Color accent)
    {
        bool active = IsRecentlyActive;
        var deck = new Rect(46, 30, 208, 126);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#111827")), new Pen(new SolidColorBrush(active ? accent : Color.Parse("#475569")), 2), new RoundedRect(deck, 14));

        long seq = _activity?.EventCount ?? 0;
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 5; c++)
            {
                bool lit = active && ((r * 5 + c) == (int)(seq % 15));
                var keyRect = new Rect(62 + c * 36, 44 + r * 34, 28, 26);
                dc.DrawRectangle(
                    new SolidColorBrush(lit ? accent : Color.FromArgb(40, accent.R, accent.G, accent.B)),
                    new Pen(new SolidColorBrush(lit ? Colors.White : accent), lit ? 1.5 : 1),
                    new RoundedRect(keyRect, 5));
            }
        }
        DrawBadgeText(dc, "MACRO DECK", new Point(150, 170), 9.5, accent);
    }

    private void RenderMultiAxisDial(DrawingContext dc, Color accent, string label)
    {
        bool active = IsRecentlyActive;
        var center = new Point(150, 92);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#111827")), new Pen(new SolidColorBrush(active ? accent : Color.Parse("#475569")), 2.2), center, 58, 58);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(active ? (byte)65 : (byte)28, accent.R, accent.G, accent.B)), new Pen(new SolidColorBrush(accent), 2.2), center, 40, 40);

        double dx = ((_activity?.AimX ?? 0.5) - 0.5) * 24;
        double dy = ((_activity?.AimY ?? 0.5) - 0.5) * 24;
        var puck = new Point(center.X + dx, center.Y + dy);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#1E293B")), new Pen(new SolidColorBrush(active ? Colors.White : accent), 1.8), puck, 22, 22);
        DrawBadgeText(dc, label, new Point(150, 168), 9.5, accent);
    }

    private void RenderSmartIoTDevice(DrawingContext dc, Color accent)
    {
        string sub = _subTypeHint ?? string.Empty;
        string brand = _brandHint ?? string.Empty;
        if (sub.Contains("Ring", StringComparison.OrdinalIgnoreCase) || brand.Contains("Ring", StringComparison.OrdinalIgnoreCase))
        {
            RenderSmartRing(dc, accent);
            return;
        }
        if (sub.Contains("Wearable", StringComparison.OrdinalIgnoreCase))
        {
            RenderSmartWearable(dc, accent);
            return;
        }
        if (sub.Contains("Remote", StringComparison.OrdinalIgnoreCase))
        {
            RenderBluetoothPointer(dc, accent, "BT REMOTE / IOT");
            return;
        }

        // IoT Smart Hub / Board / HID Sensor Node
        bool active = IsRecentlyActive;
        var center = new Point(150, 94);

        // Radiating RF / Mesh / BLE rings
        for (int i = 1; i <= 3; i++)
        {
            double r = 34 + i * 16;
            byte a = active ? (byte)(190 - i * 42) : (byte)(95 - i * 22);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(a, accent.R, accent.G, accent.B)), active ? 2.2 : 1.5), center, r, r);
        }

        // Core IoT / Sensor Hexagon-rounded node
        var node = new Rect(116, 60, 68, 68);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#111827")),
            new Pen(new SolidColorBrush(active ? Color.Parse("#22C55E") : accent), 2.2),
            new RoundedRect(node, 16));
        dc.DrawEllipse(new SolidColorBrush(active ? Color.Parse("#22C55E") : accent), null, new Point(150, 86), 9, 9);

        string badge = sub.Contains("Sensor", StringComparison.OrdinalIgnoreCase)
            ? "HID SENSOR / IMU"
            : (sub.Contains("Board", StringComparison.OrdinalIgnoreCase) ? "IOT MCU / BRIDGE" : "IOT SMART NODE");
        DrawBadgeText(dc, badge, new Point(150, 166), 9.5, accent);
    }

    private void RenderSmartRing(DrawingContext dc, Color accent)
    {
        bool active = IsRecentlyActive || (_activity?.PrimaryDown == true);
        var center = new Point(150, 92);

        if (active)
        {
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(140, accent.R, accent.G, accent.B)), 4), center, 62, 54);
        }

        // Metallic outer band & inner cutout
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.Parse("#334155")), 16), center, 44, 38);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(active ? Colors.White : accent), 2.4), center, 52, 46);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(140, accent.R, accent.G, accent.B)), 1.6), center, 36, 30);

        // Inner optical PPG / gesture sensor LEDs on inner rim
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#22C55E")), null, new Point(center.X - 10, center.Y + 30), 3.2, 3.2);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#EF4444")), null, new Point(center.X, center.Y + 31), 3.2, 3.2);
        dc.DrawEllipse(new SolidColorBrush(accent), null, new Point(center.X + 10, center.Y + 30), 3.2, 3.2);

        // Wireless BLE arcs at top-right of ring
        for (int i = 1; i <= 2; i++)
        {
            double r = 14 + i * 9;
            var arc = StreamGeometry.Parse($"M {200},{48 - i * 4} A {r:F0},{r:F0} 0 0 1 {208 + i * 8},{66 + i * 2}");
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(accent), 2.2, lineCap: PenLineCap.Round), arc);
        }

        DrawBadgeText(dc, active ? "RING GESTURE ACTIVE" : "SMART RING", new Point(150, 166), 9.5, accent);
    }

    private void RenderSmartWearable(DrawingContext dc, Color accent)
    {
        bool active = IsRecentlyActive;
        // Watch strap top & bottom
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1E293B")), null, new RoundedRect(new Rect(128, 18, 44, 152), 8));
        // Watch bezel & OLED screen
        var face = new Rect(112, 46, 76, 94);
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#0B1120")), new Pen(new SolidColorBrush(active ? Colors.White : accent), 2.4), new RoundedRect(face, 18));
        // Heartbeat / telemetry wave inside screen
        var wave = StreamGeometry.Parse("M 124,96 L 138,96 L 145,76 L 154,114 L 162,88 L 176,88");
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(accent), 2.4, lineCap: PenLineCap.Round), wave);
        DrawBadgeText(dc, "SMART WEARABLE", new Point(150, 174), 9, accent);
    }

    private void RenderSystemChip(DrawingContext dc, Color accent)
    {
        var chip = new Rect(94, 42, 112, 106);
        var tracePen = new Pen(new SolidColorBrush(Color.FromArgb(130, accent.R, accent.G, accent.B)), 2);
        for (int i = 0; i < 5; i++)
        {
            double y = 58 + i * 18;
            dc.DrawLine(tracePen, new Point(44, y), new Point(94, y));
            dc.DrawLine(tracePen, new Point(206, y), new Point(256, y));
        }
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#111827")), new Pen(new SolidColorBrush(accent), 2), new RoundedRect(chip, 10));
        DrawBadgeText(dc, "HARDWARE", chip.Center, 10.5, accent);
    }

    private void RenderUnknownDevice(DrawingContext dc, Color accent)
    {
        var chip = new Rect(90, 34, 120, 114);
        var tracePen = new Pen(new SolidColorBrush(Color.FromArgb(140, accent.R, accent.G, accent.B)), 2, dashStyle: DashStyle.Dash);
        for (int i = 0; i < 4; i++)
        {
            double y = 54 + i * 22;
            dc.DrawLine(tracePen, new Point(42, y), new Point(90, y));
            dc.DrawLine(tracePen, new Point(210, y), new Point(258, y));
        }

        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#181512")), new Pen(new SolidColorBrush(accent), 2.2), new RoundedRect(chip, 12));
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(42, accent.R, accent.G, accent.B)), new Pen(new SolidColorBrush(accent), 1.8), new Point(150, 82), 26, 26);
        DrawBadgeText(dc, "?", new Point(150, 82), 26, accent);
        DrawBadgeText(dc, "UNKNOWN DEVICE", new Point(150, 130), 9.5, accent);
    }

    private static void DrawBadgeText(DrawingContext dc, string text, Point center, double size, Color color)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface("Inter", FontStyle.Normal, FontWeight.Bold),
            size,
            new SolidColorBrush(color));
        dc.DrawText(ft, new Point(center.X - ft.Width * 0.5, center.Y - ft.Height * 0.5));
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ControllerConsole.Native;
using System;
using System.Globalization;

namespace ControllerConsole.Controls;

/// <summary>
/// High-DPI interactive vector visualizer for game controllers (Xbox, PlayStation,
/// Nintendo Switch, Racing Wheel, Flight Stick, Arcade Stick, and Generic Gamepad).
/// Animates analog sticks, analog triggers, D-pad, and all button presses in real time.
/// </summary>
public sealed class ControllerVisualizerControl : Control
{
    private ControllerStyle _style = ControllerStyle.Xbox;
    private ControllerLiveState _state = ControllerLiveState.Empty();
    private int _playerOrder = 1;
    private bool _isConnected = true;
    private bool _isEnabled = true;

    public ControllerStyle ControllerStyle
    {
        get => _style;
        set
        {
            if (_style != value)
            {
                _style = value;
                InvalidateVisual();
            }
        }
    }

    public int PlayerOrder
    {
        get => _playerOrder;
        set
        {
            if (_playerOrder != value)
            {
                _playerOrder = value;
                InvalidateVisual();
            }
        }
    }

    public bool IsDeviceConnected
    {
        get => _isConnected;
        set
        {
            if (_isConnected != value)
            {
                _isConnected = value;
                InvalidateVisual();
            }
        }
    }

    public bool IsDeviceEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                InvalidateVisual();
            }
        }
    }

    public void UpdateState(ControllerLiveState? state)
    {
        var next = state ?? ControllerLiveState.Empty(_playerOrder);
        if (!Equals(_state, next))
        {
            _state = next;
            InvalidateVisual();
        }
    }

    public static Color GetPlayerAccentColor(int playerOrder) => playerOrder switch
    {
        1 => Color.Parse("#38BDF8"), // P1 Electric Cyan/Blue
        2 => Color.Parse("#FB7185"), // P2 Crimson/Rose
        3 => Color.Parse("#34D399"), // P3 Emerald
        4 => Color.Parse("#C084FC"), // P4 Neon Purple
        _ => Color.Parse("#F59E0B")  // P5+ Amber
    };

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var bounds = Bounds;
        if (bounds.Width < 40 || bounds.Height < 30)
        {
            return;
        }

        // Virtual coordinate space: 320 x 200 scaled uniformly and centered
        const double vw = 320.0;
        const double vh = 200.0;
        double scale = Math.Min(bounds.Width / vw, bounds.Height / vh);
        double offsetX = (bounds.Width - vw * scale) * 0.5;
        double offsetY = (bounds.Height - vh * scale) * 0.5;

        double opacity = (_isConnected && _isEnabled) ? 1.0 : 0.45;
        using var opacityState = context.PushOpacity(opacity);
        using var transform = context.PushTransform(
            Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY));

        var playerColor = GetPlayerAccentColor(_playerOrder);

        switch (_style)
        {
            case ControllerStyle.RacingWheel:
                RenderRacingWheel(context, playerColor);
                break;
            case ControllerStyle.FlightStick:
                RenderFlightStick(context, playerColor);
                break;
            case ControllerStyle.ArcadeStick:
                RenderArcadeStick(context, playerColor);
                break;
            case ControllerStyle.PlayStation:
                RenderPlayStationController(context, playerColor);
                break;
            case ControllerStyle.NintendoSwitch:
                RenderSwitchController(context, playerColor);
                break;
            case ControllerStyle.Xbox:
                RenderXboxController(context, playerColor);
                break;
            case ControllerStyle.VrController:
                RenderVrControllers(context, playerColor);
                break;
            default:
                RenderGenericGamepad(context, playerColor);
                break;
        }
    }

    private void RenderXboxController(DrawingContext dc, Color accent)
    {
        // Triggers & Bumpers at top
        DrawTriggerBar(dc, new Rect(58, 10, 56, 14), _state.LeftTrigger, "LT", accent);
        DrawTriggerBar(dc, new Rect(206, 10, 56, 14), _state.RightTrigger, "RT", accent);
        DrawBumper(dc, new Rect(52, 28, 66, 14), _state.LeftBumper, "LB", accent);
        DrawBumper(dc, new Rect(202, 28, 66, 14), _state.RightBumper, "RB", accent);

        // Sculpted Xbox Shell
        var bodyFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#2B313B"), 0),
                new GradientStop(Color.Parse("#191D24"), 1)
            }
        };
        var bodyBorder = _state.HasAnyActivity
            ? new Pen(new SolidColorBrush(accent), 2.2)
            : new Pen(new SolidColorBrush(Color.Parse("#4B5563")), 1.6);

        var shell = StreamGeometry.Parse(
            "M 76,42 C 56,42 42,58 34,92 L 22,148 C 18,168 30,184 48,184 C 62,184 74,170 86,148 L 106,138 L 214,138 L 234,148 C 246,170 258,184 272,184 C 290,184 302,168 298,148 L 286,92 C 278,58 264,42 244,42 L 204,42 C 194,48 180,50 160,50 C 140,50 126,48 116,42 Z");
        dc.DrawGeometry(bodyFill, bodyBorder, shell);

        // Xbox Guide / Player Quadrant Ring
        DrawGlowCircle(dc, new Point(160, 68), 12, _state.Guide || _state.HasAnyActivity, Color.Parse("#22C55E"), Color.Parse("#262D37"));
        DrawCenteredLabel(dc, "X", new Point(160, 68), 11, FontWeight.Bold,
            _state.HasAnyActivity ? Colors.White : Color.Parse("#86EFAC"));

        // Player Order LED bar beneath Guide
        DrawPlayerOrderBar(dc, new Point(160, 86), _playerOrder, accent);

        // View & Menu buttons
        DrawSmallPillButton(dc, new Point(132, 92), _state.Back, accent);
        DrawSmallPillButton(dc, new Point(188, 92), _state.Start, accent);

        // Asymmetric sticks: Left Stick top-left, D-Pad bottom-left, Right Stick bottom-right
        DrawAnalogStick(dc, new Point(88, 84), 21, _state.LeftStickX, _state.LeftStickY, _state.LeftStickClick, accent, "LS");
        DrawDPad(dc, new Point(118, 122), 18, _state.DPadUp, _state.DPadDown, _state.DPadLeft, _state.DPadRight, accent);
        DrawAnalogStick(dc, new Point(202, 120), 21, _state.RightStickX, _state.RightStickY, _state.RightStickClick, accent, "RS");

        // Colored ABXY diamond
        DrawFaceButton(dc, new Point(232, 98), 10, _state.ButtonA, Color.Parse("#22C55E"), "A");
        DrawFaceButton(dc, new Point(252, 82), 10, _state.ButtonB, Color.Parse("#EF4444"), "B");
        DrawFaceButton(dc, new Point(212, 82), 10, _state.ButtonX, Color.Parse("#3B82F6"), "X");
        DrawFaceButton(dc, new Point(232, 66), 10, _state.ButtonY, Color.Parse("#F59E0B"), "Y");
    }

    private void RenderPlayStationController(DrawingContext dc, Color accent)
    {
        DrawTriggerBar(dc, new Rect(58, 10, 56, 14), _state.LeftTrigger, "L2", accent);
        DrawTriggerBar(dc, new Rect(206, 10, 56, 14), _state.RightTrigger, "R2", accent);
        DrawBumper(dc, new Rect(52, 28, 66, 14), _state.LeftBumper, "L1", accent);
        DrawBumper(dc, new Rect(202, 28, 66, 14), _state.RightBumper, "R1", accent);

        // Two-tone DualSense style body
        var bodyFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#E5E7EB"), 0),
                new GradientStop(Color.Parse("#CBD5E1"), 0.58),
                new GradientStop(Color.Parse("#1F2937"), 0.59),
                new GradientStop(Color.Parse("#111827"), 1)
            }
        };
        var bodyBorder = _state.HasAnyActivity
            ? new Pen(new SolidColorBrush(accent), 2.2)
            : new Pen(new SolidColorBrush(Color.Parse("#64748B")), 1.6);

        var shell = StreamGeometry.Parse(
            "M 76,42 C 54,42 42,60 32,96 L 20,152 C 16,172 28,186 44,186 C 58,186 70,170 84,144 L 108,136 L 212,136 L 236,144 C 250,170 262,186 276,186 C 292,186 304,172 300,152 L 288,96 C 278,60 266,42 244,42 Z");
        dc.DrawGeometry(bodyFill, bodyBorder, shell);

        // Central Touchpad with glowing player lightbar edges!
        var touchRect = new Rect(120, 48, 80, 42);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#1E293B")),
            new Pen(new SolidColorBrush(accent), _state.HasAnyActivity ? 2.4 : 1.5),
            new RoundedRect(touchRect, 6));
        DrawPlayerOrderBar(dc, new Point(160, 69), _playerOrder, accent);

        // Create / Options
        DrawSmallPillButton(dc, new Point(108, 60), _state.Back, accent);
        DrawSmallPillButton(dc, new Point(212, 60), _state.Start, accent);

        // PS button
        DrawGlowCircle(dc, new Point(160, 114), 8, _state.Guide, accent, Color.Parse("#0F172A"));

        // Split D-pad top-left
        DrawDPad(dc, new Point(80, 82), 18, _state.DPadUp, _state.DPadDown, _state.DPadLeft, _state.DPadRight, accent);

        // Symmetric bottom sticks
        DrawAnalogStick(dc, new Point(118, 120), 20, _state.LeftStickX, _state.LeftStickY, _state.LeftStickClick, accent, "L3");
        DrawAnalogStick(dc, new Point(202, 120), 20, _state.RightStickX, _state.RightStickY, _state.RightStickClick, accent, "R3");

        // PlayStation Geometric Symbols (Cross, Circle, Square, Triangle)
        DrawPsFaceButton(dc, new Point(240, 98), 10, _state.ButtonA, Color.Parse("#60A5FA"), PsSymbol.Cross);
        DrawPsFaceButton(dc, new Point(258, 82), 10, _state.ButtonB, Color.Parse("#F472B6"), PsSymbol.Circle);
        DrawPsFaceButton(dc, new Point(222, 82), 10, _state.ButtonX, Color.Parse("#C084FC"), PsSymbol.Square);
        DrawPsFaceButton(dc, new Point(240, 66), 10, _state.ButtonY, Color.Parse("#34D399"), PsSymbol.Triangle);
    }

    private void RenderSwitchController(DrawingContext dc, Color accent)
    {
        DrawTriggerBar(dc, new Rect(58, 10, 56, 14), _state.LeftTrigger, "ZL", Color.Parse("#0EA5E9"));
        DrawTriggerBar(dc, new Rect(206, 10, 56, 14), _state.RightTrigger, "ZR", Color.Parse("#F43F5E"));
        DrawBumper(dc, new Rect(52, 28, 66, 14), _state.LeftBumper, "L", Color.Parse("#0EA5E9"));
        DrawBumper(dc, new Rect(202, 28, 66, 14), _state.RightBumper, "R", Color.Parse("#F43F5E"));

        // Matte charcoal Pro shell with Neon Blue / Red grip highlights
        var bodyFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#0284C7"), 0.0),
                new GradientStop(Color.Parse("#1F242D"), 0.22),
                new GradientStop(Color.Parse("#1F242D"), 0.78),
                new GradientStop(Color.Parse("#E11D48"), 1.0)
            }
        };
        var bodyBorder = _state.HasAnyActivity
            ? new Pen(new SolidColorBrush(accent), 2.2)
            : new Pen(new SolidColorBrush(Color.Parse("#4B5563")), 1.6);

        var shell = StreamGeometry.Parse(
            "M 76,42 C 56,42 42,58 34,92 L 24,148 C 20,168 32,182 48,182 C 62,182 74,168 86,144 L 108,136 L 212,136 L 234,144 C 246,168 258,182 272,182 C 288,182 300,168 296,148 L 286,92 C 278,58 264,42 244,42 Z");
        dc.DrawGeometry(bodyFill, bodyBorder, shell);

        // Minus, Plus, Home
        DrawSmallPillButton(dc, new Point(132, 68), _state.Back, Color.Parse("#38BDF8"));
        DrawSmallPillButton(dc, new Point(188, 68), _state.Start, Color.Parse("#FB7185"));
        DrawGlowCircle(dc, new Point(182, 92), 8, _state.Guide, accent, Color.Parse("#262D37"));
        DrawPlayerOrderBar(dc, new Point(160, 122), _playerOrder, accent);

        // Asymmetric sticks + D-Pad
        DrawAnalogStick(dc, new Point(88, 84), 20, _state.LeftStickX, _state.LeftStickY, _state.LeftStickClick, Color.Parse("#38BDF8"), "LS");
        DrawDPad(dc, new Point(118, 120), 17, _state.DPadUp, _state.DPadDown, _state.DPadLeft, _state.DPadRight, accent);
        DrawAnalogStick(dc, new Point(202, 120), 20, _state.RightStickX, _state.RightStickY, _state.RightStickClick, Color.Parse("#FB7185"), "RS");

        // Nintendo B / A / Y / X layout
        DrawFaceButton(dc, new Point(232, 98), 10, _state.ButtonA, accent, "B");
        DrawFaceButton(dc, new Point(252, 82), 10, _state.ButtonB, accent, "A");
        DrawFaceButton(dc, new Point(212, 82), 10, _state.ButtonX, accent, "Y");
        DrawFaceButton(dc, new Point(232, 66), 10, _state.ButtonY, accent, "X");
    }

    private void RenderGenericGamepad(DrawingContext dc, Color accent)
    {
        DrawTriggerBar(dc, new Rect(58, 10, 56, 14), _state.LeftTrigger, "LT", accent);
        DrawTriggerBar(dc, new Rect(206, 10, 56, 14), _state.RightTrigger, "RT", accent);
        DrawBumper(dc, new Rect(52, 28, 66, 14), _state.LeftBumper, "LB", accent);
        DrawBumper(dc, new Rect(202, 28, 66, 14), _state.RightBumper, "RB", accent);

        var bodyFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#293040"), 0),
                new GradientStop(Color.Parse("#161A22"), 1)
            }
        };
        var bodyBorder = _state.HasAnyActivity
            ? new Pen(new SolidColorBrush(accent), 2.2)
            : new Pen(new SolidColorBrush(Color.Parse("#475569")), 1.6);

        var shell = StreamGeometry.Parse(
            "M 76,42 C 56,42 42,58 34,92 L 22,148 C 18,168 30,184 48,184 C 62,184 74,170 86,148 L 106,138 L 214,138 L 234,148 C 246,170 258,184 272,184 C 290,184 302,168 298,148 L 286,92 C 278,58 264,42 244,42 Z");
        dc.DrawGeometry(bodyFill, bodyBorder, shell);

        DrawPlayerOrderBar(dc, new Point(160, 72), _playerOrder, accent);
        DrawSmallPillButton(dc, new Point(132, 90), _state.Back, accent);
        DrawSmallPillButton(dc, new Point(188, 90), _state.Start, accent);

        DrawDPad(dc, new Point(82, 84), 18, _state.DPadUp, _state.DPadDown, _state.DPadLeft, _state.DPadRight, accent);
        DrawAnalogStick(dc, new Point(118, 122), 20, _state.LeftStickX, _state.LeftStickY, _state.LeftStickClick, accent, "LS");
        DrawAnalogStick(dc, new Point(202, 122), 20, _state.RightStickX, _state.RightStickY, _state.RightStickClick, accent, "RS");

        DrawFaceButton(dc, new Point(236, 98), 10, _state.ButtonA, accent, "1");
        DrawFaceButton(dc, new Point(256, 82), 10, _state.ButtonB, accent, "2");
        DrawFaceButton(dc, new Point(216, 82), 10, _state.ButtonX, accent, "3");
        DrawFaceButton(dc, new Point(236, 66), 10, _state.ButtonY, accent, "4");
    }

    private void RenderVrControllers(DrawingContext dc, Color accent)
    {
        var vrAccent = Color.Parse("#8B5CF6");
        var activeCol = _state.HasAnyActivity ? accent : vrAccent;

        // Analog Index Triggers + Grip Bumpers at top
        DrawTriggerBar(dc, new Rect(52, 10, 62, 14), _state.LeftTrigger, "L-TRIG", activeCol);
        DrawTriggerBar(dc, new Rect(206, 10, 62, 14), _state.RightTrigger, "R-TRIG", activeCol);
        DrawBumper(dc, new Rect(52, 28, 62, 14), _state.LeftBumper, "L-GRIP", activeCol);
        DrawBumper(dc, new Rect(206, 28, 62, 14), _state.RightBumper, "R-GRIP", activeCol);

        // Left & Right 6DoF Tracking Rings
        dc.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(26, activeCol.R, activeCol.G, activeCol.B)),
            new Pen(new SolidColorBrush(activeCol), 3.0),
            new Point(96, 86), 46, 36);
        dc.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(26, activeCol.R, activeCol.G, activeCol.B)),
            new Pen(new SolidColorBrush(activeCol), 3.0),
            new Point(224, 86), 46, 36);

        // Left & Right Grip Bodies
        var gripFill = new SolidColorBrush(Color.Parse("#1F242D"));
        var gripPen = new Pen(new SolidColorBrush(_state.HasAnyActivity ? accent : Color.Parse("#4B5563")), 1.8);
        dc.DrawRectangle(gripFill, gripPen, new RoundedRect(new Rect(76, 98, 40, 82), 18));
        dc.DrawRectangle(gripFill, gripPen, new RoundedRect(new Rect(204, 98, 40, 82), 18));

        // Live Thumbsticks inside each VR controller
        DrawAnalogStick(dc, new Point(96, 88), 18, _state.LeftStickX, _state.LeftStickY, _state.LeftStickClick, accent, "L");
        DrawAnalogStick(dc, new Point(224, 88), 18, _state.RightStickX, _state.RightStickY, _state.RightStickClick, accent, "R");

        // X/Y on Left VR Controller, A/B on Right VR Controller
        DrawFaceButton(dc, new Point(84, 134), 9, _state.ButtonX, Color.Parse("#38BDF8"), "X");
        DrawFaceButton(dc, new Point(108, 124), 9, _state.ButtonY, Color.Parse("#C084FC"), "Y");
        DrawFaceButton(dc, new Point(212, 124), 9, _state.ButtonB, Color.Parse("#FB7185"), "B");
        DrawFaceButton(dc, new Point(236, 134), 9, _state.ButtonA, Color.Parse("#34D399"), "A");

        // Menu / System Buttons + Center Player Badge
        DrawSmallPillButton(dc, new Point(96, 162), _state.Back, accent);
        DrawSmallPillButton(dc, new Point(224, 162), _state.Start || _state.Guide, accent);
        DrawPlayerOrderBar(dc, new Point(160, 108), _playerOrder, activeCol);
        DrawCenteredLabel(dc, "VR 6DoF", new Point(160, 126), 9.5, FontWeight.Bold, activeCol);
    }

    private void RenderRacingWheel(DrawingContext dc, Color accent)
    {
        var center = new Point(112, 102);
        double angleDeg = _state.LeftStickX * 135.0;

        using (dc.PushTransform(
            Matrix.CreateTranslation(-center.X, -center.Y) *
            Matrix.CreateRotation(angleDeg * Math.PI / 180.0) *
            Matrix.CreateTranslation(center.X, center.Y)))
        {
            // Outer racing wheel rim
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.Parse("#1E293B")), 18), center, 70, 70);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(_state.HasAnyActivity ? accent : Color.Parse("#475569")), 2.2), center, 79, 79);
            // Red top center racing stripe
            dc.DrawRectangle(new SolidColorBrush(Color.Parse("#EF4444")), null, new Rect(center.X - 5, center.Y - 79, 10, 18));
            // Spokes
            var spokePen = new Pen(new SolidColorBrush(Color.Parse("#334155")), 14, lineCap: PenLineCap.Round);
            dc.DrawLine(spokePen, new Point(center.X - 64, center.Y), new Point(center.X + 64, center.Y));
            dc.DrawLine(spokePen, center, new Point(center.X, center.Y + 64));
            // Wheel-mounted face buttons on left & right spokes
            DrawGlowCircle(dc, new Point(center.X - 44, center.Y - 4), 6.5, _state.ButtonX || _state.DPadLeft, Color.Parse("#38BDF8"), Color.Parse("#0F172A"));
            DrawGlowCircle(dc, new Point(center.X - 30, center.Y + 6), 6.5, _state.ButtonY || _state.DPadUp, Color.Parse("#F59E0B"), Color.Parse("#0F172A"));
            DrawGlowCircle(dc, new Point(center.X + 44, center.Y - 4), 6.5, _state.ButtonA, Color.Parse("#22C55E"), Color.Parse("#0F172A"));
            DrawGlowCircle(dc, new Point(center.X + 30, center.Y + 6), 6.5, _state.ButtonB, Color.Parse("#EF4444"), Color.Parse("#0F172A"));
            // Center hub
            dc.DrawEllipse(new SolidColorBrush(Color.Parse("#0F172A")), new Pen(new SolidColorBrush(accent), 2), center, 23, 23);
        }

        DrawPlayerOrderBar(dc, new Point(center.X, center.Y - 5), _playerOrder, accent);
        DrawCenteredLabel(dc, $"{angleDeg:+0;-0;0}°", new Point(center.X, center.Y + 11), 8.5, FontWeight.SemiBold, Color.Parse("#CBD5E1"));

        // Paddle shifters
        DrawBumper(dc, new Rect(204, 22, 46, 18), _state.LeftBumper, "L-DN", accent);
        DrawBumper(dc, new Rect(256, 22, 46, 18), _state.RightBumper, "R-UP", accent);

        // 3-Pedal cluster: Clutch / Brake / Gas (supports both XInput triggers and WinMM multi-axis pedals)
        double gas = _state.RightTrigger > 0.02
            ? _state.RightTrigger
            : (_state.LeftStickY > 0.05 ? _state.LeftStickY : Math.Max(0, _state.RightStickY));
        double brake = _state.LeftTrigger > 0.02
            ? _state.LeftTrigger
            : (_state.LeftStickY < -0.05 ? -_state.LeftStickY : Math.Max(0, -_state.RightStickY));
        double clutch = Math.Abs(_state.RightStickX) > 0.08 ? Math.Clamp((_state.RightStickX + 1.0) * 0.5, 0, 1) : 0;

        DrawVerticalMeter(dc, new Rect(206, 52, 28, 124), clutch, Color.Parse("#38BDF8"), "CLU");
        DrawVerticalMeter(dc, new Rect(240, 52, 28, 124), brake, Color.Parse("#EF4444"), "BRK");
        DrawVerticalMeter(dc, new Rect(274, 52, 28, 124), gas, Color.Parse("#22C55E"), "GAS");
    }

    private void RenderFlightStick(DrawingContext dc, Color accent)
    {
        // Throttle rail on left
        double throttle = (_state.RightStickY + 1.0) * 0.5;
        DrawVerticalMeter(dc, new Rect(24, 24, 38, 152), throttle, accent, "THR");

        // 2D Pitch/Roll Flight Gimbal
        var gimbalCenter = new Point(155, 102);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#111827")), new Pen(new SolidColorBrush(Color.Parse("#334155")), 2), gimbalCenter, 72, 72);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(70, accent.R, accent.G, accent.B)), 1), gimbalCenter, 44, 44);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(70, 148, 163, 184)), 1), new Point(gimbalCenter.X - 70, gimbalCenter.Y), new Point(gimbalCenter.X + 70, gimbalCenter.Y));
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(70, 148, 163, 184)), 1), new Point(gimbalCenter.X, gimbalCenter.Y - 70), new Point(gimbalCenter.X, gimbalCenter.Y + 70));

        var stickPos = new Point(gimbalCenter.X + _state.LeftStickX * 58, gimbalCenter.Y - _state.LeftStickY * 58);
        dc.DrawLine(new Pen(new SolidColorBrush(accent), 2.5), gimbalCenter, stickPos);
        DrawGlowCircle(dc, stickPos, 13, _state.HasAnyActivity, accent, Color.Parse("#1E293B"));

        // Fire / Button Bank on right
        DrawFaceButton(dc, new Point(268, 46), 13, _state.ButtonA, Color.Parse("#EF4444"), "FIRE");
        DrawFaceButton(dc, new Point(256, 86), 10, _state.ButtonB, accent, "2");
        DrawFaceButton(dc, new Point(284, 86), 10, _state.ButtonX, accent, "3");
        DrawFaceButton(dc, new Point(256, 116), 10, _state.ButtonY, accent, "4");
        DrawFaceButton(dc, new Point(284, 116), 10, _state.LeftBumper, accent, "5");
        DrawPlayerOrderBar(dc, new Point(270, 158), _playerOrder, accent);
    }

    private void RenderArcadeStick(DrawingContext dc, Color accent)
    {
        // Fightstick Deck
        var deck = new Rect(18, 26, 284, 152);
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#161B24")),
            new Pen(new SolidColorBrush(_state.HasAnyActivity ? accent : Color.Parse("#475569")), 2),
            new RoundedRect(deck, 14));

        // 8-Way Ball-Top Stick
        var gateCenter = new Point(82, 102);
        dc.DrawEllipse(new SolidColorBrush(Color.Parse("#0B0F17")), new Pen(new SolidColorBrush(Color.Parse("#334155")), 2), gateCenter, 36, 36);
        double sx = _state.LeftStickX + (_state.DPadRight ? 1 : 0) - (_state.DPadLeft ? 1 : 0);
        double sy = _state.LeftStickY + (_state.DPadUp ? 1 : 0) - (_state.DPadDown ? 1 : 0);
        sx = Math.Clamp(sx, -1, 1);
        sy = Math.Clamp(sy, -1, 1);
        var ballPos = new Point(gateCenter.X + sx * 22, gateCenter.Y - sy * 22);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#94A3B8")), 5, lineCap: PenLineCap.Round), gateCenter, ballPos);
        DrawGlowCircle(dc, ballPos, 16, Math.Abs(sx) > 0.1 || Math.Abs(sy) > 0.1, Color.Parse("#EF4444"), Color.Parse("#B91C1C"));

        // 8 Vewlix Arcade Pushbuttons
        DrawFaceButton(dc, new Point(156, 84), 13, _state.ButtonX, Color.Parse("#3B82F6"), "LP");
        DrawFaceButton(dc, new Point(190, 74), 13, _state.ButtonY, Color.Parse("#F59E0B"), "MP");
        DrawFaceButton(dc, new Point(224, 74), 13, _state.RightBumper, Color.Parse("#EF4444"), "HP");
        DrawFaceButton(dc, new Point(258, 80), 13, _state.LeftBumper, Color.Parse("#A855F7"), "L1");

        DrawFaceButton(dc, new Point(156, 120), 13, _state.ButtonA, Color.Parse("#22C55E"), "LK");
        DrawFaceButton(dc, new Point(190, 110), 13, _state.ButtonB, Color.Parse("#06B6D4"), "MK");
        DrawFaceButton(dc, new Point(224, 110), 13, _state.RightTrigger > 0.25, Color.Parse("#F97316"), "HK");
        DrawFaceButton(dc, new Point(258, 116), 13, _state.LeftTrigger > 0.25, Color.Parse("#EC4899"), "L2");

        DrawPlayerOrderBar(dc, new Point(82, 156), _playerOrder, accent);
    }

    private static void DrawTriggerBar(DrawingContext dc, Rect rect, double value, string label, Color accent)
    {
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#111827")),
            new Pen(new SolidColorBrush(value > 0.08 ? accent : Color.Parse("#475569")), 1.2),
            new RoundedRect(rect, 4));

        if (value > 0.02)
        {
            double fillW = Math.Max(4, (rect.Width - 2) * Math.Clamp(value, 0, 1));
            dc.DrawRectangle(
                new SolidColorBrush(accent),
                null,
                new RoundedRect(new Rect(rect.X + 1, rect.Y + 1, fillW, rect.Height - 2), 3));
        }

        DrawCenteredLabel(dc, label, rect.Center, 8.5, FontWeight.SemiBold, value > 0.4 ? Color.Parse("#0B1120") : Color.Parse("#CBD5E1"));
    }

    private static void DrawBumper(DrawingContext dc, Rect rect, bool pressed, string label, Color accent)
    {
        if (pressed)
        {
            dc.DrawRectangle(
                new SolidColorBrush(Color.FromArgb(75, accent.R, accent.G, accent.B)),
                null,
                new RoundedRect(rect.Inflate(3), 7));
        }

        dc.DrawRectangle(
            new SolidColorBrush(pressed ? accent : Color.Parse("#1F2937")),
            new Pen(new SolidColorBrush(pressed ? Colors.White : Color.Parse("#4B5563")), 1.2),
            new RoundedRect(rect, 5));
        DrawCenteredLabel(dc, label, rect.Center, 8.5, FontWeight.Bold, pressed ? Color.Parse("#0B1120") : Color.Parse("#94A3B8"));
    }

    private static void DrawAnalogStick(
        DrawingContext dc,
        Point center,
        double radius,
        double x,
        double y,
        bool pressed,
        Color accent,
        string label)
    {
        bool moved = Math.Abs(x) > 0.08 || Math.Abs(y) > 0.08;

        // Outer gate well
        dc.DrawEllipse(
            new SolidColorBrush(Color.Parse("#0D1117")),
            new Pen(new SolidColorBrush(pressed || moved ? accent : Color.Parse("#374151")), pressed ? 2.2 : 1.4),
            center, radius, radius);

        // Subtle crosshair inside gate
        var guidePen = new Pen(new SolidColorBrush(Color.FromArgb(45, 148, 163, 184)), 0.8);
        dc.DrawLine(guidePen, new Point(center.X - radius + 4, center.Y), new Point(center.X + radius - 4, center.Y));
        dc.DrawLine(guidePen, new Point(center.X, center.Y - radius + 4), new Point(center.X, center.Y + radius - 4));

        // Deflected stick cap
        double maxOffset = radius * 0.56;
        var capPos = new Point(center.X + x * maxOffset, center.Y - y * maxOffset);

        if (moved)
        {
            dc.DrawLine(new Pen(new SolidColorBrush(accent), 2.0), center, capPos);
        }

        if (pressed || moved)
        {
            dc.DrawEllipse(
                new SolidColorBrush(Color.FromArgb(65, accent.R, accent.G, accent.B)),
                null,
                capPos, radius * 0.68, radius * 0.68);
        }

        dc.DrawEllipse(
            new SolidColorBrush(pressed ? accent : Color.Parse("#2D3748")),
            new Pen(new SolidColorBrush(moved || pressed ? Colors.White : Color.Parse("#64748B")), 1.4),
            capPos, radius * 0.52, radius * 0.52);

        DrawCenteredLabel(dc, label, capPos, 7.5, FontWeight.Bold, pressed ? Color.Parse("#0B1120") : Color.Parse("#E2E8F0"));
    }

    private static void DrawDPad(
        DrawingContext dc,
        Point center,
        double arm,
        bool up,
        bool down,
        bool left,
        bool right,
        Color accent)
    {
        double w = arm * 0.62;
        var offFill = new SolidColorBrush(Color.Parse("#111827"));
        var onFill = new SolidColorBrush(accent);
        var border = new Pen(new SolidColorBrush(Color.Parse("#4B5563")), 1.0);

        // Base center
        dc.DrawRectangle(offFill, null, new Rect(center.X - w * 0.5, center.Y - w * 0.5, w, w));

        // Up, Down, Left, Right arms
        DrawDPadArm(dc, new Rect(center.X - w * 0.5, center.Y - arm, w, arm - w * 0.35), up, onFill, offFill, border, accent);
        DrawDPadArm(dc, new Rect(center.X - w * 0.5, center.Y + w * 0.35, w, arm - w * 0.35), down, onFill, offFill, border, accent);
        DrawDPadArm(dc, new Rect(center.X - arm, center.Y - w * 0.5, arm - w * 0.35, w), left, onFill, offFill, border, accent);
        DrawDPadArm(dc, new Rect(center.X + w * 0.35, center.Y - w * 0.5, arm - w * 0.35, w), right, onFill, offFill, border, accent);
    }

    private static void DrawDPadArm(DrawingContext dc, Rect r, bool active, IBrush onFill, IBrush offFill, Pen border, Color accent)
    {
        if (active)
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(80, accent.R, accent.G, accent.B)), null, new RoundedRect(r.Inflate(2.5), 4));
        }

        dc.DrawRectangle(active ? onFill : offFill, active ? new Pen(Brushes.White, 1.1) : border, new RoundedRect(r, 2.5));
    }

    private static void DrawFaceButton(DrawingContext dc, Point center, double r, bool pressed, Color color, string label)
    {
        DrawGlowCircle(dc, center, r, pressed, color, Color.Parse("#111827"));
        DrawCenteredLabel(dc, label, center, label.Length > 2 ? 7 : 9, FontWeight.Bold,
            pressed ? Color.Parse("#0B1120") : color);
    }

    private enum PsSymbol { Cross, Circle, Square, Triangle }

    private static void DrawPsFaceButton(DrawingContext dc, Point center, double r, bool pressed, Color color, PsSymbol symbol)
    {
        DrawGlowCircle(dc, center, r, pressed, color, Color.Parse("#111827"));
        var pen = new Pen(new SolidColorBrush(pressed ? Color.Parse("#0B1120") : color), 1.7, lineCap: PenLineCap.Round);
        double s = r * 0.44;
        switch (symbol)
        {
            case PsSymbol.Cross:
                dc.DrawLine(pen, new Point(center.X - s, center.Y - s), new Point(center.X + s, center.Y + s));
                dc.DrawLine(pen, new Point(center.X + s, center.Y - s), new Point(center.X - s, center.Y + s));
                break;
            case PsSymbol.Circle:
                dc.DrawEllipse(null, pen, center, s, s);
                break;
            case PsSymbol.Square:
                dc.DrawRectangle(null, pen, new Rect(center.X - s, center.Y - s, s * 2, s * 2));
                break;
            case PsSymbol.Triangle:
                var tri = new StreamGeometry();
                using (var ctx = tri.Open())
                {
                    ctx.BeginFigure(new Point(center.X, center.Y - s), false);
                    ctx.LineTo(new Point(center.X + s, center.Y + s * 0.85));
                    ctx.LineTo(new Point(center.X - s, center.Y + s * 0.85));
                    ctx.EndFigure(true);
                }
                dc.DrawGeometry(null, pen, tri);
                break;
        }
    }

    private static void DrawGlowCircle(DrawingContext dc, Point center, double r, bool lit, Color glowColor, Color baseFill)
    {
        if (lit)
        {
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(95, glowColor.R, glowColor.G, glowColor.B)), null, center, r + 4.5, r + 4.5);
            dc.DrawEllipse(new SolidColorBrush(glowColor), new Pen(Brushes.White, 1.4), center, r, r);
        }
        else
        {
            dc.DrawEllipse(new SolidColorBrush(baseFill), new Pen(new SolidColorBrush(Color.FromArgb(140, glowColor.R, glowColor.G, glowColor.B)), 1.2), center, r, r);
        }
    }

    private static void DrawSmallPillButton(DrawingContext dc, Point center, bool pressed, Color accent)
    {
        var rect = new Rect(center.X - 7, center.Y - 4, 14, 8);
        if (pressed)
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(90, accent.R, accent.G, accent.B)), null, new RoundedRect(rect.Inflate(3), 6));
        }

        dc.DrawRectangle(
            new SolidColorBrush(pressed ? accent : Color.Parse("#1F2937")),
            new Pen(new SolidColorBrush(pressed ? Colors.White : Color.Parse("#64748B")), 1.1),
            new RoundedRect(rect, 4));
    }

    private static void DrawPlayerOrderBar(DrawingContext dc, Point center, int playerOrder, Color accent)
    {
        string text = playerOrder > 0 ? $"P{playerOrder}" : "--";
        var pill = new Rect(center.X - 16, center.Y - 8, 32, 16);
        dc.DrawRectangle(
            new SolidColorBrush(Color.FromArgb(45, accent.R, accent.G, accent.B)),
            new Pen(new SolidColorBrush(accent), 1.2),
            new RoundedRect(pill, 8));
        DrawCenteredLabel(dc, text, center, 9.5, FontWeight.Bold, accent);
    }

    private static void DrawVerticalMeter(DrawingContext dc, Rect rect, double value, Color color, string label)
    {
        dc.DrawRectangle(
            new SolidColorBrush(Color.Parse("#0F172A")),
            new Pen(new SolidColorBrush(Color.Parse("#334155")), 1.3),
            new RoundedRect(rect, 6));

        double clamped = Math.Clamp(value, 0, 1);
        double fillH = (rect.Height - 4) * clamped;
        if (fillH > 2)
        {
            dc.DrawRectangle(
                new SolidColorBrush(color),
                null,
                new RoundedRect(new Rect(rect.X + 2, rect.Bottom - 2 - fillH, rect.Width - 4, fillH), 4));
        }

        DrawCenteredLabel(dc, label, new Point(rect.Center.X, rect.Bottom - 11), 8.5, FontWeight.Bold, Colors.White);
    }

    private static void DrawCenteredLabel(DrawingContext dc, string text, Point center, double fontSize, FontWeight weight, Color color)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface("Inter", FontStyle.Normal, weight),
            fontSize,
            new SolidColorBrush(color));
        dc.DrawText(ft, new Point(center.X - ft.Width * 0.5, center.Y - ft.Height * 0.5));
    }
}

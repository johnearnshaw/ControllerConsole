using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ControllerConsole;

/// <summary>
/// Persists and restores Avalonia window size, position, and maximized state across sessions,
/// validating against currently available monitors so windows always open in the same form factor
/// unless the previous screen space is no longer available.
/// </summary>
public sealed class WindowPlacementTracker
{
    private readonly Window _window;
    private readonly Func<WindowPlacementState?> _getter;
    private readonly Action<WindowPlacementState> _setter;
    private readonly Action _saveSettings;
    private readonly Func<double?>? _extraRatioGetter;
    private readonly Action<double>? _extraRatioSetter;
    private readonly DispatcherTimer _saveDebounceTimer;

    private PixelPoint? _lastNormalPosition;
    private double _lastNormalWidth;
    private double _lastNormalHeight;
    private bool _isRestoring;
    private bool _hasRestored;
    private bool _pendingMaximize;

    public WindowPlacementTracker(
        Window window,
        Func<WindowPlacementState?> getter,
        Action<WindowPlacementState> setter,
        Action saveSettings,
        Func<double?>? extraRatioGetter = null,
        Action<double>? extraRatioSetter = null)
    {
        _window = window;
        _getter = getter;
        _setter = setter;
        _saveSettings = saveSettings;
        _extraRatioGetter = extraRatioGetter;
        _extraRatioSetter = extraRatioSetter;

        _lastNormalWidth = window.Width;
        _lastNormalHeight = window.Height;

        _saveDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            SaveNow();
        };

        _window.Opened += OnWindowOpened;
        _window.PositionChanged += (_, _) => OnGeometryChanged();
        _window.SizeChanged += (_, _) => OnGeometryChanged();
        _window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty)
            {
                OnGeometryChanged();
            }
        };
        _window.Closing += (_, _) => FlushSave();
        _window.Closed += (_, _) => FlushSave();
    }

    /// <summary>
    /// Applies saved placement prior to showing the window. Safe to call before Show().
    /// </summary>
    public void ApplySavedPlacement()
    {
        var saved = _getter();
        if (saved is null || saved.Width is null || saved.Height is null)
        {
            return;
        }

        _isRestoring = true;
        try
        {
            double minW = _window.MinWidth > 0 ? _window.MinWidth : 400;
            double minH = _window.MinHeight > 0 ? _window.MinHeight : 300;
            double targetW = Math.Max(minW, saved.Width.Value);
            double targetH = Math.Max(minH, saved.Height.Value);

            var screens = _window.Screens?.All;
            if (screens is not null && screens.Count > 0)
            {
                if (TryValidatePlacement(screens, saved.X, saved.Y, targetW, targetH, minW, minH,
                        out var validatedPos, out var validatedW, out var validatedH))
                {
                    _window.WindowStartupLocation = WindowStartupLocation.Manual;
                    _window.Width = validatedW;
                    _window.Height = validatedH;
                    _window.Position = validatedPos;

                    _lastNormalPosition = validatedPos;
                    _lastNormalWidth = validatedW;
                    _lastNormalHeight = validatedH;
                }
                else
                {
                    // Previous monitor or screen space is unavailable - clamp size to primary screen and center.
                    var primary = _window.Screens?.Primary ?? screens[0];
                    ClampToScreen(primary, targetW, targetH, minW, minH, out double clampedW, out double clampedH);
                    _window.Width = clampedW;
                    _window.Height = clampedH;
                    _window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

                    _lastNormalWidth = clampedW;
                    _lastNormalHeight = clampedH;
                }
            }
            else
            {
                // Screens not yet queried; apply saved size now and validate position on Opened.
                _window.Width = targetW;
                _window.Height = targetH;
                if (saved.X.HasValue && saved.Y.HasValue)
                {
                    _window.WindowStartupLocation = WindowStartupLocation.Manual;
                    _window.Position = new PixelPoint(saved.X.Value, saved.Y.Value);
                    _lastNormalPosition = _window.Position;
                }
                _lastNormalWidth = targetW;
                _lastNormalHeight = targetH;
            }

            if (saved.TopPaneRatio is double ratio && ratio is > 0.15 and < 0.85)
            {
                _extraRatioSetter?.Invoke(ratio);
            }

            _pendingMaximize = saved.IsMaximized;
            _hasRestored = true;
        }
        finally
        {
            _isRestoring = false;
        }
    }

    /// <summary>
    /// Re-validates the current window position when re-showing from the system tray in case monitors changed.
    /// </summary>
    public void EnsureVisibleOnAvailableScreen()
    {
        var screens = _window.Screens?.All;
        if (screens is null || screens.Count == 0 || _window.WindowState == WindowState.Minimized)
        {
            return;
        }

        double minW = _window.MinWidth > 0 ? _window.MinWidth : 400;
        double minH = _window.MinHeight > 0 ? _window.MinHeight : 300;
        double curW = _window.Bounds.Width > 0 ? _window.Bounds.Width : _window.Width;
        double curH = _window.Bounds.Height > 0 ? _window.Bounds.Height : _window.Height;

        if (_window.WindowState == WindowState.Normal)
        {
            if (TryValidatePlacement(screens, _window.Position.X, _window.Position.Y, curW, curH, minW, minH,
                    out var validPos, out var validW, out var validH))
            {
                if (Math.Abs(validW - curW) > 1 || Math.Abs(validH - curH) > 1)
                {
                    _window.Width = validW;
                    _window.Height = validH;
                }
                if (validPos != _window.Position)
                {
                    _window.Position = validPos;
                }
            }
            else
            {
                var primary = _window.Screens?.Primary ?? screens[0];
                ClampToScreen(primary, curW, curH, minW, minH, out double clampedW, out double clampedH);
                _window.Width = clampedW;
                _window.Height = clampedH;
                _window.Position = CenterInWorkingArea(primary, clampedW, clampedH);
            }
        }
    }

    public void NotifyCustomLayoutChanged()
    {
        if (_isRestoring || !_window.IsVisible)
        {
            return;
        }

        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
    }

    public void FlushSave()
    {
        _saveDebounceTimer.Stop();
        SaveNow();
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (!_hasRestored)
        {
            ApplySavedPlacement();
        }
        else
        {
            EnsureVisibleOnAvailableScreen();
        }

        if (_pendingMaximize)
        {
            _pendingMaximize = false;
            _isRestoring = true;
            try
            {
                _window.WindowState = WindowState.Maximized;
            }
            finally
            {
                _isRestoring = false;
            }
        }
        else if (_window.WindowState == WindowState.Normal)
        {
            CaptureNormalBounds();
        }
    }

    private void OnGeometryChanged()
    {
        if (_isRestoring || !_window.IsVisible)
        {
            return;
        }

        if (_window.WindowState == WindowState.Normal)
        {
            CaptureNormalBounds();
        }

        if (_window.WindowState != WindowState.Minimized)
        {
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }
    }

    private void CaptureNormalBounds()
    {
        double w = _window.ClientSize.Width > 0 ? _window.ClientSize.Width : _window.Width;
        double h = _window.ClientSize.Height > 0 ? _window.ClientSize.Height : _window.Height;
        if (!double.IsNaN(w) && w >= (_window.MinWidth > 0 ? _window.MinWidth : 200))
        {
            _lastNormalWidth = Math.Round(w);
        }
        if (!double.IsNaN(h) && h >= (_window.MinHeight > 0 ? _window.MinHeight : 200))
        {
            _lastNormalHeight = Math.Round(h);
        }

        _lastNormalPosition = _window.Position;
    }

    private void SaveNow()
    {
        if (_isRestoring)
        {
            return;
        }

        // Only save if the window has actually been shown at least once
        if (!_hasRestored && !_window.IsVisible && _lastNormalPosition is null)
        {
            return;
        }

        if (_window.WindowState == WindowState.Normal && _window.IsVisible)
        {
            CaptureNormalBounds();
        }

        if (_lastNormalWidth <= 0 || _lastNormalHeight <= 0)
        {
            return;
        }

        var existing = _getter();
        var next = new WindowPlacementState
        {
            X = _lastNormalPosition?.X ?? existing?.X,
            Y = _lastNormalPosition?.Y ?? existing?.Y,
            Width = _lastNormalWidth,
            Height = _lastNormalHeight,
            IsMaximized = _window.WindowState == WindowState.Maximized,
            TopPaneRatio = _extraRatioGetter?.Invoke() ?? existing?.TopPaneRatio
        };

        _setter(next);
        _saveSettings();
    }

    private static bool TryValidatePlacement(
        IReadOnlyList<Screen> screens,
        int? savedX,
        int? savedY,
        double targetW,
        double targetH,
        double minW,
        double minH,
        out PixelPoint validatedPos,
        out double validatedW,
        out double validatedH)
    {
        validatedPos = default;
        validatedW = targetW;
        validatedH = targetH;

        if (!savedX.HasValue || !savedY.HasValue)
        {
            return false;
        }

        // Find the screen with the largest intersection area with the saved rectangle.
        Screen? bestScreen = null;
        long bestOverlap = 0;

        foreach (var screen in screens)
        {
            double scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
            int physW = Math.Max(1, (int)Math.Round(targetW * scale));
            int physH = Math.Max(1, (int)Math.Round(targetH * scale));
            var candidate = new PixelRect(savedX.Value, savedY.Value, physW, physH);

            var work = screen.WorkingArea;
            int left = Math.Max(candidate.X, work.X);
            int top = Math.Max(candidate.Y, work.Y);
            int right = Math.Min(candidate.Right, work.Right);
            int bottom = Math.Min(candidate.Bottom, work.Bottom);

            if (right > left && bottom > top)
            {
                long area = (long)(right - left) * (bottom - top);
                if (area > bestOverlap)
                {
                    bestOverlap = area;
                    bestScreen = screen;
                }
            }
        }

        if (bestScreen is null)
        {
            return false;
        }

        // Verify a meaningful portion of the window (at least 120x60 physical px) actually lands on an active screen.
        if (bestOverlap < 120L * 60L)
        {
            return false;
        }

        ClampToScreen(bestScreen, targetW, targetH, minW, minH, out validatedW, out validatedH);

        double s = bestScreen.Scaling > 0 ? bestScreen.Scaling : 1.0;
        int clampedPhysW = (int)Math.Round(validatedW * s);
        int clampedPhysH = (int)Math.Round(validatedH * s);
        var wa = bestScreen.WorkingArea;

        // Keep exact saved X/Y when it fits in WorkingArea; gently nudge into WorkingArea if edge/titlebar would be off-screen.
        int maxX = Math.Max(wa.X, wa.Right - clampedPhysW);
        int maxY = Math.Max(wa.Y, wa.Bottom - clampedPhysH);
        int finalX = Math.Clamp(savedX.Value, wa.X, maxX);
        int finalY = Math.Clamp(savedY.Value, wa.Y, maxY);

        validatedPos = new PixelPoint(finalX, finalY);
        return true;
    }

    private static void ClampToScreen(
        Screen screen,
        double targetW,
        double targetH,
        double minW,
        double minH,
        out double clampedW,
        out double clampedH)
    {
        double scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        double maxDipW = Math.Max(minW, Math.Floor(screen.WorkingArea.Width / scale));
        double maxDipH = Math.Max(minH, Math.Floor(screen.WorkingArea.Height / scale));

        clampedW = Math.Clamp(targetW, minW, maxDipW);
        clampedH = Math.Clamp(targetH, minH, maxDipH);
    }

    private static PixelPoint CenterInWorkingArea(Screen screen, double dipW, double dipH)
    {
        double scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        int physW = (int)Math.Round(dipW * scale);
        int physH = (int)Math.Round(dipH * scale);
        var wa = screen.WorkingArea;
        int x = wa.X + Math.Max(0, (wa.Width - physW) / 2);
        int y = wa.Y + Math.Max(0, (wa.Height - physH) / 2);
        return new PixelPoint(x, y);
    }
}

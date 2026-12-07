using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using System.Linq;

namespace ControllerConsole.Controls;

/// <summary>
/// Automatically attaches a hover ToolTip showing the full text of any TextBlock
/// across the application whenever its rendered text is truncated (with ellipsis or clipping),
/// while preserving any explicitly authored custom ToolTips.
/// </summary>
public static class TruncatedTextTooltipHelper
{
    private static readonly AttachedProperty<bool> IsAutoTooltipProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, bool>("IsAutoTooltip", typeof(TruncatedTextTooltipHelper));

    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        InputElement.PointerEnteredEvent.AddClassHandler<TextBlock>(OnTextBlockPointerEntered);
    }

    private static void OnTextBlockPointerEntered(TextBlock textBlock, PointerEventArgs e)
    {
        bool isAuto = textBlock.GetValue(IsAutoTooltipProperty);
        object? existingTip = ToolTip.GetTip(textBlock);

        // Preserve explicitly authored tooltips on this TextBlock or an enclosing Button/CheckBox/Border.
        if (existingTip is not null && !isAuto)
        {
            return;
        }

        if (!isAuto && HasCustomAncestorTooltip(textBlock))
        {
            return;
        }

        string? fullText = textBlock.Text;
        if (!string.IsNullOrWhiteSpace(fullText) && IsTextTruncated(textBlock))
        {
            ToolTip.SetTip(textBlock, fullText);
            textBlock.SetValue(IsAutoTooltipProperty, true);
        }
        else if (isAuto)
        {
            ToolTip.SetTip(textBlock, null);
            textBlock.SetValue(IsAutoTooltipProperty, false);
        }
    }

    private static bool IsTextTruncated(TextBlock tb)
    {
        var layout = tb.TextLayout;
        if (layout is null)
        {
            return false;
        }

        // Native Avalonia check: set whenever TextTrimming (CharacterEllipsis / WordEllipsis) collapsed text.
        if (layout.TextLines.Any(line => line.HasCollapsed))
        {
            return true;
        }

        // Secondary check for single-line clipped text that overflowed its layout box.
        if (tb.TextWrapping == TextWrapping.NoWrap &&
            tb.Bounds.Width > 0 &&
            layout.Width > tb.Bounds.Width + 1.0)
        {
            return true;
        }

        return false;
    }

    private static bool HasCustomAncestorTooltip(TextBlock textBlock)
    {
        Visual? current = textBlock.GetVisualParent();
        int depth = 0;
        while (current is not null && depth < 4)
        {
            if (current is Control ctrl && ToolTip.GetTip(ctrl) is not null)
            {
                return true;
            }

            if (current is Button or ToggleSwitch or CheckBox)
            {
                break;
            }

            current = current.GetVisualParent();
            depth++;
        }

        return false;
    }
}

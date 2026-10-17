using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// The status bar: a busy indicator pinned to the far left while scanning, item-count/selection text filling the
/// space next to it (shifting left to take over the indicator's space while it's hidden), Include Subfolders and
/// the thumbnail-size slider pinned to the right. Plain frames + autoresizing masks, like the rest of the window -
/// this bar's own height never changes, only its width, so springs-and-struts is enough here (unlike the scroll
/// views, which needed explicit Auto Layout - see MainWindowController.Scrollable).
/// </summary>
internal sealed class StatusBarController
{
    private const double Margin = 12, Gap = 8, ProgressWidth = 110, TextHeight = 17, TextY = 9;

    public NSView View { get; }

    private readonly NSTextField _statusText;
    private readonly NSProgressIndicator _progress;
    private readonly NSButton _subfoldersCheck;
    private readonly NSSlider _sizeSlider;
    private readonly double _textRightEdge;
    private Action<bool>? _onSubfoldersToggled;
    private Action<double>? _onSizeChanged;

    public StatusBarController(CGRect barFrame, AppSettings settings)
    {
        const double sliderWidth = 120, sizeLabelWidth = 34, checkboxWidth = 100;

        double sliderX = barFrame.Width - Margin - sliderWidth;
        double sizeLabelX = sliderX - Gap - sizeLabelWidth;
        double checkboxX = sizeLabelX - 16 - checkboxWidth;
        _textRightEdge = checkboxX - 16;

        _progress = new NSProgressIndicator(new CGRect(Margin, 12, ProgressWidth, 12))
        {
            Style = NSProgressIndicatorStyle.Bar,
            Indeterminate = true,
            UsesThreadedAnimation = true,
            Hidden = true,
        };

        _statusText = new NSTextField
        {
            Bordered = false,
            Editable = false,
            DrawsBackground = false,
            LineBreakMode = NSLineBreakMode.TruncatingTail,
            AutoresizingMask = NSViewResizingMask.WidthSizable,
        };
        PositionStatusText(busy: false);

        _subfoldersCheck = new NSButton(new CGRect(checkboxX, 8, checkboxWidth, 18))
        {
            Title = "Subfolders",
            AutoresizingMask = NSViewResizingMask.MinXMargin,
        };
        _subfoldersCheck.SetButtonType(NSButtonType.Switch);
        _subfoldersCheck.State = settings.IncludeSubfolders ? NSCellStateValue.On : NSCellStateValue.Off;
        _subfoldersCheck.Activated += (_, _) => _onSubfoldersToggled?.Invoke(_subfoldersCheck.State == NSCellStateValue.On);

        var sizeLabel = new NSTextField(new CGRect(sizeLabelX, TextY, sizeLabelWidth, TextHeight))
        {
            StringValue = "Size",
            Bordered = false,
            Editable = false,
            DrawsBackground = false,
            AutoresizingMask = NSViewResizingMask.MinXMargin,
        };

        _sizeSlider = new NSSlider(new CGRect(sliderX, 8, sliderWidth, 20))
        {
            MinValue = AppSettings.MinThumbCellWidth,
            MaxValue = AppSettings.MaxThumbCellWidth,
            DoubleValue = settings.ThumbCellWidth,
            AutoresizingMask = NSViewResizingMask.MinXMargin,
        };
        _sizeSlider.Activated += (_, _) => _onSizeChanged?.Invoke(_sizeSlider.DoubleValue);

        View = new NSView(barFrame);
        View.AddSubview(_progress);
        View.AddSubview(_statusText);
        View.AddSubview(_subfoldersCheck);
        View.AddSubview(sizeLabel);
        View.AddSubview(_sizeSlider);
    }

    public void OnSubfoldersToggled(Action<bool> callback) => _onSubfoldersToggled = callback;
    public void OnSizeChanged(Action<double> callback) => _onSizeChanged = callback;

    public void SetStatusText(string text) => _statusText.StringValue = text;

    /// <summary>SubfolderScope can switch the setting off on its own (leaving the tree it was turned on in) -
    /// the checkbox needs to follow without re-entering OnSubfoldersToggled's callback.</summary>
    public void SetSubfoldersChecked(bool on) => _subfoldersCheck.State = on ? NSCellStateValue.On : NSCellStateValue.Off;

    public void BeginBusy(string message)
    {
        _statusText.StringValue = message;
        _progress.Indeterminate = true;
        _progress.StartAnimation(null);
        _progress.Hidden = false;
        PositionStatusText(busy: true);
    }

    // Scanning/sorting only ever know "how many found/handled so far", never a real total ahead of time, so
    // there's no genuine fraction to show - this just updates the message, leaving the indeterminate
    // animation running rather than (incorrectly) flipping to a determinate bar sitting at 100%.
    public void SetBusyMessage(string message) => _statusText.StringValue = message;

    public void EndBusy()
    {
        _progress.StopAnimation(null);
        _progress.Hidden = true;
        PositionStatusText(busy: false);
    }

    // The busy indicator takes no space while hidden - the status text shifts left to fill that gap, matching
    // Windows' busy item collapsing out of the status bar entirely rather than leaving a blank gap.
    private void PositionStatusText(bool busy)
    {
        double x = busy ? Margin + ProgressWidth + Gap : Margin;
        _statusText.Frame = new CGRect(x, TextY, Math.Max(0, _textRightEdge - x), TextHeight);
    }
}

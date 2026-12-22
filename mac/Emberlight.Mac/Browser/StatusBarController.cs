using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// The status bar: a busy indicator pinned to the far left while scanning, item-count/selection text filling the
/// space next to it (shifting left to take over the indicator's space while it's hidden), and - right-aligned, in
/// this order, matching Windows' MainWindow.xaml status bar exactly - the Slideshow button, Include Subfolders,
/// Archives, Random and the thumbnail-size slider. Plain frames + autoresizing masks, like the rest of the window - this
/// bar's own height never changes, only its width, so springs-and-struts is enough here (unlike the scroll views,
/// which needed explicit Auto Layout - see MainWindowController.Scrollable).
/// </summary>
internal sealed class StatusBarController
{
    private const double Margin = 12, Gap = 8, ProgressWidth = 110, TextHeight = 17, TextY = 9;

    public NSView View { get; }

    private readonly NSTextField _statusText;
    private readonly NSProgressIndicator _progress;
    private readonly NSButton _slideshowButton;
    private readonly NSButton _subfoldersCheck;
    private readonly NSButton _archivesCheck;
    private readonly NSButton _randomCheck;
    private readonly NSSlider _sizeSlider;
    private readonly double _textRightEdge;
    private Action? _onSlideshowClicked;
    private Action<bool>? _onSubfoldersToggled;
    private Action<bool>? _onArchivesToggled;
    private Action<bool>? _onRandomToggled;
    private Action<double>? _onSizeChanged;

    public StatusBarController(CGRect barFrame, AppSettings settings)
    {
        const double sliderWidth = 120, sizeLabelWidth = 34, checkboxWidth = 92, slideshowWidth = 94, groupGap = 10;

        double sliderX = barFrame.Width - Margin - sliderWidth;
        double sizeLabelX = sliderX - Gap - sizeLabelWidth;
        double randomX = sizeLabelX - groupGap - checkboxWidth;
        double archivesX = randomX - groupGap - checkboxWidth;
        double subfoldersX = archivesX - groupGap - checkboxWidth;
        double slideshowX = subfoldersX - groupGap - slideshowWidth;
        _textRightEdge = slideshowX - groupGap;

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

        // Disabled while the grid is empty, like Windows' SlideshowButton - MainWindowController enables it
        // alongside UpdateStatus, which already runs whenever the item count could have changed.
        _slideshowButton = new NSButton(new CGRect(slideshowX, 7, slideshowWidth, 20))
        {
            Title = "Slideshow",
            Enabled = false,
            AutoresizingMask = NSViewResizingMask.MinXMargin,
        };
        _slideshowButton.Activated += (_, _) => _onSlideshowClicked?.Invoke();

        _subfoldersCheck = new NSButton(new CGRect(subfoldersX, 8, checkboxWidth, 18))
        {
            Title = "Subfolders",
            AutoresizingMask = NSViewResizingMask.MinXMargin,
        };
        _subfoldersCheck.SetButtonType(NSButtonType.Switch);
        _subfoldersCheck.State = settings.IncludeSubfolders ? NSCellStateValue.On : NSCellStateValue.Off;
        _subfoldersCheck.Activated += (_, _) => _onSubfoldersToggled?.Invoke(_subfoldersCheck.State == NSCellStateValue.On);

        _archivesCheck = new NSButton(new CGRect(archivesX, 8, checkboxWidth, 18))
        {
            Title = "Archives",
            ToolTip = "Show the pictures in zip, 7z, rar and tar files, as if they were folders",
            AutoresizingMask = NSViewResizingMask.MinXMargin,
        };
        _archivesCheck.SetButtonType(NSButtonType.Switch);
        _archivesCheck.State = settings.Archives ? NSCellStateValue.On : NSCellStateValue.Off;
        _archivesCheck.Activated += (_, _) => _onArchivesToggled?.Invoke(_archivesCheck.State == NSCellStateValue.On);

        // The same setting as Slideshow > Random Order once that menu exists; for now just AppSettings.SlideshowRandom.
        _randomCheck = new NSButton(new CGRect(randomX, 8, checkboxWidth, 18))
        {
            Title = "Random",
            AutoresizingMask = NSViewResizingMask.MinXMargin,
        };
        _randomCheck.SetButtonType(NSButtonType.Switch);
        _randomCheck.State = settings.SlideshowRandom ? NSCellStateValue.On : NSCellStateValue.Off;
        _randomCheck.Activated += (_, _) => _onRandomToggled?.Invoke(_randomCheck.State == NSCellStateValue.On);

        // 1px lower than TextY (used elsewhere for the status text): "Size" sat visibly higher than the
        // checkboxes' own labels ("Subfolders", "Random"), which don't use this text field at all.
        var sizeLabel = new NSTextField(new CGRect(sizeLabelX, TextY - 1, sizeLabelWidth, TextHeight))
        {
            StringValue = "Size",
            Bordered = false,
            Editable = false,
            DrawsBackground = false,
            AutoresizingMask = NSViewResizingMask.MinXMargin,
        };

        // Taller than it looks (28, not 20) so the circular knob has room to render without clipping at the
        // top, and nudged 3px below the checkboxes/label's own centre (18) - the knob's visual centre still
        // sits a little high within that taller frame even with the clipping fixed.
        _sizeSlider = new NSSlider(new CGRect(sliderX, 1, sliderWidth, 28))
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
        View.AddSubview(_slideshowButton);
        View.AddSubview(_subfoldersCheck);
        View.AddSubview(_archivesCheck);
        View.AddSubview(_randomCheck);
        View.AddSubview(sizeLabel);
        View.AddSubview(_sizeSlider);
    }

    public void OnSlideshowClicked(Action callback) => _onSlideshowClicked = callback;
    public void OnSubfoldersToggled(Action<bool> callback) => _onSubfoldersToggled = callback;
    public void OnArchivesToggled(Action<bool> callback) => _onArchivesToggled = callback;
    public void OnRandomToggled(Action<bool> callback) => _onRandomToggled = callback;
    public void OnSizeChanged(Action<double> callback) => _onSizeChanged = callback;

    public void SetStatusText(string text) => _statusText.StringValue = text;

    /// <summary>Adds a note after the current text (what a scan had to leave out of archives).</summary>
    public void AppendStatusText(string note) => _statusText.StringValue += "  ·  " + note;

    public void SetSlideshowEnabled(bool enabled) => _slideshowButton.Enabled = enabled;

    /// <summary>SubfolderScope can switch the setting off on its own (leaving the tree it was turned on in) -
    /// the checkbox needs to follow without re-entering OnSubfoldersToggled's callback.</summary>
    public void SetSubfoldersChecked(bool on) => _subfoldersCheck.State = on ? NSCellStateValue.On : NSCellStateValue.Off;

    public void SetArchivesChecked(bool on) => _archivesCheck.State = on ? NSCellStateValue.On : NSCellStateValue.Off;

    public void SetRandomChecked(bool on) => _randomCheck.State = on ? NSCellStateValue.On : NSCellStateValue.Off;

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

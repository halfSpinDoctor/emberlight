using Emberlight.Core;
using UniformTypeIdentifiers;

namespace Emberlight.Mac;

/// <summary>What changed that the caller (MainWindowController) needs to react to - everything else (sort order,
/// subfolders) it can tell by comparing settings itself, the same way Windows' OnPreferences does.</summary>
internal readonly record struct PreferencesResult(bool Accepted, bool FileTypesChanged);

/// <summary>
/// Preferences window (Cmd+,) - the Mac equivalent of Windows' PreferencesWindow. Same commit model: nothing is
/// written to the live <see cref="AppSettings"/>/<see cref="ImageFileTypes"/> until OK is clicked (and then only
/// after validation passes, so a bad value leaves everything unchanged); Cancel runs no code at all. Built the same
/// way as <see cref="PinNameWindow"/> - explicit frames, no Auto Layout, a single static entry point.
/// </summary>
internal static class PreferencesWindow
{
    private const double Width = 480, Margin = 16, RowHeight = 24, IndentWidth = 20;

    /// <summary>Draws the Upscaling tab to a PNG without opening the window (<c>Emberlight --prefs-test FILE</c>), to look at its layout.</summary>
    public static void RenderUpscalingTab(string output)
    {
        var (view, height) = BuildUpscalingTab(out _);
        view.Frame = new CGRect(0, 0, Width, height);
        view.Appearance = NSAppearance.GetAppearance(NSAppearance.NameAqua);   // the render has no window: without this the labels come out white on white
        var rep = view.BitmapImageRepForCachingDisplayInRect(view.Bounds)!;
        view.CacheDisplay(view.Bounds, rep);
        File.WriteAllBytes(output, rep.RepresentationUsingTypeProperties(NSBitmapImageFileType.Png, new NSDictionary())!.ToArray());
    }

    public static PreferencesResult Show(NSWindow owner, AppSettings settings, ImageFileTypes types)
    {
        var generalTab = BuildGeneralTab(settings, out Func<AppSettings, (string? error, Action apply)> commitGeneral);
        var viewTab = BuildViewTab(settings, out Func<AppSettings, Action> commitView);
        var slideshowTab = BuildSlideshowTab(settings, out Func<AppSettings, (string? error, Action apply)> commitSlideshow);
        var beatTab = BuildBeatTab(settings, out Func<(string? error, Action apply)> commitBeat);
        var upscaleTab = BuildUpscalingTab(out Func<(string? error, Action apply)> commitUpscale);
        var fileTypesTab = BuildFileTypesTab(types, out Func<bool> anyFileTypeChanged, out Action<ImageFileTypes> commitFileTypes);

        double tabContentHeight = new[] { generalTab.Height, viewTab.Height, slideshowTab.Height, upscaleTab.Height, beatTab.Height, fileTypesTab.Height }.Max();
        const double tabBarHeight = 44, buttonRowHeight = 44;
        double height = tabContentHeight + tabBarHeight + buttonRowHeight;

        var tabView = new NSTabView(new CGRect(0, buttonRowHeight, Width, height - buttonRowHeight))
        {
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        AddTab(tabView, "General", generalTab.View);
        AddTab(tabView, "View", viewTab.View);
        AddTab(tabView, "Slideshow", slideshowTab.View);
        AddTab(tabView, "Upscaling", upscaleTab.View);
        AddTab(tabView, "Beat", beatTab.View);
        AddTab(tabView, "File Types", fileTypesTab.View);

        var window = new NSWindow(new CGRect(0, 0, Width, height),
            NSWindowStyle.Titled | NSWindowStyle.Closable, NSBackingStore.Buffered, false)
        {
            Title = "Preferences",
        };
        var ownerFrame = owner.Frame;
        window.SetFrameOrigin(new CGPoint(
            ownerFrame.X + (ownerFrame.Width - Width) / 2, ownerFrame.Y + (ownerFrame.Height - height) / 2));

        var result = new PreferencesResult(false, false);
        var cancel = new NSButton(new CGRect(Width - Margin - 164, 12, 76, 28))
        {
            Title = "Cancel",
            KeyEquivalent = ((char)27).ToString(),
        };
        cancel.Activated += (_, _) => NSApplication.SharedApplication.StopModalWithCode((nint)NSModalResponse.Cancel);

        var ok = new NSButton(new CGRect(Width - Margin - 76, 12, 76, 28)) { Title = "OK", KeyEquivalent = "\r" };
        ok.Activated += (_, _) =>
        {
            // Validate everything first, so a bad value leaves every setting (and the file type list) unchanged -
            // matches Windows' OnOk exactly.
            var (generalError, applyGeneral) = commitGeneral(settings);
            if (generalError != null) { ShowError(generalError); return; }
            var (slideshowError, applySlideshow) = commitSlideshow(settings);
            if (slideshowError != null) { ShowError(slideshowError); return; }
            var (beatError, applyBeat) = commitBeat();
            if (beatError != null) { ShowError(beatError); return; }
            var (upscaleError, applyUpscale) = commitUpscale();
            if (upscaleError != null) { ShowError(upscaleError); return; }

            applyGeneral();
            commitView(settings)();
            applySlideshow();
            applyBeat();
            applyUpscale();
            bool fileTypesChanged = anyFileTypeChanged();
            commitFileTypes(types);

            result = new PreferencesResult(true, fileTypesChanged);
            NSApplication.SharedApplication.StopModalWithCode((nint)NSModalResponse.OK);
        };

        var content = new NSView(new CGRect(0, 0, Width, height));
        content.AddSubview(tabView);
        content.AddSubview(cancel);
        content.AddSubview(ok);
        window.ContentView = content;

        window.MakeKeyAndOrderFront(null);
        NSApplication.SharedApplication.RunModalForWindow(window);
        _downloadCts?.Cancel();   // a model download does not outlive the window
        window.Close();
        return result;
    }

    private static void AddTab(NSTabView tabView, string label, NSView view)
    {
        var item = new NSTabViewItem { Label = label, View = view };
        tabView.Add(item);
    }

    private static void ShowError(string message)
    {
        using var alert = new NSAlert { MessageText = "Preferences", InformativeText = message, AlertStyle = NSAlertStyle.Warning };
        alert.AddButton("OK");
        alert.RunModal();
    }

    /// <summary>Makes a set of NSButton radios mutually exclusive by hand: sibling radio buttons are supposed to
    /// auto-group just by sharing a superview, but that didn't hold here (clicking one left the other still
    /// checked too, and the "committed" value was whichever radio happened to end up checked first rather than
    /// whichever one was actually clicked) - confirmed by testing both the General tab's startup-folder radios and
    /// the View tab's subfolder-mode radios. Returns a Select callback so code that needs to pick a radio
    /// programmatically (Browse… choosing "this folder") goes through the same exclusivity logic instead of
    /// setting .State directly and reintroducing the same bug.</summary>
    private static Action<NSButton> LinkRadioGroup(params NSButton[] radios)
    {
        void Select(NSButton chosen)
        {
            foreach (var r in radios) r.State = r == chosen ? NSCellStateValue.On : NSCellStateValue.Off;
        }
        foreach (var radio in radios) radio.Activated += (_, _) => Select(radio);
        return Select;
    }

    // ---- General tab ---------------------------------------------------------------------------------

    private static (NSView View, double Height) BuildGeneralTab(AppSettings settings,
        out Func<AppSettings, (string? error, Action apply)> commit)
    {
        var layout = new TabLayout(Width);

        layout.GroupHeader("When Emberlight starts");
        var startLast = layout.Radio("Show the last folder I viewed");
        var startPictures = layout.Radio("Show this folder:");
        var pathBox = layout.TextFieldWithBrowse(out NSButton browse);
        startLast.State = settings.StartupOption == StartupFolder.LastFolder ? NSCellStateValue.On : NSCellStateValue.Off;
        startPictures.State = settings.StartupOption == StartupFolder.PicturesFolder ? NSCellStateValue.On : NSCellStateValue.Off;
        var selectStartup = LinkRadioGroup(startLast, startPictures);
        pathBox.StringValue = settings.PicturesFolderPath;
        browse.Activated += (_, _) =>
        {
            var panel = NSOpenPanel.OpenPanel;
            panel.Title = "Choose a folder";
            panel.CanChooseDirectories = true;
            panel.CanChooseFiles = false;
            panel.AllowsMultipleSelection = false;
            if (panel.RunModal() == (nint)NSModalResponse.OK && panel.Urls.FirstOrDefault()?.Path is { } path)
            {
                pathBox.StringValue = path;
                selectStartup(startPictures);
            }
        };
        layout.Gap(8);

        layout.GroupHeader("Thumbnails");
        var autoRotate = layout.Checkbox("Rotate pictures upright using their EXIF orientation tag");
        autoRotate.State = settings.AutoRotateByOrientationTag ? NSCellStateValue.On : NSCellStateValue.Off;
        var preserveModDate = layout.Checkbox("Keep the modified date when rotating files (EXIF tag edit)");
        preserveModDate.State = settings.PreserveModifiedDateOnEdit ? NSCellStateValue.On : NSCellStateValue.Off;
        layout.Gap(8);

        layout.GroupHeader("Opening files from Finder");
        var openDoSlideshow = layout.Checkbox("Start a slideshow when files are opened with Emberlight");
        openDoSlideshow.State = settings.OpenFilesDoSlideshow ? NSCellStateValue.On : NSCellStateValue.Off;
        var openSubfolders = layout.Checkbox("Include subfolders when a folder is opened this way");
        openSubfolders.State = settings.StartupSlideshowSubfolders ? NSCellStateValue.On : NSCellStateValue.Off;

        commit = s => (null, () =>
        {
            s.StartupOption = startLast.State == NSCellStateValue.On ? StartupFolder.LastFolder : StartupFolder.PicturesFolder;
            s.PicturesFolderPath = pathBox.StringValue;
            s.AutoRotateByOrientationTag = autoRotate.State == NSCellStateValue.On;
            s.PreserveModifiedDateOnEdit = preserveModDate.State == NSCellStateValue.On;
            s.OpenFilesDoSlideshow = openDoSlideshow.State == NSCellStateValue.On;
            s.StartupSlideshowSubfolders = openSubfolders.State == NSCellStateValue.On;
        });
        return layout.Finish();
    }

    // ---- View tab --------------------------------------------------------------------------------------

    private static (NSView View, double Height) BuildViewTab(AppSettings settings, out Func<AppSettings, Action> commit)
    {
        var layout = new TabLayout(Width);

        layout.GroupHeader("Thumbnails");
        var sortPopup = layout.PopUpWithCheckbox(SortOrder.Choices.Select(c => c.Label).ToArray(), "Descending", out NSButton descending);
        int sortIndex = SortOrder.Choices.ToList().FindIndex(c => c.Field == settings.SortOrder.Key);
        sortPopup.SelectItem(Math.Max(0, sortIndex));
        descending.State = settings.SortOrder.Descending ? NSCellStateValue.On : NSCellStateValue.Off;
        var showFilenames = layout.Checkbox("Show file names under thumbnails");
        showFilenames.State = settings.ShowFilenames ? NSCellStateValue.On : NSCellStateValue.Off;
        layout.Gap(8);

        layout.GroupHeader("Folders");
        var archives = layout.Checkbox("Archives (zip, 7z, rar and tar files, as folders)");
        archives.State = settings.Archives ? NSCellStateValue.On : NSCellStateValue.Off;
        var slowArchives = layout.Checkbox("Include slow archives", indent: true);
        slowArchives.State = settings.SlowArchives ? NSCellStateValue.On : NSCellStateValue.Off;
        slowArchives.ToolTip = "Big solid 7z and RAR files and compressed tar files have to be unpacked to be shown. "
            + "With this off, those of 100 MB or more are only read when you open them";
        slowArchives.Enabled = settings.Archives;
        archives.Activated += (_, _) => slowArchives.Enabled = archives.State == NSCellStateValue.On;
        var includeSubfolders = layout.Checkbox("Include subfolders");
        includeSubfolders.State = settings.IncludeSubfolders ? NSCellStateValue.On : NSCellStateValue.Off;
        var subAlways = layout.Radio("Always", indent: true);
        var subReset = layout.Radio("Reset when changing folder trees", indent: true);
        subAlways.State = settings.IncludeSubfoldersMode == SubfolderMode.Always ? NSCellStateValue.On : NSCellStateValue.Off;
        subReset.State = settings.IncludeSubfoldersMode == SubfolderMode.ResetOnNewTree ? NSCellStateValue.On : NSCellStateValue.Off;
        LinkRadioGroup(subAlways, subReset);
        layout.Gap(8);

        layout.GroupHeader("Info panel");
        var infoPanel = layout.Checkbox("Show the info panel");
        infoPanel.State = settings.InfoPanelVisible ? NSCellStateValue.On : NSCellStateValue.Off;
        var moreExif = layout.Checkbox("More EXIF details");
        moreExif.State = settings.InfoPanelMoreExif ? NSCellStateValue.On : NSCellStateValue.Off;

        commit = s => () =>
        {
            var field = SortOrder.Choices[(int)sortPopup.IndexOfSelectedItem].Field;
            s.SortOrder = new SortOrder(field, descending.State == NSCellStateValue.On);
            s.ShowFilenames = showFilenames.State == NSCellStateValue.On;
            s.Archives = archives.State == NSCellStateValue.On;
            s.SlowArchives = slowArchives.State == NSCellStateValue.On;
            s.IncludeSubfolders = includeSubfolders.State == NSCellStateValue.On;
            s.IncludeSubfoldersMode = subAlways.State == NSCellStateValue.On ? SubfolderMode.Always : SubfolderMode.ResetOnNewTree;
            s.InfoPanelVisible = infoPanel.State == NSCellStateValue.On;
            s.InfoPanelMoreExif = moreExif.State == NSCellStateValue.On;
        };
        return layout.Finish();
    }

    // ---- Slideshow tab -----------------------------------------------------------------------------------

    private static (NSView View, double Height) BuildSlideshowTab(AppSettings settings,
        out Func<AppSettings, (string? error, Action apply)> commit)
    {
        var layout = new TabLayout(Width);

        var fullScreen = layout.Checkbox("Full screen (otherwise in a window)");
        fullScreen.State = settings.SlideshowDefaultFullScreen ? NSCellStateValue.On : NSCellStateValue.Off;

        var mac = AppDelegate.MacSettings;
        var ownSpace = layout.Checkbox("Full screen in its own desktop Space (like other Mac apps)", indent: true);
        ownSpace.State = mac.SlideshowInOwnSpace ? NSCellStateValue.On : NSCellStateValue.Off;
        var stackingPopup = layout.LabeledPopUp("Stacking:", new[]
        {
            "Above everything (even always-on-top windows)",
            "Normal (always-on-top windows stay above)",
        }, indent: true);
        stackingPopup.SelectItem((nint)(int)mac.SlideshowStacking);
        // In its own Space macOS manages the stacking, so the choice only applies to the plain full-screen window.
        void SyncStacking() => stackingPopup.Enabled = ownSpace.State != NSCellStateValue.On;
        ownSpace.Activated += (_, _) => SyncStacking();
        SyncStacking();

        var autoAdvance = layout.CheckboxWithTrailingField("Advance automatically every", "seconds", out NSTextField seconds);
        autoAdvance.State = settings.SlideshowAutoAdvance ? NSCellStateValue.On : NSCellStateValue.Off;
        seconds.StringValue = PreferencesInput.FormatSeconds(settings.SlideshowAutoAdvanceSeconds, System.Globalization.CultureInfo.CurrentCulture);

        var loop = layout.Checkbox("Loop back to the start after the last slide");
        loop.State = settings.SlideshowLoop ? NSCellStateValue.On : NSCellStateValue.Off;
        var random = layout.Checkbox("Random order");
        random.State = settings.SlideshowRandom ? NSCellStateValue.On : NSCellStateValue.Off;
        var rerandomize = layout.Checkbox("Shuffle again each time a random slideshow loops", indent: true);
        rerandomize.State = settings.RerandomizeOnLoop ? NSCellStateValue.On : NSCellStateValue.Off;
        var suppressLoop = layout.Checkbox("Don't show the loop indicator", indent: true);
        suppressLoop.State = settings.SuppressLoopIndicator ? NSCellStateValue.On : NSCellStateValue.Off;
        var scaleUp = layout.Checkbox("Scale small pictures up to fill the screen");
        scaleUp.State = settings.SlideshowScaleUp ? NSCellStateValue.On : NSCellStateValue.Off;
        var actualSize = layout.Checkbox("Show pictures at actual size (100%)");
        actualSize.State = settings.SlideshowActualSize ? NSCellStateValue.On : NSCellStateValue.Off;
        var fitWindow = layout.Checkbox("Windowed slideshow: size the window to the picture");
        fitWindow.State = settings.SlideshowWindowFitToImage ? NSCellStateValue.On : NSCellStateValue.Off;
        var playGifs = layout.Checkbox("Play animated GIFs");
        playGifs.State = settings.SlideshowPlayGifs ? NSCellStateValue.On : NSCellStateValue.Off;
        var gifsFinish = layout.Checkbox("Let GIFs finish before auto-advancing", indent: true);
        gifsFinish.State = settings.SlideshowGifsFinish ? NSCellStateValue.On : NSCellStateValue.Off;
        layout.Gap(8);

        var backgroundBox = layout.ColorRow("Background colour:", out NSColorWell backgroundWell);
        backgroundBox.StringValue = settings.SlideshowBackgroundColor;
        SyncWellFromText(backgroundWell, backgroundBox.StringValue);
        backgroundWell.Activated += (_, _) => backgroundBox.StringValue = ColorText.Format(ColorConversion.ToArgb(backgroundWell.Color));

        var transparentBox = layout.ColorRow("Behind transparent pictures:", out NSColorWell transparentWell);
        transparentBox.StringValue = settings.TransparentImageBackgroundColor;
        SyncWellFromText(transparentWell, transparentBox.StringValue);
        transparentWell.Activated += (_, _) => transparentBox.StringValue = ColorText.Format(ColorConversion.ToArgb(transparentWell.Color));

        commit = s =>
        {
            if (!PreferencesInput.TryParseSeconds(seconds.StringValue, System.Globalization.CultureInfo.CurrentCulture, out double parsedSeconds))
                return (PreferencesInput.SecondsError, () => { });
            if (!PreferencesInput.ColorsValid(backgroundBox.StringValue, transparentBox.StringValue))
                return (PreferencesInput.ColorError, () => { });

            return (null, () =>
            {
                s.SlideshowDefaultFullScreen = fullScreen.State == NSCellStateValue.On;
                mac.SlideshowInOwnSpace = ownSpace.State == NSCellStateValue.On;
                mac.SlideshowStacking = (SlideshowStacking)(int)stackingPopup.IndexOfSelectedItem;
                mac.Sanitize();
                s.SlideshowAutoAdvance = autoAdvance.State == NSCellStateValue.On;
                s.SlideshowAutoAdvanceSeconds = parsedSeconds;
                s.SlideshowLoop = loop.State == NSCellStateValue.On;
                s.SlideshowRandom = random.State == NSCellStateValue.On;
                s.RerandomizeOnLoop = rerandomize.State == NSCellStateValue.On;
                s.SuppressLoopIndicator = suppressLoop.State == NSCellStateValue.On;
                s.SlideshowScaleUp = scaleUp.State == NSCellStateValue.On;
                s.SlideshowActualSize = actualSize.State == NSCellStateValue.On;
                s.SlideshowWindowFitToImage = fitWindow.State == NSCellStateValue.On;
                s.SlideshowPlayGifs = playGifs.State == NSCellStateValue.On;
                s.SlideshowGifsFinish = gifsFinish.State == NSCellStateValue.On;
                s.SlideshowBackgroundColor = backgroundBox.StringValue;
                s.TransparentImageBackgroundColor = transparentBox.StringValue;
            });
        };
        return layout.Finish();
    }

    // ---- Beat tab ------------------------------------------------------------------------------------

    /// <summary>Everything about the beat-synced slideshow (B in a slideshow). Shared with Windows: the values are
    /// Core's <c>AppSettings.Beat*</c>.</summary>
    private static (NSView View, double Height) BuildBeatTab(AppSettings settings, out Func<(string? error, Action apply)> commit)
    {
        var layout = new TabLayout(Width);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        string Show(double v) => v.ToString("0.##", culture);

        layout.GroupHeader("Tempo");
        var halveBox = layout.NumberRow("Halve tempos above:", "BPM", out _);
        halveBox.StringValue = Show(settings.BeatHalveAboveBpm);
        halveBox.ToolTip = "Above this tempo slides change on every second beat instead of every beat.";
        var windowBox = layout.NumberRow("Average the tempo over:", "seconds", out _);
        windowBox.StringValue = Show(settings.BeatWindowSeconds);
        windowBox.ToolTip = "How much recent music the tempo estimate looks at (5 to 30 seconds).";
        layout.Gap(8);

        layout.GroupHeader("Timing");
        var leadBox = layout.NumberRow("Change slides earlier by:", "ms (negative = later)", out _);
        leadBox.StringValue = Show(settings.BeatLeadMs);
        leadBox.ToolTip = "Makes up for the time the next slide takes to appear, and for speakers that delay the sound.";
        var fallbackBox = layout.NumberRow("Without a beat, advance every:", "seconds", out _);
        fallbackBox.StringValue = Show(settings.BeatFallbackSeconds);
        fallbackBox.ToolTip = "The timer used while no beat is being tracked (silence, speech, the first few seconds).";
        layout.Gap(8);

        layout.GroupHeader("Locking onto the music");
        var lockBox = layout.NumberRow("Lock when confidence reaches:", "(0 to 1)", out _);
        lockBox.StringValue = Show(settings.BeatLockConfidence);
        lockBox.ToolTip = "Slides follow the beat once the Confidence value in the info overlay (I) reaches this.";
        var releaseBox = layout.NumberRow("Release when it drops below:", "(0 to 1)", out _);
        releaseBox.StringValue = Show(settings.BeatReleaseConfidence);
        releaseBox.ToolTip = "Slides go back to the timer when Confidence falls below this. Keep it at or below the lock value.";
        layout.Gap(8);

        layout.GroupHeader("Debugging");
        var showDebug = layout.Checkbox("Show beat details in the info overlay (I)");
        showDebug.State = settings.BeatShowDebug ? NSCellStateValue.On : NSCellStateValue.Off;

        commit = () =>
        {
            if (!PreferencesInput.TryParseInRange(halveBox.StringValue, culture, 60, 300, out double halveAbove))
                return ("The tempo limit must be a number from 60 to 300 BPM.", () => { });
            if (!PreferencesInput.TryParseInRange(windowBox.StringValue, culture, 5, 30, out double window))
                return ("The tempo averaging time must be from 5 to 30 seconds.", () => { });
            if (!PreferencesInput.TryParseInRange(leadBox.StringValue, culture, -500, 500, out double lead))
                return ("The slide timing offset must be from -500 to 500 ms.", () => { });
            if (!PreferencesInput.TryParseInRange(fallbackBox.StringValue, culture, 0.1, 30, out double fallback))
                return ("The fallback time must be from 0.1 to 30 seconds.", () => { });
            if (!PreferencesInput.TryParseInRange(lockBox.StringValue, culture, 0.01, 1, out double lockAt))
                return ("The lock confidence must be a number from 0.01 to 1.", () => { });
            if (!PreferencesInput.TryParseInRange(releaseBox.StringValue, culture, 0.01, 1, out double releaseBelow) || releaseBelow > lockAt)
                return ("The release confidence must be from 0.01 up to the lock confidence.", () => { });

            return (null, () =>
            {
                settings.BeatHalveAboveBpm = halveAbove;
                settings.BeatWindowSeconds = window;
                settings.BeatLeadMs = lead;
                settings.BeatFallbackSeconds = fallback;
                settings.BeatLockConfidence = lockAt;
                settings.BeatReleaseConfidence = releaseBelow;
                settings.BeatShowDebug = showDebug.State == NSCellStateValue.On;
            });
        };
        return layout.Finish();
    }

    private static void SyncWellFromText(NSColorWell well, string text)
    {
        if (ColorConversion.ToNSColor(text) is { } color) well.Color = color;
    }

    // ---- Upscaling tab -------------------------------------------------------------------------------

    private const string ModelPageUrl = "https://github.com/xinntao/Real-ESRGAN";

    private static readonly HttpClient ModelHttp = new() { Timeout = TimeSpan.FromSeconds(60) };   // covers waiting for a reply, not the body
    private static CancellationTokenSource? _downloadCts;   // set while a model download runs

    private static string InstalledNote() => ImageUpscaler.IsInstalled(UpscaleModel.RealEsrgan)
        ? "Real-ESRGAN is installed."
        : "Not installed, so nothing is upscaled. Download it below, or put the RealESRGANx2-W8A8-*.mlpackage files in ~/Library/Application Support/Emberlight/Models/.";

    private static string DownloadButtonTitle() =>
        ModelInstaller.TryParseUrl(AppDelegate.MacSettings.ModelDownloadUrl, out _, out _) ? "Download models" : "Set a download URL…";

    /// <summary>The button: with no valid address saved it asks for one (<see cref="PromptForDownloadUrl"/>); otherwise it downloads the models. It reads
    /// the address again from mac-settings.json first, so a hand edit counts. The window stays usable meanwhile; the button turns into Cancel.</summary>
    private static async void StartModelDownload(NSButton button, NSTextField status, NSTextField installNote)
    {
        var mac = AppDelegate.MacSettings;
        if (File.Exists(AppPaths.MacSettingsPath)) mac.ModelDownloadUrl = MacSettings.Load(AppPaths.MacSettingsPath).ModelDownloadUrl;   // so OK doesn't write the old one back
        button.Title = DownloadButtonTitle();
        if (!ModelInstaller.TryParseUrl(mac.ModelDownloadUrl, out var manifestUrl, out _))
        {
            if (PromptForDownloadUrl())
            {
                button.Title = DownloadButtonTitle();
                status.StringValue = "Download URL saved. Click Download models to start.";
            }
            return;
        }

        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        button.Title = "Cancel";
        status.StringValue = "Starting…";
        var wanted = ImageUpscaler.TileShapes(UpscaleModel.RealEsrgan)
            .Select(t => Path.GetFileName(AppPaths.UpscaleModelPath(UpscaleModel.RealEsrgan, t.Width, t.Height))).ToList();
        var progress = new Progress<string>(text => { if (!cts.IsCancellationRequested) status.StringValue = text; });
        try
        {
            var installed = await Task.Run(() => ModelInstaller.InstallAsync(manifestUrl, AppPaths.UpscaleModelsFolder, wanted, ModelHttp,
                ModelInstaller.DittoExtract, progress, cts.Token));
            status.StringValue = $"Installed {installed.Count} model file{(installed.Count == 1 ? "" : "s")}. Restart Emberlight to reload models.";
            installNote.StringValue = InstalledNote();
            UpscaleService.WarmUpIfEnabled();
        }
        catch (OperationCanceledException)
        {
            status.StringValue = "Cancelled. Nothing was changed.";
        }
        catch (Exception ex)
        {
            status.StringValue = ex is ModelInstallException ? ex.Message + " Nothing was changed." : "The download failed: " + ex.Message;
        }
        finally
        {
            _downloadCts = null;
            cts.Dispose();
            button.Title = DownloadButtonTitle();
        }
    }

    /// <summary>Asks for the address of the model list; OK checks it, saves it in mac-settings.json at once and returns true. Cancel returns false.
    /// A bad address is explained and asked for again.</summary>
    private static bool PromptForDownloadUrl()
    {
        string text = AppDelegate.MacSettings.ModelDownloadUrl, error = "";
        while (true)
        {
            using var alert = new NSAlert
            {
                AlertStyle = NSAlertStyle.Informational,
                MessageText = "Model download URL",
                InformativeText = (error.Length > 0 ? error + "\n\n" : "") +
                                  "The address of the model list (models.json) on your own server. It must start with https://.",
            };
            var field = new NSTextField(new CGRect(0, 0, 380, 24)) { StringValue = text, PlaceholderString = "https://example.com/emberlight/models.json" };
            alert.AccessoryView = field;
            alert.AddButton("OK");
            alert.AddButton("Cancel");
            alert.Window.InitialFirstResponder = field;
            if (alert.RunModal() != (nint)NSAlertButtonReturn.First) return false;

            text = field.StringValue.Trim();
            if (!ModelInstaller.TryParseUrl(text, out _, out error)) continue;
            AppDelegate.MacSettings.ModelDownloadUrl = text;
            if (MacSettings.Save(AppDelegate.MacSettings, AppPaths.MacSettingsPath)) return true;
            error = "The address could not be saved to mac-settings.json.";
        }
    }

    private static (NSView View, double Height) BuildUpscalingTab(out Func<(string? error, Action apply)> commit)
    {
        var layout = new TabLayout(Width);
        var mac = AppDelegate.MacSettings;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        string Show(double v) => v.ToString("0.##", culture);

        layout.GroupHeader("AI upscaling");
        var enabled = layout.Checkbox("Upscale small pictures with AI");
        enabled.State = mac.UpscaleEnabled ? NSCellStateValue.On : NSCellStateValue.Off;
        layout.Note("Still pictures smaller than the display resolution are enlarged 2x by the Neural Engine", 30);
        layout.Gap(4);

        layout.GroupHeader("Which pictures");
        var gainBox = layout.NumberRow("Only if enlarged at least:", "times (1 to 4)", out _);
        gainBox.StringValue = Show(mac.UpscaleMinGain);
        gainBox.ToolTip = "How much the slideshow must enlarge a picture (display pixels per picture pixel) before it is upscaled. " +
                          "Pictures that are nearly display size look fine with plain scaling, and they take longest to upscale.";
        var megapixelBox = layout.NumberRow("Skip pictures larger than:", "megapixels", out _);
        megapixelBox.StringValue = Show(mac.UpscaleMaxMegapixels);
        megapixelBox.ToolTip = "Upscaling takes about 0.8 seconds per megapixel on an M4. A 1920 x 1080 picture is 2.1 megapixels.";
        layout.Gap(8);

        layout.GroupHeader("How it appears");
        var fadeRadio = layout.Radio("Show the normal picture at once, then fade to the upscaled one");
        var waitRadio = layout.Radio("Wait for the upscaled picture before showing the slide");
        fadeRadio.State = mac.UpscaleMode == UpscaleMode.FadeIn ? NSCellStateValue.On : NSCellStateValue.Off;
        waitRadio.State = mac.UpscaleMode == UpscaleMode.WaitForIt ? NSCellStateValue.On : NSCellStateValue.Off;
        LinkRadioGroup(fadeRadio, waitRadio);
        var fadeBox = layout.NumberRow("Fade time:", "ms", out _);
        fadeBox.StringValue = mac.UpscaleFadeMs.ToString(culture);
        fadeBox.ToolTip = "Length of the cross-fade (0 swaps at once). A picture that is already upscaled is shown upscaled from the start.";
        var waitBox = layout.NumberRow("Wait for at most:", "ms", out _);
        waitBox.StringValue = mac.UpscaleWaitMs.ToString(culture);
        waitBox.ToolTip = "When waiting: the previous slide stays on screen this long at most; after that the normal picture is shown and fades as above.";
        layout.Gap(8);

        layout.GroupHeader("Working ahead");
        var aheadBox = layout.NumberRow("Upscale this many slides ahead:", "slides (0 to 30)", out _);
        aheadBox.StringValue = mac.UpscaleAhead.ToString(culture);
        aheadBox.ToolTip = "Slides after the current one are upscaled in the background so they are ready when they come up. 0 = only the slide on screen.";
        var cacheBox = layout.NumberRow("Cache size limit:", "MB", out _);
        cacheBox.StringValue = mac.UpscaleCacheMegabytes.ToString(culture);
        cacheBox.ToolTip = "Upscaled pictures are kept in a temporary folder, which is deleted when Emberlight quits. The oldest go first when it is full. A new size applies the next time Emberlight starts.";
        layout.Gap(8);

        layout.GroupHeader("Model");
        var modelPopup = layout.PopUp(new[]
        {
            "Real-ESRGAN x2plus",
        }, 320);   // one entry for now; the list is indexed by UpscaleModel, so more models are just more entries
        modelPopup.SelectItem((nint)(int)mac.UpscaleModel);
        modelPopup.ToolTip = "The network that upscales. Pictures already upscaled are kept per model, so switching starts afresh.";
        var matchColour = layout.Checkbox("Colour correct Real-ESRGAN output");
        matchColour.State = mac.UpscaleMatchColour ? NSCellStateValue.On : NSCellStateValue.Off;
        matchColour.ToolTip = "Real-ESRGAN makes colours slightly less saturated and shifts them away from yellow, by different amounts in different pictures. " +
                              "This puts the original's broad colours back after upscaling (detail is untouched) and adds a few percent to the time.";
        var installNote = layout.Note(InstalledNote(), 30);
        var downloadButton = layout.PushButton(DownloadButtonTitle(), 150);
        var downloadStatus = layout.Note("", 30);
        downloadButton.ToolTip = "Downloads the model files from your own server into ~/Library/Application Support/Emberlight/Models/. " +
                                 "The server's address is saved as the \"ModelDownloadUrl\" entry in mac-settings.json.";
        downloadButton.Activated += (_, _) =>
        {
            if (_downloadCts != null) _downloadCts.Cancel();
            else StartModelDownload(downloadButton, downloadStatus, installNote);
        };
        layout.Note("Real-ESRGAN x2plus by Xintao Wang et al. (BSD-3-Clause), converted to Core ML and quantized to 8 bits for this app.", 30);
        layout.LinkRow("github.com/xinntao/Real-ESRGAN", ModelPageUrl);

        commit = () =>
        {
            if (!PreferencesInput.TryParseInRange(gainBox.StringValue, culture, 1, 4, out double gain))
                return ("The minimum enlargement must be a number from 1 to 4.", () => { });
            if (!PreferencesInput.TryParseInRange(megapixelBox.StringValue, culture, 0.25, 50, out double megapixels))
                return ("The megapixel limit must be a number from 0.25 to 50.", () => { });
            if (!PreferencesInput.TryParseInRange(fadeBox.StringValue, culture, 0, 3000, out double fadeMs))
                return ("The fade time must be from 0 to 3000 ms.", () => { });
            if (!PreferencesInput.TryParseInRange(waitBox.StringValue, culture, 0, 30000, out double waitMs))
                return ("The longest wait must be from 0 to 30000 ms.", () => { });
            if (!PreferencesInput.TryParseInRange(aheadBox.StringValue, culture, 0, 30, out double ahead))
                return ("The number of slides to upscale ahead must be from 0 to 30.", () => { });
            if (!PreferencesInput.TryParseInRange(cacheBox.StringValue, culture, 50, 20000, out double cacheMb))
                return ("The cache size must be from 50 to 20000 MB.", () => { });

            return (null, () =>
            {
                mac.UpscaleEnabled = enabled.State == NSCellStateValue.On;
                mac.UpscaleModel = (UpscaleModel)(int)modelPopup.IndexOfSelectedItem;
                mac.UpscaleMatchColour = matchColour.State == NSCellStateValue.On;
                mac.UpscaleMinGain = gain;
                mac.UpscaleMaxMegapixels = megapixels;
                mac.UpscaleMode = waitRadio.State == NSCellStateValue.On ? UpscaleMode.WaitForIt : UpscaleMode.FadeIn;
                mac.UpscaleFadeMs = (int)Math.Round(fadeMs);
                mac.UpscaleWaitMs = (int)Math.Round(waitMs);
                mac.UpscaleAhead = (int)Math.Round(ahead);
                mac.UpscaleCacheMegabytes = (int)Math.Round(cacheMb);
                mac.Sanitize();
                UpscaleService.WarmUpIfEnabled();
            });
        };
        return layout.Finish();
    }

    // ---- File types tab ------------------------------------------------------------------------------

    private static (NSView View, double Height) BuildFileTypesTab(ImageFileTypes types,
        out Func<bool> anyChanged, out Action<ImageFileTypes> commit)
    {
        double height = 360;
        var intro = new NSTextField(new CGRect(Margin, height - Margin - 32, Width - Margin * 2, 32))
        {
            StringValue = "Choose which file types appear in the browser. Formats are those macOS can decode out of the box.",
            Bordered = false,
            Editable = false,
            DrawsBackground = false,
            Font = NSFont.SystemFontOfSize(12)!,
            LineBreakMode = NSLineBreakMode.ByWordWrapping,
        };

        var extensions = types.AllExtensions;
        var checkboxes = new List<(string Ext, NSButton Box)>();
        var listView = new NSView(new CGRect(0, 0, Width - Margin * 2, Math.Max(1, extensions.Count * RowHeight)));
        double y = listView.Frame.Height - RowHeight;
        foreach (string ext in extensions)
        {
            var box = new NSButton(new CGRect(0, y, listView.Frame.Width, RowHeight)) { Title = ext };
            box.SetButtonType(NSButtonType.Switch);
            box.State = types.IsEnabled(ext) ? NSCellStateValue.On : NSCellStateValue.Off;
            listView.AddSubview(box);
            checkboxes.Add((ext, box));
            y -= RowHeight;
        }

        listView.AutoresizingMask = NSViewResizingMask.WidthSizable;
        var scroll = new NSScrollView(new CGRect(Margin, Margin, Width - Margin * 2, height - Margin * 2 - 40))
        {
            HasVerticalScroller = true,
            HasHorizontalScroller = false,
            AutohidesScrollers = true,
            BorderType = NSBorderType.BezelBorder,
            DocumentView = listView,
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };

        var container = new NSView(new CGRect(0, 0, Width, height)) { AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable };
        container.AddSubview(intro);
        container.AddSubview(scroll);

        anyChanged = () => checkboxes.Any(c => c.Box.State == NSCellStateValue.On != types.IsEnabled(c.Ext));
        commit = t =>
        {
            foreach (var (ext, box) in checkboxes) t.SetEnabled(ext, box.State == NSCellStateValue.On);
        };
        return (container, height);
    }

    /// <summary>Lays out a tab's controls top-down with a running Y cursor, matching the hand-placed-frame style
    /// used throughout the Mac app (PinNameWindow, StatusBarController) rather than Auto Layout.</summary>
    /// <summary>A container whose coordinate system reads top-down (y=0 at the top, growing downward) - the
    /// standard AppKit technique for laying out a form without Auto Layout, used here so TabLayout's own cursor
    /// can just count down the page in the natural reading order instead of fighting NSView's default
    /// bottom-left origin.</summary>
    private sealed class FlippedView : NSView
    {
        public FlippedView(CGRect frame) : base(frame) { }
        public override bool IsFlipped => true;
    }

    /// <summary>Lays out a tab's controls top-down with a running Y cursor, matching the hand-placed-frame style
    /// used throughout the Mac app (PinNameWindow, StatusBarController) rather than Auto Layout.</summary>
    private sealed class TabLayout
    {
        private readonly double _width;
        private readonly FlippedView _view;
        private double _y;

        public TabLayout(double width)
        {
            _width = width;
            _y = Margin;
            _view = new FlippedView(new CGRect(0, 0, width, 0));
        }

        public void GroupHeader(string text)
        {
            if (_y > Margin) _y += 4;
            var label = new NSTextField(new CGRect(Margin, _y, _width - Margin * 2, 16))
            {
                StringValue = text,
                Bordered = false,
                Editable = false,
                DrawsBackground = false,
                Font = NSFont.BoldSystemFontOfSize(12)!,
            };
            _view.AddSubview(label);
            _y += 22;
        }

        public void Gap(double amount) => _y += amount;

        public NSButton Checkbox(string title, bool indent = false)
        {
            double x = Margin + (indent ? IndentWidth : 0);
            var box = new NSButton(new CGRect(x, _y, _width - x - Margin, RowHeight)) { Title = title };
            box.SetButtonType(NSButtonType.Switch);
            _view.AddSubview(box);
            _y += RowHeight;
            return box;
        }

        public NSButton Radio(string title, bool indent = false)
        {
            double x = Margin + (indent ? IndentWidth : 0);
            var radio = new NSButton(new CGRect(x, _y, _width - x - Margin, RowHeight)) { Title = title };
            radio.SetButtonType(NSButtonType.Radio);
            _view.AddSubview(radio);
            _y += RowHeight;
            return radio;
        }

        public NSTextField TextFieldWithBrowse(out NSButton browse)
        {
            const double browseWidth = 76, gap = 8;
            double x = Margin + IndentWidth;
            double fieldWidth = _width - x - Margin - browseWidth - gap;
            var field = new NSTextField(new CGRect(x, _y + 1, fieldWidth, 22));
            browse = new NSButton(new CGRect(x + fieldWidth + gap, _y, browseWidth, RowHeight)) { Title = "Browse…" };
            _view.AddSubview(field);
            _view.AddSubview(browse);
            _y += RowHeight;
            return field;
        }

        /// <summary>A popup with a caption to its left, on its own row.</summary>
        public NSPopUpButton LabeledPopUp(string label, IReadOnlyList<string> items, bool indent = false)
        {
            double x = Margin + (indent ? IndentWidth : 0);
            const double labelWidth = 62, gap = 6;
            var caption = new NSTextField(new CGRect(x + 4, _y + 2, labelWidth, 18))
            {
                StringValue = label,
                Bordered = false,
                Editable = false,
                DrawsBackground = false,
            };
            var popup = new NSPopUpButton(new CGRect(x + labelWidth + gap, _y, _width - x - labelWidth - gap - Margin, 22), false);
            popup.AddItems(items.ToArray());
            _view.AddSubview(caption);
            _view.AddSubview(popup);
            _y += RowHeight + 2;
            return popup;
        }

        /// <summary>A drop-down on its own, left-aligned with the other controls.</summary>
        public NSPopUpButton PopUp(IReadOnlyList<string> items, double width)
        {
            var popup = new NSPopUpButton(new CGRect(Margin, _y, width, 22), false);
            popup.AddItems(items.ToArray());
            _view.AddSubview(popup);
            _y += RowHeight + 2;
            return popup;
        }

        public NSPopUpButton PopUpWithCheckbox(IReadOnlyList<string> items, string checkboxTitle, out NSButton checkbox)
        {
            const double popupWidth = 180, gap = 12;
            var popup = new NSPopUpButton(new CGRect(Margin, _y, popupWidth, 22), false);
            popup.AddItems(items.ToArray());
            checkbox = new NSButton(new CGRect(Margin + popupWidth + gap, _y, _width - Margin * 2 - popupWidth - gap, RowHeight))
            {
                Title = checkboxTitle,
            };
            checkbox.SetButtonType(NSButtonType.Switch);
            _view.AddSubview(popup);
            _view.AddSubview(checkbox);
            _y += RowHeight;
            return popup;
        }

        public NSButton CheckboxWithTrailingField(string prefix, string suffix, out NSTextField field)
        {
            var checkbox = new NSButton(new CGRect(Margin, _y, 220, RowHeight)) { Title = prefix };
            checkbox.SetButtonType(NSButtonType.Switch);
            field = new NSTextField(new CGRect(Margin + 224, _y + 1, 50, 22)) { Alignment = NSTextAlignment.Right };
            var suffixLabel = new NSTextField(new CGRect(Margin + 224 + 58, _y, 80, RowHeight))
            {
                StringValue = suffix,
                Bordered = false,
                Editable = false,
                DrawsBackground = false,
            };
            _view.AddSubview(checkbox);
            _view.AddSubview(field);
            _view.AddSubview(suffixLabel);
            _y += RowHeight;
            return checkbox;
        }

        /// <summary>A label, a narrow number field and a unit ("Halve tempos above  [120]  BPM").</summary>
        public NSTextField NumberRow(string labelText, string unit, out NSTextField unitLabel)
        {
            const double labelWidth = 230;
            var label = new NSTextField(new CGRect(Margin, _y, labelWidth, RowHeight))
            {
                StringValue = labelText, Bordered = false, Editable = false, DrawsBackground = false,
            };
            var field = new NSTextField(new CGRect(Margin + labelWidth + 4, _y + 1, 60, 22)) { Alignment = NSTextAlignment.Right };
            unitLabel = new NSTextField(new CGRect(Margin + labelWidth + 4 + 68, _y, _width - (Margin + labelWidth + 4 + 68) - Margin, RowHeight))
            {
                StringValue = unit, Bordered = false, Editable = false, DrawsBackground = false,
            };
            _view.AddSubview(label);
            _view.AddSubview(field);
            _view.AddSubview(unitLabel);
            _y += RowHeight;
            return field;
        }

        /// <summary>A push button at the left margin, on its own row.</summary>
        public NSButton PushButton(string title, double width)
        {
            var button = new NSButton(new CGRect(Margin, _y, width, RowHeight)) { Title = title };
            _view.AddSubview(button);
            _y += RowHeight + 2;
            return button;
        }

        /// <summary>A wrapped, small, grey paragraph.</summary>
        public NSTextField Note(string text, double height)
        {
            var label = new NSTextField(new CGRect(Margin, _y, _width - Margin * 2, height))
            {
                StringValue = text,
                Bordered = false,
                Editable = false,
                DrawsBackground = false,
                Font = NSFont.SystemFontOfSize(11)!,
                TextColor = NSColor.SecondaryLabel,
                LineBreakMode = NSLineBreakMode.ByWordWrapping,
            };
            _view.AddSubview(label);
            _y += height;
            return label;
        }

        /// <summary>A clickable link (opens in the browser).</summary>
        public void LinkRow(string text, string url)
        {
            var label = new NSTextField(new CGRect(Margin, _y, _width - Margin * 2, 18))
            {
                Bordered = false,
                Editable = false,
                Selectable = true,
                DrawsBackground = false,
                AllowsEditingTextAttributes = true,
            };
            var linked = new NSMutableAttributedString(text);
            var all = new NSRange(0, text.Length);
            linked.AddAttribute(NSStringAttributeKey.Font, NSFont.SystemFontOfSize(11)!, all);
            linked.AddAttribute(new NSString("NSLink"), new NSUrl(url), all);   // the binding has no named property for it
            linked.AddAttribute(NSStringAttributeKey.ForegroundColor, NSColor.Link, all);
            linked.AddAttribute(NSStringAttributeKey.UnderlineStyle, NSNumber.FromInt32((int)NSUnderlineStyle.Single), all);
            label.AttributedStringValue = linked;
            _view.AddSubview(label);
            _y += 20;
        }

        public NSTextField ColorRow(string labelText, out NSColorWell well)
        {
            const double labelWidth = 170, fieldWidth = 120, wellWidth = 44, gap = 8;
            var label = new NSTextField(new CGRect(Margin, _y, labelWidth, RowHeight))
            {
                StringValue = labelText,
                Bordered = false,
                Editable = false,
                DrawsBackground = false,
            };
            var field = new NSTextField(new CGRect(Margin + labelWidth, _y + 1, fieldWidth, 22));
            // NSColorWell.SupportsAlpha: setting it threw NSInvalidArgumentException ("unrecognized selector")
            // on macOS 12 Monterey - it's a newer API (added alongside NSColorWellStyle) that doesn't exist as a
            // real selector on this OS version, even though the binding (built against a later SDK) exposes it.
            // The exception crossed the native/managed boundary silently (no crash, no visible dialog - just
            // "nothing happens" from a menu click), confirmed via a direct try/catch around PreferencesWindow.Show.
            // Without it the well itself can't edit alpha, but the text box next to it still accepts a typed
            // #AARRGGBB directly (ColorText parses it fine) - matching mac/PLAN.md's "a name typed by hand stays
            // as typed" for this control.
            well = new NSColorWell(new CGRect(Margin + labelWidth + fieldWidth + gap, _y, wellWidth, RowHeight));
            _view.AddSubview(label);
            _view.AddSubview(field);
            _view.AddSubview(well);
            _y += RowHeight;
            return field;
        }

        public (NSView View, double Height) Finish()
        {
            double height = _y + Margin;
            _view.Frame = new CGRect(0, 0, _width, height);
            _view.AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable;
            return (_view, height);
        }
    }
}

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Emberlight.App.Services;
using Emberlight.Core;

namespace Emberlight.App;

public partial class PreferencesWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ImageFileTypes _types;
    private readonly Dictionary<string, CheckBox> _typeBoxes = new();

    /// <summary>True if the set of enabled file types was changed (so the file list must be rebuilt).</summary>
    public bool FileTypesChanged { get; private set; }

    public PreferencesWindow(AppSettings settings, ImageFileTypes types)
    {
        InitializeComponent();
        _settings = settings;
        _types = types;

        // ---- load current values into the controls ----
        StartLast.IsChecked = settings.StartupOption == StartupFolder.LastFolder;
        StartPictures.IsChecked = settings.StartupOption == StartupFolder.PicturesFolder;
        PicturesPath.Text = string.IsNullOrWhiteSpace(settings.PicturesFolderPath)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            : settings.PicturesFolderPath;
        AutoRotate.IsChecked = settings.AutoRotateByOrientationTag;
        PreserveModDate.IsChecked = settings.PreserveModifiedDateOnEdit;
        OpenDoSlideshow.IsChecked = settings.OpenFilesDoSlideshow;
        OpenSubfolders.IsChecked = settings.StartupSlideshowSubfolders;

        foreach (var (field, label) in SortOrder.Choices)
        {
            var choice = new ComboBoxItem { Content = label, Tag = field };
            SortFieldBox.Items.Add(choice);
            if (field == settings.SortOrder.Key) SortFieldBox.SelectedItem = choice;
        }
        SortDescendingBox.IsChecked = settings.SortOrder.Descending;
        ShowFilenames.IsChecked = settings.ShowFilenames;
        IncludeSubfolders.IsChecked = settings.IncludeSubfolders;
        ShowArchives.IsChecked = settings.Archives;
        SlowArchives.IsChecked = settings.SlowArchives;
        SubfoldersAlways.IsChecked = settings.IncludeSubfoldersMode == SubfolderMode.Always;
        SubfoldersReset.IsChecked = settings.IncludeSubfoldersMode == SubfolderMode.ResetOnNewTree;
        InfoPanel.IsChecked = settings.InfoPanelVisible;
        MoreExif.IsChecked = settings.InfoPanelMoreExif;

        FullScreen.IsChecked = settings.SlideshowDefaultFullScreen;
        AutoAdvance.IsChecked = settings.SlideshowAutoAdvance;
        AutoSeconds.Text = PreferencesInput.FormatSeconds(settings.SlideshowAutoAdvanceSeconds, CultureInfo.CurrentCulture);
        Loop.IsChecked = settings.SlideshowLoop;
        RandomOrder.IsChecked = settings.SlideshowRandom;
        Rerandomize.IsChecked = settings.RerandomizeOnLoop;
        SuppressLoop.IsChecked = settings.SuppressLoopIndicator;
        ScaleUp.IsChecked = settings.SlideshowScaleUp;
        ActualSize.IsChecked = settings.SlideshowActualSize;
        FitWindow.IsChecked = settings.SlideshowWindowFitToImage;
        PlayGifs.IsChecked = settings.SlideshowPlayGifs;
        GifsFinish.IsChecked = settings.SlideshowGifsFinish;
        BackgroundColor.Text = settings.SlideshowBackgroundColor;
        TransparentColor.Text = settings.TransparentImageBackgroundColor;

        var culture = CultureInfo.CurrentCulture;
        BeatHalve.Text = settings.BeatHalveAboveBpm.ToString("0.##", culture);
        BeatWindow.Text = settings.BeatWindowSeconds.ToString("0.##", culture);
        BeatFallback.Text = settings.BeatFallbackSeconds.ToString("0.##", culture);
        BeatLead.Text = settings.BeatLeadMs.ToString("0.##", culture);
        BeatLock.Text = settings.BeatLockConfidence.ToString("0.##", culture);
        BeatRelease.Text = settings.BeatReleaseConfidence.ToString("0.##", culture);
        BeatDebug.IsChecked = settings.BeatShowDebug;

        UpEnabled.IsChecked = settings.UpscaleEnabled;
        UpFade.IsChecked = settings.UpscaleMode == UpscaleMode.FadeIn;
        UpWait.IsChecked = settings.UpscaleMode == UpscaleMode.WaitForIt;
        UpIndicator.IsChecked = settings.UpscaleIndicator;
        UpMinGain.Text = settings.UpscaleMinGain.ToString("0.##", culture);
        UpMaxMp.Text = settings.UpscaleMaxMegapixels.ToString("0.##", culture);
        UpAhead.Text = settings.UpscaleAhead.ToString(culture);
        UpCache.Text = settings.UpscaleCacheMegabytes.ToString(culture);
        UpFadeMs.Text = settings.UpscaleFadeMs.ToString(culture);
        UpWaitMs.Text = settings.UpscaleWaitMs.ToString(culture);
        using (var models = new Upscaling.DirectMlTileModel())
            UpStatus.Text = models.Shapes.Count > 0
                ? $"Model found ({string.Join(", ", models.Shapes.Select(s => $"{s.Width}x{s.Height}"))}). Changes apply from the next slide."
                : "No model installed. Put the RealESRGANx2-fp16-<width>x<height>.onnx files in " + Upscaling.DirectMlTileModel.ModelsFolders[^1] + " (see tools/upscale-bench).";

        foreach (var ext in types.AllExtensions)
        {
            var box = new CheckBox { Content = ext, IsChecked = types.IsEnabled(ext), Margin = new Thickness(0, 0, 0, 4) };
            _typeBoxes[ext] = box;
            FileTypesPanel.Children.Add(box);
        }
    }

    private async void OnBrowsePictures(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose the startup folder" };
        string typed = PicturesPath.Text;
        if (await Task.Run(() => Directory.Exists(typed))) dlg.InitialDirectory = typed;   // off the UI thread: may be a dead share
        if (dlg.ShowDialog(this) == true)
        {
            PicturesPath.Text = dlg.FolderName;
            StartPictures.IsChecked = true;
        }
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        // validate first, so an error leaves everything unchanged
        if (!PreferencesInput.TryParseSeconds(AutoSeconds.Text, CultureInfo.CurrentCulture, out double seconds))
        {
            MessageBox.Show(this, PreferencesInput.SecondsError, "Preferences",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            AutoSeconds.Focus();
            return;
        }
        if (!PreferencesInput.ColorsValid(BackgroundColor.Text, TransparentColor.Text))
        {
            MessageBox.Show(this, PreferencesInput.ColorError, "Preferences",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var culture = CultureInfo.CurrentCulture;
        double halve = 0, window = 0, fallback = 0, lead = 0, lockAt = 0, release = 0;
        (TextBox Box, string Name, double Min, double Max, Action<double> Set)[] beatFields =
        [
            (BeatHalve, "Halve tempos above", 60, 300, v => halve = v),
            (BeatWindow, "Average the tempo over", 5, 30, v => window = v),
            (BeatFallback, "Without a beat, advance every", 0.1, 30, v => fallback = v),
            (BeatLead, "Change slides earlier by", -500, 500, v => lead = v),
            (BeatLock, "Lock when confidence reaches", 0.01, 1, v => lockAt = v),
            (BeatRelease, "Release when it drops below", 0.01, 1, v => release = v),
        ];
        foreach (var (box, name, min, max, set) in beatFields)
        {
            if (!PreferencesInput.TryParseInRange(box.Text, culture, min, max, out double v))
            {
                MessageBox.Show(this, PreferencesInput.RangeError(name, min, max, culture), "Preferences",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                box.Focus();
                return;
            }
            set(v);
        }
        if (release > lockAt)
        {
            MessageBox.Show(this, PreferencesInput.BeatConfidenceError, "Preferences", MessageBoxButton.OK, MessageBoxImage.Warning);
            BeatRelease.Focus();
            return;
        }

        _settings.StartupOption = StartPictures.IsChecked == true ? StartupFolder.PicturesFolder : StartupFolder.LastFolder;
        _settings.PicturesFolderPath = PicturesPath.Text.Trim();
        _settings.AutoRotateByOrientationTag = AutoRotate.IsChecked == true;
        _settings.PreserveModifiedDateOnEdit = PreserveModDate.IsChecked == true;
        _settings.OpenFilesDoSlideshow = OpenDoSlideshow.IsChecked == true;
        _settings.StartupSlideshowSubfolders = OpenSubfolders.IsChecked == true;

        if (SortFieldBox.SelectedItem is ComboBoxItem { Tag: SortField field })
            _settings.SortOrder = new SortOrder(field, SortDescendingBox.IsChecked == true);
        _settings.ShowFilenames = ShowFilenames.IsChecked == true;
        _settings.IncludeSubfolders = IncludeSubfolders.IsChecked == true;
        _settings.Archives = ShowArchives.IsChecked == true;
        _settings.SlowArchives = SlowArchives.IsChecked == true;
        _settings.IncludeSubfoldersMode = SubfoldersAlways.IsChecked == true ? SubfolderMode.Always : SubfolderMode.ResetOnNewTree;
        _settings.InfoPanelVisible = InfoPanel.IsChecked == true;
        _settings.InfoPanelMoreExif = MoreExif.IsChecked == true;

        _settings.SlideshowDefaultFullScreen = FullScreen.IsChecked == true;
        _settings.SlideshowAutoAdvance = AutoAdvance.IsChecked == true;
        _settings.SlideshowAutoAdvanceSeconds = seconds;
        _settings.SlideshowLoop = Loop.IsChecked == true;
        _settings.SlideshowRandom = RandomOrder.IsChecked == true;
        _settings.RerandomizeOnLoop = Rerandomize.IsChecked == true;
        _settings.SuppressLoopIndicator = SuppressLoop.IsChecked == true;
        _settings.SlideshowScaleUp = ScaleUp.IsChecked == true;
        _settings.SlideshowActualSize = ActualSize.IsChecked == true;
        _settings.SlideshowWindowFitToImage = FitWindow.IsChecked == true;
        _settings.SlideshowPlayGifs = PlayGifs.IsChecked == true;
        _settings.SlideshowGifsFinish = GifsFinish.IsChecked == true;
        _settings.SlideshowBackgroundColor = BackgroundColor.Text.Trim();
        _settings.TransparentImageBackgroundColor = TransparentColor.Text.Trim();

        double upMinGain = 0, upMaxMp = 0, upAhead = 0, upCache = 0, upFade = 0, upWait = 0;
        (TextBox Box, string Name, double Min, double Max, Action<double> Set)[] upFields =
        [
            (UpMinGain, "Only if enlarged at least", 1, 4, v => upMinGain = v),
            (UpMaxMp, "Skip pictures bigger than", 0.25, 50, v => upMaxMp = v),
            (UpAhead, "Upscale ahead", 0, 30, v => upAhead = Math.Round(v)),
            (UpCache, "Cache size", 50, 20000, v => upCache = Math.Round(v)),
            (UpFadeMs, "Fade length", 0, 3000, v => upFade = Math.Round(v)),
            (UpWaitMs, "Longest wait for an upscale", 0, 30000, v => upWait = Math.Round(v)),
        ];
        foreach (var (box, name, min, max, set) in upFields)
        {
            if (!PreferencesInput.TryParseInRange(box.Text, culture, min, max, out double v))
            {
                MessageBox.Show(this, PreferencesInput.RangeError(name, min, max, culture), "Preferences",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                box.Focus();
                return;
            }
            set(v);
        }

        _settings.UpscaleEnabled = UpEnabled.IsChecked == true;
        _settings.UpscaleMode = UpWait.IsChecked == true ? UpscaleMode.WaitForIt : UpscaleMode.FadeIn;
        _settings.UpscaleIndicator = UpIndicator.IsChecked == true;
        _settings.UpscaleMinGain = upMinGain;
        _settings.UpscaleMaxMegapixels = upMaxMp;
        _settings.UpscaleAhead = (int)upAhead;
        _settings.UpscaleCacheMegabytes = (int)upCache;
        _settings.UpscaleFadeMs = (int)upFade;
        _settings.UpscaleWaitMs = (int)upWait;

        _settings.BeatHalveAboveBpm = halve;
        _settings.BeatWindowSeconds = window;
        _settings.BeatFallbackSeconds = fallback;
        _settings.BeatLeadMs = lead;
        _settings.BeatLockConfidence = lockAt;
        _settings.BeatReleaseConfidence = release;
        _settings.BeatShowDebug = BeatDebug.IsChecked == true;

        foreach (var (ext, box) in _typeBoxes)
        {
            bool enabled = box.IsChecked == true;
            if (enabled != _types.IsEnabled(ext))
            {
                _types.SetEnabled(ext, enabled);
                FileTypesChanged = true;
            }
        }
        _settings.IgnoredFileTypes = _types.DisabledExtensions.ToList();

        DialogResult = true;
    }
}

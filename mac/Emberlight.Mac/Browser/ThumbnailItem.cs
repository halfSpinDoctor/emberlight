using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>A decoded thumbnail plus what <see cref="ImageInfo"/> knows about its file.</summary>
internal sealed record LoadedImage(CGImage Bitmap, ImageInfo Info);

/// <summary>One grid cell's view-model - the Mac equivalent of Windows' ThumbnailItem. Implements
/// <see cref="IThumbnailSlot"/> so <see cref="ThumbnailScheduler{TItem,TImage}"/> can drive it directly.</summary>
internal sealed class ThumbnailItem : IThumbnailSlot
{
    public string Path { get; }
    public bool IsLoaded { get; private set; }
    public bool IsQueued { get; set; }
    public int WantedStamp { get; set; }
    public int Generation { get; set; }
    public LoadedImage? Loaded { get; private set; }

    public ThumbnailItem(string path) => Path = path;

    public void SetLoaded(LoadedImage? image)
    {
        Loaded = image;
        IsLoaded = true;
    }

    /// <summary>Drops the decoded bitmap so it can be decoded again (file changed, size changed, scrolled away).</summary>
    public void ResetThumbnail()
    {
        Loaded = null;
        IsLoaded = false;
    }
}

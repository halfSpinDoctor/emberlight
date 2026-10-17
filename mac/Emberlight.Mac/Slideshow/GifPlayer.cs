using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// Plays a <see cref="GifAnimation"/> - the Mac equivalent of Windows' GifPlayer. Drives a <see cref="GifCompositor"/>
/// with a self-rescheduling <see cref="NSTimer"/> (each tick re-arms its own interval to the delay of the frame it
/// just drew, rather than running on a fixed cadence - same technique as Windows' DispatcherTimer-based player).
/// </summary>
internal sealed class GifPlayer : IDisposable
{
    private readonly GifAnimation _animation;
    private readonly GifCompositor _compositor;
    private readonly Action<CGImage> _onFrame;
    private NSTimer? _timer;

    public GifPlayer(GifAnimation animation, Action<CGImage> onFrame)
    {
        _animation = animation;
        _compositor = new GifCompositor(animation);
        _onFrame = onFrame;
    }

    /// <summary>Paints the first frame immediately, then schedules the rest.</summary>
    public void Start()
    {
        _onFrame(CurrentImage());
        ScheduleNext();
    }

    private CGImage CurrentImage() => GifPixelConversion.ToCGImage(_compositor.Canvas, _animation.Width, _animation.Height);

    private void ScheduleNext()
    {
        _timer = NSTimer.CreateScheduledTimer(_compositor.CurrentFrame.Delay, _ =>
        {
            _compositor.Advance();
            _onFrame(CurrentImage());
            ScheduleNext();
        });
    }

    public void Dispose()
    {
        _timer?.Invalidate();
        _timer = null;
    }
}

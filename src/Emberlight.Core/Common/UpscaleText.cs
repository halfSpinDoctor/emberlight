namespace Emberlight.Core;

/// <summary>The upscale service's counters, for the slideshow's info overlay.</summary>
public readonly record struct UpscaleStats(int TimedJobs, double AverageJobMs, double AverageTileMs, double LastJobMs, int LastJobTiles,
    int JobsDone, int JobsFailed, int Pending, int CacheCount, long CacheBytes);

/// <summary>What the info overlay (I) says about AI upscaling.</summary>
public static class UpscaleText
{
    /// <summary>The lines added under the file info: what happened to the slide on screen and how the upscaler is doing. Empty when
    /// upscaling is switched off. <paramref name="slideState"/> is the slide's own state ("shown (cached)", "pending...", "N/A (&lt; 2x)"...).</summary>
    public static string Lines(bool enabled, bool available, string slideState, UpscaleStats s)
    {
        if (!enabled) return "";
        string line = $"\n\nUpscale: {slideState}";   // a blank line sets it apart from the file info above
        if (!available) return line;
        string times = s.TimedJobs == 0
            ? "none yet"
            : $"average {s.AverageJobMs:0} ms ({s.AverageTileMs:0} ms/tile) | last {s.LastJobMs:0} ms ({s.LastJobMs / Math.Max(s.LastJobTiles, 1):0} ms/tile, {s.LastJobTiles} tiles)";
        return line + $"\nUpscaler: {times}\n          done {s.JobsDone}, failed {s.JobsFailed}, queued {s.Pending}   " +
               $"cache {s.CacheCount} files, {s.CacheBytes / 1048576.0:0} MB";
    }

    /// <summary>How far the look-ahead is done, 0 to 1, for the indicator's pie: full when nothing waits for the upscaler, empty when as many
    /// pictures wait (the one being made included) as the look-ahead holds (the slide on screen plus <paramref name="ahead"/>).</summary>
    public static double QueueFill(int pending, int ahead) => Math.Clamp(1 - pending / (double)(ahead + 1), 0, 1);
}

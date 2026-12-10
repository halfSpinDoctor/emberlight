using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Emberlight.Mac;

/// <summary>What the model server publishes at <see cref="MacSettings.ModelDownloadUrl"/>: a small JSON file listing the models (one zipped
/// <c>.mlpackage</c> each, next to the manifest or anywhere on the same host) with their SHA-256 hashes. Example:
/// <code>{ "version": 1, "files": [ { "name": "RealESRGANx2-W8A8-256x256.mlpackage", "url": "RealESRGANx2-W8A8-256x256.mlpackage.zip", "sha256": "…", "size": 12345678 } ] }</code>
/// A zip is made with <c>ditto -c -k --keepParent X.mlpackage X.mlpackage.zip</c>, so it contains the package folder itself.</summary>
internal sealed class ModelManifest
{
    public int Version { get; set; }
    public List<ModelManifestFile> Files { get; set; } = new();
}

internal sealed class ModelManifestFile
{
    /// <summary>The package's folder name as the app wants it, e.g. RealESRGANx2-W8A8-256x256.mlpackage (see <see cref="AppPaths.UpscaleModelPath"/>).</summary>
    public string Name { get; set; } = "";
    /// <summary>Where the zip is; relative to the manifest's address or absolute (on the same host).</summary>
    public string Url { get; set; } = "";
    /// <summary>SHA-256 of the zip file, in hex.</summary>
    public string Sha256 { get; set; } = "";
    /// <summary>Size of the zip in bytes (optional; gives the progress figure and caps the download).</summary>
    public long Size { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ModelManifest))]
internal sealed partial class ModelManifestJsonContext : JsonSerializerContext
{
}

/// <summary>A download that cannot go on; the message is fit to show the user.</summary>
internal sealed class ModelInstallException : Exception
{
    public ModelInstallException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Downloads the upscaling models from the user's own server into the Models folder. No AppKit in here, so it is unit tested.
/// Everything is downloaded and checked before anything in the folder is touched, so a failed or cancelled run changes nothing.</summary>
internal static class ModelInstaller
{
    public const int MaxManifestBytes = 1 << 20;
    public const long MaxFileBytes = 2L << 30;

    /// <summary>Checks the address typed into mac-settings.json: https, or plain http only for this machine (testing a local server).</summary>
    public static bool TryParseUrl(string? text, out Uri url, out string error)
    {
        url = null!;
        error = "";
        string t = (text ?? "").Trim();
        if (t.Length == 0) { error = "No download URL is set."; return false; }
        if (!Uri.TryCreate(t, UriKind.Absolute, out var u) || u.Host.Length == 0) { error = "The download URL is not a web address."; return false; }
        if (u.Scheme != Uri.UriSchemeHttps && !(u.Scheme == Uri.UriSchemeHttp && u.IsLoopback)) { error = "The download URL must start with https://."; return false; }
        url = u;
        return true;
    }

    /// <summary>Parses the manifest and keeps only the files the app wants (<paramref name="wantedNames"/>), each checked and resolved to an address.</summary>
    public static List<(ModelManifestFile File, Uri Url)> Select(string manifestJson, Uri manifestUrl, IReadOnlyCollection<string> wantedNames)
    {
        ModelManifest? manifest;
        try { manifest = JsonSerializer.Deserialize(manifestJson, ModelManifestJsonContext.Default.ModelManifest); }
        catch (JsonException ex) { throw new ModelInstallException("The model list on the server is not valid JSON.", ex); }
        if (manifest == null) throw new ModelInstallException("The model list on the server is empty.");

        var chosen = new List<(ModelManifestFile, Uri)>();
        foreach (var f in manifest.Files)
        {
            if (!wantedNames.Contains(f.Name)) continue;   // anything else, including odd names like "../x", is ignored
            if (chosen.Any(c => c.Item1.Name == f.Name)) continue;
            if (f.Sha256.Length != 64 || !f.Sha256.All(Uri.IsHexDigit)) throw new ModelInstallException($"{f.Name}: the model list has no valid SHA-256 hash.");
            if (f.Size < 0 || f.Size > MaxFileBytes) throw new ModelInstallException($"{f.Name}: the size in the model list is out of range.");
            if (!Uri.TryCreate(manifestUrl, f.Url, out var url)) throw new ModelInstallException($"{f.Name}: the file address in the model list is not valid.");
            if (!SameOrigin(manifestUrl, url)) throw new ModelInstallException($"{f.Name}: the file is on another server than the model list; that is not allowed.");
            chosen.Add((f, url));
        }
        if (chosen.Count == 0) throw new ModelInstallException("The server's model list has none of the models this version of Emberlight uses.");
        return chosen;
    }

    private static bool SameOrigin(Uri a, Uri b) =>
        a.Scheme == b.Scheme && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;

    /// <summary>Downloads and installs the wanted models; returns the names installed. Throws <see cref="ModelInstallException"/> (a message for the user)
    /// or <see cref="OperationCanceledException"/>. <paramref name="extract"/> unpacks a zip into a folder (<see cref="DittoExtract"/> on the Mac).</summary>
    public static async Task<IReadOnlyList<string>> InstallAsync(Uri manifestUrl, string modelsFolder, IReadOnlyCollection<string> wantedNames,
        HttpClient http, Func<string, string, CancellationToken, Task> extract, IProgress<string>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(modelsFolder);
        SweepOldWorkFolders(modelsFolder);

        progress?.Report("Reading the model list…");
        string manifestJson = await ReadManifestAsync(http, manifestUrl, ct);
        var files = Select(manifestJson, manifestUrl, wantedNames);

        string work = Path.Combine(modelsFolder, WorkPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var staged = new List<(string Name, string Folder)>();
            for (int i = 0; i < files.Count; i++)
            {
                var (file, url) = files[i];
                string label = $"{file.Name} ({i + 1} of {files.Count})";
                string zip = Path.Combine(work, $"{i}.zip");
                await DownloadAsync(http, url, manifestUrl, zip, file, p => progress?.Report($"Downloading {label}: {p:P0}"), ct);

                progress?.Report($"Unpacking {label}…");
                string dir = Path.Combine(work, $"x{i}");
                Directory.CreateDirectory(dir);
                await extract(zip, dir, ct);
                File.Delete(zip);
                var top = Directory.GetFileSystemEntries(dir);
                if (top.Length != 1 || !Directory.Exists(Path.Combine(dir, file.Name)) || Path.GetFileName(top[0]) != file.Name)
                    throw new ModelInstallException($"{file.Name}: the zip does not contain just that package folder.");
                staged.Add((file.Name, Path.Combine(dir, file.Name)));
            }

            // Everything arrived and checked out: now replace what is installed (and the compiled copy made from the old package).
            foreach (var (name, folder) in staged)
            {
                string target = Path.Combine(modelsFolder, name);
                string compiled = Path.ChangeExtension(target, ".mlmodelc");
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                if (Directory.Exists(compiled)) Directory.Delete(compiled, recursive: true);
                Directory.Move(folder, target);
            }
            return staged.Select(s => s.Name).ToList();
        }
        catch (IOException ex) when (ex is not FileNotFoundException)
        {
            throw new ModelInstallException("Could not write the models: " + ex.Message, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ModelInstallException("Could not write the models: " + ex.Message, ex);
        }
        finally
        {
            TryDelete(work);
        }
    }

    private const string WorkPrefix = ".download-";

    private static void SweepOldWorkFolders(string modelsFolder)
    {
        foreach (string d in Directory.GetDirectories(modelsFolder, WorkPrefix + "*")) TryDelete(d);   // left by a crashed run
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a leftover folder is swept next time */ }
    }

    private static async Task<string> ReadManifestAsync(HttpClient http, Uri url, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            CheckResponse(resp, url, url);
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int n;
            while ((n = await stream.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, n);
                if (buffer.Length > MaxManifestBytes) throw new ModelInstallException("The model list on the server is too large.");
            }
            return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (HttpRequestException ex)
        {
            throw new ModelInstallException("Could not reach the model server: " + ex.Message, ex);
        }
    }

    private static void CheckResponse(HttpResponseMessage resp, Uri asked, Uri manifestUrl)
    {
        if (!resp.IsSuccessStatusCode) throw new ModelInstallException($"The server answered {(int)resp.StatusCode} for {asked.AbsolutePath}.");
        var final = resp.RequestMessage?.RequestUri;
        if (final != null && !SameOrigin(manifestUrl, final)) throw new ModelInstallException("The server redirected to another host; that is not allowed.");
    }

    private static async Task DownloadAsync(HttpClient http, Uri url, Uri manifestUrl, string path, ModelManifestFile file, Action<double> progress, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            CheckResponse(resp, url, manifestUrl);
            long limit = file.Size > 0 ? file.Size : MaxFileBytes;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var input = await resp.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var chunk = new byte[81920];
                int n;
                while ((n = await input.ReadAsync(chunk, ct)) > 0)
                {
                    total += n;
                    if (total > limit) throw new ModelInstallException($"{file.Name}: the download is larger than the model list says.");
                    hash.AppendData(chunk, 0, n);
                    await output.WriteAsync(chunk.AsMemory(0, n), ct);
                    if (file.Size > 0) progress((double)total / file.Size);
                }
            }
            if (file.Size > 0 && total != file.Size) throw new ModelInstallException($"{file.Name}: the download is smaller than the model list says.");
            if (!string.Equals(Convert.ToHexString(hash.GetHashAndReset()), file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new ModelInstallException($"{file.Name}: the download is damaged (its SHA-256 hash does not match the model list).");
        }
        catch (HttpRequestException ex)
        {
            throw new ModelInstallException($"{file.Name}: the download failed: " + ex.Message, ex);
        }
    }

    /// <summary>Unpacks a zip with macOS's own <c>ditto</c>.</summary>
    public static async Task DittoExtract(string zip, string destination, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("/usr/bin/ditto") { RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add("-x");
        psi.ArgumentList.Add("-k");
        psi.ArgumentList.Add(zip);
        psi.ArgumentList.Add(destination);
        using var process = Process.Start(psi) ?? throw new ModelInstallException("Could not start ditto to unpack the model.");
        try
        {
            string err = await process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new ModelInstallException("Could not unpack the model: " + err.Trim());
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
            throw;
        }
    }
}

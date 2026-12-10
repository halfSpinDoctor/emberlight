using System.Net;
using System.Security.Cryptography;
using System.Text;
using Emberlight.Mac;

namespace Emberlight.Mac.Tests;

internal static class ModelDownloadTests
{
    private const string Name = "RealESRGANx2-W8A8-256x256.mlpackage";
    private static readonly Uri Manifest = new("https://models.example.com/emberlight/models.json");

    /// <summary>Answers requests from a dictionary of address -> (status, body); anything else is a 404.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public readonly Dictionary<string, (HttpStatusCode Status, byte[] Body)> Pages = new();
        public readonly List<string> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.ToString());
            ct.ThrowIfCancellationRequested();
            var (status, body) = Pages.TryGetValue(request.RequestUri!.ToString(), out var p) ? p : (HttpStatusCode.NotFound, Array.Empty<byte>());
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body), RequestMessage = request });
        }
    }

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static string ManifestJson(params (string Name, string Url, string Sha, long Size)[] files) =>
        "{ \"version\": 1, \"files\": [" + string.Join(",", files.Select(f =>
            $"{{ \"name\": \"{f.Name}\", \"url\": \"{f.Url}\", \"sha256\": \"{f.Sha}\", \"size\": {f.Size} }}")) + "] }";

    /// <summary>Stands in for ditto: "unpacks" any zip into a package folder named by <paramref name="content"/>.</summary>
    private static Func<string, string, CancellationToken, Task> FakeExtract(string folderName = Name, string extraTopLevel = "")
        => (zip, dest, _) =>
        {
            string pkg = Path.Combine(dest, folderName);
            Directory.CreateDirectory(pkg);
            File.WriteAllText(Path.Combine(pkg, "Manifest.json"), "new:" + File.ReadAllText(zip));
            if (extraTopLevel.Length > 0) File.WriteAllText(Path.Combine(dest, extraTopLevel), "x");
            return Task.CompletedTask;
        };

    private static (FakeServer Server, HttpClient Http) Setup(byte[] zip, string? sha = null, long? size = null, string? manifestJson = null)
    {
        var server = new FakeServer();
        server.Pages[Manifest.ToString()] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(
            manifestJson ?? ManifestJson((Name, Name + ".zip", sha ?? Sha(zip), size ?? zip.Length))));
        server.Pages["https://models.example.com/emberlight/" + Name + ".zip"] = (HttpStatusCode.OK, zip);
        return (server, new HttpClient(server));
    }

    private static Task<IReadOnlyList<string>> Install(HttpClient http, string folder, Func<string, string, CancellationToken, Task>? extract = null,
        IProgress<string>? progress = null, CancellationToken ct = default)
        => ModelInstaller.InstallAsync(Manifest, folder, new[] { Name }, http, extract ?? FakeExtract(), progress, ct);

    private static async Task<ModelInstallException> Fails(Task<IReadOnlyList<string>> task)
    {
        try { await task; }
        catch (ModelInstallException ex) { return ex; }
        throw new Exception("expected a ModelInstallException");
    }

    public static void Run()
    {
        T.Group("ModelInstaller");
        string root = Path.Combine(Path.GetTempPath(), "emberlight-models-" + Guid.NewGuid().ToString("N"));
        string Fresh() { string d = Path.Combine(root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }
        try
        {
            T.Run("URL: empty is refused, https accepted, plain http only for this machine", () =>
            {
                T.True(!ModelInstaller.TryParseUrl("", out _, out string e1) && e1.Contains("No download URL"));
                T.True(!ModelInstaller.TryParseUrl("   ", out _, out _));
                T.True(ModelInstaller.TryParseUrl("  https://example.com/models.json ", out var u, out _) && u.Host == "example.com");
                T.True(!ModelInstaller.TryParseUrl("http://example.com/models.json", out _, out string e2) && e2.Contains("https"));
                T.True(ModelInstaller.TryParseUrl("http://localhost:8080/models.json", out _, out _));
                T.True(ModelInstaller.TryParseUrl("http://127.0.0.1/models.json", out _, out _));
                T.True(!ModelInstaller.TryParseUrl("ftp://example.com/m.json", out _, out _));
                T.True(!ModelInstaller.TryParseUrl("not a url", out _, out _));
            });

            T.Run("installs, replaces an old package and deletes its compiled copy", () =>
            {
                string folder = Fresh();
                Directory.CreateDirectory(Path.Combine(folder, Name));
                File.WriteAllText(Path.Combine(folder, Name, "Manifest.json"), "old");
                Directory.CreateDirectory(Path.Combine(folder, "RealESRGANx2-W8A8-256x256.mlmodelc"));
                var (server, http) = Setup(Encoding.UTF8.GetBytes("zipbytes"));
                var done = new List<string>();
                var installed = Install(http, folder, progress: new Progress<string>(done.Add)).GetAwaiter().GetResult();
                T.SeqEq(new[] { Name }, installed);
                T.Eq("new:zipbytes", File.ReadAllText(Path.Combine(folder, Name, "Manifest.json")));
                T.True(!Directory.Exists(Path.Combine(folder, "RealESRGANx2-W8A8-256x256.mlmodelc")), "stale compiled model kept");
                T.SeqEq(new[] { Name }, Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).ToList());   // no work folder or zip left
            });

            T.Run("a wrong hash installs nothing and leaves the old package alone", () =>
            {
                string folder = Fresh();
                Directory.CreateDirectory(Path.Combine(folder, Name));
                File.WriteAllText(Path.Combine(folder, Name, "Manifest.json"), "old");
                var (_, http) = Setup(Encoding.UTF8.GetBytes("zipbytes"), sha: new string('0', 64));
                var ex = Fails(Install(http, folder)).GetAwaiter().GetResult();
                T.True(ex.Message.Contains("SHA-256"), ex.Message);
                T.Eq("old", File.ReadAllText(Path.Combine(folder, Name, "Manifest.json")));
                T.Eq(1, Directory.GetFileSystemEntries(folder).Length);
            });

            T.Run("a download bigger or smaller than the listed size is refused", () =>
            {
                var zip = Encoding.UTF8.GetBytes("zipbytes");
                foreach (long wrong in new long[] { zip.Length - 1, zip.Length + 1 })
                {
                    string folder = Fresh();
                    var (_, http) = Setup(zip, size: wrong);
                    Fails(Install(http, folder)).GetAwaiter().GetResult();
                    T.True(!Directory.Exists(Path.Combine(folder, Name)));
                }
            });

            T.Run("only the files the app wants are taken; odd names in the list are ignored", () =>
            {
                string folder = Fresh();
                var zip = Encoding.UTF8.GetBytes("z");
                string json = ManifestJson(("../evil.mlpackage", "evil.zip", Sha(zip), 1), (Name, Name + ".zip", Sha(zip), zip.Length), ("Other.mlpackage", "o.zip", Sha(zip), 1));
                var (server, http) = Setup(zip, manifestJson: json);
                T.SeqEq(new[] { Name }, Install(http, folder).GetAwaiter().GetResult());
                T.True(!server.Requests.Any(r => r.Contains("evil") || r.Contains("o.zip")), "fetched a file nobody asked for");
                T.True(!Directory.Exists(Path.Combine(Path.GetDirectoryName(folder)!, "evil.mlpackage")));
            });

            T.Run("a list without any wanted model is an error", () =>
            {
                var (_, http) = Setup(new byte[] { 1 }, manifestJson: ManifestJson(("Other.mlpackage", "o.zip", new string('a', 64), 1)));
                T.True(Fails(Install(http, Fresh())).GetAwaiter().GetResult().Message.Contains("none of the models"));
            });

            T.Run("a file on another host is refused (no request is made for it)", () =>
            {
                var zip = new byte[] { 1 };
                var (server, http) = Setup(zip, manifestJson: ManifestJson((Name, "https://evil.example.org/x.zip", Sha(zip), 1)));
                T.True(Fails(Install(http, Fresh())).GetAwaiter().GetResult().Message.Contains("another server"));
                T.True(!server.Requests.Any(r => r.Contains("evil.example.org")));
            });

            T.Run("bad manifest hash text, bad JSON, 404 and a missing server give messages", () =>
            {
                var (_, badHash) = Setup(new byte[] { 1 }, manifestJson: ManifestJson((Name, "a.zip", "xyz", 1)));
                T.True(Fails(Install(badHash, Fresh())).GetAwaiter().GetResult().Message.Contains("SHA-256"));
                var (_, badJson) = Setup(new byte[] { 1 }, manifestJson: "{ not json");
                T.True(Fails(Install(badJson, Fresh())).GetAwaiter().GetResult().Message.Contains("JSON"));
                var gone = new HttpClient(new FakeServer());   // everything 404
                T.True(Fails(Install(gone, Fresh())).GetAwaiter().GetResult().Message.Contains("404"));
            });

            T.Run("a zip that holds more than the package folder is refused", () =>
            {
                string folder = Fresh();
                var (_, http) = Setup(Encoding.UTF8.GetBytes("z"));
                Fails(Install(http, folder, FakeExtract(extraTopLevel: "stray.txt"))).GetAwaiter().GetResult();
                Fails(Install(http, folder, FakeExtract(folderName: "Wrong.mlpackage"))).GetAwaiter().GetResult();
                T.Eq(0, Directory.GetFileSystemEntries(folder).Length);
            });

            T.Run("cancelling changes nothing", () =>
            {
                string folder = Fresh();
                var (_, http) = Setup(Encoding.UTF8.GetBytes("z"));
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                bool cancelled = false;
                try { Install(http, folder, ct: cts.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { cancelled = true; }
                T.True(cancelled);
                T.Eq(0, Directory.GetFileSystemEntries(folder).Length);
            });

            T.Run("work folders left by a crashed run are swept", () =>
            {
                string folder = Fresh();
                Directory.CreateDirectory(Path.Combine(folder, ".download-deadbeef", "x"));
                var (_, http) = Setup(Encoding.UTF8.GetBytes("z"));
                Install(http, folder).GetAwaiter().GetResult();
                T.True(!Directory.Exists(Path.Combine(folder, ".download-deadbeef")));
            });
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}

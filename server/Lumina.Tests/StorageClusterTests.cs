extern alias ComputeAsm;
extern alias StorageAsm;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Storage.Core;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Lumina.Tests;

[Collection("ClusterE2E")]
public class StorageClusterTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"lumina_storage_test_{Guid.NewGuid():N}");

    public StorageClusterTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void StoragePathGuard_And_SignedTokens_EnforceSecurity()
    {
        var mediaRoot = Path.Combine(_tempRoot, "Media");
        var siblingRoot = Path.Combine(_tempRoot, "Media2");
        var managedOut = Path.Combine(_tempRoot, "Upscaled");
        Directory.CreateDirectory(mediaRoot);
        Directory.CreateDirectory(siblingRoot);
        Directory.CreateDirectory(managedOut);

        var roRoot = Path.Combine(_tempRoot, "ReadOnlyLib");
        Directory.CreateDirectory(roRoot);

        var roots = new List<StorageShareRootDto>
        {
            new("1", "Movies", mediaRoot, ReadOnly: false, null, null),
            new("2", "Archive", roRoot, ReadOnly: true, null, null)
        };

        // Sibling prefix confusion attack (Media2 must NOT match Media)
        Assert.False(StoragePathGuard.IsWithinDirectory(Path.Combine(siblingRoot, "secret.mkv"), mediaRoot));
        Assert.False(StoragePathGuard.IsAllowedReadPath(Path.Combine(siblingRoot, "secret.mkv"), roots, managedOut));

        // Traversal inside Child combine throws
        Assert.Throws<UnauthorizedAccessException>(() => StoragePathGuard.CombineSafeChildPath(mediaRoot, @"..\..\Windows\win.ini"));

        // Read-only enforcement
        var archiveFile = Path.Combine(roRoot, "old.mkv");
        Assert.True(StoragePathGuard.IsAllowedReadPath(archiveFile, roots, managedOut));
        Assert.False(StoragePathGuard.IsAllowedWritePath(archiveFile, roots, managedOut));
        Assert.True(StoragePathGuard.IsAllowedWritePath(Path.Combine(managedOut, "out.mp4"), roots, managedOut));

        // Signed tokens scope + path + expiry check
        const string key = "TestStorageKey_9988";
        var fileA = Path.Combine(mediaRoot, "Movie.mp4");
        var fileB = Path.Combine(mediaRoot, "Other.mp4");
        var readTok = StorageTokenSigner.CreateToken(key, fileA, "read", TimeSpan.FromMinutes(10));

        Assert.True(StorageTokenSigner.ValidateToken(key, readTok, fileA, "read"));
        Assert.False(StorageTokenSigner.ValidateToken(key, readTok, fileA, "write"));
        Assert.False(StorageTokenSigner.ValidateToken(key, readTok, fileB, "read"));
        Assert.False(StorageTokenSigner.ValidateToken("WrongKey", readTok, fileA, "read"));

        var expired = StorageTokenSigner.CreateToken(key, fileA, "read", TimeSpan.FromSeconds(-5));
        Assert.False(StorageTokenSigner.ValidateToken(key, expired, fileA, "read"));

        // BrowseDirectory shortcuts + video preview + CreateSubdirectory guards
        var subMedia = Path.Combine(mediaRoot, "Anime");
        Directory.CreateDirectory(subMedia);
        File.WriteAllBytes(Path.Combine(subMedia, "Ep01.mp4"), [0]);

        var rootBrowse = StorageMediaInspector.BrowseDirectory(null, roots);
        Assert.NotNull(rootBrowse.Shortcuts);
        Assert.Equal(2, rootBrowse.Shortcuts!.Count);

        var mediaBrowse = StorageMediaInspector.BrowseDirectory(mediaRoot, roots);
        var animeDir = Assert.Single(mediaBrowse.Directories, d => d.Name == "Anime");
        Assert.Equal(1, animeDir.VideoCount);

        var subBrowse = StorageMediaInspector.BrowseDirectory(subMedia, roots);
        Assert.Equal(1, subBrowse.CurrentVideoCount);
        Assert.Contains("Ep01.mp4", subBrowse.SampleVideos!);

        var created = StorageMediaInspector.CreateSubdirectory(mediaRoot, "CreatedSub", roots, managedOut);
        Assert.True(Directory.Exists(created.FullPath));
        Assert.Throws<ArgumentException>(() => StorageMediaInspector.CreateSubdirectory(mediaRoot, "../escape", roots, managedOut));
        Assert.Throws<UnauthorizedAccessException>(() => StorageMediaInspector.CreateSubdirectory(roRoot, "forbidden", roots, managedOut));
    }

    [Fact]
    public async Task StorageNode_EnforcesAuth_And_Sha256WriteVerification()
    {
        var shareDir = Path.Combine(_tempRoot, "share_auth");
        var outDir = Path.Combine(_tempRoot, "out_auth");
        Directory.CreateDirectory(shareDir);
        Directory.CreateDirectory(outDir);

        using var factory = new WebApplicationFactory<StorageAsm::Lumina.Storage.StorageAppMarker>().WithWebHostBuilder(b =>
        {
            b.UseSetting("LuminaStorage:DataDir", Path.Combine(_tempRoot, "st_data_auth"));
            b.UseSetting("LuminaStorage:ManagedOutputDir", outDir);
            b.UseSetting("LuminaStorage:InitialShareRoot", shareDir);
            b.UseSetting("LuminaStorage:DiscoveryUdpPort", "0");
            b.UseSetting("LuminaStorage:PairingKey", "SecretStorageKey123");
        });

        var client = factory.CreateClient();

        // Missing or wrong key -> 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/storage/telemetry")).StatusCode);
        using (var badReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/storage/telemetry"))
        {
            badReq.Headers.Add("X-Storage-Key", "Wrong");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(badReq)).StatusCode);
        }

        // Valid key -> 200 OK
        using (var okReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/storage/telemetry"))
        {
            okReq.Headers.Add("X-Storage-Key", "SecretStorageKey123");
            var okResp = await client.SendAsync(okReq);
            okResp.EnsureSuccessStatusCode();
            var tel = await okResp.Content.ReadFromJsonAsync<StorageTelemetryDto>(JsonOpts);
            Assert.NotNull(tel);
            Assert.True(tel!.Online);
            Assert.Equal(1, tel.ShareRootCount);
        }

        // Signed write with mismatched SHA-256 -> 400 BadRequest & no stray file
        var targetOut = Path.Combine(outDir, "tampered.mp4");
        var writeTok = StorageTokenSigner.CreateToken("SecretStorageKey123", targetOut, "write", TimeSpan.FromMinutes(10));
        using (var tamperReq = new HttpRequestMessage(
                   HttpMethod.Put,
                   $"/api/v1/storage/signed/write?path={Uri.EscapeDataString(targetOut)}&token={Uri.EscapeDataString(writeTok)}"))
        {
            tamperReq.Content = new ByteArrayContent([1, 2, 3, 4]);
            tamperReq.Headers.Add("X-Content-SHA256", new string('a', 64));
            var tamperResp = await client.SendAsync(tamperReq);
            Assert.Equal(HttpStatusCode.BadRequest, tamperResp.StatusCode);
            Assert.False(File.Exists(targetOut));
        }

        // Signed write with valid content -> 200 OK + readable via signed read token
        using (var goodReq = new HttpRequestMessage(
                   HttpMethod.Put,
                   $"/api/v1/storage/signed/write?path={Uri.EscapeDataString(targetOut)}&token={Uri.EscapeDataString(writeTok)}"))
        {
            goodReq.Content = new ByteArrayContent([10, 20, 30, 40]);
            var goodResp = await client.SendAsync(goodReq);
            goodResp.EnsureSuccessStatusCode();
            Assert.True(File.Exists(targetOut));
        }

        var readTok = StorageTokenSigner.CreateToken("SecretStorageKey123", targetOut, "read", TimeSpan.FromMinutes(10));
        var readResp = await client.GetAsync($"/api/v1/storage/signed/read?path={Uri.EscapeDataString(targetOut)}&token={Uri.EscapeDataString(readTok)}");
        readResp.EnsureSuccessStatusCode();
        Assert.Equal(new byte[] { 10, 20, 30, 40 }, await readResp.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task ThreeTier_Server_TwoStorageNodes_And_Compute_EndToEnd_Works()
    {
        var repoRoot = FindRepoRoot(AppContext.BaseDirectory)!;
        var ffmpegExe = Path.Combine(repoRoot, "tools", "ffmpeg", "ffmpeg.exe");
        var storageDll = typeof(StorageAsm::Lumina.Storage.StorageAppMarker).Assembly.Location;
        var computeDll = typeof(ComputeAsm::Lumina.Compute.ComputeAppMarker).Assembly.Location;
        var serverDll = typeof(Program).Assembly.Location;

        var st1Media = Path.Combine(_tempRoot, "st1_media");
        var st1Upscaled = Path.Combine(_tempRoot, "st1_upscaled");
        var st2Media = Path.Combine(_tempRoot, "st2_media");
        var st2Upscaled = Path.Combine(_tempRoot, "st2_upscaled");
        var srvUpscaled = Path.Combine(_tempRoot, "srv_upscaled");
        Directory.CreateDirectory(st1Media);
        Directory.CreateDirectory(st1Upscaled);
        Directory.CreateDirectory(st2Media);
        Directory.CreateDirectory(st2Upscaled);
        Directory.CreateDirectory(srvUpscaled);

        var clip1 = Path.Combine(st1Media, "AlphaMovie.mp4");
        var clip2 = Path.Combine(st2Media, "BetaMovie.mp4");

        foreach (var clip in new[] { clip1, clip2 })
        {
            var gen = await StorageProcessRunner.RunCaptureAsync(
                ffmpegExe,
                $"-y -f lavfi -i testsrc=duration=1.1:size=320x180:rate=24 -f lavfi -i sine=frequency=440:duration=1.1 -c:v libx264 -pix_fmt yuv420p -c:a aac \"{clip}\"",
                TimeSpan.FromSeconds(20));
            Assert.Equal(0, gen.ExitCode);
        }

        var st1Port = GetFreeTcpPort();
        var st2Port = GetFreeTcpPort();
        var cmpPort = GetFreeTcpPort();
        var srvPort = GetFreeTcpPort();

        var st1Url = $"http://127.0.0.1:{st1Port}";
        var st2Url = $"http://127.0.0.1:{st2Port}";
        var cmpUrl = $"http://127.0.0.1:{cmpPort}";
        var srvUrl = $"http://127.0.0.1:{srvPort}";

        const string st1Key = "StorageNodeKey1_AAA";
        const string st2Key = "StorageNodeKey2_BBB";
        const string cmpKey = "ComputeNodeKey_CCC";

        Process? st1Proc = null, st2Proc = null, cmpProc = null, srvProc = null;
        try
        {
            st1Proc = StartDotNetHost(
                storageDll,
                $"--urls {st1Url} --LuminaStorage:DataDir=\"{Path.Combine(_tempRoot, "st1_data")}\" --LuminaStorage:ManagedOutputDir=\"{st1Upscaled}\" --LuminaStorage:InitialShareRoot=\"{st1Media}\" --LuminaStorage:DiscoveryUdpPort=0 --LuminaStorage:PairingKey={st1Key}",
                repoRoot);

            st2Proc = StartDotNetHost(
                storageDll,
                $"--urls {st2Url} --LuminaStorage:DataDir=\"{Path.Combine(_tempRoot, "st2_data")}\" --LuminaStorage:ManagedOutputDir=\"{st2Upscaled}\" --LuminaStorage:InitialShareRoot=\"{st2Media}\" --LuminaStorage:DiscoveryUdpPort=0 --LuminaStorage:PairingKey={st2Key}",
                repoRoot);

            cmpProc = StartDotNetHost(
                computeDll,
                $"--urls {cmpUrl} --LuminaCompute:DataDir=\"{Path.Combine(_tempRoot, "cmp_data")}\" --LuminaCompute:DiscoveryUdpPort=0 --LuminaCompute:PairingKey={cmpKey}",
                repoRoot);

            srvProc = StartDotNetHost(
                serverDll,
                $"--urls {srvUrl} --Lumina:DataDir=\"{Path.Combine(_tempRoot, "srv_data")}\" --Lumina:ManagedOutputDir=\"{srvUpscaled}\" --Lumina:AdvertiseServerUrl={srvUrl} --Lumina:DiscoveryUdpPort=0 --Lumina:JwtSecret=ThreeTierDistributedStorageAndComputeTestSecretKey!",
                repoRoot);

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            await WaitForHttpReadyAsync(http, $"{srvUrl}/api/v1/auth/status", TimeSpan.FromSeconds(25));
            await WaitForHttpReadyWithKeyAsync(http, $"{st1Url}/api/v1/storage/telemetry", "X-Storage-Key", st1Key, TimeSpan.FromSeconds(25));
            await WaitForHttpReadyWithKeyAsync(http, $"{st2Url}/api/v1/storage/telemetry", "X-Storage-Key", st2Key, TimeSpan.FromSeconds(25));
            await WaitForHttpReadyWithKeyAsync(http, $"{cmpUrl}/api/v1/compute/telemetry", "X-Compute-Key", cmpKey, TimeSpan.FromSeconds(25));

            // 1. Setup admin
            var setupResp = await http.PostAsJsonAsync($"{srvUrl}/api/v1/auth/setup", new
            {
                username = "admin",
                displayName = "Admin",
                password = "StrongPass123!"
            });
            setupResp.EnsureSuccessStatusCode();
            var auth = await setupResp.Content.ReadFromJsonAsync<AuthResponse>(JsonOpts);
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.Token);

            // Disable SLM for fast deterministic scan, disable Compute local fallback to guarantee remote GPU execution
            (await http.PutAsJsonAsync($"{srvUrl}/api/v1/system/settings", new UpdateSettingsRequest(SlmEnabled: false))).EnsureSuccessStatusCode();
            (await http.PutAsJsonAsync($"{srvUrl}/api/v1/compute/settings", new UpdateComputeSettingsRequest(AllowLocalFallback: false))).EnsureSuccessStatusCode();

            // 2. Pair 2 Storage Nodes + 1 Compute Node
            var pairSt1 = await http.PostAsJsonAsync($"{srvUrl}/api/v1/storage-nodes",
                new CreateStorageNodeRequest("Storage Alpha", st1Url, st1Key, Priority: 1));
            pairSt1.EnsureSuccessStatusCode();
            var storage1 = (await pairSt1.Content.ReadFromJsonAsync<StorageNodeDto>(JsonOpts))!;

            var pairSt2 = await http.PostAsJsonAsync($"{srvUrl}/api/v1/storage-nodes",
                new CreateStorageNodeRequest("Storage Beta", st2Url, st2Key, Priority: 2));
            pairSt2.EnsureSuccessStatusCode();
            var storage2 = (await pairSt2.Content.ReadFromJsonAsync<StorageNodeDto>(JsonOpts))!;

            var pairCmp = await http.PostAsJsonAsync($"{srvUrl}/api/v1/compute/nodes",
                new CreateComputeNodeRequest("Remote GPU", cmpUrl, cmpKey, Priority: 1, EnableSlm: false));
            pairCmp.EnsureSuccessStatusCode();

            // 3. Create one library on Storage Alpha and one on Storage Beta -> zero conflict!
            var lib1Resp = await http.PostAsJsonAsync($"{srvUrl}/api/v1/libraries",
                new CreateLibraryRequest("Movies Alpha", st1Media, LibraryType.Movies, StorageNodeId: storage1.Id));
            lib1Resp.EnsureSuccessStatusCode();
            var lib1 = (await lib1Resp.Content.ReadFromJsonAsync<LibraryDto>(JsonOpts))!;
            Assert.Equal("Storage Alpha", lib1.StorageNodeName);

            var lib2Resp = await http.PostAsJsonAsync($"{srvUrl}/api/v1/libraries",
                new CreateLibraryRequest("Movies Beta", st2Media, LibraryType.Movies, StorageNodeId: storage2.Id));
            lib2Resp.EnsureSuccessStatusCode();
            var lib2 = (await lib2Resp.Content.ReadFromJsonAsync<LibraryDto>(JsonOpts))!;
            Assert.Equal("Storage Beta", lib2.StorageNodeName);

            (await http.PostAsync($"{srvUrl}/api/v1/libraries/{lib1.Id}/scan?sync=true", null)).EnsureSuccessStatusCode();
            (await http.PostAsync($"{srvUrl}/api/v1/libraries/{lib2.Id}/scan?sync=true", null)).EnsureSuccessStatusCode();

            var items1 = await WaitForScannedItemAsync(http, $"{srvUrl}/api/v1/media/items?libraryId={lib1.Id}");
            var items2 = await WaitForScannedItemAsync(http, $"{srvUrl}/api/v1/media/items?libraryId={lib2.Id}");
            var item1 = Assert.Single(items1);
            var item2 = Assert.Single(items2);

            var detail1 = (await http.GetFromJsonAsync<MediaItemDetailDto>($"{srvUrl}/api/v1/media/items/{item1.Id}", JsonOpts))!;
            var detail2 = (await http.GetFromJsonAsync<MediaItemDetailDto>($"{srvUrl}/api/v1/media/items/{item2.Id}", JsonOpts))!;
            var ver1 = Assert.Single(detail1.Versions);
            var ver2 = Assert.Single(detail2.Versions);
            Assert.Equal("Storage Alpha", ver1.StorageNodeName);
            Assert.Equal("Storage Beta", ver2.StorageNodeName);

            // 4. Proxy range streaming (206 PartialContent) through Lumina.Server
            using (var rangeReq = new HttpRequestMessage(HttpMethod.Get, $"{srvUrl}/api/v1/stream/{ver1.Id}/direct"))
            {
                rangeReq.Headers.Range = new RangeHeaderValue(0, 511);
                var rangeResp = await http.SendAsync(rangeReq);
                Assert.Equal(HttpStatusCode.PartialContent, rangeResp.StatusCode);
                var chunk = await rangeResp.Content.ReadAsByteArrayAsync();
                Assert.Equal(512, chunk.Length);
            }

            // 5. Enable Direct LAN Redirect -> 302 straight to Storage Alpha signed URL (readable without user JWT!)
            (await http.PutAsJsonAsync($"{srvUrl}/api/v1/storage-nodes/settings",
                new UpdateStorageSettingsRequest(DirectStreamRedirect: true))).EnsureSuccessStatusCode();

            using (var noRedirHandler = new HttpClientHandler { AllowAutoRedirect = false })
            using (var noRedirClient = new HttpClient(noRedirHandler))
            {
                noRedirClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
                var redirResp = await noRedirClient.GetAsync($"{srvUrl}/api/v1/stream/{ver1.Id}/direct");
                Assert.Equal(HttpStatusCode.Redirect, redirResp.StatusCode);
                var targetUri = redirResp.Headers.Location!;
                Assert.StartsWith(st1Url, targetUri.ToString());

                // Anonymous client follows signed Storage URL cleanly
                using var anonClient = new HttpClient();
                var directBytesResp = await anonClient.GetAsync(targetUri);
                directBytesResp.EnsureSuccessStatusCode();
                Assert.True((await directBytesResp.Content.ReadAsByteArrayAsync()).Length > 512);
            }

            // 6. Direct 3-Tier Upscale: Storage Alpha -> Compute GPU -> Storage Alpha (Lumina.Server disk stays untouched!)
            var jobResp = await http.PostAsJsonAsync($"{srvUrl}/api/v1/upscale/jobs",
                new EnqueueUpscaleRequest(item1.Id, "nvenc-fast-1080p"));
            jobResp.EnsureSuccessStatusCode();
            var enqueued = (await jobResp.Content.ReadFromJsonAsync<UpscaleJobDto>(JsonOpts))!;

            UpscaleJobDto? completed = null;
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                var jobs = await http.GetFromJsonAsync<List<UpscaleJobDto>>($"{srvUrl}/api/v1/upscale/jobs", JsonOpts);
                var cur = jobs?.FirstOrDefault(j => j.Id == enqueued.Id);
                if (cur is { Status: UpscaleJobStatus.Completed or UpscaleJobStatus.Failed })
                {
                    completed = cur;
                    break;
                }
                await Task.Delay(400);
            }

            Assert.NotNull(completed);
            Assert.Equal(UpscaleJobStatus.Completed, completed!.Status);
            Assert.Equal("Remote GPU", completed.AssignedNodeName);

            var updatedDetail = (await http.GetFromJsonAsync<MediaItemDetailDto>($"{srvUrl}/api/v1/media/items/{item1.Id}", JsonOpts))!;
            var upscaledVer = Assert.Single(updatedDetail.Versions, v => !v.IsOriginal);
            Assert.Equal("Storage Alpha", upscaledVer.StorageNodeName);
            Assert.Equal(1080, upscaledVer.Height);

            var storageFiles = Directory.GetFiles(st1Upscaled, "*.mp4", SearchOption.AllDirectories);
            Assert.Single(storageFiles);
            Assert.Empty(Directory.GetFiles(srvUpscaled, "*.mp4", SearchOption.AllDirectories));

            // 7. Remote upscaled version delete cleans the file on Storage Alpha
            var delResp = await http.DeleteAsync($"{srvUrl}/api/v1/media/versions/{upscaledVer.Id}");
            Assert.Equal(HttpStatusCode.NoContent, delResp.StatusCode);
            Assert.Empty(Directory.GetFiles(st1Upscaled, "*.mp4", SearchOption.AllDirectories));
        }
        finally
        {
            TryKill(srvProc);
            TryKill(cmpProc);
            TryKill(st2Proc);
            TryKill(st1Proc);
        }
    }

    private static async Task<List<MediaItemSummaryDto>> WaitForScannedItemAsync(HttpClient http, string url)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var items = await http.GetFromJsonAsync<List<MediaItemSummaryDto>>(url, JsonOpts);
            if (items is { Count: > 0 }) return items;
            await Task.Delay(250);
        }
        return [];
    }

    private static Process StartDotNetHost(string dllPath, string appArgs, string workingDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"exec \"{dllPath}\" {appArgs}",
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        var p = new Process { StartInfo = psi };
        p.Start();
        _ = Task.Run(async () => { try { while (!p.HasExited && await p.StandardOutput.ReadLineAsync() is not null) { } } catch { } });
        _ = Task.Run(async () => { try { while (!p.HasExited && await p.StandardError.ReadLineAsync() is not null) { } } catch { } });
        return p;
    }

    private static async Task WaitForHttpReadyAsync(HttpClient http, string url, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var resp = await http.GetAsync(url);
                if (resp.IsSuccessStatusCode) return;
            }
            catch { }
            await Task.Delay(250);
        }
        throw new TimeoutException($"Server at {url} did not become ready in time.");
    }

    private static async Task WaitForHttpReadyWithKeyAsync(HttpClient http, string url, string headerName, string key, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add(headerName, key);
                using var resp = await http.SendAsync(req);
                if (resp.IsSuccessStatusCode) return;
            }
            catch { }
            await Task.Delay(250);
        }
        throw new TimeoutException($"Node at {url} did not become ready in time.");
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void TryKill(Process? p)
    {
        if (p is null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        try { p.Dispose(); } catch { }
    }

    private static string? FindRepoRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Lumina.sln")))
                return dir.FullName;
        }
        return null;
    }
}

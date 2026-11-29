extern alias ComputeAsm;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumina.Compute.Core;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services;
using Lumina.Server.Services.Compute;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lumina.Tests;

[CollectionDefinition("ClusterE2E", DisableParallelization = true)]
public class ClusterE2ECollection { }

[Collection("ClusterE2E")]
public class ComputeClusterTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"lumina_compute_test_{Guid.NewGuid():N}");

    public ComputeClusterTests()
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
    public void WakeOnLan_And_PathMapping_And_HmacTokens_Work()
    {
        // 1. Magic Packet = 6 x 0xFF + 16 x 6-byte MAC = 102 bytes
        var packet = WakeOnLanHelper.BuildMagicPacket("AA:BB:CC:DD:EE:FF");
        Assert.Equal(102, packet.Length);
        Assert.All(packet[..6], b => Assert.Equal(0xFF, b));
        Assert.Equal(0xAA, packet[6]);
        Assert.Equal(0xFF, packet[11]);
        Assert.Equal(0xAA, packet[96]);
        Assert.Throws<FormatException>(() => WakeOnLanHelper.BuildMagicPacket("invalid"));

        // 2. SMB Path Mapping
        var mappings = new[] { new PathMappingDto(@"D:\Media", @"\\STORAGE-PC\Media") };
        var mapped = ComputeScheduleHelper.ResolveMappedPath(@"D:\Media\Movies\Test.mkv", mappings);
        Assert.Equal(@"\\STORAGE-PC\Media\Movies\Test.mkv", mapped);

        // 3. HMAC Token scope, ID, and expiration checks
        using var serverFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Lumina:DataDir", Path.Combine(_tempRoot, "srv_hmac"));
            b.UseSetting("Lumina:JwtSecret", "SuperLongTestJwtSecretKeyForHmacComputeTokens1234!");
        });
        var tokens = serverFactory.Services.GetRequiredService<ComputeTokenService>();
        var id = Guid.NewGuid();
        var pullToken = tokens.CreateToken(id, "pull", TimeSpan.FromMinutes(10));
        Assert.True(tokens.ValidateToken(pullToken, id, "pull"));
        Assert.False(tokens.ValidateToken(pullToken, id, "push")); // wrong scope rejected
        Assert.False(tokens.ValidateToken(pullToken, Guid.NewGuid(), "pull")); // wrong ID rejected

        var expiredToken = tokens.CreateToken(id, "pull", TimeSpan.FromSeconds(-5));
        Assert.False(tokens.ValidateToken(expiredToken, id, "pull"));
    }

    [Fact]
    public async Task ComputeNode_EnforcesPairingKeyAuth_And_Sha256PushVerification()
    {
        using var computeFactory = new WebApplicationFactory<ComputeAsm::Lumina.Compute.ComputeAppMarker>().WithWebHostBuilder(b =>
        {
            b.UseSetting("LuminaCompute:DataDir", Path.Combine(_tempRoot, "cmp_auth"));
            b.UseSetting("LuminaCompute:DiscoveryUdpPort", "0");
            b.UseSetting("LuminaCompute:PairingKey", "SecretComputeKey123");
        });
        var cmpClient = computeFactory.CreateClient();

        // Missing or wrong key -> 401 Unauthorized
        var unauth = await cmpClient.GetAsync("/api/v1/compute/telemetry");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        var wrongReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/compute/telemetry");
        wrongReq.Headers.Add("X-Compute-Key", "WrongKey");
        var wrongResp = await cmpClient.SendAsync(wrongReq);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongResp.StatusCode);

        // Valid key -> 200 OK with telemetry
        var okReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/compute/telemetry");
        okReq.Headers.Add("X-Compute-Key", "SecretComputeKey123");
        var okResp = await cmpClient.SendAsync(okReq);
        okResp.EnsureSuccessStatusCode();
        var telemetry = await okResp.Content.ReadFromJsonAsync<NodeTelemetryDto>(JsonOpts);
        Assert.NotNull(telemetry);
        Assert.True(telemetry!.Online);

        // Server SHA-256 mismatch test on transfer/push
        using var serverFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Lumina:DataDir", Path.Combine(_tempRoot, "srv_sha"));
            b.UseSetting("Lumina:ManagedOutputDir", Path.Combine(_tempRoot, "upscaled_sha"));
            b.UseSetting("Lumina:JwtSecret", "SuperLongTestJwtSecretKeyForHmacComputeTokens1234!");
        });
        var srvClient = serverFactory.CreateClient();
        var setup = await srvClient.PostAsJsonAsync("/api/v1/auth/setup", new
        {
            username = "admin",
            displayName = "Admin",
            password = "StrongPass123!"
        });
        setup.EnsureSuccessStatusCode();
        var auth = await setup.Content.ReadFromJsonAsync<AuthResponse>(JsonOpts);
        srvClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.Token);

        // Seed a dummy UpscaleJob so valid-token SHA-256 tamper verification executes end-to-end
        var fakeJobId = Guid.NewGuid();
        using (var scope = serverFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LuminaDbContext>();
            var lib = new Library { Name = "ShaLib", Path = _tempRoot, Type = LibraryType.Movies };
            var item = new MediaItem { Library = lib, Title = "ShaClip" };
            var ver = new MediaVersion { MediaItem = item, FilePath = "clip.mp4", IsOriginal = true };
            db.Libraries.Add(lib);
            db.MediaItems.Add(item);
            db.MediaVersions.Add(ver);
            db.UpscaleJobs.Add(new UpscaleJob
            {
                Id = fakeJobId,
                MediaItemId = item.Id,
                SourceVersionId = ver.Id,
                Engine = UpscaleEngineType.FfmpegNvenc,
                PresetId = "nvenc-fast-1080p",
                TargetHeight = 1080,
                Status = UpscaleJobStatus.Running
            });
            await db.SaveChangesAsync();
        }

        var tokens = serverFactory.Services.GetRequiredService<ComputeTokenService>();
        var pushToken = tokens.CreateToken(fakeJobId, "push", TimeSpan.FromMinutes(10));

        // Verify bad token gets 401
        var noTok = await srvClient.PutAsync($"/api/v1/compute/transfer/push/{fakeJobId}?token=bad", new ByteArrayContent([1, 2, 3]));
        Assert.Equal(HttpStatusCode.Unauthorized, noTok.StatusCode);

        // Verify valid token with mismatched X-Content-SHA256 gets 400 BadRequest
        using var tamperReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/compute/transfer/push/{fakeJobId}?token={Uri.EscapeDataString(pushToken)}")
        {
            Content = new ByteArrayContent([1, 2, 3, 4])
        };
        tamperReq.Headers.Add("X-Content-SHA256", new string('0', 64));
        var tamperResp = await srvClient.SendAsync(tamperReq);
        Assert.Equal(HttpStatusCode.BadRequest, tamperResp.StatusCode);
    }

    [Fact]
    public async Task DistributedUpscale_And_RemoteHls_EndToEnd_AcrossTwoProcesses_Works()
    {
        // Locate bundled ffmpeg.exe for generating synthetic 1s test clip
        var repoRoot = FindRepoRoot(AppContext.BaseDirectory)!;
        var ffmpegExe = Path.Combine(repoRoot, "tools", "ffmpeg", "ffmpeg.exe");
        var computeDll = typeof(ComputeAsm::Lumina.Compute.ComputeAppMarker).Assembly.Location;
        var serverDll = typeof(Program).Assembly.Location;

        var mediaDir = Path.Combine(_tempRoot, "media");
        Directory.CreateDirectory(mediaDir);
        var sampleVideo = Path.Combine(mediaDir, "RemoteTest.mp4");

        var genRes = await ComputeProcessRunner.RunCaptureAsync(
            ffmpegExe,
            $"-y -f lavfi -i testsrc=duration=1.2:size=320x180:rate=24 -f lavfi -i sine=frequency=440:duration=1.2 -c:v libx264 -pix_fmt yuv420p -c:a aac \"{sampleVideo}\"",
            TimeSpan.FromSeconds(20));
        Assert.Equal(0, genRes.ExitCode);

        var computePort = GetFreeTcpPort();
        var serverPort = GetFreeTcpPort();
        var computeUrl = $"http://127.0.0.1:{computePort}";
        var serverUrl = $"http://127.0.0.1:{serverPort}";
        const string pairingKey = "DistributedTestPairKey_XYZ987";

        Process? computeProc = null;
        Process? serverProc = null;
        try
        {
            computeProc = StartDotNetHost(
                computeDll,
                $"--urls {computeUrl} --LuminaCompute:DataDir=\"{Path.Combine(_tempRoot, "cmp_data")}\" --LuminaCompute:DiscoveryUdpPort=0 --LuminaCompute:PairingKey={pairingKey}",
                repoRoot);

            serverProc = StartDotNetHost(
                serverDll,
                $"--urls {serverUrl} --Lumina:DataDir=\"{Path.Combine(_tempRoot, "srv_data")}\" --Lumina:ManagedOutputDir=\"{Path.Combine(_tempRoot, "srv_upscaled")}\" --Lumina:AdvertiseServerUrl={serverUrl} --Lumina:DiscoveryUdpPort=0 --Lumina:JwtSecret=SuperLongDistributedIntegrationTestSecretKey!",
                repoRoot);

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            await WaitForHttpReadyAsync(http, $"{serverUrl}/api/v1/auth/status", TimeSpan.FromSeconds(45));
            await WaitForHttpReadyWithKeyAsync(http, $"{computeUrl}/api/v1/compute/telemetry", pairingKey, TimeSpan.FromSeconds(45));

            // 1. Setup admin on Storage Server
            var setupResp = await http.PostAsJsonAsync($"{serverUrl}/api/v1/auth/setup", new
            {
                username = "admin",
                displayName = "Admin",
                password = "StrongPass123!"
            });
            setupResp.EnsureSuccessStatusCode();
            var auth = await setupResp.Content.ReadFromJsonAsync<AuthResponse>(JsonOpts);
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.Token);

            // 2. Pair the Compute Node via API
            var pairResp = await http.PostAsJsonAsync($"{serverUrl}/api/v1/compute/nodes", new CreateComputeNodeRequest(
                Name: "Remote Test GPU",
                BaseUrl: computeUrl,
                ApiKey: pairingKey,
                Priority: 1,
                IsEnabled: true,
                EnableUpscaling: true,
                EnableHlsTranscoding: true,
                EnableSlm: false));
            pairResp.EnsureSuccessStatusCode();
            var paired = await pairResp.Content.ReadFromJsonAsync<ComputeNodeDto>(JsonOpts);
            Assert.NotNull(paired);
            Assert.False(string.IsNullOrWhiteSpace(paired!.Name));
            Assert.True(paired.HasApiKey);

            // Disable SLM for fast deterministic scan in E2E test
            var settingsResp = await http.PutAsJsonAsync($"{serverUrl}/api/v1/system/settings", new UpdateSettingsRequest(SlmEnabled: false));
            settingsResp.EnsureSuccessStatusCode();

            // 3. Create library & scan synthetic clip on Storage Server
            var libResp = await http.PostAsJsonAsync($"{serverUrl}/api/v1/libraries", new CreateLibraryRequest("Movies", mediaDir, LibraryType.Movies));
            libResp.EnsureSuccessStatusCode();
            var lib = await libResp.Content.ReadFromJsonAsync<LibraryDto>(JsonOpts);
            var scanResp = await http.PostAsync($"{serverUrl}/api/v1/libraries/{lib!.Id}/scan?sync=true", null);
            scanResp.EnsureSuccessStatusCode();

            List<MediaItemSummaryDto>? items = null;
            var scanDeadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < scanDeadline)
            {
                items = await http.GetFromJsonAsync<List<MediaItemSummaryDto>>($"{serverUrl}/api/v1/media/items?libraryId={lib.Id}", JsonOpts);
                if (items is { Count: > 0 }) break;
                await Task.Delay(300);
            }
            var item = Assert.Single(items!);
            var detail = await http.GetFromJsonAsync<MediaItemDetailDto>($"{serverUrl}/api/v1/media/items/{item.Id}", JsonOpts);
            var origVer = Assert.Single(detail!.Versions);

            // 4. Live HLS Transcoding offloaded to Remote Compute Node over HTTP streaming!
            var hlsResp = await http.GetAsync($"{serverUrl}/api/v1/stream/{origVer.Id}/hls/master.m3u8?quality=480p");
            hlsResp.EnsureSuccessStatusCode();
            var m3u8 = await hlsResp.Content.ReadAsStringAsync();
            Assert.Contains("#EXTM3U", m3u8);
            var segLine = m3u8.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains(".ts"));
            Assert.NotNull(segLine);
            var segResp = await http.GetAsync($"{serverUrl}{segLine}");
            segResp.EnsureSuccessStatusCode();
            Assert.True((await segResp.Content.ReadAsByteArrayAsync()).Length > 0);

            // 5. Batch Upscale offloaded to Remote Compute Node over HTTP Range pull + SHA-256 push!
            var jobResp = await http.PostAsJsonAsync($"{serverUrl}/api/v1/upscale/jobs", new EnqueueUpscaleRequest(item.Id, "nvenc-fast-1080p"));
            jobResp.EnsureSuccessStatusCode();
            var enqueued = await jobResp.Content.ReadFromJsonAsync<UpscaleJobDto>(JsonOpts);

            UpscaleJobDto? completed = null;
            var upscaleDeadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < upscaleDeadline)
            {
                var jobs = await http.GetFromJsonAsync<List<UpscaleJobDto>>($"{serverUrl}/api/v1/upscale/jobs", JsonOpts);
                var current = jobs?.FirstOrDefault(j => j.Id == enqueued!.Id);
                if (current is { Status: UpscaleJobStatus.Completed or UpscaleJobStatus.Failed })
                {
                    completed = current;
                    break;
                }
                await Task.Delay(500);
            }

            Assert.NotNull(completed);
            Assert.Equal(UpscaleJobStatus.Completed, completed!.Status);
            Assert.Equal("Remote Test GPU", completed.AssignedNodeName);
            Assert.NotNull(completed.ResultVersionId);

            var updatedDetail = await http.GetFromJsonAsync<MediaItemDetailDto>($"{serverUrl}/api/v1/media/items/{item.Id}", JsonOpts);
            Assert.Contains(updatedDetail!.Versions, v => !v.IsOriginal && v.Height == 1080);
        }
        finally
        {
            TryKill(serverProc);
            TryKill(computeProc);
        }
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

    private static async Task WaitForHttpReadyWithKeyAsync(HttpClient http, string url, string key, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add("X-Compute-Key", key);
                using var resp = await http.SendAsync(req);
                if (resp.IsSuccessStatusCode) return;
            }
            catch { }
            await Task.Delay(250);
        }
        throw new TimeoutException($"Compute node at {url} did not become ready in time.");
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

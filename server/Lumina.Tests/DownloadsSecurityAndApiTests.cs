using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services.Downloads;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Lumina.Tests;

public class DownloadsSecurityAndApiTests : IDisposable
{
    private readonly string _tempDir;
    private readonly WebApplicationFactory<Program> _factory;

    public DownloadsSecurityAndApiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"lumina_dl_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Lumina:DataDir", Path.Combine(_tempDir, "data"));
            builder.UseSetting("Lumina:ManagedOutputDir", Path.Combine(_tempDir, "upscaled"));
            builder.UseSetting("Lumina:JwtSecret", "LuminaTestJwtSecretKeyThatIsAtLeast32CharsLong!");
        });
    }

    public void Dispose()
    {
        _factory.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void SecurityValidator_BlocksPathTraversal_And_DangerousExtensions()
    {
        var root = Path.Combine(_tempDir, "staging");
        Directory.CreateDirectory(root);

        Assert.Throws<InvalidOperationException>(() => DownloadSecurityValidator.ValidateSafeChildPath(root, "../evil.mkv"));
        Assert.Throws<InvalidOperationException>(() => DownloadSecurityValidator.ValidateSafeChildPath(root, @"..\..\Windows\System32\cmd.exe"));
        Assert.Throws<InvalidOperationException>(() => DownloadSecurityValidator.ValidateSafeChildPath(root, @"C:\Windows\win.ini"));

        var safe = DownloadSecurityValidator.ValidateSafeChildPath(root, "Show/Season 1/Episode 01.mkv");
        Assert.StartsWith(Path.GetFullPath(root), safe, StringComparison.OrdinalIgnoreCase);

        Assert.True(DownloadSecurityValidator.IsBlockedDangerousFile("setup.exe"));
        Assert.True(DownloadSecurityValidator.IsBlockedDangerousFile("payload.ps1"));
        Assert.True(DownloadSecurityValidator.IsBlockedDangerousFile("shortcut.lnk"));
        Assert.False(DownloadSecurityValidator.IsBlockedDangerousFile("movie.mkv"));
        Assert.True(DownloadSecurityValidator.IsAllowedMediaOrSubtitle("episode.mkv"));
        Assert.True(DownloadSecurityValidator.IsAllowedMediaOrSubtitle("episode.srt"));
        Assert.False(DownloadSecurityValidator.IsAllowedMediaOrSubtitle("readme.nfo"));
        Assert.True(DownloadSecurityValidator.IsLikelySampleOrJunk("movie.sample.mkv", 12 * 1024 * 1024, 25));
    }

    [Theory]
    [InlineData("http://127.0.0.1:8096/api/v1/system/info")]
    [InlineData("http://192.168.1.1/router")]
    [InlineData("http://10.0.0.5/internal.mp4")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("ftp://example.com/file.mp4")]
    public async Task SecurityValidator_BlocksSsrfAndNonHttpSchemes(string url)
    {
        var (valid, error, _) = await DownloadSecurityValidator.ValidateExternalHttpUrlAsync(url);
        Assert.False(valid);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void SecretProtector_EncryptsAndRoundTrips_And_RedactsSensitiveUris()
    {
        var encrypted = SecretProtector.Protect("SuperSecretQbitPass!");
        Assert.StartsWith("dpapi:", encrypted);
        Assert.DoesNotContain("SuperSecretQbitPass!", encrypted);
        Assert.Equal("SuperSecretQbitPass!", SecretProtector.Unprotect(encrypted));

        var h1 = SecretProtector.HashIp("203.0.113.42");
        var h2 = SecretProtector.HashIp(" 203.0.113.42 ");
        Assert.Equal(h1, h2);
        Assert.DoesNotContain("203.0.113.42", h1);

        var redacted = DownloadSecurityValidator.RedactSensitiveUri("https://user:pass@tracker.example/announce?passkey=abc123secret&id=1");
        Assert.DoesNotContain("abc123secret", redacted);
        Assert.DoesNotContain("user:pass", redacted);
    }

    [Fact]
    public async Task DownloadsApi_EnforcesAdminRbac_FailClosedVpnKillSwitch_And_EncryptedSecrets()
    {
        var client = _factory.CreateClient();

        // 1. Setup initial admin user
        var setupResp = await client.PostAsJsonAsync("/api/v1/auth/setup", new
        {
            username = "admin",
            displayName = "Admin",
            password = "AdminPassword123!"
        });
        setupResp.EnsureSuccessStatusCode();
        var adminAuth = await setupResp.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(adminAuth);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminAuth!.Token);

        // 2. Create non-admin household user & verify 403 Forbidden on Downloads API
        var createUserResp = await client.PostAsJsonAsync("/api/v1/auth/users", new
        {
            username = "kid",
            displayName = "Kid",
            password = "KidPassword123!",
            isAdmin = false
        });
        createUserResp.EnsureSuccessStatusCode();

        var kidClient = _factory.CreateClient();
        var kidLogin = await kidClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            username = "kid",
            password = "KidPassword123!"
        });
        var kidAuth = await kidLogin.Content.ReadFromJsonAsync<AuthResponse>();
        kidClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", kidAuth!.Token);

        var kidDownloadsResp = await kidClient.GetAsync("/api/v1/downloads");
        Assert.Equal(HttpStatusCode.Forbidden, kidDownloadsResp.StatusCode);

        var kidPolicyResp = await kidClient.GetAsync("/api/v1/downloads/policy");
        Assert.Equal(HttpStatusCode.Forbidden, kidPolicyResp.StatusCode);

        // 3. Admin updates policy: lock VPN interface to a non-existent adapter (simulates VPN disconnected)
        //    and set qBittorrent password (verify masked / never returned)
        var polResp = await client.PutAsJsonAsync("/api/v1/downloads/policy", new UpdateDownloadPolicyRequest(
            RequireVpnForTorrents: true,
            VpnInterfaceName: "NonExistentVpnAdapter999",
            EnableExternalIpCheck: false,
            QBittorrentPassword: "MyTopSecretPassword"));
        polResp.EnsureSuccessStatusCode();
        var polJson = await polResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("MyTopSecretPassword", polJson);
        Assert.Contains("\"hasQBittorrentPassword\":true", polJson);

        // 4. Fail-Closed VPN Kill-Switch: Magnet MUST be blocked with 423 Locked
        var magnetResp = await client.PostAsJsonAsync("/api/v1/downloads/torrent/magnet", new AddMagnetRequest(
            "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=TestMovie"));
        Assert.Equal((HttpStatusCode)423, magnetResp.StatusCode);

        // 5. Direct HTTP SSRF attempt MUST be rejected with 400 BadRequest
        var ssrfResp = await client.PostAsJsonAsync("/api/v1/downloads/http", new AddHttpDownloadRequest(
            "http://127.0.0.1:8096/secret.mp4"));
        Assert.Equal(HttpStatusCode.BadRequest, ssrfResp.StatusCode);

        // 6. Dangerous LAN upload (.exe) MUST be rejected with 400 BadRequest
        using var badForm = new MultipartFormDataContent();
        badForm.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("MZfake")), "file", "malware.exe");
        var badUploadResp = await client.PostAsync("/api/v1/downloads/upload", badForm);
        Assert.Equal(HttpStatusCode.BadRequest, badUploadResp.StatusCode);

        // 7. Valid LAN upload (.mp4) succeeds into staging
        using var goodForm = new MultipartFormDataContent();
        goodForm.Add(new ByteArrayContent(new byte[1024]), "file", "sample_clip.mp4");
        var goodUploadResp = await client.PostAsync("/api/v1/downloads/upload", goodForm);
        goodUploadResp.EnsureSuccessStatusCode();
    }
}

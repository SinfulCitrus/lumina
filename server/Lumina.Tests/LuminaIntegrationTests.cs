using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumina.Server.DTOs;
using Lumina.Server.Models;
using Lumina.Server.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Lumina.Tests;

public class MediaFilenameParserTests
{
    [Fact]
    public void ParsesMovieWithYearAndReleaseTags()
    {
        var parsed = MediaFilenameParser.Parse(@"D:\Movies\The.Matrix.1999.1080p.BluRay.x264.mkv", isTvLibrary: false);
        Assert.Equal("The Matrix", parsed.Title);
        Assert.Equal(1999, parsed.Year);
        Assert.Null(parsed.SeriesTitle);
    }

    [Fact]
    public void ParsesTvEpisodeWithSeasonAndEpisode()
    {
        var parsed = MediaFilenameParser.Parse(@"D:\Shows\Attack.on.Titan.S01E05.First.Battle.720p.mkv", isTvLibrary: true);
        Assert.Equal("Attack on Titan", parsed.SeriesTitle);
        Assert.Equal(1, parsed.SeasonNumber);
        Assert.Equal(5, parsed.EpisodeNumber);
        Assert.Equal("First Battle", parsed.Title);
    }

    [Fact]
    public void FolderFirstTvGroupingWorksForArbitraryAndAnimeFilenames()
    {
        // Anime naming inside subfolder
        var p1 = MediaFilenameParser.Parse(
            @"D:\Anime\Naruto\Naruto - Episode 58 - Naruto vs Itachi!.mkv",
            isTvLibrary: true,
            libraryRootPath: @"D:\Anime",
            fallbackEpisodeIndex: 1);
        Assert.Equal("Naruto", p1.SeriesTitle);
        Assert.Equal(1, p1.SeasonNumber);
        Assert.Equal(58, p1.EpisodeNumber);
        Assert.Equal("Naruto vs Itachi!", p1.Title);

        // Arbitrary filenames without episode numbers still get natural fallback numbering + Season folder
        var p2 = MediaFilenameParser.Parse(
            @"D:\Anime\MyShow\Season 2\Special Intro.mp4",
            isTvLibrary: true,
            libraryRootPath: @"D:\Anime",
            fallbackEpisodeIndex: 4);
        Assert.Equal("MyShow", p2.SeriesTitle);
        Assert.Equal(2, p2.SeasonNumber);
        Assert.Equal(4, p2.EpisodeNumber);
        Assert.Equal("Special Intro", p2.Title);
    }

    [Fact]
    public void SlmResponseParserHandlesJsonAndCodeFences()
    {
        var raw = """
            ```json
            {
              "items": [
                { "index": 0, "kind": "tv", "seriesTitle": "Naruto Kai", "season": 1, "episode": 58, "title": "Naruto vs Itachi!", "year": null },
                { "index": 1, "kind": "movie", "seriesTitle": null, "season": null, "episode": null, "title": "Naruto the Movie", "year": 2004 }
              ]
            }
            ```
            """;
        var parsed = SlmMediaClassifier.ParseJsonResponse(raw);
        Assert.Equal(2, parsed.Count);
        Assert.Equal("Naruto Kai", parsed[0].SeriesTitle);
        Assert.Equal(58, parsed[0].Episode);
        Assert.Equal("movie", parsed[1].Kind);
        Assert.Equal(2004, parsed[1].Year);
    }

    [Fact]
    public void UpscaleScheduleWindowHandlesSameDayAndOvernight()
    {
        // Same-day window 01:00 - 07:00
        Assert.True(Lumina.Server.Services.Upscaling.UpscaleWorkerService.IsWithinScheduleWindow(new TimeOnly(3, 0), "01:00", "07:00"));
        Assert.False(Lumina.Server.Services.Upscaling.UpscaleWorkerService.IsWithinScheduleWindow(new TimeOnly(14, 0), "01:00", "07:00"));

        // Overnight window 23:00 - 06:00
        Assert.True(Lumina.Server.Services.Upscaling.UpscaleWorkerService.IsWithinScheduleWindow(new TimeOnly(23, 30), "23:00", "06:00"));
        Assert.True(Lumina.Server.Services.Upscaling.UpscaleWorkerService.IsWithinScheduleWindow(new TimeOnly(2, 0), "23:00", "06:00"));
        Assert.False(Lumina.Server.Services.Upscaling.UpscaleWorkerService.IsWithinScheduleWindow(new TimeOnly(15, 0), "23:00", "06:00"));
    }

    [Fact]
    public void NaturalSortOrdersNumbersHumanNaturally()
    {
        string[] names = ["Episode 10", "Episode 2", "Episode 1", "Episode 20"];
        var sorted = names.OrderBy(x => x, NaturalStringComparer.Instance).ToArray();
        Assert.Equal(["Episode 1", "Episode 2", "Episode 10", "Episode 20"], sorted);
    }

    [Fact]
    public void FuzzySearchMatchesTyposMultiWordAndFolders()
    {
        // Typo + year
        Assert.True(MediaSearchMatcher.Score("matrx 1999", "The Matrix", null, "Sci-Fi", "The.Matrix.1999", "1999", "Sci-Fi") > 0);
        // Folder + partial word
        Assert.True(MediaSearchMatcher.Score("scifi matrix", "The Matrix", null, "Sci-Fi/Classics", null, "1999", null) > 0);
        // Punctuation normalization
        Assert.True(MediaSearchMatcher.Score("spiderman", "Spider-Man: Homecoming", null, "", null, "2017", null) > 0);
        // Unrelated query returns 0
        Assert.Equal(0, MediaSearchMatcher.Score("completely unrelated xyz", "The Matrix", null, "Sci-Fi", null, "1999", null));
        // Numeric episode search: "naruto 1" matches Episode 1, NOT Episode 12 or Episode 21
        var ep1Score = MediaSearchMatcher.Score("naruto 1", "Naruto Uzumaki!", "Naruto", "e1 1", "s1e1");
        var ep12Score = MediaSearchMatcher.Score("naruto 1", "Battle on the Bridge", "Naruto", "e12 12", "s1e12");
        Assert.True(ep1Score > 0);
        Assert.Equal(0, ep12Score);
    }
}

public class LuminaEndToEndTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _tempRoot;
    private readonly string _dataDir;
    private readonly string _mediaDir;
    private readonly string _outputDir;

    public LuminaEndToEndTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"lumina_test_{Guid.NewGuid():N}");
        _dataDir = Path.Combine(_tempRoot, "data");
        _mediaDir = Path.Combine(_tempRoot, "media");
        _outputDir = Path.Combine(_tempRoot, "upscaled");
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_mediaDir);
        Directory.CreateDirectory(_outputDir);
    }

    private WebApplicationFactory<Program> CreateFactory()
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Lumina:DataDir", _dataDir);
            builder.UseSetting("Lumina:ManagedOutputDir", _outputDir);
            builder.UseSetting("Lumina:DiscoveryUdpPort", "0");
        });
    }

    [Fact]
    public async Task FullPipeline_Scan_Stream_And_HybridGpuUpscale_Works()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // 1. Verify OpenAPI document is exposed natively (.NET 11)
        var openApiResp = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApiResp.StatusCode);

        // 2. Check System Info & Tools
        var sysInfo = await client.GetFromJsonAsync<SystemInfoDto>("/api/v1/system/info", JsonOpts);
        Assert.NotNull(sysInfo);
        Assert.True(sysInfo.Tools.FfmpegAvailable, $"FFmpeg should be available at {sysInfo.Tools.FfmpegPath}");

        // 3. Generate a synthetic 2-second 320x180 test MP4 with audio
        var sampleVideo = Path.Combine(_mediaDir, "Sample.Clip.2025.mp4");
        var genRes = await ProcessRunner.RunCaptureAsync(
            sysInfo.Tools.FfmpegPath,
            $"-y -f lavfi -i testsrc=duration=2:size=320x180:rate=24 -f lavfi -i sine=frequency=440:duration=2 -c:v libx264 -pix_fmt yuv420p -c:a aac \"{sampleVideo}\"",
            TimeSpan.FromSeconds(30));
        Assert.Equal(0, genRes.ExitCode);
        Assert.True(File.Exists(sampleVideo));

        // 4. First-run admin setup
        var setupResp = await client.PostAsJsonAsync("/api/v1/auth/setup", new SetupRequest("admin", "Admin", "secret123", "Test Lumina"));
        setupResp.EnsureSuccessStatusCode();
        var auth = await setupResp.Content.ReadFromJsonAsync<AuthResponse>(JsonOpts);
        Assert.NotNull(auth);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);

        // Disable SLM for deterministic fast E2E test
        await client.PutAsJsonAsync("/api/v1/system/settings", new UpdateSettingsRequest(SlmEnabled: false));

        // 5. Add library & run synchronous scan
        var libResp = await client.PostAsJsonAsync("/api/v1/libraries", new CreateLibraryRequest("Test Movies", _mediaDir, LibraryType.Movies));
        libResp.EnsureSuccessStatusCode();
        var lib = await libResp.Content.ReadFromJsonAsync<LibraryDto>(JsonOpts);
        Assert.NotNull(lib);

        var scanResp = await client.PostAsync($"/api/v1/libraries/{lib.Id}/scan?sync=true", null);
        scanResp.EnsureSuccessStatusCode();

        // 6. Verify scanned movie + FFprobe metadata + thumbnail
        var items = await client.GetFromJsonAsync<List<MediaItemSummaryDto>>("/api/v1/media/items", JsonOpts);
        Assert.NotNull(items);
        var item = Assert.Single(items);
        Assert.Equal("Sample Clip", item.Title);
        Assert.Equal(2025, item.Year);

        var detail = await client.GetFromJsonAsync<MediaItemDetailDto>($"/api/v1/media/items/{item.Id}", JsonOpts);
        Assert.NotNull(detail);
        var origVer = Assert.Single(detail.Versions);
        Assert.Equal(320, origVer.Width);
        Assert.Equal(180, origVer.Height);
        Assert.NotNull(detail.PosterUrl);

        // 7. Verify HTTP 206 Range Direct Play
        var rangeReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/stream/{origVer.Id}/direct");
        rangeReq.Headers.Range = new RangeHeaderValue(0, 1023);
        var rangeResp = await client.SendAsync(rangeReq);
        Assert.Equal(HttpStatusCode.PartialContent, rangeResp.StatusCode);

        // 8. Verify HLS playlist generation
        var hlsResp = await client.GetAsync($"/api/v1/stream/{origVer.Id}/hls/master.m3u8?quality=480p");
        hlsResp.EnsureSuccessStatusCode();
        var m3u8 = await hlsResp.Content.ReadAsStringAsync();
        Assert.Contains("#EXTM3U", m3u8);

        // 9. Verify Watch Progress & Continue Watching
        var progResp = await client.PostAsJsonAsync($"/api/v1/media/items/{item.Id}/progress",
            new UpdateProgressRequest(10, 100, false, origVer.Id));
        progResp.EnsureSuccessStatusCode();
        var home = await client.GetFromJsonAsync<HomeFeedDto>("/api/v1/media/home", JsonOpts);
        Assert.NotNull(home);
        Assert.Single(home.ContinueWatching);

        // 10. Real Upscaling Test 1: FFmpeg NVENC Fast 1080p
        var ffJobResp = await client.PostAsJsonAsync("/api/v1/upscale/jobs", new EnqueueUpscaleRequest(item.Id, "nvenc-fast-1080p"));
        ffJobResp.EnsureSuccessStatusCode();
        var ffJob = await ffJobResp.Content.ReadFromJsonAsync<UpscaleJobDto>(JsonOpts);
        Assert.NotNull(ffJob);

        var ffCompleted = await WaitForJobCompletionAsync(client, ffJob.Id, TimeSpan.FromSeconds(60));
        Assert.Equal(UpscaleJobStatus.Completed, ffCompleted.Status);
        Assert.NotNull(ffCompleted.ResultVersionId);

        // 11. Real Upscaling Test 2: Real-ESRGAN NCNN Vulkan AI 2x (when installed)
        if (sysInfo.Tools.RealEsrganAvailable)
        {
            var aiJobResp = await client.PostAsJsonAsync("/api/v1/upscale/jobs", new EnqueueUpscaleRequest(item.Id, "esrgan-anime-2x"));
            aiJobResp.EnsureSuccessStatusCode();
            var aiJob = await aiJobResp.Content.ReadFromJsonAsync<UpscaleJobDto>(JsonOpts);
            Assert.NotNull(aiJob);

            var aiCompleted = await WaitForJobCompletionAsync(client, aiJob.Id, TimeSpan.FromSeconds(120));
            Assert.Equal(UpscaleJobStatus.Completed, aiCompleted.Status);
            Assert.NotNull(aiCompleted.ResultVersionId);
        }

        // 12. Verify multi-version registration on item
        var updatedDetail = await client.GetFromJsonAsync<MediaItemDetailDto>($"/api/v1/media/items/{item.Id}", JsonOpts);
        Assert.NotNull(updatedDetail);
        Assert.Contains(updatedDetail.Versions, v => !v.IsOriginal && v.Height == 1080);
        if (sysInfo.Tools.RealEsrganAvailable)
        {
            Assert.Contains(updatedDetail.Versions, v => !v.IsOriginal && v.UpscalePreset == "esrgan-anime-2x" && v.Height == 360);
        }
    }

    private static async Task<UpscaleJobDto> WaitForJobCompletionAsync(HttpClient client, Guid jobId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var jobs = await client.GetFromJsonAsync<List<UpscaleJobDto>>("/api/v1/upscale/jobs", JsonOpts);
            var job = jobs?.FirstOrDefault(j => j.Id == jobId);
            if (job is { Status: UpscaleJobStatus.Completed or UpscaleJobStatus.Failed or UpscaleJobStatus.Cancelled })
                return job;
            await Task.Delay(500);
        }
        throw new TimeoutException($"Upscale job {jobId} did not finish within {timeout}.");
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
}

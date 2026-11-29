using Lumina.Compute.Core;
using Lumina.Compute.Hubs;
using Lumina.Compute.Services;

var baseDir = AppContext.BaseDirectory;
var isPublished = File.Exists(Path.Combine(baseDir, "Lumina.Compute.dll")) && !Directory.Exists(Path.Combine(baseDir, "Controllers"));

var builder = isPublished
    ? WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = baseDir,
        WebRootPath = Path.Combine(baseDir, "wwwroot")
    })
    : WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<NodeConfigService>();
builder.Services.AddSingleton<GpuVramCoordinator>();
builder.Services.AddSingleton(sp =>
{
    var slm = new ComputeSlmHost(builder.Configuration.GetValue("LuminaCompute:SlmPort", 18098));
    sp.GetRequiredService<GpuVramCoordinator>().RegisterSlmUnloader(() => slm.UnloadNowAsync());
    return slm;
});
builder.Services.AddSingleton(sp => new ComputeHlsRunner(sp.GetRequiredService<NodeConfigService>().HlsCacheDir));
builder.Services.AddHttpClient<ComputeJobRunner>(c => c.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddSingleton<ComputeJobRunner>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    return new ComputeJobRunner(
        sp.GetRequiredService<NodeConfigService>(),
        sp.GetRequiredService<GpuVramCoordinator>(),
        factory.CreateClient(nameof(ComputeJobRunner)),
        sp.GetRequiredService<Microsoft.AspNetCore.SignalR.IHubContext<ComputeHub>>(),
        sp.GetRequiredService<ILogger<ComputeJobRunner>>());
});
builder.Services.AddHostedService(sp => sp.GetRequiredService<ComputeJobRunner>());
builder.Services.AddHostedService<ComputeDiscoveryService>();

builder.Services.AddControllers();
builder.Services.AddSignalR();
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(p => p.SetIsOriginAllowed(_ => true).AllowAnyHeader().AllowAnyMethod().AllowCredentials());
});

var app = builder.Build();
app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseMiddleware<ComputeKeyMiddleware>();
app.MapControllers();
app.MapHub<ComputeHub>("/hubs/compute");

// Ensure SLM unloads after idle and stale HLS sessions clean up
var appLifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
_ = Task.Run(async () =>
{
    var slm = app.Services.GetRequiredService<ComputeSlmHost>();
    var hls = app.Services.GetRequiredService<ComputeHlsRunner>();
    while (!appLifetime.ApplicationStopping.IsCancellationRequested)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), appLifetime.ApplicationStopping);
            await slm.UnloadIfIdleAsync(TimeSpan.FromSeconds(90));
            hls.EvictStale(TimeSpan.FromMinutes(10));
        }
        catch (OperationCanceledException) { break; }
        catch { }
    }
});

app.Run();

namespace Lumina.Compute
{
    public class ComputeAppMarker { }
}

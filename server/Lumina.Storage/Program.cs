using Lumina.Storage.Hubs;
using Lumina.Storage.Services;

var baseDir = AppContext.BaseDirectory;
var isPublished = File.Exists(Path.Combine(baseDir, "Lumina.Storage.dll")) && !Directory.Exists(Path.Combine(baseDir, "Controllers"));

var builder = isPublished
    ? WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = baseDir,
        WebRootPath = Path.Combine(baseDir, "wwwroot")
    })
    : WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<StorageConfigService>();
builder.Services.AddSingleton<StorageWatcherService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<StorageWatcherService>());
builder.Services.AddHostedService<StorageDiscoveryService>();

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
app.UseMiddleware<StorageKeyMiddleware>();
app.MapControllers();
app.MapHub<StorageHub>("/hubs/storage");

app.Run();

namespace Lumina.Storage
{
    public class StorageAppMarker { }
}

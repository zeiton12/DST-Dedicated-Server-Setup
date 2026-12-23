using DSTHosting.Core;
using DSTHosting.Panel;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(o =>
{
    o.Limits.MaxRequestBodySize = 300L * 1024 * 1024;
    o.AllowSynchronousIO = true;
});
builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = 300L * 1024 * 1024;
});

var options = PanelOptions.FromEnvironment();
var store = new PanelStore(options);
var bootstrap = store.EnsureBootstrapAdmin(options);

IServerControl control = options.Mock
    ? new MockServerControl(options)
    : new LinuxServerControl(options);

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(store);
builder.Services.AddSingleton(control);
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .AllowAnyOrigin()
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();

app.UseCors();

// The panel is updated in place on the VPS; never let a browser keep an old UI shell
// or API response after Update Panel. This also prevents stale Hosting/Worlds pages.
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
    ctx.Response.Headers.Pragma = "no-cache";
    ctx.Response.Headers.Expires = "0";
    await next();
});

app.Use(async (ctx, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Unhandled error for {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
        if (!ctx.Response.HasStarted)
        {
            ctx.Response.StatusCode = 500;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsJsonAsync(new ApiError("Internal server error: " + ex.Message));
        }
        else
        {
            throw;
        }
    }
});

if (!string.IsNullOrEmpty(bootstrap.Username))
{
    if (bootstrap.GeneratedPassword != null)
    {
        var bootstrapFile = Path.Combine(options.DataDir, "bootstrap-admin.txt");
        try
        {
            File.WriteAllText(bootstrapFile, $"username={bootstrap.Username}\npassword={bootstrap.GeneratedPassword}\n");
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(bootstrapFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch
        {
            // ignore file write failure; password is also logged
        }
        app.Logger.LogWarning("Created bootstrap admin '{User}' with password: {Password} (also saved to {File})",
            bootstrap.Username, bootstrap.GeneratedPassword, bootstrapFile);
    }
    else
    {
        app.Logger.LogInformation("Created bootstrap admin '{User}'.", bootstrap.Username);
    }
}

Endpoints.MapUi(app);
Endpoints.MapApi(app);

// Backfill names/authors/versions/descriptions for mods uploaded by older panel
// builds, and keep the enabled flags in sync with this world's modoverrides.lua.
try { Endpoints.BackfillModMetadata(store, options); } catch { /* best effort */ }
try { await Endpoints.SyncEnabledModsAsync(control, store); } catch { /* best effort */ }
try { await Endpoints.SyncAdminListAsync(store, control); } catch { /* best effort */ }
try { await Endpoints.EnsureApprovedPeersAsync(store, control, options); } catch { /* best effort */ }

app.Logger.LogInformation("DST Hosting panel v{Version} starting (mock={Mock}, data={DataDir}, cluster={Cluster})",
    options.Version, options.Mock, options.DataDir, options.ClusterName);

app.Run();

public partial class Program { }

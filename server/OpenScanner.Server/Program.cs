using Microsoft.Extensions.FileProviders;
using OpenScanner.Server;
using OpenScanner.Server.Audio;
using OpenScanner.Server.Services;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Devices.Dm1701;
using OpenScanner.Server.Models;

var builder = WebApplication.CreateBuilder(args);

// Release installs keep machine-local overrides outside the app directory, which is
// replaced wholesale on every update.
if (AppPaths.LocalConfigFile is { } localConfig)
    builder.Configuration.AddJsonFile(localConfig, optional: true, reloadOnChange: false);

var radioProvider = builder.Configuration["Radio:Provider"] ?? "RTL-SDR";
var receivers = ReceiverSetup.From(radioProvider);
builder.Services.AddSingleton(receivers);

// Debug: Print loaded configuration sources
Console.WriteLine("Loaded Configuration Sources:");
foreach (var source in builder.Configuration.Sources)
{
    if (source is Microsoft.Extensions.Configuration.Json.JsonConfigurationSource jsonSource)
    {
        Console.WriteLine($" - JSON: {jsonSource.Path} (Optional: {jsonSource.Optional})");
    }
    else
    {
        Console.WriteLine($" - Other: {source.GetType().Name}");
    }
}

// Add Services
builder.Services.AddControllers(); // Added for Controllers

// Setup Memory Logging
var memoryLoggerProvider = new MemoryLoggerProvider();
// Also registers it as the ILoggerProvider that SupportService gets. Registering it again would log everything twice.
builder.Logging.AddProvider(memoryLoggerProvider);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IDatabase, Database>();
builder.Services.AddSingleton<GpsService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<GpsService>());
builder.Services.AddSingleton<ToneDetector>();
builder.Services.AddSingleton<Mdc1200Decoder>();

builder.Services.AddTransient<OpenScanner.Server.Decoders.P25>();
builder.Services.AddSingleton<RadioDataStore>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RadioDataStore>());
builder.Services.AddTransient<OpenScanner.Server.Decoders.DMR>();
builder.Services.AddTransient<OpenScanner.Server.Decoders.NFM>();
builder.Services.AddTransient<OpenScanner.Server.Decoders.AM>();
builder.Services.AddTransient<OpenScanner.Server.Decoders.WFM>();
builder.Services.AddSingleton<IDecoderFactory, OpenScanner.Server.Decoders.DecoderFactory>();
builder.Services.AddSingleton<RemoteTranscriptionClient>();
builder.Services.AddSingleton<ITranscriptionService, WhisperTranscriptionService>();
builder.Services.AddSingleton<IRecordingService, RecordingService>();
builder.Services.AddSingleton<IChannelService, ChannelService>();
builder.Services.AddSingleton<SdrDeviceService>();
builder.Services.AddSingleton<SdrManager>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SdrManager>());
builder.Services.AddSingleton<OpenScanner.Server.Audio.AudioMixer>();
builder.Services.AddSingleton<RecordingCleanupService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RecordingCleanupService>());
builder.Services.AddSingleton<NtfyNotificationService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NtfyNotificationService>());
builder.Services.AddSingleton<IncidentAnalysisService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<IncidentAnalysisService>());

if (radioProvider == "Mock")
{
    builder.Services.AddSingleton<IDeviceEnumerator, MockDeviceEnumerator>();
    builder.Services.AddSingleton<IMockAudioProvider, FileAudioProvider>();
    builder.Services.AddSingleton<IRadioSource, MockRadioSource>();
    builder.Services.AddHostedService(sp => (MockRadioSource)sp.GetRequiredService<IRadioSource>());
}
else
{
    if (receivers.Radio)
    {
        builder.Services.AddSingleton<IDm1701ClientFactory, Dm1701ClientFactory>();
        builder.Services.AddSingleton<Dm1701ChannelSync>();
        builder.Services.AddSingleton<Dm1701RadioSource>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Dm1701RadioSource>());
    }
    if (receivers.Sdr)
    {
        // One RtlDevice worker per dongle, combined into the single radio the app sees.
        builder.Services.AddSingleton<IDeviceEnumerator, RtlDeviceEnumerator>();
        builder.Services.AddSingleton<ISdrWorkerFactory, RtlWorkerFactory>();
        builder.Services.AddSingleton<RadioCoordinator>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<RadioCoordinator>());
    }
    else
    {
        builder.Services.AddSingleton<IDeviceEnumerator, NoSdrEnumerator>();
    }

    if (receivers.Both) builder.Services.AddSingleton<IRadioSource, CombinedRadioSource>();
    else if (receivers.Radio) builder.Services.AddSingleton<IRadioSource>(sp => sp.GetRequiredService<Dm1701RadioSource>());
    else builder.Services.AddSingleton<IRadioSource>(sp => sp.GetRequiredService<RadioCoordinator>());
}

// Open pages would otherwise hold up a shutdown for 30 s. The desktop app kills a server that takes over 8 s, which
// would leave an SDR's capture running.
if (receivers.Radio || AppPaths.IsDesktop)
    builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(5));

builder.Services.AddSingleton<IBackfillService, BackfillTranscriptionService>();
builder.Services.AddSingleton<ISupportService, SupportService>();
builder.Services.AddSingleton<IHostPowerService, HostPowerService>();
builder.Services.AddSingleton<WebSocketBroadcaster>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<PowerDmsClient>();
builder.Services.AddSingleton<IUpdateService, UpdateService>();
builder.Services.AddHostedService(sp => (UpdateService)sp.GetRequiredService<IUpdateService>());
builder.Services.AddCors();
// JSON lists with transcriptions shrink several-fold; matters most for the mobile app on
// cellular. Audio (/audio/*, /ws/audio) isn't in the MIME list and is left alone.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
    o.MimeTypes = new[] { "application/json", "text/plain", "text/html", "text/css", "application/javascript", "text/javascript", "image/svg+xml" };
});
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApiDocument(config => 
{
    config.DocumentName = "v1";
    config.Title = "OpenScanner API";
    config.Version = "v1.0.0";
    config.Description = "API for controlling the OpenScanner radio system, managing channels, and accessing recording history.";
    
    // Ensure the generated document uses relative paths for servers, allowing access from any host/IP
    config.PostProcess = document =>
    {
        document.Servers.Clear();
    };
});

var app = builder.Build();
app.Services.GetRequiredService<OpenScanner.Server.Audio.AudioMixer>().SetStereoLayout(
    await app.Services.GetRequiredService<IDatabase>().GetSettingAsync("StereoLayout"));

app.UseResponseCompression();
var allowedOrigins = SameOriginGuard.AllowedOrigins(app.Configuration);
app.UseSameOriginGuard(allowedOrigins);
app.UseCors(c => c.WithOrigins(allowedOrigins).AllowAnyMethod().AllowAnyHeader());
app.UseWebSockets();
app.UseOpenApi();
app.UseSwaggerUi(config => 
{
    config.DocumentTitle = "OpenScanner API";
    config.Path = "/swagger";
    config.DocumentPath = "/swagger/{documentName}/swagger.json";
});

// Static Files (Frontend)
var clientDistPath = AppPaths.ClientDist;
if (Directory.Exists(clientDistPath))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(clientDistPath),
        RequestPath = "",
        OnPrepareResponse = ClientCaching.Apply
    });
}

// Static Files (Audio Recordings)
var recordingsPath = AppPaths.RecordingsDir;
if (!Directory.Exists(recordingsPath)) Directory.CreateDirectory(recordingsPath);

var provider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
provider.Mappings[".raw"] = "application/octet-stream";

app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(recordingsPath),
    RequestPath = "/audio",
    ContentTypeProvider = provider
});

app.MapControllers(); // Map the controllers

// --- WebSockets ---
var wsBroadcaster = app.Services.GetRequiredService<WebSocketBroadcaster>();
var mutes = app.Services.GetRequiredService<IDatabase>().Mutes;
var liveMixer = app.Services.GetRequiredService<AudioMixer>();
mutes.Changed += liveMixer.ApplyMutes;
liveMixer.ApplyMutes(mutes.Current);
mutes.Changed += _ => wsBroadcaster.BroadcastMutes();
// The mixer separates out only the channels some client is listening to on their own.
wsBroadcaster.SoloedChannelsChanged += liveMixer.SetSoloed;
// AI call analysis finishes after the transcript was already broadcast; re-send the log so
// clients pick up its call type and incident location.
app.Services.GetRequiredService<IncidentAnalysisService>().OnInsightReady += wsBroadcaster.BroadcastLog;
app.Services.GetRequiredService<IncidentAnalysisService>().Summaries.OnSummaryReady += wsBroadcaster.BroadcastIncidentSummary;

// Stop every receiver first: the DM-1701 is handed back (scan and transmit block off), and SDR
// recordings in progress are stopped and finalized instead of being dropped with their .raw
// files left behind. This runs before waiting for open pages to disconnect.
app.Lifetime.ApplicationStopping.Register(() =>
{
    try { app.Services.GetRequiredService<IRadioSource>().Stop(); }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Error stopping receivers"); }
    if (app.Services.GetRequiredService<IRecordingService>() is RecordingService recordings &&
        !recordings.WhenFinalized().Wait(TimeSpan.FromSeconds(15)))
        app.Logger.LogWarning("Recordings were still being finalized at shutdown");
});

// The desktop app holds the server's standard input open and closes it to stop the server. This works the same on every
// system, and also when the app itself dies, so a DM-1701 is never left with its transmitter blocked.
if (AppPaths.IsDesktop)
{
    _ = Task.Run(async () =>
    {
        await Console.OpenStandardInput().CopyToAsync(Stream.Null);
        app.Lifetime.StopApplication();
    });
}

app.Map("/ws/control", async (HttpContext context) =>
{
    if (context.WebSockets.IsWebSocketRequest)
    {
        using var ws = await context.WebSockets.AcceptWebSocketAsync();
        await wsBroadcaster.HandleControlConnection(ws, CompactState.Parse(context.Request.Query["state"]));
    }
    else
    {
        context.Response.StatusCode = 400;
    }
});

app.Map("/ws/audio", async (HttpContext context) =>
{
    if (context.WebSockets.IsWebSocketRequest)
    {
        // No ?codec= at all means a pre-negotiation client, which keeps getting raw PCM.
        var codecParam = context.Request.Query.TryGetValue("codec", out var v) ? v.ToString() : null;
        var codec = AudioNegotiation.Negotiate(codecParam, wsBroadcaster.OpusAvailable);
        var solo = SoloChannel.Parse(context.Request.Query["solo"]);
        using var ws = await context.WebSockets.AcceptWebSocketAsync();
        await wsBroadcaster.HandleAudioConnection(ws, codec, solo);
    }
    else
    {
        context.Response.StatusCode = 400;
    }
});

// SPA Fallback
app.MapFallback(async context =>
{
    var indexPath = Path.Combine(clientDistPath, "index.html");
    if (File.Exists(indexPath))
    {
        // SendFileAsync sets no Content-Type, and never cache the shell: it names
        // the hashed assets of the installed build, which change on every update.
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        await context.Response.SendFileAsync(indexPath);
    }
    else
    {
        context.Response.StatusCode = 404;
        await context.Response.WriteAsync("Client not found");
    }
});

await app.Services.GetRequiredService<ToneDetector>().LoadDiscoveryAsync();
app.Run();

public partial class Program { }
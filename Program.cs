using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Actions;
using Interceptor.Core.Datasets;
using Interceptor.Core.Recording;
using Interceptor.Core.Modules;
using Interceptor.Modules.BlueMoon;
using Interceptor.Host;
using BmTools;

// Local launcher discovers the exact built-in catalog without starting a service or reading keys.
if (args.Length == 1 && args[0] == "--list-modules-json")
{
    Console.WriteLine(JsonSerializer.Serialize(BlueMoonModules.Create().Modules, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    return;
}

// CLI validation uses the exact same registry and validation as managed startup.
if (args.Length > 0 && args[0] == "--validate-settings")
{
    if (args.Length != 2)
    {
        Console.Error.WriteLine("Usage: --validate-settings <file>");
        Environment.ExitCode = 2;
        return;
    }
    try
    {
        _ = new ManagedSettingsStore(args[1], BuiltInInterfaceCatalog.Create()).Read();
        Console.WriteLine("Managed settings are valid.");
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
    {
        Console.Error.WriteLine("Managed settings validation failed: " + ex.GetType().Name);
        Environment.ExitCode = 2;
    }
    return;
}

ReplayOptions? replay = null;
if (args.Length > 0 && args[0] is "--replay" or "--validate-recording")
{
    try
    {
        if(args.Length<2||args.Length>3||(args[0]=="--validate-recording"&&args.Length!=2))
            throw new ArgumentException("Usage: --replay <file> [speed] or --validate-recording <file>");
        var recording=RecordingFormat.Load(args[1],BuiltInInterfaceCatalog.Create());
        if(args[0]=="--validate-recording")
        {
            Console.WriteLine($"Valid recording: {recording.Events.Length} events, {recording.DurationMs} ms.");
            return;
        }
        var speed=args.Length==3?double.Parse(args[2],System.Globalization.CultureInfo.InvariantCulture):1d;
        if(!double.IsFinite(speed)||speed<0.25||speed>100)
            throw new ArgumentException("Replay speed must be between 0.25 and 100.");
        replay=new(recording,speed);
        args=[];
    }
    catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or FormatException or OverflowException)
    {
        Console.Error.WriteLine("Recording rejected: "+ex.GetType().Name);
        Environment.ExitCode=2;
        return;
    }
}

var builder = WebApplication.CreateBuilder(args);
if(replay is not null)
{
    builder.Configuration["Interceptor:ManagedSettings"]="false";
    builder.Configuration["Interceptor:Cache:Enabled"]="false";
    builder.Configuration["Interceptor:Port"]=Environment.GetEnvironmentVariable("Interceptor__Port")??"5001";
}
var options = builder.Configuration.GetSection("Interceptor");
var modules = BlueMoonModules.Create();
var registry = modules.Registry;
var openApi = DatasetOpenApi.Create(modules);
var managedMode = options.GetValue("ManagedSettings", false);
ManagedSettingsStore? managedStore = null;
ManagedSettings? activeSettings = null;
if (managedMode)
{
    var settingsPath = options["ManagedSettingsPath"];
    if (string.IsNullOrWhiteSpace(settingsPath))
        settingsPath = Path.Combine(builder.Environment.ContentRootPath, "data", "settings.json");
    if (!Path.IsPathFullyQualified(settingsPath))
        throw new InvalidOperationException("ManagedSettingsPath must be an absolute path.");
    managedStore = new ManagedSettingsStore(settingsPath, registry);
    activeSettings = managedStore.Read().Settings;
    // The managed file owns these non-secret settings; legacy env/JSON remain available outside managed mode.
    builder.Configuration["Interceptor:Port"] = activeSettings.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    builder.Configuration["Interceptor:Cache:Enabled"] = activeSettings.CacheEnabled.ToString();
}
var port = options.GetValue("Port", 5000);
if (port is < 1024 or > 65535) throw new InvalidOperationException("Interceptor port must be between 1024 and 65535.");
var ingestKey = options["IngestKey"];
var readKey = options["ReadKey"];
var adminKey = options["AdminKey"];
var actionKey = options["ActionKey"];
var actionsEnabled = replay is null && (activeSettings?.ActionsEnabled ?? options.GetValue("Actions:Enabled", false));
if(actionsEnabled && (string.IsNullOrWhiteSpace(actionKey)||actionKey.Length<32||actionKey==readKey||actionKey==ingestKey||actionKey==adminKey))
    throw new InvalidOperationException("Actions require a distinct ActionKey of at least 32 characters.");
if (string.IsNullOrWhiteSpace(ingestKey) || string.IsNullOrWhiteSpace(readKey) ||
    ingestKey.Length < 32 || readKey.Length < 32 || ingestKey == readKey)
    throw new InvalidOperationException("Configure distinct Interceptor:IngestKey and ReadKey (at least 32 characters).");
if (managedMode && string.IsNullOrWhiteSpace(adminKey))
    throw new InvalidOperationException("Managed mode requires a distinct admin key.");
if (!string.IsNullOrWhiteSpace(adminKey) &&
    (adminKey.Length < 32 || adminKey == readKey || adminKey == ingestKey))
    throw new InvalidOperationException("Admin key must be distinct and at least 32 characters.");
var allowed = replay?.Recording.Interfaces ?? activeSettings?.EnabledInterfaces ?? options.GetSection("AllowedInterfaces").Get<string[]>() ?? [];
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(IPAddress.Loopback, port);
    k.Limits.MaxRequestBodySize = 262144;
});
builder.Services.AddSingleton<IProtocolReducer, TguiProtocol>();
builder.Services.AddSingleton(sp => new StateStore(sp.GetRequiredService<IProtocolReducer>(), allowed));
builder.Services.AddSingleton(registry);
builder.Services.AddSingleton(modules);
foreach (var normalizer in modules.Normalizers()) builder.Services.AddSingleton<IDatasetNormalizer>(normalizer);
builder.Services.AddSingleton<DatasetService>();
foreach (var projection in modules.Projections())
    builder.Services.AddSingleton<IStateProjection>(projection);
builder.Services.AddSingleton<Ingestion>();
builder.Services.AddHostedService<Ingestion>(sp => sp.GetRequiredService<Ingestion>());
var capturePolicy = new CacheCapturePolicy(options.GetSection("Cache"), allowed, registry, actionsEnabled);
builder.Services.AddSingleton(capturePolicy);
builder.Services.AddSingleton(sp=>new ActionBroker(sp.GetRequiredService<StateStore>(),capturePolicy.ActionsEnabled,
    CacheCapturePolicy.SourceId,capturePolicy.InstanceId+"-",capturePolicy.Fields.Keys));
var captureDiagnostics = new CaptureDiagnostics();
builder.Services.AddSingleton(captureDiagnostics);
if(replay is null)
{
    builder.Services.AddHostedService<CacheInjector>();
    builder.Services.AddHostedService<CaptureExpiry>();
}
else
{
    captureDiagnostics.SetMode("disabled");
    builder.Services.AddSingleton(replay);
    builder.Services.AddSingleton<ReplayPlayback>();
    builder.Services.AddHostedService<ReplayPlayback>(sp=>sp.GetRequiredService<ReplayPlayback>());
}
if(replay is null&&managedMode&&options.GetValue("LauncherStdin",false))
    builder.Services.AddHostedService<LauncherLifetime>();
ToolManager? toolManager = null;
if (OperatingSystem.IsWindows() && replay is null && managedMode)
{
    var settingsPath = options["ManagedSettingsPath"] ?? Path.Combine(builder.Environment.ContentRootPath, "data", "settings.json");
    toolManager = new ToolManager(Path.Combine(Path.GetDirectoryName(settingsPath)!, "services"),
        $"http://127.0.0.1:{port}", readKey!, capturePolicy.ActionsEnabled ? actionKey : null);
    builder.Services.AddSingleton(toolManager);
    builder.Services.AddHostedService<ToolManager>(sp => sp.GetRequiredService<ToolManager>());
}
builder.Services.AddSignalR(o => { o.MaximumReceiveMessageSize = 16384; o.EnableDetailedErrors = false; });
var app = builder.Build();
if(replay is not null)
{
    // Replay is a separate, read-only host. It must not accept live producers.
    app.Use(async (context,next)=>
    {
        if(context.Request.Path.StartsWithSegments("/api/v1/capture")||context.Request.Path.StartsWithSegments("/api/v1/ingest")||context.Request.Path.StartsWithSegments("/api/v1/actions"))
        {context.Response.StatusCode=403;return;}
        await next();
    });
}

// Record only aggregate HTTP outcomes, including authorization failures and preflight requests.
app.Use(async (context, next) =>
{
    if (!string.Equals(context.Request.Path.Value, "/api/v1/capture", StringComparison.OrdinalIgnoreCase))
    { await next(); return; }
    var status = 500;
    try
    {
        await next();
        status = context.Response.StatusCode;
    }
    finally
    {
        captureDiagnostics.RecordHttp(HttpMethods.IsPost(context.Request.Method),
            HttpMethods.IsOptions(context.Request.Method), status);
    }
});

// Loopback is necessary but insufficient: separate explicit credentials for writers/readers.
// Reject browser cross-origin access; no permissive CORS.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/v1/capture"))
    {
        if (!capturePolicy.Enabled || capturePolicy.Fields.Count == 0)
        { context.Response.StatusCode = 404; return; }
        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length != 0)
        {
            if (!capturePolicy.AllowsOrigin(origin))
            { context.Response.StatusCode = 403; return; }
            context.Response.Headers["Access-Control-Allow-Origin"] = origin;
            context.Response.Headers["Vary"] = "Origin";
            context.Response.Headers["Access-Control-Allow-Methods"] = "POST, OPTIONS";
            context.Response.Headers["Access-Control-Allow-Headers"] = "Authorization, Content-Type";
            if (context.Request.Headers["Access-Control-Request-Private-Network"] == "true")
                context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
        }
        if (HttpMethods.IsOptions(context.Request.Method))
        { context.Response.StatusCode = 204; return; }
        if (!HttpMethods.IsPost(context.Request.Method))
        { context.Response.StatusCode = 405; return; }
        var auth = context.Request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(auth[7..]), Encoding.UTF8.GetBytes(capturePolicy.Key)))
        { context.Response.StatusCode = 401; return; }
        await next();
        return;
    }
    if (context.Request.Headers.ContainsKey("Origin"))
    {
        var origin = context.Request.Headers.Origin.ToString();
        if (!string.Equals(origin, $"http://127.0.0.1:{port}", StringComparison.Ordinal))
        { context.Response.StatusCode = 403; return; }
    }
    if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/stream"))
    {
        var isWrite = context.Request.Path.StartsWithSegments("/api/v1/ingest");
        var isAdmin = context.Request.Path.StartsWithSegments("/api/v1/admin");
        var isAction = context.Request.Path.StartsWithSegments("/api/v1/actions");
        if (isAction && !capturePolicy.ActionsEnabled) { context.Response.StatusCode=404; return; }
        if (isAdmin && (string.IsNullOrWhiteSpace(adminKey) || managedStore is null))
        { context.Response.StatusCode = 404; return; }
        var expected = isAction ? actionKey : isAdmin ? adminKey : isWrite ? ingestKey : readKey;
        if (isAdmin || isAction) context.Response.Headers.CacheControl = "no-store";
        var actual = context.Request.Headers.Authorization.ToString();
        if (!actual.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(actual[7..]), Encoding.UTF8.GetBytes(expected!)))
        { context.Response.StatusCode = 401; return; }
    }
    await next();
});

var api = app.MapGroup("/api/v1");
if (toolManager is { } manager)
{
    // Export only the running service's client credentials under the launching Windows account.
    // The browser receives a status code, never the contents of the protected profile.
    var profileGate = new object();
    api.MapPost("/admin/profile", (bool actions, bool replace) =>
    {
        if (actions && !capturePolicy.ActionsEnabled) return Results.BadRequest();
        lock (profileGate)
        {
            if (!replace && BmToolsProfile.Exists) return Results.Conflict();
            try
            {
                new BmToolsProfile($"http://127.0.0.1:{port}", readKey, actions ? actionKey! : "").Save();
                return Results.NoContent();
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return Results.Problem("Unable to save the local client profile.");
            }
        }
    });
    api.MapGet("/admin/services", async (CancellationToken ct) =>
    {
        try { return Results.Ok(await manager.ListAsync(ct)); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or UnauthorizedAccessException)
        { return Results.Problem("Service state cannot be read."); }
    });
    api.MapPost("/admin/services/{id}/{operation}", async (string id, string operation, bool? actions, CancellationToken ct) =>
    {
        try { return Results.Ok(await manager.ExecuteAsync(id, operation, actions == true, ct)); }
        catch (InvalidOperationException ex) { return Results.BadRequest(new {error=ex.Message}); }
        catch (InvalidDataException ex) { return Results.BadRequest(new {error=ex.Message}); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return Results.Problem("Service operation failed. Check GitHub access, package integrity and local file permissions."); }
    });
}
if (managedStore is not null && activeSettings is not null)
{
    // These endpoints accept only the distinct admin key. No read/ingest/capture key is returned.
    var store = managedStore;
    var active = activeSettings;
    api.MapGet("/admin/settings", () =>
    {
        try
        {
            var pending = store.Read();
            return Results.Ok(new { active, pending, modules = modules.Modules,
                profileAvailable = toolManager is not null, profileExists = toolManager is not null && BmToolsProfile.Exists,
                restartRequired = !ManagedSettingsStore.Same(active, pending.Settings) });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { return Results.Problem("Managed settings cannot be read."); }
    });
    api.MapPut("/admin/settings", (SettingsUpdate update) =>
    {
        try
        {
            var result = store.Update(update);
            return Results.Json(result, statusCode: result.Outcome switch
            {
                "saved" => 200, "conflict" => 409, _ => 400
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { return Results.Problem("Managed settings cannot be written."); }
    });
}

api.MapPost("/ingest", async (SourceEvent value, Ingestion ingress, CancellationToken ct) =>
{
    // A normal producer must not impersonate a live action-capable page.
    if(value.SourceId==CacheCapturePolicy.SourceId)return Results.StatusCode(403);
    var result = await ingress.SubmitAsync(value, ct);
    var code = result.Outcome switch
    {
        "accepted" or "duplicate" => 200,
        "forbidden" => 403,
        "reset_required" => 409,
        "capacity" or "busy" => 429,
        "internal_error" => 500,
        _ => 400
    };
    return Results.Json(result, statusCode: code);
});
api.MapPost("/capture", async (SourceEvent value, CacheCapturePolicy policy, Ingestion ingress, CancellationToken ct) =>
{
    var filtered = policy.Filter(value);
    if (filtered is null) return Results.StatusCode(403);
    var result = await ingress.SubmitAsync(filtered, ct);
    var code = result.Outcome switch
    {
        "accepted" or "duplicate" => 200,
        "forbidden" => 403,
        "reset_required" => 409,
        "capacity" or "busy" => 429,
        "internal_error" => 500,
        _ => 400
    };
    return Results.Json(result, statusCode: code);
});
api.MapGet("/actions/catalog", (ActionBroker broker) => Results.Ok(ActionCatalog.List()));
api.MapGet("/actions/targets", (ActionBroker broker) => Results.Ok(broker.Targets()));
api.MapPost("/actions", (ActionRequest request, ActionBroker broker) =>
{
    var receipt=broker.Submit(request);
    return Results.Json(receipt,statusCode:receipt.State=="rejected"?409:202);
});
api.MapGet("/actions/{id:guid}", (Guid id,ActionBroker broker) =>
    broker.Get(id) is {} receipt?Results.Ok(receipt):Results.NotFound());
api.MapGet("/actions/{id:guid}/feed", async (Guid id,HttpContext context,ActionBroker broker) =>
{
    var observation=broker.Observe(id);
    if(observation.Receipt is null){context.Response.StatusCode=404;return;}
    context.Response.ContentType="text/event-stream";
    context.Response.Headers.CacheControl="no-store";
    var ct=context.RequestAborted;
    var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
    ActionReceipt? previous=null;
    while(observation.Receipt is {} receipt)
    {
        if(receipt!=previous)
        {
            await context.Response.WriteAsync("data: "+JsonSerializer.Serialize(receipt,json)+"\n\n",ct);
            await context.Response.Body.FlushAsync(ct);
            previous=receipt;
        }
        if(receipt.State is not ("queued" or "delivered"))return;
        try { await observation.Changed.WaitAsync(TimeSpan.FromMilliseconds(500),ct); }
        catch(TimeoutException) { }
        observation=broker.Observe(id);
    }
});
api.MapPost("/capture/actions/poll", (ActionPoll poll,ActionBroker broker) =>
    broker.Enabled && broker.Poll(poll) is {} delivery?Results.Ok(delivery):Results.NoContent());
api.MapPost("/capture/actions/report", (ActionReport report,ActionBroker broker) =>
    broker.Report(report)?Results.NoContent():Results.StatusCode(409));
api.MapGet("/datasets", (DatasetService datasets) => Results.Ok(datasets.List()));
api.MapGet("/datasets/{module}/{name}", (string module,string name,DatasetService datasets) =>
    datasets.Contains(module,name) ? Results.Ok(datasets.Read(module,name)) : Results.NotFound());
api.MapGet("/datasets/{module}/{name}/feed", async (string module,string name,HttpContext context,DatasetService datasets) =>
{
    if (!datasets.Contains(module,name)) { context.Response.StatusCode=404; return; }
    context.Response.ContentType="text/event-stream";
    context.Response.Headers.CacheControl="no-store";
    var jsonOptions=new JsonSerializerOptions(JsonSerializerDefaults.Web);
    await foreach(var frame in datasets.Subscribe(module,name,context.RequestAborted))
    {
        await context.Response.WriteAsync("data: "+JsonSerializer.Serialize(frame,jsonOptions)+"\n\n",context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }
});
api.MapGet("/openapi.json", () => Results.Json(openApi));
api.MapGet("/module-catalog", (ModuleCatalog catalog) => Results.Ok(catalog.Modules));
var productVersion = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";
api.MapGet("/health", () => Results.Ok(new { status = "running", version = productVersion, protocolVersion = 1, mode=replay is null?"live":"replay" }));
api.MapGet("/replay-status", (HttpContext context) =>
{
    var playback=context.RequestServices.GetService<ReplayPlayback>();
    return playback is null?Results.NotFound():Results.Ok(playback.Read());
});
api.MapGet("/diagnostics", (StateStore store, Ingestion ingress, CaptureDiagnostics capture) =>
    Results.Ok(new { state = store.Diagnostics(), ingestion = ingress.Diagnostics(), capture = capture.Read() }));
api.MapGet("/source-health", (CaptureDiagnostics capture) => Results.Ok(capture.Read()));
api.MapGet("/state-feed", async (HttpContext context, StateStore store) =>
{
    context.Response.ContentType = "text/event-stream";
    context.Response.Headers.CacheControl = "no-store";
    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    await foreach (var frame in store.SubscribeFrames(context.RequestAborted))
    {
        await context.Response.WriteAsync("data: " + JsonSerializer.Serialize(frame, options) + "\n\n",
            context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }
});
api.MapGet("/capabilities", (StateStore store) => Results.Ok(new
{
    protocol = "bluemoon-tgui", protocolVersion = 1,
    allowedInterfaces = store.AllowedInterfaces, transports = new[] { "rest", "sse", "signalr" }, stateFeedVersion = 1, actionsEnabled=capturePolicy.ActionsEnabled, mode=replay is null?"live":"replay"
}));
api.MapGet("/catalog", (InterfaceRegistry catalog, StateStore store, CacheCapturePolicy policy) =>
    Results.Ok(catalog.Describe(store.AllowedInterfaces, policy.Fields)));
api.MapGet("/catalog/{name}", (string name, InterfaceRegistry catalog, StateStore store, CacheCapturePolicy policy) =>
{
    var entry = catalog.Describe(store.AllowedInterfaces, policy.Fields).FirstOrDefault(x => x.InterfaceName == name);
    return entry is null ? Results.NotFound() : Results.Ok(entry);
});
api.MapGet("/interfaces", (StateStore store) => Results.Ok(store.List()));
api.MapGet("/interfaces/{source}/{session}/{stream}", (string source, string session, string stream, StateStore store) =>
{
    var item = store.List().FirstOrDefault(x => x.Identity == new StreamIdentity(source, session, stream));
    return item is null ? Results.NotFound() : Results.Ok(item);
});
api.MapGet("/sessions", (StateStore store) => store.List().Select(s => new { s.Identity.SourceId, s.Identity.SessionId }).Distinct());
api.MapGet("/sources", (StateStore store) => store.List().Select(s => s.Identity.SourceId).Distinct());
api.MapGet("/modules", (IEnumerable<IStateProjection> projections) =>
    projections.GroupBy(p => p.Module).Select(g => new { id = g.Key, interfaces = g.SelectMany(p => p.Interfaces).Distinct() }));
api.MapGet("/modules/{module}/datasets", (string module, StateStore store, IEnumerable<IStateProjection> projections) =>
    projections.Where(p => p.Module == module).SelectMany(p => store.List().SelectMany(p.Project)));
api.MapGet("/events", async (HttpContext context, StateStore store) =>
{
    context.Response.ContentType = "text/event-stream";
    context.Response.Headers.CacheControl = "no-cache";
    var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    await foreach (var item in store.Subscribe(context.RequestAborted))
    {
        await context.Response.WriteAsync("data: " + JsonSerializer.Serialize(item, jsonOptions) + "\n\n", context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }
});
app.MapHub<StreamHub>("/stream");
app.MapDashboard(replay is not null, managedMode, toolManager is not null);
app.Run();

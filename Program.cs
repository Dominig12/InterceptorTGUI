using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Interceptor.Core;
using Interceptor.Host;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("Interceptor");
var port = options.GetValue("Port", 5000);
var ingestKey = options["IngestKey"];
var readKey = options["ReadKey"];
if (string.IsNullOrWhiteSpace(ingestKey) || string.IsNullOrWhiteSpace(readKey) ||
    ingestKey.Length < 32 || readKey.Length < 32 || ingestKey == readKey)
    throw new InvalidOperationException("Configure distinct Interceptor:IngestKey and ReadKey (at least 32 characters).");
var allowed = options.GetSection("AllowedInterfaces").Get<string[]>() ?? [];
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(IPAddress.Loopback, port);
    k.Limits.MaxRequestBodySize = 262144;
});
builder.Services.AddSingleton<IProtocolReducer, TguiProtocol>();
builder.Services.AddSingleton(sp => new StateStore(sp.GetRequiredService<IProtocolReducer>(), allowed));
foreach (var projection in BlueMoonProfile.CreateProjections())
    builder.Services.AddSingleton<IStateProjection>(projection);
builder.Services.AddSingleton<Ingestion>();
builder.Services.AddHostedService<Ingestion>(sp => sp.GetRequiredService<Ingestion>());
builder.Services.AddSignalR(o => { o.MaximumReceiveMessageSize = 16384; o.EnableDetailedErrors = false; });
var app = builder.Build();

// Loopback is necessary but insufficient: separate explicit credentials for writers/readers.
// Reject browser cross-origin access; no permissive CORS.
app.Use(async (context, next) =>
{
    if (context.Request.Headers.ContainsKey("Origin"))
    {
        var origin = context.Request.Headers.Origin.ToString();
        if (!string.Equals(origin, $"http://127.0.0.1:{port}", StringComparison.Ordinal))
        { context.Response.StatusCode = 403; return; }
    }
    if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/stream"))
    {
        var isWrite = context.Request.Path.StartsWithSegments("/api/v1/ingest");
        var expected = isWrite ? ingestKey : readKey;
        var actual = context.Request.Headers.Authorization.ToString();
        if (!actual.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(actual[7..]), Encoding.UTF8.GetBytes(expected!)))
        { context.Response.StatusCode = 401; return; }
    }
    await next();
});

var api = app.MapGroup("/api/v1");
api.MapPost("/ingest", async (SourceEvent value, Ingestion ingress, CancellationToken ct) =>
{
    var result = await ingress.SubmitAsync(value, ct);
    var code = result.Outcome switch
    {
        "accepted" or "duplicate" => 200,
        "forbidden" => 403,
        "reset_required" => 409,
        "capacity" or "busy" => 429,
        _ => 400
    };
    return Results.Json(result, statusCode: code);
});
api.MapGet("/health", () => Results.Ok(new { status = "running", protocolVersion = 1 }));
api.MapGet("/capabilities", (StateStore store) => Results.Ok(new
{
    protocol = "bluemoon-tgui", protocolVersion = 1,
    allowedInterfaces = store.AllowedInterfaces, transports = new[] { "rest", "sse", "signalr" }
}));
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
app.MapGet("/", () => Results.Content("""
<!doctype html><html lang="en"><meta charset="utf-8"><title>InterceptorTGUI</title>
<style>body{font:16px system-ui;max-width:900px;margin:4rem auto;padding:1rem;background:#111827;color:#e5e7eb}input,button{padding:.6rem}pre{white-space:pre-wrap;overflow-wrap:anywhere}</style>
<h1>InterceptorTGUI</h1><p>Local diagnostics. Read key stays in this page's memory.</p>
<input id="key" type="password" placeholder="Read key" autocomplete="off">
<button id="load">Refresh</button><pre id="output"></pre>
<script>
document.getElementById('load').onclick=async()=>{
 const out=document.getElementById('output');
 try {
 const headers={Authorization:'Bearer '+document.getElementById('key').value};
 const paths=['health','capabilities','modules','interfaces'];
 const result=await Promise.all(paths.map(async p=>{
 const r=await fetch('/api/v1/'+p,{headers,cache:'no-store'});
 if(!r.ok)throw Error(p+': '+r.status); return [p,await r.json()];
 }));
 out.textContent=JSON.stringify(Object.fromEntries(result),null,2);
 } catch(e){out.textContent=String(e);}
};
</script></html>
""", "text/html"));
app.Run();


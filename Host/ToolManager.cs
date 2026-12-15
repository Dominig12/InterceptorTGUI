using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Interceptor.Host;

// Only explicit local administrator requests may install and run these fixed first-party tools.
// This is an application lifecycle manager, not a game action dispatcher.
public sealed class ToolManager : IHostedService, IDisposable
{
    private sealed record Tool(string Id, string Exe, bool Preview, bool Web);
    private sealed record Package(string Version, string Directory);
    private sealed record Release(Version Version, string Tag, string Url, string? Digest, bool Sidecar);
    public sealed record ToolStatus(string Id, string? InstalledVersion, string? AvailableVersion,
        string State, bool ActionAccess, string? WebUrl, bool ActionsEnabled);
    private static readonly Tool[] Catalog =
    [
        new("GpsTrackerUltimateV1", "GpsTrackerUltimate.exe", false, false),
        new("ArcadeScienceBM", "ArcadeScienceBM.App.exe", false, false),
        new("AutoChemMaster", "AutoChemMaster.exe", true, true)
    ];
    private readonly string root, endpoint, readKey;
    private readonly string? actionKey;
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private readonly SemaphoreSlim gate = new(1,1);
    private readonly Dictionary<string,(Process Process,bool Actions,bool Web)> running = new(StringComparer.Ordinal);
    private readonly Dictionary<string,string> available = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private bool stopping;

    public ToolManager(string root, string endpoint, string readKey, string? actionKey)
    {
        this.root = Path.GetFullPath(root);
        this.endpoint = endpoint;
        this.readKey = readKey;
        this.actionKey = actionKey;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("InterceptorTGUI-ServiceManager/1.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }
    private Tool Find(string id) => Catalog.SingleOrDefault(x => x.Id == id)
        ?? throw new InvalidOperationException("Unknown service.");
    private string ToolRoot(Tool tool) => Path.Combine(root,tool.Id);
    private string Pointer(Tool tool) => Path.Combine(ToolRoot(tool),"current.json");
    private Package? Installed(Tool tool)
    {
        var path = Pointer(tool);
        if (!File.Exists(path)) return null;
        var p = JsonSerializer.Deserialize<Package>(File.ReadAllText(path),Json)
            ?? throw new InvalidDataException("Invalid package pointer.");
        if (!Regex.IsMatch(p.Directory,@"^\d+\.\d+\.\d+-[a-f0-9]{32}$") ||
            !Version.TryParse(p.Version,out var parsed) || parsed.Revision != -1 ||
            !p.Directory.StartsWith(p.Version+"-",StringComparison.Ordinal) ||
            !File.Exists(Path.Combine(ToolRoot(tool),"packages",p.Directory,tool.Exe)))
            throw new InvalidDataException("Invalid installed package.");
        return p;
    }
    private bool IsRunning(Tool tool)
    {
        if (!running.TryGetValue(tool.Id,out var value)) return false;
        if (!value.Process.HasExited) return true;
        running.Remove(tool.Id); value.Process.Dispose(); return false;
    }
    private ToolStatus Status(Tool tool)
    {
        var installed = Installed(tool);
        bool active = IsRunning(tool);
        return new(tool.Id,installed?.Version,available.GetValueOrDefault(tool.Id),
            active?"running":installed is null?"notInstalled":"stopped",
            active && running[tool.Id].Actions, active && running[tool.Id].Web?"http://127.0.0.1:5092/":null, !string.IsNullOrEmpty(actionKey));
    }
    public async Task<ToolStatus[]> ListAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return Catalog.Select(Status).ToArray(); }
        finally { gate.Release(); }
    }
    public async Task<ToolStatus> ExecuteAsync(string id,string operation,bool actions,CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Service manager requires Windows.");
        var tool = Find(id);
        await gate.WaitAsync(ct);
        try
        {
            if (stopping) throw new InvalidOperationException("Host is stopping.");
            switch (operation)
            {
                case "check":
                    available[tool.Id]=(await LatestAsync(tool,ct)).Version.ToString();
                    break;
                case "install":
                    if (IsRunning(tool)) throw new InvalidOperationException("Stop this service before updating.");
                    await InstallAsync(tool,ct);
                    break;
                case "start":
                    Start(tool,actions);
                    break;
                case "stop":
                    await Stop(tool,ct);
                    break;
                default: throw new InvalidOperationException("Unknown operation.");
            }
            return Status(tool);
        }
        finally { gate.Release(); }
    }
    private async Task<Release> LatestAsync(Tool tool,CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/repos/Dominig12/{tool.Id}/releases?per_page=100");
        using var response = await http.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Release? best = null;
        var name = tool.Id+"-win-x64.zip";
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            var tag = r.GetProperty("tag_name").GetString() ?? "";
            if (r.GetProperty("draft").GetBoolean() ||
                (r.GetProperty("prerelease").GetBoolean()&&!tool.Preview) ||
                !Regex.IsMatch(tag,@"^v\d+\.\d+\.\d+$") ||
                !Version.TryParse(tag[1..],out var version)) continue;
            var assets = r.GetProperty("assets").EnumerateArray().ToArray();
            var matches = assets.Where(x=>x.GetProperty("name").GetString()==name).ToArray();
            if (matches.Length!=1) continue;
            string? digest = matches[0].TryGetProperty("digest",out var d) && d.ValueKind==JsonValueKind.String ? d.GetString() : null;
            bool sidecar = assets.Any(x=>x.GetProperty("name").GetString()==name+".sha256");
            if (!sidecar && (digest is null || !Regex.IsMatch(digest,@"^sha256:[a-fA-F0-9]{64}$"))) continue;
            if (best is null || version>best.Version)
                best=new(version,tag,$"https://github.com/Dominig12/{tool.Id}/releases/download/{tag}/{name}",digest,sidecar);
        }
        return best??throw new InvalidOperationException("No compatible checksummed GitHub release.");
    }
    private async Task DownloadAsync(string url,string path,long limit,CancellationToken ct)
    {
        using var response=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength>limit) throw new InvalidDataException("Download exceeds size limit.");
        await using var input=await response.Content.ReadAsStreamAsync(ct);
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
        byte[] buffer=new byte[65536]; long count=0; int n;
        while ((n=await input.ReadAsync(buffer,ct))!=0)
        {
            count+=n;
            if (count>limit) throw new InvalidDataException("Download exceeds size limit.");
            await output.WriteAsync(buffer.AsMemory(0,n),ct);
        }
    }
    private async Task InstallAsync(Tool tool,CancellationToken ct)
    {
        var release=await LatestAsync(tool,ct);
        var version=release.Version.ToString();
        available[tool.Id]=version;
        var old=Installed(tool);
        if (old is not null && Version.Parse(old.Version)>=release.Version) return;
        Directory.CreateDirectory(ToolRoot(tool));
        var packages=Path.Combine(ToolRoot(tool),"packages");
        Directory.CreateDirectory(packages);
        var stage=Path.Combine(ToolRoot(tool),".stage-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var zip=Path.Combine(stage,tool.Id+"-win-x64.zip");
        try
        {
            await DownloadAsync(release.Url,zip,512L*1024*1024,ct);
            string hash;
            await using(var stream=File.OpenRead(zip))
                hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct)).ToLowerInvariant();
            if (release.Digest is not null && (!Regex.IsMatch(release.Digest,@"^sha256:[a-fA-F0-9]{64}$") ||
                !string.Equals(release.Digest[7..],hash,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("GitHub asset digest mismatch.");
            if (release.Sidecar)
            {
                await DownloadAsync(release.Url+".sha256",zip+".sha256",4096,ct);
                var parts=Regex.Split((await File.ReadAllTextAsync(zip+".sha256",ct)).Trim(),@"\s+");
                if (parts.Length!=2||!string.Equals(parts[0],hash,StringComparison.OrdinalIgnoreCase)||
                    parts[1].TrimStart('*')!=Path.GetFileName(zip)) throw new InvalidDataException("SHA-256 sidecar mismatch.");
            }
            var payload=Path.Combine(stage,"payload");
            Extract(zip,payload,ct);
            if (!File.Exists(Path.Combine(payload,tool.Exe))) throw new InvalidDataException("Missing expected executable.");
            var contract=Path.Combine(payload,"bm-tools-contract.json");
            if (!File.Exists(contract)) throw new InvalidDataException("Release does not yet support managed launch contract v1.");
            using(var doc=JsonDocument.Parse(await File.ReadAllTextAsync(contract,ct)))
                if(doc.RootElement.GetProperty("version").GetInt32()!=1) throw new InvalidDataException("Unsupported managed launch contract.");
            var directory=version+"-"+Guid.NewGuid().ToString("N");
            Directory.Move(payload,Path.Combine(packages,directory));
            var temp=Path.Combine(stage,"current.json");
            await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(new Package(version,directory),Json),ct);
            File.Move(temp,Pointer(tool),true);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage,true); }
    }
    internal static void Extract(string zip,string destination,CancellationToken ct)
    {
        Directory.CreateDirectory(destination);
        using var archive=ZipFile.OpenRead(zip);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        if (archive.Entries.Count>20000) throw new InvalidDataException("Too many archive entries.");
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            string rel=entry.FullName.Replace('\\','/').TrimEnd('/');
            if (rel.Length==0||!Regex.IsMatch(rel,@"^[A-Za-z0-9._ /-]+$")||!seen.Add(rel)||
                rel.Split('/').Any(s=>s.Length==0||s is "." or ".."||s.EndsWith('.')||s.EndsWith(' ')||
                    Regex.IsMatch(s,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase))||
                ((entry.ExternalAttributes>>16)&0xf000)==0xa000)
                throw new InvalidDataException("Unsafe archive entry.");
            total=checked(total+entry.Length);
            if (total>2L*1024*1024*1024) throw new InvalidDataException("Expanded package exceeds size limit.");
            var target=Path.GetFullPath(Path.Combine(destination,rel));
            if (!target.StartsWith(Path.GetFullPath(destination)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Archive path escapes destination.");
            if (entry.FullName.EndsWith('/')||entry.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target,false);
        }
    }
    private void Start(Tool tool,bool actions)
    {
        if (IsRunning(tool)) return;
        if (actions && string.IsNullOrEmpty(actionKey)) throw new InvalidOperationException("Action access is disabled in the host.");
        var package=Installed(tool)??throw new InvalidOperationException("Install this service first.");
        var existing=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(tool.Exe));
        try { if(existing.Length!=0) throw new InvalidOperationException("Close the independently running application first."); }
        finally { foreach(var p in existing)p.Dispose(); }
        var dir=Path.Combine(ToolRoot(tool),"packages",package.Directory);
        var data=Path.Combine(ToolRoot(tool),"data");
        Directory.CreateDirectory(data);
        // AutoChemMaster v1 contracts without UI metadata were browser-based.
        // New desktop packages explicitly declare their native presentation.
        bool web=tool.Web;
        var contract=Path.Combine(dir,"bm-tools-contract.json");
        if(File.Exists(contract))
        {
            using var doc=JsonDocument.Parse(File.ReadAllText(contract));
            if(doc.RootElement.TryGetProperty("ui",out var ui)&&ui.ValueKind==JsonValueKind.String)
                web=ui.GetString() switch {"desktop"=>false,"web"=>true,_=>throw new InvalidDataException("Unknown package UI mode.")};
        }
        var start=new ProcessStartInfo(Path.Combine(dir,tool.Exe))
        {
            WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=web,RedirectStandardInput=web
        };
        // Never inherit host administrator, ingestion, action or other Interceptor configuration.
        foreach (var key in start.Environment.Keys.Where(k=>k.StartsWith("Interceptor__",StringComparison.OrdinalIgnoreCase)||
            k.StartsWith("Interceptor:",StringComparison.OrdinalIgnoreCase)||k.StartsWith("BM_TOOLS_",StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["BM_TOOLS_MANAGED"]="1";
        start.Environment["BM_TOOLS_ENDPOINT"]=endpoint;
        start.Environment["BM_TOOLS_READ_KEY"]=readKey;
        start.Environment["BM_TOOLS_ACTION_KEY"]=actions?actionKey!:"";
        start.Environment["BM_TOOLS_DATA_DIRECTORY"]=data;
        var process=Process.Start(start)??throw new InvalidOperationException("Failed to start application.");
        running.Add(tool.Id,(process,actions,web));
    }
    private async Task Stop(Tool tool,CancellationToken ct)
    {
        if (!IsRunning(tool)) return;
        var p=running[tool.Id].Process;
        try
        {
            if (running[tool.Id].Web) await p.StandardInput.WriteLineAsync("stop");
            else p.CloseMainWindow();
        }
        catch (InvalidOperationException) when(p.HasExited) {}
        catch(IOException) when(p.HasExited) {}
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested)
        {
            // Explicit stop applies only to the tracked process, never an unrelated instance.
            if(!p.HasExited) { p.Kill(entireProcessTree:true); await p.WaitForExitAsync(ct); }
        }
        IsRunning(tool);
    }
    public Task StartAsync(CancellationToken ct)=>Task.CompletedTask;
    public async Task StopAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            stopping=true;
            foreach(var tool in Catalog)
            {
                try { await Stop(tool,ct); }
                catch(Exception ex) when(ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException) {}
            }
        }
        finally { gate.Release(); }
    }
    public void Dispose()
    {
        foreach(var value in running.Values)value.Process.Dispose();
        http.Dispose(); gate.Dispose();
    }
}

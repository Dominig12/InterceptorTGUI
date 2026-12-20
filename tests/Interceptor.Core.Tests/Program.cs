using Interceptor.Host;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Interceptor.Core;
using Interceptor.Core.Actions;
using Interceptor.Core.Datasets;
using Interceptor.Core.Recording;
using Interceptor.Core.Modules;
using Interceptor.Modules.BlueMoon;

var store = new StateStore(new TguiProtocol(), ["Gps", "PowerMonitor"]);
SourceEvent Ev(long seq, string type, string json = "{}", string stream = "a") =>
    new("source", "session", stream, seq, type, JsonDocument.Parse(json).RootElement.Clone());
void Check(bool value, string description)
{
    if (!value) throw new Exception(description);
    Console.WriteLine("PASS " + description);
}
var start = """{"config":{"interface":"Gps","window":{"key":"gps1"},"client":{"ckey":"private"}},"static_data":{"tag":"A","nested":{"a":1}},"data":{"power":1,"nested":{"b":2},"token":"secret"},"shared":{"x":"1","y":"2"}}""";
Check(store.Apply(Ev(1,"update",start)).Outcome == "reset_required","first event requires reset");
Check(store.Apply(Ev(1,"reset",start)).Outcome == "accepted","reset accepted");
var first = store.List().Single();
Check(!first.Config.TryGetProperty("client",out _) && !first.Data.TryGetProperty("token",out _),"private fields omitted");
Check(!first.Data.GetProperty("nested").TryGetProperty("a",out _),"shallow merge");
Check(store.Apply(Ev(2,"update","""{"data":{"power":0},"shared":{"x":""}}""")).Outcome == "accepted","partial update");
var second = store.List().Single();
Check(second.Data.GetProperty("tag").GetString() == "A" && second.Data.GetProperty("power").GetInt32() == 0,"static data preserved");
Check(!second.Shared.EnumerateObject().Any(),"shared snapshot replacement");
Check(first.Data.GetProperty("power").GetInt32() == 1,"immutable historical snapshot");
Check(store.Apply(Ev(2,"update")).Outcome == "duplicate","duplicate ignored");
Check(store.Apply(Ev(4,"update")).Outcome == "reset_required" && store.List().Single().Status == "desynchronized","gap requires reset");
Check(store.Apply(Ev(5,"reset",start)).Outcome == "accepted" && store.List().Single().Generation == 2,"reset restores stream");
Check(store.Apply(Ev(6,"suspend")).Outcome == "accepted" && !store.List().Single().Data.EnumerateObject().Any(),"suspend clears state");
Check(store.Apply(Ev(7,"update")).Outcome == "reset_required","resume requires reset");
Check(store.Apply(Ev(7,"reset", """{"config":{"interface":"PowerMonitor","window":{"key":"p"}},"data":{"history":{}}}""")).Outcome == "accepted","window reuse");
Check(!store.List().Single().Data.TryGetProperty("tag",out _),"no cross-window contamination");
Check(store.Apply(Ev(1,"reset",start,"b")).Outcome == "accepted" && store.List().Length == 2,"independent streams");
Check(store.Apply(Ev(1,"reset","""{"config":{"interface":"Unknown","window":{"key":"x"}}}""","c")).Outcome == "forbidden","allowlist");
Check(store.Apply(Ev(2,"update","""{"data":[]}""","b")).Outcome == "invalid","malformed payload");
Check(BlueMoonProfile.CreateProjections().SelectMany(p => store.List().SelectMany(p.Project)).Count() == 2,"projection routing");
using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
await using var events = store.Subscribe(cancel.Token).GetAsyncEnumerator();
Check(await events.MoveNextAsync() && await events.MoveNextAsync(),"initial snapshots");
Check(store.Apply(Ev(2,"close","{}","b")).Outcome == "accepted","close accepted");
Check(await events.MoveNextAsync() && events.Current.Status == "closed","live event");
var modern = "<script>window.__recordIncomingTguiMessage__ = function (message) { return message; };</script>";
Check(CachePatch.TryPatch(modern, "window.__interceptorTguiObserve=function(){};", out var patched, out var profile)
    && profile == "bluemoon-516" && patched.Contains("window.__interceptorTguiObserve(message)"),"modern cache patch");
Check(CachePatch.TryPatch(patched,"window.__interceptorTguiObserve=function(){};",out var patchedAgain,out _)
    && patchedAgain == patched,"patch is idempotent");
Check(CachePatch.TryRemove(patched,out var restored) && restored == modern,"restore original");
Check(CachePatch.TryPatch(patched,"window.__interceptorTguiObserve=function(){return 2;};",out var replaced,out _)
    && replaced.Contains("return 2;") && !replaced.Contains("function(){};"),"replace previous exporter");
Check(CachePatch.TryPatch("<script>var message = Byond.parseJson(rawMessage);</script>","void 0;",out _,out var legacy)
    && legacy == "legacy","legacy cache patch");
Check(!CachePatch.TryPatch("<script>unknown();</script>","void 0;",out var unchanged,out _) &&
    unchanged == "<script>unknown();</script>","unknown template unchanged");
var feedStore = new StateStore(new TguiProtocol(), ["Gps"]);
feedStore.Apply(Ev(1,"reset",start));
await using var feed = feedStore.SubscribeFrames(cancel.Token).GetAsyncEnumerator();
Check(await feed.MoveNextAsync() && feed.Current.Kind == "reset" && feed.Current.Revision == 1,"feed reset baseline");
feedStore.Apply(Ev(2,"update","""{"data":{"power":0}}"""));
Check(await feed.MoveNextAsync() && feed.Current.Kind == "snapshot" && feed.Current.Revision == 1,"baseline immutable during concurrent updates");
Check(await feed.MoveNextAsync() && feed.Current.Kind == "ready" && feed.Current.Revision == 1,"feed ready boundary");
Check(await feed.MoveNextAsync() && feed.Current.Kind == "change" && feed.Current.Revision == 2,"no lost update across baseline");
Check(feedStore.Diagnostics().Subscribers == 1 && feedStore.Diagnostics().Streams == 1,"state diagnostics");
var registry = BuiltInInterfaceCatalog.Create();
Check(registry.Find("PowerMonitor") == registry.Find("NtosPowerMonitor"), "alias resolves to same definition");
Check(registry.Find("Unknown") is null, "unknown interface has no definition");
Check(registry.Definitions.Count == BlueMoonProfile.CreateProjections(registry).Count(), "projections derived from catalog");
var catalog = registry.Describe(["Gps"], new Dictionary<string, string[]> { ["Gps"] = ["tag"] });
var gpsSchema = catalog.Single(x => x.InterfaceName == "Gps");
Check(gpsSchema.Enabled && gpsSchema.Fields.SequenceEqual(["tag"]), "catalog reflects explicit field policy");
Check(catalog.Where(x => x.InterfaceName != "Gps").All(x => !x.Enabled), "unselected interfaces disabled");
try
{
    _ = new InterfaceRegistry(registry.Definitions.Concat(registry.Definitions.Take(1)));
    throw new Exception("Duplicate alias accepted");
}
catch (ArgumentException) { }
var healthClock = new CaptureTestClock();
var captureHealth = new CaptureDiagnostics(healthClock);
captureHealth.SetMode("no_interfaces");
Check(captureHealth.Read().DiscoveryStatus == "no_interfaces","capture disabled by empty configuration");
captureHealth.SetMode("scanning");
Check(captureHealth.Read().DiscoveryStatus == "awaiting_scan","initial scan pending");
captureHealth.RecordScan(new(0,0,0,0,0,0,0,0,0.2));
Check(captureHealth.Read().DiscoveryStatus == "waiting_for_client","no client");
captureHealth.RecordScan(new(1,1,1,0,1,0,0,0,0.4));
Check(captureHealth.Read().DiscoveryStatus == "unsupported_templates","unsupported file");
captureHealth.RecordScan(new(1,1,1,1,0,0,0,1,0.4));
Check(captureHealth.Read().DiscoveryStatus == "compatible_windows" &&
    captureHealth.Read().TrafficStatus == "awaiting_post","file compatibility independent from traffic");
captureHealth.RecordHttp(false,true,204);
Check(captureHealth.Read().TrafficStatus == "preflight_only","preflight is not receipt");
captureHealth.RecordHttp(true,false,401);
Check(captureHealth.Read().TrafficStatus == "rejected","HTTP rejection");
captureHealth.RecordHttp(true,false,200);
var health = captureHealth.Read();
Check(health.TrafficStatus == "receiving" && health.Posts == 2 && health.Accepted == 1 &&
    health.Rejected == 1 && health.Preflights == 1 && health.ModifiedFiles == 1,"capture counters");
healthClock.Advance(TimeSpan.FromSeconds(61));
Check(captureHealth.Read().TrafficStatus == "stale" && captureHealth.Read().DiscoveryStatus == "scan_stale","independent freshness");
var settingsDirectory = Path.Combine(Path.GetTempPath(), "interceptor-settings-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(settingsDirectory);
try
{
    var settingsPath = Path.Combine(settingsDirectory, "settings.json");
    File.WriteAllText(settingsPath, """{"port":5000,"cacheEnabled":true,"authorizedInterfaces":["Gps"],"enabledInterfaces":["Gps"]}""");
    var settingsStore = new ManagedSettingsStore(settingsPath, BuiltInInterfaceCatalog.Create());
    var firstSettings = settingsStore.Read();
    Check(settingsStore.Update(new(firstSettings.Revision,5001,true,["PowerMonitor"])).Outcome == "invalid",
        "admin cannot expand local authorization scope");
    Check(settingsStore.Update(new(firstSettings.Revision,80,true,["Gps"])).Outcome == "invalid","invalid port rejected");
    var saved = settingsStore.Update(new(firstSettings.Revision,5001,false,[]));
    Check(saved.Outcome == "saved" && settingsStore.Read().Settings.Port == 5001,"settings persisted");
    Check(settingsStore.Read().Settings.AuthorizedInterfaces.SequenceEqual(["Gps"]),"authorization preserved");
    Check(settingsStore.Update(new(firstSettings.Revision,5002,true,["Gps"])).Outcome == "conflict","stale update rejected");
    Check(!ManagedSettingsStore.Same(firstSettings.Settings,settingsStore.Read().Settings),"restart required");
    var pending = settingsStore.Read();
    Check(settingsStore.Update(new(pending.Revision,5001,true,["PowerMonitor"],["Gps"])).Outcome == "invalid",
        "confirmation must match the newly selected interfaces");
    Check(settingsStore.Update(new(pending.Revision,5001,true,["UnknownInterface"],["UnknownInterface"])).Outcome == "invalid",
        "unknown interface cannot be authorized");
    Check(settingsStore.Update(new(pending.Revision,5001,true,["PowerMonitor"],["PowerMonitor","PowerMonitor"])).Outcome == "invalid",
        "duplicate confirmation rejected");
    Check(settingsStore.Update(new(pending.Revision,5001,true,["PowerMonitor"],["PowerMonitor"])).Outcome == "saved",
        "explicit authorization of a known newly selected interface");
    var authorized = settingsStore.Read();
    Check(authorized.Settings.AuthorizedInterfaces.ToHashSet().SetEquals(["Gps","PowerMonitor"]) &&
        authorized.Settings.EnabledInterfaces.SequenceEqual(["PowerMonitor"]),"new scope saved without revoking old authorization");
    Check(settingsStore.Update(new(authorized.Revision,5001,true,[])).Outcome=="saved" &&
        settingsStore.Read().Settings.AuthorizedInterfaces.Contains("PowerMonitor"),"disable retains authorization");
}
finally { Directory.Delete(settingsDirectory,true); }
var normalizedStore = new StateStore(new TguiProtocol(), ["Gps","NtosAtmos","PowerMonitor"]);
var datasets = new DatasetService(normalizedStore,BuiltInInterfaceCatalog.Create(),BlueMoonDatasets.Create());
Check(datasets.List().Length == 13,"thirteen normalized dataset definitions");
var gpsPayload = """{"config":{"interface":"Gps","window":{"key":"g"}},"data":{"tag":"A","currentCoords":"1, 2, 3","power":1,"signals":[]}}""";
normalizedStore.Apply(Ev(1,"reset",gpsPayload));
var gps = datasets.Read("navigation","gps").Single();
Check(gps.Value.GetProperty("position").GetProperty("z").GetInt32()==3 &&
    gps.Value.GetProperty("powered").GetBoolean() &&
    gps.Value.GetProperty("area").ValueKind==JsonValueKind.Null,"GPS typed data and unknown values");
var normalizers=BlueMoonDatasets.Create().ToArray();
var power=normalizers.Single(x=>x.Name=="power").Normalize(JsonDocument.Parse("""{"history":{"supply":[1000,2000],"demand":[]},"areas":[{"load":"2.5 kW"}]}""").RootElement);
Check(power.GetProperty("supplyWatts").GetDouble()==2000 &&
    power.GetProperty("demandWatts").ValueKind==JsonValueKind.Null &&
    power.GetProperty("areas")[0].GetProperty("loadWatts").GetDouble()==2500,"power unit conversion");
var atmosphere=normalizers.Single(x=>x.Name=="scan").Normalize(JsonDocument.Parse("""{"AirTemp":"bad","AirPressure":0,"AirData":[]}""").RootElement);
Check(atmosphere.GetProperty("temperatureCelsius").ValueKind==JsonValueKind.Null &&
    atmosphere.GetProperty("pressureKpa").GetDouble()==0,"malformed values differ from zero");
using var datasetCancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
await using var datasetFeed = datasets.Subscribe("navigation","gps",datasetCancel.Token).GetAsyncEnumerator();
Check(await datasetFeed.MoveNextAsync() && datasetFeed.Current.Kind=="reset","dataset reset");
Check(await datasetFeed.MoveNextAsync() && datasetFeed.Current.Kind=="snapshot","dataset snapshot");
Check(await datasetFeed.MoveNextAsync() && datasetFeed.Current.Kind=="ready","dataset ready");
normalizedStore.Apply(Ev(2,"reset","""{"config":{"interface":"PowerMonitor","window":{"key":"p"}},"data":{"history":{}}}"""));
Check(await datasetFeed.MoveNextAsync() && datasetFeed.Current.Kind=="remove","dataset removal on window reuse");
Check(datasets.Read("navigation","gps").Length==0,"no stale normalized dataset");
var recordingRegistry=BuiltInInterfaceCatalog.Create();
var recordingBuilder=new RecordingBuilder(recordingRegistry,["Gps"]);
var recordingStore=new StateStore(new TguiProtocol(),["Gps","PowerMonitor"]);
var recordingPayload="""{"config":{"interface":"Gps","window":{"key":"original-key"}},"data":{"tag":"A","currentCoords":"1, 2, 1","token":"secret","other":"not authorized"}}""";
Check(recordingStore.Apply(Ev(1,"reset",recordingPayload)).Outcome=="accepted","recording source reset");
recordingBuilder.Observe(recordingStore.List().Single(),0);
recordingStore.Apply(Ev(2,"heartbeat"));
recordingBuilder.Observe(recordingStore.List().Single(),10);
recordingStore.Apply(Ev(3,"update","""{"data":{"currentCoords":"2, 2, 1"}}"""));
recordingBuilder.Observe(recordingStore.List().Single(),20);
recordingStore.Apply(Ev(4,"reset","""{"config":{"interface":"PowerMonitor","window":{"key":"power"}},"data":{"history":{}}}"""));
recordingBuilder.Observe(recordingStore.List().Single(),30);
recordingStore.Apply(Ev(5,"reset",recordingPayload));
recordingBuilder.Observe(recordingStore.List().Single(),40);
var recording=recordingBuilder.Complete(50);
Check(recording.Events.Select(e=>e.EventType).SequenceEqual(["reset","update","close","reset"]),"recording omits heartbeat and preserves lifecycle");
Check(recording.Events.All(e=>e.StreamId=="w1")&&
    !recording.Events[0].Data.TryGetProperty("other",out _)&&
    !recording.Events[0].Data.TryGetProperty("token",out _),"recording strips metadata and non-schema fields");
var replayState=new StateStore(new TguiProtocol(),recording.Interfaces);
foreach(var scheduled in RecordingFormat.Schedule(recording,"test-replay"))
    Check(replayState.Apply(scheduled.Event).Outcome=="accepted","replay event accepted");
Check(replayState.List().Single().Identity.SourceId==RecordingFormat.ReplaySource&&
    replayState.List().Single().Generation==2,"replay isolated identity and generation");
var replayDirectory=Path.Combine(Path.GetTempPath(),"interceptor-recording-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(replayDirectory);
try
{
    var file=Path.Combine(replayDirectory,"recording.json");
    RecordingFormat.SaveNew(file,recording,recordingRegistry);
    Check(RecordingFormat.Load(file,recordingRegistry).Events.Length==4,"recording round trip");
    try{RecordingFormat.SaveNew(file,recording,recordingRegistry);throw new Exception("Overwrote recording");}
    catch(IOException){}
    try
    {
        RecordingFormat.Validate(recording with {Events=[recording.Events[1]]},recordingRegistry);
        throw new Exception("Accepted update without reset");
    }
    catch(InvalidDataException){}
    var invalid=recording.Events[0] with {Data=JsonDocument.Parse("""{"token":"private"}""").RootElement.Clone()};
    try
    {
        RecordingFormat.Validate(recording with {Events=[invalid]},recordingRegistry);
        throw new Exception("Accepted non-schema field");
    }
    catch(InvalidDataException){}
}
finally{Directory.Delete(replayDirectory,true);}
var moduleCatalog=BlueMoonModules.Create();
Check(moduleCatalog.Modules.Count==7&&moduleCatalog.Registrations.Count==13,"module composition");
Check(moduleCatalog.Registry.Definitions.Count==13&&moduleCatalog.Normalizers().Count()==13,"single declaration supplies registry and normalizers");
Check(moduleCatalog.Registrations.All(r=>r.Definition.SchemaVersion==r.Normalizer.SchemaVersion),"module schema versions consistent");
var chemNormalizer=moduleCatalog.Normalizers().Single(n=>n.Module=="chemistry"&&n.Name=="dispenser");
var dispenser=JsonDocument.Parse("""
    {"isBeakerLoaded":1,"recordingRecipe":0,"isEmagged":1,"beakerTransferAmounts":[],"amount":10,"canStore":1,
     "phAcidName":"Acid","phAcidPH":1.5,"phBaseName":"Base","phBasePH":12.3,"maxVol":100,"storedVol":99,
     "chemicals":[{"id":"water","title":"Water","pH":7,"reagentColor":"#112233"}],
     "beakerContents":[{"id":"/datum/reagent/water","name":"Water","volume":0.75,"pH":7,"reagentColor":"#123456"}]}
    """).RootElement;
var reading=chemNormalizer.Normalize(dispenser);
Check(!reading.GetProperty("recording").GetBoolean()&&reading.GetProperty("isEmagged").GetBoolean()&&
    reading.GetProperty("phAcidName").GetString()=="Acid"&&reading.GetProperty("phBasePH").GetDouble()==12.3&&
    reading.GetProperty("chemicals")[0].GetProperty("reagentColor").GetString()=="#112233"&&
    reading.GetProperty("beaker")[0].GetProperty("reagentColor").GetString()=="#123456",
    "BlueMoon dispenser panel state and chemical colours");
Check(reading.GetProperty("transferAmounts").GetArrayLength()==10&&
    ChemDispenserControls.TransferAmounts(JsonSerializer.SerializeToElement(new{beakerTransferAmounts=new{a=2,b=2,c=6}}))!.SequenceEqual([2,6])&&
    ChemDispenserControls.TransferAmounts(JsonSerializer.SerializeToElement(new{isBeakerLoaded=1})) is null,
    "BlueMoon empty preset fallback, object amounts and absent data");
var dispenserSnapshot=first with {InterfaceName="ChemDispenser",Config=JsonSerializer.SerializeToElement(new{status=2}),Data=dispenser};
var amountChem=ActionCatalog.Find("ChemDispenser","amount")!;
Check(ActionCatalog.Available(dispenserSnapshot,amountChem,JsonSerializer.SerializeToElement(new{target=60}))&&
    !ActionCatalog.Available(dispenserSnapshot,amountChem,JsonSerializer.SerializeToElement(new{target=55}))&&
    ChemDispenserControls.Recording(JsonSerializer.SerializeToElement(new{recordingRecipe=Array.Empty<int>()}))&&
    ChemDispenserControls.Recording(JsonSerializer.SerializeToElement(new{})),
    "chemistry accepts rendered presets and blocks ambiguous recording state");
var chemAction=ActionCatalog.Find("ChemDispenser","dispense")!;
Check(ActionCatalog.ValidParameters(chemAction,JsonSerializer.SerializeToElement(new{reagent="water"}))&&
    !ActionCatalog.ValidParameters(chemAction,JsonSerializer.SerializeToElement(new{reagent="/datum/reagent/water"})),
    "chemical dispense uses ckey");
var storeChem=ActionCatalog.Find("ChemDispenser","store")!;
Check(ActionCatalog.Available(dispenserSnapshot,storeChem,JsonSerializer.SerializeToElement(new{id="/datum/reagent/water"})),
    "storage has room for a fractional remainder smaller than the selected dose");
Check(ActionCatalog.ValidParameters(storeChem,JsonSerializer.SerializeToElement(new{id="/datum/reagent/water"}))&&
    !ActionCatalog.ValidParameters(storeChem,JsonSerializer.SerializeToElement(new{id="water"})),
    "chemical storage uses DM typepath");
var tetrisNormalizer=moduleCatalog.Normalizers().Single(n=>n.Module=="games"&&n.Name=="tetris");
var tetrisSample=JsonSerializer.SerializeToElement(new { personal_best=900,display=new {board=Enumerable.Repeat("..........",20).ToArray(),nextPiece="T",score=20,level=1,lines=0,paused=false,gameOver=false} });
var tetrisValue=tetrisNormalizer.Normalize(tetrisSample);
Check(tetrisValue.GetProperty("display").GetProperty("board").GetArrayLength()==20&&tetrisValue.GetProperty("display").GetProperty("nextPiece").GetString()=="T","Tetris visible board");
var problemNormalizer=moduleCatalog.Normalizers().Single(n=>n.Module=="games"&&n.Name=="problem-computer");
var problemValue=problemNormalizer.Normalize(JsonDocument.Parse("""{"screen":"game","currentGame":"signal","difficulty":"Easy","gameData":{"sequence":[1,2,3],"hint":"example","answer":4}}""").RootElement);
Check(problemValue.GetProperty("task").GetProperty("sequence").GetArrayLength()==3&&!problemValue.GetProperty("task").TryGetProperty("answer",out _),"Problem Computer visible task");
var problemMenu=problemNormalizer.Normalize(JsonDocument.Parse("""{"screen":"menu","currentGame":"math","gameData":{"question":"stale"}}""").RootElement);
Check(problemMenu.GetProperty("task").ValueKind==JsonValueKind.Null,"Problem Computer hides stale task");
var gameAction=ActionCatalog.Find("ProblemComputer","select_game")!;
Check(ActionCatalog.ValidParameters(gameAction,JsonSerializer.SerializeToElement(new{game="math",difficulty="Easy"}))&&
    !ActionCatalog.ValidParameters(gameAction,JsonSerializer.SerializeToElement(new{game="admin",difficulty="Easy"})),"Problem menu action allowlist");
var moveAction=ActionCatalog.Find("NtosTetris","move")!;
Check(ActionCatalog.ValidParameters(moveAction,JsonSerializer.SerializeToElement(new{key="left"}))&&
    !ActionCatalog.ValidParameters(moveAction,JsonSerializer.SerializeToElement(new{key="submitScore"})),"Tetris keyboard allowlist");
var generatedDoc=DatasetOpenApi.Create(moduleCatalog);
var schemas=generatedDoc["components"]!["schemas"]!.AsObject();
Check(schemas.ContainsKey("GpsReading")&&schemas.ContainsKey("GpsReadingRecord")&&
    schemas["GpsReading"]!["properties"]!["position"] is not null,"generated DTO schema");
Check(schemas["GpsReadingRecord"]!["properties"]!["module"]!["const"]!.GetValue<string>()=="navigation","schema discriminator");
var custom=new ModuleCatalog([new ExampleModule()]);
var customDoc=DatasetOpenApi.Create(custom);
Check(custom.Registry.Find("ExampleDisplay") is not null&&
    customDoc["components"]!["schemas"]!["ExampleReadingRecord"]!["properties"]!["schemaVersion"]!["const"]!.GetValue<int>()==2,
    "new module registered with versioned generated schema");
try{_=new ModuleCatalog([new ExampleModule(),new ExampleModule()]);throw new Exception("Duplicate module accepted");}
catch(ArgumentException){}
try
{
    _=new DatasetService(new StateStore(new TguiProtocol(),["ExampleDisplay"]),custom.Registry,
        [new DatasetNormalizer<ExampleReading>("example","reading",d=>new ExampleReading(null),1)]);
    throw new Exception("Mismatched normalizer schema accepted");
}
catch(ArgumentException){}
var duplicateAliases=DatasetRegistration.Create<ExampleReading>(
    new("example","reading",2,["ExampleDisplay","ExampleDisplay"],["label","label"],"Synthetic"),
    d=>new ExampleReading(null));
Check(duplicateAliases.Definition.Interfaces.Count==1&&duplicateAliases.Definition.Fields.Count==1,
    "registration canonicalizes aliases and fields");
var heartbeatStore=new StateStore(new TguiProtocol(),["Gps"]);
heartbeatStore.Apply(Ev(1,"reset",gpsPayload));
var beforeHeartbeat=heartbeatStore.List().Single();
heartbeatStore.Apply(Ev(2,"heartbeat"));
var afterHeartbeat=heartbeatStore.List().Single();
Check(afterHeartbeat.Sequence==2&&afterHeartbeat.Revision==beforeHeartbeat.Revision+1&&
    afterHeartbeat.Data.Equals(beforeHeartbeat.Data)&&afterHeartbeat.DataUpdatedAt==beforeHeartbeat.DataUpdatedAt,
    "heartbeat preserves immutable data and freshness");
var countedCalls=0;
var cachedNormalizer=new DatasetNormalizer<GpsReading>("navigation","gps",d=>
{
    Interlocked.Increment(ref countedCalls);
    return new GpsReading(null,null,null,null,null,null,null);
});
var cachedService=new DatasetService(heartbeatStore,BuiltInInterfaceCatalog.Create(),[cachedNormalizer]);
Parallel.For(0,32,_=>cachedService.Read("navigation","gps"));
Check(countedCalls==1,"concurrent reads normalize once per snapshot");
heartbeatStore.Apply(Ev(3,"update","""{"data":{"tag":"B"}}"""));
_ = cachedService.Read("navigation","gps");
Check(countedCalls==2,"new revision gets new projection");
var researchDefinition=registry.Find("Techweb")!;
Check(researchDefinition==registry.Find("NtosTechweb")&&researchDefinition.Module=="research"&&
    !researchDefinition.Fields.Contains("static_data"),"research aliases and no global catalog");
var techNormalizer=normalizers.Single(n=>n.Module=="research"&&n.Name=="techweb");
var techData=JsonDocument.Parse("""{"locked":0,"researchable":1,"sec_protocols":1,"web_org":"Synthetic","points":{"General Research":1000,"Nanite Research":0},"points_last_tick":{"General Research":50},"nodes":[{"id":"demo","tier":1,"can_unlock":1,"costs":{"General Research":500}},{"id":"known","tier":0,"can_unlock":0,"costs":[]},{}]}""").RootElement;
var tech=techNormalizer.Normalize(techData).Deserialize<ResearchTechweb>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
Check(tech.Nodes?.Length==2&&tech.Nodes[0].Tier==1&&tech.Nodes[0].CanAffordCost==true&&
    tech.Nodes[0].Costs?[0].Points==500&&tech.Nodes[1].Costs?.Length==0,"research node contracts");
Check(tech.Points?.Length==2&&tech.Points.Single(p=>p.Type=="General Research").PointsPerSecond==50&&
    tech.Points.Single(p=>p.Type=="Nanite Research").Points==0&&
    tech.Points.Single(p=>p.Type=="Nanite Research").PointsPerSecond is null,"research balances");
var lockedTech=techNormalizer.Normalize(JsonDocument.Parse("""{"locked":1,"points":{"General Research":999},"nodes":[{"id":"demo"}]}""").RootElement);
Check(lockedTech.GetProperty("points").ValueKind==JsonValueKind.Null&&lockedTech.GetProperty("nodes").ValueKind==JsonValueKind.Null,"locked techweb projection withheld");
var missingTech=techNormalizer.Normalize(JsonDocument.Parse("""{"points":{"General Research":999}}""").RootElement);
Check(missingTech.GetProperty("points").ValueKind==JsonValueKind.Null,"unknown lock state withheld");
var emptyTech=techNormalizer.Normalize(JsonDocument.Parse("""{"locked":false,"points":[],"nodes":[]}""").RootElement);
Check(emptyTech.GetProperty("points").GetArrayLength()==0&&emptyTech.GetProperty("nodes").GetArrayLength()==0,"empty research lists");
var researchServers=normalizers.Single(n=>n.Module=="research"&&n.Name=="servers").Normalize(
    JsonDocument.Parse("""{"total_servers":1,"online_servers":1,"total_income":12.5,"servers":[{"id":"A","connected":1,"temperature":20,"temp_high":40,"temp_critical":60,"income":12.5,"status":"online"}]}""").RootElement);
Check(researchServers.GetProperty("servers")[0].GetProperty("temperatureCelsius").GetDouble()==20&&
    researchServers.GetProperty("totalIncomePointsPerTick").GetDouble()==12.5,"research server units");
var experimentorData=normalizers.Single(n=>n.Module=="research"&&n.Name=="experimentor").Normalize(
    JsonDocument.Parse("""{"linked_console":1,"loaded_item":"Demo","loaded_item_ref":"ref","boost_data":[{"name":"Demo","points":null,"status":"available"}]}""").RootElement);
Check(!experimentorData.TryGetProperty("loadedItemRef",out _)&&
    experimentorData.GetProperty("boosts")[0].GetProperty("points").ValueKind==JsonValueKind.Null,"experimentor no action references");
var sequenceDef=ActionCatalog.Find("ArcadeTetris","move_sequence")!;
var emptyTetris=new string('.',200);
Check(sequenceDef is not null,"tetris sequence registered");
Check(ActionCatalog.ValidParameters(sequenceDef,JsonSerializer.SerializeToElement(new{@fixed=emptyTetris,active=new[]{13,14,15,16},kind="I",keys="LD",landing=new[]{192,193,194,195}})),"bounded native sequence accepted");
Check(!ActionCatalog.ValidParameters(sequenceDef,JsonSerializer.SerializeToElement(new{@fixed=emptyTetris,active=new[]{"13","14","15","16"},kind="I",keys="LD",landing=new[]{192,193,194,195}})),"invalid cells rejected");
Check(!ActionCatalog.ValidParameters(sequenceDef,JsonSerializer.SerializeToElement(new{@fixed=emptyTetris,active=new[]{13,13,15,16},kind="I",keys="LD",landing=new[]{192,193,194,195}})),"duplicate cells rejected");
Check(!ActionCatalog.ValidParameters(sequenceDef,JsonSerializer.SerializeToElement(new{@fixed=emptyTetris,active=new[]{13,14,15,16},kind="I",keys="DL",landing=new[]{192,193,194,195}})),"drop must be final");
Check(!ActionCatalog.ValidParameters(sequenceDef,JsonSerializer.SerializeToElement(new{@fixed=emptyTetris,active=new[]{13,14,15,16},kind="I",keys="LD",landing=new[]{192,193,194,195},score=100})),"no score field");
var actionState=new StateStore(new TguiProtocol(),["Telesci"]);
var actionIdentity=new StreamIdentity("capture-test","instance-session","telepad");
var actionPayload=JsonSerializer.SerializeToElement(new{
    config=new{@interface="Telesci",status=2,window=new{key="telepad-1"}},
    data=new{telepad=1,inserted_gps=1,rotation=12,angle=45,z_coord=5,crystals=4,
        power_possible=new[]{new[]{5,2},new[]{10,1},new[]{100,0}},temp_msg=new[]{"Ready"}}
});
Check(actionState.Apply(new(actionIdentity.SourceId,actionIdentity.SessionId,actionIdentity.StreamId,1,"reset",actionPayload)).Outcome=="accepted","telepad state accepted");
var actions=new ActionBroker(actionState,true,"capture-test","instance-",["Telesci"]);
var actionPoll=new ActionPoll(actionIdentity.SessionId,actionIdentity.StreamId,1,"Telesci","telepad-1");
var actionRequest=new ActionRequest(Guid.NewGuid(),actionIdentity,1,"setRotation",JsonSerializer.SerializeToElement(new{@ref=90}));
Check(actions.Submit(actionRequest).State=="rejected","no listener prevents write");
Check(actions.Poll(actionPoll) is null&&actions.Targets().Single().Identity==actionIdentity,"live listener discovery");
Check(actions.Submit(actionRequest with{Action="unlisted"}).State=="rejected","unknown command rejected");
Check(actions.Submit(actionRequest with{Parameters=JsonSerializer.SerializeToElement(new{@ref=901})}).State=="rejected","bearing range enforced");
Check(actions.Submit(actionRequest with{Action="set_power",Parameters=JsonSerializer.SerializeToElement(new{power=100})}).State=="rejected","unavailable power rejected");
Check(actions.Submit(actionRequest with{Generation=2}).State=="rejected","generation mismatch rejected");
Check(actions.Submit(actionRequest).State=="queued"&&actions.Submit(actionRequest).State=="queued","stable command ID deduplicates");
var actionDelivery=actions.Poll(actionPoll);
Check(actionDelivery?.Id==actionRequest.Id&&actions.Poll(actionPoll) is null,"one delivery, no redelivery");
Check(!actions.Report(new("other",actionIdentity.StreamId,actionRequest.Id,"dispatched")),"receipt scoped to listener");
Check(actions.Report(new(actionIdentity.SessionId,actionIdentity.StreamId,actionRequest.Id,"dispatched"))&&
    actions.Get(actionRequest.Id)?.State=="dispatched","delivery report is not game acceptance");
Check(actions.Submit(actionRequest).State=="dispatched","duplicate ID returns previous result");
var pendingAction=actionRequest with{Id=Guid.NewGuid()};
Check(actions.Submit(pendingAction).State=="queued","second command after completion");
actionState.Apply(new(actionIdentity.SourceId,actionIdentity.SessionId,actionIdentity.StreamId,2,"close",JsonSerializer.SerializeToElement(new{})));
Check(actions.Get(pendingAction.Id)?.State=="expired"&&actions.Poll(actionPoll) is null,"close invalidates queued command");
var tel=normalizers.Single(n=>n.Module=="research"&&n.Name=="telescience").Normalize(actionPayload.GetProperty("data"));
Check(tel.GetProperty("bearingDegrees").GetDouble()==12&&tel.GetProperty("powerOptions").GetArrayLength()==3,"Telescience normalized values");
var timeoutClock=new CaptureTestClock();
var timeoutState=new StateStore(new TguiProtocol(),["Telesci"],clock:timeoutClock);
timeoutState.Apply(new(actionIdentity.SourceId,actionIdentity.SessionId,actionIdentity.StreamId,1,"reset",actionPayload));
var timeoutActions=new ActionBroker(timeoutState,true,"capture-test","instance-",["Telesci"],timeoutClock);
timeoutActions.Poll(actionPoll);
var timeoutCommand=actionRequest with{Id=Guid.NewGuid()};
Check(timeoutActions.Submit(timeoutCommand).State=="queued"&&timeoutActions.Poll(actionPoll)?.Id==timeoutCommand.Id,
    "delivery pending report");
timeoutClock.Advance(TimeSpan.FromSeconds(11));
Check(timeoutActions.Get(timeoutCommand.Id)?.State=="unknown"&&timeoutActions.Poll(actionPoll) is null,
    "ambiguous delivery never retried");

// Multiple ProblemComputer streams may reuse a TGUI window slot. The broker
// must advertise each listener independently and route by full identity/epoch.
var multiState=new StateStore(new TguiProtocol(),["ProblemComputer"]);
var pcA=new StreamIdentity("capture-test","instance-pc-a","shared-stream");
var pcB=new StreamIdentity("capture-test","instance-pc-b","shared-stream");
var pcPayload=JsonSerializer.SerializeToElement(new{
    config=new{@interface="ProblemComputer",status=2,window=new{key="shared-slot"}},
    data=new{screen="game",currentGame="wires"}
});
foreach(var pc in new[]{pcB,pcA})
    Check(multiState.Apply(new(pc.SourceId,pc.SessionId,pc.StreamId,1,"reset",pcPayload)).Outcome=="accepted","problem window captured");
var multiBroker=new ActionBroker(multiState,true,"capture-test","instance-",["ProblemComputer"]);
var pcPollA=new ActionPoll(pcA.SessionId,pcA.StreamId,1,"ProblemComputer","shared-slot");
var pcPollB=pcPollA with{SessionId=pcB.SessionId};
multiBroker.Poll(pcPollB);
multiBroker.Poll(pcPollA);
Check(multiBroker.Targets().Select(t=>t.Identity).SequenceEqual(new[]{pcA,pcB}),"both same-slot windows discovered in stable order");
var pcCommand=new ActionRequest(Guid.NewGuid(),pcB,1,"reset_connections",JsonSerializer.SerializeToElement(new{}));
Check(multiBroker.Submit(pcCommand).State=="queued","selected problem command queued");
Check(multiBroker.Poll(pcPollA) is null,"neighbor window cannot consume selected action");
Check(multiBroker.Poll(pcPollB)?.Id==pcCommand.Id,"selected window receives its action");
Check(multiBroker.Report(new(pcB.SessionId,pcB.StreamId,pcCommand.Id,"dispatched")),"selected window reports action");
multiState.Apply(new(pcB.SourceId,pcB.SessionId,pcB.StreamId,2,"reset",pcPayload));
Check(multiBroker.Targets().Single().Identity==pcA,"old generation listener not advertised");
Check(multiBroker.Submit(pcCommand with{Id=Guid.NewGuid()}).State=="rejected","old generation cannot receive new action");
multiBroker.Poll(pcPollB with{Sequence=2});
Check(multiBroker.Targets().Single(t=>t.Identity==pcB).Generation==2,"reopened window has new generation");
multiState.Apply(new(pcA.SourceId,pcA.SessionId,pcA.StreamId,2,"close",JsonSerializer.SerializeToElement(new{})));
Check(multiBroker.Targets().Single().Identity==pcB,"closing an unrelated window preserves selected target");

// Release discovery must work even when api.github.com is rate-limited.
const string gpsRepo="GpsTrackerUltimateV1";
const string gpsZip="GpsTrackerUltimateV1-win-x64.zip";
const string latestTag="v1.0.22";
var releaseFixture=JsonSerializer.SerializeToElement(new[]{
    new { tag_name="v1.0.23", draft=false, prerelease=true, assets=new[]{new {name=gpsZip},new{name=gpsZip+".sha256"}} },
    new { tag_name="v9.0.0", draft=true, prerelease=false, assets=new[]{new {name=gpsZip},new{name=gpsZip+".sha256"}} },
    new { tag_name="v2.0.0", draft=false, prerelease=false, assets=new[]{new {name="unrelated.zip"},new{name="unrelated.zip.sha256"}} },
    new { tag_name="v1.0.24", draft=false, prerelease=false, assets=new[]{new {name=gpsZip}} },
    new { tag_name=latestTag, draft=false, prerelease=false, assets=new[]{new {name=gpsZip},new{name=gpsZip+".sha256"}} }
});
var selectedGpsRelease=ToolReleaseResolver.Select(gpsRepo,false,releaseFixture);
Check(selectedGpsRelease?.Tag==latestTag&&selectedGpsRelease.Sidecar,"GPS stable release selected, draft/preview/wrong asset/no checksum skipped");
Check(ToolReleaseResolver.Select(gpsRepo,true,releaseFixture)?.Tag=="v1.0.23","preview channel still supported");
var apiCalls=0;
using var workingApi=new HttpClient(new ReleaseFixtureHandler(req=>{
    apiCalls++;
    Check(req.RequestUri!.Host=="api.github.com"&&req.RequestUri.AbsolutePath=="/repos/Dominig12/GpsTrackerUltimateV1/releases","fixed release repository");
    return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(releaseFixture.GetRawText())};
}));
using var forbiddenFallback=new HttpClient(new ReleaseFixtureHandler(_=>throw new Exception("Fallback must not run on API success")));
Check((await new ToolReleaseResolver(workingApi,forbiddenFallback).FindAsync(gpsRepo,false,CancellationToken.None)).Tag==latestTag&&apiCalls==1,
    "working API resolves GPS without fallback");

using var limitedApi=new HttpClient(new ReleaseFixtureHandler(_=>new(HttpStatusCode.TooManyRequests)));
var fallbackPaths=new List<string>();
const string gpsTagPath="/Dominig12/GpsTrackerUltimateV1/releases/tag/v1.0.22";
const string gpsAssetPath="/Dominig12/GpsTrackerUltimateV1/releases/download/v1.0.22/GpsTrackerUltimateV1-win-x64.zip";
bool missingChecksum=false;
using var fallback=new HttpClient(new ReleaseFixtureHandler(req=>{
    var path=req.RequestUri!.AbsolutePath;
    fallbackPaths.Add(path);
    if(path.EndsWith("/releases/latest",StringComparison.Ordinal))
        return ReleaseFixtureHandler.Redirect(gpsTagPath);
    if(path==gpsAssetPath||path==gpsAssetPath+".sha256")
        return missingChecksum&&path.EndsWith(".sha256",StringComparison.Ordinal)
            ?new(HttpStatusCode.NotFound)
            :ReleaseFixtureHandler.Redirect("https://release-assets.githubusercontent.com/fixture");
    throw new Exception("Unexpected fallback path");
}));
var resolver=new ToolReleaseResolver(limitedApi,fallback);
var fallbackRelease=await resolver.FindAsync(gpsRepo,false,CancellationToken.None);
Check(fallbackRelease.Tag==latestTag&&fallbackRelease.Sidecar&&fallbackRelease.Digest is null&&
    fallbackPaths.SequenceEqual(new[]{"/Dominig12/GpsTrackerUltimateV1/releases/latest",gpsAssetPath,gpsAssetPath+".sha256"}),
    "rate-limited API falls back to stable tag with both verified asset names");
missingChecksum=true;
try { await resolver.FindAsync(gpsRepo,false,CancellationToken.None); throw new Exception("missing checksum accepted"); }
catch(InvalidOperationException ex) { Check(ex.Message.Contains("HTTP 429")&&ex.Message.Contains("SHA-256"),"missing checksum preserves useful failure reason"); }
using var externalRedirect=new HttpClient(new ReleaseFixtureHandler(_=>ReleaseFixtureHandler.Redirect("https://example.com"+gpsTagPath)));
try { await new ToolReleaseResolver(limitedApi,externalRedirect).FindAsync(gpsRepo,false,CancellationToken.None); throw new Exception("external redirect accepted"); }
catch(InvalidOperationException) {}
using var wrongRepoRedirect=new HttpClient(new ReleaseFixtureHandler(_=>ReleaseFixtureHandler.Redirect("/Dominig12/Other/releases/tag/v1.0.22")));
try { await new ToolReleaseResolver(limitedApi,wrongRepoRedirect).FindAsync(gpsRepo,false,CancellationToken.None); throw new Exception("wrong repository accepted"); }
catch(InvalidOperationException) {}
Console.WriteLine("Tool release discovery checks passed.");
Console.WriteLine("All contract checks passed.");

sealed class CaptureTestClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan duration) => now += duration;
}

sealed record ExampleReading(string? Label);
sealed class ExampleModule : IInterceptorModule
{
    public string Id=>"example";
    public string Description=>"Synthetic module";
    public IReadOnlyList<DatasetRegistration> Datasets {get;}=[
        DatasetRegistration.Create<ExampleReading>(new("example","reading",2,["ExampleDisplay"],["label"],"Synthetic"),
            d=>new ExampleReading(DatasetJson.Text(d,"label")))
    ];
}



sealed class ReleaseFixtureHandler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(respond(request));
    }
    public static HttpResponseMessage Redirect(string target)
    {
        var response=new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location=new Uri(target,UriKind.RelativeOrAbsolute);
        return response;
    }
}

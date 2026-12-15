using System.Text.Json;

namespace Interceptor.Core.Actions;

/// <summary>One explicitly supported UI operation. Never a URL, script or arbitrary game message.</summary>
public sealed record ActionDefinition(string InterfaceName,string Name,string? Parameter=null,
    int? Minimum=null,int? Maximum=null,int[]? Choices=null,string[]? TextChoices=null);
public sealed record ActionTarget(StreamIdentity Identity,long Generation,string InterfaceName,string WindowKey,
    IReadOnlyList<string> Actions);
public sealed record ActionRequest(Guid Id,StreamIdentity Identity,long Generation,string Action,JsonElement Parameters);
public sealed record ActionReceipt(Guid Id,string State,string? Detail,DateTimeOffset CreatedAt,DateTimeOffset ExpiresAt);
public sealed record ActionPoll(string SessionId,string StreamId,long Sequence,string InterfaceName,string WindowKey);
public sealed record ActionDelivery(Guid Id,long Generation,long Sequence,string InterfaceName,string WindowKey,
    string Action,JsonElement Parameters,DateTimeOffset ExpiresAt);
public sealed record ActionReport(string SessionId,string StreamId,Guid Id,string State,string? Detail=null);

public static class ActionCatalog
{
    // Match only the controls present in BlueMoon's Telesci.js and Gps.js.
    public static IReadOnlyList<ActionDefinition> List() => [
        new("ChemDispenser","amount","target",1,1000),new("ChemDispenser","dispense","reagent"),
        new("ChemDispenser","store","id"),new("ChemDispenser","unstore","id"),
        new("Gps","power"),new("Gps","updating"),new("Gps","globalmode"),
        new("Telesci","setRotation","ref",-900,900),
        new("Telesci","setAngle","ref",1,90),
        new("Telesci","setSector","ref",5,15),
        new("Telesci","set_power","power",Choices:[5,10,20,25,30,40,50,80,100]),
        new("Telesci","send"),new("Telesci","receive"),new("Telesci","recalibrate"),
        new("Telesci","eject"),new("Telesci","eject_gps"),
        new("ProblemComputer","back_to_menu"),new("ProblemComputer","play_again"),
        new("ProblemComputer","select_game","game,difficulty"),
        new("ProblemComputer","submit_answer","answer"),
        new("ProblemComputer","click_wire","side,color"),
        new("ProblemComputer","submit_connections"),new("ProblemComputer","reset_connections"),
        new("ArcadeTetris","start"),new("ArcadeTetris","pause"),
        new("ArcadeTetris","move_sequence","fixed,active,kind,keys,landing"),
        new("ArcadeTetris","move","key",TextChoices:["left","right","down","rotate","drop"]),
        new("NtosTetris","start"),new("NtosTetris","pause"),
        new("NtosTetris","move_sequence","fixed,active,kind,keys,landing"),
        new("NtosTetris","move","key",TextChoices:["left","right","down","rotate","drop"])
    ];
    public static ActionDefinition? Find(string name,string action)=>
        List().FirstOrDefault(d=>d.InterfaceName==name&&d.Name==action);
    public static bool ValidParameters(ActionDefinition definition,JsonElement parameters)
    {
        if(parameters.ValueKind!=JsonValueKind.Object)return false;
        var properties=parameters.EnumerateObject().ToArray();
        if(definition.InterfaceName=="ChemDispenser" && definition.Name is ("dispense" or "store" or "unstore"))
        {
            if(properties.Length!=1||properties[0].Name!=definition.Parameter||
                properties[0].Value.ValueKind!=JsonValueKind.String)return false;
            var id=properties[0].Value.GetString();
            return id is {Length:>0 and <=256} &&
                System.Text.RegularExpressions.Regex.IsMatch(id,definition.Name=="dispense"
                    ? @"^[a-z0-9_]+$" : @"^/datum/reagent(?:/[A-Za-z0-9_]+)+$");
        }
        if(definition.InterfaceName=="ProblemComputer")
        {
            string? Get(string name)=>parameters.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
            if(definition.Name=="select_game")return properties.Length==2&&
                Get("game") is ("math" or "wires" or "signal")&&Get("difficulty") is ("Easy" or "Medium" or "Hard");
            if(definition.Name=="click_wire")return properties.Length==2&&Get("side") is ("left" or "right")&&
                Get("color") is ("red" or "blue" or "green" or "yellow" or "purple" or "orange" or "cyan");
            if(definition.Name=="submit_answer")return properties.Length==1&&Get("answer") is {Length:>0 and <=32} answer&&
                System.Text.RegularExpressions.Regex.IsMatch(answer,@"^-?\d+(?:\.\d+)?$",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }
        if(definition.Name=="move_sequence"&&definition.InterfaceName is ("ArcadeTetris" or "NtosTetris"))
        {
            string? Text(string name)=>parameters.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
            bool Cells(string name)=>parameters.TryGetProperty(name,out var a)&&a.ValueKind==JsonValueKind.Array&&a.GetArrayLength()==4&&
                a.EnumerateArray().All(v=>v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)&&n>=0&&n<200)&&a.EnumerateArray().Select(v=>v.GetInt32()).Distinct().Count()==4;
            return properties.Length==5&&Text("fixed") is {Length:200} board&&board.All(c=>".IOTSZJL".Contains(c))&&
                Text("kind") is {Length:1} kind&&"IOTSZJL".Contains(kind[0])&&Cells("active")&&Cells("landing")&&
                Text("keys") is {Length:>0 and <=24} keys&&keys[^1]=='D'&&keys[..^1].All(c=>"LRU".Contains(c));
        }
        if(definition.Parameter is null)return properties.Length==0;
        if(definition.TextChoices is not null)return properties.Length==1&&properties[0].Name==definition.Parameter&&
            properties[0].Value.ValueKind==JsonValueKind.String&&definition.TextChoices.Contains(properties[0].Value.GetString(),StringComparer.Ordinal);
        if(properties.Length!=1||properties[0].Name!=definition.Parameter||
            properties[0].Value.ValueKind!=JsonValueKind.Number||
            !properties[0].Value.TryGetInt32(out int value))return false;
        return (definition.Minimum is null||value>=definition.Minimum.Value)&&
            (definition.Maximum is null||value<=definition.Maximum.Value)&&
            (definition.Choices is null||definition.Choices.Contains(value));
    }
    public static bool Interactive(InterfaceSnapshot snapshot)=>
        snapshot.Status=="active"&&snapshot.Config.ValueKind==JsonValueKind.Object&&
        snapshot.Config.TryGetProperty("status",out var status)&&status.ValueKind==JsonValueKind.Number&&
        status.TryGetInt32(out var value)&&value==2;

    public static bool Available(InterfaceSnapshot snapshot,ActionDefinition definition,JsonElement parameters)
    {
        if(!Interactive(snapshot)||snapshot.InterfaceName!=definition.InterfaceName||
            !ValidParameters(definition,parameters))return false;
        if(snapshot.InterfaceName=="ChemDispenser")
        {
            var d=snapshot.Data;
            if(Datasets.DatasetJson.Flag(d,"isBeakerLoaded")!=true ||
                Datasets.ChemDispenserControls.Recording(d))return false;
            if(definition.Name=="amount")
            {
                var target=parameters.GetProperty("target").GetInt32();
                var options=Datasets.ChemDispenserControls.TransferAmounts(d);
                var step=Datasets.DatasetJson.Integer(d,"stepAmount");
                return target==1||((target%5==0||step is >0&&target%step.Value==0)&&
                    options?.Contains(target)==true);
            }
            var isDispense=definition.Name=="dispense";
            var id=parameters.GetProperty(isDispense?"reagent":"id").GetString();
            var items=Datasets.DatasetJson.Get(d,isDispense?"chemicals":definition.Name=="store"?"beakerContents":"storedContents");
            var dose=Datasets.DatasetJson.Number(d,"amount");
            if(dose is not >0||items.ValueKind!=JsonValueKind.Array)return false;
            var matches=items.EnumerateArray().Where(x=>Datasets.DatasetJson.Text(x,"id")==id).Take(2).ToArray();
            if(matches.Length!=1)return false;
            if(!isDispense)
            {
                // trans_id_to can transfer a smaller remainder, including a fractional volume.
                var volume=Datasets.DatasetJson.Number(matches[0],"volume");
                if(volume is not >0)return false;
                dose=Math.Min(dose.Value,volume.Value);
            }
            if(definition.Name=="store")return Datasets.DatasetJson.Flag(d,"canStore")==true &&
                Datasets.DatasetJson.Number(d,"maxVol")-Datasets.DatasetJson.Number(d,"storedVol")>=dose;
            if(!(Datasets.DatasetJson.Number(d,"beakerMaxVolume")-Datasets.DatasetJson.Number(d,"beakerCurrentVolume")>=dose))return false;
            return !isDispense||Datasets.DatasetJson.Number(d,"energy")>=dose;
        }
        if(snapshot.InterfaceName=="ProblemComputer")
        {
            var screen=Datasets.DatasetJson.Text(snapshot.Data,"screen");
            var game=Datasets.DatasetJson.Text(snapshot.Data,"currentGame");
            return definition.Name switch
            {
                "back_to_menu"=>screen is "game" or "result",
                "play_again"=>screen=="result",
                "select_game"=>screen=="menu",
                "submit_answer"=>screen=="game"&&game is ("math" or "signal"),
                "click_wire" or "submit_connections" or "reset_connections"=>screen=="game"&&game=="wires",
                _=>false
            };
        }
        if(snapshot.InterfaceName is "ArcadeTetris" or "NtosTetris")
        {
            var display=Datasets.DatasetJson.Get(snapshot.Data,"display");
            return definition.Name=="start" || (Datasets.DatasetJson.Flag(display,"gameOver")==false&&
                (definition.Name=="pause"||Datasets.DatasetJson.Flag(display,"paused")==false));
        }
        if(snapshot.InterfaceName!="Telesci")return true;
        var data=snapshot.Data;
        if(Datasets.DatasetJson.Flag(data,"telepad")!=true)return false;
        if(definition.Name=="eject")return Datasets.DatasetJson.Integer(data,"crystals") is >0;
        if(definition.Name=="eject_gps")return Datasets.DatasetJson.Flag(data,"inserted_gps")==true;
        if(definition.Name=="set_power")
        {
            var power=parameters.GetProperty("power").GetInt32();
            var options=Datasets.DatasetJson.Get(data,"power_possible");
            return options.ValueKind==JsonValueKind.Array&&options.EnumerateArray().Any(p=>
                p.ValueKind==JsonValueKind.Array&&p.GetArrayLength()==2&&
                Datasets.DatasetJson.Integer(p[0])==power&&Datasets.DatasetJson.Integer(p[1]) is 1 or 2);
        }
        // Actual game validation, cooldown, resource checks and teleport outcome remain server-side.
        return true;
    }
}

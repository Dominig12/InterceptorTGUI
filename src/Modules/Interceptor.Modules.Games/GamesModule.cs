using System.Text.Json;
using Interceptor.Core.Datasets;
using Interceptor.Core.Modules;
using static Interceptor.Core.Datasets.DatasetJson;

namespace Interceptor.Modules.Games;

public sealed class GamesModule : IInterceptorModule
{
    public string Id => "games";
    public string Description => "Visible arcade and problem computer displays";
    public IReadOnlyList<DatasetRegistration> Datasets { get; } = Array.AsReadOnly(new DatasetRegistration[]
    {
        DatasetRegistration.Create<TetrisReading>(new("games","tetris",1,["ArcadeTetris","NtosTetris"],
            ["personal_best","high_score","cooldownReady","display"],"Tetris statistics and sampled visible board"),Tetris),
        DatasetRegistration.Create<ProblemComputerReading>(new("games","problem-computer",1,["ProblemComputer"],
            ["screen","currentGame","difficulty","rewardType","charges","maxCharges","lastResult","lastPoints","lastMessage","gameData"],
            "Visible problem computer tasks and results"),Problem)
    });

    private static string? Limited(JsonElement value,int max) => Text(value) is string s && s.Length<=max?s:null;
    private static string? Choice(JsonElement value,params string[] choices) =>
        Text(value) is string s && choices.Contains(s,StringComparer.Ordinal)?s:null;
    private static TetrisReading Tetris(JsonElement d)
    {
        var v=Get(d,"display");
        var rows=ArrayOf(Get(v,"board"),Text);
        var board=rows is {Length:20} && rows.All(r=>r is {Length:10}&&r.All(c=>".IOTSZJL".Contains(c)))
            ? rows.Select(r=>r!).ToArray():null;
        var display=v.ValueKind==JsonValueKind.Object?new TetrisDisplay(board,
            Choice(Get(v,"nextPiece"),"I","O","T","S","Z","J","L"),Integer(v,"score"),Integer(v,"level"),Integer(v,"lines"),
            Flag(v,"paused"),Flag(v,"gameOver")):null;
        return new(Integer(d,"personal_best"),Integer(d,"high_score"),Flag(d,"cooldownReady"),display);
    }
    private static ProblemComputerReading Problem(JsonElement d)
    {
        var screen=Choice(Get(d,"screen"),"menu","game","result");
        var game=Choice(Get(d,"currentGame"),"math","wires","signal");
        var task=Get(d,"gameData");
        ProblemTask? visible=null;
        if(screen=="game"&&task.ValueKind==JsonValueKind.Object)
        {
            if(game=="math")visible=new(Limited(Get(task,"question"),2048),null,null,null);
            if(game=="signal")
            {
                var values=Get(task,"sequence");
                double[]? sequence=null;
                if(values.ValueKind==JsonValueKind.Array&&values.GetArrayLength()<=64)
                {
                    var parsed=values.EnumerateArray().Select(Number).ToArray();
                    if(parsed.All(x=>x.HasValue))sequence=parsed.Select(x=>x!.Value).ToArray();
                }
                visible=new(null,sequence,Limited(Get(task,"hint"),512),null);
            }
            if(game=="wires")
            {
                var values=Get(task,"pairs");
                var wires=new List<ProblemWire>();
                if(values.ValueKind==JsonValueKind.Array&&values.GetArrayLength()<=32)
                {
                    foreach(var pair in values.EnumerateArray())
                        if(Integer(pair,"id") is int id && Choice(Get(pair,"color"),"red","blue","green","yellow","purple","orange","cyan") is string color)
                            wires.Add(new(id,color));
                }
                visible=new(null,null,null,wires.ToArray());
            }
        }
        return new(screen,game,Choice(Get(d,"difficulty"),"Easy","Medium","Hard"),
            Choice(Get(d,"rewardType"),"Science","Cargo"),Integer(d,"charges"),Integer(d,"maxCharges"),
            screen=="result"?Choice(Get(d,"lastResult"),"correct","incorrect"):null,
            screen=="result"?Integer(d,"lastPoints"):null,screen=="result"?Limited(Get(d,"lastMessage"),2048):null,visible);
    }
}

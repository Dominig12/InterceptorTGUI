using Interceptor.Core.Actions;

namespace Interceptor.Sdk;

/// <summary>Visible, explicit navigation and game controls; no score injection or automatic solving.</summary>
public static class GameActions
{
    private static Task<ActionReceipt> Submit(InterceptorClient client,ActionTarget target,string action,bool tetris,CancellationToken ct)
    {
        if(tetris ? target.InterfaceName is not ("ArcadeTetris" or "NtosTetris") : target.InterfaceName!="ProblemComputer")
            throw new ArgumentException("Unexpected interface.",nameof(target));
        return client.Actions.SubmitAsync(target,action,ct:ct);
    }
    public static Task<ActionReceipt> StartTetrisAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"start",true,ct);
    public static Task<ActionReceipt> ToggleTetrisPauseAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"pause",true,ct);
    public static Task<ActionReceipt> BackToProblemMenuAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"back_to_menu",false,ct);
    public static Task<ActionReceipt> PlayProblemAgainAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"play_again",false,ct);

    private static Task<ActionReceipt> Send(InterceptorClient client,ActionTarget target,string action,object parameters,bool tetris,CancellationToken ct)
    {
        if(tetris ? target.InterfaceName is not ("ArcadeTetris" or "NtosTetris") : target.InterfaceName!="ProblemComputer")
            throw new ArgumentException("Unexpected interface.",nameof(target));
        return client.Actions.SubmitAsync(target,action,parameters,ct);
    }
    public static Task<ActionReceipt> MoveTetrisAsync(this InterceptorClient client,ActionTarget target,string key,CancellationToken ct=default)
        =>Send(client,target,"move",new{key},true,ct);
    public static Task<ActionReceipt> MoveTetrisSequenceAsync(this InterceptorClient client,ActionTarget target,string fixedBoard,int[] active,string kind,string keys,int[] landing,CancellationToken ct=default)
        =>Send(client,target,"move_sequence",new{@fixed=fixedBoard,active,kind,keys,landing},true,ct);
    public static Task<ActionReceipt> SelectProblemGameAsync(this InterceptorClient client,ActionTarget target,string game,string difficulty,CancellationToken ct=default)
        =>Send(client,target,"select_game",new{game,difficulty},false,ct);
    public static Task<ActionReceipt> SubmitProblemAnswerAsync(this InterceptorClient client,ActionTarget target,string answer,CancellationToken ct=default)
        =>Send(client,target,"submit_answer",new{answer},false,ct);
    public static Task<ActionReceipt> ClickProblemWireAsync(this InterceptorClient client,ActionTarget target,string side,string color,CancellationToken ct=default)
        =>Send(client,target,"click_wire",new{side,color},false,ct);
    public static Task<ActionReceipt> SubmitProblemConnectionsAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"submit_connections",false,ct);
    public static Task<ActionReceipt> ResetProblemConnectionsAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"reset_connections",false,ct);
}

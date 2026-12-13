using Interceptor.Core.Actions;

namespace Interceptor.Sdk;

/// <summary>Visible, explicit navigation and game controls; no score or answer injection.</summary>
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
}

using Interceptor.Core.Actions;

namespace Interceptor.Sdk;

/// <summary>Typed methods for the visible Telesci controls. Each command targets an open window.</summary>
public static class TelescienceActions
{
    public static Task<ActionReceipt> SetBearingAsync(this InterceptorClient client,ActionTarget target,int degrees,CancellationToken ct=default)
        =>client.Actions.SetBearingAsync(target,degrees,ct);
    public static Task<ActionReceipt> SetElevationAsync(this InterceptorClient client,ActionTarget target,int degrees,CancellationToken ct=default)
        =>client.Actions.SetElevationAsync(target,degrees,ct);
    public static Task<ActionReceipt> SetSectorAsync(this InterceptorClient client,ActionTarget target,int sector,CancellationToken ct=default)
        =>client.Actions.SetSectorAsync(target,sector,ct);
    public static Task<ActionReceipt> SetPowerAsync(this InterceptorClient client,ActionTarget target,int power,CancellationToken ct=default)
        =>client.Actions.SetPowerAsync(target,power,ct);
    public static Task<ActionReceipt> SendAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>client.Actions.SendAsync(target,ct);
    public static Task<ActionReceipt> ReceiveAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>client.Actions.ReceiveAsync(target,ct);
    public static Task<ActionReceipt> RecalibrateAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>client.Actions.RecalibrateAsync(target,ct);
    public static Task<ActionReceipt> EjectCrystalsAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>client.Actions.EjectCrystalsAsync(target,ct);
    public static Task<ActionReceipt> EjectGpsAsync(this InterceptorClient client,ActionTarget target,CancellationToken ct=default)
        =>client.Actions.EjectGpsAsync(target,ct);

    private static Task<ActionReceipt> Submit(InterceptorActionClient client,ActionTarget target,
        string name,object? parameters,CancellationToken ct)
    {
        if(target.InterfaceName!="Telesci")throw new ArgumentException("Telesci target required.",nameof(target));
        return client.SubmitAsync(target,name,parameters,ct);
    }
    public static Task<ActionReceipt> SetBearingAsync(this InterceptorActionClient client,ActionTarget target,int degrees,CancellationToken ct=default)
        =>Submit(client,target,"setRotation",new{@ref=degrees},ct);
    public static Task<ActionReceipt> SetElevationAsync(this InterceptorActionClient client,ActionTarget target,int degrees,CancellationToken ct=default)
        =>Submit(client,target,"setAngle",new{@ref=degrees},ct);
    public static Task<ActionReceipt> SetSectorAsync(this InterceptorActionClient client,ActionTarget target,int sector,CancellationToken ct=default)
        =>Submit(client,target,"setSector",new{@ref=sector},ct);
    public static Task<ActionReceipt> SetPowerAsync(this InterceptorActionClient client,ActionTarget target,int power,CancellationToken ct=default)
        =>Submit(client,target,"set_power",new{power},ct);
    public static Task<ActionReceipt> SendAsync(this InterceptorActionClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"send",null,ct);
    public static Task<ActionReceipt> ReceiveAsync(this InterceptorActionClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"receive",null,ct);
    public static Task<ActionReceipt> RecalibrateAsync(this InterceptorActionClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"recalibrate",null,ct);
    public static Task<ActionReceipt> EjectCrystalsAsync(this InterceptorActionClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"eject",null,ct);
    public static Task<ActionReceipt> EjectGpsAsync(this InterceptorActionClient client,ActionTarget target,CancellationToken ct=default)
        =>Submit(client,target,"eject_gps",null,ct);
}

using Interceptor.Core.Actions;

namespace Interceptor.Sdk;
public static class ChemistryActions
{
    private static Task<ActionReceipt> Send(InterceptorClient client,ActionTarget target,string action,object parameters,CancellationToken ct)
    {
        if(target.InterfaceName!="ChemDispenser")throw new ArgumentException("Expected ChemDispenser",nameof(target));
        return client.Actions.SubmitAsync(target,action,parameters,ct);
    }
    public static Task<ActionReceipt> SetChemicalAmountAsync(this InterceptorClient client,ActionTarget target,int amount,CancellationToken ct=default)
        =>Send(client,target,"amount",new{target=amount},ct);
    public static Task<ActionReceipt> DispenseChemicalAsync(this InterceptorClient client,ActionTarget target,string reagent,CancellationToken ct=default)
        =>Send(client,target,"dispense",new{reagent},ct);
    public static Task<ActionReceipt> StoreChemicalAsync(this InterceptorClient client,ActionTarget target,string id,CancellationToken ct=default)
        =>Send(client,target,"store",new{id},ct);
    public static Task<ActionReceipt> UnstoreChemicalAsync(this InterceptorClient client,ActionTarget target,string id,CancellationToken ct=default)
        =>Send(client,target,"unstore",new{id},ct);
}

using Interceptor.Core;
using Microsoft.AspNetCore.SignalR;

namespace Interceptor.Host;

public sealed class StreamHub(StateStore store) : Hub
{
    public IAsyncEnumerable<InterfaceSnapshot> Subscribe(CancellationToken cancellationToken) =>
        store.Subscribe(cancellationToken);
}


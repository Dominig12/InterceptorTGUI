namespace Interceptor.Host;

/// <summary>Optional local parent-process lifetime control. No HTTP shutdown endpoint.
/// Only enabled for a managed host started with redirected standard input.</summary>
public sealed class LauncherLifetime(IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if(!Console.IsInputRedirected)return;
        try
        {
            while(!stoppingToken.IsCancellationRequested)
            {
                var line=await Console.In.ReadLineAsync(stoppingToken);
                if(line is null||line=="stop"){lifetime.StopApplication();return;}
            }
        }
        catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){}
        catch(IOException){lifetime.StopApplication();}
    }
}

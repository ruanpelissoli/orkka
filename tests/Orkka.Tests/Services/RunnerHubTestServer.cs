namespace Orkka.Tests.Services;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

/// <summary>Runs a real runner hub and long-polling client entirely in memory.</summary>
internal sealed class RunnerHubTestServer(WebApplication app) : IAsyncDisposable
{
    public IServiceProvider Services => app.Services;

    public static async Task<RunnerHubTestServer> StartAsync<THub>(
        Action<WebApplicationBuilder>? configure = null,
        Action<HubOptions<THub>>? configureHub = null) where THub : Hub
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var signalR = builder.Services.AddSignalR();
        if (configureHub is not null)
            signalR.AddHubOptions<THub>(configureHub);
        configure?.Invoke(builder);

        var host = builder.Build();
        host.MapHub<THub>("/hub");
        await host.StartAsync();
        return new RunnerHubTestServer(host);
    }

    public HubConnection CreateConnection()
    {
        var server = app.GetTestServer();
        return new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "hub"), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();
}

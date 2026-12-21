using ModernTinyWall.Models;
using ModernTinyWall.TinyWall;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

internal interface IServiceSettingsClient
{
    MessageType GetServerConfig(out ServerConfiguration? serverConfig, out ServerState? serverState, ref Guid clientChangeset);
    TwMessage SetServerConfig(ServerConfiguration serverConfig, Guid clientChangeset);
}

internal sealed class ControllerSettingsClient : IServiceSettingsClient
{
    private readonly Controller _controller = new("TinyWallController");

    public MessageType GetServerConfig(out ServerConfiguration? serverConfig, out ServerState? serverState, ref Guid clientChangeset) =>
        _controller.GetServerConfig(out serverConfig, out serverState, ref clientChangeset);

    public TwMessage SetServerConfig(ServerConfiguration serverConfig, Guid clientChangeset) =>
        _controller.SetServerConfig(serverConfig, clientChangeset);
}

internal sealed record NetworkProfilesOverview(
    WindowsNetworkSnapshot Windows,
    NetworkContext Context,
    TinyWallPolicySummary? Policy,
    string? PolicyUnavailable);

/// <summary>Combines the Windows view of connected networks with what the TinyWall service currently applies.</summary>
internal sealed class NetworkProfilesService
{
    private readonly IServiceSettingsClient _client;
    private readonly Func<WindowsNetworkSnapshot> _readNetworks;

    public NetworkProfilesService()
        : this(new ControllerSettingsClient(), WindowsNetworkReader.Read)
    {
    }

    internal NetworkProfilesService(IServiceSettingsClient client, Func<WindowsNetworkSnapshot> readNetworks)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(readNetworks);
        _client = client;
        _readNetworks = readNetworks;
    }

    public Task<NetworkProfilesOverview> GetOverviewAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        WindowsNetworkSnapshot networks;
        try
        {
            networks = _readNetworks();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            networks = WindowsNetworkSnapshot.Failed(ex.Message);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var context = NetworkContextAnalyser.Assess(networks);
        var (config, state, _, failure) = ReadSettings();
        return config is null
            ? new NetworkProfilesOverview(networks, context, null, failure)
            : new NetworkProfilesOverview(networks, context, TinyWallPolicySummary.Build(config, state), null);
    }, cancellationToken);

    private (ServerConfiguration? Config, ServerState? State, Guid Changeset, string? Failure) ReadSettings()
    {
        var changeset = Guid.Empty;
        MessageType response;
        ServerConfiguration? config;
        ServerState? state;
        try
        {
            response = _client.GetServerConfig(out config, out state, ref changeset);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, null, Guid.Empty, $"The TinyWall service could not be contacted ({ex.Message}).");
        }

        if (response == MessageType.GET_SETTINGS && config is not null && !string.IsNullOrEmpty(config.ActiveProfileName))
            return (config, state, changeset, null);
        return (null, null, Guid.Empty, response switch
        {
            MessageType.RESPONSE_LOCKED => "Modern TinyWall is locked. Unlock it to see the TinyWall profiles.",
            MessageType.COM_ERROR => "The TinyWall service could not be contacted.",
            _ => "The TinyWall service settings could not be read."
        });
    }
}

using PCL.Core.Link.Scaffolding.Client;
using PCL.Core.Link.Scaffolding.Client.Models;
using PCL.Core.Link.Scaffolding.EasyTier;
using PCL.Core.Link.Scaffolding.Exceptions;
using PCL.Core.Link.Scaffolding.Server;
using PCL.Core.App;
using PCL.Core.Link.Lobby;
using PCL.Core.Utils.Secret;
using System;
using System.Threading;
using System.Threading.Tasks;
using PCL.Core.IO.Net;

namespace PCL.Core.Link.Scaffolding;

public static class ScaffoldingFactory
{
    // Please update ScaffoldingServerContext.cs at the same time.
    private static readonly string _LobbyVendor = $"PCL CE {Basics.VersionName}, EasyTier {EasyTierMetadata.CurrentEasyTierVer}";
    private const string HostnamePrefix = "scaffolding-mc-server-";

    /// <exception cref="ArgumentException">Invalid lobby code.</exception>
    /// <exception cref="FailedToGetPlayerException">Thrown if failed to get host player info.</exception>
    /// <exception cref="InvalidOperationException">Failed to get EasyTier Info.</exception>
    public static async Task<ScaffoldingClientEntity> CreateClientAsync
        (string playerName, string lobbyCode, LobbyType from, CancellationToken ct = default)
    {
        var machineId = CreatePlayerId();

        if (!LobbyCodeGenerator.TryParse(lobbyCode, out var info))
        {
            throw new ArgumentException("Invalid lobby code.", nameof(lobbyCode));
        }

        var etEntity = new EasyTierEntity(info, 0, 0, false, machineId);
        if (etEntity.Launch() != 0)
            throw new InvalidOperationException("Failed to launch EasyTier Core.");

        try
        {
            var (etStatus, players) = await etEntity.CheckEasyTierStatusAsync(ct).ConfigureAwait(false);

            if (!etStatus || players is null)
            {
                throw new InvalidOperationException("Failed to get EasyTier Info.");
            }

            if (players.Players is null)
            {
                throw new FailedToGetPlayerException();
            }

            var hostInfo = players.Host;

            if (hostInfo is null)
            {
                throw new FailedToGetPlayerException("Can not get the host information.");
            }

            if (!hostInfo.HostName.StartsWith(HostnamePrefix, StringComparison.Ordinal) ||
                !int.TryParse(hostInfo.HostName.AsSpan(HostnamePrefix.Length), out var scfPort) ||
                scfPort is < 1 or > 65535)
            {
                throw new ArgumentException("Invalid hostname.", nameof(hostInfo));
            }

            var localPort = await etEntity.AddPortForwardAsync(hostInfo.Ip, scfPort, ct).ConfigureAwait(false);

            var client = new ScaffoldingClient("127.0.0.1", localPort, playerName, machineId, _LobbyVendor);

            return new ScaffoldingClientEntity(client, etEntity, hostInfo);
        }
        catch
        {
            await etEntity.StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Create Scaffolding Server.
    /// </summary>
    /// <param name="mcPort">Target forward Miencraft shared port.</param>
    /// <param name="playerName">Game player name.</param>
    /// <returns></returns>
    /// <exception cref="InvalidOperationException">Fialed to launch EasyTier Core.</exception>
    public static ScaffoldingServerEntity CreateServer(int mcPort, string playerName)
    {
        var machineId = CreatePlayerId();
        var context = ScaffoldingServerContext.Create(playerName, mcPort, machineId);
        var scfPort = NetworkHelper.NewTcpPort();

        var etEntity = new EasyTierEntity(context.UserLobbyInfo, mcPort, scfPort, true, machineId);
        var res = etEntity.Launch();
        if (res != 0)
        {
            throw new InvalidOperationException("Failed to launch EasyTier Core.");
        }

        var server = new ScaffoldingServer(scfPort, context);

        return new ScaffoldingServerEntity(server, etEntity);
    }

    private static string CreatePlayerId() =>
        LobbyInfoProvider.IsSelfHosted ? Guid.NewGuid().ToString() : Identify.LauncherId;
}

public record ScaffoldingClientEntity(ScaffoldingClient Client, EasyTierEntity EasyTier, EasyPlayerInfo HostInfo);

public record ScaffoldingServerEntity(ScaffoldingServer Server, EasyTierEntity EasyTier);

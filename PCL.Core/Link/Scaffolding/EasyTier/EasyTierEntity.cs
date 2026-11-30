using PCL.Core.App;
using PCL.Core.Link.EasyTier;
using PCL.Core.Link.Lobby;
using PCL.Core.Link.Scaffolding.Client.Models;
using PCL.Core.Logging;
using PCL.Core.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PCL.Core.IO.Net;

namespace PCL.Core.Link.Scaffolding.EasyTier;

/// <summary>
/// Demonstrates the state of EasyTier entity.
/// </summary>
public enum EtState
{
    Stopped,
    Active,
    Ready
}

/// <summary>
/// An EasyTier entity that manages the EasyTier process and its interactions.
/// </summary>
public class EasyTierEntity
{
    private readonly Process _etProcess;
    private readonly int _rpcPort;
    private readonly LobbyInfo _lobby;
    private readonly int _scfPort;

    public int ForwardPort { get; private set; }
    public int MinecraftPort { get; init; }
    public EtState State { get; private set; }
    public LobbyInfo Lobby => _lobby;
    public bool HasExited => _etProcess.HasExited;

    public event Action? EasyTierProcessExisted;

    /// <summary>
    /// Constructor of EasyTierEntity
    /// </summary>
    /// <param name="lobby">The room information.</param>
    /// <param name="minecraftPort">Minecraft port.</param>
    /// <param name="scfPort">The server port.</param>
    /// <param name="asHost">Indicates whether the entity acts as a host.</param>
    /// <param name="machineId">Player ID used by this EasyTier instance.</param>
    /// <exception cref="FileNotFoundException">Thrown if EasyTier was broken.</exception>
    public EasyTierEntity(LobbyInfo lobby, int minecraftPort, int scfPort, bool asHost, string machineId)
    {
        _lobby = lobby;
        MinecraftPort = minecraftPort;
        _scfPort = scfPort;
        State = EtState.Stopped;

        var existEntities = Process.GetProcessesByName("easytier-core");
        foreach (var entity in existEntities)
        {
            LogWrapper.Warn("EasyTier", $"Find exist EasyTier Entity, may affect something: {entity.Id}");
        }

        LogWrapper.Info("EasyTier", $"EasyTier folder path: {EasyTierMetadata.EasyTierFilePath}");

        if (!(File.Exists($"{EasyTierMetadata.EasyTierFilePath}\\easytier-core.exe") &&
              File.Exists($"{EasyTierMetadata.EasyTierFilePath}\\easytier-cli.exe") &&
              File.Exists($"{EasyTierMetadata.EasyTierFilePath}\\Packet.dll")))
        {
            LogWrapper.Error("EasyTier", "EasyTier was broken.");

            throw new FileNotFoundException("EasyTier was broken.");
        }

        State = EtState.Ready;

        _rpcPort = NetworkHelper.NewTcpPort();

        ForwardPort = NetworkHelper.NewTcpPort();

        _etProcess = _BuildProcess(asHost, machineId);
    }

    /// <summary>
    /// Launches EasyTier process.
    /// </summary>
    /// <returns>
    /// - 1 means failed to launch EasyTier and can never launch again.<br/>
    /// - 0 means successful launch.
    /// </returns>
    public int Launch()
    {
        LogWrapper.Info("EasyTier", "Launch EasyTier Core.");

        try
        {
            _etProcess.Exited += (_, _) => EasyTierProcessExisted?.Invoke();
            State = EtState.Active;
            _etProcess.Start();

            if (LobbyInfoProvider.UsesUpstreamServices)
                _ = _GetCliOutputDebugAsync();
        }
        catch (Exception ex)
        {
            LogWrapper.Error(ex, "EasyTier", "Failed to launch EasyTier.");
            State = EtState.Stopped;
            return 1;
        }

        return 0;
    }

    /// <summary>
    /// Stops EasyTier process.
    /// </summary>
    /// <returns>
    /// - 1 means failed to stop EasyTier.<br/>
    /// - 0 means successful stop.
    /// </returns>
    public Task<int> StopAsync()
    {
        return Task.Run(() =>
        {
            try
            {
                if (!_etProcess.HasExited)
                {
                    _etProcess.Kill(true);
                    _etProcess.WaitForExit(5000);
                }

                State = EtState.Stopped;
                return 0;
            }
            catch (Exception ex)
            {
                LogWrapper.Error(ex, "EasyTier", "Failed to stop EasyTier.");
                State = EtState.Stopped;
                return 1;
            }
        });
    }

    private Process _BuildProcess(bool asHost, string machineId)
    {
        var process = new Process
        {
            EnableRaisingEvents = true,
            StartInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(EasyTierMetadata.EasyTierFilePath, "easytier-core.exe"),
                WorkingDirectory = EasyTierMetadata.EasyTierFilePath,
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
                UseShellExecute = false
            }
        };

        var args = new ArgumentsBuilder();

        args.AddFlag("no-tun")
            .AddFlag("multi-thread")
            .AddFlag("enable-kcp-proxy")
            .AddFlag("enable-quic-proxy")
            .AddFlagIf(!Config.Link.TryPunchSym, "disable-sym-hole-punching")
            .AddFlagIf(!Config.Link.EnableIPv6, "disable-ipv6")
            .AddFlagIf(Config.Link.UseLatencyFirstMode, "latency-first")
            .Add("encryption-algorithm", "aes-gcm")
            .Add("compression", "zstd")
            .Add("default-protocol", Config.Link.ProtocolPreference.ToString().ToLowerInvariant())
            .Add("network-name", _lobby.NetworkName)
            .Add("network-secret", _lobby.NetworkSecret)
            //.Add("relay-network-whitelist", _lobby.NetworkName)
            .Add("machine-id", machineId)
            .Add("rpc-portal", $"127.0.0.1:{_rpcPort}")
            .Add("private-mode", "true")
            .AddFlag("p2p-only")
            // Let the OS route to custom peers, including loopback and VPN interfaces.
            .AddIf(LobbyInfoProvider.IsSelfHosted, "bind-device", "false");


        if (asHost)
        {
            args.AddWithSpace("i", "10.114.51.41")
                .Add("hostname", $"scaffolding-mc-server-{_scfPort}")
                .Add("tcp-whitelist", _scfPort.ToString())
                .Add("udp-whitelist", _scfPort.ToString())
                .Add("tcp-whitelist", MinecraftPort.ToString())
                .Add("udp-whitelist", MinecraftPort.ToString())
                .Add("l", "tcp://0.0.0.0:0")
                .Add("l", "udp://0.0.0.0:0");
        }
        else
        {
            args.AddFlag("d")
                .Add("hostname", Guid.NewGuid().ToString())
                .Add("tcp-whitelist", "0")
                .Add("udp-whitelist", "0")
                .Add("l", "tcp://0.0.0.0:0")
                .Add("l", "udp://0.0.0.0:0");
        }

        var peers = LobbyInfoProvider.IsSelfHosted
            ? _GetSelfHostedPeers()
            : ETRelay.RelayList.Select(relay => relay.Url).Concat(_fallbackNodeLinks);
        foreach (var address in peers.Distinct(StringComparer.Ordinal))
            args.Add("p", address);

        process.StartInfo.Arguments = args.GetResult();
        return process;
    }

    private IEnumerable<string> _GetSelfHostedPeers()
    {
        foreach (var node in (Config.Link.CustomRelayServer ?? string.Empty).Split(';',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Uri.TryCreate(node, UriKind.Absolute, out var uri) &&
                uri.Host.Length > 0 && uri.Scheme is "tcp" or "udp" or "http" or "https" &&
                (uri.Scheme is "http" or "https" || uri.Port > 0) &&
                string.IsNullOrEmpty(uri.UserInfo))
            {
                yield return node;
            }
            else
            {
                LogWrapper.Warn("EasyTier", "A custom node address is invalid.");
            }
        }

        if (Config.Link.UseSelfHostedPublicNodes)
            foreach (var node in _fallbackNodeLinks)
                yield return node;
    }

    private readonly string[] _fallbackNodeLinks =
    [
        "tcp://public.easytier.top:11010",
        "tcp://public2.easytier.cn:54321",
        "https://etnode.zkitefly.eu.org/node1",
        "https://etnode.zkitefly.eu.org/node2",
        "https://etnode.zkitefly.eu.org/-node1",
        "https://etnode.zkitefly.eu.org/-node2"
    ];


    #region Information

    /// <summary>
    /// Checks the status of EasyTier network until it is ready or time-out.
    /// </summary>
    /// <returns>Returns 0 when the network is ready, otherwise returns 1 for timeout.</returns>
    public async Task<(bool, EtPlayerList?)> CheckEasyTierStatusAsync(CancellationToken ct = default)
    {
        while (State is EtState.Active && !_etProcess.HasExited)
        {
            ct.ThrowIfCancellationRequested();
            var info = await _GetPlayersAsync(ct).ConfigureAwait(false);
            if (info.Host is not null && (LobbyInfoProvider.IsSelfHosted ? info.HasDirectHost : info.Host.Ping < 1000))
            {
                State = EtState.Ready;
                return (true, info);
            }

            await Task.Delay(1000, ct).ConfigureAwait(false);
        }

        LogWrapper.Debug("EtEntity", "Failed to get player info from EasyTier CLI.");

        return (false, null);
    }

    /// <summary>
    /// Add a port forward to the EasyTier instance.
    /// </summary>
    /// <param name="targetIp">Remote IP</param>
    /// <param name="targetPort">Remote Port</param>
    /// <returns>Forwarded local port</returns>
    public async Task<int> AddPortForwardAsync(string targetIp, int targetPort, CancellationToken ct = default)
    {
        var localPort = NetworkHelper.NewTcpPort();
        using var cliProcess = new Process();
        cliProcess.StartInfo = new ProcessStartInfo
        {
            FileName = $"{EasyTierMetadata.EasyTierFilePath}\\easytier-cli.exe",
            WorkingDirectory = EasyTierMetadata.EasyTierFilePath,
            ErrorDialog = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = Encoding.UTF8
        };
        var destination = new IPEndPoint(IPAddress.Parse(targetIp), targetPort);
        foreach (var protocol in new[] { "tcp", "udp" })
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            cliProcess.StartInfo.Arguments =
                $"--rpc-portal 127.0.0.1:{_rpcPort} port-forward add {protocol} 127.0.0.1:{localPort} {destination}";
            cliProcess.Start();
            try
            {
                await Task.WhenAll(
                    cliProcess.StandardOutput.ReadToEndAsync(timeout.Token),
                    cliProcess.StandardError.ReadToEndAsync(timeout.Token),
                    cliProcess.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            }
            finally
            {
                if (!cliProcess.HasExited)
                    cliProcess.Kill(true);
            }

            if (cliProcess.ExitCode != 0)
                throw new InvalidOperationException("EasyTier could not create a local port forward.");
        }

        return localPort;
    }

    private async Task _GetCliOutputDebugAsync()
    {
        while (State != EtState.Stopped && Config.Link.EnableCliOutput)
        {
            using var cliProcess = new Process();
            cliProcess.StartInfo = new ProcessStartInfo
            {
                FileName = $"{EasyTierMetadata.EasyTierFilePath}\\easytier-cli.exe",
                WorkingDirectory = EasyTierMetadata.EasyTierFilePath,
                Arguments = $"--rpc-portal 127.0.0.1:{_rpcPort} peer",
                ErrorDialog = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                StandardInputEncoding = Encoding.UTF8
            };

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(5000));
        
            try
            {
                cliProcess.Start();
                cliProcess.StandardInput.Close();

                var stdOut = await cliProcess.StandardOutput.ReadToEndAsync(cts.Token).ConfigureAwait(false);
                var stdErr = await cliProcess.StandardError.ReadToEndAsync(cts.Token).ConfigureAwait(false);

                await cliProcess.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                
                var output = stdOut + stdErr;
                
                LogWrapper.Info("EasyTier Cli Debug", "EasyTier Cli 抽样输出: \n" + output);
            }
            catch (Exception e)
            {
                LogWrapper.Error(e, "EasyTier Cli", "Failed to get EasyTier Cli info");
            }

            await Task.Delay(30000);
        }
    }
    
    /// <exception cref="ArgumentException">Thrown if host is duplicated.</exception>
    private async Task<EtPlayerList> _GetPlayersAsync(CancellationToken ct)
    {
        using var cliProcess = new Process();
        cliProcess.StartInfo = new ProcessStartInfo
        {
            FileName = $"{EasyTierMetadata.EasyTierFilePath}\\easytier-cli.exe",
            WorkingDirectory = EasyTierMetadata.EasyTierFilePath,
            Arguments = $"--rpc-portal 127.0.0.1:{_rpcPort} -o json peer",
            ErrorDialog = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = Encoding.UTF8
        };
        cliProcess.EnableRaisingEvents = true;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            LogWrapper.Debug("Et Cli", "Trying to get player info.");

            cliProcess.Start();
            cliProcess.StandardInput.Close();

            var stdOut = await cliProcess.StandardOutput.ReadToEndAsync(cts.Token).ConfigureAwait(false);
            await cliProcess.StandardError.ReadToEndAsync(cts.Token).ConfigureAwait(false);
            await cliProcess.WaitForExitAsync(cts.Token).ConfigureAwait(false);

            if (JsonCompat.ParseNode(stdOut) is not JsonArray jArray)
            {
                return new EtPlayerList(null, null);
            }


            List<EasyPlayerInfo> players = [];
            EasyPlayerInfo? host = null;
            var hasDirectHost = false;
            foreach (var arr in jArray)
            {
                LogWrapper.Debug("Et Cli", "Getting player info.");

                var info = arr.Deserialize<ETPeerInfo>(JsonCompat.SerializerOptions);
                if (info is null)
                {
                    LogWrapper.Debug("Et Cli", "Player info is null.");
                    continue;
                }

                if (info.Hostname.StartsWith("scaffolding-mc-server-", StringComparison.Ordinal))
                {
                    LogWrapper.Debug("Et Cli", $"Find host player: {info.Hostname}");

                    if (host is not null)
                    {
                        LogWrapper.Debug("Et Cli", "Duplicated host player.");
                        throw new ArgumentException("Duplicated host.", nameof(host));
                    }

                    host = _ConvertPeerToPlayer(info);
                    hasDirectHost = info.TunnelProtocol is { Length: > 0 } protocol && protocol != "-";
                    continue;
                }

                LogWrapper.Debug("Et Cli", $"Find player: {info.Hostname}");
                players.Add(_ConvertPeerToPlayer(info));
            }

            LogWrapper.Debug("Et Cli", "Return from GetPlayersAsync().");

            var result = host is null ? players : [host, .. players];

            return new EtPlayerList(result, host, hasDirectHost);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new EtPlayerList(null, null);
        }
        catch (ArgumentException)
        {
            throw;
        }
        catch (Exception)
        {
            LogWrapper.Warn("EasyTier", "Failed to get EasyTier player list info.");
            return new EtPlayerList(null, null);
        }
        finally
        {
            if (cts.IsCancellationRequested && !cliProcess.HasExited)
                cliProcess.Kill(true);
        }
    }

    private static EasyPlayerInfo _ConvertPeerToPlayer(ETPeerInfo info)
    {
        var playerInfo = new EasyPlayerInfo
        {
            IsHost = info.Hostname.StartsWith("scaffolding-mc-server", StringComparison.Ordinal),
            HostName = info.Hostname,
            Ip = info.Ipv4,
            Ping = Math.Round(Convert.ToDouble(info.Ping != "-" ? info.Ping : "0")),
            Loss = Math.Round(Convert.ToDouble(info.Loss != "-" ? info.Loss.Replace("%", "") : "0")),
            NatType = info.NatType,
            EasyTierVer = info.ETVersion
        };

        return playerInfo;
    }

    #endregion
}

public record EtPlayerList(IReadOnlyList<EasyPlayerInfo>? Players, EasyPlayerInfo? Host, bool HasDirectHost = false);

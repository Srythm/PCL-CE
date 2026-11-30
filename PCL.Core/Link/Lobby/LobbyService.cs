using PCL.Core.App;
using PCL.Core.App.Localization;
using PCL.Core.Link.Natayark;
using PCL.Core.Link.Scaffolding;
using PCL.Core.Link.Scaffolding.Client.Models;
using PCL.Core.Link.Scaffolding.EasyTier;
using PCL.Core.Logging;
using PCL.Core.Utils;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using PCL.Core.App.IoC;
using PCL.Core.Platform;
using PCL.Core.UI;
using PCL.Core.Link.McPing;

namespace PCL.Core.Link.Lobby;

/// <summary>
/// Lobby server. For auto-management
/// </summary>
[LifecycleService(LifecycleState.Loaded)]
public class LobbyService() : GeneralService("lobby", "LobbyService")
{
    private static readonly LobbyController _LobbyController = new();
    private static CancellationTokenSource _lobbyCts = new();
    private static readonly SemaphoreSlim _RoomOperation = new(1);

    private static CancellationTokenSource _discoveringCts = new();

    private static readonly Timer _ServerGameWatcher =
        new(_CheckGameState, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15));

    private static bool _isGameWatcherRunnable = false;
    private static int _isLeaving;
    private static volatile bool _isStopping;

    /// <summary>
    /// Current lobby state.
    /// </summary>
    public static LobbyState CurrentState { get; private set; } = LobbyState.Idle;


    /// <summary>
    /// Founded local Minecraft worlds.
    /// </summary>
    public static ObservableCollection<FoundWorld> DiscoveredWorlds { get; } = [];

    /// <summary>
    /// Current players in current lobby.
    /// </summary>
    public static ObservableCollection<PlayerProfile> Players { get; private set; } = [];

    /// <summary>
    /// Demonstrate whether the current user is the host of the lobby.
    /// </summary>
    public static bool IsHost => _LobbyController.IsHost;

    /// <summary>
    /// Current lobby full code.
    /// </summary>
    public static string? CurrentLobbyCode { get; private set; }

    /// <summary>
    /// Current lobby username.
    /// </summary>
    public static string? CurrentUserName { get; private set; }

    public static EasyPlayerInfo? CurrentHostInfo => _LobbyController.ScfClientEntity?.HostInfo;

    #region UI Events

    /// <summary>
    /// Invoked when lobby state changed. (first arg is the old state; second arg is the new state.)
    /// </summary>
    public static event Action<LobbyState, LobbyState>? StateChanged;

    /// <summary>
    /// Invoked when need to download EasyTier core files.
    /// </summary>
    public static event Action? OnNeedDownloadEasyTier;

    /// <summary>
    /// Invoked when user stop the game in server mode.
    /// </summary>
    public static event Action? OnUserStopGame;

    /// <summary>
    /// Invoked when client ping happened.
    /// </summary>
    public static event Action<long>? OnClientPing;

    /// <summary>
    /// Invoked when server shut down.
    /// </summary>
    public static event Action? OnServerShutDown;


    /// <summary>
    /// Invoked when server started successfully.
    /// </summary>
    public static event Action? OnServerStarted;

    public static event Action<Exception>? OnServerException;

    #endregion

    /// <inheritdoc />
    public override void Stop()
    {
        _isStopping = true;
        _ServerGameWatcher.Dispose();

        _lobbyCts.Cancel();
        _RoomOperation.Wait();
        try
        {
            _discoveringCts.Cancel();
            _CloseRoomAsync().GetAwaiter().GetResult();
            _lobbyCts.Dispose();
            _discoveringCts.Dispose();
        }
        finally
        {
            _RoomOperation.Release();
        }
    }

    public static async Task InitializeAsync()
    {
        if (_isStopping || CurrentState is not (LobbyState.Idle or LobbyState.Error))
        {
            return;
        }

        _SetState(LobbyState.Initializing);
        try
        {
            if (!EasyTierMetadata.IsInstalled)
            {
                LogWrapper.Info("LobbyService", "EasyTier not found, starting download.");
                OnNeedDownloadEasyTier?.Invoke();
            }
            else
            {
                LogWrapper.Info("LobbyService", "EasyTier files check completed.");
            }

            if (LobbyInfoProvider.UsesUpstreamServices)
            {
                // refresh naid token
                var naidRefreshToken = States.Link.NaidRefreshToken;
                if (!string.IsNullOrWhiteSpace(naidRefreshToken))
                {
                    var expTime = States.Link.NaidRefreshExpireTime;
                    if (DateTime.TryParse(expTime, out var expireAt) && expireAt < DateTime.Now)
                    {
                        States.Link.NaidRefreshToken = string.Empty;
                        NatayarkProfileManager.ResetProfile();
                        HintWrapper.Show(Lang.Text("Tools.GameLink.Natayark.TokenExpired"), HintTheme.Error);
                    }
                    else
                    {
                        try
                        {
                            await NatayarkProfileManager.GetNaidDataAsync(naidRefreshToken, true).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            LogWrapper.Warn(ex, "LobbyService", "刷新 Natayark 登录信息失败，需要重新登录");
                        }
                    }
                }
            }

            _SetState(LobbyState.Initialized);
            LogWrapper.Info("LobbyService", "Lobby service initialized successfully.");

            _ = DiscoverWorldAsync();
        }
        catch (Exception ex)
        {
            LogWrapper.Error(ex, "LobbyService", "Lobby service initialization failed.");
            HintWrapper.Show(Lang.Text("Link.Lobby.InitFailed"), HintTheme.Error);
            _SetState(LobbyState.Error);
        }
    }

    /// <summary>
    /// Discover minecraft shared world.
    /// </summary>
    public static async Task DiscoverWorldAsync()
    {
        if (_isStopping || _discoveringCts.IsCancellationRequested)
        {
            return;
        }

        if (CurrentState is not LobbyState.Initialized && CurrentState is not LobbyState.Idle)
        {
            return;
        }

        var discoveryToken = _discoveringCts.Token;
        _SetState(LobbyState.Discovering);
        await _RunInUiAsync(() => DiscoveredWorlds.Clear()).ConfigureAwait(false);

        if (discoveryToken.IsCancellationRequested) return;

        _ = Task.Run(async () =>
        {
            var recordedPorts = new ConcurrentSet<int>();
            using var listener = new BroadcastListener();

            var handler = new Action<BroadcastRecord, IPEndPoint>((info, _) => Task.Run(async () =>
            {
                if (!recordedPorts.TryAdd(info.Address.Port)) return;

                using var pinger = McPingServiceFactory.CreateService(new IPEndPoint(IPAddress.Loopback, info.Address.Port));
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(discoveryToken);
                cts.CancelAfter(2000);

                try
                {
                    var pingRes = await pinger.PingAsync(cts.Token).ConfigureAwait(false);

                    if (pingRes is null)
                    {
                        throw new ArgumentNullException(nameof(pingRes), "Failed to ping minecraft entity.");
                    }

                    var worldName = Lang.Text("Link.Lobby.WorldNameFormat",
                        pingRes.Description,
                        pingRes.Version.Name,
                        info.Address.Port);
                    await _RunInUiAsync(() =>
                    {
                        if (!discoveryToken.IsCancellationRequested)
                            DiscoveredWorlds.Add(new FoundWorld(worldName, info.Address.Port));
                    }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (discoveryToken.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    LogWrapper.Error(ex, "LobbyService", $"Pinging port {info.Address.Port} failed.");
                }
            }));

            listener.OnReceive += handler;
            listener.Start();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), discoveryToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (discoveryToken.IsCancellationRequested)
            {
            }
            finally
            {
                listener.OnReceive -= handler;
            }
        }, discoveryToken);

        if (CurrentState == LobbyState.Discovering)
            _SetState(LobbyState.Initialized);
    }

    private static bool _NotHaveNaid() =>
        LobbyInfoProvider.UsesUpstreamServices && LobbyInfoProvider.RequiresLogin &&
        string.IsNullOrWhiteSpace(NatayarkProfileManager.NaidProfile.AccessToken);

    /// <summary>
    /// Create a new lobby.
    /// </summary>
    /// <param name="port">Minecraft share port.</param>
    /// <param name="username">Player name.</param>
    public static async Task<bool> CreateLobbyAsync(int port, string username)
    {
        if (!await _RoomOperation.WaitAsync(0).ConfigureAwait(false)) return false;

        try
        {
            if (!CanStartRoom(username)) return false;

            if (port is < 1 or > 65535)
            {
                HintWrapper.Show(Lang.Text("Tools.GameLink.Create.NotMcPort"), HintTheme.Error);
                return false;
            }

            _SetState(LobbyState.Creating);
            await _discoveringCts.CancelAsync().ConfigureAwait(false);
            if (LobbyInfoProvider.IsSelfHosted && !await LobbyController.IsHostInstanceAvailableAsync(port).ConfigureAwait(false))
            {
                HintWrapper.Show(Lang.Text("Tools.GameLink.Create.NotMcPort"), HintTheme.Error);
                await _CloseRoomAsync().ConfigureAwait(false);
                return false;
            }

            _lobbyCts.Token.ThrowIfCancellationRequested();
            CurrentUserName = username;
            var serverEntity = await _LobbyController.LaunchServerAsync(username, port).ConfigureAwait(false);
            if (serverEntity is null)
            {
                HintWrapper.Show(Lang.Text("Link.Lobby.CreateRoomFailed"), HintTheme.Error);
                await _CloseRoomAsync().ConfigureAwait(false);
                return false;
            }

            _lobbyCts.Token.ThrowIfCancellationRequested();
            CurrentLobbyCode = serverEntity.EasyTier.Lobby.FullCode;
            serverEntity.Server.ServerStopped += _ClientOnServerShutDown;
            serverEntity.Server.PlayerProfilePing += _ServerOnPlayerPing;
            serverEntity.Server.ServerStarted += _ServerOnServerStarted;
            serverEntity.Server.ServerException += _ServerOnServerException;
            serverEntity.EasyTier.EasyTierProcessExisted += _OnEasyTierExited;
            if (serverEntity.EasyTier.HasExited)
                throw new InvalidOperationException("EasyTier exited during room creation.");

            serverEntity.Server.Start();
            _SetState(LobbyState.Connected);
            _isGameWatcherRunnable = true;
            return true;
        }
        catch (OperationCanceledException) when (_lobbyCts.IsCancellationRequested)
        {
            await _CloseRoomAsync().ConfigureAwait(false);
            return false;
        }
        catch (Exception ex)
        {
            LogWrapper.Error(ex, "LobbyService", "Failed to create lobby.");
            HintWrapper.Show(Lang.Text("Link.Lobby.CreateLobbyFailed"), HintTheme.Error);
            await _CloseRoomAsync().ConfigureAwait(false);
            return false;
        }
        finally
        {
            _RoomOperation.Release();
        }
    }

    private static bool CanStartRoom(string username)
    {
        if (_isStopping || Volatile.Read(ref _isLeaving) != 0 || _lobbyCts.IsCancellationRequested ||
            CurrentState is not (LobbyState.Initialized or LobbyState.Discovering))
            return false;

        if (_NotHaveNaid())
        {
            HintWrapper.Show(Lang.Text("Link.Lobby.LoginRequired"), HintTheme.Error);
            return false;
        }

        if (LobbyInfoProvider.IsSelfHosted && !LobbyInfoProvider.IsValidLocalUsername(username))
        {
            HintWrapper.Show(Lang.Text("Tools.GameLink.SelfHosted.InvalidNickname"), HintTheme.Error);
            return false;
        }

        return true;
    }

    private static void _ServerOnServerException(Exception? ex)
    {
        if (ex is null)
        {
            return;
        }

        OnServerException?.Invoke(ex);
    }

    private static void _ServerOnServerStarted(IReadOnlyList<PlayerProfile> profiles)
    {
        LogWrapper.Debug("LobbyService", "Send server started event.");
        OnServerStarted?.Invoke();
        _ServerOnPlayerPing(profiles);
    }

    private static void _ServerOnPlayerPing(IReadOnlyList<PlayerProfile> players)
    {
        _ = _RunInUiAsync(() =>
        {
            if (CurrentState is not (LobbyState.Creating or LobbyState.Connected)) return;

            var currentMachineIds = new HashSet<string>(Players.Select(p => p.MachineId));
            var newMachineIds = new HashSet<string>(players.Select(p => p.MachineId));

            if (currentMachineIds.SetEquals(newMachineIds))
            {
                LogWrapper.Debug("Player list has not changed");
                return; // nothing was changed
            }

            LogWrapper.Debug("LobbyService", "Player list membership has changed, updating UI.");

            var sortedNewPlayers = PlayerListHandler.Sort(players);

            var idsToRemove = currentMachineIds.Except(newMachineIds).ToList();
            if (idsToRemove.Any())
            {
                var playersToRemove = Players.Where(p => idsToRemove.Contains(p.MachineId)).ToList();
                foreach (var player in playersToRemove)
                {
                    Players.Remove(player);
                }
            }

            var idsToAdd = newMachineIds.Except(currentMachineIds).ToList();
            if (idsToAdd.Any())
            {
                var playersToAdd = sortedNewPlayers.Where(p => idsToAdd.Contains(p.MachineId)).ToList();
                foreach (var player in playersToAdd)
                {
                    Players.Add(player);
                }
            }
        });
    }

    /// <summary>
    /// Join an exist lobby.
    /// </summary>
    /// <param name="lobbyCode">Lobby share code.</param>
    /// <param name="username">Current use name.</param>
    public static async Task<bool> JoinLobbyAsync(string lobbyCode, string username)
    {
        if (!LobbyCodeGenerator.TryParse(lobbyCode, out var room))
        {
            HintWrapper.Show(Lang.Text("Link.Lobby.InvalidCodeFormat"), HintTheme.Error);
            return false;
        }

        if (!await _RoomOperation.WaitAsync(0).ConfigureAwait(false)) return false;

        try
        {
            if (!CanStartRoom(username)) return false;

            _SetState(LobbyState.Joining);
            await _discoveringCts.CancelAsync().ConfigureAwait(false);
            CurrentUserName = username;
            CurrentLobbyCode = room.FullCode;

            using var connection = CancellationTokenSource.CreateLinkedTokenSource(_lobbyCts.Token);
            connection.CancelAfter(TimeSpan.FromSeconds(LobbyInfoProvider.IsSelfHosted ? 45 : 300));
            var clientEntity = await _LobbyController
                .LaunchClientAsync(username, room.FullCode, connection.Token).ConfigureAwait(false);
            if (clientEntity is null)
                throw new InvalidOperationException("Failed to start the Scaffolding client.");

            connection.Token.ThrowIfCancellationRequested();
            clientEntity.Client.Heartbeat += _ClientOnHeartbeat;
            clientEntity.Client.ServerShuttedDown += _ClientOnServerShutDown;
            clientEntity.EasyTier.EasyTierProcessExisted += _OnEasyTierExited;
            if (clientEntity.EasyTier.HasExited)
                throw new InvalidOperationException("EasyTier exited during room setup.");

            _SetState(LobbyState.Connected);
            return true;
        }
        catch (OperationCanceledException)
        {
            if (!_lobbyCts.IsCancellationRequested)
                HintWrapper.Show(Lang.Text(LobbyInfoProvider.IsSelfHosted
                    ? "Tools.GameLink.SelfHosted.ConnectionTimeout"
                    : "Link.Lobby.JoinFailed"), HintTheme.Error);
        }
        catch (Exception ex)
        {
            LogWrapper.Error(ex, "LobbyService", "Failed to join lobby.");
            HintWrapper.Show(Lang.Text("Link.Lobby.JoinFailed"), HintTheme.Error);
        }
        finally
        {
            try
            {
                if (CurrentState == LobbyState.Joining)
                    await _CloseRoomAsync().ConfigureAwait(false);
            }
            finally
            {
                _RoomOperation.Release();
            }
        }

        return false;
    }

    private static void _OnEasyTierExited()
    {
        HintWrapper.Show(Lang.Text("Tools.GameLink.SelfHosted.ProcessExited"), HintTheme.Error);
        _ClientOnServerShutDown();
    }

    private static void _ClientOnServerShutDown()
    {
        OnServerShutDown?.Invoke();
    }

    private static void _ClientOnHeartbeat(IReadOnlyList<PlayerProfile> players, long latency)
    {
        _ = _RunInUiAsync(() =>
        {
            if (CurrentState != LobbyState.Connected) return;

            OnClientPing?.Invoke(latency);
            var currentMachineIds = new HashSet<string>(Players.Select(p => p.MachineId));
            var newMachineIds = new HashSet<string>(players.Select(p => p.MachineId));

            if (currentMachineIds.SetEquals(newMachineIds))
            {
                return; // nothing was changed
            }

            LogWrapper.Debug("LobbyService", "Player list membership has changed, updating UI.");

            var sortedNewPlayers = PlayerListHandler.Sort(players);

            var idsToRemove = currentMachineIds.Except(newMachineIds).ToList();
            if (idsToRemove.Any())
            {
                var playersToRemove = Players.Where(p => idsToRemove.Contains(p.MachineId)).ToList();
                foreach (var player in playersToRemove)
                {
                    Players.Remove(player);
                }
            }

            var idsToAdd = newMachineIds.Except(currentMachineIds).ToList();
            if (idsToAdd.Any())
            {
                var playersToAdd = sortedNewPlayers.Where(p => idsToAdd.Contains(p.MachineId)).ToList();
                foreach (var player in playersToAdd)
                {
                    Players.Add(player);
                }
            }

        });
    }


    /// <summary>
    /// Leave from lobby.
    /// </summary>
    public static async Task LeaveLobbyAsync()
    {
        if (_isStopping || CurrentState is not (LobbyState.Creating or LobbyState.Joining or LobbyState.Connected) ||
            Interlocked.Exchange(ref _isLeaving, 1) == 1)
            return;

        try
        {
            await _lobbyCts.CancelAsync().ConfigureAwait(false);
            await _RoomOperation.WaitAsync().ConfigureAwait(false);
            try
            {
                if (CurrentState is LobbyState.Creating or LobbyState.Joining or LobbyState.Connected)
                    await _CloseRoomAsync().ConfigureAwait(false);
            }
            finally
            {
                _RoomOperation.Release();
            }
        }
        finally
        {
            Volatile.Write(ref _isLeaving, 0);
        }
    }

    private static async Task _CloseRoomAsync()
    {
        _SetState(LobbyState.Leaving);
        _isGameWatcherRunnable = false;
        try
        {
            if (_LobbyController.ScfClientEntity is { } client)
            {
                client.Client.Heartbeat -= _ClientOnHeartbeat;
                client.Client.ServerShuttedDown -= _ClientOnServerShutDown;
                client.EasyTier.EasyTierProcessExisted -= _OnEasyTierExited;
            }

            if (_LobbyController.ScfServerEntity is { } server)
            {
                server.Server.ServerStopped -= _ClientOnServerShutDown;
                server.Server.ServerException -= _ServerOnServerException;
                server.Server.PlayerProfilePing -= _ServerOnPlayerPing;
                server.Server.ServerStarted -= _ServerOnServerStarted;
                server.EasyTier.EasyTierProcessExisted -= _OnEasyTierExited;
            }

            await _LobbyController.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogWrapper.Error(ex, "LobbyService", "Failed when leaving lobby.");
        }
        finally
        {
            CurrentLobbyCode = null;
            CurrentUserName = null;
            if (!_isStopping)
            {
                _ = _RunInUiAsync(Players.Clear);
                _lobbyCts.Dispose();
                _lobbyCts = new CancellationTokenSource();
                _discoveringCts.Dispose();
                _discoveringCts = new CancellationTokenSource();
                _SetState(LobbyState.Initialized);
                _ = DiscoverWorldAsync();
            }
        }
    }

    private static void _SetState(LobbyState newState)
    {
        var oldState = CurrentState;
        if (oldState == newState)
        {
            return;
        }

        CurrentState = newState;

        LogWrapper.Info("LobbyService", $"Lobby state changed from {oldState} to {newState}");

        StateChanged?.Invoke(oldState, newState);
    }

    private static void _CheckGameState(object? state)
    {
        if (!_isGameWatcherRunnable)
        {
            return;
        }

        if (_LobbyController.ScfServerEntity is not { } server)
        {
            return;
        }

        LobbyController.IsHostInstanceAvailableAsync(server.EasyTier.MinecraftPort)
            .ContinueWith(async (task) =>
            {
                var isExist = await task.ConfigureAwait(false);
                if (!isExist && _isGameWatcherRunnable && ReferenceEquals(_LobbyController.ScfServerEntity, server))
                {
                    _isGameWatcherRunnable = false;
                    OnUserStopGame?.Invoke();
                }
            });
    }

    private static async Task _RunInUiAsync(Action action)
    {
        if (ApplicationRuntime.GetService<IUiDispatcher>() is { } dispatcher)
            await dispatcher.InvokeAsync(action);
    }
}

/// <summary>
/// Founded minecraft world information.
/// </summary>
/// <param name="Name">World name.</param>
/// <param name="Port">World share port.</param>
public record FoundWorld(string Name, int Port);
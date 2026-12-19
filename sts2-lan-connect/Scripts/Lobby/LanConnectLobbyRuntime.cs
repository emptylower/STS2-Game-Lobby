using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace Sts2LanConnect.Scripts;

internal readonly record struct LanConnectRoomChatSendDecision(
    bool Enabled,
    bool UseV2,
    string LegacyText,
    string DisabledReason);

internal sealed record LanConnectPreparedPlayerNameSnapshot(
    IReadOnlyList<LobbyPlayerNameEntry> Entries,
    IReadOnlySet<ulong> PeerIds);

internal sealed class LanConnectRoomSessionAuthority
{
    private readonly object _sync = new();
    private Action? _afterOptimisticCheckForTests;

    internal Action? AfterOptimisticCheckForTests
    {
        set => Interlocked.Exchange(ref _afterOptimisticCheckForTests, value);
    }

    internal void RunExclusive(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_sync)
        {
            action();
        }
    }

    internal bool TryMutate(
        Func<object?> activeSession,
        object candidateSession,
        Func<bool> candidateIsClosing,
        Action mutation)
    {
        ArgumentNullException.ThrowIfNull(activeSession);
        ArgumentNullException.ThrowIfNull(candidateSession);
        ArgumentNullException.ThrowIfNull(candidateIsClosing);
        ArgumentNullException.ThrowIfNull(mutation);
        if (!IsCurrent(activeSession, candidateSession, candidateIsClosing, requireOpen: true))
        {
            return false;
        }

        Interlocked.Exchange(ref _afterOptimisticCheckForTests, null)?.Invoke();
        lock (_sync)
        {
            if (!IsCurrentUnsafe(activeSession, candidateSession, candidateIsClosing, requireOpen: true))
            {
                return false;
            }
            mutation();
            return true;
        }
    }

    internal bool TryCleanupCurrent(
        Func<object?> activeSession,
        object candidateSession,
        Action cleanup)
    {
        ArgumentNullException.ThrowIfNull(activeSession);
        ArgumentNullException.ThrowIfNull(candidateSession);
        ArgumentNullException.ThrowIfNull(cleanup);
        lock (_sync)
        {
            if (!ReferenceEquals(activeSession(), candidateSession))
            {
                return false;
            }
            cleanup();
            return true;
        }
    }

    internal async Task<bool> SendIfCurrentAsync(
        Func<object?> activeSession,
        object candidateSession,
        Func<bool> candidateIsClosing,
        Func<Task> send)
    {
        Task? sendTask = null;
        bool started = TryMutate(
            activeSession,
            candidateSession,
            candidateIsClosing,
            () => sendTask = send());
        if (!started || sendTask == null)
        {
            return false;
        }

        await sendTask;
        return IsCurrent(activeSession, candidateSession, candidateIsClosing, requireOpen: true);
    }

    private bool IsCurrent(
        Func<object?> activeSession,
        object candidateSession,
        Func<bool> candidateIsClosing,
        bool requireOpen)
    {
        lock (_sync)
        {
            return IsCurrentUnsafe(activeSession, candidateSession, candidateIsClosing, requireOpen);
        }
    }

    private static bool IsCurrentUnsafe(
        Func<object?> activeSession,
        object candidateSession,
        Func<bool> candidateIsClosing,
        bool requireOpen) =>
        ReferenceEquals(activeSession(), candidateSession) &&
        (!requireOpen || !candidateIsClosing());
}

internal sealed class LanConnectLegacyControlEnvelopeOrchestrator(
    LanConnectRoomSessionAuthority authority)
{
    private readonly LanConnectRoomSessionAuthority _authority = authority ??
        throw new ArgumentNullException(nameof(authority));

    internal async Task<bool> ApplyHostedPlayerNameSyncAsync(
        Func<object?> activeSession,
        object candidateSession,
        Func<bool> candidateIsClosing,
        Action upsertDirectory,
        Func<Task> broadcastSnapshot)
    {
        if (!_authority.TryMutate(
                activeSession,
                candidateSession,
                candidateIsClosing,
                upsertDirectory))
        {
            return false;
        }
        return await _authority.SendIfCurrentAsync(
            activeSession,
            candidateSession,
            candidateIsClosing,
            broadcastSnapshot);
    }

    internal bool ApplyJoinedPlayerNameSnapshot<TSnapshot>(
        Func<object?> activeSession,
        object candidateSession,
        Func<bool> candidateIsClosing,
        Func<TSnapshot> prepareSnapshot,
        Action<TSnapshot> replacePeerAndNameDirectory)
    {
        TSnapshot snapshot = prepareSnapshot();
        return _authority.TryMutate(
            activeSession,
            candidateSession,
            candidateIsClosing,
            () => replacePeerAndNameDirectory(snapshot));
    }

    internal bool CleanupCurrentGeneration(
        Func<object?> activeSession,
        object candidateSession,
        Action cleanup) =>
        _authority.TryCleanupCurrent(activeSession, candidateSession, cleanup);
}

internal sealed partial class LanConnectLobbyRuntime :
    Node,
    ILanConnectRoomLifecycle,
    ILanConnectRoomCombatContext
{
    private const string RuntimeName = "Sts2LanConnectLobbyRuntime";
    private const double RestartSubmenuRetryIntervalSeconds = 0.6d;
    private const int RestartContextRetryDelayMs = 250;
    private const int RestartRoomPollDelayMs = 2000;
    private const int RestartOpenSubmenuDebounceMs = 1500;
    private static readonly LanConnectChatFeatureVersions CurrentRoomChatVersions =
        new(1, 1, 1, 1);

    private static class RunBindingCoordinatorHolder
    {
        // The explicit cctor prevents beforefieldinit from resolving sts2 types until first use.
        static RunBindingCoordinatorHolder()
        {
        }

        internal static readonly LanConnectRunBindingCoordinator<SerializableRun> Instance = new(
            LoadRunForBindingCoordinator,
            LanConnectMultiplayerSaveRoomBinding.BuildSaveKey,
            LanConnectConfig.TryGetSaveRoomBinding,
            PersistRunBindingFromCoordinator);
    }

    private HostedRoomSession? _activeSession;
    private HostOriginState? _hostOrigin;
    private readonly LanConnectPendingSaveBindingCoordinator _pendingSaveBindingCoordinator = new(
        LoadPendingSaveBindingTarget,
        PersistPendingSaveBinding,
        GetCurrentRunNetService,
        LanConnectConfig.TryGetSaveRoomBinding);
    private readonly LanConnectCurrentSaveBindingWriter _currentSaveBindingWriter = new(
        LoadCurrentSaveBindingTarget,
        GetCurrentRunNetService,
        LanConnectConfig.TryGetSaveRoomBinding,
        PersistCurrentSaveBinding);
    private JoinedClientSession? _activeClientSession;
    private bool _heartbeatInFlight;
    private double _timeUntilHeartbeat;
    private LanConnectRotatingServerChatPort? _chatOwner;
    private LanConnectServerSwitchCoordinator? _serverSwitchCoordinator;
    private int _lobbyServerContextInitialized;
    private string? _serverChatPlayerNetId;
    private bool _chatEnabled = true;
    private int _chatEnabledRevision;
    private PendingHostRestart? _pendingHostRestart;
    private PendingClientReconnect? _pendingClientReconnect;
    private string? _hostRestartInFlightToken;
    private string? _clientReconnectInFlightToken;
    private double _timeUntilRestartSubmenuAttempt;
    private long _lastRestartSubmenuOpenAtUnixMs;
    private LanConnectItemLinkCapture? _itemLinkCapture;
    private ILanConnectItemLinkCapturePorts? _itemLinkCapturePorts;
    private readonly LanConnectReferenceMode _referenceMode = new();
    private readonly LanConnectReferenceTouchMouseDeduplicator _referenceTouchMouseDedupe = new();
    private static bool _enableItemLinkCaptureOnInstall;
    private bool _itemLinkCaptureRouteOnlyForTests;
    private bool _referenceModeRouteOnlyForTests;
    private bool _referenceModeTestRoomActive;
    private LanConnectDualChatState? _referenceModeTestChat;
    private string? _chatRoomId;
    private string? _chatRoomSessionId;
    private IReadOnlySet<ulong> _joinedRoomPeerIds = new HashSet<ulong>();
    private readonly LanConnectProductionItemResolverContextProvider _combatLocalContextProvider = new();
    private LanConnectRoomCombatReferenceResolver? _combatReferenceResolver;
    private readonly LanConnectRoomSessionAuthority _roomSessionAuthority = new();
    private readonly LanConnectLegacyControlEnvelopeOrchestrator _legacyControlEnvelopeOrchestrator;

    internal LanConnectLobbyRuntime()
    {
        _legacyControlEnvelopeOrchestrator = new(_roomSessionAuthority);
    }

    internal static LanConnectLobbyRuntime? Instance { get; private set; }

    internal bool HasActiveHostedRoom => _activeSession != null;

    internal string? ActiveRoomId => _activeSession?.RoomId ?? _activeClientSession?.RoomId;

    internal bool HasActiveRoomSession => _activeSession != null || _activeClientSession != null;

    string ILanConnectRoomCombatContext.ActiveRoomSessionId =>
        TryGetActiveCombatRoom(out _, out string roomSessionId, out _)
            ? roomSessionId
            : string.Empty;

    bool ILanConnectRoomCombatContext.IsCurrentPeer(string playerNetId) =>
        IsCurrentRoomPeer(playerNetId);

    int ILanConnectRoomCombatContext.PlayerCount =>
        TryGetActiveCombatRoom(out _, out _, out IReadOnlyCollection<ulong> peerIds)
            ? Math.Max(1, peerIds.Count)
            : 1;

    bool ILanConnectRoomCombatContext.TryGetCurrentPeerName(
        string playerNetId,
        out string name)
    {
        name = string.Empty;
        if (!ulong.TryParse(playerNetId, out ulong peerId) || !IsCurrentRoomPeer(playerNetId))
        {
            return false;
        }
        try
        {
            string? directoryName = LanConnectLobbyPlayerNameDirectory.TryGetPlayerName(peerId);
            if (!string.IsNullOrWhiteSpace(directoryName))
            {
                name = directoryName;
                return true;
            }
            INetGameService? netService = _activeSession != null
                ? _activeSession.NetService
                : _activeClientSession?.NetService;
            if (netService == null)
            {
                return false;
            }
            name = PlatformUtil.GetPlayerNameRaw(netService.Platform, peerId);
            return !string.IsNullOrWhiteSpace(name);
        }
        catch
        {
            name = string.Empty;
            return false;
        }
    }

    bool ILanConnectRoomCombatContext.TryResolveLocalPower(
        string modelId,
        out LanConnectLocalPowerReference power) =>
        LanConnectProductionPowerModelResolver.TryResolve(modelId, out power);

    internal int ChatRevision => unchecked((int)Chat.Room.Revision);

    internal LanConnectDualChatState Chat => _referenceModeTestChat ?? _chatOwner?.Current.State ??
        throw new InvalidOperationException("Chat is unavailable before the lobby runtime is ready.");

    internal bool ChatEnabled => _chatEnabled;

    internal int ChatEnabledRevision => _chatEnabledRevision;

    internal event Action? ChatStateChanged;

    internal LanConnectRoomCombatRenderContext GetRoomCombatRenderContext()
    {
        LanConnectItemResolverContext localContext = _combatLocalContextProvider.Current;
        bool freshReady = TryGetActiveCombatRoom(
            out string roomId,
            out string roomSessionId,
            out IReadOnlyCollection<ulong> peerIds);
        string activeRoomSessionId = _activeSession?.RoomSessionId ??
            _activeClientSession?.RoomSessionId ?? string.Empty;
        string peerDirectoryFingerprint = freshReady
            ? BuildCombatPeerDirectoryFingerprint(roomId, peerIds)
            : string.Empty;
        return new LanConnectRoomCombatRenderContext(
            _combatReferenceResolver ??= new LanConnectRoomCombatReferenceResolver(this),
            localContext.Locale,
            localContext.ModFingerprint,
            string.IsNullOrEmpty(roomSessionId) ? activeRoomSessionId : roomSessionId,
            peerDirectoryFingerprint,
            freshReady);
    }

    private bool IsCurrentRoomPeer(string playerNetId)
    {
        if (!ulong.TryParse(playerNetId, out ulong peerId) ||
            !TryGetActiveCombatRoom(out _, out _, out IReadOnlyCollection<ulong> peerIds))
        {
            return false;
        }
        return peerIds.Contains(peerId);
    }

    private bool TryGetActiveCombatRoom(
        out string roomId,
        out string roomSessionId,
        out IReadOnlyCollection<ulong> peerIds)
    {
        roomId = string.Empty;
        roomSessionId = string.Empty;
        peerIds = Array.Empty<ulong>();
        HostedRoomSession? hosted = _activeSession;
        if (hosted != null && !hosted.IsClosing && hosted.NetService.IsConnected)
        {
            roomId = hosted.RoomId;
            roomSessionId = hosted.RoomSessionId;
            if (!IsFreshCombatReady(hosted.ControlClient.LatestRoomChatReady, roomId, roomSessionId))
            {
                return false;
            }
            peerIds = hosted.GetCurrentPeerIds();
            return true;
        }
        JoinedClientSession? joined = _activeClientSession;
        if (joined == null || joined.IsClosing || !joined.NetService.IsConnected)
        {
            return false;
        }
        roomId = joined.RoomId;
        roomSessionId = joined.RoomSessionId;
        if (!IsFreshCombatReady(joined.ControlClient.LatestRoomChatReady, roomId, roomSessionId))
        {
            return false;
        }
        peerIds = _joinedRoomPeerIds.ToArray();
        return true;
    }

    private static bool IsFreshCombatReady(
        LanConnectRoomChatReadyEnvelope? ready,
        string roomId,
        string roomSessionId) =>
        ready != null &&
        MatchesRoomGeneration(ready.RoomId, ready.RoomSessionId, roomId, roomSessionId) &&
        ready.EnabledFeatures.RichContentVersion == 1 &&
        ready.EnabledFeatures.CombatRefVersion == 1;

    private static string BuildCombatPeerDirectoryFingerprint(
        string roomId,
        IEnumerable<ulong> peerIds)
    {
        List<LobbyPlayerNameEntry> names = LanConnectLobbyPlayerNameDirectory.BuildSnapshot(roomId);
        Dictionary<string, string> namesById = names.ToDictionary(
            static entry => entry.PlayerNetId,
            static entry => entry.PlayerName,
            StringComparer.Ordinal);
        return string.Join(
            "\u001e",
            peerIds
                .OrderBy(static peerId => peerId)
                .Select(peerId =>
                {
                    string id = peerId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    namesById.TryGetValue(id, out string? name);
                    string normalizedName = name ?? string.Empty;
                    return $"{id.Length}:{id}:{normalizedName.Length}:{normalizedName}";
                }));
    }

    private sealed record PendingHostRestart(
        string RestartToken,
        string SaveKey,
        string RoomName,
        string? RoomPassword,
        string HostPlayerName,
        long ExpiresAtUnixMs);

    private sealed record PendingClientReconnect(
        string RestartToken,
        string SaveKey,
        string DesiredSavePlayerNetId,
        string? RoomPassword,
        string? HostPlayerName,
        string? RoomName,
        long ExpiresAtUnixMs);

    internal IReadOnlyList<LobbyRoomChatEntry> GetChatMessagesSnapshot()
    {
        string roomId = Chat.ActiveRoomId ?? string.Empty;
        return Chat.Room.Messages.Select(message => new LobbyRoomChatEntry
        {
            RoomId = roomId,
            MessageId = message.MessageId ?? message.ClientMessageId ?? string.Empty,
            SenderName = message.SenderName,
            SenderNetId = message.SenderNetId,
            MessageText = message.Text,
            SentAt = message.SentAt,
            IsLocal = message.IsLocal
        }).ToArray();
    }

    internal string? GetHostedRoomPassword()
    {
        return _activeSession?.Metadata.Password;
    }

    internal NetHostGameService? GetHostNetService()
    {
        return _activeSession?.NetService;
    }

    internal bool IsManagingNetService(INetGameService netService)
    {
        return ReferenceEquals(_activeSession?.NetService, netService);
    }

    internal static void Install(bool enableItemLinkCapture = false)
    {
        _enableItemLinkCaptureOnInstall |= enableItemLinkCapture;
        Callable.From(InstallDeferred).CallDeferred();
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        _timeUntilHeartbeat = 0d;
        _timeUntilRestartSubmenuAttempt = 0d;
        _lastRestartSubmenuOpenAtUnixMs = 0;
        Instance = this;
        if (_itemLinkCaptureRouteOnlyForTests || _referenceModeRouteOnlyForTests)
        {
            return;
        }
        if (_enableItemLinkCaptureOnInstall)
        {
            _itemLinkCapturePorts = new LanConnectGodotItemLinkCapturePorts(this);
            _itemLinkCapture = new LanConnectItemLinkCapture(_itemLinkCapturePorts);
        }
        _chatOwner = new LanConnectRotatingServerChatPort(
            new LanConnectServerChatClient(),
            static () => new LanConnectServerChatClient());
        _chatOwner.StateChanged += OnChatStateChanged;
        _serverSwitchCoordinator = new LanConnectServerSwitchCoordinator(
            this,
            _chatOwner,
            new ConfigServerAddressStore());
        SaveManager.Instance.Saved += OnRunSaved;
        LanConnectSaveDiagnostics.LogNow("runtime_ready");
        LanConnectWireCacheDiagnostics.LogStartupSnapshot();
        Log.Info("sts2_lan_connect lobby runtime ready.");
        // The picker is no longer triggered at runtime startup. It opens only
        // when the user clicks the "游戏大厅" entry on the multiplayer submenu —
        // see Patches.MultiplayerSubmenu.OnLobbyPressed. Verification-phase
        // policy is "always show picker on entry", so there is no auto-connect
        // shortcut here.
    }

    public override void _Process(double delta)
    {
        LanConnectRemoteLobbyPlayerPatches.FlushQueuedRefresh();
        DrivePendingRestartNavigation(delta);
        SynchronizeReferenceMode();
        // 配对屏障超时巡检（入口路径自检之外，由 runtime tick 兜底触发）。
        MegaCrit.Sts2.Core.Multiplayer.Game.INetGameService? sweepService =
            (MegaCrit.Sts2.Core.Multiplayer.Game.INetGameService?)_activeSession?.NetService
            ?? _activeClientSession?.NetService;
        if (sweepService != null)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            LanConnectTailMessageRuntime.Shared.SweepBarrierTimeouts(sweepService, now);
            _activeSession?.SweepExpiredPendingNativeFlows(now);
        }

        if (_activeSession == null)
        {
            return;
        }

        _timeUntilHeartbeat -= delta;
        if (_timeUntilHeartbeat > 0d || _heartbeatInFlight)
        {
            return;
        }

        _heartbeatInFlight = true;
        _timeUntilHeartbeat = Math.Max(3d, _activeSession.HeartbeatIntervalSeconds);
        TaskHelper.RunSafely(SendHeartbeatAsync(_activeSession));
    }

    public override void _Input(InputEvent inputEvent)
    {
        if (_itemLinkCapture == null)
        {
            return;
        }
        if (_itemLinkCaptureRouteOnlyForTests)
        {
            LanConnectItemLinkCaptureInputRoute.TryRoute(
                inputEvent,
                _itemLinkCapture,
                () => GetViewport().SetInputAsHandled());
            return;
        }
        RouteReferenceInput(inputEvent);
    }

    internal LanConnectReferenceModePresentation GetReferenceModePresentation(
        LanConnectChatChannelState expectedState)
    {
        if (!TryGetReferenceModeContext(expectedState, out LanConnectReferenceModeContext context))
        {
            return default;
        }
        bool visible = context.AllowedTargets != LanConnectReferenceTargetKind.None;
        bool hasTargets = visible && _itemLinkCapturePorts?.HasVisibleReferenceTarget(
            context.AllowedTargets) == true;
        bool armed = _referenceMode.State == LanConnectReferenceModeState.Armed &&
                     ReferenceEquals(_referenceMode.ArmedChannelState, expectedState);
        return new LanConnectReferenceModePresentation(
            visible,
            Enabled: visible && (hasTargets || armed),
            armed,
            armed ? "chat.reference.armed_hint" : hasTargets ? string.Empty : "chat.reference.no_targets");
    }

    internal bool ToggleReferenceMode(
        LanConnectChatChannelState expectedState,
        LanConnectReferenceModeSource source)
    {
        if (!TryGetReferenceModeContext(expectedState, out LanConnectReferenceModeContext context) ||
            _itemLinkCapturePorts?.HasVisibleReferenceTarget(context.AllowedTargets) != true &&
            _referenceMode.State == LanConnectReferenceModeState.Idle)
        {
            return false;
        }
        bool changed = _referenceMode.Toggle(context, source);
        if (changed && _referenceMode.State == LanConnectReferenceModeState.Armed)
        {
            ReleaseReferenceInputFocus();
        }
        return changed;
    }

    internal bool CancelReferenceMode(LanConnectReferenceModeExitReason reason) =>
        _referenceMode.Exit(reason);

    private void RouteReferenceInput(InputEvent inputEvent)
    {
        if (_itemLinkCapture is not { } itemLinkCapture)
        {
            return;
        }
        if (inputEvent is InputEventKey key)
        {
            if (LanConnectChatInputRouter.IsReferenceToggle(
                    key.Keycode,
                    key.Pressed,
                    key.Echo,
                    key.AltPressed))
            {
                if (TryGetReferenceModeContext(expectedState: null, out LanConnectReferenceModeContext context) &&
                    ToggleReferenceMode(context.ChannelState, LanConnectReferenceModeSource.KeyboardShortcut))
                {
                    GetViewport().SetInputAsHandled();
                }
                return;
            }
            if (key is { Pressed: true, Echo: false, Keycode: Key.Escape } &&
                CancelReferenceMode(LanConnectReferenceModeExitReason.Canceled))
            {
                GetViewport().SetInputAsHandled();
            }
            return;
        }

        bool isTouch = inputEvent is InputEventScreenTouch { Pressed: true };
        bool isMouse = inputEvent is InputEventMouseButton
        {
            Pressed: true,
            ButtonIndex: MouseButton.Left
        };
        if (!isTouch && !isMouse)
        {
            return;
        }

        Vector2 position = inputEvent switch
        {
            InputEventScreenTouch touch => touch.Position,
            InputEventMouseButton mouse => mouse.GlobalPosition,
            _ => Vector2.Zero
        };
        ulong now = Time.GetTicksMsec();
        if (isMouse && _referenceTouchMouseDedupe.IsSyntheticMouse(position, now))
        {
            if (_referenceTouchMouseDedupe.ConsumeSyntheticMouse)
            {
                GetViewport().SetInputAsHandled();
            }
            return;
        }

        bool directAltClick = inputEvent is InputEventMouseButton { AltPressed: true };
        if (_referenceMode.State == LanConnectReferenceModeState.Idle && !directAltClick)
        {
            return;
        }
        if (!TryGetReferenceModeContext(expectedState: null, out LanConnectReferenceModeContext current))
        {
            return;
        }
        if (_referenceMode.State == LanConnectReferenceModeState.Idle)
        {
            if (_itemLinkCapturePorts?.HasVisibleReferenceTarget(current.AllowedTargets) != true ||
                !_referenceMode.ArmDirect(current))
            {
                return;
            }
            ReleaseReferenceInputFocus();
        }
        else
        {
            _referenceMode.Synchronize(current);
        }
        if (_referenceMode.State != LanConnectReferenceModeState.Armed)
        {
            return;
        }

        long armedGeneration = _referenceMode.ArmedGeneration;
        LanConnectReferenceCaptureResult result = itemLinkCapture.TryCapture(
            new LanConnectReferenceCaptureRequest(
                _referenceMode.Source ?? LanConnectReferenceModeSource.TouchButton,
                isTouch ? LanConnectReferencePointerKind.Touch : LanConnectReferencePointerKind.Mouse,
                Pressed: true,
                position,
                StartingControl: isMouse ? GetViewport().GuiGetHoveredControl() : null,
                armedGeneration));
        bool captured = result.Consumed &&
                        _referenceMode.CaptureSucceeded(
                            armedGeneration,
                            current,
                            result.TargetKind);
        if (!captured)
        {
            _referenceMode.CaptureFailed(armedGeneration, current);
            if (result.Status == LanConnectReferenceCaptureStatus.Unsupported)
            {
                ShowReferenceUnsupportedWarning();
            }
        }
        if (isTouch)
        {
            _referenceTouchMouseDedupe.ObserveTouch(position, now, captured);
        }
        if (captured)
        {
            GetViewport().SetInputAsHandled();
        }
    }

    private bool TryGetReferenceModeContext(
        LanConnectChatChannelState? expectedState,
        out LanConnectReferenceModeContext context)
    {
        context = null!;
        if (_chatOwner == null && _referenceModeTestChat == null)
        {
            return false;
        }
        bool roomActive = HasActiveRoomSession || _referenceModeTestRoomActive;
        LanConnectChatChannelState selected = roomActive &&
                                              Chat.SelectedChannel == LanConnectChatChannel.Room
            ? Chat.Room
            : Chat.Server;
        if (expectedState != null && !ReferenceEquals(expectedState, selected))
        {
            return false;
        }
        LanConnectReferenceTargetKind allowed = LanConnectReferenceTargetKind.None;
        if (LanConnectItemLinkCapture.ItemRefsEnabled(selected.EnabledRichFeatures))
        {
            allowed |= LanConnectReferenceTargetKind.Item;
        }
        if (selected.Channel == LanConnectChatChannel.Room &&
            LanConnectItemLinkCapture.CombatRefsEnabled(selected.EnabledRichFeatures))
        {
            allowed |= LanConnectReferenceTargetKind.Combat;
        }
        bool hasTarget = selected.Presentation == LanConnectServerChatPresentation.Ready &&
                         selected.ChatEnabled;
        context = new LanConnectReferenceModeContext(
            hasTarget,
            selected.Channel,
            selected,
            selected.Channel == LanConnectChatChannel.Room ? _chatRoomId : null,
            selected.Channel == LanConnectChatChannel.Room ? _chatRoomSessionId : null,
            allowed);
        return true;
    }

    private void SynchronizeReferenceMode()
    {
        if (_referenceMode.State != LanConnectReferenceModeState.Armed)
        {
            return;
        }
        if (TryGetReferenceModeContext(expectedState: null, out LanConnectReferenceModeContext context))
        {
            if (_referenceMode.Synchronize(context))
            {
                return;
            }
            if (_itemLinkCapturePorts?.HasVisibleReferenceTarget(context.AllowedTargets) != true)
            {
                _referenceMode.Exit(LanConnectReferenceModeExitReason.CapabilityLost);
            }
        }
        else
        {
            _referenceMode.Exit(LanConnectReferenceModeExitReason.CapabilityLost);
        }
    }

    private void ReleaseReferenceInputFocus()
    {
        ResolveReferencePanel()?.ReleaseDraftFocus();
    }

    private void ShowReferenceUnsupportedWarning()
    {
        ResolveReferencePanel()?.ShowReferenceUnsupportedWarning();
    }

    private LanConnectBasicChatPanel? ResolveReferencePanel()
    {
        try
        {
            if (HasActiveRoomSession)
            {
                return GetTree().Root
                    .GetNodeOrNull<LanConnectRoomChatOverlay>(LanConnectConstants.RoomChatOverlayName)?
                    .ChatPanelForTests;
            }
            LanConnectLobbyOverlay? lobby = LanConnectLobbyOverlay.Instance;
            return GodotObject.IsInstanceValid(lobby) ? lobby.ServerChatPanelForTests : null;
        }
        catch
        {
            return null;
        }
    }

    internal void ConfigureItemLinkCaptureRouteForTests(ILanConnectItemLinkCapturePorts ports)
    {
        _itemLinkCaptureRouteOnlyForTests = true;
        _itemLinkCapture = new LanConnectItemLinkCapture(ports);
    }

    internal void ConfigureReferenceModeRouteForTests(
        ILanConnectItemLinkCapturePorts ports,
        LanConnectDualChatState chat,
        string roomId,
        string roomSessionId)
    {
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentException.ThrowIfNullOrEmpty(roomId);
        ArgumentException.ThrowIfNullOrEmpty(roomSessionId);
        _itemLinkCapturePorts = ports;
        _itemLinkCapture = new LanConnectItemLinkCapture(ports);
        _referenceModeTestChat = chat;
        _referenceModeTestRoomActive = true;
        _chatRoomId = roomId;
        _chatRoomSessionId = roomSessionId;
        _referenceModeRouteOnlyForTests = true;
    }

    public override void _ExitTree()
    {
        ClearHostOrigin();
        _pendingSaveBindingCoordinator.HostedFlowEnded();
        if (_itemLinkCaptureRouteOnlyForTests || _referenceModeRouteOnlyForTests)
        {
            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
            return;
        }
        SaveManager.Instance.Saved -= OnRunSaved;
        Instance = null;
        LanConnectServerSwitchCoordinator? serverSwitchCoordinator = _serverSwitchCoordinator;
        LanConnectRotatingServerChatPort? chatOwner = _chatOwner;
        _serverSwitchCoordinator = null;
        TaskHelper.RunSafely(ShutdownAsync(
            serverSwitchCoordinator,
            chatOwner,
            _activeSession,
            _activeClientSession));

        LanConnectLobbyPlayerNameDirectory.ClearRoom(null);
    }

    internal void RegisterHostOrigin(
        NetHostGameService netService,
        string hostChannel,
        string roomName,
        string? password,
        string gameMode,
        LanConnectSessionProtocolLease? protocolLease = null)
    {
        if (netService == null)
        {
            return;
        }

        if (!LanConnectHostChannels.IsValid(hostChannel))
        {
            GD.Print($"sts2_lan_connect lobby runtime: reject host origin hostChannel='{hostChannel}'");
            return;
        }

        if (!ReferenceEquals(_hostOrigin?.NetService, netService))
        {
            _pendingSaveBindingCoordinator.DifferentHostedRoomWillAttach();
        }

        if (!string.Equals(hostChannel.Trim(), LanConnectHostChannels.Lobby, StringComparison.OrdinalIgnoreCase))
        {
            _pendingSaveBindingCoordinator.AttachJoinedClient();
        }

        LanConnectSessionProtocolLease? existingProtocolLease =
            ReferenceEquals(_hostOrigin?.NetService, netService)
                ? _hostOrigin.TakeProtocolLease()
                : null;
        protocolLease = LanConnectHostOriginProtocolLeaseHandoff.PreserveExistingOwner(
            existingProtocolLease,
            protocolLease);
        ClearHostOrigin();
        _hostOrigin = new HostOriginState(
            netService,
            hostChannel.Trim().ToLowerInvariant(),
            LanConnectConfig.SanitizeRoomName(roomName),
            string.IsNullOrWhiteSpace(password) ? null : LanConnectConfig.SanitizeRoomPassword(password),
            string.IsNullOrWhiteSpace(gameMode) ? LanConnectConstants.DefaultGameMode : gameMode.Trim(),
            protocolLease);

        GD.Print(
            $"sts2_lan_connect lobby runtime: registered host origin channel={_hostOrigin.HostChannel}, roomName='{_hostOrigin.RoomName}'");
    }

    internal void ClearHostOrigin(NetHostGameService? netService = null)
    {
        if (_hostOrigin == null)
        {
            return;
        }

        if (netService != null && !ReferenceEquals(_hostOrigin.NetService, netService))
        {
            return;
        }

        GD.Print($"sts2_lan_connect lobby runtime: cleared host origin channel={_hostOrigin.HostChannel}");
        _hostOrigin.Detach();
        _hostOrigin = null;
    }

    private async Task ShutdownAsync(
        LanConnectServerSwitchCoordinator? serverSwitchCoordinator,
        LanConnectRotatingServerChatPort? chatOwner,
        HostedRoomSession? hostedSession,
        JoinedClientSession? clientSession)
    {
        if (serverSwitchCoordinator != null)
        {
            await serverSwitchCoordinator.DisposeAsync();
        }
        if (hostedSession != null)
        {
            await CloseHostedRoomAsync(hostedSession, suppressErrors: true);
        }
        if (clientSession != null)
        {
            await CloseJoinedClientAsync(clientSession);
        }

        if (ReferenceEquals(_chatOwner, chatOwner))
        {
            _chatOwner = null;
        }
        if (chatOwner != null)
        {
            chatOwner.StateChanged -= OnChatStateChanged;
            await chatOwner.DisposeAsync();
        }
    }

    public void AttachHostedRoom(
        NetHostGameService netService,
        LobbyApiClient apiClient,
        LobbyCreateRoomResponse registration,
        LanConnectHostedRoomMetadata metadata,
        LanConnectSessionProtocolLease protocolLease,
        LanConnectProtocolOffer protocolOffer,
        LanConnectProtocolSelection protocolSelection)
    {
        if (protocolSelection.Profile == LanConnectProtocolProfile.TailV1)
        {
            LanConnectTailMessageRuntime.Shared.BindHost(
                netService,
                protocolOffer,
                protocolSelection);
        }
        _pendingSaveBindingCoordinator.DifferentHostedRoomWillAttach();
        HostedRoomSession? previousHostedSession = null;
        JoinedClientSession? previousClientSession = null;
        string? previousChatRoomId = null;
        string? previousChatRoomSessionId = null;

        HostedRoomSession session = new(
            netService,
            apiClient,
            registration,
            metadata,
            protocolLease,
            protocolOffer,
            protocolSelection);
        session.SetEnvelopeHandler(envelope => OnHostedControlEnvelope(session, envelope));
        session.ControlClient.RoomChatReadyReceived += envelope =>
        {
            if (ReferenceEquals(_activeSession, session))
            {
                TryApplyRoomChatReady(
                    GetChatCoordinator(),
                    envelope,
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        session.ControlClient.RoomChatAckReceived += envelope =>
        {
            if (ReferenceEquals(_activeSession, session))
            {
                TryApplyRoomChatAck(
                    GetChatCoordinator(),
                    envelope,
                    session.NetService.NetId.ToString(),
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        session.ControlClient.RoomChatMessageReceived += envelope =>
        {
            if (ReferenceEquals(_activeSession, session))
            {
                TryApplyRoomChatMessage(
                    GetChatCoordinator(),
                    envelope,
                    session.NetService.NetId.ToString(),
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        session.ControlClient.RoomChatErrorReceived += envelope =>
        {
            if (ReferenceEquals(_activeSession, session))
            {
                TryApplyRoomChatError(
                    GetChatCoordinator(),
                    envelope,
                    session.ControlClient.LatestRoomChatReady,
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        session.ControlClient.RoomChatReviewPendingReceived += envelope =>
        {
            if (ReferenceEquals(_activeSession, session))
            {
                TryApplyRoomChatReviewPending(
                    GetChatCoordinator(),
                    envelope,
                    session.ControlClient.LatestRoomChatReady,
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        session.ControlClient.RoomChatMessagesRedactedReceived += envelope =>
        {
            if (ReferenceEquals(_activeSession, session))
            {
                TryApplyRoomChatMessagesRedacted(
                    GetChatCoordinator(),
                    envelope,
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        BindRoomChatDisconnect(
            session.ControlClient,
            GetChatCoordinator(),
            () => ReferenceEquals(_activeSession, session) && !session.IsClosing);
        _roomSessionAuthority.RunExclusive(() =>
        {
            previousHostedSession = _activeSession;
            previousClientSession = _activeClientSession;
            previousChatRoomId = _chatRoomId;
            previousChatRoomSessionId = _chatRoomSessionId;
            _activeSession = session;
            _joinedRoomPeerIds = new HashSet<ulong>();
            EnterChatRoom(
                registration.RoomId,
                registration.RoomSessionId,
                previousChatRoomId,
                previousChatRoomSessionId,
                () =>
                {
                    if (previousHostedSession != null)
                    {
                        GD.Print($"sts2_lan_connect lobby runtime: replacing existing hosted room {previousHostedSession.RoomId} with {registration.RoomId}");
                        TaskHelper.RunSafely(CloseHostedRoomAsync(previousHostedSession, suppressErrors: true));
                    }
                    if (previousClientSession != null)
                    {
                        TaskHelper.RunSafely(CloseJoinedClientAsync(previousClientSession));
                    }
                });
            LanConnectLobbyPlayerNameDirectory.BeginRoom(registration.RoomId);
            LanConnectLobbyPlayerNameDirectory.Upsert(
                registration.RoomId,
                netService.NetId,
                LanConnectConfig.GetEffectivePlayerDisplayName());
        });
        _timeUntilHeartbeat = 0d;
        GD.Print(
            $"sts2_lan_connect lobby runtime: attached hosted room roomId={registration.RoomId}, roomName='{metadata.RoomName}', source={metadata.PublishSource}, saveKey={(metadata.SaveKey ?? "<none>")}");
        LanConnectSaveDiagnostics.LogNow("attach_hosted_room", $"roomId={registration.RoomId}, publishSource={metadata.PublishSource}, saveKey={(metadata.SaveKey ?? "<none>")}");
        netService.Disconnected += session.OnDisconnected;
        netService.ClientConnected += session.OnClientCountChanged;
        netService.ClientDisconnected += session.OnClientDisconnected;
        RegisterHostOrigin(
            netService,
            LanConnectHostChannels.Lobby,
            metadata.RoomName,
            metadata.Password,
            metadata.GameMode);
        // A keyed intent survives teardown; a keyless first save also requires this exact NetService.
        _pendingSaveBindingCoordinator.AttachHostedRoom(
            metadata.RoomName,
            metadata.Password,
            metadata.GameMode,
            metadata.SaveKey,
            session.ProtocolSelection,
            session.NetService);
        TaskHelper.RunSafely(ConnectHostedControlAsync(session));
        PersistBindingForCurrentSave("attach");
        _pendingHostRestart = null;
    }

    public void AttachJoinedClient(
        NetClientGameService netService,
        LobbyJoinRoomResponse joinResponse,
        LanConnectSessionProtocolLease protocolLease,
        string clientVersion,
        LanConnectProtocolSelection protocolSelection,
        LobbyControlClient? connectedControlClient = null,
        LobbyApiClient? connectedApiClient = null)
    {
        _pendingSaveBindingCoordinator.AttachJoinedClient();
        string? controlChannelId = joinResponse.ConnectionPlan.ControlChannelId;
        if (string.IsNullOrWhiteSpace(controlChannelId))
        {
            GD.Print($"sts2_lan_connect lobby runtime: skip joined client control attach because controlChannelId is missing for roomId={joinResponse.Room.RoomId}");
            return;
        }

        JoinedClientSession? previousClientSession = null;
        string? previousChatRoomId = null;
        string? previousChatRoomSessionId = null;

        JoinedClientSession session = new(
            netService,
            connectedApiClient ?? LobbyApiClient.CreateConfigured(),
            joinResponse.Room.RoomId,
            controlChannelId,
            joinResponse.TicketId,
            netService.NetId.ToString(),
            joinResponse.RoomSessionId,
            protocolLease,
            clientVersion,
            protocolSelection,
            connectedControlClient);
        session.SetEnvelopeHandler(envelope => OnJoinedClientControlEnvelope(session, envelope));
        session.ControlClient.RoomChatReadyReceived += envelope =>
        {
            if (ReferenceEquals(_activeClientSession, session))
            {
                TryApplyRoomChatReady(
                    GetChatCoordinator(),
                    envelope,
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        session.ControlClient.RoomChatAckReceived += envelope =>
        {
            if (ReferenceEquals(_activeClientSession, session))
            {
                TryApplyRoomChatAck(
                    GetChatCoordinator(),
                    envelope,
                    session.PlayerNetId,
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        session.ControlClient.RoomChatMessageReceived += envelope =>
        {
            if (ReferenceEquals(_activeClientSession, session))
            {
                TryApplyRoomChatMessage(
                    GetChatCoordinator(),
                    envelope,
                    session.PlayerNetId,
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        session.ControlClient.RoomChatErrorReceived += envelope =>
        {
            if (ReferenceEquals(_activeClientSession, session))
            {
                TryApplyRoomChatError(
                    GetChatCoordinator(),
                    envelope,
                    session.ControlClient.LatestRoomChatReady,
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        session.ControlClient.RoomChatReviewPendingReceived += envelope =>
        {
            if (ReferenceEquals(_activeClientSession, session))
            {
                TryApplyRoomChatReviewPending(
                    GetChatCoordinator(),
                    envelope,
                    session.ControlClient.LatestRoomChatReady,
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        session.ControlClient.RoomChatMessagesRedactedReceived += envelope =>
        {
            if (ReferenceEquals(_activeClientSession, session))
            {
                TryApplyRoomChatMessagesRedacted(
                    GetChatCoordinator(),
                    envelope,
                    session.RoomId,
                    session.RoomSessionId);
            }
        };
        BindRoomChatDisconnect(
            session.ControlClient,
            GetChatCoordinator(),
            () => ReferenceEquals(_activeClientSession, session) && !session.IsClosing);
        _roomSessionAuthority.RunExclusive(() =>
        {
            previousClientSession = _activeClientSession;
            previousChatRoomId = _chatRoomId;
            previousChatRoomSessionId = _chatRoomSessionId;
            _activeClientSession = session;
            _joinedRoomPeerIds = new HashSet<ulong>();
            EnterChatRoom(
                joinResponse.Room.RoomId,
                joinResponse.RoomSessionId,
                previousChatRoomId,
                previousChatRoomSessionId,
                () =>
                {
                    if (previousClientSession != null)
                    {
                        TaskHelper.RunSafely(CloseJoinedClientAsync(previousClientSession));
                    }
                });
            LanConnectLobbyPlayerNameDirectory.BeginRoom(joinResponse.Room.RoomId);
            LanConnectLobbyPlayerNameDirectory.Upsert(
                joinResponse.Room.RoomId,
                netService.NetId,
                LanConnectConfig.GetEffectivePlayerDisplayName());
            SeedJoinedRoomHostPlayerName(joinResponse.Room.RoomId, joinResponse.Room.HostPlayerName);
        });
        netService.Disconnected += session.OnDisconnected;
        if (connectedControlClient == null)
        {
            TaskHelper.RunSafely(ConnectJoinedClientControlAsync(session));
        }
        else if (ShouldResendPlayerNameSyncAfterAttach(connectedControlClient))
        {
            // tail_v1 预连接控制通道：房主在 attach 之前广播的 snapshot 已被尚未挂 handler 的控制客户端丢弃，
            // 补发一次名字同步，房主 upsert 后会重播权威 snapshot。
            TaskHelper.RunSafely(ResendJoinedClientPlayerNameSyncAsync(session));
        }
        _pendingClientReconnect = null;
    }

    public Task CloseActiveHostedRoomAsync(bool suppressErrors = false)
    {
        HostedRoomSession? session = _activeSession;
        if (session == null)
        {
            return Task.CompletedTask;
        }

        GD.Print($"sts2_lan_connect lobby runtime: closing active hosted room roomId={session.RoomId}");
        LanConnectSaveDiagnostics.LogNow("close_active_hosted_room", $"roomId={session.RoomId}, suppressErrors={suppressErrors}");
        session.NetService.Disconnect(NetError.Quit, now: true);
        return CloseHostedRoomAsync(session, suppressErrors);
    }

    internal async Task CloseActiveRoomAsync(CancellationToken cancellationToken = default)
    {
        HostedRoomSession? hostedSession = _activeSession;
        JoinedClientSession? clientSession = _activeClientSession;
        if (hostedSession != null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hostedSession.NetService.Disconnect(NetError.Quit, now: true);
            await CloseHostedRoomAsync(hostedSession, suppressErrors: false, cancellationToken);
        }

        if (clientSession != null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            clientSession.NetService.Disconnect(NetError.Quit, now: true);
            await CloseJoinedClientAsync(clientSession);
        }
    }

    bool ILanConnectRoomLifecycle.HasActiveRoom => HasActiveRoomSession;

    Task ILanConnectRoomLifecycle.LeaveActiveRoomAsync(CancellationToken cancellationToken) =>
        CloseActiveRoomAsync(cancellationToken);

    private static void InstallDeferred()
    {
        if (Engine.GetMainLoop() is not SceneTree tree || tree.Root == null)
        {
            Callable.From(InstallDeferred).CallDeferred();
            return;
        }

        if (tree.Root.GetNodeOrNull<Node>(RuntimeName) != null)
        {
            return;
        }

        LanConnectLobbyRuntime runtime = new()
        {
            Name = RuntimeName
        };
        tree.Root.AddChild(runtime);
    }

    private async Task SendHeartbeatAsync(HostedRoomSession session)
    {
        try
        {
            await session.ApiClient.SendHeartbeatAsync(session.RoomId, new LobbyHeartbeatRequest
            {
                HostToken = session.HostToken,
                CurrentPlayers = session.GetCurrentPlayers(),
                Status = !session.NetService.IsConnected
                    ? "closed"
                    : RunManager.Instance.IsInProgress
                        ? "starting"
                        : LanConnectConstants.DefaultRoomStatus,
                ConnectedPlayerNetIds = session.GetConnectedPlayerNetIds()
            });
        }
        catch (Exception ex)
        {
            Log.Warn($"sts2_lan_connect lobby heartbeat failed for room {session.RoomId}: {ex.Message}");
        }
        finally
        {
            _heartbeatInFlight = false;
        }
    }

    private async Task ConnectHostedControlAsync(HostedRoomSession session)
    {
        try
        {
            Uri uri = session.ApiClient.BuildHostControlUri(
                session.ControlChannelId,
                session.RoomId,
                session.HostToken,
                session.ProtocolOffer.ClientVersion,
                session.ProtocolSelection.CapabilityDigest);
            GD.Print($"sts2_lan_connect lobby runtime: connecting host control channel roomId={session.RoomId}");
            await session.ControlClient.ConnectHostAsync(
                uri,
                session.RoomId,
                session.ControlChannelId,
                LanConnectConfig.GetEffectivePlayerDisplayName(),
                session.NetService.NetId.ToString(),
                session.RoomSessionId,
                CancellationToken.None);
            GD.Print($"sts2_lan_connect lobby runtime: host control channel connected roomId={session.RoomId}");
        }
        catch (Exception ex)
        {
            Log.Warn($"sts2_lan_connect lobby control channel failed to connect: {ex.Message}");
        }
    }

    private async Task ConnectJoinedClientControlAsync(JoinedClientSession session)
    {
        try
        {
            Uri uri = session.ApiClient.BuildClientControlUri(
                session.ControlChannelId,
                session.RoomId,
                session.TicketId,
                session.ClientVersion,
                session.ProtocolSelection.CapabilityDigest);
            GD.Print($"sts2_lan_connect lobby runtime: connecting client control channel roomId={session.RoomId}");
            await session.ControlClient.ConnectClientAsync(
                uri,
                session.RoomId,
                session.ControlChannelId,
                session.TicketId,
                LanConnectConfig.GetEffectivePlayerDisplayName(),
                session.PlayerNetId,
                session.RoomSessionId,
                CancellationToken.None);
            await session.ControlClient.SendAsync(BuildPlayerNameSyncEnvelope(session.RoomId, session.PlayerNetId), CancellationToken.None);
            GD.Print($"sts2_lan_connect lobby runtime: client control channel connected roomId={session.RoomId}");
        }
        catch (Exception ex)
        {
            Log.Warn($"sts2_lan_connect lobby client control channel failed to connect: {ex.Message}");
        }
    }

    internal static bool ShouldResendPlayerNameSyncAfterAttach(LobbyControlClient? connectedControlClient)
    {
        // 预连接（tail_v1）路径不再走 ConnectJoinedClientControlAsync，也就不会发出 player_name_sync；
        // 房主侧只在收到 sync / binding / peer 连接事件时广播 snapshot，attach 后必须补发一次。
        return connectedControlClient != null;
    }

    private async Task ResendJoinedClientPlayerNameSyncAsync(JoinedClientSession session)
    {
        try
        {
            await session.ControlClient.SendAsync(
                BuildPlayerNameSyncEnvelope(session.RoomId, session.PlayerNetId),
                CancellationToken.None);
            GD.Print($"sts2_lan_connect lobby runtime: resent player name sync on pre-connected control channel roomId={session.RoomId}");
        }
        catch (Exception ex)
        {
            // 名字同步补发失败不阻断加入：权威 snapshot 仍可能在其他事件（peer 连接等）触发时到达。
            Log.Warn($"sts2_lan_connect lobby client player name sync resend failed roomId={session.RoomId}: {ex.Message}");
        }
    }

    // join 响应自带房主名字：attach 时先播种进名字目录，规避预连接控制通道下房主 snapshot 早到被丢弃的竞态；
    // 随后到达的权威 snapshot（ReplaceSnapshot）会整体覆盖，播种值只作兜底。
    internal static void SeedJoinedRoomHostPlayerName(string roomId, string? hostPlayerName)
    {
        JoinedRoomHostNameSeed? seed = BuildJoinedRoomHostNameSeed(hostPlayerName);
        if (seed.HasValue)
        {
            LanConnectLobbyPlayerNameDirectory.Upsert(roomId, seed.Value.HostNetId, seed.Value.HostPlayerName);
        }
    }

    internal static JoinedRoomHostNameSeed? BuildJoinedRoomHostNameSeed(string? hostPlayerName)
    {
        if (string.IsNullOrWhiteSpace(hostPlayerName))
        {
            return null;
        }

        return new JoinedRoomHostNameSeed(LanConnectConstants.EnetHostNetId, hostPlayerName);
    }

    internal readonly record struct JoinedRoomHostNameSeed(ulong HostNetId, string HostPlayerName);

    private async Task CloseHostedRoomAsync(
        HostedRoomSession session,
        bool suppressErrors,
        CancellationToken cancellationToken = default)
    {
        bool beginClose = false;
        _roomSessionAuthority.RunExclusive(() =>
        {
            if (!session.IsClosing)
            {
                session.IsClosing = true;
                beginClose = true;
            }
        });
        if (!beginClose)
        {
            return;
        }

        ClearHostOrigin(session.NetService);
        bool cleared = _legacyControlEnvelopeOrchestrator.CleanupCurrentGeneration(
            () => _activeSession,
            session,
            () =>
            {
                _pendingSaveBindingCoordinator.HostedSessionTornDown();
                _activeSession = null;
                _joinedRoomPeerIds = new HashSet<ulong>();
                LanConnectLobbyPlayerNameDirectory.ClearRoom(session.RoomId);
                LeaveChatRoomIfIdle();
                ResetProtocolProfileIfIdle($"close_hosted_room:{session.RoomId}");
            });
        if (cleared)
        {
            GD.Print($"sts2_lan_connect lobby runtime: hosted room cleared roomId={session.RoomId}");
        }

        GD.Print($"sts2_lan_connect lobby runtime: deleting hosted room roomId={session.RoomId}");
        try
        {
            await session.ApiClient.DeleteRoomAsync(session.RoomId, new LobbyDeleteRoomRequest
            {
                HostToken = session.HostToken
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!suppressErrors)
            {
                Log.Warn($"sts2_lan_connect failed to delete hosted room {session.RoomId}: {ex.Message}");
            }
        }
        finally
        {
            session.Dispose();
        }
    }

    private Task CloseJoinedClientAsync(JoinedClientSession session)
    {
        bool beginClose = false;
        _roomSessionAuthority.RunExclusive(() =>
        {
            if (!session.IsClosing)
            {
                session.IsClosing = true;
                beginClose = true;
            }
        });
        if (!beginClose)
        {
            return Task.CompletedTask;
        }

        session.Dispose();
        _legacyControlEnvelopeOrchestrator.CleanupCurrentGeneration(
            () => _activeClientSession,
            session,
            () =>
            {
                _activeClientSession = null;
                _joinedRoomPeerIds = new HashSet<ulong>();
                LanConnectLobbyPlayerNameDirectory.ClearRoom(session.RoomId);
                LeaveChatRoomIfIdle();
                ResetProtocolProfileIfIdle($"close_joined_client:{session.RoomId}");
            });
        return Task.CompletedTask;
    }

    private void ResetProtocolProfileIfIdle(string source)
    {
        // Session-owned protocol leases reset themselves during session disposal.
    }

    internal Task SendRoomChatMessageAsync(string messageText) =>
        SendChatTextAsync(LanConnectChatChannel.Room, messageText);

    internal Task SendChatTextAsync(
        LanConnectChatChannel channel,
        string messageText,
        CancellationToken cancellationToken = default)
    {
        LanConnectLobbyRuntimeChatCoordinator coordinator = GetChatCoordinator();
        if (channel == LanConnectChatChannel.Server)
        {
            return coordinator.SendServerAsync(messageText, cancellationToken);
        }

        if (!_chatEnabled || !coordinator.State.Room.ChatEnabled)
        {
            throw new InvalidOperationException("Room chat is disabled.");
        }

        return SendRoomChatTextCoreAsync(coordinator, messageText, cancellationToken);
    }

    internal Task SendChatAsync(
        LanConnectChatChannel channel,
        LanConnectChatContent content,
        CancellationToken cancellationToken = default) =>
        SendChatAsync(channel, content, Guid.NewGuid().ToString("D"), cancellationToken);

    internal Task SendChatAsync(
        LanConnectChatChannel channel,
        LanConnectChatContent content,
        string clientMessageId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrEmpty(clientMessageId);
        LanConnectLobbyRuntimeChatCoordinator coordinator = GetChatCoordinator();
        if (channel == LanConnectChatChannel.Server)
        {
            return coordinator.SendServerAsync(content, clientMessageId, cancellationToken);
        }
        if (!_chatEnabled || !coordinator.State.Room.ChatEnabled)
        {
            throw new InvalidOperationException("Room chat is disabled.");
        }
        return SendRoomChatContentCoreAsync(coordinator, content, clientMessageId, cancellationToken);
    }

    internal static LanConnectRoomChatSendDecision DecideRoomChatSend(
        LanConnectChatContent content,
        LanConnectRoomChatReadyEnvelope? ready,
        string roomId,
        string roomSessionId,
        string? senderName = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        LanConnectChatContent canonical;
        try
        {
            canonical = LanConnectRoomChatSessionContext.Canonicalize(
                content,
                CurrentRoomChatVersions,
                roomSessionId);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return new LanConnectRoomChatSendDecision(false, false, string.Empty, exception.Message);
        }
        bool pureText = canonical.Segments.Count == 1 &&
                        canonical.Segments[0] is LanConnectTextSegment;
        if (ready == null)
        {
            return pureText
                ? new LanConnectRoomChatSendDecision(
                    true,
                    false,
                    ((LanConnectTextSegment)canonical.Segments[0]).Text,
                    string.Empty)
                : new LanConnectRoomChatSendDecision(
                    false,
                    false,
                    string.Empty,
                    "Room rich chat ready has not been received.");
        }
        if (string.IsNullOrEmpty(roomId) ||
            string.IsNullOrEmpty(roomSessionId) ||
            !string.Equals(ready.RoomId, roomId, StringComparison.Ordinal) ||
            !string.Equals(ready.RoomSessionId, roomSessionId, StringComparison.Ordinal))
        {
            return new LanConnectRoomChatSendDecision(
                false,
                false,
                string.Empty,
                "Room rich chat ready does not match the active room session.");
        }
        if (!LanConnectRoomChatSessionContext.ContentMatches(canonical, roomSessionId))
        {
            return new LanConnectRoomChatSendDecision(
                false,
                false,
                string.Empty,
                "Combat references do not match the active room session.");
        }
        try
        {
            canonical = LanConnectRoomChatSessionContext.Canonicalize(
                content,
                ready.EnabledFeatures,
                roomSessionId);
            if (!LanConnectChatFeatureResolver.SupportsContent(canonical, ready.EnabledFeatures))
            {
                return new LanConnectRoomChatSendDecision(
                    false,
                    false,
                    string.Empty,
                    "Room content is not supported by the active feature set.");
            }
            LanConnectServerChatProtocol.AssertRoomBudget(
                canonical,
                roomId,
                roomSessionId,
                senderName ?? LanConnectConfig.GetEffectivePlayerDisplayName());
            return new LanConnectRoomChatSendDecision(true, true, string.Empty, string.Empty);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return new LanConnectRoomChatSendDecision(false, false, string.Empty, exception.Message);
        }
    }

    private async Task SendRoomChatTextCoreAsync(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        string messageText,
        CancellationToken cancellationToken,
        string? clientMessageId = null)
    {
        string normalizedMessage = NormalizeChatMessage(messageText);
        if (string.IsNullOrWhiteSpace(normalizedMessage))
        {
            return;
        }

        string senderName = LanConnectConfig.GetEffectivePlayerDisplayName();
        string? senderNetId = _activeSession?.NetService.NetId.ToString() ?? _activeClientSession?.PlayerNetId;
        DateTimeOffset sentAt = DateTimeOffset.UtcNow;
        string messageId = clientMessageId ?? Guid.NewGuid().ToString("N");
        coordinator.BeginRoomPending(messageId, senderName, senderNetId, normalizedMessage, sentAt);
        try
        {
            await SendLegacyRoomChatEnvelopeAsync(
                messageId,
                senderName,
                normalizedMessage,
                sentAt,
                cancellationToken);
            coordinator.ConfirmRoomSend(messageId);
        }
        catch (Exception ex)
        {
            coordinator.FailRoomSend(messageId, "send_failed", ex.Message);
            throw;
        }
    }

    private async Task SendRoomChatContentCoreAsync(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        LanConnectChatContent content,
        string clientMessageId,
        CancellationToken cancellationToken)
    {
        LobbyControlClient controlClient = _activeSession?.ControlClient ??
            _activeClientSession?.ControlClient ??
            throw new InvalidOperationException("No active room control channel is available.");
        string roomId = _activeSession?.RoomId ?? _activeClientSession?.RoomId ?? string.Empty;
        string roomSessionId = _activeSession?.RoomSessionId ?? _activeClientSession?.RoomSessionId ?? string.Empty;
        LanConnectRoomChatSendDecision decision = DecideRoomChatSend(
            content,
            controlClient.LatestRoomChatReady,
            roomId,
            roomSessionId);
        if (!decision.Enabled)
        {
            throw new InvalidOperationException(decision.DisabledReason);
        }
        if (!decision.UseV2)
        {
            await SendRoomChatTextCoreAsync(
                coordinator,
                decision.LegacyText,
                cancellationToken,
                clientMessageId);
            return;
        }

        LanConnectChatContent canonical = LanConnectRoomChatSessionContext.Canonicalize(
            content,
            controlClient.LatestRoomChatReady!.EnabledFeatures,
            roomSessionId);
        string senderName = LanConnectConfig.GetEffectivePlayerDisplayName();
        string? senderNetId = _activeSession?.NetService.NetId.ToString() ?? _activeClientSession?.PlayerNetId;
        DateTimeOffset sentAt = DateTimeOffset.UtcNow;
        coordinator.BeginRoomPending(clientMessageId, senderName, senderNetId, canonical, sentAt);
        try
        {
            await controlClient.SendRoomChatV2Async(new LanConnectRoomChatV2Envelope
            {
                ClientMessageId = clientMessageId,
                RoomId = roomId,
                RoomSessionId = roomSessionId,
                Content = canonical
            }, cancellationToken);
        }
        catch (Exception exception)
        {
            coordinator.FailRoomSend(clientMessageId, "send_failed", exception.Message);
            throw;
        }
    }

    internal Task ConnectServerChatAsync(
        Uri lobbyBaseUri,
        string playerNetId,
        string playerName,
        CancellationToken cancellationToken = default) =>
        GetChatCoordinator().ConnectServerAsync(lobbyBaseUri, playerNetId, playerName, cancellationToken);

    internal Task RetryServerChatAsync(
        string clientMessageId,
        CancellationToken cancellationToken = default) =>
        GetChatCoordinator().RetryServerAsync(clientMessageId, cancellationToken);

    internal Task RetryRoomChatAsync(
        string clientMessageId,
        CancellationToken cancellationToken = default)
    {
        LanConnectLobbyRuntimeChatCoordinator coordinator = GetChatCoordinator();
        LobbyControlClient controlClient = _activeSession?.ControlClient ??
            _activeClientSession?.ControlClient ??
            throw new InvalidOperationException("No active room control channel is available.");
        string roomId = _activeSession?.RoomId ?? _activeClientSession?.RoomId ?? string.Empty;
        string roomSessionId = _activeSession?.RoomSessionId ?? _activeClientSession?.RoomSessionId ?? string.Empty;
        return RetryRoomChatAsync(
            coordinator,
            controlClient,
            roomId,
            roomSessionId,
            clientMessageId,
            cancellationToken);
    }

    internal static Task RetryRoomChatAsync(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        LobbyControlClient controlClient,
        string roomId,
        string roomSessionId,
        string clientMessageId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(controlClient);
        if (string.IsNullOrEmpty(roomId) || string.IsNullOrEmpty(roomSessionId))
        {
            throw new InvalidOperationException("The active room session is unavailable.");
        }
        LanConnectRoomChatReadyEnvelope ready = controlClient.LatestRoomChatReady ??
            throw new InvalidOperationException("Room rich chat ready has not been received.");
        if (!string.Equals(ready.RoomId, roomId, StringComparison.Ordinal) ||
            !string.Equals(ready.RoomSessionId, roomSessionId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Room rich chat ready does not match the active room session.");
        }

        return coordinator.RetryRoomAsync(
            clientMessageId,
            (content, retryClientMessageId, token) => controlClient.SendRoomChatV2Async(
                new LanConnectRoomChatV2Envelope
                {
                    ClientMessageId = retryClientMessageId,
                    RoomId = roomId,
                    RoomSessionId = roomSessionId,
                    Content = content
                },
                token),
            cancellationToken);
    }

    internal static void BindRoomChatDisconnect(
        LobbyControlClient controlClient,
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        Func<bool> shouldMarkDisconnected)
    {
        ArgumentNullException.ThrowIfNull(controlClient);
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(shouldMarkDisconnected);
        controlClient.Disconnected += () =>
        {
            if (shouldMarkDisconnected())
            {
                coordinator.SetRoomRichFeatures(new LanConnectChatFeatureVersions());
                coordinator.MarkRoomDisconnected();
            }
        };
    }

    internal Task StopServerChatAsync(CancellationToken cancellationToken = default) =>
        GetChatCoordinator().StopServerAsync(cancellationToken);

    internal async Task SwitchLobbyServerAsync(
        string baseUrl,
        CancellationToken cancellationToken = default)
    {
        LanConnectServerSwitchCoordinator coordinator = _serverSwitchCoordinator ??
            throw new InvalidOperationException("Server switching is unavailable before the lobby runtime is ready.");
        await coordinator.SwitchAsync(
            baseUrl,
            ResolveCurrentPlayerNetId(),
            LanConnectConfig.GetEffectivePlayerDisplayName(),
            cancellationToken);
        Interlocked.Exchange(ref _lobbyServerContextInitialized, 1);
    }

    internal async Task<LanConnectServerContextLease> SwitchLobbyServerWithContextAsync(
        string baseUrl,
        CancellationToken cancellationToken = default)
    {
        LanConnectServerSwitchCoordinator coordinator = _serverSwitchCoordinator ??
            throw new InvalidOperationException("Server switching is unavailable before the lobby runtime is ready.");
        LanConnectServerContextLease context = await coordinator.SwitchWithContextAsync(
            baseUrl,
            ResolveCurrentPlayerNetId(),
            LanConnectConfig.GetEffectivePlayerDisplayName(),
            cancellationToken);
        if (!context.Token.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _lobbyServerContextInitialized, 1);
        }
        return context;
    }

    internal LanConnectServerContextLease AcquireCurrentServerContext() =>
        (_serverSwitchCoordinator ??
            throw new InvalidOperationException("Server switching is unavailable before the lobby runtime is ready."))
        .AcquireCurrentServerContext();

    internal bool IsLobbyServerSwitchInProgress => _serverSwitchCoordinator?.IsSwitchInProgress == true;

    internal bool IsLobbyServerContextInitialized =>
        Volatile.Read(ref _lobbyServerContextInitialized) != 0;

    private async Task SendLegacyRoomChatEnvelopeAsync(
        string messageId,
        string senderName,
        string messageText,
        DateTimeOffset sentAt,
        CancellationToken cancellationToken)
    {
        if (_activeSession != null)
        {
            LobbyControlEnvelope envelope = CreateHostedRoomChatEnvelope(
                _activeSession.RoomId,
                _activeSession.ControlChannelId,
                senderName,
                _activeSession.NetService.NetId.ToString(),
                messageId,
                messageText,
                sentAt);
            await _activeSession.ControlClient.SendAsync(envelope, cancellationToken);
            return;
        }

        if (_activeClientSession != null)
        {
            LobbyControlEnvelope envelope = CreateJoinedRoomChatEnvelope(
                _activeClientSession.RoomId,
                _activeClientSession.ControlChannelId,
                _activeClientSession.TicketId,
                senderName,
                _activeClientSession.PlayerNetId,
                messageId,
                messageText,
                sentAt);
            await _activeClientSession.ControlClient.SendAsync(envelope, cancellationToken);
            return;
        }

        throw new InvalidOperationException("No active lobby room session for chat.");
    }

    internal LanConnectLobbyKickTarget CaptureKickTarget(
        string targetPlayerNetId,
        string targetPlayerName)
    {
        HostedRoomSession? session = _activeSession;
        return session?.CaptureKickTarget(targetPlayerNetId, targetPlayerName)
            ?? new LanConnectLobbyKickTarget(
                targetPlayerNetId.Trim(),
                null,
                targetPlayerName,
                0);
    }

    internal Func<Action, bool> CreateKickDisconnectAction(LanConnectLobbyKickTarget target)
    {
        HostedRoomSession? capturedSession = _activeSession;
        return disconnect =>
        {
            bool disconnected = false;
            return capturedSession != null
                && _roomSessionAuthority.TryMutate(
                    () => _activeSession,
                    capturedSession,
                    () => capturedSession.IsClosing,
                    () => disconnected = capturedSession.TryRunKickDisconnectIfCurrent(
                        target,
                        disconnect))
                && disconnected;
        };
    }

    internal async Task<LanConnectLobbyKickResult> SendKickPlayerAsync(
        LanConnectLobbyKickTarget target)
    {
        HostedRoomSession? session = _activeSession;
        if (session == null)
        {
            return new(
                false,
                false,
                false,
                "no_hosted_room",
                "当前没有可管理的托管房间。");
        }

        return await LanConnectLobbyKickCompatibility.SendOrRemoveLocallyAsync(
            session.KickPlayerResultSupported,
            target.OccupantName,
            async () =>
            {
                string requestId = Guid.NewGuid().ToString("N");
                TaskCompletionSource<LobbyControlEnvelope> completion =
                    session.BeginKickRequest(requestId);
                try
                {
                    await session.ControlClient.SendAsync(
                        BuildKickPlayerEnvelope(session.RoomId, target, requestId),
                        CancellationToken.None);

                    LobbyControlEnvelope response =
                        await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    return LanConnectLobbyKickResult.FromResponse(
                        target,
                        response.Accepted == true,
                        response.PlayerNetId,
                        response.BindingId,
                        response.Reason,
                        response.Message);
                }
                catch (TimeoutException)
                {
                    Log.Warn(
                        $"sts2_lan_connect kick rejected locally: confirmation timed out "
                        + $"playerNetId={target.PlayerNetId} bindingId={target.BindingId ?? "<legacy>"}");
                    return new(
                        false,
                        false,
                        false,
                        "confirmation_timeout",
                        "大厅服务未确认移出请求，请刷新列表后重试。");
                }
                catch (Exception ex)
                {
                    Log.Warn(
                        $"sts2_lan_connect kick rejected locally: send failed "
                        + $"playerNetId={target.PlayerNetId} error={ex.Message}");
                    return new(
                        false,
                        false,
                        false,
                        "send_failed",
                        "移出请求发送失败，请稍后重试。");
                }
                finally
                {
                    session.ForgetKickRequest(requestId);
                }
            });
    }

    internal async Task SendRoomSettingsAsync(bool chatEnabled)
    {
        if (_activeSession == null)
        {
            return;
        }

        ApplyRoomChatEnabled(chatEnabled);
        await _activeSession.ControlClient.SendAsync(new LobbyControlEnvelope
        {
            Type = "room_settings",
            RoomId = _activeSession.RoomId,
            ChatEnabled = chatEnabled,
        }, CancellationToken.None);
    }

    internal async Task<bool> StartHostedRunRestartAsync()
    {
        HostedRoomSession? session = _activeSession;
        if (session == null)
        {
            LanConnectPopupUtil.ShowInfo("当前没有可重开的托管房间。");
            return false;
        }

        if (_hostRestartInFlightToken != null)
        {
            LanConnectPopupUtil.ShowInfo("已经在执行重开流程，请稍候。");
            return false;
        }

        if (!SaveManager.Instance.HasMultiplayerRunSave)
        {
            LanConnectPopupUtil.ShowInfo("当前没有多人续局存档，无法执行重开。");
            return false;
        }

        if (!LanConnectMultiplayerSaveRoomBinding.TryLoadCurrentMultiplayerRun(out SerializableRun? run, out string failureReason) || run == null)
        {
            LanConnectPopupUtil.ShowInfo($"读取多人续局存档失败：{failureReason}");
            return false;
        }

        string restartToken = Guid.NewGuid().ToString("N");
        PendingHostRestart pending = new(
            restartToken,
            LanConnectMultiplayerSaveRoomBinding.BuildSaveKey(run),
            session.Metadata.RoomName,
            session.Metadata.Password,
            LanConnectConfig.GetEffectivePlayerDisplayName(),
            DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeMilliseconds());
        _pendingHostRestart = pending;
        _hostRestartInFlightToken = restartToken;

        try
        {
            await RunBindingCoordinatorHolder.Instance.ExecuteHostedRestartAsync(
                run,
                session.BoundSaveKey,
                session.Metadata.RoomName,
                session.Metadata.Password,
                session.Metadata.GameMode,
                session.ProtocolSelection,
                () => _pendingSaveBindingCoordinator.CompleteActivePersist(pending.SaveKey),
                async () =>
                {
                    await session.ControlClient.SendAsync(new LobbyControlEnvelope
                    {
                        Type = "restart_prepare",
                        RoomId = session.RoomId,
                        ControlChannelId = session.ControlChannelId,
                        Role = "host",
                        SaveKey = pending.SaveKey,
                        RestartToken = pending.RestartToken,
                        ExpiresAtUnixMs = pending.ExpiresAtUnixMs,
                        HostPlayerName = pending.HostPlayerName,
                        RoomName = pending.RoomName,
                        RoomPassword = pending.RoomPassword
                    }, CancellationToken.None);

                    LanConnectPopupUtil.ShowInfo("已通知队友准备自动重连。\n正在返回主菜单并重开当前多人续局...");
                    _timeUntilRestartSubmenuAttempt = 0d;
                    await Task.Delay(200);
                },
                () => NGame.Instance?.ReturnToMainMenu()
                    ?? Task.FromException(new InvalidOperationException("NGame instance is unavailable.")));
            return true;
        }
        catch (Exception ex)
        {
            _pendingHostRestart = null;
            LanConnectPopupUtil.ShowInfo($"重开流程启动失败：{ex.Message}");
            return false;
        }
        finally
        {
            if (_hostRestartInFlightToken == restartToken)
            {
                _hostRestartInFlightToken = null;
            }
        }
    }

    internal void OnMainMenuReady(NMainMenu mainMenu)
    {
        if (_pendingHostRestart == null && _pendingClientReconnect == null)
        {
            return;
        }

        LanConnectMultiplayerSaveCompatibility.TryClearStaleRunNetServiceForRestart();
        Callable.From(() =>
        {
            TryOpenMultiplayerSubmenu(mainMenu, "main_menu_ready");
        }).CallDeferred();
    }

    internal void OnMultiplayerSubmenuReady(NMultiplayerSubmenu submenu)
    {
        if (_pendingHostRestart != null)
        {
            TaskHelper.RunSafely(TryStartPendingHostRestartAsync(submenu, _pendingHostRestart));
            return;
        }

        if (_pendingClientReconnect != null)
        {
            TaskHelper.RunSafely(TryStartPendingClientReconnectAsync(submenu, _pendingClientReconnect));
        }
    }

    internal IReadOnlyCollection<ulong> GetHostedRoomPeerIds()
    {
        return _activeSession?.ConnectedPeerIds ?? (IReadOnlyCollection<ulong>)Array.Empty<ulong>();
    }

    private void BroadcastHostedPlayerNameSnapshot(HostedRoomSession session)
    {
        TaskHelper.RunSafely(SendHostedPlayerNameSnapshotAsync(session));
    }

    private async Task SendHostedPlayerNameSnapshotAsync(HostedRoomSession session)
    {
        try
        {
            await _roomSessionAuthority.SendIfCurrentAsync(
                () => _activeSession,
                session,
                () => session.IsClosing || !session.ControlClient.IsConnected,
                () => session.ControlClient.SendAsync(
                    BuildPlayerNameSnapshotEnvelope(session.RoomId, session.GetCurrentPeerIds()),
                    CancellationToken.None));
        }
        catch (Exception ex)
        {
            Log.Warn($"sts2_lan_connect failed to refresh player name snapshot for room {session.RoomId}: {ex.Message}");
        }
    }

    private void OnRunSaved()
    {
        LanConnectSaveDiagnostics.LogNow("save_event:before_persist");
        LanConnectSaveEventGuard.Run(
            "save_event",
            () => PersistBindingForCurrentSave("save_event"),
            message => Log.Warn(message));
        LanConnectSaveDiagnostics.LogNow("save_event:after_persist");
    }

    private void PersistBindingForCurrentSave(string source)
    {
        HostedRoomSession? session = _activeSession;
        if (session != null && !session.IsClosing)
        {
            LanConnectCurrentSaveBindingWriter.PersistOutcome outcome = _currentSaveBindingWriter.Persist(
                new LanConnectCurrentSaveBindingWriter.BindingTarget(
                    session.NetService,
                    session.IsClosing,
                    session.BoundSaveKey,
                    session.Metadata.RoomName,
                    session.Metadata.Password,
                    session.Metadata.GameMode,
                    LanConnectHostChannels.Lobby,
                    session.ProtocolSelection,
                    saveKey =>
                    {
                        session.BoundSaveKey = saveKey;
                        _pendingSaveBindingCoordinator.CompleteActivePersist(saveKey);
                    }),
                source);
            LogCurrentSaveBindingOutcome(outcome, session.BoundSaveKey, source, "hosted_room");
            return;
        }

        LanConnectPendingSaveBindingCoordinator.PendingPersistResult pendingResult =
            _pendingSaveBindingCoordinator.PersistForCurrentSave(source);
        if (pendingResult != LanConnectPendingSaveBindingCoordinator.PendingPersistResult.NoIntent)
        {
            if (pendingResult == LanConnectPendingSaveBindingCoordinator.PendingPersistResult.SaveUnavailable)
            {
                GD.Print($"sts2_lan_connect lobby runtime: skip pending lobby binding persist source={source}, reason=current_save_unavailable");
            }
            else if (pendingResult == LanConnectPendingSaveBindingCoordinator.PendingPersistResult.RefusedDifferentSave)
            {
                GD.Print(
                    $"sts2_lan_connect lobby runtime: discard pending lobby binding because saveKey changed source={source}");
            }
            else if (pendingResult == LanConnectPendingSaveBindingCoordinator.PendingPersistResult.RefusedDifferentNetService)
            {
                GD.Print(
                    $"sts2_lan_connect lobby runtime: discard keyless pending binding because host NetService changed source={source}");
            }
            else if (pendingResult == LanConnectPendingSaveBindingCoordinator.PendingPersistResult.RefusedExplicitLanBinding)
            {
                GD.Print(
                    $"sts2_lan_connect lobby runtime: refuse pending lobby binding over an explicit LAN origin source={source}");
            }
            else if (pendingResult == LanConnectPendingSaveBindingCoordinator.PendingPersistResult.SkippedByPersistence)
            {
                GD.Print(
                    $"sts2_lan_connect lobby runtime: pending lobby binding was not persisted source={source}; keeping pending intent");
            }
            return;
        }

        if (session != null)
        {
            return;
        }

        HostOriginState? origin = _hostOrigin;
        if (origin == null)
        {
            return;
        }

        if (origin.NetService.Type != NetGameType.Host)
        {
            return;
        }

        string roomName = string.IsNullOrWhiteSpace(origin.RoomName)
            ? "LAN 联机房间"
            : origin.RoomName;
        LanConnectCurrentSaveBindingWriter.PersistOutcome originOutcome = _currentSaveBindingWriter.Persist(
            new LanConnectCurrentSaveBindingWriter.BindingTarget(
                origin.NetService,
                IsClosing: false,
                origin.SaveKey,
                roomName,
                origin.Password,
                origin.GameMode,
                origin.HostChannel,
                origin.ProtocolLease?.Selection,
                saveKey =>
                {
                    origin.SaveKey = saveKey;
                    origin.HasPersisted = true;
                }),
            source);
        LogCurrentSaveBindingOutcome(originOutcome, origin.SaveKey, source, "host_origin");
    }

    private static void LogCurrentSaveBindingOutcome(
        LanConnectCurrentSaveBindingWriter.PersistOutcome outcome,
        string? expectedSaveKey,
        string source,
        string target)
    {
        switch (outcome.Result)
        {
            case LanConnectCurrentSaveBindingWriter.PersistResult.Persisted:
                return;
            case LanConnectCurrentSaveBindingWriter.PersistResult.SaveUnavailable:
                GD.Print(
                    $"sts2_lan_connect lobby runtime: skip save binding persist source={source}, target={target}, reason={outcome.FailureReason}");
                return;
            case LanConnectCurrentSaveBindingWriter.PersistResult.SkippedByPersistence:
                GD.Print(
                    $"sts2_lan_connect lobby runtime: save binding persistence reported no write source={source}, target={target}, actualSaveKey={outcome.SaveKey}");
                return;
            case LanConnectCurrentSaveBindingWriter.PersistResult.RefusedClosing:
                GD.Print(
                    $"sts2_lan_connect lobby runtime: skip save binding persist source={source}, target={target}, reason=session_closing");
                return;
            case LanConnectCurrentSaveBindingWriter.PersistResult.RefusedDifferentSave:
                GD.Print(
                    $"sts2_lan_connect lobby runtime: refuse save binding persist source={source}, target={target}, reason=save_key_mismatch, expected={expectedSaveKey}, actual={outcome.SaveKey}");
                return;
            case LanConnectCurrentSaveBindingWriter.PersistResult.RefusedDifferentNetService:
                GD.Print(
                    $"sts2_lan_connect lobby runtime: refuse save binding persist source={source}, target={target}, reason=net_service_mismatch, actualSaveKey={outcome.SaveKey}");
                return;
            case LanConnectCurrentSaveBindingWriter.PersistResult.RefusedExplicitLanBinding:
                GD.Print(
                    $"sts2_lan_connect lobby runtime: refuse keyless save binding persist source={source}, target={target}, reason=explicit_lan_binding, actualSaveKey={outcome.SaveKey}");
                return;
        }
    }

    private static LanConnectCurrentSaveBindingWriter.LoadResult LoadCurrentSaveBindingTarget()
    {
        if (!LanConnectMultiplayerSaveRoomBinding.TryLoadCurrentMultiplayerRun(
                out SerializableRun? run,
                out string failureReason)
            || run == null)
        {
            return new LanConnectCurrentSaveBindingWriter.LoadResult(
                false,
                null,
                null,
                failureReason);
        }

        return new LanConnectCurrentSaveBindingWriter.LoadResult(
            true,
            LanConnectMultiplayerSaveRoomBinding.BuildSaveKey(run),
            run,
            string.Empty);
    }

    private static object? GetCurrentRunNetService() => RunManager.Instance.NetService;

    private static bool PersistCurrentSaveBinding(
        LanConnectCurrentSaveBindingWriter.LoadedSave loadedSave,
        LanConnectCurrentSaveBindingWriter.PersistenceRequest request)
    {
        if (loadedSave.Value is not SerializableRun run)
        {
            throw new InvalidOperationException("Current save binding target is not a SerializableRun.");
        }

        string actualSaveKey = LanConnectMultiplayerSaveRoomBinding.BuildSaveKey(run);
        if (!string.Equals(actualSaveKey, loadedSave.SaveKey, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Current save binding key changed: expected={loadedSave.SaveKey}, actual={actualSaveKey}.");
        }

        return LanConnectMultiplayerSaveRoomBinding.PersistHostBinding(
            run,
            request.RoomName,
            request.Password,
            request.GameMode,
            request.HostChannel,
            request.Source,
            request.FrozenSelection);
    }

    private static LanConnectPendingSaveBindingCoordinator.LoadedSave? LoadPendingSaveBindingTarget()
    {
        if (!LanConnectMultiplayerSaveRoomBinding.TryLoadCurrentMultiplayerRun(
                out SerializableRun? run,
                out string failureReason)
            || run == null)
        {
            GD.Print($"sts2_lan_connect lobby runtime: pending save load failed reason={failureReason}");
            return null;
        }

        return new LanConnectPendingSaveBindingCoordinator.LoadedSave(
            LanConnectMultiplayerSaveRoomBinding.BuildSaveKey(run),
            run);
    }

    private static LanConnectRunBindingCoordinator<SerializableRun>.LoadResult LoadRunForBindingCoordinator()
    {
        bool success = LanConnectMultiplayerSaveRoomBinding.TryLoadCurrentMultiplayerRun(
            out SerializableRun? run,
            out string failureReason);
        return new LanConnectRunBindingCoordinator<SerializableRun>.LoadResult(success, run, failureReason);
    }

    private static bool PersistRunBindingFromCoordinator(
        SerializableRun run,
        LanConnectRunBindingCoordinator<SerializableRun>.BindingWrite write)
    {
        string actualSaveKey = LanConnectMultiplayerSaveRoomBinding.BuildSaveKey(run);
        if (!string.Equals(actualSaveKey, write.SaveKey, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Hosted restart binding saveKey changed: expected={write.SaveKey}, actual={actualSaveKey}.");
        }

        return LanConnectMultiplayerSaveRoomBinding.PersistHostBinding(
            run,
            write.RoomName,
            write.Password,
            write.GameMode,
            write.HostChannel,
            write.Source,
            write.FrozenSelection);
    }

    private static bool PersistPendingSaveBinding(
        LanConnectPendingSaveBindingCoordinator.LoadedSave loadedSave,
        LanConnectPendingSaveBindingCoordinator.PersistenceRequest request)
    {
        if (loadedSave.Value is not SerializableRun run)
        {
            throw new InvalidOperationException("Pending save binding target is not a SerializableRun.");
        }

        return LanConnectMultiplayerSaveRoomBinding.PersistHostBinding(
            run,
            request.RoomName,
            request.Password,
            request.GameMode,
            request.HostChannel,
            request.Source,
            request.FrozenSelection);
    }

    private async void OnHostedControlEnvelope(HostedRoomSession session, LobbyControlEnvelope envelope)
    {
        switch (envelope.Type)
        {
            case "connected":
                session.KickPlayerResultSupported = envelope.KickPlayerResultSupported == true;
                break;
            case "player_control_binding":
                if (!string.IsNullOrWhiteSpace(envelope.PlayerNetId) &&
                    !string.IsNullOrWhiteSpace(envelope.BindingId))
                {
                    if (!session.RememberKickBinding(envelope.PlayerNetId, envelope.BindingId))
                    {
                        Log.Warn(
                            $"sts2_lan_connect kick binding cache full; ignored playerNetId={envelope.PlayerNetId}");
                    }
                    if (session.ProtocolSelection.Profile == LanConnectProtocolProfile.TailV1
                        && ulong.TryParse(envelope.PlayerNetId, out ulong nativePeerId)
                        && !string.IsNullOrWhiteSpace(envelope.ProtocolFlowNonce))
                    {
                        try
                        {
                            byte[] flowNonce = LanConnectSidecarFrameCodec.ParseFlowNonce(envelope.ProtocolFlowNonce);
                            // peerNativeBusTypeId 缺失/越界 ⇒ 与 nonce 非法同一处理分支（拒绝绑定，不默默继续）。
                            int peerNativeBusTypeId = envelope.PeerNativeBusTypeId
                                ?? throw new InvalidDataException(
                                    "Control envelope is missing peerNativeBusTypeId for the native flow binding.");
                            if (peerNativeBusTypeId is < 0 or > 255)
                            {
                                throw new InvalidDataException(
                                    $"Control envelope peerNativeBusTypeId {peerNativeBusTypeId} is outside 0..255.");
                            }

                            LanConnectNativeFlowBindingDecision bindingDecision =
                                session.ObserveNativeControlBinding(nativePeerId, flowNonce, peerNativeBusTypeId);
                            if (bindingDecision.IsReplacementFlow && bindingDecision.ConnectedGeneration is > 0)
                            {
                                LanConnectTailMessageRuntime.Shared.QueueReplacementHostNativeFlow(
                                    session.NetService,
                                    nativePeerId,
                                    flowNonce,
                                    peerNativeBusTypeId);
                                Log.Info(
                                    $"sts2_lan_connect tail: queued replacement native flow for peer {nativePeerId} " +
                                    $"(preparedGen={bindingDecision.PreparedGeneration}, activeConnectedGen={bindingDecision.ConnectedGeneration}).");
                            }
                            else
                            {
                                LanConnectTailMessageRuntime.Shared.PrepareHostNativeFlow(
                                    session.NetService,
                                    nativePeerId,
                                    flowNonce,
                                    peerNativeBusTypeId);
                                if (bindingDecision.ShouldActivateNow)
                                {
                                    LanConnectTailMessageRuntime.Shared.ActivateHostNativeFlow(
                                        session.NetService,
                                        nativePeerId);
                                }
                            }
                        }
                        catch (Exception exception) when (exception is InvalidDataException or LanConnectProtocolException)
                        {
                            Log.Warn(
                                $"sts2_lan_connect rejected or failed native control binding for playerNetId={envelope.PlayerNetId}: {exception.Message}");
                        }
                    }
                    if (TryApplyAuthenticatedPlayerName(
                            session.RoomId,
                            envelope.PlayerNetId,
                            envelope.PlayerName))
                    {
                        BroadcastHostedPlayerNameSnapshot(session);
                    }
                    else
                    {
                        LanConnectRemoteLobbyPlayerPatches.QueueRefreshAll();
                    }
                }

                break;
            case "kick_player_result":
                if (!string.IsNullOrWhiteSpace(envelope.KickRequestId))
                {
                    session.CompleteKickRequest(envelope.KickRequestId, envelope);
                }
                break;
            case "player_name_sync":
                if (!ulong.TryParse(envelope.PlayerNetId, out ulong playerNetId) || string.IsNullOrWhiteSpace(envelope.PlayerName))
                {
                    return;
                }

                try
                {
                    await _legacyControlEnvelopeOrchestrator.ApplyHostedPlayerNameSyncAsync(
                        () => _activeSession,
                        session,
                        () => session.IsClosing,
                        () => LanConnectLobbyPlayerNameDirectory.Upsert(
                            session.RoomId,
                            playerNetId,
                            envelope.PlayerName),
                        () => session.ControlClient.SendAsync(
                            BuildPlayerNameSnapshotEnvelope(session.RoomId, session.GetCurrentPeerIds()),
                            CancellationToken.None));
                }
                catch (Exception ex)
                {
                    Log.Warn($"sts2_lan_connect failed to broadcast player name snapshot for room {session.RoomId}: {ex.Message}");
                }

                break;
            case "room_chat":
                TryMutateHostedControlSession(
                    session,
                    () => TryAppendRemoteChatMessage(session.RoomId, envelope));
                break;
            case "room_settings":
                if (envelope.ChatEnabled.HasValue)
                {
                    TryMutateHostedControlSession(
                        session,
                        () => ApplyRoomChatEnabled(envelope.ChatEnabled.Value));
                }

                break;
            case "player_kicked":
                TryMutateHostedControlSession(
                    session,
                    () => AppendChatMessage(session.RoomId, $"system-kick-{Guid.NewGuid():N}",
                        "系统", null,
                        $"玩家 {envelope.TargetPlayerName ?? envelope.TargetPlayerNetId} 已被移出房间。",
                        DateTimeOffset.UtcNow, isLocal: false));
                break;
        }
    }

    private void OnJoinedClientControlEnvelope(JoinedClientSession session, LobbyControlEnvelope envelope)
    {
        switch (envelope.Type)
        {
            case "player_name_snapshot":
            {
                _legacyControlEnvelopeOrchestrator.ApplyJoinedPlayerNameSnapshot(
                    () => _activeClientSession,
                    session,
                    () => session.IsClosing,
                    () => PrepareJoinedPlayerNameSnapshot(envelope.PlayerNames),
                    snapshot =>
                    {
                        LanConnectLobbyPlayerNameDirectory.ReplaceSnapshot(session.RoomId, snapshot.Entries);
                        _joinedRoomPeerIds = snapshot.PeerIds;
                    });
                break;
            }
            case "player_name_sync":
                if (ulong.TryParse(envelope.PlayerNetId, out ulong playerNetId) && !string.IsNullOrWhiteSpace(envelope.PlayerName))
                {
                    TryMutateJoinedControlSession(
                        session,
                        () => LanConnectLobbyPlayerNameDirectory.Upsert(
                            session.RoomId,
                            playerNetId,
                            envelope.PlayerName));
                }

                break;
            case "room_chat":
                TryMutateJoinedControlSession(
                    session,
                    () => TryAppendRemoteChatMessage(session.RoomId, envelope));
                break;
            case "kicked":
                TryMutateJoinedControlSession(
                    session,
                    () =>
                    {
                        Log.Info($"sts2_lan_connect: kicked from room {session.RoomId}, reason={envelope.Reason}");
                        // Disconnect ENet FIRST so the game doesn't show "主机离开了游戏"
                        try
                        {
                            session.NetService.Disconnect(MegaCrit.Sts2.Core.Entities.Multiplayer.NetError.Quit, now: true);
                        }
                        catch (Exception ex)
                        {
                            Log.Warn($"sts2_lan_connect: kicked ENet disconnect failed: {ex.Message}");
                        }

                        TaskHelper.RunSafely(CloseJoinedClientAsync(session));
                        LanConnectPopupUtil.ShowInfo(envelope.Message ?? "你已被房主移出房间。");
                    });
                break;
            case "room_settings":
                if (envelope.ChatEnabled.HasValue)
                {
                    TryMutateJoinedControlSession(
                        session,
                        () => ApplyRoomChatEnabled(envelope.ChatEnabled.Value));
                }

                break;
            case "player_kicked":
                TryMutateJoinedControlSession(
                    session,
                    () => AppendChatMessage(session.RoomId, $"system-kick-{Guid.NewGuid():N}",
                        "系统", null,
                        $"玩家 {envelope.TargetPlayerName ?? envelope.TargetPlayerNetId} 已被移出房间。",
                        DateTimeOffset.UtcNow, isLocal: false));
                break;
            case "restart_prepare":
                TryMutateJoinedControlSession(
                    session,
                    () => TaskHelper.RunSafely(HandleRestartPrepareAsync(session, envelope)));
                break;
        }
    }

    private bool TryMutateHostedControlSession(HostedRoomSession session, Action mutation) =>
        _roomSessionAuthority.TryMutate(
            () => _activeSession,
            session,
            () => session.IsClosing,
            mutation);

    private bool TryMutateJoinedControlSession(JoinedClientSession session, Action mutation) =>
        _roomSessionAuthority.TryMutate(
            () => _activeClientSession,
            session,
            () => session.IsClosing,
            mutation);

    private async Task TryStartPendingHostRestartAsync(NMultiplayerSubmenu submenu, PendingHostRestart pending)
    {
        if (_pendingHostRestart?.RestartToken != pending.RestartToken)
        {
            return;
        }

        if (_hostRestartInFlightToken == pending.RestartToken)
        {
            return;
        }

        _hostRestartInFlightToken = pending.RestartToken;
        try
        {
            if (!SaveManager.Instance.HasMultiplayerRunSave)
            {
                _pendingHostRestart = null;
                LanConnectPopupUtil.ShowInfo("多人续局存档不存在，无法自动重开。");
                return;
            }

            while (_pendingHostRestart?.RestartToken == pending.RestartToken
                && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() <= pending.ExpiresAtUnixMs)
            {
                if (LanConnectMultiplayerSaveCompatibility.TryStartLoadedRunAsLanHostFromSubmenu(submenu))
                {
                    _pendingHostRestart = null;
                    LanConnectPopupUtil.ShowInfo("正在自动重开多人续局，房间会在载入页自动恢复。");
                    return;
                }

                await Task.Delay(RestartContextRetryDelayMs);
            }

            if (_pendingHostRestart?.RestartToken == pending.RestartToken)
            {
                _pendingHostRestart = null;
                LanConnectPopupUtil.ShowInfo("自动重开等待超时，请手动在多人页面点击“载入”。");
            }
        }
        finally
        {
            if (_hostRestartInFlightToken == pending.RestartToken)
            {
                _hostRestartInFlightToken = null;
            }
        }
    }

    private async Task HandleRestartPrepareAsync(JoinedClientSession session, LobbyControlEnvelope envelope)
    {
        if (string.IsNullOrWhiteSpace(envelope.RestartToken) ||
            string.IsNullOrWhiteSpace(envelope.SaveKey) ||
            !envelope.ExpiresAtUnixMs.HasValue ||
            string.IsNullOrWhiteSpace(session.PlayerNetId))
        {
            return;
        }

        PendingClientReconnect pending = new(
            envelope.RestartToken.Trim(),
            envelope.SaveKey.Trim(),
            session.PlayerNetId.Trim(),
            string.IsNullOrWhiteSpace(envelope.RoomPassword) ? null : envelope.RoomPassword,
            string.IsNullOrWhiteSpace(envelope.HostPlayerName) ? null : envelope.HostPlayerName.Trim(),
            string.IsNullOrWhiteSpace(envelope.RoomName) ? null : envelope.RoomName.Trim(),
            envelope.ExpiresAtUnixMs.Value);
        if (_pendingClientReconnect?.RestartToken == pending.RestartToken)
        {
            return;
        }

        _pendingClientReconnect = pending;
        _timeUntilRestartSubmenuAttempt = 0d;
        GD.Print($"sts2_lan_connect restart_prepare: queued auto reconnect saveKey={pending.SaveKey}, desiredNetId={pending.DesiredSavePlayerNetId}");
        LanConnectPopupUtil.ShowInfo(
            $"房主正在重开一局。\n正在准备自动重连：{pending.RoomName ?? "续局房间"}");

        try
        {
            session.NetService.Disconnect(NetError.Quit, now: true);
        }
        catch (Exception ex)
        {
            Log.Warn($"sts2_lan_connect restart_prepare: client disconnect failed: {ex.Message}");
        }

        await CloseJoinedClientAsync(session);
        GD.Print("sts2_lan_connect restart_prepare: waiting for game to return to main menu after disconnect.");
    }

    private async Task TryStartPendingClientReconnectAsync(NMultiplayerSubmenu submenu, PendingClientReconnect pending)
    {
        if (_pendingClientReconnect?.RestartToken != pending.RestartToken)
        {
            return;
        }

        if (_clientReconnectInFlightToken == pending.RestartToken)
        {
            return;
        }

        _clientReconnectInFlightToken = pending.RestartToken;
        try
        {
            while (_pendingClientReconnect?.RestartToken == pending.RestartToken
                && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() <= pending.ExpiresAtUnixMs)
            {
                if (!LanConnectMultiplayerSaveCompatibility.TryResolveMultiplayerSubmenuContext(submenu, out Control? loadingOverlay, out NSubmenuStack? stack)
                    || loadingOverlay == null
                    || stack == null)
                {
                    await Task.Delay(RestartContextRetryDelayMs);
                    continue;
                }

                try
                {
                    using LobbyApiClient apiClient = LobbyApiClient.CreateConfigured();
                    IReadOnlyList<LobbyRoomSummary> rooms = await apiClient.GetRoomsAsync();
                    LobbyRoomSummary? room = FindRestartTargetRoom(rooms, pending);
                    if (room == null)
                    {
                        await Task.Delay(RestartRoomPollDelayMs);
                        continue;
                    }

                    LanConnectModPreflightCoordinator coordinator = new(
                        new LanConnectModPreflightApiPorts(
                            apiClient,
                            (decisionRoom, response, token) =>
                                LanConnectModPreflightDecisionPrompt.ShowAsync(
                                    submenu,
                                    decisionRoom,
                                    response,
                                    token,
                                    pending.DesiredSavePlayerNetId)));
                    LanConnectModPreflightJoinResult preflightJoin = await coordinator.JoinAsync(
                        LanConnectModPreflightJoinRequest.CreateCurrent(
                            room,
                            pending.RoomPassword,
                            pending.DesiredSavePlayerNetId,
                            pending.DesiredSavePlayerNetId));
                    if (preflightJoin.Outcome != LanConnectModPreflightJoinOutcome.TicketIssued ||
                        preflightJoin.JoinResponse == null)
                    {
                        _pendingClientReconnect = null;
                        if (preflightJoin.ProtocolFailure != null)
                        {
                            LanConnectProtocolUiMessages.Present(preflightJoin.ProtocolFailure);
                            return;
                        }
                        if (preflightJoin.Outcome == LanConnectModPreflightJoinOutcome.RestartScheduled)
                        {
                            return;
                        }
                        string message = preflightJoin.Outcome == LanConnectModPreflightJoinOutcome.GameVersionMismatch
                            ? preflightJoin.Message ?? "游戏版本不匹配，已停止自动重连。"
                            : "自动重连前发现 gameplay MOD 差异，请在游戏大厅中手动处理后重新加入。";
                        LanConnectPopupUtil.ShowInfo(message);
                        return;
                    }

                    LobbyJoinRoomResponse joinResponse = preflightJoin.JoinResponse;
                    LobbyJoinAttemptResult joinResult = await LanConnectLobbyJoinFlow.JoinAsync(
                        stack,
                        loadingOverlay,
                        joinResponse,
                        pending.DesiredSavePlayerNetId,
                        CancellationToken.None);
                    if (joinResult.Joined)
                    {
                        _pendingClientReconnect = null;
                        LanConnectPopupUtil.ShowInfo("已自动重新加入房间。");
                        return;
                    }

                    if (joinResult.ProtocolFailure != null)
                    {
                        _pendingClientReconnect = null;
                        LanConnectProtocolUiMessages.Present(joinResult.ProtocolFailure);
                        return;
                    }

                    Log.Warn(
                        $"sts2_lan_connect restart_rejoin: join attempt failed roomId={room.RoomId}, reason={(string.IsNullOrWhiteSpace(joinResult.FailureMessage) ? "<none>" : joinResult.FailureMessage)}");
                    await Task.Delay(RestartRoomPollDelayMs);
                }
                catch (LobbyServiceException ex) when (string.Equals(ex.Code, "room_not_found", StringComparison.Ordinal))
                {
                    await Task.Delay(RestartRoomPollDelayMs);
                }
                catch (Exception ex)
                {
                    Log.Warn($"sts2_lan_connect restart_rejoin: attempt failed: {ex.Message}");
                    await Task.Delay(RestartRoomPollDelayMs);
                }
            }

            if (_pendingClientReconnect?.RestartToken == pending.RestartToken)
            {
                _pendingClientReconnect = null;
                LanConnectPopupUtil.ShowInfo("等待房主重开超时。请稍后手动从“游戏大厅”重新加入。");
            }
        }
        finally
        {
            if (_clientReconnectInFlightToken == pending.RestartToken)
            {
                _clientReconnectInFlightToken = null;
            }
        }
    }

    private void DrivePendingRestartNavigation(double delta)
    {
        if (_pendingHostRestart == null && _pendingClientReconnect == null)
        {
            return;
        }

        if (_activeSession != null || _activeClientSession != null)
        {
            return;
        }

        if (_hostRestartInFlightToken != null || _clientReconnectInFlightToken != null)
        {
            return;
        }

        _timeUntilRestartSubmenuAttempt -= delta;
        if (_timeUntilRestartSubmenuAttempt > 0d)
        {
            return;
        }

        _timeUntilRestartSubmenuAttempt = RestartSubmenuRetryIntervalSeconds;
        NMainMenu? mainMenu = FindMainMenuNode();
        if (mainMenu == null)
        {
            return;
        }

        TryOpenMultiplayerSubmenu(mainMenu, "runtime_drive");
    }

    private void TryOpenMultiplayerSubmenu(NMainMenu mainMenu, string source)
    {
        if (!GodotObject.IsInstanceValid(mainMenu) || !mainMenu.IsInsideTree())
        {
            return;
        }

        if (_pendingHostRestart == null && _pendingClientReconnect == null)
        {
            return;
        }

        if (_hostRestartInFlightToken != null || _clientReconnectInFlightToken != null)
        {
            return;
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - _lastRestartSubmenuOpenAtUnixMs < RestartOpenSubmenuDebounceMs)
        {
            return;
        }

        try
        {
            _lastRestartSubmenuOpenAtUnixMs = now;
            mainMenu.OpenMultiplayerSubmenu();
            GD.Print($"sts2_lan_connect restart_nav: open multiplayer submenu source={source}");
            Callable.From(() => ResumePendingRestartFromCachedSubmenu(mainMenu, source)).CallDeferred();
        }
        catch (Exception ex)
        {
            Log.Warn($"sts2_lan_connect restart_nav: failed to open multiplayer submenu source={source}: {ex.Message}");
        }
    }

    private void ResumePendingRestartFromCachedSubmenu(NMainMenu mainMenu, string source)
    {
        if (_pendingHostRestart == null && _pendingClientReconnect == null)
        {
            return;
        }

        NMultiplayerSubmenu? submenu = FindNodeByType<NMultiplayerSubmenu>(mainMenu);
        if (submenu == null || !GodotObject.IsInstanceValid(submenu) || !submenu.IsInsideTree())
        {
            return;
        }

        GD.Print($"sts2_lan_connect restart_nav: resume pending restart from multiplayer submenu source={source}");
        OnMultiplayerSubmenuReady(submenu);
    }

    private NMainMenu? FindMainMenuNode()
    {
        SceneTree? tree = GetTree();
        if (tree?.Root == null)
        {
            return null;
        }

        return FindNodeByType<NMainMenu>(tree.Root);
    }

    private static T? FindNodeByType<T>(Node node) where T : class
    {
        if (node is T target)
        {
            return target;
        }

        foreach (Node child in node.GetChildren())
        {
            T? found = FindNodeByType<T>(child);
            if (found != null)
            {
                return found;
            }
        }

        return null;
    }

    private static LobbyRoomSummary? FindRestartTargetRoom(IReadOnlyList<LobbyRoomSummary> rooms, PendingClientReconnect pending)
    {
        IEnumerable<LobbyRoomSummary> matches = rooms.Where(room =>
            string.Equals(room.SavedRun?.SaveKey, pending.SaveKey, StringComparison.Ordinal));
        if (!string.IsNullOrWhiteSpace(pending.HostPlayerName))
        {
            matches = matches.Where(room =>
                string.Equals(room.HostPlayerName, pending.HostPlayerName, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(pending.RoomName))
        {
            matches = matches.Where(room =>
                string.Equals(room.RoomName, pending.RoomName, StringComparison.Ordinal));
        }

        return matches
            .OrderByDescending(room => room.LastHeartbeatAt)
            .FirstOrDefault();
    }

    private void TryAppendRemoteChatMessage(string roomId, LobbyControlEnvelope envelope)
    {
        string normalizedMessage = NormalizeChatMessage(envelope.MessageText);
        if (string.IsNullOrWhiteSpace(normalizedMessage))
        {
            return;
        }

        string senderName = string.IsNullOrWhiteSpace(envelope.PlayerName) ? "Unknown" : envelope.PlayerName.Trim();
        string messageId = string.IsNullOrWhiteSpace(envelope.MessageId) ? Guid.NewGuid().ToString("N") : envelope.MessageId.Trim();
        DateTimeOffset sentAt = envelope.SentAtUnixMs.HasValue
            ? DateTimeOffset.FromUnixTimeMilliseconds(envelope.SentAtUnixMs.Value)
            : DateTimeOffset.UtcNow;
        GetChatCoordinator().AppendRoomConfirmed(
            roomId,
            messageId,
            senderName,
            envelope.PlayerNetId,
            normalizedMessage,
            sentAt,
            isLocal: false);
    }

    private void EnterChatRoom(
        string roomId,
        string? roomSessionId,
        string? previousRoomId,
        string? previousRoomSessionId,
        Action closePreviousSession)
    {
        _referenceMode.Exit(LanConnectReferenceModeExitReason.RoomChanged);
        RebindRoomGeneration(
            GetChatCoordinator(),
            roomId,
            roomSessionId ?? string.Empty,
            previousRoomId,
            previousRoomSessionId,
            closePreviousSession);
        _chatRoomId = roomId;
        _chatRoomSessionId = roomSessionId ?? string.Empty;
        ApplyRoomChatEnabled(true);
        GetChatCoordinator().AppendRoomConfirmed(
            roomId,
            $"system-{Guid.NewGuid():N}",
            "房间聊天",
            null,
            "已连接房间聊天。",
            DateTimeOffset.UtcNow,
            isLocal: false);
    }

    internal static void RebindRoomGeneration(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        string roomId,
        string roomSessionId,
        string? previousRoomId,
        string? previousRoomSessionId,
        Action closePreviousSession)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentException.ThrowIfNullOrEmpty(roomId);
        ArgumentNullException.ThrowIfNull(closePreviousSession);
        closePreviousSession();
        EnterRoomGeneration(
            coordinator,
            roomId,
            roomSessionId,
            previousRoomId,
            previousRoomSessionId);
    }

    internal static void EnterRoomGeneration(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        string roomId,
        string roomSessionId,
        string? currentRoomId,
        string? currentRoomSessionId)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentException.ThrowIfNullOrEmpty(roomId);
        bool sameGeneration = !string.IsNullOrEmpty(roomSessionId) &&
            string.Equals(roomId, currentRoomId, StringComparison.Ordinal) &&
            string.Equals(roomSessionId, currentRoomSessionId, StringComparison.Ordinal);
        if (!sameGeneration)
        {
            coordinator.LeaveRoom();
            coordinator.EnterRoom(roomId);
        }
        coordinator.SetRoomRichFeatures(new LanConnectChatFeatureVersions());
    }

    internal static bool TryApplyRoomChatReady(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        LanConnectRoomChatReadyEnvelope envelope,
        string roomId,
        string roomSessionId,
        Action<string>? warningSink = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(envelope);
        if (!MatchesRoomGeneration(envelope.RoomId, envelope.RoomSessionId, roomId, roomSessionId))
        {
            WarnIgnoredRoomChatEnvelope("room_chat_ready", warningSink);
            return false;
        }

        coordinator.SetRoomRichFeatures(envelope.EnabledFeatures);
        return true;
    }

    internal static bool TryApplyRoomChatAck(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        LanConnectRoomChatAckEnvelope envelope,
        string localSenderId,
        string roomId,
        string roomSessionId,
        Action<string>? warningSink = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(envelope);
        if (!MatchesRoomMessageGeneration(envelope.Message, roomId, roomSessionId))
        {
            WarnIgnoredRoomChatEnvelope("room_chat_ack", warningSink);
            return false;
        }

        coordinator.ApplyRoomAck(envelope, localSenderId);
        return true;
    }

    internal static bool TryApplyRoomChatMessage(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        LanConnectRoomChatMessageEnvelope envelope,
        string localSenderId,
        string roomId,
        string roomSessionId,
        Action<string>? warningSink = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(envelope);
        if (!MatchesRoomMessageGeneration(envelope.Message, roomId, roomSessionId))
        {
            WarnIgnoredRoomChatEnvelope("room_chat_message", warningSink);
            return false;
        }

        coordinator.ApplyRoomMessage(envelope, localSenderId);
        return true;
    }

    internal static bool TryApplyRoomChatError(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        LanConnectRoomChatErrorEnvelope envelope,
        LanConnectRoomChatReadyEnvelope? ready,
        string roomId,
        string roomSessionId,
        Action<string>? warningSink = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(envelope);
        if (ready == null ||
            !MatchesRoomGeneration(ready.RoomId, ready.RoomSessionId, roomId, roomSessionId))
        {
            WarnIgnoredRoomChatEnvelope("room_chat_error", warningSink);
            return false;
        }

        coordinator.ApplyRoomError(envelope);
        return true;
    }

    internal static bool TryApplyRoomChatReviewPending(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        LanConnectRoomChatReviewPendingEnvelope envelope,
        LanConnectRoomChatReadyEnvelope? ready,
        string roomId,
        string roomSessionId,
        Action<string>? warningSink = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(envelope);
        // The review-pending frame carries no room identifiers of its own; like room_chat_error
        // it is scoped by the active ready generation on this control connection.
        if (ready == null ||
            !MatchesRoomGeneration(ready.RoomId, ready.RoomSessionId, roomId, roomSessionId))
        {
            WarnIgnoredRoomChatEnvelope("room_chat_review_pending", warningSink);
            return false;
        }

        coordinator.ApplyRoomReviewPending(envelope);
        return true;
    }

    internal static bool TryApplyRoomChatMessagesRedacted(
        LanConnectLobbyRuntimeChatCoordinator coordinator,
        LanConnectRoomChatMessagesRedactedEnvelope envelope,
        string roomId,
        string roomSessionId,
        Action<string>? warningSink = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(envelope);
        if (!MatchesRoomGeneration(envelope.RoomId, envelope.RoomSessionId, roomId, roomSessionId))
        {
            WarnIgnoredRoomChatEnvelope("room_chat_messages_redacted", warningSink);
            return false;
        }

        coordinator.ApplyRoomMessagesRedacted(envelope);
        return true;
    }

    private static bool MatchesRoomMessageGeneration(
        LanConnectRoomChatMessagePayload message,
        string roomId,
        string roomSessionId) =>
        message != null &&
        MatchesRoomGeneration(message.RoomId, message.RoomSessionId, roomId, roomSessionId) &&
        LanConnectRoomChatSessionContext.ContentMatches(message.Content, roomSessionId);

    private static bool MatchesRoomGeneration(
        string candidateRoomId,
        string candidateRoomSessionId,
        string roomId,
        string roomSessionId) =>
        !string.IsNullOrEmpty(roomId) &&
        !string.IsNullOrEmpty(roomSessionId) &&
        string.Equals(candidateRoomId, roomId, StringComparison.Ordinal) &&
        string.Equals(candidateRoomSessionId, roomSessionId, StringComparison.Ordinal);

    private static void WarnIgnoredRoomChatEnvelope(string type, Action<string>? warningSink)
    {
        string message = $"sts2_lan_connect ignored stale {type} for inactive room generation.";
        try
        {
            if (warningSink != null)
            {
                warningSink(message);
            }
            else
            {
                LogRoomChatGenerationWarning(message);
            }
        }
        catch
        {
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LogRoomChatGenerationWarning(string message) => Log.Warn(message);

    private void ApplyRoomChatEnabled(bool enabled)
    {
        _chatEnabled = enabled;
        _chatEnabledRevision++;
        _chatOwner?.Current.SetRoomChatEnabled(enabled);
    }

    private void LeaveChatRoomIfIdle()
    {
        if (_activeSession != null || _activeClientSession != null)
        {
            return;
        }

        _chatRoomId = null;
        _chatRoomSessionId = null;
        _referenceMode.Exit(LanConnectReferenceModeExitReason.RoomChanged);
        _chatOwner?.Current.LeaveRoom();
    }

    private void AppendChatMessage(string roomId, string messageId, string senderName, string? senderNetId, string messageText, DateTimeOffset sentAt, bool isLocal)
    {
        GetChatCoordinator().AppendRoomConfirmed(
            roomId,
            messageId,
            senderName,
            senderNetId,
            messageText,
            sentAt,
            isLocal);
    }

    internal static LobbyControlEnvelope CreateHostedRoomChatEnvelope(
        string roomId,
        string controlChannelId,
        string playerName,
        string playerNetId,
        string messageId,
        string messageText,
        DateTimeOffset sentAt) => new()
    {
        Type = "room_chat",
        RoomId = roomId,
        ControlChannelId = controlChannelId,
        Role = "host",
        PlayerName = playerName,
        PlayerNetId = playerNetId,
        MessageId = messageId,
        MessageText = messageText,
        SentAtUnixMs = sentAt.ToUnixTimeMilliseconds()
    };

    internal static LobbyControlEnvelope BuildKickPlayerEnvelope(
        string roomId,
        string playerNetId,
        string playerName,
        string? bindingId)
    {
        string? normalizedBindingId = string.IsNullOrWhiteSpace(bindingId)
            ? null
            : bindingId.Trim();
        return new LobbyControlEnvelope
        {
            Type = "kick_player",
            RoomId = roomId,
            PlayerNetId = normalizedBindingId == null ? null : playerNetId,
            BindingId = normalizedBindingId,
            TargetPlayerNetId = playerNetId,
            TargetPlayerName = playerName
        };
    }

    internal static LobbyControlEnvelope BuildKickPlayerEnvelope(
        string roomId,
        LanConnectLobbyKickTarget target,
        string requestId)
    {
        LobbyControlEnvelope envelope = BuildKickPlayerEnvelope(
            roomId,
            target.PlayerNetId,
            target.OccupantName,
            target.BindingId);
        envelope.KickRequestId = requestId;
        return envelope;
    }

    internal static LobbyControlEnvelope CreateJoinedRoomChatEnvelope(
        string roomId,
        string controlChannelId,
        string ticketId,
        string playerName,
        string playerNetId,
        string messageId,
        string messageText,
        DateTimeOffset sentAt) => new()
    {
        Type = "room_chat",
        RoomId = roomId,
        ControlChannelId = controlChannelId,
        Role = "client",
        TicketId = ticketId,
        PlayerName = playerName,
        PlayerNetId = playerNetId,
        MessageId = messageId,
        MessageText = messageText,
        SentAtUnixMs = sentAt.ToUnixTimeMilliseconds()
    };

    private LanConnectLobbyRuntimeChatCoordinator GetChatCoordinator() =>
        _chatOwner?.Current ?? throw new InvalidOperationException(
            "Chat is unavailable before the lobby runtime is ready.");

    private string ResolveCurrentPlayerNetId()
    {
        string? activePlayerNetId = _activeSession?.NetService.NetId.ToString() ?? _activeClientSession?.PlayerNetId;
        if (!string.IsNullOrWhiteSpace(activePlayerNetId))
        {
            _serverChatPlayerNetId = activePlayerNetId;
            return activePlayerNetId;
        }

        if (!string.IsNullOrWhiteSpace(_serverChatPlayerNetId))
        {
            return _serverChatPlayerNetId;
        }

        try
        {
            ulong platformPlayerId = PlatformUtil.GetLocalPlayerId(PlatformUtil.PrimaryPlatform);
            if (platformPlayerId > 1)
            {
                _serverChatPlayerNetId = platformPlayerId.ToString();
                return _serverChatPlayerNetId;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"sts2_lan_connect failed to resolve platform player id for server chat: {ex.Message}");
        }

        _serverChatPlayerNetId = LanConnectConfig.GetOrCreateClientNetId().ToString();
        return _serverChatPlayerNetId;
    }

    private void OnChatStateChanged() => ChatStateChanged?.Invoke();

    private sealed class ConfigServerAddressStore : ILanConnectServerAddressStore
    {
        public void Persist(string baseUrl, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LanConnectConfig.PersistLobbyServerAddress(baseUrl);
        }
    }

    private static string NormalizeChatMessage(string? messageText)
    {
        if (string.IsNullOrWhiteSpace(messageText))
        {
            return string.Empty;
        }

        string normalized = messageText.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (normalized.Length > 60)
        {
            normalized = normalized[..60];
        }

        return normalized;
    }

    private static LobbyControlEnvelope BuildPlayerNameSyncEnvelope(string roomId, string playerNetId)
    {
        return new LobbyControlEnvelope
        {
            Type = "player_name_sync",
            RoomId = roomId,
            Role = "client",
            PlayerNetId = playerNetId,
            PlayerName = LanConnectConfig.GetEffectivePlayerDisplayName()
        };
    }

    internal static LobbyControlEnvelope BuildPlayerNameSnapshotEnvelope(
        string roomId,
        IEnumerable<ulong> currentPeerIds)
    {
        return new LobbyControlEnvelope
        {
            Type = "player_name_snapshot",
            RoomId = roomId,
            Role = "host",
            PlayerNames = FilterCurrentRoomPeerNames(
                LanConnectLobbyPlayerNameDirectory.BuildSnapshot(roomId),
                currentPeerIds)
        };
    }

    internal static bool TryApplyAuthenticatedPlayerName(
        string roomId,
        string? playerNetId,
        string? playerName)
    {
        if (!ulong.TryParse(playerNetId, out ulong netId) || string.IsNullOrWhiteSpace(playerName))
        {
            return false;
        }

        LanConnectLobbyPlayerNameDirectory.Upsert(roomId, netId, playerName);
        return true;
    }

    internal static List<LobbyPlayerNameEntry> FilterCurrentRoomPeerNames(
        IEnumerable<LobbyPlayerNameEntry> entries,
        IEnumerable<ulong> currentPeerIds)
    {
        HashSet<string> allowed = currentPeerIds
            .Select(static peerId => peerId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ToHashSet(StringComparer.Ordinal);
        return entries
            .Where(entry => allowed.Contains(entry.PlayerNetId))
            .OrderBy(static entry => entry.PlayerNetId, StringComparer.Ordinal)
            .ToList();
    }

    internal static HashSet<ulong> NormalizeRoomPeerDirectory(
        IEnumerable<LobbyPlayerNameEntry>? entries)
    {
        HashSet<ulong> peers = [];
        if (entries == null)
        {
            return peers;
        }
        foreach (LobbyPlayerNameEntry entry in entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.PlayerName) &&
                ulong.TryParse(
                    entry.PlayerNetId,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out ulong peerId))
            {
                peers.Add(peerId);
            }
        }
        return peers;
    }

    internal static LanConnectPreparedPlayerNameSnapshot PrepareJoinedPlayerNameSnapshot(
        IEnumerable<LobbyPlayerNameEntry?>? entries)
    {
        List<LobbyPlayerNameEntry> snapshot = [];
        foreach (LobbyPlayerNameEntry? entry in entries ?? Array.Empty<LobbyPlayerNameEntry>())
        {
            if (entry == null)
            {
                continue;
            }
            snapshot.Add(new LobbyPlayerNameEntry
            {
                PlayerNetId = entry.PlayerNetId,
                PlayerName = entry.PlayerName
            });
        }
        HashSet<ulong> peers = NormalizeRoomPeerDirectory(snapshot);
        return new LanConnectPreparedPlayerNameSnapshot(snapshot, peers);
    }

    private sealed class HostOriginState
    {
        private readonly Action<NetErrorInfo> _disconnectedHandler;

        public HostOriginState(
            NetHostGameService netService,
            string hostChannel,
            string roomName,
            string? password,
            string gameMode,
            LanConnectSessionProtocolLease? protocolLease)
        {
            NetService = netService;
            HostChannel = hostChannel;
            RoomName = roomName;
            Password = password;
            GameMode = gameMode;
            ProtocolLease = protocolLease;
            _disconnectedHandler = OnDisconnected;
            netService.Disconnected += _disconnectedHandler;
        }

        public NetHostGameService NetService { get; }

        public string HostChannel { get; }

        public string RoomName { get; }

        public string? Password { get; }

        public string GameMode { get; }

        public LanConnectSessionProtocolLease? ProtocolLease { get; private set; }

        public bool HasPersisted { get; set; }

        public string? SaveKey { get; set; }

        public LanConnectSessionProtocolLease? TakeProtocolLease()
        {
            LanConnectSessionProtocolLease? lease = ProtocolLease;
            ProtocolLease = null;
            return lease;
        }

        public void Detach()
        {
            NetService.Disconnected -= _disconnectedHandler;
            ProtocolLease?.Dispose();
        }

        private void OnDisconnected(NetErrorInfo _)
        {
            NetService.Disconnected -= _disconnectedHandler;
            if (LanConnectLobbyRuntime.Instance != null)
            {
                LanConnectLobbyRuntime.Instance.ClearHostOrigin(NetService);
            }
        }
    }

    private sealed class HostedRoomSession
    {
        private readonly Action<NetErrorInfo> _disconnectedHandler;
        private readonly Action<ulong> _clientConnectedHandler;
        private readonly Action<ulong, NetErrorInfo> _clientDisconnectedHandler;
        private Action<LobbyControlEnvelope>? _controlEnvelopeHandler;
        internal readonly HashSet<ulong> _connectedPeerIds = new();
        // native flow 激活会合点：控制通道已绑定 且 peer 已连接，两者齐备时 flush 延迟扩展帧。
        private readonly LanConnectNativePeerFlowLifecycle _nativePeerFlowLifecycle = new();
        private readonly LanConnectLobbyKickTargetDirectory _kickTargets = new();
        private readonly object _pendingKickSync = new();
        private readonly Dictionary<string, TaskCompletionSource<LobbyControlEnvelope>> _pendingKicks =
            new(StringComparer.Ordinal);

        public IReadOnlyCollection<ulong> ConnectedPeerIds
        {
            get
            {
                lock (_connectedPeerIds)
                {
                    return _connectedPeerIds.ToArray();
                }
            }
        }

        public HostedRoomSession(
            NetHostGameService netService,
            LobbyApiClient apiClient,
            LobbyCreateRoomResponse registration,
            LanConnectHostedRoomMetadata metadata,
            LanConnectSessionProtocolLease protocolLease,
            LanConnectProtocolOffer protocolOffer,
            LanConnectProtocolSelection protocolSelection)
        {
            NetService = netService;
            ApiClient = apiClient;
            Registration = registration;
            Metadata = metadata;
            ProtocolLease = protocolLease;
            ProtocolOffer = protocolOffer;
            ProtocolSelection = protocolSelection;
            BoundSaveKey = metadata.SaveKey;
            ControlClient = new LobbyControlClient();
            RelayTunnel = registration.RelayEndpoint != null
                ? new LanConnectLobbyRelayHostTunnel(registration.RoomId, registration.RelayEndpoint, registration.HostToken)
                : null;
            _disconnectedHandler = OnDisconnected;
            _clientConnectedHandler = OnClientCountChanged;
            _clientDisconnectedHandler = OnClientDisconnected;
        }

        public NetHostGameService NetService { get; }

        public LobbyApiClient ApiClient { get; }

        public LobbyCreateRoomResponse Registration { get; }

        public LanConnectHostedRoomMetadata Metadata { get; }

        public LanConnectSessionProtocolLease ProtocolLease { get; }

        public LanConnectProtocolOffer ProtocolOffer { get; }

        public LanConnectProtocolSelection ProtocolSelection { get; }

        public string? BoundSaveKey { get; set; }

        public LobbyControlClient ControlClient { get; }

        public LanConnectLobbyRelayHostTunnel? RelayTunnel { get; }

        public string RoomId => Registration.RoomId;

        public string HostToken => Registration.HostToken;

        public string ControlChannelId => Registration.ControlChannelId;

        public string RoomSessionId => Registration.RoomSessionId ?? string.Empty;

        public bool IsClosing { get; set; }

        public bool KickPlayerResultSupported { get; set; }

        public int HeartbeatIntervalSeconds => Registration.HeartbeatIntervalSeconds > 0
            ? Registration.HeartbeatIntervalSeconds
            : (int)LanConnectConstants.LobbyHeartbeatIntervalSeconds;

        public int GetCurrentPlayers()
        {
            lock (_connectedPeerIds)
            {
                return 1 + _connectedPeerIds.Count;
            }
        }

        public List<string> GetConnectedPlayerNetIds()
        {
            List<string> connected = new()
            {
                NetService.NetId.ToString()
            };
            lock (_connectedPeerIds)
            {
                foreach (ulong peerId in _connectedPeerIds)
                {
                    connected.Add(peerId.ToString());
                }
            }

            return connected;
        }

        public IReadOnlyCollection<ulong> GetCurrentPeerIds()
        {
            lock (_connectedPeerIds)
            {
                HashSet<ulong> current = new(_connectedPeerIds)
                {
                    NetService.NetId
                };
                return current;
            }
        }

        public LanConnectNativeFlowBindingDecision ObserveNativeControlBinding(
            ulong peerNetId,
            ReadOnlySpan<byte> flowNonce,
            int peerNativeBusTypeId) =>
            _nativePeerFlowLifecycle.ObserveControlBinding(peerNetId, flowNonce, peerNativeBusTypeId);

        public bool RememberKickBinding(string playerNetId, string bindingId)
        {
            return _kickTargets.RememberBinding(playerNetId, bindingId);
        }

        public LanConnectLobbyKickTarget CaptureKickTarget(string playerNetId, string playerName) =>
            _kickTargets.Capture(playerNetId, playerName);

        public bool TryRunKickDisconnectIfCurrent(
            LanConnectLobbyKickTarget target,
            Action disconnect) =>
            _kickTargets.TryRunIfCurrent(target, disconnect);

        public TaskCompletionSource<LobbyControlEnvelope> BeginKickRequest(string requestId)
        {
            TaskCompletionSource<LobbyControlEnvelope> completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_pendingKickSync)
            {
                _pendingKicks.Add(requestId, completion);
            }
            return completion;
        }

        public void CompleteKickRequest(string requestId, LobbyControlEnvelope envelope)
        {
            TaskCompletionSource<LobbyControlEnvelope>? completion;
            lock (_pendingKickSync)
            {
                _pendingKicks.TryGetValue(requestId.Trim(), out completion);
            }
            completion?.TrySetResult(envelope);
        }

        public void ForgetKickRequest(string requestId)
        {
            lock (_pendingKickSync)
            {
                _pendingKicks.Remove(requestId);
            }
        }

        public void OnDisconnected(NetErrorInfo _)
        {
            if (IsClosing)
            {
                return;
            }

            LanConnectSaveDiagnostics.LogNow("host_net_disconnected", $"roomId={RoomId}");
            if (LanConnectLobbyRuntime.Instance != null)
            {
                TaskHelper.RunSafely(LanConnectLobbyRuntime.Instance.CloseHostedRoomAsync(this, suppressErrors: true));
            }
        }

        public void OnClientCountChanged(ulong _)
        {
            lock (_connectedPeerIds)
            {
                _connectedPeerIds.Add(_);
            }
            _kickTargets.ObserveConnected(_.ToString());
            if (ProtocolSelection.Profile == LanConnectProtocolProfile.TailV1 &&
                ObserveNativePeerConnected(_))
            {
                LanConnectTailMessageRuntime.Shared.ActivateHostNativeFlow(NetService, _);
            }
            if (LanConnectLobbyRuntime.Instance != null)
            {
                LanConnectLobbyRuntime.Instance._timeUntilHeartbeat = 0d;
                LanConnectLobbyRuntime.Instance.BroadcastHostedPlayerNameSnapshot(this);
            }
        }

        private bool ObserveNativePeerConnected(ulong peerNetId) =>
            _nativePeerFlowLifecycle.ObservePeerConnected(peerNetId, out _);

        private LanConnectNativePeerDisconnectDecision ObserveNativePeerDisconnected(ulong peerNetId) =>
            _nativePeerFlowLifecycle.ObservePeerDisconnected(peerNetId);

        public void OnClientDisconnected(ulong _, NetErrorInfo __)
        {
            lock (_connectedPeerIds)
            {
                _connectedPeerIds.Remove(_);
            }
            LanConnectNativePeerDisconnectDecision disconnectDecision = ObserveNativePeerDisconnected(_);
            bool preserveReplacement = ProtocolSelection.Profile == LanConnectProtocolProfile.TailV1
                && !disconnectDecision.ShouldClearNativePeer;
            _kickTargets.ObserveDisconnected(_.ToString(), preservePendingBinding: preserveReplacement);
            if (ProtocolSelection.Profile == LanConnectProtocolProfile.TailV1)
            {
                LanConnectTailMessageRuntime.Shared.ObserveHostLobbyDeparture(NetService, _);
                if (disconnectDecision.ShouldClearNativePeer)
                {
                    LanConnectTailMessageRuntime.Shared.ClearNativePeer(NetService, _);
                }
                else
                {
                    bool promoted = LanConnectTailMessageRuntime.Shared.PromoteReplacementHostNativeFlow(
                        NetService,
                        _,
                        disconnectDecision.PreservedFlowNonce,
                        disconnectDecision.PreservedBusTypeId);
                    Log.Info(
                        $"sts2_lan_connect tail: preserved replacement native flow for peer {_} on stale disconnect " +
                        $"(disconnectedGen={disconnectDecision.DisconnectedGeneration?.ToString() ?? "none"}, " +
                        $"preparedGen={disconnectDecision.PreservedPreparedGeneration?.ToString() ?? "none"}, promoted={promoted}).");
                }
            }
            if (LanConnectLobbyRuntime.Instance != null)
            {
                LanConnectLobbyRuntime.Instance._timeUntilHeartbeat = 0d;
                LanConnectLobbyRuntime.Instance.BroadcastHostedPlayerNameSnapshot(this);
            }
        }

        public void SweepExpiredPendingNativeFlows(DateTimeOffset now)
        {
            if (ProtocolSelection.Profile != LanConnectProtocolProfile.TailV1)
            {
                return;
            }

            IReadOnlyList<ulong> expiredPeers = _nativePeerFlowLifecycle.SweepExpiredPending(now);
            foreach (ulong peerNetId in expiredPeers)
            {
                _kickTargets.ObserveDisconnected(peerNetId.ToString(), preservePendingBinding: false);
                LanConnectTailMessageRuntime.Shared.ClearNativePeer(NetService, peerNetId);
                Log.Info(
                    $"sts2_lan_connect tail: swept expired pending replacement native flow for peer {peerNetId}.");
            }
        }

        public void SetEnvelopeHandler(Action<LobbyControlEnvelope> controlEnvelopeHandler)
        {
            _controlEnvelopeHandler = controlEnvelopeHandler;
            ControlClient.EnvelopeReceived += _controlEnvelopeHandler;
        }

        public void Dispose()
        {
            LanConnectTailMessageRuntime.Shared.Unbind(NetService);
            NetService.Disconnected -= _disconnectedHandler;
            NetService.ClientConnected -= _clientConnectedHandler;
            NetService.ClientDisconnected -= _clientDisconnectedHandler;
            if (_controlEnvelopeHandler != null)
            {
                ControlClient.EnvelopeReceived -= _controlEnvelopeHandler;
            }
            ProtocolLease.Dispose();
            lock (_pendingKickSync)
            {
                foreach (TaskCompletionSource<LobbyControlEnvelope> completion in _pendingKicks.Values)
                {
                    completion.TrySetCanceled();
                }
                _pendingKicks.Clear();
            }
            Task.Run(async () =>
            {
                if (RelayTunnel != null)
                {
                    await RelayTunnel.DisposeAsync();
                }

                await ControlClient.DisposeAsync();
                ApiClient.Dispose();
            });
        }
    }

    private sealed class JoinedClientSession
    {
        private readonly Action<NetErrorInfo> _disconnectedHandler;
        private Action<LobbyControlEnvelope>? _controlEnvelopeHandler;

        public JoinedClientSession(
            NetClientGameService netService,
            LobbyApiClient apiClient,
            string roomId,
            string controlChannelId,
            string ticketId,
            string playerNetId,
            string? roomSessionId,
            LanConnectSessionProtocolLease protocolLease,
            string clientVersion,
            LanConnectProtocolSelection protocolSelection,
            LobbyControlClient? controlClient = null)
        {
            NetService = netService;
            ApiClient = apiClient;
            RoomId = roomId;
            ControlChannelId = controlChannelId;
            TicketId = ticketId;
            PlayerNetId = playerNetId;
            RoomSessionId = roomSessionId ?? string.Empty;
            ProtocolLease = protocolLease;
            ClientVersion = clientVersion;
            ProtocolSelection = protocolSelection;
            ControlClient = controlClient ?? new LobbyControlClient();
            _disconnectedHandler = OnDisconnected;
        }

        public NetClientGameService NetService { get; }

        public LobbyApiClient ApiClient { get; }

        public LobbyControlClient ControlClient { get; }

        public string RoomId { get; }

        public string ControlChannelId { get; }

        public string TicketId { get; }

        public string PlayerNetId { get; }

        public string RoomSessionId { get; }

        public LanConnectSessionProtocolLease ProtocolLease { get; }

        public string ClientVersion { get; }

        public LanConnectProtocolSelection ProtocolSelection { get; }

        public bool IsClosing { get; set; }

        public void SetEnvelopeHandler(Action<LobbyControlEnvelope> controlEnvelopeHandler)
        {
            _controlEnvelopeHandler = controlEnvelopeHandler;
            ControlClient.EnvelopeReceived += _controlEnvelopeHandler;
        }

        public void OnDisconnected(NetErrorInfo _)
        {
            if (IsClosing)
            {
                return;
            }

            if (LanConnectLobbyRuntime.Instance != null)
            {
                TaskHelper.RunSafely(LanConnectLobbyRuntime.Instance.CloseJoinedClientAsync(this));
            }
        }

        public void Dispose()
        {
            LanConnectTailMessageRuntime.Shared.Unbind(NetService);
            NetService.Disconnected -= _disconnectedHandler;
            ProtocolLease.Dispose();
            if (_controlEnvelopeHandler != null)
            {
                ControlClient.EnvelopeReceived -= _controlEnvelopeHandler;
            }
            Task.Run(async () =>
            {
                await ControlClient.DisposeAsync();
                ApiClient.Dispose();
            });
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace Sts2LanConnect.Scripts;

// Server picker — full-screen Control overlay with the lobby's retro pixel-art
// look. Built 100% in C# (no .tscn) so script resolution can never fail inside
// mod hosts. Palette and pixel-border treatment mirror LanConnectLobbyOverlay.
public partial class LanConnectServerSelectionDialog : Control
{
    private const float ServerListWheelStep = 120f;
    private const float ServerListTouchDragThreshold = 20f;
    private const float ServerListTouchTapMovementThreshold = ServerListTouchDragThreshold;

    // Per-process picker window id used by the E2E log contract (plan §6).
    private static int _nextDialogId;

    // Wired to the active lobby theme (LanConnectLobbyThemes.Current) so the
    // picker matches whatever look is selected, instead of a hard-coded copy.
    private static Color BackdropDimColor => LanConnectLobbyThemes.Current.Palette.ModalVeil;
    private static Color SurfaceColor => LanConnectLobbyThemes.Current.Palette.Surface;
    private static Color CardColor => LanConnectLobbyThemes.Current.Palette.Card;
    private static Color SecondaryColor => LanConnectLobbyThemes.Current.Palette.Secondary;
    private static Color SurfaceMutedColor => LanConnectLobbyThemes.Current.Palette.SurfaceMuted;
    private static Color InputBgColor => LanConnectLobbyThemes.Current.Palette.InputBg;
    private static Color BorderColor => LanConnectLobbyThemes.Current.Palette.Border;
    private static Color AccentColor => LanConnectLobbyThemes.Current.Palette.Accent;
    private static Color AccentBrightColor => LanConnectLobbyThemes.Current.Palette.AccentBright;
    private static Color TextStrongColor => LanConnectLobbyThemes.Current.Palette.TextStrong;
    private static Color TextMutedColor => LanConnectLobbyThemes.Current.Palette.TextMuted;
    private static Color SuccessColor => LanConnectLobbyThemes.Current.Palette.Success;
    private static Color DangerColor => LanConnectLobbyThemes.Current.Palette.Danger;
    private static Color PrimaryFgColor => LanConnectLobbyThemes.Current.Palette.PrimaryFg;

    private sealed record ServerRow(Button Card, Action<ServerListEntry> Update);
    private readonly Dictionary<string, ServerRow> _rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private Label? _empty;
    private VBoxContainer? _list;
    private ScrollContainer? _listScroll;
    private LineEdit? _manualInput;
    private LineEdit? _displayNameInput;
    private Label? _playerNameErrorLabel;
    private Label? _statusLabel;
    private CancellationTokenSource? _refreshCts;
    private int _refreshGeneration;
    private readonly int _dialogId = Interlocked.Increment(ref _nextDialogId);
    private readonly object _canceledGenerationsSync = new();
    private readonly HashSet<int> _canceledGenerations = new();

    // Normalized addresses in the order they were last rendered. Rewritten
    // after EVERY render (resort or not) so mid-refresh updates keep the
    // visible order stable (plan §6).
    private List<string> _displayOrder = new();

    private System.Collections.Generic.List<ServerListEntry> _entries = new();
    private bool _serverListTouchActive;
    private bool _serverListTouchDragging;
    private Vector2 _serverListTouchStartPosition;
    private float _serverListTouchStartScroll;
    private float _serverListTouchMaxDistance;
    private string? _serverListTouchTapAddress;
    private int _serverListTouchIndex = -1;

    public event Action<string>? ServerChosen;
    public event Action? Cancelled;

    public LanConnectServerSelectionDialog()
    {
        Name = "LanConnectServerSelectionDialog";
        MouseFilter = MouseFilterEnum.Stop;
        LanConnectBlockingModal.Register(this);
        // Full-rect anchored — it covers the whole screen and dims the
        // background, which makes the centered panel feel modal.
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        BuildUi();
    }

    public override void _Ready()
    {
        _ = RefreshAsync();
    }

    public override void _ExitTree()
    {
        CancelRefresh();
        Log.Info(LanConnectServerPickerLogLines.Closed(_dialogId));
        base._ExitTree();
    }

    public override void _Input(InputEvent @event)
    {
        if (Visible && @event is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            AcceptEvent();
            Cancel();
        }
    }

    private void Cancel()
    {
        PersistPlayerDisplayName();
        CancelRefresh();
        ResetServerListTouchTracking();
        Cancelled?.Invoke();
        QueueFree();
    }

    private void BuildUi()
    {
        LanConnectLobbyFonts.Apply(this);
        // Dimming backdrop — clicking outside the panel cancels.
        var backdrop = new ColorRect
        {
            Color = BackdropDimColor,
            MouseFilter = MouseFilterEnum.Stop,
        };
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        backdrop.GuiInput += @event =>
        {
            if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }
                || @event is InputEventScreenTouch { Pressed: true })
            {
                AcceptEvent();
                Cancel();
            }
        };
        AddChild(backdrop);

        // Anchored panel — fills ~92% of the viewport with a small margin on
        // each side. Scales naturally on phone screens (where 720x520 was
        // unreadable in portrait) and on big desktops (where 720x520 was
        // dwarfed by the surrounding game). Letting the backdrop peek through
        // the 4% margin keeps the modal feel.
        var panel = new PanelContainer
        {
            MouseFilter = MouseFilterEnum.Stop,
        };
        panel.SetAnchorsPreset(LayoutPreset.FullRect);
        panel.AnchorLeft = 0.04f;
        panel.AnchorTop = 0.04f;
        panel.AnchorRight = 0.96f;
        panel.AnchorBottom = 0.96f;
        panel.OffsetLeft = 0f;
        panel.OffsetTop = 0f;
        panel.OffsetRight = 0f;
        panel.OffsetBottom = 0f;
        panel.AddThemeStyleboxOverride("panel", BuildPixelStyle(SurfaceColor, BorderColor, borderWidth: 3, padding: 20, shadowSize: 4));
        AddChild(panel);

        var inner = new VBoxContainer();
        inner.AddThemeConstantOverride("separation", 14);
        panel.AddChild(inner);

        // Header row: title + small subtitle on accent-bordered strip
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 12);
        inner.AddChild(headerRow);

        var titleLabel = new Label
        {
            Text = "选择服务器",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        titleLabel.AddThemeColorOverride("font_color", TextStrongColor);
        titleLabel.AddThemeFontSizeOverride("font_size", 26);
        headerRow.AddChild(titleLabel);

        var closeBtn = new Button { Text = "✕" };
        closeBtn.CustomMinimumSize = new Vector2(40f, 40f);
        ApplyButtonStyle(closeBtn, primary: false, danger: true);
        closeBtn.Pressed += Cancel;
        headerRow.AddChild(closeBtn);

        var subtitleLabel = new Label
        {
            Text = "[ MOD LOBBY  ·  PUBLIC SERVER LIST ]",
        };
        subtitleLabel.AddThemeColorOverride("font_color", AccentColor);
        subtitleLabel.AddThemeFontSizeOverride("font_size", 14);
        inner.AddChild(subtitleLabel);

        var divider = new HSeparator();
        inner.AddChild(divider);

        var playerNameRow = new HBoxContainer();
        playerNameRow.AddThemeConstantOverride("separation", 8);
        inner.AddChild(playerNameRow);

        var playerNameLabel = new Label { Text = "玩家名", SizeFlagsVertical = SizeFlags.ShrinkCenter };
        playerNameLabel.AddThemeColorOverride("font_color", TextStrongColor);
        playerNameRow.AddChild(playerNameLabel);

        _displayNameInput = new LineEdit
        {
            Name = "PlayerDisplayNameInput",
            Text = LanConnectConfig.PlayerDisplayName,
            PlaceholderText = "留空时自动使用当前系统用户名",
            MaxLength = LanConnectConfig.MaxPlayerDisplayNameLength,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 38f),
        };
        ApplyLineEditStyle(_displayNameInput);
        _displayNameInput.FocusExited += PersistPlayerDisplayName;
        playerNameRow.AddChild(_displayNameInput);

        _playerNameErrorLabel = new Label
        {
            Name = "PlayerNameErrorLabel",
            Visible = false,
            Text = LanConnectModerationUiMessages.PlayerNameBlocked + "请在上方修改玩家名，然后重新选择服务器或点击连接。",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _playerNameErrorLabel.AddThemeColorOverride("font_color", DangerColor);
        inner.AddChild(_playerNameErrorLabel);

        // Status pill
        _statusLabel = new Label { Text = "刷新中..." };
        _statusLabel.AddThemeColorOverride("font_color", TextMutedColor);
        _statusLabel.AddThemeFontSizeOverride("font_size", 14);
        inner.AddChild(_statusLabel);

        // Server list (scrollable)
        var scrollPanel = new PanelContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        scrollPanel.AddThemeStyleboxOverride("panel", BuildPixelStyle(SecondaryColor, BorderColor, borderWidth: 2, padding: 6, shadowSize: 0));
        inner.AddChild(scrollPanel);

        _listScroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _listScroll.GuiInput += OnServerListGuiInput;
        scrollPanel.AddChild(_listScroll);

        _list = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _list.AddThemeConstantOverride("separation", 6);
        _listScroll.AddChild(_list);

        // Manual entry row
        var manualSection = new VBoxContainer();
        manualSection.AddThemeConstantOverride("separation", 6);
        inner.AddChild(manualSection);

        var manualHeader = new Label { Text = "手动输入" };
        manualHeader.AddThemeColorOverride("font_color", AccentColor);
        manualHeader.AddThemeFontSizeOverride("font_size", 14);
        manualSection.AddChild(manualHeader);

        var manualRow = new HBoxContainer();
        manualRow.AddThemeConstantOverride("separation", 8);
        manualSection.AddChild(manualRow);

        _manualInput = new LineEdit
        {
            PlaceholderText = "https://lobby.example.com",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 38f),
        };
        ApplyLineEditStyle(_manualInput);
        manualRow.AddChild(_manualInput);

        var manualButton = new Button { Text = "连接" };
        manualButton.CustomMinimumSize = new Vector2(110f, 38f);
        ApplyButtonStyle(manualButton, primary: true, danger: false);
        manualButton.Pressed += OnManualConnect;
        manualRow.AddChild(manualButton);

        // Actions row — verification-phase policy is "always show picker", so
        // the auto-connect-on-next-launch checkbox would be misleading and
        // has been removed. The row keeps refresh + reset.
        var actionsRow = new HBoxContainer();
        actionsRow.AddThemeConstantOverride("separation", 12);
        inner.AddChild(actionsRow);

        var spacer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actionsRow.AddChild(spacer);

        var refreshButton = new Button { Text = "刷新" };
        refreshButton.CustomMinimumSize = new Vector2(110f, 36f);
        ApplyButtonStyle(refreshButton, primary: false, danger: false);
        refreshButton.Pressed += () => _ = RefreshAsync();
        actionsRow.AddChild(refreshButton);

        var resetButton = new Button { Text = "重置本地列表" };
        resetButton.CustomMinimumSize = new Vector2(140f, 36f);
        ApplyButtonStyle(resetButton, primary: false, danger: false);
        resetButton.Pressed += () =>
        {
            _names.Clear();
            LanConnectKnownPeersCache.Reset();
            _ = RefreshAsync();
        };
        actionsRow.AddChild(resetButton);
    }

    private async Task RefreshAsync()
    {
        var (refreshGeneration, refreshToken) = BeginRefresh();
        Log.Info(LanConnectServerPickerLogLines.Refresh(_dialogId, refreshGeneration, "started"));

        try
        {
            if (_statusLabel != null)
            {
                _statusLabel.Text = "正在加载本地候选服务器...";
            }

            _entries = LanConnectServerListBootstrap.GatherInitialCandidates();
            if (!CanApplyRefresh(refreshGeneration, refreshToken))
            {
                LogCanceledOnce(refreshGeneration);
                return;
            }

            Render(refreshGeneration, resort: _rows.Count == 0);
            SetRefreshStatus(enrichmentPending: true);

            Task cfDiscoveryTask = EnrichWithCloudflareResultsAsync(refreshGeneration, refreshToken);
            Task pingTask = EnrichVisibleEntriesAsync(refreshGeneration, refreshToken, _entries.ToList());

            // Wait for BOTH branches (even if one faults) before the single
            // final resort, so the list never reorders while probes are still
            // landing (plan §6).
            await LanConnectServerListDisplayOrder.AwaitRefreshTasksAsync(cfDiscoveryTask, pingTask);

            if (!CanApplyRefresh(refreshGeneration, refreshToken))
            {
                LogCanceledOnce(refreshGeneration);
                return;
            }

            List<ServerListEntry> finalOrder = Render(refreshGeneration, resort: true);
            Log.Info(LanConnectServerPickerLogLines.OrderSnapshot(_dialogId, refreshGeneration, finalOrder));
            SetRefreshStatus(enrichmentPending: false);
            SaveNames();
            Log.Info(LanConnectServerPickerLogLines.Refresh(_dialogId, refreshGeneration, "completed"));
        }
        catch (OperationCanceledException)
        {
            LogCanceledOnce(refreshGeneration);
        }
        catch (Exception)
        {
            if (!CanApplyRefresh(refreshGeneration, refreshToken))
            {
                LogCanceledOnce(refreshGeneration);
                return;
            }

            Render(refreshGeneration, resort: true);
            if (_statusLabel != null)
            {
                _statusLabel.Text = _entries.Count > 0
                    ? $"已显示 {_entries.Count} 个候选服务器，后台刷新失败。"
                    : "刷新失败，请稍后重试。";
            }
            Log.Info(LanConnectServerPickerLogLines.Refresh(_dialogId, refreshGeneration, "failed"));
        }
    }

    private async Task EnrichWithCloudflareResultsAsync(int refreshGeneration, CancellationToken refreshToken)
    {
        List<ServerListEntry> cfEntries;
        try
        {
            cfEntries = await LanConnectServerListBootstrap.GatherCloudflareCandidatesAsync(refreshToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return;
        }

        if (!CanApplyRefresh(refreshGeneration, refreshToken))
        {
            LogCanceledOnce(refreshGeneration);
            return;
        }

        var mergeResult = LanConnectServerListBootstrap.MergeDiscoveredEntries(_entries, cfEntries);
        if (!mergeResult.Changed)
        {
            return;
        }

        Render(refreshGeneration, resort: false);
        SetRefreshStatus(enrichmentPending: true);

        if (mergeResult.AddedEntries.Count > 0)
        {
            await EnrichVisibleEntriesAsync(refreshGeneration, refreshToken, mergeResult.AddedEntries);
        }
    }

    private async Task EnrichVisibleEntriesAsync(int refreshGeneration, CancellationToken refreshToken, System.Collections.Generic.IEnumerable<ServerListEntry> entries)
    {
        await LanConnectServerListBootstrap.PingAllAsync(entries, refreshToken, entry =>
        {
            if (!CanApplyRefresh(refreshGeneration, refreshToken)) return;
            string address = LanConnectServerListBootstrap.NormalizeAddress(entry.Address);
            if (!string.IsNullOrWhiteSpace(entry.DisplayName)) _names[address] = entry.DisplayName;
            if (_rows.TryGetValue(address, out var row)) row.Update(entry);
            if (entry.Enriched) SetRefreshStatus(enrichmentPending: true);
        });
    }

    private void SaveNames()
    {
        try { LanConnectKnownPeersCache.RememberNames(_names); }
        catch (Exception ex) { Log.Warn($"Server name cache unavailable: {ex.Message}"); }
        _names.Clear();
    }

    // Records the `canceled` state line at most once per refresh round. The
    // dedup key is the refresh generation CAPTURED BY THE TASK (never the
    // current field, which a newer round may already have bumped) so parent,
    // CF-branch, and probe-branch early returns share one record (plan §6).
    private void LogCanceledOnce(int refreshGeneration)
    {
        lock (_canceledGenerationsSync)
        {
            if (!_canceledGenerations.Add(refreshGeneration))
            {
                return;
            }
        }

        Log.Info(LanConnectServerPickerLogLines.Refresh(_dialogId, refreshGeneration, "canceled"));
    }

    private (int RefreshGeneration, CancellationToken RefreshToken) BeginRefresh()
    {
        CancelRefresh();
        _refreshCts = new CancellationTokenSource();
        _refreshGeneration += 1;
        return (_refreshGeneration, _refreshCts.Token);
    }

    private void CancelRefresh()
    {
        if (_refreshCts == null)
        {
            return;
        }

        try
        {
            _refreshCts.Cancel();
        }
        catch
        {
        }

        SaveNames();
        _refreshCts.Dispose();
        _refreshCts = null;
    }

    private bool CanApplyRefresh(int refreshGeneration, CancellationToken refreshToken)
    {
        return refreshGeneration == _refreshGeneration &&
               !refreshToken.IsCancellationRequested &&
               IsInstanceValid(this) &&
               !IsQueuedForDeletion();
    }

    private void SetRefreshStatus(bool enrichmentPending)
    {
        if (_statusLabel == null)
        {
            return;
        }

        int finished = _entries.Count(e => e.Enriched);
        int reachable = _entries.Count(e => e.ProbeState == ServerProbeState.Reachable);
        _statusLabel.Text = enrichmentPending
            ? finished < _entries.Count
                ? $"已检测 {finished}/{_entries.Count}　·　可连接 {reachable}　·　可直接选择服务器"
                : $"已检测 {finished}　·　正在查找更多服务器…"
            : $"共 {_entries.Count} 个服务器　·　可连接 {reachable}";
    }

    private List<ServerListEntry> Render(int refreshGeneration, bool resort)
    {
        List<ServerListEntry> ordered = LanConnectServerListDisplayOrder.Apply(_displayOrder, _entries, resort);

        // Write the freshly rendered (normalized) addresses back after EVERY
        // render, resort or not, so the next resort=false pass anchors against
        // what is actually on screen (plan §6).
        _displayOrder = ordered
            .Select(entry => LanConnectServerListBootstrap.NormalizeAddress(entry.Address))
            .ToList();

        Log.Info(LanConnectServerPickerLogLines.Render(_dialogId, refreshGeneration, resort, ordered));

        if (_list != null)
        {
            var keep = _displayOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string old in _rows.Keys.Where(key => !keep.Contains(key)).ToArray())
            {
                var card = _rows[old].Card;
                _list.RemoveChild(card);
                card.QueueFree();
                _rows.Remove(old);
            }
            if (_empty != null && ordered.Count > 0)
            {
                _list.RemoveChild(_empty);
                _empty.QueueFree();
                _empty = null;
            }
            for (int i = 0; i < ordered.Count; i++)
            {
                var entry = ordered[i];
                string address = _displayOrder[i];
                if (!_rows.TryGetValue(address, out var row))
                {
                    row = BuildServerRow(entry);
                    _rows.Add(address, row);
                    _list.AddChild(row.Card);
                }
                else row.Update(entry);
                if (row.Card.GetIndex() != i) _list.MoveChild(row.Card, i);
            }
            if (ordered.Count == 0 && _empty == null)
            {
                var empty = new Label { Text = "暂无可用服务器，可手动输入或重置缓存重试。" };
                empty.AddThemeColorOverride("font_color", TextMutedColor);
                empty.AddThemeFontSizeOverride("font_size", 14);
                empty.CustomMinimumSize = new Vector2(0f, 60f);
                empty.HorizontalAlignment = HorizontalAlignment.Center;
                empty.VerticalAlignment = VerticalAlignment.Center;
                _empty = empty;
                _list.AddChild(empty);
            }
        }

        return ordered;
    }

    private ServerRow BuildServerRow(ServerListEntry e)
    {
        // Card layout mirrors the in-lobby overlay's directory dialog
        // (LanConnectLobbyOverlay.BuildDirectoryServerCard) so the picker
        // and the in-overlay switch button feel like one component.
        // Two rows: name + latency on top, room count + build/create-room
        // guard on the bottom. Tooltip exposes the full address plus the
        // live bandwidth/utilization snapshot.
        var card = new Button
        {
            CustomMinimumSize = new Vector2(0f, 92f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Text = string.Empty,
        };
        ApplyServerCardStyle(card);
        string addr = e.Address;
        card.Pressed += () =>
        {
            if (!_serverListTouchActive)
            {
                ChooseServer(addr);
            }
        };
        card.GuiInput += inputEvent => OnServerRowGuiInput(addr, inputEvent);

        var content = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        content.AddThemeConstantOverride("separation", 6);
        content.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        content.OffsetLeft = 14;
        content.OffsetRight = -14;
        content.OffsetTop = 8;
        content.OffsetBottom = -8;
        card.AddChild(content);

        var topRow = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        topRow.AddThemeConstantOverride("separation", 10);
        content.AddChild(topRow);

        var nameLabel = new Label
        {
            Name = "ServerName",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
            ClipText = true,
        };
        nameLabel.AddThemeColorOverride("font_color", TextStrongColor);
        nameLabel.AddThemeFontSizeOverride("font_size", 20);
        topRow.AddChild(nameLabel);

        if (e.IsPinned)
        {
            topRow.AddChild(CreateServerBadge("PinnedServerBadge", "置顶测试服", AccentColor));
        }

        var rttLabel = new Label
        {
            Name = "Latency",
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            CustomMinimumSize = new Vector2(80f, 0f),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        rttLabel.AddThemeFontSizeOverride("font_size", 20);
        topRow.AddChild(rttLabel);

        var bottomRow = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        bottomRow.AddThemeConstantOverride("separation", 10);
        content.AddChild(bottomRow);

        var roomsLabel = new Label
        {
            Name = "Rooms",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        roomsLabel.AddThemeColorOverride("font_color", TextMutedColor);
        roomsLabel.AddThemeFontSizeOverride("font_size", 14);
        bottomRow.AddChild(roomsLabel);

        Label? syncBadge = null;
        Label? oldBadge = null;

        var guardLabel = new Label
        {
            Name = "Guard",
            HorizontalAlignment = HorizontalAlignment.Right,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        guardLabel.AddThemeFontSizeOverride("font_size", 14);
        bottomRow.AddChild(guardLabel);

        void Update(ServerListEntry e)
        {
            bool blocked = string.Equals(e.CreateRoomGuardStatus, "block", StringComparison.OrdinalIgnoreCase);
            string guardText = e.CreateRoomGuardApplies
                ? blocked ? "建房暂停" : "可以建房"
                : "—";
            string rttText = e.PingMs.HasValue ? $"{e.PingMs.Value} ms" : e.ProbeState == ServerProbeState.Unreachable ? "未响应" : "检测中";
            Color rttColor = !e.PingMs.HasValue
                ? TextMutedColor
                : e.PingMs.Value < 80 ? SuccessColor
                : e.PingMs.Value < 250 ? AccentColor
                : DangerColor;
            string roomsText = e.Rooms.HasValue ? $"房间 {e.Rooms.Value}" : "房间 —";

            string utilization = e.BandwidthUtilizationRatio.HasValue
                ? $"{(e.BandwidthUtilizationRatio.Value * 100):0.0}%"
                : "未计算";
            string bandwidth = e.CurrentBandwidthMbps.HasValue || e.ResolvedCapacityMbps.HasValue || e.BandwidthCapacityMbps.HasValue
                ? $"{FormatMbps(e.CurrentBandwidthMbps)} / {FormatMbps(e.ResolvedCapacityMbps ?? e.BandwidthCapacityMbps)}"
                : "未上报";

            string tooltip = $"{e.Address}\n来源：{e.Source}\nMOD 同步：{(e.SupportsModSyncV051Plus ? "支持 0.5.1+" : "未声明")}\n利用率：{utilization}\n带宽：{bandwidth}\n服务端版本：{e.Version.Display}";
            if (e.Version.IsTooOldForThisClient)
            {
                tooltip += "\n该服务器的 lobby-service 低于 0.6.0，当前客户端无法在此创建或加入房间。";
            }

            card.TooltipText = tooltip;
            nameLabel.Text = string.IsNullOrWhiteSpace(e.DisplayName) ? e.Address : e.DisplayName;
            rttLabel.Text = rttText;
            if (rttLabel.GetThemeColor("font_color") != rttColor)
                rttLabel.AddThemeColorOverride("font_color", rttColor);
            roomsLabel.Text = roomsText;
            guardLabel.Text = guardText;
            Color guardColor = !e.CreateRoomGuardApplies ? TextMutedColor : blocked ? DangerColor : SuccessColor;
            if (guardLabel.GetThemeColor("font_color") != guardColor)
                guardLabel.AddThemeColorOverride("font_color", guardColor);
            if (syncBadge == null && e.SupportsModSyncV051Plus)
            {
                syncBadge = CreateServerBadge("ModSyncSupportBadge", "支持 0.5.1+ MOD 同步", SuccessColor);
                bottomRow.AddChild(syncBadge);
                bottomRow.MoveChild(syncBadge, 1);
            }
            if (oldBadge == null && e.Version.IsTooOldForThisClient)
            {
                oldBadge = CreateServerBadge("ServiceTooOldBadge", "服务端版本过旧", DangerColor);
                bottomRow.AddChild(oldBadge);
                bottomRow.MoveChild(oldBadge, guardLabel.GetIndex());
            }
            if (syncBadge != null) syncBadge.Visible = e.SupportsModSyncV051Plus;
            if (oldBadge != null) oldBadge.Visible = e.Version.IsTooOldForThisClient;
        }

        Update(e);
        return new ServerRow(card, Update);
    }

    internal (Control Card, Action<ServerListEntry> Update) CreateLiveRowForTests(ServerListEntry entry)
    {
        var row = BuildServerRow(entry);
        return (row.Card, row.Update);
    }

    internal Control BuildServerRowForTests(ServerListEntry entry) => BuildServerRow(entry).Card;

    private static Label CreateServerBadge(string name, string text, Color color)
    {
        Label badge = new()
        {
            Name = name,
            Text = text,
            MouseFilter = MouseFilterEnum.Ignore,
            VerticalAlignment = VerticalAlignment.Center,
            CustomMinimumSize = new Vector2(0f, 24f),
        };
        badge.AddThemeColorOverride("font_color", color);
        badge.AddThemeFontSizeOverride("font_size", 13);
        badge.AddThemeStyleboxOverride("normal", BuildPixelStyle(
            new Color(color.R, color.G, color.B, 0.08f),
            color,
            borderWidth: 1,
            padding: 5,
            shadowSize: 0));
        return badge;
    }

    private void OnServerRowGuiInput(string address, InputEvent inputEvent)
    {
        HandleServerListPointerInput(inputEvent, address);
    }

    private void OnServerListGuiInput(InputEvent inputEvent)
    {
        HandleServerListPointerInput(inputEvent, null);
    }

    private bool HandleServerListPointerInput(InputEvent inputEvent, string? address)
    {
        if (inputEvent is InputEventMouseButton mouseButton &&
            mouseButton.Pressed &&
            (mouseButton.ButtonIndex == MouseButton.WheelUp || mouseButton.ButtonIndex == MouseButton.WheelDown))
        {
            AdjustServerListScroll(mouseButton.ButtonIndex == MouseButton.WheelUp ? -ServerListWheelStep : ServerListWheelStep);
            AcceptEvent();
            return true;
        }

        if (inputEvent is InputEventScreenTouch touch)
        {
            if (touch.Pressed)
            {
                _serverListTouchActive = true;
                _serverListTouchDragging = false;
                _serverListTouchStartPosition = touch.Position;
                _serverListTouchStartScroll = _listScroll?.ScrollVertical ?? 0;
                _serverListTouchMaxDistance = 0f;
                _serverListTouchTapAddress = address;
                _serverListTouchIndex = touch.Index;
                AcceptEvent();
                return true;
            }

            if (!_serverListTouchActive || touch.Index != _serverListTouchIndex)
            {
                return false;
            }

            bool shouldChooseTappedServer = !_serverListTouchDragging &&
                                            _serverListTouchMaxDistance <= ServerListTouchTapMovementThreshold &&
                                            !string.IsNullOrWhiteSpace(address) &&
                                            !string.IsNullOrWhiteSpace(_serverListTouchTapAddress) &&
                                            string.Equals(_serverListTouchTapAddress, address, StringComparison.Ordinal);
            ResetServerListTouchTracking();
            if (shouldChooseTappedServer)
            {
                ChooseServer(address!);
            }

            AcceptEvent();
            return true;
        }

        if (inputEvent is InputEventScreenDrag screenDrag && _serverListTouchActive)
        {
            if (screenDrag.Index != _serverListTouchIndex)
            {
                return false;
            }

            float dragDistance = screenDrag.Position.DistanceTo(_serverListTouchStartPosition);
            _serverListTouchMaxDistance = Mathf.Max(_serverListTouchMaxDistance, dragDistance);
            if (!_serverListTouchDragging && dragDistance >= ServerListTouchDragThreshold)
            {
                _serverListTouchDragging = true;
            }

            if (_serverListTouchDragging)
            {
                SetServerListScroll(_serverListTouchStartScroll - (screenDrag.Position.Y - _serverListTouchStartPosition.Y));
            }

            AcceptEvent();
            return true;
        }

        return false;
    }

    private void AdjustServerListScroll(float delta)
    {
        if (_listScroll == null)
        {
            return;
        }

        SetServerListScroll(_listScroll.ScrollVertical + delta);
    }

    private void SetServerListScroll(float value)
    {
        if (_listScroll == null)
        {
            return;
        }

        VScrollBar scrollbar = _listScroll.GetVScrollBar();
        float maxScroll = Mathf.Max((float)scrollbar.MaxValue - (float)scrollbar.Page, 0f);
        _listScroll.ScrollVertical = Mathf.RoundToInt(Mathf.Clamp(value, 0f, maxScroll));
    }

    private void ResetServerListTouchTracking()
    {
        _serverListTouchActive = false;
        _serverListTouchDragging = false;
        _serverListTouchTapAddress = null;
        _serverListTouchIndex = -1;
        _serverListTouchStartPosition = Vector2.Zero;
        _serverListTouchStartScroll = 0f;
        _serverListTouchMaxDistance = 0f;
    }

    private static string FormatMbps(double? value)
    {
        if (!value.HasValue) return "未设置";
        if (value.Value <= 0) return "0.00 Mbps";
        if (value.Value < 0.01) return "< 0.01 Mbps";
        return $"{value.Value:0.00} Mbps";
    }

    private void OnManualConnect()
    {
        string addr = (_manualInput?.Text ?? "").Trim();
        if (!string.IsNullOrEmpty(addr))
        {
            ChooseServer(addr);
        }
    }

    private void PersistPlayerDisplayName()
    {
        if (_displayNameInput == null)
        {
            return;
        }

        string playerDisplayName = LanConnectConfig.SanitizePlayerDisplayName(_displayNameInput.Text);
        _displayNameInput.Text = playerDisplayName;
        LanConnectConfig.PlayerDisplayName = playerDisplayName;
    }

    internal void ShowPlayerNameBlocked()
    {
        if (_playerNameErrorLabel != null)
        {
            _playerNameErrorLabel.Visible = true;
        }
        Show();
        Callable.From(() =>
        {
            if (IsInsideTree() && Visible)
            {
                _displayNameInput?.GrabFocus();
                _displayNameInput?.SelectAll();
            }
        }).CallDeferred();
    }

    private void ChooseServer(string address)
    {
        ResetServerListTouchTracking();
        PersistPlayerDisplayName();
        Hide();
        ServerChosen?.Invoke(address);
    }

    // ── Style helpers, driven by the active lobby theme's Shape ──

    private static StyleBoxFlat BuildPixelStyle(Color background, Color border, int borderWidth, int padding, int shadowSize)
    {
        LanConnectLobbyShape shape = LanConnectLobbyThemes.Current.Shape;
        int effectiveRadius = shape.CornerRadius;
        int effectiveBorderWidth = shape.PressDepth
            ? borderWidth
            : borderWidth >= 3 ? shape.PanelBorderWidth : borderWidth > 0 ? shape.ControlBorderWidth : 0;

        var style = new StyleBoxFlat
        {
            BgColor = background,
            BorderColor = border,
            BorderWidthLeft = effectiveBorderWidth,
            BorderWidthTop = effectiveBorderWidth,
            BorderWidthRight = effectiveBorderWidth,
            BorderWidthBottom = effectiveBorderWidth,
            CornerRadiusTopLeft = effectiveRadius,
            CornerRadiusTopRight = effectiveRadius,
            CornerRadiusBottomRight = effectiveRadius,
            CornerRadiusBottomLeft = effectiveRadius,
            AntiAliasing = effectiveRadius > 0,
            ContentMarginLeft = padding,
            ContentMarginTop = padding,
            ContentMarginRight = padding,
            ContentMarginBottom = padding,
        };

        if (shadowSize > 0)
        {
            switch (shape.Shadow)
            {
                case LanConnectLobbyShadowStyle.HardOffset:
                    style.ShadowColor = new Color(border, 0.55f);
                    style.ShadowSize = shadowSize;
                    style.ShadowOffset = new Vector2(shadowSize, shadowSize);
                    break;
                case LanConnectLobbyShadowStyle.SoftGlow:
                    style.ShadowColor = LanConnectLobbyThemes.Current.Palette.Glow;
                    style.ShadowSize = shape.ControlShadowSize;
                    style.ShadowOffset = new Vector2(0, 2);
                    break;
                default:
                    style.ShadowColor = new Color(0f, 0f, 0f, 0f);
                    style.ShadowSize = 0;
                    style.ShadowOffset = Vector2.Zero;
                    break;
            }
        }

        return style;
    }

    private static void ApplyButtonStyle(Button button, bool primary, bool danger)
    {
        Color normalBg = primary ? AccentColor : danger ? new Color(DangerColor, 0.9f) : CardColor;
        Color hoverBg = primary ? AccentBrightColor : danger ? LanConnectLobbyThemes.Current.Palette.DangerHover : SurfaceMutedColor;
        Color textColor = primary || danger ? PrimaryFgColor : TextStrongColor;

        button.AddThemeStyleboxOverride("normal", BuildPixelStyle(normalBg, BorderColor, 2, 8, 2));
        button.AddThemeStyleboxOverride("hover", BuildPixelStyle(hoverBg, BorderColor, 2, 8, 2));
        button.AddThemeStyleboxOverride("pressed", BuildPixelStyle(normalBg, BorderColor, 2, 8, 0));
        button.AddThemeStyleboxOverride("focus", BuildPixelStyle(normalBg, AccentColor, 2, 8, 0));
        button.AddThemeStyleboxOverride("disabled", BuildPixelStyle(SurfaceMutedColor, BorderColor, 2, 8, 0));
        button.AddThemeColorOverride("font_color", textColor);
        button.AddThemeColorOverride("font_hover_color", textColor);
        button.AddThemeColorOverride("font_pressed_color", textColor);
        button.AddThemeFontSizeOverride("font_size", 14);
    }

    private static void ApplyServerCardStyle(Button button)
    {
        button.AddThemeStyleboxOverride("normal", BuildPixelStyle(CardColor, BorderColor, 2, 6, 2));
        button.AddThemeStyleboxOverride("hover", BuildPixelStyle(SurfaceMutedColor, AccentColor, 2, 6, 2));
        button.AddThemeStyleboxOverride("pressed", BuildPixelStyle(SurfaceMutedColor, AccentColor, 2, 6, 0));
        button.AddThemeStyleboxOverride("focus", BuildPixelStyle(CardColor, AccentColor, 2, 6, 0));
    }

    private static void ApplyLineEditStyle(LineEdit input)
    {
        input.AddThemeStyleboxOverride("normal", BuildPixelStyle(InputBgColor, BorderColor, 2, 8, 0));
        input.AddThemeStyleboxOverride("focus", BuildPixelStyle(InputBgColor, AccentColor, 2, 8, 0));
        input.AddThemeColorOverride("font_color", TextStrongColor);
        input.AddThemeColorOverride("font_placeholder_color", TextMutedColor);
        input.AddThemeFontSizeOverride("font_size", 14);
    }
}

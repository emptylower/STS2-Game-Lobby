using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace Sts2LanConnect.Scripts;

internal readonly record struct LanConnectLobbyOverlayTestState(
    Rect2 RoomStageRect,
    Rect2 SidebarRect,
    Rect2 RoomDetailRect,
    Rect2 ServerChatRect,
    Rect2 CompactSidebarViewportRect,
    bool ServerPanelVisible,
    string SelectedRoomId,
    string SelectedRoomName,
    bool CompactSidebarScrollVisible,
    float RoomDetailMinimumHeight,
    float ServerChatMinimumHeight,
    IReadOnlyList<LanConnectNamedControlRect> FocusTargetRects,
    IReadOnlyList<Rect2> VisibleFocusTargetRects,
    LanConnectBasicChatPanelTestState ServerChatPanelState);

internal sealed partial class LanConnectLobbyOverlay : Control
{
    internal static LanConnectLobbyOverlay? Instance { get; private set; }

    private enum LobbyLayoutMode
    {
        Desktop,
        Compact
    }

    private enum RoomAccessFilter
    {
        All,
        Public,
        Locked
    }

    private const float RoomListWheelStep = 120f;
    private const float RoomListTouchDragThreshold = 12f;
    private const string RefreshFailureSwitchHint = "! 可能服务器拥堵，建议切换服务器";
    private const int CreateProtocolCompatId = 300;
    private const int CreateProtocolTailId = 301;
    private const double JoinCancelRevealDelaySeconds = 3d;

    // ── Palette / geometry, resolved from the active lobby theme ──
    // Every accessor below reads LanConnectLobbyThemes.Current, so a theme switch only needs
    // the node tree to be rebuilt (see RebuildForThemeChange) — no call site changes.
    private static LanConnectLobbyTheme LobbyTheme => LanConnectLobbyThemes.Current;
    private static LanConnectLobbyShape Shape => LobbyTheme.Shape;

    private static Color BackdropColor => LobbyTheme.Palette.Backdrop;
    private static Color FrameColor => LobbyTheme.Palette.Frame;
    private static Color SurfaceColor => LobbyTheme.Palette.Surface;
    private static Color SurfaceMutedColor => LobbyTheme.Palette.SurfaceMuted;
    private static Color AccentColor => LobbyTheme.Palette.Accent;
    private static Color AccentBrightColor => LobbyTheme.Palette.AccentBright;
    private static Color AccentMutedColor => LobbyTheme.Palette.AccentMuted;
    private static Color TextStrongColor => LobbyTheme.Palette.TextStrong;
    private static Color TextMutedColor => LobbyTheme.Palette.TextMuted;
    private static Color SuccessColor => LobbyTheme.Palette.Success;
    private static Color DangerColor => LobbyTheme.Palette.Danger;
    private static Color CardColor => LobbyTheme.Palette.Card;
    private static Color SecondaryColor => LobbyTheme.Palette.Secondary;
    private static Color InputBgColor => LobbyTheme.Palette.InputBg;
    private static Color BorderColor => LobbyTheme.Palette.Border;
    private static Color PrimaryFgColor => LobbyTheme.Palette.PrimaryFg;

    private static Color CardSelectedColor => LobbyTheme.Palette.CardSelected;
    private static Color BorderStrongColor => LobbyTheme.Palette.BorderStrong;
    private static Color WarningColor => LobbyTheme.Palette.Warning;
    private static Color DangerHoverColor => LobbyTheme.Palette.DangerHover;
    private static Color HoverBgColor => LobbyTheme.Palette.HoverBg;
    private static Color HoverFgColor => LobbyTheme.Palette.HoverFg;
    private static Color PressedBgColor => LobbyTheme.Palette.PressedBg;
    private static Color GlowColor => LobbyTheme.Palette.Glow;
    private static Color ModalVeilColor => LobbyTheme.Palette.ModalVeil;
    private static Color AccentSecondaryColor => LobbyTheme.Palette.AccentSecondary;
    private static Color SelectBadgeBgColor => LobbyTheme.Palette.SelectBadgeBg;
    private static Color SelectBadgeFgColor => LobbyTheme.Palette.SelectBadgeFg;

    /// <summary>Readable text/icon colour on top of the solid <see cref="DangerColor"/> fill.</summary>
    private static Color DangerFgColor => LobbyTheme.IsDark ? LobbyTheme.Palette.Backdrop : LobbyTheme.Palette.Card;

    private readonly List<LobbyRoomSummary> _rooms = new();
    private readonly List<LobbyAnnouncementItem> _announcements = new();

    private NMultiplayerSubmenu? _submenu;
    private NSubmenuStack? _stack;
    private Control? _loadingOverlay;
    private MarginContainer? _frameMargin;
    private Control? _headerContentHost;
    private bool _stackHeader;
    private HBoxContainer? _headerBrandRow;
    private Control? _mainContentHost;
    private HBoxContainer? _headerToolbar;
    private PanelContainer? _headerHealthPill;
    private Label? _headerTitleLabel;
    private Label? _headerSubtitleLabel;
    private Label? _heroTitleLabel;
    private Label? _heroSubtitleLabel;
    private Control? _roomStagePanel;
    private VBoxContainer? _sidebarContainer;
    private Control? _roomDetailPanel;
    private PanelContainer? _serverChatFrame;
    private LanConnectBasicChatPanel? _serverChatPanel;
    private ScrollContainer? _compactSidebarScroll;
    private Label? _selectedRoomNameLabel;
    private Label? _selectedRoomHostLabel;
    private Label? _selectedRoomPlayersLabel;
    private Label? _selectedRoomModeLabel;
    private Label? _selectedRoomVersionLabel;
    private Label? _selectedRoomProtocolLabel;
    private Label? _selectedRoomAccessLabel;
    private LobbyAnnouncementCarousel? _announcementCarousel;
    private Control? _settingsSection;
    private Label? _networkSummaryLabel;
    private LineEdit? _displayNameInput;
    private readonly Dictionary<LineEdit, Action> _lengthCounterUpdaters = new();
    private VBoxContainer? _networkSettingsContainer;
    private Button? _toggleNetworkSettingsButton;
    private Button? _toggleSensitiveNetworkButton;
    private Button? _applyServerOverrideButton;
    private Button? _clearNetworkOverridesButton;
    private Button? _chooseDirectoryServerButton;
    private LineEdit? _serverBaseUrlInput;
    private LineEdit? _createRoomTokenInput;
    private Label? _statusLabel;
    private Label? _healthIndicatorLabel;
    private Label? _healthIndicatorLatencyLabel;
    private Control? _healthIndicatorDot;
    private Label? _statusHealthValueLabel;
    private Control? _statusHealthValueIcon;
    private Label? _statusLatencyValueLabel;
    private Label? _statusRoomCountValueLabel;
    private Label? _roomListSummaryLabel;
    private Label? _pageSummaryLabel;
    private HBoxContainer? _roomPagerRow;
    private ScrollContainer? _roomListScroll;
    private VBoxContainer? _roomListContainer;
    private LineEdit? _roomSearchInput;
    private Button? _roomFilterMenuButton;
    private Button? _clearRoomSearchButton;
    private Control? _filterDialogContainer;
    private Button? _filterPublicButton;
    private Button? _filterLockedButton;
    private Button? _filterJoinableButton;
    private static readonly (string Key, string Label)[] FilterModes =
    [
        ("standard", "标准"), ("blitz", "极速"), ("dread", "恐惧"), ("custom", "自定义"), ("daily", "每日挑战")
    ];
    private readonly HashSet<string> _selectedModes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selectedVersions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _modeButtons = new();
    private readonly Dictionary<string, Button> _versionButtons = new(StringComparer.OrdinalIgnoreCase);
    private HFlowContainer? _versionRow;
    private Label? _matchCount;
    private Label? _actionAvailabilityLabel;
    private GlyphIcon? _createStatus;
    private GlyphIcon? _joinStatus;
    private GlyphIcon? _syncStatus;
    private bool _hasSyncedRooms;
    private int _roomsPerPage = LanConnectConstants.LobbyRoomsPerPage;
    private readonly HashSet<string> _newRoomIds = new(StringComparer.Ordinal);
    private Label? _refreshCaption;
    private const int RoomGap = 6;
    private const int RoomHeight = 80;
    private Button? _refreshButton;
    private Button? _createButton;
    private Button? _joinButton;
    private Button? _pagePreviousButton;
    private Button? _pageNextButton;
    private Button? _closeRoomButton;
    private Button? _closeButton;
    private Button? _settingsButton;
    private Button? _themeButton;
    private Control? _themeMenuContainer;
    private PanelContainer? _themeMenuPanel;
    private Button? _repairSaveButton;
    private Button? _copyDebugReportButton;
    private Control? _createDialogContainer;
    private PanelContainer? _createDialogCard;
    private VBoxContainer? _createDialogBody;
    private Label? _createDialogErrorLabel;
    private LineEdit? _roomNameInput;
    private OptionButton? _roomTypeOption;
    private int _selectedCreateGameModeId;
    private Button? _protocolCompatButton;
    private Button? _protocolTailButton;
    private Label? _protocolProfileHintLabel;
    private Button? _createDialogSubmitButton;
    private int? _selectedCreateProtocolId = CreateProtocolTailId;
    private LanConnectProtocolOffer? _testCreateProtocolOfferOverride;
    private bool? _testStandaloneTailRuntimeAvailableOverride;
    private LineEdit? _roomPasswordInput;
    private SpinBox? _maxPlayersSpinBox;
    private Label? _maxPlayersHintLabel;
    private Control? _createGuardDialogContainer;
    private Label? _createGuardDialogTitle;
    private Label? _createGuardDialogMessage;
    private Label? _createGuardDialogDetail;
    private Button? _createGuardContinueButton;
    private Control? _joinPasswordDialogContainer;
    private Label? _joinPasswordDialogTitle;
    private Label? _joinPasswordDialogErrorLabel;
    private LineEdit? _joinPasswordInput;
    private LobbyRoomSummary? _pendingPasswordJoinRoom;
    private string? _pendingPasswordDesiredSavePlayerNetId;
    private Control? _progressDialogContainer;
    private Label? _progressDialogTitle;
    private Label? _progressDialogMessage;
    private Label? _progressDialogHint;
    private Button? _progressDialogCancelButton;
    private Control? _resumeSlotDialogContainer;
    private Label? _resumeSlotDialogTitle;
    private Label? _resumeSlotDialogErrorLabel;
    private VBoxContainer? _resumeSlotDialogOptions;
    private Control? _inviteConfirmDialogContainer;
    private Label? _inviteConfirmDialogMessage;
    private LanConnectInvitePayload? _pendingInvitePayload;
    private LobbyRoomSummary? _pendingResumeJoinRoom;
    private string? _pendingResumeJoinPassword;
    private LanConnectServerContextLease? _pendingResumeJoinContextLease;
    private string? _pendingResumeJoinServer;
    private bool _networkFieldsRevealed;
    private bool _refreshInFlight;
    private bool _actionInFlight;
    private double _timeUntilAutoRefresh;
    private double _progressDialogTick;
    private double _progressDialogVisibleDuration;
    private int _progressDialogDotCount;
    private int _currentPageIndex;
    private int _consecutiveRefreshFailures;
    private double _lastLobbyRttMs = -1d;
    private string? _selectedRoomId;
    private string _roomSearchQuery = string.Empty;
    private string _lastActionDebugState = string.Empty;
    private string _lastStatusMessage = string.Empty;
    private string _progressDialogBaseMessage = string.Empty;
    private bool _roomListTouchActive;
    private bool _roomListTouchDragging;
    private Vector2 _roomListTouchStartPosition;
    private float _roomListTouchStartScroll;
    private string? _roomListTouchTapRoomId;
    private LobbyLayoutMode _layoutMode = LobbyLayoutMode.Desktop;
    private bool _joinableOnlyFilter;
    private bool _showPublicRooms = true;
    private bool _showLockedRooms = true;
    private bool _progressDialogAllowCancel;
    private double _healthPulseTime;
    private Color _healthIndicatorDotColor = SuccessColor;
    private CancellationTokenSource? _activeJoinCancellationSource;
    private Control? _dialogReturnFocusTarget;
    private Control? _progressDialogReturnFocusTarget;
    private string? _pendingRoomCardFocusRestoreId;
    /// <summary>Room id the room stage last rendered as selected (focus can move _selectedRoomId ahead of it).</summary>
    private string? _stageSelectedRoomId;
    private LanConnectChatChannelState? _testServerChatState;
    private Func<string, Task>? _testServerChatSend;
    private Func<string, Task>? _testServerChatRetry;
    private Func<string, Task<CancellationToken>>? _testServerSwitch;
    private Action<Func<string, Task>, Action, Action>? _testServerPickerLauncher;
    private Func<CancellationToken, Task<bool>>? _testServerRefresh;
    private string? _testDefaultServer;
    private bool? _testHasAvailableLobbyEndpoint;
    private string? _testAppliedServerOverride;
    private bool _testAppliedServerOverrideInitialized;
    private string? _failedServerOverride;
    private bool _serverPickerOpen;
    private int _pendingModSyncResumeInFlight;
    private long _serverChatPresentationRevision = -1;
    private bool _testMode;
    private float? _uiScaleOverride;
    private Control? _scaleRoot;
    private Label? _scaleLabel;
    private readonly Dictionary<int, Button> _scaleButtons = new();
    private bool _androidLayout;
    private bool _threeColumns;
    private ScrollContainer? _detailsScroll;
    private int _scaleChoice;
    private float _sidebarFraction = 0.25f;
    private static readonly int[] ScaleChoices = [0, 100, 125, 150, 175, 200];
    private LanConnectLanHostModeAvailability? _testCreateGameModeAvailability;
    private Action<string, string>? _testCreateGameModePopup;

    internal LanConnectLobbyOverlayTestState TestState => new(
        RectForTests(_roomStagePanel),
        RectForTests(_compactSidebarScroll ?? (Control?)_sidebarContainer),
        RectForTests(_roomDetailPanel),
        RectForTests(_serverChatFrame),
        RectForTests(_compactSidebarScroll),
        _serverChatFrame?.Visible == true && _serverChatPanel?.Visible == true,
        _selectedRoomId ?? string.Empty,
        GetSelectedRoom()?.RoomName ?? string.Empty,
        _compactSidebarScroll?.Visible == true && _compactSidebarScroll.IsInsideTree(),
        _roomDetailPanel?.CustomMinimumSize.Y ?? 0f,
        _serverChatFrame?.CustomMinimumSize.Y ?? 0f,
        LobbyFocusTargetRectsForTests(),
        VisibleLobbyFocusTargetRectsForTests(),
        _serverChatPanel?.TestState ?? default);

    internal LanConnectBasicChatPanel ServerChatPanelForTests =>
        _serverChatPanel ?? throw new InvalidOperationException("The lobby server chat panel has not been built.");

    internal bool ItemLinkCaptureBlocked =>
        IsAnyDialogVisible() ||
        _serverChatPanel?.DraftHasFocus == true ||
        _serverChatPanel?.PopupVisible == true;

    internal bool TryInsertItemAndFocus(
        LanConnectChatChannelState expectedState,
        LanConnectItemRun run)
    {
        if (_serverChatPanel?.CanInsertItem(expectedState) != true)
        {
            return false;
        }

        bool wasVisible = Visible;
        Control? previousFocus = GetViewport().GuiGetFocusOwner();
        bool openedForInsert = !Visible;
        bool committed = false;
        using LanConnectBasicChatPanel.VisibilityPublishScope visibilityScope =
            _serverChatPanel.SuppressVisibilityPublishing();
        try
        {
            if (openedForInsert)
            {
                ShowForItemInsertProvisional();
            }
            RefreshServerChatPresentation(force: true, publishStateVisibility: false);
            committed = _serverChatPanel.TryInsertItemAndFocus(expectedState, run);
            if (!committed)
            {
                return false;
            }
            visibilityScope.Complete();
            try
            {
                if (openedForInsert)
                {
                    ShowOverlayCore(startConnectivity: false, publishChatVisibility: true);
                    _timeUntilAutoRefresh = Math.Max(
                        _timeUntilAutoRefresh,
                        LanConnectConstants.LobbyRefreshIntervalSeconds);
                }
                else
                {
                    RefreshServerChatPresentation(force: true, publishStateVisibility: true);
                }
            }
            catch
            {
                // The draft is committed; formal visibility publication is best-effort.
            }
            return true;
        }
        catch
        {
            return committed;
        }
        finally
        {
            if (!committed)
            {
                RestoreItemInsertUi(wasVisible, previousFocus);
            }
        }
    }

    internal void HideForTests() => HideOverlayCore(
        persistSettings: false,
        publishChatVisibility: true);

    private void ShowForItemInsertProvisional()
    {
        Visible = true;
        RefreshServerChatPresentation(force: true, publishStateVisibility: false);
    }

    private void RestoreItemInsertUi(bool wasVisible, Control? previousFocus)
    {
        try
        {
            if (!wasVisible && Visible)
            {
                Visible = false;
            }
        }
        catch
        {
            // Focus restoration below is still useful if hiding itself fails.
        }

        if (previousFocus != null &&
            GodotObject.IsInstanceValid(previousFocus) &&
            previousFocus.IsInsideTree() &&
            previousFocus.IsVisibleInTree())
        {
            previousFocus.GrabFocus();
        }
        else
        {
            GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
        }
    }

    public void Initialize(NMultiplayerSubmenu submenu, NSubmenuButton templateButton, NSubmenuStack stack, Control loadingOverlay)
    {
        _ = templateButton;
        _submenu = submenu;
        _stack = stack;
        _loadingOverlay = loadingOverlay;
        BuildUi();
        HideOverlay();
    }

    internal void ConfigureForTests(
        Vector2I viewportSize,
        LanConnectChatChannelState serverState,
        IReadOnlyList<LobbyRoomSummary> rooms,
        Func<string, Task> send,
        Func<string, Task> retry,
        float? uiScale = null,
        Func<string, Task<CancellationToken>>? switchServer = null,
        string? defaultServer = null,
        Action<Func<string, Task>, Action, Action>? launchServerPicker = null,
        Func<CancellationToken, Task<bool>>? refreshServer = null)
    {
        ArgumentNullException.ThrowIfNull(serverState);
        ArgumentNullException.ThrowIfNull(rooms);
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(retry);
        _testServerChatState = serverState;
        _testServerChatSend = send;
        _testServerChatRetry = retry;
        _testServerSwitch = switchServer;
        _testServerPickerLauncher = launchServerPicker;
        _testServerRefresh = refreshServer;
        _testDefaultServer = defaultServer;
        _uiScaleOverride = uiScale.HasValue ? Math.Max(1f, uiScale.Value) : null;
        _testMode = true;
        _rooms.Clear();
        _rooms.AddRange(rooms);
        _selectedRoomId = _rooms.FirstOrDefault()?.RoomId;
        BuildUi();
        Visible = true;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        RebuildRoomStage();
        RefreshSelectedRoomDetails();
        RefreshServerChatPresentation(force: true);
        SetProcess(true);
    }

    public override void _EnterTree()
    {
        Instance = this;
    }

    public override void _ExitTree()
    {
        if (ReferenceEquals(Instance, this))
        {
            Instance = null;
        }
    }

    internal Task RefreshLayoutForTests(Vector2I viewportSize)
    {
        Size = viewportSize;
        ApplyResponsiveLayout();
        RefreshSelectedRoomDetails();
        RefreshServerChatPresentation(force: true);
        return Task.CompletedTask;
    }

    internal void ScrollCompactSidebarToChatForTests()
    {
        if (_compactSidebarScroll?.GetVScrollBar() is not ScrollBar bar)
        {
            return;
        }
        bar.Value = Math.Max(bar.MinValue, bar.MaxValue - bar.Page);
    }

    internal void FocusLobbyTargetForTests(int index)
    {
        IReadOnlyList<Control> targets = AllLobbyFocusTargetsForTests();
        if (index < 0 || index >= targets.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        targets[index].GrabFocus();
    }

    internal Rect2 FocusedControlRectForTests() =>
        RectForTests(GetViewport()?.GuiGetFocusOwner());

    internal void SelectRoomForTests(string roomId)
    {
        LobbyRoomSummary? room = _rooms.Find(candidate =>
            string.Equals(candidate.RoomId, roomId, StringComparison.Ordinal));
        if (room == null)
        {
            throw new ArgumentException("The requested room does not exist.", nameof(roomId));
        }
        _selectedRoomId = room.RoomId;
        RebuildRoomStage();
        RefreshSelectedRoomDetails();
    }

    internal void RebindServerChatForTests(LanConnectChatChannelState serverState)
    {
        ArgumentNullException.ThrowIfNull(serverState);
        _testServerChatState = serverState;
    }

    internal void SetServerOverrideDraftForTests(string value)
    {
        if (_serverBaseUrlInput == null)
        {
            throw new InvalidOperationException("The server override input has not been built.");
        }
        _serverBaseUrlInput.Text = value;
        OnServerOverrideTextChanged(value);
    }

    internal void PersistSettingsForTests() => PersistSettings();

    internal Task ApplyServerOverrideForTests() => ApplyServerOverrideAsync();

    internal Task ClearNetworkOverridesForTests() => ClearNetworkOverridesAsync();

    internal bool ServerOverrideApplyEnabledForTests => _applyServerOverrideButton?.Disabled == false;

    internal bool DirectoryServerButtonEnabledForTests => _chooseDirectoryServerButton?.Disabled == false;

    internal bool ClearNetworkOverridesEnabledForTests => _clearNetworkOverridesButton?.Disabled == false;

    internal bool RefreshButtonEnabledForTests => _refreshButton?.Disabled == false;

    internal bool ServerPickerOpenForTests => _serverPickerOpen;

    internal bool AnyDialogVisibleForTests => IsAnyDialogVisible();

    internal int? SelectedCreateProtocolIdForTests => _selectedCreateProtocolId;

    internal string CreateProtocolDescriptionForTests => GetSelectedCreateProtocolDescription();

    internal bool CreateDialogSubmitEnabledForTests => _createDialogSubmitButton?.Disabled == false;

    internal void SetCreateProtocolOfferOverrideForTests(
        LanConnectProtocolOffer? offer,
        bool? standaloneTailRuntimeAvailable = null)
    {
        _testCreateProtocolOfferOverride = offer;
        _testStandaloneTailRuntimeAvailableOverride = standaloneTailRuntimeAvailable;
        RefreshProtocolProfileOptionAvailability();
    }

    internal int SelectedCreateGameModeIdForTests => _selectedCreateGameModeId;

    internal Rect2 CreateDialogCardRectForTests => RectForTests(_createDialogCard);

    internal Rect2 CreateDialogBodyRectForTests => RectForTests(_createDialogBody);

    internal void SelectCreateProtocolForTests(int protocolId)
    {
        SelectCreateProtocol(protocolId);
    }

    internal void OpenCreateDialogForTests()
    {
        if (_createDialogContainer == null || _roomNameInput == null || _roomPasswordInput == null || _roomTypeOption == null)
        {
            return;
        }

        SetTrackedLineEditText(_roomNameInput, GetSuggestedRoomName());
        ResetCreateGameModeSelection();
        RefreshCreateGameModeAvailability();
        SelectDefaultCreateProtocol();
        RefreshProtocolProfileOptionAvailability();
        SetTrackedLineEditText(_roomPasswordInput, string.Empty);
        if (_maxPlayersSpinBox != null)
        {
            _maxPlayersSpinBox.Value = LanConnectConstants.ProtocolMaxPlayers;
            UpdateMaxPlayersHint();
        }

        ShowCreateDialogError(string.Empty, visible: false);
        _createDialogContainer.Visible = true;
    }

    internal void SetCreateGameModeAvailabilityForTests(
        LanConnectLanHostModeAvailability availability)
    {
        _testCreateGameModeAvailability = availability;
        RefreshCreateGameModeAvailability();
    }

    internal void SetCreateGameModePopupForTests(Action<string, string> showPopup)
    {
        _testCreateGameModePopup = showPopup;
    }

    internal IReadOnlyList<string> CreateGameModeOptionLabelsForTests()
    {
        if (_roomTypeOption == null)
        {
            return [];
        }

        return Enumerable.Range(0, _roomTypeOption.ItemCount)
            .Select(_roomTypeOption.GetItemText)
            .ToArray();
    }

    internal void SelectCreateGameModeForTests(int gameModeId)
    {
        if (_roomTypeOption == null)
        {
            return;
        }

        int index = FindCreateGameModeIndex(gameModeId);
        if (index < 0)
        {
            return;
        }

        _roomTypeOption.Select(index);
        _roomTypeOption.EmitSignal(OptionButton.SignalName.ItemSelected, index);
    }

    internal static string CreateProtocolDescriptionForTestsStatic(int protocolId) =>
        GetProtocolProfileDescription(ProtocolProfileFromCreateId(protocolId));

    internal static LanConnectCreateRoomIntent BuildCreateRoomIntentForTests(
        int protocolId,
        int maxPlayers,
        LanConnectProtocolOffer offer) =>
        BuildCreateRoomIntent(protocolId, maxPlayers, offer);

    internal static bool IsCreateProtocolSelectableForTests(
        int protocolId,
        LanConnectProtocolOffer offer,
        bool standaloneTailRuntimeAvailable) =>
        IsCreateProtocolSelectable(protocolId, offer, standaloneTailRuntimeAvailable);

    internal IReadOnlyList<string> VisibleLabelTextsForTests() =>
        FindChildren("*", "Label", recursive: true, owned: false)
            .OfType<Label>()
            .Where(static label => label.Visible)
            .Select(static label => label.Text)
            .ToArray();

    internal IReadOnlyList<string> CreateProtocolOptionLabelsForTests()
        => ["新协议", "兼容旧版 Mod"];

    internal IReadOnlyList<bool> CreateProtocolOptionDisabledStatesForTests()
        => [_protocolTailButton?.Disabled ?? true, _protocolCompatButton?.Disabled ?? true];

    internal IReadOnlyList<Rect2> CreateProtocolChoiceRectsForTests() =>
        new[] { _protocolTailButton, _protocolCompatButton }
            .Where(static button => button != null)
            .Select(static button => button!.GetGlobalRect())
            .ToArray();

    internal void PressCreateProtocolForTests(int protocolId)
    {
        Button? button = protocolId == CreateProtocolTailId
            ? _protocolTailButton
            : _protocolCompatButton;
        button?.EmitSignal(Button.SignalName.Pressed);
    }

    internal bool HasPendingInviteForTests => _pendingInvitePayload != null;

    internal void SetEndpointAvailableForTests(bool? available) =>
        _testHasAvailableLobbyEndpoint = available;

    internal bool CreateRoomButtonEnabledForTests => _createButton?.Disabled == false;

    internal bool JoinRoomButtonEnabledForTests => _joinButton?.Disabled == false;

    internal string LastStatusMessageForTests => _lastStatusMessage;

    internal void SetPersistedServerOverrideForTests(string value)
    {
        _testAppliedServerOverride = value;
        _testAppliedServerOverrideInitialized = true;
        UpdateServerOverrideButtons();
    }

    internal void SetRefreshInFlightForTests(bool value)
    {
        _refreshInFlight = value;
        UpdateServerOverrideButtons();
    }

    internal void OpenServerPickerForTests() => OpenServerPicker();

    /// <summary>
    /// Replays what a real mouse click does to a room card: the viewport grabs focus first
    /// (FocusEntered → OnRoomCardFocused), then gui_input delivers the button press.
    /// </summary>
    internal void ClickRoomCardForTests(string roomId)
    {
        Control? card = _roomListContainer?.GetChildren().OfType<Control>()
            .FirstOrDefault(c => c.HasMeta("room_id") && c.GetMeta("room_id").AsString() == roomId);
        if (card == null)
        {
            throw new InvalidOperationException($"room card {roomId} not rendered");
        }

        card.GrabFocus();
        InputEventMouseButton press = new() { ButtonIndex = MouseButton.Left, Pressed = true };
        card.EmitSignal(Control.SignalName.GuiInput, press);
    }

    internal bool RoomCardShowsSelectBadgeForTests(string roomId)
    {
        Control? card = _roomListContainer?.GetChildren().OfType<Control>()
            .FirstOrDefault(c => c.HasMeta("room_id") && c.GetMeta("room_id").AsString() == roomId);
        return card != null && card.FindChildren("*", "Label", recursive: true, owned: false)
            .OfType<Label>().Any(l => l.IsVisibleInTree() && l.Text == UiText("SELECT"));
    }

    internal void OpenThemeMenuForTests()
    {
        if (_themeMenuContainer is { Visible: false })
        {
            ToggleThemeMenu();
        }
    }

    public override void _Process(double delta)
    {
        AnimateProgressDialog(delta);
        AnimateHealthIndicator(delta);
        RefreshServerChatPresentation();

        if (_testMode || !Visible || _refreshInFlight || _serverPickerOpen)
        {
            return;
        }

        _timeUntilAutoRefresh -= delta;
        if (_timeUntilAutoRefresh <= 0d)
        {
            TaskHelper.RunSafely(RefreshRoomsAsync(userInitiated: false));
        }
    }

    public void ShowOverlay()
    {
        ShowOverlayCore(startConnectivity: true, publishChatVisibility: true);
    }

    private void ShowOverlayCore(bool startConnectivity, bool publishChatVisibility)
    {
        GD.Print("sts2_lan_connect overlay: show requested");
        if (LanConnectDegradedMode.TryConsumeLobbyEntryNotice(out LanConnectProtocolFailure degradedNotice))
        {
            LanConnectProtocolUiMessages.Present(degradedNotice);
        }

        SetUnderlyingMenuVisible(false);
        Visible = true;
        RefreshServerChatPresentation(force: true, publishStateVisibility: publishChatVisibility);
        SyncSettingsInputsFromConfig();
        ApplyResponsiveLayout();
        EnsureAnnouncementFallback();
        RebuildRoomStage();
        UpdateActionButtons();
        FocusInitialLobbyControl();
        if (startConnectivity)
        {
            CheckClipboardForInviteCode();
            TaskHelper.RunSafely(ResumePendingModSyncJoinOrRefreshAsync());
        }
    }

    private async Task ResumePendingModSyncJoinOrRefreshAsync()
    {
        if (Interlocked.CompareExchange(ref _pendingModSyncResumeInFlight, 1, 0) != 0)
        {
            return;
        }
        try
        {
            LanConnectPendingModSyncJoinStore store = LanConnectPendingModSyncJoinStore.CreateDefault();
            if (store.Load() == null)
            {
                await CheckConnectivityAndRefreshAsync();
                return;
            }

            using PendingModSyncResumePorts ports = new(this);
            LanConnectPendingModSyncResumeCoordinator coordinator = new(store, ports);
            SetStatus("正在恢复 MOD 同步前的加入请求...");
            LanConnectPendingModSyncResumeOutcome outcome = await coordinator.ResumeAsync();
            switch (outcome)
            {
                case LanConnectPendingModSyncResumeOutcome.RoomMissing:
                    SetStatus("原房间已不存在，已清除恢复请求。");
                    await RefreshRoomsAsync(userInitiated: true);
                    break;
                case LanConnectPendingModSyncResumeOutcome.Canceled:
                    SetStatus("已取消恢复加入，恢复请求已清除。");
                    break;
                case LanConnectPendingModSyncResumeOutcome.NoPending:
                    await CheckConnectivityAndRefreshAsync();
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("恢复加入已取消。");
        }
        catch (Exception ex)
        {
            GD.PushWarning($"sts2_lan_connect mod_sync_resume: {ex.Message}");
            SetStatus("暂时无法恢复加入；将在 15 分钟有效期内保留请求。");
        }
        finally
        {
            Volatile.Write(ref _pendingModSyncResumeInFlight, 0);
        }
    }

    public override void _Input(InputEvent inputEvent)
    {
        if (HandleLobbyKeyInput(inputEvent))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _UnhandledInput(InputEvent inputEvent)
    {
        if (HandleLobbyKeyInput(inputEvent))
        {
            AcceptEvent();
        }
    }

    private bool HandleLobbyKeyInput(InputEvent inputEvent)
    {
        if (!Visible || inputEvent is not InputEventKey { Pressed: true, Echo: false } keyEvent)
        {
            return false;
        }

        if (FindChildren("LanConnectModSyncDialog", "Control", recursive: true, owned: false)
            .OfType<Control>()
            .Any(dialog => dialog.IsVisibleInTree()))
        {
            return false;
        }

        if (keyEvent.Keycode == Key.Escape)
        {
            if (CloseTopmostDialogFromKeyboard())
            {
                return true;
            }

            HideOverlay();
            return true;
        }

        if (keyEvent.Keycode == Key.F7)
        {
            return HandleInviteHotkey();
        }

        if (TryMoveFocusFromKeyboard(keyEvent))
        {
            return true;
        }

        return false;
    }

    private bool HandleInviteHotkey()
    {
        bool inviteDialogVisible = _inviteConfirmDialogContainer?.Visible == true;
        LanConnectInviteEntryDecision inviteDecision = LanConnectInviteEntryDecider.Decide(DisplayServer.ClipboardGet());
        LanConnectAccessibilityHotkeyRoute route = LanConnectAccessibilityHotkeyRouter.Route(
            LanConnectAccessibilityHotkey.F7Invite,
            new LanConnectAccessibilityHotkeyContext(
                TextInputHasFocus: LanConnectAccessibilityKeyboard.IsTextInput(GetViewport().GuiGetFocusOwner()),
                InviteDialogVisible: inviteDialogVisible && _pendingInvitePayload != null,
                ClipboardHasInvite: inviteDecision.Action == LanConnectInviteEntryAction.ShowInvite,
                ChatAvailable: false));

        switch (route.Action)
        {
            case LanConnectAccessibilityHotkeyAction.AcceptVisibleInvite:
                TaskHelper.RunSafely(AcceptInviteAsync());
                return true;
            case LanConnectAccessibilityHotkeyAction.ShowClipboardInvite when inviteDecision.Payload != null:
                ShowInviteConfirmDialog(inviteDecision.Payload);
                return true;
            default:
                return false;
        }
    }

    private bool CloseTopmostDialogFromKeyboard()
    {
        if (_themeMenuContainer?.Visible == true)
        {
            CloseThemeMenu();
            return true;
        }

        if (_progressDialogContainer?.Visible == true)
        {
            if (_progressDialogAllowCancel)
            {
                CancelActiveJoinRequest();
            }

            return true;
        }

        if (_inviteConfirmDialogContainer?.Visible == true)
        {
            CloseInviteConfirmDialog();
            return true;
        }

        if (_resumeSlotDialogContainer?.Visible == true)
        {
            CloseResumeSlotDialog();
            return true;
        }

        if (_joinPasswordDialogContainer?.Visible == true)
        {
            CloseJoinPasswordDialog();
            return true;
        }

        if (_createGuardDialogContainer?.Visible == true)
        {
            CloseCreateGuardDialog();
            return true;
        }

        if (_createDialogContainer?.Visible == true)
        {
            CloseCreateDialog();
            return true;
        }

        if (_filterDialogContainer?.Visible == true)
        {
            CloseFilterDialog();
            return true;
        }

        if (_settingsSection?.Visible == true)
        {
            ToggleSettingsVisibility();
            return true;
        }

        return false;
    }

    private void RememberDialogReturnFocus()
    {
        _dialogReturnFocusTarget = CaptureFocusTarget();
    }

    private void RestoreDialogReturnFocus()
    {
        RestoreFocusTarget(ref _dialogReturnFocusTarget);
    }

    private void RememberProgressDialogReturnFocus()
    {
        _progressDialogReturnFocusTarget = CaptureFocusTarget();
    }

    private void RestoreProgressDialogReturnFocus()
    {
        RestoreFocusTarget(ref _progressDialogReturnFocusTarget);
    }

    private Control? CaptureFocusTarget()
    {
        Control? focusOwner = GetViewport()?.GuiGetFocusOwner();
        return focusOwner != null && GodotObject.IsInstanceValid(focusOwner) ? focusOwner : null;
    }

    private void RestoreFocusTarget(ref Control? focusTarget)
    {
        Control? target = focusTarget;
        focusTarget = null;
        if (target != null && GodotObject.IsInstanceValid(target) && target.IsInsideTree() && target.Visible)
        {
            target.GrabFocus();
        }
        else
        {
            _refreshButton?.GrabFocus();
        }
    }

    private async Task CheckConnectivityAndRefreshAsync()
    {
        if (!HasAvailableLobbyEndpoint())
        {
            GD.Print("sts2_lan_connect overlay: no lobby endpoint configured, opening server picker");
            OpenServerPicker();
            return;
        }

        try
        {
            using LobbyApiClient apiClient = LobbyApiClient.CreateConfigured();
            LobbyHealthResponse health = await apiClient.GetHealthAsync();
            if (health.CreateRoomGuardStatus == "block")
            {
                GD.Print("sts2_lan_connect overlay: current server blocks room creation, auto-opening server picker");
                SetStatus("当前服务器不允许创建房间，建议切换。");
                OpenServerPicker();
                return;
            }

            GD.Print("sts2_lan_connect overlay: connectivity check passed, proceeding with refresh");
        }
        catch (Exception ex)
        {
            GD.Print($"sts2_lan_connect overlay: connectivity check failed ({ex.Message}), auto-opening server picker");
            SetStatus("当前服务器无法连接，建议切换。");
            OpenServerPicker();
            return;
        }

        await RefreshRoomsAsync(userInitiated: false);
    }

    private void HideOverlay()
    {
        HideOverlayCore(persistSettings: true, publishChatVisibility: true);
    }

    private void HideOverlayCore(bool persistSettings, bool publishChatVisibility)
    {
        LanConnectLobbyRuntime.Instance?.CancelReferenceMode(
            LanConnectReferenceModeExitReason.OverlayClosed);
        GD.Print("sts2_lan_connect overlay: hide requested");
        if (persistSettings)
        {
            PersistSettings();
        }
        if (_settingsSection != null) _settingsSection.Visible = false;
        Visible = false;
        RefreshServerChatPresentation(force: true, publishStateVisibility: publishChatVisibility);
        ResetRoomListTouchTracking();
        SetUnderlyingMenuVisible(true);

        if (_createDialogContainer != null)
        {
            _createDialogContainer.Visible = false;
        }

        if (_createGuardDialogContainer != null)
        {
            _createGuardDialogContainer.Visible = false;
        }

        if (_joinPasswordDialogContainer != null)
        {
            _joinPasswordDialogContainer.Visible = false;
        }

        if (_resumeSlotDialogContainer != null)
        {
            _resumeSlotDialogContainer.Visible = false;
        }

        if (_inviteConfirmDialogContainer != null)
        {
            _inviteConfirmDialogContainer.Visible = false;
        }

        HideProgressDialog();
        _dialogReturnFocusTarget = null;
        _progressDialogReturnFocusTarget = null;
        _pendingRoomCardFocusRestoreId = null;
    }

    private void BuildUi()
    {
        _androidLayout = OperatingSystem.IsAndroid() || OS.GetName() == "Android";
        LanConnectLobbyFonts.Apply(this, _submenu?.GetThemeFont("font", "Label"), _androidLayout);
        Name = LanConnectConstants.LobbyOverlayName;
        Visible = false;
        ProcessMode = ProcessModeEnum.Always;
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
        SetAnchorsPreset(LayoutPreset.FullRect);
        Connect(Control.SignalName.Resized, Callable.From(ApplyResponsiveLayout));

        LobbyBackdrop backdrop = new();
        backdrop.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(backdrop);

        int savedScale = _testMode ? 0 : LanConnectConfig.LobbyScalePercent;
        _scaleChoice = ScaleChoices.Contains(savedScale) ? savedScale : 0;
        _scaleRoot = new Control { Name = "LobbyScaleRoot", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_scaleRoot);

        _frameMargin = new MarginContainer();
        _frameMargin.SetAnchorsPreset(LayoutPreset.FullRect);
        _scaleRoot.AddChild(_frameMargin);

        VBoxContainer root = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        root.AddThemeConstantOverride("separation", 8);
        _frameMargin.AddChild(root);

        root.AddChild(BuildHeaderRow());
        root.AddChild(BuildAnnouncementSection());
        root.AddChild(BuildMainContent());
        ApplyPassiveMouseFilterRecursive(root);

        _settingsSection = BuildSettingsSection();
        _scaleRoot.AddChild(_settingsSection);
        _scaleRoot.AddChild(BuildCreateDialog());
        _scaleRoot.AddChild(BuildCreateGuardDialog());
        _scaleRoot.AddChild(BuildJoinPasswordDialog());
        _scaleRoot.AddChild(BuildProgressDialog());
        _scaleRoot.AddChild(BuildResumeSlotDialog());
        _scaleRoot.AddChild(BuildFilterDialog());
        _scaleRoot.AddChild(BuildInviteConfirmDialog());
        _scaleRoot.AddChild(BuildThemeMenu());
        ApplyResponsiveLayout();
    }

    private Control BuildHeaderRow()
    {
        VBoxContainer section = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        section.AddThemeConstantOverride("separation", 10);

        // Wrap entire header in a pixel-border panel
        PanelContainer headerFrame = CreatePixelBorderPanel(background: CardColor, padding: 7);
        headerFrame.Name = "LobbyHeader";
        headerFrame.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        section.AddChild(headerFrame);

        _headerContentHost = new Control
        {
            CustomMinimumSize = new Vector2(0f, 52f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        headerFrame.AddChild(_headerContentHost);

        _headerBrandRow = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _headerBrandRow.AddThemeConstantOverride("separation", 14);

        // 午夜玻璃: the brand chip is an opaque accent→violet gradient with a neon halo,
        // not a flat accent block.
        PanelContainer badge = Shape.Glass
            ? new PixelBorderPanel
            {
                BgColor = AccentColor,
                GlassTintBottom = AccentSecondaryColor,
                PixelBorderColor = new Color(1f, 1f, 1f, 0.35f),
                PixelBorderWidth = 2,
                ShadowPixelOffset = 0,
                Padding = 0,
                GlassOpaque = true,
                GlassGlowSize = 8,
                GlassGlow = new Color(AccentColor, 0.45f),
                GlassHighlight = 0.14f
            }
            : CreatePixelBorderSmPanel(background: AccentColor, padding: 0);
        badge.CustomMinimumSize = new Vector2(48f, 48f);
        _headerBrandRow.AddChild(badge);

        CenterContainer badgeCenter = new();
        badge.AddChild(badgeCenter);

        badgeCenter.AddChild(new GlyphIcon
        {
            Kind = GlyphIconKind.Gamepad,
            GlyphColor = PrimaryFgColor,
            CustomMinimumSize = new Vector2(28f, 28f)
        });

        HBoxContainer titleGroup = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        titleGroup.AddThemeConstantOverride("separation", 12);
        _headerBrandRow.AddChild(titleGroup);

        _headerTitleLabel = CreateTitleLabel("SLAY THE SPIRE 2", 26);
        _headerTitleLabel.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        titleGroup.AddChild(_headerTitleLabel);

        _headerSubtitleLabel = CreateBodyLabel("[ MOD LOBBY ]");
        _headerSubtitleLabel.AddThemeFontSizeOverride("font_size", 14);
        _headerSubtitleLabel.AddThemeColorOverride("font_color", TextMutedColor);
        _headerSubtitleLabel.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        titleGroup.AddChild(_headerSubtitleLabel);

        _headerToolbar = new HBoxContainer()
        {
            SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        _headerToolbar.AddThemeConstantOverride("separation", 10);

        _headerHealthPill = CreatePixelBorderSmPanel(background: SecondaryColor, padding: 10);
        _headerHealthPill.CustomMinimumSize = new Vector2(200f, 0f);
        _headerToolbar.AddChild(_headerHealthPill);

        HBoxContainer healthRow = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        healthRow.AddThemeConstantOverride("separation", 10);
        _headerHealthPill.AddChild(healthRow);

        // Simple colored square — matches reference design (no WiFi icon)
        _healthIndicatorDot = new ColorRect
        {
            Color = SuccessColor,
            CustomMinimumSize = new Vector2(12f, 12f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        healthRow.AddChild(_healthIndicatorDot);

        _healthIndicatorLabel = CreateBodyLabel("ONLINE");
        _healthIndicatorLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _healthIndicatorLabel.AddThemeFontSizeOverride("font_size", 15);
        _healthIndicatorLabel.AddThemeColorOverride("font_color", TextStrongColor);
        healthRow.AddChild(_healthIndicatorLabel);

        _healthIndicatorLatencyLabel = CreateBodyLabel("--");
        _healthIndicatorLatencyLabel.HorizontalAlignment = HorizontalAlignment.Right;
        _healthIndicatorLatencyLabel.AddThemeFontSizeOverride("font_size", 15);
        _healthIndicatorLatencyLabel.AddThemeColorOverride("font_color", TextMutedColor);
        healthRow.AddChild(_healthIndicatorLatencyLabel);

        _chooseDirectoryServerButton = CreateToolbarButton("SERVER", "打开公共服务器列表，切换到其他大厅。", OpenServerPicker, GlyphIconKind.Server, accent: true);
        _headerToolbar.AddChild(_chooseDirectoryServerButton);

        _themeButton = CreateToolbarIconButton("切换大厅主题", ToggleThemeMenu, GlyphIconKind.Palette);
        _headerToolbar.AddChild(_themeButton);

        _settingsButton = CreateToolbarIconButton("展开或收起设置", ToggleSettingsVisibility, GlyphIconKind.Gear);
        _settingsButton.Name = "OpenSettings";
        _headerToolbar.AddChild(_settingsButton);

        _closeButton = CreateDestructiveToolbarIconButton("返回上一级菜单", HideOverlay, GlyphIconKind.XClose);
        _headerToolbar.AddChild(_closeButton);

        // Remove the old hero section — the reference design places title in the header itself.
        // We keep hidden hero labels so responsive layout code doesn't null-ref.
        _heroTitleLabel = new Label { Visible = false };
        section.AddChild(_heroTitleLabel);
        _heroSubtitleLabel = new Label { Visible = false };
        section.AddChild(_heroSubtitleLabel);

        RebuildHeaderLayout();
        return section;
    }

    private Control BuildAnnouncementSection()
    {
        _announcementCarousel = new LobbyAnnouncementCarousel
        {
            Name = "LobbyAnnouncements",
            AutoAdvanceSeconds = 6d,
        };
        return _announcementCarousel;
    }

    private Control BuildSettingsSection()
    {
        Control section = CreateDialogShell(out VBoxContainer body, spacious: true, settings: true);
        section.Name = "SettingsDialog";

        _scaleLabel = CreateBodyLabel("大厅缩放");
        body.AddChild(_scaleLabel);
        HFlowContainer choices = new();
        choices.AddThemeConstantOverride("h_separation", 8);
        choices.AddThemeConstantOverride("v_separation", 6);
        body.AddChild(choices);
        foreach (int percent in ScaleChoices)
        {
            var chip = CreateFilterToggleButton(percent == 0 ? "自动" : $"{percent}%", () =>
            {
                _scaleChoice = percent;
                ApplyResponsiveLayout();
                if (!_testMode) LanConnectConfig.LobbyScalePercent = percent;
            });
            chip.Name = $"LobbyScale{percent}";
            _scaleButtons.Add(percent, chip);
            choices.AddChild(chip);
        }

        Label intro = CreateBodyLabel("普通玩家默认走内置大厅服务。开发网络设置保留 HTTP 覆盖与建房令牌，默认不会在界面里明文回显。\n服务器地址只会在显式应用后切换。 ");
        intro.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        intro.AddThemeColorOverride("font_color", TextMutedColor);
        body.AddChild(intro);

        body.AddChild(BuildLabeledInputRow("玩家名", LanConnectConfig.PlayerDisplayName, out _displayNameInput, "留空时自动使用当前系统用户名", showLengthCounter: true, maxLength: LanConnectConfig.MaxPlayerDisplayNameLength));

        _networkSummaryLabel = CreateBodyLabel(string.Empty);
        _networkSummaryLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        body.AddChild(_networkSummaryLabel);

        _toggleNetworkSettingsButton = CreateInlineButton("展开开发网络设置", ToggleNetworkSettingsVisibility);
        _toggleNetworkSettingsButton.Name = "ToggleNetworkSettings";
        body.AddChild(_toggleNetworkSettingsButton);

        _networkSettingsContainer = new VBoxContainer
        {
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _networkSettingsContainer.AddThemeConstantOverride("separation", 12);
        body.AddChild(_networkSettingsContainer);

        Label networkHint = CreateBodyLabel("HTTP 覆盖必须点击应用，并会先安全离开当前房间再切换服务器；留空后应用表示切回打包默认大厅。建房令牌会在输入失焦时保存，留空则使用打包默认值。");
        networkHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        networkHint.AddThemeColorOverride("font_color", TextMutedColor);
        _networkSettingsContainer.AddChild(networkHint);

        _networkSettingsContainer.AddChild(BuildLabeledInputRow("HTTP 覆盖", LanConnectConfig.LobbyServerBaseUrlOverride, out _serverBaseUrlInput, "留空则继续使用内置大厅；WS 会自动从 HTTP 地址推导"));
        _networkSettingsContainer.AddChild(BuildLabeledInputRow("建房令牌", LanConnectConfig.LobbyCreateRoomToken, out _createRoomTokenInput, "留空则继续使用打包内置建房令牌；用于创建房间", maxLength: 256));

        if (_serverBaseUrlInput != null)
        {
            _serverBaseUrlInput.Secret = true;
            _serverBaseUrlInput.TextChanged += OnServerOverrideTextChanged;
        }

        if (_createRoomTokenInput != null)
        {
            _createRoomTokenInput.Secret = true;
            _createRoomTokenInput.TextChanged += _ => UpdateServerOverrideButtons();
        }

        HBoxContainer networkActions = new();
        networkActions.AddThemeConstantOverride("separation", 10);
        _networkSettingsContainer.AddChild(networkActions);

        _applyServerOverrideButton = CreateInlineButton("应用 HTTP 覆盖", ApplyServerOverride);
        networkActions.AddChild(_applyServerOverrideButton);

        _toggleSensitiveNetworkButton = CreateInlineButton("显示覆盖地址", ToggleSensitiveNetworkVisibility);
        networkActions.AddChild(_toggleSensitiveNetworkButton);

        _clearNetworkOverridesButton = CreateInlineButton("清空覆盖", ClearNetworkOverrides);
        networkActions.AddChild(_clearNetworkOverridesButton);
        UpdateServerOverrideButtons();

        Label repairHint = CreateBodyLabel("如果 Windows / 移动端多人续局出现坏档、读档失败或房间绑定异常，可在这里执行一次带备份的强制修复。");
        repairHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        repairHint.AddThemeColorOverride("font_color", TextMutedColor);
        body.AddChild(repairHint);

        _repairSaveButton = CreateActionButton(
            "强制修复多人存档",
            "先备份当前 modded profile，再按安装脚本同规则执行 vanilla -> modded 单向同步，并重检当前多人存档。",
            () => TaskHelper.RunSafely(RepairMultiplayerSaveAsync()),
            danger: true);
        body.AddChild(_repairSaveButton);

        _copyDebugReportButton = CreateActionButton(
            "复制本地调试报告",
            "收集当前客户端版本、网络配置、存档状态和最近的本地失败日志，并一键复制到剪贴板发给开发者。",
            CopyDebugReportToClipboard);
        body.AddChild(_copyDebugReportButton);
        return section;
    }

    private Control BuildMainContent()
    {
        _mainContentHost = new Control
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _roomStagePanel = BuildRoomStagePanel();
        BuildSidebar();
        RebuildMainContentLayout();
        return _mainContentHost;
    }

    private Control BuildRoomStagePanel()
    {
        VBoxContainer outer = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        outer.AddThemeConstantOverride("separation", 8);

        _roomListSummaryLabel = CreateBodyLabel("大厅当前没有房间。");
        _roomListSummaryLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _roomListSummaryLabel.AddThemeColorOverride("font_color", TextMutedColor);
        _roomListSummaryLabel.Visible = false;
        outer.AddChild(_roomListSummaryLabel);

        // Search/filter bar in a pixel-border panel
        outer.AddChild(BuildRoomFilterRow());

        // Measure available height independently of the current cards’ minimum sizes.
        PanelContainer listFrame = CreatePixelBorderPanel(background: CardColor, padding: 12);
        listFrame.Name = "RoomListFrame";
        listFrame.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        listFrame.SizeFlagsVertical = SizeFlags.ExpandFill;
        outer.AddChild(listFrame);

        Control bounds = new() { Name = "RoomListBounds", ClipContents = true };
        listFrame.AddChild(bounds);
        _roomListContainer = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _roomListContainer.AddThemeConstantOverride("separation", RoomGap);
        bounds.AddChild(_roomListContainer);
        _roomListContainer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        bounds.Resized += () =>
        {
            if (bounds.Size.Y <= 0) return;
            int height = _layoutMode == LobbyLayoutMode.Compact ? 76 : RoomHeight;
            int capacity = Math.Max(1, (int)((bounds.Size.Y + RoomGap) / (height + RoomGap)));
            if (capacity == _roomsPerPage) return;
            _roomsPerPage = capacity;
            FollowSelectedRoom();
            RebuildRoomStage();
            UpdateActionButtons();
        };

        // Keep _roomListScroll as null-safe dummy for any code that still references it
        _roomListScroll = new ScrollContainer { Visible = false };
        outer.AddChild(_roomListScroll);

        return outer;
    }

    private Control BuildRoomFilterRow()
    {
        // All-in-one search + filter + pagination bar inside a pixel-border panel
        PanelContainer barPanel = CreatePixelBorderPanel(background: CardColor, padding: 6);
        barPanel.Name = "RoomFilterBar";
        barPanel.SizeFlagsHorizontal = SizeFlags.ExpandFill;

        HBoxContainer container = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        container.AddThemeConstantOverride("separation", 8);
        barPanel.AddChild(container);

        // Search icon
        container.AddChild(new GlyphIcon
        {
            Kind = GlyphIconKind.Search,
            GlyphColor = TextMutedColor,
            CustomMinimumSize = new Vector2(18f, 18f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        });

        // Search input (transparent, inset style)
        _roomSearchInput = new LineEdit
        {
            PlaceholderText = UiText("SEARCH ROOM / HOST / VERSION"),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SelectAllOnFocus = true
        };
        ApplySearchInputStyle(_roomSearchInput);
        _roomSearchInput.Connect(LineEdit.SignalName.TextChanged, Callable.From<string>(OnRoomSearchChanged));
        container.AddChild(_roomSearchInput);

        // Filter button — opens a styled dialog instead of a native PopupMenu
        _roomFilterMenuButton = new Button
        {
            Name = "OpenRoomFilters",
            Text = UiText("筛选"),
            TooltipText = UiText("筛选房间类型、游戏模式和游戏版本。"),
            CustomMinimumSize = new Vector2(76f, 44f)
        };
        ApplyFilterChipStyle(_roomFilterMenuButton, false);
        _roomFilterMenuButton.Connect(BaseButton.SignalName.Pressed, Callable.From(OpenFilterDialog));
        container.AddChild(_roomFilterMenuButton);

        // Clear button (ghost style — no border)
        Button clearButton = new()
        {
            Text = UiText("清空"),
            TooltipText = UiText("清空搜索和筛选条件"),
            CustomMinimumSize = new Vector2(64f, 44f)
        };
        _clearRoomSearchButton = clearButton;
        // Ghost style normally, green bg + white text + press animation on hover/press
        clearButton.AddThemeStyleboxOverride("normal", new StyleBoxEmpty { ContentMarginLeft = 15, ContentMarginRight = 15, ContentMarginTop = 9, ContentMarginBottom = 9 });
        clearButton.AddThemeStyleboxOverride("hover", CreatePixelPressStyle(HoverBgColor, BorderColor, 2, 10, 3, 1));
        clearButton.AddThemeStyleboxOverride("pressed", CreatePixelPressStyle(PressedBgColor, BorderColor, 2, 10, 3, 3));
        clearButton.AddThemeStyleboxOverride("focus", CreatePixelPressStyle(HoverBgColor, BorderColor, 2, 10, 3, 1));
        clearButton.AddThemeColorOverride("font_color", TextMutedColor);
        clearButton.AddThemeColorOverride("font_hover_color", HoverFgColor);
        clearButton.AddThemeColorOverride("font_pressed_color", HoverFgColor);
        clearButton.AddThemeFontSizeOverride("font_size", 15);
        clearButton.Connect(BaseButton.SignalName.Pressed, Callable.From(ClearRoomFiltersAndSearch));
        container.AddChild(clearButton);

        // Vertical divider
        ColorRect divider = new()
        {
            Color = BorderColor,
            CustomMinimumSize = new Vector2(1f, 24f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore
        };
        container.AddChild(divider);

        // Pagination (merged into the same bar)
        _pageSummaryLabel = CreateBodyLabel("PAGE 1/1");
        _pageSummaryLabel.AddThemeColorOverride("font_color", TextMutedColor);
        _pageSummaryLabel.AddThemeFontSizeOverride("font_size", 15);
        _pageSummaryLabel.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        container.AddChild(_pageSummaryLabel);

        _pagePreviousButton = CreateInlineButton("<", () => ChangePage(-1));
        _pagePreviousButton.CustomMinimumSize = new Vector2(44f, 44f);
        ApplyFilterChipStyle(_pagePreviousButton, false);
        container.AddChild(_pagePreviousButton);

        _pageNextButton = CreateInlineButton(">", () => ChangePage(1));
        _pageNextButton.Name = "NextRooms";
        _pageNextButton.CustomMinimumSize = new Vector2(44f, 44f);
        ApplyFilterChipStyle(_pageNextButton, false);
        container.AddChild(_pageNextButton);

        // Pagination now lives directly in this filter bar; there is no detached pager row.
        _roomPagerRow = null;

        UpdateRoomFilterButtons();
        return barPanel;
    }

    private void FocusInitialLobbyControl()
    {
        Callable.From(() =>
        {
            if (!Visible)
            {
                return;
            }

            Control? focusOwner = GetViewport()?.GuiGetFocusOwner();
            if (focusOwner != null && GodotObject.IsInstanceValid(focusOwner) && IsNodeWithinOverlay(focusOwner))
            {
                return;
            }

            (_roomSearchInput as Control ?? GetLobbyFocusTargets().FirstOrDefault())?.GrabFocus();
        }).CallDeferred();
    }

    private bool TryMoveFocusFromKeyboard(InputEventKey keyEvent)
    {
        bool forward = keyEvent.Keycode == Key.Tab && !keyEvent.ShiftPressed
                       || keyEvent.Keycode is Key.Down or Key.Right
                       || keyEvent.IsActionPressed("ui_focus_next")
                       || keyEvent.IsActionPressed("ui_down")
                       || keyEvent.IsActionPressed("ui_right");
        bool backward = keyEvent.Keycode == Key.Tab && keyEvent.ShiftPressed
                        || keyEvent.Keycode is Key.Up or Key.Left
                        || keyEvent.IsActionPressed("ui_focus_prev")
                        || keyEvent.IsActionPressed("ui_up")
                        || keyEvent.IsActionPressed("ui_left");

        if (!forward && !backward)
        {
            return false;
        }

        Control? focusOwner = GetViewport()?.GuiGetFocusOwner();
        if (focusOwner is LineEdit && keyEvent.Keycode is Key.Left or Key.Right)
        {
            return false;
        }

        IReadOnlyList<Control> targets = GetActiveFocusTargets();
        if (targets.Count == 0)
        {
            return false;
        }

        int currentIndex = -1;
        if (focusOwner != null && GodotObject.IsInstanceValid(focusOwner))
        {
            for (int i = 0; i < targets.Count; i++)
            {
                if (ReferenceEquals(targets[i], focusOwner) || IsDescendantOf(focusOwner, targets[i]))
                {
                    currentIndex = i;
                    break;
                }
            }
        }

        int nextIndex = currentIndex < 0
            ? (forward ? 0 : targets.Count - 1)
            : (currentIndex + (forward ? 1 : -1) + targets.Count) % targets.Count;
        targets[nextIndex].GrabFocus();
        return true;
    }

    private IReadOnlyList<Control> GetActiveFocusTargets()
    {
        Control? topmostDialog = GetTopmostVisibleDialog();
        if (topmostDialog != null)
        {
            List<Control> dialogTargets = new();
            AddFocusableDescendants(dialogTargets, topmostDialog);
            return dialogTargets;
        }

        return GetLobbyFocusTargets();
    }

    private Control? GetTopmostVisibleDialog()
    {
        if (_progressDialogContainer?.Visible == true) return _progressDialogContainer;
        if (_inviteConfirmDialogContainer?.Visible == true) return _inviteConfirmDialogContainer;
        if (_resumeSlotDialogContainer?.Visible == true) return _resumeSlotDialogContainer;
        if (_joinPasswordDialogContainer?.Visible == true) return _joinPasswordDialogContainer;
        if (_createGuardDialogContainer?.Visible == true) return _createGuardDialogContainer;
        if (_createDialogContainer?.Visible == true) return _createDialogContainer;
        if (_filterDialogContainer?.Visible == true) return _filterDialogContainer;
        if (_settingsSection?.Visible == true) return _settingsSection;
        return null;
    }

    private static void AddFocusableDescendants(List<Control> targets, Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is Control control)
            {
                AddFocusTarget(targets, control);
            }

            AddFocusableDescendants(targets, child);
        }
    }

    private IReadOnlyList<Control> GetLobbyFocusTargets()
    {
        List<Control> targets = new();

        AddFocusTarget(targets, _chooseDirectoryServerButton);
        AddFocusTarget(targets, _themeButton);
        AddFocusTarget(targets, _settingsButton);
        AddFocusTarget(targets, _closeButton);

        AddFocusTarget(targets, _roomSearchInput);
        AddFocusTarget(targets, _roomFilterMenuButton);
        AddFocusTarget(targets, _clearRoomSearchButton);
        AddFocusTarget(targets, _pagePreviousButton);
        AddFocusTarget(targets, _pageNextButton);
        AddRoomCardFocusTargets(targets);
        AddFocusTarget(targets, _createButton);
        AddFocusTarget(targets, _joinButton);
        AddFocusTarget(targets, _refreshButton);
        AddFocusTarget(targets, _closeRoomButton);

        return targets;
    }

    private void AddRoomCardFocusTargets(List<Control> targets)
    {
        if (_roomListContainer == null)
        {
            return;
        }

        foreach (Node child in _roomListContainer.GetChildren())
        {
            if (child is Control control && control.HasMeta("room_id"))
            {
                AddFocusTarget(targets, control);
            }
        }
    }

    private static void AddFocusTarget(List<Control> targets, Control? control)
    {
        if (control == null || !GodotObject.IsInstanceValid(control) || !control.IsInsideTree())
        {
            return;
        }

        if (!control.Visible || control.FocusMode == FocusModeEnum.None || control is BaseButton { Disabled: true })
        {
            return;
        }

        targets.Add(control);
    }

    private bool IsNodeWithinOverlay(Node node)
    {
        Node? current = node;
        while (current != null)
        {
            if (ReferenceEquals(current, this))
            {
                return true;
            }

            current = current.GetParent();
        }

        return false;
    }

    private static bool IsDescendantOf(Node node, Node ancestor)
    {
        Node? current = node;
        while (current != null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = current.GetParent();
        }

        return false;
    }

    private Control BuildRoomPagerRow()
    {
        // Pagination is now merged into BuildRoomFilterRow; this is a no-op stub.
        HBoxContainer row = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Visible = false
        };
        _roomPagerRow = row;
        _pageSummaryLabel ??= new Label();
        _pagePreviousButton ??= new Button();
        _pageNextButton ??= new Button();
        return row;
    }

    private Control BuildSidebar()
    {
        _sidebarContainer = new VBoxContainer
        {
            CustomMinimumSize = new Vector2(200f, 0f),
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _sidebarContainer.AddThemeConstantOverride("separation", 8);

        _roomDetailPanel = BuildSelectedRoomDetailPanel();
        _sidebarContainer.AddChild(_roomDetailPanel);

        _serverChatFrame = CreatePixelBorderPanel(background: CardColor, padding: 12);
        _serverChatFrame.Name = "LobbyServerChatFrame";
        _serverChatFrame.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _serverChatFrame.SizeFlagsVertical = SizeFlags.ExpandFill;
        _serverChatPanel = new LanConnectBasicChatPanel(LanConnectChatUiComposition.Icons)
        {
            Name = "LobbyServerChatPanel",
            ChatVisualStyle = LanConnectChatVisualStyle.LobbySidebar,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _serverChatFrame.AddChild(_serverChatPanel);
        _sidebarContainer.AddChild(_serverChatFrame);

        BindLobbyServerChatPanel();
        ApplySidebarPanelSizing();
        RefreshSelectedRoomDetails();
        RefreshServerChatPresentation(force: true);
        return _sidebarContainer;
    }

    private Control BuildSelectedRoomDetailPanel()
    {
        VBoxContainer section = new()
        {
            Name = "LobbySelectedRoomDetails",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        section.AddThemeConstantOverride("separation", 8);

        PanelContainer card = CreatePixelBorderPanel(background: CardColor, padding: 12);
        card.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        VBoxContainer body = new();
        body.AddThemeConstantOverride("separation", 4);
        card.AddChild(body);

        HBoxContainer header = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        header.AddThemeConstantOverride("separation", 8);
        header.AddChild(new GlyphIcon
        {
            Kind = GlyphIconKind.Users,
            GlyphColor = AccentColor,
            CustomMinimumSize = new Vector2(18f, 18f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        });
        Label title = CreateBodyLabel("ROOM DETAILS");
        title.AddThemeColorOverride("font_color", TextStrongColor);
        title.AddThemeFontSizeOverride("font_size", 16);
        header.AddChild(title);
        body.AddChild(header);

        ColorRect separator = new()
        {
            Color = BorderColor,
            CustomMinimumSize = new Vector2(0f, 2f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        body.AddChild(separator);

        _selectedRoomNameLabel = CreateRoomDetailValue(body, "房间", "未选择房间");
        _selectedRoomHostLabel = CreateRoomDetailValue(body, "房主", "--");
        _selectedRoomPlayersLabel = CreateRoomDetailValue(body, "人数", "--");
        _selectedRoomModeLabel = CreateRoomDetailValue(body, "模式", "--");
        _selectedRoomVersionLabel = CreateRoomDetailValue(body, "版本", "--");
        _selectedRoomProtocolLabel = CreateRoomDetailValue(body, "协议", "--");
        _selectedRoomAccessLabel = CreateRoomDetailValue(body, "状态", "--");

        _statusLabel = CreateBodyLabel(string.Empty);
        _statusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _statusLabel.Visible = false;
        body.AddChild(_statusLabel);
        card.Name = "RoomDetailsCard";
        section.AddChild(card);
        section.AddChild(BuildActionCard());
        return section;
    }

    private Label CreateRoomDetailValue(VBoxContainer parent, string key, string value)
    {
        Label label = CreateBodyLabel($"{key}: {value}");
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.AddThemeFontSizeOverride("font_size", 14);
        label.AddThemeColorOverride("font_color", TextMutedColor);
        parent.AddChild(label);
        return label;
    }

    private void RebuildMainContentLayout()
    {
        if (_mainContentHost == null || _roomStagePanel == null || _sidebarContainer == null)
        {
            return;
        }

        Control? focusToRestore = CaptureMainContentFocusTarget();
        if (_roomDetailPanel is not VBoxContainer details || _serverChatFrame == null) return;
        if (_threeColumns && _detailsScroll == null)
        {
            Control card = details.GetChild<Control>(0);
            _detailsScroll = new ScrollContainer
            {
                Name = "MobileDetailsScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                SizeFlagsVertical = SizeFlags.ExpandFill, FollowFocus = true
            };
            details.AddChild(_detailsScroll);
            details.MoveChild(_detailsScroll, 0);
            AttachChild(_detailsScroll, card);
            details.GetChild<Control>(1).SizeFlagsVertical = SizeFlags.ShrinkEnd;
        }
        else if (!_threeColumns && _detailsScroll != null)
        {
            Control card = _detailsScroll.GetChild<Control>(0);
            AttachChild(details, card);
            details.MoveChild(card, 0);
            details.RemoveChild(_detailsScroll);
            _detailsScroll.QueueFree();
            _detailsScroll = null;
            details.GetChild<Control>(1).SizeFlagsVertical = SizeFlags.ExpandFill;
        }
        if (!_threeColumns && _serverChatFrame.GetParent() != _sidebarContainer)
        {
            _serverChatFrame.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
            AttachChild(_sidebarContainer, _serverChatFrame);
        }
        foreach (Node child in _mainContentHost.GetChildren())
        {
            _mainContentHost.RemoveChild(child);
            child.QueueFree();
        }

        if (_threeColumns)
        {
            _compactSidebarScroll = null;
            Control wrapper = new() { Name = "MobileLobbyColumns" };
            _mainContentHost.AddChild(wrapper);
            wrapper.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            void Place(Control column, float left, float right)
            {
                column.GetParent()?.RemoveChild(column);
                wrapper.AddChild(column);
                column.AnchorLeft = left;
                column.AnchorRight = right;
                column.AnchorTop = 0;
                column.AnchorBottom = 1;
                column.OffsetLeft = left == 0 ? 0 : 4;
                column.OffsetRight = right == 1 ? 0 : -4;
                column.OffsetTop = column.OffsetBottom = 0;
            }
            Place(_roomStagePanel, 0, 0.50f);
            Place(_sidebarContainer, 0.50f, 0.74f);
            Place(_serverChatFrame, 0.74f, 1);
        }
        else if (_layoutMode == LobbyLayoutMode.Compact)
        {
            float sidebarFraction = _sidebarFraction;
            const float gapPx = 12f;
            float halfGap = gapPx / 2f;
            Control wrapper = new()
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill
            };
            wrapper.SetAnchorsPreset(LayoutPreset.FullRect);
            _mainContentHost.AddChild(wrapper);

            _roomStagePanel.GetParent()?.RemoveChild(_roomStagePanel);
            wrapper.AddChild(_roomStagePanel);
            _roomStagePanel.AnchorLeft = 0f;
            _roomStagePanel.AnchorRight = 1f - sidebarFraction;
            _roomStagePanel.AnchorTop = 0f;
            _roomStagePanel.AnchorBottom = 1f;
            _roomStagePanel.OffsetLeft = 0f;
            _roomStagePanel.OffsetRight = -halfGap;
            _roomStagePanel.OffsetTop = 0f;
            _roomStagePanel.OffsetBottom = 0f;

            _compactSidebarScroll = new ScrollContainer
            {
                Name = "LobbyCompactSidebarScroll",
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                FollowFocus = true
            };
            _compactSidebarScroll.AnchorLeft = 1f - sidebarFraction;
            _compactSidebarScroll.AnchorRight = 1f;
            _compactSidebarScroll.AnchorTop = 0f;
            _compactSidebarScroll.AnchorBottom = 1f;
            _compactSidebarScroll.OffsetLeft = halfGap;
            _compactSidebarScroll.OffsetRight = 0f;
            _compactSidebarScroll.OffsetTop = 0f;
            _compactSidebarScroll.OffsetBottom = 0f;
            wrapper.AddChild(_compactSidebarScroll);
            AttachChild(_compactSidebarScroll, _sidebarContainer);
        }
        else
        {
            _compactSidebarScroll = null;
            // Anchor-based proportional layout: use a plain Control wrapper
            // so the cleanup loop frees the wrapper, not the panels themselves.
            float sidebarFraction = _sidebarFraction;
            const float gapPx = 12f;
            float halfGap = gapPx / 2f;

            Control wrapper = new()
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill
            };
            wrapper.SetAnchorsPreset(LayoutPreset.FullRect);
            _mainContentHost.AddChild(wrapper);

            _roomStagePanel.GetParent()?.RemoveChild(_roomStagePanel);
            _sidebarContainer.GetParent()?.RemoveChild(_sidebarContainer);
            wrapper.AddChild(_roomStagePanel);
            wrapper.AddChild(_sidebarContainer);

            // Both columns share the same split and outer height.
            _roomStagePanel.AnchorLeft = 0f;
            _roomStagePanel.AnchorRight = 1f - sidebarFraction;
            _roomStagePanel.AnchorTop = 0f;
            _roomStagePanel.AnchorBottom = 1f;
            _roomStagePanel.OffsetLeft = 0f;
            _roomStagePanel.OffsetRight = -halfGap;
            _roomStagePanel.OffsetTop = 0f;
            _roomStagePanel.OffsetBottom = 0f;

            _sidebarContainer.AnchorLeft = 1f - sidebarFraction;
            _sidebarContainer.AnchorRight = 1f;
            _sidebarContainer.AnchorTop = 0f;
            _sidebarContainer.AnchorBottom = 1f;
            _sidebarContainer.OffsetLeft = halfGap;
            _sidebarContainer.OffsetRight = 0f;
            _sidebarContainer.OffsetTop = 0f;
            _sidebarContainer.OffsetBottom = 0f;
        }
        ApplySidebarPanelSizing();
        RestoreMainContentFocusDeferred(focusToRestore);
    }

    private Control? CaptureMainContentFocusTarget()
    {
        Control? focus = GetViewport()?.GuiGetFocusOwner();
        if (focus == null || !GodotObject.IsInstanceValid(focus))
        {
            return null;
        }
        return (_roomStagePanel != null && IsDescendantOf(focus, _roomStagePanel) ||
                _sidebarContainer != null && IsDescendantOf(focus, _sidebarContainer) ||
                _serverChatFrame != null && IsDescendantOf(focus, _serverChatFrame))
            ? focus
            : null;
    }

    private void RestoreMainContentFocusDeferred(Control? focusTarget)
    {
        if (focusTarget == null)
        {
            return;
        }
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(focusTarget) ||
                !focusTarget.IsInsideTree() ||
                !focusTarget.IsVisibleInTree() ||
                focusTarget.FocusMode == FocusModeEnum.None)
            {
                return;
            }

            Control? current = GetViewport()?.GuiGetFocusOwner();
            if (current != null && !ReferenceEquals(current, focusTarget))
            {
                return;
            }
            focusTarget.GrabFocus();
        }).CallDeferred();
    }

    private void RebuildHeaderLayout()
    {
        if (_headerContentHost == null || _headerBrandRow == null || _headerToolbar == null)
        {
            return;
        }

        foreach (Node child in _headerContentHost.GetChildren())
        {
            _headerContentHost.RemoveChild(child);
            child.QueueFree();
        }

        BoxContainer layout = _stackHeader
            ? new VBoxContainer()
            : new HBoxContainer();
        layout.SetAnchorsPreset(LayoutPreset.FullRect);
        layout.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        layout.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        layout.AddThemeConstantOverride("separation", _layoutMode == LobbyLayoutMode.Compact ? 12 : 18);
        _headerContentHost.AddChild(layout);

        AttachChild(layout, _headerBrandRow);
        AttachChild(layout, _headerToolbar);

        _headerBrandRow.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _headerBrandRow.SizeFlagsVertical = SizeFlags.ShrinkCenter;

        _headerToolbar.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _headerToolbar.SizeFlagsHorizontal = _stackHeader
            ? SizeFlags.Fill
            : SizeFlags.ShrinkEnd;
    }

    private static void AttachChild(Container parent, Control child)
    {
        child.GetParent()?.RemoveChild(child);
        parent.AddChild(child);
    }

    internal void SetAndroidLayoutForTests(bool android)
    {
        _androidLayout = android;
        ApplyResponsiveLayout();
    }

    private Vector2 ApplyLobbyScale(Vector2 viewport)
    {
        if (_scaleRoot == null) return viewport;
        int requested = _scaleChoice == 0 ? (_androidLayout ? 150 : 100) : _scaleChoice;
        // Keep a usable landscape canvas and leave the game window's own scale alone.
        bool fitColumns = _androidLayout && viewport.X >= 1060 && viewport.Y >= 440;
        float limit = Math.Max(1f, Math.Min(viewport.X / (fitColumns ? 1060f : 800f),
            viewport.Y / (fitColumns ? 440f : 390f)));
        float scale = Math.Min(requested / 100f, limit);
        _scaleRoot.Size = viewport / scale;
        _scaleRoot.Scale = Vector2.One * scale;
        SetLabelText(_scaleLabel, $"大厅缩放  ·  {scale * 100:0}%" +
            (scale < requested / 100f ? "（已适配窗口）" : ""));
        foreach (var (value, chip) in _scaleButtons)
            ApplyFilterChipStyle(chip, value == _scaleChoice);
        return _scaleRoot.Size;
    }

    private void ApplyResponsiveLayout()
    {
        if (!IsInsideTree())
        {
            return;
        }

        Vector2 size = Size.X > 0f && Size.Y > 0f ? Size : GetViewportRect().Size;
        size = ApplyLobbyScale(size);
        float aspectRatio = size.Y <= 0f ? 1f : size.X / size.Y;
        float uiScale = _uiScaleOverride ?? Math.Max(1f, GetWindow()?.ContentScaleFactor ?? 1f);
        bool compact = uiScale > 1.001f || size.X < 1180f || size.Y < 820f || aspectRatio < 1.34f;
        LobbyLayoutMode nextMode = compact ? LobbyLayoutMode.Compact : LobbyLayoutMode.Desktop;
        float split = _androidLayout ? Math.Clamp(340f / size.X, 0.30f, 0.40f) : compact ? 0.40f : 0.25f;
        bool threeColumns = _androidLayout && size.X >= 1060f && size.Y >= 440f && _serverChatFrame?.Visible == true;
        bool layoutChanged = _layoutMode != nextMode || threeColumns != _threeColumns
            || (!threeColumns && !Mathf.IsEqualApprox(split, _sidebarFraction));
        _threeColumns = threeColumns;
        _sidebarFraction = split;
        _layoutMode = nextMode;

        if (_frameMargin != null)
        {
            if (compact)
            {
                _frameMargin.OffsetLeft = 14f;
                _frameMargin.OffsetTop = 8f;
                _frameMargin.OffsetRight = -14f;
                _frameMargin.OffsetBottom = -8f;
            }
            else
            {
                _frameMargin.OffsetLeft = 30f;
                float verticalInset = Math.Clamp((size.Y - 800f) / 6f, 10f, 20f);
                _frameMargin.OffsetTop = verticalInset;
                _frameMargin.OffsetRight = -30f;
                _frameMargin.OffsetBottom = -verticalInset;
            }
        }

        if (_sidebarContainer != null)
        {
            _sidebarContainer.CustomMinimumSize = new Vector2(compact ? 0f : 200f, 0f);
            _sidebarContainer.SizeFlagsHorizontal = compact ? SizeFlags.ExpandFill : SizeFlags.Fill;
        }
        ApplySidebarPanelSizing();

        bool stackHeader = compact && size.X < 800f;
        _headerTitleLabel?.AddThemeFontSizeOverride("font_size", compact && size.X < 900f ? 20 : 26);
        if (_headerSubtitleLabel != null) _headerSubtitleLabel.Visible = stackHeader || size.X >= 990f;
        bool headerChanged = stackHeader != _stackHeader;
        _stackHeader = stackHeader;
        if (_frameMargin?.GetChild(0) is VBoxContainer root)
            root.AddThemeConstantOverride("separation", compact ? 6 : 8);
        if (_headerContentHost != null)
        {
            _headerContentHost.CustomMinimumSize = new Vector2(0f, stackHeader ? 106f : compact ? 48f : 50f);
        }

        if (_headerToolbar != null)
        {
            _headerToolbar.AddThemeConstantOverride("separation", compact ? 8 : 10);
        }

        if (_headerHealthPill != null)
        {
            _headerHealthPill.CustomMinimumSize = new Vector2(compact ? 148f : 200f, 0f);
        }

        if (_chooseDirectoryServerButton != null)
        {
            _chooseDirectoryServerButton.CustomMinimumSize = new Vector2(compact ? 148f : 170f, compact ? 46f : 50f);
            SetButtonText(_chooseDirectoryServerButton, "SERVER");
        }

        if (_themeButton != null)
        {
            _themeButton.CustomMinimumSize = new Vector2(compact ? 46f : 50f, compact ? 46f : 50f);
        }

        if (_settingsButton != null)
        {
            _settingsButton.CustomMinimumSize = new Vector2(compact ? 46f : 50f, compact ? 46f : 50f);
        }

        if (_closeButton != null)
        {
            _closeButton.CustomMinimumSize = new Vector2(compact ? 46f : 50f, compact ? 46f : 50f);
        }

        if (layoutChanged || headerChanged || _headerContentHost?.GetChildCount() == 0)
        {
            RebuildHeaderLayout();
        }

        if (layoutChanged || _mainContentHost?.GetChildCount() == 0)
        {
            RebuildMainContentLayout();
        }

        _announcementCarousel?.SetCompactMode(compact);
    }

    private void BindLobbyServerChatPanel()
    {
        if (_serverChatPanel == null)
        {
            return;
        }

        LanConnectChatChannelState? state = _testServerChatState;
        Func<string, Task>? send = _testServerChatSend;
        Func<string, Task>? retry = _testServerChatRetry;
        LanConnectLobbyRuntime? productionRuntime = null;
        if (state == null && LanConnectLobbyRuntime.Instance is { } runtime)
        {
            productionRuntime = runtime;
            state = runtime.Chat.Server;
            retry = clientMessageId => runtime.RetryServerChatAsync(clientMessageId);
        }

        if (state == null || retry == null || (send == null && productionRuntime == null))
        {
            _serverChatFrame!.Visible = false;
            _serverChatPanel.Visible = false;
            return;
        }

        if (productionRuntime != null)
        {
            _serverChatPanel.BindStructured(
                state,
                (content, clientMessageId) => productionRuntime.SendChatAsync(
                    LanConnectChatChannel.Server,
                    content,
                    clientMessageId),
                retry,
                IsAnyDialogVisible);
        }
        else
        {
            _serverChatPanel.Bind(state, send!, retry, IsAnyDialogVisible);
        }
        _serverChatPresentationRevision = -1;
    }

    private void RefreshServerChatPresentation(
        bool force = false,
        bool publishStateVisibility = true)
    {
        EnsureCurrentLobbyServerChatBinding();
        if (_serverChatPanel?.State is not { } state ||
            _serverChatFrame == null ||
            !GodotObject.IsInstanceValid(_serverChatPanel) ||
            !GodotObject.IsInstanceValid(_serverChatFrame))
        {
            return;
        }

        long revision = state.Revision;
        if (!force && revision == _serverChatPresentationRevision)
        {
            return;
        }

        _serverChatPresentationRevision = revision;
        bool visible = state.Presentation != LanConnectServerChatPresentation.Unsupported;
        bool visibilityChanged = _serverChatFrame.Visible != visible;
        _serverChatFrame.Visible = visible;
        _serverChatPanel.Visible = visible;
        if (visibilityChanged && _androidLayout && _sidebarContainer?.GetParent() != null) ApplyResponsiveLayout();
        if (publishStateVisibility)
        {
            state.SetVisible(visible && IsInsideTree() && IsVisibleInTree());
        }
        ApplySidebarPanelSizing();
    }

    private void EnsureCurrentLobbyServerChatBinding()
    {
        if (_serverChatPanel == null)
        {
            return;
        }

        LanConnectChatChannelState? currentState = _testServerChatState;
        if (currentState == null && LanConnectLobbyRuntime.Instance is { } runtime)
        {
            currentState = runtime.Chat.Server;
        }
        if (currentState != null && !ReferenceEquals(_serverChatPanel.State, currentState))
        {
            BindLobbyServerChatPanel();
        }
    }

    private void ApplySidebarPanelSizing()
    {
        if (_roomDetailPanel == null || _serverChatFrame == null)
        {
            return;
        }

        bool compact = _layoutMode == LobbyLayoutMode.Compact;
        if (_threeColumns)
        {
            _roomDetailPanel.CustomMinimumSize = Vector2.Zero;
            _roomDetailPanel.SizeFlagsVertical = SizeFlags.ExpandFill;
            _serverChatFrame.CustomMinimumSize = Vector2.Zero;
            _serverChatFrame.SizeFlagsVertical = SizeFlags.ExpandFill;
            _serverChatPanel?.SetCompactLayout(true);
            return;
        }
        _roomDetailPanel.CustomMinimumSize = new Vector2(0f, 380f);
        bool phone = compact && _androidLayout;
        _serverChatFrame.CustomMinimumSize = new Vector2(0f, phone ? 184f : compact ? 330f : 224f);
        _roomDetailPanel.SizeFlagsVertical = compact || _serverChatFrame.Visible ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill;
        _serverChatFrame.SizeFlagsVertical = compact && !phone ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill;
        _roomDetailPanel.SizeFlagsStretchRatio = 1f;
        _serverChatFrame.SizeFlagsStretchRatio = 1.15f;
        _serverChatPanel?.SetCompactLayout(compact);
    }

    private void RefreshSelectedRoomDetails()
    {
        if (_selectedRoomNameLabel == null ||
            _selectedRoomHostLabel == null ||
            _selectedRoomPlayersLabel == null ||
            _selectedRoomModeLabel == null ||
            _selectedRoomVersionLabel == null ||
            _selectedRoomProtocolLabel == null ||
            _selectedRoomAccessLabel == null)
        {
            return;
        }

        LobbyRoomSummary? room = GetSelectedRoom();
        if (room == null)
        {
            _selectedRoomNameLabel.Text = "房间: 未选择房间";
            _selectedRoomHostLabel.Text = "房主: --";
            _selectedRoomPlayersLabel.Text = "人数: --";
            _selectedRoomModeLabel.Text = "模式: --";
            _selectedRoomVersionLabel.Text = "版本: --";
            _selectedRoomProtocolLabel.Text = "协议: --";
            _selectedRoomAccessLabel.Text = "状态: 选择左侧房间查看详情";
            return;
        }

        (string modeText, _, _) = GetRoomGameModePill(room.GameMode);
        bool isOwnRoom = string.Equals(
            LanConnectLobbyRuntime.Instance?.ActiveRoomId,
            room.RoomId,
            StringComparison.Ordinal);
        string? disabledReason = null;
        bool canJoin = !isOwnRoom && CanJoinRoom(room, out disabledReason);
        string access = isOwnRoom
            ? "自己的房间"
            : canJoin
                ? room.RequiresPassword ? "可加入，需要密码" : "可加入，公开"
                : $"不可加入：{disabledReason ?? room.Status}";
        _selectedRoomNameLabel.Text = $"房间: {room.RoomName}";
        _selectedRoomHostLabel.Text = $"房主: {room.HostPlayerName}";
        _selectedRoomPlayersLabel.Text = $"人数: {room.CurrentPlayers}/{room.MaxPlayers}";
        _selectedRoomModeLabel.Text = $"模式: {modeText}";
        string version = string.IsNullOrWhiteSpace(room.ModVersion)
            ? room.Version
            : $"{room.Version} · MOD {room.ModVersion}";
        _selectedRoomVersionLabel.Text = $"版本: {version}";
        _selectedRoomProtocolLabel.Text = $"协议: {BuildRoomProtocolSummary(room)}";
        if (room.SavedRun != null && canJoin)
            access += $"，续局可接管 {GetAvailableSavedRunSlots(room).Count} 个角色";
        if (room.RelayState == "planned") access += "，等待房主注册中继";
        _selectedRoomAccessLabel.Text = $"状态: {access}";
    }

    private static Rect2 RectForTests(Control? control) =>
        control != null && GodotObject.IsInstanceValid(control) && control.IsInsideTree()
            ? control.GetGlobalRect()
            : default;

    private IReadOnlyList<Control> AllLobbyFocusTargetsForTests()
    {
        List<Control> targets = new(GetLobbyFocusTargets());
        if (_serverChatPanel != null && GodotObject.IsInstanceValid(_serverChatPanel))
        {
            targets.AddRange(_serverChatPanel.GetFocusChainControls());
        }
        return targets;
    }

    private IReadOnlyList<LanConnectNamedControlRect> LobbyFocusTargetRectsForTests()
    {
        List<LanConnectNamedControlRect> rects = new();
        foreach (Control target in AllLobbyFocusTargetsForTests())
        {
            Rect2 rect = RectForTests(target);
            if (rect.Size.X > 0f && rect.Size.Y > 0f)
            {
                rects.Add(new LanConnectNamedControlRect(target.Name.ToString(), rect));
            }
        }
        return rects;
    }

    private IReadOnlyList<Rect2> VisibleLobbyFocusTargetRectsForTests()
    {
        Rect2 viewport = GetViewport()?.GetVisibleRect() ?? default;
        List<Rect2> rects = new();
        foreach (Control target in AllLobbyFocusTargetsForTests())
        {
            Rect2 rect = RectForTests(target);
            if (rect.Size.X <= 0f || rect.Size.Y <= 0f || !viewport.Encloses(rect))
            {
                continue;
            }

            bool clipped = false;
            for (Node? parent = target.GetParent(); parent != null && !ReferenceEquals(parent, this); parent = parent.GetParent())
            {
                if (parent is ScrollContainer scroll && !RectForTests(scroll).Encloses(rect))
                {
                    clipped = true;
                    break;
                }
            }
            if (!clipped)
            {
                rects.Add(rect);
            }
        }
        return rects;
    }

    private Label CreateMetricRow(VBoxContainer parent, string labelText, string valueText)
    {
        HBoxContainer row = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        row.AddThemeConstantOverride("separation", 12);
        parent.AddChild(row);

        Label label = CreateBodyLabel(labelText);
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.AddThemeColorOverride("font_color", TextMutedColor);
        label.AddThemeFontSizeOverride("font_size", 15);
        row.AddChild(label);

        Label value = CreateBodyLabel(valueText);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.AddThemeFontSizeOverride("font_size", 17);
        row.AddChild(value);
        return value;
    }

    private Control BuildStatusCard()
    {
        PanelContainer card = CreatePixelBorderPanel(background: CardColor, padding: 18);
        VBoxContainer body = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        body.AddThemeConstantOverride("separation", 14);
        card.AddChild(body);

        // Header with bottom border
        HBoxContainer header = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        header.AddThemeConstantOverride("separation", 8);
        body.AddChild(header);
        header.AddChild(new GlyphIcon
        {
            Kind = GlyphIconKind.Globe,
            GlyphColor = AccentColor,
            CustomMinimumSize = new Vector2(18f, 18f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        });
        Label statusTitle = CreateBodyLabel("STATUS");
        statusTitle.AddThemeColorOverride("font_color", TextStrongColor);
        statusTitle.AddThemeFontSizeOverride("font_size", 16);
        header.AddChild(statusTitle);

        // Separator line
        ColorRect sep = new()
        {
            Color = BorderColor,
            CustomMinimumSize = new Vector2(0f, 2f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        body.AddChild(sep);

        _statusHealthValueLabel = CreateMetricStatusRow(body, "SERVER", "OK");
        _statusLatencyValueLabel = CreateMetricRow(body, "PING", "--");
        _statusRoomCountValueLabel = CreateMetricRow(body, "ROOMS", "0");

        _statusLabel = CreateBodyLabel(string.Empty);
        _statusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _statusLabel.Visible = false;
        body.AddChild(_statusLabel);
        return card;
    }

    private Control BuildActionCard()
    {
        PanelContainer card = CreatePixelBorderPanel(background: CardColor, padding: 12);
        card.SizeFlagsVertical = SizeFlags.ExpandFill;
        VBoxContainer body = new();
        body.AddThemeConstantOverride("separation", 8);
        card.AddChild(body);

        // Header with bottom border
        HBoxContainer header = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        header.AddThemeConstantOverride("separation", 8);
        body.AddChild(header);
        header.AddChild(new GlyphIcon
        {
            Kind = GlyphIconKind.Zap,
            GlyphColor = AccentColor,
            CustomMinimumSize = new Vector2(18f, 18f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        });
        Label actTitle = CreateBodyLabel("ACTIONS");
        actTitle.AddThemeColorOverride("font_color", TextStrongColor);
        actTitle.AddThemeFontSizeOverride("font_size", 16);
        header.AddChild(actTitle);

        ColorRect sep = new()
        {
            Color = BorderColor,
            CustomMinimumSize = new Vector2(0f, 2f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        body.AddChild(sep);

        HBoxContainer actions = new() { Name = "RoomActions" };
        actions.AddThemeConstantOverride("separation", 8);
        body.AddChild(actions);

        _createButton = CreateActionButton("建房", "先在本地起 ENet Host，再把房间发布到大厅。", () => TaskHelper.RunSafely(BeginCreateRoomFlowAsync()), primary: true, iconKind: GlyphIconKind.Plus);
        _createButton.Name = "CreateRoom";
        actions.AddChild(_createButton);

        _joinButton = CreateActionButton("加入", "加入当前选中的房间，密码房会先弹出输入框。", JoinSelectedRoom, iconKind: GlyphIconKind.JoinArrow);
        _joinButton.Name = "JoinRoom";
        actions.AddChild(_joinButton);

        _refreshButton = CreateActionButton("刷新", "立即抓取最新房间列表，并重置自动刷新计时。", () => TaskHelper.RunSafely(RefreshRoomsAsync(userInitiated: true)), iconKind: GlyphIconKind.Refresh);
        _refreshButton.Name = "RefreshRooms";
        _refreshCaption = _refreshButton.FindChild("ButtonLabel", true, false) as Label;
        actions.AddChild(_refreshButton);

        _closeRoomButton = CreateActionButton("关闭我的房间", "关闭当前托管中的大厅房间，并从房间列表里移除。", () => TaskHelper.RunSafely(CloseMyRoomAsync()), danger: true);
        _closeRoomButton.Visible = false;

        // A single, permanent row keeps the chat viewport stable during polling.
        PanelContainer statusBox = new() { Name = "ActionStatusBox", ClipContents = true };
        var statusStyle = CreatePixelStyle(SurfaceMutedColor, BorderColor, borderWidth: 1, padding: 6, shadowSize: 0);
        statusStyle.ContentMarginLeft = statusStyle.ContentMarginRight = 0;
        statusBox.AddThemeStyleboxOverride("panel", statusStyle);
        HBoxContainer statusBody = new();
        statusBody.AddThemeConstantOverride("separation", 8);
        statusBox.AddChild(statusBody);
        _createStatus = AddActionStatus(statusBody, "CreateStatus", "建房");
        _joinStatus = AddActionStatus(statusBody, "JoinStatus", "加入");
        _syncStatus = AddActionStatus(statusBody, "SyncStatus", "同步");
        UpdateSyncStatus();

        // Keep legacy label hidden for any code that still references it
        _actionAvailabilityLabel = new Label { Visible = false };
        statusBody.AddChild(_actionAvailabilityLabel);

        body.AddChild(statusBox);
        body.AddChild(_closeRoomButton);
        return card;
    }

    private Control BuildSupportCard()
    {
        PanelContainer card = CreatePixelBorderPanel(background: CardColor, padding: 22);
        VBoxContainer body = new();
        body.AddThemeConstantOverride("separation", 12);
        card.AddChild(body);

        Label title = CreateBodyLabel("手动 LAN/IP 直连仍保留在原 Host/Join 页面，仅作为开发和故障回退入口。");
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.AddThemeColorOverride("font_color", TextMutedColor);
        body.AddChild(title);
        return card;
    }

    private Control BuildCreateDialog()
    {
        Control shell = CreateDialogShell(out VBoxContainer body, spacious: true);
        _createDialogContainer = shell;

        body.AddChild(CreateSectionLabel("创建房间"));

        body.AddChild(BuildLabeledInputRow("房间名", GetSuggestedRoomName(), out _roomNameInput, "房间列表里展示的名称", showLengthCounter: true, maxLength: LanConnectConfig.MaxRoomNameLength));
        Control roomTypeRow = BuildLabeledOptionRow(
            "房间类型",
            out _roomTypeOption,
            ("标准模式", 0),
            ("多人每日挑战", 1),
            ("自定义模式", 2));
        body.AddChild(roomTypeRow);
        _roomTypeOption.ItemSelected += OnCreateGameModeSelected;
        body.AddChild(BuildProtocolProfileRow());
        body.AddChild(BuildLabeledInputRow("可选密码", string.Empty, out _roomPasswordInput, "留空表示公开房间", showLengthCounter: true, maxLength: LanConnectConfig.MaxRoomPasswordLength));
        body.AddChild(BuildMaxPlayersRow());

        if (_roomNameInput != null)
        {
            _roomNameInput.Connect(LineEdit.SignalName.TextSubmitted, Callable.From<string>(_ => TaskHelper.RunSafely(CreateRoomAsync())));
        }

        if (_roomPasswordInput != null)
        {
            _roomPasswordInput.Connect(LineEdit.SignalName.TextSubmitted, Callable.From<string>(_ => TaskHelper.RunSafely(CreateRoomAsync())));
        }

        _createDialogErrorLabel = CreateBodyLabel(string.Empty);
        _createDialogErrorLabel.Visible = false;
        _createDialogErrorLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _createDialogErrorLabel.AddThemeColorOverride("font_color", DangerColor);
        body.AddChild(_createDialogErrorLabel);

        HBoxContainer buttons = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        buttons.AddThemeConstantOverride("separation", 10);
        body.AddChild(buttons);

        Button cancel = CreateActionButton("取消", "返回大厅，不发布房间。", CloseCreateDialog);
        cancel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(cancel);

        Button submit = CreateActionButton("发布房间", "创建新的大厅房间，并直接进入现有联机流程。", () => TaskHelper.RunSafely(CreateRoomAsync()), primary: true);
        submit.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _createDialogSubmitButton = submit;
        buttons.AddChild(submit);
        RefreshProtocolProfileOptionAvailability();
        return shell;
    }

    private Control BuildCreateGuardDialog()
    {
        Control shell = CreateDialogShell(out VBoxContainer body);
        _createGuardDialogContainer = shell;

        _createGuardDialogTitle = CreateSectionLabel("创建房间提示");
        body.AddChild(_createGuardDialogTitle);

        _createGuardDialogMessage = CreateBodyLabel("正在检查当前服务器的可用带宽。");
        _createGuardDialogMessage.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        body.AddChild(_createGuardDialogMessage);

        _createGuardDialogDetail = CreateBodyLabel(string.Empty);
        _createGuardDialogDetail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _createGuardDialogDetail.AddThemeColorOverride("font_color", TextMutedColor);
        body.AddChild(_createGuardDialogDetail);

        HBoxContainer buttons = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        buttons.AddThemeConstantOverride("separation", 10);
        body.AddChild(buttons);

        Button cancel = CreateActionButton("取消", "返回大厅，不继续这次建房操作。", CloseCreateGuardDialog);
        cancel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(cancel);

        Button switchServer = CreateActionButton(
            "切换服务器",
            "打开公共服务器列表，选择其他可用服务器后再创建房间。",
            SwitchServerFromCreateGuardAsync,
            primary: true);
        switchServer.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(switchServer);

        _createGuardContinueButton = CreateActionButton(
            "继续创建",
            "忽略当前提示并继续打开建房窗口。",
            ContinueCreateAfterGuardDecision);
        _createGuardContinueButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _createGuardContinueButton.Visible = false;
        buttons.AddChild(_createGuardContinueButton);
        return shell;
    }

    private Control BuildJoinPasswordDialog()
    {
        Control shell = CreateDialogShell(out VBoxContainer body);
        _joinPasswordDialogContainer = shell;

        _joinPasswordDialogTitle = CreateSectionLabel("输入房间密码");
        body.AddChild(_joinPasswordDialogTitle);

        Label description = CreateBodyLabel("该房间已启用密码保护。输入正确密码后会直接走现有 JoinFlow。");
        description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        description.AddThemeColorOverride("font_color", TextMutedColor);
        body.AddChild(description);

        body.AddChild(BuildLabeledInputRow("密码", string.Empty, out _joinPasswordInput, "该房间开启了密码保护", showLengthCounter: true, maxLength: LanConnectConfig.MaxRoomPasswordLength));
        if (_joinPasswordInput != null)
        {
            _joinPasswordInput.Secret = true;
            _joinPasswordInput.Connect(LineEdit.SignalName.TextSubmitted, Callable.From<string>(_ => TaskHelper.RunSafely(SubmitJoinPasswordAsync())));
        }

        _joinPasswordDialogErrorLabel = CreateBodyLabel(string.Empty);
        _joinPasswordDialogErrorLabel.Visible = false;
        _joinPasswordDialogErrorLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _joinPasswordDialogErrorLabel.AddThemeColorOverride("font_color", DangerColor);
        body.AddChild(_joinPasswordDialogErrorLabel);

        HBoxContainer buttons = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        buttons.AddThemeConstantOverride("separation", 10);
        body.AddChild(buttons);

        Button cancel = CreateActionButton("取消", "返回大厅，不发起加入。", CloseJoinPasswordDialog);
        cancel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(cancel);

        Button submit = CreateActionButton("加入房间", "使用当前密码加入房间。", () => TaskHelper.RunSafely(SubmitJoinPasswordAsync()), primary: true);
        submit.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(submit);
        return shell;
    }

    private Control BuildResumeSlotDialog()
    {
        Control shell = CreateDialogShell(out VBoxContainer body);
        _resumeSlotDialogContainer = shell;

        _resumeSlotDialogTitle = CreateSectionLabel("选择续局角色");
        body.AddChild(_resumeSlotDialogTitle);

        Label description = CreateBodyLabel("这个房间来自多人续局存档。请选择一个当前没人控制的角色槽位，再进入该续局。");
        description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        description.AddThemeColorOverride("font_color", TextMutedColor);
        body.AddChild(description);

        _resumeSlotDialogOptions = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _resumeSlotDialogOptions.AddThemeConstantOverride("separation", 10);
        body.AddChild(_resumeSlotDialogOptions);

        _resumeSlotDialogErrorLabel = CreateBodyLabel(string.Empty);
        _resumeSlotDialogErrorLabel.Visible = false;
        _resumeSlotDialogErrorLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _resumeSlotDialogErrorLabel.AddThemeColorOverride("font_color", DangerColor);
        body.AddChild(_resumeSlotDialogErrorLabel);

        Button cancel = CreateActionButton("取消", "返回大厅，不加入该续局房间。", CloseResumeSlotDialog);
        cancel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        body.AddChild(cancel);
        return shell;
    }

    private Control BuildProgressDialog()
    {
        Control shell = CreateDialogShell(out VBoxContainer body);
        _progressDialogContainer = shell;

        HBoxContainer header = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        header.AddThemeConstantOverride("separation", 12);
        body.AddChild(header);

        _progressDialogTitle = CreateSectionLabel("正在处理");
        _progressDialogTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(_progressDialogTitle);

        _progressDialogCancelButton = CreateDestructiveToolbarIconButton("取消当前连接", CancelActiveJoinRequest, GlyphIconKind.XClose);
        _progressDialogCancelButton.CustomMinimumSize = new Vector2(42f, 42f);
        _progressDialogCancelButton.Visible = false;
        header.AddChild(_progressDialogCancelButton);

        _progressDialogMessage = CreateTitleLabel("正在连接房间", 24);
        _progressDialogMessage.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        body.AddChild(_progressDialogMessage);

        _progressDialogHint = CreateBodyLabel("连接较慢时请稍候，期间不要重复点击按钮或关闭页面。");
        _progressDialogHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _progressDialogHint.AddThemeColorOverride("font_color", TextMutedColor);
        body.AddChild(_progressDialogHint);
        return shell;
    }

    private Control BuildFilterDialog()
    {
        Control shell = CreateDialogShell(out VBoxContainer body, spacious: true, filters: true);
        shell.Name = "RoomFilters";
        _filterDialogContainer = shell;
        body.AddThemeConstantOverride("separation", 10);

        // ── Section: 房间类型 ──
        body.AddChild(CreateBodyLabel("房间类型"));

        HBoxContainer accessRow = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        accessRow.AddThemeConstantOverride("separation", 10);
        body.AddChild(accessRow);

        _filterPublicButton = CreateFilterToggleButton("公开", () =>
        {
            _showPublicRooms = !_showPublicRooms;
            ApplyRoomFilterState("dialog_public");
        });
        accessRow.AddChild(_filterPublicButton);

        _filterLockedButton = CreateFilterToggleButton("上锁", () =>
        {
            _showLockedRooms = !_showLockedRooms;
            ApplyRoomFilterState("dialog_locked");
        });
        accessRow.AddChild(_filterLockedButton);

        _filterJoinableButton = CreateFilterToggleButton("可加入", () =>
        {
            _joinableOnlyFilter = !_joinableOnlyFilter;
            ApplyRoomFilterState("dialog_joinable");
        });
        accessRow.AddChild(_filterJoinableButton);

        HFlowContainer Group(string caption)
        {
            body.AddChild(CreateBodyLabel(caption));
            HFlowContainer row = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("h_separation", 8);
            row.AddThemeConstantOverride("v_separation", 6);
            body.AddChild(row);
            return row;
        }

        var modes = Group("游戏模式 · 可多选");
        foreach (var (key, label) in FilterModes.Prepend(("", "不限")))
        {
            Button chip = CreateFilterToggleButton(label, () => ToggleFilter(_selectedModes, key));
            chip.Name = "Mode_" + key;
            modes.AddChild(chip);
            _modeButtons.Add(key, chip);
        }
        _versionRow = Group("游戏版本 · 可多选");
        _versionRow.Name = "GameVersions";
        return shell;
    }

    private void ToggleFilter(HashSet<string> selection, string key)
    {
        if (key.Length == 0) selection.Clear();
        else if (!selection.Add(key)) selection.Remove(key);
        ApplyRoomFilterState(selection == _selectedModes ? "mode" : "version");
    }

    private static string VersionKey(string? version)
    {
        string value = version?.Trim() ?? "";
        if (value.Length > 1 && value[0] is 'v' or 'V' && char.IsDigit(value[1])) value = value[1..];
        return value.Length == 0 ? "未知版本" : value;
    }

    private static string VersionCaption(string key) => char.IsDigit(key[0]) ? "v" + key : key;

    private void SyncVersionOptions()
    {
        if (_versionRow == null) return;
        var keys = _rooms.Select(r => VersionKey(r.Version)).Concat(_selectedVersions)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(key => System.Version.TryParse(key.Split('-')[0], out var v) ? v : null)
            .ThenBy(key => key, StringComparer.OrdinalIgnoreCase).Prepend("").ToArray();
        foreach (string stale in _versionButtons.Keys.Except(keys, StringComparer.OrdinalIgnoreCase).ToArray())
        {
            var button = _versionButtons[stale];
            _versionRow.RemoveChild(button);
            button.QueueFree();
            _versionButtons.Remove(stale);
        }
        int index = 0;
        foreach (string key in keys)
        {
            if (!_versionButtons.TryGetValue(key, out var button))
            {
                button = CreateFilterToggleButton(key == "" ? "不限" : VersionCaption(key),
                    () => ToggleFilter(_selectedVersions, key));
                _versionRow.AddChild(button);
                _versionButtons.Add(key, button);
            }
            if (button.GetIndex() != index) _versionRow.MoveChild(button, index);
            index++;
        }
    }

    private Button CreateFilterToggleButton(string text, Action onPressed)
    {
        Button button = new()
        {
            Text = UiText(text),
            CustomMinimumSize = new Vector2(0f, 44f)
        };
        ApplyFilterChipStyle(button, active: true);
        button.Connect(BaseButton.SignalName.Pressed, Callable.From(onPressed));
        return button;
    }

    private void SyncFilterDialogButtons(int matches)
    {
        if (_filterPublicButton != null) ApplyFilterChipStyle(_filterPublicButton, _showPublicRooms);
        if (_filterLockedButton != null) ApplyFilterChipStyle(_filterLockedButton, _showLockedRooms);
        if (_filterJoinableButton != null) ApplyFilterChipStyle(_filterJoinableButton, _joinableOnlyFilter);
        SyncVersionOptions();
        foreach (var (key, chip) in _modeButtons)
            ApplyFilterChipStyle(chip, key == "" ? _selectedModes.Count == 0 : _selectedModes.Contains(key));
        foreach (var (key, chip) in _versionButtons)
            ApplyFilterChipStyle(chip, key == "" ? _selectedVersions.Count == 0 : _selectedVersions.Contains(key));
        SetLabelText(_matchCount, $"匹配 {matches} / {_rooms.Count}");
    }

    private void OpenFilterDialog()
    {
        if (_filterDialogContainer == null) return;
        RememberDialogReturnFocus();
        SyncFilterDialogButtons(GetFilteredRooms().Count);
        _filterDialogContainer.Visible = true;
        _filterDialogContainer.MoveToFront();
        _filterPublicButton?.GrabFocus();
    }

    private void CloseFilterDialog()
    {
        if (_filterDialogContainer != null)
        {
            _filterDialogContainer.Visible = false;
        }

        RestoreDialogReturnFocus();
    }

    // ── Theme picker ───────────────────────────────────────────────────────────

    private Control BuildThemeMenu()
    {
        Control shell = new()
        {
            Name = "LanConnectThemeMenu",
            Visible = false,
            MouseFilter = MouseFilterEnum.Stop
        };
        shell.SetAnchorsPreset(LayoutPreset.FullRect);
        shell.Connect(Control.SignalName.GuiInput, Callable.From<InputEvent>(OnThemeMenuBackgroundInput));
        _themeMenuContainer = shell;

        PanelContainer panel = CreatePixelBorderSmPanel(background: CardColor, padding: 8);
        panel.MouseFilter = MouseFilterEnum.Stop;
        panel.CustomMinimumSize = new Vector2(220f, 0f);
        shell.AddChild(panel);
        _themeMenuPanel = panel;

        VBoxContainer rows = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        rows.AddThemeConstantOverride("separation", 4);
        panel.AddChild(rows);

        foreach (LanConnectLobbyTheme theme in LanConnectLobbyThemes.All)
        {
            rows.AddChild(CreateThemeMenuRow(theme));
        }

        return shell;
    }

    private Button CreateThemeMenuRow(LanConnectLobbyTheme theme)
    {
        bool current = ReferenceEquals(theme, LobbyTheme);
        Button button = new()
        {
            Text = string.Empty,
            Name = $"ThemeRow_{theme.Id}",
            TooltipText = UiText($"切换到{theme.DisplayName}"),
            CustomMinimumSize = new Vector2(0f, 40f),
            Alignment = HorizontalAlignment.Left
        };
        ApplyInlineButtonStyle(button, accent: false);
        if (current)
        {
            button.AddThemeStyleboxOverride("normal", CreatePixelPressStyle(AccentMutedColor, BorderColor, 2, 12, 3, 0));
        }

        MarginContainer host = new()
        {
            MouseFilter = MouseFilterEnum.Ignore
        };
        host.SetAnchorsPreset(LayoutPreset.FullRect);
        host.AddThemeConstantOverride("margin_left", 10);
        host.AddThemeConstantOverride("margin_right", 10);
        button.AddChild(host);
        SetupPressShift(button, host, 3);

        HBoxContainer row = new()
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        row.AddThemeConstantOverride("separation", 10);
        host.AddChild(row);

        row.AddChild(new GlyphIcon
        {
            Kind = GlyphIconKind.Palette,
            GlyphColor = TextMutedColor,
            CustomMinimumSize = new Vector2(18f, 18f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        });

        Label label = new()
        {
            Text = UiText(theme.DisplayName),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        label.AddThemeColorOverride("font_color", TextStrongColor);
        label.AddThemeFontSizeOverride("font_size", 15);
        row.AddChild(label);

        row.AddChild(new GlyphIcon
        {
            Kind = GlyphIconKind.Check,
            GlyphColor = AccentColor,
            CustomMinimumSize = new Vector2(18f, 18f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            Visible = current
        });

        SetupChildHoverTint(button, TextStrongColor, HoverFgColor);

        string themeId = theme.Id;
        button.Connect(BaseButton.SignalName.Pressed, Callable.From(() => SelectTheme(themeId)));
        return button;
    }

    private void OnThemeMenuBackgroundInput(InputEvent inputEvent)
    {
        if (inputEvent is InputEventMouseButton { Pressed: true } || inputEvent.IsActionPressed("ui_cancel"))
        {
            CloseThemeMenu();
            _themeMenuContainer?.AcceptEvent();
        }
    }

    private bool AnyLobbyDialogVisible() =>
        _createDialogContainer?.Visible == true
        || _createGuardDialogContainer?.Visible == true
        || _joinPasswordDialogContainer?.Visible == true
        || _progressDialogContainer?.Visible == true
        || _resumeSlotDialogContainer?.Visible == true
        || _filterDialogContainer?.Visible == true
        || _settingsSection?.Visible == true
        || _inviteConfirmDialogContainer?.Visible == true;

    private void ToggleThemeMenu()
    {
        if (_themeMenuContainer == null)
        {
            return;
        }

        if (_themeMenuContainer.Visible)
        {
            CloseThemeMenu();
            return;
        }

        if (AnyLobbyDialogVisible())
        {
            return;
        }

        _themeMenuContainer.Visible = true;
        PositionThemeMenu();
        CallDeferred(MethodName.PositionThemeMenu);
    }

    private void CloseThemeMenu()
    {
        if (_themeMenuContainer != null)
        {
            _themeMenuContainer.Visible = false;
        }
    }

    private void PositionThemeMenu()
    {
        if (_themeMenuContainer is not { Visible: true } || _themeMenuPanel == null || _themeButton == null)
        {
            return;
        }

        Vector2 panelSize = _themeMenuPanel.Size;
        Vector2 minimum = _themeMenuPanel.GetCombinedMinimumSize();
        panelSize = new Vector2(Math.Max(panelSize.X, minimum.X), Math.Max(panelSize.Y, minimum.Y));

        Vector2 anchor = _themeMenuContainer.GetGlobalTransform().AffineInverse() * _themeButton.GetGlobalRect().End;
        Vector2 origin = new(anchor.X - panelSize.X, anchor.Y + 6f);

        Vector2 bounds = _themeMenuContainer.Size;
        if (bounds.X > 0f && bounds.Y > 0f)
        {
            origin = new Vector2(
                Math.Clamp(origin.X, 8f, Math.Max(8f, bounds.X - panelSize.X - 8f)),
                Math.Clamp(origin.Y, 8f, Math.Max(8f, bounds.Y - panelSize.Y - 8f)));
        }

        _themeMenuPanel.Position = origin;
        _themeMenuPanel.Size = panelSize;
    }

    private void SelectTheme(string themeId)
    {
        CloseThemeMenu();
        if (!LanConnectLobbyThemes.Select(themeId))
        {
            return;
        }

        GD.Print($"sts2_lan_connect overlay: theme -> {themeId}");
        RebuildForThemeChange();
    }

    /// <summary>
    /// Rebuilds the lobby with the new theme. BuildUi assigns ~100 node fields, so the only safe
    /// rebuild is to replace the whole node: a fresh overlay takes this one's place in the parent.
    /// </summary>
    private void RebuildForThemeChange()
    {
        if (_testMode || _submenu == null || _stack == null || _loadingOverlay == null)
        {
            return;
        }

        Node? parent = GetParent();
        if (parent == null)
        {
            return;
        }

        bool settingsVisible = _settingsSection?.Visible == true;
        PersistSettings();

        LanConnectLobbyOverlay fresh = new();
        // Initialize discards templateButton (it is only kept for the legacy signature).
        fresh.Initialize(_submenu, null!, _stack, _loadingOverlay);

        // Carry light state across so the room list does not flash empty.
        fresh._rooms.AddRange(_rooms);
        fresh._selectedRoomId = _selectedRoomId;
        fresh._roomSearchQuery = _roomSearchQuery;
        fresh._joinableOnlyFilter = _joinableOnlyFilter;
        fresh._showPublicRooms = _showPublicRooms;
        fresh._showLockedRooms = _showLockedRooms;
        fresh._selectedModes.UnionWith(_selectedModes);
        fresh._selectedVersions.UnionWith(_selectedVersions);
        fresh._currentPageIndex = _currentPageIndex;
        fresh._roomsPerPage = _roomsPerPage;
        fresh._hasSyncedRooms = _hasSyncedRooms;
        fresh._newRoomIds.UnionWith(_newRoomIds);
        fresh.UpdateRefreshCaption();

        int index = GetIndex();
        Name = LanConnectConstants.LobbyOverlayName + "_retired";
        Visible = false;
        parent.AddChild(fresh);
        parent.MoveChild(fresh, index);

        // Initialize() ended with HideOverlay(); ShowOverlayCore re-hides the underlying menu.
        fresh.ShowOverlayCore(startConnectivity: true, publishChatVisibility: true);
        if (settingsVisible)
        {
            fresh.ToggleSettingsVisibility();
        }

        QueueFree();
    }

    private Control CreateDialogShell(out VBoxContainer body, bool spacious = false, bool settings = false, bool filters = false)
    {
        Control shell = new()
        {
            Visible = false,
            MouseFilter = MouseFilterEnum.Stop
        };
        LanConnectBlockingModal.Register(shell);
        shell.SetAnchorsPreset(LayoutPreset.FullRect);

        ColorRect veil = new()
        {
            Color = ModalVeilColor,
            MouseFilter = MouseFilterEnum.Stop
        };
        veil.SetAnchorsPreset(LayoutPreset.FullRect);
        shell.AddChild(veil);

        PanelContainer card = CreatePixelBorderPanel(background: CardColor, padding: 22);
        body = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        body.AddThemeConstantOverride("separation", 14);

        if (spacious)
        {
            VBoxContainer dialogBody = body;
            if (!settings && !filters)
            {
                _createDialogCard = card;
                _createDialogBody = dialogBody;
            }
            shell.AddChild(card);
            ScrollContainer scroll = new()
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
                FollowFocus = true
            };
            HBoxContainer? header = null;
            if (settings || filters)
            {
                var stack = new VBoxContainer();
                card.AddChild(stack);
                header = new HBoxContainer();
                stack.AddChild(header);
                var title = CreateSectionLabel(filters ? "筛选条件" : "玩家与网络");
                title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                header.AddChild(title);
                if (filters)
                {
                    header.AddThemeConstantOverride("separation", 12);
                    _matchCount = CreateBodyLabel("");
                    _matchCount.Name = "MatchCount";
                    _matchCount.SizeFlagsVertical = SizeFlags.ShrinkCenter;
                    header.AddChild(_matchCount);
                    var reset = CreateInlineButton("重置", ClearRoomFiltersAndSearch);
                    reset.Name = "ResetFilters";
                    header.AddChild(reset);
                }
                Action dismiss = filters ? CloseFilterDialog : ToggleSettingsVisibility;
                var close = CreateToolbarIconButton(filters ? "关闭筛选" : "关闭设置", dismiss, GlyphIconKind.XClose);
                close.Name = filters ? "CloseFilters" : "CloseSettings";
                header.AddChild(close);
                stack.AddChild(scroll);
                veil.GuiInput += input =>
                {
                    if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }
                        or InputEventScreenTouch { Pressed: true })
                    {
                        veil.AcceptEvent();
                        if (shell.Visible) dismiss();
                    }
                };
            }
            else card.AddChild(scroll);
            scroll.AddChild(body);

            void UpdateLayout()
            {
                Vector2 viewport = shell.Size;
                if (viewport.X <= 0f || viewport.Y <= 0f)
                {
                    viewport = shell.GetViewportRect().Size;
                }

                float margin = Math.Clamp(Math.Min(viewport.X, viewport.Y) * 0.04f, 14f, 36f);
                float availableWidth = Math.Max(1f, viewport.X - margin * 2f);
                float availableHeight = Math.Max(1f, viewport.Y - margin * 2f);
                float width = Math.Min(760f, availableWidth);
                float headerHeight = header == null ? 0f : header.GetCombinedMinimumSize().Y + 12f;
                float desiredHeight = Math.Min(dialogBody.GetCombinedMinimumSize().Y + 44f + headerHeight, 820f);
                float height = Math.Min(Math.Max(filters ? 0f : 420f, desiredHeight), availableHeight);
                card.Position = new Vector2(
                    MathF.Round((viewport.X - width) * 0.5f),
                    MathF.Round((viewport.Y - height) * 0.5f));
                card.Size = new Vector2(MathF.Round(width), MathF.Round(height));
            }

            shell.Resized += UpdateLayout;
            if (settings || filters)
            {
                shell.VisibilityChanged += UpdateLayout;
                dialogBody.MinimumSizeChanged += UpdateLayout;
            }
            Callable.From(UpdateLayout).CallDeferred();
        }
        else
        {
            CenterContainer center = new();
            center.SetAnchorsPreset(LayoutPreset.FullRect);
            shell.AddChild(center);

            MarginContainer margin = new();
            margin.SetAnchorsPreset(LayoutPreset.Center);
            margin.OffsetLeft = -300f;
            margin.OffsetTop = -180f;
            margin.OffsetRight = 300f;
            margin.OffsetBottom = 180f;
            center.AddChild(margin);

            card.CustomMinimumSize = new Vector2(560f, 0f);
            margin.AddChild(card);
            card.AddChild(body);
        }
        return shell;
    }

    private Control BuildLabeledInputRow(string labelText, string initialValue, out LineEdit input, string placeholder, bool showLengthCounter = false, int maxLength = 0)
    {
        VBoxContainer row = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        row.AddThemeConstantOverride("separation", 6);

        HBoxContainer header = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        header.AddThemeConstantOverride("separation", 8);
        row.AddChild(header);

        Label label = CreateBodyLabel(labelText);
        label.AddThemeColorOverride("font_color", TextStrongColor);
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(label);

        input = new LineEdit
        {
            Text = initialValue,
            PlaceholderText = UiText(placeholder),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SelectAllOnFocus = true,
            MaxLength = maxLength
        };
        ApplyInputStyle(input);
        if (showLengthCounter)
        {
            LineEdit lengthTrackedInput = input;
            Label counterLabel = CreateBodyLabel(string.Empty);
            counterLabel.HorizontalAlignment = HorizontalAlignment.Right;
            counterLabel.AddThemeColorOverride("font_color", TextMutedColor);
            header.AddChild(counterLabel);

            void UpdateCounter()
            {
                int maxLengthValue = lengthTrackedInput.MaxLength > 0 ? lengthTrackedInput.MaxLength : lengthTrackedInput.Text.Length;
                SetLabelText(counterLabel, $"{lengthTrackedInput.Text.Length}/{maxLengthValue}");
            }

            _lengthCounterUpdaters[lengthTrackedInput] = UpdateCounter;
            lengthTrackedInput.Connect(LineEdit.SignalName.TextChanged, Callable.From<string>(_ => UpdateCounter()));
            UpdateCounter();
        }

        input.Connect(LineEdit.SignalName.FocusExited, Callable.From(PersistSettings));
        row.AddChild(input);
        return row;
    }

    private Control BuildLabeledOptionRow(string labelText, out OptionButton option, params (string Label, int Id)[] items)
    {
        VBoxContainer row = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        row.AddThemeConstantOverride("separation", 6);

        Label label = CreateBodyLabel(labelText);
        label.AddThemeColorOverride("font_color", TextStrongColor);
        row.AddChild(label);

        option = new OptionButton
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            FitToLongestItem = false
        };

        foreach ((string itemLabel, int itemId) in items)
        {
            option.AddItem(UiText(itemLabel), itemId);
        }

        ApplyInputStyle(option);
        row.AddChild(option);
        return row;
    }

    private Control BuildProtocolProfileRow()
    {
        VBoxContainer row = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        row.AddThemeConstantOverride("separation", 6);

        Label label = CreateBodyLabel("联机协议");
        label.AddThemeColorOverride("font_color", TextStrongColor);
        row.AddChild(label);

        VBoxContainer choices = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        choices.AddThemeConstantOverride("separation", 10);
        row.AddChild(choices);

        _protocolTailButton = CreateProtocolChoiceButton(
            "新协议",
            "通过官方 Mod 消息注册通道传输，需 0.6.2 及以上客户端；与双方是否安装 RitsuLib、Mod 列表是否相同均无关",
            CreateProtocolTailId);
        choices.AddChild(_protocolTailButton);

        _protocolCompatButton = CreateProtocolChoiceButton(
            "兼容旧版 Mod",
            "沿用旧版联机协议，可与 0.3–0.5 旧版客户端同房；不支持 RitsuLib",
            CreateProtocolCompatId);
        choices.AddChild(_protocolCompatButton);

        _protocolProfileHintLabel = CreateBodyLabel(string.Empty);
        _protocolProfileHintLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _protocolProfileHintLabel.AddThemeColorOverride("font_color", TextMutedColor);
        row.AddChild(_protocolProfileHintLabel);
        RefreshProtocolProfileOptionAvailability();

        return row;
    }

    private Button CreateProtocolChoiceButton(string title, string description, int protocolId)
    {
        Button button = new()
        {
            Text = UiText($"{title}\n{description}"),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 76f),
            FocusMode = FocusModeEnum.All,
            Alignment = HorizontalAlignment.Left,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            AccessibilityName = UiText($"{title}。{description}")
        };
        button.Pressed += () => SelectCreateProtocol(protocolId);
        return button;
    }

    private Control BuildMaxPlayersRow()
    {
        VBoxContainer row = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        row.AddThemeConstantOverride("separation", 6);

        Label label = CreateBodyLabel("最大人数");
        label.AddThemeColorOverride("font_color", TextStrongColor);
        row.AddChild(label);

        _maxPlayersSpinBox = new SpinBox
        {
            MinValue = LanConnectConstants.ProtocolMinPlayers,
            MaxValue = 8,
            Value = 8,
            Step = 1,
            AllowGreater = false,
            AllowLesser = false,
            Rounded = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 48f),
            Suffix = "人"
        };
        LineEdit innerLineEdit = _maxPlayersSpinBox.GetLineEdit();
        innerLineEdit.AddThemeColorOverride("font_color", TextStrongColor);
        innerLineEdit.AddThemeFontSizeOverride("font_size", 16);
        innerLineEdit.SelectAllOnFocus = true;
        _maxPlayersSpinBox.AddThemeStyleboxOverride("up_down", new StyleBoxEmpty());
        _maxPlayersSpinBox.AddThemeColorOverride("up_down", AccentColor);
        StyleBoxFlat spinNormal = CreatePixelStyle(InputBgColor, BorderColor, borderWidth: 2, padding: 12, shadowSize: 0);
        StyleBoxFlat spinFocus = CreatePixelStyle(CardColor, AccentColor, borderWidth: 2, padding: 12, shadowSize: 0);
        innerLineEdit.AddThemeStyleboxOverride("normal", spinNormal);
        innerLineEdit.AddThemeStyleboxOverride("focus", spinFocus);
        row.AddChild(_maxPlayersSpinBox);

        _maxPlayersHintLabel = CreateBodyLabel(string.Empty);
        _maxPlayersHintLabel.AddThemeColorOverride("font_color", TextMutedColor);
        row.AddChild(_maxPlayersHintLabel);

        _maxPlayersSpinBox.Connect(Godot.Range.SignalName.ValueChanged, Callable.From<double>(_ => UpdateMaxPlayersHint()));
        UpdateMaxPlayersHint();

        return row;
    }

    private void FollowSelectedRoom()
    {
        int index = GetFilteredRooms().FindIndex(room => room.RoomId == _selectedRoomId);
        if (index >= 0) _currentPageIndex = index / _roomsPerPage;
    }

    private void UpdateRefreshCaption()
    {
        int count = _newRoomIds.Count;
        SetLabelText(_refreshCaption, count == 0 ? "刷新" : $"刷新 +{count}");
        if (_refreshButton?.FindChild("ActionIcon", true, false) is Control icon)
            icon.Visible = count == 0;
    }

    internal void ApplyRoomSnapshot(IReadOnlyList<LobbyRoomSummary> incoming, bool userInitiated)
    {
        var next = new List<LobbyRoomSummary>(incoming.Count);
        if (userInitiated || !_hasSyncedRooms && _rooms.Count == 0)
        {
            next.AddRange(incoming);
            _newRoomIds.Clear();
            _currentPageIndex = 0;
        }
        else
        {
            // Keep survivors in their slots. Fill vacancies before appending new arrivals.
            var live = incoming.ToDictionary(r => r.RoomId, StringComparer.Ordinal);
            var previous = _rooms.Select(r => r.RoomId).ToHashSet(StringComparer.Ordinal);
            var arrivals = new Queue<LobbyRoomSummary>(incoming.Where(r => !previous.Contains(r.RoomId)));
            _newRoomIds.IntersectWith(live.Keys);
            _newRoomIds.UnionWith(arrivals.Select(r => r.RoomId));
            foreach (var old in _rooms)
            {
                if (live.TryGetValue(old.RoomId, out var current)) next.Add(current);
                else if (arrivals.Count > 0) next.Add(arrivals.Dequeue());
            }
            next.AddRange(arrivals);
        }

        _hasSyncedRooms = true;
        UpdateRefreshCaption();
        bool changed = userInitiated || !AreRoomListsVisuallyEquivalent(_rooms, next);
        _rooms.Clear();
        _rooms.AddRange(next);
        if (changed)
        {
            if (!userInitiated) FollowSelectedRoom();
            RebuildRoomStage();
        }
        else
        {
            foreach (var room in _rooms)
                if (_cards.TryGetValue(room.RoomId, out var view))
                    view.Update(room, room.RoomId == _selectedRoomId);
            UpdateHealthIndicator();
            UpdatePageControls(GetFilteredRooms().Count);
            RefreshSelectedRoomDetails();
        }
    }

    private async Task<bool> RefreshRoomsAsync(
        bool userInitiated = false,
        bool allowActionInFlight = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_refreshInFlight || _serverPickerOpen || (_actionInFlight && !allowActionInFlight))
        {
            return false;
        }

        PersistSettings();
        _refreshInFlight = true;
        GD.Print("sts2_lan_connect overlay: refresh started");
        _timeUntilAutoRefresh = LanConnectConstants.LobbyRefreshIntervalSeconds;
        if (userInitiated || _rooms.Count == 0)
        {
            SetStatus("正在刷新大厅列表...");
        }

        UpdateActionButtons();

        try
        {
            using LobbyApiClient apiClient = LobbyApiClient.CreateConfigured();
            Task<double?> probeTask = MeasureLobbyProbeRttSafeAsync(apiClient, cancellationToken);
            Task<(bool Success, IReadOnlyList<LobbyAnnouncementItem> Items)> announcementTask = FetchAnnouncementsSafeAsync(apiClient, cancellationToken);
            Task<IReadOnlyList<LobbyRoomSummary>> roomsTask = apiClient.GetRoomsAsync(cancellationToken);
            await Task.WhenAll(probeTask, announcementTask, roomsTask);
            IReadOnlyList<LobbyRoomSummary> rooms = await roomsTask;
            double? measuredProbeRtt = await probeTask;
            (bool announcementSuccess, IReadOnlyList<LobbyAnnouncementItem> announcementItems) = await announcementTask;
            _lastLobbyRttMs = measuredProbeRtt ?? -1d;
            _consecutiveRefreshFailures = 0;
            if (announcementSuccess)
            {
                ApplyAnnouncements(announcementItems);
            }
            else
            {
                EnsureAnnouncementFallback();
            }

            ApplyRoomSnapshot(rooms, userInitiated);

            GD.Print(
                $"sts2_lan_connect overlay: refresh completed with {_rooms.Count} rooms, probeRttMs={(measuredProbeRtt.HasValue ? $"{measuredProbeRtt.Value:0}" : "<unavailable>")}");
            SetStatus(string.Empty);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (LobbyServiceException ex)
        {
            _consecutiveRefreshFailures++;
            _lastLobbyRttMs = -1d;
            GD.Print($"sts2_lan_connect overlay: refresh failed with lobby error {ex.Code} - {ex.Message}");
            EnsureAnnouncementFallback();
            UpdateHealthIndicator();
            if (userInitiated || _rooms.Count == 0)
            {
                SetStatus($"大厅服务不可用：{ex.Message}");
            }
            else
            {
                SetStatus($"大厅刷新失败，已保留上次成功列表：{ex.Message}\n{RefreshFailureSwitchHint}");
            }
            return false;
        }
        catch (Exception ex)
        {
            _consecutiveRefreshFailures++;
            _lastLobbyRttMs = -1d;
            GD.Print($"sts2_lan_connect overlay: refresh failed with exception {ex.Message}");
            EnsureAnnouncementFallback();
            UpdateHealthIndicator();
            if (userInitiated || _rooms.Count == 0)
            {
                SetStatus($"刷新大厅失败：{ex.Message}");
            }
            else
            {
                SetStatus($"大厅刷新失败，已保留上次成功列表：{ex.Message}\n{RefreshFailureSwitchHint}");
            }
            return false;
        }
        finally
        {
            _refreshInFlight = false;
            GD.Print("sts2_lan_connect overlay: refresh finished");
            UpdateActionButtons();
        }
    }

    private async Task<(bool Success, IReadOnlyList<LobbyAnnouncementItem> Items)> FetchAnnouncementsSafeAsync(
        LobbyApiClient apiClient,
        CancellationToken cancellationToken = default)
    {
        try
        {
            IReadOnlyList<LobbyAnnouncementItem> items = await apiClient.GetAnnouncementsAsync(cancellationToken);
            return (true, items);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            GD.Print($"sts2_lan_connect overlay: announcement request failed with exception {ex.Message}");
            return (false, Array.Empty<LobbyAnnouncementItem>());
        }
    }

    private void ApplyAnnouncements(IReadOnlyList<LobbyAnnouncementItem> items)
    {
        _announcements.Clear();
        foreach (LobbyAnnouncementItem item in items)
        {
            if (!item.Enabled)
            {
                continue;
            }

            _announcements.Add(item);
        }

        GD.Print($"sts2_lan_connect overlay: announcements applied count={_announcements.Count}");

        EnsureAnnouncementFallback();
        _announcementCarousel?.SetAnnouncements(_announcements);
    }

    private void EnsureAnnouncementFallback()
    {
        if (_announcements.Count == 0)
        {
            _announcements.Clear();
            _announcements.Add(new LobbyAnnouncementItem
            {
                Id = "default-info",
                Type = "info",
                Title = "暂无公告",
                DateLabel = string.Empty,
                Body = HasAvailableLobbyEndpoint()
                    ? "浏览房间列表，或稍后刷新查看最新公告。"
                    : "当前客户端尚未绑定大厅服务。请在设置中填写 HTTP 覆盖地址。",
                Enabled = true,
            });
        }

        _announcementCarousel?.SetAnnouncements(_announcements);
    }

    private sealed record RoomCardView(LobbyRoomSummary Room, bool Host, LanConnectLobbyTheme Theme,
        Control Root, RoomMetaColumns Columns, Action<LobbyRoomSummary, bool> Update);

    private readonly Dictionary<string, RoomCardView> _cards = new(StringComparer.Ordinal);
    private readonly List<Control> _spacers = new();

    private void RemoveUnusedCards(IReadOnlyList<LobbyRoomSummary> rooms)
    {
        foreach (RoomCardView view in _cards.Values.ToArray())
        {
            LobbyRoomSummary? next = rooms.FirstOrDefault(r => r.RoomId == view.Room.RoomId);
            if (next != null && view.Host == (LanConnectLobbyRuntime.Instance?.ActiveRoomId == next.RoomId)
                && view.Theme == LobbyTheme && AreRoomCardsVisuallyEquivalent(view.Room, next, ignoreCounts: true)
                && GodotObject.IsInstanceValid(view.Root) && view.Root.GetParent() == _roomListContainer)
                continue;

            _cards.Remove(view.Room.RoomId);
            if (GodotObject.IsInstanceValid(view.Root))
            {
                view.Root.GetParent()?.RemoveChild(view.Root);
                view.Root.QueueFree();
            }
        }
    }

    private void RebuildRoomStage()
    {
        if (_roomListContainer == null || _roomListSummaryLabel == null || _pageSummaryLabel == null)
        {
            return;
        }

        string? focusedRoomId = GetFocusedRoomCardId();
        if (!string.IsNullOrWhiteSpace(focusedRoomId))
        {
            _pendingRoomCardFocusRestoreId = focusedRoomId;
        }

        UpdateHealthIndicator();
        List<LobbyRoomSummary> filteredRooms = GetFilteredRooms();
        if (_filterDialogContainer is { Visible: true }) SyncFilterDialogButtons(filteredRooms.Count);
        List<LobbyRoomSummary> pageRooms = GetVisibleRooms(filteredRooms);
        RemoveUnusedCards(pageRooms);
        int slots = pageRooms.Count == 0 ? 0 : _roomsPerPage - pageRooms.Count;
        _spacers.RemoveAll(c => !GodotObject.IsInstanceValid(c) || c.GetParent() != _roomListContainer);
        while (_spacers.Count > slots)
            _spacers.RemoveAt(_spacers.Count - 1);
        // Remove stale placeholders before inserting replacements. QueueFree alone leaves
        // them participating in layout until the end of the frame.
        foreach (Node child in _roomListContainer.GetChildren())
        {
            if (child is Control c && (_spacers.Contains(c) || _cards.Values.Any(v => v.Root == c)))
                continue;
            _roomListContainer.RemoveChild(child);
            child.QueueFree();
        }

        if (filteredRooms.Count == 0)
        {
            _selectedRoomId = null;
            bool hasSearchOrFilter = HasRoomSearchOrFilter();
            SetLabelText(
                _roomListSummaryLabel,
                _rooms.Count == 0
                    ? "大厅当前没有房间。"
                    : $"没有匹配结果 · 当前筛选：{DescribeRoomFilterState()}");
            SetLabelText(_pageSummaryLabel, "PAGE 0/0");
            if (_rooms.Count == 0)
            {
                _roomListContainer.AddChild(CreateEmptyRoomCard(
                    "大厅当前没有房间。",
                    "刷新大厅后，你也可以在右侧直接创建一个新的公开房间。"));
                SetLabelText(
                    _actionAvailabilityLabel,
                    HasAvailableLobbyEndpoint()
                        ? "你可以先刷新大厅，或者直接在右侧创建一个新的房间。"
                        : "当前客户端未绑定内置大厅服务。请在设置里填写 HTTP 覆盖地址。");
                _actionAvailabilityLabel?.AddThemeColorOverride("font_color", HasAvailableLobbyEndpoint() ? AccentColor : DangerColor);
            }
            else
            {
                _roomListContainer.AddChild(CreateEmptyRoomCard(
                    "没有匹配结果。",
                    hasSearchOrFilter
                        ? "尝试缩短关键词，或取消部分筛选后重试。"
                        : "可检索字段包括房间名、房主名、版本和状态。"));
                SetLabelText(
                    _actionAvailabilityLabel,
                    hasSearchOrFilter
                        ? "尝试缩短关键词，或取消部分筛选后重新查看完整房间列表。"
                        : "尝试刷新大厅后重新查看完整房间列表。");
                _actionAvailabilityLabel?.AddThemeColorOverride("font_color", AccentColor);
            }

            UpdatePageControls(filteredRooms.Count);
            RefreshSelectedRoomDetails();
            _pendingRoomCardFocusRestoreId = null;
            return;
        }

        if (pageRooms.Count == 0)
        {
            _selectedRoomId = null;
            UpdatePageControls(filteredRooms.Count);
            RefreshSelectedRoomDetails();
            _pendingRoomCardFocusRestoreId = null;
            return;
        }

        if (string.IsNullOrWhiteSpace(_selectedRoomId) || !pageRooms.Exists(room => room.RoomId == _selectedRoomId))
        {
            _selectedRoomId = pageRooms[0].RoomId;
        }

        LobbyRoomSummary selectedRoom = pageRooms.Find(room => room.RoomId == _selectedRoomId) ?? pageRooms[0];
        RefreshSelectedRoomDetails();
        bool selectedIsHostRoom = LanConnectLobbyRuntime.Instance?.ActiveRoomId == selectedRoom.RoomId;

        SetLabelText(_roomListSummaryLabel, $"房间 {_rooms.Count} → {filteredRooms.Count} · 筛选：{DescribeRoomFilterState()} · 已选：{FormatRoomName(selectedRoom.RoomName, 24)}");
        UpdatePageControls(filteredRooms.Count);

        for (int index = 0; index < pageRooms.Count; index++)
        {
            LobbyRoomSummary room = pageRooms[index];
            bool selected = room.RoomId == _selectedRoomId;
            if (!_cards.TryGetValue(room.RoomId, out RoomCardView? view))
            {
                view = CreateRoomCard(room, selected, LanConnectLobbyRuntime.Instance?.ActiveRoomId == room.RoomId);
                _cards.Add(room.RoomId, view);
                _roomListContainer.AddChild(view.Root);
            }
            else
            {
                view.Update(room, selected);
            }
            if (view.Root.GetIndex() != index)
                _roomListContainer.MoveChild(view.Root, index);
        }
        _stageSelectedRoomId = _selectedRoomId;
        QueueRoomColumnLayout();

        // Keep the final page at the same card height as a full page.
        // Each card already has ExpandFill + ratio 1; spacers match.
        while (_spacers.Count < slots)
        {
            Control spacer = new()
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill,
                SizeFlagsStretchRatio = 1f
            };
            _spacers.Add(spacer);
            _roomListContainer.AddChild(spacer);
        }

        RestorePendingRoomCardFocus(pageRooms);

        // Dynamic selection status goes to the action availability label (sidebar), not the bottom hint
        if (selectedIsHostRoom)
        {
            SetLabelText(_actionAvailabilityLabel, UiText("当前选中的是你自己托管的房间，无法重复加入。"));
            _actionAvailabilityLabel?.AddThemeColorOverride("font_color", SuccessColor);
        }
        else if (!CanJoinRoom(selectedRoom, out string? joinDisabledReason))
        {
            SetLabelText(_actionAvailabilityLabel, UiText(joinDisabledReason ?? "该房间当前不可加入。"));
            _actionAvailabilityLabel?.AddThemeColorOverride("font_color", DangerColor);
        }
        else if (selectedRoom.SavedRun != null)
        {
            int availableSlots = GetAvailableSavedRunSlots(selectedRoom).Count;
            SetLabelText(
                _actionAvailabilityLabel,
                UiText(availableSlots <= 0
                    ? "该续局房间当前没有可接管角色。"
                    : $"续局房间，可接管 {availableSlots} 个角色槽位。"));
            _actionAvailabilityLabel?.AddThemeColorOverride("font_color", availableSlots <= 0 ? DangerColor : AccentColor);
        }
        else if (selectedRoom.RequiresPassword)
        {
            SetLabelText(_actionAvailabilityLabel, UiText("当前选中房间需要密码。"));
            _actionAvailabilityLabel?.AddThemeColorOverride("font_color", AccentColor);
        }
        else
        {
            SetLabelText(_actionAvailabilityLabel, UiText("当前选中房间为公开房间，可直接加入。"));
            _actionAvailabilityLabel?.AddThemeColorOverride("font_color", SuccessColor);
        }
    }

    private void ConfigureRoomListScroll(ScrollContainer scroll)
    {
        scroll.FollowFocus = false;
        scroll.MouseFilter = MouseFilterEnum.Stop;
        VScrollBar scrollbar = scroll.GetVScrollBar();
        scrollbar.CustomMinimumSize = new Vector2(20f, 0f);
        scrollbar.AddThemeStyleboxOverride("scroll", CreatePixelStyle(SurfaceMutedColor, BorderColor, borderWidth: 1, padding: 4, shadowSize: 0));
        scrollbar.AddThemeStyleboxOverride("grabber", CreatePixelStyle(AccentColor, BorderColor, borderWidth: 0, padding: 8, shadowSize: 0));
        scrollbar.AddThemeStyleboxOverride("grabber_highlight", CreatePanelStyle(new Color(AccentBrightColor, 0.94f), new Color(AccentBrightColor, 0.34f), radius: 999, borderWidth: 0, padding: 8));
        scrollbar.AddThemeStyleboxOverride("grabber_pressed", CreatePanelStyle(AccentBrightColor, new Color(AccentBrightColor, 0.38f), radius: 999, borderWidth: 0, padding: 8));
    }

    private bool HandleRoomListPointerInput(InputEvent inputEvent, LobbyRoomSummary? room)
    {
        if (inputEvent is InputEventMouseButton mouseButton &&
            mouseButton.Pressed &&
            (mouseButton.ButtonIndex == MouseButton.WheelUp || mouseButton.ButtonIndex == MouseButton.WheelDown))
        {
            AdjustRoomScroll(mouseButton.ButtonIndex == MouseButton.WheelUp ? -RoomListWheelStep : RoomListWheelStep);
            return true;
        }

        if (inputEvent is InputEventScreenTouch touch)
        {
            if (touch.Pressed)
            {
                _roomListTouchActive = true;
                _roomListTouchDragging = false;
                _roomListTouchStartPosition = touch.Position;
                _roomListTouchStartScroll = _roomListScroll?.ScrollVertical ?? 0;
                _roomListTouchTapRoomId = room?.RoomId;
                return true;
            }

            bool shouldSelectTappedRoom = _roomListTouchActive &&
                                          !_roomListTouchDragging &&
                                          room != null &&
                                          !string.IsNullOrWhiteSpace(_roomListTouchTapRoomId) &&
                                          string.Equals(_roomListTouchTapRoomId, room.RoomId, StringComparison.Ordinal);
            ResetRoomListTouchTracking();
            if (shouldSelectTappedRoom)
            {
                SelectRoom(room!);
            }

            return true;
        }

        if (inputEvent is InputEventScreenDrag screenDrag && _roomListTouchActive)
        {
            float dragDistance = screenDrag.Position.DistanceTo(_roomListTouchStartPosition);
            if (!_roomListTouchDragging && dragDistance >= RoomListTouchDragThreshold)
            {
                _roomListTouchDragging = true;
            }

            if (_roomListTouchDragging)
            {
                SetRoomScroll(_roomListTouchStartScroll - (screenDrag.Position.Y - _roomListTouchStartPosition.Y));
            }

            return true;
        }

        return false;
    }

    private void AdjustRoomScroll(float delta)
    {
        if (_roomListScroll == null)
        {
            return;
        }

        SetRoomScroll(_roomListScroll.ScrollVertical + delta);
    }

    private void SetRoomScroll(float value)
    {
        if (_roomListScroll == null)
        {
            return;
        }

        VScrollBar scrollbar = _roomListScroll.GetVScrollBar();
        float maxScroll = Mathf.Max((float)scrollbar.MaxValue - (float)scrollbar.Page, 0f);
        _roomListScroll.ScrollVertical = Mathf.RoundToInt(Mathf.Clamp(value, 0f, maxScroll));
    }

    private void ResetRoomListScroll()
    {
        if (_roomListScroll == null)
        {
            return;
        }

        _roomListScroll.ScrollVertical = 0;
    }

    private void ResetRoomListTouchTracking()
    {
        _roomListTouchActive = false;
        _roomListTouchDragging = false;
        _roomListTouchTapRoomId = null;
        _roomListTouchStartPosition = Vector2.Zero;
        _roomListTouchStartScroll = 0f;
    }

    private Control CreateEmptyRoomCard(string titleText, string descriptionText)
    {
        PanelContainer card = CreateSurfacePanel(SurfaceMutedColor, BorderColor, borderWidth: 2, padding: 22);
        card.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        card.CustomMinimumSize = new Vector2(0f, 120f);

        VBoxContainer body = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        body.AddThemeConstantOverride("separation", 12);
        card.AddChild(body);

        Label title = CreateTitleLabel(titleText, 28);
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        body.AddChild(title);

        Label description = CreateBodyLabel(descriptionText);
        description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        description.AddThemeColorOverride("font_color", TextMutedColor);
        body.AddChild(description);
        ApplyPassiveMouseFilterRecursive(card);
        card.MouseFilter = MouseFilterEnum.Ignore;
        return card;
    }

    private (string Text, Color Border, Color Background) GetRoomPrimaryPill(LobbyRoomSummary room, bool isHostRoom)
    {
        if (isHostRoom)
        {
            return ("你的房间", SuccessColor, new Color(SuccessColor, 0.15f));
        }

        if (string.Equals(room.Status, "starting", StringComparison.OrdinalIgnoreCase))
        {
            return ("已开局", DangerColor, new Color(DangerColor, 0.12f));
        }

        if (string.Equals(room.Status, "full", StringComparison.OrdinalIgnoreCase))
        {
            return ("已满", DangerColor, new Color(DangerColor, 0.12f));
        }

        if (room.SavedRun != null)
        {
            int availableSlots = GetAvailableSavedRunSlots(room).Count;
            return availableSlots > 0
                ? ($"{availableSlots} 可接管", WarningColor, new Color(WarningColor, 0.15f))
                : ("续局已满", DangerColor, new Color(DangerColor, 0.12f));
        }

        if (room.RequiresPassword)
        {
            return ("已上锁", WarningColor, new Color(WarningColor, 0.15f));
        }

        return ("可加入", SuccessColor, new Color(SuccessColor, 0.15f));
    }

    private static Color GetRoomLockColor(LobbyRoomSummary room)
    {
        return room.RequiresPassword ? DangerColor : SuccessColor;
    }

    private static (string Text, Color Border, Color Background) GetRoomGameModePill(string? gameMode)
    {
        return gameMode?.Trim().ToLowerInvariant() switch
        {
            "daily" => (LanConnectGameModeCompatibility.GetRoomModePillText(gameMode), BorderColor, SurfaceMutedColor),
            "custom" or "blitz" or "dread" => (LanConnectGameModeCompatibility.GetRoomModePillText(gameMode), BorderColor, AccentMutedColor),
            _ => (LanConnectGameModeCompatibility.GetRoomModePillText(gameMode), BorderColor, SecondaryColor)
        };
    }

    private string? BuildRoomDetailLine(LobbyRoomSummary room, bool isHostRoom)
    {
        if (isHostRoom)
        {
            return "当前托管中的房间。";
        }

        if (string.Equals(room.Status, "starting", StringComparison.OrdinalIgnoreCase))
        {
            return "房间已经开始游戏，当前不可加入。";
        }

        if (string.Equals(room.Status, "full", StringComparison.OrdinalIgnoreCase))
        {
            return "房间已经满员，请等待空位。";
        }

        if (room.SavedRun != null)
        {
            int availableSlots = GetAvailableSavedRunSlots(room).Count;
            return availableSlots > 0
                ? $"续局房间，可接管 {availableSlots} 个角色槽位。"
                : "续局房间当前没有可接管角色。";
        }

        if (room.RequiresPassword)
        {
            return "输入密码后即可加入。";
        }

        if (string.Equals(room.RelayState, "planned", StringComparison.OrdinalIgnoreCase))
        {
            return "relay 等待房主注册。";
        }

        return null;
    }

    private static Label CreateMetaLabel(string text)
    {
        Label label = CreateBodyLabel(text);
        label.AddThemeColorOverride("font_color", TextMutedColor);
        label.AddThemeFontSizeOverride("font_size", 14);
        return label;
    }

    private static Label CreateMetaSeparator()
    {
        Label label = CreateBodyLabel("·");
        label.AddThemeColorOverride("font_color", new Color(TextMutedColor, 0.72f));
        label.AddThemeFontSizeOverride("font_size", 15);
        return label;
    }

    private sealed record RoomMetaColumns(HBoxContainer Row, Label Host, Label Game, Label Mod,
        Label Protocol, Label Count, Label Resume);

    private bool _columnLayoutQueued;

    private void QueueRoomColumnLayout()
    {
        if (_columnLayoutQueued) return;
        _columnLayoutQueued = true;
        Callable.From(AlignRoomColumns).CallDeferred();
    }

    private void AlignRoomColumns()
    {
        _columnLayoutQueued = false;
        if (!IsInsideTree() || _cards.Count == 0) return;
        var rows = _cards.Values.Select(card => card.Columns).ToArray();
        float width = rows[0].Row.Size.X;
        if (width <= 0) return; // Resized schedules another pass after initial layout.

        static float Measure(Label label) => label.Text.Length == 0 ? 0 :
            MathF.Ceiling(label.GetThemeFont("font").GetStringSize(label.Text,
                HorizontalAlignment.Left, -1, label.GetThemeFontSize("font_size")).X) + 2;
        float game = rows.Max(r => Measure(r.Game));
        float mod = rows.Max(r => Measure(r.Mod));
        float host = rows.Max(r => Measure(r.Host));
        float protocol = rows.Max(r => Measure(r.Protocol));
        float count = rows.Max(r => Measure(r.Count));
        float resume = rows.Max(r => Measure(r.Resume));
        float gap = rows[0].Row.GetThemeConstant("separation");
        // Reserve the icon and its actual inner gap, even on rows without a saved run.
        var group = (HBoxContainer)rows[0].Count.GetParent();
        float players = group.GetChild<Control>(0).GetCombinedMinimumSize().X
            + group.GetThemeConstant("separation") + count;
        float available = Math.Max(1, width - players - resume - gap * (resume > 0 ? 5 : 4));
        // Long preview versions share a budget on narrow screens. The other columns
        // absorb surplus width, or yield space in proportion to their measured text.
        float versionScale = Math.Min(1, available * 0.65f / (game + mod));
        game *= versionScale;
        mod *= versionScale;
        float remaining = available - game - mod;
        float hostWidth = remaining >= host + protocol
            ? host + (remaining - host - protocol) / 3
            : remaining * Math.Clamp(host / (host + protocol), 0.3f, 0.65f);
        foreach (var r in rows)
        {
            r.Count.CustomMinimumSize = new Vector2(count, 0);
            r.Resume.Visible = resume > 0;
            r.Resume.CustomMinimumSize = new Vector2(resume, 0);
            r.Host.SizeFlagsStretchRatio = hostWidth;
            r.Game.SizeFlagsStretchRatio = game;
            r.Mod.SizeFlagsStretchRatio = mod;
            r.Protocol.SizeFlagsStretchRatio = remaining - hostWidth;
        }
    }

    private RoomMetaColumns BuildRoomMetaRow(LobbyRoomSummary room)
    {
        HBoxContainer row = new() { Name = "RoomMeta", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 10);
        row.Resized += QueueRoomColumnLayout;
        Label Column(string name, string text)
        {
            Label label = CreateMetaLabel(text);
            label.Name = name;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(label);
            return label;
        }
        Label host = Column("Host", $"HOST: {room.HostPlayerName}");
        Label game = Column("Game", $"GAME: {room.Version}");
        Label mod = Column("Mod", $"MOD: {room.ModVersion}");
        Label protocol = Column("Protocol", $"协议: {BuildRoomProtocolSummary(room)}");

        HBoxContainer playerGroup = new()
        {
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        playerGroup.AddThemeConstantOverride("separation", 4);

        GlyphIcon peopleIcon = new()
        {
            Kind = GlyphIconKind.Users,
            GlyphColor = TextMutedColor,
            CustomMinimumSize = new Vector2(16f, 16f)
        };
        playerGroup.AddChild(peopleIcon);
        Label playerCount = CreateMetaLabel($"{room.CurrentPlayers}/{room.MaxPlayers}");
        playerCount.HorizontalAlignment = HorizontalAlignment.Right;
        playerGroup.Name = "Players";
        playerGroup.AddChild(playerCount);
        Label resume = CreateMetaLabel(string.Empty);
        resume.Name = "Resume";
        resume.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(resume);
        row.AddChild(playerGroup);
        if (room.SavedRun != null)
        {
            int slots = GetAvailableSavedRunSlots(room).Count;
            resume.Text = slots > 0 ? $"续局 · 可接管 {slots}" : "续局 · 暂无空位";
            resume.AddThemeColorOverride("font_color", slots > 0 ? WarningColor : TextMutedColor);
        }
        return new RoomMetaColumns(row, host, game, mod, protocol, playerCount, resume);
    }

    private static string BuildRoomProtocolSummary(LobbyRoomSummary room)
    {
        string profile = string.IsNullOrWhiteSpace(room.ProtocolProfileV2)
            ? room.ProtocolProfile
            : room.ProtocolProfileV2;
        string profileLabel = profile switch
        {
            LanConnectProtocolProfileExtensions.CompatCanonical or LanConnectProtocolProfiles.Extended8p =>
                "兼容旧版 Mod",
            LanConnectProtocolProfileExtensions.TailCanonical => "新协议",
            _ => string.IsNullOrWhiteSpace(profile) ? "兼容旧版 Mod" : profile
        };

        string? carrier = room.ProtocolSelection?.Carrier;
        string carrierLabel = string.IsNullOrWhiteSpace(carrier)
            || string.Equals(carrier, "none", StringComparison.Ordinal)
                ? "旧版协议"
                : carrier switch
                {
                    "native_bus_v1" => "官方通道",
                    "standalone_tail_v1" or "ritsulib_sidecar_v1" => "旧载体（需房主升级）",
                    _ => carrier
                };
        return IsCompatRoomProfile(profile)
            ? $"{profileLabel} / {carrierLabel} / 不支持 RitsuLib"
            : $"{profileLabel} / {carrierLabel}";
    }

    private static string GetRoomProtocolPill(LobbyRoomSummary room)
    {
        string profile = string.IsNullOrWhiteSpace(room.ProtocolProfileV2)
            ? room.ProtocolProfile
            : room.ProtocolProfileV2;
        return profile switch
        {
            LanConnectProtocolProfileExtensions.TailCanonical => "新协议",
            _ => "兼容"
        };
    }

    private static bool IsCompatRoomProfile(string? profile) => profile switch
    {
        LanConnectProtocolProfileExtensions.TailCanonical => false,
        LanConnectProtocolProfileExtensions.CompatCanonical or LanConnectProtocolProfiles.Extended8p => true,
        _ => string.IsNullOrWhiteSpace(profile)
    };

    private static string? GetRoomRitsuPresencePill(LobbyRoomSummary room)
    {
        string profile = string.IsNullOrWhiteSpace(room.ProtocolProfileV2)
            ? room.ProtocolProfile
            : room.ProtocolProfileV2;
        return IsCompatRoomProfile(profile) ? "不支持 RitsuLib" : null;
    }

    private RoomCardView CreateRoomCard(LobbyRoomSummary room, bool isSelected, bool isHostRoom)
    {
        string? detailText = BuildRoomDetailLine(room, isHostRoom);
        PanelContainer card = Shape.Glass
            ? new PixelBorderPanel { Padding = 10, ShadowPixelOffset = 0, GlassHoverable = true }
            : new PanelContainer();
        card.ClipContents = false;
        card.TooltipText = string.Join("\n", new[] { room.RoomName, room.HostPlayerName, BuildRoomProtocolSummary(room), detailText }
            .Where(line => !string.IsNullOrWhiteSpace(line)));
        StyleBoxFlat? normalStyle = null;
        if (card is not PixelBorderPanel)
        {
            Color hoverBg = LobbyTheme.IsDark ? new Color(HoverBgColor, 0.5f) : CardSelectedColor;
            StyleBoxFlat hover = CreatePixelStyle(hoverBg, BorderStrongColor, borderWidth: 2, padding: 10, shadowSize: 3);
            card.MouseEntered += () => { if (!isSelected) card.AddThemeStyleboxOverride("panel", hover); };
            card.MouseExited += () => card.AddThemeStyleboxOverride("panel", normalStyle!);
        }
        card.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        card.SizeFlagsVertical = SizeFlags.ExpandFill;
        card.SizeFlagsStretchRatio = 1f;
        card.MouseFilter = MouseFilterEnum.Stop;
        card.MouseDefaultCursorShape = CursorShape.PointingHand;
        card.FocusMode = FocusModeEnum.All;
        card.Name = $"RoomCard_{SanitizeNodeName(room.RoomId)}";
        card.SetMeta("room_id", room.RoomId);

        Label accessibilityLabel = new()
        {
            TopLevel = true,
            CustomMinimumSize = Vector2.Zero,
            MouseFilter = MouseFilterEnum.Ignore,
            Modulate = new Color(1f, 1f, 1f, 0f)
        };
        card.AddChild(accessibilityLabel);

        VBoxContainer body = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        body.AddThemeConstantOverride("separation", 4);
        card.AddChild(body);

        HBoxContainer topRow = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        topRow.AddThemeConstantOverride("separation", 10);
        body.AddChild(topRow);

        // Left group: name + tags flow together (expand to absorb extra space)
        HBoxContainer leftGroup = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        leftGroup.AddThemeConstantOverride("separation", 8);
        topRow.AddChild(leftGroup);

        Label title = CreateTitleLabel(room.RoomName, 20);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        title.AutowrapMode = TextServer.AutowrapMode.Off;
        leftGroup.AddChild(title);

        Control badge = CreateTagPill("SELECT", SelectBadgeBgColor, SelectBadgeBgColor, true);
        leftGroup.AddChild(badge);

        void ApplySelection(bool selected)
        {
            isSelected = selected;
            badge.Visible = selected;
            string? joinDisabledReason = null;
            bool canJoin = !isHostRoom && CanJoinRoom(room, out joinDisabledReason);
            accessibilityLabel.Text = LanConnectAccessibilityAnnouncements.BuildRoomCardAnnouncement(
                room.RoomName,
                room.HostPlayerName,
                room.CurrentPlayers,
                room.MaxPlayers,
                room.RequiresPassword,
                canJoin,
                joinDisabledReason,
                isSelected,
                GetRoomGameModePill(room.GameMode).Text);
            Color background = selected ? CardSelectedColor : CardColor;
            Color border = isHostRoom ? SuccessColor : selected ? BorderStrongColor : BorderColor;
            if (card is PixelBorderPanel glass)
            {
                glass.BgColor = background;
                glass.PixelBorderColor = selected ? new Color(AccentBrightColor, 0.95f) : border;
                glass.PixelBorderWidth = selected ? 3 : 2;
                glass.GlassGlowSize = selected ? 14 : 6;
                glass.GlassGlow = selected ? new Color(AccentColor, 0.55f) : null;
                glass.GlassHighlight = selected ? 0.10f : 0.05f;
                glass.GlassInnerGlowSize = selected ? 18 : 10;
                glass.GlassTintBottom = selected ? new Color(AccentSecondaryColor, 0.34f) : null;
                glass.RefreshGlass();
            }
            else
            {
                normalStyle = CreatePixelStyle(background, border, borderWidth: selected ? 3 : 2,
                    padding: 10, shadowSize: selected ? 4 : 2);
                card.AddThemeStyleboxOverride("panel", normalStyle);
            }
        }
        ApplySelection(isSelected);

        if (room.RequiresPassword)
        {
            leftGroup.AddChild(CreateTagPillWithIcon("需要密码", new Color(WarningColor, 0.45f), new Color(WarningColor, 0.12f)));
        }

        (string modeText, Color modeBorder, Color modeBackground) = GetRoomGameModePill(room.GameMode);
        leftGroup.AddChild(CreateTagPill(modeText, modeBorder, modeBackground, false));
        string protocolPill = GetRoomProtocolPill(room);
        leftGroup.AddChild(LobbyTheme.SemanticTags
            ? CreateSemanticTagPill(
                protocolPill,
                string.Equals(protocolPill, "新协议", StringComparison.Ordinal) ? AccentColor : SuccessColor)
            : CreateTagPill(protocolPill, BorderColor, SecondaryColor, false));
        string? ritsuPresencePill = GetRoomRitsuPresencePill(room);
        if (!string.IsNullOrEmpty(ritsuPresencePill))
        {
            leftGroup.AddChild(LobbyTheme.SemanticTags
                ? CreateSemanticTagPill(ritsuPresencePill, DangerColor)
                : CreateTagPill(ritsuPresencePill, BorderColor, SecondaryColor, false));
        }

        if (isHostRoom || room.Status is "full" or "starting")
        {
            var status = GetRoomPrimaryPill(room, isHostRoom);
            topRow.AddChild(CreateSemanticTagPill(status.Text, status.Border));
        }
        else if (room.RelayState == "planned")
        {
            topRow.AddChild(CreateSemanticTagPill("等待中继", WarningColor));
        }

        var columns = BuildRoomMetaRow(room);
        body.AddChild(columns.Row);

        ApplyPassiveMouseFilterRecursive(card);
        card.MouseFilter = MouseFilterEnum.Stop;
        card.Connect(Control.SignalName.GuiInput, Callable.From<InputEvent>(inputEvent => OnRoomCardGuiInput(room, inputEvent)));
        card.Connect(Control.SignalName.FocusEntered, Callable.From(() => OnRoomCardFocused(room, card)));
        return new RoomCardView(room, isHostRoom, LobbyTheme, card, columns, (next, selected) =>
        {
            bool countsChanged = room.CurrentPlayers != next.CurrentPlayers || room.MaxPlayers != next.MaxPlayers;
            // Input callbacks must use the latest join data even when the card looks identical.
            room = next;
            if (countsChanged) columns.Count.Text = $"{room.CurrentPlayers}/{room.MaxPlayers}";
            if (countsChanged || selected != isSelected) ApplySelection(selected);
        });
    }

    private void OnRoomCardFocused(LobbyRoomSummary room, Control card)
    {
        if (!string.Equals(_selectedRoomId, room.RoomId, StringComparison.Ordinal))
        {
            _selectedRoomId = room.RoomId;
            RefreshSelectedRoomDetails();
            UpdateActionButtons();
            GD.Print($"sts2_lan_connect overlay: room card focused -> roomId={room.RoomId}");
        }

        LanConnectAccessibilityBridge.TryAnnounce(card);
    }

    private string? GetFocusedRoomCardId()
    {
        Control? focusOwner = GetViewport()?.GuiGetFocusOwner();
        if (focusOwner == null || !GodotObject.IsInstanceValid(focusOwner))
        {
            return null;
        }

        Node? current = focusOwner;
        while (current != null)
        {
            if (current.HasMeta("room_id"))
            {
                string roomId = current.GetMeta("room_id").AsString();
                return string.IsNullOrWhiteSpace(roomId) ? null : roomId;
            }

            current = current.GetParent();
        }

        return null;
    }

    private void RestorePendingRoomCardFocus(IReadOnlyList<LobbyRoomSummary> pageRooms)
    {
        string? restoreRoomId = _pendingRoomCardFocusRestoreId;
        _pendingRoomCardFocusRestoreId = null;
        if (string.IsNullOrWhiteSpace(restoreRoomId))
        {
            return;
        }

        LobbyRoomSummary? targetRoom = pageRooms.FirstOrDefault(room => string.Equals(room.RoomId, restoreRoomId, StringComparison.Ordinal));
        if (targetRoom == null)
        {
            return;
        }

        Callable.From(() => FocusRoomCardById(targetRoom.RoomId)).CallDeferred();
    }

    private void FocusRoomCardById(string roomId)
    {
        if (_roomListContainer == null)
        {
            return;
        }

        foreach (Node child in _roomListContainer.GetChildren())
        {
            if (child is Control control && control.HasMeta("room_id")
                && string.Equals(control.GetMeta("room_id").AsString(), roomId, StringComparison.Ordinal)
                && GodotObject.IsInstanceValid(control))
            {
                control.GrabFocus();
                return;
            }
        }
    }

    private static string SanitizeNodeName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "unknown";
        }

        char[] chars = value.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '_' && chars[i] != '-')
            {
                chars[i] = '_';
            }
        }

        return new string(chars);
    }

    private Control CreateTagPill(string text, Color border, Color background, bool isPrimary, Color? textColor = null)
    {
        PanelContainer pill = CreateSurfacePanel(background, border, borderWidth: 2, padding: 5);

        Label label = CreateBodyLabel(text);
        label.AddThemeColorOverride("font_color", textColor ?? (isPrimary ? SelectBadgeFgColor : TextStrongColor));
        label.AddThemeFontSizeOverride("font_size", 13);
        pill.AddChild(label);
        return pill;
    }

    /// <summary>Tag pill with a lock icon (for LOCKED badge).</summary>
    private Control CreateTagPillWithIcon(string text, Color border, Color background)
    {
        PanelContainer pill = CreateSurfacePanel(background, border, borderWidth: 2, padding: 5);

        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 4);
        pill.AddChild(row);

        row.AddChild(new GlyphIcon
        {
            Kind = GlyphIconKind.Lock,
            GlyphColor = WarningColor,
            CustomMinimumSize = new Vector2(12f, 12f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        });

        Label label = CreateBodyLabel(text);
        label.AddThemeColorOverride("font_color", WarningColor);
        label.AddThemeFontSizeOverride("font_size", 13);
        row.AddChild(label);
        return pill;
    }

    /// <summary>Legacy 3-arg overload for compatibility.</summary>
    private Control CreateTagPill(string text, Color border, Color background)
    {
        return CreateTagPill(text, border, background, false);
    }

    /// <summary>
    /// Colour-coded pill used when the theme opts into <see cref="LanConnectLobbyTheme.SemanticTags"/>
    /// (SaaS 简洁): tinted fill, matching outline and matching label.
    /// </summary>
    private Control CreateSemanticTagPill(string text, Color tone)
    {
        return CreateTagPill(text, new Color(tone, 0.45f), new Color(tone, 0.12f), false, tone);
    }

    private void OnRoomCardGuiInput(LobbyRoomSummary room, InputEvent inputEvent)
    {
        if (inputEvent.IsActionPressed("ui_accept"))
        {
            SelectRoom(room);
            GD.Print($"sts2_lan_connect overlay: room card ui_accept -> roomId={room.RoomId}");
            OnJoinRoomPressed(room);
            AcceptEvent();
            return;
        }

        if (HandleRoomListPointerInput(inputEvent, room))
        {
            return;
        }

        if (inputEvent is not InputEventMouseButton mouseButton || !mouseButton.Pressed || mouseButton.ButtonIndex != MouseButton.Left)
        {
            return;
        }

        SelectRoom(room);
        if (mouseButton.DoubleClick)
        {
            GD.Print($"sts2_lan_connect overlay: room card double clicked -> roomId={room.RoomId}");
            OnJoinRoomPressed(room);
        }
    }

    private void OnRoomListGuiInput(InputEvent inputEvent)
    {
        HandleRoomListPointerInput(inputEvent, null);
    }

    private void SelectRoom(LobbyRoomSummary room)
    {
        if (string.IsNullOrWhiteSpace(room.RoomId))
        {
            return;
        }

        // A click grabs focus before gui_input arrives, so OnRoomCardFocused may already have
        // moved _selectedRoomId. Only skip the rebuild when the stage really shows this card.
        if (_selectedRoomId == room.RoomId && _stageSelectedRoomId == room.RoomId)
        {
            return;
        }

        _selectedRoomId = room.RoomId;
        GD.Print($"sts2_lan_connect overlay: selected room roomId={room.RoomId}, roomName='{room.RoomName}'");
        RebuildRoomStage();
        UpdateActionButtons();
    }

    private async Task CreateRoomAsync()
    {
        if (_roomNameInput == null || _createDialogErrorLabel == null || _loadingOverlay == null || _stack == null)
        {
            return;
        }

        if (_actionInFlight)
        {
            return;
        }

        PersistSettings();
        string roomName = _roomNameInput.Text.Trim();
        if (_roomNameInput.Text != roomName)
        {
            SetTrackedLineEditText(_roomNameInput, roomName);
        }
        GameMode gameMode = GetSelectedCreateGameMode();
        if (!IsCreateGameModeAvailable(gameMode, GetCreateGameModeAvailability()))
        {
            string message = GetLockedCreateGameModeMessage(gameMode);
            ResetCreateGameModeSelection();
            ShowLockedCreateGameModePopup(message);
            ShowCreateDialogError(message);
            return;
        }

        string? password = string.IsNullOrWhiteSpace(_roomPasswordInput?.Text) ? null : LanConnectConfig.SanitizeRoomPassword(_roomPasswordInput.Text);
        if (_roomPasswordInput != null && (_roomPasswordInput.Text?.Trim() ?? string.Empty) != (password ?? string.Empty))
        {
            SetTrackedLineEditText(_roomPasswordInput, password ?? string.Empty);
        }
        string gameModeLabel = LanConnectMultiplayerSaveRoomBinding.GetLobbyGameModeLabel(gameMode);
        GD.Print(
            $"sts2_lan_connect overlay: create requested roomName='{roomName}', passwordSet={!string.IsNullOrWhiteSpace(password)}, gameMode={LanConnectMultiplayerSaveRoomBinding.GetLobbyGameMode(gameMode)}, hasRunSave={SaveManager.Instance.HasMultiplayerRunSave}, hasActiveRoom={LanConnectLobbyRuntime.Instance?.HasActiveHostedRoom == true}, endpointAvailable={HasAvailableLobbyEndpoint()}, matrix={LanConnectCompatibilityMatrix.DescribeCurrentPolicy()}");
        if (string.IsNullOrWhiteSpace(roomName))
        {
            ShowCreateDialogError("请输入房间名。");
            return;
        }

        if (SaveManager.Instance.HasMultiplayerRunSave)
        {
            GD.Print("sts2_lan_connect overlay: create blocked by multiplayer continue save.");
            ShowCreateDialogError("检测到多人续局存档。请先点击官方载入进入该存档，mod 会自动恢复绑定的大厅房间。");
            return;
        }

        if (LanConnectLobbyRuntime.Instance?.HasActiveHostedRoom == true)
        {
            GD.Print("sts2_lan_connect overlay: create blocked because hosted room is already active.");
            ShowCreateDialogError("你已经有一个大厅房间在托管中，先关闭它再重新建房。");
            return;
        }

        int? selectedMaxPlayers = null;
        if (_maxPlayersSpinBox != null)
        {
            int parsedMaxPlayers = (int)_maxPlayersSpinBox.Value;
            if (parsedMaxPlayers is < LanConnectConstants.ProtocolMinPlayers or > LanConnectConstants.ProtocolMaxPlayers)
            {
                ShowCreateDialogError("房间最大人数必须是 2-8 人。");
                return;
            }
            selectedMaxPlayers = parsedMaxPlayers;
        }

        int maxPlayers = Math.Clamp(
            selectedMaxPlayers ?? LanConnectMultiplayerCompatibility.GetEffectiveMaxPlayers(),
            LanConnectConstants.ProtocolMinPlayers,
            LanConnectConstants.ProtocolMaxPlayers);
        LanConnectProtocolOffer currentOffer = ResolveCurrentCreateProtocolOffer();
        LanConnectCreateProtocolAvailability protocolAvailability = ResolveCreateProtocolAvailability(
            currentOffer,
            ResolveStandaloneTailRuntimeAvailable());
        if (!protocolAvailability.HasAnyAvailable)
        {
            RefreshProtocolProfileOptionAvailability();
            ShowCreateDialogError(protocolAvailability.NeitherAvailableReason
                ?? "当前无法创建房间：两种联机协议均不可用。");
            return;
        }

        int selectedProtocolId = _selectedCreateProtocolId is int chosen &&
            protocolAvailability.IsSelectable(chosen)
            ? chosen
            : protocolAvailability.DefaultProtocolId!.Value;
        LanConnectCreateRoomIntent intent;
        try
        {
            intent = BuildCreateRoomIntent(
                    selectedProtocolId,
                    maxPlayers,
                    currentOffer)
                .Validate();
        }
        catch (LanConnectProtocolException ex)
        {
            string message = LanConnectProtocolUiMessages.Describe(ex.Failure);
            ShowCreateDialogError(message);
            SetStatus(message);
            return;
        }

        _actionInFlight = true;
        UpdateActionButtons();
        ShowCreateDialogError(string.Empty, visible: false);
        SetStatus($"正在审核房间名与用户名，并创建{gameModeLabel}房间 {roomName}...");

        try
        {
            LanConnectHostAttemptResult created = await LanConnectHostFlow.StartLobbyHostAsync(
                roomName,
                password,
                gameMode,
                _loadingOverlay,
                _stack,
                intent);
            if (created.ProtocolFailure != null)
            {
                LanConnectProtocolUiMessages.Present(created.ProtocolFailure);
                SetStatus(LanConnectProtocolUiMessages.Describe(created.ProtocolFailure));
            }
            else if (created.Succeeded)
            {
                CloseCreateDialog();
                HideOverlay();
            }
        }
        catch (LobbyServiceException ex) when (string.Equals(ex.Code, "server_bandwidth_near_capacity", StringComparison.Ordinal))
        {
            CloseCreateDialog();
            ShowCreateRoomGuardDialog(
                "当前服务器接近带宽上限",
                "为保证现有连接稳定，当前服务器暂不允许创建新房间。",
                BuildCreateRoomGuardDetail(
                    ex.Details?.CurrentBandwidthMbps,
                    ex.Details?.ResolvedCapacityMbps ?? ex.Details?.BandwidthCapacityMbps,
                    ex.Details?.BandwidthUtilizationRatio,
                    ex.Details?.CapacitySource),
                allowContinue: false);
            SetStatus("当前服务器接近带宽上限，已阻止新建房间。");
        }
        finally
        {
            _actionInFlight = false;
            UpdateActionButtons();
        }
    }

    private async Task<bool> JoinRoomAsync(
        LobbyRoomSummary room,
        string? password,
        string? desiredSavePlayerNetId = null,
        CancellationToken externalCancellationToken = default)
    {
        if (LanConnectDegradedMode.CreateBlockingFailure() is { } degradedFailure)
        {
            LanConnectProtocolUiMessages.Present(degradedFailure);
            return false;
        }

        if (_actionInFlight || _stack == null || _loadingOverlay == null)
        {
            return false;
        }

        password = string.IsNullOrWhiteSpace(password) ? null : LanConnectConfig.SanitizeRoomPassword(password);

        PersistSettings();
        GD.Print($"sts2_lan_connect overlay: join requested roomId={room.RoomId}, roomName='{room.RoomName}', requiresPassword={room.RequiresPassword}, desiredSavePlayerNetId={(string.IsNullOrWhiteSpace(desiredSavePlayerNetId) ? "<none>" : desiredSavePlayerNetId)}, roomCompatibility={LanConnectCompatibilityMatrix.DescribeRoomCompatibility(room)}, matrix={LanConnectCompatibilityMatrix.DescribeCurrentPolicy()}");
        _actionInFlight = true;
        UpdateActionButtons();
        SetStatus($"正在请求加入 {FormatRoomName(room.RoomName, 24)}...");
        CancellationTokenSource joinCancellationSource =
            CancellationTokenSource.CreateLinkedTokenSource(externalCancellationToken);
        ReplaceJoinCancellationSource(joinCancellationSource);
        ShowProgressDialog(
            "正在加入房间",
            $"正在向大厅申请进入 {FormatRoomName(room.RoomName, 24)}",
            "连接较慢时请稍候，期间不要重复点击按钮。",
            allowCancel: true);

        try
        {
            using LobbyApiClient apiClient = LobbyApiClient.CreateConfigured();
            UpdateProgressDialog(
                "正在审核用户名并检查 MOD 兼容性",
                $"正在审核用户名，并检查 {FormatRoomName(room.RoomName, 24)} 的游戏版本与 gameplay MOD",
                "审核通过后会继续申请加入；旧版大厅服务会自动沿用原加入流程。",
                allowCancel: true);
            LanConnectModPreflightCoordinator coordinator = new(
                new LanConnectModPreflightApiPorts(
                    apiClient,
                    async (decisionRoom, response, token) =>
                    {
                        HideProgressDialog();
                        LanConnectModPreflightDecision decision = await LanConnectModPreflightDecisionPrompt.ShowAsync(
                            this,
                            decisionRoom,
                            response,
                            token,
                            desiredSavePlayerNetId);
                        if (decision == LanConnectModPreflightDecision.ContinueRelaxed)
                        {
                            ShowProgressDialog(
                                "正在加入房间",
                                $"已确认仍然尝试加入 {FormatRoomName(decisionRoom.RoomName, 24)}",
                                "将保留后续握手诊断；游戏版本不匹配仍不会被绕过。",
                                allowCancel: true);
                        }
                        return decision;
                    }));
            ulong effectiveJoinNetId = LanConnectLobbyJoinFlow.ResolveJoinNetId(
                new LobbyJoinRoomResponse { Room = room },
                desiredSavePlayerNetId);
            LanConnectModPreflightJoinResult preflightJoin = await coordinator.JoinAsync(
                LanConnectModPreflightJoinRequest.CreateCurrent(
                    room,
                    password,
                    desiredSavePlayerNetId,
                    effectiveJoinNetId.ToString(CultureInfo.InvariantCulture)),
                joinCancellationSource.Token);
            if (preflightJoin.Outcome != LanConnectModPreflightJoinOutcome.TicketIssued ||
                preflightJoin.JoinResponse == null)
            {
                if (preflightJoin.ProtocolFailure != null)
                {
                    LanConnectProtocolUiMessages.Present(preflightJoin.ProtocolFailure);
                    SetStatus(LanConnectProtocolUiMessages.Describe(preflightJoin.ProtocolFailure));
                    return false;
                }
                switch (preflightJoin.Outcome)
                {
                    case LanConnectModPreflightJoinOutcome.GameVersionMismatch:
                        string mismatchMessage = preflightJoin.Message ?? "游戏版本不匹配，无法加入该房间。";
                        ReportJoinIssue(mismatchMessage);
                        LanConnectPopupUtil.ShowInfo(mismatchMessage);
                        break;
                    case LanConnectModPreflightJoinOutcome.ModSynchronizationRequired:
                        SetStatus($"加入 {FormatRoomName(room.RoomName, 24)} 前需要处理 gameplay MOD 差异。");
                        if (preflightJoin.Preflight != null)
                        {
                            LanConnectPopupUtil.ShowInfo(
                                $"加入 {room.RoomName} 前需要先处理 gameplay MOD 差异。\n\n" +
                                LanConnectModPreflightDecisionPrompt.BuildDifferenceSummary(preflightJoin.Preflight));
                        }
                        break;
                    case LanConnectModPreflightJoinOutcome.RestartScheduled:
                        SetStatus("MOD 调整已完成。退出并重新启动后会恢复本次加入。");
                        break;
                    default:
                        SetStatus($"已取消加入 {FormatRoomName(room.RoomName, 24)}。");
                        break;
                }
                return false;
            }

            LobbyJoinRoomResponse joinResponse = preflightJoin.JoinResponse;

            UpdateProgressDialog(
                "正在建立联机连接",
                $"大厅已响应，正在连接 {FormatRoomName(room.RoomName, 24)}",
                "如果房主在外网环境，首次握手通常会比刷新大厅更慢。",
                allowCancel: true);

            LobbyJoinAttemptResult joinResult = await LanConnectLobbyJoinFlow.JoinAsync(
                _stack,
                _loadingOverlay,
                joinResponse,
                desiredSavePlayerNetId,
                joinCancellationSource.Token,
                message => UpdateProgressDialog("正在建立联机连接", message, allowCancel: true));
            if (joinResult.Joined)
            {
                UpdateProgressDialog("正在进入房间", $"已连接 {FormatRoomName(room.RoomName, 24)}，正在切换到联机界面", allowCancel: false);
                SetStatus($"已加入 {FormatRoomName(room.RoomName, 24)}。");
                HideOverlay();
                return true;
            }

            if (joinResult.Canceled)
            {
                SetStatus($"已取消加入 {FormatRoomName(room.RoomName, 24)}。");
                return false;
            }

            if (joinResult.ProtocolFailure != null)
            {
                LanConnectProtocolUiMessages.Present(joinResult.ProtocolFailure);
                SetStatus(LanConnectProtocolUiMessages.Describe(joinResult.ProtocolFailure));
                return false;
            }

            string failureMessage = string.IsNullOrWhiteSpace(joinResult.FailureMessage)
                ? "请查看错误弹窗或连接日志。"
                : joinResult.FailureMessage;
            SetStatus($"加入 {FormatRoomName(room.RoomName, 24)} 失败：{failureMessage}");
            return false;
        }
        catch (OperationCanceledException) when (joinCancellationSource.IsCancellationRequested)
        {
            SetStatus($"已取消加入 {FormatRoomName(room.RoomName, 24)}。");
            externalCancellationToken.ThrowIfCancellationRequested();
            return false;
        }
        catch (LobbyServiceException ex)
        {
            if (LanConnectModerationUiMessages.IsContentBlocked(ex))
            {
                const string moderationMessage = LanConnectModerationUiMessages.PlayerNameBlocked;
                LanConnectPopupUtil.ShowInfo(moderationMessage);
                SetStatus(moderationMessage);
                return false;
            }
            string message = DescribeJoinFailure(ex);
            if (_resumeSlotDialogContainer != null && _resumeSlotDialogContainer.Visible)
            {
                ShowResumeSlotError(message);
            }
            else if (_joinPasswordDialogContainer != null && _joinPasswordDialogContainer.Visible)
            {
                ShowJoinPasswordError(message);
            }
            else
            {
                SetStatus($"加入房间失败：{message}");
            }

            return false;
        }
        catch (Exception ex)
        {
            SetStatus($"加入房间失败：{DescribeGenericJoinFailure(ex)}");
            return false;
        }
        finally
        {
            ClearJoinCancellationSource(joinCancellationSource);
            HideProgressDialog();
            _actionInFlight = false;
            UpdateActionButtons();
        }
    }

    private async Task BeginJoinRoomAsync(
        LobbyRoomSummary room,
        string? password,
        CancellationToken externalCancellationToken = default,
        LanConnectServerContextLease? serverContextLease = null,
        string? expectedServer = null)
    {
        try
        {
            List<LobbySavedRunSlot> availableSlots = GetAvailableSavedRunSlots(room);
            if (room.SavedRun != null && room.SavedRun.Slots.Count > 0)
            {
                if (availableSlots.Count == 0)
                {
                    ReportJoinIssue("该续局房间当前没有可接管角色。");
                    return;
                }

                if (availableSlots.Count > 1)
                {
                    bool leaseTransferred = OpenResumeSlotDialog(
                        room,
                        password,
                        availableSlots,
                        serverContextLease,
                        expectedServer);
                    if (leaseTransferred)
                    {
                        serverContextLease = null;
                    }
                    return;
                }

                bool joinedSavedRun = await JoinRoomAsync(
                    room,
                    password,
                    availableSlots[0].NetId,
                    externalCancellationToken);
                if (joinedSavedRun)
                {
                    CloseJoinPasswordDialog();
                }

                return;
            }

            bool joined = await JoinRoomAsync(
                room,
                password,
                externalCancellationToken: externalCancellationToken);
            if (joined)
            {
                CloseJoinPasswordDialog();
            }
        }
        finally
        {
            serverContextLease?.Dispose();
        }
    }

    private async Task CloseMyRoomAsync()
    {
        if (_actionInFlight || LanConnectLobbyRuntime.Instance?.HasActiveHostedRoom != true)
        {
            return;
        }

        _actionInFlight = true;
        UpdateActionButtons();
        SetStatus("正在关闭当前托管房间...");

        try
        {
            await LanConnectLobbyRuntime.Instance.CloseActiveHostedRoomAsync();
            await RefreshRoomsAsync();
            SetStatus("当前托管房间已关闭。");
        }
        catch (Exception ex)
        {
            SetStatus($"关闭房间失败：{ex.Message}");
        }
        finally
        {
            _actionInFlight = false;
            UpdateActionButtons();
        }
    }

    private async Task RepairMultiplayerSaveAsync()
    {
        if (_actionInFlight)
        {
            return;
        }

        _actionInFlight = true;
        UpdateActionButtons();
        SetStatus("正在执行多人存档强制修复...");
        ShowProgressDialog(
            "正在修复多人存档",
            "正在备份当前 modded 存档并执行 vanilla -> modded 同步",
            "修复过程中请不要重复点击按钮。");

        try
        {
            LanConnectSaveRepairResult result = await LanConnectMultiplayerSaveRepair.RepairCurrentProfileAsync();
            SetStatus(result.Success ? "多人存档修复完成。" : "多人存档修复完成，但仍需人工检查。");
            LanConnectPopupUtil.ShowInfo(result.Message);
        }
        catch (Exception ex)
        {
            SetStatus($"多人存档修复失败：{ex.Message}");
            LanConnectPopupUtil.ShowInfo($"多人存档修复失败：{ex.Message}");
        }
        finally
        {
            HideProgressDialog();
            _actionInFlight = false;
            UpdateActionButtons();
        }
    }

    private void OnJoinRoomPressed(LobbyRoomSummary room)
    {
        if (!CanJoinRoom(room, out string? reason))
        {
            ReportJoinIssue(reason ?? "该房间当前不可加入。");
            return;
        }

        if (room.RequiresPassword)
        {
            OpenJoinPasswordDialog(room, desiredSavePlayerNetId: null);
            return;
        }

        TaskHelper.RunSafely(BeginJoinRoomAsync(room, null));
    }

    private async Task SubmitJoinPasswordAsync()
    {
        if (_pendingPasswordJoinRoom == null || _joinPasswordInput == null)
        {
            return;
        }

        string password = LanConnectConfig.SanitizeRoomPassword(_joinPasswordInput.Text);
        if (_joinPasswordInput.Text != password)
        {
            SetTrackedLineEditText(_joinPasswordInput, password);
        }
        if (string.IsNullOrWhiteSpace(password))
        {
            ShowJoinPasswordError("请输入密码。");
            return;
        }

        LobbyRoomSummary room = _pendingPasswordJoinRoom;
        string? desiredSavePlayerNetId = _pendingPasswordDesiredSavePlayerNetId;
        if (desiredSavePlayerNetId != null)
        {
            bool joined = await JoinRoomAsync(room, password, desiredSavePlayerNetId);
            if (joined)
            {
                CloseJoinPasswordDialog();
            }
            return;
        }
        await BeginJoinRoomAsync(room, password);
    }

    private void OpenJoinPasswordDialog(
        LobbyRoomSummary room,
        string? desiredSavePlayerNetId)
    {
        _pendingPasswordJoinRoom = room;
        _pendingPasswordDesiredSavePlayerNetId = string.IsNullOrWhiteSpace(desiredSavePlayerNetId)
            ? null
            : desiredSavePlayerNetId;
        SetLabelText(_joinPasswordDialogTitle, $"输入 {FormatRoomName(room.RoomName, 24)} 的房间密码");
        if (_joinPasswordInput != null)
        {
            SetTrackedLineEditText(_joinPasswordInput, string.Empty);
            _joinPasswordInput.GrabFocus();
        }
        ShowJoinPasswordError(string.Empty, visible: false);
        if (_joinPasswordDialogContainer != null)
        {
            _joinPasswordDialogContainer.Visible = true;
        }
    }

    private async Task BeginCreateRoomFlowAsync()
    {
        string? blockReason = GetCreateAvailabilityReasonForDialog();
        if (blockReason != null)
        {
            SetStatus($"当前无法打开建房：{blockReason}");
            LanConnectPopupUtil.ShowInfo($"无法创建房间\n\n{blockReason}");
            return;
        }

        if (_actionInFlight)
        {
            return;
        }

        _actionInFlight = true;
        UpdateActionButtons();
        SetStatus("正在检查当前服务器负载...");
        try
        {
            using LobbyApiClient apiClient = LobbyApiClient.CreateConfigured();
            LobbyHealthResponse health = await apiClient.GetHealthAsync();
            HandleCreateRoomGuardDecision(health);
        }
        catch (LobbyServiceException ex)
        {
            ShowCreateRoomGuardDialog(
                "无法确认服务器负载",
                $"建房前负载检查失败：{ex.Message}",
                "你可以切换到其他公共服务器，或继续打开建房窗口。",
                allowContinue: true);
            SetStatus($"建房前负载检查失败：{ex.Message}");
        }
        catch (Exception ex)
        {
            ShowCreateRoomGuardDialog(
                "无法确认服务器负载",
                $"建房前负载检查失败：{ex.Message}",
                "你可以切换到其他公共服务器，或继续打开建房窗口。",
                allowContinue: true);
            SetStatus($"建房前负载检查失败：{ex.Message}");
        }
        finally
        {
            _actionInFlight = false;
            UpdateActionButtons();
        }
    }

    private void OpenCreateDialogInternal()
    {
        if (_createDialogContainer == null || _roomNameInput == null || _roomPasswordInput == null || _roomTypeOption == null)
        {
            return;
        }

        string? blockReason = GetCreateDisabledReason(
            actionBusy: false,
            SaveManager.Instance.HasMultiplayerRunSave,
            LanConnectLobbyRuntime.Instance?.HasActiveHostedRoom == true,
            HasAvailableLobbyEndpoint());
        if (blockReason != null)
        {
            SetStatus($"当前无法打开建房：{blockReason}");
            return;
        }

        SetTrackedLineEditText(
            _roomNameInput,
            string.IsNullOrWhiteSpace(LanConnectConfig.LastRoomName)
                ? GetSuggestedRoomName()
                : LanConnectConfig.LastRoomName);
        ResetCreateGameModeSelection();
        RefreshCreateGameModeAvailability();
        SelectDefaultCreateProtocol();
        RefreshProtocolProfileOptionAvailability();
        SetTrackedLineEditText(_roomPasswordInput, string.Empty);
        if (_maxPlayersSpinBox != null)
        {
            int effectiveMax = Math.Clamp(
                LanConnectMultiplayerCompatibility.GetEffectiveMaxPlayers(),
                LanConnectConstants.ProtocolMinPlayers,
                LanConnectConstants.ProtocolMaxPlayers);
            _maxPlayersSpinBox.Value = effectiveMax;
            UpdateMaxPlayersHint();
        }
        ShowCreateDialogError(string.Empty, visible: false);
        RememberDialogReturnFocus();
        _createDialogContainer.Visible = true;
        _roomNameInput.GrabFocus();
    }

    private void HandleCreateRoomGuardDecision(LobbyHealthResponse health)
    {
        if (!health.CreateRoomGuardApplies)
        {
            OpenCreateDialogInternal();
            return;
        }

        if (string.Equals(health.CreateRoomGuardStatus, "block", StringComparison.OrdinalIgnoreCase))
        {
            ShowCreateRoomGuardDialog(
                "当前服务器接近带宽上限",
                "为保证现有连接稳定，当前服务器暂不允许创建新房间。",
                BuildCreateRoomGuardDetail(
                    health.CurrentBandwidthMbps,
                    health.ResolvedCapacityMbps ?? health.BandwidthCapacityMbps,
                    health.BandwidthUtilizationRatio,
                    health.CapacitySource),
                allowContinue: false);
            SetStatus("当前服务器接近带宽上限，建议切换服务器。");
            return;
        }

        if (string.Equals(health.CreateRoomGuardStatus, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            ShowCreateRoomGuardDialog(
                "当前服务器负载状态未知",
                "暂时无法确认这台服务器的可用带宽。你可以继续建房，也可以先切换到其他公共服务器。",
                BuildCreateRoomGuardDetail(
                    health.CurrentBandwidthMbps,
                    health.ResolvedCapacityMbps ?? health.BandwidthCapacityMbps,
                    health.BandwidthUtilizationRatio,
                    health.CapacitySource),
                allowContinue: true);
            SetStatus("当前服务器负载状态未知。");
            return;
        }

        OpenCreateDialogInternal();
        SetStatus("当前服务器负载正常，可以继续创建房间。");
    }

    private void JoinSelectedRoom()
    {
        LobbyRoomSummary? selectedRoom = GetSelectedRoom();
        if (selectedRoom == null)
        {
            SetStatus("当前大厅没有可加入的房间。");
            return;
        }

        OnJoinRoomPressed(selectedRoom);
    }

    private GameMode GetSelectedCreateGameMode() => GameModeFromCreateId(_selectedCreateGameModeId);

    private void ResetCreateGameModeSelection()
    {
        _selectedCreateGameModeId = 0;
        int standardIndex = FindCreateGameModeIndex(_selectedCreateGameModeId);
        if (standardIndex >= 0)
        {
            _roomTypeOption?.Select(standardIndex);
        }
    }

    private void RefreshCreateGameModeAvailability()
    {
        if (_roomTypeOption == null)
        {
            return;
        }

        LanConnectLanHostModeAvailability availability = GetCreateGameModeAvailability();
        _roomTypeOption.Clear();
        foreach (LanConnectLanHostModeOption option in LanConnectLanHostModeSelection.GetOptions(availability))
        {
            bool available = LanConnectLanHostModeSelection.IsAvailable(option.Mode, availability);
            _roomTypeOption.AddItem(UiText(available ? option.Label : $"{option.Label}（未解锁）"), option.Id);
        }

        int selectedIndex = FindCreateGameModeIndex(_selectedCreateGameModeId);
        if (selectedIndex < 0)
        {
            ResetCreateGameModeSelection();
        }
        else
        {
            _roomTypeOption.Select(selectedIndex);
        }

        GameMode selectedMode = GetSelectedCreateGameMode();
        if (!IsCreateGameModeAvailable(selectedMode, availability))
        {
            ResetCreateGameModeSelection();
        }
    }

    private void OnCreateGameModeSelected(long selectedIndex)
    {
        if (_roomTypeOption == null || selectedIndex < 0 || selectedIndex >= _roomTypeOption.ItemCount)
        {
            return;
        }

        int selectedId = _roomTypeOption.GetItemId((int)selectedIndex);
        GameMode selectedMode = GameModeFromCreateId(selectedId);
        LanConnectLanHostModeAvailability availability = GetCreateGameModeAvailability();
        if (!IsCreateGameModeAvailable(selectedMode, availability))
        {
            int previousIndex = FindCreateGameModeIndex(_selectedCreateGameModeId);
            if (previousIndex >= 0)
            {
                _roomTypeOption.Select(previousIndex);
            }

            ShowLockedCreateGameModePopup(GetLockedCreateGameModeMessage(selectedMode));
            return;
        }

        _selectedCreateGameModeId = selectedId;
    }

    private LanConnectLanHostModeAvailability GetCreateGameModeAvailability()
    {
        if (_testCreateGameModeAvailability is { } testAvailability)
        {
            return testAvailability;
        }

        if (_stack == null)
        {
            return new LanConnectLanHostModeAvailability(true, true, true);
        }

        try
        {
            NMultiplayerHostSubmenu hostSubmenu = _stack.GetSubmenuType<NMultiplayerHostSubmenu>();
            return HostSubmenuPatches.GetModeAvailability(hostSubmenu);
        }
        catch (Exception exception)
        {
            GD.Print($"sts2_lan_connect overlay: could not read room mode unlock state: {exception.Message}");
            return new LanConnectLanHostModeAvailability(true, true, true);
        }
    }

    private int FindCreateGameModeIndex(int id)
    {
        if (_roomTypeOption == null)
        {
            return -1;
        }

        for (int index = 0; index < _roomTypeOption.ItemCount; index++)
        {
            if (_roomTypeOption.GetItemId(index) == id)
            {
                return index;
            }
        }

        return -1;
    }

    private static GameMode GameModeFromCreateId(int id) => id switch
    {
        1 => GameMode.Daily,
        2 => LanConnectGameModeCompatibility.Custom,
        3 => LanConnectGameModeCompatibility.ResolveAdditionalMode("Blitz"),
        4 => LanConnectGameModeCompatibility.ResolveAdditionalMode("Dread"),
        _ => GameMode.Standard
    };

    private static bool IsCreateGameModeAvailable(
        GameMode gameMode,
        LanConnectLanHostModeAvailability availability) => gameMode switch
    {
        GameMode.Standard => availability.Standard,
        GameMode.Daily => availability.Daily,
        _ when LanConnectGameModeCompatibility.IsCustom(gameMode) => availability.Custom,
        _ when gameMode.ToString() == "Blitz" => availability.SupportsBlitz && availability.Blitz,
        _ when gameMode.ToString() == "Dread" => availability.SupportsDread && availability.Dread,
        _ => false
    };

    private static string GetLockedCreateGameModeMessage(GameMode gameMode) => gameMode switch
    {
        GameMode.Daily => "多人每日挑战尚未解锁，当前不能创建该类型房间。",
        _ when LanConnectGameModeCompatibility.IsCustom(gameMode) => "自定义模式尚未解锁，当前不能创建该类型房间。",
        _ when gameMode.ToString() == "Blitz" => "极速模式尚未解锁，请先在游戏时间线正常解锁该模式。",
        _ when gameMode.ToString() == "Dread" => "恐惧模式尚未解锁，请先在游戏时间线正常解锁该模式。",
        _ => "该模式尚未解锁，当前不能创建房间。"
    };

    private void ShowLockedCreateGameModePopup(string message)
    {
        const string title = "模式尚未解锁";
        if (_testCreateGameModePopup != null)
        {
            _testCreateGameModePopup(title, message);
            return;
        }

        LanConnectPopupUtil.ShowInfo(title, message);
    }

    private void CloseCreateDialog()
    {
        if (_createDialogContainer != null)
        {
            _createDialogContainer.Visible = false;
        }

        RestoreDialogReturnFocus();
    }

    private void CloseCreateGuardDialog()
    {
        if (_createGuardDialogContainer != null)
        {
            _createGuardDialogContainer.Visible = false;
        }

        RestoreDialogReturnFocus();
    }

    private void ContinueCreateAfterGuardDecision()
    {
        CloseCreateGuardDialog();
        OpenCreateDialogInternal();
    }

    private void SwitchServerFromCreateGuardAsync()
    {
        CloseCreateGuardDialog();
        OpenServerPicker();
    }

    private void ShowCreateRoomGuardDialog(string title, string message, string detail, bool allowContinue)
    {
        if (_createGuardDialogContainer == null)
        {
            return;
        }

        SetLabelText(_createGuardDialogTitle, title);
        SetLabelText(_createGuardDialogMessage, message);
        SetLabelText(_createGuardDialogDetail, detail);
        if (_createGuardContinueButton != null)
        {
            _createGuardContinueButton.Visible = allowContinue;
        }

        RememberDialogReturnFocus();
        _createGuardDialogContainer.Visible = true;
        _createGuardDialogContainer.MoveToFront();
        (_createGuardContinueButton?.Visible == true ? _createGuardContinueButton : null)?.GrabFocus();
    }

    private void CloseJoinPasswordDialog()
    {
        if (_joinPasswordDialogContainer != null)
        {
            _joinPasswordDialogContainer.Visible = false;
        }

        _pendingPasswordJoinRoom = null;
        _pendingPasswordDesiredSavePlayerNetId = null;
        RestoreDialogReturnFocus();
    }

    private bool OpenResumeSlotDialog(
        LobbyRoomSummary room,
        string? password,
        IReadOnlyList<LobbySavedRunSlot> availableSlots,
        LanConnectServerContextLease? serverContextLease = null,
        string? expectedServer = null)
    {
        if (_resumeSlotDialogContainer == null || _resumeSlotDialogOptions == null)
        {
            ReportJoinIssue("无法打开续局角色选择窗口。");
            return false;
        }

        _pendingResumeJoinContextLease?.Dispose();
        _pendingResumeJoinRoom = room;
        _pendingResumeJoinPassword = password;
        _pendingResumeJoinContextLease = serverContextLease;
        _pendingResumeJoinServer = expectedServer;
        SetLabelText(_resumeSlotDialogTitle, $"选择 {FormatRoomName(room.RoomName, 24)} 的可接管角色");

        foreach (Node child in _resumeSlotDialogOptions.GetChildren())
        {
            _resumeSlotDialogOptions.RemoveChild(child);
            child.QueueFree();
        }

        foreach (LobbySavedRunSlot slot in availableSlots)
        {
            string selectedNetId = slot.NetId;
            Button option = CreateActionButton(
                FormatSlotLabel(slot),
                string.IsNullOrWhiteSpace(slot.PlayerName)
                    ? $"接管该续局角色并使用已保存的玩家槽位加入。存档角色 ID：{slot.CharacterId}"
                    : $"接管 {slot.PlayerName} 的续局角色（{slot.CharacterId}）并使用已保存的玩家槽位加入。",
                () => TaskHelper.RunSafely(SubmitResumeSlotAsync(selectedNetId)),
                primary: _resumeSlotDialogOptions.GetChildCount() == 0);
            option.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _resumeSlotDialogOptions.AddChild(option);
        }

        ShowResumeSlotError(string.Empty, visible: false);
        if (_dialogReturnFocusTarget == null)
        {
            RememberDialogReturnFocus();
        }

        if (_joinPasswordDialogContainer != null)
        {
            _joinPasswordDialogContainer.Visible = false;
        }

        _pendingPasswordJoinRoom = null;
        _resumeSlotDialogContainer.Visible = true;
        (_resumeSlotDialogOptions.GetChildren().FirstOrDefault() as Control)?.GrabFocus();
        return serverContextLease != null;
    }

    private async Task SubmitResumeSlotAsync(string desiredSavePlayerNetId)
    {
        LobbyRoomSummary? pendingRoom = _pendingResumeJoinRoom;
        if (pendingRoom == null)
        {
            return;
        }

        string? pendingPassword = _pendingResumeJoinPassword;
        LanConnectServerContextLease? activeLease = _pendingResumeJoinContextLease;
        _pendingResumeJoinContextLease = null;
        try
        {
            CancellationToken serverContext = activeLease?.Token ?? CancellationToken.None;
            serverContext.ThrowIfCancellationRequested();
            if (_pendingResumeJoinServer != null &&
                (LanConnectLobbyRuntime.Instance?.IsLobbyServerSwitchInProgress == true ||
                 !string.Equals(
                     _pendingResumeJoinServer,
                     LanConnectLobbyServerAddress.NormalizeAuthority(
                         LanConnectConfig.LobbyServerBaseUrl,
                         nameof(LanConnectConfig.LobbyServerBaseUrl)),
                     StringComparison.OrdinalIgnoreCase)))
            {
                throw new OperationCanceledException(
                    "Lobby server context changed before the saved-run slot was selected.",
                    serverContext);
            }
            serverContext.ThrowIfCancellationRequested();

            bool joined = await JoinRoomAsync(
                pendingRoom,
                pendingPassword,
                desiredSavePlayerNetId,
                serverContext);
            if (joined)
            {
                CloseResumeSlotDialog();
            }
            else if (_pendingResumeJoinRoom != null)
            {
                _pendingResumeJoinContextLease = activeLease;
                activeLease = null;
            }
        }
        catch (OperationCanceledException)
        {
            CloseResumeSlotDialog();
            SetStatus("服务器已切换，已取消旧邀请码的续局角色选择。");
        }
        finally
        {
            activeLease?.Dispose();
        }
    }

    private void CloseResumeSlotDialog()
    {
        if (_resumeSlotDialogContainer != null)
        {
            _resumeSlotDialogContainer.Visible = false;
        }

        _pendingResumeJoinRoom = null;
        _pendingResumeJoinPassword = null;
        _pendingResumeJoinContextLease?.Dispose();
        _pendingResumeJoinContextLease = null;
        _pendingResumeJoinServer = null;
        RestoreDialogReturnFocus();
    }

    private static string FormatSlotLabel(LobbySavedRunSlot slot)
    {
        string characterLabel = string.IsNullOrWhiteSpace(slot.CharacterName)
            ? slot.CharacterId
            : slot.CharacterName;

        return string.IsNullOrWhiteSpace(slot.PlayerName)
            ? characterLabel
            : $"{characterLabel}（{slot.PlayerName}）";
    }

    // The picker dialog is owned by LanConnectServerSelectionStartup — built as
    // a top-level full-screen Control, NOT a child of this overlay. That way
    // the SAME picker shows up for the lobby-button entrypoint
    // (Patches.MultiplayerSubmenu.OnLobbyPressed) and the in-overlay SERVER
    // toolbar button. Data source is the decentralized CF aggregator plus the
    // peer-gossip cache — no more legacy mother registry.
    private void OpenServerPicker()
    {
        if (IsServerSwitchUiBusy)
        {
            return;
        }

        PersistSettings();
        _serverPickerOpen = true;
        UpdateServerPickerBusyState();
        try
        {
            Func<string, Task> onPicked = async addr =>
            {
                CloseServerPickerState();
                // The picker switches through the runtime before invoking this callback.
                if (_serverBaseUrlInput != null)
                {
                    _serverBaseUrlInput.Text = LanConnectConfig.LobbyServerBaseUrlOverride;
                }
                UpdateNetworkSummary();
                bool refreshed = await RefreshRoomsAsync(userInitiated: true);
                if (refreshed)
                {
                    SetStatus($"已切换到大厅服务：{addr}");
                }
            };
            Action onCancelled = CloseServerPickerState;

            if (_testServerPickerLauncher != null)
            {
                _testServerPickerLauncher(onPicked, onCancelled, CloseServerPickerState);
            }
            else
            {
                LanConnectServerSelectionStartup.Show(
                    GetTree(),
                    onPicked,
                    onCancelled,
                    onSettled: CloseServerPickerState);
            }
        }
        catch
        {
            CloseServerPickerState();
            throw;
        }
    }

    private void CloseServerPickerState()
    {
        if (!_serverPickerOpen)
        {
            return;
        }

        if (_displayNameInput != null)
        {
            SetTrackedLineEditText(_displayNameInput, LanConnectConfig.PlayerDisplayName);
        }
        _serverPickerOpen = false;
        UpdateServerPickerBusyState();
    }

    private void SetTrackedLineEditText(LineEdit? input, string value)
    {
        if (input == null)
        {
            return;
        }

        input.Text = value;
        if (_lengthCounterUpdaters.TryGetValue(input, out Action? updateCounter))
        {
            updateCounter();
        }
    }

    private void UpdateServerPickerBusyState()
    {
        UpdateServerOverrideButtons();
        if (!_testMode)
        {
            UpdateActionButtons();
        }
        else
        {
            if (_createButton != null)
            {
                _createButton.Disabled = _serverPickerOpen;
            }
            if (_joinButton != null)
            {
                _joinButton.Disabled = _serverPickerOpen;
            }
        }
    }

    private void PersistSettings()
    {
        if (_displayNameInput != null)
        {
            string playerDisplayName = LanConnectConfig.SanitizePlayerDisplayName(_displayNameInput.Text);
            if (_displayNameInput.Text != playerDisplayName)
            {
                SetTrackedLineEditText(_displayNameInput, playerDisplayName);
            }

            LanConnectConfig.PlayerDisplayName = playerDisplayName;
        }

        if (_createRoomTokenInput != null)
        {
            LanConnectConfig.LobbyCreateRoomToken = _createRoomTokenInput.Text.Trim();
        }

        UpdateNetworkSummary();
    }

    private void SyncSettingsInputsFromConfig()
    {
        if (_displayNameInput != null)
        {
            SetTrackedLineEditText(_displayNameInput, LanConnectConfig.PlayerDisplayName);
        }

        if (_serverBaseUrlInput != null)
        {
            _serverBaseUrlInput.Text = LanConnectConfig.LobbyServerBaseUrlOverride;
        }

        if (_createRoomTokenInput != null)
        {
            _createRoomTokenInput.Text = LanConnectConfig.LobbyCreateRoomToken;
        }

        UpdateNetworkSummary();
        UpdateNetworkFieldMasking();
    }

    private void ToggleSensitiveNetworkVisibility()
    {
        _networkFieldsRevealed = !_networkFieldsRevealed;
        UpdateNetworkFieldMasking();
    }

    private void UpdateNetworkFieldMasking()
    {
        if (_serverBaseUrlInput != null)
        {
            _serverBaseUrlInput.Secret = !_networkFieldsRevealed;
        }

        if (_createRoomTokenInput != null)
        {
            _createRoomTokenInput.Secret = !_networkFieldsRevealed;
        }

        if (_toggleSensitiveNetworkButton != null)
        {
            SetButtonText(_toggleSensitiveNetworkButton, _networkFieldsRevealed ? "隐藏覆盖地址" : "显示覆盖地址");
        }
    }

    private void ClearNetworkOverrides() => TaskHelper.RunSafely(ClearNetworkOverridesAsync());

    private async Task ClearNetworkOverridesAsync()
    {
        if (IsServerSwitchUiBusy)
        {
            return;
        }

        bool clearServerOverride = !string.IsNullOrWhiteSpace(GetPersistedServerOverride());
        if (_serverBaseUrlInput != null)
        {
            _serverBaseUrlInput.Text = string.Empty;
        }

        if (_createRoomTokenInput != null)
        {
            _createRoomTokenInput.Text = string.Empty;
        }

        PersistSettings();
        if (clearServerOverride)
        {
            await ApplyServerOverrideAsync();
        }
    }

    private void ApplyServerOverride() => TaskHelper.RunSafely(ApplyServerOverrideAsync());

    private async Task ApplyServerOverrideAsync()
    {
        if (IsServerSwitchUiBusy || _serverBaseUrlInput == null)
        {
            return;
        }

        PersistSettings();
        string requestedOverride = _serverBaseUrlInput.Text.Trim();
        string targetServer = string.IsNullOrWhiteSpace(requestedOverride)
            ? _testDefaultServer ?? LanConnectLobbyEndpointDefaults.GetDefaultBaseUrl()
            : requestedOverride;
        if (string.IsNullOrWhiteSpace(targetServer))
        {
            _serverBaseUrlInput.Text = LanConnectConfig.LobbyServerBaseUrlOverride;
            UpdateServerOverrideButtons();
            SetStatus("未找到可切换的打包默认大厅，请填写 HTTP 覆盖地址。");
            return;
        }

        _actionInFlight = true;
        UpdateServerOverrideButtons();
        if (!_testMode)
        {
            UpdateActionButtons();
        }
        LanConnectServerContextLease? serverContextLease = null;
        try
        {
            SetStatus("正在切换大厅服务器...");
            CancellationToken serverContextToken;
            if (_testServerSwitch != null)
            {
                serverContextToken = await _testServerSwitch(targetServer);
            }
            else
            {
                LanConnectLobbyRuntime runtime = LanConnectLobbyRuntime.Instance
                    ?? throw new InvalidOperationException("Lobby runtime is unavailable.");
                serverContextLease = await runtime.SwitchLobbyServerWithContextAsync(targetServer);
                serverContextToken = serverContextLease.Token;
            }

            serverContextToken.ThrowIfCancellationRequested();
            if (!_testMode)
            {
                LanConnectPendingModSyncJoinStore.CreateDefault().ClearIfServerChanged(
                    LanConnectConfig.LobbyServerBaseUrl);
            }
            if (_testMode)
            {
                _testAppliedServerOverride = requestedOverride;
                _testAppliedServerOverrideInitialized = true;
            }
            else
            {
                _serverBaseUrlInput.Text = LanConnectConfig.LobbyServerBaseUrlOverride;
            }
            _failedServerOverride = null;
            UpdateNetworkSummary();
            bool refreshed;
            if (_testServerRefresh != null)
            {
                refreshed = await _testServerRefresh(serverContextToken);
                if (!refreshed)
                {
                    SetStatus($"大厅刷新失败，已保留上次成功列表。\n{RefreshFailureSwitchHint}");
                }
            }
            else if (!_testMode)
            {
                refreshed = await RefreshRoomsAsync(
                    userInitiated: true,
                    allowActionInFlight: true,
                    cancellationToken: serverContextToken);
                serverContextToken.ThrowIfCancellationRequested();
            }
            else
            {
                refreshed = true;
            }
            if (refreshed)
            {
                SetStatus($"已切换到大厅服务：{targetServer}");
            }
        }
        catch (OperationCanceledException)
        {
            _failedServerOverride = null;
            if (!_testMode)
            {
                _serverBaseUrlInput.Text = LanConnectConfig.LobbyServerBaseUrlOverride;
            }
            SetStatus("服务器切换已取消。");
        }
        catch (Exception ex)
        {
            _serverBaseUrlInput.Text = requestedOverride;
            _failedServerOverride = requestedOverride;
            SetStatus($"切换大厅服务器失败：{ex.Message}");
        }
        finally
        {
            serverContextLease?.Dispose();
            _actionInFlight = false;
            UpdateServerOverrideButtons();
            if (!_testMode)
            {
                UpdateActionButtons();
            }
        }

    }

    private void ToggleNetworkSettingsVisibility()
    {
        if (_networkSettingsContainer == null || _toggleNetworkSettingsButton == null || _clearNetworkOverridesButton == null)
        {
            return;
        }

        _networkSettingsContainer.Visible = !_networkSettingsContainer.Visible;
        SetButtonText(
            _toggleNetworkSettingsButton,
            _networkSettingsContainer.Visible
                ? "收起开发网络设置"
                : "展开开发网络设置");
        UpdateServerOverrideButtons();
    }

    private void UpdateServerOverrideButtons()
    {
        if (_refreshButton != null)
        {
            _refreshButton.Disabled = IsServerSwitchUiBusy;
            UpdateSyncStatus();
        }

        if (_chooseDirectoryServerButton != null)
        {
            _chooseDirectoryServerButton.Disabled = IsServerSwitchUiBusy;
        }

        if (_themeButton != null)
        {
            // A theme switch replaces this node; block it while a refresh could still touch it.
            _themeButton.Disabled = IsServerSwitchUiBusy;
        }

        if (_clearNetworkOverridesButton != null)
        {
            bool hasOverrideText = !string.IsNullOrWhiteSpace(_serverBaseUrlInput?.Text)
                || !string.IsNullOrWhiteSpace(_createRoomTokenInput?.Text);
            _clearNetworkOverridesButton.Disabled = IsServerSwitchUiBusy
                || !(LanConnectConfig.HasLobbyServerOverrides || hasOverrideText);
        }

        if (_applyServerOverrideButton != null)
        {
            string draft = _serverBaseUrlInput?.Text.Trim() ?? string.Empty;
            bool retryingFailedTarget = string.Equals(draft, _failedServerOverride, StringComparison.Ordinal);
            _applyServerOverrideButton.Disabled = IsServerSwitchUiBusy
                || (!retryingFailedTarget && string.Equals(
                    draft,
                    GetPersistedServerOverride(),
                    StringComparison.Ordinal));
        }
    }

    private void OnServerOverrideTextChanged(string text)
    {
        string draft = text.Trim();
        if (_failedServerOverride != null
            && !string.Equals(draft, _failedServerOverride, StringComparison.Ordinal))
        {
            _failedServerOverride = null;
        }
        UpdateServerOverrideButtons();
    }

    private string GetPersistedServerOverride() =>
        _testMode && _testAppliedServerOverrideInitialized
            ? _testAppliedServerOverride ?? string.Empty
            : LanConnectConfig.LobbyServerBaseUrlOverride;

    private bool IsServerSwitchUiBusy => _refreshInFlight || _actionInFlight || _serverPickerOpen;

    private void ToggleSettingsVisibility()
    {
        if (_settingsSection == null) return;
        _settingsSection.Visible = !_settingsSection.Visible;
        if (_settingsSection.Visible)
        {
            _toggleNetworkSettingsButton?.GrabFocus();
        }
        else
        {
            PersistSettings();
            _settingsButton?.GrabFocus();
        }
    }

    private void SetUnderlyingMenuVisible(bool visible)
    {
        if (_submenu == null)
        {
            return;
        }

        Control? buttonContainer = _submenu.GetNodeOrNull<Control>("ButtonContainer");
        if (buttonContainer != null)
        {
            buttonContainer.Visible = visible;
        }
    }

    private void UpdateActionButtons()
    {
        bool refreshBusy = _refreshInFlight;
        bool actionBusy = _actionInFlight || _serverPickerOpen;
        bool hasRunSave = !_testMode && SaveManager.Instance.HasMultiplayerRunSave;
        bool hasActiveRoom = LanConnectLobbyRuntime.Instance?.HasActiveHostedRoom == true;
        bool hasLobbyEndpoint = HasAvailableLobbyEndpoint();
        LobbyRoomSummary? selectedRoom = GetSelectedRoom();
        bool selectedIsHostRoom = selectedRoom != null && LanConnectLobbyRuntime.Instance?.ActiveRoomId == selectedRoom.RoomId;

        string? createDisabledReason = GetCreateDisabledReason(actionBusy, hasRunSave, hasActiveRoom, hasLobbyEndpoint);
        string? createWarning = hasRunSave
            ? "检测到多人续局存档。请先走官方载入入口，进入后会自动恢复绑定的大厅房间。"
            : null;
        string? joinDisabledReason = GetJoinDisabledReason(actionBusy, selectedRoom, selectedIsHostRoom);

        if (_refreshButton != null)
        {
            _refreshButton.Disabled = refreshBusy || actionBusy;
        }

        if (_createButton != null)
        {
            _createButton.Disabled = actionBusy;
        }

        if (_joinButton != null)
        {
            _joinButton.Disabled = joinDisabledReason != null;
        }

        if (_closeRoomButton != null)
        {
            _closeRoomButton.Visible = hasActiveRoom;
            _closeRoomButton.Disabled = actionBusy || !hasActiveRoom;
        }

        if (_closeButton != null)
        {
            _closeButton.Disabled = false;
        }

        if (_settingsButton != null)
        {
            _settingsButton.Disabled = false;
        }

        if (_repairSaveButton != null)
        {
            _repairSaveButton.Disabled = actionBusy;
        }

        if (_copyDebugReportButton != null)
        {
            _copyDebugReportButton.Disabled = false;
        }

        UpdateRoomFilterButtons();

        if (_pagePreviousButton != null)
        {
            _pagePreviousButton.Disabled = _currentPageIndex <= 0;
        }

        if (_pageNextButton != null)
        {
            _pageNextButton.Disabled = _currentPageIndex >= Math.Max(0, GetTotalPages(GetFilteredRooms().Count) - 1);
        }

        UpdateServerOverrideButtons();

        UpdateAvailabilityIcon(_createStatus, createDisabledReason);
        UpdateAvailabilityIcon(_joinStatus, joinDisabledReason);

        string actionState = $"refresh={refreshBusy};action={actionBusy};hasRunSave={hasRunSave};hasActiveRoom={hasActiveRoom};hasLobbyEndpoint={hasLobbyEndpoint};rooms={_rooms.Count};selected={(selectedRoom == null ? "<none>" : selectedRoom.RoomId)};create={(createDisabledReason ?? "enabled")};join={(joinDisabledReason ?? "enabled")}";
        if (_lastActionDebugState != actionState)
        {
            GD.Print($"sts2_lan_connect overlay: action state -> {actionState}");
            _lastActionDebugState = actionState;
        }
    }

    private void OnRoomSearchChanged(string value)
    {
        _roomSearchQuery = value.Trim();
        ApplyRoomFilterState("search");
    }

    private void ClearRoomSearch()
    {
        if (_roomSearchInput != null)
        {
            _roomSearchInput.Text = string.Empty;
        }

        OnRoomSearchChanged(string.Empty);
    }

    private void ClearRoomFiltersAndSearch()
    {
        _showPublicRooms = true;
        _showLockedRooms = true;
        _joinableOnlyFilter = false;
        _selectedModes.Clear();
        _selectedVersions.Clear();
        ClearRoomSearch();
        UpdateRoomFilterButtons();
    }

    private void ChangePage(int delta)
    {
        int totalPages = GetTotalPages(GetFilteredRooms().Count);
        if (totalPages <= 0)
        {
            return;
        }

        _currentPageIndex = Math.Clamp(_currentPageIndex + delta, 0, totalPages - 1);
        ResetRoomListTouchTracking();
        ResetRoomListScroll();
        RebuildRoomStage();
        UpdateActionButtons();
    }

    private void UpdatePageControls(int filteredCount)
    {
        int totalPages = GetTotalPages(filteredCount);
        if (_roomPagerRow != null)
        {
            _roomPagerRow.Visible = totalPages > 1;
        }

        SetLabelText(
            _pageSummaryLabel,
            totalPages <= 0
                ? "PAGE 0/0"
                : $"PAGE {_currentPageIndex + 1}/{totalPages}");

        if (_pagePreviousButton != null)
        {
            _pagePreviousButton.Disabled = totalPages <= 1 || _currentPageIndex <= 0;
        }

        if (_pageNextButton != null)
        {
            _pageNextButton.Disabled = totalPages <= 1 || _currentPageIndex >= totalPages - 1;
        }
    }

    private void UpdateHealthIndicator()
    {
        if (_healthIndicatorLabel == null)
        {
            return;
        }

        string statusText;
        string latencyText;
        Color color;
        if (!HasAvailableLobbyEndpoint())
        {
            statusText = "OFFLINE";
            latencyText = "--";
            color = DangerColor;
        }
        else if (_consecutiveRefreshFailures >= 2)
        {
            statusText = "ERROR";
            latencyText = "--";
            color = DangerColor;
        }
        else if (_consecutiveRefreshFailures == 1)
        {
            statusText = "RETRY";
            latencyText = "--";
            color = AccentColor;
        }
        else if (_lastLobbyRttMs < 0d)
        {
            statusText = _rooms.Count > 0 ? "ONLINE" : "CONNECTING";
            latencyText = "--";
            color = AccentColor;
        }
        else if (_lastLobbyRttMs <= 600d)
        {
            statusText = "ONLINE";
            latencyText = $"{_lastLobbyRttMs:0}ms";
            color = SuccessColor;
        }
        else if (_lastLobbyRttMs <= 1500d)
        {
            statusText = "ONLINE";
            latencyText = $"{_lastLobbyRttMs:0}ms";
            color = AccentColor;
        }
        else
        {
            statusText = "ONLINE";
            latencyText = $"{_lastLobbyRttMs:0}ms";
            color = DangerColor;
        }

        SetLabelText(_healthIndicatorLabel, statusText);
        _healthIndicatorLabel.AddThemeColorOverride("font_color", TextStrongColor);
        SetLabelText(_healthIndicatorLatencyLabel, latencyText);
        _healthIndicatorLatencyLabel?.AddThemeColorOverride("font_color", color);
        _healthIndicatorDotColor = color;
        if (_healthIndicatorDot is ColorRect dotRect)
        {
            dotRect.Color = color;
        }
        else if (_healthIndicatorDot != null)
        {
            _healthIndicatorDot.SelfModulate = color;
        }

        if (_statusHealthValueLabel != null)
        {
            string healthText = !HasAvailableLobbyEndpoint()
                ? "N/A"
                : _consecutiveRefreshFailures >= 2
                    ? "FAIL"
                    : _consecutiveRefreshFailures == 1
                        ? "RETRY"
                        : _lastLobbyRttMs < 0d
                            ? "..."
                            : _lastLobbyRttMs <= 600d
                                ? "OK"
                                : _lastLobbyRttMs <= 1500d
                                    ? "SLOW"
                                    : "SLOW";
            SetLabelText(_statusHealthValueLabel, healthText);
            _statusHealthValueLabel.AddThemeColorOverride("font_color", color);
        }

        if (_statusHealthValueIcon is ColorRect statusSquare)
        {
            statusSquare.Color = color;
        }
        else if (_statusHealthValueIcon != null)
        {
            _statusHealthValueIcon.SelfModulate = color;
        }

        if (_statusLatencyValueLabel != null)
        {
            SetLabelText(_statusLatencyValueLabel, _lastLobbyRttMs < 0d ? "--" : $"{_lastLobbyRttMs:0}ms");
            _statusLatencyValueLabel.AddThemeColorOverride("font_color", _lastLobbyRttMs < 0d ? TextMutedColor : color);
        }

        if (_statusRoomCountValueLabel != null)
        {
            SetLabelText(_statusRoomCountValueLabel, _rooms.Count.ToString());
            _statusRoomCountValueLabel.AddThemeColorOverride("font_color", _rooms.Count > 0 ? TextStrongColor : TextMutedColor);
        }
    }

    private static async Task<double?> MeasureLobbyProbeRttSafeAsync(
        LobbyApiClient apiClient,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await apiClient.MeasureProbeRttAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            GD.Print($"sts2_lan_connect overlay: probe request failed with exception {ex.Message}");
            return null;
        }
    }


    private void UpdateNetworkSummary()
    {
        if (_networkSummaryLabel == null)
        {
            return;
        }

        string summary;
        Color color;
        if (LanConnectConfig.HasLobbyServerOverrides)
        {
            summary = "当前网络：已启用手动覆盖地址或建房令牌。HTTP 覆盖与建房令牌默认遮罩显示，不会回显打包默认地址。";
            color = AccentColor;
        }
        else if (LanConnectLobbyEndpointDefaults.HasBundledDefaults())
        {
            summary = "当前网络：使用打包内置大厅服务、固定中心服务器与默认建房令牌。默认值仅在运行时读取，不会写进 config.json，也不会在这里明文显示。";
            color = SuccessColor;
        }
        else
        {
            summary = "当前网络：未找到打包内置大厅服务。若需要联机，请在开发网络设置里填写覆盖地址。";
            color = DangerColor;
        }

        SetLabelText(_networkSummaryLabel, summary);
        _networkSummaryLabel.AddThemeColorOverride("font_color", color);
    }

    private void SetStatus(string message)
    {
        SetLabelText(_statusLabel, message);
        if (_statusLabel != null)
        {
            _statusLabel.Visible = !string.IsNullOrWhiteSpace(message);
        }

        if (_lastStatusMessage != message)
        {
            GD.Print($"sts2_lan_connect overlay: status -> {message}");
            _lastStatusMessage = message;
        }
    }

    private void CopyDebugReportToClipboard()
    {
        try
        {
            LanConnectDebugOverlayState overlayState = new(
                _lastStatusMessage,
                _lastLobbyRttMs,
                _rooms.Count,
                _selectedRoomId,
                _consecutiveRefreshFailures,
                GetSelectedRoom());
            string report = LanConnectDebugReport.Build(overlayState);
            DisplayServer.ClipboardSet(report);
            GD.Print($"sts2_lan_connect overlay: copied debug report to clipboard, length={report.Length}");
            LanConnectPopupUtil.ShowInfo("已把本地调试报告复制到剪贴板。\n直接粘贴给开发者即可。报告不会包含房间密码。");
        }
        catch (Exception ex)
        {
            GD.Print($"sts2_lan_connect overlay: failed to copy debug report -> {ex}");
            LanConnectPopupUtil.ShowInfo($"复制本地调试报告失败：{ex.Message}");
        }
    }

    private void CheckClipboardForInviteCode()
    {
        try
        {
            string clipboardText = DisplayServer.ClipboardGet();
            if (!LanConnectInviteCode.TryDecode(clipboardText, out LanConnectInvitePayload? payload) || payload == null)
            {
                return;
            }

            GD.Print($"sts2_lan_connect overlay: detected invite code in clipboard, server={payload.S}, roomId={payload.R}");

            if (_actionInFlight)
            {
                return;
            }

            if (LanConnectInviteServerJoinCoordinator.TargetsActiveRoom(
                    payload,
                    LanConnectLobbyRuntime.Instance?.ActiveRoomId,
                    LanConnectConfig.LobbyServerBaseUrl))
            {
                GD.Print("sts2_lan_connect overlay: invite code targets own hosted room, ignoring");
                return;
            }

            ShowInviteConfirmDialog(payload);
        }
        catch (Exception ex)
        {
            GD.Print($"sts2_lan_connect overlay: clipboard invite check failed -> {ex.Message}");
        }
    }

    private void ShowInviteConfirmDialog(LanConnectInvitePayload payload)
    {
        _pendingInvitePayload = payload;

        bool serverDiffers = !string.Equals(
            LanConnectLobbyServerAddress.NormalizeAuthority(payload.S, nameof(payload)),
            LanConnectLobbyServerAddress.NormalizeAuthority(
                LanConnectConfig.LobbyServerBaseUrl,
                nameof(LanConnectConfig.LobbyServerBaseUrl)),
            StringComparison.OrdinalIgnoreCase);

        string roomIdPreview = payload.R.Length > 8 ? payload.R[..8] + "..." : payload.R;
        string message = $"剪贴板中包含一个房间邀请码。\n房间ID：{roomIdPreview}";
        if (serverDiffers)
        {
            message += $"\n\n注意：该邀请指向不同的服务器（{payload.S}），加入时会切换到该服务器。";
        }
        if (!string.IsNullOrWhiteSpace(payload.P))
        {
            message += "\n邀请码中已包含房间密码，无需手动输入。";
        }

        SetLabelText(_inviteConfirmDialogMessage, message);

        if (_inviteConfirmDialogContainer != null)
        {
            RememberDialogReturnFocus();
            _inviteConfirmDialogContainer.Visible = true;
            _inviteConfirmDialogContainer.MoveToFront();
            FocusFirstDialogButton(_inviteConfirmDialogContainer);
        }
    }

    private void CloseInviteConfirmDialog()
    {
        if (_inviteConfirmDialogContainer != null)
        {
            _inviteConfirmDialogContainer.Visible = false;
        }
        _pendingInvitePayload = null;
        RestoreDialogReturnFocus();
    }

    private async Task AcceptInviteAsync()
    {
        LanConnectInvitePayload? payload = _pendingInvitePayload;
        CloseInviteConfirmDialog();

        if (payload == null) return;

        if (_actionInFlight)
        {
            return;
        }

        _actionInFlight = true;
        UpdateActionButtons();
        try
        {
            LanConnectInviteServerJoinCoordinator coordinator = new(new InviteServerJoinPorts(this));
            LanConnectInviteJoinResult result = await coordinator.JoinAsync(payload);
            if (result == LanConnectInviteJoinResult.RoomNotFound)
            {
                SetStatus("邀请码对应的房间不存在或已关闭。");
                LanConnectPopupUtil.ShowInfo("邀请码对应的房间不存在或已关闭，可能房主已经关闭了房间。");
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("服务器已切换，已取消旧邀请码加入。");
        }
        catch (Exception ex)
        {
            GD.Print($"sts2_lan_connect overlay: invite join failed -> {ex}");
            SetStatus($"通过邀请码加入失败：{ex.Message}");
        }
        finally
        {
            _actionInFlight = false;
            UpdateActionButtons();
        }
    }

    private sealed class PendingModSyncResumePorts(LanConnectLobbyOverlay overlay) :
        ILanConnectPendingModSyncResumePorts,
        IDisposable
    {
        private LanConnectServerContextLease? _contextLease;

        public async Task RestoreServerAsync(
            string serverBaseUrl,
            CancellationToken cancellationToken)
        {
            string saved = LanConnectLobbyServerAddress.NormalizeAuthority(serverBaseUrl, nameof(serverBaseUrl));
            string current = LanConnectLobbyServerAddress.NormalizeAuthority(
                LanConnectConfig.LobbyServerBaseUrl,
                nameof(LanConnectConfig.LobbyServerBaseUrl));
            LanConnectLobbyRuntime runtime = LanConnectLobbyRuntime.Instance ??
                throw new InvalidOperationException("Lobby runtime is unavailable.");
            _contextLease?.Dispose();
            _contextLease = string.Equals(saved, current, StringComparison.OrdinalIgnoreCase)
                ? runtime.AcquireCurrentServerContext()
                : await runtime.SwitchLobbyServerWithContextAsync(serverBaseUrl, cancellationToken);
            if (overlay._serverBaseUrlInput != null)
            {
                overlay._serverBaseUrlInput.Text = LanConnectConfig.LobbyServerBaseUrlOverride;
            }
            overlay.UpdateNetworkSummary();
            overlay.UpdateActionButtons();
        }

        public async Task<IReadOnlyList<LobbyRoomSummary>> GetRoomsAsync(
            CancellationToken cancellationToken)
        {
            using LobbyApiClient apiClient = LobbyApiClient.CreateConfigured();
            return await apiClient.GetRoomsAsync(cancellationToken);
        }

        public Task<bool> RepreflightPublicJoinAsync(
            LobbyRoomSummary room,
            string? desiredSavePlayerNetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return overlay.JoinRoomAsync(
                room,
                password: null,
                desiredSavePlayerNetId,
                cancellationToken);
        }

        public Task<bool> PromptPasswordAndRepreflightAsync(
            LobbyRoomSummary room,
            string? desiredSavePlayerNetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            overlay.OpenJoinPasswordDialog(room, desiredSavePlayerNetId);
            return Task.FromResult(true);
        }

        public void Dispose()
        {
            _contextLease?.Dispose();
            _contextLease = null;
        }
    }

    private sealed class InviteServerJoinPorts(LanConnectLobbyOverlay overlay) : ILanConnectInviteServerJoinPorts
    {
        public string CurrentServer => LanConnectConfig.LobbyServerBaseUrl;

        public bool ServerContextInitialized =>
            LanConnectLobbyRuntime.Instance?.IsLobbyServerContextInitialized == true;

        public bool IsSwitchInProgress =>
            LanConnectLobbyRuntime.Instance?.IsLobbyServerSwitchInProgress == true;

        public LanConnectServerContextLease AcquireCurrentServerContext() =>
            (LanConnectLobbyRuntime.Instance ??
                throw new InvalidOperationException("Lobby runtime is unavailable."))
            .AcquireCurrentServerContext();

        public async Task<LanConnectServerContextLease> SwitchServerAsync(
            string server,
            CancellationToken cancellationToken)
        {
            LanConnectLobbyRuntime runtime = LanConnectLobbyRuntime.Instance ??
                throw new InvalidOperationException("Lobby runtime is unavailable.");
            LanConnectServerContextLease serverContext = await runtime.SwitchLobbyServerWithContextAsync(
                server,
                cancellationToken);

            string currentServer = LanConnectConfig.LobbyServerBaseUrl;
            if (overlay._serverBaseUrlInput != null)
            {
                overlay._serverBaseUrlInput.Text = LanConnectConfig.LobbyServerBaseUrlOverride;
            }
            overlay.UpdateNetworkSummary();
            overlay.UpdateActionButtons();
            overlay.SetStatus($"已切换到大厅服务：{currentServer}");
            return serverContext;
        }

        public async Task<IReadOnlyList<LobbyRoomSummary>> GetRoomsAsync(CancellationToken cancellationToken)
        {
            using LobbyApiClient apiClient = LobbyApiClient.CreateConfigured();
            return await apiClient.GetRoomsAsync(cancellationToken);
        }

        public Task BeginJoinAsync(
            LobbyRoomSummary room,
            string? password,
            LanConnectServerContextLease contextLease,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                string expectedServer = LanConnectLobbyServerAddress.NormalizeAuthority(
                    LanConnectConfig.LobbyServerBaseUrl,
                    nameof(LanConnectConfig.LobbyServerBaseUrl));
                cancellationToken.ThrowIfCancellationRequested();
                overlay._actionInFlight = false;
                overlay.UpdateActionButtons();
                return overlay.BeginJoinRoomAsync(
                    room,
                    password,
                    cancellationToken,
                    contextLease,
                    expectedServer);
            }
            catch
            {
                contextLease.Dispose();
                throw;
            }
        }
    }

    private Control BuildInviteConfirmDialog()
    {
        Control shell = CreateDialogShell(out VBoxContainer body);
        _inviteConfirmDialogContainer = shell;

        body.AddChild(CreateSectionLabel("检测到邀请码"));

        _inviteConfirmDialogMessage = CreateBodyLabel("");
        _inviteConfirmDialogMessage.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _inviteConfirmDialogMessage.AddThemeColorOverride("font_color", TextMutedColor);
        body.AddChild(_inviteConfirmDialogMessage);

        HBoxContainer buttons = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        buttons.AddThemeConstantOverride("separation", 10);
        body.AddChild(buttons);

        Button cancel = CreateActionButton("忽略", "忽略该邀请码，继续浏览大厅。", CloseInviteConfirmDialog);
        cancel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(cancel);

        Button accept = CreateActionButton("加入房间", "根据邀请码自动加入该房间。", () => TaskHelper.RunSafely(AcceptInviteAsync()), primary: true);
        accept.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        buttons.AddChild(accept);

        return shell;
    }

    private void ShowProgressDialog(string title, string message, string? hint = null, bool allowCancel = false)
    {
        if (_progressDialogContainer == null)
        {
            return;
        }

        _progressDialogVisibleDuration = 0d;
        ConfigureProgressDialogCancel(allowCancel);
        SetProgressDialogContent(title, message, hint);
        RememberProgressDialogReturnFocus();
        _progressDialogContainer.Visible = true;
        _progressDialogContainer.MoveToFront();
        if (allowCancel)
        {
            _progressDialogCancelButton?.GrabFocus();
        }
        GD.Print($"sts2_lan_connect overlay: progress dialog shown -> {title} | {message}");
    }

    private void UpdateProgressDialog(string title, string message, string? hint = null, bool? allowCancel = null)
    {
        if (_progressDialogContainer == null || !_progressDialogContainer.Visible)
        {
            return;
        }

        if (allowCancel.HasValue)
        {
            ConfigureProgressDialogCancel(allowCancel.Value);
        }

        SetProgressDialogContent(title, message, hint);
        GD.Print($"sts2_lan_connect overlay: progress dialog updated -> {title} | {message}");
    }

    private void HideProgressDialog()
    {
        bool wasVisible = _progressDialogContainer?.Visible == true;
        if (_progressDialogContainer != null)
        {
            _progressDialogContainer.Visible = false;
        }

        _progressDialogBaseMessage = string.Empty;
        _progressDialogTick = 0d;
        _progressDialogDotCount = 0;
        _progressDialogVisibleDuration = 0d;
        ConfigureProgressDialogCancel(false);
        if (wasVisible && Visible && !IsAnyDialogVisible())
        {
            RestoreProgressDialogReturnFocus();
        }
        else
        {
            _progressDialogReturnFocusTarget = null;
        }
    }

    private bool IsAnyDialogVisible()
    {
        return _createDialogContainer?.Visible == true
            || _createGuardDialogContainer?.Visible == true
            || _joinPasswordDialogContainer?.Visible == true
            || _resumeSlotDialogContainer?.Visible == true
            || _inviteConfirmDialogContainer?.Visible == true
            || _filterDialogContainer?.Visible == true
            || _settingsSection?.Visible == true
            || _progressDialogContainer?.Visible == true;
    }

    private static bool FocusFirstDialogButton(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is Control control && !control.Visible)
            {
                continue;
            }

            if (child is Button button && button.Visible && !button.Disabled)
            {
                button.GrabFocus();
                return true;
            }

            if (FocusFirstDialogButton(child))
            {
                return true;
            }
        }

        return false;
    }

    private void SetProgressDialogContent(string title, string message, string? hint)
    {
        SetLabelText(_progressDialogTitle, title);

        SetLabelText(
            _progressDialogHint,
            string.IsNullOrWhiteSpace(hint)
                ? "连接较慢时请稍候，期间不要重复点击按钮或关闭页面。"
                : hint);

        _progressDialogBaseMessage = message.Trim();
        _progressDialogTick = 0d;
        _progressDialogDotCount = 0;
        RefreshProgressDialogMessage();
    }

    private void AnimateProgressDialog(double delta)
    {
        if (_progressDialogContainer == null || !_progressDialogContainer.Visible || string.IsNullOrWhiteSpace(_progressDialogBaseMessage))
        {
            return;
        }

        _progressDialogVisibleDuration += delta;
        RefreshProgressDialogCancelButton();
        _progressDialogTick += delta;
        if (_progressDialogTick < 0.45d)
        {
            return;
        }

        _progressDialogTick = 0d;
        _progressDialogDotCount = (_progressDialogDotCount + 1) % 4;
        RefreshProgressDialogMessage();
    }

    private void RefreshProgressDialogMessage()
    {
        if (_progressDialogMessage == null)
        {
            return;
        }

        string suffix = _progressDialogDotCount == 0 ? string.Empty : new string('.', _progressDialogDotCount);
        SetLabelText(_progressDialogMessage, _progressDialogBaseMessage + suffix);
    }

    private void UpdateMaxPlayersHint()
    {
        if (_maxPlayersHintLabel == null || _maxPlayersSpinBox == null)
        {
            return;
        }

        int selectedMaxPlayers = (int)_maxPlayersSpinBox.Value;
        SetLabelText(
            _maxPlayersHintLabel,
            $"当前房间人数 {selectedMaxPlayers} 人；人数不改变联机协议，协议由上方模式决定。");
    }

    private void RefreshProtocolProfileOptionAvailability()
    {
        LanConnectCreateProtocolAvailability availability = ResolveCurrentCreateProtocolAvailability();
        if (_protocolCompatButton != null)
        {
            _protocolCompatButton.Disabled = !availability.CompatAvailable;
        }

        if (_protocolTailButton != null)
        {
            _protocolTailButton.Disabled = !availability.TailAvailable;
        }

        if (!availability.IsSelectable(_selectedCreateProtocolId))
        {
            _selectedCreateProtocolId = availability.DefaultProtocolId;
        }

        if (_createDialogSubmitButton != null)
        {
            _createDialogSubmitButton.Disabled = !availability.HasAnyAvailable;
        }

        UpdateProtocolChoiceStyles();
        UpdateProtocolProfileHint(availability);
    }

    private void UpdateProtocolProfileHint(LanConnectCreateProtocolAvailability? availability = null)
    {
        if (_protocolProfileHintLabel == null)
        {
            return;
        }

        LanConnectCreateProtocolAvailability resolved = availability ?? ResolveCurrentCreateProtocolAvailability();
        _protocolProfileHintLabel.AddThemeColorOverride(
            "font_color",
            resolved.HasAnyAvailable ? TextMutedColor : DangerColor);
        SetLabelText(_protocolProfileHintLabel, GetSelectedCreateProtocolDescription(resolved));
    }

    private string GetSelectedCreateProtocolDescription(LanConnectCreateProtocolAvailability? availability = null)
    {
        LanConnectCreateProtocolAvailability resolved = availability ?? ResolveCurrentCreateProtocolAvailability();
        if (!resolved.HasAnyAvailable)
        {
            return resolved.NeitherAvailableReason ?? "当前无法创建房间：两种联机协议均不可用。";
        }

        int effectiveProtocolId = _selectedCreateProtocolId is int chosen && resolved.IsSelectable(chosen)
            ? chosen
            : resolved.DefaultProtocolId!.Value;
        string baseDescription = GetProtocolProfileDescription(
            ProtocolProfileFromCreateId(effectiveProtocolId),
            resolved.TailAvailable);

        if (effectiveProtocolId == CreateProtocolCompatId && !resolved.TailAvailable && !string.IsNullOrWhiteSpace(resolved.TailUnavailableReason))
        {
            return $"{baseDescription}（新协议不可用：{resolved.TailUnavailableReason}）";
        }

        if (effectiveProtocolId == CreateProtocolTailId && !resolved.CompatAvailable && !string.IsNullOrWhiteSpace(resolved.CompatUnavailableReason))
        {
            return $"{baseDescription}（兼容旧版 Mod 不可用：{resolved.CompatUnavailableReason}）";
        }

        return baseDescription;
    }

    private void SelectCreateProtocol(int protocolId)
    {
        Button? button = protocolId == CreateProtocolTailId
            ? _protocolTailButton
            : protocolId == CreateProtocolCompatId
                ? _protocolCompatButton
                : null;
        if (button == null || button.Disabled)
        {
            return;
        }

        _selectedCreateProtocolId = protocolId;
        UpdateProtocolChoiceStyles();
        UpdateProtocolProfileHint();
    }

    private void UpdateProtocolChoiceStyles()
    {
        if (_protocolCompatButton != null)
        {
            ApplyProtocolChoiceStyle(
                _protocolCompatButton,
                _selectedCreateProtocolId == CreateProtocolCompatId);
        }

        if (_protocolTailButton != null)
        {
            ApplyProtocolChoiceStyle(
                _protocolTailButton,
                _selectedCreateProtocolId == CreateProtocolTailId);
        }
    }

    private static string GetProtocolProfileDescription(LanConnectProtocolProfile profile) =>
        GetProtocolProfileDescription(profile, tailRuntimeAvailable: true);

    private static string GetProtocolProfileDescription(
        LanConnectProtocolProfile profile,
        bool tailRuntimeAvailable) => profile switch
    {
        LanConnectProtocolProfile.Compat4x5V1 => "沿用旧版联机协议，可与 0.3–0.5 旧版客户端同房；不支持 RitsuLib",
        LanConnectProtocolProfile.TailV1 => tailRuntimeAvailable
            ? "通过官方 Mod 消息注册通道传输，需 0.6.2 及以上客户端；与双方是否安装 RitsuLib、Mod 列表是否相同均无关"
            : "需要游戏测试分支（0.111+）；当前游戏版本不支持，请选择“兼容旧版 Mod”",
        _ => "当前客户端不支持该房间的联机协议。"
    };

    private static LanConnectProtocolProfile ProtocolProfileFromCreateId(int protocolId) =>
        protocolId == CreateProtocolTailId
            ? LanConnectProtocolProfile.TailV1
            : LanConnectProtocolProfile.Compat4x5V1;

    private static bool IsCreateProtocolSelectable(
        int protocolId,
        LanConnectProtocolOffer offer,
        bool standaloneTailRuntimeAvailable) =>
        ResolveCreateProtocolAvailability(offer, standaloneTailRuntimeAvailable).IsSelectable(protocolId);

    private void SelectDefaultCreateProtocol()
    {
        LanConnectCreateProtocolAvailability availability = ResolveCurrentCreateProtocolAvailability();
        _selectedCreateProtocolId = availability.DefaultProtocolId;
        UpdateProtocolChoiceStyles();
        UpdateProtocolProfileHint(availability);
    }

    internal static LanConnectCreateProtocolAvailability ResolveCreateProtocolAvailabilityForTests(
        LanConnectProtocolOffer offer,
        bool standaloneTailRuntimeAvailable) =>
        ResolveCreateProtocolAvailability(offer, standaloneTailRuntimeAvailable);

    internal static int? GetDefaultCreateProtocolIdForTests(
        LanConnectProtocolOffer offer,
        bool standaloneTailRuntimeAvailable) =>
        ResolveCreateProtocolAvailability(offer, standaloneTailRuntimeAvailable).DefaultProtocolId;

    private LanConnectProtocolOffer ResolveCurrentCreateProtocolOffer() =>
        _testCreateProtocolOfferOverride ?? LanConnectProtocolOffer.CreateCurrent();

    private bool ResolveStandaloneTailRuntimeAvailable() =>
        _testStandaloneTailRuntimeAvailableOverride ?? IsStandaloneTailRuntimeAvailable();

    private LanConnectCreateProtocolAvailability ResolveCurrentCreateProtocolAvailability() =>
        ResolveCreateProtocolAvailability(
            ResolveCurrentCreateProtocolOffer(),
            ResolveStandaloneTailRuntimeAvailable());

    private static LanConnectCreateProtocolAvailability ResolveCreateProtocolAvailability(
        LanConnectProtocolOffer offer,
        bool standaloneTailRuntimeAvailable) =>
        LanConnectCreateProtocolAvailability.Resolve(offer, standaloneTailRuntimeAvailable);

    private static bool IsStandaloneTailRuntimeAvailable() =>
        !LanConnectExternalModDetection.IsRmpModLoaded;

    private static LanConnectCreateRoomIntent BuildCreateRoomIntent(
        int protocolId,
        int maxPlayers,
        LanConnectProtocolOffer offer) =>
        new(
            ProtocolProfileFromCreateId(protocolId),
            maxPlayers,
            offer);

    private void ReplaceJoinCancellationSource(CancellationTokenSource cancellationTokenSource)
    {
        _activeJoinCancellationSource?.Dispose();
        _activeJoinCancellationSource = cancellationTokenSource;
        RefreshProgressDialogCancelButton();
    }

    private void ClearJoinCancellationSource(CancellationTokenSource cancellationTokenSource)
    {
        if (!ReferenceEquals(_activeJoinCancellationSource, cancellationTokenSource))
        {
            cancellationTokenSource.Dispose();
            return;
        }

        _activeJoinCancellationSource?.Dispose();
        _activeJoinCancellationSource = null;
        RefreshProgressDialogCancelButton();
    }

    private void CancelActiveJoinRequest()
    {
        if (_activeJoinCancellationSource == null || _activeJoinCancellationSource.IsCancellationRequested)
        {
            return;
        }

        _activeJoinCancellationSource.Cancel();
        ConfigureProgressDialogCancel(false);
        UpdateProgressDialog(
            "正在取消连接",
            "正在取消当前联机连接",
            "正在通知房主停止本次连接申请，请稍候。",
            allowCancel: false);
    }

    private void ConfigureProgressDialogCancel(bool allowCancel)
    {
        _progressDialogAllowCancel = allowCancel;
        RefreshProgressDialogCancelButton();
    }

    private void RefreshProgressDialogCancelButton()
    {
        if (_progressDialogCancelButton == null)
        {
            return;
        }

        bool hasCancelableJoin = _progressDialogAllowCancel
            && _activeJoinCancellationSource != null
            && !_activeJoinCancellationSource.IsCancellationRequested
            && _progressDialogVisibleDuration >= JoinCancelRevealDelaySeconds;
        _progressDialogCancelButton.Visible = hasCancelableJoin;
    }

    private void ShowCreateDialogError(string message, bool visible = true)
    {
        if (_createDialogErrorLabel == null)
        {
            return;
        }

        SetLabelText(_createDialogErrorLabel, message);
        _createDialogErrorLabel.Visible = visible;
    }

    private void ShowJoinPasswordError(string message, bool visible = true)
    {
        if (_joinPasswordDialogErrorLabel == null)
        {
            return;
        }

        SetLabelText(_joinPasswordDialogErrorLabel, message);
        _joinPasswordDialogErrorLabel.Visible = visible;
    }

    private void ShowResumeSlotError(string message, bool visible = true)
    {
        if (_resumeSlotDialogErrorLabel == null)
        {
            return;
        }

        SetLabelText(_resumeSlotDialogErrorLabel, message);
        _resumeSlotDialogErrorLabel.Visible = visible;
    }

    private void ReportJoinIssue(string message)
    {
        if (_resumeSlotDialogContainer != null && _resumeSlotDialogContainer.Visible)
        {
            ShowResumeSlotError(message);
            return;
        }

        if (_joinPasswordDialogContainer != null && _joinPasswordDialogContainer.Visible)
        {
            ShowJoinPasswordError(message);
            return;
        }

        SetStatus(message);
    }

    private bool HasAvailableLobbyEndpoint()
    {
        return _testHasAvailableLobbyEndpoint ??
               (LanConnectConfig.HasLobbyServerOverrides || LanConnectLobbyEndpointDefaults.HasBundledDefaults());
    }

    private static List<LobbySavedRunSlot> GetAvailableSavedRunSlots(LobbyRoomSummary room)
    {
        if (room.SavedRun == null)
        {
            return new List<LobbySavedRunSlot>();
        }

        return room.SavedRun.Slots
            .FindAll(static slot => !slot.IsConnected);
    }

    private LobbyRoomSummary? GetSelectedRoom()
    {
        List<LobbyRoomSummary> filteredRooms = GetFilteredRooms();
        if (filteredRooms.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(_selectedRoomId))
        {
            LobbyRoomSummary? selected = filteredRooms.Find(room => room.RoomId == _selectedRoomId);
            if (selected != null)
            {
                return selected;
            }
        }

        _selectedRoomId = filteredRooms[0].RoomId;
        return filteredRooms[0];
    }

    private static string? GetCreateDisabledReason(bool actionBusy, bool hasRunSave, bool hasActiveRoom, bool hasLobbyEndpoint)
    {
        if (actionBusy)
        {
            return "当前已有房间操作在进行。";
        }

        if (hasRunSave)
        {
            return "检测到多人续局存档，请先点击官方载入。";
        }

        if (hasActiveRoom)
        {
            return "你已经托管了一个房间。";
        }

        if (!hasLobbyEndpoint)
        {
            return "当前客户端尚未绑定大厅服务。";
        }

        return null;
    }

    private string? GetCreateAvailabilityReasonForDialog()
    {
        return GetCreateDisabledReason(
            _actionInFlight,
            SaveManager.Instance.HasMultiplayerRunSave,
            LanConnectLobbyRuntime.Instance?.HasActiveHostedRoom == true,
            HasAvailableLobbyEndpoint());
    }

    private static string? GetJoinDisabledReason(bool actionBusy, LobbyRoomSummary? selectedRoom, bool selectedIsHostRoom)
    {
        if (actionBusy)
        {
            return "当前已有房间操作在进行。";
        }

        if (selectedRoom == null)
        {
            return "当前没有可加入的房间。";
        }

        if (selectedIsHostRoom)
        {
            return "当前选中的是你自己托管的房间。";
        }

        return CanJoinRoom(selectedRoom, out string? reason) ? null : reason;
    }

    private static bool CanJoinRoom(LobbyRoomSummary room, out string? reason)
    {
        if (string.Equals(room.Status, "starting", StringComparison.OrdinalIgnoreCase))
        {
            reason = "该房间已经开始游戏。";
            return false;
        }

        if (string.Equals(room.Status, "full", StringComparison.OrdinalIgnoreCase))
        {
            reason = "该房间已经满员。";
            return false;
        }

        if (string.Equals(room.Status, "closed", StringComparison.OrdinalIgnoreCase))
        {
            reason = "该房间已经关闭。";
            return false;
        }

        if (room.SavedRun != null && GetAvailableSavedRunSlots(room).Count == 0)
        {
            reason = "该续局房间当前没有可接管角色。";
            return false;
        }

        if (string.Equals(LanConnectLobbyEndpointDefaults.GetConnectionStrategy(), "relay-only", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(room.RelayState, "ready", StringComparison.OrdinalIgnoreCase))
        {
            reason = "房主 relay 尚未注册完成，请稍后刷新后再试。";
            return false;
        }

        string roomProfile = string.IsNullOrWhiteSpace(room.ProtocolProfileV2)
            ? room.ProtocolProfile
            : room.ProtocolProfileV2;
        if (!LanConnectTailRuntimeSupport.IsAvailable
            && string.Equals(roomProfile, LanConnectProtocolProfileExtensions.TailCanonical, StringComparison.Ordinal))
        {
            reason =
                $"该房间使用新协议，需要游戏测试分支（0.111+），当前游戏版本 {LanConnectBuildInfo.GetGameVersion()} 不支持。"
                + "请切换到 Steam 测试分支（public-beta），或加入“兼容旧版 Mod”房间。";
            return false;
        }

        reason = null;
        return true;
    }

    private List<LobbyRoomSummary> GetFilteredRooms()
    {
        List<LobbyRoomSummary> filtered = new();
        string query = _roomSearchQuery.Trim();
        bool hasQuery = !string.IsNullOrWhiteSpace(query);
        foreach (LobbyRoomSummary room in _rooms)
        {
            if (!RoomMatchesVisibilityFilter(room))
            {
                continue;
            }

            if ((_selectedModes.Count > 0 && !_selectedModes.Contains(
                    string.IsNullOrWhiteSpace(room.GameMode) ? "standard" : room.GameMode.Trim()))
                || (_selectedVersions.Count > 0 && !_selectedVersions.Contains(VersionKey(room.Version))))
            {
                continue;
            }

            if (hasQuery && !RoomMatchesSearch(room, query))
            {
                continue;
            }

            filtered.Add(room);
        }

        return filtered;
    }

    private static bool ContainsIgnoreCase(string source, string value)
    {
        return !string.IsNullOrWhiteSpace(source) && source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private bool RoomMatchesVisibilityFilter(LobbyRoomSummary room)
    {
        bool matchesAccess = room.RequiresPassword ? _showLockedRooms : _showPublicRooms;
        if (!matchesAccess)
        {
            return false;
        }

        return !_joinableOnlyFilter || CanDisplayAsJoinable(room);
    }

    private bool CanDisplayAsJoinable(LobbyRoomSummary room)
    {
        if (string.Equals(LanConnectLobbyRuntime.Instance?.ActiveRoomId, room.RoomId, StringComparison.Ordinal))
        {
            return false;
        }

        return CanJoinRoom(room, out _);
    }

    private static bool RoomMatchesSearch(LobbyRoomSummary room, string query)
    {
        return ContainsIgnoreCase(room.RoomName, query)
               || ContainsIgnoreCase(room.HostPlayerName, query)
               || ContainsIgnoreCase(room.Version, query)
               || ContainsIgnoreCase(room.ModVersion, query)
               || ContainsIgnoreCase(FormatStatus(room.Status), query)
               || ContainsIgnoreCase(LanConnectMultiplayerSaveRoomBinding.GetLobbyGameModeLabel(room.GameMode), query);
    }

    private static bool AreRoomListsVisuallyEquivalent(IReadOnlyList<LobbyRoomSummary> previousRooms, IReadOnlyList<LobbyRoomSummary> currentRooms)
    {
        if (previousRooms.Count != currentRooms.Count)
        {
            return false;
        }

        for (int index = 0; index < previousRooms.Count; index++)
        {
            if (!AreRoomCardsVisuallyEquivalent(previousRooms[index], currentRooms[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreRoomCardsVisuallyEquivalent(LobbyRoomSummary left, LobbyRoomSummary right, bool ignoreCounts = false)
    {
        return string.Equals(left.RoomId, right.RoomId, StringComparison.Ordinal)
               && string.Equals(left.RoomName, right.RoomName, StringComparison.Ordinal)
               && string.Equals(left.HostPlayerName, right.HostPlayerName, StringComparison.Ordinal)
               && left.RequiresPassword == right.RequiresPassword
               && string.Equals(left.Status, right.Status, StringComparison.Ordinal)
               && string.Equals(left.GameMode, right.GameMode, StringComparison.Ordinal)
               && (ignoreCounts || (left.CurrentPlayers == right.CurrentPlayers && left.MaxPlayers == right.MaxPlayers))
               && string.Equals(left.Version, right.Version, StringComparison.Ordinal)
               && string.Equals(left.ModVersion, right.ModVersion, StringComparison.Ordinal)
               && string.Equals(left.ProtocolProfile, right.ProtocolProfile, StringComparison.Ordinal)
               && string.Equals(left.ProtocolProfileV2, right.ProtocolProfileV2, StringComparison.Ordinal)
               && AreProtocolSelectionsVisuallyEquivalent(left.ProtocolSelection, right.ProtocolSelection)
               && string.Equals(left.RelayState, right.RelayState, StringComparison.Ordinal)
               && AreSavedRunsEquivalent(left.SavedRun, right.SavedRun);
    }

    private static bool AreProtocolSelectionsVisuallyEquivalent(
        LobbyProtocolSelectionDto? left,
        LobbyProtocolSelectionDto? right)
    {
        if (left == null || right == null)
        {
            return left == right;
        }

        return string.Equals(left.Profile, right.Profile, StringComparison.Ordinal)
               && string.Equals(left.Carrier, right.Carrier, StringComparison.Ordinal)
               && left.RitsuLibPresent == right.RitsuLibPresent
               && left.SelectedLanProtocolVersion == right.SelectedLanProtocolVersion;
    }

    private static bool AreSavedRunsEquivalent(LobbySavedRunInfo? left, LobbySavedRunInfo? right)
    {
        if (left == null || right == null)
        {
            return left == right;
        }

        if (!string.Equals(left.SaveKey, right.SaveKey, StringComparison.Ordinal) ||
            left.ConnectedPlayerNetIds.Count != right.ConnectedPlayerNetIds.Count ||
            left.Slots.Count != right.Slots.Count)
        {
            return false;
        }

        for (int index = 0; index < left.ConnectedPlayerNetIds.Count; index++)
        {
            if (!string.Equals(left.ConnectedPlayerNetIds[index], right.ConnectedPlayerNetIds[index], StringComparison.Ordinal))
            {
                return false;
            }
        }

        for (int index = 0; index < left.Slots.Count; index++)
        {
            LobbySavedRunSlot leftSlot = left.Slots[index];
            LobbySavedRunSlot rightSlot = right.Slots[index];
            if (!string.Equals(leftSlot.NetId, rightSlot.NetId, StringComparison.Ordinal) ||
                !string.Equals(leftSlot.CharacterId, rightSlot.CharacterId, StringComparison.Ordinal) ||
                !string.Equals(leftSlot.CharacterName, rightSlot.CharacterName, StringComparison.Ordinal) ||
                !string.Equals(leftSlot.PlayerName, rightSlot.PlayerName, StringComparison.Ordinal) ||
                leftSlot.IsHost != rightSlot.IsHost ||
                leftSlot.IsConnected != rightSlot.IsConnected)
            {
                return false;
            }
        }

        return true;
    }

    private List<LobbyRoomSummary> GetVisibleRooms(List<LobbyRoomSummary> filteredRooms)
    {
        ClampCurrentPage(filteredRooms.Count);
        int startIndex = _currentPageIndex * _roomsPerPage;
        int count = Math.Min(_roomsPerPage, Math.Max(0, filteredRooms.Count - startIndex));
        if (count <= 0)
        {
            return new List<LobbyRoomSummary>();
        }

        return filteredRooms.GetRange(startIndex, count);
    }

    private void ClampCurrentPage(int filteredCount)
    {
        int totalPages = GetTotalPages(filteredCount);
        _currentPageIndex = totalPages <= 0
            ? 0
            : Math.Clamp(_currentPageIndex, 0, totalPages - 1);
    }

    private int GetTotalPages(int itemCount)
    {
        return itemCount <= 0
            ? 0
            : (itemCount + _roomsPerPage - 1) / _roomsPerPage;
    }

    private string DescribeJoinFailure(LobbyServiceException ex)
    {
        return ex.Code switch
        {
            "version_mismatch" => ex.Message,
            "mod_mismatch" => LanConnectLobbyModMismatchFormatter.FormatFromDetails(ex.Details, ex.Message),
            "mod_version_mismatch" => LanConnectLobbyModMismatchFormatter.FormatFromDetails(ex.Details, ex.Message),
            _ => LanConnectCompatibilityMatrix.DescribeJoinFailureCode(ex.Code, ex.Message)
        };
    }

    private static string DescribeGenericJoinFailure(Exception ex)
    {
        return ex.Message;
    }

    private static string BuildCreateRoomGuardDetail(double? currentBandwidthMbps, double? resolvedCapacityMbps, double? utilizationRatio, string? capacitySource)
    {
        List<string> parts = new();
        parts.Add($"当前带宽：{FormatBandwidthValue(currentBandwidthMbps)}");
        parts.Add($"有效容量：{FormatBandwidthValue(resolvedCapacityMbps)}");
        parts.Add($"当前利用率：{FormatUtilizationValue(utilizationRatio)}");
        parts.Add($"容量来源：{FormatCapacitySource(capacitySource)}");
        return string.Join("\n", parts);
    }

    private static string FormatStatus(string status)
    {
        return status.ToLowerInvariant() switch
        {
            "open" => "开放中",
            "starting" => "已开局",
            "full" => "已满",
            "closed" => "已关闭",
            _ => status
        };
    }

    private void ApplyRoomFilterState(string source)
    {
        GD.Print(
            $"sts2_lan_connect overlay: room filters -> source={source};public={_showPublicRooms};locked={_showLockedRooms};joinableOnly={_joinableOnlyFilter};modes={_selectedModes.Count};versions={_selectedVersions.Count};query='{_roomSearchQuery}'");
        _currentPageIndex = 0;
        ResetRoomListTouchTracking();
        ResetRoomListScroll();
        RebuildRoomStage();
        UpdateActionButtons();
    }

    private bool HasRoomSearchOrFilter()
    {
        return !string.IsNullOrWhiteSpace(_roomSearchQuery)
               || !_showPublicRooms
               || !_showLockedRooms
               || _joinableOnlyFilter
               || _selectedModes.Count > 0
               || _selectedVersions.Count > 0;
    }

    private string DescribeRoomFilterState()
    {
        List<string> filters = new();

        if (_showPublicRooms && !_showLockedRooms)
        {
            filters.Add("公开");
        }
        else if (!_showPublicRooms && _showLockedRooms)
        {
            filters.Add("上锁");
        }
        else if (!_showPublicRooms && !_showLockedRooms)
        {
            filters.Add("无房间类型");
        }

        if (_joinableOnlyFilter)
        {
            filters.Add("可加入");
        }

        if (_selectedModes.Count > 0)
            filters.Add("模式：" + string.Join("/", FilterModes.Where(m => _selectedModes.Contains(m.Key)).Select(m => m.Label)));
        if (_selectedVersions.Count > 0)
            filters.Add("版本：" + string.Join("/", _selectedVersions.Select(VersionCaption)));

        if (!string.IsNullOrWhiteSpace(_roomSearchQuery))
        {
            filters.Add($"搜索：{_roomSearchQuery}");
        }

        return filters.Count == 0 ? "全部" : string.Join(" · ", filters);
    }

    private static string FormatBandwidthValue(double? value)
    {
        return value.HasValue ? $"{value.Value:0.##} Mbps" : "未知";
    }

    private static string FormatUtilizationValue(double? value)
    {
        return value.HasValue ? $"{value.Value * 100:0.#}%" : "未知";
    }

    private static string FormatCapacitySource(string? value)
    {
        return value switch
        {
            "manual" => "手动配置",
            "probe_peak_7d" => "近 7 天探针峰值",
            _ => "未知"
        };
    }

    private static string FormatCreateRoomGuardStatus(string? value)
    {
        return value switch
        {
            "block" => "禁止新建",
            "unknown" => "状态未知",
            _ => "允许创建"
        };
    }

    private Button CreateActionButton(string text, string tooltip, Action onPressed, bool primary = false, bool danger = false, GlyphIconKind iconKind = GlyphIconKind.None)
    {
        Button button = new()
        {
            Text = iconKind == GlyphIconKind.None ? UiText(text) : string.Empty,
            TooltipText = UiText(tooltip),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 42f),
            Alignment = HorizontalAlignment.Center
        };
        ApplyButtonStyle(button, primary, danger);
        if (iconKind != GlyphIconKind.None)
        {
            AttachActionButtonContent(button, iconKind, text, primary
                ? PrimaryFgColor
                : TextStrongColor);
        }

        button.Connect(Button.SignalName.Pressed, Callable.From(() =>
        {
            GD.Print($"sts2_lan_connect overlay: action button '{text}' pressed");
            onPressed();
        }));
        return button;
    }

    private Button CreateToolbarButton(string text, string tooltip, Action onPressed, GlyphIconKind iconKind, bool accent = false)
    {
        Button button = new()
        {
            Text = string.Empty,
            TooltipText = UiText(tooltip),
            CustomMinimumSize = new Vector2(170f, 50f),
            Alignment = HorizontalAlignment.Center
        };
        ApplyToolbarButtonStyle(button, accent, iconOnly: false);
        AttachToolbarButtonContent(button, iconKind, text);
        button.Connect(Button.SignalName.Pressed, Callable.From(() =>
        {
            GD.Print($"sts2_lan_connect overlay: toolbar button '{text}' pressed");
            onPressed();
        }));
        return button;
    }

    private Button CreateToolbarIconButton(string tooltip, Action onPressed, GlyphIconKind iconKind, bool accent = false)
    {
        Button button = new()
        {
            Text = string.Empty,
            TooltipText = UiText(tooltip),
            CustomMinimumSize = new Vector2(50f, 50f),
            Alignment = HorizontalAlignment.Center
        };
        ApplyToolbarButtonStyle(button, accent, iconOnly: true);
        AttachToolbarIconContent(button, iconKind);
        button.Connect(Button.SignalName.Pressed, Callable.From(() =>
        {
            GD.Print($"sts2_lan_connect overlay: toolbar icon button pressed");
            onPressed();
        }));
        return button;
    }

    private Button CreateDestructiveToolbarIconButton(string tooltip, Action onPressed, GlyphIconKind iconKind)
    {
        Button button = new()
        {
            Text = string.Empty,
            TooltipText = UiText(tooltip),
            CustomMinimumSize = new Vector2(50f, 50f),
            Alignment = HorizontalAlignment.Center
        };
        ApplyDestructiveToolbarButtonStyle(button);
        AttachToolbarIconContent(button, iconKind, Shape.Glass ? DangerColor : DangerFgColor);
        button.Connect(Button.SignalName.Pressed, Callable.From(() =>
        {
            GD.Print($"sts2_lan_connect overlay: destructive toolbar icon button pressed");
            onPressed();
        }));
        return button;
    }

    private Button CreateInlineButton(string text, Action onPressed, bool accent = false)
    {
        Button button = new()
        {
            Text = UiText(text),
            CustomMinimumSize = new Vector2(0f, 40f)
        };
        ApplyInlineButtonStyle(button, accent);
        button.Connect(Button.SignalName.Pressed, Callable.From(() =>
        {
            GD.Print($"sts2_lan_connect overlay: inline button '{text}' pressed");
            onPressed();
        }));
        return button;
    }

    private Button CreateFilterChipButton(string text, string tooltip, Action onPressed)
    {
        Button button = new()
        {
            Text = UiText(text),
            TooltipText = UiText(tooltip),
            CustomMinimumSize = new Vector2(0f, 38f)
        };
        ApplyFilterChipStyle(button, active: false);
        button.Connect(Button.SignalName.Pressed, Callable.From(() =>
        {
            GD.Print($"sts2_lan_connect overlay: filter chip '{text}' pressed");
            onPressed();
        }));
        return button;
    }

    private static string UiText(string text) => LanConnectUiText.NormalizeForDisplay(text);

    private static void SetButtonText(Button? button, string text)
    {
        if (button != null)
        {
            if (button.FindChild("ButtonLabel", recursive: true, owned: false) is Label label)
            {
                label.Text = UiText(text);
                button.Text = string.Empty;
            }
            else
            {
                button.Text = UiText(text);
            }
        }
    }

    private static void SetLabelText(Label? label, string text)
    {
        if (label != null)
        {
            label.Text = UiText(text);
        }
    }

    private static void AttachToolbarButtonContent(Button button, GlyphIconKind iconKind, string text)
    {
        CenterContainer center = new()
        {
            MouseFilter = MouseFilterEnum.Ignore
        };
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        button.AddChild(center);
        SetupPressShift(button, center, 3);

        HBoxContainer row = new()
        {
            MouseFilter = MouseFilterEnum.Ignore
        };
        row.AddThemeConstantOverride("separation", 10);
        center.AddChild(row);

        row.AddChild(new GlyphIcon
        {
            Kind = iconKind,
            GlyphColor = TextStrongColor,
            CustomMinimumSize = new Vector2(20f, 20f)
        });

        Label label = CreateBodyLabel(text);
        label.Name = "ButtonLabel";
        label.AddThemeFontSizeOverride("font_size", 17);
        row.AddChild(label);
    }

    private static void AttachActionButtonContent(Button button, GlyphIconKind iconKind, string text, Color iconColor)
    {
        button.CustomMinimumSize = new Vector2(0, 44);
        CenterContainer center = new()
        {
            MouseFilter = MouseFilterEnum.Ignore
        };
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        button.AddChild(center);
        SetupPressShift(button, center, 3);

        HBoxContainer row = new()
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        row.AddThemeConstantOverride("separation", 5);
        center.AddChild(row);

        row.AddChild(new GlyphIcon
        {
            Name = "ActionIcon", Kind = iconKind,
            GlyphColor = iconColor,
            CustomMinimumSize = new Vector2(16f, 16f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        });

        Label label = CreateBodyLabel(text);
        label.Name = "ButtonLabel";
        label.AddThemeFontSizeOverride("font_size", 15);
        label.AddThemeColorOverride("font_color", iconColor);
        row.AddChild(label);
    }

    private static void AttachToolbarIconContent(Button button, GlyphIconKind iconKind, Color? color = null)
    {
        CenterContainer center = new()
        {
            MouseFilter = MouseFilterEnum.Ignore
        };
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        button.AddChild(center);
        SetupPressShift(button, center, 3);
        center.AddChild(new GlyphIcon
        {
            Kind = iconKind,
            GlyphColor = color ?? TextStrongColor,
            CustomMinimumSize = new Vector2(19f, 19f)
        });
    }

    // ── Pixel-art panel factories ──

    private static PanelContainer CreateGlassPanel(int padding = 18, int radius = 0)
    {
        return CreatePixelBorderPanel(padding: padding);
    }

    /// <summary>Main pixel-border container (3px border, 4px hard offset shadow).</summary>
    private static PanelContainer CreatePixelBorderPanel(Color? background = null, int padding = 18)
    {
        return new PixelBorderPanel
        {
            BgColor = background ?? CardColor,
            PixelBorderColor = BorderColor,
            PixelBorderWidth = 3,
            ShadowPixelOffset = 4,
            DrawInsetBevel = true,
            Padding = padding
        };
    }

    /// <summary>Compact pixel-border container (2px border, 2px hard offset shadow).</summary>
    private static PanelContainer CreatePixelBorderSmPanel(Color? background = null, int padding = 10)
    {
        return new PixelBorderPanel
        {
            BgColor = background ?? CardColor,
            PixelBorderColor = BorderColor,
            PixelBorderWidth = 2,
            ShadowPixelOffset = 2,
            DrawInsetBevel = true,
            Padding = padding
        };
    }

    /// <summary>Legacy compatibility — routes to pixel-border.</summary>
    private static PanelContainer CreateSurfacePanel(Color background, Color border, int radius = 0, int borderWidth = 2, int padding = 18)
    {
        PanelContainer panel = new() { ClipContents = true };
        panel.AddThemeStyleboxOverride("panel", CreatePixelStyle(background, border, borderWidth: borderWidth, padding: padding, shadowSize: borderWidth >= 3 ? 4 : 2));
        return panel;
    }

    /// <summary>
    /// Maps a caller-supplied border width onto the active theme. Arcade keeps the literal value
    /// (the pixel look depends on it); themed looks collapse it to panel/control widths.
    /// </summary>
    private static int ThemedBorderWidth(int borderWidth)
    {
        if (Shape.PressDepth)
        {
            return borderWidth;
        }

        return borderWidth >= 3 ? Shape.PanelBorderWidth
            : borderWidth > 0 ? Shape.ControlBorderWidth
            : 0;
    }

    private static StyleBoxFlat CreatePixelStyle(Color background, Color border, int borderWidth = 3, int padding = 18, int shadowSize = 4)
    {
        int radius = Shape.CornerRadius;
        int width = ThemedBorderWidth(borderWidth);
        StyleBoxFlat style = new()
        {
            BgColor = background,
            BorderColor = border,
            BorderWidthLeft = width,
            BorderWidthTop = width,
            BorderWidthRight = width,
            BorderWidthBottom = width,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomRight = radius,
            CornerRadiusBottomLeft = radius,
            AntiAliasing = radius > 0,
            ContentMarginLeft = padding,
            ContentMarginTop = padding,
            ContentMarginRight = padding,
            ContentMarginBottom = padding
        };

        switch (Shape.Shadow)
        {
            case LanConnectLobbyShadowStyle.SoftGlow:
                style.ShadowColor = GlowColor;
                style.ShadowSize = shadowSize > 0
                    ? (shadowSize >= 4 ? Shape.PanelShadowSize : Shape.ControlShadowSize)
                    : 0;
                style.ShadowOffset = new Vector2(0, 2);
                break;
            case LanConnectLobbyShadowStyle.None:
                style.ShadowSize = 0;
                break;
            default:
                style.ShadowColor = new Color(border, 0.55f);
                style.ShadowSize = shadowSize;
                style.ShadowOffset = new Vector2(shadowSize, shadowSize);
                break;
        }

        return style;
    }

    /// <summary>
    /// Creates a pixel-art button style with physical press animation.
    ///
    /// The trick: ExpandMargin shifts the ENTIRE drawn area (border + bg)
    /// while keeping the total visual footprint constant.
    ///
    /// depth=0 → normal: button at rest, full shadow visible.
    /// depth=maxShadow → fully pressed: button moved into shadow position, no shadow.
    ///
    /// Visual:  Normal:  [BUTTON]░░░   (shadow on right/bottom)
    ///          Pressed: ░░░[BUTTON]   (button slid into shadow, shadow gone)
    ///          The shadow's outer edge stays fixed — the button moves toward it.
    /// </summary>
    private static StyleBoxFlat CreatePixelPressStyle(Color background, Color border, int borderWidth, int padding, int maxShadow, int depth)
    {
        if (!Shape.PressDepth)
        {
            return CreateFlatPressStyle(background, border, borderWidth, padding, maxShadow, depth);
        }

        int shadow = Math.Max(0, maxShadow - depth);
        return new StyleBoxFlat
        {
            BgColor = background,
            BorderColor = border,
            BorderWidthLeft = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = 0,
            CornerRadiusTopRight = 0,
            CornerRadiusBottomRight = 0,
            CornerRadiusBottomLeft = 0,
            ContentMarginLeft = padding,
            ContentMarginTop = padding,
            ContentMarginRight = padding,
            ContentMarginBottom = padding,
            // ExpandMargin shifts the drawn rect (bg + border).
            // Negative left/top → draws starting further right/down.
            // Positive right/bottom → extends draw area to keep total footprint constant.
            // Total footprint = control_rect + maxShadow (constant across all depths).
            ExpandMarginLeft = -depth,
            ExpandMarginTop = -depth,
            ExpandMarginRight = maxShadow + depth,
            ExpandMarginBottom = maxShadow + depth,
            ShadowColor = new Color(0.15f, 0.10f, 0.08f, 0.45f),
            ShadowSize = shadow,
            ShadowOffset = new Vector2(shadow, shadow)
        };
    }

    /// <summary>
    /// Non-arcade button style: rounded, no expand-margin shift. Hover/focus (depth 1) lights the
    /// border and (for glass themes) the glow; the pressed state (depth 3) drops the glow entirely.
    /// </summary>
    private static StyleBoxFlat CreateFlatPressStyle(Color background, Color border, int borderWidth, int padding, int maxShadow, int depth)
    {
        int radius = Shape.CornerRadius;
        int width = ThemedBorderWidth(borderWidth);
        bool hovered = depth == 1;
        bool pressed = depth >= 3;
        StyleBoxFlat style = new()
        {
            BgColor = background,
            BorderColor = hovered ? BorderStrongColor : border,
            BorderWidthLeft = width,
            BorderWidthTop = width,
            BorderWidthRight = width,
            BorderWidthBottom = width,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomRight = radius,
            CornerRadiusBottomLeft = radius,
            AntiAliasing = radius > 0,
            ContentMarginLeft = padding,
            ContentMarginTop = padding,
            ContentMarginRight = padding,
            ContentMarginBottom = padding
        };

        if (Shape.Shadow == LanConnectLobbyShadowStyle.SoftGlow && maxShadow > 0 && !pressed)
        {
            if (hovered)
            {
                // Hover on glass: BorderStrongColor above plus a faint accent halo.
                style.ShadowColor = new Color(AccentColor, 0.35f);
                style.ShadowSize = 8;
                style.ShadowOffset = Vector2.Zero;
            }
            else
            {
                style.ShadowColor = GlowColor;
                style.ShadowSize = 0;
                style.ShadowOffset = new Vector2(0, 2);
            }
        }
        else
        {
            style.ShadowSize = 0;
        }

        return style;
    }

    /// <summary>
    /// Connects mouse_entered/mouse_exited on a Button to tint all child
    /// Labels and GlyphIcons between normal and hover colors.
    /// Fixes the issue where Button.font_hover_color only affects Button.Text
    /// but not custom child nodes.
    /// </summary>
    private static void SetupChildHoverTint(Button button, Color normalColor, Color hoverColor)
    {
        button.Connect(Control.SignalName.MouseEntered, Callable.From(() =>
        {
            if (!button.Disabled)
                TintButtonChildrenRecursive(button, hoverColor);
        }));
        button.Connect(Control.SignalName.MouseExited, Callable.From(() =>
            TintButtonChildrenRecursive(button, normalColor)));
    }

    /// <summary>
    /// Shifts a FullRect-anchored content host to follow the CreatePixelPressStyle
    /// expand-margin animation on hover (depth=1) and press (depth=maxShadow).
    /// Without this, child icons/labels stay fixed while the background sinks.
    /// </summary>
    private static void SetupPressShift(Button button, Control contentHost, int maxShadow)
    {
        if (!Shape.PressDepth)
        {
            // Themed looks do not sink into a hard shadow, so the content must not shift either.
            return;
        }

        bool hovering = false;
        button.Connect(Control.SignalName.MouseEntered, Callable.From(() =>
        {
            hovering = true;
            if (!button.ButtonPressed)
                ApplyContentShift(contentHost, 1);
        }));
        button.Connect(Control.SignalName.MouseExited, Callable.From(() =>
        {
            hovering = false;
            if (!button.ButtonPressed)
                ApplyContentShift(contentHost, 0);
        }));
        button.Connect(BaseButton.SignalName.ButtonDown, Callable.From(() =>
            ApplyContentShift(contentHost, maxShadow)));
        button.Connect(BaseButton.SignalName.ButtonUp, Callable.From(() =>
            ApplyContentShift(contentHost, hovering ? 1 : 0)));
    }

    private static void ApplyContentShift(Control host, int depth)
    {
        if (!Shape.PressDepth)
        {
            return;
        }

        host.OffsetLeft = depth;
        host.OffsetTop = depth;
        host.OffsetRight = depth;
        host.OffsetBottom = depth;
    }

    private static void TintButtonChildrenRecursive(Node node, Color color)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is Label label)
            {
                label.AddThemeColorOverride("font_color", color);
            }
            else if (child is GlyphIcon icon)
            {
                // GlyphColor is init-only; use SelfModulate to tint at runtime.
                // GlyphIcon draws a white texture tinted by GlyphColor in _Draw().
                // SelfModulate multiplies on top, so we compute the ratio.
                Color original = icon.GlyphColor;
                icon.SelfModulate = new Color(
                    original.R > 0.01f ? color.R / original.R : color.R,
                    original.G > 0.01f ? color.G / original.G : color.G,
                    original.B > 0.01f ? color.B / original.B : color.B,
                    1f);
            }

            TintButtonChildrenRecursive(child, color);
        }
    }

    /// <summary>Legacy compatibility shim.</summary>
    private static StyleBoxFlat CreatePanelStyle(Color background, Color border, int radius, int borderWidth, int padding, int shadowSize = 0, Color? shadowColor = null)
    {
        return CreatePixelStyle(background, border, borderWidth: borderWidth, padding: padding, shadowSize: shadowSize);
    }

    private static Label CreateTitleLabel(string text, int size)
    {
        Label label = new()
        {
            Text = UiText(text),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        label.AddThemeColorOverride("font_color", TextStrongColor);
        label.AddThemeFontSizeOverride("font_size", size);
        return label;
    }

    private static Label CreateSectionLabel(string text)
    {
        Label label = new()
        {
            Text = UiText(text)
        };
        label.AddThemeColorOverride("font_color", AccentColor);
        label.AddThemeFontSizeOverride("font_size", 18);
        return label;
    }

    private static Control CreateSectionHeader(string text, GlyphIconKind iconKind)
    {
        HBoxContainer row = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        row.AddThemeConstantOverride("separation", 8);

        row.AddChild(new GlyphIcon
        {
            Kind = iconKind,
            GlyphColor = AccentColor,
            CustomMinimumSize = new Vector2(18f, 18f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        });

        row.AddChild(CreateSectionLabel(text));
        return row;
    }

    private static Label CreateBodyLabel(string text)
    {
        Label label = new()
        {
            Text = UiText(text)
        };
        label.AddThemeColorOverride("font_color", TextStrongColor);
        label.AddThemeFontSizeOverride("font_size", 16);
        return label;
    }

    private static void ApplyButtonStyle(Button button, bool primary, bool danger)
    {
        if (Shape.Glass && primary)
        {
            ApplyGlassPrimaryButtonStyle(button);
            return;
        }

        Color normalBg = primary ? AccentColor
            : danger ? new Color(DangerColor, 0.9f)
            : CardColor;
        Color hoverBg = primary ? AccentBrightColor
            : danger ? DangerHoverColor
            : HoverBgColor;
        Color pressedBg = primary ? new Color(AccentColor, 0.85f)
            : danger ? new Color(DangerHoverColor, 0.85f)
            : PressedBgColor;
        Color border = danger ? DangerColor : BorderColor;

        // Physical press: content shifts toward shadow → depth 0/1/3
        button.AddThemeStyleboxOverride("normal", CreatePixelPressStyle(normalBg, border, 2, 14, 3, 0));
        button.AddThemeStyleboxOverride("hover", CreatePixelPressStyle(hoverBg, border, 2, 14, 3, 1));
        button.AddThemeStyleboxOverride("pressed", CreatePixelPressStyle(pressedBg, border, 2, 14, 3, 3));
        button.AddThemeStyleboxOverride("disabled", CreatePixelStyle(WithAlpha(normalBg, 0.45f), WithAlpha(border, 0.4f), borderWidth: 2, padding: 14, shadowSize: 0));
        button.AddThemeStyleboxOverride("focus", CreatePixelPressStyle(hoverBg, border, 2, 14, 3, 1));
        // Primary (CREATE) keeps dark text; all others → white on hover/press
        Color normalText = primary ? PrimaryFgColor : (danger ? HoverFgColor : TextStrongColor);
        Color activeText = primary ? PrimaryFgColor : HoverFgColor;
        button.AddThemeColorOverride("font_color", normalText);
        button.AddThemeColorOverride("font_hover_color", activeText);
        button.AddThemeColorOverride("font_pressed_color", activeText);
        button.AddThemeColorOverride("font_focus_color", activeText);
        button.AddThemeColorOverride("font_disabled_color", WithAlpha(TextMutedColor, 0.65f));
        button.AddThemeFontSizeOverride("font_size", 16);
        // Tint custom child icons/labels on hover (Button.font_hover_color only affects Button.Text)
        if (!primary)
        {
            SetupChildHoverTint(button, normalText, activeText);
        }
    }

    /// <summary>
    /// 午夜玻璃 primary: the stylebox only supplies the lit outline and the accent halo; the
    /// accent→violet gradient itself is a full-rect child panel inserted *before* the icon/label
    /// host so the content still draws on top. Skipped for text-only primaries, whose
    /// <see cref="Button.Text"/> is drawn by the button itself and would end up under the fill.
    /// </summary>
    private static void ApplyGlassPrimaryButtonStyle(Button button)
    {
        StyleBoxFlat Make(float bgAlpha)
        {
            StyleBoxFlat style = CreatePixelStyle(
                new Color(AccentColor, bgAlpha),
                new Color(AccentBrightColor, 0.6f),
                borderWidth: 2,
                padding: 14,
                shadowSize: 0);
            style.ShadowColor = new Color(AccentColor, 0.40f);
            style.ShadowSize = 8;
            style.ShadowOffset = Vector2.Zero;
            return style;
        }

        button.AddThemeStyleboxOverride("normal", Make(0.20f));
        button.AddThemeStyleboxOverride("hover", Make(0.20f));
        button.AddThemeStyleboxOverride("pressed", Make(0.20f));
        button.AddThemeStyleboxOverride("focus", Make(0.20f));
        button.AddThemeStyleboxOverride("disabled", CreatePixelStyle(
            new Color(AccentColor, 0.10f),
            new Color(AccentBrightColor, 0.30f),
            borderWidth: 2,
            padding: 14,
            shadowSize: 0));
        button.AddThemeColorOverride("font_color", PrimaryFgColor);
        button.AddThemeColorOverride("font_hover_color", PrimaryFgColor);
        button.AddThemeColorOverride("font_pressed_color", PrimaryFgColor);
        button.AddThemeColorOverride("font_focus_color", PrimaryFgColor);
        button.AddThemeColorOverride("font_disabled_color", WithAlpha(TextMutedColor, 0.65f));
        button.AddThemeFontSizeOverride("font_size", 16);

        if (!string.IsNullOrEmpty(button.Text))
        {
            return;
        }

        PixelBorderPanel fill = new()
        {
            BgColor = AccentColor,
            GlassTintBottom = AccentSecondaryColor,
            PixelBorderColor = new Color(1f, 1f, 1f, 0.25f),
            PixelBorderWidth = 2,
            ShadowPixelOffset = 0,
            Padding = 0,
            GlassOpaque = true,
            GlassGlowSize = 0,
            GlassHighlight = 0.16f,
            MouseFilter = MouseFilterEnum.Ignore
        };
        fill.SetAnchorsPreset(LayoutPreset.FullRect);
        button.AddChild(fill);

        bool hovered = false;
        void RefreshFill()
        {
            Color target = button.Disabled
                ? new Color(1f, 1f, 1f, 0.45f)
                : hovered ? new Color(1.12f, 1.12f, 1.12f) : Colors.White;
            if (fill.Modulate != target)
            {
                fill.Modulate = target;
            }
        }

        button.Connect(Control.SignalName.MouseEntered, Callable.From(() => { hovered = true; RefreshFill(); }));
        button.Connect(Control.SignalName.MouseExited, Callable.From(() => { hovered = false; RefreshFill(); }));
        // Disabled has no signal; the button redraws when it flips, so follow its draw pass.
        button.Connect(CanvasItem.SignalName.Draw, Callable.From(RefreshFill));
    }

    private static void ApplyToolbarButtonStyle(Button button, bool accent, bool iconOnly)
    {
        int pad = iconOnly ? 10 : 14;
        Color bg = SecondaryColor;
        Color hoverBg = HoverBgColor;
        Color pressedBg = PressedBgColor;

        // Physical press animation
        button.AddThemeStyleboxOverride("normal", CreatePixelPressStyle(bg, BorderColor, 2, pad, 3, 0));
        button.AddThemeStyleboxOverride("hover", CreatePixelPressStyle(hoverBg, BorderColor, 2, pad, 3, 1));
        button.AddThemeStyleboxOverride("pressed", CreatePixelPressStyle(pressedBg, BorderColor, 2, pad, 3, 3));
        button.AddThemeStyleboxOverride("disabled", CreatePixelStyle(WithAlpha(bg, 0.45f), WithAlpha(BorderColor, 0.4f), borderWidth: 2, padding: pad, shadowSize: 0));
        button.AddThemeStyleboxOverride("focus", CreatePixelPressStyle(hoverBg, BorderColor, 2, pad, 3, 1));
        button.AddThemeColorOverride("font_color", TextStrongColor);
        button.AddThemeColorOverride("font_hover_color", HoverFgColor);
        button.AddThemeColorOverride("font_pressed_color", HoverFgColor);
        button.AddThemeColorOverride("font_focus_color", HoverFgColor);
        button.AddThemeColorOverride("font_disabled_color", WithAlpha(TextMutedColor, 0.65f));
        button.AddThemeFontSizeOverride("font_size", iconOnly ? 18 : 15);
        // Tint child icons/labels to the hover foreground
        SetupChildHoverTint(button, TextStrongColor, HoverFgColor);
    }

    private static void ApplyDestructiveToolbarButtonStyle(Button button)
    {
        int pad = 10;
        if (Shape.Glass)
        {
            // Glass: a solid red block fights the frosted surface — use a lit red outline instead.
            ApplyGlassDestructiveStyle(button, pad, fontSize: 18);
            SetupChildHoverTint(button, DangerColor, DangerColor);
            return;
        }

        Color bg = DangerColor;
        Color hoverBg = DangerHoverColor;                        // darker red on hover
        Color pressedBg = new Color(DangerHoverColor, 0.85f);    // even darker on press
        Color border = DangerHoverColor;
        Color fg = DangerFgColor;

        button.AddThemeStyleboxOverride("normal", CreatePixelPressStyle(bg, border, 2, pad, 3, 0));
        button.AddThemeStyleboxOverride("hover", CreatePixelPressStyle(hoverBg, border, 2, pad, 3, 1));
        button.AddThemeStyleboxOverride("pressed", CreatePixelPressStyle(pressedBg, border, 2, pad, 3, 3));
        button.AddThemeStyleboxOverride("disabled", CreatePixelStyle(WithAlpha(bg, 0.45f), WithAlpha(BorderColor, 0.4f), borderWidth: 2, padding: pad, shadowSize: 0));
        button.AddThemeStyleboxOverride("focus", CreatePixelPressStyle(hoverBg, border, 2, pad, 3, 1));
        button.AddThemeColorOverride("font_color", fg);
        button.AddThemeColorOverride("font_hover_color", fg);
        button.AddThemeColorOverride("font_pressed_color", fg);
        button.AddThemeColorOverride("font_focus_color", fg);
        button.AddThemeColorOverride("font_disabled_color", WithAlpha(fg, 0.65f));
        button.AddThemeFontSizeOverride("font_size", 18);
        // Icon sits on the red fill — keeps the same colour on hover
        SetupChildHoverTint(button, fg, fg);
    }

    /// <summary>
    /// Glass destructive look: translucent red wash, bright red outline and a red halo, with the
    /// glyph/text kept bright red. Shared by the header close button and the filter dialog's ✕.
    /// </summary>
    private static void ApplyGlassDestructiveStyle(Button button, int pad, int fontSize)
    {
        StyleBoxFlat Make(Color bg, Color border, bool glow)
        {
            StyleBoxFlat style = CreatePixelStyle(bg, border, borderWidth: 2, padding: pad, shadowSize: 0);
            // Plain red glass: no halo (the user explicitly does not want the close button to glow).
            _ = glow;
            style.ShadowSize = 0;
            return style;
        }

        button.AddThemeStyleboxOverride("normal", Make(new Color(DangerColor, 0.16f), new Color(DangerColor, 0.55f), true));
        button.AddThemeStyleboxOverride("hover", Make(new Color(DangerColor, 0.30f), DangerColor, true));
        button.AddThemeStyleboxOverride("pressed", Make(new Color(DangerColor, 0.45f), DangerColor, true));
        button.AddThemeStyleboxOverride("focus", Make(new Color(DangerColor, 0.30f), DangerColor, true));
        button.AddThemeStyleboxOverride("disabled", Make(new Color(DangerColor, 0.10f), new Color(DangerColor, 0.30f), false));
        button.AddThemeColorOverride("font_color", DangerColor);
        button.AddThemeColorOverride("font_hover_color", DangerColor);
        button.AddThemeColorOverride("font_pressed_color", DangerColor);
        button.AddThemeColorOverride("font_focus_color", DangerColor);
        button.AddThemeColorOverride("font_disabled_color", new Color(DangerColor, 0.55f));
        button.AddThemeFontSizeOverride("font_size", fontSize);
    }

    private static void ApplyInlineButtonStyle(Button button, bool accent)
    {
        Color bg = accent ? SecondaryColor : CardColor;
        Color hoverBg = HoverBgColor;
        Color pressedBg = PressedBgColor;

        // Physical press animation
        button.AddThemeStyleboxOverride("normal", CreatePixelPressStyle(bg, BorderColor, 2, 12, 3, 0));
        button.AddThemeStyleboxOverride("hover", CreatePixelPressStyle(hoverBg, BorderColor, 2, 12, 3, 1));
        button.AddThemeStyleboxOverride("pressed", CreatePixelPressStyle(pressedBg, BorderColor, 2, 12, 3, 3));
        button.AddThemeStyleboxOverride("disabled", CreatePixelStyle(WithAlpha(bg, 0.45f), WithAlpha(BorderColor, 0.4f), borderWidth: 2, padding: 12, shadowSize: 0));
        button.AddThemeStyleboxOverride("focus", CreatePixelPressStyle(hoverBg, BorderColor, 2, 12, 3, 1));
        button.AddThemeColorOverride("font_color", TextStrongColor);
        button.AddThemeColorOverride("font_hover_color", HoverFgColor);
        button.AddThemeColorOverride("font_pressed_color", HoverFgColor);
        button.AddThemeColorOverride("font_focus_color", HoverFgColor);
        button.AddThemeColorOverride("font_disabled_color", WithAlpha(TextMutedColor, 0.65f));
        button.AddThemeFontSizeOverride("font_size", 17);
    }

    private void UpdateRoomFilterButtons()
    {
        if (_roomFilterMenuButton != null)
        {
            ApplyFilterChipStyle(_roomFilterMenuButton, HasRoomSearchOrFilter());
            _roomFilterMenuButton.TooltipText = UiText($"当前筛选：{DescribeRoomFilterState()}");
        }

    }

    private static void ApplySearchInputStyle(LineEdit input)
    {
        input.CustomMinimumSize = new Vector2(0f, 22f);
        input.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        input.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        input.AddThemeColorOverride("font_color", TextStrongColor);
        input.AddThemeColorOverride("font_placeholder_color", new Color(TextMutedColor, 0.6f));
        input.AddThemeColorOverride("caret_color", AccentColor);
        input.AddThemeFontSizeOverride("font_size", 15);
    }

    private static void ApplyFilterChipStyle(Button button, bool active)
    {
        Color bg = active ? AccentColor : SecondaryColor;
        Color hoverBg = active ? AccentBrightColor : HoverBgColor;
        Color pressedBg = active ? new Color(AccentColor, 0.85f) : PressedBgColor;

        // Physical press animation
        button.AddThemeStyleboxOverride("normal", CreatePixelPressStyle(bg, BorderColor, 2, 10, 3, 0));
        button.AddThemeStyleboxOverride("hover", CreatePixelPressStyle(hoverBg, BorderColor, 2, 10, 3, 1));
        button.AddThemeStyleboxOverride("pressed", CreatePixelPressStyle(pressedBg, BorderColor, 2, 10, 3, 3));
        button.AddThemeStyleboxOverride("disabled", CreatePixelStyle(WithAlpha(bg, 0.45f), WithAlpha(BorderColor, 0.4f), borderWidth: 2, padding: 10, shadowSize: 0));
        button.AddThemeStyleboxOverride("focus", CreatePixelPressStyle(hoverBg, BorderColor, 2, 10, 3, 1));
        Color normalText = active ? PrimaryFgColor : TextStrongColor;
        button.AddThemeColorOverride("font_color", normalText);
        button.AddThemeColorOverride("font_hover_color", active ? PrimaryFgColor : HoverFgColor);
        button.AddThemeColorOverride("font_pressed_color", active ? PrimaryFgColor : HoverFgColor);
        button.AddThemeColorOverride("font_focus_color", active ? PrimaryFgColor : HoverFgColor);
        button.AddThemeColorOverride("font_disabled_color", WithAlpha(TextMutedColor, 0.65f));
        button.AddThemeFontSizeOverride("font_size", 15);
    }

    private static void ApplyInputStyle(LineEdit input)
    {
        input.CustomMinimumSize = new Vector2(0f, 48f);
        input.AddThemeStyleboxOverride("normal", CreatePixelStyle(InputBgColor, BorderColor, borderWidth: 2, padding: 12, shadowSize: 0));
        input.AddThemeStyleboxOverride("focus", CreatePixelStyle(CardColor, AccentColor, borderWidth: 2, padding: 12, shadowSize: 0));
        input.AddThemeColorOverride("font_color", TextStrongColor);
        input.AddThemeColorOverride("font_placeholder_color", new Color(TextMutedColor, 0.6f));
        input.AddThemeColorOverride("caret_color", AccentColor);
        input.AddThemeFontSizeOverride("font_size", 16);
    }

    private static void ApplyInputStyle(OptionButton input)
    {
        input.CustomMinimumSize = new Vector2(0f, 48f);
        input.AddThemeStyleboxOverride("normal", CreatePixelStyle(InputBgColor, BorderColor, borderWidth: 2, padding: 12, shadowSize: 0));
        input.AddThemeStyleboxOverride("hover", CreatePixelStyle(CardColor, AccentColor, borderWidth: 2, padding: 12, shadowSize: 0));
        input.AddThemeStyleboxOverride("pressed", CreatePixelStyle(CardColor, AccentColor, borderWidth: 2, padding: 12, shadowSize: 0));
        input.AddThemeStyleboxOverride("focus", CreatePixelStyle(CardColor, AccentColor, borderWidth: 2, padding: 12, shadowSize: 0));
        input.AddThemeColorOverride("font_color", TextStrongColor);
        input.AddThemeColorOverride("font_hover_color", TextStrongColor);
        input.AddThemeColorOverride("font_pressed_color", TextStrongColor);
        input.AddThemeColorOverride("font_focus_color", TextStrongColor);
        input.AddThemeColorOverride("modulate_arrow", AccentColor);
        input.AddThemeFontSizeOverride("font_size", 16);
    }

    private static void ApplyProtocolChoiceStyle(Button button, bool selected)
    {
        Color background = selected ? AccentMutedColor : InputBgColor;
        Color border = selected ? AccentColor : BorderColor;
        int borderWidth = selected ? 3 : 2;
        button.AddThemeStyleboxOverride("normal", CreatePixelPressStyle(background, border, borderWidth, 14, 3, 0));
        button.AddThemeStyleboxOverride("hover", CreatePixelPressStyle(CardColor, AccentColor, 3, 14, 3, 1));
        button.AddThemeStyleboxOverride("pressed", CreatePixelPressStyle(SecondaryColor, AccentColor, 3, 14, 3, 3));
        button.AddThemeStyleboxOverride("focus", CreatePixelPressStyle(background, AccentColor, 3, 14, 3, 1));
        button.AddThemeStyleboxOverride("disabled", CreatePixelStyle(
            WithAlpha(InputBgColor, 0.48f),
            WithAlpha(BorderColor, 0.45f),
            borderWidth: 2,
            padding: 14,
            shadowSize: 0));
        button.AddThemeColorOverride("font_color", selected ? AccentColor : TextStrongColor);
        button.AddThemeColorOverride("font_hover_color", TextStrongColor);
        button.AddThemeColorOverride("font_pressed_color", TextStrongColor);
        button.AddThemeColorOverride("font_focus_color", selected ? AccentColor : TextStrongColor);
        button.AddThemeColorOverride("font_disabled_color", WithAlpha(TextMutedColor, 0.58f));
        button.AddThemeFontSizeOverride("font_size", 17);
    }

    private static GlyphIcon AddActionStatus(HBoxContainer parent, string name, string caption)
    {
        HBoxContainer cell = new()
        {
            Name = name, Alignment = BoxContainer.AlignmentMode.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Stop
        };
        cell.AddThemeConstantOverride("separation", 5);
        parent.AddChild(cell);
        GlyphIcon icon = new()
        {
            Name = "StatusIcon", Kind = GlyphIconKind.InfoCircle, GlyphColor = TextMutedColor,
            CustomMinimumSize = new Vector2(15, 15), SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        cell.AddChild(icon);
        Label label = CreateBodyLabel(caption);
        label.AutowrapMode = TextServer.AutowrapMode.Off;
        label.MouseFilter = MouseFilterEnum.Ignore;
        label.AddThemeFontSizeOverride("font_size", 13);
        label.AddThemeColorOverride("font_color", TextMutedColor);
        cell.AddChild(label);
        return icon;
    }

    private static void UpdateAvailabilityIcon(GlyphIcon? icon, string? reason)
    {
        icon?.SetStatus(reason == null ? GlyphIconKind.Check : GlyphIconKind.Lock,
            reason == null ? SuccessColor : WarningColor, reason ?? "可用");
    }

    private void UpdateSyncStatus()
    {
        if (_refreshInFlight)
            _syncStatus?.SetStatus(GlyphIconKind.Refresh, AccentColor, "正在同步房间列表");
        else if (_consecutiveRefreshFailures > 0)
            _syncStatus?.SetStatus(GlyphIconKind.XClose, DangerColor, "房间列表同步失败");
        else if (_hasSyncedRooms)
            _syncStatus?.SetStatus(GlyphIconKind.Check, SuccessColor, "房间列表已同步");
        else
            _syncStatus?.SetStatus(GlyphIconKind.InfoCircle, TextMutedColor, "等待首次同步");
    }

    private Label CreateMetricStatusRow(VBoxContainer parent, string labelText, string valueText)
    {
        HBoxContainer row = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        row.AddThemeConstantOverride("separation", 12);
        parent.AddChild(row);

        Label label = CreateBodyLabel(labelText);
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.AddThemeColorOverride("font_color", TextMutedColor);
        label.AddThemeFontSizeOverride("font_size", 15);
        row.AddChild(label);

        HBoxContainer valueRow = new()
        {
            SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        valueRow.AddThemeConstantOverride("separation", 6);
        row.AddChild(valueRow);

        _statusHealthValueIcon = new ColorRect
        {
            Color = SuccessColor,
            CustomMinimumSize = new Vector2(12f, 12f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        valueRow.AddChild(_statusHealthValueIcon);

        Label value = CreateBodyLabel(valueText);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.AddThemeFontSizeOverride("font_size", 18);
        valueRow.AddChild(value);
        return value;
    }

    private static void ApplyPassiveMouseFilterRecursive(Node node)
    {
        if (node is LobbyAnnouncementCarousel)
        {
            return;
        }

        if (node is Control control && node is not Button && node is not LineEdit && node is not ColorRect)
        {
            control.MouseFilter = MouseFilterEnum.Ignore;
        }

        foreach (Node child in node.GetChildren())
        {
            ApplyPassiveMouseFilterRecursive(child);
        }
    }

    private static Color WithAlpha(Color color, float alpha)
    {
        return new Color(color.R, color.G, color.B, alpha);
    }

    private static void AddPanelChrome(PanelContainer panel, Color border)
    {
        Control chrome = new()
        {
            MouseFilter = MouseFilterEnum.Ignore,
            ClipContents = true
        };
        chrome.SetAnchorsPreset(LayoutPreset.FullRect);
        panel.AddChild(chrome);

        ColorRect topLine = new()
        {
            Color = WithAlpha(AccentBrightColor, 0.025f),
            MouseFilter = MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(0f, 1f)
        };
        topLine.SetAnchorsPreset(LayoutPreset.TopWide);
        chrome.AddChild(topLine);
    }

    private enum GlyphIconKind
    {
        None,
        Wifi,
        Server,
        Gear,
        Back,
        Person,
        Search,
        Nodes,
        InfoCircle,
        Plus,
        JoinArrow,
        Refresh,
        Gamepad,
        Lock,
        Globe,
        Zap,
        Users,
        Share2,
        XClose,
        Palette,
        Check
    }

    private sealed partial class GlyphIcon : Control
    {
        // ── SVG texture cache (shared across all GlyphIcon instances) ──
        // Keyed by GlyphIconKind — all icons render white strokes; color is applied via DrawTexture modulate.
        private static readonly Dictionary<GlyphIconKind, ImageTexture> SvgTextureCache = new();

        // Render resolution: 4x the 24px viewbox for crisp rendering at all display sizes.
        private const int SvgRenderSize = 96;

        public GlyphIconKind Kind { get; set; }

        public Color GlyphColor { get; set; } = Colors.White;

        public void SetStatus(GlyphIconKind kind, Color color, string description)
        {
            Control cell = GetParent<Control>();
            if (cell.TooltipText != description)
            {
                cell.TooltipText = description;
                cell.AccessibilityDescription = description;
            }
            if (Kind == kind && GlyphColor == color) return;
            Kind = kind;
            GlyphColor = color;
            QueueRedraw();
        }

        public float StrokeWidth { get; init; } = 2f;

        public GlyphIcon()
        {
            MouseFilter = MouseFilterEnum.Ignore;
        }

        public override void _Draw()
        {
            if (Kind == GlyphIconKind.None)
            {
                return;
            }

            ImageTexture? texture = GetOrCreateTexture(Kind);
            if (texture != null)
            {
                DrawTextureRect(texture, new Rect2(Vector2.Zero, Size), false, GlyphColor);
            }
        }

        private static ImageTexture? GetOrCreateTexture(GlyphIconKind kind)
        {
            if (SvgTextureCache.TryGetValue(kind, out ImageTexture? cached))
            {
                return cached;
            }

            string? svgData = GetSvgForKind(kind);
            if (svgData == null)
            {
                return null;
            }

            // Replace stroke color with white so modulate tinting works correctly.
            // White (#FFFFFF) * modulate color = desired color.
            svgData = svgData.Replace("stroke=\"currentColor\"", "stroke=\"#FFFFFF\"");
            svgData = svgData.Replace("fill=\"currentColor\"", "fill=\"#FFFFFF\"");

            Image image = new();
            float scale = SvgRenderSize / 24f;
            Error err = image.LoadSvgFromString(svgData, scale);
            if (err != Error.Ok)
            {
                GD.PrintErr($"sts2_lan_connect: failed to load SVG for icon {kind}: {err}");
                return null;
            }

            ImageTexture texture = ImageTexture.CreateFromImage(image);
            SvgTextureCache[kind] = texture;
            return texture;
        }

        private static string? GetSvgForKind(GlyphIconKind kind) => kind switch
        {
            GlyphIconKind.Wifi => SvgWifi,
            GlyphIconKind.Server => SvgServer,
            GlyphIconKind.Gear => SvgGear,
            GlyphIconKind.Back => SvgBack,
            GlyphIconKind.Person => SvgPerson,
            GlyphIconKind.Search => SvgSearch,
            GlyphIconKind.Nodes => SvgNodes,
            GlyphIconKind.InfoCircle => SvgInfoCircle,
            GlyphIconKind.Plus => SvgPlus,
            GlyphIconKind.JoinArrow => SvgJoinArrow,
            GlyphIconKind.Refresh => SvgRefresh,
            GlyphIconKind.Gamepad => SvgGamepad,
            GlyphIconKind.Lock => SvgLock,
            GlyphIconKind.Globe => SvgGlobe,
            GlyphIconKind.Zap => SvgZap,
            GlyphIconKind.Users => SvgUsers,
            GlyphIconKind.Share2 => SvgShare2,
            GlyphIconKind.XClose => SvgXClose,
            GlyphIconKind.Palette => SvgPalette,
            GlyphIconKind.Check => SvgCheck,
            _ => null,
        };

        // ── Lucide icon SVG strings (24×24 viewbox, stroke-based) ──

        private const string SvgWifi = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="M12 20h.01"/>
              <path d="M2 8.82a15 15 0 0 1 20 0"/>
              <path d="M5 12.859a10 10 0 0 1 14 0"/>
              <path d="M8.5 16.429a5 5 0 0 1 7 0"/>
            </svg>
            """;

        private const string SvgServer = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <rect width="20" height="8" x="2" y="2" rx="2" ry="2"/>
              <rect width="20" height="8" x="2" y="14" rx="2" ry="2"/>
              <line x1="6" x2="6.01" y1="6" y2="6"/>
              <line x1="6" x2="6.01" y1="18" y2="18"/>
            </svg>
            """;

        private const string SvgGear = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="M9.671 4.136a2.34 2.34 0 0 1 4.659 0 2.34 2.34 0 0 0 3.319 1.915 2.34 2.34 0 0 1 2.33 4.033 2.34 2.34 0 0 0 0 3.831 2.34 2.34 0 0 1-2.33 4.033 2.34 2.34 0 0 0-3.319 1.915 2.34 2.34 0 0 1-4.659 0 2.34 2.34 0 0 0-3.32-1.915 2.34 2.34 0 0 1-2.33-4.033 2.34 2.34 0 0 0 0-3.831A2.34 2.34 0 0 1 6.35 6.051a2.34 2.34 0 0 0 3.319-1.915"/>
              <circle cx="12" cy="12" r="3"/>
            </svg>
            """;

        private const string SvgBack = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="m12 19-7-7 7-7"/>
              <path d="M19 12H5"/>
            </svg>
            """;

        private const string SvgPerson = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/>
              <circle cx="12" cy="7" r="4"/>
            </svg>
            """;

        private const string SvgSearch = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="m21 21-4.34-4.34"/>
              <circle cx="11" cy="11" r="8"/>
            </svg>
            """;

        private const string SvgNodes = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <rect x="16" y="16" width="6" height="6" rx="1"/>
              <rect x="2" y="16" width="6" height="6" rx="1"/>
              <rect x="9" y="2" width="6" height="6" rx="1"/>
              <path d="M5 16v-3a1 1 0 0 1 1-1h12a1 1 0 0 1 1 1v3"/>
              <path d="M12 12V8"/>
            </svg>
            """;

        private const string SvgInfoCircle = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <circle cx="12" cy="12" r="10"/>
              <path d="M12 16v-4"/>
              <path d="M12 8h.01"/>
            </svg>
            """;

        private const string SvgPlus = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="M5 12h14"/>
              <path d="M12 5v14"/>
            </svg>
            """;

        private const string SvgJoinArrow = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="m10 17 5-5-5-5"/>
              <path d="M15 12H3"/>
              <path d="M15 3h4a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-4"/>
            </svg>
            """;

        private const string SvgRefresh = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8"/>
              <path d="M21 3v5h-5"/>
              <path d="M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16"/>
              <path d="M8 16H3v5"/>
            </svg>
            """;

        private const string SvgGamepad = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <line x1="6" x2="10" y1="11" y2="11"/>
              <line x1="8" x2="8" y1="9" y2="13"/>
              <line x1="15" x2="15.01" y1="12" y2="12"/>
              <line x1="18" x2="18.01" y1="10" y2="10"/>
              <path d="M17.32 5H6.68a4 4 0 0 0-3.978 3.59c-.006.052-.01.101-.017.152C2.604 9.416 2 14.456 2 16a3 3 0 0 0 3 3c1 0 1.5-.5 2-1l1.414-1.414A2 2 0 0 1 9.828 16h4.344a2 2 0 0 1 1.414.586L17 18c.5.5 1 1 2 1a3 3 0 0 0 3-3c0-1.545-.604-6.584-.685-7.258-.007-.05-.011-.1-.017-.151A4 4 0 0 0 17.32 5z"/>
            </svg>
            """;

        private const string SvgLock = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <rect width="18" height="11" x="3" y="11" rx="2" ry="2"/>
              <path d="M7 11V7a5 5 0 0 1 10 0v4"/>
            </svg>
            """;

        private const string SvgGlobe = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <circle cx="12" cy="12" r="10"/>
              <path d="M12 2a14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0-20"/>
              <path d="M2 12h20"/>
            </svg>
            """;

        private const string SvgZap = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="M4 14a1 1 0 0 1-.78-1.63l9.9-10.2a.5.5 0 0 1 .86.46l-1.92 6.02A1 1 0 0 0 13 10h7a1 1 0 0 1 .78 1.63l-9.9 10.2a.5.5 0 0 1-.86-.46l1.92-6.02A1 1 0 0 0 11 14z"/>
            </svg>
            """;

        private const string SvgUsers = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/>
              <path d="M16 3.128a4 4 0 0 1 0 7.744"/>
              <path d="M22 21v-2a4 4 0 0 0-3-3.87"/>
              <circle cx="9" cy="7" r="4"/>
            </svg>
            """;

        private const string SvgShare2 = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <circle cx="18" cy="5" r="3"/>
              <circle cx="6" cy="12" r="3"/>
              <circle cx="18" cy="19" r="3"/>
              <line x1="8.59" x2="15.42" y1="13.51" y2="17.49"/>
              <line x1="15.41" x2="8.59" y1="6.51" y2="10.49"/>
            </svg>
            """;

        private const string SvgPalette = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22a1 1 0 0 1 0-20 10 9 0 0 1 10 9 5 5 0 0 1-5 5h-2.25a1.75 1.75 0 0 0-1.4 2.8l.3.4a1.75 1.75 0 0 1-1.4 2.8z"/><circle cx="13.5" cy="6.5" r=".5" fill="currentColor"/><circle cx="17.5" cy="10.5" r=".5" fill="currentColor"/><circle cx="6.5" cy="12.5" r=".5" fill="currentColor"/><circle cx="8.5" cy="7.5" r=".5" fill="currentColor"/></svg>
            """;

        private const string SvgCheck = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <path d="M20 6 9 17l-5-5"/>
            </svg>
            """;

        private const string SvgXClose = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round">
              <path d="M18 6 6 18"/>
              <path d="m6 6 12 12"/>
            </svg>
            """;
    }

    private sealed partial class RoomStateGlyph : Control
    {
        private static ImageTexture? _lockedTexture;
        private static ImageTexture? _unlockedTexture;
        private const int RenderSize = 96;

        public Color GlyphColor { get; init; } = Colors.White;

        public bool Unlocked { get; init; } = true;

        public RoomStateGlyph()
        {
            CustomMinimumSize = new Vector2(30f, 30f);
            MouseFilter = MouseFilterEnum.Ignore;
        }

        public override void _Draw()
        {
            ImageTexture? texture = GetOrCreateTexture(Unlocked);
            if (texture != null)
            {
                DrawTextureRect(texture, new Rect2(Vector2.Zero, Size), false, GlyphColor);
            }
        }

        private static ImageTexture? GetOrCreateTexture(bool unlocked)
        {
            ref ImageTexture? cached = ref (unlocked ? ref _unlockedTexture : ref _lockedTexture);
            if (cached != null)
            {
                return cached;
            }

            string svgData = (unlocked ? SvgLockOpen : SvgLockClosed).Replace("stroke=\"currentColor\"", "stroke=\"#FFFFFF\"");
            Image image = new();
            float scale = RenderSize / 24f;
            Error err = image.LoadSvgFromString(svgData, scale);
            if (err != Error.Ok)
            {
                return null;
            }

            cached = ImageTexture.CreateFromImage(image);
            return cached;
        }

        private const string SvgLockClosed = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <rect width="18" height="11" x="3" y="11" rx="2" ry="2"/>
              <path d="M7 11V7a5 5 0 0 1 10 0v4"/>
            </svg>
            """;

        private const string SvgLockOpen = """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
              <rect width="18" height="11" x="3" y="11" rx="2" ry="2"/>
              <path d="M7 11V7a5 5 0 0 1 9.9-1"/>
            </svg>
            """;
    }

    /// <summary>
    /// Full-rect backdrop behind the lobby. Solid themes paint a flat colour; the night-sky theme
    /// paints a gradient with stars, a moon glow and a vignette (or a shipped background image when
    /// <c>res://assets/themes/midnight_glass_bg.png</c> is present).
    /// </summary>
    private sealed partial class LobbyBackdrop : Control
    {
        private const string NightSkyTexturePath = "res://assets/themes/midnight_glass_bg.png";
        private const int StarCount = 140;
        private const int StarSeed = 20260919;

        private static readonly Color NightTop = new(0.043f, 0.055f, 0.145f, 1f);    // #0B0E25
        private static readonly Color NightMid = new(0.082f, 0.102f, 0.271f, 1f);    // #151A45
        private static readonly Color NightTint = new(0.165f, 0.118f, 0.361f, 1f);   // #2A1E5C
        private static readonly Color NightBottom = new(0.039f, 0.051f, 0.133f, 1f); // #0A0D22
        private static readonly Color MoonGlow = new(0.81f, 0.85f, 1.00f, 1f);       // pale blue-white
        private static readonly Color MoonDisc = new(0.867f, 0.890f, 1.00f, 0.85f);  // #DDE3FF

        private Texture2D? _nightTexture;
        private bool _nightTextureProbed;

        public LobbyBackdrop()
        {
            MouseFilter = MouseFilterEnum.Stop;
            ClipContents = true;
        }

        public override void _Ready()
        {
            base._Ready();
            SetAnchorsPreset(LayoutPreset.FullRect);
            Connect(Control.SignalName.Resized, Callable.From(QueueRedraw));
        }

        public override void _Draw()
        {
            float w = Size.X;
            float h = Size.Y;
            if (w <= 0f || h <= 0f)
            {
                return;
            }

            if (LobbyTheme.Backdrop != LanConnectLobbyBackdropKind.NightSky)
            {
                DrawRect(new Rect2(0f, 0f, w, h), BackdropColor);
                return;
            }

            DrawNightGradient(w, h);

            Texture2D? texture = ResolveNightTexture();
            if (texture != null)
            {
                DrawCoveringTexture(texture, w, h);
            }
            else
            {
                DrawStars(w, h);
                DrawMoon(w, h);
            }

            DrawVignette(w, h);
        }

        private void DrawNightGradient(float w, float h)
        {
            // #0B0E25 → #151A45 (40%) → purple-tinted band (55%) → #0A0D22
            Color band55 = NightMid.Lerp(NightBottom, 0.25f).Lerp(NightTint, 0.30f);
            (float Stop, Color Color)[] stops =
            [
                (0f, NightTop),
                (0.40f, NightMid),
                (0.55f, band55),
                (1f, NightBottom)
            ];

            for (int i = 0; i < stops.Length - 1; i++)
            {
                float y0 = stops[i].Stop * h;
                float y1 = stops[i + 1].Stop * h;
                DrawPolygon(
                    [new Vector2(0f, y0), new Vector2(w, y0), new Vector2(w, y1), new Vector2(0f, y1)],
                    [stops[i].Color, stops[i].Color, stops[i + 1].Color, stops[i + 1].Color]);
            }
        }

        private void DrawStars(float w, float h)
        {
            Random random = new(StarSeed);
            float maxY = h * 0.75f;
            for (int i = 0; i < StarCount; i++)
            {
                float x = (float)random.NextDouble() * w;
                float y = (float)random.NextDouble() * maxY;
                float size = 1f + (float)random.NextDouble() * 1.6f;
                float alpha = 0.35f + (float)random.NextDouble() * 0.6f;
                Color tint = new(0.88f, 0.92f, 1f, alpha);
                DrawCircle(new Vector2(x, y), size, tint);
                if (i % 9 == 0)
                {
                    // A few brighter stars get a soft halo so the sky reads as depth, not noise.
                    DrawCircle(new Vector2(x, y), size * 2.6f, new Color(0.75f, 0.82f, 1f, alpha * 0.18f));
                }
            }
        }

        private void DrawMoon(float w, float h)
        {
            Vector2 centre = new(w * 0.88f, h * 0.22f);
            for (int i = 0; i < 8; i++)
            {
                float t = i / 7f;
                float radius = Mathf.Lerp(140f, 38f, t);
                float alpha = Mathf.Lerp(0.03f, 0.16f, t);
                DrawCircle(centre, radius, new Color(MoonGlow, alpha));
            }

            DrawCircle(centre, 30f, MoonDisc);
        }

        private void DrawVignette(float w, float h)
        {
            float bandX = w * 0.22f;
            float bandY = h * 0.22f;
            Color dark = new(0f, 0f, 0f, 0.38f);
            Color clear = new(0f, 0f, 0f, 0f);

            // left → right
            DrawPolygon(
                [new Vector2(0f, 0f), new Vector2(bandX, 0f), new Vector2(bandX, h), new Vector2(0f, h)],
                [dark, clear, clear, dark]);
            DrawPolygon(
                [new Vector2(w - bandX, 0f), new Vector2(w, 0f), new Vector2(w, h), new Vector2(w - bandX, h)],
                [clear, dark, dark, clear]);
            DrawPolygon(
                [new Vector2(0f, 0f), new Vector2(w, 0f), new Vector2(w, bandY), new Vector2(0f, bandY)],
                [dark, dark, clear, clear]);
            DrawPolygon(
                [new Vector2(0f, h - bandY), new Vector2(w, h - bandY), new Vector2(w, h), new Vector2(0f, h)],
                [clear, clear, dark, dark]);
        }

        private void DrawCoveringTexture(Texture2D texture, float w, float h)
        {
            Vector2 source = texture.GetSize();
            if (source.X <= 0f || source.Y <= 0f)
            {
                return;
            }

            float scale = Math.Max(w / source.X, h / source.Y);
            Vector2 target = source * scale;
            Vector2 origin = new((w - target.X) * 0.5f, (h - target.Y) * 0.5f);
            DrawTextureRect(texture, new Rect2(origin, target), false);
        }

        private Texture2D? ResolveNightTexture()
        {
            if (_nightTextureProbed)
            {
                return _nightTexture;
            }

            _nightTextureProbed = true;
            // The mod pck is packed from raw files (no .import metadata), so ResourceLoader
            // cannot import the PNG. Read the bytes through FileAccess (works for res:// inside
            // the mounted pck and for a loose file in the mod directory during development).
            string? assetsOverride = System.Environment.GetEnvironmentVariable("STS2_LAN_THEME_ASSETS_DIR");
            foreach (string candidate in new[]
                     {
                         NightSkyTexturePath,
                         System.IO.Path.Combine(LanConnectPaths.ResolveModDirectory(), "assets", "themes", "midnight_glass_bg.png"),
                         string.IsNullOrWhiteSpace(assetsOverride) ? string.Empty : System.IO.Path.Combine(assetsOverride, "midnight_glass_bg.png")
                     })
            {
                try
                {
                    if (string.IsNullOrEmpty(candidate) || !Godot.FileAccess.FileExists(candidate))
                    {
                        continue;
                    }

                    byte[] bytes = Godot.FileAccess.GetFileAsBytes(candidate);
                    if (bytes.Length == 0)
                    {
                        continue;
                    }

                    Image image = new();
                    Error err = candidate.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || candidate.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                        ? image.LoadJpgFromBuffer(bytes)
                        : image.LoadPngFromBuffer(bytes);
                    if (err != Error.Ok)
                    {
                        GD.PrintErr($"sts2_lan_connect overlay: night sky texture decode failed ({candidate}): {err}");
                        continue;
                    }

                    _nightTexture = ImageTexture.CreateFromImage(image);
                    GD.Print($"sts2_lan_connect overlay: night sky texture loaded from {candidate}");
                    break;
                }
                catch (Exception ex)
                {
                    GD.PrintErr($"sts2_lan_connect overlay: night sky texture load failed ({candidate}): {ex.Message}");
                    _nightTexture = null;
                }
            }

            return _nightTexture;
        }
    }

    /// <summary>
    /// Custom PanelContainer that draws pixel-art borders with hard-edged offset shadows,
    /// matching CSS box-shadow: Npx Npx 0 0 (no blur).
    /// Replaces StyleBoxFlat which only supports blurred shadows.
    /// </summary>
    /// <summary>
    /// Shared frosted-glass canvas shader. Samples the screen texture through mipmaps for a cheap
    /// blur, tints it with a vertical gradient, adds an inner top highlight, a 1px gradient border
    /// and a soft outer glow. The panel draws an over-sized white quad so the glow can extend past
    /// its own rect; the shader maps UV back into panel pixels.
    /// </summary>
    private static class LobbyGlass
    {
        private static Shader? _shader;
        private static ImageTexture? _white;

        public static Shader Shader => _shader ??= new Shader { Code = ShaderCode };

        public static ImageTexture White
        {
            get
            {
                if (_white == null)
                {
                    Image image = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
                    image.Fill(Colors.White);
                    _white = ImageTexture.CreateFromImage(image);
                }

                return _white;
            }
        }

        private const string ShaderCode = """
            shader_type canvas_item;
            render_mode blend_mix;

            // iOS-style glass: a thin bright rim, a faint inner refraction band just inside the
            // rim, a soft outer ring of light, and a lightly tinted, barely blurred fill.
            uniform sampler2D screen_tex : hint_screen_texture, filter_linear_mipmap, repeat_disable;
            uniform vec2 rect_size = vec2(200.0, 100.0);
            uniform float corner_radius = 12.0;
            uniform float border_width = 1.0;
            uniform float blur_lod = 1.0;
            uniform float glow_size = 6.0;
            uniform float inner_glow_size = 10.0;
            uniform float highlight_strength = 0.05;
            uniform float opaque = 0.0;
            uniform vec4 tint_top : source_color = vec4(0.05, 0.07, 0.19, 0.34);
            uniform vec4 tint_bottom : source_color = vec4(0.05, 0.07, 0.19, 0.34);
            uniform vec4 border_color : source_color = vec4(0.66, 0.74, 1.0, 0.55);
            uniform vec4 glow_color : source_color = vec4(0.50, 0.60, 1.0, 0.35);

            float sd_round_rect(vec2 p, vec2 half_size, float r) {
                vec2 q = abs(p) - half_size + vec2(r);
                return length(max(q, vec2(0.0))) + min(max(q.x, q.y), 0.0) - r;
            }

            void fragment() {
                vec2 quad = rect_size + vec2(2.0 * glow_size);
                vec2 px = UV * quad - vec2(glow_size);
                vec2 half_size = rect_size * 0.5;
                float r = min(corner_radius, min(half_size.x, half_size.y));
                float d = sd_round_rect(px - half_size, half_size, r);
                vec2 local = clamp(px / rect_size, 0.0, 1.0);

                float inside = 1.0 - smoothstep(-0.75, 0.75, d);

                // fill: what is behind, lightly softened, plus a faint tint
                vec3 behind = textureLod(screen_tex, SCREEN_UV, blur_lod).rgb;
                vec4 tint = mix(tint_top, tint_bottom, local.y);
                float tint_a = mix(tint.a, 1.0, opaque);
                vec3 fill = mix(behind, tint.rgb, tint_a);

                // very soft top light so the pane reads as a lit sheet, not a flat block
                fill += vec3((1.0 - smoothstep(0.0, 0.5, local.y)) * highlight_strength);

                // inner refraction band: brightens the first few px inside the rim
                float band = 1.0 - smoothstep(0.0, inner_glow_size, -d);
                band *= band;
                fill += border_color.rgb * band * border_color.a * 0.28;

                // the rim itself: crisp, brightest at the top, still visible at the bottom
                float ring = 1.0 - smoothstep(border_width - 0.5, border_width + 0.75, -d);
                ring *= inside;
                float ring_a = border_color.a * mix(1.0, 0.62, local.y);
                fill = mix(fill, border_color.rgb, ring * ring_a);
                float fill_a = mix(max(tint_a + band * 0.12, ring * ring_a), 1.0, opaque);

                // outer ring of light hugging the rim
                float glow = 0.0;
                if (glow_size > 0.5) {
                    float t = clamp(d / glow_size, 0.0, 1.0);
                    glow = pow(1.0 - t, 2.2) * glow_color.a * (1.0 - inside);
                }

                vec3 col = mix(glow_color.rgb, fill, inside);
                float alpha = inside * fill_a + glow;
                COLOR = vec4(col, alpha);
            }
            """;
    }

    private sealed partial class PixelBorderPanel : PanelContainer
    {
        public Color BgColor { get; set; } = CardColor;
        public Color PixelBorderColor { get; set; } = BorderColor;
        public int PixelBorderWidth { get; set; } = 3;
        public int ShadowPixelOffset { get; set; } = 4;
        public bool DrawInsetBevel { get; set; } = true;
        public int Padding { get; set; } = 18;

        // ── glass-only knobs (ignored unless Shape.Glass) ──
        /// <summary>Second tint colour for the bottom edge; null = derive from BgColor.</summary>
        public Color? GlassTintBottom { get; set; }
        /// <summary>Outer glow colour; null = theme GlowColor.</summary>
        public Color? GlassGlow { get; set; }
        /// <summary>Outer ring-of-light radius in px (0 = none).</summary>
        public int GlassGlowSize { get; set; } = 6;
        /// <summary>Strength of the soft top light (0–0.2 is sensible).</summary>
        public float GlassHighlight { get; set; } = 0.05f;
        /// <summary>Width of the inner refraction band just inside the rim.</summary>
        public int GlassInnerGlowSize { get; set; } = 10;
        /// <summary>When true the tint is opaque (gradient badge / primary button surface), no blur.</summary>
        public bool GlassOpaque { get; set; }
        /// <summary>Lift applied while hovered (border/tint brighten).</summary>
        public bool GlassHoverable { get; set; }

        private ShaderMaterial? _glassMaterial;
        private bool _hovered;

        /// <summary>True when the active theme draws this panel with a StyleBox instead of _Draw().</summary>
        private static bool UsesStyleBox => !Shape.Glass && (Shape.CornerRadius > 0 || !Shape.InsetBevel);

        private static bool UsesGlass => Shape.Glass;

        public PixelBorderPanel()
        {
            ClipContents = false;
        }

        /// <summary>Re-applies glass uniforms after a property change (e.g. selection).</summary>
        public void RefreshGlass()
        {
            if (_glassMaterial != null)
            {
                ApplyGlassUniforms();
                QueueRedraw();
            }
        }

        public override void _Ready()
        {
            base._Ready();
            if (UsesGlass)
            {
                StyleBoxEmpty glassPad = new()
                {
                    ContentMarginLeft = Padding,
                    ContentMarginTop = Padding,
                    ContentMarginRight = Padding,
                    ContentMarginBottom = Padding
                };
                AddThemeStyleboxOverride("panel", glassPad);
                _glassMaterial = new ShaderMaterial { Shader = LobbyGlass.Shader };
                Material = _glassMaterial;
                ApplyGlassUniforms();
                Connect(Control.SignalName.Resized, Callable.From(() =>
                {
                    _glassMaterial?.SetShaderParameter("rect_size", Size);
                    QueueRedraw();
                }));
                if (GlassHoverable)
                {
                    Connect(Control.SignalName.MouseEntered, Callable.From(() => { _hovered = true; RefreshGlass(); }));
                    Connect(Control.SignalName.MouseExited, Callable.From(() => { _hovered = false; RefreshGlass(); }));
                }

                return;
            }

            if (UsesStyleBox)
            {
                // Themed looks (rounded / flat / glass) draw through StyleBoxFlat so they get
                // corner radii, soft glow and translucent fills that _Draw() cannot express.
                AddThemeStyleboxOverride("panel", CreatePixelStyle(
                    BgColor,
                    PixelBorderColor,
                    borderWidth: PixelBorderWidth,
                    padding: Padding,
                    shadowSize: ShadowPixelOffset));
                return;
            }

            // Use a transparent StyleBox with padding only — all visuals come from _Draw()
            StyleBoxEmpty padStyle = new()
            {
                ContentMarginLeft = Padding,
                ContentMarginTop = Padding,
                ContentMarginRight = Padding,
                ContentMarginBottom = Padding
            };
            AddThemeStyleboxOverride("panel", padStyle);
        }

        private void ApplyGlassUniforms()
        {
            if (_glassMaterial == null)
            {
                return;
            }

            Color top = BgColor;
            Color bottom = GlassTintBottom ?? BgColor;
            Color border = PixelBorderColor;
            Color glow = GlassGlow ?? GlowColor;
            float highlight = GlassHighlight;
            if (_hovered)
            {
                top = new Color(Math.Min(1f, top.R + 0.05f), Math.Min(1f, top.G + 0.05f), Math.Min(1f, top.B + 0.08f), top.A);
                border = new Color(border.R, border.G, border.B, Math.Min(1f, border.A + 0.35f));
                glow = new Color(glow.R, glow.G, glow.B, Math.Min(1f, glow.A + 0.15f));
                highlight += 0.05f;
            }

            _glassMaterial.SetShaderParameter("rect_size", Size);
            _glassMaterial.SetShaderParameter("corner_radius", (float)Shape.CornerRadius);
            _glassMaterial.SetShaderParameter("border_width", (float)Math.Max(1, PixelBorderWidth >= 3 ? Shape.PanelBorderWidth : Shape.ControlBorderWidth));
            _glassMaterial.SetShaderParameter("blur_lod", GlassOpaque ? 0f : Shape.GlassBlurLod);
            _glassMaterial.SetShaderParameter("tint_top", top);
            _glassMaterial.SetShaderParameter("tint_bottom", bottom);
            _glassMaterial.SetShaderParameter("border_color", border);
            _glassMaterial.SetShaderParameter("glow_color", glow);
            _glassMaterial.SetShaderParameter("glow_size", (float)GlassGlowSize);
            _glassMaterial.SetShaderParameter("inner_glow_size", (float)GlassInnerGlowSize);
            _glassMaterial.SetShaderParameter("highlight_strength", highlight);
            _glassMaterial.SetShaderParameter("opaque", GlassOpaque ? 1f : 0f);
        }

        public override void _Draw()
        {
            if (UsesGlass)
            {
                float g = GlassGlowSize;
                DrawTextureRect(LobbyGlass.White, new Rect2(-g, -g, Size.X + 2f * g, Size.Y + 2f * g), false);
                return;
            }

            if (UsesStyleBox)
            {
                return;
            }

            float w = Size.X;
            float h = Size.Y;
            int bw = PixelBorderWidth;
            int so = ShadowPixelOffset;

            // 1) Hard-edged offset shadow (drawn first, behind everything)
            if (so > 0)
            {
                DrawRect(new Rect2(so, so, w, h), PixelBorderColor);
            }

            // 2) Background fill
            DrawRect(new Rect2(0, 0, w, h), BgColor);

            // 3) Border (draw inward from edges)
            for (int i = 0; i < bw; i++)
            {
                DrawRect(new Rect2(i, i, w - 2 * i, h - 2 * i), PixelBorderColor, false, 1.0f);
            }

            // 4) Inner bevel highlights (CSS inset shadows)
            if (DrawInsetBevel)
            {
                float innerLeft = bw;
                float innerTop = bw;
                float innerRight = w - bw;
                float innerBottom = h - bw;
                Color highlight = new(1f, 1f, 1f, 0.3f);
                Color shadow = new(0f, 0f, 0f, 0.1f);

                // Top-left highlight
                DrawLine(new Vector2(innerLeft, innerTop + 1), new Vector2(innerRight, innerTop + 1), highlight, 2f);
                DrawLine(new Vector2(innerLeft + 1, innerTop), new Vector2(innerLeft + 1, innerBottom), highlight, 2f);

                // Bottom-right shadow
                DrawLine(new Vector2(innerRight - 1, innerTop), new Vector2(innerRight - 1, innerBottom), shadow, 2f);
                DrawLine(new Vector2(innerLeft, innerBottom - 1), new Vector2(innerRight, innerBottom - 1), shadow, 2f);
            }
        }
    }

    private void AnimateHealthIndicator(double delta)
    {
        if (!Visible || _healthIndicatorDot == null)
        {
            return;
        }

        _healthPulseTime = (_healthPulseTime + delta) % 2d;
        float phase = (float)(_healthPulseTime / 2d * Math.Tau);
        float wave = 0.5f * (1f + Mathf.Cos(phase));
        float opacity = 0.6f + 0.4f * wave;
        // ColorRect uses Color property directly for pulsing
        if (_healthIndicatorDot is ColorRect dotRect)
        {
            dotRect.Color = WithAlpha(_healthIndicatorDotColor, opacity);
        }
        else
        {
            _healthIndicatorDot.SelfModulate = WithAlpha(_healthIndicatorDotColor, opacity);
        }
    }

    private static string GetSuggestedRoomName()
    {
        return string.IsNullOrWhiteSpace(LanConnectConfig.LastRoomName)
            ? "新的联机房间"
            : LanConnectConfig.LastRoomName;
    }

    private static string FormatRoomName(string? roomName, int maxLength)
    {
        string value = string.IsNullOrWhiteSpace(roomName) ? "未命名房间" : roomName.Trim();
        if (maxLength < 4 || value.Length <= maxLength)
        {
            return value;
        }

        return value[..(maxLength - 3)] + "...";
    }
}

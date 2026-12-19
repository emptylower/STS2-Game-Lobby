using System;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Saves;

namespace Sts2LanConnect.Scripts;

internal readonly record struct LanConnectRoomChatOverlayTestState(
    bool PanelOpen,
    bool Pinned,
    LanConnectChatChannel SelectedChannel,
    int RoomUnread,
    int ServerUnread,
    string Draft,
    double ScrollOffset,
    double RenderedScrollOffset,
    int NewMessagesBelowCount,
    string FocusOwnerName,
    Rect2 PanelRect,
    Rect2 MessagesRect,
    Rect2 DraftRect,
    Rect2 SendRect,
    IReadOnlyList<Rect2> TabRects,
    IReadOnlyList<Rect2> RetryRects,
    Rect2 NewMessagesRect,
    Rect2 PinRect,
    IReadOnlyList<LanConnectNamedControlRect> FocusTargetRects,
    float PanelAlpha,
    float HintAlpha,
    string HintText,
    LanConnectRoomOverlayFadePhase FadePhase,
    bool TweenActive,
    bool PanelVisible,
    Rect2 HintRect,
    Rect2 ToggleRect,
    Rect2 RootRect,
    Rect2 ViewportRect);

internal sealed partial class LanConnectRoomChatOverlay : CanvasLayer
{
    private const float DefaultRightMargin = 148f;
    private const float DefaultTopMargin = 96f;
    private const float PanelWidth = 430f;
    private const float PanelHeight = 520f;
    private const float DragHoldSeconds = 0.28f;

    // Touch entry point (spec §7.6): a circular bubble, not the old 132x44 rectangular
    // "聊天" button. Diameter also feeds the corner radius (half of it) used to round its
    // stylebox -- see CreateToggleBubbleButton.
    private const float ToggleBubbleDiameter = 56f;

    // Flat translucent HUD look (room chat HUD redesign spec §5.1 / §3.2), replacing the old
    // solid panel + gold border. The panel frame itself no longer draws a border (see
    // CreatePanel call below, borderWidth: 0).
    private static readonly Color PanelColor = new(0.05f, 0.05f, 0.1f, 0.75f);
    private static readonly Color AccentColor = new(0.86f, 0.69f, 0.33f, 1f);
    private static readonly Color TextStrongColor = new(0.96f, 0.94f, 0.88f, 1f);
    private static readonly Color TextMutedColor = new(0.76f, 0.74f, 0.69f, 1f);

    private MarginContainer? _root;
    private Control? _toggleBadge;
    private Label? _toggleBadgeLabel;
    private Control? _toggleServerDot;
    private Label? _fadeHint;
    private Button? _toggleButton;
    private Control? _dragZone;
    private VBoxContainer? _panelFadeContainer;
    private PanelContainer? _panelFrame;
    private Button? _roomTab;
    private Button? _serverTab;
    private Control? _serverUnreadDot;
    private Button? _pinButton;
    private LanConnectBasicChatPanel? _chatPanel;
    private LanConnectDualChatState? _boundChat;
    private LanConnectChatChannelState? _boundChannelState;
    private LanConnectDualChatState? _testChat;
    private Func<LanConnectChatChannel, string, Task>? _testSend;
    private Func<LanConnectChatChannel, string, Task>? _testRetry;
    private Func<LanConnectRoomCombatRenderContext?>? _testCombatContextProvider;
    private LanConnectLobbyRuntime? _combatContextRuntime;
    private bool _pinned;
    private long _testMessageId;
    private bool _dragPointerDown;
    private bool _dragTriggered;
    private bool _dragging;
    private bool _dragStartedOnToggle;
    private bool _suppressNextToggle;
    private bool _dragUsesTouch;
    private int _dragTouchIndex = -1;
    private double _dragHeldSeconds;
    private Vector2 _dragPointerStart;
    private Vector2 _dragRootStart;
    private float _currentPanelWidth = PanelWidth;
    private float _currentPanelHeight = PanelHeight;
    private LanConnectRoomOverlayFadeController _fadeController =
        new(new GodotMonotonicClock());
    private Func<bool> _reducedMotionProvider = ReadReducedMotionPreference;
    private Tween? _fadeTween;
    private bool _panelHovered;
    private bool _rootHovered;
    private bool _frameHovered;
    private bool _toggleHovered;
    private bool _passivelySurfaced;
    private long _fadeActivityToken;

    // Entry-point adaptivity (room chat HUD redesign spec §7): the chat bubble and the send
    // button exist solely so touch players -- who have no keyboard fallback -- can reopen and
    // use chat. On a mouse/keyboard setup they're redundant chrome, so this tracker decides
    // which world we're in and LanConnectBasicChatPanel.SetPointerMode carries the same
    // decision to the send button.
    private LanConnectPointerModeTracker _pointerModeTracker =
        new(new GodotMonotonicClock(), DefaultPlatformPointerMode());

    internal LanConnectRoomChatOverlayTestState TestState
    {
        get
        {
            LanConnectDualChatState? chat = ResolveChat();
            LanConnectChatChannel selected = chat?.SelectedChannel ?? LanConnectChatChannel.Room;
            LanConnectChatChannelState? selectedState = chat == null
                ? null
                : selected == LanConnectChatChannel.Room ? chat.Room : chat.Server;
            LanConnectBasicChatPanelTestState panelState = _chatPanel?.TestState ?? default;
            return new LanConnectRoomChatOverlayTestState(
                chat?.RoomOverlayOpen == true,
                _pinned,
                selected,
                chat?.Room.UnreadCount ?? 0,
                chat?.Server.UnreadCount ?? 0,
                selectedState?.Draft ?? string.Empty,
                selectedState?.ScrollOffset ?? 0,
                panelState.RenderedScrollOffset,
                selectedState?.NewMessagesBelowCount ?? 0,
                panelState.FocusOwnerName,
                RectForTests(_panelFrame),
                panelState.MessagesRect,
                panelState.DraftRect,
                panelState.SendRect,
                VisibleRectsForTests(_roomTab, _serverTab),
                panelState.RetryRects,
                panelState.NewMessagesRect,
                RectForTests(_pinButton),
                FocusTargetRectsForTests(panelState),
                EffectiveAlpha(_panelFrame),
                _fadeHint?.Modulate.A ?? 0f,
                _fadeHint?.Text ?? string.Empty,
                _fadeController.Phase,
                IsFadeTweenActive(),
                _panelFrame?.Visible == true,
                RectForTests(_fadeHint),
                RectForTests(_toggleButton),
                RectForTests(_root),
                GetViewport()?.GetVisibleRect() ?? default);
        }
    }

    internal LanConnectBasicChatPanel ChatPanelForTests =>
        _chatPanel ?? throw new InvalidOperationException("The room chat panel has not been built.");

    internal LanConnectChatChannelState SelectedChannelStateForTests =>
        SelectedState(ResolveChat()) ?? throw new InvalidOperationException("The room chat state is unavailable.");

    internal bool ItemLinkCaptureBlocked =>
        _chatPanel?.DraftHasFocus == true ||
        _chatPanel?.PopupVisible == true ||
        HasBlockingModalOutsideOverlay();

    internal bool TryInsertItemAndFocus(
        LanConnectChatChannelState expectedState,
        LanConnectItemRun run)
    {
        return TryInsertEntityAndFocus(
            expectedState,
            () => _chatPanel?.CanInsertItem(expectedState) == true,
            () => _chatPanel!.TryInsertItemAndFocus(expectedState, run));
    }

    internal bool TryInsertCombatReferenceAndFocus(
        LanConnectChatChannelState expectedState,
        LanConnectCombatRun run)
    {
        return TryInsertEntityAndFocus(
            expectedState,
            () => _chatPanel?.CanInsertCombatReference(expectedState) == true,
            () => _chatPanel!.TryInsertCombatReferenceAndFocus(expectedState, run));
    }

    internal void ShowCombatRoomOnlyWarning() => _chatPanel?.ShowCombatRoomOnlyWarning();

    private bool TryInsertEntityAndFocus(
        LanConnectChatChannelState expectedState,
        Func<bool> canInsert,
        Func<bool> insert)
    {
        if (!canInsert() ||
            _panelFrame == null ||
            ResolveChat() is not { } chat)
        {
            return false;
        }

        bool frameWasVisible = _panelFrame.Visible;
        Control? previousFocus = GetViewport().GuiGetFocusOwner();
        bool committed = false;
        using LanConnectBasicChatPanel.VisibilityPublishScope visibilityScope =
            _chatPanel!.SuppressVisibilityPublishing();
        try
        {
            _panelFrame.Visible = true;
            committed = insert();
            if (!committed)
            {
                return false;
            }
            visibilityScope.Complete();

            try
            {
                ShowPanelPreservingSelection(forceBottom: false);
            }
            catch
            {
                // The draft is committed; formal UI publication is best-effort.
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
                _panelFrame.Visible = frameWasVisible;
                RestoreItemInsertFocus(previousFocus);
            }
        }
    }

    internal static void Install()
    {
        Callable.From(InstallDeferred).CallDeferred();
    }

    public override void _Ready()
    {
        Layer = 20;
        ProcessMode = ProcessModeEnum.Always;
        BuildUi();
        GetViewport().Connect(Viewport.SignalName.SizeChanged, Callable.From(ApplyViewportBounds));
        ApplyViewportBounds();
        RefreshFromSource();
    }

    public override void _Process(double delta)
    {
        UpdateDragState(delta);
        RefreshFromSource();
    }

    public override void _ExitTree()
    {
        LanConnectLobbyRuntime.Instance?.CancelReferenceMode(
            LanConnectReferenceModeExitReason.OverlayClosed);
        _chatPanel?.CloseTransientUi(restoreFocus: false);
        KillFadeTween();
    }

    public override void _UnhandledInput(InputEvent inputEvent)
    {
        if (inputEvent is not InputEventKey { Pressed: true, Echo: false } keyEvent)
        {
            return;
        }

        HandleChatKey(
            keyEvent.Keycode,
            keyEvent.ShiftPressed,
            HasBlockingModalOutsideOverlay(),
            markHandled: true);
    }

    public override void _Input(InputEvent inputEvent)
    {
        ReportPointerModeInput(inputEvent);

        if (inputEvent is InputEventKey
            {
                Pressed: true,
                Echo: false,
                Keycode: Key.Enter or Key.KpEnter
            } keyEvent)
        {
            // Route Enter before another mod can mark the viewport input as handled. The normal
            // _UnhandledInput path is too late when an accessibility or controller hook consumes
            // Enter during _Input.
            HandleChatKey(
                keyEvent.Keycode,
                keyEvent.ShiftPressed,
                HasBlockingModalOutsideOverlay(),
                markHandled: true);
        }

        if (!_dragPointerDown)
        {
            if (inputEvent is InputEventScreenTouch { Pressed: true } screenTouch &&
                TryMatchTouchDragHandle(screenTouch.Position, out bool startedOnToggle))
            {
                BeginDrag(screenTouch.Position, usesTouch: true, screenTouch.Index, startedOnToggle);
            }
            return;
        }

        switch (inputEvent)
        {
            case InputEventScreenDrag screenDrag when _dragUsesTouch && screenDrag.Index == _dragTouchIndex:
                UpdateDragPointer(screenDrag.Position, true);
                break;
            case InputEventScreenTouch touch when _dragUsesTouch && touch.Index == _dragTouchIndex:
                if (touch.Pressed)
                {
                    UpdateDragPointer(touch.Position, true);
                }
                else
                {
                    EndDrag();
                }
                break;
            case InputEventMouseMotion mouseMotion when !_dragUsesTouch:
                UpdateDragPointer(
                    GetViewportPointerPosition(mouseMotion.Position),
                    mouseMotion.ButtonMask.HasFlag(MouseButtonMask.Left));
                break;
            case InputEventMouseButton mouseButton when
                !_dragUsesTouch && mouseButton.ButtonIndex == MouseButton.Left && !mouseButton.Pressed:
                EndDrag();
                break;
        }
    }

    internal void ConfigureForTests(
        LanConnectDualChatState chat,
        Func<LanConnectChatChannel, string, Task> send,
        Func<LanConnectChatChannel, string, Task> retry)
    {
        _testChat = chat ?? throw new ArgumentNullException(nameof(chat));
        _testSend = send ?? throw new ArgumentNullException(nameof(send));
        _testRetry = retry ?? throw new ArgumentNullException(nameof(retry));
        _boundChat = null;
        _boundChannelState = null;
        RefreshFromSource();
    }

    internal void ConfigureCombatRenderingForTests(
        Func<LanConnectRoomCombatRenderContext?> contextProvider)
    {
        _testCombatContextProvider = contextProvider ??
            throw new ArgumentNullException(nameof(contextProvider));
        _combatContextRuntime = null;
        _chatPanel?.ConfigureCombatRendering(_testCombatContextProvider);
    }

    internal async Task OpenForTests()
    {
        OpenPanel();
        await RefreshForTests();
    }

    internal async Task CloseForTests()
    {
        ClosePanel();
        await RefreshForTests();
    }

    internal void SelectChannelForTests(LanConnectChatChannel channel)
    {
        SelectChannel(channel);
    }

    internal void SetDraftForTests(string draft)
    {
        LanConnectChatChannelState? state = SelectedState(ResolveChat());
        state?.SetDraft(draft);
        _chatPanel?.RefreshForTests().GetAwaiter().GetResult();
    }

    internal void SetScrollForTests(double offset, bool atBottom)
    {
        _chatPanel?.SetScrollForTests(offset, atBottom);
    }

    internal void InjectRemoteForTests(LanConnectChatChannel channel, long sequence)
    {
        LanConnectDualChatState chat = ResolveChat() ??
            throw new InvalidOperationException("Chat test state is unavailable.");
        LanConnectChatChannelState state = channel == LanConnectChatChannel.Room ? chat.Room : chat.Server;
        long id = ++_testMessageId;
        state.AppendConfirmedForTests($"test-{channel}-{id}", "Remote", $"message {id}", sequence, false);
    }

    internal async Task LeaveRoomForTests()
    {
        LanConnectDualChatState chat = ResolveChat() ??
            throw new InvalidOperationException("Chat test state is unavailable.");
        chat.LeaveRoom();
        await RefreshForTests();
    }

    internal async Task RefreshForTests()
    {
        RefreshFromSource();
        if (_chatPanel != null)
        {
            await _chatPanel.RefreshForTests();
        }
    }

    internal void RouteKeyForTests(Key key, bool shiftPressed = false, bool blockingModalVisible = false)
    {
        HandleChatKey(key, shiftPressed, blockingModalVisible, markHandled: false);
    }

    internal void FocusDraftForTests() => _chatPanel?.FocusDraft();

    internal void FocusFirstForTests() => _roomTab?.GrabFocus();

    internal void FocusToggleForTests() => _toggleButton?.GrabFocus();

    internal void ConfigureFadeForTests(
        ILanConnectMonotonicClock clock,
        Func<bool>? reducedMotionProvider = null)
    {
        KillFadeTween();
        _fadeController = new LanConnectRoomOverlayFadeController(
            clock ?? throw new ArgumentNullException(nameof(clock)));
        _reducedMotionProvider = reducedMotionProvider ?? (() => false);
        _fadeActivityToken = 0;
        SetPanelAlpha(1f);
        UpdateRoomOverlayFade(ResolveChat());
    }

    internal void SetFadeHoverForTests(bool hovered) => SetPanelHovered(hovered);

    internal void SignalFadeActivityForTests() => SignalFadeActivity();

    internal void RefreshFadeForTests() => UpdateRoomOverlayFade(ResolveChat());

    // The headless test environment's platform probe reliably resolves to Mouse (no
    // touchscreen, no "mobile" feature), which would hide the bubble/send button and turn a
    // great many existing green tests red. Production always follows the real platform probe
    // (DefaultPlatformPointerMode) -- this seam exists solely so tests can state the pointer
    // mode they actually want to exercise, the same way ConfigureFadeForTests lets a test pick
    // its own clock instead of the real one.
    internal void ConfigurePointerModeForTests(LanConnectPointerMode mode)
    {
        _pointerModeTracker = new LanConnectPointerModeTracker(new GodotMonotonicClock(), mode);
        RefreshFromSource();
    }

    private static void InstallDeferred()
    {
        if (Engine.GetMainLoop() is not SceneTree tree || tree.Root == null)
        {
            Callable.From(InstallDeferred).CallDeferred();
            return;
        }
        if (tree.Root.GetNodeOrNull<Node>(LanConnectConstants.RoomChatOverlayName) != null)
        {
            return;
        }

        tree.Root.AddChild(new LanConnectRoomChatOverlay
        {
            Name = LanConnectConstants.RoomChatOverlayName
        });
    }

    private void BuildUi()
    {
        _root = new MarginContainer
        {
            Name = "RoomChatOverlayRoot",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        LanConnectLobbyFonts.Apply(_root);
        _root.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        _root.MouseEntered += () => SetHoverPart(ref _rootHovered, true);
        _root.MouseExited += () => SetHoverPart(ref _rootHovered, false);
        AddChild(_root);
        ApplyOverlayPosition(LanConnectConfig.RoomChatOverlayOffset ?? GetDefaultOverlayOffset());

        VBoxContainer stack = new()
        {
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        stack.AddThemeConstantOverride("separation", 10);
        _root.AddChild(stack);

        HBoxContainer topRow = new()
        {
            Alignment = BoxContainer.AlignmentMode.End,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        stack.AddChild(topRow);

        _fadeHint = CreateLabel(string.Empty, 13, TextMutedColor);
        _fadeHint.Name = "RoomChatFadeHint";
        _fadeHint.CustomMinimumSize = new Vector2(180f, 44f);
        _fadeHint.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _fadeHint.HorizontalAlignment = HorizontalAlignment.Right;
        _fadeHint.VerticalAlignment = VerticalAlignment.Center;
        _fadeHint.MouseFilter = Control.MouseFilterEnum.Ignore;
        SetControlAlpha(_fadeHint, 0f);
        topRow.AddChild(_fadeHint);

        Control toggleWrap = new()
        {
            Name = "RoomChatToggleWrap",
            CustomMinimumSize = new Vector2(ToggleBubbleDiameter, ToggleBubbleDiameter),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        topRow.AddChild(toggleWrap);

        _toggleButton = CreateToggleBubbleButton(TogglePanel);
        _toggleButton.MouseEntered += () => SetHoverPart(ref _toggleHovered, true);
        _toggleButton.MouseExited += () => SetHoverPart(ref _toggleHovered, false);
        _toggleButton.Connect(Control.SignalName.GuiInput, Callable.From<InputEvent>(OnToggleDragHandleGuiInput));
        toggleWrap.AddChild(_toggleButton);

        _toggleBadge = CreateUnreadBadge("ChatToggleUnreadBadge", out _toggleBadgeLabel);
        toggleWrap.AddChild(_toggleBadge);

        // Channel (server/频道) unread indicator on the toggle bubble. Server arrivals no
        // longer reopen the panel (see MaybeSurfaceForRemoteArrival), so this plain dot is
        // the only closed-panel signal for channel messages; the numeric badge stays
        // room-only. CreateUnreadDot anchors top-right, which would collide with the
        // numeric badge, so it is re-anchored to the bubble's top-left corner here.
        _toggleServerDot = CreateUnreadDot("ChatToggleServerUnreadDot");
        _toggleServerDot.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        _toggleServerDot.OffsetLeft = 2f;
        _toggleServerDot.OffsetTop = 2f;
        _toggleServerDot.OffsetRight = 8f;
        _toggleServerDot.OffsetBottom = 8f;
        toggleWrap.AddChild(_toggleServerDot);

        // Wraps the panel frame, whose body contains the control strip that replaced the old
        // title/tab rows, so both fade together as one unit. The toggle bubble and the fade
        // hint stay outside this container: the bubble is the only way to reopen the overlay
        // on touch platforms, and the hint has its own independent alpha handling.
        _panelFadeContainer = new VBoxContainer
        {
            Name = "RoomChatPanelFadeContainer",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        stack.AddChild(_panelFadeContainer);

        _panelFrame = CreatePanel(PanelColor, Colors.Transparent, 4, 14, borderWidth: 0);
        _panelFrame.Name = "RoomChatPanelFrame";
        _panelFrame.MouseFilter = Control.MouseFilterEnum.Stop;
        _panelFrame.MouseEntered += () => SetHoverPart(ref _frameHovered, true);
        _panelFrame.MouseExited += () => SetHoverPart(ref _frameHovered, false);
        // Width is pinned; height is deliberately left at 0 (= "no override, use the
        // content's natural minimum") so the frame hugs whatever the messages plate and
        // input plate actually need instead of forcing a fixed tall box (see the messages
        // plate content-sizing fix in ApplyViewportBounds below).
        _panelFrame.CustomMinimumSize = new Vector2(PanelWidth, 0f);
        _panelFadeContainer.AddChild(_panelFrame);

        VBoxContainer body = new();
        body.AddThemeConstantOverride("separation", 10);
        _panelFrame.AddChild(body);

        // The slim control strip that replaces the old title bar + tab bar (see the room chat
        // HUD redesign spec §5.3). Channel switching now reads as highlighted-vs-dimmed text
        // rather than two fixed-width tabs, and the unread state that used to live on two
        // numeric badges collapses into a single dot on the 频道 control (§ design decision:
        // the room channel's unread is already surfaced by the toggle bubble's numeric badge,
        // so this strip only needs to expose the channel whose bubble indicator is a plain
        // dot without a count — the server/频道 channel).
        HBoxContainer strip = new() { Name = "RoomChatControlStrip" };
        strip.AddThemeConstantOverride("separation", 8);
        body.AddChild(strip);

        _roomTab = CreateStripButton("RoomChatTab", "房间", () => SelectChannel(LanConnectChatChannel.Room));
        strip.AddChild(_roomTab);

        _serverTab = CreateStripButton("ServerChatTab", "频道", () => SelectChannel(LanConnectChatChannel.Server));
        strip.AddChild(_serverTab);

        _serverUnreadDot = CreateUnreadDot("ServerUnreadDot");
        _serverTab.AddChild(_serverUnreadDot);

        // The drag handle used to live on the header HBox, whose blank space (behind the
        // title label) caught long-press input that wasn't already consumed by a button. The
        // header is gone, so this dedicated spacer plays the same role: it is the only
        // non-button surface on the strip, it expands to fill the leftover width, and it is
        // the sole node wired to OnDragHandleGuiInput. This preserves the touch long-press
        // reposition capability the redesign explicitly promises not to lose.
        Control dragZone = new()
        {
            Name = "RoomChatStripDragZone",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseDefaultCursorShape = Control.CursorShape.Drag,
            TooltipText = "长按可拖动聊天区"
        };
        dragZone.Connect(Control.SignalName.GuiInput, Callable.From<InputEvent>(OnStripDragHandleGuiInput));
        _dragZone = dragZone;
        strip.AddChild(dragZone);

        _pinButton = CreateStripButton("ChatPinButton", "固定", TogglePinned);
        _pinButton.TooltipText = "固定聊天浮层";
        _pinButton.Icon = LanConnectChatUiComposition.Icons.Get("pin", 18, TextStrongColor);
        _pinButton.ExpandIcon = true;
        strip.AddChild(_pinButton);

        Button closeButton = CreateStripButton("ChatCloseButton", "收起", ClosePanel);
        strip.AddChild(closeButton);

        _chatPanel = new LanConnectBasicChatPanel(LanConnectChatUiComposition.Icons)
        {
            Name = "RoomChatPanel",
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        body.AddChild(_chatPanel);
        RefreshCombatRenderingProvider();
        ApplyViewportBounds();
    }

    private void RefreshFromSource()
    {
        RefreshCombatRenderingProvider();
        LanConnectDualChatState? chat = ResolveChat();
        // No new input event accompanies a panel close, a drag ending, or a fade tween
        // finishing, so a Touch -> Mouse switch withheld earlier can only land here (spec
        // §7.4 / §7.5) -- this runs every frame plus whenever a test calls RefreshFromSource
        // directly, so it never needs its own call site at each of those three spots.
        _pointerModeTracker.NotifyContextChanged(CurrentPointerModeContext());
        bool hasRoom = chat?.ActiveRoomId != null;
        if (_root != null)
        {
            _root.Visible = hasRoom;
        }
        ApplyPointerModeVisibility(chat);
        if (!hasRoom || chat == null)
        {
            _chatPanel?.CloseTransientUi(restoreFocus: false);
            _chatPanel?.ReleaseDraftFocus();
            if (_panelFrame != null)
            {
                _panelFrame.Visible = false;
            }
            CancelDrag();
            _rootHovered = false;
            _frameHovered = false;
            _toggleHovered = false;
            _panelHovered = false;
            _passivelySurfaced = false;
            RefreshBadges(chat);
            ResetFadeVisual();
            return;
        }

        MaybeSurfaceForRemoteArrival(chat);

        bool serverSupported = chat.Server.Presentation != LanConnectServerChatPresentation.Unsupported;
        if (_serverTab != null)
        {
            _serverTab.Visible = serverSupported;
        }
        if (!serverSupported && chat.SelectedChannel == LanConnectChatChannel.Server)
        {
            CaptureCurrentViewState(chat);
            chat.Select(LanConnectChatChannel.Room);
        }

        if (_panelFrame != null)
        {
            _panelFrame.Visible = chat.RoomOverlayOpen;
            if (!chat.RoomOverlayOpen && _frameHovered)
            {
                SetHoverPart(ref _frameHovered, false);
            }
        }
        if (chat.RoomOverlayOpen && _root != null && !_dragging)
        {
            ApplyOverlayPosition(ClampOverlayOffset(new Vector2(_root.OffsetRight, _root.OffsetTop), includeOpenPanelHeight: true));
        }
        if (!chat.RoomOverlayOpen)
        {
            _chatPanel?.CloseTransientUi(restoreFocus: false);
            _chatPanel?.ReleaseDraftFocus();
        }
        BindSelectedChannel(chat);
        RefreshTabStyles(chat);
        RefreshBadges(chat);
        ConfigureFocusChain();
        UpdateRoomOverlayFade(chat);
    }

    private LanConnectDualChatState? ResolveChat()
    {
        if (_testChat != null)
        {
            return _testChat;
        }

        LanConnectLobbyRuntime? runtime = LanConnectLobbyRuntime.Instance;
        if (runtime == null)
        {
            return null;
        }
        try
        {
            return runtime.Chat;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private void BindSelectedChannel(LanConnectDualChatState chat)
    {
        if (_chatPanel == null)
        {
            return;
        }

        LanConnectChatChannel channel = chat.SelectedChannel;
        LanConnectChatChannelState state = channel == LanConnectChatChannel.Room ? chat.Room : chat.Server;
        if (ReferenceEquals(_boundChat, chat) && ReferenceEquals(_boundChannelState, state))
        {
            return;
        }

        if (_testSend != null)
        {
            _chatPanel.Bind(
                state,
                text => SendAsync(channel, text),
                clientMessageId => RetryAsync(channel, clientMessageId),
                HasBlockingModalOutsideOverlay);
        }
        else
        {
            _chatPanel.BindStructured(
                state,
                (content, clientMessageId) => SendAsync(channel, content, clientMessageId),
                clientMessageId => RetryAsync(channel, clientMessageId),
                HasBlockingModalOutsideOverlay);
        }
        _boundChat = chat;
        _boundChannelState = state;
        ConfigureFocusChain();
    }

    private void TogglePanel()
    {
        if (_suppressNextToggle)
        {
            _suppressNextToggle = false;
            return;
        }

        LanConnectDualChatState? chat = ResolveChat();
        if (chat?.RoomOverlayOpen == true)
        {
            ClosePanel();
        }
        else
        {
            OpenPanel();
        }
    }

    private void OpenPanel()
    {
        LanConnectDualChatState? chat = ResolveChat();
        if (chat?.ActiveRoomId == null)
        {
            return;
        }

        bool serverSelectable = chat.Server.Presentation != LanConnectServerChatPresentation.Unsupported;
        chat.OpenRoomOverlay(serverSelectable);
        SelectedState(chat)?.SetScrollState(0d, atBottom: true);
        SignalFadeActivity();
        RefreshFromSource();
    }

    private void ShowPanelPreservingSelection(bool forceBottom)
    {
        LanConnectDualChatState? chat = ResolveChat();
        if (chat?.ActiveRoomId == null)
        {
            return;
        }

        bool serverSelectable = chat.Server.Presentation != LanConnectServerChatPresentation.Unsupported;
        chat.ShowRoomOverlayPreservingSelection(serverSelectable);
        if (forceBottom)
        {
            SelectedState(chat)?.SetScrollState(0d, atBottom: true);
        }
        SignalFadeActivity();
        RefreshFromSource();
    }

    // Room chat HUD redesign regression fix: the reference mod's chat log is visible whenever
    // there are messages; ours has an explicit open/closed state that nothing used to reopen on
    // arrival (touch hides the bubble once it fades, desktop never had one at all -- see the bug
    // report this fixes). LanConnectDualChatState.HasUnseenRoomRemoteArrival is edge-triggered
    // off LanConnectChatChannelState.RemoteArrivalRevision, which TrackIncoming only bumps for
    // remote messages, so a player's own outgoing chat never lands here.
    //
    // Room-channel only, by design: server/频道 arrivals used to reopen the overlay too, which
    // made the panel pop back up on every channel message and effectively impossible to keep
    // closed (player report). Channel unread is now signaled passively -- red dot on the toggle
    // bubble plus the existing dot on the 频道 tab -- and never interrupts. A drag or an active
    // fade tween is left alone rather than interrupted -- the "seen" baseline only advances on
    // close/leave, so the arrival stays pending and this runs again next frame once the gesture
    // or tween finishes.
    private void MaybeSurfaceForRemoteArrival(LanConnectDualChatState chat)
    {
        if (!chat.HasUnseenRoomRemoteArrival || _dragPointerDown || _dragging || IsFadeTweenActive())
        {
            return;
        }

        bool serverSelectable = chat.Server.Presentation != LanConnectServerChatPresentation.Unsupported;
        chat.ShowRoomOverlayForRemoteArrival(LanConnectChatChannel.Room, serverSelectable);
        _passivelySurfaced = true;
    }

    private void ClosePanel()
    {
        LanConnectLobbyRuntime.Instance?.CancelReferenceMode(
            LanConnectReferenceModeExitReason.OverlayClosed);
        LanConnectDualChatState? chat = ResolveChat();
        if (chat?.RoomOverlayOpen != true)
        {
            _chatPanel?.CloseTransientUi(restoreFocus: false);
            ResetFadeVisual();
            return;
        }

        CaptureCurrentViewState(chat);
        _chatPanel?.CloseTransientUi(restoreFocus: false);
        _chatPanel?.ReleaseDraftFocus();
        chat.CloseRoomOverlay();
        ResetFadeVisual();
        RefreshFromSource();
    }

    private void RestoreItemInsertFocus(Control? previousFocus)
    {
        if (previousFocus != null &&
            GodotObject.IsInstanceValid(previousFocus) &&
            previousFocus.IsInsideTree() &&
            previousFocus.IsVisibleInTree())
        {
            previousFocus.GrabFocus();
            return;
        }
        GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
    }

    private void SelectChannel(LanConnectChatChannel channel)
    {
        LanConnectDualChatState? chat = ResolveChat();
        if (chat == null ||
            (channel == LanConnectChatChannel.Server &&
             chat.Server.Presentation == LanConnectServerChatPresentation.Unsupported))
        {
            return;
        }

        if (chat.SelectedChannel != channel)
        {
            LanConnectLobbyRuntime.Instance?.CancelReferenceMode(
                LanConnectReferenceModeExitReason.ChannelChanged);
        }

        CaptureCurrentViewState(chat);
        chat.Select(channel);
        SignalFadeActivity();
        BindSelectedChannel(chat);
        RefreshTabStyles(chat);
        RefreshBadges(chat);
    }

    private void RefreshCombatRenderingProvider()
    {
        if (_chatPanel == null)
        {
            return;
        }
        if (_testCombatContextProvider != null)
        {
            _chatPanel.ConfigureCombatRendering(_testCombatContextProvider);
            return;
        }

        LanConnectLobbyRuntime? runtime = LanConnectLobbyRuntime.Instance;
        if (ReferenceEquals(_combatContextRuntime, runtime))
        {
            return;
        }
        _combatContextRuntime = runtime;
        if (runtime == null)
        {
            _chatPanel.ConfigureCombatRendering(null);
        }
        else
        {
            _chatPanel.ConfigureCombatRendering(() => runtime.GetRoomCombatRenderContext());
        }
    }

    private Task SendAsync(LanConnectChatChannel channel, string text)
    {
        if (_testSend != null)
        {
            return _testSend(channel, text);
        }

        LanConnectLobbyRuntime runtime = LanConnectLobbyRuntime.Instance ??
            throw new InvalidOperationException("Lobby runtime is unavailable.");
        return runtime.SendChatTextAsync(channel, text);
    }

    private static Task SendAsync(
        LanConnectChatChannel channel,
        LanConnectChatContent content,
        string clientMessageId)
    {
        LanConnectLobbyRuntime runtime = LanConnectLobbyRuntime.Instance ??
            throw new InvalidOperationException("Lobby runtime is unavailable.");
        return runtime.SendChatAsync(channel, content, clientMessageId);
    }

    private Task RetryAsync(LanConnectChatChannel channel, string clientMessageId)
    {
        if (_testRetry != null)
        {
            return _testRetry(channel, clientMessageId);
        }
        if (channel == LanConnectChatChannel.Room)
        {
            LanConnectLobbyRuntime roomRuntime = LanConnectLobbyRuntime.Instance ??
                throw new InvalidOperationException("Lobby runtime is unavailable.");
            return roomRuntime.RetryRoomChatAsync(clientMessageId);
        }

        LanConnectLobbyRuntime runtime = LanConnectLobbyRuntime.Instance ??
            throw new InvalidOperationException("Lobby runtime is unavailable.");
        return runtime.RetryServerChatAsync(clientMessageId);
    }

    private void TogglePinned()
    {
        SetPinned(!_pinned);
    }

    private void SetPinned(bool value)
    {
        _pinned = value;
        SignalFadeActivity();
        if (_pinButton != null)
        {
            _pinButton.Text = _pinned ? "取消固定" : "固定";
        }
    }

    private void CaptureCurrentViewState(LanConnectDualChatState chat)
    {
        LanConnectChatChannelState state = chat.SelectedChannel == LanConnectChatChannel.Room
            ? chat.Room
            : chat.Server;
        if (_chatPanel?.FindChild(
                LanConnectConstants.ChatMessagesScrollName,
                recursive: true,
                owned: false) is ScrollContainer scroll)
        {
            ScrollBar bar = scroll.GetVScrollBar();
            double bottom = Math.Max(bar.MinValue, bar.MaxValue - bar.Page);
            state.SetScrollState(bar.Value, bottom - bar.Value <= 8);
        }
    }

    private void RefreshTabStyles(LanConnectDualChatState chat)
    {
        ApplyTabStyle(_roomTab, chat.SelectedChannel == LanConnectChatChannel.Room);
        ApplyTabStyle(_serverTab, chat.SelectedChannel == LanConnectChatChannel.Server);
    }

    private void RefreshBadges(LanConnectDualChatState? chat)
    {
        int roomUnread = chat?.Room.UnreadCount ?? 0;
        int serverUnread = chat?.Server.UnreadCount ?? 0;
        if (_serverUnreadDot != null)
        {
            _serverUnreadDot.Visible = serverUnread > 0;
        }
        // _toggleBadge.Visible is owned by ApplyPointerModeVisibility (it also gates on
        // pointer mode, not just unread count); only the label text is this method's job.
        if (_toggleBadgeLabel != null)
        {
            _toggleBadgeLabel.Text = BadgeText(roomUnread);
        }
    }

    private void UpdateRoomOverlayFade(LanConnectDualChatState? chat)
    {
        if (_panelFadeContainer == null || _fadeHint == null)
        {
            return;
        }

        int roomUnread = chat?.Room.UnreadCount ?? 0;
        int roomNewBelow = chat?.Room.NewMessagesBelowCount ?? 0;
        bool reducedMotion;
        try
        {
            reducedMotion = _reducedMotionProvider();
        }
        catch
        {
            reducedMotion = true;
        }

        LanConnectRoomOverlayFadeTick tick = _fadeController.Tick(
            new LanConnectRoomOverlayFadeInput(
                Open: chat?.RoomOverlayOpen == true,
                Pinned: _pinned,
                HasFocus: HasPanelFocus(),
                Hovered: _panelHovered && !_passivelySurfaced,
                Dragging: _dragPointerDown || _dragging,
                PreviewVisible: _chatPanel?.PreviewVisible == true,
                PickerOrConfirmationVisible: _chatPanel?.PopupVisible == true,
                ModalVisible: HasBlockingModalOutsideOverlay(),
                HasDeliveryBlocker: LanConnectBasicChatPanel.StateHasDeliveryBlocker(chat?.Room),
                RoomUnread: roomUnread,
                ServerUnread: 0,
                RoomNewBelow: roomNewBelow,
                ServerNewBelow: 0,
                ActivityToken: _fadeActivityToken,
                RoomRemoteArrivalRevision: chat?.Room.RemoteArrivalRevision ?? 0,
                ServerRemoteArrivalRevision: 0,
                ReducedMotion: reducedMotion));

        int hintCount = roomUnread + roomNewBelow;
        // Mouse mode has no bubble to tap (spec §7.6), so the idle-fade hint has to spell out
        // the actual reopen mechanism (Enter) instead of the touch-oriented unread count.
        string hintText = IsTouchPointerMode
            ? LanConnectChatUiComposition.Localizer.Format(
                TranslationServer.GetLocale(),
                "chat.fade.unread_hint",
                hintCount)
            : LanConnectChatUiComposition.Localizer.Get(
                TranslationServer.GetLocale(),
                "chat.fade.reopen_hint");
        _fadeHint.Text = hintText;
        _fadeHint.AccessibilityName = hintText;
        SetControlAlpha(
            _fadeHint,
            tick.Phase is LanConnectRoomOverlayFadePhase.Fading or
                LanConnectRoomOverlayFadePhase.Faded
                ? 1f
                : 0f);

        if (tick.Command is { } command)
        {
            ApplyFadeCommand(command);
        }
    }

    private void ApplyFadeCommand(LanConnectRoomOverlayFadeCommand command)
    {
        if (_panelFadeContainer == null)
        {
            return;
        }
        if (command.KillTween)
        {
            KillFadeTween();
        }
        if (command.DurationSeconds <= 0d)
        {
            SetPanelAlpha(command.TargetAlpha);
            return;
        }

        _fadeTween = CreateTween();
        _fadeTween.TweenProperty(
            _panelFadeContainer,
            new NodePath("modulate:a"),
            command.TargetAlpha,
            command.DurationSeconds);
    }

    private void SignalFadeActivity()
    {
        _passivelySurfaced = false;
        unchecked
        {
            _fadeActivityToken++;
        }
        UpdateRoomOverlayFade(ResolveChat());
    }

    private void SetHoverPart(ref bool part, bool hovered)
    {
        if (part == hovered)
        {
            return;
        }
        part = hovered;
        SetPanelHovered(_rootHovered || _frameHovered || _toggleHovered);
    }

    private void SetPanelHovered(bool hovered)
    {
        if (_panelHovered == hovered)
        {
            return;
        }
        _panelHovered = hovered;
        if (_passivelySurfaced)
        {
            UpdateRoomOverlayFade(ResolveChat());
            return;
        }
        SignalFadeActivity();
    }

    private bool IsTouchPointerMode => _pointerModeTracker.EffectiveMode == LanConnectPointerMode.Touch;

    // Mirrors the Dragging definition already used by the fade controller (UpdateRoomOverlayFade
    // below), so "a drag is running" means the same thing to both safety gates.
    private LanConnectPointerModeContext CurrentPointerModeContext() => new(
        PanelOpen: ResolveChat()?.RoomOverlayOpen == true,
        Dragging: _dragPointerDown || _dragging,
        TweenRunning: IsFadeTweenActive());

    // Single source of truth for "does the touch entry point show right now": the toggle
    // bubble, its unread badge, and (via LanConnectBasicChatPanel.SetPointerMode) the send
    // button all key off IsTouchPointerMode here, and nowhere else. Called both once per frame
    // (RefreshFromSource) and immediately after every classified input event, so tests that
    // read TestState synchronously (no awaited frame) still see the current mode applied.
    private void ApplyPointerModeVisibility(LanConnectDualChatState? chat)
    {
        bool hasRoom = chat?.ActiveRoomId != null;
        bool touch = IsTouchPointerMode;
        if (_toggleButton != null)
        {
            _toggleButton.Visible = hasRoom && touch;
        }
        if (_toggleBadge != null)
        {
            _toggleBadge.Visible = touch && (chat?.Room.UnreadCount ?? 0) > 0;
        }
        if (_toggleServerDot != null)
        {
            _toggleServerDot.Visible = touch && (chat?.Server.UnreadCount ?? 0) > 0;
        }
        _chatPanel?.SetPointerMode(_pointerModeTracker.EffectiveMode);
    }

    // Room chat HUD redesign spec §7.4: uncertain -> Touch (an extra entry point is always
    // safe; a missing one on a no-keyboard device is not). Names verified against Godot 4.5's
    // C# bindings (GodotSharp.dll): OS.HasFeature(string) and DisplayServer.IsTouchscreenAvailable()
    // both exist exactly as named here -- this codebase had never called either before.
    private static LanConnectPointerMode DefaultPlatformPointerMode() =>
        OS.HasFeature("mobile") || DisplayServer.IsTouchscreenAvailable()
            ? LanConnectPointerMode.Touch
            : LanConnectPointerMode.Mouse;

    private static LanConnectPointerModeEventKind? ClassifyPointerModeInput(InputEvent inputEvent) => inputEvent switch
    {
        InputEventScreenTouch or InputEventScreenDrag => LanConnectPointerModeEventKind.Touch,
        InputEventMouseButton => LanConnectPointerModeEventKind.Mouse,
        InputEventMouseMotion motion when motion.Relative != Vector2.Zero => LanConnectPointerModeEventKind.Mouse,
        InputEventKey { Pressed: true } => LanConnectPointerModeEventKind.Key,
        _ => null
    };

    private void ReportPointerModeInput(InputEvent inputEvent)
    {
        LanConnectPointerModeEventKind? kind = ClassifyPointerModeInput(inputEvent);
        if (kind == null)
        {
            return;
        }
        if (_passivelySurfaced)
        {
            SignalFadeActivity();
        }
        _pointerModeTracker.ReportEvent(kind.Value, CurrentPointerModeContext());
        ApplyPointerModeVisibility(ResolveChat());
    }

    private bool HasPanelFocus()
    {
        if (_chatPanel?.AnyDescendantHasFocus == true)
        {
            return true;
        }
        if (_root == null ||
            !GodotObject.IsInstanceValid(_root) ||
            !_root.IsInsideTree())
        {
            return false;
        }
        Control? focus = GetViewport().GuiGetFocusOwner();
        return focus != null &&
            (ReferenceEquals(focus, _root) || _root.IsAncestorOf(focus));
    }

    private void ResetFadeVisual()
    {
        KillFadeTween();
        SetPanelAlpha(1f);
        if (_fadeHint != null)
        {
            SetControlAlpha(_fadeHint, 0f);
        }
    }

    private void KillFadeTween()
    {
        if (_fadeTween != null && GodotObject.IsInstanceValid(_fadeTween))
        {
            _fadeTween.Kill();
        }
        _fadeTween = null;
    }

    private bool IsFadeTweenActive() =>
        _fadeTween != null &&
        GodotObject.IsInstanceValid(_fadeTween) &&
        _fadeTween.IsRunning();

    private void SetPanelAlpha(float alpha)
    {
        if (_panelFadeContainer != null)
        {
            SetControlAlpha(_panelFadeContainer, alpha);
        }
    }

    private static void SetControlAlpha(CanvasItem control, float alpha)
    {
        Color color = control.Modulate;
        control.Modulate = new Color(color.R, color.G, color.B, Mathf.Clamp(alpha, 0f, 1f));
    }

    /// <summary>
    /// Effective (as-rendered) alpha of a CanvasItem. A node's own Modulate value is not copied
    /// down from its parent, but Godot composes the final render color from SelfModulate (self
    /// only) times Modulate at every CanvasItem ancestor. <see cref="_panelFrame"/>'s own
    /// Modulate stays at 1 post-refactor; the fade lives on <see cref="_panelFadeContainer"/>
    /// instead, so callers that need "how faded does this look" must walk the chain.
    /// </summary>
    private static float EffectiveAlpha(CanvasItem? node)
    {
        if (node == null)
        {
            return 1f;
        }

        float alpha = node.Modulate.A * node.SelfModulate.A;
        Node? parent = node.GetParent();
        while (parent is CanvasItem canvasParent)
        {
            alpha *= canvasParent.Modulate.A;
            parent = parent.GetParent();
        }
        return alpha;
    }

    internal static bool ReducedMotionFromTextEffectsEnabled(bool textEffectsEnabled) =>
        !textEffectsEnabled;

    private static bool ReadReducedMotionPreference() =>
        ReducedMotionFromTextEffectsEnabled(SaveManager.Instance.PrefsSave.TextEffectsEnabled);

    private sealed class GodotMonotonicClock : ILanConnectMonotonicClock
    {
        public double NowSeconds => Time.GetTicksMsec() / 1000d;
    }

    private static LanConnectChatChannelState? SelectedState(LanConnectDualChatState? chat)
    {
        if (chat == null)
        {
            return null;
        }
        return chat.SelectedChannel == LanConnectChatChannel.Room ? chat.Room : chat.Server;
    }

    private void HandleChatKey(
        Key key,
        bool shiftPressed,
        bool blockingModalVisible,
        bool markHandled)
    {
        LanConnectDualChatState? chat = ResolveChat();
        bool overlayOpen = chat?.RoomOverlayOpen == true;
        bool modalVisible = blockingModalVisible || _chatPanel?.PopupVisible == true;
        LanConnectChatInputAction action;

        if (key is Key.Enter or Key.KpEnter)
        {
            bool draftHasFocus = _chatPanel?.DraftHasFocus == true;
            Control? focusOwner = GetViewport().GuiGetFocusOwner();
            bool externalControlFocused = !draftHasFocus && IsExternalFocusedControl(focusOwner);
            if (!draftHasFocus && (externalControlFocused || LanConnectAccessibilityKeyboard.IsTextInput(focusOwner)))
            {
                return;
            }
            SignalFadeActivity();
            action = LanConnectChatInputRouter.RouteEnter(
                draftHasFocus,
                shiftPressed,
                modalVisible,
                externalControlFocused);
        }
        else if (key == Key.Escape)
        {
            if (blockingModalVisible)
            {
                return;
            }
            action = LanConnectChatInputRouter.RouteEscape(
                emojiPickerVisible: _chatPanel?.EmojiPickerVisible == true,
                popupVisible: _chatPanel?.ConfirmationPopupVisible == true,
                previewVisible: false,
                inputFocused: _chatPanel?.DraftHasFocus == true,
                overlayOpen);
        }
        else if (key == Key.F8)
        {
            SignalFadeActivity();
            LanConnectAccessibilityHotkeyRoute hotkeyRoute = LanConnectAccessibilityHotkeyRouter.Route(
                LanConnectAccessibilityHotkey.F8Chat,
                new LanConnectAccessibilityHotkeyContext(
                    TextInputHasFocus: LanConnectAccessibilityKeyboard.IsTextInput(GetViewport().GuiGetFocusOwner()),
                    InviteDialogVisible: false,
                    ClipboardHasInvite: false,
                    // A room existing is what makes chat available, not whether the pointer-
                    // mode-adaptive touch bubble happens to be rendered right now (spec §7) --
                    // those are independent concerns, and F8 must work from a real keyboard
                    // even when the bubble is hidden for exactly that reason.
                    ChatAvailable: chat?.ActiveRoomId != null,
                    BlockingModalVisible: modalVisible));
            if (hotkeyRoute.Action != LanConnectAccessibilityHotkeyAction.ToggleChat)
            {
                return;
            }
            action = LanConnectChatInputRouter.RouteF8(overlayOpen, _pinned, modalVisible);
        }
        else
        {
            return;
        }

        if (ApplyInputAction(action, overlayOpen) && markHandled)
        {
            GetViewport().SetInputAsHandled();
        }
    }

    private bool ApplyInputAction(LanConnectChatInputAction action, bool overlayOpen)
    {
        switch (action)
        {
            case LanConnectChatInputAction.OpenAndFocus:
                if (!overlayOpen)
                {
                    OpenPanel();
                }
                if (ResolveChat()?.RoomOverlayOpen == true)
                {
                    _chatPanel?.FocusDraft();
                    return true;
                }
                return false;
            case LanConnectChatInputAction.Send:
                _chatPanel?.HandleDraftEnter(shiftPressed: false);
                return true;
            case LanConnectChatInputAction.InsertNewline:
                _chatPanel?.HandleDraftEnter(shiftPressed: true);
                return true;
            case LanConnectChatInputAction.ClosePopup:
                _chatPanel?.ClosePopup();
                return true;
            case LanConnectChatInputAction.CloseEmojiPicker:
                _chatPanel?.CloseEmojiPicker();
                return true;
            case LanConnectChatInputAction.ReleaseInputFocus:
                _chatPanel?.ReleaseDraftFocus();
                return true;
            case LanConnectChatInputAction.CloseOverlay:
                ClosePanel();
                return true;
            case LanConnectChatInputAction.ShowOverlay:
                ShowPanelPreservingSelection(forceBottom: !overlayOpen);
                return ResolveChat()?.RoomOverlayOpen == true;
            case LanConnectChatInputAction.PinOverlay:
                SetPinned(true);
                return true;
            case LanConnectChatInputAction.HideOverlay:
                SetPinned(false);
                ClosePanel();
                return true;
            default:
                return false;
        }
    }

    private bool HasBlockingModalOutsideOverlay()
    {
        return IsInsideTree() && LanConnectBlockingModal.IsAnyVisible(GetTree(), this);
    }

    private void ConfigureFocusChain()
    {
        if (_roomTab == null || _pinButton == null || _chatPanel == null)
        {
            return;
        }

        List<Control> chain = new() { _roomTab };
        if (_serverTab?.Visible == true)
        {
            chain.Add(_serverTab);
        }
        chain.AddRange(_chatPanel.GetFocusChainControls());
        chain.Add(_pinButton);

        for (int index = 0; index < chain.Count; index++)
        {
            Control current = chain[index];
            Control previous = chain[(index - 1 + chain.Count) % chain.Count];
            Control next = chain[(index + 1) % chain.Count];
            current.FocusPrevious = current.GetPathTo(previous);
            current.FocusNext = current.GetPathTo(next);
        }
    }

    private static string BadgeText(int count) => count > 99 ? "99+" : count.ToString();

    private static void ApplyTabStyle(Button? tab, bool selected)
    {
        if (tab == null)
        {
            return;
        }
        tab.AddThemeColorOverride("font_color", selected ? TextStrongColor : TextMutedColor);
    }

    private bool IsExternalFocusedControl(Control? focusOwner)
    {
        if (focusOwner == null ||
            !GodotObject.IsInstanceValid(focusOwner) ||
            !focusOwner.IsInsideTree() ||
            !focusOwner.IsVisibleInTree() ||
            focusOwner.FocusMode == Control.FocusModeEnum.None)
        {
            return false;
        }

        if (_root != null &&
            GodotObject.IsInstanceValid(_root) &&
            (ReferenceEquals(focusOwner, _root) || _root.IsAncestorOf(focusOwner)))
        {
            return false;
        }

        return true;
    }

    private void OnToggleDragHandleGuiInput(InputEvent inputEvent) =>
        OnDragHandleGuiInput(inputEvent, startedOnToggle: true);

    private void OnStripDragHandleGuiInput(InputEvent inputEvent) =>
        OnDragHandleGuiInput(inputEvent, startedOnToggle: false);

    private bool TryMatchTouchDragHandle(Vector2 viewportPosition, out bool startedOnToggle)
    {
        if (_toggleButton != null &&
            GodotObject.IsInstanceValid(_toggleButton) &&
            _toggleButton.IsVisibleInTree() &&
            _toggleButton.GetGlobalRect().HasPoint(viewportPosition))
        {
            startedOnToggle = true;
            return true;
        }

        if (_dragZone != null &&
            GodotObject.IsInstanceValid(_dragZone) &&
            _dragZone.IsVisibleInTree() &&
            _dragZone.GetGlobalRect().HasPoint(viewportPosition))
        {
            startedOnToggle = false;
            return true;
        }

        startedOnToggle = false;
        return false;
    }

    private void OnDragHandleGuiInput(InputEvent inputEvent, bool startedOnToggle)
    {
        switch (inputEvent)
        {
            case InputEventMouseButton mouseButton when mouseButton.ButtonIndex == MouseButton.Left:
                if (_dragPointerDown && _dragUsesTouch)
                {
                    return;
                }
                if (mouseButton.Pressed)
                {
                    BeginDrag(GetViewportPointerPosition(mouseButton.Position), usesTouch: false, touchIndex: -1, startedOnToggle);
                }
                else
                {
                    EndDrag();
                }
                break;
            case InputEventScreenTouch touch:
                if (touch.Pressed)
                {
                    if (!_dragPointerDown)
                    {
                        BeginDrag(touch.Position, usesTouch: true, touch.Index, startedOnToggle);
                    }
                }
                else if (_dragUsesTouch && touch.Index == _dragTouchIndex)
                {
                    EndDrag();
                }
                break;
        }
    }

    private void BeginDrag(Vector2 pointerPosition, bool usesTouch, int touchIndex, bool startedOnToggle)
    {
        if (_root == null)
        {
            return;
        }
        SignalFadeActivity();
        _suppressNextToggle = false;
        _dragPointerDown = true;
        _dragTriggered = false;
        _dragging = false;
        _dragStartedOnToggle = startedOnToggle;
        _dragUsesTouch = usesTouch;
        _dragTouchIndex = touchIndex;
        _dragHeldSeconds = 0;
        _dragPointerStart = pointerPosition;
        _dragRootStart = new Vector2(_root.OffsetRight, _root.OffsetTop);
    }

    private void UpdateDragPointer(Vector2 pointerPosition, bool stillPressed)
    {
        if (!_dragPointerDown)
        {
            return;
        }
        if (!stillPressed)
        {
            EndDrag();
            return;
        }
        if (!_dragTriggered)
        {
            return;
        }

        _dragging = true;
        ApplyOverlayPosition(ClampOverlayOffset(_dragRootStart + pointerPosition - _dragPointerStart));
    }

    private void UpdateDragState(double delta)
    {
        if (!_dragPointerDown || _dragTriggered)
        {
            return;
        }
        _dragHeldSeconds += delta;
        if (_dragHeldSeconds >= DragHoldSeconds)
        {
            _dragTriggered = true;
        }
    }

    private void EndDrag()
    {
        if (_dragging && _root != null)
        {
            LanConnectConfig.RoomChatOverlayOffset = new Vector2(_root.OffsetRight, _root.OffsetTop);
            if (_dragStartedOnToggle)
            {
                _suppressNextToggle = true;
            }
        }
        CancelDrag();
    }

    private void CancelDrag()
    {
        _dragPointerDown = false;
        _dragTriggered = false;
        _dragging = false;
        _dragStartedOnToggle = false;
        _dragUsesTouch = false;
        _dragTouchIndex = -1;
        _dragHeldSeconds = 0;
    }

    private void ApplyOverlayPosition(Vector2 offset)
    {
        if (_root == null)
        {
            return;
        }
        _root.OffsetRight = offset.X;
        _root.OffsetTop = offset.Y;
        _root.OffsetLeft = offset.X - _currentPanelWidth;
        _root.OffsetBottom = offset.Y;
    }

    private void ApplyViewportBounds()
    {
        if (_root == null || !GodotObject.IsInstanceValid(_root))
        {
            return;
        }

        Vector2 viewportSize = GetViewport()?.GetVisibleRect().Size ?? new Vector2(1920f, 1080f);
        bool compact = viewportSize.X <= 1280f || viewportSize.Y <= 720f;
        _currentPanelWidth = MathF.Min(PanelWidth, MathF.Max(300f, viewportSize.X - 36f));
        // _currentPanelHeight is no longer used to force the frame's rendered height (see
        // below) -- it now only feeds ClampOverlayOffset's drag-bound math, where it acts as
        // a conservative worst-case reservation. Kept as an upper estimate for that purpose.
        float availablePanelHeight = MathF.Max(270f, viewportSize.Y - 90f);
        _currentPanelHeight = MathF.Min(PanelHeight, availablePanelHeight);

        if (_panelFrame != null && GodotObject.IsInstanceValid(_panelFrame))
        {
            // Height stays at 0 (auto): forcing it to _currentPanelHeight used to make the
            // frame -- and via SizeFlagsVertical.ExpandFill, the messages plate inside it --
            // always render at up to 520px regardless of how many messages there were. The
            // messages plate now bounds its own height to content (see
            // LanConnectBasicChatPanel.ApplyMessagesPlateHeight); the frame just wraps it.
            _panelFrame.CustomMinimumSize = new Vector2(_currentPanelWidth, 0f);
        }
        if (_chatPanel != null && GodotObject.IsInstanceValid(_chatPanel))
        {
            _chatPanel.SetCompactLayout(compact);
        }

        Vector2 currentOffset = new(_root.OffsetRight, _root.OffsetTop);
        ApplyOverlayPosition(ClampOverlayOffset(currentOffset));
    }

    private Vector2 ClampOverlayOffset(Vector2 offset, bool? includeOpenPanelHeight = null)
    {
        Vector2 viewportSize = GetViewport()?.GetVisibleRect().Size ?? new Vector2(1920f, 1080f);
        float minRight = -viewportSize.X + _currentPanelWidth + 18f;
        float maxRight = -18f;
        float minTop = 18f;
        bool reservePanelHeight = includeOpenPanelHeight ?? (ResolveChat()?.RoomOverlayOpen == true);
        float stackHeight = reservePanelHeight
            ? ToggleBubbleDiameter + 10f + _currentPanelHeight
            : ToggleBubbleDiameter;
        float maxTop = MathF.Max(minTop, viewportSize.Y - stackHeight - 18f);
        return new Vector2(
            Mathf.Clamp(offset.X, minRight, maxRight),
            Mathf.Clamp(offset.Y, minTop, maxTop));
    }

    private Vector2 GetViewportPointerPosition(Vector2 fallbackPosition) =>
        GetViewport()?.GetMousePosition() ?? fallbackPosition;

    private static Vector2 GetDefaultOverlayOffset() =>
        new(-DefaultRightMargin, DefaultTopMargin);

    private static Rect2 RectForTests(Control? control) =>
        control != null && GodotObject.IsInstanceValid(control) && control.IsInsideTree() && control.Visible
            ? control.GetGlobalRect()
            : default;

    private static IReadOnlyList<Rect2> VisibleRectsForTests(params Control?[] controls)
    {
        List<Rect2> rects = new();
        foreach (Control? control in controls)
        {
            Rect2 rect = RectForTests(control);
            if (rect.Size.X > 0f && rect.Size.Y > 0f)
            {
                rects.Add(rect);
            }
        }
        return rects;
    }

    private IReadOnlyList<LanConnectNamedControlRect> FocusTargetRectsForTests(
        LanConnectBasicChatPanelTestState panelState)
    {
        List<LanConnectNamedControlRect> rects = new();
        AddNamedRect(rects, _roomTab);
        AddNamedRect(rects, _serverTab);
        rects.AddRange(panelState.FocusTargetRects);
        AddNamedRect(rects, _pinButton);
        return rects;
    }

    private static void AddNamedRect(List<LanConnectNamedControlRect> rects, Control? control)
    {
        Rect2 rect = RectForTests(control);
        if (rect.Size.X > 0f && rect.Size.Y > 0f)
        {
            rects.Add(new LanConnectNamedControlRect(control!.Name.ToString(), rect));
        }
    }

    private static Button CreateStripButton(string name, string text, Action onPressed)
    {
        Button button = new()
        {
            Name = name,
            Text = text,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        button.AddThemeFontSizeOverride("font_size", 13);
        LanConnectHudLegibility.ApplyHudButtonStyle(button, AccentColor);
        button.Connect(Button.SignalName.Pressed, Callable.From(onPressed));
        return button;
    }

    private static Control CreateUnreadDot(string name)
    {
        Panel dot = new()
        {
            Name = name,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false
        };
        dot.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        dot.OffsetLeft = -12f;
        dot.OffsetTop = 4f;
        dot.OffsetRight = -6f;
        dot.OffsetBottom = 10f;
        dot.AddThemeStyleboxOverride("panel", CreateDotStyle());
        return dot;
    }

    private static StyleBoxFlat CreateDotStyle() => new()
    {
        BgColor = new Color(0.82f, 0.12f, 0.16f, 1f),
        CornerRadiusTopLeft = 3,
        CornerRadiusTopRight = 3,
        CornerRadiusBottomLeft = 3,
        CornerRadiusBottomRight = 3
    };

    private static Control CreateUnreadBadge(string name, out Label label)
    {
        PanelContainer badge = new()
        {
            Name = name,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false
        };
        badge.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        badge.OffsetLeft = -34;
        badge.OffsetTop = -6;
        badge.OffsetRight = -2;
        badge.OffsetBottom = 22;
        badge.AddThemeStyleboxOverride("panel", CreateBadgeStyle());

        label = CreateLabel(string.Empty, 11, Colors.White);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        badge.AddChild(label);
        return badge;
    }

    private static StyleBoxFlat CreateBadgeStyle() => new()
    {
        BgColor = new Color(0.82f, 0.12f, 0.16f, 1f),
        BorderColor = new Color(1f, 0.88f, 0.9f, 0.95f),
        BorderWidthLeft = 1,
        BorderWidthTop = 1,
        BorderWidthRight = 1,
        BorderWidthBottom = 1,
        CornerRadiusTopLeft = 8,
        CornerRadiusTopRight = 8,
        CornerRadiusBottomLeft = 8,
        CornerRadiusBottomRight = 8,
        ContentMarginLeft = 5,
        ContentMarginTop = 1,
        ContentMarginRight = 5,
        ContentMarginBottom = 1
    };

    private static PanelContainer CreatePanel(
        Color background,
        Color border,
        int radius,
        int padding,
        int borderWidth = 1)
    {
        PanelContainer panel = new();
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = background,
            BorderColor = border,
            BorderWidthLeft = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius,
            ContentMarginLeft = padding,
            ContentMarginTop = padding,
            ContentMarginRight = padding,
            ContentMarginBottom = padding
        });
        return panel;
    }

    private static Label CreateLabel(string text, int size, Color color)
    {
        Label label = new() { Text = text };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    // Circular touch entry point (room chat HUD redesign spec §7.6, real-device fix):
    // replaces the old 132x44 rectangular "聊天" button with a ~56x56 round bubble carrying
    // an icon instead of text. Styled through LanConnectHudLegibility.ApplyHudButtonStyle --
    // the same treatment the control strip buttons use (CreateStripButton) -- so it matches
    // the rest of the HUD, then the resulting square StyleBoxFlats are rounded into circles
    // by setting each corner radius to half the button's side. message-circle is the icon
    // the spec names for this bubble; it is one of the SVGs LanConnectLucideIconLoader ships
    // (LanConnectEmbeddedLucideResources.SvgByName) -- confirmed loadable by reading that
    // table and by Touch_toggle_is_a_round_56px_icon_bubble rendering it through the loader.
    private static Button CreateToggleBubbleButton(Action onPressed)
    {
        Button button = new()
        {
            Name = "RoomChatToggleButton",
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            CustomMinimumSize = new Vector2(ToggleBubbleDiameter, ToggleBubbleDiameter),
            TooltipText = "点击打开聊天，长按可拖动位置",
            Icon = LanConnectChatUiComposition.Icons.Get("message-circle", 32, TextStrongColor),
            ExpandIcon = true
        };
        LanConnectHudLegibility.ApplyHudButtonStyle(button, AccentColor);

        int radius = (int)(ToggleBubbleDiameter / 2f);
        foreach (string styleName in new[] { "normal", "hover", "pressed", "hover_pressed", "focus" })
        {
            if (button.GetThemeStylebox(styleName) is StyleBoxFlat style)
            {
                style.CornerRadiusTopLeft = radius;
                style.CornerRadiusTopRight = radius;
                style.CornerRadiusBottomLeft = radius;
                style.CornerRadiusBottomRight = radius;
            }
        }

        button.Connect(Button.SignalName.Pressed, Callable.From(onPressed));
        return button;
    }
}

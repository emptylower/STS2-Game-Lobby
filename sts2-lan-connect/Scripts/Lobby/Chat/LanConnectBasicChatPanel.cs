using System;
using System.Text;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Helpers;

namespace Sts2LanConnect.Scripts;

internal enum LanConnectChatVisualStyle
{
    DarkOverlay,
    LobbySidebar
}

internal readonly record struct LanConnectNamedControlRect(string Name, Rect2 Rect);

internal readonly record struct LanConnectRoomCombatRenderContext(
    LanConnectRoomCombatReferenceResolver Resolver,
    string Locale,
    string ModFingerprint,
    string RoomSessionId,
    string PeerTargetDirectoryFingerprint,
    bool FreshReady)
{
    internal string StableFingerprint => string.Join(
        "\u001f",
        Locale ?? string.Empty,
        ModFingerprint ?? string.Empty,
        RoomSessionId ?? string.Empty,
        PeerTargetDirectoryFingerprint ?? string.Empty,
        FreshReady ? "ready" : "not-ready");
}

internal readonly record struct LanConnectBasicChatPanelTestState(
    int MessageCount,
    int PendingCount,
    int FailedCount,
    int DeliveryUnknownCount,
    int RetryButtonCount,
    double ScrollOffset,
    bool IsAtBottom,
    double RenderedScrollOffset,
    int NewMessagesBelowCount,
    bool InputEditable,
    string FocusOwnerName,
    Rect2 PanelRect,
    Rect2 MessagesRect,
    Rect2 DraftRect,
    Rect2 SendRect,
    IReadOnlyList<Rect2> RetryRects,
    Rect2 NewMessagesRect,
    IReadOnlyList<LanConnectNamedControlRect> FocusTargetRects);

internal sealed partial class LanConnectBasicChatPanel : VBoxContainer
{
    private readonly record struct ChatBinding(
        long Generation,
        long ContextGeneration,
        long DraftGeneration,
        LanConnectChatChannelState State,
        Func<string, Task>? SendText,
        Func<LanConnectChatContent, string, Task>? SendContent,
        Func<string, Task> Retry);

    private readonly record struct PendingUnknownConfirmation(
        ChatBinding Binding,
        string ClientMessageId,
        string Text,
        LanConnectChatContent Content);

    private readonly record struct SendOperationKey(
        LanConnectChatChannelState State,
        long ContextGeneration);

    private readonly record struct RetryOperationKey(
        LanConnectChatChannelState State,
        long ContextGeneration,
        string StableKey);

    private static readonly Color DarkTextStrongColor = new(0.94f, 0.91f, 0.84f, 1f);
    private static readonly Color DarkTextMutedColor = new(0.68f, 0.65f, 0.6f, 1f);
    private static readonly Color DarkAccentColor = new(0.88f, 0.58f, 0.17f, 1f);
    private static readonly Color DarkDangerColor = new(0.94f, 0.38f, 0.34f, 1f);
    private static readonly Color DarkWarningColor = new(0.94f, 0.7f, 0.26f, 1f);
    // Wired to the active lobby theme (LanConnectLobbyThemes.Current); the Dark* colours
    // above are the in-game HUD chat palette and stay hard-coded on purpose.
    private static Color LobbyTextStrongColor => LanConnectLobbyThemes.Current.Palette.TextStrong;
    private static Color LobbyTextMutedColor => LanConnectLobbyThemes.Current.Palette.TextMuted;
    private static Color LobbyAccentColor => LanConnectLobbyThemes.Current.Palette.Accent;
    private static Color LobbyDangerColor => LanConnectLobbyThemes.Current.Palette.Danger;
    private static Color LobbyWarningColor => LanConnectLobbyThemes.Current.Palette.Warning;
    private static Color LobbySurfaceColor => LanConnectLobbyThemes.Current.Palette.Surface;
    private static Color LobbySecondaryColor => LanConnectLobbyThemes.Current.Palette.Secondary;
    private static Color LobbyInputColor => LanConnectLobbyThemes.Current.Palette.InputBg;
    private static Color LobbyBorderColor => LanConnectLobbyThemes.Current.Palette.Border;
    private static Color LobbyPrimaryForegroundColor => LanConnectLobbyThemes.Current.Palette.PrimaryFg;

    // Messages plate content-sizing (room chat HUD redesign, real-device fix): the plate
    // used to render at a fixed 390px (180 compact) via
    // LanConnectRoomChatOverlay.ApplyViewportBounds regardless of how many messages were
    // present -- a mostly-empty dark box with only a handful of messages. HUD style now
    // hugs the scroll container to the actual rendered message-list height (see
    // ApplyMessagesPlateHeight), floored and capped by these. The floor/compact values are
    // unchanged from what SetCompactLayout already used; the lobby sidebar keeps using them
    // as fixed values too (§2.2 non-goal 1 -- no dynamic hug/cap for the sidebar).
    // Reference mod's MessageAreaHeight is 250f, but our flattened rows carry more inline
    // metadata per line than the reference's (verb phrasing, inline delivery-state label +
    // retry control) so rows run a little taller on average; 260 keeps roughly the
    // reference's "how many messages fit before it scrolls" feel with that padding.
    private const float MessagesScrollFloorHeight = 140f;
    private const float MessagesScrollCapHeight = 260f;
    private const float MessagesScrollCompactHeight = 72f;

    private readonly LanConnectLucideIconLoader _icons;
    private readonly Func<LanConnectItemRun, LanConnectResolvedItem> _resolveItem;
    private readonly Func<LanConnectItemResolverContext>? _resolverContextProvider;
    private readonly LanConnectChatLocalizer _localizer;
    private readonly Func<string?> _localeProvider;
    private Func<LanConnectRoomCombatRenderContext?>? _combatRenderContextProvider;
    private LanConnectItemResolverContext _resolverContext;
    private bool _resolverContextInitialized;
    private LanConnectRoomCombatRenderContext? _combatRenderContext;
    private bool _combatRenderContextInitialized;
    private string _observedLocale = string.Empty;
    private LanConnectChatChannelState? _state;
    private Func<string, Task>? _send;
    private Func<LanConnectChatContent, string, Task>? _sendContent;
    private Func<string, Task>? _retry;
    private Func<bool> _blockingModalVisible = NeverBlocking;
    private Label? _titleLabel;
    private ScrollContainer? _messagesScroll;
    private VBoxContainer? _messagesList;
    private Button? _newMessagesButton;
    private LanConnectRichDraftEditor? _draftEditor;
    private Button? _emojiButton;
    private Button? _referenceButton;
    private LanConnectEmojiPicker? _emojiPicker;
    private Button? _sendButton;
    private Label? _statusLabel;
    private LanConnectItemPreview? _itemPreview;
    private ConfirmationDialog? _unknownConfirmation;
    private PanelContainer? _reviewIndicator;
    private AcceptDialog? _blockedNotice;
    private long _seenModerationNoticeSequence;
    private PendingUnknownConfirmation? _pendingUnknownConfirmation;
    private readonly HashSet<SendOperationKey> _sendInFlight = new();
    private readonly HashSet<RetryOperationKey> _retryInFlight = new();
    private long _renderedRevision = -1;
    private List<string>? _renderedRows;
    private long _messageLayoutGeneration;
    private long _bindingGeneration;
    private long _boundContextGeneration;
    private long _scrollInteractionGeneration;
    private long _messageFocusRestoreGeneration;
    private bool _suppressScrollChange;
    private bool _compactLayout;
    private string _operationStatusKey = string.Empty;
    private string? _operationStatusArgument;
    private string _operationStatusDirect = string.Empty;
    private Action? _itemLinkPostInsertForTests;
    private Func<LanConnectChatChannelState, LanConnectReferenceModePresentation>? _referencePresentationProvider;
    private Func<LanConnectChatChannelState, LanConnectReferenceModeSource, bool>? _referenceToggle;
    private LanConnectReferenceModePresentation _referencePresentation;
    private int _visibilityPublishSuppressionDepth;
    private bool _publishVisibilityWhenSuppressionEnds;

    // Safe default: until a caller (LanConnectRoomChatOverlay) says otherwise, keep the touch
    // entry point visible -- "unsure -> give the entry point" (room chat HUD redesign spec
    // §7.4). This also means every test that instantiates this panel directly (bypassing the
    // overlay's pointer-mode wiring entirely) keeps seeing the send button, unmodified.
    private LanConnectPointerMode _pointerMode = LanConnectPointerMode.Touch;

    internal LanConnectChatVisualStyle ChatVisualStyle { get; init; } =
        LanConnectChatVisualStyle.DarkOverlay;

    private bool UsesLobbyStyle => ChatVisualStyle == LanConnectChatVisualStyle.LobbySidebar;
    private Color TextStrongColor => UsesLobbyStyle ? LobbyTextStrongColor : DarkTextStrongColor;
    private Color TextMutedColor => UsesLobbyStyle ? LobbyTextMutedColor : DarkTextMutedColor;
    private Color AccentColor => UsesLobbyStyle ? LobbyAccentColor : DarkAccentColor;
    private Color DangerColor => UsesLobbyStyle ? LobbyDangerColor : DarkDangerColor;
    private Color WarningColor => UsesLobbyStyle ? LobbyWarningColor : DarkWarningColor;

    internal sealed class VisibilityPublishScope(LanConnectBasicChatPanel owner) : IDisposable
    {
        private LanConnectBasicChatPanel? _owner = owner;
        private bool _completed;

        internal void Complete() => _completed = true;

        public void Dispose()
        {
            LanConnectBasicChatPanel? current = Interlocked.Exchange(ref _owner, null);
            current?.EndVisibilityPublishSuppression(_completed);
        }
    }

    internal LanConnectBasicChatPanel()
        : this(
            LanConnectChatUiComposition.Icons,
            new LanConnectItemModelResolver(),
            CreateProductionResolverContextProvider(),
            LanConnectChatUiComposition.Localizer)
    {
    }

    internal LanConnectBasicChatPanel(LanConnectLucideIconLoader icons)
        : this(
            icons,
            new LanConnectItemModelResolver(),
            CreateProductionResolverContextProvider(),
            LanConnectChatUiComposition.Localizer)
    {
    }

    internal LanConnectBasicChatPanel(
        LanConnectLucideIconLoader icons,
        Func<LanConnectItemRun, LanConnectResolvedItem> resolveItem)
        : this(
            icons,
            resolveItem,
            LanConnectChatUiComposition.Localizer,
            () => TranslationServer.GetLocale())
    {
    }

    internal LanConnectBasicChatPanel(
        LanConnectLucideIconLoader icons,
        Func<LanConnectItemRun, LanConnectResolvedItem> resolveItem,
        LanConnectChatLocalizer localizer,
        Func<string?> localeProvider)
    {
        _icons = icons ?? throw new ArgumentNullException(nameof(icons));
        _resolveItem = resolveItem ?? throw new ArgumentNullException(nameof(resolveItem));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _localeProvider = localeProvider ?? throw new ArgumentNullException(nameof(localeProvider));
    }

    internal LanConnectBasicChatPanel(
        LanConnectLucideIconLoader icons,
        LanConnectItemModelResolver resolver,
        Func<LanConnectItemResolverContext> resolverContextProvider,
        LanConnectChatLocalizer? localizer = null)
    {
        _icons = icons ?? throw new ArgumentNullException(nameof(icons));
        ArgumentNullException.ThrowIfNull(resolver);
        _resolverContextProvider = resolverContextProvider ??
            throw new ArgumentNullException(nameof(resolverContextProvider));
        _localizer = localizer ?? LanConnectChatUiComposition.Localizer;
        _localeProvider = () => _resolverContextInitialized
            ? _resolverContext.Locale
            : _resolverContextProvider().Locale;
        _resolveItem = run => resolver.Resolve(
            run,
            _resolverContext.Locale,
            _resolverContext.ModFingerprint);
    }

    internal LanConnectChatChannelState? State => _state;

    internal LanConnectItemPreview ItemPreviewForTests => _itemPreview ??
        throw new InvalidOperationException("The item preview is not ready.");

    internal LanConnectEmojiPicker EmojiPickerForTests => _emojiPicker ??
        throw new InvalidOperationException("The emoji picker is not ready.");

    internal Button ReferenceButtonForTests => _referenceButton ??
        throw new InvalidOperationException("The reference button is not ready.");

    internal bool DraftHasFocus =>
        _draftEditor != null &&
        GodotObject.IsInstanceValid(_draftEditor) &&
        _draftEditor.HasEditorFocus;

    internal bool PopupVisible =>
        EmojiPickerVisible || ConfirmationPopupVisible;

    internal bool PreviewVisible =>
        _itemPreview != null &&
        GodotObject.IsInstanceValid(_itemPreview) &&
        _itemPreview.TestState.Visible;

    internal bool AnyDescendantHasFocus
    {
        get
        {
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            {
                return false;
            }
            Control? focus = GetViewport().GuiGetFocusOwner();
            return focus != null &&
                (ReferenceEquals(focus, this) || IsAncestorOf(focus));
        }
    }

    internal bool HasDeliveryBlocker => StateHasDeliveryBlocker(_state);

    internal static bool StateHasDeliveryBlocker(LanConnectChatChannelState? state) =>
        state?.Messages.Any(static message => message.Delivery is
            ServerChatDeliveryState.Pending or
            ServerChatDeliveryState.Failed or
            ServerChatDeliveryState.DeliveryUnknown or
            ServerChatDeliveryState.Reviewing) == true;

    internal bool EmojiPickerVisible =>
        _emojiPicker != null &&
        GodotObject.IsInstanceValid(_emojiPicker) &&
        _emojiPicker.Visible;

    internal bool ConfirmationPopupVisible =>
        _unknownConfirmation != null &&
        GodotObject.IsInstanceValid(_unknownConfirmation) &&
        _unknownConfirmation.Visible;

    private bool InteractionBlocked => PopupVisible || _blockingModalVisible();

    internal LanConnectBasicChatPanelTestState TestState
    {
        get
        {
            int pending = 0;
            int failed = 0;
            int unknown = 0;
            int retries = 0;
            IReadOnlyList<ServerChatMessageState> messages = _state?.Messages ?? Array.Empty<ServerChatMessageState>();
            foreach (ServerChatMessageState message in messages)
            {
                switch (message.Delivery)
                {
                    case ServerChatDeliveryState.Pending:
                        pending++;
                        break;
                    case ServerChatDeliveryState.Failed:
                        failed++;
                        retries++;
                        break;
                    case ServerChatDeliveryState.DeliveryUnknown:
                        unknown++;
                        retries++;
                        break;
                }
            }

            string focusOwnerName = string.Empty;
            if (GodotObject.IsInstanceValid(this) && IsInsideTree())
            {
                focusOwnerName = GetViewport().GuiGetFocusOwner()?.Name.ToString() ?? string.Empty;
            }

            bool inputEditable = _draftEditor != null &&
                                 GodotObject.IsInstanceValid(_draftEditor) &&
                                 _draftEditor.Editable;

            return new LanConnectBasicChatPanelTestState(
                messages.Count,
                pending,
                failed,
                unknown,
                retries,
                _state?.ScrollOffset ?? 0,
                _state?.IsAtBottom ?? true,
                RenderedScrollOffsetForTests(),
                _state?.NewMessagesBelowCount ?? 0,
                inputEditable,
                focusOwnerName,
                RectForTests(this),
                RectForTests(_messagesScroll),
                RectForTests(_draftEditor),
                RectForTests(_sendButton),
                RetryRectsForTests(),
                RectForTests(_newMessagesButton),
                FocusTargetRectsForTests());
        }
    }

    public override void _Ready()
    {
        LanConnectLobbyFonts.Apply(this);
        BuildControls();
        SetProcess(true);
        if (_state != null)
        {
            ApplyBoundState();
        }
    }

    public override void _Process(double delta)
    {
        _ = delta;
        if (InteractionBlocked)
        {
            ReleaseDraftFocus();
        }
        if (_state != null && _state.ContextGeneration != _boundContextGeneration)
        {
            ResetForContextChange();
        }
        UpdateReviewIndicator();
        ConsumeModerationNotice();
        bool resolverContextChanged = UpdateResolverContext();
        bool combatContextChanged = UpdateCombatRenderContext();
        bool localeChanged = UpdateLocalizedLocale();
        if (_state != null &&
            (resolverContextChanged || combatContextChanged || localeChanged ||
             _state.Revision != _renderedRevision))
        {
            Refresh();
        }
        RefreshReferenceModePresentation();
    }

    public override void _ExitTree()
    {
        CloseTransientUi(restoreFocus: false);
        _bindingGeneration++;
        _messageFocusRestoreGeneration++;
        _sendInFlight.Clear();
        _retryInFlight.Clear();
        if (_blockedNotice != null && GodotObject.IsInstanceValid(_blockedNotice))
        {
            _blockedNotice.Hide();
        }
        _state?.SetVisible(false);
    }

    internal void Bind(
        LanConnectChatChannelState state,
        Func<string, Task> send,
        Func<string, Task> retry,
        Func<bool>? blockingModalVisible = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(retry);

        bool restoreDraftFocus = _emojiPicker?.InvalidateBinding() == true;

        if (_state != null && !ReferenceEquals(_state, state))
        {
            _itemPreview?.Invalidate(LanConnectItemPreviewInvalidation.TabSwitched);
            CaptureCurrentViewState();
            if (_visibilityPublishSuppressionDepth == 0)
            {
                _state.SetVisible(false);
            }
        }

        _bindingGeneration++;
        _messageFocusRestoreGeneration++;
        _state = state;
        _boundContextGeneration = state.ContextGeneration;
        _send = send;
        _sendContent = null;
        _retry = retry;
        _blockingModalVisible = blockingModalVisible ?? NeverBlocking;
        _renderedRevision = -1;
        _renderedRows = null;
        ClearOperationStatus();
        _pendingUnknownConfirmation = null;
        // Only notices that arrive while this channel is bound may surface; anything recorded
        // before the bind is treated as already seen so a stale popup never appears on the
        // wrong channel.
        _seenModerationNoticeSequence = state.ModerationNoticeSequence;
        if (_unknownConfirmation != null && GodotObject.IsInstanceValid(_unknownConfirmation))
        {
            _unknownConfirmation.Hide();
        }
        if (_blockedNotice != null && GodotObject.IsInstanceValid(_blockedNotice))
        {
            _blockedNotice.Hide();
        }
        if (_draftEditor != null)
        {
            ApplyBoundState();
            if (restoreDraftFocus)
            {
                _draftEditor.FocusEditor();
            }
        }
    }

    internal void BindStructured(
        LanConnectChatChannelState state,
        Func<LanConnectChatContent, string, Task> send,
        Func<string, Task> retry,
        Func<bool>? blockingModalVisible = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(retry);
        Bind(state, _ => throw new InvalidOperationException("Structured chat binding requires content."), retry,
            blockingModalVisible);
        _send = null;
        _sendContent = send;
        if (_draftEditor != null)
        {
            ApplyBoundState();
        }
    }

    internal void ConfigureCombatRendering(
        Func<LanConnectRoomCombatRenderContext?>? contextProvider)
    {
        if (Equals(_combatRenderContextProvider, contextProvider))
        {
            return;
        }
        _combatRenderContextProvider = contextProvider;
        _combatRenderContext = null;
        _combatRenderContextInitialized = false;
        _renderedRevision = -1;
        _renderedRows = null;
        UpdateCombatRenderContext();
        if (_state != null && IsInsideTree())
        {
            Refresh();
        }
    }

    internal void ConfigureReferenceMode(
        Func<LanConnectChatChannelState, LanConnectReferenceModePresentation>? presentationProvider,
        Func<LanConnectChatChannelState, LanConnectReferenceModeSource, bool>? toggle)
    {
        _referencePresentationProvider = presentationProvider;
        _referenceToggle = toggle;
        _referencePresentation = default;
        RefreshReferenceModePresentation(force: true);
    }

    internal void SetScrollForTests(double offset, bool atBottom)
    {
        if (_state == null)
        {
            return;
        }

        _suppressScrollChange = true;
        if (_messagesScroll?.GetVScrollBar() is ScrollBar bar)
        {
            bar.Value = Math.Max(0, offset);
        }
        _suppressScrollChange = false;
        _state.SetVisible(true);
        _state.SetScrollState(offset, atBottom);
        Refresh();
    }

    internal Task RefreshForTests()
    {
        Refresh();
        return Task.CompletedTask;
    }

    internal void FocusDraft()
    {
        if (!InteractionBlocked &&
            _draftEditor != null &&
            GodotObject.IsInstanceValid(_draftEditor) &&
            _draftEditor.Editable)
        {
            _draftEditor.FocusEditor();
        }
    }

    internal bool TryInsertItemAndFocus(
        LanConnectChatChannelState expectedState,
        LanConnectItemRun run)
    {
        ArgumentNullException.ThrowIfNull(expectedState);
        ArgumentNullException.ThrowIfNull(run);
        if (!CanInsertItem(expectedState))
        {
            return false;
        }

        return _draftEditor!.InsertItem(run, _itemLinkPostInsertForTests);
    }

    internal bool TryInsertCombatReferenceAndFocus(
        LanConnectChatChannelState expectedState,
        LanConnectCombatRun run)
    {
        ArgumentNullException.ThrowIfNull(expectedState);
        ArgumentNullException.ThrowIfNull(run);
        if (!CanInsertCombatReference(expectedState))
        {
            return false;
        }

        return _draftEditor!.InsertCombatReference(run, _itemLinkPostInsertForTests);
    }

    internal bool CanInsertItem(LanConnectChatChannelState expectedState)
    {
        ArgumentNullException.ThrowIfNull(expectedState);
        return IsInsideTree() &&
               ReferenceEquals(_state, expectedState) &&
               expectedState.Presentation == LanConnectServerChatPresentation.Ready &&
               expectedState.ChatEnabled &&
               !InteractionBlocked &&
               _draftEditor != null &&
               GodotObject.IsInstanceValid(_draftEditor) &&
               _draftEditor.Editable;
    }

    internal bool CanInsertCombatReference(LanConnectChatChannelState expectedState) =>
        CanInsertItem(expectedState) &&
        expectedState.Channel == LanConnectChatChannel.Room &&
        expectedState.EnabledRichFeatures.RichContentVersion == 1 &&
        expectedState.EnabledRichFeatures.CombatRefVersion == 1;

    internal void ShowCombatRoomOnlyWarning()
    {
        SetOperationStatus("chat.combat.room_only");
        Refresh();
    }

    internal void ShowReferenceUnsupportedWarning()
    {
        SetOperationStatus("chat.reference.unsupported_target");
        Refresh();
    }

    internal VisibilityPublishScope SuppressVisibilityPublishing()
    {
        _visibilityPublishSuppressionDepth++;
        return new VisibilityPublishScope(this);
    }

    internal void SetItemLinkPostInsertForTests(Action? callback) =>
        _itemLinkPostInsertForTests = callback;

    internal void SetCompactLayout(bool compact)
    {
        _compactLayout = compact;
        if (UsesLobbyStyle)
        {
            // Lobby sidebar (§2.2 non-goal 1): unchanged fixed floor, no dynamic hug/cap.
            if (_messagesScroll != null && GodotObject.IsInstanceValid(_messagesScroll))
            {
                _messagesScroll.CustomMinimumSize = new Vector2(
                    0,
                    compact ? MessagesScrollCompactHeight : MessagesScrollFloorHeight);
            }
        }
        else
        {
            ApplyMessagesPlateHeight();
        }
        _draftEditor?.SetCompactLayout(compact);
        ApplySendButtonPresentation();
    }

    // Recomputes the messages ScrollContainer's own minimum height from the actual rendered
    // message-list height (HUD style only), so the plate hugs a few short messages instead
    // of always rendering at the old fixed floor. Reads the scrollbar's post-layout
    // MaxValue -- the same value, and the same Range.Changed trigger (see
    // OnScrollRangeChanged below), that the scroll-pin fix already relies on to avoid the
    // pre-layout stale reads that caused that historical bug (see
    // LanConnectChatScrollPinningTests). Compact viewport keeps a fixed height (no hug/cap):
    // a phone in portrait must not end up with a tall plate eating the screen.
    private void ApplyMessagesPlateHeight()
    {
        if (UsesLobbyStyle ||
            _messagesScroll == null ||
            !GodotObject.IsInstanceValid(_messagesScroll))
        {
            return;
        }

        ScrollBar bar = _messagesScroll.GetVScrollBar();
        float target = _compactLayout
            ? MessagesScrollCompactHeight
            : Mathf.Clamp((float)bar.MaxValue, MessagesScrollFloorHeight, MessagesScrollCapHeight);
        Vector2 desired = new(0f, target);
        if (_messagesScroll.CustomMinimumSize != desired)
        {
            _messagesScroll.CustomMinimumSize = desired;
        }
    }

    // The send button is a touch-only affordance for the dark-overlay HUD (room chat HUD
    // redesign spec §7.5): keyboard/mouse users already have Enter. The lobby sidebar is an
    // explicit non-goal (§2.2) -- its send button must stay visible regardless of pointer
    // mode, which is why UsesLobbyStyle short-circuits the gate below. Do not drop that
    // clause: Sidebar_send_button_stays_visible_regardless_of_pointer_mode guards it.
    internal void SetPointerMode(LanConnectPointerMode mode)
    {
        _pointerMode = mode;
        ApplySendButtonVisibility();
    }

    private void ApplySendButtonVisibility()
    {
        if (_sendButton != null && GodotObject.IsInstanceValid(_sendButton))
        {
            _sendButton.Visible = UsesLobbyStyle || _pointerMode == LanConnectPointerMode.Touch;
        }
    }

    internal void ReleaseDraftFocus()
    {
        if (DraftHasFocus)
        {
            _draftEditor!.ReleaseEditorFocus();
        }
    }

    internal void ClosePopup()
    {
        if (EmojiPickerVisible)
        {
            CloseEmojiPicker();
        }
        else if (ConfirmationPopupVisible)
        {
            _unknownConfirmation!.Hide();
            _pendingUnknownConfirmation = null;
        }
    }

    internal void CloseTransientUi(bool restoreFocus = false)
    {
        CloseEmojiPicker(restoreFocus);
        _pendingUnknownConfirmation = null;
        if (_unknownConfirmation != null && GodotObject.IsInstanceValid(_unknownConfirmation))
        {
            _unknownConfirmation.Hide();
        }
        _itemPreview?.Invalidate(LanConnectItemPreviewInvalidation.ContextCleared);
    }

    internal void CloseEmojiPicker(bool restoreDraftFocus = true)
    {
        if (EmojiPickerVisible)
        {
            _emojiPicker!.ClosePicker(restoreDraftFocus);
        }
    }

    internal void HandleDraftEnter(bool shiftPressed)
    {
        if (InteractionBlocked ||
            _draftEditor == null ||
            !GodotObject.IsInstanceValid(_draftEditor) ||
            !_draftEditor.Editable)
        {
            return;
        }

        if (shiftPressed)
        {
            _draftEditor.InsertNewline();
            return;
        }

        _ = SendDraftAsync();
    }

    internal IReadOnlyList<Control> GetFocusChainControls()
    {
        List<Control> controls = new();
        AddFocusable(controls, _messagesScroll);
        if (_newMessagesButton?.Visible == true)
        {
            AddFocusable(controls, _newMessagesButton);
        }
        AddFocusable(controls, _draftEditor?.FocusTarget);
        AddFocusable(controls, _emojiButton);
        AddFocusable(controls, _referenceButton);
        AddFocusable(controls, _sendButton);
        if (_messagesList != null && GodotObject.IsInstanceValid(_messagesList))
        {
            foreach (Node node in _messagesList.FindChildren(
                         LanConnectConstants.ChatRetryButtonPrefix + "*",
                         "Button",
                         recursive: true,
                         owned: false))
            {
                AddFocusable(controls, node as Button);
            }
        }
        return controls;
    }

    private void BuildControls()
    {
        // HUD style only (spec §5.1): the messages area and the input row each get their own
        // visually distinct plate, separated by a 10px gap, instead of the input reading as
        // continuous with the messages. The lobby sidebar is explicitly out of scope (§2.2
        // non-goal 1) and keeps titleRow/messagesScroll/newMessagesButton/inputRow as direct
        // children of this panel, unchanged -- see
        // Lobby_sidebar_shell_keeps_its_inline_surface_and_input_row_unchanged.
        AddThemeConstantOverride("separation", UsesLobbyStyle ? 8 : 10);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;

        Control messagesContainer = this;
        Control inputContainer = this;

        if (!UsesLobbyStyle)
        {
            // The messages plate has a transparent background: LanConnectRoomChatOverlay's
            // _panelFrame already paints the translucent shell behind it (PanelColor,
            // alpha 0.75), and painting the same translucent colour again here would stack
            // alpha and darken it. This plate exists so its Rect is a real sibling rect next
            // to the input plate's, which is what makes the 10px gap between them measurable
            // and visible on screen.
            PanelContainer messagesPlate = new()
            {
                Name = "ChatMessagesPlate",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill
            };
            messagesPlate.AddThemeStyleboxOverride("panel", new StyleBoxFlat
            {
                BgColor = Colors.Transparent,
                CornerRadiusTopLeft = 4,
                CornerRadiusTopRight = 4,
                CornerRadiusBottomLeft = 4,
                CornerRadiusBottomRight = 4
            });
            AddChild(messagesPlate);

            VBoxContainer messagesStack = new()
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill
            };
            messagesStack.AddThemeConstantOverride("separation", 8);
            messagesPlate.AddChild(messagesStack);
            messagesContainer = messagesStack;

            // Independent floating input bar (spec §5.1 / §3.2 reference-mod colours).
            PanelContainer inputPlate = new()
            {
                Name = "ChatInputPlate",
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            inputPlate.AddThemeStyleboxOverride("panel", new StyleBoxFlat
            {
                BgColor = new Color(0.08f, 0.08f, 0.15f, 0.9f),
                BorderColor = new Color(0.3f, 0.35f, 0.5f, 0.6f),
                BorderWidthLeft = 1,
                BorderWidthTop = 1,
                BorderWidthRight = 1,
                BorderWidthBottom = 1,
                CornerRadiusTopLeft = 6,
                CornerRadiusTopRight = 6,
                CornerRadiusBottomLeft = 6,
                CornerRadiusBottomRight = 6,
                ContentMarginLeft = 10,
                ContentMarginTop = 8,
                ContentMarginRight = 10,
                ContentMarginBottom = 8
            });
            AddChild(inputPlate);
            inputContainer = inputPlate;
        }

        HBoxContainer titleRow = new();
        titleRow.AddThemeConstantOverride("separation", UsesLobbyStyle ? 8 : 10);
        messagesContainer.AddChild(titleRow);

        if (UsesLobbyStyle)
        {
            titleRow.AddChild(new TextureRect
            {
                Name = "ChatChannelTitleIcon",
                Texture = _icons.Get("message-circle", 18, AccentColor),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                CustomMinimumSize = new Vector2(18, 18),
                MouseFilter = MouseFilterEnum.Ignore
            });
        }

        _titleLabel = CreateLabel(DisplayText(Localize("chat.title.server")), 16, TextStrongColor);
        _titleLabel.Name = "ChatChannelTitle";
        _titleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        titleRow.AddChild(_titleLabel);

        _statusLabel = CreateLabel(string.Empty, 12, TextMutedColor);
        _statusLabel.Name = LanConnectConstants.ChatStatusLabelName;
        _statusLabel.HorizontalAlignment = HorizontalAlignment.Right;
        _statusLabel.ClipText = true;
        _statusLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _statusLabel.CustomMinimumSize = Vector2.Zero;
        _statusLabel.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        titleRow.AddChild(_statusLabel);

        _messagesScroll = new ScrollContainer
        {
            Name = LanConnectConstants.ChatMessagesScrollName,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true,
            CustomMinimumSize = new Vector2(0, MessagesScrollFloorHeight),
            FocusMode = FocusModeEnum.All
        };
        messagesContainer.AddChild(_messagesScroll);

        _messagesList = new VBoxContainer
        {
            Name = LanConnectConstants.ChatMessagesListName,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _messagesList.AddThemeConstantOverride("separation", 6);
        _messagesScroll.AddChild(_messagesList);
        ScrollBar messagesScrollBar = _messagesScroll.GetVScrollBar();
        messagesScrollBar.Connect(
            Godot.Range.SignalName.ValueChanged,
            Callable.From<double>(OnScrollChanged));
        messagesScrollBar.Connect(
            Godot.Range.SignalName.Changed,
            Callable.From(OnScrollRangeChanged));
        if (UsesLobbyStyle)
        {
            ApplyLobbyScrollBarStyle(messagesScrollBar);
        }

        _newMessagesButton = CreateButton(string.Empty, accent: false);
        _newMessagesButton.Name = LanConnectConstants.ChatNewMessagesButtonName;
        _newMessagesButton.CustomMinimumSize = LanConnectHudLegibility.EnsureTouchTarget(new Vector2(0, 34));
        _newMessagesButton.Visible = false;
        _newMessagesButton.Connect(Button.SignalName.Pressed, Callable.From(ScrollToBottom));
        messagesContainer.AddChild(_newMessagesButton);

        _reviewIndicator = BuildReviewIndicator();
        inputContainer.AddChild(_reviewIndicator);

        HBoxContainer inputRow = new();
        inputRow.AddThemeConstantOverride("separation", UsesLobbyStyle ? 6 : 8);
        inputContainer.AddChild(inputRow);

        _draftEditor = new LanConnectRichDraftEditor(
            _localizer,
            () => CurrentLocale,
            ChatVisualStyle)
        {
            Name = LanConnectConstants.ChatRichDraftEditorName,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _draftEditor.SubmitRequested += () => HandleDraftEnter(shiftPressed: false);
        _draftEditor.DraftChanged += OnRichDraftChanged;
        inputRow.AddChild(_draftEditor);

        _emojiButton = CreateButton(string.Empty, accent: false);
        _emojiButton.Name = LanConnectEmojiPicker.ToggleButtonName;
        // Lobby glass: a blue icon on a blue frosted button is unreadable — use the muted text tone.
        _emojiButton.Icon = _icons.Get("smile", 20, UsesLobbyStyle ? LobbyTextMutedColor : AccentColor);
        _emojiButton.ExpandIcon = true;
        _emojiButton.TooltipText = Localize("chat.tooltip.emoji_picker");
        _emojiButton.AccessibilityName = Localize("chat.emoji.button");
        _emojiButton.CustomMinimumSize =
            LanConnectHudLegibility.EnsureTouchTarget(new Vector2(UsesLobbyStyle ? 42 : 38, 42));
        _emojiButton.SizeFlagsVertical = SizeFlags.ExpandFill;
        _emojiButton.Visible = false;
        _emojiButton.Connect(
            Button.SignalName.Pressed,
            Callable.From(() => _emojiPicker?.OpenPicker()));
        inputRow.AddChild(_emojiButton);

        _referenceButton = CreateButton(string.Empty, accent: false);
        _referenceButton.Name = LanConnectConstants.ChatReferenceButtonName;
        _referenceButton.Icon = _icons.Get("link-2", 20, UsesLobbyStyle ? LobbyTextMutedColor : AccentColor);
        _referenceButton.ExpandIcon = true;
        _referenceButton.ToggleMode = true;
        _referenceButton.TooltipText = Localize("chat.reference.tooltip");
        _referenceButton.AccessibilityName = Localize("chat.reference.action");
        _referenceButton.CustomMinimumSize = new Vector2(44, 44);
        _referenceButton.SizeFlagsVertical = SizeFlags.ExpandFill;
        _referenceButton.Visible = false;
        _referenceButton.Connect(Button.SignalName.Pressed, Callable.From(() =>
        {
            if (_state != null)
            {
                if (_referenceToggle != null)
                {
                    _referenceToggle(_state, LanConnectReferenceModeSource.TouchButton);
                }
                else
                {
                    LanConnectLobbyRuntime.Instance?.ToggleReferenceMode(
                        _state,
                        LanConnectReferenceModeSource.TouchButton);
                }
            }
            RefreshReferenceModePresentation(force: true);
        }));
        inputRow.AddChild(_referenceButton);

        _sendButton = CreateButton(Localize("chat.action.send"), accent: true);
        _sendButton.AccessibilityName = Localize("chat.action.send");
        _sendButton.Name = LanConnectConstants.ChatSendButtonName;
        _sendButton.Icon = _icons.Get(
            "send",
            18,
            UsesLobbyStyle ? LobbyPrimaryForegroundColor : TextStrongColor);
        _sendButton.ExpandIcon = true;
        _sendButton.CustomMinimumSize =
            LanConnectHudLegibility.EnsureTouchTarget(new Vector2(UsesLobbyStyle ? 80 : 74, 42));
        _sendButton.SizeFlagsVertical = SizeFlags.ExpandFill;
        _sendButton.Connect(Button.SignalName.Pressed, Callable.From(() =>
        {
            _ = SendDraftAsync();
        }));
        inputRow.AddChild(_sendButton);

        _unknownConfirmation = new ConfirmationDialog
        {
            Name = "DisconnectedUnknownConfirmation",
            Title = Localize("chat.confirm.title"),
            DialogText = Localize("chat.confirm.delivery_unknown"),
            OkButtonText = Localize("chat.action.resend"),
            CancelButtonText = Localize("chat.action.cancel")
        };
        LanConnectLobbyFonts.Apply(_unknownConfirmation);
        _unknownConfirmation.Connect(
            ConfirmationDialog.SignalName.Confirmed,
            Callable.From(() =>
            {
                _ = SendConfirmedUnknownAsync();
            }));
        AddChild(_unknownConfirmation);

        _blockedNotice = new AcceptDialog
        {
            Name = "ContentBlockedNotice",
            Title = Localize("chat.review.blocked_title"),
            DialogText = Localize("chat.review.blocked"),
            OkButtonText = Localize("chat.emoji.check")
        };
        LanConnectLobbyFonts.Apply(_blockedNotice);
        AddChild(_blockedNotice);

        _emojiPicker = new LanConnectEmojiPicker
        {
            ChatVisualStyle = ChatVisualStyle
        };
        _emojiPicker.Bind(
            _draftEditor,
            LanConnectChatEmojiSet.Version1,
            _icons,
            AccentColor,
            Localize);
        _emojiPicker.FocusExitRequested += backwards =>
        {
            if (backwards)
            {
                _draftEditor?.FocusEditor();
            }
            else if (_referenceButton is { Visible: true, Disabled: false })
            {
                _referenceButton.GrabFocus();
            }
            else
            {
                _sendButton?.GrabFocus();
            }
        };
        AddChild(_emojiPicker);

        _itemPreview = new LanConnectItemPreview();
        AddChild(_itemPreview);
        _itemPreview.ConfigureAccessibility(Localize("chat.preview.close"));

        Connect(CanvasItem.SignalName.VisibilityChanged, Callable.From(UpdateStateVisibility));
    }

    // Compact, low-noise floating bar pinned directly above the input row (spec: AI review
    // UX). It is the only place an under-review message is visible: the optimistic local entry
    // is hidden from the public message list while the server-side AI review runs, and this
    // indicator carries no message content -- just the "under review" cue.
    private PanelContainer BuildReviewIndicator()
    {
        PanelContainer indicator = new()
        {
            Name = "ChatReviewIndicator",
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        indicator.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = UsesLobbyStyle ? LobbySecondaryColor : new Color(0.10f, 0.10f, 0.17f, 0.9f),
            BorderColor = new Color(WarningColor, 0.55f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 10,
            ContentMarginTop = 5,
            ContentMarginRight = 10,
            ContentMarginBottom = 5
        });

        HBoxContainer row = new()
        {
            MouseFilter = MouseFilterEnum.Ignore,
            Alignment = BoxContainer.AlignmentMode.Center
        };
        row.AddThemeConstantOverride("separation", 6);
        indicator.AddChild(row);

        row.AddChild(new TextureRect
        {
            Name = "ChatReviewIndicatorIcon",
            Texture = _icons.Get("shield", 14, WarningColor),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            CustomMinimumSize = new Vector2(14, 14),
            MouseFilter = MouseFilterEnum.Ignore
        });

        Label label = CreateLabel(Localize("chat.review.pending"), 12, WarningColor);
        label.Name = "ChatReviewIndicatorLabel";
        label.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(label);
        return indicator;
    }

    private void UpdateReviewIndicator()
    {
        if (_reviewIndicator == null || !GodotObject.IsInstanceValid(_reviewIndicator))
        {
            return;
        }

        bool reviewPending = _state?.HasReviewPending == true;
        if (_reviewIndicator.Visible != reviewPending)
        {
            _reviewIndicator.Visible = reviewPending;
        }
    }

    private void ConsumeModerationNotice()
    {
        if (_state == null)
        {
            return;
        }

        long noticeSequence = _state.ModerationNoticeSequence;
        if (noticeSequence == _seenModerationNoticeSequence)
        {
            return;
        }

        _seenModerationNoticeSequence = noticeSequence;
        switch (_state.ModerationNotice)
        {
            case LanConnectChatModerationNotice.ContentBlocked:
                if (_blockedNotice != null && GodotObject.IsInstanceValid(_blockedNotice))
                {
                    _blockedNotice.PopupCentered(new Vector2I(420, 160));
                }
                break;
            case LanConnectChatModerationNotice.ModerationBusy:
                SetOperationStatus("chat.review.busy");
                Refresh();
                break;
        }
    }

    private void ApplyBoundState()
    {
        if (_state == null ||
            _draftEditor == null ||
            !GodotObject.IsInstanceValid(_draftEditor))
        {
            return;
        }

        UpdateResolverContext();
        UpdateCombatRenderContext();
        UpdateLocalizedLocale();

        _draftEditor.Bind(
            _state.RichDraft,
            _state.EnabledRichFeatures,
            LanConnectConfig.GetEffectivePlayerDisplayName(),
            AccessibleDraftLabel,
            CopyDraftLabel);
        _draftEditor.SetCompactLayout(_compactLayout);
        PublishStateVisibility();
        Refresh();
    }

    private void ResetForContextChange()
    {
        if (_state == null)
        {
            return;
        }

        bool restoreDraftFocus = _emojiPicker?.InvalidateBinding() == true;
        _itemPreview?.Invalidate(LanConnectItemPreviewInvalidation.ContextCleared);

        _bindingGeneration++;
        _messageFocusRestoreGeneration++;
        long currentContext = _state.ContextGeneration;
        _sendInFlight.RemoveWhere(key =>
            ReferenceEquals(key.State, _state) && key.ContextGeneration != currentContext);
        _retryInFlight.RemoveWhere(key =>
            ReferenceEquals(key.State, _state) && key.ContextGeneration != currentContext);
        _boundContextGeneration = currentContext;
        _renderedRevision = -1;
        _renderedRows = null;
        ClearOperationStatus();
        _pendingUnknownConfirmation = null;
        _seenModerationNoticeSequence = _state.ModerationNoticeSequence;
        if (_unknownConfirmation != null && GodotObject.IsInstanceValid(_unknownConfirmation))
        {
            _unknownConfirmation.Hide();
        }
        if (_blockedNotice != null && GodotObject.IsInstanceValid(_blockedNotice))
        {
            _blockedNotice.Hide();
        }
        ApplyBoundState();
        if (restoreDraftFocus)
        {
            _draftEditor?.FocusEditor();
        }
    }

    private void CaptureCurrentViewState()
    {
        if (_state == null)
        {
            return;
        }

        if (_messagesScroll != null &&
            GodotObject.IsInstanceValid(_messagesScroll) &&
            _messagesScroll.GetVScrollBar() is ScrollBar bar)
        {
            _state.SetScrollState(bar.Value, IsNearBottom(bar));
        }
    }

    private void Refresh()
    {
        if (!TryCaptureBinding(out ChatBinding binding) ||
            _messagesList == null || !GodotObject.IsInstanceValid(_messagesList) ||
            _draftEditor == null || !GodotObject.IsInstanceValid(_draftEditor) ||
            _sendButton == null || !GodotObject.IsInstanceValid(_sendButton))
        {
            return;
        }

        LanConnectChatChannelState state = binding.State;
        long renderedRevision = state.Revision;
        IReadOnlyList<ServerChatMessageState> messages = state.Messages;
        // Local messages do not enter the public list before the final ACK. This prevents a
        // sensitive message from flashing optimistically during the short interval between
        // send and chat_review_pending. Reviewing is represented only by the compact indicator.
        List<ServerChatMessageState> visibleMessages = new(messages.Count);
        foreach (ServerChatMessageState message in messages)
        {
            if (IsVisibleInPublicMessageList(message))
            {
                visibleMessages.Add(message);
            }
        }
        bool atBottom = state.IsAtBottom;
        double scrollOffset = state.ScrollOffset;
        List<string> fingerprints = BuildRowFingerprints(state, visibleMessages);
        bool changed = _renderedRows == null || !_renderedRows.SequenceEqual(fingerprints);
        string focusedMessageControlName = changed ? FocusedDescendantName(_messagesList) : string.Empty;
        Control? anchor = null;
        float anchorY = 0;
        if (changed)
        {
            _messageLayoutGeneration++;
            _suppressScrollChange = true;
            try
            {
                var plan = ChatRowPlan.Build(_renderedRows, fingerprints);
                var previous = _messagesList.GetChildren();
                if (plan.Removed.Count > 0 || _renderedRows == null)
                    _itemPreview?.Invalidate(LanConnectItemPreviewInvalidation.MessageRemoved);

                if (_renderedRows == null || _renderedRows.Count == 0)
                {
                    foreach (Node child in previous)
                    {
                        _messagesList.RemoveChild(child);
                        child.QueueFree();
                    }
                }
                else
                {
                    foreach (int old in plan.Removed)
                    {
                        _messagesList.RemoveChild(previous[old]);
                        previous[old].QueueFree();
                    }
                    // Release index-based names before a prepend, eviction or reorder.
                    for (int i = 0; i < plan.Source.Length; i++)
                    {
                        int old = plan.Source[i];
                        if (old < 0) continue;
                        Control row = (Control)previous[old];
                        if (!atBottom && anchor == null && row.Position.Y + row.Size.Y > scrollOffset)
                        {
                            anchor = row;
                            anchorY = row.Position.Y;
                        }
                        if (old != i) row.Name = $"MovingChatRow{old}";
                    }
                }

                if (visibleMessages.Count == 0)
                {
                    Label empty = CreateLabel(Localize("chat.empty"), 13, TextMutedColor);
                    empty.HorizontalAlignment = HorizontalAlignment.Center;
                    _messagesList.AddChild(empty);
                }
                for (int i = 0; i < visibleMessages.Count; i++)
                {
                    int old = plan.Source[i];
                    if (old == i && previous[old].GetIndex() == i) continue;
                    Control row = old < 0 ? BuildMessageRow(state, visibleMessages[i], i) : (Control)previous[old];
                    if (old < 0) _messagesList.AddChild(row);
                    else if (old != i) row.Name = $"ChatMessageRow{i}";
                    if (row.GetIndex() != i) _messagesList.MoveChild(row, i);
                }
                _renderedRows = fingerprints;
            }
            finally
            {
                _suppressScrollChange = false;
            }
        }

        if (!IsBindingCurrent(binding))
        {
            return;
        }

        _draftEditor.UpdateBudgetContext(
            state.EnabledRichFeatures,
            LanConnectConfig.GetEffectivePlayerDisplayName());
        if (changed) RestoreMessageFocus(binding, focusedMessageControlName);
        UpdateAvailability();
        UpdateNewMessagesButton();
        _renderedRevision = renderedRevision;
        if (!changed) return;
        if (atBottom)
        {
            Callable.From(() => ScrollToBottomWithoutConsumingState(binding.Generation)).CallDeferred();
        }
        else if (scrollOffset > 0 || anchor != null)
        {
            long interactionGeneration = _scrollInteractionGeneration;
            TaskHelper.RunSafely(RestoreSavedScrollOffsetAfterLayoutAsync(
                binding,
                scrollOffset,
                interactionGeneration, _messageLayoutGeneration, anchor, anchorY));
        }
    }

    private Control BuildMessageRow(
        LanConnectChatChannelState state,
        ServerChatMessageState message,
        int index)
    {
        // The lobby sidebar (LanConnectChatVisualStyle.LobbySidebar) is explicitly out of
        // scope for the HUD redesign (spec §2.2 non-goal 1): bubble, metadata row, and
        // timestamp all stay pixel-for-pixel as they were. Only the HUD/dark-overlay style
        // gets the flattened single-line treatment.
        return UsesLobbyStyle
            ? BuildLobbyMessageRow(state, message, index)
            : BuildFlatMessageRow(state, message, index);
    }

    internal Action<string> CopyMessageText { get; init; } = DisplayServer.ClipboardSet;

    private Control BuildLobbyMessageRow(
        LanConnectChatChannelState state,
        ServerChatMessageState message,
        int index)
    {
        PanelContainer row = new();
        row.Name = $"ChatMessageRow{index}";
        row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddThemeStyleboxOverride("panel", CreatePanelStyle(message.IsLocal));

        VBoxContainer body = new();
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        body.AddThemeConstantOverride("separation", 3);
        row.AddChild(body);

        HBoxContainer metadata = new();
        metadata.AddThemeConstantOverride("separation", 8);
        body.AddChild(metadata);

        Label sender = CreateLabel(
            string.IsNullOrWhiteSpace(message.SenderName)
                ? Localize("chat.unknown_player")
                : message.SenderName,
            12,
            message.IsLocal ? AccentColor : TextStrongColor);
        sender.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        sender.ClipText = true;
        sender.CustomMinimumSize = Vector2.Zero;
        sender.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        metadata.AddChild(sender);

        Label timestamp = CreateLabel(message.SentAt.ToLocalTime().ToString("HH:mm"), 11, TextMutedColor);
        LanConnectRichMessageView content = BuildMessageContent(message);
        // Let the timestamp share the hit target without adding a line or taking draft focus.
        Button copy = new()
        {
            Name = "CopyMessage", Flat = true, FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            CustomMinimumSize = new Vector2(64, 16),
            TooltipText = Localize("chat.action.copy"), AccessibilityName = Localize("chat.action.copy")
        };
        foreach (string stateName in new[] { "normal", "hover", "pressed", "focus" })
            copy.AddThemeStyleboxOverride(stateName, new StyleBoxEmpty());
        metadata.AddChild(copy);
        timestamp.MouseFilter = MouseFilterEnum.Ignore;
        timestamp.VerticalAlignment = VerticalAlignment.Center;
        timestamp.HorizontalAlignment = HorizontalAlignment.Right;
        copy.AddChild(timestamp);
        timestamp.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        timestamp.OffsetLeft = 22;
        Texture2D original = _icons.Get("copy", 14, TextMutedColor);
        TextureRect glyph = new()
        {
            Name = "CopyGlyph", Texture = original, MouseFilter = MouseFilterEnum.Ignore,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepCentered
        };
        copy.AddChild(glyph);
        glyph.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterLeft);
        glyph.OffsetLeft = 0;
        glyph.OffsetRight = 16;
        glyph.OffsetTop = -8;
        glyph.OffsetBottom = 8;
        Godot.Timer reset = new() { OneShot = true, WaitTime = 1.5, IgnoreTimeScale = true };
        copy.AddChild(reset);
        reset.Timeout += () => glyph.Texture = original;
        copy.Pressed += () =>
        {
            CopyMessageText(content.CopyText);
            glyph.Texture = _icons.Get("check", 14, LanConnectLobbyThemes.Current.Palette.Success);
            reset.Start();
        };
        body.AddChild(content);

        string deliveryText = DeliveryText(message);
        if (!string.IsNullOrEmpty(deliveryText))
        {
            HBoxContainer deliveryRow = new();
            deliveryRow.AddThemeConstantOverride("separation", 8);
            body.AddChild(deliveryRow);

            Label delivery = CreateLabel(
                deliveryText,
                12,
                message.Delivery == ServerChatDeliveryState.Failed ? DangerColor : WarningColor);
            delivery.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            delivery.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            deliveryRow.AddChild(delivery);

            if (message.Delivery is ServerChatDeliveryState.Failed or ServerChatDeliveryState.DeliveryUnknown)
            {
                string stableKey = RetryStableKey(message, index);
                Button retryButton = CreateButton(Localize("chat.action.retry"), accent: false);
                retryButton.AccessibilityName = Localize("chat.action.retry");
                retryButton.Name = LanConnectConstants.ChatRetryButtonPrefix + RetryNodeSuffix(message, index);
                retryButton.Icon = _icons.Get("refresh-cw", 16, TextStrongColor);
                retryButton.ExpandIcon = true;
                retryButton.FocusMode = FocusModeEnum.All;
                retryButton.CustomMinimumSize = new Vector2(64, 34);
                retryButton.Disabled = _retryInFlight.Contains(
                    new RetryOperationKey(state, state.ContextGeneration, stableKey));
                retryButton.Connect(
                    Control.SignalName.FocusEntered,
                    Callable.From(() => _messageFocusRestoreGeneration++));
                retryButton.Connect(
                    Button.SignalName.Pressed,
                    Callable.From(() =>
                    {
                        _ = RetryMessageAsync(message, stableKey, retryButton);
                    }));
                deliveryRow.AddChild(retryButton);
            }
        }

        return row;
    }

    // Flattened HUD message row (room-chat-HUD-redesign phase 3, Task 3): a combat-log
    // style single line -- coloured sender name, then a separator or verb phrase, then the
    // content spans -- all inside one LanConnectRichMessageView. No bubble, no metadata
    // row, no always-on timestamp label; the timestamp moves to a hover tooltip on the row.
    //
    // BuildMessageContent() is not called here and is not modified: it already wraps its
    // spans in its own LanConnectRichMessageView instance, and the name span has to live in
    // the *same* view as the content (so a single inline reference/selection/copy surface
    // covers the whole line). Instead this reuses the same untouched BuildMessageSpan /
    // BuildMessageSpanFallback segment mappers that BuildMessageContent uses internally
    // (via BuildSegmentSpans below), so both paths render any given segment identically.
    private Control BuildFlatMessageRow(
        LanConnectChatChannelState state,
        ServerChatMessageState message,
        int index)
    {
        HBoxContainer row = new();
        row.Name = $"ChatMessageRow{index}";
        row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddThemeConstantOverride("separation", 6);
        row.TooltipText = message.SentAt.ToLocalTime().ToString("HH:mm");

        IReadOnlyList<LanConnectChatSegment> segments = ResolveMessageSegments(message);
        TraceReferenceSegments(message.Content != null, segments);
        LanConnectItemRefSegment? soleItemReference = SingleItemReferenceOrNull(segments);
        string? verbPhrase = soleItemReference == null
            ? null
            : LanConnectChatVerbPhrase.PhraseFor(soleItemReference, _localizer, CurrentLocale);

        List<LanConnectRichMessageSpan> spans = new() { NameSpan(message) };
        if (soleItemReference != null && verbPhrase != null)
        {
            // Verb phrasing only applies to a message that is exactly one item reference
            // (plus optional whitespace-only text) -- see SingleItemReferenceOrNull. A
            // mixed message (reference alongside real text) keeps the plain form below.
            spans.Add(PlainSpan(" " + verbPhrase, " " + verbPhrase));
            spans.AddRange(BuildSegmentSpans([soleItemReference]));
        }
        else
        {
            string separator = PlainMessageSeparator();
            spans.Add(PlainSpan(separator, separator));
            spans.AddRange(BuildSegmentSpans(segments));
        }

        LanConnectRichMessageView view = new(spans, 16, GetThemeDefaultFont());
        view.ReferenceHoverStarted += OnMessageReferenceHoverStarted;
        view.ReferenceHoverEnded += () =>
            _itemPreview?.Invalidate(LanConnectItemPreviewInvalidation.PointerExited);
        view.ReferencePressed += OnMessageReferencePressed;
        row.AddChild(view);

        string deliveryText = DeliveryText(message);
        if (!string.IsNullOrEmpty(deliveryText))
        {
            if (message.Delivery is ServerChatDeliveryState.Failed or ServerChatDeliveryState.DeliveryUnknown)
            {
                // Delivery-failure state: collapsed from its own row plus a 64x34 button
                // into a small inline control at the end of the line. FocusMode stays All
                // so it remains Tab-reachable and Enter-triggerable -- shrinking it
                // visually must not cost keyboard accessibility.
                string stableKey = RetryStableKey(message, index);
                Button retryButton = CreateButton(Localize("chat.action.retry"), accent: false);
                retryButton.AccessibilityName = Localize("chat.action.retry");
                retryButton.TooltipText = deliveryText;
                retryButton.Name = LanConnectConstants.ChatRetryButtonPrefix + RetryNodeSuffix(message, index);
                retryButton.Icon = _icons.Get("refresh-cw", 16, TextStrongColor);
                retryButton.ExpandIcon = true;
                retryButton.FocusMode = FocusModeEnum.All;
                // Touch axis must clear the 44px floor (spec §6 item 4); failed messages are
                // the exception rather than the rule, so a taller row here is an acceptable
                // trade for a reliably tappable control.
                retryButton.CustomMinimumSize = LanConnectHudLegibility.EnsureTouchTarget(new Vector2(44, 28));
                retryButton.Disabled = _retryInFlight.Contains(
                    new RetryOperationKey(state, state.ContextGeneration, stableKey));
                retryButton.Connect(
                    Control.SignalName.FocusEntered,
                    Callable.From(() => _messageFocusRestoreGeneration++));
                retryButton.Connect(
                    Button.SignalName.Pressed,
                    Callable.From(() =>
                    {
                        _ = RetryMessageAsync(message, stableKey, retryButton);
                    }));

                // Android has no hover, so the tooltip above is invisible to touch players --
                // this short always-visible marker is the state cue (spec §5.2); the full
                // reason stays in the tooltip as progressive disclosure.
                Label stateLabel = CreateLabel(
                    Localize("chat.delivery.not_delivered"),
                    12,
                    message.Delivery == ServerChatDeliveryState.Failed ? DangerColor : WarningColor);
                row.AddChild(stateLabel);
                row.AddChild(retryButton);
            }
            else
            {
                Label delivery = CreateLabel(deliveryText, 12, WarningColor);
                row.AddChild(delivery);
            }
        }

        return row;
    }

    private static IReadOnlyList<LanConnectChatSegment> ResolveMessageSegments(ServerChatMessageState message)
    {
        IReadOnlyList<LanConnectChatSegment> segments = message.Content?.Segments ??
            Array.Empty<LanConnectChatSegment>();
        return segments.Count == 0 ? [new LanConnectTextSegment(message.Text)] : segments;
    }

    // Verb phrasing (spec §5.5) only reads well when the message is a single shared
    // reference with nothing else attached: exactly one item-reference segment, plus
    // optionally whitespace-only text. Anything else -- a second segment of any kind, or
    // real text alongside the reference -- falls back to the plain "Name：content" form;
    // mixing verb phrasing into a message that also carries real text is what produces the
    // awkward "shared a relic: some text [X] more text" shape from the reference mod that
    // this rule is deliberately avoiding.
    private static LanConnectItemRefSegment? SingleItemReferenceOrNull(
        IReadOnlyList<LanConnectChatSegment> segments)
    {
        LanConnectItemRefSegment? found = null;
        foreach (LanConnectChatSegment segment in segments)
        {
            switch (segment)
            {
                case LanConnectItemRefSegment item when found == null:
                    found = item;
                    break;
                case LanConnectTextSegment text when string.IsNullOrWhiteSpace(text.Text):
                    break;
                default:
                    return null;
            }
        }
        return found;
    }

    private LanConnectRichMessageSpan NameSpan(ServerChatMessageState message)
    {
        string senderDisplay = string.IsNullOrWhiteSpace(message.SenderName)
            ? Localize("chat.unknown_player")
            : message.SenderName;
        Color nameColor = LanConnectChatNameColor.ForSender(message.SenderName, message.IsLocal);
        return new LanConnectRichMessageSpan(senderDisplay, senderDisplay, senderDisplay, nameColor, null, null);
    }

    // Mirrors the segment -> span loop inside BuildMessageContent (not shared with it -- see
    // the BuildFlatMessageRow comment above) so the flattened row renders every segment
    // through the same untouched BuildMessageSpan / BuildMessageSpanFallback mappers.
    private List<LanConnectRichMessageSpan> BuildSegmentSpans(IReadOnlyList<LanConnectChatSegment> segments)
    {
        List<LanConnectRichMessageSpan> spans = new(segments.Count);
        for (int index = 0; index < segments.Count; index++)
        {
            LanConnectChatSegment segment = segments[index];
            try
            {
                spans.Add(BuildMessageSpan(segment));
            }
            catch (Exception exception)
            {
                LanConnectReferenceDiagnostics.Shared.Failure("render", "segment_exception", exception,
                    ("content_kind", segment.GetType().Name));
                spans.Add(BuildMessageSpanFallback(segment));
            }
        }
        return spans;
    }

    // No existing code picks separator punctuation by locale -- the only Chinese/English
    // branch point anywhere in this file is LanConnectChatLocalizer's own table lookup, and
    // adding a table entry is out of scope for this task (it is not in the Task 3 file
    // list, and it would touch LanConnectChatLocalizerTests' full key-set snapshot). So
    // there is no existing precedent to reuse for this one punctuation choice. English
    // keeps the "Label: value" colon-space convention already used throughout the English
    // table (e.g. chat.delivery.failed = "Send failed: {0}"); Chinese uses the full-width
    // colon with no space, matching chat.delivery.failed / chat.verb.shared.* in the
    // Chinese table (e.g. "发送失败：{0}").
    private bool IsChineseLocale()
    {
        string locale = CurrentLocale.Trim().Replace('_', '-');
        return locale.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase) ||
            locale.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase);
    }

    private string PlainMessageSeparator() => IsChineseLocale() ? "：" : ": ";

    private LanConnectRichMessageView BuildMessageContent(ServerChatMessageState message)
    {
        IReadOnlyList<LanConnectChatSegment> segments = message.Content?.Segments ??
            Array.Empty<LanConnectChatSegment>();
        if (segments.Count == 0)
        {
            segments = [new LanConnectTextSegment(message.Text)];
        }

        TraceReferenceSegments(message.Content != null, segments);
        List<LanConnectRichMessageSpan> spans = new(segments.Count);
        for (int index = 0; index < segments.Count; index++)
        {
            LanConnectChatSegment segment = segments[index];
            try
            {
                spans.Add(BuildMessageSpan(segment));
            }
            catch (Exception exception)
            {
                LanConnectReferenceDiagnostics.Shared.Failure("render", "segment_exception", exception,
                    ("content_kind", segment.GetType().Name));
                spans.Add(BuildMessageSpanFallback(segment));
            }
        }

        LanConnectRichMessageView view = new(spans, 14, GetThemeDefaultFont());
        view.ReferenceHoverStarted += OnMessageReferenceHoverStarted;
        view.ReferenceHoverEnded += () =>
            _itemPreview?.Invalidate(LanConnectItemPreviewInvalidation.PointerExited);
        view.ReferencePressed += OnMessageReferencePressed;
        return view;
    }

    private static void TraceReferenceSegments(bool structured, IReadOnlyList<LanConnectChatSegment> segments)
    {
        LanConnectReferenceDiagnostics.Shared.Write("render", structured ? "structured_content" : "text_only",
            ("content_kind", structured ? "structured" : "text"), ("segments", segments.Count),
            ("item_refs", segments.Count(segment => segment is LanConnectItemRefSegment)));
    }

    private LanConnectRichMessageSpan BuildMessageSpanFallback(LanConnectChatSegment segment) => segment switch
    {
        LanConnectPowerStateSegment => PlainSpan(
            Localize("chat.unknown_power"),
            Localize("chat.copy.power")),
        LanConnectTargetRefSegment => PlainSpan(
            Localize("chat.target_expired"),
            Localize("chat.copy.player")),
        LanConnectItemRefSegment item => PlainSpan(
            UnknownItemLabel(UnknownResolvedItem(item.ItemType)),
            ItemCopyPlaceholder(item.ItemType)),
        LanConnectTextSegment text => PlainSpan(text.Text, text.Text),
        LanConnectEmojiSegment => PlainSpan(
            Localize("chat.unknown_emoji"),
            Localize("chat.copy.emoji")),
        _ => PlainSpan(
            Localize("chat.unknown_content"),
            Localize("chat.copy.entity"))
    };

    private LanConnectRichMessageSpan BuildMessageSpan(LanConnectChatSegment segment)
    {
        switch (segment)
        {
            case LanConnectTextSegment text:
                return PlainSpan(text.Text, text.Text);
            case LanConnectEmojiSegment emoji:
                if (!LanConnectChatEmojiSet.TryGet(emoji.EmojiId, out LanConnectEmojiDescriptor descriptor))
                {
                    return BuildMessageSpanFallback(segment);
                }
                return new LanConnectRichMessageSpan(
                    string.Empty,
                    Localize("chat.copy.emoji"),
                    Localize(descriptor.LabelKey),
                    AccentColor,
                    _icons.Get(descriptor.LucideIcon, 20, AccentColor),
                    null);
            case LanConnectItemRefSegment item:
                return BuildItemSpan(item);
            case LanConnectPowerStateSegment power:
                return BuildCombatSpan(new LanConnectCombatRun(power));
            case LanConnectTargetRefSegment target:
                return BuildCombatSpan(new LanConnectCombatRun(target));
            default:
                return BuildMessageSpanFallback(segment);
        }
    }

    private LanConnectRichMessageSpan BuildCombatSpan(LanConnectCombatRun run)
    {
        LanConnectResolvedCombatReference resolved = ResolveCombat(run);
        if (resolved.Status != LanConnectResolvedCombatReferenceStatus.Resolved ||
            string.IsNullOrWhiteSpace(resolved.Label))
        {
            string fallback = FallbackCombatLabel(resolved.Label, run);
            return PlainSpan(fallback, CombatCopyPlaceholder(run));
        }

        return new LanConnectRichMessageSpan(
            resolved.Label,
            CombatCopyPlaceholder(run),
            string.IsNullOrWhiteSpace(resolved.Description)
                ? resolved.Label
                : $"{resolved.Label}. {resolved.Description}",
            AccentColor,
            null,
            new LanConnectRichMessageReference(run.Segment, null, resolved));
    }

    private LanConnectRichMessageSpan BuildItemSpan(LanConnectItemRefSegment item)
    {
        LanConnectResolvedItem resolved;
        try
        {
            resolved = _resolveItem(new LanConnectItemRun(item.ItemType, item.ModelId, item.UpgradeLevel));
        }
        catch (Exception exception)
        {
            LanConnectReferenceDiagnostics.Shared.Failure("render", "resolver_exception", exception,
                ("model_id", item.ModelId), ("item_type", item.ItemType), ("upgrade", item.UpgradeLevel));
            resolved = UnknownResolvedItem(item.ItemType);
        }
        LanConnectReferenceDiagnostics.Shared.Write("render", "item_result", ("model_id", item.ModelId),
            ("item_type", item.ItemType), ("upgrade", item.UpgradeLevel), ("status", resolved.Status),
            ("preview_type", resolved.Preview?.GetType().Name),
            ("reference_id", LanConnectReferenceDiagnostics.Identity(resolved)));
        if (resolved.Status != LanConnectResolvedItemStatus.Resolved ||
            string.IsNullOrWhiteSpace(resolved.LocalizedTitle) ||
            resolved.Preview == null)
        {
            LanConnectReferenceDiagnostics.Shared.Write("render", "item_degraded_to_text",
                ("model_id", item.ModelId), ("item_type", item.ItemType), ("status", resolved.Status));
            string fallback = UnknownItemLabel(resolved);
            return PlainSpan(fallback, ItemCopyPlaceholder(item.ItemType));
        }

        return new LanConnectRichMessageSpan(
            resolved.LocalizedTitle,
            ItemCopyPlaceholder(item.ItemType),
            resolved.AccessibleText,
            AccentColor,
            null,
            new LanConnectRichMessageReference(item, resolved, null));
    }

    private LanConnectRichMessageSpan PlainSpan(string displayText, string copyText) => new(
        displayText,
        copyText,
        displayText,
        TextStrongColor,
        null,
        null);

    private string ItemCopyPlaceholder(string itemType) => Localize(itemType switch
    {
        "card" => "chat.copy.card",
        "relic" => "chat.copy.relic",
        "potion" => "chat.copy.potion",
        _ => "chat.copy.entity"
    });

    private string CombatCopyPlaceholder(LanConnectCombatRun run) => Localize(
        run.Segment is LanConnectPowerStateSegment
            ? "chat.copy.power"
            : "chat.copy.player");

    private string FallbackCombatLabel(string? resolvedLabel, LanConnectCombatRun run)
    {
        if (!string.IsNullOrWhiteSpace(resolvedLabel))
        {
            return resolvedLabel;
        }
        return Localize(run.Segment is LanConnectPowerStateSegment
            ? "chat.unknown_power"
            : "chat.target_expired");
    }

    private LanConnectResolvedCombatReference ResolveCombat(LanConnectCombatRun run)
    {
        try
        {
            LanConnectRoomCombatRenderContext? context = _combatRenderContextProvider?.Invoke();
            if (context is { FreshReady: true } current)
            {
                _combatRenderContext = current;
                _combatRenderContextInitialized = true;
                return current.Resolver.Resolve(run, current.Locale);
            }
        }
        catch
        {
            // A failed live context affects this segment only.
        }

        string fallback = Localize(run.Segment is LanConnectPowerStateSegment
            ? "chat.unknown_power"
            : "chat.target_expired");
        return new LanConnectResolvedCombatReference(
            run.Segment is LanConnectPowerStateSegment
                ? LanConnectResolvedCombatReferenceStatus.UnknownPower
                : LanConnectResolvedCombatReferenceStatus.TargetExpired,
            fallback,
            fallback);
    }

    private void OnMessageReferenceHoverStarted(
        Control owner,
        LanConnectRichMessageReference reference)
    {
        if (reference.Item is { } item)
        {
            ShowItemPreview(owner, item);
            return;
        }

        if (reference.Combat is { } combat)
        {
            _itemPreview?.ShowCombat(
                combat,
                owner.GetGlobalRect(),
                GetViewport().GetVisibleRect());
        }
    }

    private void OnMessageReferencePressed(
        Control owner,
        LanConnectRichMessageReference reference)
    {
        LanConnectReferenceDiagnostics.Shared.Write("activate", "reference_pressed",
            ("view_id", owner.HasMeta("lan_connect_reference_view_id")
                ? owner.GetMeta("lan_connect_reference_view_id").AsInt32() : 0),
            ("reference_id", reference.Item == null ? 0 : LanConnectReferenceDiagnostics.Identity(reference.Item)),
            ("model_id", (reference.Segment as LanConnectItemRefSegment)?.ModelId),
            ("item_type", reference.Item?.ItemType), ("status", reference.Item?.Status));
        if (_itemPreview == null || !GodotObject.IsInstanceValid(_itemPreview))
        {
            LanConnectReferenceDiagnostics.Shared.Write("activate", "controller_unavailable");
            return;
        }
        if (reference.Item is { } item)
        {
            _itemPreview.ShowResolved(
                item,
                owner.GetGlobalRect(),
                GetViewport().GetVisibleRect(),
                pinned: true);
            return;
        }
        if (reference.Combat is { } combat)
        {
            _itemPreview.ShowCombat(
                combat,
                owner.GetGlobalRect(),
                GetViewport().GetVisibleRect(),
                pinned: true);
        }
    }

    private void ShowItemPreview(Control owner, LanConnectResolvedItem item)
    {
        if (_itemPreview == null ||
            !GodotObject.IsInstanceValid(_itemPreview) ||
            !GodotObject.IsInstanceValid(owner) ||
            !owner.IsInsideTree())
        {
            return;
        }
        _itemPreview.ShowResolved(item, owner.GetGlobalRect(), GetViewport().GetVisibleRect());
    }

    private string UnknownItemLabel(LanConnectResolvedItem item) =>
        Localize(item.ItemType switch
        {
            "card" => "chat.unknown_card",
            "relic" => "chat.unknown_relic",
            "potion" => "chat.unknown_potion",
            _ => "chat.unknown_item"
        });

    private LanConnectResolvedItem UnknownResolvedItem(string itemType) => new(
        LanConnectResolvedItemStatus.Unknown,
        itemType,
        itemType switch
        {
            "card" => "chat.unknown_card",
            "relic" => "chat.unknown_relic",
            "potion" => "chat.unknown_potion",
            _ => "chat.unknown_item"
        },
        null,
        Localize(itemType switch
        {
            "card" => "chat.unknown_card",
            "relic" => "chat.unknown_relic",
            "potion" => "chat.unknown_potion",
            _ => "chat.unknown_item"
        }),
        null);

    private async Task SendDraftAsync()
    {
        if (InteractionBlocked ||
            !TryCaptureBinding(out ChatBinding binding) ||
            !CanTouchControls(binding) ||
            _draftEditor == null || !GodotObject.IsInstanceValid(_draftEditor) ||
            _sendButton == null || !GodotObject.IsInstanceValid(_sendButton))
        {
            return;
        }

        string text = binding.State.Draft;
        LanConnectChatContent content = binding.State.RichDraft.ToContent();
        if (!CanSendCurrentDraft())
        {
            SetOperationStatusDirect(CurrentDraftBlockingReason());
            UpdateAvailability();
            return;
        }
        if (!binding.State.ChatEnabled)
        {
            SetOperationStatus("chat.operation.unavailable");
            UpdateAvailability();
            return;
        }
        // One in-flight AI review per connection: a second send would be rejected with
        // moderation_busy anyway, so keep the draft, keep the single review indicator, and
        // just tell the user to wait instead of creating a second pending entry.
        if (binding.State.HasReviewPending)
        {
            SetOperationStatus("chat.review.busy");
            UpdateAvailability();
            return;
        }
        SendOperationKey operationKey = new(binding.State, binding.ContextGeneration);
        if (!_sendInFlight.Add(operationKey))
        {
            return;
        }
        UpdateAvailability();
        bool restoreFocus = false;
        try
        {
            if (binding.SendContent != null)
            {
                if (binding.State.Channel == LanConnectChatChannel.Room)
                {
                    await binding.SendContent(content, Guid.NewGuid().ToString("D"));
                }
                else
                {
                    LanConnectChatContent canonical = LanConnectServerChatProtocol.Canonicalize(
                        content,
                        binding.State.EnabledRichFeatures);
                    LanConnectServerChatProtocol.AssertInboundBudget(
                        canonical,
                        LanConnectConfig.GetEffectivePlayerDisplayName());
                    await binding.SendContent(canonical, Guid.NewGuid().ToString("D"));
                }
            }
            else if (binding.SendText != null)
            {
                await binding.SendText(text);
            }
            binding.State.ClearDraftIfMatches(
                binding.ContextGeneration,
                binding.DraftGeneration,
                text);
            if (!CanTouchControls(binding) || _draftEditor == null || !GodotObject.IsInstanceValid(_draftEditor))
            {
                return;
            }

            SetOperationStatus("chat.operation.submitted");
            _draftEditor.RefreshFromDraft(preserveFocus: false);
            ScrollToBottom();
            restoreFocus = true;
        }
        catch (Exception ex)
        {
            if (CanTouchControls(binding))
            {
                SetOperationStatus("chat.operation.send_failed", ex.Message);
                restoreFocus = true;
            }
        }
        finally
        {
            _sendInFlight.Remove(operationKey);
            if (CanTouchSameContext(binding))
            {
                UpdateAvailability();
                if (restoreFocus && _draftEditor != null && GodotObject.IsInstanceValid(_draftEditor))
                {
                    _draftEditor.FocusEditor();
                }
            }
        }
    }

    private async Task RetryMessageAsync(
        ServerChatMessageState message,
        string stableKey,
        Button button)
    {
        if (!TryCaptureBinding(out ChatBinding binding) ||
            !CanTouchControls(binding) ||
            !GodotObject.IsInstanceValid(button) ||
            button.Disabled)
        {
            return;
        }

        if (message.Delivery == ServerChatDeliveryState.DeliveryUnknown && message.DisconnectedAfterUnknown)
        {
            if (string.IsNullOrEmpty(message.ClientMessageId))
            {
                return;
            }

            _pendingUnknownConfirmation = new PendingUnknownConfirmation(
                binding,
                message.ClientMessageId,
                message.Text,
                message.Content);
            if (_unknownConfirmation != null && GodotObject.IsInstanceValid(_unknownConfirmation))
            {
                _unknownConfirmation.PopupCentered(new Vector2I(420, 180));
            }
            return;
        }

        RetryOperationKey operationKey = new(
            binding.State,
            binding.ContextGeneration,
            stableKey);
        if (!_retryInFlight.Add(operationKey))
        {
            return;
        }

        string buttonName = button.Name.ToString();
        button.Disabled = true;
        try
        {
            if (message.Delivery == ServerChatDeliveryState.Failed)
            {
                if (binding.SendContent != null)
                {
                    await binding.SendContent(message.Content, Guid.NewGuid().ToString("D"));
                }
                else if (binding.SendText != null)
                {
                    await binding.SendText(message.Text);
                }
            }
            else if (message.Delivery == ServerChatDeliveryState.DeliveryUnknown &&
                     !string.IsNullOrEmpty(message.ClientMessageId))
            {
                await binding.Retry(message.ClientMessageId);
            }

            if (CanTouchControls(binding))
            {
                SetOperationStatus("chat.operation.retried");
            }
        }
        catch (Exception ex)
        {
            if (CanTouchControls(binding))
            {
                SetOperationStatus("chat.operation.retry_failed", ex.Message);
            }
        }
        finally
        {
            _retryInFlight.Remove(operationKey);
            if (CanTouchSameContext(binding))
            {
                Button? currentButton = FindCurrentRetryButton(buttonName);
                if (currentButton != null)
                {
                    currentButton.Disabled = false;
                }
            }
            if (CanTouchSameContext(binding))
            {
                UpdateAvailability();
            }
        }
    }

    private async Task SendConfirmedUnknownAsync()
    {
        PendingUnknownConfirmation? pending = _pendingUnknownConfirmation;
        _pendingUnknownConfirmation = null;
        if (!pending.HasValue || !IsBindingCurrent(pending.Value.Binding))
        {
            return;
        }

        PendingUnknownConfirmation confirmation = pending.Value;
        ServerChatMessageState? current = FindMessage(
            confirmation.Binding.State,
            confirmation.ClientMessageId);
        if (current == null ||
            current.Delivery != ServerChatDeliveryState.DeliveryUnknown ||
            !current.DisconnectedAfterUnknown ||
            !string.Equals(current.Text, confirmation.Text, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            if (confirmation.Binding.SendContent != null)
            {
                await confirmation.Binding.SendContent(
                    confirmation.Content,
                    Guid.NewGuid().ToString("D"));
            }
            else if (confirmation.Binding.SendText != null)
            {
                await confirmation.Binding.SendText(confirmation.Text);
            }
            if (CanTouchControls(confirmation.Binding))
            {
                SetOperationStatus("chat.operation.sent_as_new");
            }
        }
        catch (Exception ex)
        {
            if (CanTouchControls(confirmation.Binding))
            {
                SetOperationStatus("chat.operation.resend_failed", ex.Message);
            }
        }
        if (CanTouchControls(confirmation.Binding))
        {
            UpdateAvailability();
        }
    }

    private void OnRichDraftChanged()
    {
        ClearOperationStatus();
        UpdateAvailability();
    }

    private void SetOperationStatus(string key, string? argument = null)
    {
        _operationStatusKey = key;
        _operationStatusArgument = argument;
        _operationStatusDirect = string.Empty;
    }

    private void SetOperationStatusDirect(string value)
    {
        _operationStatusKey = string.Empty;
        _operationStatusArgument = null;
        _operationStatusDirect = value;
    }

    private void ClearOperationStatus()
    {
        _operationStatusKey = string.Empty;
        _operationStatusArgument = null;
        _operationStatusDirect = string.Empty;
    }

    private string OperationStatusText()
    {
        if (!string.IsNullOrEmpty(_operationStatusDirect))
        {
            return _operationStatusDirect;
        }
        if (string.IsNullOrEmpty(_operationStatusKey))
        {
            return string.Empty;
        }
        return _operationStatusArgument == null
            ? Localize(_operationStatusKey)
            : _localizer.Format(CurrentLocale, _operationStatusKey, _operationStatusArgument);
    }

    private static Func<LanConnectItemResolverContext> CreateProductionResolverContextProvider()
    {
        LanConnectProductionItemResolverContextProvider provider = new();
        return () => provider.Current;
    }

    private bool UpdateResolverContext()
    {
        if (_resolverContextProvider == null)
        {
            return false;
        }

        LanConnectItemResolverContext next = _resolverContextProvider();
        if (_resolverContextInitialized && next == _resolverContext)
        {
            return false;
        }

        bool changed = _resolverContextInitialized;
        _resolverContext = next;
        _resolverContextInitialized = true;
        if (changed)
        {
            _itemPreview?.Invalidate(LanConnectItemPreviewInvalidation.ContextCleared);
            _renderedRevision = -1;
            _renderedRows = null;
        }
        return changed;
    }

    private bool UpdateCombatRenderContext()
    {
        LanConnectRoomCombatRenderContext? next;
        try
        {
            next = _combatRenderContextProvider?.Invoke();
        }
        catch
        {
            next = null;
        }
        string previousFingerprint = _combatRenderContext?.StableFingerprint ?? string.Empty;
        string nextFingerprint = next?.StableFingerprint ?? string.Empty;
        if (_combatRenderContextInitialized &&
            string.Equals(previousFingerprint, nextFingerprint, StringComparison.Ordinal))
        {
            _combatRenderContext = next;
            return false;
        }

        bool changed = _combatRenderContextInitialized;
        _combatRenderContext = next;
        _combatRenderContextInitialized = true;
        if (changed)
        {
            _renderedRevision = -1;
            _renderedRows = null;
        }
        return changed;
    }

    private bool UpdateLocalizedLocale()
    {
        string next = CurrentLocale;
        if (string.Equals(_observedLocale, next, StringComparison.Ordinal))
        {
            return false;
        }

        bool changed = !string.IsNullOrEmpty(_observedLocale);
        _observedLocale = next;
        _operationStatusDirect = string.Empty;
        _renderedRevision = -1;
        _renderedRows = null;
        if (changed)
        {
            _itemPreview?.Invalidate(LanConnectItemPreviewInvalidation.ContextCleared);
        }
        ApplyLocalizedControls();
        return true;
    }

    private void ApplyLocalizedControls()
    {
        if (_titleLabel != null && GodotObject.IsInstanceValid(_titleLabel))
        {
            _titleLabel.Text = DisplayText(_state?.Channel == LanConnectChatChannel.Room
                ? Localize("chat.title.room")
                : Localize("chat.title.server"));
        }
        if (_emojiButton != null && GodotObject.IsInstanceValid(_emojiButton))
        {
            _emojiButton.TooltipText = Localize("chat.tooltip.emoji_picker");
            _emojiButton.AccessibilityName = Localize("chat.emoji.button");
        }
        if (_sendButton != null && GodotObject.IsInstanceValid(_sendButton))
        {
            ApplySendButtonPresentation();
        }
        _itemPreview?.ConfigureAccessibility(Localize("chat.preview.close"));
        if (_unknownConfirmation != null && GodotObject.IsInstanceValid(_unknownConfirmation))
        {
            _unknownConfirmation.Title = Localize("chat.confirm.title");
            _unknownConfirmation.DialogText = Localize("chat.confirm.delivery_unknown");
            _unknownConfirmation.OkButtonText = Localize("chat.action.resend");
            _unknownConfirmation.CancelButtonText = Localize("chat.action.cancel");
        }
        _emojiPicker?.RefreshLocalization();
        if (_draftEditor != null && GodotObject.IsInstanceValid(_draftEditor))
        {
            _draftEditor.RefreshLocalization();
        }
        UpdateNewMessagesButton();
        UpdateAvailability();
    }

    private string CurrentLocale =>
        (_resolverContextInitialized ? _resolverContext.Locale : _localeProvider())?.Trim() ?? string.Empty;

    private string Localize(string key) => _localizer.Get(CurrentLocale, key);

    private static bool NeverBlocking() => false;

    private void OnScrollChanged(double value)
    {
        if (_suppressScrollChange || _state == null || _messagesScroll == null)
        {
            return;
        }

        _scrollInteractionGeneration++;
        ScrollBar bar = _messagesScroll.GetVScrollBar();
        _state.SetScrollState(value, IsNearBottom(bar));
    }

    private void OnScrollRangeChanged()
    {
        // Piggybacks on the same post-layout signal the scroll-pin re-pin below relies on:
        // by the time Range.Changed fires, the scrollbar's MaxValue reflects the real,
        // just-recomputed message-list height, not the pre-layout stale value that caused
        // the historical scroll-pin bug (see ApplyMessagesPlateHeight's own comment).
        ApplyMessagesPlateHeight();

        if (_suppressScrollChange ||
            _state == null ||
            _messagesScroll == null ||
            !GodotObject.IsInstanceValid(_messagesScroll) ||
            !_state.IsAtBottom)
        {
            return;
        }

        ScrollToBottomWithoutConsumingState();
    }

    private void ScrollToBottom()
    {
        if (!TryCaptureBinding(out ChatBinding binding) || !CanTouchControls(binding))
        {
            return;
        }

        ScrollToBottomWithoutConsumingState();
        double value = _messagesScroll?.GetVScrollBar().Value ?? 0;
        binding.State.SetScrollState(value, atBottom: true);
        if (IsBindingCurrent(binding))
        {
            UpdateNewMessagesButton();
        }
    }

    private void ApplySendButtonPresentation()
    {
        if (_sendButton == null || !GodotObject.IsInstanceValid(_sendButton))
        {
            return;
        }
        bool iconOnly = UsesLobbyStyle && _compactLayout;
        _sendButton.Text = iconOnly ? string.Empty : DisplayText(Localize("chat.action.send"));
        _sendButton.AccessibilityName = Localize("chat.action.send");
        _sendButton.CustomMinimumSize = LanConnectHudLegibility.EnsureTouchTarget(
            new Vector2(iconOnly ? 42 : UsesLobbyStyle ? 80 : 74, 42));
    }

    private void ScrollToBottomWithoutConsumingState()
    {
        if (_messagesScroll?.GetVScrollBar() is not ScrollBar bar)
        {
            return;
        }

        _suppressScrollChange = true;
        bar.Value = BottomValue(bar);
        _suppressScrollChange = false;
    }

    private void ScrollToBottomWithoutConsumingState(long generation)
    {
        if (generation != _bindingGeneration ||
            _state?.IsAtBottom != true ||
            !GodotObject.IsInstanceValid(this) ||
            IsQueuedForDeletion())
        {
            return;
        }

        ScrollToBottomWithoutConsumingState();
    }

    private async Task RestoreSavedScrollOffsetAfterLayoutAsync(
        ChatBinding binding,
        double offset,
        long interactionGeneration, long layoutGeneration, Control? anchor, float anchorY)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!CanTouchControls(binding) ||
            _messageLayoutGeneration != layoutGeneration ||
            _scrollInteractionGeneration != interactionGeneration ||
            binding.State.IsAtBottom ||
            binding.State.ScrollOffset != offset ||
            _messagesScroll?.GetVScrollBar() is not ScrollBar bar)
        {
            return;
        }

        _suppressScrollChange = true;
        if (anchor != null && GodotObject.IsInstanceValid(anchor) && anchor.GetParent() == _messagesList)
            offset += anchor.Position.Y - anchorY;
        bar.Value = offset;
        _suppressScrollChange = false;
        binding.State.SetScrollState(bar.Value, IsNearBottom(bar));
    }

    private void UpdateAvailability()
    {
        if (_state == null ||
            _draftEditor == null || !GodotObject.IsInstanceValid(_draftEditor) ||
            _sendButton == null || !GodotObject.IsInstanceValid(_sendButton) ||
            _statusLabel == null || !GodotObject.IsInstanceValid(_statusLabel))
        {
            return;
        }

        bool ready = _state.Presentation == LanConnectServerChatPresentation.Ready && _state.ChatEnabled;
        bool editable = ready && !_sendInFlight.Contains(
            new SendOperationKey(_state, _state.ContextGeneration));
        if (_titleLabel != null && GodotObject.IsInstanceValid(_titleLabel))
        {
            _titleLabel.Text = DisplayText(_state.Channel == LanConnectChatChannel.Room
                ? Localize("chat.title.room")
                : Localize("chat.title.server"));
        }
        _draftEditor.Editable = editable;
        LanConnectChatFeatureVersions features = _state.EnabledRichFeatures;
        bool structuredEmojiAvailable = features.RichContentVersion == 1 &&
                                        features.EmojiSetVersion == LanConnectChatEmojiSet.Version;
        if (_emojiButton != null && GodotObject.IsInstanceValid(_emojiButton))
        {
            _emojiButton.Visible = ready;
            _emojiButton.Disabled = !editable;
        }
        _emojiPicker?.SetAvailable(editable, structuredEmojiAvailable);
        ApplyReferenceModePresentation(CurrentReferenceModePresentation());
        ApplySendButtonVisibility();
        _sendButton.Disabled = !editable ||
            (!CanSendCurrentDraft() && !IsBlankDraft());
        string operationStatus = OperationStatusText();
        _statusLabel.Text = ready && _referencePresentation.Armed
            ? Localize("chat.reference.armed_hint")
            : ready && !string.IsNullOrEmpty(operationStatus)
            ? operationStatus
            : ready && !CanSendCurrentDraft()
                ? CurrentDraftBlockingReason()
            : PresentationText(_state);
        _statusLabel.AddThemeColorOverride(
            "font_color",
            ready && CanSendCurrentDraft() ? TextMutedColor : WarningColor);
    }

    private LanConnectReferenceModePresentation CurrentReferenceModePresentation()
    {
        if (_state == null)
        {
            return default;
        }
        try
        {
            return _referencePresentationProvider != null
                ? _referencePresentationProvider(_state)
                : LanConnectLobbyRuntime.Instance?.GetReferenceModePresentation(_state) ?? default;
        }
        catch
        {
            return default;
        }
    }

    private void RefreshReferenceModePresentation(bool force = false)
    {
        LanConnectReferenceModePresentation next = CurrentReferenceModePresentation();
        if (!force && next == _referencePresentation)
        {
            return;
        }
        ApplyReferenceModePresentation(next);
        if (_statusLabel != null && GodotObject.IsInstanceValid(_statusLabel))
        {
            UpdateAvailability();
        }
    }

    private void ApplyReferenceModePresentation(LanConnectReferenceModePresentation presentation)
    {
        _referencePresentation = presentation;
        if (_referenceButton == null || !GodotObject.IsInstanceValid(_referenceButton))
        {
            return;
        }
        _referenceButton.Visible = presentation.Visible;
        _referenceButton.Disabled = !presentation.Enabled;
        _referenceButton.ButtonPressed = presentation.Armed;
        _referenceButton.AccessibilityName = Localize(presentation.Armed
            ? "chat.reference.armed_accessibility"
            : "chat.reference.action");
        _referenceButton.TooltipText = !presentation.Enabled && !string.IsNullOrEmpty(presentation.StatusKey)
            ? Localize(presentation.StatusKey)
            : Localize("chat.reference.tooltip");
    }

    private void UpdateNewMessagesButton()
    {
        if (_newMessagesButton == null ||
            !GodotObject.IsInstanceValid(_newMessagesButton) ||
            _state == null)
        {
            return;
        }

        int count = _state.NewMessagesBelowCount;
        _newMessagesButton.Visible = count > 0;
        _newMessagesButton.Text = count > 0
            ? _localizer.Format(CurrentLocale, "chat.new_messages", count)
            : string.Empty;
    }

    private bool CanSendCurrentDraft() =>
        _draftEditor != null &&
        _draftEditor.Budget.CanSubmit &&
        (_sendContent != null || _draftEditor.Budget.EntityCount == 0);

    private bool IsBlankDraft() =>
        _draftEditor?.IsBlank == true;

    private string FocusedDescendantName(Control root)
    {
        if (!IsInsideTree() || GetViewport().GuiGetFocusOwner() is not Control focusOwner)
        {
            return string.Empty;
        }
        return root.IsAncestorOf(focusOwner) ? focusOwner.Name.ToString() : string.Empty;
    }

    private void RestoreMessageFocus(ChatBinding binding, string controlName)
    {
        long restoreGeneration = ++_messageFocusRestoreGeneration;
        if (string.IsNullOrEmpty(controlName) || _messagesList == null)
        {
            return;
        }
        if (_messagesList.FindChild(
                controlName,
                recursive: true,
                owned: false) is not Control replacement)
        {
            return;
        }
        Callable.From(() =>
        {
            if (restoreGeneration != _messageFocusRestoreGeneration ||
                !IsBindingCurrent(binding) ||
                !GodotObject.IsInstanceValid(replacement) ||
                !replacement.IsInsideTree() ||
                _messagesList == null ||
                !GodotObject.IsInstanceValid(_messagesList))
            {
                return;
            }
            Control? focusOwner = GetViewport().GuiGetFocusOwner();
            if (focusOwner != null &&
                GodotObject.IsInstanceValid(focusOwner) &&
                !_messagesList.IsAncestorOf(focusOwner))
            {
                return;
            }
            if (focusOwner != null &&
                GodotObject.IsInstanceValid(focusOwner) &&
                _messagesList.IsAncestorOf(focusOwner) &&
                !focusOwner.IsQueuedForDeletion() &&
                !ReferenceEquals(focusOwner, replacement))
            {
                return;
            }
            replacement.GrabFocus();
        }).CallDeferred();
    }

    private string CurrentDraftBlockingReason()
    {
        if (_draftEditor == null)
        {
            return Localize("chat.operation.unavailable");
        }
        if (!string.IsNullOrEmpty(_draftEditor.BlockingReason))
        {
            return _draftEditor.BlockingReason;
        }
        return _sendContent == null && _draftEditor.Budget.EntityCount > 0
            ? Localize("chat.rich_disabled")
            : string.Empty;
    }

    private void UpdateStateVisibility()
    {
        PublishStateVisibility();
    }

    private void PublishStateVisibility()
    {
        if (_visibilityPublishSuppressionDepth == 0 && _state != null)
        {
            _state.SetVisible(IsInsideTree() && IsVisibleInTree());
        }
    }

    private void EndVisibilityPublishSuppression(bool publishCurrentVisibility)
    {
        if (_visibilityPublishSuppressionDepth <= 0)
        {
            return;
        }
        _publishVisibilityWhenSuppressionEnds |= publishCurrentVisibility;
        _visibilityPublishSuppressionDepth--;
        if (_visibilityPublishSuppressionDepth == 0)
        {
            bool publish = _publishVisibilityWhenSuppressionEnds;
            _publishVisibilityWhenSuppressionEnds = false;
            if (publish)
            {
                PublishStateVisibility();
            }
        }
    }

    private bool TryCaptureBinding(out ChatBinding binding)
    {
        if (_state == null || (_send == null && _sendContent == null) || _retry == null)
        {
            binding = default;
            return false;
        }

        binding = new ChatBinding(
            _bindingGeneration,
            _boundContextGeneration,
            _state.DraftGeneration,
            _state,
            _send,
            _sendContent,
            _retry);
        return true;
    }

    private bool IsBindingCurrent(ChatBinding binding) =>
        binding.Generation == _bindingGeneration &&
        binding.ContextGeneration == _boundContextGeneration &&
        ReferenceEquals(binding.State, _state) &&
        binding.State.ContextGeneration == binding.ContextGeneration;

    private bool CanTouchControls(ChatBinding binding) =>
        IsBindingCurrent(binding) &&
        GodotObject.IsInstanceValid(this) &&
        IsInsideTree() &&
        !IsQueuedForDeletion();

    private bool CanTouchSameContext(ChatBinding binding) =>
        binding.ContextGeneration == _boundContextGeneration &&
        ReferenceEquals(binding.State, _state) &&
        binding.State.ContextGeneration == binding.ContextGeneration &&
        GodotObject.IsInstanceValid(this) &&
        IsInsideTree() &&
        !IsQueuedForDeletion();

    private static ServerChatMessageState? FindMessage(
        LanConnectChatChannelState state,
        string clientMessageId)
    {
        foreach (ServerChatMessageState message in state.Messages)
        {
            if (string.Equals(message.ClientMessageId, clientMessageId, StringComparison.Ordinal))
            {
                return message;
            }
        }

        return null;
    }

    private string DeliveryText(ServerChatMessageState message) =>
        message.Delivery switch
        {
            ServerChatDeliveryState.Pending => Localize("chat.delivery.pending"),
            // Reviewing rows are filtered out of the public list; no inline delivery label.
            ServerChatDeliveryState.Reviewing => string.Empty,
            ServerChatDeliveryState.Failed => _localizer.Format(
                CurrentLocale,
                "chat.delivery.failed",
                message.ErrorMessage ?? string.Empty),
            ServerChatDeliveryState.DeliveryUnknown when message.DisconnectedAfterUnknown =>
                Localize("chat.delivery.disconnected_unknown"),
            ServerChatDeliveryState.DeliveryUnknown => Localize("chat.delivery.unknown"),
            _ => string.Empty
        };

    private string PresentationText(LanConnectChatChannelState state) =>
        state.Presentation switch
        {
            LanConnectServerChatPresentation.Unsupported => Localize("chat.presentation.unsupported"),
            LanConnectServerChatPresentation.Connecting => Localize("chat.presentation.connecting"),
            LanConnectServerChatPresentation.Reconnecting => Localize("chat.presentation.reconnecting"),
            LanConnectServerChatPresentation.Ready when state.Channel == LanConnectChatChannel.Room =>
                state.ChatEnabled
                    ? Localize("chat.presentation.room_ready")
                    : Localize("chat.presentation.room_disabled"),
            LanConnectServerChatPresentation.Ready => state.ChatEnabled
                ? Localize("chat.presentation.server_ready")
                : Localize("chat.presentation.chat_disabled"),
            LanConnectServerChatPresentation.Disabled => Localize("chat.presentation.server_disabled"),
            LanConnectServerChatPresentation.TransportFailure when !string.IsNullOrWhiteSpace(state.PresentationDetail) =>
                _localizer.Format(
                    CurrentLocale,
                    "chat.presentation.transport_failure_detail",
                    state.PresentationDetail),
            LanConnectServerChatPresentation.TransportFailure => Localize("chat.presentation.transport_failure"),
            _ => Localize("chat.presentation.chat_disabled")
        };

    private string AccessibleDraftLabel(LanConnectDraftRun run) => run switch
    {
        LanConnectEmojiRun => Localize("chat.emoji.button"),
        LanConnectItemRun { ItemType: "card" } => Localize("chat.item.card"),
        LanConnectItemRun { ItemType: "relic" } => Localize("chat.item.relic"),
        LanConnectItemRun { ItemType: "potion" } => Localize("chat.item.potion"),
        LanConnectCombatRun { Segment: LanConnectPowerStateSegment } => Localize("chat.item.power"),
        LanConnectCombatRun { Segment: LanConnectTargetRefSegment { TargetKind: "player" } } => Localize("chat.item.player"),
        _ => Localize("chat.item.entity")
    };

    private string CopyDraftLabel(LanConnectDraftRun run) => run switch
    {
        LanConnectEmojiRun => Localize("chat.copy.emoji"),
        LanConnectItemRun { ItemType: "card" } => Localize("chat.copy.card"),
        LanConnectItemRun { ItemType: "relic" } => Localize("chat.copy.relic"),
        LanConnectItemRun { ItemType: "potion" } => Localize("chat.copy.potion"),
        LanConnectCombatRun { Segment: LanConnectPowerStateSegment } => Localize("chat.copy.power"),
        LanConnectCombatRun { Segment: LanConnectTargetRefSegment { TargetKind: "player" } } => Localize("chat.copy.player"),
        _ => Localize("chat.copy.entity")
    };

    private List<string> BuildRowFingerprints(
        LanConnectChatChannelState state,
        IReadOnlyList<ServerChatMessageState> messages)
    {
        List<string> rows = new(messages.Count);
        StringBuilder builder = new();
        for (int index = 0; index < messages.Count; index++)
        {
            builder.Clear();
            ServerChatMessageState message = messages[index];
            AppendFingerprint(builder, message.MessageId);
            AppendFingerprint(builder, message.ClientMessageId);
            AppendFingerprint(builder, message.SenderName);
            AppendFingerprint(builder, message.Text);
            AppendFingerprint(
                builder,
                LanConnectServerChatProtocol.DeterministicContentJson(message.Content));
            AppendFingerprint(builder, message.ErrorCode);
            AppendFingerprint(builder, message.ErrorMessage);
            builder.Append('|').Append((int)message.Delivery)
                .Append('|').Append(message.IsLocal)
                .Append('|').Append(message.DisconnectedAfterUnknown)
                .Append('|').Append(message.Sequence)
                .Append('|').Append(message.SentAt.UtcTicks);
            if (message.Delivery is ServerChatDeliveryState.Failed or ServerChatDeliveryState.DeliveryUnknown)
            {
                string stableKey = RetryStableKey(message, index);
                AppendFingerprint(builder, stableKey);
                builder.Append('|').Append(_retryInFlight.Contains(
                    new RetryOperationKey(state, state.ContextGeneration, stableKey)));
            }
            rows.Add(builder.ToString());
        }
        return rows;
    }

    private static void AppendFingerprint(StringBuilder builder, string? value)
    {
        string text = value ?? string.Empty;
        builder.Append('|').Append(text.Length).Append(':').Append(text);
    }

    private static string RetryNodeSuffix(ServerChatMessageState message, int index)
    {
        string value = string.IsNullOrWhiteSpace(message.ClientMessageId)
            ? index.ToString()
            : message.ClientMessageId;
        return value.Replace("/", "_").Replace(":", "_").Replace("@", "_");
    }

    private static string RetryStableKey(ServerChatMessageState message, int index) =>
        string.IsNullOrEmpty(message.ClientMessageId)
            ? $"index:{index}"
            : $"client:{message.ClientMessageId}";

    internal static bool IsVisibleInPublicMessageList(ServerChatMessageState message) =>
        message.Delivery is not (ServerChatDeliveryState.Pending or ServerChatDeliveryState.Reviewing);

    private Button? FindCurrentRetryButton(string buttonName)
    {
        if (_messagesList == null || !GodotObject.IsInstanceValid(_messagesList))
        {
            return null;
        }

        Button? button = _messagesList.FindChild(buttonName, recursive: true, owned: false) as Button;
        return button != null && GodotObject.IsInstanceValid(button) ? button : null;
    }

    private static bool IsNearBottom(ScrollBar bar) =>
        BottomValue(bar) - bar.Value <= 8;

    private static double BottomValue(ScrollBar bar) =>
        Math.Max(bar.MinValue, bar.MaxValue - bar.Page);

    private static Label CreateLabel(string text, int size, Color color)
    {
        Label label = new() { Text = text };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private Button CreateButton(string text, bool accent)
    {
        Button button = new()
        {
            Text = DisplayText(text),
            FocusMode = FocusModeEnum.All,
            MouseDefaultCursorShape = CursorShape.PointingHand
        };
        Color background = UsesLobbyStyle
            ? accent ? AccentColor : LobbySurfaceColor
            : accent ? new Color(0.34f, 0.23f, 0.08f, 0.98f) : new Color(0.14f, 0.14f, 0.16f, 0.96f);
        Color border = UsesLobbyStyle
            ? accent ? AccentColor.Darkened(0.18f) : LobbyBorderColor
            : accent ? AccentColor : new Color(0.36f, 0.34f, 0.31f, 1f);
        Color foreground = UsesLobbyStyle && accent ? LobbyPrimaryForegroundColor : TextStrongColor;
        int borderWidth = UsesLobbyStyle ? 2 : 1;
        button.AddThemeStyleboxOverride("normal", CreateButtonStyle(background, border, borderWidth));
        button.AddThemeStyleboxOverride(
            "hover",
            CreateButtonStyle(
                UsesLobbyStyle && !accent ? LobbySecondaryColor : background.Lightened(0.08f),
                AccentColor,
                borderWidth));
        button.AddThemeStyleboxOverride(
            "pressed",
            CreateButtonStyle(background.Darkened(0.06f), AccentColor, borderWidth));
        button.AddThemeStyleboxOverride(
            "focus",
            CreateButtonStyle(background, AccentColor, 2));
        button.AddThemeStyleboxOverride(
            "disabled",
            CreateButtonStyle(
                UsesLobbyStyle ? new Color(LobbySecondaryColor, 0.72f) : background.Darkened(0.08f),
                UsesLobbyStyle ? new Color(LobbyBorderColor, 0.65f) : border,
                borderWidth));
        button.AddThemeColorOverride("font_color", foreground);
        button.AddThemeColorOverride("font_hover_color", foreground);
        button.AddThemeColorOverride("font_pressed_color", foreground);
        button.AddThemeColorOverride("font_focus_color", foreground);
        button.AddThemeColorOverride("font_disabled_color", new Color(TextMutedColor, 0.72f));
        button.AddThemeFontSizeOverride("font_size", UsesLobbyStyle ? 15 : 14);
        // Root-cause fix for spec §6 item 4: LanConnectRoomChatOverlay.CreateButton has
        // applied EnsureTouchTarget for a while, but this panel's own CreateButton never did,
        // so the contract never actually reached anything built through it. Safe to apply
        // unconditionally (including for the lobby sidebar): every current call site
        // immediately overwrites CustomMinimumSize after construction anyway (see the
        // individual fixes below and the sidebar bubble-row retry button, which stays
        // untouched at (64, 34)), so this only closes the hole for future call sites that
        // don't override it.
        button.CustomMinimumSize = LanConnectHudLegibility.EnsureTouchTarget(button.CustomMinimumSize);
        return button;
    }

    private static void AddFocusable(List<Control> controls, Control? control)
    {
        if (control != null &&
            GodotObject.IsInstanceValid(control) &&
            control.Visible &&
            control.FocusMode != FocusModeEnum.None &&
            (control is not BaseButton button || !button.Disabled))
        {
            controls.Add(control);
        }
    }

    private IReadOnlyList<Rect2> RetryRectsForTests()
    {
        if (_messagesList == null || !GodotObject.IsInstanceValid(_messagesList))
        {
            return Array.Empty<Rect2>();
        }

        List<Rect2> rects = new();
        foreach (Node node in _messagesList.FindChildren(
                     LanConnectConstants.ChatRetryButtonPrefix + "*",
                     "Button",
                     recursive: true,
                     owned: false))
        {
            if (node is Control { Visible: true } control)
            {
                rects.Add(RectForTests(control));
            }
        }
        return rects;
    }

    private IReadOnlyList<LanConnectNamedControlRect> FocusTargetRectsForTests()
    {
        List<LanConnectNamedControlRect> rects = new();
        foreach (Control control in GetFocusChainControls())
        {
            Rect2 rect = RectForTests(control);
            if (rect.Size.X > 0f && rect.Size.Y > 0f)
            {
                rects.Add(new LanConnectNamedControlRect(control.Name.ToString(), rect));
            }
        }
        return rects;
    }

    private double RenderedScrollOffsetForTests() =>
        _messagesScroll?.GetVScrollBar() is ScrollBar bar ? bar.Value : 0d;

    private static Rect2 RectForTests(Control? control) =>
        control != null && GodotObject.IsInstanceValid(control) && control.IsInsideTree() && control.Visible
            ? control.GetGlobalRect()
            : default;

    private static StyleBoxFlat CreateButtonStyle(Color background, Color border, int borderWidth = 1)
    {
        StyleBoxFlat style = new()
        {
            BgColor = background,
            BorderColor = border,
            BorderWidthLeft = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 10,
            ContentMarginTop = 7,
            ContentMarginRight = 10,
            ContentMarginBottom = 7
        };
        return style;
    }

    private StyleBoxFlat CreatePanelStyle(bool local)
    {
        if (UsesLobbyStyle)
        {
            return new StyleBoxFlat
            {
                BgColor = local ? new Color(LobbyAccentColor, 0.08f) : Colors.Transparent,
                BorderColor = local ? LobbyAccentColor : new Color(LobbyBorderColor, 0.62f),
                BorderWidthLeft = local ? 3 : 0,
                BorderWidthTop = 0,
                BorderWidthRight = 0,
                BorderWidthBottom = 1,
                ContentMarginLeft = local ? 10 : 6,
                ContentMarginTop = 8,
                ContentMarginRight = 6,
                ContentMarginBottom = 9
            };
        }

        StyleBoxFlat style = new()
        {
            BgColor = local ? new Color(0.19f, 0.16f, 0.1f, 0.96f) : new Color(0.12f, 0.12f, 0.14f, 0.96f),
            BorderColor = local ? new Color(0.46f, 0.34f, 0.14f, 1f) : new Color(0.27f, 0.27f, 0.29f, 1f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 10,
            ContentMarginTop = 8,
            ContentMarginRight = 10,
            ContentMarginBottom = 8
        };
        return style;
    }

    private string DisplayText(string text) =>
        UsesLobbyStyle ? LanConnectUiText.NormalizeForDisplay(text) : text;

    private static void ApplyLobbyScrollBarStyle(ScrollBar scrollBar)
    {
        scrollBar.AddThemeStyleboxOverride(
            "scroll",
            CreateButtonStyle(LobbyInputColor, new Color(LobbyBorderColor, 0.55f)));
        scrollBar.AddThemeStyleboxOverride(
            "grabber",
            CreateButtonStyle(LobbyBorderColor, LobbyBorderColor));
        scrollBar.AddThemeStyleboxOverride(
            "grabber_highlight",
            CreateButtonStyle(LobbyAccentColor, LobbyAccentColor));
        scrollBar.AddThemeStyleboxOverride(
            "grabber_pressed",
            CreateButtonStyle(LobbyAccentColor.Darkened(0.08f), LobbyAccentColor));
    }
}

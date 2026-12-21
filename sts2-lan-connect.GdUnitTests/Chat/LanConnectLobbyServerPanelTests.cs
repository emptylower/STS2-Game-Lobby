using Godot;
using GdUnit4;
using Sts2LanConnect.Scripts;
using static GdUnit4.Assertions;

namespace Sts2LanConnect.GdUnitTests.Chat;

[TestSuite]
[RequireGodotRuntime]
public sealed class LanConnectLobbyServerPanelTests
{
    private const string BundledDefaultServer = "https://bundled-default.example";

    [TestCase]
    public void Android_font_cache_does_not_change_the_game_font()
    {
        var original = new SystemFont { Oversampling = 1f };
        var source = new FontVariation { BaseFont = original, Fallbacks = [original] };
        var scaled = (FontVariation)LanConnectLobbyFonts.ForScaledLobby(source);
        AssertThat(((SystemFont)scaled.BaseFont).Oversampling).IsEqual(2f);
        AssertThat(((SystemFont)scaled.Fallbacks[0]).Oversampling).IsEqual(2f);
        AssertThat(original.Oversampling).IsEqual(1f);
    }

    [TestCase]
    public async Task Android_lobby_scale_defaults_to_150_and_resizes_only_lobby_content()
    {
        using var fixture = await LobbyOverlayFixture.Create(new Vector2I(2400, 1080), LanConnectServerChatPresentation.Ready);
        var overlay = fixture.Overlay;
        Control Find(string name) => (Control)overlay.FindChild(name, true, false);
        var root = Find("LobbyScaleRoot");
        AssertThat(root.Scale.X).IsEqual(1f);
        overlay.SetAndroidLayoutForTests(true);
        overlay.ApplyRoomSnapshot(Enumerable.Range(1, 16).Select(Sample).ToArray(), true);
        async Task Settle()
        {
            for (int i = 0; i < 6; i++) await fixture.Runner.AwaitIdleFrame();
        }
        await Settle();
        AssertThat(root.Scale.X).IsEqual(1.5f);
        AssertThat(overlay.TestState.SidebarRect.Size.X / 2400f).IsBetween(0.22f, 0.25f);
        AssertThat(overlay.FindChildren("RoomCard_*", "", true, false).Count).IsBetween(5, 6);
        AssertThat(Find("OpenSettings").GetGlobalRect().Size.Y).IsGreaterEqual(66f);
        Find("OpenSettings").EmitSignal(Button.SignalName.Pressed);
        foreach (int percent in new[] { 100, 125, 150, 175, 200, 0 })
        {
            Find($"LobbyScale{percent}").EmitSignal(Button.SignalName.Pressed);
            await Settle();
            AssertThat(root.Scale.X).IsEqual(percent == 0 ? 1.5f : percent / 100f);
            AssertThat(overlay.Scale.X).IsEqual(1f);
            var state = overlay.TestState;
            AssertThat(state.RoomStageRect.End.X).IsLess(state.RoomDetailRect.Position.X);
            AssertThat(state.RoomDetailRect.End.X).IsLess(state.ServerChatRect.Position.X);
            AssertThat(state.ServerChatRect.Position.Y).IsEqualApprox(state.RoomStageRect.Position.Y, 1f);
            AssertThat(state.ServerChatRect.End.Y).IsEqualApprox(state.RoomStageRect.End.Y, 2f);
            AssertThat(state.ServerChatRect.End.X).IsLessEqual(2400f);
            AssertThat(Find("RoomActions").GetGlobalRect().End.Y).IsLess(state.RoomDetailRect.End.Y);
            AssertThat(state.ServerChatPanelState.DraftRect.End.Y).IsLessEqual(1080f);
            AssertThat(Find("SettingsDialog").GetGlobalRect().End.X).IsEqualApprox(2400f, 2f);
            AssertThat(Find("CloseSettings").GetGlobalRect().End.Y).IsLess(1080f);
            AssertThat(Find("OpenSettings").GetGlobalRect().End.X).IsLess(2400f);
            AssertThat(Find("RoomListFrame").GetGlobalRect().End.Y).IsLessEqual(1080f);
        }
        Find("CloseSettings").EmitSignal(Button.SignalName.Pressed);
        await Settle();
    }

    [TestCase(1666, 1042)]
    [TestCase(1280, 820)]
    [TestCase(844, 390)]
    public async Task Action_columns_and_room_list_align(int width, int height)
    {
        using var fixture = await LobbyOverlayFixture.Create(new Vector2I(width, height), LanConnectServerChatPresentation.Ready);
        var overlay = fixture.Overlay;
        Control Find(string name) => (Control)overlay.FindChild(name, true, false);
        overlay.ApplyRoomSnapshot([Sample(1)], true);
        overlay.ApplyRoomSnapshot(Enumerable.Range(1, 13).Select(Sample).ToArray(), false);
        for (int i = 0; i < 5; i++) await fixture.Runner.AwaitIdleFrame();
        AssertThat(Find("RoomFilterBar").Size.Y).IsLessEqual(58f);
        var list = Find("RoomListFrame").GetGlobalRect();
        var state = overlay.TestState;
        float bottom = state.CompactSidebarScrollVisible ? state.CompactSidebarViewportRect.End.Y : state.ServerChatRect.End.Y;
        AssertThat(list.End.Y).IsEqualApprox(bottom, 1f);
        AssertThat(bottom).IsLessEqual(height);
        foreach (var (button, status) in new[] { ("CreateRoom", "CreateStatus"), ("JoinRoom", "JoinStatus"), ("RefreshRooms", "SyncStatus") })
        {
            var rect = Find(button).GetGlobalRect();
            var label = (Label)Find(button).FindChild("ButtonLabel", true, false);
            AssertThat(rect.GetCenter().X).IsEqualApprox(Find(status).GetGlobalRect().GetCenter().X, 1f);
            AssertThat(rect.Position.Y).IsEqual(Find("RoomActions").GetGlobalRect().Position.Y);
            AssertThat(label.GetGlobalRect().End.X).IsLessEqual(rect.End.X);
            AssertThat(rect.End.X).IsLessEqual(width);
        }
    }

    [TestCase(1666, 1042)]
    [TestCase(844, 390)]
    public async Task Short_banners_keep_multiline_announcements_on_one_line(int width, int height)
    {
        using var fixture = await LobbyOverlayFixture.Create(new Vector2I(width, height), LanConnectServerChatPresentation.Ready);
        var overlay = fixture.Overlay;
        var header = (Control)overlay.FindChild("LobbyHeader", true, false);
        var carousel = (LobbyAnnouncementCarousel)overlay.FindChild("LobbyAnnouncements", true, false);
        var before = overlay.TestState.RoomStageRect;
        carousel.SetAnnouncements([new LobbyAnnouncementItem
        {
            Title = "提示", Body = "正文\n" + new string('长', 160), DateLabel = "2026.12.10", Enabled = true
        }]);
        for (int i = 0; i < 4; i++) await fixture.Runner.AwaitIdleFrame();
        var line = (Label)carousel.FindChild("AnnouncementLine", true, false);
        AssertThat(line.Text.Contains("正文")).IsTrue();
        AssertThat(line.GetLineCount()).IsEqual(1);
        AssertThat(header.Size.Y).IsLessEqual(64f);
        AssertThat(carousel.Size.Y).IsLessEqual(48f);
        AssertThat(carousel.GetChild<Control>(0).Size.Y).IsLessEqual(carousel.Size.Y);
        AssertThat(header.GetGlobalRect().End.Y).IsLess(carousel.GetGlobalRect().Position.Y);
        AssertThat(carousel.GetGlobalRect().End.Y).IsLess(before.Position.Y);
        AssertThat(overlay.TestState.RoomStageRect).IsEqual(before);
        AssertThat(overlay.FindChild("OpenSettings", true, false) is Button gear && gear.GetGlobalRect().End.X < width).IsTrue();
    }

    [TestCase(1666, 1042)]
    [TestCase(844, 390)]
    public async Task Filters_combine_modes_and_game_versions_and_reset(int width, int height)
    {
        using var fixture = await LobbyOverlayFixture.Create(new Vector2I(width, height), LanConnectServerChatPresentation.Ready);
        var overlay = fixture.Overlay;
        string[] modes = ["standard", "blitz", "dread", "custom", "daily"];
        var rooms = Enumerable.Range(1, 5).Select(Sample).ToArray();
        for (int i = 0; i < modes.Length; i++) rooms[i].GameMode = modes[i];
        rooms[1].Version = "0.115.0";
        rooms[2].Version = "v0.114.0";
        rooms[3].Version = "v0.115.0-preview";
        rooms[4].Version = "v0.99.0";
        overlay.ApplyRoomSnapshot(rooms, true);
        void Click(string name) => overlay.FindChild(name, true, false).EmitSignal(Button.SignalName.Pressed);
        Click("OpenRoomFilters");
        for (int i = 0; i < 5; i++) await fixture.Runner.AwaitIdleFrame();
        var count = (Label)overlay.FindChild("MatchCount", true, false);
        var versions = overlay.FindChild("GameVersions", true, false);
        Button VersionChip(string text) => versions.GetChildren().OfType<Button>().Single(b => b.Text == text);
        void Pick(string version) => VersionChip(version).EmitSignal(Button.SignalName.Pressed);
        AssertThat(versions.GetChildCount()).IsEqual(5);
        AssertThat(count.Text).IsEqual("匹配 5 / 5");
        AssertThat(count.GetGlobalRect().Position.Y).IsGreaterEqual(0f);
        AssertThat(overlay.FindChild("CloseFilters", true, false) is Button).IsTrue();
        foreach (string mode in modes)
        {
            Click("Mode_" + mode);
            AssertThat(count.Text).IsEqual("匹配 1 / 5");
            AssertThat(overlay.FindChildren("RoomCard_*", "", true, false).Count).IsEqual(1);
            Click("Mode_" + mode);
        }
        Click("Mode_blitz");
        Click("Mode_dread");
        AssertThat(count.Text).IsEqual("匹配 2 / 5");
        Pick("v0.115.0");
        AssertThat(count.Text).IsEqual("匹配 1 / 5");
        Pick("v0.114.0");
        AssertThat(count.Text).IsEqual("匹配 2 / 5");
        Click("Mode_");
        AssertThat(count.Text).IsEqual("匹配 3 / 5");
        overlay.ApplyRoomSnapshot(rooms.Where(r => r.GameMode != "dread").ToArray(), false);
        await fixture.Runner.AwaitIdleFrame();
        AssertThat(VersionChip("v0.114.0").IsVisibleInTree()).IsTrue();
        AssertThat(count.Text).IsEqual("匹配 2 / 4");
        Click("ResetFilters");
        AssertThat(count.Text).IsEqual("匹配 4 / 4");
        AssertThat(versions.GetChildCount()).IsEqual(4);
        Click("CloseFilters");
        await fixture.Runner.AwaitIdleFrame();
        await fixture.Runner.AwaitIdleFrame();
    }

    private static LobbyRoomSummary Sample(int id) => new()
    {
        RoomId = $"r{id}", RoomName = $"房间名称很长很长的房间 {id}", HostPlayerName = "玩家ABCDEFGHIJK",
        Status = "open", RequiresPassword = true, MaxPlayers = 8, CurrentPlayers = 2,
        Version = "v0.115.0", ModVersion = "0.6.4",
        SavedRun = new LobbySavedRunInfo { Slots = [new LobbySavedRunSlot { IsConnected = id % 2 == 0 }] }
    };

    [TestCase(1920, 1080)]
    [TestCase(1666, 1042)]
    [TestCase(1280, 720)]
    [TestCase(960, 540)]
    [TestCase(844, 390)]
    public async Task Room_pages_fit_and_continue_without_skipping(int width, int height)
    {
        using var fixture = await LobbyOverlayFixture.Create(new Vector2I(width, height), LanConnectServerChatPresentation.Ready);
        var overlay = fixture.Overlay;
        overlay.ApplyRoomSnapshot(Enumerable.Range(1, 24).Select(Sample).ToArray(), true);
        int seen = 0;
        for (int page = 0; page < 2; page++)
        {
            for (int i = 0; i < 4; i++) await fixture.Runner.AwaitIdleFrame();
            var bounds = ((Control)overlay.FindChild("RoomListBounds", true, false)).GetGlobalRect();
            var cards = overlay.FindChildren("RoomCard_*", "", true, false).OfType<Control>().ToArray();
            AssertThat(cards.Length).IsGreater(0);
            AssertThat(cards[0].FindChildren("*", "Label", true, false).OfType<Label>().First(l => l.Text.StartsWith("房间名称")).Size.X).IsGreater(38f);
            if (height == 540) AssertThat(cards.Length).IsGreaterEqual(3);
            if (height == 720) AssertThat(cards.Length).IsGreaterEqual(5);
            if (height >= 1042) AssertThat(cards.Length).IsGreaterEqual(8);
            foreach (Control card in cards)
            {
                AssertThat(card.GetMeta("room_id").AsString()).IsEqual($"r{++seen}");
                AssertThat(card.GetGlobalRect().End.Y).IsLessEqual(Math.Min(bounds.End.Y, height) + 1f);
                AssertThat(card.GetGlobalRect().End.X).IsLessEqual(bounds.End.X + 1f);
                var labels = card.FindChildren("*", "Label", true, false).OfType<Label>().Select(l => l.Text).ToArray();
                AssertThat(labels.Contains("需要密码")).IsTrue();
                AssertThat(labels.Contains(seen % 2 == 0 ? "续局 · 暂无空位" : "续局 · 可接管 1")).IsTrue();
            }
            if (page == 0) overlay.FindChild("NextRooms", true, false).EmitSignal(Button.SignalName.Pressed);
        }
    }

    [TestCase(1666, 1042)]
    [TestCase(960, 540)]
    public async Task Room_columns_align_across_versions_and_optional_slots(int width, int height)
    {
        using var fixture = await LobbyOverlayFixture.Create(new Vector2I(width, height), LanConnectServerChatPresentation.Ready);
        var overlay = fixture.Overlay;
        var rooms = new[] { Sample(1), Sample(2), Sample(3) };
        rooms[0].SavedRun = null;
        rooms[0].HostPlayerName = "i";
        rooms[1].Version = "v0.107.1";
        rooms[1].MaxPlayers = 12;
        rooms[2].ModVersion = "0.6.5-alpha.2";
        overlay.ApplyRoomSnapshot(rooms, true);
        for (int i = 0; i < 5; i++) await fixture.Runner.AwaitIdleFrame();
        var rows = overlay.FindChildren("RoomMeta", "", true, false).OfType<Control>().ToArray();
        AssertThat(rows.Length).IsEqual(3);
        foreach (string name in new[] { "Host", "Game", "Mod", "Protocol", "Players", "Resume" })
        {
            var positions = rows.Select(row => row.GetNode<Control>(name).GetGlobalRect().Position.X).ToArray();
            AssertThat(positions.Max() - positions.Min()).IsLessEqual(1f);
        }
        foreach (Control row in rows)
        {
            var resume = row.GetNode<Label>("Resume");
            var players = row.GetNode<Control>("Players");
            AssertThat(resume.HorizontalAlignment == HorizontalAlignment.Right).IsTrue();
            AssertThat(resume.GetGlobalRect().End.X).IsLess(players.GetGlobalRect().Position.X);
            AssertThat(players.GetGlobalRect().End.X).IsEqualApprox(row.GetGlobalRect().End.X, 1f);
            AssertThat(players.GetChild<Label>(1).HorizontalAlignment == HorizontalAlignment.Right).IsTrue();
        }
        if (width > 1000)
        {
            Label mod = rows[2].GetNode<Label>("Mod");
            float measured = mod.GetThemeFont("font").GetStringSize(mod.Text, HorizontalAlignment.Left,
                -1, mod.GetThemeFontSize("font_size")).X;
            AssertThat(mod.Size.X).IsGreaterEqual(measured);
        }
    }

    [TestCase]
    public async Task Room_refresh_preserves_selection_and_fills_vacancies_until_manual_refresh()
    {
        using var fixture = await LobbyOverlayFixture.Create(new Vector2I(1920, 1080), LanConnectServerChatPresentation.Ready);
        var overlay = fixture.Overlay;
        string Order() => string.Join(",", overlay.FindChildren("RoomCard_*", "", true, false)
            .Select(c => c.GetMeta("room_id").AsString()));
        void Refresh(bool manual, params int[] ids) => overlay.ApplyRoomSnapshot(ids.Select(Sample).ToArray(), manual);
        var caption = (Label)overlay.FindChild("RefreshRooms", true, false).FindChild("ButtonLabel", true, false);
        Refresh(true, 1, 2, 3);
        overlay.ClickRoomCardForTests("r3");
        Refresh(false, 4, 3, 2, 1);
        AssertThat(Order()).IsEqual("r1,r2,r3,r4");
        Refresh(false, 5, 4, 3, 1);
        AssertThat(Order()).IsEqual("r1,r5,r3,r4");
        AssertThat(caption.Text.Contains("+2")).IsTrue();
        AssertThat(overlay.RoomCardShowsSelectBadgeForTests("r3")).IsTrue();
        Refresh(true, 5, 4, 3, 1);
        AssertThat(Order()).IsEqual("r5,r4,r3,r1");
        AssertThat(caption.Text.Contains("+")).IsFalse();
        await fixture.Runner.AwaitIdleFrame();
        await fixture.Runner.AwaitIdleFrame();
    }

    [TestCase(1920, 1080)]
    [TestCase(960, 540)]
    public async Task Settings_overlay_preserves_lobby_geometry(int width, int height)
    {
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(width, height), LanConnectServerChatPresentation.Ready);
        var overlay = fixture.Overlay;
        var before = overlay.TestState;
        foreach (string button in new[] { "OpenSettings", "ToggleNetworkSettings", "CloseSettings" })
        {
            overlay.FindChild(button, true, false)!.EmitSignal(Button.SignalName.Pressed);
            await fixture.Runner.AwaitIdleFrame();
            await fixture.Runner.AwaitIdleFrame();
            AssertThat(overlay.AnyDialogVisibleForTests).IsEqual(button != "CloseSettings");
            AssertThat(overlay.TestState.RoomStageRect).IsEqual(before.RoomStageRect);
            AssertThat(overlay.TestState.RoomDetailRect).IsEqual(before.RoomDetailRect);
            AssertThat(overlay.TestState.ServerChatRect).IsEqual(before.ServerChatRect);
        }
    }

    [TestCase]
    public async Task Desktop_sidebar_is_room_details_above_fixed_server_chat()
    {
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready);
        LanConnectLobbyOverlayTestState state = fixture.Overlay.TestState;

        float mainShare = state.RoomStageRect.Size.X /
                          (state.RoomStageRect.Size.X + state.SidebarRect.Size.X);
        AssertThat(mainShare).IsBetween(0.73f, 0.77f);
        AssertThat(state.RoomDetailRect.End.Y).IsLessEqual(state.ServerChatRect.Position.Y);
        AssertThat(state.ServerPanelVisible).IsTrue();
        AssertThat(state.CompactSidebarScrollVisible).IsFalse();
        AssertThat(state.RoomDetailMinimumHeight).IsGreater(0f);
        AssertThat(state.ServerChatMinimumHeight).IsGreater(0f);
    }

    [TestCase]
    public async Task Unsupported_server_chat_hides_panel_and_expands_details()
    {
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Unsupported);
        LanConnectLobbyOverlayTestState state = fixture.Overlay.TestState;

        AssertThat(state.ServerPanelVisible).IsFalse();
        AssertThat(state.RoomDetailRect.End.Y).IsEqualApprox(state.SidebarRect.End.Y, 2f);
    }

    [TestCase]
    public async Task Compact_sidebar_scrolls_with_details_before_chat_and_bounded_heights()
    {
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(960, 720),
            LanConnectServerChatPresentation.Ready);
        LanConnectLobbyOverlayTestState state = fixture.Overlay.TestState;

        AssertThat(state.CompactSidebarScrollVisible).IsTrue();
        AssertThat(state.RoomDetailRect.End.Y).IsLessEqual(state.ServerChatRect.Position.Y);
        AssertThat(state.RoomDetailMinimumHeight).IsGreater(0f);
        AssertThat(state.ServerChatMinimumHeight).IsGreater(0f);
    }

    [TestCase]
    public async Task Hd_window_uses_compact_sidebar_scroll_and_keeps_viewports_inside_720p()
    {
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1280, 720),
            LanConnectServerChatPresentation.Ready);
        LanConnectLobbyOverlayTestState state = fixture.Overlay.TestState;

        AssertThat(state.CompactSidebarScrollVisible).IsTrue();
        AssertThat(state.RoomStageRect.Position.Y).IsGreaterEqual(0f);
        AssertThat(state.RoomStageRect.End.Y).IsLessEqual(722f);
        AssertThat(state.CompactSidebarViewportRect.Position.Y).IsGreaterEqual(0f);
        AssertThat(state.CompactSidebarViewportRect.End.Y).IsLessEqual(722f);
        AssertThat(state.RoomDetailRect.End.Y).IsLessEqual(state.ServerChatRect.Position.Y);
        AssertThat(state.RoomDetailMinimumHeight).IsGreater(0f);
        AssertThat(state.ServerChatMinimumHeight).IsGreater(0f);
    }

    [TestCase]
    public async Task Selection_refreshes_details_without_rebuilding_server_chat_panel()
    {
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready);
        GodotObject panelBefore = fixture.Overlay.ServerChatPanelForTests;

        fixture.Overlay.SelectRoomForTests("room-b");
        await fixture.Runner.AwaitIdleFrame();

        AssertThat(fixture.Overlay.TestState.SelectedRoomId).IsEqual("room-b");
        AssertThat(fixture.Overlay.TestState.SelectedRoomName).IsEqual("Beta Room");
        AssertThat(ReferenceEquals(panelBefore, fixture.Overlay.ServerChatPanelForTests)).IsTrue();
    }

    [TestCase]
    public async Task Visible_home_channel_consumes_incoming_messages_without_unread()
    {
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready);

        fixture.ServerState.AppendConfirmedForTests("message", "A", "hello", 1, false);
        await fixture.Runner.AwaitIdleFrame();

        AssertThat(fixture.ServerState.UnreadCount).IsEqual(0);
        AssertThat(fixture.Overlay.ServerChatPanelForTests.TestState.MessageCount).IsEqual(1);
    }

    [TestCase]
    public async Task Lobby_chat_uses_light_sidebar_surface_without_changing_default_room_style()
    {
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready);
        fixture.ServerState.SetEnabledRichFeatures(new LanConnectChatFeatureVersions(1, 1, 1, 0));
        fixture.ServerState.AppendConfirmedForTests("message", "A", "hello", 1, false);
        await fixture.Runner.AwaitIdleFrame();

        LanConnectBasicChatPanel panel = fixture.Overlay.ServerChatPanelForTests;
        AssertThat(Find<Button>(panel, LanConnectEmojiPicker.ToggleButtonName).Visible).IsTrue();
        AssertThat(panel.ChatVisualStyle).IsEqual(LanConnectChatVisualStyle.LobbySidebar);
        Label title = Find<Label>(panel, "ChatChannelTitle");
        AssertThat(title.GetThemeColor("font_color").R).IsLess(0.4f);

        LanConnectRichDraftEditor draft = Find<LanConnectRichDraftEditor>(
            panel,
            LanConnectConstants.ChatRichDraftEditorName);
        AssertThat(draft.ChatVisualStyle).IsEqual(LanConnectChatVisualStyle.LobbySidebar);
        PanelContainer draftSurface = Find<PanelContainer>(draft, "ChatDraftSurface");
        StyleBoxFlat draftStyle = (StyleBoxFlat)draftSurface.GetThemeStylebox("panel");
        AssertThat(draftStyle.BgColor.R).IsGreater(0.9f);
        AssertThat(draftStyle.BorderColor.R).IsGreater(0.7f);
        Label budget = Find<Label>(draft, LanConnectConstants.ChatDraftBudgetName);
        AssertThat(budget.Visible).IsFalse();
        AssertThat(panel.TestState.DraftRect.Size.Y).IsLessEqual(44f);
        AssertThat(panel.TestState.SendRect.Size.Y).IsLessEqual(44f);

        PanelContainer message = Find<PanelContainer>(panel, "ChatMessageRow0");
        StyleBoxFlat messageStyle = (StyleBoxFlat)message.GetThemeStylebox("panel");
        AssertThat(messageStyle.BgColor.A).IsEqualApprox(0f, 0.01f);
        AssertThat(messageStyle.BorderWidthBottom).IsEqual(1);

        Button emoji = Find<Button>(panel, LanConnectEmojiPicker.ButtonPrefix + "smile");
        StyleBoxFlat emojiStyle = (StyleBoxFlat)emoji.GetThemeStylebox("normal");
        AssertThat(emojiStyle.BgColor.R).IsGreater(0.9f);

        LanConnectBasicChatPanel defaultPanel = AutoFree(new LanConnectBasicChatPanel())!;
        AssertThat(defaultPanel.ChatVisualStyle).IsEqual(LanConnectChatVisualStyle.DarkOverlay);
    }

    [TestCase]
    public async Task Server_context_rotation_rebinds_the_existing_panel_to_the_new_state()
    {
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready);
        LanConnectBasicChatPanel panel = fixture.Overlay.ServerChatPanelForTests;
        LanConnectChatChannelState replacement = ReadyState("replacement");
        replacement.AppendConfirmedForTests("new-server-message", "B", "new server", 1, false);

        fixture.Overlay.RebindServerChatForTests(replacement);
        await fixture.Runner.AwaitIdleFrame();

        AssertThat(ReferenceEquals(panel, fixture.Overlay.ServerChatPanelForTests)).IsTrue();
        AssertThat(ReferenceEquals(panel.State, replacement)).IsTrue();
        AssertThat(panel.TestState.MessageCount).IsEqual(1);
        AssertThat(fixture.ServerState.IsVisible).IsFalse();
        AssertThat(replacement.IsVisible).IsTrue();
    }

    [TestCase]
    public async Task Server_override_requires_explicit_coordinated_apply()
    {
        List<string> switches = [];
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready,
            server =>
            {
                switches.Add(server);
                return Task.FromResult(CancellationToken.None);
            },
            BundledDefaultServer);

        string requestedServer = string.Equals(
            LanConnectConfig.LobbyServerBaseUrlOverride,
            "https://phase2-gate.example",
            StringComparison.Ordinal)
            ? "https://phase2-gate-alt.example"
            : "https://phase2-gate.example";
        fixture.Overlay.SetServerOverrideDraftForTests(requestedServer);
        AssertThat(fixture.Overlay.ServerOverrideApplyEnabledForTests).IsTrue();
        fixture.Overlay.PersistSettingsForTests();
        AssertThat(switches.Count).IsEqual(0);

        await fixture.Overlay.ClearNetworkOverridesForTests();
        AssertThat(switches.Count).IsEqual(0);

        fixture.Overlay.SetServerOverrideDraftForTests(requestedServer);

        await fixture.Overlay.ApplyServerOverrideForTests();

        AssertThat(switches.Count).IsEqual(1);
        AssertThat(switches[0]).IsEqual(requestedServer);

        await fixture.Overlay.ClearNetworkOverridesForTests();

        AssertThat(switches.Count).IsEqual(2);
        AssertThat(switches[1]).IsEqual(BundledDefaultServer);
    }

    [TestCase]
    public async Task Server_switch_disables_all_switch_entrypoints_while_in_flight()
    {
        TaskCompletionSource<CancellationToken> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready,
            _ => release.Task,
            BundledDefaultServer);
        fixture.Overlay.SetServerOverrideDraftForTests("https://busy.example");

        Task apply = fixture.Overlay.ApplyServerOverrideForTests();
        await fixture.Runner.AwaitIdleFrame();

        AssertThat(fixture.Overlay.ServerOverrideApplyEnabledForTests).IsFalse();
        AssertThat(fixture.Overlay.DirectoryServerButtonEnabledForTests).IsFalse();

        release.SetResult(CancellationToken.None);
        await apply;

        AssertThat(fixture.Overlay.DirectoryServerButtonEnabledForTests).IsTrue();
    }

    [TestCase]
    public async Task Superseded_switch_does_not_report_success_or_apply_the_override()
    {
        using CancellationTokenSource superseded = new();
        superseded.Cancel();
        int switches = 0;
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready,
            _ =>
            {
                switches++;
                return Task.FromResult(superseded.Token);
            },
            BundledDefaultServer);
        fixture.Overlay.SetServerOverrideDraftForTests("https://superseded.example");

        await fixture.Overlay.ApplyServerOverrideForTests();

        AssertThat(fixture.Overlay.LastStatusMessageForTests).Contains("取消");
        AssertThat(fixture.Overlay.ServerOverrideApplyEnabledForTests).IsTrue();
        await fixture.Overlay.ClearNetworkOverridesForTests();
        AssertThat(switches).IsEqual(1);
    }

    [TestCase]
    public async Task Persisted_then_failed_switch_remains_retryable()
    {
        const string requestedServer = "https://retry.example";
        int switches = 0;
        LobbyOverlayFixture? fixture = null;
        fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready,
            _ =>
            {
                switches++;
                if (switches == 1)
                {
                    fixture!.Overlay.SetPersistedServerOverrideForTests(requestedServer);
                    throw new InvalidOperationException("connect failed");
                }
                return Task.FromResult(CancellationToken.None);
            },
            BundledDefaultServer);
        using (fixture)
        {
            fixture.Overlay.SetServerOverrideDraftForTests(requestedServer);

            await fixture.Overlay.ApplyServerOverrideForTests();

            AssertThat(fixture.Overlay.ServerOverrideApplyEnabledForTests).IsTrue();
            AssertThat(fixture.Overlay.LastStatusMessageForTests).Contains("失败");

            await fixture.Overlay.ApplyServerOverrideForTests();

            AssertThat(switches).IsEqual(2);
            AssertThat(fixture.Overlay.LastStatusMessageForTests).Contains("已切换");
        }
    }

    [TestCase]
    public async Task Active_room_refresh_disables_every_server_switch_entrypoint()
    {
        int switches = 0;
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready,
            _ =>
            {
                switches++;
                return Task.FromResult(CancellationToken.None);
            },
            BundledDefaultServer);
        fixture.Overlay.SetServerOverrideDraftForTests("https://after-refresh.example");

        fixture.Overlay.SetRefreshInFlightForTests(true);

        AssertThat(fixture.Overlay.ServerOverrideApplyEnabledForTests).IsFalse();
        AssertThat(fixture.Overlay.ClearNetworkOverridesEnabledForTests).IsFalse();
        AssertThat(fixture.Overlay.DirectoryServerButtonEnabledForTests).IsFalse();
        await fixture.Overlay.ApplyServerOverrideForTests();
        await fixture.Overlay.ClearNetworkOverridesForTests();
        AssertThat(switches).IsEqual(0);

        fixture.Overlay.SetRefreshInFlightForTests(false);

        AssertThat(fixture.Overlay.ServerOverrideApplyEnabledForTests).IsTrue();
        AssertThat(fixture.Overlay.DirectoryServerButtonEnabledForTests).IsTrue();
    }

    [TestCase]
    public async Task Server_picker_is_serialized_and_cancel_restores_entries()
    {
        int launches = 0;
        Action? cancelPicker = null;
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready,
            switchServer: _ => Task.FromResult(CancellationToken.None),
            defaultServer: BundledDefaultServer,
            launchServerPicker: (_, onCancelled, _) =>
            {
                launches++;
                cancelPicker = onCancelled;
            });
        fixture.Overlay.SetServerOverrideDraftForTests("https://picker.example");

        fixture.Overlay.SetRefreshInFlightForTests(true);
        fixture.Overlay.OpenServerPickerForTests();
        AssertThat(launches).IsEqual(0);

        fixture.Overlay.SetRefreshInFlightForTests(false);
        fixture.Overlay.OpenServerPickerForTests();
        fixture.Overlay.OpenServerPickerForTests();

        AssertThat(launches).IsEqual(1);
        AssertThat(fixture.Overlay.ServerPickerOpenForTests).IsTrue();
        AssertThat(fixture.Overlay.RefreshButtonEnabledForTests).IsFalse();
        AssertThat(fixture.Overlay.ServerOverrideApplyEnabledForTests).IsFalse();
        AssertThat(fixture.Overlay.ClearNetworkOverridesEnabledForTests).IsFalse();
        AssertThat(fixture.Overlay.DirectoryServerButtonEnabledForTests).IsFalse();
        AssertThat(fixture.Overlay.CreateRoomButtonEnabledForTests).IsFalse();
        AssertThat(fixture.Overlay.JoinRoomButtonEnabledForTests).IsFalse();

        cancelPicker!();

        AssertThat(fixture.Overlay.ServerPickerOpenForTests).IsFalse();
        AssertThat(fixture.Overlay.RefreshButtonEnabledForTests).IsTrue();
        AssertThat(fixture.Overlay.DirectoryServerButtonEnabledForTests).IsTrue();
        AssertThat(fixture.Overlay.CreateRoomButtonEnabledForTests).IsTrue();
        AssertThat(fixture.Overlay.JoinRoomButtonEnabledForTests).IsTrue();
    }

    [TestCase]
    public async Task Picker_name_correction_survives_lobby_persistence_without_applying_address_draft()
    {
        string originalName = LanConnectConfig.PlayerDisplayName;
        string originalServerOverride = LanConnectConfig.LobbyServerBaseUrlOverride;
        try
        {
            Action? cancelPicker = null;
            string? nameOnOpen = null;
            using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
                new Vector2I(1920, 1080),
                LanConnectServerChatPresentation.Ready,
                launchServerPicker: (_, onCancelled, _) =>
                {
                    nameOnOpen = LanConnectConfig.PlayerDisplayName;
                    cancelPicker = onCancelled;
                });
            LineEdit name = fixture.Overlay.FindChildren("*", "LineEdit", recursive: true, owned: false)
                .OfType<LineEdit>()
                .Single(input => input.PlaceholderText == "留空时自动使用当前系统用户名");
            name.Text = "Draft";
            fixture.Overlay.SetServerOverrideDraftForTests("https://draft.example");

            fixture.Overlay.OpenServerPickerForTests();
            AssertThat(nameOnOpen).IsEqual("Draft");
            LanConnectConfig.PlayerDisplayName = "Corrected";
            cancelPicker!();
            fixture.Overlay.PersistSettingsForTests();

            AssertThat(name.Text).IsEqual("Corrected");
            Label nameCounter = name.GetParent()
                .FindChildren("*", "Label", recursive: true, owned: false)
                .OfType<Label>()
                .Single(label => label.Text.EndsWith($"/{LanConnectConfig.MaxPlayerDisplayNameLength}", StringComparison.Ordinal));
            AssertThat(nameCounter.Text).IsEqual($"9/{LanConnectConfig.MaxPlayerDisplayNameLength}");
            AssertThat(LanConnectConfig.PlayerDisplayName).IsEqual("Corrected");
            AssertThat(fixture.Overlay.ServerOverrideApplyEnabledForTests).IsTrue();
            AssertThat(LanConnectConfig.LobbyServerBaseUrlOverride).IsEqual(originalServerOverride);
        }
        finally
        {
            LanConnectConfig.PlayerDisplayName = originalName;
        }
    }

    [TestCase]
    public async Task Failed_picker_switch_settles_without_picked_or_cancelled_callbacks()
    {
        Action? settlePicker = null;
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready,
            switchServer: _ => Task.FromResult(CancellationToken.None),
            defaultServer: BundledDefaultServer,
            launchServerPicker: (_, _, onSettled) => settlePicker = onSettled);
        fixture.Overlay.SetServerOverrideDraftForTests("https://picker-failure.example");

        fixture.Overlay.OpenServerPickerForTests();
        AssertThat(fixture.Overlay.ServerPickerOpenForTests).IsTrue();

        settlePicker!();

        AssertThat(fixture.Overlay.ServerPickerOpenForTests).IsFalse();
        AssertThat(fixture.Overlay.RefreshButtonEnabledForTests).IsTrue();
        AssertThat(fixture.Overlay.ServerOverrideApplyEnabledForTests).IsTrue();
        AssertThat(fixture.Overlay.DirectoryServerButtonEnabledForTests).IsTrue();
        AssertThat(fixture.Overlay.CreateRoomButtonEnabledForTests).IsTrue();
        AssertThat(fixture.Overlay.JoinRoomButtonEnabledForTests).IsTrue();
    }

    [TestCase]
    public async Task Successful_switch_with_failed_refresh_preserves_refresh_failure_status()
    {
        int switches = 0;
        int refreshes = 0;
        using LobbyOverlayFixture fixture = await LobbyOverlayFixture.Create(
            new Vector2I(1920, 1080),
            LanConnectServerChatPresentation.Ready,
            switchServer: _ =>
            {
                switches++;
                return Task.FromResult(CancellationToken.None);
            },
            defaultServer: BundledDefaultServer,
            refreshServer: _ =>
            {
                refreshes++;
                return Task.FromResult(false);
            });
        fixture.Overlay.SetServerOverrideDraftForTests("https://refresh-fails.example");

        await fixture.Overlay.ApplyServerOverrideForTests();

        AssertThat(switches).IsEqual(1);
        AssertThat(refreshes).IsEqual(1);
        AssertThat(fixture.Overlay.LastStatusMessageForTests).Contains("可能服务器拥堵");
        AssertThat(fixture.Overlay.LastStatusMessageForTests.Contains("已切换", StringComparison.Ordinal)).IsFalse();
    }

    private static LanConnectChatChannelState ReadyState(string instanceId)
    {
        LanConnectChatChannelState state = new(LanConnectChatChannel.Server);
        state.Apply(new ServerChatInboundEnvelope
        {
            Type = "chat_ready",
            Channel = LanConnectChatChannel.Server,
            ServerChatVersion = 1,
            InstanceId = instanceId,
            HistoryEpoch = 1,
            ChatEnabled = true,
            EnabledFeatures = new ServerChatEnabledFeatures()
        });
        state.SetPresentationForTests(LanConnectServerChatPresentation.Ready);
        return state;
    }

    private static T Find<T>(Node root, string name) where T : Node =>
        root.FindChild(name, recursive: true, owned: false) as T ??
        throw new InvalidOperationException($"Missing {typeof(T).Name} node: {name}");
}

internal sealed class LobbyOverlayFixture : IDisposable
{
    private LobbyOverlayFixture(
        LanConnectLobbyOverlay overlay,
        LanConnectChatChannelState serverState,
        ISceneRunner runner)
    {
        Overlay = overlay;
        ServerState = serverState;
        Runner = runner;
    }

    internal LanConnectLobbyOverlay Overlay { get; }

    internal LanConnectChatChannelState ServerState { get; }

    internal ISceneRunner Runner { get; }

    internal static async Task<LobbyOverlayFixture> Create(
        Vector2I viewportSize,
        LanConnectServerChatPresentation presentation,
        Func<string, Task<CancellationToken>>? switchServer = null,
        string? defaultServer = null,
        Action<Func<string, Task>, Action, Action>? launchServerPicker = null,
        Func<CancellationToken, Task<bool>>? refreshServer = null)
    {
        LanConnectChatChannelState serverState = new(LanConnectChatChannel.Server);
        serverState.SetPresentationForTests(presentation);
        if (presentation == LanConnectServerChatPresentation.Ready)
        {
            serverState.Apply(new ServerChatInboundEnvelope
            {
                Type = "chat_ready",
                Channel = LanConnectChatChannel.Server,
                ServerChatVersion = 1,
                InstanceId = "overlay-tests",
                HistoryEpoch = 1,
                ChatEnabled = true,
                EnabledFeatures = new ServerChatEnabledFeatures()
            });
            serverState.SetPresentationForTests(LanConnectServerChatPresentation.Ready);
        }

        SubViewport sceneRoot = AutoFree(new SubViewport
        {
            Size = viewportSize,
            Disable3D = true
        })!;
        LanConnectLobbyOverlay overlay = new() { Visible = false };
        overlay.SetProcess(false);
        sceneRoot.AddChild(overlay);
        ISceneRunner runner = ISceneRunner.Load(sceneRoot, autoFree: true);
        await runner.AwaitIdleFrame();
        overlay.ConfigureForTests(
            viewportSize,
            serverState,
            Rooms(),
            send: _ => Task.CompletedTask,
            retry: _ => Task.CompletedTask,
            switchServer: switchServer,
            defaultServer: defaultServer,
            launchServerPicker: launchServerPicker,
            refreshServer: refreshServer);
        await runner.AwaitIdleFrame();
        await overlay.RefreshLayoutForTests(viewportSize);
        await runner.AwaitIdleFrame();
        return new LobbyOverlayFixture(overlay, serverState, runner);
    }

    public void Dispose() => Runner.Dispose();

    private static IReadOnlyList<LobbyRoomSummary> Rooms() =>
    [
        new LobbyRoomSummary
        {
            RoomId = "room-a",
            RoomName = "Alpha Room",
            HostPlayerName = "Ironclad",
            CurrentPlayers = 1,
            MaxPlayers = 4,
            GameMode = "standard",
            Version = "1.0",
            ModVersion = "0.5.0",
            Status = "waiting",
            ProtocolProfile = LanConnectProtocolProfiles.Extended8p,
            ProtocolProfileV2 = LanConnectProtocolProfileExtensions.CompatCanonical,
            ProtocolSelection = new LobbyProtocolSelectionDto
            {
                Profile = LanConnectProtocolProfileExtensions.CompatCanonical,
                SelectedLanProtocolVersion = 0,
                Carrier = "none",
                MinimumClientVersion = "0.3.0",
                MaxPlayers = 4,
                GameVersion = "1.0",
                RitsuLibPresent = false,
                CapabilityDigest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
            }
        },
        new LobbyRoomSummary
        {
            RoomId = "room-b",
            RoomName = "Beta Room",
            HostPlayerName = "Silent",
            CurrentPlayers = 3,
            MaxPlayers = 4,
            GameMode = "daily",
            Version = "1.0",
            ModVersion = "0.5.0",
            Status = "waiting",
            RequiresPassword = true,
            ProtocolProfile = LanConnectProtocolProfiles.Extended8p,
            ProtocolProfileV2 = LanConnectProtocolProfileExtensions.TailCanonical,
            ProtocolSelection = new LobbyProtocolSelectionDto
            {
                Profile = LanConnectProtocolProfileExtensions.TailCanonical,
                SelectedLanProtocolVersion = 1,
                Carrier = "ritsulib_sidecar_v1",
                MinimumClientVersion = "0.6.0-alpha.1",
                MaxPlayers = 4,
                GameVersion = "1.0",
                RitsuLibPresent = true,
                CapabilityDigest = "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789"
            }
        }
    ];
}

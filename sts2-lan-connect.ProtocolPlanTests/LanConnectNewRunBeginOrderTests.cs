using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;
using Sts2LanConnect.Scripts;
using Binding = Sts2LanConnect.Scripts.LanConnectTailMessageRuntime.Binding;

namespace Sts2LanConnect.ProtocolPlanTests;

public sealed class LanConnectNewRunBeginOrderTests
{
    private const BindingFlags AllFlags =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static readonly object ModelInitLock = new();
    private static bool _modelsInitialized;

    private static readonly MethodInfo StartRunLobbyCtorPostfixMethod =
        typeof(LanConnectLobbyCapacityPatches).GetMethod("StartRunLobbyCtorPostfix", AllFlags)!;
    private static readonly MethodInfo BeginRunForAllPlayersPrefixMethod =
        typeof(LanConnectLobbyCapacityPatches).GetMethod("BeginRunForAllPlayersPrefix", AllFlags)!;
    private static readonly MethodInfo BeginRunForAllPlayersMethod =
        typeof(StartRunLobby).GetMethod("BeginRunForAllPlayers", AllFlags)!;
    private static readonly MethodInfo BeginRunLocallyMethod =
        typeof(StartRunLobby).GetMethod("BeginRunLocally", AllFlags)!;
    private static readonly MethodInfo TryAddPlayerMethod =
        typeof(StartRunLobby).GetMethod("TryAddPlayerInFirstAvailableSlot", AllFlags)!;
    private static readonly MethodInfo InitializeSeedMethod =
        typeof(Player).GetMethod("InitializeSeed", AllFlags)!;

    private static readonly MethodInfo PrepareStartRunRosterMethod =
        typeof(LanConnectTailMessageRuntime).GetMethod("PrepareStartRunRoster", AllFlags)!;
    private static readonly MethodInfo PreparePlayerJoinedMethod =
        typeof(LanConnectTailMessageRuntime).GetMethod("PreparePlayerJoined", AllFlags)!;
    private static readonly MethodInfo PrepareBeginRunMethod =
        typeof(LanConnectTailMessageRuntime).GetMethod("PrepareBeginRun", AllFlags)!;
    private static readonly MethodInfo RestoreStartRunResponseMethod =
        typeof(LanConnectTailMessageRuntime).GetMethod("RestoreStartRunResponse", AllFlags)!;
    private static readonly MethodInfo RestorePlayerJoinedMethod =
        typeof(LanConnectTailMessageRuntime).GetMethod("RestorePlayerJoined", AllFlags)!;
    private static readonly MethodInfo RestoreBeginRunMethod =
        typeof(LanConnectTailMessageRuntime).GetMethod("RestoreBeginRun", AllFlags)!;

    [Fact]
    public void Current_game_BeginRunForAllPlayers_accepts_the_production_order_prefix()
    {
        Harmony harmony = new("sts2_lan_connect.tests.begin-run-order." + Guid.NewGuid().ToString("N"));
        try
        {
            harmony.Patch(
                BeginRunForAllPlayersMethod,
                prefix: new HarmonyMethod(BeginRunForAllPlayersPrefixMethod) { priority = Priority.First });

            Patches? info = Harmony.GetPatchInfo(BeginRunForAllPlayersMethod);
            Assert.NotNull(info);
            Assert.Contains(info!.Prefixes, patch =>
                patch.owner == harmony.Id
                && patch.PatchMethod == BeginRunForAllPlayersPrefixMethod
                && patch.priority == Priority.First);
        }
        finally
        {
            harmony.Unpatch(BeginRunForAllPlayersMethod, HarmonyPatchType.Prefix, harmony.Id);
        }
    }

    [Fact]
    public void Scenario_46A_three_player_middle_rejoin_matches_order_attributes_and_seeds_across_host_and_both_clients()
    {
        EnsureGameModelsInitialized();
        using BeginRunHarnessScope harness = new();

        CharacterModel[] characters =
        [
            ModelDb.Character<Ironclad>(),
            ModelDb.Character<Silent>(),
            ModelDb.Character<Defect>()
        ];

        RunResult result = ExecuteReconnectScenario(
            capacity: 3,
            mask: 0b111,
            leavingIndex: 1,
            leaveOnly: false,
            replaceWithNewPlayer: false,
            assignDistinctMetadata: true,
            characterPool: characters);

        Assert.Equal([100UL, 101UL, 102UL], result.HostPlayers.Select(static p => p.id));
        Assert.Equal([0, 1, 2], result.HostPlayers.Select(static p => p.slotId));
        Assert.Equal(FormatRoster(result.HostPlayers), FormatRoster(result.RemainingClientPlayers));
        Assert.Equal(FormatRoster(result.HostPlayers), FormatRoster(result.ReturningClientPlayers!));
        Assert.Equal([1u, 2u, 2u, 3u], result.Revisions);
        Assert.Equal(0, result.RemainingClientSeedRejects);
        Assert.Equal(0, result.ReturningClientSeedRejects);

        // Verify character, unlock/ascension, and ready flags stayed bound to each player identity.
        for (int index = 0; index < result.HostPlayers.Count; index++)
        {
            StartRunLobbyPlayer hostPlayer = result.HostPlayers[index];
            StartRunLobbyPlayer clientPlayer = result.RemainingClientPlayers[index];
            StartRunLobbyPlayer returnedPlayer = result.ReturningClientPlayers![index];
            Assert.Equal(hostPlayer.id, clientPlayer.id);
            Assert.Equal(hostPlayer.id, returnedPlayer.id);
            Assert.Equal(hostPlayer.slotId, clientPlayer.slotId);
            Assert.Equal(hostPlayer.slotId, returnedPlayer.slotId);
            Assert.Equal(hostPlayer.character.Id, clientPlayer.character.Id);
            Assert.Equal(hostPlayer.character.Id, returnedPlayer.character.Id);
            Assert.Equal(hostPlayer.maxStandardAscension, clientPlayer.maxStandardAscension);
            Assert.Equal(hostPlayer.maxBlitzAscension, clientPlayer.maxBlitzAscension);
            Assert.Equal(hostPlayer.isRotatingDread, clientPlayer.isRotatingDread);
            Assert.Equal(hostPlayer.isModded, clientPlayer.isModded);
            Assert.True(hostPlayer.isReady);
            Assert.True(clientPlayer.isReady);
            Assert.True(returnedPlayer.isReady);
        }
    }

    [Fact]
    public void Scenario_46B_replacement_last_slot_rejoin_and_leave_only_begin_run_match_across_three_and_eight_players()
    {
        EnsureGameModelsInitialized();
        using BeginRunHarnessScope harness = new();

        CharacterModel[] characters =
        [
            ModelDb.Character<Ironclad>(),
            ModelDb.Character<Silent>(),
            ModelDb.Character<Defect>(),
            ModelDb.Character<Necrobinder>(),
            ModelDb.Character<Regent>()
        ];

        // 3-player & 8-player middle slot leave + replacement by new player ID 999
        foreach (int capacity in new[] { 3, 8 })
        {
            int fullMask = (1 << capacity) - 1;
            RunResult replaced = ExecuteReconnectScenario(
                capacity, fullMask, leavingIndex: 1, leaveOnly: false, replaceWithNewPlayer: true,
                assignDistinctMetadata: true, characterPool: characters);
            Assert.DoesNotContain(replaced.HostPlayers, static p => p.id == 101UL);
            Assert.Contains(replaced.HostPlayers, static p => p.id == 999UL && p.slotId == 1);
            Assert.Equal(FormatRoster(replaced.HostPlayers), FormatRoster(replaced.RemainingClientPlayers));
            Assert.Equal(FormatRoster(replaced.HostPlayers), FormatRoster(replaced.ReturningClientPlayers!));
            Assert.Equal(0, replaced.RemainingClientSeedRejects);
            Assert.Equal(0, replaced.ReturningClientSeedRejects);

            // Last-slot leave and rejoin
            RunResult lastRejoin = ExecuteReconnectScenario(
                capacity, fullMask, leavingIndex: capacity - 1, leaveOnly: false, replaceWithNewPlayer: false,
                assignDistinctMetadata: true, characterPool: characters);
            Assert.Equal(FormatRoster(lastRejoin.HostPlayers), FormatRoster(lastRejoin.RemainingClientPlayers));
            Assert.Equal(FormatRoster(lastRejoin.HostPlayers), FormatRoster(lastRejoin.ReturningClientPlayers!));
            Assert.Equal(0, lastRejoin.RemainingClientSeedRejects);
            Assert.Equal(0, lastRejoin.ReturningClientSeedRejects);

            // Leave-only immediate begin run (3->2 and 8->7)
            RunResult leaveOnly = ExecuteReconnectScenario(
                capacity, fullMask, leavingIndex: 1, leaveOnly: true, replaceWithNewPlayer: false,
                assignDistinctMetadata: true, characterPool: characters);
            Assert.Equal(capacity - 1, leaveOnly.HostPlayers.Count);
            Assert.DoesNotContain(leaveOnly.HostPlayers, static p => p.id == 101UL);
            Assert.Equal(FormatRoster(leaveOnly.HostPlayers), FormatRoster(leaveOnly.RemainingClientPlayers));
            Assert.Equal(0, leaveOnly.RemainingClientSeedRejects);
        }
    }

    [Fact]
    public void Scenario_46C_all_448_single_reconnect_combinations_pass_through_production_BeginRunForAllPlayers_with_zero_rejects()
    {
        EnsureGameModelsInitialized();
        using BeginRunHarnessScope harness = new();

        int denseCount = 0;
        int sparseCount = 0;
        bool verifiedSparse026 = false;

        // 28 dense combinations: capacity 2..8, full mask, any non-host leaves and rejoins.
        for (int capacity = 2; capacity <= 8; capacity++)
        {
            int fullMask = (1 << capacity) - 1;
            for (int leavingIndex = 1; leavingIndex < capacity; leavingIndex++)
            {
                RunResult result = ExecuteReconnectScenario(
                    capacity, fullMask, leavingIndex, leaveOnly: false, replaceWithNewPlayer: false);
                Assert.Equal(FormatRoster(result.HostPlayers), FormatRoster(result.RemainingClientPlayers));
                Assert.Equal(FormatRoster(result.HostPlayers), FormatRoster(result.ReturningClientPlayers!));
                Assert.Equal(0, result.RemainingClientSeedRejects);
                Assert.Equal(0, result.ReturningClientSeedRejects);
                Assert.Equal([1u, 2u, 2u, 3u], result.Revisions);
                denseCount++;
            }
        }

        // 420 sparse combinations: capacity 8, host fixed at slot 0, non-contiguous occupied masks.
        for (int mask = 3; mask <= 255; mask += 2)
        {
            int playerCount = System.Numerics.BitOperations.PopCount((uint)mask);
            if (mask == (1 << playerCount) - 1)
            {
                continue;
            }

            for (int leavingIndex = 1; leavingIndex < playerCount; leavingIndex++)
            {
                RunResult result = ExecuteReconnectScenario(
                    capacity: 8, mask, leavingIndex, leaveOnly: false, replaceWithNewPlayer: false);
                Assert.Equal(FormatRoster(result.HostPlayers), FormatRoster(result.RemainingClientPlayers));
                Assert.Equal(FormatRoster(result.HostPlayers), FormatRoster(result.ReturningClientPlayers!));
                Assert.Equal(0, result.RemainingClientSeedRejects);
                Assert.Equal(0, result.ReturningClientSeedRejects);
                Assert.Equal([1u, 2u, 2u, 3u], result.Revisions);
                sparseCount++;
            }
        }

        // Explicit sparse 0, 2, 6 -> contiguous indices 0, 1, 2 check (leaving slot 2 so slots 0, 2, 6 stay).
        // Mask 0b0100_0111 (slots 0, 1, 2, 6) with slot 1 leaving -> 0, 2, 6 leave-only begin run!
        RunResult sparse026 = ExecuteReconnectScenario(
            capacity: 8,
            mask: (1 << 0) | (1 << 1) | (1 << 2) | (1 << 6),
            leavingIndex: 1,
            leaveOnly: true,
            replaceWithNewPlayer: false);
        Assert.Equal([0, 2, 6], sparse026.HostPlayers.Select(static p => p.slotId));
        Assert.Equal([0, 2, 6], sparse026.RemainingClientPlayers.Select(static p => p.slotId));
        Assert.Equal(0, sparse026.RemainingClientSeedRejects);
        Assert.Equal([0, 1, 2], sparse026.HostContiguousIndices);
        Assert.Equal([0, 1, 2], sparse026.ClientContiguousIndices);
        verifiedSparse026 = true;

        Assert.Equal(28, denseCount);
        Assert.Equal(420, sparseCount);
        Assert.Equal(448, denseCount + sparseCount);
        Assert.True(verifiedSparse026);
    }

    [Fact]
    public void Scenario_46D_negative_controls_reject_missing_roster_revision_and_player_seed_mismatch()
    {
        EnsureGameModelsInitialized();
        using BeginRunHarnessScope harness = new();

        LanConnectProtocolSelection selection = CreateTailSelection(3);
        using LanConnectSessionProtocolLease lease =
            LanConnectSessionProtocolState.Shared.FreezeHost(selection, "test-46d");

        (StartRunLobby lobby, CapturingHostService hostService) = CreateHostLobby(3);
        List<StartRunLobbyPlayer> players = lobby.Players;
        Assert.True(TryAdd(lobby, 100UL));
        Assert.True(TryAdd(lobby, 101UL));
        Assert.True(TryAdd(lobby, 102UL));

        Binding hostBinding = CreateRosterBinding();
        Binding gapClientBinding = CreateRosterBinding();

        LanConnectPreparedTailMessage join = PrepareStartRunRoster(players, selection, hostBinding);
        object joinBody = RoundTripWire<ClientLobbyJoinResponseMessage>(join.Message);
        RestoreStartRunResponse(joinBody, DecodeRoster(LanConnectSidecarMessageKind.LobbyJoinResponse, join, selection), gapClientBinding);

        // Player 101 leaves and rejoins; gapClient misses rev 2 (PlayerJoined).
        players.RemoveAt(1);
        hostBinding.RequireRoster().RecordHostLobbyDeparture(101UL);
        gapClientBinding.RequireRoster().RecordLobbyDeparture(100UL, 101UL);
        Assert.True(TryAdd(lobby, 101UL));
        _ = PrepareStartRunRoster(players, selection, hostBinding); // rev 2

        for (int i = 0; i < players.Count; i++)
        {
            StartRunLobbyPlayer p = players[i];
            p.isReady = true;
            players[i] = p;
        }

        // Production BeginRunForAllPlayers produces rev 3.
        InvokeBeginRunForAllPlayers(lobby, "ORDERTEST");
        LobbyBeginRunMessage beginMsg = Assert.IsType<LobbyBeginRunMessage>(hostService.LastSentMessage);
        LanConnectPreparedTailMessage beginPrepared = PrepareBeginRun(beginMsg, selection, hostBinding);
        LanConnectRosterSnapshot beginSnap = DecodeRoster(LanConnectSidecarMessageKind.LobbyBeginRun, beginPrepared, selection);
        object gapBeginBody = RoundTripWire<LobbyBeginRunMessage>(beginPrepared.Message);

        InvalidDataException revEx = Assert.Throws<InvalidDataException>(() =>
            RestoreBeginRun(gapBeginBody, beginSnap, gapClientBinding));
        Assert.Contains("increase by exactly one", revEx.Message, StringComparison.Ordinal);

        // Explicit player seed mismatch negative control: swapped order must be rejected by PlayerRngSet.LoadFromSerializable.
        List<StartRunLobbyPlayer> swapped = [players[0], players[2], players[1]];
        int rejects = CheckPlayerSeeds(players, swapped, out _, out _);
        Assert.Equal(2, rejects);
    }

    [Fact]
    public void Protocol_300_and_invalid_rosters_remain_untouched_and_invalid_tail_rosters_are_still_rejected()
    {
        EnsureGameModelsInitialized();
        using BeginRunHarnessScope harness = new();

        // 1. CompatV1 (protocol 300) must NOT reorder StartRunLobby.Players.
        LanConnectProtocolSelection compat = LanConnectProtocolSelection.CreateLocalCompat(4, "0.113.1", "aabb");
        using (LanConnectSessionProtocolState.Shared.FreezeHost(compat, "test-300"))
        {
            (StartRunLobby lobby, CapturingHostService hostService) = CreateHostLobby(4);
            Assert.True(TryAdd(lobby, 100UL));
            Assert.True(TryAdd(lobby, 101UL));
            Assert.True(TryAdd(lobby, 102UL));
            lobby.Players.RemoveAt(1);
            Assert.True(TryAdd(lobby, 101UL));
            Assert.Equal([100UL, 102UL, 101UL], lobby.Players.Select(static p => p.id));

            InvokeBeginRunForAllPlayers(lobby, "COMPAT300");

            Assert.Equal([100UL, 102UL, 101UL], lobby.Players.Select(static p => p.id));
            LobbyBeginRunMessage sent = Assert.IsType<LobbyBeginRunMessage>(hostService.LastSentMessage);
            Assert.Equal([100UL, 102UL, 101UL], sent.playersInLobby!.Select(static p => p.id));
        }

        // 2. Solo 2->1 Tail snapshot is left untouched by prefix and still rejected by PrepareBeginRun.
        LanConnectProtocolSelection tail = CreateTailSelection(3);
        using (LanConnectSessionProtocolState.Shared.FreezeHost(tail, "test-solo"))
        {
            (StartRunLobby lobby, CapturingHostService hostService) = CreateHostLobby(3);
            Assert.True(TryAdd(lobby, 100UL));
            InvokeBeginRunForAllPlayers(lobby, "SOLO");
            LobbyBeginRunMessage sent = Assert.IsType<LobbyBeginRunMessage>(hostService.LastSentMessage);
            Assert.Single(sent.playersInLobby!);
            Assert.Throws<InvalidDataException>(() => PrepareBeginRun(sent, tail, CreateRosterBinding()));
        }

        // 3. Duplicate slot / duplicate player ID is left untouched by prefix and rejected by PrepareBeginRun.
        using (LanConnectSessionProtocolState.Shared.FreezeHost(tail, "test-dup"))
        {
            (StartRunLobby lobby, _) = CreateHostLobby(3);
            Assert.True(TryAdd(lobby, 100UL));
            Assert.True(TryAdd(lobby, 101UL));
            StartRunLobbyPlayer dup = lobby.Players[1];
            dup.slotId = 0; // collides with host slot 0
            lobby.Players[1] = dup;
            Assert.False(LanConnectLobbyCapacityPatches.CanonicalizeTailBeginRunPlayers(lobby.Players));
            Assert.Throws<InvalidDataException>(() =>
                PrepareBeginRun(
                    new LobbyBeginRunMessage { playersInLobby = lobby.Players, modifiers = [], act1 = "Act1", seed = "DUP" },
                    tail,
                    CreateRosterBinding()));
        }
    }

    private sealed record RunResult(
        List<StartRunLobbyPlayer> HostPlayers,
        List<StartRunLobbyPlayer> RemainingClientPlayers,
        List<StartRunLobbyPlayer>? ReturningClientPlayers,
        uint[] Revisions,
        int RemainingClientSeedRejects,
        int ReturningClientSeedRejects,
        int[] HostContiguousIndices,
        int[] ClientContiguousIndices);

    private static RunResult ExecuteReconnectScenario(
        int capacity,
        int mask,
        int leavingIndex,
        bool leaveOnly,
        bool replaceWithNewPlayer,
        bool assignDistinctMetadata = false,
        CharacterModel[]? characterPool = null)
    {
        LanConnectProtocolSelection selection = CreateTailSelection(capacity);
        using LanConnectSessionProtocolLease lease =
            LanConnectSessionProtocolState.Shared.FreezeHost(selection, "test-46");

        (StartRunLobby lobby, CapturingHostService hostService) = CreateHostLobby(capacity);
        List<StartRunLobbyPlayer> list = lobby.Players;

        // Fill capacity and assert capacity+1 is refused (#44 regression).
        for (int i = 0; i < capacity; i++)
        {
            Assert.True(TryAdd(lobby, (ulong)(100 + i)));
        }
        Assert.False(TryAdd(lobby, 999UL));
        Assert.Equal(capacity, list.Count);

        // Apply occupancy mask while preserving each player's real slotId.
        list.RemoveAll(player => (mask & (1 << player.slotId)) == 0);

        if (assignDistinctMetadata && characterPool != null)
        {
            for (int i = 0; i < list.Count; i++)
            {
                list[i] = WithMetadata(list[i], characterPool[list[i].slotId % characterPool.Length]);
            }
        }

        Binding hostBinding = CreateRosterBinding();
        Binding remainingClientBinding = CreateRosterBinding();

        LanConnectPreparedTailMessage initialJoin = PrepareStartRunRoster(list, selection, hostBinding);
        object initialJoinBody = RoundTripWire<ClientLobbyJoinResponseMessage>(initialJoin.Message);
        RestoreStartRunResponse(
            initialJoinBody,
            DecodeRoster(LanConnectSidecarMessageKind.LobbyJoinResponse, initialJoin, selection),
            remainingClientBinding);

        ulong leavingId = list[leavingIndex].id;
        list.RemoveAt(leavingIndex);
        hostBinding.RequireRoster().RecordHostLobbyDeparture(leavingId);
        remainingClientBinding.RequireRoster().RecordLobbyDeparture(100UL, leavingId);

        if (leaveOnly)
        {
            MarkAllReady(list);
            InvokeBeginRunForAllPlayers(lobby, "ORDERTEST");
            LobbyBeginRunMessage sent = Assert.IsType<LobbyBeginRunMessage>(hostService.LastSentMessage);
            LanConnectPreparedTailMessage beginPrepared = PrepareBeginRun(sent, selection, hostBinding);
            LanConnectRosterSnapshot beginSnap = DecodeRoster(
                LanConnectSidecarMessageKind.LobbyBeginRun, beginPrepared, selection);
            object beginBody = RoundTripWire<LobbyBeginRunMessage>(beginPrepared.Message);
            RestoreBeginRun(beginBody, beginSnap, remainingClientBinding);
            List<StartRunLobbyPlayer> restored = ((LobbyBeginRunMessage)beginBody).playersInLobby!;

            int rejects = CheckPlayerSeeds(lobby.Players, restored, out int[] hostIdx, out int[] clientIdx);
            return new RunResult(
                lobby.Players.ToList(),
                restored,
                null,
                [
                    DecodeRoster(LanConnectSidecarMessageKind.LobbyJoinResponse, initialJoin, selection).RosterRevision,
                    beginSnap.RosterRevision
                ],
                rejects,
                0,
                hostIdx,
                clientIdx);
        }

        int firstFreeSlot = Enumerable.Range(0, capacity).First(slot => list.All(p => p.slotId != slot));
        ulong joinedId = replaceWithNewPlayer ? 999UL : leavingId;
        Assert.True(TryAdd(lobby, joinedId));
        Assert.Equal(firstFreeSlot, list[^1].slotId);
        if (assignDistinctMetadata && characterPool != null)
        {
            list[^1] = WithMetadata(list[^1], characterPool[(int)(joinedId % (ulong)characterPool.Length)]);
        }

        LanConnectPreparedTailMessage rejoin = PrepareStartRunRoster(list, selection, hostBinding);
        Binding returningClientBinding = CreateRosterBinding();
        object rejoinBody = RoundTripWire<ClientLobbyJoinResponseMessage>(rejoin.Message);
        RestoreStartRunResponse(
            rejoinBody,
            DecodeRoster(LanConnectSidecarMessageKind.LobbyJoinResponse, rejoin, selection),
            returningClientBinding);

        LanConnectPreparedTailMessage playerJoined = PreparePlayerJoined(list[^1], selection, hostBinding);
        object playerJoinedBody = RoundTripWire<PlayerJoinedMessage>(playerJoined.Message);
        RestorePlayerJoined(
            playerJoinedBody,
            DecodeRoster(LanConnectSidecarMessageKind.PlayerJoined, playerJoined, selection),
            remainingClientBinding);

        MarkAllReady(list);

        // Production entry point: BeginRunForAllPlayers (with real production prefix patched via Harmony).
        InvokeBeginRunForAllPlayers(lobby, "ORDERTEST");
        LobbyBeginRunMessage beginMessage = Assert.IsType<LobbyBeginRunMessage>(hostService.LastSentMessage);
        LanConnectPreparedTailMessage beginMsgPrepared = PrepareBeginRun(beginMessage, selection, hostBinding);
        LanConnectRosterSnapshot beginSnapshot = DecodeRoster(
            LanConnectSidecarMessageKind.LobbyBeginRun, beginMsgPrepared, selection);

        object remainingBeginBody = RoundTripWire<LobbyBeginRunMessage>(beginMsgPrepared.Message);
        RestoreBeginRun(remainingBeginBody, beginSnapshot, remainingClientBinding);
        List<StartRunLobbyPlayer> remainingRestored = ((LobbyBeginRunMessage)remainingBeginBody).playersInLobby!;

        object returningBeginBody = RoundTripWire<LobbyBeginRunMessage>(beginMsgPrepared.Message);
        RestoreBeginRun(returningBeginBody, beginSnapshot, returningClientBinding);
        List<StartRunLobbyPlayer> returningRestored = ((LobbyBeginRunMessage)returningBeginBody).playersInLobby!;

        int remainingRejects = CheckPlayerSeeds(lobby.Players, remainingRestored, out int[] hostIndices, out int[] clientIndices);
        int returningRejects = CheckPlayerSeeds(lobby.Players, returningRestored, out _, out _);

        uint[] revisions =
        [
            DecodeRoster(LanConnectSidecarMessageKind.LobbyJoinResponse, initialJoin, selection).RosterRevision,
            DecodeRoster(LanConnectSidecarMessageKind.LobbyJoinResponse, rejoin, selection).RosterRevision,
            DecodeRoster(LanConnectSidecarMessageKind.PlayerJoined, playerJoined, selection).RosterRevision,
            beginSnapshot.RosterRevision
        ];

        return new RunResult(
            lobby.Players.ToList(),
            remainingRestored,
            returningRestored,
            revisions,
            remainingRejects,
            returningRejects,
            hostIndices,
            clientIndices);
    }

    private static (StartRunLobby Lobby, CapturingHostService HostService) CreateHostLobby(int capacity)
    {
        StartRunLobby lobby = (StartRunLobby)RuntimeHelpers.GetUninitializedObject(typeof(StartRunLobby));
        CapturingHostService hostService = DispatchProxy.Create<INetHostGameService, CapturingHostService>() as CapturingHostService
            ?? throw new InvalidOperationException("Failed to create capturing host service.");
        SetField(lobby, "<Players>k__BackingField", new List<StartRunLobbyPlayer>());
        SetField(lobby, "_maxPlayers", 4);
        SetField(lobby, "<NetService>k__BackingField", hostService);
        // Daily/Dread bypasses SaveManager.Instance inside UpdatePreferredAscension() while exercising
        // the exact BeginRunForAllPlayers -> SendMessage -> BeginRunLocally execution path.
        SetField(lobby, "<GameMode>k__BackingField", GameMode.Daily);
        SetField(lobby, "<Act1>k__BackingField", "Act1");
        SetField(lobby, "_isBeginningRun", false);

        InvokeUnwrapped(StartRunLobbyCtorPostfixMethod, null, [lobby, hostService]);
        Assert.Equal(capacity, typeof(StartRunLobby).GetField("_maxPlayers", AllFlags)!.GetValue(lobby));
        return (lobby, hostService);
    }

    private static bool TryAdd(StartRunLobby lobby, ulong playerId) =>
        InvokeUnwrapped(
            TryAddPlayerMethod,
            lobby,
            [new SerializableUnlockState(), 20, 20, false, playerId]) != null;

    private static void InvokeBeginRunForAllPlayers(StartRunLobby lobby, string seed) =>
        InvokeUnwrapped(BeginRunForAllPlayersMethod, lobby, [seed, new List<ModifierModel>()]);

    private static StartRunLobbyPlayer WithMetadata(StartRunLobbyPlayer player, CharacterModel character)
    {
        player.character = character;
        player.maxStandardAscension = (int)(player.id % 11);
        player.maxBlitzAscension = (int)((player.id + 3) % 11);
        player.isRotatingDread = player.id % 2 == 1;
        player.isModded = player.id % 3 == 0;
        return player;
    }

    private static void MarkAllReady(List<StartRunLobbyPlayer> players)
    {
        for (int i = 0; i < players.Count; i++)
        {
            StartRunLobbyPlayer player = players[i];
            player.isReady = true;
            players[i] = player;
        }
    }

    private static int CheckPlayerSeeds(
        IReadOnlyList<StartRunLobbyPlayer> hostPlayers,
        IReadOnlyList<StartRunLobbyPlayer> clientPlayers,
        out int[] hostIndices,
        out int[] clientIndices)
    {
        Dictionary<ulong, Player> hostState = BuildPlayersWithSeeds(hostPlayers);
        Dictionary<ulong, Player> clientState = BuildPlayersWithSeeds(clientPlayers);
        hostIndices = new int[hostPlayers.Count];
        clientIndices = new int[hostPlayers.Count];
        int rejected = 0;

        for (int i = 0; i < hostPlayers.Count; i++)
        {
            ulong id = hostPlayers[i].id;
            hostIndices[i] = i;
            clientIndices[i] = FindIndex(clientPlayers, id);
            try
            {
                hostState[id].PlayerRng.LoadFromSerializable(clientState[id].PlayerRng.ToSerializable());
            }
            catch (NotImplementedException ex) when (ex.Message == "RngSet seed should not change during the run!")
            {
                rejected++;
            }
        }

        return rejected;
    }

    private static Dictionary<ulong, Player> BuildPlayersWithSeeds(IReadOnlyList<StartRunLobbyPlayer> roster)
    {
        RunState run = (RunState)RuntimeHelpers.GetUninitializedObject(typeof(RunState));
        List<Player> players = new(roster.Count);
        SetField(run, "_players", players);
        foreach (StartRunLobbyPlayer entry in roster)
        {
            Player player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            SetField(player, "<NetId>k__BackingField", entry.id);
            SetField(player, "_runState", run);
            players.Add(player);
        }

        foreach (Player player in players)
        {
            InvokeUnwrapped(InitializeSeedMethod, player, ["ORDERTEST"]);
        }

        return players.ToDictionary(static p => p.NetId);
    }

    private static int FindIndex(IReadOnlyList<StartRunLobbyPlayer> players, ulong id)
    {
        for (int i = 0; i < players.Count; i++)
        {
            if (players[i].id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private static LanConnectPreparedTailMessage PrepareStartRunRoster(
        List<StartRunLobbyPlayer> players,
        LanConnectProtocolSelection selection,
        Binding binding) =>
        (LanConnectPreparedTailMessage)InvokeUnwrapped(
            PrepareStartRunRosterMethod,
            null,
            [
                LanConnectSidecarMessageKind.LobbyJoinResponse,
                new ClientLobbyJoinResponseMessage { playersInLobby = players, modifiers = [] },
                selection,
                binding
            ])!;

    private static LanConnectPreparedTailMessage PreparePlayerJoined(
        StartRunLobbyPlayer player,
        LanConnectProtocolSelection selection,
        Binding binding) =>
        (LanConnectPreparedTailMessage)InvokeUnwrapped(
            PreparePlayerJoinedMethod,
            null,
            [new PlayerJoinedMessage { lobbyPlayer = player }, selection, binding])!;

    private static LanConnectPreparedTailMessage PrepareBeginRun(
        LobbyBeginRunMessage message,
        LanConnectProtocolSelection selection,
        Binding binding) =>
        (LanConnectPreparedTailMessage)InvokeUnwrapped(
            PrepareBeginRunMethod,
            null,
            [message, selection, binding])!;

    private static void RestoreStartRunResponse(object body, LanConnectRosterSnapshot snapshot, Binding binding) =>
        InvokeUnwrapped(RestoreStartRunResponseMethod, null, [body, body, snapshot, binding]);

    private static void RestorePlayerJoined(object body, LanConnectRosterSnapshot snapshot, Binding binding) =>
        InvokeUnwrapped(RestorePlayerJoinedMethod, null, [body, body, snapshot, binding]);

    private static void RestoreBeginRun(object body, LanConnectRosterSnapshot snapshot, Binding binding) =>
        InvokeUnwrapped(RestoreBeginRunMethod, null, [body, body, snapshot, binding]);

    private static LanConnectRosterSnapshot DecodeRoster(
        LanConnectSidecarMessageKind kind,
        LanConnectPreparedTailMessage prepared,
        LanConnectProtocolSelection selection) =>
        LanConnectTailMessagePatches.DecodeAndValidate(kind, prepared.Container, selection, 100UL, 100UL).Roster!;

    private static object RoundTripWire<T>(object message) where T : IPacketSerializable, new()
    {
        PacketWriter writer = new();
        ((T)message).Serialize(writer);
        PacketReader reader = new();
        reader.Reset(writer.Buffer);
        T copy = new();
        copy.Deserialize(reader);
        Assert.Equal(writer.BitPosition, reader.BitPosition);
        return copy;
    }

    private static Binding CreateRosterBinding()
    {
        Binding binding = (Binding)RuntimeHelpers.GetUninitializedObject(typeof(Binding));
        SetField(binding, "<Sync>k__BackingField", new object());
        SetField(binding, "_roster", new LanConnectRosterAuthorityState(100UL));
        return binding;
    }

    private static LanConnectProtocolSelection CreateTailSelection(int capacity)
    {
        LanConnectProtocolSelection selection = new(
            LanConnectProtocolProfile.TailV1,
            1,
            LanConnectProtocolCarrier.NativeBusV1,
            "0.6.5-alpha.1",
            capacity,
            "0.113.1",
            "aabb",
            false,
            string.Empty);
        return selection with { CapabilityDigest = LanConnectCapabilityDigest.Compute(selection) };
    }

    private static string FormatRoster(IEnumerable<StartRunLobbyPlayer> players) =>
        string.Join(",", players.Select(static p => $"{p.id}@{p.slotId}"));

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, AllFlags)!.SetValue(target, value);

    private static object? InvokeUnwrapped(MethodInfo method, object? instance, object?[]? args)
    {
        try
        {
            return method.Invoke(instance, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static void EnsureGameModelsInitialized()
    {
        lock (ModelInitLock)
        {
            if (_modelsInitialized)
            {
                return;
            }

            // MegaCrit.Sts2.Core.Logging.Log writes via Godot GD.Print, which is unavailable in xUnit.
            Harmony logSuppressor = new("sts2_lan_connect.tests.newrun-log-suppressor");
            MethodInfo suppress = typeof(LanConnectNewRunBeginOrderTests)
                .GetMethod(nameof(SuppressGodotLog), AllFlags)!;
            foreach (MethodInfo method in typeof(Log).GetMethods(BindingFlags.Public | BindingFlags.Static)
                         .Where(static m => m.ReturnType == typeof(void)
                                            && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(string)))
            {
                logSuppressor.Patch(method, prefix: new HarmonyMethod(suppress));
            }

            MegaCrit.Sts2.Core.Modding.AssemblyInfo.Init();
            ModelDb.Init([typeof(Ironclad), typeof(Silent), typeof(Defect), typeof(Necrobinder), typeof(Regent)]);
            ModelIdSerializationCache.Init();
            ModelDb.InitIds();
            _modelsInitialized = true;
        }
    }

    private static bool SuppressGodotLog() => false;

    private sealed class BeginRunHarnessScope : IDisposable
    {
        private readonly Harmony _harmony =
            new("sts2_lan_connect.tests.newrun-begin-order." + Guid.NewGuid().ToString("N"));

        public BeginRunHarnessScope()
        {
            // Mount the REAL production BeginRunForAllPlayers prefix, and skip only BeginRunLocally's
            // Godot/ActModel UI handoff so the test exercises StartRunLobby.BeginRunForAllPlayers end-to-end
            // and inspects both the sent message and host lobby.Players directly.
            _harmony.Patch(
                BeginRunForAllPlayersMethod,
                prefix: new HarmonyMethod(BeginRunForAllPlayersPrefixMethod) { priority = Priority.First });
            _harmony.Patch(
                BeginRunLocallyMethod,
                prefix: new HarmonyMethod(typeof(BeginRunHarnessScope), nameof(SkipBeginRunLocally)));
        }

        private static bool SkipBeginRunLocally() => false;

        public void Dispose()
        {
            _harmony.UnpatchAll(_harmony.Id);
        }
    }

    public class CapturingHostService : DispatchProxy
    {
        public object? LastSentMessage { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name switch
            {
                "get_NetId" => 100UL,
                "get_Type" => NetGameType.Host,
                "get_NetHost" => null,
                "SendMessage" => CaptureSend(args),
                "SetBufferMessages" => null,
                _ => throw new NotImplementedException(targetMethod?.Name)
            };
        }

        private object? CaptureSend(object?[]? args)
        {
            LastSentMessage = args?[0];
            return null;
        }
    }
}

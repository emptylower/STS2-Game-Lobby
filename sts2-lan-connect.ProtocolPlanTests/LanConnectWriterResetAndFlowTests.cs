using System.Buffers.Binary;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Multiplayer.Transport.ENet;
using Sts2LanConnect.Scripts;
using Binding = Sts2LanConnect.Scripts.LanConnectTailMessageRuntime.Binding;

namespace Sts2LanConnect.ProtocolPlanTests;

public sealed class LanConnectWriterResetAndFlowTests
{
    private const BindingFlags AllFlags =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    [Fact]
    public void Scenario_48A_writer_reset_emits_exact_searchable_log_lines_matching_release_notes()
    {
        List<string> capturedLogs = [];
        using (LanConnectTestModelDb.CaptureLogs(capturedLogs.Add))
        {
            LanConnectTailMessageRuntime runtime = new();
            Binding binding = CreateBinding();
            PacketWriter writer = new();
            FieldInfo pendingField = typeof(LanConnectTailMessageRuntime).GetField("_pendingOutgoing", AllFlags)!;
            Dictionary<PacketWriter, LanConnectNativePendingOutgoing> pending = new();
            pendingField.SetValue(null, pending);
            try
            {
                foreach (int peerCount in new[] { 0, 2 })
                {
                    LanConnectNativePendingOutgoing item = new(
                        runtime,
                        binding,
                        LanConnectSidecarMessageKind.LobbyBeginRun,
                        100UL,
                        new LobbyBeginRunMessage(),
                        [],
                        [],
                        0,
                        [],
                        3);
                    for (ulong i = 0; i < (ulong)peerCount; i++)
                    {
                        item.ProcessedPeerIds.Add(101UL + i);
                    }

                    pending[writer] = item;
                    runtime.ClearPendingOutgoing(writer);
                    Assert.Empty(pending);
                }
            }
            finally
            {
                pendingField.SetValue(null, null);
            }
        }

        Assert.Contains(capturedLogs, static line =>
            line.Contains("cleared by writer reset before any transport (processedPeers=0).", StringComparison.Ordinal));
        Assert.Contains(capturedLogs, static line =>
            line.Contains("cleared by writer reset after transport (processedPeers=2).", StringComparison.Ordinal));

        string releaseNotesPath = Path.Combine(FindRepoRoot(), "docs", "RELEASE_NOTES_V0.6.5_ALPHA1_ZH.md");
        string notes = File.ReadAllText(releaseNotesPath);
        Assert.Contains("cleared by writer reset before any transport", notes, StringComparison.Ordinal);
        Assert.Contains("cleared by writer reset after transport", notes, StringComparison.Ordinal);
        Assert.DoesNotContain("cleared_before_any_transport", notes, StringComparison.Ordinal);
        Assert.DoesNotContain("cleared_after_transport", notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Scenario_48B_runtime_binding_with_lifecycle_keeps_same_ticket_seq_resets_new_ticket_and_guards_stale_disconnect()
    {
        Binding binding = CreateBinding();
        LanConnectNativePeerFlowLifecycle lifecycle = new();
        byte[] firstNonce = Enumerable.Repeat((byte)0x01, 16).ToArray();
        byte[] secondNonce = Enumerable.Repeat((byte)0x02, 16).ToArray();

        // Bind ticket 1 + connect + advance sequence.
        binding.BindBidirectionalNativeFlow(100UL, 101UL, firstNonce, 200);
        _ = lifecycle.ObserveControlBinding(101UL, firstNonce, 200);
        Assert.True(lifecycle.ObservePeerConnected(101UL, out _));
        binding.RequireOutgoingNativeFlow(100UL, 101UL).AdvanceOutgoing();

        // Re-deliver same ticket 1 -> sequence stays at 2.
        binding.BindBidirectionalNativeFlow(100UL, 101UL, firstNonce, 200);
        _ = lifecycle.ObserveControlBinding(101UL, firstNonce, 200);
        Assert.Equal(2u, binding.RequireOutgoingNativeFlow(100UL, 101UL).NextOutgoingSequence);

        // Replacement ticket 2 arrives before stale ENet disconnect -> sequence resets to 1.
        binding.BindBidirectionalNativeFlow(100UL, 101UL, secondNonce, 200);
        LanConnectNativeFlowBindingDecision replacementDecision = lifecycle.ObserveControlBinding(101UL, secondNonce, 200);
        Assert.True(replacementDecision.IsReplacementFlow);
        Assert.False(replacementDecision.ShouldActivateNow);
        LanConnectTailMessageRuntime.NativeFlow flow2 = binding.RequireOutgoingNativeFlow(100UL, 101UL);
        Assert.Equal(1u, flow2.NextOutgoingSequence);
        Assert.True(flow2.FlowNonce.SequenceEqual(secondNonce));

        // Stale disconnect from connection 1 -> lifecycle says do NOT clear, so flow2 survives.
        LanConnectNativePeerDisconnectDecision staleDisconnect = lifecycle.ObservePeerDisconnected(101UL);
        Assert.False(staleDisconnect.ShouldClearNativePeer);
        if (staleDisconnect.ShouldClearNativePeer)
        {
            binding.ClearNativePeer(101UL);
        }
        Assert.True(binding.HasNativePeer(101UL));
        Assert.True(binding.RequireOutgoingNativeFlow(100UL, 101UL).FlowNonce.SequenceEqual(secondNonce));

        // Replacement connection 2 arrives, then genuinely disconnects -> flow2 IS cleared.
        Assert.True(lifecycle.ObservePeerConnected(101UL, out _));
        LanConnectNativePeerDisconnectDecision trueDisconnect = lifecycle.ObservePeerDisconnected(101UL);
        Assert.True(trueDisconnect.ShouldClearNativePeer);
        if (trueDisconnect.ShouldClearNativePeer)
        {
            binding.ClearNativePeer(101UL);
        }
        Assert.False(binding.HasNativePeer(101UL));
    }

    [Fact]
    public void Scenario_48B_hosted_control_envelope_isolates_interim_broadcast_preserves_kick_binding_and_starts_replacement_at_seq_1()
    {
        LanConnectTestModelDb.EnsureLogSuppressed();
        LanConnectTailMessageRuntime runtime = LanConnectTailMessageRuntime.Shared;
        LanConnectProtocolOffer offer = new(1, 1, "0.6.5-alpha.1", false, false);
        LanConnectProtocolSelection selection = new(
            LanConnectProtocolProfile.TailV1,
            1,
            LanConnectProtocolCarrier.NativeBusV1,
            offer.ClientVersion,
            8,
            "0.113.1",
            "aabb",
            false,
            string.Empty);
        selection = selection with { CapabilityDigest = LanConnectCapabilityDigest.Compute(selection) };

        byte[] nonceA = Enumerable.Repeat((byte)0x0A, 16).ToArray();
        byte[] nonceB = Enumerable.Repeat((byte)0x0B, 16).ToArray();
        byte[] nonceC = Enumerable.Repeat((byte)0x0C, 16).ToArray();

        NetHostGameService host = (NetHostGameService)RuntimeHelpers.GetUninitializedObject(typeof(NetHostGameService));
        FakeHostWire wire = (FakeHostWire)RuntimeHelpers.GetUninitializedObject(typeof(FakeHostWire));
        wire.Online = [];
        SetField(host, "_netHost", wire);
        NetMessageBus hostBus = (NetMessageBus)RuntimeHelpers.GetUninitializedObject(typeof(NetMessageBus));
        SetField(hostBus, "_writer", new PacketWriter());
        SetField(host, "_messageBus", hostBus);
        Binding hostBinding = new(runtime, host, offer, selection, isHost: true, protocolFlowNonce: null, peerNativeBusTypeId: 200);
        ((IDictionary)typeof(LanConnectTailMessageRuntime).GetField("_bindings", AllFlags)!.GetValue(runtime)!).Add(hostBus, hostBinding);
        ((IDictionary)typeof(LanConnectTailMessageRuntime).GetField("_writerBindings", AllFlags)!.GetValue(runtime)!).Add(hostBinding.Writer, hostBinding);

        try
        {
            Type sessionType = typeof(LanConnectLobbyRuntime).GetNestedType("HostedRoomSession", AllFlags)!;
            object session = RuntimeHelpers.GetUninitializedObject(sessionType);
            LanConnectLobbyRuntime lobby = (LanConnectLobbyRuntime)RuntimeHelpers.GetUninitializedObject(typeof(LanConnectLobbyRuntime));
            GC.SuppressFinalize(lobby);
            LanConnectNativePeerFlowLifecycle lifecycle = new();
            LanConnectLobbyKickTargetDirectory kicks = new();
            SetField(session, "<NetService>k__BackingField", host);
            SetField(session, "<ProtocolSelection>k__BackingField", selection);
            SetField(session, "<Registration>k__BackingField", new LobbyCreateRoomResponse { RoomId = "" });
            SetField(session, "_connectedPeerIds", wire.Online);
            SetField(session, "_nativePeerFlowLifecycle", lifecycle);
            SetField(session, "_kickTargets", kicks);

            MethodInfo onEnvelope = typeof(LanConnectLobbyRuntime).GetMethod("OnHostedControlEnvelope", AllFlags)!;
            MethodInfo onConnected = sessionType.GetMethod("OnClientCountChanged", AllFlags)!;
            MethodInfo onDisconnected = sessionType.GetMethod("OnClientDisconnected", AllFlags)!;
            MethodInfo sweepExpired = sessionType.GetMethod("SweepExpiredPendingNativeFlows", AllFlags)!;

            void DeliverControl(string bindingId, byte[] nonce) => onEnvelope.Invoke(lobby, [
                session,
                new LobbyControlEnvelope
                {
                    Type = "player_control_binding",
                    PlayerNetId = "101",
                    BindingId = bindingId,
                    ProtocolFlowNonce = LanConnectSidecarFrameCodec.FormatFlowNonce(nonce),
                    PeerNativeBusTypeId = 200
                }
            ]);

            // 1. Peer A binds, connects, receives InitialGameInfo(A, seq=1), and re-delivers same ticket A.
            DeliverControl("A", nonceA);
            onConnected.Invoke(session, [101UL]);
            Binding receiverA = CreateClientReceiver(runtime, offer, selection, nonceA);
            LanConnectSidecarFrame helloA = SendHostFrame(runtime, hostBinding, wire, LanConnectSidecarMessageKind.InitialGameInfo);
            Assert.True(helloA.FlowNonce.Span.SequenceEqual(nonceA));
            Assert.Equal(1u, helloA.MessageSequence);
            receiverA.ConsumeIncomingNativeFlow(100UL, helloA.FlowNonce.Span, helloA.MessageSequence);

            DeliverControl("A", nonceA);
            Assert.Equal(2u, hostBinding.RequireOutgoingNativeFlow(100UL, 101UL).NextOutgoingSequence);

            // 2. Replacement B arrives while A is still connected -> queued without touching active A.
            hostBinding.BeginStartLobby();
            hostBinding.RequireRoster().CommitHostSnapshot([
                new(100UL, 0, 8, [1]), new(101UL, 1, 8, [2]), new(102UL, 2, 8, [3])
            ]);
            DeliverControl("B", nonceB);
            Assert.True(hostBinding.RequireOutgoingNativeFlow(100UL, 101UL).FlowNonce.SequenceEqual(nonceA));
            Assert.Equal(2u, hostBinding.RequireOutgoingNativeFlow(100UL, 101UL).NextOutgoingSequence);

            // 3. Interim PlayerJoined broadcast while A is still online uses A seq=2 (accepted by A, B untouched!).
            LanConnectSidecarFrame interim = SendHostFrame(runtime, hostBinding, wire, LanConnectSidecarMessageKind.PlayerJoined);
            Assert.True(interim.FlowNonce.Span.SequenceEqual(nonceA));
            Assert.Equal(2u, interim.MessageSequence);
            receiverA.ConsumeIncomingNativeFlow(100UL, interim.FlowNonce.Span, interim.MessageSequence);

            // 4. Stale A disconnects -> A cleared, B promoted fresh at seq=1, kick binding B preserved.
            onDisconnected.Invoke(session, [101UL, default(NetErrorInfo)]);
            Assert.True(hostBinding.HasNativePeer(101UL));
            Assert.True(hostBinding.RequireOutgoingNativeFlow(100UL, 101UL).FlowNonce.SequenceEqual(nonceB));
            Assert.Equal(1u, hostBinding.RequireOutgoingNativeFlow(100UL, 101UL).NextOutgoingSequence);
            Assert.Equal("B", kicks.Capture("101", "p").BindingId);

            // 5. B connects -> kick binding B still intact, InitialGameInfo sent with B seq=1 (accepted by B!).
            onConnected.Invoke(session, [101UL]);
            Assert.Equal("B", kicks.Capture("101", "p").BindingId);
            Binding receiverB = CreateClientReceiver(runtime, offer, selection, nonceB);
            LanConnectSidecarFrame helloB = SendHostFrame(runtime, hostBinding, wire, LanConnectSidecarMessageKind.InitialGameInfo);
            Assert.True(helloB.FlowNonce.Span.SequenceEqual(nonceB));
            Assert.Equal(1u, helloB.MessageSequence);
            receiverB.ConsumeIncomingNativeFlow(100UL, helloB.FlowNonce.Span, helloB.MessageSequence);

            // 6. Replacement C arrives while B is online -> B disconnects -> C never connects -> TTL sweep cleans C completely.
            DeliverControl("C", nonceC);
            onDisconnected.Invoke(session, [101UL, default(NetErrorInfo)]);
            Assert.True(hostBinding.HasNativePeer(101UL));
            sweepExpired.Invoke(session, [DateTimeOffset.UtcNow.AddSeconds(60)]);
            Assert.False(hostBinding.HasNativePeer(101UL));
            Assert.Equal(0, kicks.Count);
        }
        finally
        {
            runtime.Unbind(host);
        }
    }

    private static Binding CreateClientReceiver(
        LanConnectTailMessageRuntime runtime,
        LanConnectProtocolOffer offer,
        LanConnectProtocolSelection selection,
        byte[] nonce)
    {
        NetClientGameService client = (NetClientGameService)RuntimeHelpers.GetUninitializedObject(typeof(NetClientGameService));
        FakeClientWire wire = (FakeClientWire)RuntimeHelpers.GetUninitializedObject(typeof(FakeClientWire));
        SetField(client, "<NetClient>k__BackingField", wire);
        SetField(client, "<IsConnected>k__BackingField", true);
        NetMessageBus bus = (NetMessageBus)RuntimeHelpers.GetUninitializedObject(typeof(NetMessageBus));
        SetField(bus, "_writer", new PacketWriter());
        SetField(client, "_messageBus", bus);
        Binding receiver = new(runtime, client, offer, selection, isHost: false, protocolFlowNonce: nonce, peerNativeBusTypeId: 200);
        receiver.EnsureClientNativeFlowBound();
        return receiver;
    }

    private static LanConnectSidecarFrame SendHostFrame(
        LanConnectTailMessageRuntime runtime,
        Binding binding,
        FakeHostWire wire,
        LanConnectSidecarMessageKind kind)
    {
        object message = kind == LanConnectSidecarMessageKind.PlayerJoined
            ? new PlayerJoinedMessage { lobbyPlayer = new() { id = 102UL, slotId = 2 } }
            : new InitialGameInfoMessage();
        LanConnectPreparedTailMessage prepared = runtime.PrepareOutgoing(binding.MessageBus, kind, 100UL, message, binding.Selection);
        byte[] buffer = new byte[9];
        buffer[0] = (byte)kind;
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(1), 100UL);
        byte[] fingerprint = (byte[])typeof(LanConnectTailMessageRuntime)
            .GetMethod("ComputeHeaderFingerprint", AllFlags)!.Invoke(null, [buffer, buffer.Length])!;
        LanConnectNativePendingOutgoing pending = new(
            runtime, binding, kind, 100UL, prepared.Message, prepared.Container, buffer, buffer.Length, fingerprint, prepared.RosterRevision);
        FieldInfo pendingField = typeof(LanConnectTailMessageRuntime).GetField("_pendingOutgoing", AllFlags)!;
        object? saved = pendingField.GetValue(null);
        pendingField.SetValue(null, new Dictionary<PacketWriter, LanConnectNativePendingOutgoing> { [binding.Writer] = pending });
        wire.Sent = null;
        try
        {
            LanConnectNativeSendContext context = runtime.BeginNativeTransport(wire, isHostTransport: true, 101UL, buffer, buffer.Length)
                ?? throw new InvalidOperationException("Missing transport context.");
            runtime.CompleteNativeTransport(context, vanillaPeerReachable: wire.Online.Contains(101UL));
        }
        finally
        {
            runtime.ClearPendingOutgoing(binding.Writer);
            pendingField.SetValue(null, saved);
        }

        byte[] packet = wire.Sent ?? throw new InvalidOperationException("Missing extension frame.");
        int consumed = LanConnectNativeBusMessage.TryDecodeOuterFrame(packet.AsSpan(9), out byte[]? payload, out uint typeId, out string? reason);
        Assert.NotNull(payload);
        Assert.Equal(packet.Length - 9, consumed);
        Assert.Equal(200u, typeId);
        return LanConnectSidecarFrameCodec.Decode(payload!);
    }

    private sealed class FakeHostWire(INetHostHandler handler) : ENetHost(handler)
    {
        public HashSet<ulong> Online = null!;
        public byte[]? Sent;
        public override IEnumerable<ulong> ConnectedPeerIds => Online;
        public override bool IsConnected => true;
        public override ulong NetId => 100UL;
        public override void SendMessageToClient(ulong peerId, byte[] bytes, int length, NetTransferMode mode, int channel = 0)
        {
            Assert.Equal(101UL, peerId);
            Assert.Contains(peerId, Online);
            Sent = bytes.AsSpan(0, length).ToArray();
        }
        public override void DisconnectClient(ulong peerId, NetError reason, bool now = false, string? debugReason = null) { }
    }

    private sealed class FakeClientWire(INetClientHandler handler) : ENetClient(handler)
    {
        public override bool IsConnected => true;
        public override ulong NetId => 101UL;
        public override ulong HostNetId => 100UL;
    }

    private static Binding CreateBinding()
    {
        Binding binding = (Binding)RuntimeHelpers.GetUninitializedObject(typeof(Binding));
        SetField(binding, "<Sync>k__BackingField", new object());
        SetField(binding, "_roster", new LanConnectRosterAuthorityState(100UL));
        SetField(binding, "<Service>k__BackingField", DispatchProxy.Create<INetGameService, HostIdentityProxy>());
        foreach (string name in new[] { "_nativeFlows", "_pendingOutgoingNatives", "_barrierHolds" })
        {
            FieldInfo field = typeof(Binding).GetField(name, AllFlags)!;
            field.SetValue(binding, Activator.CreateInstance(field.FieldType));
        }
        return binding;
    }

    private static void SetField(object target, string name, object value) =>
        target.GetType().GetField(name, AllFlags)!.SetValue(target, value);

    private static string FindRepoRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current != null)
        {
            if (Directory.Exists(Path.Combine(current.FullName, ".git")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root (.git).");
    }

    public class HostIdentityProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_NetId" => 100UL,
            "get_Type" => NetGameType.Host,
            _ => throw new NotImplementedException(targetMethod?.Name)
        };
    }
}

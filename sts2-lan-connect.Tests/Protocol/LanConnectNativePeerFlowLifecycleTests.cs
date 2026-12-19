using Sts2LanConnect.Scripts;

namespace Sts2LanConnect.Tests.Protocol;

public sealed class LanConnectNativePeerFlowLifecycleTests
{
    private static readonly byte[] FlowNonce1 = Enumerable.Repeat((byte)0x11, 16).ToArray();
    private static readonly byte[] FlowNonce2 = Enumerable.Repeat((byte)0x22, 16).ToArray();

    [Fact]
    public void Normal_bind_connect_disconnect_activates_and_clears_peer()
    {
        LanConnectNativePeerFlowLifecycle lifecycle = new();

        LanConnectNativeFlowBindingDecision bind = lifecycle.ObserveControlBinding(101UL, FlowNonce1, 200);
        Assert.False(bind.IsReplacementFlow);
        Assert.False(bind.ShouldActivateNow);
        Assert.Equal(1, bind.PreparedGeneration);

        Assert.True(lifecycle.ObservePeerConnected(101UL, out long? attachedGen));
        Assert.Equal(1, attachedGen);

        LanConnectNativePeerDisconnectDecision disconnect = lifecycle.ObservePeerDisconnected(101UL);
        Assert.True(disconnect.ShouldClearNativePeer);
        Assert.Equal(1, disconnect.DisconnectedGeneration);
        Assert.Null(disconnect.PreservedPreparedGeneration);
    }

    [Fact]
    public void Connect_before_control_binding_activates_when_binding_arrives_and_clears_on_disconnect()
    {
        LanConnectNativePeerFlowLifecycle lifecycle = new();

        Assert.False(lifecycle.ObservePeerConnected(101UL, out long? attachedBeforeBind));
        Assert.Equal(0, attachedBeforeBind);

        LanConnectNativeFlowBindingDecision bind = lifecycle.ObserveControlBinding(101UL, FlowNonce1, 200);
        Assert.True(bind.ShouldActivateNow);
        Assert.Equal(1, bind.PreparedGeneration);
        Assert.Equal(1, bind.ConnectedGeneration);

        LanConnectNativePeerDisconnectDecision disconnect = lifecycle.ObservePeerDisconnected(101UL);
        Assert.True(disconnect.ShouldClearNativePeer);
        Assert.Equal(1, disconnect.DisconnectedGeneration);
    }

    [Fact]
    public void Same_ticket_rebind_preserves_generation_and_still_clears_on_disconnect()
    {
        LanConnectNativePeerFlowLifecycle lifecycle = new();

        _ = lifecycle.ObserveControlBinding(101UL, FlowNonce1, 200);
        Assert.True(lifecycle.ObservePeerConnected(101UL, out _));

        LanConnectNativeFlowBindingDecision duplicateBind = lifecycle.ObserveControlBinding(101UL, FlowNonce1, 200);
        Assert.False(duplicateBind.IsReplacementFlow);
        Assert.Equal(1, duplicateBind.PreparedGeneration);
        Assert.Equal(1, duplicateBind.ConnectedGeneration);
        Assert.True(duplicateBind.ShouldActivateNow);

        LanConnectNativePeerDisconnectDecision disconnect = lifecycle.ObservePeerDisconnected(101UL);
        Assert.True(disconnect.ShouldClearNativePeer);
        Assert.Equal(1, disconnect.DisconnectedGeneration);
    }

    [Fact]
    public void Scenario_48B_stale_disconnect_after_replacement_ticket_preserves_new_flow_while_true_disconnect_clears_it()
    {
        LanConnectNativePeerFlowLifecycle lifecycle = new();

        // Connection 1 binds FlowNonce1 and connects.
        _ = lifecycle.ObserveControlBinding(101UL, FlowNonce1, 200);
        Assert.True(lifecycle.ObservePeerConnected(101UL, out long? gen1));
        Assert.Equal(1, gen1);

        // Fast reconnect: new ticket FlowNonce2 arrives over WebSocket before old ENet peer disconnects.
        LanConnectNativeFlowBindingDecision replacementBind = lifecycle.ObserveControlBinding(101UL, FlowNonce2, 200);
        Assert.True(replacementBind.IsReplacementFlow);
        Assert.Equal(2, replacementBind.PreparedGeneration);
        Assert.Equal(1, replacementBind.ConnectedGeneration);
        Assert.False(replacementBind.ShouldActivateNow);

        // Stale disconnect from Connection 1 must NOT wipe FlowNonce2.
        LanConnectNativePeerDisconnectDecision staleDisconnect = lifecycle.ObservePeerDisconnected(101UL);
        Assert.False(staleDisconnect.ShouldClearNativePeer);
        Assert.Equal(1, staleDisconnect.DisconnectedGeneration);
        Assert.Equal(2, staleDisconnect.PreservedPreparedGeneration);

        // Replacement Connection 2 arrives over ENet and activates FlowNonce2.
        Assert.True(lifecycle.ObservePeerConnected(101UL, out long? gen2));
        Assert.Equal(2, gen2);

        // Genuine disconnect from Connection 2 clears FlowNonce2 cleanly.
        LanConnectNativePeerDisconnectDecision trueDisconnect = lifecycle.ObservePeerDisconnected(101UL);
        Assert.True(trueDisconnect.ShouldClearNativePeer);
        Assert.Equal(2, trueDisconnect.DisconnectedGeneration);
        Assert.Null(trueDisconnect.PreservedPreparedGeneration);
    }

    [Fact]
    public void Duplicate_disconnect_while_replacement_ticket_is_pending_offline_preserves_pending_flow()
    {
        LanConnectNativePeerFlowLifecycle lifecycle = new();

        _ = lifecycle.ObserveControlBinding(101UL, FlowNonce2, 200);
        LanConnectNativePeerDisconnectDecision spuriousDisconnect = lifecycle.ObservePeerDisconnected(101UL);
        Assert.False(spuriousDisconnect.ShouldClearNativePeer);
        Assert.Null(spuriousDisconnect.DisconnectedGeneration);
        Assert.Equal(1, spuriousDisconnect.PreservedPreparedGeneration);

        Assert.True(lifecycle.ObservePeerConnected(101UL, out long? attachedGen));
        Assert.Equal(1, attachedGen);

        LanConnectNativePeerDisconnectDecision trueDisconnect = lifecycle.ObservePeerDisconnected(101UL);
        Assert.True(trueDisconnect.ShouldClearNativePeer);
    }

    [Fact]
    public void Scenario_48B_abandoned_pending_replacement_expires_via_TTL_sweep_and_kick_directory_preserves_then_clears()
    {
        LanConnectNativePeerFlowLifecycle lifecycle = new();
        LanConnectLobbyKickTargetDirectory kicks = new();
        DateTimeOffset t0 = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

        // Connection A binds and connects.
        Assert.True(kicks.RememberBinding("101", "A"));
        _ = lifecycle.ObserveControlBinding(101UL, FlowNonce1, 200, t0);
        Assert.True(kicks.ObserveConnected("101"));
        Assert.True(lifecycle.ObservePeerConnected(101UL, out _));

        // Replacement B arrives while A is online.
        Assert.True(kicks.RememberBinding("101", "B"));
        LanConnectNativeFlowBindingDecision replacement = lifecycle.ObserveControlBinding(101UL, FlowNonce2, 200, t0.AddSeconds(1));
        Assert.True(replacement.IsReplacementFlow);
        Assert.Equal(1, replacement.ConnectedGeneration);
        Assert.False(replacement.ShouldActivateNow);

        // A disconnects: B's pending flow and kick binding are preserved.
        LanConnectNativePeerDisconnectDecision staleDisconnect = lifecycle.ObservePeerDisconnected(101UL);
        Assert.False(staleDisconnect.ShouldClearNativePeer);
        Assert.True(staleDisconnect.PreservedFlowNonce!.AsSpan().SequenceEqual(FlowNonce2));
        Assert.Equal(200, staleDisconnect.PreservedBusTypeId);
        kicks.ObserveDisconnected("101", preservePendingBinding: true);
        Assert.Equal("B", kicks.Capture("101", "player").BindingId);
        Assert.False(kicks.IsCurrent(kicks.Capture("101", "player")));

        // Before TTL expires, nothing is swept.
        Assert.Empty(lifecycle.SweepExpiredPending(t0.AddSeconds(20)));

        // After 30s TTL, abandoned pending replacement B is swept cleanly.
        IReadOnlyList<ulong> expired = lifecycle.SweepExpiredPending(t0.AddSeconds(32));
        Assert.Equal([101UL], expired);
        kicks.ObserveDisconnected("101", preservePendingBinding: false);
        Assert.Equal(0, kicks.Count);
    }
}

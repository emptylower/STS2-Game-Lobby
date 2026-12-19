using System;
using System.Collections.Generic;

namespace Sts2LanConnect.Scripts;

internal readonly record struct LanConnectNativeFlowBindingDecision(
    bool IsReplacementFlow,
    long PreparedGeneration,
    long? ConnectedGeneration,
    bool ShouldActivateNow);

internal readonly record struct LanConnectNativePeerDisconnectDecision(
    bool ShouldClearNativePeer,
    long? DisconnectedGeneration,
    long? PreservedPreparedGeneration,
    byte[]? PreservedFlowNonce = null,
    int? PreservedBusTypeId = null);

/// <summary>
/// Tracks host-side control-channel flow binding generations vs ENet peer connectivity per peerNetId
/// so a replacement control binding arriving while the prior ENet connection is still online is
/// queued without overwriting the active stream, a late/stale ENet disconnect promotes the replacement
/// stream fresh at sequence 1 instead of wiping it, genuine disconnects clear all state, and
/// abandoned offline replacement flows expire after a bounded TTL.
/// </summary>
internal sealed class LanConnectNativePeerFlowLifecycle
{
    internal static readonly TimeSpan DefaultPendingReplacementTimeout = TimeSpan.FromSeconds(30);

    private readonly object _sync = new();
    private readonly Dictionary<ulong, PeerFlowState> _peers = [];
    private long _nextGeneration;

    internal LanConnectNativeFlowBindingDecision ObserveControlBinding(
        ulong peerNetId,
        ReadOnlySpan<byte> flowNonce,
        int peerNativeBusTypeId,
        DateTimeOffset? now = null)
    {
        DateTimeOffset timestamp = now ?? DateTimeOffset.UtcNow;
        lock (_sync)
        {
            if (!_peers.TryGetValue(peerNetId, out PeerFlowState? state))
            {
                state = new PeerFlowState();
                _peers[peerNetId] = state;
            }

            bool samePreparedTicket = state.PreparedGeneration.HasValue
                && state.PreparedFlowNonce != null
                && state.PreparedFlowNonce.AsSpan().SequenceEqual(flowNonce)
                && state.PreparedBusTypeId == peerNativeBusTypeId;

            bool isReplacement = false;
            if (!samePreparedTicket)
            {
                isReplacement = state.PreparedGeneration.HasValue || state.IsConnected;
                state.PreparedGeneration = ++_nextGeneration;
                state.PreparedFlowNonce = flowNonce.ToArray();
                state.PreparedBusTypeId = peerNativeBusTypeId;
                state.PreparedAtUtc = timestamp;
            }

            long preparedGen = state.PreparedGeneration!.Value;

            if (state.IsConnected && (state.ConnectedGeneration == 0 || state.ConnectedGeneration == preparedGen))
            {
                state.ConnectedGeneration = preparedGen;
                return new LanConnectNativeFlowBindingDecision(
                    isReplacement,
                    preparedGen,
                    state.ConnectedGeneration,
                    ShouldActivateNow: true);
            }

            return new LanConnectNativeFlowBindingDecision(
                isReplacement,
                preparedGen,
                state.ConnectedGeneration,
                ShouldActivateNow: false);
        }
    }

    internal bool ObservePeerConnected(ulong peerNetId, out long? attachedGeneration)
    {
        lock (_sync)
        {
            if (!_peers.TryGetValue(peerNetId, out PeerFlowState? state))
            {
                state = new PeerFlowState();
                _peers[peerNetId] = state;
            }

            state.IsConnected = true;
            if (state.PreparedGeneration is { } preparedGen)
            {
                state.ConnectedGeneration = preparedGen;
                attachedGeneration = preparedGen;
                return true;
            }

            state.ConnectedGeneration = 0;
            attachedGeneration = 0;
            return false;
        }
    }

    internal LanConnectNativePeerDisconnectDecision ObservePeerDisconnected(ulong peerNetId)
    {
        lock (_sync)
        {
            if (!_peers.TryGetValue(peerNetId, out PeerFlowState? state))
            {
                return new LanConnectNativePeerDisconnectDecision(
                    ShouldClearNativePeer: true,
                    DisconnectedGeneration: null,
                    PreservedPreparedGeneration: null);
            }

            bool wasConnected = state.IsConnected;
            long? disconnectedGen = state.ConnectedGeneration;
            state.IsConnected = false;
            state.ConnectedGeneration = null;

            if (state.PreparedGeneration is { } preparedGen
                && (!wasConnected || (disconnectedGen is > 0 && preparedGen != disconnectedGen.Value)))
            {
                return new LanConnectNativePeerDisconnectDecision(
                    ShouldClearNativePeer: false,
                    DisconnectedGeneration: disconnectedGen,
                    PreservedPreparedGeneration: preparedGen,
                    PreservedFlowNonce: state.PreparedFlowNonce?.ToArray(),
                    PreservedBusTypeId: state.PreparedBusTypeId);
            }

            _peers.Remove(peerNetId);
            return new LanConnectNativePeerDisconnectDecision(
                ShouldClearNativePeer: true,
                DisconnectedGeneration: disconnectedGen,
                PreservedPreparedGeneration: null);
        }
    }

    internal IReadOnlyList<ulong> SweepExpiredPending(DateTimeOffset now, TimeSpan? timeout = null)
    {
        TimeSpan effectiveTimeout = timeout ?? DefaultPendingReplacementTimeout;
        lock (_sync)
        {
            if (_peers.Count == 0)
            {
                return Array.Empty<ulong>();
            }

            List<ulong>? expired = null;
            foreach ((ulong peerNetId, PeerFlowState state) in _peers)
            {
                if (!state.IsConnected
                    && state.PreparedGeneration.HasValue
                    && now - state.PreparedAtUtc >= effectiveTimeout)
                {
                    (expired ??= []).Add(peerNetId);
                }
            }

            if (expired == null)
            {
                return Array.Empty<ulong>();
            }

            foreach (ulong peerNetId in expired)
            {
                _peers.Remove(peerNetId);
            }

            return expired;
        }
    }

    private sealed class PeerFlowState
    {
        public bool IsConnected { get; set; }
        public long? ConnectedGeneration { get; set; }
        public long? PreparedGeneration { get; set; }
        public byte[]? PreparedFlowNonce { get; set; }
        public int PreparedBusTypeId { get; set; }
        public DateTimeOffset PreparedAtUtc { get; set; }
    }
}

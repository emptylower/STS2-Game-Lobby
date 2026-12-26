using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace Sts2LanConnect.Scripts;

internal sealed class LanConnectLobbyRelayHostTunnel : IAsyncDisposable
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("STS2R1");
    private const byte MessageTypeHostRegister = 1;
    private const byte MessageTypeHostData = 2;
    private const byte MessageTypeClientData = 3;
    private static readonly TimeSpan RegisterInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ClientIdleTimeout = TimeSpan.FromSeconds(90);

    private readonly RelayTrafficLog? _traffic =
        System.Environment.GetEnvironmentVariable("STS2_LOBBY_TRAFFIC_LOG") == "1" ? new() : null;
    private readonly UdpClient _relaySocket;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<uint, RelayPeerProxy> _peers = new();
    private readonly IPEndPoint _gameHostEndpoint = new(IPAddress.Loopback, LanConnectConstants.DefaultPort);
    private readonly string _roomId;
    private readonly string _hostToken;
    private readonly string _relayHost;
    private readonly int _relayPort;
    private readonly Task _receiveTask;
    private readonly Task _registerTask;

    public LanConnectLobbyRelayHostTunnel(string roomId, LobbyRelayEndpoint relayEndpoint, string hostToken)
    {
        _roomId = roomId;
        _hostToken = hostToken;
        _relayHost = relayEndpoint.Host;
        _relayPort = relayEndpoint.Port;
        _relaySocket = new UdpClient(AddressFamily.InterNetwork);
        _relaySocket.Connect(_relayHost, _relayPort);
        GD.Print($"sts2_lan_connect relay host tunnel: starting roomId={_roomId} relay={_relayHost}:{_relayPort}");
        _receiveTask = Task.Run(ReceiveLoopAsync);
        _registerTask = Task.Run(RegisterLoopAsync);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();

        try
        {
            await Task.WhenAll(_receiveTask, _registerTask);
        }
        catch
        {
        }

        foreach ((_, RelayPeerProxy peer) in _peers)
        {
            await peer.DisposeAsync();
        }

        _peers.Clear();
        _traffic?.Report(final: true);
        _relaySocket.Dispose();
        _cts.Dispose();
        GD.Print($"sts2_lan_connect relay host tunnel: stopped roomId={_roomId}");
    }

    private async Task RegisterLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                byte[] packet = BuildHostRegisterPacket(_hostToken);
                await _relaySocket.SendAsync(packet, packet.Length);
                _traffic?.Record(packet.Length, sent: true);
                _traffic?.Report();
                CleanupIdlePeers();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                GD.Print($"sts2_lan_connect relay host tunnel: register failed roomId={_roomId} -> {ex.Message}");
            }

            try
            {
                await Task.Delay(RegisterInterval, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ReceiveLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await _relaySocket.ReceiveAsync(_cts.Token);
                _traffic?.Record(result.Buffer.Length, sent: false);
                if (!TryParseClientData(result.Buffer, out uint clientId, out byte[] payload))
                {
                    continue;
                }

                RelayPeerProxy peer = _peers.GetOrAdd(clientId, id => new RelayPeerProxy(id, this));
                await peer.SendToGameHostAsync(payload, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                GD.Print($"sts2_lan_connect relay host tunnel: receive failed roomId={_roomId} -> {ex.Message}");
            }
        }
    }

    private async Task ForwardFromGameHostAsync(uint clientId, byte[] payload)
    {
        byte[] packet = BuildHostDataPacket(clientId, payload);
        await _relaySocket.SendAsync(packet, packet.Length);
        _traffic?.Record(packet.Length, sent: true);
    }

    private void CleanupIdlePeers()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - ClientIdleTimeout;
        foreach ((uint clientId, RelayPeerProxy peer) in _peers)
        {
            if (peer.LastSeenAt >= cutoff)
            {
                continue;
            }

            if (_peers.TryRemove(clientId, out RelayPeerProxy? removed))
            {
                _ = removed.DisposeAsync();
                GD.Print($"sts2_lan_connect relay host tunnel: cleaned idle peer roomId={_roomId}, clientId={clientId}");
            }
        }
    }

    private static byte[] BuildHostRegisterPacket(string hostToken)
    {
        byte[] tokenBytes = Encoding.UTF8.GetBytes(hostToken);
        byte[] packet = new byte[Magic.Length + 1 + 2 + tokenBytes.Length];
        Magic.CopyTo(packet, 0);
        packet[Magic.Length] = MessageTypeHostRegister;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(Magic.Length + 1, 2), checked((ushort)tokenBytes.Length));
        tokenBytes.CopyTo(packet, Magic.Length + 3);
        return packet;
    }

    private static byte[] BuildHostDataPacket(uint clientId, byte[] payload)
    {
        byte[] packet = new byte[Magic.Length + 1 + 4 + payload.Length];
        Magic.CopyTo(packet, 0);
        packet[Magic.Length] = MessageTypeHostData;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(Magic.Length + 1, 4), clientId);
        payload.CopyTo(packet, Magic.Length + 5);
        return packet;
    }

    private static bool TryParseClientData(byte[] buffer, out uint clientId, out byte[] payload)
    {
        clientId = 0;
        payload = Array.Empty<byte>();
        if (buffer.Length < Magic.Length + 5)
        {
            return false;
        }

        if (!buffer.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            return false;
        }

        if (buffer[Magic.Length] != MessageTypeClientData)
        {
            return false;
        }

        clientId = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(Magic.Length + 1, 4));
        payload = buffer[(Magic.Length + 5)..];
        return true;
    }

    // Opt-in host diagnostics. Never log packet contents, remote endpoints or tokens.
    private sealed class RelayTrafficLog
    {
        private readonly object _gate = new();
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private long _rx, _tx, _packets, _second, _bucketBytes, _peakBytes, _peakPackets, _bucketPackets, _lastReport;

        public void Record(int bytes, bool sent)
        {
            lock (_gate)
            {
                long second = _clock.ElapsedMilliseconds / 1000;
                if (_second != second)
                {
                    _second = second;
                    _bucketBytes = _bucketPackets = 0;
                }
                if (sent) _tx += bytes;
                else _rx += bytes;
                _packets++;
                _peakBytes = Math.Max(_peakBytes, _bucketBytes += bytes);
                _peakPackets = Math.Max(_peakPackets, ++_bucketPackets);
            }
        }

        public void Report(bool final = false)
        {
            string line;
            lock (_gate)
            {
                long elapsed = _clock.ElapsedMilliseconds;
                if (!final && elapsed - _lastReport < 30000) return;
                _lastReport = elapsed;
                double seconds = Math.Max(0.001, elapsed / 1000d);
                line = FormattableString.Invariant($"sts2_lan_connect relay traffic: elapsedSec={seconds:F1} rxBytesPerSec={_rx/seconds:F1} txBytesPerSec={_tx/seconds:F1} combinedPps={_packets/seconds:F1} peakBytesPerSec={_peakBytes} peakPps={_peakPackets}");
            }
            GD.Print(line);
        }
    }

    private sealed class RelayPeerProxy : IAsyncDisposable
    {
        private readonly LanConnectLobbyRelayHostTunnel _owner;
        private readonly UdpClient _localSocket;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _receiveTask;

        public RelayPeerProxy(uint clientId, LanConnectLobbyRelayHostTunnel owner)
        {
            ClientId = clientId;
            _owner = owner;
            _localSocket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            LastSeenAt = DateTimeOffset.UtcNow;
            GD.Print($"sts2_lan_connect relay host tunnel: created local peer proxy roomId={_owner._roomId}, clientId={ClientId}");
            _receiveTask = Task.Run(ReceiveLoopAsync);
        }

        public uint ClientId { get; }

        public DateTimeOffset LastSeenAt { get; private set; }

        public async Task SendToGameHostAsync(byte[] payload, CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            LastSeenAt = DateTimeOffset.UtcNow;
            await _localSocket.SendAsync(payload, payload.Length, _owner._gameHostEndpoint);
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try
            {
                await _receiveTask;
            }
            catch
            {
            }

            _localSocket.Dispose();
            _cts.Dispose();
        }

        private async Task ReceiveLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    UdpReceiveResult result = await _localSocket.ReceiveAsync(_cts.Token);
                    LastSeenAt = DateTimeOffset.UtcNow;
                    await _owner.ForwardFromGameHostAsync(ClientId, result.Buffer);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    GD.Print($"sts2_lan_connect relay host tunnel: local peer receive failed roomId={_owner._roomId}, clientId={ClientId} -> {ex.Message}");
                }
            }
        }
    }
}

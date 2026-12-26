using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Sts2LanConnect.Scripts;

namespace Sts2LanConnect.Tests.Lobby;

public sealed class LobbyBandwidthTests
{
    [Theory]
    [InlineData(79, 80, 8)]
    [InlineData(80, 80, 12)]
    [InlineData(150, 80, 16)]
    [InlineData(300, 80, 20)]
    [InlineData(40, 500, 16)]
    [InlineData(40, 1000, 20)]
    public void Polls_are_slower_under_pressure(int rooms, int latency, double expected)
    {
        Assert.Equal(expected, LanConnectLobbyOverlay.PollIntervalSeconds(rooms, latency));
    }

    [Fact]
    public async Task Gzip_room_list_is_revalidated_on_same_connection_and_304_restores_original_snapshot()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var api = new LobbyApiClient($"http://{listener.LocalEndpoint}/", diagnosticSink: _ => {});
        var first = api.GetRoomsAsync(token);
        using var connection = await listener.AcceptTcpClientAsync(token);
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        async Task<string> ReadHeaders()
        {
            var lines = new List<string>();
            while (await reader.ReadLineAsync(token) is { Length: > 0 } line) lines.Add(line);
            return string.Join("\n", lines);
        }
        Assert.Contains("Accept-Encoding: gzip", await ReadHeaders(), StringComparison.OrdinalIgnoreCase);
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true))
            gzip.Write(Encoding.UTF8.GetBytes("""[{"roomName":"房间"}]"""));
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Encoding: gzip\r\nETag: W/\"one\"\r\nContent-Length: {buffer.Length}\r\n\r\n"), token);
        await stream.WriteAsync(buffer.ToArray(), token);
        var room = Assert.Single(await first);
        Assert.Equal("房间", room.RoomName);
        room.RoomName = "modified";
        var second = api.GetRoomsAsync(token);
        Assert.Contains("If-None-Match: W/\"one\"", await ReadHeaders(), StringComparison.OrdinalIgnoreCase);
        await stream.WriteAsync("HTTP/1.1 304 Not Modified\r\nETag: W/\"one\"\r\n\r\n"u8.ToArray(), token);
        Assert.Equal("房间", Assert.Single(await second).RoomName);
    }
}

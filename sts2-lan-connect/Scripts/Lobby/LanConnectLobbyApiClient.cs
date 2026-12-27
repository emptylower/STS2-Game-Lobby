using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GD = Godot.GD;

namespace Sts2LanConnect.Scripts;

internal sealed class LobbyApiClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private (EntityTagHeaderValue Tag, string Json)? _roomCache;

    internal bool MatchesCurrentServer() =>
        _baseUri.AbsoluteUri == new Uri(NormalizeBaseUrl(LanConnectConfig.LobbyServerBaseUrl)).AbsoluteUri &&
        (_readAccessToken ?? "") == (LanConnectConfig.LobbyReadAccessToken ?? "").Trim() &&
        (_createRoomToken ?? "") == (LanConnectConfig.LobbyCreateRoomToken ?? "").Trim();
    private readonly Uri _baseUri;
    private readonly Uri _controlUri;
    private readonly string? _readAccessToken;
    private readonly string? _createRoomToken;
    private readonly Action<string> _diagnosticSink;
    private readonly string _diagnosticConfiguration;

    public LobbyApiClient(
        string baseUrl,
        string? readAccessToken = null,
        string? createRoomToken = null,
        HttpMessageHandler? httpMessageHandler = null,
        Action<string>? diagnosticSink = null,
        bool disposeHttpMessageHandler = true)
    {
        string normalizedBaseUrl = NormalizeBaseUrl(baseUrl);
        string normalizedWsUrl = NormalizeWsUrl(normalizedBaseUrl);
        _baseUri = new Uri(normalizedBaseUrl, UriKind.Absolute);
        _controlUri = new Uri(normalizedWsUrl, UriKind.Absolute);
        _readAccessToken = string.IsNullOrWhiteSpace(readAccessToken) ? null : readAccessToken.Trim();
        _createRoomToken = string.IsNullOrWhiteSpace(createRoomToken) ? null : createRoomToken.Trim();
        _diagnosticSink = diagnosticSink ?? (message => GD.Print(message));
        _diagnosticConfiguration = diagnosticSink == null
            ? DescribeResolvedConfiguration()
            : DescribeInjectedConfiguration();
        _httpClient = new HttpClient(
            httpMessageHandler ?? new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                UseCookies = false
            },
            disposeHttpMessageHandler)
        {
            BaseAddress = _baseUri,
            Timeout = TimeSpan.FromSeconds(10d)
        };

        _diagnosticSink($"sts2_lan_connect lobby api: configured client {_diagnosticConfiguration}");
    }

    public static LobbyApiClient CreateConfigured()
    {
        return new LobbyApiClient(
            LanConnectConfig.LobbyServerBaseUrl,
            LanConnectConfig.LobbyReadAccessToken,
            LanConnectConfig.LobbyCreateRoomToken);
    }

    public Uri BuildHostControlUri(
        string controlChannelId,
        string roomId,
        string hostToken,
        string? clientVersion = null,
        string? capabilityDigest = null)
    {
        return AppendProtocolIdentity(
            BuildControlUri(controlChannelId, "host", roomId, "token", hostToken),
            clientVersion,
            capabilityDigest);
    }

    public Uri BuildClientControlUri(
        string controlChannelId,
        string roomId,
        string ticketId,
        string? clientVersion = null,
        string? capabilityDigest = null)
    {
        return AppendProtocolIdentity(
            BuildControlUri(controlChannelId, "client", roomId, "ticketId", ticketId),
            clientVersion,
            capabilityDigest);
    }

    private static Uri AppendProtocolIdentity(
        Uri baseUri,
        string? clientVersion,
        string? capabilityDigest)
    {
        if (string.IsNullOrWhiteSpace(clientVersion) && string.IsNullOrWhiteSpace(capabilityDigest))
        {
            return baseUri;
        }

        string uri = baseUri.ToString();
        if (!string.IsNullOrWhiteSpace(clientVersion))
        {
            uri += $"&clientVersion={Uri.EscapeDataString(clientVersion)}";
        }

        if (!string.IsNullOrWhiteSpace(capabilityDigest))
        {
            uri += $"&capabilityDigest={Uri.EscapeDataString(capabilityDigest)}";
        }

        return new Uri(uri, UriKind.Absolute);
    }

    public async Task<IReadOnlyList<LobbyRoomSummary>> GetRoomsAsync(CancellationToken cancellationToken = default)
    {
        return await SendAsync<List<LobbyRoomSummary>>("rooms", HttpMethod.Get, null, cancellationToken) ?? new List<LobbyRoomSummary>();
    }

    public async Task<IReadOnlyList<LobbyAnnouncementItem>> GetAnnouncementsAsync(CancellationToken cancellationToken = default)
    {
        LobbyAnnouncementListResponse response = await SendAsync<LobbyAnnouncementListResponse>("announcements", HttpMethod.Get, null, cancellationToken);
        return response.Announcements ?? new List<LobbyAnnouncementItem>();
    }

    public async Task<double> MeasureProbeRttAsync(CancellationToken cancellationToken = default)
    {
        Uri requestUri = new(_baseUri, "probe");
        _diagnosticSink($"sts2_lan_connect lobby api: GET {requestUri} (probe) config={_diagnosticConfiguration}");
        using HttpRequestMessage request = new(HttpMethod.Get, "probe");
        Stopwatch stopwatch = Stopwatch.StartNew();
        using HttpResponseMessage response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        stopwatch.Stop();
        _diagnosticSink(
            $"sts2_lan_connect lobby api: GET {requestUri} -> {(int)response.StatusCode} probeRttMs={stopwatch.Elapsed.TotalMilliseconds:0}");
        return stopwatch.Elapsed.TotalMilliseconds;
    }

    public Task<LobbyHealthResponse> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<LobbyHealthResponse>("health", HttpMethod.Get, null, cancellationToken);
    }

    public Task<LobbyProbeResponse> GetProbeAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<LobbyProbeResponse>("probe", HttpMethod.Get, null, cancellationToken);
    }

    public Task<ServerChatTicketResponse> CreateServerChatTicketAsync(
        ServerChatTicketRequest request,
        CancellationToken cancellationToken = default)
    {
        return SendAsync<ServerChatTicketResponse>(
            "chat/tickets",
            HttpMethod.Post,
            request,
            cancellationToken,
            includeCreateRoomToken: false);
    }

    public Task<LobbyCreateRoomResponse> CreateRoomAsync(LobbyCreateRoomRequest request, CancellationToken cancellationToken = default)
    {
        return SendAsync<LobbyCreateRoomResponse>("rooms", HttpMethod.Post, request, cancellationToken);
    }

    public Task<LobbyJoinRoomResponse> JoinRoomAsync(string roomId, LobbyJoinRoomRequest request, CancellationToken cancellationToken = default)
    {
        return SendAsync<LobbyJoinRoomResponse>($"rooms/{Uri.EscapeDataString(roomId)}/join", HttpMethod.Post, request, cancellationToken);
    }

    public Task<LobbyModPreflightResponse> ModPreflightAsync(
        string roomId,
        LobbyModPreflightRequest request,
        CancellationToken cancellationToken = default)
    {
        return SendAsync<LobbyModPreflightResponse>(
            $"rooms/{Uri.EscapeDataString(roomId)}/mod-preflight",
            HttpMethod.Post,
            request,
            cancellationToken);
    }

    public Task SendHeartbeatAsync(string roomId, LobbyHeartbeatRequest request, CancellationToken cancellationToken = default)
    {
        return SendAsync<object>($"rooms/{Uri.EscapeDataString(roomId)}/heartbeat", HttpMethod.Post, request, cancellationToken);
    }

    public Task DeleteRoomAsync(string roomId, LobbyDeleteRoomRequest request, CancellationToken cancellationToken = default)
    {
        return SendAsync<object>($"rooms/{Uri.EscapeDataString(roomId)}", HttpMethod.Delete, request, cancellationToken);
    }

    public Task ReportConnectionEventAsync(string roomId, LobbyConnectionEventRequest request, CancellationToken cancellationToken = default)
    {
        return SendAsync<object>($"rooms/{Uri.EscapeDataString(roomId)}/connection-events", HttpMethod.Post, request, cancellationToken);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private async Task<T> SendAsync<T>(
        string path,
        HttpMethod method,
        object? payload,
        CancellationToken cancellationToken,
        bool includeCreateRoomToken = true)
    {
        Uri requestUri = new(_baseUri, path);
        _diagnosticSink($"sts2_lan_connect lobby api: {method.Method} {requestUri} ({DescribePayload(payload)}) config={_diagnosticConfiguration}");
        using HttpRequestMessage request = new(method, path);
        ApplyAuthorizationHeaders(request, includeCreateRoomToken);
        bool rooms = method == HttpMethod.Get && path == "rooms";
        var cached = rooms ? _roomCache : null;
        if (cached.HasValue)
        {
            request.Headers.IfNoneMatch.Add(cached.Value.Tag);
        }
        if (payload != null)
        {
            string json = JsonSerializer.Serialize(payload, LanConnectJson.Options);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);
        string text = await response.Content.ReadAsStringAsync(cancellationToken);
        _diagnosticSink($"sts2_lan_connect lobby api: {method.Method} {requestUri} -> {(int)response.StatusCode}");
        if (response.StatusCode == HttpStatusCode.NotModified && cached.HasValue)
        {
            text = cached.Value.Json;
        }
        else if (!response.IsSuccessStatusCode)
        {
            throw BuildException(text, (int)response.StatusCode);
        }

        if (typeof(T) == typeof(object) || string.IsNullOrWhiteSpace(text))
        {
            return (T)(object)new object();
        }

        T? parsed = JsonSerializer.Deserialize<T>(text, LanConnectJson.Options);
        if (parsed == null)
        {
            throw new LobbyServiceException("大厅服务返回了空响应。", "empty_response", (int)response.StatusCode);
        }

        // Cache only successful, parsed responses. Re-parse 304s so UI mutations
        // cannot affect the server snapshot or another lobby instance.
        if (rooms && response.StatusCode == HttpStatusCode.OK)
        {
            _roomCache = response.Headers.ETag is { } tag && response.Headers.CacheControl?.NoStore != true
                ? (tag, text) : null;
        }
        return parsed;
    }

    private void ApplyAuthorizationHeaders(HttpRequestMessage request, bool includeCreateRoomToken)
    {
        if (!string.IsNullOrWhiteSpace(_readAccessToken))
        {
            request.Headers.TryAddWithoutValidation("x-lobby-access-token", _readAccessToken);
        }

        if (includeCreateRoomToken && !string.IsNullOrWhiteSpace(_createRoomToken))
        {
            request.Headers.TryAddWithoutValidation("x-create-room-token", _createRoomToken);
        }
    }

    private Uri BuildControlUri(string controlChannelId, string role, string roomId, string credentialName, string credentialValue)
    {
        string separator = string.IsNullOrEmpty(_controlUri.Query) ? "?" : "&";
        string uri = $"{_controlUri}{separator}controlChannelId={Uri.EscapeDataString(controlChannelId)}&role={Uri.EscapeDataString(role)}&roomId={Uri.EscapeDataString(roomId)}&{Uri.EscapeDataString(credentialName)}={Uri.EscapeDataString(credentialValue)}";
        return new Uri(uri, UriKind.Absolute);
    }

    private static LobbyServiceException BuildException(string responseBody, int statusCode)
    {
        try
        {
            LobbyErrorResponse? error = JsonSerializer.Deserialize<LobbyErrorResponse>(responseBody, LanConnectJson.Options);
            if (error != null)
            {
                return new LobbyServiceException(error.Message, error.Code, statusCode, error.Details);
            }
        }
        catch
        {
        }

        string message = string.IsNullOrWhiteSpace(responseBody)
            ? "大厅服务请求失败。"
            : responseBody.Trim();
        return new LobbyServiceException(message, "http_error", statusCode);
    }

    private static string NormalizeBaseUrl(string value)
    {
        string normalized = string.IsNullOrWhiteSpace(value)
            ? LanConnectLobbyEndpointDefaults.GetDefaultBaseUrl()
            : value.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new LobbyServiceException("当前客户端尚未绑定大厅服务。请在开发网络设置里填写 HTTP 覆盖地址，或随构建提供 lobby-defaults.json。", "missing_lobby_base_url");
        }

        return normalized.TrimEnd('/') + "/";
    }

    private static string NormalizeWsUrl(string baseUrl)
    {
        return LanConnectLobbyEndpointDefaults.DeriveWsUrl(baseUrl);
    }

    private static string GetEndpointSource()
    {
        if (LanConnectConfig.HasLobbyServerOverrides)
        {
            return "override";
        }

        return LanConnectLobbyEndpointDefaults.HasBundledDefaults()
            ? "bundled"
            : "missing";
    }

    private static string DescribeResolvedConfiguration()
    {
        string source = GetEndpointSource();
        string baseUrl = LanConnectConfig.LobbyServerBaseUrl;
        string registryBaseUrl = LanConnectConfig.LobbyRegistryBaseUrl;
        string wsUrl = LanConnectLobbyEndpointDefaults.DeriveWsUrl(baseUrl);
        bool hasReadToken = !string.IsNullOrWhiteSpace(LanConnectConfig.LobbyReadAccessToken);
        bool hasCreateToken = !string.IsNullOrWhiteSpace(LanConnectConfig.LobbyCreateRoomToken);
        return $"source={source}, baseUrl={baseUrl}, wsUrl={wsUrl}, registryBaseUrl={registryBaseUrl}, hasLobbyReadAccessToken={hasReadToken}, hasCreateRoomToken={hasCreateToken}, matrix={LanConnectCompatibilityMatrix.DescribeCurrentPolicy()}";
    }

    private string DescribeInjectedConfiguration()
    {
        return $"source=injected, baseUrl={_baseUri}, wsUrl={_controlUri}, hasLobbyReadAccessToken={_readAccessToken != null}, hasCreateRoomToken={_createRoomToken != null}";
    }

    private static string DescribePayload(object? payload)
    {
        return payload switch
        {
            null => "no-payload",
            LobbyCreateRoomRequest create => $"create room='{create.RoomName}', passwordSet={!string.IsNullOrWhiteSpace(create.Password)}, maxPlayers={create.MaxPlayers}, protocolProfile={create.ProtocolProfileV2 ?? create.ProtocolProfile ?? "<auto>"}, clientVersion={create.ClientVersion ?? "<legacy>"}, localAddressCount={create.HostConnectionInfo.LocalAddresses.Count}, savedRunSlots={create.SavedRun?.Slots.Count ?? 0}, hostModCount={create.HostModInventory?.Count ?? 0}",
            LobbyJoinRoomRequest join => $"join player='{join.PlayerName}', passwordSet={!string.IsNullOrWhiteSpace(join.Password)}, clientVersion={join.ClientVersion ?? "<legacy>"}, desiredSavePlayerNetId={(string.IsNullOrWhiteSpace(join.DesiredSavePlayerNetId) ? "<none>" : join.DesiredSavePlayerNetId)}",
            LobbyModPreflightRequest preflight => $"mod-preflight passwordSet={!string.IsNullOrWhiteSpace(preflight.Password)}, protocolVersion={preflight.ModSyncProtocolVersion}, localModCount={preflight.LocalMods.Count}",
            LobbyHeartbeatRequest heartbeat => $"heartbeat currentPlayers={heartbeat.CurrentPlayers}, status={heartbeat.Status}, connectedSaveSlots={heartbeat.ConnectedPlayerNetIds?.Count ?? 0}",
            LobbyDeleteRoomRequest => "delete-room",
            LobbyConnectionEventRequest connectionEvent => $"connection-event phase={connectionEvent.Phase}, candidate={connectionEvent.CandidateLabel ?? "<none>"}, endpoint={connectionEvent.CandidateEndpoint ?? "<none>"}",
            ServerChatTicketRequest ticket => $"server-chat-ticket protocolVersion={ticket.ProtocolVersion}",
            _ => payload.GetType().Name
        };
    }
}

internal sealed class LobbyServiceException : Exception
{
    public LobbyServiceException(string message, string code, int? statusCode = null, LobbyErrorDetails? details = null)
        : base(message)
    {
        Code = code;
        StatusCode = statusCode;
        Details = details;
    }

    public string Code { get; }

    public int? StatusCode { get; }

    public LobbyErrorDetails? Details { get; }
}

internal static class LanConnectModerationUiMessages
{
    internal const string PlayerNameBlocked = "包含敏感词，请修改用户名后重试。";
    internal const string CreateRoomNameBlocked = "包含敏感词，请修改房间名或用户名后重试。";

    internal static bool IsContentBlocked(LobbyServiceException exception) =>
        string.Equals(exception.Code, "content_blocked", StringComparison.Ordinal);

    internal static string DescribeCreateRoomFailure(LobbyServiceException exception) =>
        IsContentBlocked(exception)
            ? CreateRoomNameBlocked
            : $"大厅服务创建房间失败：{exception.Message}";
}

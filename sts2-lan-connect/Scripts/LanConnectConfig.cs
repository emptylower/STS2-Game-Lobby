using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace Sts2LanConnect.Scripts;

internal readonly record struct LanConnectPersistedLobbyServerAddress(
    string ServerOverride,
    string LastUsedServerAddress);

internal sealed class LanConnectConfigData
{
    public string LastEndpoint { get; set; } = string.Empty;

    public string LanClientNetId { get; set; } = string.Empty;

    public string ClientInstallationId { get; set; } = string.Empty;

    public string LobbyServerBaseUrl { get; set; } = string.Empty;

    public string LobbyRegistryBaseUrl { get; set; } = string.Empty;

    public string LobbyReadAccessToken { get; set; } = string.Empty;

    public string LobbyCreateRoomToken { get; set; } = string.Empty;

    public string LastRoomName { get; set; } = string.Empty;

    public string PlayerDisplayName { get; set; } = string.Empty;

    public float? RoomChatOffsetX { get; set; }

    public float? RoomChatOffsetY { get; set; }

    public List<LanConnectSavedRoomBinding> SaveRoomBindings { get; set; } = new();

    public int? MaxPlayers { get; set; }

    public bool? DifficultyScalingEnabled { get; set; }

    public bool AutoConnectLastServer { get; set; } = true;

    public string LastUsedServerAddress { get; set; } = string.Empty;

    public int LobbyScalePercent { get; set; } // 0 follows the platform default.

    /// <summary>Selected lobby theme id (see LanConnectLobbyThemes). Empty = default.</summary>
    public string LobbyThemeId { get; set; } = string.Empty;
}

internal static class LanConnectConfig
{
    private const string ConfigFileName = "config.json";
    public const int MaxRoomNameLength = 32;
    public const int MaxPlayerDisplayNameLength = 10;
    public const int MaxRoomPasswordLength = 10;

    private static readonly object Sync = new();

    private static LanConnectConfigData _data = new();
    private static bool _readOnly;

    internal static bool IsReadOnly
    {
        get
        {
            lock (Sync)
            {
                return _readOnly;
            }
        }
    }

    public static string LastEndpoint
    {
        get
        {
            lock (Sync)
            {
                return _data.LastEndpoint;
            }
        }
        set
        {
            lock (Sync)
            {
                if (_data.LastEndpoint == value)
                {
                    return;
                }

                _data.LastEndpoint = value;
                SaveUnsafe();
            }
        }
    }

    public static ulong GetOrCreateClientNetId()
    {
        lock (Sync)
        {
            LanConnectClientIdentityResolution resolution = LanConnectClientIdentity.Resolve(
                _data.LanClientNetId,
                LanConnectNetUtil.GenerateClientNetId);
            if (!string.Equals(_data.LanClientNetId, resolution.PersistedValue, StringComparison.Ordinal))
            {
                _data.LanClientNetId = resolution.PersistedValue;
                SaveUnsafe();
            }

            return resolution.NetId;
        }
    }

    public static string GetOrCreateClientInstallationId()
    {
        lock (Sync)
        {
            return EnsureClientInstallationCredentialUnsafe();
        }
    }

    internal static string GetPersistedClientNetIdForDiagnostics()
    {
        lock (Sync)
        {
            return LanConnectClientIdentity.TryParse(_data.LanClientNetId, out ulong netId)
                ? netId.ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        }
    }

    public static string LobbyServerBaseUrl
    {
        get
        {
            lock (Sync)
            {
                return string.IsNullOrWhiteSpace(_data.LobbyServerBaseUrl)
                    ? LanConnectLobbyEndpointDefaults.GetDefaultBaseUrl()
                    : _data.LobbyServerBaseUrl;
            }
        }
        set
        {
            SetString(
                static (data, next) => data.LobbyServerBaseUrl = next,
                static data => data.LobbyServerBaseUrl,
                NormalizeLobbyEndpointOverride(value));
        }
    }

    public static string LobbyServerBaseUrlOverride
    {
        get
        {
            lock (Sync)
            {
                return _data.LobbyServerBaseUrl;
            }
        }
    }

    public static string LobbyRegistryBaseUrl
    {
        get
        {
            lock (Sync)
            {
                return string.IsNullOrWhiteSpace(_data.LobbyRegistryBaseUrl)
                    ? LanConnectLobbyEndpointDefaults.GetRegistryBaseUrl()
                    : _data.LobbyRegistryBaseUrl;
            }
        }
        set
        {
            SetString(
                static (data, next) => data.LobbyRegistryBaseUrl = next,
                static data => data.LobbyRegistryBaseUrl,
                NormalizeLobbyEndpointOverride(value));
        }
    }

    public static string LobbyRegistryBaseUrlOverride
    {
        get
        {
            lock (Sync)
            {
                return _data.LobbyRegistryBaseUrl;
            }
        }
    }

    public static string LobbyReadAccessToken
    {
        get
        {
            lock (Sync)
            {
                return string.IsNullOrWhiteSpace(_data.LobbyReadAccessToken)
                    ? LanConnectLobbyEndpointDefaults.GetReadAccessToken()
                    : _data.LobbyReadAccessToken;
            }
        }
        set
        {
            SetString(
                static (data, next) => data.LobbyReadAccessToken = next,
                static data => data.LobbyReadAccessToken,
                NormalizeLobbyAccessToken(value));
        }
    }

    public static string LobbyCreateRoomToken
    {
        get
        {
            lock (Sync)
            {
                return string.IsNullOrWhiteSpace(_data.LobbyCreateRoomToken)
                    ? LanConnectLobbyEndpointDefaults.GetCreateRoomToken()
                    : _data.LobbyCreateRoomToken;
            }
        }
        set
        {
            SetString(
                static (data, next) => data.LobbyCreateRoomToken = next,
                static data => data.LobbyCreateRoomToken,
                NormalizeLobbyAccessToken(value));
        }
    }

    public static bool HasLobbyServerOverrides
    {
        get
        {
            lock (Sync)
            {
                return !string.IsNullOrWhiteSpace(_data.LobbyServerBaseUrl)
                    || !string.IsNullOrWhiteSpace(_data.LobbyCreateRoomToken);
            }
        }
    }

    public static string LastRoomName
    {
        get
        {
            lock (Sync)
            {
                return _data.LastRoomName;
            }
        }
        set
        {
            SetString(
                static (data, next) => data.LastRoomName = next,
                static data => data.LastRoomName,
                SanitizeRoomName(value));
        }
    }

    public static string PlayerDisplayName
    {
        get
        {
            lock (Sync)
            {
                return _data.PlayerDisplayName;
            }
        }
        set
        {
            SetString(
                static (data, next) => data.PlayerDisplayName = next,
                static data => data.PlayerDisplayName,
                SanitizePlayerDisplayName(value));
        }
    }

    public static Vector2? RoomChatOverlayOffset
    {
        get
        {
            lock (Sync)
            {
                if (!_data.RoomChatOffsetX.HasValue || !_data.RoomChatOffsetY.HasValue)
                {
                    return null;
                }

                return new Vector2(_data.RoomChatOffsetX.Value, _data.RoomChatOffsetY.Value);
            }
        }
        set
        {
            lock (Sync)
            {
                float? nextX = value?.X;
                float? nextY = value?.Y;
                if (_data.RoomChatOffsetX == nextX && _data.RoomChatOffsetY == nextY)
                {
                    return;
                }

                _data.RoomChatOffsetX = nextX;
                _data.RoomChatOffsetY = nextY;
                SaveUnsafe();
            }
        }
    }

    public static int? MaxPlayers
    {
        get
        {
            lock (Sync)
            {
                return _data.MaxPlayers;
            }
        }
        set
        {
            lock (Sync)
            {
                int? clamped = value.HasValue
                    ? Math.Clamp(value.Value, LanConnectConstants.MinMaxPlayers, LanConnectConstants.MaxMaxPlayers)
                    : null;
                if (_data.MaxPlayers == clamped)
                {
                    return;
                }

                _data.MaxPlayers = clamped;
                SaveUnsafe();
            }
        }
    }

    public static bool DifficultyScalingEnabled
    {
        get
        {
            lock (Sync)
            {
                return _data.DifficultyScalingEnabled ?? true;
            }
        }
        set
        {
            lock (Sync)
            {
                if (_data.DifficultyScalingEnabled == value)
                {
                    return;
                }

                _data.DifficultyScalingEnabled = value;
                SaveUnsafe();
            }
        }
    }

    public static bool AutoConnectLastServer
    {
        get
        {
            lock (Sync)
            {
                return _data.AutoConnectLastServer;
            }
        }
        set
        {
            lock (Sync)
            {
                if (_data.AutoConnectLastServer == value)
                {
                    return;
                }

                _data.AutoConnectLastServer = value;
                SaveUnsafe();
            }
        }
    }

    public static string LastUsedServerAddress
    {
        get
        {
            lock (Sync)
            {
                return _data.LastUsedServerAddress;
            }
        }
        set
        {
            SetString(
                static (data, next) => data.LastUsedServerAddress = next,
                static data => data.LastUsedServerAddress,
                value?.Trim() ?? string.Empty);
        }
    }

    public static int LobbyScalePercent
    {
        get { lock (Sync) return _data.LobbyScalePercent; }
        set
        {
            lock (Sync)
            {
                if (_data.LobbyScalePercent == value) return;
                _data.LobbyScalePercent = value;
                SaveUnsafe();
            }
        }
    }

    public static string LobbyThemeId
    {
        get
        {
            lock (Sync)
            {
                return _data.LobbyThemeId;
            }
        }
        set
        {
            SetString(
                static (data, next) => data.LobbyThemeId = next,
                static data => data.LobbyThemeId,
                value?.Trim() ?? string.Empty);
        }
    }

    internal static void PersistLobbyServerAddress(string baseUrl)
    {
        LanConnectPersistedLobbyServerAddress persisted = NormalizePersistedLobbyServerAddress(
            baseUrl,
            LanConnectLobbyEndpointDefaults.GetDefaultBaseUrl());
        lock (Sync)
        {
            if (string.Equals(_data.LobbyServerBaseUrl, persisted.ServerOverride, StringComparison.Ordinal) &&
                string.Equals(_data.LastUsedServerAddress, persisted.LastUsedServerAddress, StringComparison.Ordinal))
            {
                return;
            }

            _data.LobbyServerBaseUrl = persisted.ServerOverride;
            _data.LastUsedServerAddress = persisted.LastUsedServerAddress;
            SaveUnsafe();
        }
    }

    internal static LanConnectPersistedLobbyServerAddress NormalizePersistedLobbyServerAddress(
        string? baseUrl,
        string? bundledDefaultBaseUrl)
    {
        string lastUsed = baseUrl?.Trim() ?? string.Empty;
        string bundled = bundledDefaultBaseUrl?.Trim() ?? string.Empty;
        bool matchesBundledDefault = !string.IsNullOrWhiteSpace(bundled)
            && string.Equals(
                lastUsed.TrimEnd('/'),
                bundled.TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase);
        return new LanConnectPersistedLobbyServerAddress(
            matchesBundledDefault ? string.Empty : NormalizeLobbyEndpointOverride(lastUsed),
            lastUsed);
    }

    public static LanConnectSavedRoomBinding? TryGetSaveRoomBinding(string saveKey)
    {
        lock (Sync)
        {
            LanConnectSavedRoomBinding? binding = _data.SaveRoomBindings.FirstOrDefault(existing =>
                string.Equals(existing.SaveKey, saveKey, StringComparison.Ordinal));
            return binding == null ? null : CloneBindingForPersistence(binding);
        }
    }

    public static bool UpsertSaveRoomBinding(LanConnectSavedRoomBinding binding)
    {
        lock (Sync)
        {
            if (_readOnly)
            {
                return false;
            }

            List<LanConnectSavedRoomBinding> previousBindings = _data.SaveRoomBindings;
            _data.SaveRoomBindings = new List<LanConnectSavedRoomBinding>(previousBindings);
            try
            {
                _data.SaveRoomBindings.RemoveAll(existing =>
                    string.IsNullOrWhiteSpace(existing.SaveKey)
                    || string.Equals(existing.SaveKey, binding.SaveKey, StringComparison.Ordinal));

                _data.SaveRoomBindings.Insert(0, CloneBindingForPersistence(binding));
                if (_data.SaveRoomBindings.Count > 16)
                {
                    _data.SaveRoomBindings.RemoveRange(16, _data.SaveRoomBindings.Count - 16);
                }

                SaveUnsafe();
            }
            catch
            {
                _data.SaveRoomBindings = previousBindings;
                throw;
            }

            return true;
        }
    }

    public static bool RemoveSaveRoomBinding(string saveKey)
    {
        lock (Sync)
        {
            if (_readOnly)
            {
                return false;
            }

            List<LanConnectSavedRoomBinding> previousBindings = _data.SaveRoomBindings;
            _data.SaveRoomBindings = new List<LanConnectSavedRoomBinding>(previousBindings);
            int removed = _data.SaveRoomBindings.RemoveAll(existing =>
                string.Equals(existing.SaveKey, saveKey, StringComparison.Ordinal));
            if (removed <= 0)
            {
                _data.SaveRoomBindings = previousBindings;
                return false;
            }

            try
            {
                SaveUnsafe();
            }
            catch
            {
                _data.SaveRoomBindings = previousBindings;
                throw;
            }

            return true;
        }
    }

    public static string GetEffectivePlayerDisplayName()
    {
        string configured = PlayerDisplayName;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        return SanitizePlayerDisplayName(System.Environment.UserName);
    }

    public static void Load()
    {
        lock (Sync)
        {
            _readOnly = false;
            LoadUnsafe(GetConfigPath(), createIfMissing: true);
            EnsureClientInstallationCredentialUnsafe();
        }
    }

    private static string EnsureClientInstallationCredentialUnsafe()
    {
        LanConnectInstallationCredentialResolution resolution =
            LanConnectInstallationCredential.Resolve(_data.ClientInstallationId);
        if (!string.Equals(_data.ClientInstallationId, resolution.Credential, StringComparison.Ordinal))
        {
            _data.ClientInstallationId = resolution.Credential;
            SaveUnsafe();
        }

        return resolution.Credential;
    }

    private static void SaveUnsafe()
    {
        SaveUnsafe(GetConfigPath());
    }

    private static void SaveUnsafe(string path)
    {
        if (_readOnly)
        {
            return;
        }

        if (LanConnectConfigPersistence.Save(path, _data))
        {
            Log.Warn("sts2_lan_connect replaced a damaged config after preserving a corrupt copy.");
        }
    }

    private static void LoadUnsafe(string path, bool createIfMissing)
    {
        if (!File.Exists(path) && !File.Exists(path + ".backup"))
        {
            _data = new LanConnectConfigData();
            NormalizeDefaultsUnsafe();
            if (createIfMissing)
            {
                SaveUnsafe(path);
            }
            return;
        }

        try
        {
            _data = LanConnectConfigPersistence.Load(path, out bool recoveredFromBackup);
            NormalizeDefaultsUnsafe();
            if (recoveredFromBackup)
            {
                Log.Warn($"sts2_lan_connect recovered config from backup; savedRoomBindings={_data.SaveRoomBindings.Count}.");
            }
        }
        catch (Exception ex)
        {
            const string message = "LAN Connect 配置及备份都无法读取；联机已进入只读保护状态。请保留 config.json 与 config.json.backup，从有效副本恢复后重启游戏。";
            _data = new LanConnectConfigData();
            _readOnly = true;
            NormalizeDefaultsUnsafe();
            LanConnectDegradedMode.Enter(LanConnectDegradedMode.ConfigRecoveryRequiredCode, ex.GetType().Name);
            Log.Warn($"sts2_lan_connect {message} error={ex.GetType().Name}: {ex.Message}");
        }
    }

    private static string GetConfigPath()
    {
        string writableDirectory = LanConnectPaths.ResolveWritableDataDirectory();
        return Path.Combine(writableDirectory, ConfigFileName);
    }

    private static void SetString(Action<LanConnectConfigData, string> setter, Func<LanConnectConfigData, string> getter, string value)
    {
        lock (Sync)
        {
            if (getter(_data) == value)
            {
                return;
            }

            setter(_data, value);
            SaveUnsafe();
        }
    }

    private static void NormalizeDefaultsUnsafe()
    {
        _data.LanClientNetId = LanConnectClientIdentity.TryParse(_data.LanClientNetId, out ulong clientNetId)
            ? clientNetId.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        _data.ClientInstallationId = LanConnectInstallationCredential.TryNormalize(
            _data.ClientInstallationId,
            out string clientInstallationId)
            ? clientInstallationId
            : string.Empty;

        if (LanConnectLobbyEndpointDefaults.IsLegacyLocalhostBaseUrl(_data.LobbyServerBaseUrl))
        {
            _data.LobbyServerBaseUrl = string.Empty;
        }
        else if (LanConnectLobbyEndpointDefaults.MatchesBundledDefaultBaseUrl(_data.LobbyServerBaseUrl))
        {
            _data.LobbyServerBaseUrl = string.Empty;
        }

        _data.LobbyRegistryBaseUrl = string.Empty;
        _data.LastRoomName = SanitizeRoomName(_data.LastRoomName);
        _data.PlayerDisplayName = SanitizePlayerDisplayName(_data.PlayerDisplayName);
        _data.LobbyReadAccessToken = string.Empty;
        _data.LobbyCreateRoomToken = string.IsNullOrWhiteSpace(_data.LobbyCreateRoomToken)
            ? string.Empty
            : NormalizeLobbyAccessToken(_data.LobbyCreateRoomToken);
        if (_data.RoomChatOffsetX.HasValue && !float.IsFinite(_data.RoomChatOffsetX.Value))
        {
            _data.RoomChatOffsetX = null;
        }
        if (_data.RoomChatOffsetY.HasValue && !float.IsFinite(_data.RoomChatOffsetY.Value))
        {
            _data.RoomChatOffsetY = null;
        }

        if (_data.MaxPlayers.HasValue)
        {
            _data.MaxPlayers = Math.Clamp(_data.MaxPlayers.Value, LanConnectConstants.MinMaxPlayers, LanConnectConstants.MaxMaxPlayers);
        }

        _data.SaveRoomBindings = _data.SaveRoomBindings
            .Where(binding => !string.IsNullOrWhiteSpace(binding.SaveKey) && !string.IsNullOrWhiteSpace(binding.RoomName))
            .Select(CloneBindingForPersistence)
            .Take(16)
            .ToList();
    }

    private static string NormalizeLobbyEndpointOverride(string value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Trim();
    }

    private static string NormalizeLobbyAccessToken(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Trim();
    }

    internal static LanConnectSavedRoomBinding CloneBindingForPersistence(LanConnectSavedRoomBinding binding)
    {
        return new LanConnectSavedRoomBinding
        {
            SchemaVersion = binding.SchemaVersion,
            SaveKey = binding.SaveKey,
            RoomName = SanitizeRoomName(binding.RoomName),
            Password = binding.Password,
            GameMode = binding.GameMode,
            RunStartTime = binding.RunStartTime,
            PlayerCount = binding.PlayerCount,
            PlayerSignature = binding.PlayerSignature,
            PlayerNames = binding.PlayerNames,
            UpdatedAtUnixSeconds = binding.UpdatedAtUnixSeconds,
            // Preserve empty HostChannel for legacy bindings; do not rewrite to lobby.
            HostChannel = binding.HostChannel ?? string.Empty,
            ProtocolProfileV2 = binding.ProtocolProfileV2 ?? string.Empty,
            SelectedLanProtocolVersion = binding.SelectedLanProtocolVersion,
            ProtocolCarrier = binding.ProtocolCarrier ?? string.Empty,
            ProtocolMaxPlayers = binding.ProtocolMaxPlayers,
            MinimumClientVersion = binding.MinimumClientVersion ?? string.Empty,
            ProtocolGameVersion = binding.ProtocolGameVersion ?? string.Empty,
            WireCacheSignatureV1 = binding.WireCacheSignatureV1,
            RitsuLibPresent = binding.RitsuLibPresent,
            CapabilityDigest = binding.CapabilityDigest ?? string.Empty
        };
    }

    public static string SanitizeRoomName(string? value)
    {
        return SanitizeText(value, MaxRoomNameLength);
    }

    public static string SanitizePlayerDisplayName(string? value)
    {
        return SanitizeText(value, MaxPlayerDisplayNameLength);
    }

    public static string SanitizeRoomPassword(string? value)
    {
        return SanitizeText(value, MaxRoomPasswordLength);
    }

    private static string SanitizeText(string? value, int maxLength)
    {
        string trimmed = string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
        return trimmed.Length <= maxLength
            ? trimmed
            : trimmed[..maxLength];
    }
}

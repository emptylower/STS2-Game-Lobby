using System.Net.Http;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Sts2LanConnect.Scripts;

internal sealed class ServerListEntry
{
    public string Address { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string Source { get; set; } = "unknown"; // cache | cf | seed
    public bool IsFavorite { get; set; }
    public PingBucket Bucket { get; set; } = PingBucket.Unreachable;
    public int? PingMs { get; set; }
    public bool IsPinned { get; set; }
    public bool SupportsModSyncV051Plus { get; set; }
    public ServerVersionInfo Version { get; set; } = ServerVersionInfo.Unknown;
    public ServerProbeState ProbeState { get; set; } = ServerProbeState.Pending;

    // Live metrics from `/peers/metrics`, populated by PingAllAsync after the
    // initial pre-warmed gather. All nullable — older v0.2/v0.3 nodes don't
    // expose this endpoint and the picker must render gracefully without it.
    public bool Enriched { get; set; }
    public int? Rooms { get; set; }
    public double? CurrentBandwidthMbps { get; set; }
    public double? BandwidthCapacityMbps { get; set; }
    public double? ResolvedCapacityMbps { get; set; }
    public double? BandwidthUtilizationRatio { get; set; }
    public string CapacitySource { get; set; } = "unknown";
    public bool CreateRoomGuardApplies { get; set; }
    public string CreateRoomGuardStatus { get; set; } = "allow";
}

internal sealed class ServerListMergeResult
{
    public bool Changed { get; set; }
    public List<ServerListEntry> AddedEntries { get; } = new();
}

internal static class LanConnectServerListBootstrap
{
    public const string FeaturedServerAddress = "http://101.35.217.99:8788";

    public static List<ServerListEntry> GatherInitialCandidates()
    {
        var cache = LanConnectKnownPeersCache.Load();
        var cleaned = LanConnectKnownPeersCache.Cleanup(cache, DateTime.UtcNow);
        LanConnectKnownPeersCache.Save(cleaned);

        var byAddr = new Dictionary<string, ServerListEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var cachedPeer in cleaned)
        {
            if (string.IsNullOrWhiteSpace(cachedPeer.Address))
            {
                continue;
            }

            byAddr[NormalizeAddress(cachedPeer.Address)] = new ServerListEntry
            {
                Address = cachedPeer.Address,
                DisplayName = cachedPeer.DisplayName,
                Source = "cache",
                IsFavorite = cachedPeer.IsFavorite,
            };
        }

        foreach (var seedAddress in LanConnectLobbyEndpointDefaults.GetSeedPeers())
        {
            if (string.IsNullOrWhiteSpace(seedAddress) || byAddr.ContainsKey(NormalizeAddress(seedAddress)))
            {
                continue;
            }

            byAddr[NormalizeAddress(seedAddress)] = new ServerListEntry
            {
                Address = seedAddress,
                Source = "seed",
            };
        }

        List<ServerListEntry> entries = byAddr.Values.ToList();
        EnsureFeaturedServer(entries);
        return entries;
    }

    public static async Task<List<ServerListEntry>> GatherCloudflareCandidatesAsync(CancellationToken ct = default)
    {
        var cfList = await LanConnectCfDiscoveryClient.GetServersAsync(
            LanConnectLobbyEndpointDefaults.GetCfDiscoveryBaseUrl(),
            ct);

        var byAddr = new Dictionary<string, ServerListEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var cfEntry in cfList)
        {
            if (string.IsNullOrWhiteSpace(cfEntry.Address) || byAddr.ContainsKey(NormalizeAddress(cfEntry.Address)))
            {
                continue;
            }

            byAddr[NormalizeAddress(cfEntry.Address)] = new ServerListEntry
            {
                Address = cfEntry.Address,
                DisplayName = cfEntry.DisplayName,
                Source = "cf",
            };
        }

        return byAddr.Values.ToList();
    }

    public static ServerListMergeResult MergeDiscoveredEntries(List<ServerListEntry> currentEntries, IEnumerable<ServerListEntry> discoveredEntries)
    {
        var result = new ServerListMergeResult();
        var byAddr = new Dictionary<string, ServerListEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var currentEntry in currentEntries)
        {
            if (!string.IsNullOrWhiteSpace(currentEntry.Address))
            {
                byAddr[NormalizeAddress(currentEntry.Address)] = currentEntry;
            }
        }

        foreach (var incomingEntry in discoveredEntries)
        {
            if (string.IsNullOrWhiteSpace(incomingEntry.Address))
            {
                continue;
            }

            string addressKey = NormalizeAddress(incomingEntry.Address);
            if (!byAddr.TryGetValue(addressKey, out var existingEntry))
            {
                currentEntries.Add(incomingEntry);
                byAddr[addressKey] = incomingEntry;
                result.AddedEntries.Add(incomingEntry);
                result.Changed = true;
                continue;
            }

            if (MergeEntry(existingEntry, incomingEntry))
            {
                result.Changed = true;
            }
        }

        EnsureFeaturedServer(currentEntries);

        return result;
    }

    public static async Task PingAllAsync(IEnumerable<ServerListEntry> entries, CancellationToken ct = default,
        Action<ServerListEntry>? onUpdate = null)
    {
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(2)
        };
        await Task.WhenAll(entries.Where(e => !string.IsNullOrWhiteSpace(e.Address))
            .Select(e => EnrichAsync(e, client, ct, onUpdate)));
    }

    internal static async Task EnrichAsync(ServerListEntry entry, HttpClient client, CancellationToken ct,
        Action<ServerListEntry>? onUpdate)
    {
        // One lazy legacy response serves version detection and the first latency sample.
        var legacy = new Lazy<Task<(int? Ms, string? Body)>>(
            () => LanConnectPeerMetricsClient.ReadLegacyProbeAsync(client, entry.Address, ct));
        bool namedByMetrics = false;
        void PublishPing(PeerProbeResult result)
        {
            if (ct.IsCancellationRequested) return;
            entry.PingMs = result.Ms >= 0 ? result.Ms : null;
            entry.Bucket = result.Bucket;
            entry.ProbeState = result.Ms >= 0 ? ServerProbeState.Reachable : ServerProbeState.Unreachable;
            if (!namedByMetrics && !string.IsNullOrWhiteSpace(result.DisplayName))
                entry.DisplayName = result.DisplayName;
            onUpdate?.Invoke(entry);
        }

        void PublishMetrics(PeerMetricsResponse metrics)
        {
            if (ct.IsCancellationRequested) return;
            namedByMetrics = !string.IsNullOrWhiteSpace(metrics.DisplayName);
            ApplyMetrics(entry, metrics);
            onUpdate?.Invoke(entry);
        }

        async Task Ping()
        {
            var result = await LanConnectPeerPing.ProbeAsync(entry.Address, client, ct, PublishPing, legacy);
            PublishPing(result);
        }

        async Task Snapshot()
        {
            var snapshot = await LanConnectPeerMetricsClient.FetchSnapshotAsync(
                entry.Address, client, ct, PublishMetrics, legacy);
            if (ct.IsCancellationRequested) return;
            entry.Version = snapshot.Version;
            if (snapshot.Metrics != null) ApplyMetrics(entry, snapshot.Metrics);
            onUpdate?.Invoke(entry);
        }

        await Task.WhenAll(Ping(), Snapshot());
        if (ct.IsCancellationRequested) return;
        entry.Enriched = true;
        onUpdate?.Invoke(entry);
    }

    internal static void EnsureFeaturedServer(List<ServerListEntry> entries)
    {
        List<ServerListEntry> matches = entries
            .Where(entry => IsFeaturedAddress(entry.Address))
            .ToList();
        ServerListEntry featured;
        if (matches.Count == 0)
        {
            featured = new ServerListEntry
            {
                Address = FeaturedServerAddress,
                Source = "featured",
            };
            entries.Add(featured);
        }
        else
        {
            featured = matches[0];
            foreach (ServerListEntry duplicate in matches.Skip(1)) entries.Remove(duplicate);
        }

        featured.Address = FeaturedServerAddress;
        featured.IsPinned = true;
    }

    // Full ranking (plan §3): pinned first, then reachability (Reachable above
    // Pending/Unreachable), then version tier descending by (Major, Minor)
    // with Unknown below every known tier, then exact ping milliseconds
    // ascending (reachable group only — the unreachable group ties on this
    // key and falls through to address), then address for determinism.
    internal static IOrderedEnumerable<ServerListEntry> OrderForDisplay(IEnumerable<ServerListEntry> entries) =>
        entries
            .OrderByDescending(entry => entry.IsPinned)
            .ThenBy(entry => entry.ProbeState == ServerProbeState.Reachable ? 0 : 1)
            .ThenByDescending(entry => entry.Version.Source != ServerVersionSource.Unknown ? 1 : 0)
            .ThenByDescending(entry => entry.Version.Major)
            .ThenByDescending(entry => entry.Version.Minor)
            .ThenBy(entry => entry.ProbeState == ServerProbeState.Reachable ? (entry.PingMs ?? int.MaxValue) : 0)
            .ThenBy(entry => entry.Address, StringComparer.OrdinalIgnoreCase);

    internal static void ApplyMetrics(ServerListEntry entry, PeerMetricsResponse metrics)
    {
        entry.Rooms = metrics.Rooms;
        entry.CurrentBandwidthMbps = metrics.CurrentBandwidthMbps;
        entry.BandwidthCapacityMbps = metrics.BandwidthCapacityMbps;
        entry.ResolvedCapacityMbps = metrics.ResolvedCapacityMbps;
        entry.BandwidthUtilizationRatio = metrics.BandwidthUtilizationRatio;
        entry.CapacitySource = metrics.CapacitySource;
        entry.CreateRoomGuardApplies = metrics.CreateRoomGuardApplies;
        entry.CreateRoomGuardStatus = metrics.CreateRoomGuardStatus;
        entry.SupportsModSyncV051Plus = metrics.ModSyncEnabled &&
                                               metrics.ModSyncProtocolVersion >= LanConnectModSyncCapabilities.ProtocolVersion;
        if (!string.IsNullOrWhiteSpace(metrics.DisplayName)) entry.DisplayName = metrics.DisplayName;
    }

    private static bool IsFeaturedAddress(string address) =>
        string.Equals(NormalizeAddress(address), NormalizeAddress(FeaturedServerAddress), StringComparison.OrdinalIgnoreCase);

    internal static string NormalizeAddress(string address) => address.Trim().TrimEnd('/');

    private static bool MergeEntry(ServerListEntry target, ServerListEntry incoming)
    {
        bool changed = false;

        if (string.Equals(target.Source, "seed", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(incoming.Source, "cf", StringComparison.OrdinalIgnoreCase))
        {
            target.Source = incoming.Source;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(target.DisplayName) && !string.IsNullOrWhiteSpace(incoming.DisplayName))
        {
            target.DisplayName = incoming.DisplayName;
            changed = true;
        }

        return changed;
    }
}

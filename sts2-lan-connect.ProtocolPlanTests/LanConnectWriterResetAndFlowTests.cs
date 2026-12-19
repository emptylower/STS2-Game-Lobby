using System.Reflection;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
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

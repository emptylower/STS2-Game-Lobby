using System.Reflection;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using Sts2LanConnect.Scripts;

namespace Sts2LanConnect.ProtocolPlanTests;

public sealed class LanConnectGame0115CompatibilityTests
{
    [Fact]
    public void Production_model_port_previews_normal_single_upgrade_and_multi_upgrade_cards_without_mutating_canonical_models()
    {
        LanConnectTestModelDb.EnsureRegistered(typeof(StrikeIronclad), typeof(DingyDagger));
        LanConnectProductionModelDbPort port = new();

        CardModel canonicalStrike = ModelDb.Card<StrikeIronclad>();
        Assert.Equal(0, canonicalStrike.CurrentUpgradeLevel);
        Assert.Equal(1, port.GetSupportedCardUpgradeLevel(canonicalStrike));

        // Normal (unupgraded) preview copy
        CardModel strike0 = Assert.IsAssignableFrom<CardModel>(port.CreateCardPreviewCopy(canonicalStrike, 0));
        Assert.NotSame(canonicalStrike, strike0);
        Assert.Equal(0, strike0.CurrentUpgradeLevel);
        Assert.False(strike0.IsUpgraded);
        Assert.Equal(0, canonicalStrike.CurrentUpgradeLevel);

        // Single-level upgraded preview copy
        CardModel strike1 = Assert.IsAssignableFrom<CardModel>(port.CreateCardPreviewCopy(canonicalStrike, 1));
        Assert.NotSame(canonicalStrike, strike1);
        Assert.Equal(1, strike1.CurrentUpgradeLevel);
        Assert.True(strike1.IsUpgraded);
        Assert.Equal(0, canonicalStrike.CurrentUpgradeLevel);

        // Multi-level upgraded preview copy (DingyDagger supports multi-level upgrades)
        CardModel canonicalDagger = ModelDb.Card<DingyDagger>();
        Assert.True(port.GetSupportedCardUpgradeLevel(canonicalDagger) > 1);
        CardModel dagger3 = Assert.IsAssignableFrom<CardModel>(port.CreateCardPreviewCopy(canonicalDagger, 3));
        Assert.NotSame(canonicalDagger, dagger3);
        Assert.Equal(3, dagger3.CurrentUpgradeLevel);
        Assert.True(dagger3.IsUpgraded);
        Assert.Equal(0, canonicalDagger.CurrentUpgradeLevel);
    }

    [Fact]
    public void Production_RunHistoryUtilities_resolves_current_game_signature_dynamically()
    {
        MethodInfo resolved = LanConnectMultiplayerSaveCompatibility.ResolveRunHistoryEntryMethod(
            typeof(RunHistoryUtilities),
            typeof(SerializableRun),
            typeof(PlatformType),
            out bool requiresDreadStreak);

        Assert.Equal("CreateRunHistoryEntry", resolved.Name);
        int expectedParamCount = requiresDreadStreak ? 5 : 4;
        Assert.Equal(expectedParamCount, resolved.GetParameters().Length);
    }
}

using Sts2LanConnect.Scripts;

namespace Sts2LanConnect.Tests.Lobby.Chat;

public sealed class LanConnectCardUpgradeCompatibilityTests
{
    [Fact]
    public void Invokes_legacy_parameterless_UpgradeInternal_across_multiple_upgrade_levels()
    {
        LegacyCard card = new();

        for (int i = 0; i < 3; i++)
        {
            LanConnectCardUpgradeCompatibility.InvokeUpgradeInternal(card);
        }

        Assert.Equal(3, card.UpgradeCalls);
    }

    [Fact]
    public void Invokes_game_0114_0115_UpgradeInternal_with_silent_false_across_multiple_upgrade_levels()
    {
        ModernDerivedCard card = new();

        for (int i = 0; i < 3; i++)
        {
            LanConnectCardUpgradeCompatibility.InvokeUpgradeInternal(card);
        }

        Assert.Equal(3, card.SilentFlags.Count);
        Assert.All(card.SilentFlags, static flag => Assert.False(flag));
    }

    [Fact]
    public void Unwraps_inner_exception_thrown_inside_UpgradeInternal()
    {
        ThrowingCard card = new();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            LanConnectCardUpgradeCompatibility.InvokeUpgradeInternal(card));
        Assert.Equal("upgrade boom", ex.Message);
    }

    [Fact]
    public void Missing_UpgradeInternal_throws_MissingMethodException_and_resolver_degrades_cleanly()
    {
        Assert.Throws<MissingMethodException>(() =>
            LanConnectCardUpgradeCompatibility.InvokeUpgradeInternal(new MissingUpgradeCard()));
    }

    private sealed class LegacyCard
    {
        public int UpgradeCalls { get; private set; }

        public void UpgradeInternal() => UpgradeCalls++;
    }

    private abstract class ModernBaseCard
    {
        public List<bool> SilentFlags { get; } = [];

        public void UpgradeInternal(bool silent = false) => SilentFlags.Add(silent);
    }

    private sealed class ModernDerivedCard : ModernBaseCard
    {
    }

    private sealed class ThrowingCard
    {
        public void UpgradeInternal(bool silent = false) => throw new InvalidOperationException("upgrade boom");
    }

    private sealed class MissingUpgradeCard
    {
    }
}

using Sts2LanConnect.Scripts;

namespace Sts2LanConnect.Tests.Lobby;

public sealed class ChatRowPlanTests
{
    [Fact]
    public void Append_preserves_all_existing_rows()
    {
        var plan = ChatRowPlan.Build(["a", "b"], ["a", "b", "c"]);
        Assert.Equal(new[] { 0, 1, -1 }, plan.Source);
        Assert.Empty(plan.Removed);
    }

    [Fact]
    public void Eviction_and_reorder_keep_surviving_rows()
    {
        var plan = ChatRowPlan.Build(["a", "b", "c"], ["c", "b", "d"]);
        Assert.Equal(new[] { 2, 1, -1 }, plan.Source);
        Assert.Equal(0, Assert.Single(plan.Removed));
    }

    [Fact]
    public void Changed_delivery_replaces_only_the_affected_row()
    {
        var plan = ChatRowPlan.Build(["failed", "ok"], ["retried", "ok"]);
        Assert.Equal(new[] { -1, 1 }, plan.Source);
        Assert.Equal(0, Assert.Single(plan.Removed));
    }

    [Fact]
    public void Equal_rows_are_consumed_once_each()
    {
        var plan = ChatRowPlan.Build(["x", "a", "a"], ["a", "a", "a"]);
        Assert.Equal(new[] { 1, 2, -1 }, plan.Source);
        Assert.Equal(0, Assert.Single(plan.Removed));
    }
}

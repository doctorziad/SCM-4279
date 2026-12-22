extern alias CreditsSvc;

using CreditsSvc::CreditsService.Models;
using CreditsSvc::CreditsService.Services;
using Xunit;

namespace Scm4279.Tests;

public sealed class CreditsStoreTests
{
    [Fact]
    public void SeedCapacities_MatchAssignmentParameters()
    {
        var store = CreditsStore.FromAssignmentConfig();

        Assert.Equal((1, 1, 4), (store.MinQuantity, store.MinDays, store.MaxDays));
        Assert.Equal(4299, store.GetAvailability("4279-R1")?.TotalCapacity);
        Assert.Equal(4299, store.GetAvailability("4279-R1")?.RemainingCapacity);
        Assert.Equal(4304, store.GetAvailability("4279-R2")?.TotalCapacity);
        Assert.Equal(4304, store.GetAvailability("4279-R2")?.RemainingCapacity);
        Assert.Equal(4309, store.GetAvailability("4279-R3")?.TotalCapacity);
        Assert.Equal(4309, store.GetAvailability("4279-R3")?.RemainingCapacity);
        Assert.Null(store.GetAvailability("4279-UNKNOWN"));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(-3, 2)]
    [InlineData(1, 0)]
    [InlineData(1, 5)]
    [InlineData(2, -1)]
    public void ReserveCredits_RejectsInvalidQuantityOrDays_WithoutChangingState(int quantity, int days)
    {
        var store = new CreditsStore();

        var result = store.ReserveCredits("tx-invalid", "4279-R1", quantity, days);

        Assert.False(result.Success);
        Assert.Equal(CreditErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Equal(0, store.GetAvailability("4279-R1")!.ReservedCredits);
        Assert.Equal(4299, store.GetAvailability("4279-R1")!.RemainingCapacity);
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(5, 4, 20)]
    public void ReserveCredits_AcceptsInclusiveDayBoundaries_AndCalculatesCost(int quantity, int days, int expectedCost)
    {
        var store = new CreditsStore();

        var result = store.ReserveCredits($"tx-{quantity}-{days}", "4279-R1", quantity, days);

        Assert.True(result.Success);
        Assert.Equal(expectedCost, result.NewCost);
        Assert.Equal(4299 - expectedCost, result.RemainingCapacity);
    }

    [Fact]
    public void ReserveCredits_InsufficientCapacity_LeavesStateUnchanged()
    {
        var store = new CreditsStore();

        var ok = store.ReserveCredits("tx-base", "4279-R1", 10, 2); // 20
        Assert.True(ok.Success);

        var fail = store.ReserveCredits("tx-too-big", "4279-R1", 2000, 3); // 6000 > 4279
        Assert.False(fail.Success);
        Assert.Equal(CreditErrorCode.ResourceExhausted, fail.ErrorCode);
        Assert.Equal(20, store.GetAvailability("4279-R1")!.ReservedCredits);
        Assert.Equal(4279, store.GetAvailability("4279-R1")!.RemainingCapacity);
    }

    [Fact]
    public void AdjustCredits_AppliesDelta_AndRejectsInsufficientCapacityWithoutMutation()
    {
        var store = new CreditsStore();

        var reserve = store.ReserveCredits("tx-adj", "4279-R2", 10, 2); // 20
        Assert.True(reserve.Success);
        Assert.Equal(4284, reserve.RemainingCapacity);

        var increase = store.AdjustCredits("tx-adj", "4279-R2", 15, 2); // 30, delta = +10
        Assert.True(increase.Success);
        Assert.Equal(20, increase.OldCost);
        Assert.Equal(30, increase.NewCost);
        Assert.Equal(10, increase.Delta);
        Assert.Equal(4274, increase.RemainingCapacity);

        var decrease = store.AdjustCredits("tx-adj", "4279-R2", 5, 1); // 5, delta = -25
        Assert.True(decrease.Success);
        Assert.Equal(30, decrease.OldCost);
        Assert.Equal(5, decrease.NewCost);
        Assert.Equal(-25, decrease.Delta);
        Assert.Equal(4299, decrease.RemainingCapacity);

        var overflow = store.AdjustCredits("tx-adj", "4279-R2", 2000, 4); // 8000 > 4304
        Assert.False(overflow.Success);
        Assert.Equal(CreditErrorCode.ResourceExhausted, overflow.ErrorCode);
        Assert.Equal(5, store.GetAvailability("4279-R2")!.ReservedCredits);
        Assert.Equal(4299, store.GetAvailability("4279-R2")!.RemainingCapacity);
    }

    [Fact]
    public void ReleaseCredits_DuplicateReleaseRejected_WithoutAlteringCapacity()
    {
        var store = new CreditsStore();

        var reserve = store.ReserveCredits("tx-dup", "4279-R3", 4, 3); // 12
        Assert.True(reserve.Success);
        Assert.Equal(4297, store.GetAvailability("4279-R3")!.RemainingCapacity);

        var firstRelease = store.ReleaseCredits("tx-dup", "4279-R3");
        Assert.True(firstRelease.Success);
        Assert.Equal(4309, firstRelease.RemainingCapacity);

        var secondRelease = store.ReleaseCredits("tx-dup", "4279-R3");
        Assert.False(secondRelease.Success);
        Assert.Equal(CreditErrorCode.AlreadyExists, secondRelease.ErrorCode);
        Assert.Equal(0, store.GetAvailability("4279-R3")!.ReservedCredits);
        Assert.Equal(4309, store.GetAvailability("4279-R3")!.RemainingCapacity);
    }

    [Fact]
    public void ResetStore_RestoresAllSeedCapacitiesAndClearsReleasedIds()
    {
        var store = new CreditsStore();
        store.ReserveCredits("tx-reset", "4279-R1", 5, 2);
        store.ReleaseCredits("tx-reset", "4279-R1");

        var reset = store.ResetStore();

        Assert.Equal(3, reset.Count);
        Assert.Equal(4299, store.GetAvailability("4279-R1")!.RemainingCapacity);
        Assert.Equal(4304, store.GetAvailability("4279-R2")!.RemainingCapacity);
        Assert.Equal(4309, store.GetAvailability("4279-R3")!.RemainingCapacity);

        // After reset, the transaction ID can be reserved again.
        var reReserve = store.ReserveCredits("tx-reset", "4279-R1", 2, 1);
        Assert.True(reReserve.Success);
    }
}

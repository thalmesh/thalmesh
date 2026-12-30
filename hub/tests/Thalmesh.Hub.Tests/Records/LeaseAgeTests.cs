using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>How old a stored lease counts, with every time set by the test (contract 3.3).</summary>
public sealed class LeaseAgeTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private readonly FakeTimeProvider clock = new(DateTimeOffset.UnixEpoch.AddYears(60));

    [Fact]
    public void ACopiedLeaseCountsFromItsRenewalLessTheAllowedClockDifference()
    {
        Assert.Equal(9 * Minute, Age("dispatcher", renewedAgo: 11 * Minute, storedAgo: TimeSpan.Zero));
        Assert.Equal(TimeSpan.Zero, Age("hub", renewedAgo: 11 * Minute, storedAgo: TimeSpan.Zero)); // the hubs' own role: as before
    }

    // The holder's clock is almost 2 minutes slow, which a hub accepts. It counts its 10 minutes by that clock, so the
    // hub must not end the lease earlier.
    [Fact]
    public void ALeaseOfAHolderWithASlowClockDoesNotEndEarly() =>
        Assert.Equal(9 * Minute, Age("dispatcher", renewedAgo: (9 * Minute) + TimeSpan.FromSeconds(119), storedAgo: 9 * Minute));

    // Hub and holder on one machine whose clock was two hours ahead and is right again: both times lie ahead.
    [Theory]
    [InlineData("hub")]
    [InlineData("dispatcher")]
    public void ALeaseStoredInTheFutureCountsFromTheFirstLook(string role)
    {
        var age = new LeaseAge(clock);
        var (record, lease) = Lease(role, clock.GetUtcNow().AddHours(2));
        var storedAt = clock.GetUtcNow().AddHours(2);
        Assert.Equal(TimeSpan.Zero, age.Of(record, lease, storedAt));
        clock.Advance(10 * Minute);
        Assert.Equal(10 * Minute, age.Of(record, lease, storedAt));

        var (renewed, next) = Lease(role, clock.GetUtcNow().AddHours(2)); // another record: a new first look
        Assert.Equal(TimeSpan.Zero, age.Of(renewed, next, storedAt));
    }

    private static (SignedRecord Record, LeaseRecord Lease) Lease(string role, DateTimeOffset renewedAt)
    {
        var l = new LeaseRecord { Role = role, HolderNode = "node-a", Epoch = 1, RenewedAtUnixMs = renewedAt.ToUnixTimeMilliseconds() };
        return (new SignedRecord { Type = RecordType.Lease, Record = l.ToByteString(), Signature = new Signature() }, l);
    }

    private TimeSpan Age(string role, TimeSpan renewedAgo, TimeSpan storedAgo)
    {
        var (record, lease) = Lease(role, clock.GetUtcNow() - renewedAgo);
        return new LeaseAge(clock).Of(record, lease, clock.GetUtcNow() - storedAgo);
    }
}

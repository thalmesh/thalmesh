using System.Runtime.Versioning;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Roster;

namespace Thalmesh.Identity.Tests;

public class EpochTests
{
    private const long Day = 86_400_000;

    private static EpochKeyPair KeyAt(long created, long superseded = 0)
    {
        var key = EpochKeyPair.Generate(created);
        key.SupersededAtUnixMs = superseded;
        return key;
    }

    [Fact]
    public void KeyIsDeletedEightDaysAfterItWasSupersededAndTheNewestNever()
    {
        var old = KeyAt(0, Day);
        var middle = KeyAt(Day, 3 * Day);
        var newest = KeyAt(2 * Day);
        var keys = new[] { newest, old, middle };
        Assert.Empty(EpochRotation.Deletable(keys, 9 * Day - 1));
        Assert.Equal([old.Id], EpochRotation.Deletable(keys, 9 * Day));
        Assert.Equal(new[] { old.Id, middle.Id }.Order(), EpochRotation.Deletable(keys, 11 * Day));
        Assert.Equal(new[] { old.Id, middle.Id }.Order(), EpochRotation.Deletable(keys, 1000 * Day));
    }

    [Fact]
    public void DeletionSaturatesInsteadOfOverflowing()
    {
        var old = KeyAt(0, long.MaxValue - 5);
        var current = KeyAt(Day);
        Assert.Empty(EpochRotation.Deletable([old, current], long.MaxValue));
    }

    [Fact]
    public void AgeSaturatesInsteadOfThrowing()
    {
        Assert.Equal(TimeSpan.MaxValue.Ticks / 10_000 * 10_000, Age(long.MinValue).Ticks);
        Assert.Equal(-TimeSpan.MaxValue.Ticks / 10_000 * 10_000, Age(long.MaxValue).Ticks);
        Assert.Equal(TimeSpan.FromMilliseconds(1_001), Age(-1));
        Assert.Equal(TimeSpan.FromMilliseconds(500), Age(500));
    }

    private static TimeSpan Age(long createdAt) => EpochRotation.Age(new RosterEpochKey("node-a", default, [], createdAt), 1_000);

    [Fact]
    public void KeyWhoseSuccessorWasNeverPublishedIsNotDeleted()
    {
        var old = KeyAt(0);
        var newest = KeyAt(Day);
        Assert.Empty(EpochRotation.Deletable([old, newest], 1000 * Day));
    }

    [Fact]
    public void RotationIsDueWithoutKeysAndWhenTheNewestIsOldEnough()
    {
        Assert.True(EpochRotation.Due([], 0, EpochRotation.NodeInterval));
        var key = KeyAt(1000);
        Assert.False(EpochRotation.Due([key], 1000 + Day - 1, EpochRotation.NodeInterval));
        Assert.True(EpochRotation.Due([key], 1000 + Day, EpochRotation.NodeInterval));
        Assert.True(EpochRotation.Due([key], 1000 + 6 * 3_600_000, EpochRotation.AppInterval));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void StoreKeepsKeysTheirCreationAndSupersededTimes()
    {
        using var scratch = new ScratchDir();
        var store = new EpochFileStore(Path.Combine(scratch.Path, "epoch"));
        Assert.Empty(store.List().Keys);
        var key = KeyAt(1_700_000_000_123);
        store.Save(key);
        var listed = Assert.Single(store.List().Keys);
        Assert.Equal(key.Id, listed.Id);
        Assert.Equal(1_700_000_000_123, listed.CreatedAtUnixMs);
        Assert.Equal(0, listed.SupersededAtUnixMs);
        Assert.Equal(key.Scalar(), listed.Scalar());
        store.MarkSuperseded(key.Id, 1_700_000_999_000);
        Assert.Equal(1_700_000_999_000, Assert.Single(store.List().Keys).SupersededAtUnixMs);
        Assert.True(store.TryGet(key.Id, out _));
        store.Delete(key.Id);
        Assert.False(store.TryGet(key.Id, out _));
        Assert.Empty(store.List().Keys);
        Assert.Empty(Directory.GetFiles(Path.Combine(scratch.Path, "epoch")));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AnUnreadableKeyFileIsReportedAndDoesNotStopTheList()
    {
        using var scratch = new ScratchDir();
        var store = new EpochFileStore(scratch.Path);
        var good = KeyAt(1000);
        store.Save(good);
        File.WriteAllText(Path.Combine(scratch.Path, new string('a', 32) + ".key"), "garbage");
        File.WriteAllText(Path.Combine(scratch.Path, "not-an-id.key"), "garbage");
        var (keys, unreadable) = store.List();
        Assert.Equal(good.Id, Assert.Single(keys).Id);
        Assert.Equal(2, unreadable.Count);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void RotateGeneratesPublishesSupersedesAndDeletes()
    {
        using var scratch = new ScratchDir();
        using var signer = Keys.IdentityPrivateKey.Generate();
        var store = new EpochFileStore(scratch.Path);
        var publisher = new RecordingPublisher();
        var first = EpochRotation.Rotate(store, signer, "scope-a", "node-a", publisher, 0, EpochRotation.NodeInterval);
        Assert.Single(store.List().Keys);

        var same = EpochRotation.Rotate(store, signer, "scope-a", "node-a", publisher, Day / 2, EpochRotation.NodeInterval);
        Assert.Equal(first.Current.Id, same.Current.Id);
        Assert.Equal(2, publisher.Published.Count);

        var second = EpochRotation.Rotate(store, signer, "scope-a", "node-a", publisher, Day, EpochRotation.NodeInterval);
        Assert.NotEqual(first.Current.Id, second.Current.Id);
        Assert.Empty(second.Deleted);
        Assert.Equal(Day, store.List().Keys.Single(k => k.Id == first.Current.Id).SupersededAtUnixMs);

        var later = EpochRotation.Rotate(store, signer, "scope-a", "node-a", publisher, Day + 8 * Day, EpochRotation.NodeInterval);
        Assert.Equal(first.Current.Id, Assert.Single(later.Deleted));
        Assert.DoesNotContain(store.List().Keys, k => k.Id == first.Current.Id);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AFailedPublishLeavesOlderKeysUnmarkedAndTheNewKeyOnDisk()
    {
        using var scratch = new ScratchDir();
        using var signer = Keys.IdentityPrivateKey.Generate();
        var store = new EpochFileStore(scratch.Path);
        var old = KeyAt(0);
        store.Save(old);
        var failing = new RecordingPublisher { Fail = true };
        Assert.Throws<IOException>(() => EpochRotation.Rotate(store, signer, "scope-a", "node-a", failing, 2 * Day, EpochRotation.NodeInterval));
        var keys = store.List().Keys;
        Assert.Equal(2, keys.Count);
        Assert.All(keys, k => Assert.Equal(0, k.SupersededAtUnixMs));
        Assert.Empty(EpochRotation.Deletable(keys, 1000 * Day));
    }
}

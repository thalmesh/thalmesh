namespace Thalmesh.Hub.Tests.Records;

/// <summary>A clock whose reads wait until released, to hold an evaluation open while a test looks around it.</summary>
internal sealed class GateClock : TimeProvider, IDisposable
{
    private int reads;

    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ManualResetEventSlim Release { get; } = new();

    public int Reads => Volatile.Read(ref reads);

    public override DateTimeOffset GetUtcNow()
    {
        Interlocked.Increment(ref reads);
        Entered.TrySetResult();
        Release.Wait(TimeSpan.FromSeconds(30));
        return DateTimeOffset.UtcNow;
    }

    public void Dispose() => Release.Dispose();
}

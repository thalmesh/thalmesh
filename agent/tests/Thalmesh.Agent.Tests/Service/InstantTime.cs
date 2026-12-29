namespace Thalmesh.Agent.Tests.Service;

/// <summary>A clock whose delays end at once; it adds up how long was waited for.</summary>
public sealed class InstantTime : TimeProvider
{
    public TimeSpan Waited { get; private set; }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Waited += dueTime;
        return base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }
}

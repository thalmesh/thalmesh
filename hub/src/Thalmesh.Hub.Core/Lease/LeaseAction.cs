namespace Thalmesh.Hub.Lease;

/// <summary>The hub role actions.</summary>
public enum LeaseAction
{
    /// <summary>Not the holder and not taking over: serve as a warm hub.</summary>
    StandBy,

    /// <summary>The holder: renew at the same epoch, on every reachable hub.</summary>
    Renew,

    /// <summary>Take the role with a higher epoch, on every reachable hub.</summary>
    TakeOver,

    /// <summary>This hub acted as holder but another holds a higher (or equal, better-ranked) epoch: stop acting at once.</summary>
    Fence,
}

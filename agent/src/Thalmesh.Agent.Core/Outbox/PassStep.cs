namespace Thalmesh.Agent.Outbox;

/// <summary>What a pass does with the next entry of a lane.</summary>
internal enum PassStep
{
    /// <summary>Nothing due; look at the lane's next entry.</summary>
    Next,

    /// <summary>The entry waits (retry or kick turn); the lane waits behind it.</summary>
    Hold,

    /// <summary>First publish.</summary>
    Send,

    /// <summary>A resend.</summary>
    Resend,
}

namespace Thalmesh.Identity.Seal;

/// <summary>Names the receiver rule (envelope.proto) an envelope breaks.</summary>
public sealed class ReceiverRuleException(int rule, string message) : Exception($"receiver rule {rule}: {message}")
{
    /// <summary>The rule number.</summary>
    public int Rule { get; } = rule;
}

using Thalmesh.Messaging.Rules;

namespace Thalmesh.Agent.Receive;

/// <summary>The next step at the head of an ordered lane: deliver the Body filed under Key, or record a skipped run.</summary>
internal sealed record ReadyStep(ulong Seq, string? Key, SeqRange? Skip);

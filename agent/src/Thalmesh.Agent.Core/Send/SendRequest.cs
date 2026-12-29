using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Send;

/// <summary>
/// A local client's send: the scope and kind tokens of the subject it used (local.v1.out.{scope}.{kind}), the
/// Body it sent, and its optional Thalmesh-Idempotency-Key header.
/// </summary>
public sealed record SendRequest(string Scope, string Kind, Body Body, string? IdempotencyKey = null);

namespace Thalmesh.Identity.Wire;

/// <summary>
/// The fields of one protobuf message that hold text, and the nested messages that hold more. Written by
/// hand from the .proto files of thalmesh-messaging; see <see cref="WireSchemas"/>.
/// </summary>
/// <param name="Strings">Field numbers of the message's string fields (repeated or not).</param>
/// <param name="Nested">Field numbers of nested message fields, with their schemas.</param>
internal sealed record WireSchema(int[] Strings, params (int Field, WireSchema Schema)[] Nested);

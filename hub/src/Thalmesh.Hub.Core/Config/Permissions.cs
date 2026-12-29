namespace Thalmesh.Hub.Config;

/// <summary>One user's generated permissions: everything not listed is denied.</summary>
public sealed record Permissions(IReadOnlyList<string> Publish, IReadOnlyList<string> Subscribe);

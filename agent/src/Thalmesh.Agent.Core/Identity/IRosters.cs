namespace Thalmesh.Agent.Identity;

/// <summary>The rosters of the scopes this node is enrolled in.</summary>
public interface IRosters
{
    /// <summary>The roster of scope, or null when this node is not enrolled there.</summary>
    IScopeRoster? For(string scope);
}

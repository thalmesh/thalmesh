namespace Thalmesh.Hub.Service;

/// <summary>Checks a config file the way the server would load it, before the server is asked to.</summary>
public interface IConfigChecker
{
    /// <summary>Throws when the server would refuse the config at path.</summary>
    Task CheckAsync(string path, CancellationToken ct = default);
}

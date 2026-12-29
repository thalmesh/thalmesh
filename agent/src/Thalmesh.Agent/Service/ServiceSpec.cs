namespace Thalmesh.Agent.Host.Service;

/// <summary>
/// What the installed services run: the agent's own executable with its config file, and the node's nats-server with
/// the config render-config wrote into the state folder.
/// </summary>
public sealed record ServiceSpec(string Executable, string ConfigFile, string StateDir, string NatsServer, string ServerConfig)
{
    /// <summary>The log folder under the state folder.</summary>
    public string LogDir => Path.Combine(StateDir, "logs");

    /// <summary>
    /// The spec for this process: paths made absolute and checked. A framework-dependent run (the process is the
    /// dotnet host) is refused, because the service would start dotnet without the agent.
    /// </summary>
    public static ServiceSpec Create(string? executable, string configFile, string stateDir, string natsServer, string serverConfig)
    {
        var spec = new ServiceSpec(RefuseFrameworkRun(executable), Path.GetFullPath(configFile), Path.GetFullPath(stateDir), natsServer, serverConfig);
        spec.Check();
        return spec;
    }

    /// <summary>The executable, unless it is unknown or the dotnet host (a framework-dependent run).</summary>
    public static string RefuseFrameworkRun(string? executable)
    {
        if (string.IsNullOrEmpty(executable))
        {
            throw new ServiceException("the path of this executable is not known");
        }

        if (Path.GetFileName(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            throw new ServiceException("this is a framework-dependent run (the process is dotnet); install from the published thalmesh-agent executable");
        }

        return executable;
    }

    /// <summary>Throws unless every path is absolute and free of control characters, so it can go into a plist.</summary>
    public void Check()
    {
        foreach (var path in new[] { Executable, ConfigFile, StateDir, NatsServer, ServerConfig })
        {
            if (path.Any(char.IsControl))
            {
                throw new ServiceException("a path holds a control character");
            }

            if (!path.StartsWith('/'))
            {
                throw new ServiceException(path + " is not an absolute path");
            }
        }
    }
}

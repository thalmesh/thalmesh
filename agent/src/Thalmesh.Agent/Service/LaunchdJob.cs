namespace Thalmesh.Agent.Host.Service;

/// <summary>One per-user LaunchAgent: its label (also the plist's name), its argv and where its output goes.</summary>
/// <param name="Label">The launchd label.</param>
/// <param name="Name">The short name in status lines and log file names.</param>
/// <param name="Arguments">The program and its arguments, passed as argv, never through a shell.</param>
/// <param name="LogDir">The folder of its .out.log and .err.log files.</param>
public sealed record LaunchdJob(string Label, string Name, IReadOnlyList<string> Arguments, string LogDir)
{
    /// <summary>The agent's label.</summary>
    public const string AgentLabel = "com.thalmesh.agent";

    /// <summary>The node server's label.</summary>
    public const string ServerLabel = "com.thalmesh.nats-server";

    /// <summary>The agent: <c>thalmesh-agent run &lt;config.json&gt;</c>.</summary>
    public static LaunchdJob Agent(ServiceSpec spec) =>
        new(AgentLabel, "agent", [spec.Executable, "run", spec.ConfigFile], spec.LogDir);

    /// <summary>The node's own nats-server: <c>nats-server -c &lt;state&gt;/server/server.conf</c>.</summary>
    public static LaunchdJob Server(ServiceSpec spec) =>
        new(ServerLabel, "nats-server", [spec.NatsServer, "-c", spec.ServerConfig], spec.LogDir);

    /// <summary>The labels of both jobs with their short names, in install order: the server before the agent.</summary>
    public static IReadOnlyList<(string Label, string Name)> All => [(ServerLabel, "nats-server"), (AgentLabel, "agent")];
}

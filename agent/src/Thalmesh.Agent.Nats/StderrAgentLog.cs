using System.Globalization;

namespace Thalmesh.Agent.Nats;

/// <summary>Writes one line per event to stderr (a service manager collects it).</summary>
public sealed class StderrAgentLog : IAgentLog
{
    /// <inheritdoc/>
    public void LoopFailed(string loop, Exception error, TimeSpan retryIn) =>
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:O} loop {loop} failed, retry in {retryIn.TotalSeconds:0}s: {error.GetType().Name}: {error.Message}"));

    /// <inheritdoc/>
    public void Recovered(string loop) =>
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:O} loop {loop} works again"));

    /// <inheritdoc/>
    public void Refused(string what) =>
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:O} refused: {what}"));

    /// <inheritdoc/>
    public void Info(string what) =>
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:O} {what}"));
}

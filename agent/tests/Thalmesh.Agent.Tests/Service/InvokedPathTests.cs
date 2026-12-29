using Thalmesh.Agent.Host.Service;

namespace Thalmesh.Agent.Tests.Service;

/// <summary>The plist keeps the path the agent was started by when it is a symlink, so an upgrade behind it works.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
public sealed class InvokedPathTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("thalmesh-service-test-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public void ALinkToTheRunningFile_IsKept_AlsoWhenRelative()
    {
        var (real, link) = Linked();

        Assert.Equal(link, InvokedPath.Choose(link, real, "/"));
        Assert.Equal(link, InvokedPath.Choose("./bin/thalmesh-agent", real, dir));
    }

    [Theory]
    [InlineData("/no/such/thalmesh-agent")]
    [InlineData("")]
    [InlineData(null)]
    public void AnythingThatIsNotTheRunningFile_FallsBackToTheProcessPath(string? invoked)
    {
        var (real, _) = Linked();

        Assert.Equal(real, InvokedPath.Choose(invoked, real, dir));
    }

    [Fact]
    public void APathWithDotDot_FallsBackToTheProcessPath()
    {
        var (real, _) = Linked();

        Assert.Equal(real, InvokedPath.Choose(Path.Combine(dir, "bin", "..", "bin", "thalmesh-agent"), real, "/"));
    }

    [Fact]
    public void ThisProcess_HasAnInvokedPath()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        Assert.StartsWith("/", InvokedPath.Current());
    }

    private (string Real, string Link) Linked()
    {
        var real = Path.Combine(dir, "Cellar", "1.0", "thalmesh-agent");
        Directory.CreateDirectory(Path.GetDirectoryName(real)!);
        File.WriteAllText(real, "x");
        Directory.CreateDirectory(Path.Combine(dir, "bin"));
        var link = Path.Combine(dir, "bin", "thalmesh-agent");
        File.CreateSymbolicLink(link, Path.Combine("..", "Cellar", "1.0", "thalmesh-agent"));
        return (real, link);
    }
}

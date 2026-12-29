using Thalmesh.Agent.Host.Service;

namespace Thalmesh.Agent.Tests.Service;

public sealed class ProcessRunnerTests
{
    [Fact]
    public async Task ArgumentsArriveAsTheyAre_AndBothStreamsAndTheExitCodeComeBack()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var result = await new ProcessRunner().RunAsync("/bin/sh", ["-c", "printf %s \"$0\"; printf bad >&2; exit 4", "a b\"$(c)"], CancellationToken.None);

        Assert.Equal(new CommandResult(4, "a b\"$(c)", "bad"), result);
    }

    [Fact]
    public async Task AMissingProgram_IsAServiceError()
    {
        await Assert.ThrowsAsync<ServiceException>(() => new ProcessRunner().RunAsync("/no/such/program", [], CancellationToken.None));
    }
}

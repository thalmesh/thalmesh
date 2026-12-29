namespace Thalmesh.Identity.Tests;

/// <summary>A temporary directory removed when disposed.</summary>
internal sealed class ScratchDir : IDisposable
{
    internal ScratchDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "thalmesh-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    internal string Path { get; }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

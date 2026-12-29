using Thalmesh.Hub.Service;
using Thalmesh.Hub.Tests.Nats;

namespace Thalmesh.Hub.Tests.Service;

/// <summary>Seed files turn into the right NKEY credentials.</summary>
public sealed class SeedFileTests
{
    [Fact]
    public void DerivesThePublicKeyOfTheSeed()
    {
        var key = TestKey.Create();
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "# hub service\n" + key.Seed + "\n");
            var auth = SeedFile.Read(path);
            Assert.Equal(key.Public, auth.NKey);
            Assert.Equal(key.Seed, auth.Seed);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RefusesAFileWithoutASeed()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, TestKey.Create().Public + "\n");
            Assert.Throws<InvalidDataException>(() => SeedFile.Read(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

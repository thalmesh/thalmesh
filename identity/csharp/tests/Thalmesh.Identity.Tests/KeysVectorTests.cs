using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Tests;

public class KeysVectorTests
{
    private static readonly System.Text.Json.JsonElement File = VectorFile.Load("keys/keys.json");

    [Fact]
    public void SigningKeysGiveTheirPublicKeyAndKeyId()
    {
        foreach (var vector in File.Items("signing"))
        {
            using var key = IdentityPrivateKey.FromScalar(vector.Bytes("private_scalar"));
            Assert.Equal(vector.Bytes("public_key"), key.PublicKey.ToBytes());
            Assert.Equal(vector.Text("key_id"), key.PublicKey.KeyId.ToString());
        }
    }

    [Fact]
    public void EpochKeysGiveTheirPublicKeyAndId()
    {
        foreach (var vector in File.Items("epoch"))
        {
            var key = EpochKeyPair.FromScalar(vector.Bytes("private_scalar"), 0);
            Assert.Equal(vector.Bytes("public_key"), key.PublicKey());
            Assert.Equal(vector.Text("epoch_key_id"), key.Id.ToString());
        }
    }

    [Fact]
    public void SignaturesVerifyAsTheVectorsSay()
    {
        foreach (var vector in File.Items("signatures"))
        {
            var key = IdentityPublicKey.Parse(vector.Bytes("public_key"));
            var valid = key.Verify(vector.Text("context"), vector.Bytes("message"), vector.Bytes("signature"));
            Assert.True(valid == vector.Flag("valid"), vector.Text("name"));
        }
    }
}

using System.Security.Cryptography;
using System.Text;
using Thalmesh.Identity.Pairing;

namespace Thalmesh.Identity.Tests;

public class HubCaVectorTests
{
    [Fact]
    public void EveryCertificateIsDecidedAsTheOtherLanguagesDecideIt()
    {
        var cases = VectorFile.Load("hubca/hubca.json").Items("cases").ToList();
        Assert.NotEmpty(cases);
        foreach (var vector in cases)
        {
            var pem = Encoding.ASCII.GetBytes(PemEncoding.WriteString("CERTIFICATE", vector.Bytes("der")) + "\n");
            var refused = Record.Exception(() => HubCaPem.Check(pem));
            Assert.True(refused is null or ArgumentException, $"{vector.Text("name")}: {refused}");
            Assert.True(vector.Flag("accept") == (refused is null), vector.Text("name"));
        }
    }
}

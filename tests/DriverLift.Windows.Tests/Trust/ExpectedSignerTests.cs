using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DriverLift.Windows.Trust;

namespace DriverLift.Windows.Tests.Trust;

public sealed class ExpectedSignerTests : IDisposable
{
    private const string WhqlEku = "1.3.6.1.4.1.311.10.3.5";

    private readonly X509Certificate2 _root = SelfSigned("CN=Test Root");

    public void Dispose() => _root.Dispose();

    private ExpectedSigner Policy() =>
        ExpectedSigner.MicrosoftWhql with { RootThumbprints = new HashSet<string>([_root.Thumbprint], StringComparer.OrdinalIgnoreCase) };

    private static X509Certificate2 SelfSigned(string subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    private X509Certificate2 Leaf(string subject, params string[] ekus)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (ekus.Length > 0)
        {
            var oids = new OidCollection();
            foreach (string eku in ekus)
            {
                oids.Add(new Oid(eku));
            }

            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, false));
        }

        return request.Create(_root, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddMonths(1), [1, 2, 3, 4]);
    }

    [Fact]
    public void WhqlSignerWithPinnedRoot_Fits()
    {
        using var leaf = Leaf("CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", WhqlEku);

        Assert.Null(Policy().Mismatch([leaf, _root]));
    }

    [Theory]
    [InlineData("CN=Microsoft Windows Hardware Compatibility Publisher Evil, O=Microsoft Corporation")]
    [InlineData("CN=Microsoft Windows Hardware Compatibility Publisher, O=Evil Corp")]
    [InlineData("CN=Microsoft Windows Hardware Compatibility Publisher, O=Evil Corp, O=Microsoft Corporation")]
    [InlineData("CN=Intel Corporation, O=Intel Corporation")]
    public void OtherSubject_DoesNotFit(string subject)
    {
        using var leaf = Leaf(subject, WhqlEku);

        Assert.NotNull(Policy().Mismatch([leaf, _root]));
    }

    [Fact]
    public void LeafWithoutWhqlUsage_DoesNotFit()
    {
        using var leaf = Leaf("CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation", "1.3.6.1.5.5.7.3.3");

        Assert.NotNull(Policy().Mismatch([leaf, _root]));
    }

    [Fact]
    public void OtherRoot_DoesNotFit()
    {
        using var leaf = Leaf("CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation", WhqlEku);

        Assert.NotNull(ExpectedSigner.MicrosoftWhql.Mismatch([leaf, _root]));
    }

    [Fact]
    public void ChainNotEndingInASelfSignedRoot_DoesNotFit()
    {
        using var leaf = Leaf("CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation", WhqlEku);
        var policy = Policy() with { RootThumbprints = new HashSet<string>([leaf.Thumbprint], StringComparer.OrdinalIgnoreCase) };

        Assert.NotNull(policy.Mismatch([leaf, leaf]));
        Assert.NotNull(policy.Mismatch([leaf]));
    }
}

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DriverLift.Windows.Trust;

/// <summary>
/// Who must have signed a package for a source. WinVerifyTrust only says "some trusted CA vouches for this signer";
/// this pins the signer: exact common name and organization of the leaf, a required extended key usage on the leaf,
/// and the chain's root by thumbprint.
/// </summary>
/// <param name="CommonName">Leaf CN, compared exactly.</param>
/// <param name="Organization">Leaf O, compared exactly.</param>
/// <param name="RequiredEku">OID that must be in the leaf's extended key usage.</param>
/// <param name="RootThumbprints">SHA-1 thumbprints (hex) of the roots the chain may end in.</param>
public sealed record ExpectedSigner(string CommonName, string Organization, string RequiredEku, IReadOnlySet<string> RootThumbprints)
{
    /// <summary>
    /// Microsoft's WHQL signature on driver packages from the Microsoft Update Catalog and Windows Update. Seen live on
    /// the Intel DAL 1.46 package (2026-11-29): leaf "Microsoft Windows Hardware Compatibility Publisher" with EKU
    /// 1.3.6.1.4.1.311.10.3.5 (Windows Hardware Driver Verification), issued by "Microsoft Windows Third Party
    /// Component CA 2012", root "Microsoft Root Certificate Authority 2010". Another root is added only after seeing
    /// it on a real package.
    /// </summary>
    public static ExpectedSigner MicrosoftWhql { get; } = new(
        "Microsoft Windows Hardware Compatibility Publisher",
        "Microsoft Corporation",
        "1.3.6.1.4.1.311.10.3.5",
        new HashSet<string>(["3B1EFD3A66EA28B16697394703A72CA340A05BD5"], StringComparer.OrdinalIgnoreCase));

    /// <summary>Null when <paramref name="chain"/> (leaf first, root last) fits; otherwise why not.</summary>
    public string? Mismatch(IReadOnlyList<X509Certificate2> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        if (chain.Count < 2)
        {
            return "no certificate chain";
        }

        var leaf = chain[0];
        string? cn = Attribute(leaf.SubjectName, "2.5.4.3");
        string? org = Attribute(leaf.SubjectName, "2.5.4.10");
        if (cn != CommonName || org != Organization)
        {
            return $"signed by '{leaf.Subject}', expected CN={CommonName}, O={Organization}";
        }

        bool hasEku = leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>()
            .SelectMany(e => e.EnhancedKeyUsages.Cast<Oid>())
            .Any(o => o.Value == RequiredEku);
        if (!hasEku)
        {
            return $"signer certificate lacks the usage {RequiredEku}";
        }

        var root = chain[^1];
        if (root.SubjectName.RawData.AsSpan().SequenceEqual(root.IssuerName.RawData) is false || !RootThumbprints.Contains(root.Thumbprint))
        {
            return $"chain ends in '{root.Subject}' ({root.Thumbprint}), not in an expected root";
        }

        return null;
    }

    /// <summary>The single value of an attribute in a distinguished name, or null when absent or repeated.</summary>
    private static string? Attribute(X500DistinguishedName name, string oid)
    {
        var values = name.EnumerateRelativeDistinguishedNames()
            .Where(r => !r.HasMultipleElements && r.GetSingleElementType().Value == oid)
            .Select(r => r.GetSingleElementValue())
            .ToList();
        return values.Count == 1 ? values[0] : null;
    }
}

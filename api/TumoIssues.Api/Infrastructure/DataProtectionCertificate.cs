using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;

namespace TumoIssues.Api.Infrastructure;

/// <summary>Encrypts the Data Protection keys with a certificate from configuration.</summary>
public static class DataProtectionCertificate
{
    /// <summary>
    /// Encrypts each key with the PFX in <c>DataProtection:CertificateBase64</c>, opened with
    /// <c>DataProtection:CertificatePassword</c>. The key ring lives in the same database as the GitHub tokens it
    /// encrypts, so a copy of the database alone cannot read them. Without the setting the keys are stored as they are,
    /// which local runs and tests rely on.
    /// </summary>
    public static IDataProtectionBuilder ProtectKeysWithConfiguredCertificate(this IDataProtectionBuilder builder, IConfiguration configuration)
    {
        var pfx = configuration["DataProtection:CertificateBase64"];
        if (string.IsNullOrWhiteSpace(pfx))
            return builder;

        var certificate = X509CertificateLoader.LoadPkcs12(
            Convert.FromBase64String(pfx),
            configuration["DataProtection:CertificatePassword"],
            X509KeyStorageFlags.EphemeralKeySet);
        return builder.ProtectKeysWithCertificate(certificate);
    }
}

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TumoIssues.Api.Tests.Infrastructure;

public sealed class DataProtectionCertificateTests : IClassFixture<ApiFactory>
{
    private const string Purpose = "test";
    private const string Password = "test-pfx-password";

    private readonly ApiFactory _factory;

    public DataProtectionCertificateTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public void Keys_written_with_the_certificate_cannot_be_read_without_it()
    {
        var pfx = CreatePfx();

        string protectedValue;
        using (var withCertificate = WithCertificate(_factory, pfx))
            protectedValue = Protector(withCertificate).Protect("github-token");

        using (var restarted = _factory.StartAgain())
        using (var withoutCertificate = restarted.WithWebHostBuilder(_ => { }))
            Assert.ThrowsAny<CryptographicException>(() => Protector(withoutCertificate).Unprotect(protectedValue));

        using var restartedWithCertificate = _factory.StartAgain();
        using var again = WithCertificate(restartedWithCertificate, pfx);
        Assert.Equal("github-token", Protector(again).Unprotect(protectedValue));
    }

    private static WebApplicationFactory<Program> WithCertificate(ApiFactory factory, string pfx) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataProtection:CertificateBase64", pfx);
            builder.UseSetting("DataProtection:CertificatePassword", Password);
        });

    private static IDataProtector Protector(WebApplicationFactory<Program> host) =>
        host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(Purpose);

    private static string CreatePfx()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=tumo-issues-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return Convert.ToBase64String(certificate.Export(X509ContentType.Pfx, Password));
    }
}

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;

namespace NewDay.Host.Identity;

/// <summary>
/// The token service's signing and encryption certificates, from the secrets
/// <see cref="NewDayIdentity.SigningCertificateSecretName"/> and <see cref="NewDayIdentity.EncryptionCertificateSecretName"/>
/// (base64 PKCS#12 without a password, the form Key Vault keeps a certificate's secret in).
/// </summary>
/// <param name="Signing">Signs tokens.</param>
/// <param name="Encryption">Encrypts tokens.</param>
internal sealed record IdentityKeys(X509Certificate2 Signing, X509Certificate2 Encryption)
{
    /// <summary>Loads both certificates; null when neither is configured.</summary>
    /// <exception cref="InvalidOperationException">Only one is configured, or one is not a base64 PKCS#12 with a private key.</exception>
    public static IdentityKeys? Load(IConfiguration configuration)
    {
        var signing = configuration["Secrets:" + NewDayIdentity.SigningCertificateSecretName];
        var encryption = configuration["Secrets:" + NewDayIdentity.EncryptionCertificateSecretName];
        if (string.IsNullOrWhiteSpace(signing) && string.IsNullOrWhiteSpace(encryption))
        {
            return null;
        }

        return new IdentityKeys(
            Certificate(NewDayIdentity.SigningCertificateSecretName, signing),
            Certificate(NewDayIdentity.EncryptionCertificateSecretName, encryption));
    }

    internal static X509Certificate2 Certificate(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"The secret '{name}' is not set; the token service needs both of its certificates.");
        }

        X509Certificate2 certificate;
        try
        {
            // EphemeralKeySet: the private key stays in memory (no key files on the container's disk). macOS cannot
            // load with it (PlatformNotSupportedException); there .NET keeps the key in a temporary keychain instead.
            // Servers run on Linux, so they keep the flag; macOS is a developer machine only.
            var storage = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
            certificate = X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(value.Trim()), password: null, storage);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            throw new InvalidOperationException($"The secret '{name}' is not a base64 PKCS#12 certificate without a password.", e);
        }

        if (!certificate.HasPrivateKey)
        {
            certificate.Dispose();
            throw new InvalidOperationException($"The certificate in '{name}' has no private key.");
        }

        return certificate;
    }
}

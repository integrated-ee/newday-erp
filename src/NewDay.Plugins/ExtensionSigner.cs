using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace NewDay.Plugins;

/// <summary>An Ed25519 signing key pair used to sign and verify extension packages (#35).</summary>
/// <param name="KeyId">Stable key identifier stored in the manifest and trust store.</param>
/// <param name="PublicKey">32-byte raw Ed25519 public key.</param>
/// <param name="PrivateKey">32-byte raw Ed25519 private key seed.</param>
public sealed record ExtensionKeyPair(string KeyId, byte[] PublicKey, byte[] PrivateKey)
{
    /// <summary>Generates a fresh Ed25519 key pair using a CSPRNG.</summary>
    /// <param name="keyId">Stable key identifier, e.g. <c>partner-acme-2026</c>.</param>
    public static ExtensionKeyPair Generate(string keyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        var generator = new Ed25519KeyPairGenerator();
        generator.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var pair = generator.GenerateKeyPair();
        var pub = ((Ed25519PublicKeyParameters)pair.Public).GetEncoded();
        var priv = ((Ed25519PrivateKeyParameters)pair.Private).GetEncoded();
        return new ExtensionKeyPair(keyId, pub, priv);
    }

    /// <summary>Base64-encoded 32-byte public key.</summary>
    public string PublicKeyBase64 => Convert.ToBase64String(PublicKey);

    /// <summary>Base64-encoded 32-byte private key seed.</summary>
    public string PrivateKeyBase64 => Convert.ToBase64String(PrivateKey);
}

/// <summary>
/// Trusted Ed25519 public keys accepted by the extension host. Only packages signed by a key present in this store
/// may be installed or loaded (spec <c>docs/specs/wasm-plugin-host.md</c> decision 8).
/// </summary>
public sealed class ExtensionTrustStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);
    private readonly bool _readOnly;

    /// <summary>An immutable empty trust store that trusts no signing keys.</summary>
    public static ExtensionTrustStore Empty { get; } = new(readOnly: true);

    /// <summary>Creates a trust store populated with <paramref name="keys"/>.</summary>
    /// <param name="keys">Key id to 32-byte raw Ed25519 public key pairs.</param>
    public ExtensionTrustStore(IEnumerable<KeyValuePair<string, byte[]>>? keys = null)
        : this(readOnly: false)
    {
        if (keys is null)
        {
            return;
        }

        foreach (var (keyId, publicKey) in keys)
        {
            Add(keyId, publicKey);
        }
    }

    private ExtensionTrustStore(bool readOnly) => _readOnly = readOnly;

    /// <summary>Adds a trusted 32-byte Ed25519 public key.</summary>
    /// <param name="keyId">Key identifier.</param>
    /// <param name="publicKey">32-byte raw Ed25519 public key.</param>
    public ExtensionTrustStore Add(string keyId, byte[] publicKey)
    {
        if (_readOnly)
        {
            throw new InvalidOperationException("This ExtensionTrustStore instance is read-only.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        ArgumentNullException.ThrowIfNull(publicKey);
        if (publicKey.Length != Ed25519PublicKeyParameters.KeySize)
        {
            throw new ArgumentException($"Ed25519 public key must be {Ed25519PublicKeyParameters.KeySize} bytes.", nameof(publicKey));
        }

        lock (_gate)
        {
            _keys[keyId] = [.. publicKey];
        }

        return this;
    }

    /// <summary>Adds a trusted public key from an <see cref="ExtensionKeyPair"/>.</summary>
    /// <param name="pair">The key pair whose public key should be trusted.</param>
    public ExtensionTrustStore Add(ExtensionKeyPair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        return Add(pair.KeyId, pair.PublicKey);
    }

    /// <summary>Adds a trusted public key encoded as Base64.</summary>
    /// <param name="keyId">Key identifier.</param>
    /// <param name="publicKeyBase64">Base64-encoded 32-byte Ed25519 public key.</param>
    public ExtensionTrustStore AddBase64(string keyId, string publicKeyBase64) =>
        Add(keyId, Convert.FromBase64String(publicKeyBase64));

    /// <summary>Tries to look up a copy of the 32-byte Ed25519 public key for <paramref name="keyId"/>.</summary>
    /// <param name="keyId">Key identifier.</param>
    /// <param name="publicKey">A copy of the 32-byte public key when found.</param>
    public bool TryGetKey(string keyId, out byte[] publicKey)
    {
        lock (_gate)
        {
            if (_keys.TryGetValue(keyId, out var stored))
            {
                publicKey = [.. stored];
                return true;
            }
        }

        publicKey = null!;
        return false;
    }

    /// <summary>A snapshot of the trusted key identifiers.</summary>
    public IReadOnlyCollection<string> KeyIds
    {
        get
        {
            lock (_gate)
            {
                return [.. _keys.Keys];
            }
        }
    }
}

/// <summary>Ed25519 signing, verification and OCI SHA-256 layer digest helpers for extension packages (#35).</summary>
public static class ExtensionSigner
{
    /// <summary>The supported signature algorithm identifier.</summary>
    public const string Algorithm = "ed25519";

    /// <summary>Computes the OCI SHA-256 digest (<c>sha256:&lt;lowercase hex&gt;</c>) of <paramref name="bytes"/>.</summary>
    /// <param name="bytes">The layer bytes.</param>
    public static string ComputeDigest(ReadOnlySpan<byte> bytes) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Creates an <see cref="ExtensionWasmLayer"/> describing <paramref name="wasmBytes"/>.</summary>
    /// <param name="wasmBytes">Raw WebAssembly binary bytes.</param>
    /// <param name="requiresWasi">Whether the binary declares WASI imports.</param>
    public static ExtensionWasmLayer DescribeLayer(byte[] wasmBytes, bool requiresWasi = false)
    {
        ArgumentNullException.ThrowIfNull(wasmBytes);
        return new ExtensionWasmLayer(ComputeDigest(wasmBytes), wasmBytes.Length, requiresWasi);
    }

    /// <summary>Signs canonical UTF-8 manifest JSON bytes with <paramref name="keyPair"/>.</summary>
    /// <param name="manifestJson">Exact UTF-8 manifest JSON string.</param>
    /// <param name="keyPair">Ed25519 signing key pair.</param>
    public static ExtensionSignature SignManifest(string manifestJson, ExtensionKeyPair keyPair)
    {
        ArgumentNullException.ThrowIfNull(manifestJson);
        ArgumentNullException.ThrowIfNull(keyPair);
        var payload = Encoding.UTF8.GetBytes(manifestJson);
        var signer = new Ed25519Signer();
        signer.Init(forSigning: true, new Ed25519PrivateKeyParameters(keyPair.PrivateKey, 0));
        signer.BlockUpdate(payload, 0, payload.Length);
        var signature = signer.GenerateSignature();
        return new ExtensionSignature(Algorithm, keyPair.KeyId, Convert.ToBase64String(signature));
    }

    /// <summary>Creates a complete signed <see cref="ExtensionPackageBundle"/> from a manifest and Wasm bytes.</summary>
    /// <param name="manifest">The manifest (its <see cref="ExtensionPackageManifest.Wasm"/> layer is updated to match <paramref name="wasmBytes"/> and its publisher key id to <paramref name="keyPair"/>).</param>
    /// <param name="wasmBytes">Raw WebAssembly binary bytes.</param>
    /// <param name="keyPair">Ed25519 signing key pair.</param>
    public static ExtensionPackageBundle CreateSignedBundle(ExtensionPackageManifest manifest, byte[] wasmBytes, ExtensionKeyPair keyPair)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(wasmBytes);
        ArgumentNullException.ThrowIfNull(keyPair);
        var normalized = manifest with
        {
            Publisher = manifest.Publisher with { KeyId = keyPair.KeyId },
            Wasm = DescribeLayer(wasmBytes, manifest.Wasm.RequiresWasi),
        };
        var manifestJson = normalized.ToCanonicalJson();
        var signature = SignManifest(manifestJson, keyPair);
        return new ExtensionPackageBundle(manifestJson, [.. wasmBytes], signature);
    }

    /// <summary>Verifies an Ed25519 signature over the UTF-8 bytes of <paramref name="manifestJson"/>.</summary>
    /// <param name="manifestJson">Exact signed manifest JSON.</param>
    /// <param name="signatureBase64">Base64-encoded Ed25519 signature.</param>
    /// <param name="publicKey">32-byte raw Ed25519 public key.</param>
    public static bool VerifyManifest(string manifestJson, string signatureBase64, byte[] publicKey)
    {
        if (string.IsNullOrEmpty(manifestJson) || string.IsNullOrWhiteSpace(signatureBase64) || publicKey is null || publicKey.Length != Ed25519PublicKeyParameters.KeySize)
        {
            return false;
        }

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureBase64);
        }
        catch (FormatException)
        {
            return false;
        }

        if (signature.Length != 64)
        {
            return false;
        }

        var payload = Encoding.UTF8.GetBytes(manifestJson);
        var verifier = new Ed25519Signer();
        verifier.Init(forSigning: false, new Ed25519PublicKeyParameters(publicKey, 0));
        verifier.BlockUpdate(payload, 0, payload.Length);
        return verifier.VerifySignature(signature);
    }
}

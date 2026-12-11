using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ClaudeLauncher.Core.Usage;

/// <summary>Chromium os_crypt (v10, AES-256-GCM, DPAPI-wrapped key) helpers. Read-only.</summary>
public static class ChromiumDecryptor
{
    private const int NonceLen = 12, TagLen = 16, PrefixLen = 3;

    /// <summary>Reads os_crypt.encrypted_key from Local State and unwraps it with DPAPI (CurrentUser).</summary>
    public static byte[] ReadKey(string localStatePath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(localStatePath));
        var b64 = doc.RootElement.GetProperty("os_crypt").GetProperty("encrypted_key").GetString()
                  ?? throw new FormatException("encrypted_key missing");
        var raw = Convert.FromBase64String(b64);
        if (raw.Length <= 5 || raw[0] != 'D' || raw[1] != 'P' || raw[2] != 'A' || raw[3] != 'P' || raw[4] != 'I')
            throw new FormatException("encrypted_key has no DPAPI prefix");
        return ProtectedData.Unprotect(raw[5..], null, DataProtectionScope.CurrentUser);
    }

    /// <summary>blob = "v10" + nonce(12) + ciphertext + tag(16).</summary>
    public static byte[] DecryptV10(byte[] key, byte[] blob)
    {
        if (blob.Length < PrefixLen + NonceLen + TagLen || blob[0] != 'v' || blob[1] != '1' || blob[2] != '0')
            throw new FormatException("not a v10 blob");
        var ctLen = blob.Length - PrefixLen - NonceLen - TagLen;
        var plain = new byte[ctLen];
        using var gcm = new AesGcm(key, TagLen);
        gcm.Decrypt(blob.AsSpan(PrefixLen, NonceLen), blob.AsSpan(PrefixLen + NonceLen, ctLen),
                    blob.AsSpan(blob.Length - TagLen, TagLen), plain);
        return plain;
    }

    internal static byte[] EncryptV10ForTest(byte[] key, byte[] plain, byte[] nonce)
    {
        var blob = new byte[PrefixLen + NonceLen + plain.Length + TagLen];
        blob[0] = (byte)'v'; blob[1] = (byte)'1'; blob[2] = (byte)'0';
        nonce.CopyTo(blob, PrefixLen);
        var ct = new byte[plain.Length];
        var tag = new byte[TagLen];
        using var gcm = new AesGcm(key, TagLen);
        gcm.Encrypt(nonce, plain, ct, tag);
        ct.CopyTo(blob, PrefixLen + NonceLen);
        tag.CopyTo(blob, PrefixLen + NonceLen + plain.Length);
        return blob;
    }
}

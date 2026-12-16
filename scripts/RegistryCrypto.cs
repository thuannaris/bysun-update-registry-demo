using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;

public static class RegistryCrypto
{
    public static void CheckJson(string text)
    {
        using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
        CheckElement(json.RootElement);
    }

    private static void CheckElement(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in element.EnumerateObject())
            {
                if (!keys.Add(field.Name))
                    throw new JsonException("Duplicate JSON field.");
                CheckElement(field.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                CheckElement(item);
        }
    }

    private static ECDsa Open(string pem, bool signing)
    {
        var text = pem.AsSpan().Trim();
        if (!PemEncoding.TryFind(text, out var fields) || text[fields.Location].Length != text.Length)
            throw new CryptographicException("Expected one PEM object.");
        string label = text[fields.Label].ToString();
        if (signing ? label != "PRIVATE KEY" && label != "EC PRIVATE KEY" : label != "PUBLIC KEY")
            throw new CryptographicException("Unexpected PEM label.");

        ECDsa key = ECDsa.Create();
        try
        {
            key.ImportFromPem(text);
            if (key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
                throw new CryptographicException("Expected named ECDSA P-256.");
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    public static byte[] Sign(byte[] payload, string pem)
    {
        using var key = Open(pem, true);
        return key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    public static bool Verify(byte[] payload, byte[] signature, string pem)
    {
        using var key = Open(pem, false);
        return signature.Length == 64 &&
            key.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }
}

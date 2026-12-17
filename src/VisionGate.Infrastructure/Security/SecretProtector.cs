using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using VisionGate.Application.Abstractions;

namespace VisionGate.Infrastructure.Security;

/// <summary>以 ASP.NET Core Data Protection 加密 API 金鑰。金鑰環存在同一個資料庫。</summary>
public sealed class SecretProtector(IDataProtectionProvider provider, ILogger<SecretProtector> logger) : ISecretProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("VisionGate.Secrets.v1");

    public string Protect(string plainText) => _protector.Protect(plainText);

    public string? TryUnprotect(string? cipherText)
    {
        if (string.IsNullOrEmpty(cipherText)) return null;
        try
        {
            return _protector.Unprotect(cipherText);
        }
        catch (CryptographicException ex)
        {
            logger.LogError(ex, "機密資料解密失敗：Data Protection 金鑰環可能遺失或已更換資料庫，請重新輸入金鑰。");
            return null;
        }
    }

    public string? Mask(string? cipherText)
    {
        var plain = TryUnprotect(cipherText);
        if (plain is null) return null;
        return plain.Length > 4 ? $"••••••••{plain[^4..]}" : "••••••••";
    }
}

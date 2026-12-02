using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace Clinical.Api.Auth;

public sealed class ClinicalJwtOptions
{
    public const string SectionName = "Jwt";
    public const string DefaultIssuer = "saas-identity";
    public const string DefaultAudience = "vital-saas";
    public const int DefaultClockSkewSeconds = 30;
    public const int MinimumRsaKeyBits = 2048;

    public bool AuthenticationEnabled { get; set; } = true;

    public string Issuer { get; set; } = DefaultIssuer;

    public string Audience { get; set; } = DefaultAudience;

    public string PublicKeyPem { get; set; } = string.Empty;

    public string PublicKeyPemPath { get; set; } = string.Empty;

    public int ClockSkewSeconds { get; set; } = DefaultClockSkewSeconds;

    public bool HasPublicKeyConfigured =>
        !string.IsNullOrWhiteSpace(PublicKeyPem) || !string.IsNullOrWhiteSpace(PublicKeyPemPath);

    public TokenValidationParameters CreateTokenValidationParameters()
    {
        if (string.IsNullOrWhiteSpace(Issuer) || string.IsNullOrWhiteSpace(Audience))
        {
            throw new InvalidOperationException("Jwt:Issuer and Jwt:Audience must be non-empty.");
        }

        if (ClockSkewSeconds is < 0 or > 120)
        {
            throw new InvalidOperationException("Jwt:ClockSkewSeconds must be between 0 and 120.");
        }

        if (AuthenticationEnabled && !HasPublicKeyConfigured)
        {
            throw new InvalidOperationException(
                "Jwt:AuthenticationEnabled is true, so either Jwt:PublicKeyPem or Jwt:PublicKeyPemPath must be configured.");
        }

        var configuredKey = HasPublicKeyConfigured
            ? LoadConfiguredPublicKey()
            : null;

        var signingKey = AuthenticationEnabled
            ? configuredKey!
            : CreateUnmatchableEphemeralKey();

        return new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = Issuer.Trim(),
            ValidateAudience = true,
            ValidAudience = Audience.Trim(),
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey,
            RequireSignedTokens = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(ClockSkewSeconds),
            RoleClaimType = "role",
            NameClaimType = "sub"
        };
    }

    private RsaSecurityKey LoadConfiguredPublicKey()
    {
        if (!string.IsNullOrWhiteSpace(PublicKeyPem) && !string.IsNullOrWhiteSpace(PublicKeyPemPath))
        {
            throw new InvalidOperationException("Configure either Jwt:PublicKeyPem or Jwt:PublicKeyPemPath, not both.");
        }

        string rawPem;
        if (!string.IsNullOrWhiteSpace(PublicKeyPemPath))
        {
            if (PublicKeyPemPath.Contains("..", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Jwt:PublicKeyPemPath must not contain '..'.");
            }

            var fullPath = Path.GetFullPath(PublicKeyPemPath.Trim());
            if (!File.Exists(fullPath))
            {
                throw new InvalidOperationException("Jwt:PublicKeyPemPath file does not exist.");
            }

            rawPem = File.ReadAllText(fullPath);
        }
        else
        {
            rawPem = PublicKeyPem;
        }

        if (rawPem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Clinical must only receive the RSA public key, never a private key.");
        }

        var normalizedPem = rawPem.Trim().Replace("\\n", "\n", StringComparison.Ordinal);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(normalizedPem);
        if (rsa.KeySize < MinimumRsaKeyBits)
        {
            throw new InvalidOperationException($"JWT RSA public key must be at least {MinimumRsaKeyBits} bits.");
        }

        return new RsaSecurityKey(rsa.ExportParameters(includePrivateParameters: false));
    }

    private static RsaSecurityKey CreateUnmatchableEphemeralKey()
    {
        // Used only when Jwt public key is not configured (e.g. health-probe-only container);
        // every incoming JWT fails signature verification (fail-closed).
        using var rsa = RSA.Create(MinimumRsaKeyBits);
        return new RsaSecurityKey(rsa.ExportParameters(includePrivateParameters: false));
    }
}

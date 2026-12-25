using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using RezervPayment.Application;

namespace RezervPayment.Infrastructure.TwoC2P;

internal sealed class TwoC2PJwt(string secret)
{
    private readonly SymmetricSecurityKey key = new(Encoding.UTF8.GetBytes(secret));
    private readonly JsonWebTokenHandler handler = new() { SetDefaultTimesOnTokenCreation = false };

    public string Sign(string json) =>
        handler.CreateToken(json, new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

    public async Task<string> VerifyAsync(string jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt) || jwt.Length > 65536)
            throw new PaymentProtocolException("Missing or invalid signed payload.");

        // Payment messages may omit iss, aud and exp. Validate the merchant and order separately.
        var validation = await handler.ValidateTokenAsync(jwt, new TokenValidationParameters
        {
            IssuerSigningKey = key,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = false,
            ValidateAudience = false,
            RequireExpirationTime = false,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        });
        if (!validation.IsValid || validation.SecurityToken is not JsonWebToken token)
            throw new PaymentProtocolException("Invalid payment signature or lifetime.");
        return Base64UrlEncoder.Decode(token.EncodedPayload);
    }
}

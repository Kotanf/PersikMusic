using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using PersikMusic.Models;

namespace PersikMusic.Api.Services;

public sealed class TokenService
{
    private readonly byte[] _key;

    public TokenService(IConfiguration configuration)
    {
        string signingKey = configuration["Auth:SigningKey"]
            ?? throw new InvalidOperationException("Auth:SigningKey is not configured.");
        _key = Encoding.UTF8.GetBytes(signingKey);
        if (_key.Length < 32)
            throw new InvalidOperationException("Auth:SigningKey must be at least 32 bytes.");
    }

    public string Create(User user)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(_key),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: "PersikMusic.Api",
            audience: "PersikMusic.Desktop",
            claims:
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.UniqueName, user.Username)
            ],
            notBefore: DateTime.UtcNow,
            expires: DateTime.UtcNow.AddHours(8),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

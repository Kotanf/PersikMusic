using System.Security.Cryptography;
using System.Text;

namespace PersikMusic.Api.Services;

public sealed class TeamAccess(IConfiguration configuration)
{
    private readonly HashSet<string> _members = configuration.GetSection("Auth:AllowedUsers")
        .Get<string[]>()?.Where(name => !string.IsNullOrWhiteSpace(name))
        .Select(name => name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new(StringComparer.OrdinalIgnoreCase);

    private readonly string? _registrationCode = configuration["Auth:RegistrationCode"];

    public bool Contains(string? userName) =>
        !string.IsNullOrWhiteSpace(userName) && _members.Contains(userName.Trim());

    public bool CanRegister(string? userName, string? code) =>
        Contains(userName) &&
        _registrationCode is { Length: >= 32 } && code is { Length: >= 32 and <= 256 } &&
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(_registrationCode)),
            SHA256.HashData(Encoding.UTF8.GetBytes(code)));
}

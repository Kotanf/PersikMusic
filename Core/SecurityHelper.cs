using System;
using System.Security.Cryptography;

namespace PersikMusic.Core
{
    public static class SecurityHelper
    {
        private const int SaltSize = 16;
        private const int HashSize = 32;
        private const int Iterations = 600_000;
        private const int MinimumSupportedIterations = 100_000;
        private const int MaximumSupportedIterations = 1_000_000;
        private const string HashPrefix = "PBKDF2$";

        public static string HashPassword(string password)
        {
            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("Password cannot be empty.", nameof(password));

            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
                password,
                salt,
                Iterations,
                HashAlgorithmName.SHA256,
                HashSize);

            return $"{HashPrefix}{Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        }

        public static bool VerifyPassword(string password, string storedHash)
        {
            if (storedHash is not { Length: <= 512 } || string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(storedHash))
                return false;

            if (storedHash.StartsWith(HashPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = storedHash.Split('$');
                if (parts.Length != 4)
                    return false;

                if (!int.TryParse(parts[1], out int iterations) ||
                    iterations < MinimumSupportedIterations ||
                    iterations > MaximumSupportedIterations)
                    return false;

                try
                {
                    byte[] salt = Convert.FromBase64String(parts[2]);
                    byte[] expectedHash = Convert.FromBase64String(parts[3]);
                    if (salt.Length < SaltSize || expectedHash.Length != HashSize)
                        return false;

                    byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(
                        password,
                        salt,
                        iterations,
                        HashAlgorithmName.SHA256,
                        expectedHash.Length);

                    return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
                {
                    return false;
                }
            }

            return false;
        }

        public static bool NeedsRehash(string storedHash)
        {
            if (storedHash is not { Length: <= 512 } || !storedHash.StartsWith(HashPrefix, StringComparison.OrdinalIgnoreCase))
                return false;

            string[] parts = storedHash.Split('$');
            return parts.Length == 4 &&
                int.TryParse(parts[1], out int iterations) &&
                iterations < Iterations;
        }
    }
}

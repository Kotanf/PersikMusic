using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PersikMusic.Core
{
    [SupportedOSPlatform("windows")]
    public static class SessionService
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PersikMusic.Session.v1");

        private static readonly string AppFolder =
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PersikMusic");

        private static readonly string SessionFile =
            Path.Combine(AppFolder, "session.dat");

        public static void SaveSession(string username, string accessToken)
        {
            try
            {
                Directory.CreateDirectory(AppFolder);
                var session = new UserSession(username.Trim(), accessToken);

                byte[] protectedBytes = ProtectedData.Protect(
                    JsonSerializer.SerializeToUtf8Bytes(session),
                    Entropy,
                    DataProtectionScope.CurrentUser);

                File.WriteAllBytes(SessionFile, protectedBytes);
            }
            catch
            {
            }
        }

        public static UserSession? LoadSession()
        {
            try
            {
                if (!File.Exists(SessionFile))
                    return null;

                byte[] data = File.ReadAllBytes(SessionFile);

                try
                {
                    byte[] plain = ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
                    try
                    {
                        var session = JsonSerializer.Deserialize<UserSession>(plain);
                        return string.IsNullOrWhiteSpace(session?.Username) ? null : session;
                    }
                    catch (JsonException)
                    {
                        string legacyUsername = Encoding.UTF8.GetString(plain).Trim();
                        return string.IsNullOrWhiteSpace(legacyUsername)
                            ? null
                            : new UserSession(legacyUsername, string.Empty);
                    }
                }
                catch (CryptographicException)
                {
                    string legacy = Encoding.UTF8.GetString(data).Trim();
                    if (string.IsNullOrWhiteSpace(legacy))
                        return null;

                    SaveSession(legacy, string.Empty);
                    return new UserSession(legacy, string.Empty);
                }
            }
            catch
            {
                return null;
            }
        }

        public sealed record UserSession(string Username, string AccessToken);

        public static bool HasSession()
        {
            return File.Exists(SessionFile);
        }

        public static void Clear()
        {
            try
            {
                if (File.Exists(SessionFile))
                    File.Delete(SessionFile);
            }
            catch
            {
            }
        }
    }
}

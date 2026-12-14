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

        private static bool Valid(UserSession? session) =>
            !string.IsNullOrWhiteSpace(session?.Username) &&
            session.AccessToken is { Length: 64 } && session.AccessToken.All(char.IsAsciiHexDigit);

        public static void SaveSession(string username, string accessToken) =>
            SaveSession(username, accessToken, SessionFile);

        internal static void SaveSession(string username, string accessToken, string path)
        {
            var session = new UserSession(username.Trim(), accessToken);
            if (!Valid(session)) return;
            string temporary = path + $".{Guid.NewGuid():N}.tmp";
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(session);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                byte[] encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(temporary, encrypted);
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                System.Diagnostics.Trace.TraceWarning("Cannot save session: {0}", ex.GetType().Name);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        public static UserSession? LoadSession() => LoadSession(SessionFile);

        internal static UserSession? LoadSession(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length is <= 0 or > 16384) return null;
                var data = new byte[stream.Length];
                stream.ReadExactly(data);
                byte[] plain = ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
                try
                {
                    var session = JsonSerializer.Deserialize<UserSession>(plain);
                    return Valid(session) ? session : null;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
            {
                return null;
            }
        }

        public sealed record UserSession(string Username, string AccessToken);

        public static bool HasSession()
        {
            return LoadSession() != null;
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

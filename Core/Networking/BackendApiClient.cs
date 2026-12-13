using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PersikMusic.Models;

namespace PersikMusic.Core.Networking;

[SupportedOSPlatform("windows")]
public sealed class BackendApiClient
{
    private static readonly Lazy<BackendApiClient> Shared = new(() => new BackendApiClient());
    private static readonly object FileSync = new();

    private readonly string _storePath;
    private UserStoreData _store = new();
    private string? _accessToken;
    private User? _currentUser;

    public static BackendApiClient Instance => Shared.Value;
    public bool IsAuthenticated => !string.IsNullOrWhiteSpace(_accessToken) && _currentUser != null;
    public string? AccessToken => _accessToken;

    private BackendApiClient() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PersikMusic", "user_store.json"))
    {
    }

    internal BackendApiClient(string storePath)
    {
        _storePath = storePath;

        LoadLocalStore();
    }

    public void SetAccessToken(string? accessToken)
    {
        lock (FileSync)
        {
            _currentUser = null;
            _accessToken = null;
            if (string.IsNullOrEmpty(accessToken))
                return;
            var saved = SessionService.LoadSession();
            if (saved?.AccessToken != accessToken)
                return;

            _currentUser = _store.Users.FirstOrDefault(user =>
                string.Equals(user.Username, saved.Username, StringComparison.OrdinalIgnoreCase));
            if (_currentUser != null)
                _accessToken = accessToken;
        }
    }

    public Task<User?> LoginAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (FileSync)
        {
            var user = FindUser(username.Trim());
            if (user == null)
                return Task.FromResult<User?>(null);

            bool hashed = user.Password.StartsWith("PBKDF2$", StringComparison.OrdinalIgnoreCase);
            bool valid = hashed ? SecurityHelper.VerifyPassword(password, user.Password) : user.Password == password;
            if (!valid)
                throw new UnauthorizedAccessException("Неверное имя пользователя или пароль.");

            if (!string.IsNullOrEmpty(password) && (!hashed || SecurityHelper.NeedsRehash(user.Password)))
                user.Password = SecurityHelper.HashPassword(password);

            return Task.FromResult<User?>(ActivateUser(user));
        }
    }

    public Task<User?> RegisterAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (FileSync)
        {
            string clean = username.Trim();
            if (clean.Length is < 3 or > 32 || password.Length is < 12 or > 128 || FindUser(clean) != null)
                return Task.FromResult<User?>(null);

            var user = new User
            {
                Id = Guid.NewGuid(),
                Username = clean,
                Password = SecurityHelper.HashPassword(password)
            };
            _store.Users.Add(user);
            return Task.FromResult<User?>(ActivateUser(user));
        }
    }

    public Task<User?> GetCurrentUserAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (FileSync)
            return Task.FromResult(_currentUser);
    }

    public Task<User> GetOrCreateDefaultUserAsync(string username, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (FileSync)
        {
            string clean = string.IsNullOrWhiteSpace(username) ? "Persik" : username.Trim();
            var existing = FindUser(clean);
            if (existing != null)
            {
                if (!string.IsNullOrEmpty(existing.Password))
                    throw new UnauthorizedAccessException("Для этого профиля требуется пароль.");

                return Task.FromResult(ActivateUser(existing));
            }

            var user = new User { Id = Guid.NewGuid(), Username = clean };
            _store.Users.Add(user);
            return Task.FromResult(ActivateUser(user));
        }
    }

    private User? FindUser(string username)
        => _store.Users.FirstOrDefault(user =>
            string.Equals(user.Username, username, StringComparison.OrdinalIgnoreCase));

    private User ActivateUser(User user)
    {
        _store.CurrentUserId = user.Id.ToString();
        SaveLocalStore();
        _currentUser = user;
        _accessToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        return user;
    }
    public Task UpdateFavoritesAsync(IReadOnlyList<string> trackIds, CancellationToken cancellationToken = default)
    {
        lock (FileSync)
        {
            if (_currentUser != null)
            {
                _currentUser.FavoriteDriveIds = trackIds?.ToList() ?? new List<string>();
                var match = _store.Users.FirstOrDefault(u => u.Id == _currentUser.Id);
                if (match != null)
                {
                    match.FavoriteDriveIds = _currentUser.FavoriteDriveIds;
                }
                SaveLocalStore();
            }
        }
        return Task.CompletedTask;
    }

    public Task<List<Playlist>> GetPlaylistsAsync(CancellationToken cancellationToken = default)
    {
        lock (FileSync)
        {
            var list = _store.Playlists.Where(p => p.OwnerId == PlaylistOwnerId).ToList();

            return Task.FromResult(list);
        }
    }

    public Task CreatePlaylistAsync(string name, CancellationToken cancellationToken = default)
        => CreatePlaylistWithTracksAsync(name, [], cancellationToken);

    public Task<Playlist> CreatePlaylistWithTracksAsync(string name, IReadOnlyList<string> trackIds,
        CancellationToken cancellationToken = default, string? artwork = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        name = name.Trim();
        if (name.Length is < 1 or > 100)
            throw new ArgumentException("Название плейлиста должно содержать от 1 до 100 символов.", nameof(name));

        lock (FileSync)
        {
            var playlist = new Playlist
            {
                Id = Guid.NewGuid(),
                Name = name,
                OwnerId = PlaylistOwnerId,
                Artwork = artwork is "Aurora" or "Sunset" ? artwork : null,
                SongIds = trackIds.Distinct(StringComparer.Ordinal).ToList()
            };

            _store.Playlists.Add(playlist);
            if (!SaveLocalStore())
            {
                _store.Playlists.Remove(playlist);
                throw new IOException("Не удалось сохранить плейлист на компьютере.");
            }
            return Task.FromResult(playlist);
        }
    }

    public Task RenamePlaylistAsync(Guid playlistId, string name, CancellationToken cancellationToken = default)
    {
        lock (FileSync)
        {
            var playlist = _store.Playlists.FirstOrDefault(p => p.Id == playlistId && p.OwnerId == PlaylistOwnerId);
            if (playlist != null)
            {
                playlist.Name = name.Trim();
                SaveLocalStore();
            }
        }
        return Task.CompletedTask;
    }

    public Task DeletePlaylistAsync(Guid playlistId, CancellationToken cancellationToken = default)
    {
        lock (FileSync)
        {
            _store.Playlists.RemoveAll(p => p.Id == playlistId && p.OwnerId == PlaylistOwnerId);
            SaveLocalStore();
        }
        return Task.CompletedTask;
    }

    public Task AddTrackToPlaylistAsync(Guid playlistId, string trackId, CancellationToken cancellationToken = default)
    {
        lock (FileSync)
        {
            var playlist = _store.Playlists.FirstOrDefault(p => p.Id == playlistId && p.OwnerId == PlaylistOwnerId);
            if (playlist != null && !playlist.SongIds.Contains(trackId))
            {
                playlist.SongIds.Add(trackId);
                SaveLocalStore();
            }
        }
        return Task.CompletedTask;
    }

    public Task RemoveTrackFromPlaylistAsync(Guid playlistId, string trackId, CancellationToken cancellationToken = default)
    {
        lock (FileSync)
        {
            var playlist = _store.Playlists.FirstOrDefault(p => p.Id == playlistId && p.OwnerId == PlaylistOwnerId);
            if (playlist != null)
            {
                playlist.SongIds.Remove(trackId);
                SaveLocalStore();
            }
        }
        return Task.CompletedTask;
    }

    private Guid PlaylistOwnerId => _currentUser?.Id ?? Guid.Empty;

    private void LoadLocalStore()
    {
        try
        {
            if (File.Exists(_storePath))
            {
                string json = File.ReadAllText(_storePath);
                var loaded = JsonSerializer.Deserialize<UserStoreData>(json);
                if (loaded != null)
                {
                    _store = loaded;
                    return;
                }
            }
        }
        catch { }

        _store = new UserStoreData();
    }

    private bool SaveLocalStore()
    {
        string temporary = _storePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath)!);
            using (var stream = File.Create(temporary))
                JsonSerializer.Serialize(stream, _store);
            File.Move(temporary, _storePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try { File.Delete(temporary); } catch { }
        }
    }

    private sealed class UserStoreData
    {
        public List<User> Users { get; set; } = new();
        public List<Playlist> Playlists { get; set; } = new();
        public string? CurrentUserId { get; set; }
    }
}

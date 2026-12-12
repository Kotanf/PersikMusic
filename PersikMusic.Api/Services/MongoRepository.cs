using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using PersikMusic.Core;
using PersikMusic.Models;

namespace PersikMusic.Api.Services;

public sealed class MongoRepository
{
    private readonly IMongoCollection<User> _users;
    private readonly IMongoCollection<Playlist> _playlists;

    public MongoRepository(IConfiguration configuration)
    {
        string connectionString = configuration["Mongo:ConnectionString"]
            ?? throw new InvalidOperationException("Mongo:ConnectionString is not configured.");
        string databaseName = configuration["Mongo:Database"] ?? "PersikMusicDB";

        try
        {
            BsonSerializer.RegisterSerializer(new GuidSerializer(GuidRepresentation.Standard));
        }
        catch (BsonSerializationException)
        {
        }

        var settings = MongoClientSettings.FromConnectionString(connectionString);
        settings.MaxConnectionPoolSize = 50;
        settings.ConnectTimeout = TimeSpan.FromSeconds(10);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(10);
        settings.SocketTimeout = TimeSpan.FromSeconds(30);

        var database = new MongoClient(settings).GetDatabase(databaseName);
        _users = database.GetCollection<User>("Users");
        _playlists = database.GetCollection<Playlist>("Playlists");
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await _users.Indexes.CreateOneAsync(
            new CreateIndexModel<User>(
                Builders<User>.IndexKeys.Ascending(user => user.Username),
                new CreateIndexOptions { Unique = true }),
            cancellationToken: cancellationToken);

        await _playlists.Indexes.CreateOneAsync(
            new CreateIndexModel<Playlist>(Builders<Playlist>.IndexKeys.Ascending(playlist => playlist.OwnerId)),
            cancellationToken: cancellationToken);
    }

    public async Task<User?> RegisterAsync(string username, string password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            return null;

        username = username.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(username, @"^[a-zA-Z0-9_.-]{3,32}$") ||
            password.Length is < 12 or > 128)
            return null;

        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = username,
            Password = SecurityHelper.HashPassword(password),
            FavoriteDriveIds = new List<string>()
        };

        try
        {
            await _users.InsertOneAsync(user, cancellationToken: cancellationToken);
            return user;
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return null;
        }
    }

    public async Task<User?> AuthenticateAsync(string username, string password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password) || password.Length > 128)
            return null;

        var user = await _users.Find(candidate => candidate.Username == username.Trim())
            .FirstOrDefaultAsync(cancellationToken);

        if (user is null || !SecurityHelper.VerifyPassword(password, user.Password))
            return null;

        if (SecurityHelper.NeedsRehash(user.Password))
        {
            user.Password = SecurityHelper.HashPassword(password);
            await _users.UpdateOneAsync(
                candidate => candidate.Id == user.Id,
                Builders<User>.Update.Set(candidate => candidate.Password, user.Password),
                cancellationToken: cancellationToken);
        }

        user.FavoriteDriveIds ??= new List<string>();
        return user;
    }

    public async Task<User?> GetUserAsync(Guid userId, CancellationToken cancellationToken)
        => await _users.Find(user => user.Id == userId).FirstOrDefaultAsync(cancellationToken);

    public async Task UpdateFavoritesAsync(Guid userId, IReadOnlyList<string> trackIds, CancellationToken cancellationToken)
    {
        if (trackIds == null || trackIds.Count > 5000 || trackIds.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 1024))
            throw new ArgumentException("Invalid favorites list.", nameof(trackIds));

        await _users.UpdateOneAsync(
            user => user.Id == userId,
            Builders<User>.Update.Set(user => user.FavoriteDriveIds, trackIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList()),
            cancellationToken: cancellationToken);
    }

    public Task<List<Playlist>> GetPlaylistsAsync(Guid userId, CancellationToken cancellationToken)
        => _playlists.Find(playlist => playlist.OwnerId == userId).ToListAsync(cancellationToken);

    public async Task<Playlist> CreatePlaylistAsync(string name, Guid userId, CancellationToken cancellationToken)
    {
        ValidatePlaylistName(name);
        var playlist = new Playlist { Id = Guid.NewGuid(), Name = name.Trim(), OwnerId = userId };
        await _playlists.InsertOneAsync(playlist, cancellationToken: cancellationToken);
        return playlist;
    }

    public async Task<bool> RenamePlaylistAsync(Guid playlistId, Guid userId, string name, CancellationToken cancellationToken)
    {
        ValidatePlaylistName(name);
        var result = await _playlists.UpdateOneAsync(
            playlist => playlist.Id == playlistId && playlist.OwnerId == userId,
            Builders<Playlist>.Update.Set(playlist => playlist.Name, name.Trim()),
            cancellationToken: cancellationToken);
        return result.MatchedCount != 0;
    }

    public async Task<bool> DeletePlaylistAsync(Guid playlistId, Guid userId, CancellationToken cancellationToken)
    {
        var result = await _playlists.DeleteOneAsync(
            playlist => playlist.Id == playlistId && playlist.OwnerId == userId,
            cancellationToken);
        return result.DeletedCount != 0;
    }

    public async Task<bool> AddTrackAsync(Guid playlistId, Guid userId, string trackId, CancellationToken cancellationToken)
    {
        ValidateTrackId(trackId);
        var result = await _playlists.UpdateOneAsync(
            playlist => playlist.Id == playlistId && playlist.OwnerId == userId,
            Builders<Playlist>.Update.AddToSet(playlist => playlist.SongIds, trackId),
            cancellationToken: cancellationToken);
        return result.MatchedCount != 0;
    }

    public async Task<bool> RemoveTrackAsync(Guid playlistId, Guid userId, string trackId, CancellationToken cancellationToken)
    {
        ValidateTrackId(trackId);
        var result = await _playlists.UpdateOneAsync(
            playlist => playlist.Id == playlistId && playlist.OwnerId == userId,
            Builders<Playlist>.Update.Pull(playlist => playlist.SongIds, trackId),
            cancellationToken: cancellationToken);
        return result.MatchedCount != 0;
    }

    private static void ValidatePlaylistName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100)
            throw new ArgumentException("Playlist name must contain 1–100 characters.", nameof(name));
    }

    private static void ValidateTrackId(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId) || trackId.Length > 1024)
            throw new ArgumentException("Invalid track id.", nameof(trackId));
    }
}

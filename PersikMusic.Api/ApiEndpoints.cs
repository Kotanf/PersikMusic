using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using PersikMusic.Api.Contracts;
using PersikMusic.Api.Services;
using PersikMusic.Models;

namespace PersikMusic.Api;

public static class ApiEndpoints
{
    public static void MapPersikMusicApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapPost("/auth/register", async (RegistrationRequest request, TeamAccess team, MongoRepository repository, TokenService tokens, CancellationToken cancellationToken) =>
        {
            if (!team.CanRegister(request.Username, request.InviteCode))
                return Results.Unauthorized();
            User? user = await repository.RegisterAsync(request.Username, request.Password, cancellationToken);
            return user is null
                ? Results.Conflict(new { error = "Registration failed. Check the username and password requirements." })
                : Results.Ok(CreateResponse(user, tokens));
        }).AllowAnonymous().RequireRateLimiting("SignIn");

        api.MapPost("/auth/login", async (CredentialsRequest request, TeamAccess team, MongoRepository repository, TokenService tokens, CancellationToken cancellationToken) =>
        {
            if (!team.Contains(request.Username))
                return Results.Unauthorized();
            User? user = await repository.AuthenticateAsync(request.Username, request.Password, cancellationToken);
            return user is null
                ? Results.Unauthorized()
                : Results.Ok(CreateResponse(user, tokens));
        }).AllowAnonymous().RequireRateLimiting("SignIn");

        var authorized = api.MapGroup(string.Empty).RequireAuthorization("TeamOnly");

        authorized.MapGet("/users/me", async (ClaimsPrincipal principal, MongoRepository repository, CancellationToken cancellationToken) =>
        {
            User? user = await GetCurrentUserAsync(principal, repository, cancellationToken);
            return user is null ? Results.Unauthorized() : Results.Ok(ToResponse(user));
        });

        authorized.MapPut("/users/me/favorites", async (FavoritesRequest request, ClaimsPrincipal principal, MongoRepository repository, CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(principal, out Guid userId))
                return Results.Unauthorized();

            try
            {
                await repository.UpdateFavoritesAsync(userId, request.TrackIds, cancellationToken);
                return Results.NoContent();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "The favorites list is invalid." });
            }
        });

        authorized.MapGet("/playlists", async (ClaimsPrincipal principal, MongoRepository repository, CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(principal, out Guid userId))
                return Results.Unauthorized();

            var playlists = await repository.GetPlaylistsAsync(userId, cancellationToken);
            return Results.Ok(playlists.Select(ToResponse));
        });

        authorized.MapPost("/playlists", async (PlaylistRequest request, ClaimsPrincipal principal, MongoRepository repository, CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(principal, out Guid userId))
                return Results.Unauthorized();

            try
            {
                return Results.Ok(ToResponse(await repository.CreatePlaylistAsync(request.Name, userId, cancellationToken)));
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "Playlist name must contain 1–100 characters." });
            }
        });

        authorized.MapPut("/playlists/{playlistId:guid}", async (Guid playlistId, PlaylistRequest request, ClaimsPrincipal principal, MongoRepository repository, CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(principal, out Guid userId))
                return Results.Unauthorized();

            try
            {
                return await repository.RenamePlaylistAsync(playlistId, userId, request.Name, cancellationToken)
                    ? Results.NoContent()
                    : Results.NotFound();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "Playlist name must contain 1–100 characters." });
            }
        });

        authorized.MapDelete("/playlists/{playlistId:guid}", async (Guid playlistId, ClaimsPrincipal principal, MongoRepository repository, CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(principal, out Guid userId))
                return Results.Unauthorized();

            return await repository.DeletePlaylistAsync(playlistId, userId, cancellationToken)
                ? Results.NoContent()
                : Results.NotFound();
        });

        authorized.MapPost("/playlists/{playlistId:guid}/tracks", async (Guid playlistId, PlaylistTrackRequest request, ClaimsPrincipal principal, MongoRepository repository, CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(principal, out Guid userId))
                return Results.Unauthorized();

            try
            {
                return await repository.AddTrackAsync(playlistId, userId, request.TrackId, cancellationToken)
                    ? Results.NoContent()
                    : Results.NotFound();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "Invalid track id." });
            }
        });

        authorized.MapDelete("/playlists/{playlistId:guid}/tracks", async (Guid playlistId, string trackId, ClaimsPrincipal principal, MongoRepository repository, CancellationToken cancellationToken) =>
        {
            if (!TryGetUserId(principal, out Guid userId))
                return Results.Unauthorized();

            try
            {
                return await repository.RemoveTrackAsync(playlistId, userId, trackId, cancellationToken)
                    ? Results.NoContent()
                    : Results.NotFound();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "Invalid track id." });
            }
        });

        authorized.MapGet("/tracks", async (string? folder, string? prefix, ObjectStorageService storage, CancellationToken cancellationToken) =>
        {
            string requestedFolder = prefix ?? folder ?? string.Empty;
            if (prefix == null && requestedFolder.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                requestedFolder = string.Empty;
            if (requestedFolder.Length > 0 && !ObjectStorageService.IsSafeObjectKey(requestedFolder))
                return Results.BadRequest(new { error = "Invalid music folder." });

            return Results.Ok(await storage.ListTracksAsync(requestedFolder, cancellationToken));
        });

        authorized.MapGet("/media/stream-url", async (string? key, ObjectStorageService storage, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(key))
                return Results.BadRequest(new { error = "Media key is required." });

            StreamUrlResponse? result = await storage.CreateStreamUrlAsync(key, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        });

        authorized.MapGet("/media/cover-url", async (string? key, ObjectStorageService storage, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(key))
                return Results.BadRequest(new { error = "Artwork key is required." });

            var result = await storage.CreateArtworkUrlAsync(key, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        });

        authorized.MapGet("/media/resources", async (string? folder, ObjectStorageService storage, CancellationToken cancellationToken) =>
        {
            if (!PersikMusic.Core.CloudFolders.IsResourceFolder(folder))
                return Results.BadRequest(new { error = "Unknown resource folder." });

            return Results.Ok(await storage.ListResourcesAsync(folder!, cancellationToken));
        });

        authorized.MapGet("/media/lyrics", async (string? key, ObjectStorageService storage, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(key))
                return Results.BadRequest(new { error = "Lyrics key is required." });

            string? text = await storage.GetLyricsAsync(key, cancellationToken);
            return Results.Ok(new LyricsResponse(text));
        });
    }

    private static AuthenticationResponse CreateResponse(User user, TokenService tokens)
        => new(tokens.Create(user), ToResponse(user));

    private static UserResponse ToResponse(User user)
        => new(user.Id, user.Username, user.FavoriteDriveIds ?? new List<string>());

    private static PlaylistResponse ToResponse(Playlist playlist)
        => new(playlist.Id, playlist.Name, playlist.SongIds ?? new List<string>());

    private static Task<User?> GetCurrentUserAsync(ClaimsPrincipal principal, MongoRepository repository, CancellationToken cancellationToken)
        => TryGetUserId(principal, out Guid userId)
            ? repository.GetUserAsync(userId, cancellationToken)
            : Task.FromResult<User?>(null);

    private static bool TryGetUserId(ClaimsPrincipal principal, out Guid userId)
        => Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub"), out userId);
}

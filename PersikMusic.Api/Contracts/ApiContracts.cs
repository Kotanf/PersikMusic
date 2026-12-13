namespace PersikMusic.Api.Contracts;

public sealed record CredentialsRequest(string Username, string Password);
public sealed record RegistrationRequest(string Username, string Password, string? InviteCode);
public sealed record UserResponse(Guid Id, string Username, IReadOnlyList<string> FavoriteDriveIds);
public sealed record AuthenticationResponse(string AccessToken, UserResponse User);
public sealed record FavoritesRequest(IReadOnlyList<string> TrackIds);
public sealed record PlaylistRequest(string Name);
public sealed record PlaylistTrackRequest(string TrackId);
public sealed record PlaylistResponse(Guid Id, string Name, IReadOnlyList<string> SongIds);
public sealed record TrackResponse(string Id, string Title, string Artist, string CloudPath, string? CoverKey = null);
public sealed record StreamUrlResponse(string Url, DateTimeOffset ExpiresAtUtc);
public sealed record LyricsResponse(string? Text);

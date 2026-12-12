using System;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace PersikMusic.Models
{
    /// <summary>
    /// Лайкнутый трек пользователя. Отдельная коллекция, чтобы можно было
    /// эффективно отдавать "Мне нравится" списком и строить рекомендации.
    /// </summary>
    public sealed class LikedTrack
    {
        [BsonId]
        [BsonRepresentation(BsonType.String)]
        public Guid Id { get; set; } = Guid.NewGuid();

        [BsonRepresentation(BsonType.String)]
        public Guid UserId { get; set; }

        public string TrackId { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public DateTime LikedAtUtc { get; set; } = DateTime.UtcNow;
    }
}

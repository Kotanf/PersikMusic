#if !PERSIK_DESKTOP
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
#endif

namespace PersikMusic.Models
{
    public class Playlist
    {
#if !PERSIK_DESKTOP
        [BsonId]
        [BsonRepresentation(BsonType.String)]
#endif
        public Guid Id { get; set; }

        public string? Artwork { get; set; }
        public string Name { get; set; } = string.Empty;

#if !PERSIK_DESKTOP
        [BsonRepresentation(BsonType.String)]
#endif
        public Guid OwnerId { get; set; }

        public List<string> SongIds { get; set; } = new List<string>();
    }
}
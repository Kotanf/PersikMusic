using System;
using System.Collections.Generic;

namespace PersikMusic.Models
{
    /// <summary>
    /// Результат работы RecommendationService: набор треков и пояснение,
    /// почему они предложены (нужно для прозрачности UX: "потому что вы слушали X").
    /// </summary>
    public sealed class RecommendationResult
    {
        public string ReasonTitle { get; set; } = string.Empty;

        public string ReasonDetails { get; set; } = string.Empty;

        public List<Core.Track> Tracks { get; set; } = new();

        public DateTime GeneratedAtUtc { get; set; } = DateTime.UtcNow;

        /// <summary>Источник: "history", "likes", "ai", "radio", "trending".</summary>
        public string Source { get; set; } = string.Empty;
    }
}

using System.Collections.Generic;

namespace PersikMusic.Models
{
    /// <summary>
    /// Результат экспресс-анализа трека ИИ: настроение, акустический профиль и смарт-теги.
    /// </summary>
    public sealed class TrackInsight
    {
        public string Mood { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string AcousticProfile { get; init; } = string.Empty;
        public IReadOnlyList<string> Tags { get; init; } = new List<string>();
        public string RecommendationTip { get; init; } = string.Empty;
    }
}

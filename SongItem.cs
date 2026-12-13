using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PersikMusic.Models
{
    public partial class SongItem : INotifyPropertyChanged
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = "Persik Cloud";
        public string CloudPath { get; set; } = string.Empty;
        public string CoverKey { get; set; } = string.Empty;
        public string LyricsKey { get; set; } = string.Empty;
        public string? Lyrics { get; set; }
        public string? CoverUrl { get; set; }
        public string QualityBadge { get; set; } = "FLAC 24-bit";
        public bool IsHiRes { get; set; } = true;
        public string FolderName { get; set; } = "ALL";
        public string ArtistAndCloudFolder => string.IsNullOrEmpty(CloudPath) || string.IsNullOrEmpty(FolderName) || Artist == FolderName
            ? Artist
            : $"{Artist} · {FolderName}";
        public string DurationFormatted { get; set; } = "--:--";

        public override string ToString() => $"{Title} — {ArtistAndCloudFolder}";

        private int _displayIndex = 1;
        public int DisplayIndex
        {
            get => _displayIndex;
            set { _displayIndex = value; OnPropertyChanged(); }
        }

        // Зеркало для совместимости со старым кодом
        public string DriveId { get => Id; set => Id = value; }

        private bool _isFavorite;
        public bool IsFavorite
        {
            get => _isFavorite;
            set
            {
                _isFavorite = value;
                OnPropertyChanged();
                OnFavoriteChanged();
                OnPropertyChanged(nameof(FavoriteIcon));
            }
        }

        private bool _isPlaying;
        public bool IsPlaying
        {
            get => _isPlaying;
            set
            {
                _isPlaying = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PlayingBadge));
                OnPlayingChanged();
            }
        }

        public string PlayingBadge => IsPlaying ? "♪ сейчас играет" : string.Empty;
        public string FavoriteIcon => IsFavorite ? "❤" : "🤍";
        partial void OnFavoriteChanged();
        partial void OnPlayingChanged();

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

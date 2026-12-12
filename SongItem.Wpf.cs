using System.Windows.Media;

namespace PersikMusic.Models;

public partial class SongItem
{
    partial void OnFavoriteChanged() => OnPropertyChanged(nameof(FavoriteBrush));
    partial void OnPlayingChanged() => OnPropertyChanged(nameof(TitleBrush));

    public Brush FavoriteBrush => IsFavorite ? new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23)) : new SolidColorBrush(Color.FromRgb(0x8C, 0x90, 0x9B));
    public Brush TitleBrush => IsPlaying ? new SolidColorBrush(Color.FromRgb(0x00, 0x86, 0xF0)) : new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA));
}

using System;
using System.Collections.Generic;
using System.Linq;
using PersikMusic.Models;

namespace PersikMusic.Services
{
    public sealed partial class AiPlaylistService
    {

        public List<AiPlaylist> GenerateAiPlaylists(List<SongItem> allTracks)
        {
            if (allTracks == null || allTracks.Count == 0)
                return new List<AiPlaylist>();

            var playlists = new List<AiPlaylist>();

            // 1. 🏆 ХИТЫ 2026 (Главный сезонный флагман)
            var hits2026Songs = allTracks
                .OrderByDescending(s => s.IsFavorite)
                .ThenByDescending(s => s.IsHiRes)
                .Take(24)
                .ToList();

            string hits2026Cover = AiCoverArtGenerator.GetOrCreateCover(
                "hits-2026",
                "ХИТЫ",
                "2026",
                "✦ GROOVE AI EDITORIAL",
                "САМЫЕ ГРОМКИЕ ТРЕКИ ГОДА",
                CoverTheme.ElectricCyan);

            playlists.Add(new AiPlaylist
            {
                Id = "ai-hits-2026",
                Title = "ХИТЫ 2026",
                Subtitle = "Главные треки года",
                Description = "Самые популярные и прослушиваемые композиции 2026 года в бескомпромиссном качестве FLAC 24-bit.",
                GradientStart = "#005A9E",
                GradientEnd = "#071228",
                AccentColor = "#38E5FF",
                IconSymbol = "Trophy24",
                CoverUrl = !string.IsNullOrEmpty(hits2026Cover) ? hits2026Cover : hits2026Songs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl,
                Songs = hits2026Songs
            });

            // 2. 🚀 ХИТЫ 2027: PREVIEW (Саунд будущего)
            var hits2027Songs = allTracks
                .Where(s => CyberKeywords.Any(k => (s.Title + " " + s.Artist).Contains(k, StringComparison.OrdinalIgnoreCase))
                         || string.Equals(s.FolderName, "new", StringComparison.OrdinalIgnoreCase))
                .Take(20)
                .ToList();
            if (hits2027Songs.Count < 6) hits2027Songs = allTracks.Take(18).ToList();

            string hits2027Cover = AiCoverArtGenerator.GetOrCreateCover(
                "hits-2027",
                "ХИТЫ",
                "2027",
                "✦ FUTURE SOUNDSTAGE",
                "ТРЕНДЫ БУДУЩЕГО СЕЗОНА",
                CoverTheme.NeonViolet);

            playlists.Add(new AiPlaylist
            {
                Id = "ai-hits-2027",
                Title = "ХИТЫ 2027",
                Subtitle = "Саунд будущего",
                Description = "Футуристичные дропы, ультрасовременные синты и предвестники будущих музыкальных трендов 2027 года.",
                GradientStart = "#5A1E8A",
                GradientEnd = "#120624",
                AccentColor = "#E066FF",
                IconSymbol = "Sparkle24",
                CoverUrl = !string.IsNullOrEmpty(hits2027Cover) ? hits2027Cover : hits2027Songs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl,
                Songs = hits2027Songs
            });

            // 3. 🔥 Клубный Драйв 2026 (ai-energy)
            var energySongs = FilterByKeywordsOrFallback(allTracks, EnergyKeywords, 18);
            string energyCover = AiCoverArtGenerator.GetOrCreateCover(
                "energy-2026",
                "ДРАЙВ",
                "2026",
                "✦ MAX BASS • 3D SPATIAL",
                "ЭНЕРГИЯ И СУБ-БАС ДЛЯ РАЗГОНА",
                CoverTheme.FireCoral);

            playlists.Add(new AiPlaylist
            {
                Id = "ai-energy",
                Title = "Клубный Драйв 2026",
                Subtitle = "Максимальный кач & Бас",
                Description = "Заряжающий бит, мощный бас и драйвовые треки для тренировок и максимальной продуктивности.",
                GradientStart = "#BA1331",
                GradientEnd = "#1E0D1B",
                AccentColor = "#FF4655",
                IconSymbol = "Flame24",
                CoverUrl = !string.IsNullOrEmpty(energyCover) ? energyCover : energySongs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl,
                Songs = energySongs
            });

            // 4. 🌙 Ночной Чилл 2026 (ai-chill)
            var chillSongs = FilterByKeywordsOrFallback(allTracks, ChillKeywords, 18);
            string chillCover = AiCoverArtGenerator.GetOrCreateCover(
                "chill-2026",
                "ЧИЛЛ",
                "2026",
                "✦ LO-FI & AMBIENT",
                "АТМОСФЕРА СПОКОЙСТВИЯ И УЮТА",
                CoverTheme.MidnightBlue);

            playlists.Add(new AiPlaylist
            {
                Id = "ai-chill",
                Title = "Ночной Чилл 2026",
                Subtitle = "Релакс & Лоу-фай",
                Description = "Мягкие ритмы, теплая атмосфера и акустическое звучание для вечернего спокойствия и концентрации.",
                GradientStart = "#1E3264",
                GradientEnd = "#0B1528",
                AccentColor = "#4A90E2",
                IconSymbol = "WeatherMoon24",
                CoverUrl = !string.IsNullOrEmpty(chillCover) ? chillCover : chillSongs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl,
                Songs = chillSongs
            });

            // 5. 💎 Hi-Res 24-bit Studio Master (ai-hires)
            var hiResSongs = allTracks
                .Where(s => s.IsHiRes || s.QualityBadge.Contains("24-bit", StringComparison.OrdinalIgnoreCase) || s.QualityBadge.Contains("32-bit", StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.Artist)
                .ToList();

            if (hiResSongs.Count < 5)
            {
                hiResSongs = allTracks.Take(20).ToList();
            }

            string hiResCover = AiCoverArtGenerator.GetOrCreateCover(
                "hires-master",
                "HI-RES",
                "MASTER",
                "✦ BIT-PERFECT • 24-BIT",
                "СТУДИЙНЫЙ ОРИГИНАЛЬНЫЙ ЗВУК",
                CoverTheme.StudioGold);

            playlists.Add(new AiPlaylist
            {
                Id = "ai-hires",
                Title = "Hi-Res Studio Master",
                Subtitle = "Студийное 24-bit качество",
                Description = "Оригинальные несжатые мастер-записи без динамической компрессии. Идеально для ЦАПов и наушников.",
                GradientStart = "#783B1B",
                GradientEnd = "#1C140E",
                AccentColor = "#FF9A3D",
                IconSymbol = "HeadphonesSoundWave24",
                CoverUrl = !string.IsNullOrEmpty(hiResCover) ? hiResCover : hiResSongs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl,
                Songs = hiResSongs
            });

            // 6. 🚀 Киберпанк 2027 (ai-cyber)
            var cyberSongs = FilterByKeywordsOrFallback(allTracks, CyberKeywords, 16);
            string cyberCover = AiCoverArtGenerator.GetOrCreateCover(
                "cyber-2027",
                "КИБЕР",
                "2027",
                "✦ SYNTH & RETROWAVE",
                "НЕОНОВАЯ ЭСТЕТИКА БУДУЩЕГО",
                CoverTheme.CyberMagenta);

            playlists.Add(new AiPlaylist
            {
                Id = "ai-cyber",
                Title = "Киберпанк 2027",
                Subtitle = "Синтвейв & Неон",
                Description = "Неоновые синтезаторы, электронный грув и киберпанковская атмосфера 2027 года.",
                GradientStart = "#4B1B78",
                GradientEnd = "#170B24",
                AccentColor = "#B054FD",
                IconSymbol = "Sparkle24",
                CoverUrl = !string.IsNullOrEmpty(cyberCover) ? cyberCover : cyberSongs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl,
                Songs = cyberSongs
            });

            // 7. ✨ Свежие поступления (ai-new)
            var newFolderSongs = allTracks
                .Where(s => string.Equals(s.FolderName, "new", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (newFolderSongs.Count == 0)
            {
                newFolderSongs = allTracks.Take(15).ToList();
            }

            string newCover = AiCoverArtGenerator.GetOrCreateCover(
                "new-arrivals",
                "НОВИНКИ",
                "2026",
                "✦ PERSIK CLOUD • FRESH",
                "СВЕЖИЕ ТРЕКИ И РЕЛИЗЫ",
                CoverTheme.EmeraldTeal);

            playlists.Add(new AiPlaylist
            {
                Id = "ai-new",
                Title = "Свежие поступления",
                Subtitle = "Новинки Persik Cloud",
                Description = "Самые свежие загрузки в облачное хранилище в максимальном студийном качестве.",
                GradientStart = "#10523C",
                GradientEnd = "#0A241C",
                AccentColor = "#1ED760",
                IconSymbol = "New24",
                CoverUrl = !string.IsNullOrEmpty(newCover) ? newCover : newFolderSongs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl,
                Songs = newFolderSongs
            });

            // 8. 🎖️ Легендарный архив (9may)
            var maySongs = allTracks
                .Where(s => string.Equals(s.FolderName, "9may", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (maySongs.Count > 0)
            {
                string mayCover = AiCoverArtGenerator.GetOrCreateCover(
                    "legend-9may",
                    "АРХИВ",
                    "9 МАЯ",
                    "✦ РЕТРОСПЕКТИВА • РЕМАСТЕР",
                    "КОЛЛЕКЦИЯ ИСТОРИЧЕСКИХ ПЕСЕН",
                    CoverTheme.RetroSunset);

                playlists.Add(new AiPlaylist
                {
                    Id = "ai-9may",
                    Title = "Легендарный Архив (9 Мая)",
                    Subtitle = "Ретроспектива и классика",
                    Description = "Коллекция памятных композиций и исторических песен победы в ремастированном звуке.",
                    GradientStart = "#872B15",
                    GradientEnd = "#260F0A",
                    AccentColor = "#FF5722",
                    IconSymbol = "Ribbon24",
                    CoverUrl = !string.IsNullOrEmpty(mayCover) ? mayCover : maySongs.FirstOrDefault(s => !string.IsNullOrEmpty(s.CoverUrl))?.CoverUrl,
                    Songs = maySongs
                });
            }

            return playlists;
        }

    }
}

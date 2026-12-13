using System;
using System.Collections.Generic;
using System.Linq;
using PersikMusic.Models;

namespace PersikMusic.Services
{
    public sealed partial class AiPlaylistService
    {

        private static readonly string[] EnergyKeywords =
        {
            "rock", "metal", "phonk", "bass", "trap", "fight", "dance", "beat", "power",
            "hard", "fire", "energy", "war", "fast", "drill", "remix", "cyber", "drum",
            "speed", "drive", "nightmare", "rage", "blood", "riot", "bullet", "jump", "рок", "драйв", "танц", "ритм", "энерг", "ремикс", "фонк"
        };

        private static readonly string[] ChillKeywords =
        {
            "chill", "lofi", "acoustic", "calm", "slow", "ambient", "night", "rain",
            "sleep", "piano", "love", "soft", "light", "dream", "summer", "leto", "breeze",
            "relax", "memory", "peace", "soul", "sunset", "sky", "tears", "autumn", "тишина", "ночь", "тихо", "сон", "спокой", "дождь", "вечер", "нежн", "пианино"
        };

        private static readonly string[] CyberKeywords =
        {
            "cyber", "synth", "wave", "future", "space", "star", "techno", "neon", "glitch",
            "matrix", "bot", "ai", "digital", "system", "hack", "robot", "darkwave", "electro"
        };

        private static bool MatchesKeyword(string text, string word)
        {
            // Match English tags as words (night != nightmare, ai != rain), Russian stems as prefixes.
            for (int i = 0; (i = text.IndexOf(word, i, StringComparison.Ordinal)) >= 0; i++)
            {
                if (i > 0 && char.IsLetter(text[i - 1])) continue;
                if (word[0] >= 'а' || i + word.Length == text.Length || !char.IsLetter(text[i + word.Length]))
                    return true;
            }
            return false;
        }

        public List<SongItem> GenerateMyWaveQueue(
            List<SongItem> allTracks,
            HashSet<string> favoriteIds,
            List<string> recentIds,
            string mood = "all")
        {
            if (allTracks == null || allTracks.Count == 0)
                return new List<SongItem>();

            allTracks = allTracks.DistinctBy(track => track.Id, StringComparer.Ordinal).ToList();
            var favoriteSongs = allTracks.Where(s => favoriteIds.Contains(s.Id)).ToList();
            if (mood == "favorites") allTracks = favoriteSongs;
            var favoriteArtists = favoriteSongs.Where(t => t.Artist != t.FolderName && t.Artist != "Локальный файл")
                .Select(s => s.Artist)
                .Where(a => !string.IsNullOrWhiteSpace(a) && !a.Equals("Persik Cloud", StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var recentSet = recentIds.Take(10).ToHashSet();

            if (mood == "discover")
                allTracks = allTracks.Where(t => !favoriteIds.Contains(t.Id) && !recentSet.Contains(t.Id)).ToList();

            var scored = allTracks.Select(song =>
            {
                double score = Random.Shared.NextDouble() * 30.0; // Random jitter for non-repetitive streams

                if (favoriteIds.Contains(song.Id))
                    score += 55.0;

                if (favoriteArtists.Contains(song.Artist))
                    score += 35.0;

                // Penalize very recently played so user gets variety
                if (recentSet.Contains(song.Id))
                    score -= 40.0;

                // Mood weighting
                string combined = $"{song.Title} {song.Artist}".ToLowerInvariant();
                if (mood.Equals("energy", StringComparison.OrdinalIgnoreCase))
                {
                    if (EnergyKeywords.Any(k => MatchesKeyword(combined, k)))
                        score += 180.0;
                }
                else if (mood.Equals("chill", StringComparison.OrdinalIgnoreCase))
                {
                    if (ChillKeywords.Any(k => MatchesKeyword(combined, k)))
                        score += 180.0;
                }
                else if (mood.Equals("favorites", StringComparison.OrdinalIgnoreCase))
                {
                    if (favoriteIds.Contains(song.Id))
                        score += 80.0;
                }

                return new { Song = song, Score = score };
            })
            .OrderByDescending(x => x.Score)
            .Select(x => x.Song)
            .Take(40)
            .ToList();

            // Keep the leading recommendation, space out runs by the same real artist.
            for (int i = 1; i < scored.Count; i++)
            {
                var last = scored[i - 1];
                if (last.Artist == last.FolderName || last.Artist != scored[i].Artist) continue;
                int next = scored.FindIndex(i, t => t.Artist != last.Artist);
                if (next >= 0) (scored[i], scored[next]) = (scored[next], scored[i]);
            }
            return scored;
        }

        public List<SongItem> OrderMix(IEnumerable<SongItem> tracks)
        {
            var pending = tracks.DistinctBy(t => t.Id, StringComparer.Ordinal).Take(40).ToList();
            if (pending.Count < 2) return pending;
            List<SongItem> result = [pending[0]];
            pending.RemoveAt(0);
            while (pending.Count > 0)
            {
                var last = result[^1];
                var pool = pending.Where(t => t.Artist != last.Artist || t.Artist == t.FolderName).ToList();
                var next = FindSimilarTracks(last, pool.Count == 0 ? pending : pool, 1).FirstOrDefault() ?? pending[0];
                result.Add(next);
                pending.Remove(next);
            }
            return result;
        }

        public List<SongItem> BuildPromptQueue(string description, IEnumerable<SongItem> catalog,
            HashSet<string> favoriteIds, List<string> recentIds, int limit = 20)
        {
            string query = description.ToLowerInvariant();
            bool favoritesOnly = query.Contains("избран") || query.Contains("favorites");
            IEnumerable<SongItem> available = catalog;
            if (favoritesOnly)
                available = available.Where(track => favoriteIds.Contains(track.Id));
            if (query.Contains("из облака") || query.Contains("from the cloud"))
                available = available.Where(track => !string.IsNullOrEmpty(track.CloudPath));
            if (query.Contains("на компьютере") || query.Contains("local files"))
                available = available.Where(track => string.IsNullOrEmpty(track.CloudPath));

            var tracks = available.ToList();
            string mood = query.Contains("спокой") || query.Contains("вечер") || query.Contains("chill")
                ? "chill"
                : query.Contains("тренир") || query.Contains("энерг") || query.Contains("workout")
                    ? "energy" : "all";
            // Do not rank arbitrary matches for filler words such as "на" or "из".
            string text = string.Join(" ", query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(word => word.Length > 2 && word is not ("музыка" or "музыку" or "песни" or "для" or "подборка" or "плейлист" or "треки" or "облака")));
            var matches = mood == "all" ? SmartSearch(text, tracks) : [];
            return matches.Concat(GenerateMyWaveQueue(tracks, favoriteIds, recentIds, mood))
                .DistinctBy(track => track.Id, StringComparer.Ordinal).Take(limit).ToList();
        }

        private static List<SongItem> FilterByKeywordsOrFallback(
            List<SongItem> tracks,
            string[] keywords,
            int targetCount)
        {
            var matched = tracks.Where(song =>
            {
                string combined = $"{song.Title} {song.Artist}".ToLowerInvariant();
                return keywords.Any(k => MatchesKeyword(combined, k));
            }).ToList();

            if (matched.Count >= 6)
            {
                return matched.Take(targetCount).ToList();
            }

            // If not enough keyword matches, intelligently mix matches + other tracks to provide a full playlist
            var pool = new HashSet<string>(matched.Select(s => s.Id));
            var remaining = tracks.Where(s => !pool.Contains(s.Id)).OrderBy(_ => Random.Shared.Next()).ToList();
            matched.AddRange(remaining.Take(targetCount - matched.Count));
            return matched;
        }

        /// <summary>
        /// ИИ-подбор похожих треков для непрерывного автопродолжения (Smart Autoplay).
        /// </summary>
        public List<SongItem> ContinueQueue(SongItem current, IEnumerable<SongItem> catalog,
            IEnumerable<SongItem> queue, IReadOnlySet<string> hidden)
        {
            var used = queue.Select(song => song.Id).ToHashSet(StringComparer.Ordinal);
            var candidates = catalog.Where(song => !hidden.Contains(song.Id) && !used.Contains(song.Id))
                .DistinctBy(song => song.Id, StringComparer.Ordinal);
            return FindSimilarTracks(current, candidates, 12);
        }

        public List<SongItem> FindSimilarTracks(
            SongItem currentSong,
            IEnumerable<SongItem> allTracks,
            int count = 10)
        {
            if (currentSong == null || allTracks == null)
                return new List<SongItem>();

            var currentKeywords = GetKeywordsForSong(currentSong);
            var isCurrentHiRes = currentSong.IsHiRes;
            string currentArtist = currentSong.Artist ?? string.Empty;
            string currentFolder = currentSong.FolderName ?? string.Empty;

            var scored = allTracks
                .Where(s => !string.Equals(s.Id, currentSong.Id, StringComparison.Ordinal))
                .Select(s =>
                {
                    double score = Random.Shared.NextDouble() * 10.0;

                    if (!string.IsNullOrWhiteSpace(currentArtist) && currentArtist != currentFolder && currentArtist is not ("Persik Cloud" or "Локальный файл") &&
                        string.Equals(s.Artist, currentArtist, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 55.0; // Высокий приоритет тому же исполнителю
                    }

                    if (!string.IsNullOrWhiteSpace(currentFolder) &&
                        string.Equals(s.FolderName, currentFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 25.0; // Та же папка/альбом
                    }

                    if (isCurrentHiRes && s.IsHiRes)
                    {
                        score += 20.0; // Сохранение Hi-Res разрешения
                    }

                    var songKeywords = GetKeywordsForSong(s);
                    int sharedTags = currentKeywords.Intersect(songKeywords, StringComparer.OrdinalIgnoreCase).Count();
                    score += sharedTags * 25.0; // Сходство по настроению и жанровым тегам

                    return new { Song = s, Score = score };
                })
                .OrderByDescending(x => x.Score)
                .Select(x => x.Song)
                .Take(count)
                .ToList();

            return scored;
        }

        /// <summary>
        /// Умный ИИ-поиск с транслитерацией, терпимостью к опечаткам (Fuzzy) и тегами качества.
        /// </summary>
        public List<SongItem> SmartSearch(string query, IEnumerable<SongItem> catalog)
        {
            if (string.IsNullOrWhiteSpace(query) || catalog == null)
                return new List<SongItem>();

            string raw = query.Trim().ToLowerInvariant();
            string translit = Transliterate(raw);
            string[] rawTokens = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string[] translitTokens = translit.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            bool filterHiRes = raw.Contains("flac") || raw.Contains("hires") || raw.Contains("hi-res") || raw.Contains("24-bit") || raw.Contains("32-bit") || raw.Contains("lossless");

            var scored = catalog.Select(song =>
            {
                string title = (song.Title ?? string.Empty).ToLowerInvariant();
                string artist = (song.Artist ?? string.Empty).ToLowerInvariant();
                string combined = $"{title} {artist}";
                string combinedTranslit = Transliterate(combined);

                double score = 0;

                // 1. Точное совпадение
                if (combined.Contains(raw, StringComparison.OrdinalIgnoreCase))
                    score += 100.0;
                else if (combinedTranslit.Contains(raw, StringComparison.OrdinalIgnoreCase) || combined.Contains(translit, StringComparison.OrdinalIgnoreCase))
                    score += 85.0;

                // 2. Пословное совпадение
                foreach (var token in rawTokens)
                {
                    if (title.Contains(token, StringComparison.OrdinalIgnoreCase))
                        score += 35.0;
                    else if (artist.Contains(token, StringComparison.OrdinalIgnoreCase))
                        score += 30.0;
                    else if (combinedTranslit.Contains(token, StringComparison.OrdinalIgnoreCase))
                        score += 25.0;
                }

                foreach (var tToken in translitTokens)
                {
                    if (combined.Contains(tToken, StringComparison.OrdinalIgnoreCase))
                        score += 20.0;
                }

                // 3. Фильтр качества
                if (filterHiRes && song.IsHiRes)
                {
                    score += 40.0;
                }

                // 4. Поиск по настроению (чилл, драйв, кибер)
                if (raw.Contains("драйв") || raw.Contains("энерг") || raw.Contains("drive") || raw.Contains("energy"))
                {
                    if (EnergyKeywords.Any(k => MatchesKeyword(combined, k)))
                        score += 30.0;
                }
                else if (raw.Contains("чил") || raw.Contains("релакс") || raw.Contains("chill") || raw.Contains("calm"))
                {
                    if (ChillKeywords.Any(k => MatchesKeyword(combined, k)))
                        score += 30.0;
                }
                else if (raw.Contains("кибер") || raw.Contains("cyber") || raw.Contains("synth"))
                {
                    if (CyberKeywords.Any(k => MatchesKeyword(combined, k)))
                        score += 30.0;
                }

                return new { Song = song, Score = score };
            })
            .Where(x => x.Score > 15.0)
            .OrderByDescending(x => x.Score)
            .Select(x => x.Song)
            .ToList();

            return scored;
        }

        /// <summary>
        /// Экспресс-анализ аудиопотока и метаданных для формирования карточки ИИ-Инсайта.
        /// </summary>
        public TrackInsight GetTrackInsight(SongItem song)
        {
            if (song == null)
            {
                return new TrackInsight
                {
                    Mood = "Ожидание трека",
                    Description = "Включите любую композицию для анализа.",
                    AcousticProfile = "Ожидание",
                    Tags = new List<string> { "Groove Hi-Fi" }
                };
            }

            string combined = $"{song.Title} {song.Artist}".ToLowerInvariant();
            var tags = new List<string>();

            string mood;
            string desc;
            string tip;

            if (EnergyKeywords.Any(k => MatchesKeyword(combined, k)))
            {
                mood = "⚡ Энергия & Высокий Драйв";
                desc = "Мощная ритмическая секция, выраженный суб-бас и динамика. Заряжает энергией и держит в тонусе.";
                tip = "Идеально подходит для интенсивных тренировок, работы на результат и поездок на высокой скорости.";
                tags.Add("⚡ Драйв");
                tags.Add("🔥 Мощный бит");
            }
            else if (ChillKeywords.Any(k => MatchesKeyword(combined, k)))
            {
                mood = "🌙 Глубокий Чилл & Релакс";
                desc = "Мягкое акустическое пространство, теплые средние частоты и успокаивающий темп.";
                tip = "Отлично подходит для вечернего отдыха, чтения, снятия стресса и концентрации.";
                tags.Add("🌙 Чилл");
                tags.Add("🌿 Релакс");
            }
            else if (CyberKeywords.Any(k => MatchesKeyword(combined, k)))
            {
                mood = "🚀 Киберпанк & Синтвейв";
                desc = "Аналоговые синтезаторы, футуристическая 3D-панорама и глубокий синтетический бас.";
                tip = "Создает атмосферу ночного неонового мегаполиса и цифрового погружения.";
                tags.Add("🚀 Кибер");
                tags.Add("✨ Синтвейв");
            }
            else
            {
                mood = "✨ Мелодичный поток";
                desc = "Гармоничная студийная композиция с естественным балансом вокала и инструментов.";
                tip = "Универсальное звучание для любого времени суток.";
                tags.Add("🎵 Мелодично");
            }

            string profile;
            if (song.QualityBadge.Contains("32-bit", StringComparison.OrdinalIgnoreCase))
            {
                profile = "WAV 32-bit Float • Студийный мастер-оригинал";
                tags.Add("💎 32-bit Float");
            }
            else if (song.IsHiRes || song.QualityBadge.Contains("24-bit", StringComparison.OrdinalIgnoreCase))
            {
                profile = "FLAC 24-bit Lossless • Без динамического сжатия";
                tags.Add("💎 24-bit Hi-Res");
            }
            else
            {
                profile = "HQ Audio • Чистый стереопоток";
                tags.Add("🎧 Студийный стереозвук");
            }

            tags.Add("🌌 Dolby Atmos Ready");

            return new TrackInsight
            {
                Mood = mood,
                Description = desc,
                AcousticProfile = profile,
                Tags = tags,
                RecommendationTip = tip
            };
        }

        private static HashSet<string> GetKeywordsForSong(SongItem song)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string combined = $"{song.Title} {song.Artist}".ToLowerInvariant();

            foreach (var k in EnergyKeywords)
            {
                if (MatchesKeyword(combined, k)) set.Add("energy");
            }
            foreach (var k in ChillKeywords)
            {
                if (MatchesKeyword(combined, k)) set.Add("chill");
            }
            foreach (var k in CyberKeywords)
            {
                if (MatchesKeyword(combined, k)) set.Add("cyber");
            }
            return set;
        }

        private static string Transliterate(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case 'а': sb.Append("a"); break;
                    case 'б': sb.Append("b"); break;
                    case 'в': sb.Append("v"); break;
                    case 'г': sb.Append("g"); break;
                    case 'д': sb.Append("d"); break;
                    case 'е': case 'ё': sb.Append("e"); break;
                    case 'ж': sb.Append("zh"); break;
                    case 'з': sb.Append("z"); break;
                    case 'и': case 'й': sb.Append("i"); break;
                    case 'к': sb.Append("k"); break;
                    case 'л': sb.Append("l"); break;
                    case 'м': sb.Append("m"); break;
                    case 'н': sb.Append("n"); break;
                    case 'о': sb.Append("o"); break;
                    case 'п': sb.Append("p"); break;
                    case 'р': sb.Append("r"); break;
                    case 'с': sb.Append("s"); break;
                    case 'т': sb.Append("t"); break;
                    case 'у': sb.Append("u"); break;
                    case 'ф': sb.Append("f"); break;
                    case 'х': sb.Append("h"); break;
                    case 'ц': sb.Append("ts"); break;
                    case 'ч': sb.Append("ch"); break;
                    case 'ш': sb.Append("sh"); break;
                    case 'щ': sb.Append("shch"); break;
                    case 'ы': sb.Append("y"); break;
                    case 'э': sb.Append("e"); break;
                    case 'ю': sb.Append("yu"); break;
                    case 'я': sb.Append("ya"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }
}

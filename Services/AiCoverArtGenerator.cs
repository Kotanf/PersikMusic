using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PersikMusic.Services
{
    public enum CoverTheme
    {
        ElectricCyan,   // Deep navy to electric cyan / azure (Hits 2026)
        NeonViolet,     // Deep obsidian purple to neon magenta / violet (Hits 2027)
        FireCoral,      // Dark crimson to radiant coral / flame orange (Energy / Dance 2026)
        MidnightBlue,   // Dark sapphire to teal / sky blue (Chill 2026)
        CyberMagenta,   // Cyberpunk deep violet to hot pink / cyan (Cyberpunk 2027)
        StudioGold,     // Rich espresso black to amber / luxury gold (Hi-Res Master)
        EmeraldTeal,    // Forest black to luminous emerald / mint (Fresh / New)
        RetroSunset     // Deep burgundy to sunset orange / yellow
    }

    /// <summary>
    /// Автоматический генератор высококачественных обложек студийного уровня для ИИ-плейлистов и смарт-миксов.
    /// Создаёт современные обложки в стиле Spotify Editorial / Apple Music / Groove Music с динамическими
    /// градиентами, акустическими кольцами, эквалайзерными элементами и крупной акцентной типографикой (ХИТЫ 2026, 2027 и т.д.).
    /// </summary>
    public static class AiCoverArtGenerator
    {
        private static readonly string CacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PersikMusic",
            "AiCovers");

        public static string GetOrCreateCover(
            string cacheKey,
            string mainTitle,
            string accentYearOrFeature,
            string badgeText = "✦ GROOVE AI EDITORIAL",
            string subtitle = "САМЫЕ ГРОМКИЕ ТРЕКИ СЕЗОНА",
            CoverTheme theme = CoverTheme.ElectricCyan)
        {
            try
            {
                if (!Directory.Exists(CacheDir))
                {
                    Directory.CreateDirectory(CacheDir);
                }

                string safeKey = SanitizeFilename(cacheKey);
                string filePath = Path.Combine(CacheDir, $"{safeKey}.png");

                if (File.Exists(filePath) && new FileInfo(filePath).Length > 2048)
                {
                    return filePath;
                }

                if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                {
                    GenerateAndSaveCover(filePath, mainTitle, accentYearOrFeature, badgeText, subtitle, theme);
                }
                else
                {
                    var thread = new Thread(() =>
                    {
                        try
                        {
                            GenerateAndSaveCover(filePath, mainTitle, accentYearOrFeature, badgeText, subtitle, theme);
                        }
                        catch
                        {
                            // Ignore generation error in fallback thread
                        }
                    });
#pragma warning disable CA1416
                    thread.SetApartmentState(ApartmentState.STA);
#pragma warning restore CA1416
                    thread.Start();
                    thread.Join(3000);
                }

                if (File.Exists(filePath))
                {
                    return filePath;
                }
            }
            catch
            {
                // Graceful fallback if filesystem or GDI fails
            }

            return string.Empty;
        }

        /// <summary>
        /// Автоматически генерирует дизайнерскую обложку для любого плейлиста,
        /// определяя год (2026, 2027) и стилистику по названию.
        /// </summary>
        public static string GenerateCustomPlaylistCover(string playlistTitle, string? subtitle = null)
        {
            if (string.IsNullOrWhiteSpace(playlistTitle))
                return string.Empty;

            string title = playlistTitle.Trim();
            string mainWord = "ХИТЫ";
            string accentWord = "2026";
            CoverTheme theme = CoverTheme.ElectricCyan;

            if (title.Contains("2027"))
            {
                accentWord = "2027";
                theme = CoverTheme.NeonViolet;
            }
            else if (title.Contains("2026"))
            {
                accentWord = "2026";
                theme = CoverTheme.ElectricCyan;
            }
            else if (title.Contains("2025"))
            {
                accentWord = "2025";
                theme = CoverTheme.RetroSunset;
            }

            string lower = title.ToLowerInvariant();
            if (lower.Contains("хит") || lower.Contains("hit") || lower.Contains("топ") || lower.Contains("top"))
            {
                mainWord = "ХИТЫ";
                if (!title.Contains("2027")) theme = CoverTheme.ElectricCyan;
            }
            else if (lower.Contains("драйв") || lower.Contains("energy") || lower.Contains("бас") || lower.Contains("bass") || lower.Contains("rock"))
            {
                mainWord = "ДРАЙВ";
                theme = CoverTheme.FireCoral;
            }
            else if (lower.Contains("чилл") || lower.Contains("chill") || lower.Contains("relax") || lower.Contains("lofi"))
            {
                mainWord = "ЧИЛЛ";
                theme = CoverTheme.MidnightBlue;
            }
            else if (lower.Contains("кибер") || lower.Contains("cyber") || lower.Contains("synth") || lower.Contains("wave"))
            {
                mainWord = "КИБЕР";
                theme = CoverTheme.CyberMagenta;
            }
            else if (lower.Contains("hi-res") || lower.Contains("flac") || lower.Contains("master"))
            {
                mainWord = "HI-RES";
                accentWord = "MASTER";
                theme = CoverTheme.StudioGold;
            }
            else
            {
                var words = title.Split(new[] { ' ', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length > 0) mainWord = words[0].ToUpperInvariant();
                if (words.Length > 1) accentWord = words[1].ToUpperInvariant();
            }

            string cacheKey = $"custom_{SanitizeFilename(title.ToLowerInvariant())}";
            string sub = subtitle ?? "ПЕРСОНАЛЬНЫЙ ИИ-ПЛЕЙЛИСТ GROOVE";
            return GetOrCreateCover(cacheKey, mainWord, accentWord, "✦ GROOVE AI EDITORIAL", sub, theme);
        }

        private static void GenerateAndSaveCover(
            string filePath,
            string mainTitle,
            string accentYearOrFeature,
            string badgeText,
            string subtitle,
            CoverTheme theme)
        {
            const int width = 512;
            const int height = 512;
            const double dpi = 96.0;

            var (bgStart, bgMid, bgEnd, accentColor, glowColor) = GetThemeColors(theme);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                // 1. Фон: глубокий диагональный градиент
                var bgGradient = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1)
                };
                bgGradient.GradientStops.Add(new GradientStop(bgStart, 0.0));
                bgGradient.GradientStops.Add(new GradientStop(bgMid, 0.52));
                bgGradient.GradientStops.Add(new GradientStop(bgEnd, 1.0));
                dc.DrawRectangle(bgGradient, null, new Rect(0, 0, width, height));

                // 2. Радиальный амбиентный неоновый ореол в правом верхнем углу
                var auraBrush = new RadialGradientBrush
                {
                    Center = new Point(0.82, 0.22),
                    GradientOrigin = new Point(0.82, 0.22),
                    RadiusX = 0.65,
                    RadiusY = 0.65
                };
                auraBrush.GradientStops.Add(new GradientStop(Color.FromArgb(110, glowColor.R, glowColor.G, glowColor.B), 0.0));
                auraBrush.GradientStops.Add(new GradientStop(Color.FromArgb(30, glowColor.R, glowColor.G, glowColor.B), 0.45));
                auraBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
                dc.DrawRectangle(auraBrush, null, new Rect(0, 0, width, height));

                // Вторичный мягкий ореол в левом нижнем углу
                var secondaryAura = new RadialGradientBrush
                {
                    Center = new Point(0.15, 0.85),
                    GradientOrigin = new Point(0.15, 0.85),
                    RadiusX = 0.50,
                    RadiusY = 0.50
                };
                secondaryAura.GradientStops.Add(new GradientStop(Color.FromArgb(50, accentColor.R, accentColor.G, accentColor.B), 0.0));
                secondaryAura.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
                dc.DrawRectangle(secondaryAura, null, new Rect(0, 0, width, height));

                // 3. Акустические кольца (soundwave ripples)
                var ringCenter = new Point(390, 150);
                var ringPen1 = new Pen(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), 1.5);
                var ringPen2 = new Pen(new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)), 1.0);
                var ringPen3 = new Pen(new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)), 1.0);
                dc.DrawEllipse(null, ringPen1, ringCenter, 65, 65);
                dc.DrawEllipse(null, ringPen2, ringCenter, 125, 125);
                dc.DrawEllipse(null, ringPen3, ringCenter, 195, 195);

                // 4. Стилизованные полосы эквалайзера в верхнем правом секторе
                var barBrush = new SolidColorBrush(Color.FromArgb(160, glowColor.R, glowColor.G, glowColor.B));
                double[] barHeights = { 14, 28, 44, 32, 20, 36, 16 };
                double barStartX = 416;
                double barBaseY = 92;
                for (int i = 0; i < barHeights.Length; i++)
                {
                    double h = barHeights[i];
                    dc.DrawRoundedRectangle(barBrush, null, new Rect(barStartX + (i * 9), barBaseY - h, 4, h), 2, 2);
                }

                // 5. Верхний бейдж категории (Pill Badge)
                var typefaceSegoe = new Typeface("Segoe UI Variable, Segoe UI");

                var badgeFormatted = new FormattedText(
                    badgeText,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typefaceSegoe,
                    11.5,
                    Brushes.White,
                    1.25);
                badgeFormatted.SetFontWeight(FontWeights.Bold);

                double badgeWidth = badgeFormatted.Width + 24;
                double badgeHeight = 28;
                var badgeRect = new Rect(36, 36, badgeWidth, badgeHeight);
                var badgeBg = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0));
                var badgePen = new Pen(new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), 1.0);
                dc.DrawRoundedRectangle(badgeBg, badgePen, badgeRect, 14, 14);
                dc.DrawText(badgeFormatted, new Point(48, 41.5));

                // 6. Главный заголовок (например, "ХИТЫ" или "КЛУБНЫЙ ДРАЙВ")
                var titleFormatted = new FormattedText(
                    mainTitle.ToUpperInvariant(),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typefaceSegoe,
                    48.0,
                    Brushes.White,
                    1.25);
                titleFormatted.SetFontWeight(FontWeights.Black);

                // Тень для заголовка
                var shadowBrush = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0));
                var titleShadow = new FormattedText(
                    mainTitle.ToUpperInvariant(),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typefaceSegoe,
                    48.0,
                    shadowBrush,
                    1.25);
                titleShadow.SetFontWeight(FontWeights.Black);

                dc.DrawText(titleShadow, new Point(38, 202));
                dc.DrawText(titleFormatted, new Point(36, 200));

                // 7. Крупный год / Акцент (например, "2026", "2027" или "MASTER")
                var accentBrush = new SolidColorBrush(accentColor);
                var yearFormatted = new FormattedText(
                    accentYearOrFeature,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typefaceSegoe,
                    68.0,
                    accentBrush,
                    1.25);
                yearFormatted.SetFontWeight(FontWeights.ExtraBold);

                var yearShadow = new FormattedText(
                    accentYearOrFeature,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typefaceSegoe,
                    68.0,
                    shadowBrush,
                    1.25);
                yearShadow.SetFontWeight(FontWeights.ExtraBold);

                dc.DrawText(yearShadow, new Point(38, 267));
                dc.DrawText(yearFormatted, new Point(36, 265));

                // 8. Разделительная декоративная черта
                var accentLineBrush = new LinearGradientBrush(accentColor, glowColor, 0.0);
                dc.DrawRoundedRectangle(accentLineBrush, null, new Rect(36, 385, 72, 4), 2, 2);

                // 9. Подзаголовок (например, "САМЫЕ ГРОМКИЕ ТРЕКИ СЕЗОНА")
                var subFormatted = new FormattedText(
                    subtitle.ToUpperInvariant(),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typefaceSegoe,
                    12.5,
                    new SolidColorBrush(Color.FromRgb(220, 225, 238)),
                    1.25);
                subFormatted.SetFontWeight(FontWeights.Bold);
                dc.DrawText(subFormatted, new Point(36, 404));

                // 10. Нижний лейбл качества и бренда
                var footerFormatted = new FormattedText(
                    "FLAC 24-BIT • BIT-PERFECT • DOLBY ATMOS 3D",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typefaceSegoe,
                    10.0,
                    new SolidColorBrush(Color.FromArgb(180, 160, 168, 186)),
                    1.25);
                footerFormatted.SetFontWeight(FontWeights.SemiBold);
                dc.DrawText(footerFormatted, new Point(36, 428));

                // 11. Водяной знак Persik AI в правом нижнем углу
                var brandFormatted = new FormattedText(
                    "PERSIK AI",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typefaceSegoe,
                    10.5,
                    new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
                    1.25);
                brandFormatted.SetFontWeight(FontWeights.Bold);
                dc.DrawText(brandFormatted, new Point(418, 442));
            }

            var rtb = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
            rtb.Render(visual);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));

            using var stream = File.Create(filePath);
            encoder.Save(stream);
        }

        private static (Color bgStart, Color bgMid, Color bgEnd, Color accent, Color glow) GetThemeColors(CoverTheme theme)
        {
            return theme switch
            {
                CoverTheme.ElectricCyan => (
                    Color.FromRgb(10, 20, 42),
                    Color.FromRgb(15, 42, 80),
                    Color.FromRgb(0, 110, 210),
                    Color.FromRgb(56, 229, 255),
                    Color.FromRgb(0, 162, 255)),

                CoverTheme.NeonViolet => (
                    Color.FromRgb(30, 10, 48),
                    Color.FromRgb(62, 18, 98),
                    Color.FromRgb(130, 28, 200),
                    Color.FromRgb(220, 110, 255),
                    Color.FromRgb(176, 84, 253)),

                CoverTheme.FireCoral => (
                    Color.FromRgb(48, 10, 18),
                    Color.FromRgb(102, 18, 32),
                    Color.FromRgb(210, 36, 56),
                    Color.FromRgb(255, 94, 94),
                    Color.FromRgb(255, 70, 85)),

                CoverTheme.MidnightBlue => (
                    Color.FromRgb(12, 24, 44),
                    Color.FromRgb(18, 48, 78),
                    Color.FromRgb(28, 88, 134),
                    Color.FromRgb(96, 205, 255),
                    Color.FromRgb(0, 183, 195)),

                CoverTheme.CyberMagenta => (
                    Color.FromRgb(40, 12, 60),
                    Color.FromRgb(84, 18, 102),
                    Color.FromRgb(216, 28, 120),
                    Color.FromRgb(255, 78, 172),
                    Color.FromRgb(56, 229, 255)),

                CoverTheme.StudioGold => (
                    Color.FromRgb(32, 20, 10),
                    Color.FromRgb(82, 48, 18),
                    Color.FromRgb(178, 110, 28),
                    Color.FromRgb(255, 194, 64),
                    Color.FromRgb(255, 154, 61)),

                CoverTheme.EmeraldTeal => (
                    Color.FromRgb(10, 36, 26),
                    Color.FromRgb(14, 76, 52),
                    Color.FromRgb(24, 154, 98),
                    Color.FromRgb(52, 238, 158),
                    Color.FromRgb(30, 215, 96)),

                CoverTheme.RetroSunset => (
                    Color.FromRgb(42, 14, 24),
                    Color.FromRgb(118, 32, 38),
                    Color.FromRgb(214, 82, 30),
                    Color.FromRgb(255, 170, 50),
                    Color.FromRgb(255, 106, 0)),

                _ => (
                    Color.FromRgb(14, 26, 48),
                    Color.FromRgb(24, 52, 92),
                    Color.FromRgb(0, 134, 240),
                    Color.FromRgb(56, 229, 255),
                    Color.FromRgb(0, 162, 255))
            };
        }

        private static string SanitizeFilename(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0)
                {
                    chars[i] = '_';
                }
            }
            return new string(chars);
        }
    }
}

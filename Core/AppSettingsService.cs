using System.IO;
using System.Collections.Generic;
using System.Text.Json;

namespace PersikMusic.Core
{
    public sealed class AppSettings
    {
        public float DefaultVolume { get; set; } = 0.7f;
        public bool SendDiagnostics { get; set; } = true;
        public bool SmoothTransitions { get; set; } = true;
        public double FadeSeconds { get; set; } = 1.5;
        public bool DjEnabled { get; set; }
        public bool ReduceMotion { get; set; }
        public bool LargePlayerText { get; set; }
        public bool AnnounceTracks { get; set; }
        public bool HideMeters { get; set; }
        public Dictionary<string, Dictionary<string, int>> SongRatings { get; set; } = new();
        public bool ContinueRadio { get; set; }
        public Dictionary<string, HashSet<string>> HiddenRecommendations { get; set; } = new();
        public bool Shuffle { get; set; }
        public bool RepeatOne { get; set; }
        public bool LessAi { get; set; }
        public bool RememberPosition { get; set; } = true;
        public bool ShowAiActions { get; set; } = true;
        public bool NormalizeVolume { get; set; }
        public string? AudioDeviceId { get; set; }
        public bool ExclusiveAudioMode { get; set; }
        public bool BitPerfectDirect { get; set; } = true;
        public string DspPreset { get; set; } = "headphones";
        public bool EnableSmtc { get; set; } = true;
        public Dictionary<string, double> ResumePositions { get; set; } = new();
        public List<string> RecentTrackIds { get; set; } = new();
        public List<string> LocalTrackPaths { get; set; } = new();
        public List<string> GuestFavorites { get; set; } = new();
        public string Theme { get; set; } = "Default";
    }

    public static class AppSettingsService
    {
        private static readonly string SettingsFolder =
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PersikMusic");

        private static readonly string SettingsFile =
            Path.Combine(SettingsFolder, "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (!File.Exists(SettingsFile))
                    return new AppSettings();

                string json = File.ReadAllText(SettingsFile);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
            catch
            {
                return new AppSettings();
            }
        }

        public static void Save(AppSettings settings)
        {
            string temporary = SettingsFile + $".{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(SettingsFolder);
                string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions
                {
                    WriteIndented = true
                });
                File.WriteAllText(temporary, json);
                File.Move(temporary, SettingsFile, overwrite: true);
            }
            catch
            {
                // Не блокируем UI из-за настроек
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceError(ex.Message);
                }
            }
        }
    }
}

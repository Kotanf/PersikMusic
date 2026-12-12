using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private readonly ListeningHistory _listening = new();
    private long _lastSample = Stopwatch.GetTimestamp();
    private double _sessionSeconds;
    private double _saveElapsed;
    private bool _countedPlay;
    private string StatsProfile => _user?.Id.ToString("N") ?? "guest";

    private void SamplePlayback()
    {
        long now = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(_lastSample, now).TotalSeconds;
        _lastSample = now;
        if (_pending != null || _current == null || _audio?.IsPlaying() != true || seconds is <= 0 or > 2)
            return;

        _sessionSeconds += seconds;
        double threshold = Math.Min(30, Math.Max(1, _audio.TotalTime.TotalSeconds / 2));
        bool qualified = !_countedPlay && _sessionSeconds >= threshold;
        _countedPlay |= qualified;
        _listening.Record(StatsProfile, DateOnly.FromDateTime(DateTime.Now),
            _current.Id, _current.Title, _current.Artist, seconds, qualified);

        if ((_saveElapsed += seconds) >= 30)
        {
            _saveElapsed = 0;
            _listening.Save();
        }
    }

    private void ResetPlaybackSample()
    {
        _lastSample = Stopwatch.GetTimestamp();
        _sessionSeconds = 0;
        _countedPlay = false;
    }

    private void OpenRecap(object sender, RoutedEventArgs args) => Navigation.SelectedItem = RecapItem;

    private void RefreshYears()
    {
        int now = DateTime.Now.Year;
        int selected = RecapYear.SelectedItem is int year ? year : now;
        var years = _listening.GetYears(StatsProfile).Append(now).Distinct().OrderDescending().ToList();
        if (RecapYear.ItemsSource is IEnumerable<int> current && current.SequenceEqual(years))
        {
            ShowYear(selected);
            return;
        }

        RecapYear.ItemsSource = years;
        RecapYear.SelectedItem = years.Contains(selected) ? selected : now;
    }

    private void RecapYearChanged(object sender, SelectionChangedEventArgs args)
    {
        if (RecapYear.SelectedItem is int year)
            ShowYear(year);
    }

    private void ShowYear(int year)
    {
        var entries = _listening.GetYear(StatsProfile, year);
        ListeningTime.Text = DisplayHours(entries.Sum(item => item.Seconds));
        TrackCount.Text = entries.Select(item => item.TrackId).Distinct(IdComparer).Count().ToString("N0");
        PlayCount.Text = entries.Sum(item => item.Plays).ToString("N0");
        ActiveDays.Text = entries.Select(item => item.Day).Distinct().Count().ToString("N0");
        RecapEmpty.Visibility = ShowWhen(entries.Count == 0);
        ExportStats.IsEnabled = entries.Count > 0;
        var tracks = entries.GroupBy(item => item.TrackId, IdComparer)
            .Select(group => (Title: $"{group.First().Title} · {group.First().Artist}", Time: group.Sum(item => item.Seconds)));
        var artists = entries.GroupBy(item => item.Artist, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => (Title: group.Key, Time: group.Sum(item => item.Seconds)));
        TopTracks.ItemsSource = tracks.OrderByDescending(item => item.Time).Take(5)
            .Select(item => $"{item.Title} ({DisplayHours(item.Time)})").ToList();
        TopArtists.ItemsSource = artists.OrderByDescending(item => item.Time).Take(5)
            .Select(item => $"{item.Title} ({DisplayHours(item.Time)})").ToList();

        var monthly = entries.GroupBy(item => item.Day.Month).ToDictionary(group => group.Key, group => group.Sum(item => item.Seconds));
        double max = Math.Max(1, monthly.Values.DefaultIfEmpty().Max());
        MonthBars.Children.Clear();
        for (int month = 1; month <= 12; month++)
        {
            string label = CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedMonthName(month);
            double time = monthly.GetValueOrDefault(month);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(55) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var bar = new ProgressBar { Maximum = max, Value = time, VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, $"{label} · {DisplayHours(time)}");
            Grid.SetColumn(bar, 1);
            row.Children.Add(bar);
            var value = new TextBlock { Text = DisplayHours(time), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(value, 2);
            row.Children.Add(value);
            MonthBars.Children.Add(row);
        }
    }

    private static string DisplayHours(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours} ч {time.Minutes} мин" :
            time.TotalMinutes >= 1 ? $"{time.Minutes} мин" : $"{time.Seconds} с";
    }

    private async void ExportYear(object sender, RoutedEventArgs args)
    {
        if (RecapYear.SelectedItem is not int year)
            return;

        try
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = $"Persik Music {year}" };
            picker.FileTypeChoices.Add("CSV", [".csv"]);
            var result = await picker.PickSaveFileAsync();
            if (_closed || result == null)
                return;

            var rows = _listening.GetYear(StatsProfile, year).Select(item =>
                $"{item.Day:yyyy-MM-dd},{Csv(item.Title)},{Csv(item.Artist)},{(int)item.Seconds},{item.Plays}");
            await File.WriteAllLinesAsync(result.Path,
                rows.Prepend("date,track,artist,seconds,qualified_plays"), new UTF8Encoding(true), _lifetime.Token);
            ShowNotice("Статистика сохранена.", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex)
        {
            if (!_closed)
                ShowError("Не удалось сохранить статистику.", ex);
        }
    }

    private static string Csv(string value)
    {
        if (value.TrimStart().StartsWith('=') || value.TrimStart().StartsWith('+') ||
            value.TrimStart().StartsWith('-') || value.TrimStart().StartsWith('@'))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}

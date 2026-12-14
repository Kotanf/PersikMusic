using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using PersikMusic.Models;
using Windows.ApplicationModel.DataTransfer;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private sealed record Topic(string Name, string[] Paragraphs);
    private sealed record Document(string Edition, string Intro, Topic[] Topics);
    private static readonly Lazy<Document> ShortTerms = new(() => ReadTerms("terms"));
    private static readonly Lazy<Document> FullTerms = new(() => ReadTerms("agreement"));

    private static readonly Lazy<Document> Privacy = new(() => ReadTerms("privacy"));

    // Only the embedded, static documents are read. External HTML never enters the UI.
    private static Document ReadTerms(string name)
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream($"Legal.{name}.html")
            ?? throw new InvalidDataException(name);
        var main = XDocument.Load(stream).Descendants("main").Single();
        var topics = main.Descendants("article").Single().Elements("section")
            .Select(s => new Topic(s.Element("h2")!.Value, s.Elements("p").Select(p => p.Value).ToArray())).ToArray();
        return new(main.Element("div")!.Value, main.Element("p")!.Value, topics);
    }

    private async void OpenAgreement(object sender, RoutedEventArgs args)
    {
        try
        {
            var mode = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = new[] { "Краткая памятка", "Полный текст", "Политика конфиденциальности" }, SelectedIndex = ReferenceEquals(sender, TermsPrivacy) ? 2 : ReferenceEquals(sender, TermsFull) ? 1 : 0 };
            var search = new TextBox { PlaceholderText = "Найти раздел или фразу" };
            var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Раздел" };
            AutomationProperties.SetAutomationId(mode, "TermsMode");
            AutomationProperties.SetName(mode, "Версия документа");
            AutomationProperties.SetAutomationId(search, "TermsSearch");
            AutomationProperties.SetName(search, "Поиск по документу");
            AutomationProperties.SetAutomationId(picker, "TermsTopic");
            AutomationProperties.SetName(picker, "Раздел документа");
            var body = new StackPanel { Spacing = 10 };
            var scroll = new ScrollViewer { Content = body, MaxHeight = Math.Clamp(Root.ActualHeight * .42, 130, 410) };
            var layout = new StackPanel { Spacing = 8, Width = Math.Clamp(Root.ActualWidth - 116, 200, 436) };
            layout.Children.Add(mode);
            layout.Children.Add(search);
            layout.Children.Add(picker);
            layout.Children.Add(scroll);
            Topic[] matches = [];
            Document document = ShortTerms.Value;
            bool updating = false;

            void AddText(string text, bool heading = false)
            {
                var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                if (heading) block.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
                string query = search.Text.Trim();
                if (query.Length > 0 && !_accessibility.HighContrast)
                {
                    var highlight = new TextHighlighter
                    {
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Gold),
                        Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black)
                    };
                    for (int i = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); i >= 0;
                         i = text.IndexOf(query, i + query.Length, StringComparison.OrdinalIgnoreCase))
                        highlight.Ranges.Add(new Microsoft.UI.Xaml.Documents.TextRange { StartIndex = i, Length = query.Length });
                    if (highlight.Ranges.Count > 0) block.TextHighlighters.Add(highlight);
                }
                body.Children.Add(block);
            }

            void Render()
            {
                body.Children.Clear();
                AddText(document.Edition);
                if (mode.SelectedIndex == 1) AddText("Проект условий для плеера WinUI 3 и сайта. Просмотр не регистрирует согласие.");
                else AddText(document.Intro);
                if (matches.Length == 0) AddText("Совпадений нет. Попробуйте другое слово.", true);
                foreach (var topic in matches)
                {
                    if (mode.SelectedIndex > 0 && picker.SelectedIndex > 0 &&
                        !ReferenceEquals(topic, matches[picker.SelectedIndex - 1])) continue;
                    AddText(topic.Name, true);
                    foreach (var paragraph in topic.Paragraphs) AddText(paragraph);
                }
                scroll.ChangeView(null, 0, null, true);
            }

            void Filter()
            {
                updating = true;
                bool full = mode.SelectedIndex > 0;
                document = mode.SelectedIndex switch { 2 => Privacy.Value, 1 => FullTerms.Value, _ => ShortTerms.Value };
                string query = search.Text.Trim();
                matches = document.Topics.Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || t.Paragraphs.Any(p => p.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
                picker.Visibility = ShowWhen(full && matches.Length > 0);
                picker.ItemsSource = matches.Select(t => t.Name).Prepend($"Все разделы ({matches.Length})").ToArray();
                picker.SelectedIndex = 0;
                updating = false;
                Render();
            }

            mode.SelectionChanged += (_, _) => { if (search.Text.Length == 0) Filter(); else search.Text = ""; };
            search.TextChanged += (_, _) => Filter();
            picker.SelectionChanged += (_, _) => { if (!updating) Render(); };
            Filter();
            await CreateDialog("Соглашение и конфиденциальность", layout).ShowAsync();
        }
        catch (Exception ex)
        {
            if (!_closed) ShowError("Не удалось открыть документ.", ex);
        }
    }

    private void CopyTrackTitle(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: SongItem song }) return;
        try
        {
            var package = new DataPackage();
            package.SetText(string.IsNullOrWhiteSpace(song.Artist) ? song.Title : $"{song.Artist} — {song.Title}");
            Clipboard.SetContent(package);
            ShowNotice("Название скопировано.", InfoBarSeverity.Success);
        }
        catch (Exception ex) { ShowError("Буфер обмена недоступен.", ex); }
    }
}

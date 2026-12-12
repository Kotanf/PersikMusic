using System.Net.Http.Headers;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using PersikMusic.Core;
using PersikMusic.Models;

namespace PersikMusic.Services;

public sealed class YandexAiAnalyzer
{
    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(30) };
    private const string Endpoint = "https://ai.api.cloud.yandex.net/v1/responses";

    public async Task<SongAnalysis> AnalyzeAsync(
        SongItem song,
        string? lyrics,
        CancellationToken cancellationToken = default)
    {
        string input = $"Название: {song.Title}\nИсполнитель: {song.Artist}\n" +
            $"Текст: {lyrics ?? "текст отсутствует"}\n" +
            "Сделай краткую сводку, настроение, тему и подходящие теги без выдумывания фактов.";

        string? apiKey = AppSecrets.YandexAiApiKey;
        string? folderId = AppSecrets.YandexAiFolderId;
        string? promptId = AppSecrets.YandexAiPromptId;
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(folderId))
            return BuildLocalAnalysis(song, lyrics);

        var body = new
        {
            prompt = string.IsNullOrWhiteSpace(promptId) ? null : new { id = promptId },
            input,
            tools = Array.Empty<object>()
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Api-Key", apiKey);
        request.Headers.TryAddWithoutValidation("OpenAI-Project", folderId);

        string text;
        try
        {
            using HttpResponseMessage response = await HttpClient.SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            string responseBody = await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return BuildLocalAnalysis(song, lyrics);

            text = ExtractText(responseBody);
        }
        catch (HttpRequestException)
        {
            return BuildLocalAnalysis(song, lyrics);
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            return BuildLocalAnalysis(song, lyrics);
        }

        return new SongAnalysis
        {
            Summary = string.IsNullOrWhiteSpace(text) ? BuildLocalAnalysis(song, lyrics).Summary : text,
            Source = "yandex-ai"
        };
    }

    private static SongAnalysis BuildLocalAnalysis(SongItem song, string? lyrics)
    {
        string mood = song.Title.Contains("love", StringComparison.OrdinalIgnoreCase) ||
                      song.Title.Contains("heart", StringComparison.OrdinalIgnoreCase)
            ? "лирическое"
            : "не определено по доступным метаданным";
        string textState = string.IsNullOrWhiteSpace(lyrics) ? "Текст пока не найден." : "Доступен текст трека.";
        return new SongAnalysis
        {
            Summary = $"«{song.Title}» — {song.Artist}. Настроение: {mood}. {textState}",
            Tags = new[] { mood },
            Source = "local"
        };
    }

    private static string ExtractText(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        foreach (JsonElement element in Enumerate(document.RootElement))
        {
            if (element.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(element.GetString()))
                return element.GetString()!;
        }
        return string.Empty;
    }

    private static IEnumerable<JsonElement> Enumerate(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (property.NameEquals("text"))
                    yield return property.Value;
                foreach (JsonElement child in Enumerate(property.Value))
                    yield return child;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in element.EnumerateArray())
                foreach (JsonElement nested in Enumerate(child))
                    yield return nested;
        }
    }
}

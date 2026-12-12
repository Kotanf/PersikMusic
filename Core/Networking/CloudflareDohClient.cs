using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace PersikMusic.Core.Networking
{
    internal static class CloudflareDohClient
    {
        private static readonly Uri[] DohEndpoints =
        {
            new("https://1.1.1.1/dns-query"),
            new("https://1.0.0.1/dns-query"),
            new("https://[2606:4700:4700::1111]/dns-query"),
            new("https://[2606:4700:4700::1001]/dns-query"),
            new("https://cloudflare-dns.com/dns-query")
        };

        private static readonly HttpClient BootstrapClient = CreateBootstrapClient();

        public static async Task<IReadOnlyList<IPAddress>> QueryAsync(
            string host,
            string recordType,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(host))
                return Array.Empty<IPAddress>();

            string encodedHost = Uri.EscapeDataString(host.TrimEnd('.'));
            string path = $"/dns-query?name={encodedHost}&type={recordType}";

            foreach (Uri endpoint in DohEndpoints)
            {
                try
                {
                    using var request = new HttpRequestMessage(
                        HttpMethod.Get,
                        new Uri(endpoint, path));

                    request.Headers.TryAddWithoutValidation("Accept", "application/dns-json");

                    using HttpResponseMessage response = await BootstrapClient
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                        .ConfigureAwait(false);

                    if (!response.IsSuccessStatusCode)
                        continue;

                    await using var stream = await response.Content
                        .ReadAsStreamAsync(cancellationToken)
                        .ConfigureAwait(false);

                    using JsonDocument json = await JsonDocument
                        .ParseAsync(stream, cancellationToken: cancellationToken)
                        .ConfigureAwait(false);

                    if (!json.RootElement.TryGetProperty("Answer", out JsonElement answers))
                        continue;

                    var result = new List<IPAddress>();

                    foreach (JsonElement answer in answers.EnumerateArray())
                    {
                        if (!answer.TryGetProperty("type", out JsonElement typeElement))
                            continue;

                        int type = typeElement.GetInt32();
                        if (type != 1 && type != 28)
                            continue;

                        if (!answer.TryGetProperty("data", out JsonElement dataElement))
                            continue;

                        string data = dataElement.GetString() ?? string.Empty;
                        if (IPAddress.TryParse(data, out IPAddress? address))
                            result.Add(address);
                    }

                    if (result.Count > 0)
                        return result;
                }
                catch
                {
                    // Пробуем следующий DoH endpoint.
                }
            }

            return Array.Empty<IPAddress>();
        }

        public static async Task<IReadOnlyList<DnsSrvRecord>> QuerySrvAsync(
            string host,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(host))
                return Array.Empty<DnsSrvRecord>();

            string encodedHost = Uri.EscapeDataString(host.TrimEnd('.'));
            string path = $"/dns-query?name={encodedHost}&type=SRV";

            foreach (Uri endpoint in DohEndpoints)
            {
                try
                {
                    using var request = new HttpRequestMessage(
                        HttpMethod.Get,
                        new Uri(endpoint, path));

                    request.Headers.TryAddWithoutValidation("Accept", "application/dns-json");

                    using HttpResponseMessage response = await BootstrapClient
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                        .ConfigureAwait(false);

                    if (!response.IsSuccessStatusCode)
                        continue;

                    await using var stream = await response.Content
                        .ReadAsStreamAsync(cancellationToken)
                        .ConfigureAwait(false);

                    using JsonDocument json = await JsonDocument
                        .ParseAsync(stream, cancellationToken: cancellationToken)
                        .ConfigureAwait(false);

                    if (!json.RootElement.TryGetProperty("Answer", out JsonElement answers))
                        continue;

                    var result = new List<DnsSrvRecord>();

                    foreach (JsonElement answer in answers.EnumerateArray())
                    {
                        if (!answer.TryGetProperty("type", out JsonElement typeElement) ||
                            typeElement.GetInt32() != 33)
                        {
                            continue;
                        }

                        if (!answer.TryGetProperty("data", out JsonElement dataElement))
                            continue;

                        string data = dataElement.GetString() ?? string.Empty;
                        string[] parts = data.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 4)
                            continue;

                        if (!int.TryParse(parts[2], out int port))
                            continue;

                        string target = parts[3].TrimEnd('.');
                        if (string.IsNullOrWhiteSpace(target))
                            continue;

                        result.Add(new DnsSrvRecord(target, port));
                    }

                    if (result.Count > 0)
                        return result;
                }
                catch
                {
                }
            }

            return Array.Empty<DnsSrvRecord>();
        }

        private static HttpClient CreateBootstrapClient()
        {
            var handler = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(5),
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                AutomaticDecompression = DecompressionMethods.All,
                SslOptions =
                {
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 |
                                          System.Security.Authentication.SslProtocols.Tls13
                }
            };

            return new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(8)
            };
        }
    }

    public readonly record struct DnsSrvRecord(string Host, int Port);
}

using DnsClient;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace PersikMusic.Core.Networking
{
    public static class CloudflareDnsResolver
    {
        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

        private static readonly LookupClient ClassicResolver = new(new LookupClientOptions(
                IPAddress.Parse("77.88.8.8"),
                IPAddress.Parse("77.88.8.1"))
        {
            UseCache = true,
            Timeout = TimeSpan.FromSeconds(4),
            Retries = 2,
            ContinueOnDnsError = false
        });

        private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);

        public static async Task<IReadOnlyList<IPAddress>> ResolveAsync(
            string host,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(host))
                return Array.Empty<IPAddress>();

            host = host.TrimEnd('.');

            if (IPAddress.TryParse(host, out IPAddress? literal))
                return new[] { literal };

            if (Cache.TryGetValue(host, out CacheEntry? cached) && cached != null && !cached.IsExpired)
                return cached.Addresses;

            IReadOnlyList<IPAddress> addresses = await ResolveInternalAsync(host, cancellationToken)
                .ConfigureAwait(false);

            if (addresses.Count > 0)
            {
                Cache[host] = new CacheEntry(addresses, DateTimeOffset.UtcNow.Add(CacheTtl));
            }

            return addresses;
        }

        public static async Task<IReadOnlyList<DnsSrvRecord>> ResolveSrvAsync(
            string host,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(host))
                return Array.Empty<DnsSrvRecord>();

            host = host.TrimEnd('.');

            IReadOnlyList<DnsSrvRecord> dohRecords =
                await CloudflareDohClient.QuerySrvAsync(host, cancellationToken).ConfigureAwait(false);

            if (dohRecords.Count > 0)
                return dohRecords;

            try
            {
                IDnsQueryResponse response = await ClassicResolver
                    .QueryAsync(host, QueryType.SRV, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                return response.Answers
                    .SrvRecords()
                    .Select(r => new DnsSrvRecord(r.Target.Value.TrimEnd('.'), r.Port))
                    .ToArray();
            }
            catch
            {
                return Array.Empty<DnsSrvRecord>();
            }
        }

        public static void Warmup(string host)
        {
            if (string.IsNullOrWhiteSpace(host))
                return;

            _ = Task.Run(async () =>
            {
                try
                {
                    await ResolveAsync(host).ConfigureAwait(false);
                }
                catch
                {
                }
            });
        }

        private static async Task<IReadOnlyList<IPAddress>> ResolveInternalAsync(
            string host,
            CancellationToken cancellationToken)
        {
            var merged = new List<IPAddress>();
            try
            {
                IDnsQueryResponse response = await ClassicResolver
                    .QueryAsync(host, QueryType.AAAA, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                AppendUnique(merged, response.Answers.AaaaRecords().Select(r => r.Address));
            }
            catch
            {
            }

            try
            {
                IDnsQueryResponse response = await ClassicResolver
                    .QueryAsync(host, QueryType.A, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                AppendUnique(merged, response.Answers.ARecords().Select(r => r.Address));
            }
            catch
            {
            }

            return merged;
        }

        private static void AppendUnique(List<IPAddress> target, IEnumerable<IPAddress> source)
        {
            foreach (IPAddress address in source)
            {
                if (!target.Contains(address))
                    target.Add(address);
            }
        }

        public static async ValueTask<Stream> ConnectAsync(
            string host,
            int port,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<IPAddress> addresses = await ResolveAsync(host, cancellationToken)
                .ConfigureAwait(false);

            if (addresses.Count == 0)
                throw new HttpRequestException($"DNS: не удалось разрешить {host} через Cloudflare.");

            Exception? lastError = null;

            foreach (IPAddress address in addresses)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);

                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken)
                        .ConfigureAwait(false);

                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception ex)
                {
                    lastError = ex;

                    try
                    {
                        socket.Dispose();
                    }
                    catch
                    {
                    }
                }
            }

            throw new HttpRequestException(
                $"Не удалось подключиться к {host}:{port} через Cloudflare DNS.",
                lastError);
        }

        private sealed class CacheEntry
        {
            public CacheEntry(IReadOnlyList<IPAddress> addresses, DateTimeOffset expiresAt)
            {
                Addresses = addresses;
                ExpiresAt = expiresAt;
            }

            public IReadOnlyList<IPAddress> Addresses { get; }
            public DateTimeOffset ExpiresAt { get; }
            public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresAt;
        }
    }
}

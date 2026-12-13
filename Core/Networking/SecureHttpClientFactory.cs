using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

namespace PersikMusic.Core.Networking
{
    public static class SecureHttpClientFactory
    {
        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

        public static HttpClient Create(
            TimeSpan? timeout = null,
            int? maxConnectionsPerServer = null)
        {
            var handler = CreateHandler(maxConnectionsPerServer);

            return new HttpClient(handler, disposeHandler: true)
            {
                Timeout = timeout ?? DefaultTimeout
            };
        }

        public static HttpClient CreateForStreaming()
        {
            var handler = CreateHandler();
            handler.AllowAutoRedirect = false;
            handler.UseCookies = false;
            handler.AutomaticDecompression = DecompressionMethods.None;
            return new HttpClient(handler) { Timeout = DefaultTimeout };
        }

        public static HttpClient CreateForUpdater()
        {
            HttpClient client = Create(TimeSpan.FromSeconds(20));
            client.DefaultRequestHeaders.UserAgent.ParseAdd("PersikMusic-Updater/2.1");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/octet-stream, text/plain, */*");
            return client;
        }

        public static SocketsHttpHandler CreateHandler(int? maxConnectionsPerServer = null)
        {
            return new SocketsHttpHandler
            {
                UseProxy = false,
                ConnectCallback = ConnectViaSystemDnsAsync,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                MaxConnectionsPerServer = maxConnectionsPerServer ?? 20,
                EnableMultipleHttp2Connections = true,
                SslOptions = new SslClientAuthenticationOptions
                {
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                }
            };
        }

        private static async ValueTask<Stream> ConnectViaSystemDnsAsync(
            SocketsHttpConnectionContext context,
            CancellationToken cancellationToken)
        {
            string host = context.DnsEndPoint.Host;
            int port = context.DnsEndPoint.Port;

            if (IPAddress.TryParse(host, out _))
            {
                var socket = new System.Net.Sockets.Socket(
                    context.DnsEndPoint.AddressFamily,
                    System.Net.Sockets.SocketType.Stream,
                    System.Net.Sockets.ProtocolType.Tcp);

                try
                {
                    await socket.ConnectAsync(context.DnsEndPoint, cancellationToken)
                        .ConfigureAwait(false);

                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }

            try
            {
                return await ConnectWithResolverAsync(
                    Dns.GetHostAddressesAsync(host), host, port, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SocketException)
            {
                return await CloudflareDnsResolver.ConnectAsync(host, port, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        private static async ValueTask<Stream> ConnectWithResolverAsync(
            Task<IPAddress[]> addressesTask,
            string host,
            int port,
            CancellationToken cancellationToken)
        {
            IPAddress[] addresses = await addressesTask.WaitAsync(cancellationToken)
                .ConfigureAwait(false);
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
                    socket.Dispose();
                }
            }

            throw new SocketException((int)SocketError.HostUnreachable);
        }
    }
}
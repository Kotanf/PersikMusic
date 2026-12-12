using Amazon.Runtime;
using System.Net.Http;

namespace PersikMusic.Core.Networking
{
    public sealed class CloudflareAmazonHttpClientFactory : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig)
        {
            TimeSpan timeout = clientConfig.Timeout ?? TimeSpan.FromSeconds(100);
            return SecureHttpClientFactory.Create(timeout, clientConfig.MaxConnectionsPerServer);
        }
    }
}

namespace PersikMusic.Core.Networking
{
    public static class NetworkBootstrap
    {
        private static bool _initialized;

        public static void Initialize()
        {
            if (_initialized)
                return;

            _initialized = true;

            Amazon.AWSConfigs.HttpClientFactory = new CloudflareAmazonHttpClientFactory();
        }
    }
}

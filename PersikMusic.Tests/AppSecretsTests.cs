using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PersikMusic.Core;

namespace PersikMusic.Tests;

[TestClass]
public sealed class AppSecretsTests
{
    [TestMethod]
    public void S3Settings_ReadApiStyleEnvironmentVariables()
    {
        const string legacyName = "PERSIKMUSIC_S3_BUCKET";
        const string apiName = "Storage__Bucket";
        string? previousLegacyValue = Environment.GetEnvironmentVariable(legacyName);
        string? previousApiValue = Environment.GetEnvironmentVariable(apiName);

        try
        {
            Environment.SetEnvironmentVariable(legacyName, null);
            Environment.SetEnvironmentVariable(apiName, "test-storage-bucket");

            Assert.AreEqual("test-storage-bucket", AppSecrets.S3Bucket);
        }
        finally
        {
            Environment.SetEnvironmentVariable(legacyName, previousLegacyValue);
            Environment.SetEnvironmentVariable(apiName, previousApiValue);
        }
    }

    [TestMethod]
    public void S3Settings_PrioritizeExistingPersikMusicEnvironmentVariables()
    {
        const string legacyName = "PERSIKMUSIC_S3_BUCKET";
        const string apiName = "Storage__Bucket";
        string? previousLegacyValue = Environment.GetEnvironmentVariable(legacyName);
        string? previousApiValue = Environment.GetEnvironmentVariable(apiName);

        try
        {
            Environment.SetEnvironmentVariable(legacyName, "legacy-storage-bucket");
            Environment.SetEnvironmentVariable(apiName, "api-storage-bucket");

            Assert.AreEqual("legacy-storage-bucket", AppSecrets.S3Bucket);
        }
        finally
        {
            Environment.SetEnvironmentVariable(legacyName, previousLegacyValue);
            Environment.SetEnvironmentVariable(apiName, previousApiValue);
        }
    }

    [TestMethod]
    public void S3Settings_ReadBucketAndEndpointFromConfigurationFile()
    {
        string path = System.IO.Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllText(path, """
                { "Storage": { "Bucket": "media", "Endpoint": "https://storage.example" } }
                """);

            var settings = AppSecrets.LoadStorageSettings([path]);
            Assert.AreEqual("media", settings["Bucket"]);
            Assert.AreEqual("https://storage.example", settings["Endpoint"]);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}

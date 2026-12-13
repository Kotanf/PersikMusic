using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PersikMusic.Core;

namespace PersikMusic.Tests;

[TestClass]
public sealed class AppSecretsTests
{
    [TestMethod]
    public void PublicCatalogSurvivesEmptyUpgradeAndNeverMixesCredentials()
    {
        string directory = System.IO.Directory.CreateTempSubdirectory("pm-profile-").FullName;
        string profile = System.IO.Path.Combine(directory, "storage.json");
        string application = System.IO.Path.Combine(directory, "appsettings.json");
        try
        {
            System.IO.File.WriteAllText(application, "{}");
            Assert.IsFalse(AppSecrets.RememberPublicStorage(profile, "https://example.com/?token=test", "media", "region"));
            Assert.IsTrue(AppSecrets.RememberPublicStorage(profile, "https://example.com", "media", "region"));
            Assert.IsFalse(AppSecrets.RememberPublicStorage(profile, "https://other.example", "other", "region"));
            var loaded = AppSecrets.LoadStorageSettings([application, profile]);
            Assert.AreEqual("media", loaded["Bucket"]);
            Assert.AreEqual("true", loaded["Anonymous"]);
            Assert.IsFalse(loaded.ContainsKey("SecretKey"));
            System.IO.File.WriteAllText(application, """{"Storage":{"Bucket":"private","Endpoint":"https://other.example"}}""");
            Assert.IsFalse(AppSecrets.LoadStorageSettings([application, profile]).ContainsKey("Anonymous"));
        }
        finally
        {
            System.IO.File.Delete(profile);
            System.IO.File.Delete(application);
            System.IO.Directory.Delete(directory);
        }
    }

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

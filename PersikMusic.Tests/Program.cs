using System;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PersikMusic.Tests
{
    public static class Program
    {
        public static int Main()
        {
            Console.WriteLine("=== Running PersikMusic In-Process Test Suite ===");


            int passed = 0;
            int failed = 0;

            var testClasses = new Type[]
            {
                typeof(AudioFormatDetectorTests),
                typeof(AiPlaylistServiceTests),
                typeof(AppSecretsTests),
                typeof(SecurityHelperTests),
                typeof(HttpStreamingMediaStreamTests),
                typeof(DolbyAtmosSpatializerTests),
                typeof(ToastNotificationServiceTests)
            };
            foreach (var testClass in testClasses)
            {
                var instance = Activator.CreateInstance(testClass);
                foreach (var method in testClass.GetMethods())
                {
                    if (method.GetCustomAttribute<TestMethodAttribute>() != null)
                    {
                        try
                        {
                            object? result = method.Invoke(instance, null);
                            if (result is Task task)
                                task.GetAwaiter().GetResult();
                            Console.WriteLine($"[PASS] {testClass.Name}.{method.Name}");
                            passed++;
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[FAIL] {testClass.Name}.{method.Name}: {ex.InnerException?.Message ?? ex.Message}");
                            failed++;
                        }
                    }
                }
            }

            Console.WriteLine($"=== Results: {passed} passed, {failed} failed ===");
            return failed == 0 ? 0 : 1;
        }
    }
}

using System.Reflection;

namespace PersikMusic.Core
{
    public static class PersikUpdater
    {
        public static Version CurrentVersion { get; } =
            Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0, 0);

        public static string CurrentVersionText => CurrentVersion.ToString();
    }
}

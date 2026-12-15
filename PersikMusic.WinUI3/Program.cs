using Microsoft.UI.Xaml.Settings;

namespace PersikMusic.WinUI3;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        if (PlayerTasks.ForwardCommand(Environment.GetCommandLineArgs())) return;
        WinRT.ComWrappersSupport.InitializeComWrappers();
        XamlOptionalChanges.EnableChange(XamlChangeId.IconNoGridOptimization);
        XamlOptionalChanges.EnableChange(XamlChangeId.DefaultStyleOptimizations);
        XamlGeneratedProgram.XamlGeneratedMain();
    }
}

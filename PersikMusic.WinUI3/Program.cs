using Microsoft.UI.Xaml.Settings;

namespace PersikMusic.WinUI3;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        XamlOptionalChanges.EnableChange(XamlChangeId.IconNoGridOptimization);
        XamlOptionalChanges.EnableChange(XamlChangeId.DefaultStyleOptimizations);
        XamlGeneratedProgram.XamlGeneratedMain();
    }
}

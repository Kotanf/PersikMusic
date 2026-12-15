using Microsoft.UI.Xaml;
using Microsoft.Windows.Storage.Pickers;
using PersikMusic.Core.Audio;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _render;

    private async void GenerateMetal(object sender, RoutedEventArgs args)
    {
        if (_render != null)
        {
            _render.Cancel();
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _render = request;
        var token = request.Token;
        try
        {
            GenerateMetalButton.IsEnabled = false;
            var input = new FileOpenPicker(AppWindow.Id);
            input.FileTypeFilter.Add(".sf2");
            var bank = await input.PickSingleFileAsync();
            if (_closed || bank == null) return;
            var output = new FileSavePicker(AppWindow.Id) { SuggestedFileName = $"Metal {DateTime.Now:yyyy-MM-dd HH-mm-ss}" };
            output.FileTypeChoices.Add("WAV", [".wav"]);
            var file = await output.PickSaveFileAsync();
            if (_closed || file == null) return;
            var from = bank.Path;
            var to = file.Path;
            GenerateMetalButton.Content = "Отменить создание WAV";
            GenerateMetalButton.IsEnabled = true;
            await Task.Run(() => MetalExport.Save(from, to, token), token);
            if (_closed) return;
            ImportLocalPaths(new[] { to });
            ShowNotice("Композиция сохранена. Откройте её в медиатеке.");
        }
        catch (OperationCanceledException) { if (!_closed) ShowNotice("Создание записи отменено."); }
        catch (Exception ex) { if (!_closed) ShowError("Проверьте банк SF2 и место для записи WAV.", ex); }
        finally
        {
            _render = null;
            if (!_closed)
            {
                GenerateMetalButton.IsEnabled = true;
                GenerateMetalButton.Content = "Выбрать SoundFont";
            }
        }
    }
}

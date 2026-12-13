using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PersikMusic.Core;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _resourceRequest;
    private string? _listedResourceFolder;
    private bool _openingResource;

    private string? SelectedResourceFolder => _page == "library" &&
        FolderPicker.SelectedItem is ComboBoxItem { Tag: string prefix } &&
        prefix is "Pictures/" or "Tekts/" ? prefix[..^1] : null;

    private void ResetResourceFolder()
    {
        if (_listedResourceFolder == null)
            return;

        _listedResourceFolder = null;
        _resourceRequest?.Cancel();
        _resourceRequest = null;
        CloudResourceList.ItemsSource = null;
    }

    private async Task LoadResourceFolderAsync(string folder)
    {
        if (_listedResourceFolder == folder || _closed || _audio == null)
            return;

        ResetResourceFolder();
        _listedResourceFolder = folder;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        request.CancelAfter(TimeSpan.FromSeconds(20));
        _resourceRequest = request;
        CloudResourceStatus.Text = "Загружаем файлы…";
        try
        {
            var keys = _teamCloud is { } cloud
                ? await cloud.GetResourcesAsync(folder, request.Token)
                : await _audio.GetCloudResourcesAsync(folder, request.Token);
            if (_closed || request.IsCancellationRequested || !ReferenceEquals(_resourceRequest, request))
                return;

            CloudResourceList.ItemsSource = keys.Where(key => CloudFolders.IsResource(folder, key)).ToList();
            CloudResourceStatus.Text = CloudResourceList.Items.Count == 0 ? "В папке пока нет файлов." : string.Empty;
        }
        catch (OperationCanceledException) when (_closed || !ReferenceEquals(_resourceRequest, request)) { }
        catch (Exception ex)
        {
            if (!_closed && ReferenceEquals(_resourceRequest, request))
            {
                System.Diagnostics.Trace.TraceWarning("Could not load cloud folder ({0}).", ex.GetType().Name);
                CloudResourceStatus.Text = "Не удалось открыть папку. Обновите облако или войдите в командный аккаунт.";
                UpdateCloudAccount();
            }
        }
        finally
        {
            if (ReferenceEquals(_resourceRequest, request))
                _resourceRequest = null;
        }
    }

    private async void OpenCloudResource(object sender, ItemClickEventArgs args)
    {
        if (_openingResource || _closed || _audio == null || args.ClickedItem is not string key ||
            SelectedResourceFolder is not { } folder || !CloudFolders.IsResource(folder, key))
            return;

        _openingResource = true;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            FrameworkElement? content;
            if (folder == "Pictures")
            {
                var image = await LoadCloudImageAsync(key, timeout.Token);
                content = image == null ? null : new Image { Source = image, MaxWidth = 512, MaxHeight = 440, Stretch = Stretch.Uniform };
            }
            else
            {
                string? text = _teamCloud is { } cloud
                    ? await cloud.GetResourceTextAsync(key, timeout.Token)
                    : await _audio.GetTextAsync(key, timeout.Token);
                content = string.IsNullOrWhiteSpace(text) ? null : new ScrollViewer
                {
                    MaxHeight = 420,
                    Content = new TextBlock { Text = text, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap }
                };
            }

            if (_closed || SelectedResourceFolder != folder)
                return;
            if (content == null)
            {
                ShowNotice("Файл недоступен для предпросмотра.", InfoBarSeverity.Warning);
                return;
            }
            await CreateDialog(Path.GetFileName(key), content).ShowAsync();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex)
        {
            if (!_closed)
                ShowError("Не удалось открыть файл из облака.", ex);
        }
        finally
        {
            _openingResource = false;
        }
    }
}

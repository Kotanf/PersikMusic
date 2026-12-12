using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private void UpdateCloudAccount() => CloudAccountButton.Content = _teamCloud?.IsSignedIn == true
        ? "Выйти из командного облака" : "Войти в командное облако";

    private async void CloudAccountClicked(object sender, RoutedEventArgs args)
    {
        if (_teamCloud is not { IsSignedIn: true } cloud)
        {
            await SignIntoCloudAsync();
            return;
        }

        cloud.SignOut();
        UpdateCloudAccount();
        _cloudTracks.Clear();
        _queue.RemoveAll(track => !_localPaths.ContainsKey(track.Id));
        if ((_pending ?? _current) is { } playing && !_localPaths.ContainsKey(playing.Id) && _audio is { } audio)
        {
            _playRequest?.Cancel();
            _current = null;
            await Task.Run(audio.Stop);
            if (_closed) return;
        }
        UpdateFolders();
        GenerateWave();
        UpdateTrackList();
    }

    private async Task SignIntoCloudAsync()
    {
        if (_teamCloud is not { } cloud || _closed)
            return;

        var username = new TextBox { Header = "Имя пользователя", MaxLength = 32 };
        var password = new PasswordBox { Header = "Пароль", MaxLength = 128 };
        var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(username);
        stack.Children.Add(password);
        stack.Children.Add(error);

        var dialog = CreateDialog("Командное облако", stack, "Войти");
        dialog.PrimaryButtonClick += async (_, click) =>
        {
            var deferral = click.GetDeferral();
            try
            {
                await cloud.SignInAsync(username.Text.Trim(), password.Password, _lifetime.Token);
            }
            catch (Exception ex)
            {
                click.Cancel = true;
                error.Message = ex is UnauthorizedAccessException ? ex.Message : "Командное облако недоступно.";
                error.IsOpen = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_closed)
        {
            UpdateCloudAccount();
            await LoadCloudAsync();
        }
    }
}

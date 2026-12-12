using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PersikMusic.Core;
using PersikMusic.Core.Audio;
using PersikMusic.Models;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private bool _loadingDevices;

    private async Task RefreshProfileAsync()
    {
        AccountText.Text = _user == null ? "Гостевой режим на этом компьютере" : _user.Username;
        LoginButton.Visibility = RegisterButton.Visibility = ShowWhen(_user == null);
        SignOutButton.Visibility = ShowWhen(_user != null);
        GenerateWave();
        await LoadPlaylistsAsync();
    }

    private async void ShowLogin(object sender, RoutedEventArgs args) => await ShowCredentialsAsync(register: false);
    private async void ShowRegister(object sender, RoutedEventArgs args) => await ShowCredentialsAsync(register: true);

    private async Task ShowCredentialsAsync(bool register)
    {
        var name = new TextBox { Header = "Имя пользователя", MaxLength = 32 };
        var password = new PasswordBox { Header = "Пароль", MaxLength = 128 };
        var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(name);
        content.Children.Add(password);
        if (register)
        {
            content.Children.Add(new TextBlock
            {
                Text = "Имя от 3 до 32 символов. Пароль от 12 до 128 символов.",
                TextWrapping = TextWrapping.Wrap
            });
        }
        content.Children.Add(error);

        string action = register ? "Создать профиль" : "Войти";
        var dialog = CreateDialog(action, content, action);
        dialog.PrimaryButtonClick += async (_, click) =>
        {
            var deferral = click.GetDeferral();
            try
            {
                string username = name.Text.Trim();
                string secret = password.Password;
                User? user = await Task.Run(() => register
                    ? _profiles.RegisterAsync(username, secret)
                    : _profiles.LoginAsync(username, secret));
                if (user == null)
                {
                    click.Cancel = true;
                    error.Message = register ? "Имя уже занято или данные не подходят." : "Неверное имя пользователя или пароль.";
                    error.IsOpen = true;
                    return;
                }

                _user = user;
                SessionService.SaveSession(user.Username, _profiles.AccessToken ?? string.Empty);
            }
            catch (Exception ex)
            {
                click.Cancel = true;
                error.Message = ex is UnauthorizedAccessException ? "Неверное имя пользователя или пароль." : "Не удалось открыть локальный профиль.";
                error.IsOpen = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_closed)
            await RefreshProfileAsync();
    }

    private async void SignOut(object sender, RoutedEventArgs args)
    {
        _profiles.SetAccessToken(null);
        SessionService.Clear();
        _user = null;
        await RefreshProfileAsync();
    }

    private void ApplyTheme()
    {
        if (ThemePicker.SelectedItem is ComboBoxItem { Tag: string theme } &&
            Enum.TryParse<ElementTheme>(theme, out var value))
        {
            Root.RequestedTheme = value;
            _settings.Theme = theme;
        }
    }

    private void ThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_ready)
            return;
        ApplyTheme();
        AppSettingsService.Save(_settings);
    }

    private void AudioSettingsChanged(object sender, RoutedEventArgs args)
    {
        if (!_ready || _loadingDevices || _audio is not { } audio)
            return;

        if (PresetPicker.SelectedItem is ComboBoxItem { Tag: string preset })
        {
            _settings.DspPreset = preset;
            audio.ApplyDspPreset(preset);
        }

        string? device = (DevicePicker.SelectedItem as AudioDeviceInfo)?.Id;
        if (_settings.AudioDeviceId != device || _settings.ExclusiveAudioMode != ExclusiveToggle.IsOn)
        {
            _settings.AudioDeviceId = device;
            _settings.ExclusiveAudioMode = ExclusiveToggle.IsOn;
            audio.SetOutputDevice(device, _settings.ExclusiveAudioMode);
            if (audio.HasAudioLoaded())
                ShowNotice("Новое устройство или режим вывода применится со следующего трека.");
        }

        AppSettingsService.Save(_settings);
    }

    private void MediaKeysChanged(object sender, RoutedEventArgs args)
    {
        if (!_ready)
            return;

        _settings.EnableSmtc = MediaKeysToggle.IsOn;
        if (_settings.EnableSmtc)
            EnableMediaControls();
        else
            _mediaControls.Dispose();

        UpdatePlayer();
        AppSettingsService.Save(_settings);
    }
}

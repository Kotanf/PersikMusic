using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PersikMusic.Core;
using PersikMusic.Core.Audio;
using PersikMusic.Models;
using PersikMusic.Services;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private bool _loadingDevices;

    private async Task RefreshProfileAsync()
    {
        ResetPlaybackSample();
        ResetDj();
        _assistantRequest?.Cancel();
        _assistantSelection.Clear();
        _assistantDescription = string.Empty;
        AssistantStatus.Text = "";
        UpdateAssistantResults();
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

    private int _outputRefresh;

    private void DefaultOutputChanged(object sender, Windows.Media.Devices.DefaultAudioRenderDeviceChangedEventArgs args)
    {
        if (args.Role == Windows.Media.Devices.AudioDeviceRole.Default)
            DispatcherQueue.TryEnqueue(async () => { if (!_closed) await RefreshOutputsAsync(); });
    }

    private async Task RefreshOutputsAsync()
    {
        int version = ++_outputRefresh;
        var devices = await Task.Run(() => WindowsAudioDeviceManager.GetOutputDevices(probeExclusive: false));
        if (_closed || version != _outputRefresh) return;
        var system = devices.FirstOrDefault(d => d.IsDefault) ?? devices[0];
        var follow = system with { Id = "", Name = "Windows · " + system.Name, IsDefault = false };
        _loadingDevices = true;
        try
        {
            DevicePicker.ItemsSource = devices.Where(d => d.Id.Length > 0).Prepend(follow).ToList();
            DevicePicker.SelectedItem = devices.FirstOrDefault(d => d.Id == _settings.AudioDeviceId && d.Id.Length > 0) ?? follow;
        }
        finally { _loadingDevices = false; }
        UpdateHeadphoneDetails();
    }

    private void UpdateHeadphoneDetails()
    {
        string mode = (PresetPicker.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
        HeadphoneDetails.Visibility = ShowWhen(HeadphoneProfile.IsHeadphoneMode(mode));
        if (HeadphoneDetails.Visibility == Visibility.Collapsed) return;
        string? output = _audio?.PlayingDeviceName ?? (DevicePicker.SelectedItem as AudioDeviceInfo)?.Name;
        var tuning = HeadphoneProfile.ForOutput(mode, output);
        string info = tuning == null ? "Модель не распознана. Звук без обработки." :
            $"{tuning.Name} · бас {tuning.BassDb:+0.0;-0.0;0} дБ · запас по уровню {1.5f + Math.Max(0, tuning.BassDb):0.0} дБ";
        if (tuning?.DirectStereo == true) info = $"{tuning.Name} · чистое стерео без эффектов";
        if (output != null && HeadphoneProfile.IsVoiceEndpoint(output))
            info += "\nВыбран голосовой режим. Для музыки выберите стереовыход и микрофон компьютера.";
        HeadphoneDetails.Text = $"{output ?? "Выход Windows"}\n{info}";
    }

    private void OpenAudioMenu(object sender, RoutedEventArgs args)
    {
        SetSheet(false, false);
        Navigation.SelectedItem = Navigation.SettingsItem;
        AudioMenu.IsExpanded = true;
        Settings.ChangeView(null, 0, null, true);
    }

    private void AudioSettingsChanged(object sender, RoutedEventArgs args)
    {
        if (!_ready || _loadingDevices || _audio is not { } audio)
            return;

        string? device = (DevicePicker.SelectedItem as AudioDeviceInfo)?.Id;
        if (device == "") device = null;
        if ((ReferenceEquals(sender, DevicePicker) && _settings.AudioDeviceId != device) || ReferenceEquals(sender, ExclusiveToggle))
        {
            if (ReferenceEquals(sender, DevicePicker)) _settings.AudioDeviceId = device;
            _settings.ExclusiveAudioMode = ExclusiveToggle.IsOn;
            audio.SetOutputDevice(_settings.AudioDeviceId, _settings.ExclusiveAudioMode);
            if (audio.HasAudioLoaded())
                ShowNotice("Новое устройство или режим вывода применится со следующего трека.");
        }

        UpdateHeadphoneDetails();
        if (PresetPicker.SelectedItem is ComboBoxItem { Tag: string preset })
        {
            _settings.DspPreset = preset;
            audio.ApplyDspPreset(preset);
        }
        UpdatePlayer();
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

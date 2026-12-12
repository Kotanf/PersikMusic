#pragma warning disable CA1416

using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Windows;
using PersikMusic.Core;
using PersikMusic.Core.Audio;
using PersikMusic.Services;
using Wpf.Ui.Controls;

namespace PersikMusic
{
    [SupportedOSPlatform("windows")]
    public partial class SettingsWindow : FluentWindow
    {
        private AppSettings _settings = new();
        private readonly AudioCache _audioCache = new();
        private readonly PersikMusicService? _musicService;

        public SettingsWindow(PersikMusicService? musicService = null)
        {
            _musicService = musicService;
            InitializeComponent();
            Loaded += SettingsWindow_Loaded;
        }

        private void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
        {
            _settings = AppSettingsService.Load();

            // Populate WASAPI audio devices
            var devices = WindowsAudioDeviceManager.GetOutputDevices();
            AudioDevicesCombo.ItemsSource = devices;

            if (!string.IsNullOrWhiteSpace(_settings.AudioDeviceId))
            {
                var match = devices.FirstOrDefault(d => string.Equals(d.Id, _settings.AudioDeviceId, StringComparison.OrdinalIgnoreCase));
                AudioDevicesCombo.SelectedItem = match ?? devices.FirstOrDefault(d => d.IsDefault);
            }
            else
            {
                AudioDevicesCombo.SelectedItem = devices.FirstOrDefault(d => d.IsDefault);
            }

            ExclusiveModeCheck.IsChecked = _settings.ExclusiveAudioMode;
            BitPerfectCheck.IsChecked = _settings.BitPerfectDirect;
            SmtcCheck.IsChecked = _settings.EnableSmtc;

            DefaultVolumeSlider.Value = _settings.DefaultVolume;
            ShuffleCheck.IsChecked = _settings.Shuffle;
            RepeatCheck.IsChecked = _settings.RepeatOne;
            RememberPositionCheck.IsChecked = _settings.RememberPosition;

            VersionText.Text = $"Версия {PersikUpdater.CurrentVersionText} • Windows 11 Native WASAPI / SMTC";

            UpdateVolumeText();
            UpdateCacheSizeText();
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            _settings.DefaultVolume = (float)DefaultVolumeSlider.Value;
            _settings.Shuffle = ShuffleCheck.IsChecked == true;
            _settings.RepeatOne = RepeatCheck.IsChecked == true;
            _settings.RememberPosition = RememberPositionCheck.IsChecked == true;
            _settings.ExclusiveAudioMode = ExclusiveModeCheck.IsChecked == true;
            _settings.BitPerfectDirect = BitPerfectCheck.IsChecked == true;
            _settings.EnableSmtc = SmtcCheck.IsChecked == true;

            if (AudioDevicesCombo.SelectedItem is AudioDeviceInfo selDevice)
            {
                _settings.AudioDeviceId = selDevice.Id;

                if (_musicService != null)
                {
                    _musicService.SelectedDevice = WindowsAudioDeviceManager.GetDeviceById(selDevice.Id);
                }
            }

            if (_musicService != null)
            {
                _musicService.ExclusiveMode = _settings.ExclusiveAudioMode;
            }

            AppSettingsService.Save(_settings);
            Close();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void DefaultVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
            => UpdateVolumeText();

        private void UpdateVolumeText()
        {
            if (VolumeValueText != null)
                VolumeValueText.Text = $"{Math.Round(DefaultVolumeSlider.Value * 100)}%";
        }

        private void UpdateCacheSizeText()
        {
            if (CacheSizeText == null) return;

            long bytes = _audioCache.GetCurrentCacheSizeBytes();
            double megabytes = bytes / (1024.0 * 1024.0);
            CacheSizeText.Text = $"Текущий объем: {megabytes:0.0} МБ (макс. 1024 МБ)";
        }

        private void ClearCache_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _audioCache.ClearAll();
                UpdateCacheSizeText();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Не удалось полностью очистить кэш: {ex.Message}", "Кэш", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
        }
    }
}

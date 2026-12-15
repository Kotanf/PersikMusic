using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace PersikMusic.WinUI3;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _seekDelay = new() { Interval = TimeSpan.FromMilliseconds(130) };
    private DateTimeOffset? _sleepDeadline;
    private bool _sleepAtEnd;

    private void SleepChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_ready || SleepPicker.SelectedItem is not ComboBoxItem { Tag: string value } ||
            !int.TryParse(value, out int minutes)) return;

        _sleepAtEnd = minutes == -1;
        _sleepDeadline = minutes > 0 ? DateTimeOffset.UtcNow.AddMinutes(minutes) : null;
        if (_sheetOpen) RefreshSheet(_pending ?? _current);
    }

    private void CheckSleepTimer()
    {
        if (_sleepDeadline is not { } deadline || DateTimeOffset.UtcNow < deadline) return;
        SleepPicker.SelectedIndex = 0;
        _playRequest?.Cancel();
        if (_audio?.IsPlaying() == true) _audio.Pause();
        SavePosition();
        UpdatePlayer();
        ShowNotice("Таймер сна поставил музыку на паузу.");
    }

    private void PlayerWheel(object sender, PointerRoutedEventArgs args)
    {
        var pointer = args.GetCurrentPoint(PlayerBar).Properties;
        if (!_ready || pointer.IsHorizontalMouseWheel || pointer.MouseWheelDelta == 0) return;
        VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + Math.Sign(pointer.MouseWheelDelta) * 4, 0, 100);
        args.Handled = true;
    }

    private void LibraryKeys(object sender, KeyRoutedEventArgs args)
    {
        if (!_ready || _closed || args.Handled || args.Key is not (VirtualKey.M or VirtualKey.Space or
            VirtualKey.Up or VirtualKey.Down or VirtualKey.Left or VirtualKey.Right)) return;
        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Count != 0) return;
        for (var element = args.OriginalSource as DependencyObject; element != null;
             element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
        {
            if (element is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or ComboBox) return;
            if (args.Key == VirtualKey.Space && element is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or Slider or ToggleSwitch) return;
        }
        static bool Down(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (Down(VirtualKey.Menu) || Down(VirtualKey.Shift) || Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) return;
        bool ctrl = Down(VirtualKey.Control);
        if (args.Key is VirtualKey.Space or VirtualKey.M)
        {
            if (ctrl) return;
            args.Handled = true;
            if (args.KeyStatus.WasKeyDown) return;
            if (args.Key == VirtualKey.M) ToggleMute(sender, args);
            else if (PlayButton.IsEnabled) PlayerCommand(1);
        }
        else if (ctrl)
        {
            args.Handled = true;
            if (args.Key is VirtualKey.Up or VirtualKey.Down)
                VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + (args.Key == VirtualKey.Up ? 5 : -5), 0, 100);
            else if (!args.KeyStatus.WasKeyDown) PlayerCommand(args.Key == VirtualKey.Left ? 0 : 2);
        }
    }

    private async void PlayerShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_closed || !_ready || Root.XamlRoot == null ||
            Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Count != 0) return;
        if (sender.Key == VirtualKey.Escape && !_sheetOpen) return;
        args.Handled = true;
        switch (sender.Key)
        {
            case VirtualKey.Escape:
            case VirtualKey.J:
                if (CompactPlayer.Visibility != Visibility.Visible) SetSheet(!_sheetOpen);
                break;
            case VirtualKey.P:
                if (PlayButton.IsEnabled) PlayClicked(sender, new RoutedEventArgs());
                break;
            case VirtualKey.M when sender.Modifiers.HasFlag(VirtualKeyModifiers.Shift):
                ToggleMute(sender, new RoutedEventArgs());
                break;
            case VirtualKey.M:
                ToggleMiniPlayer(sender, new RoutedEventArgs());
                break;
            case VirtualKey.F:
                if (CompactPlayer.Visibility == Visibility.Visible)
                    ToggleMiniPlayer(sender, new RoutedEventArgs());
                SetSheet(false, false);
                Navigation.SelectedItem = LibraryItem;
                if (SelectedResourceFolder != null) FolderPicker.SelectedIndex = 0;
                Search.Focus(FocusState.Keyboard);
                break;
            case VirtualKey.Left when sender.Modifiers == VirtualKeyModifiers.Menu: SkipSeconds(-15); break;
            case VirtualKey.Right when sender.Modifiers == VirtualKeyModifiers.Menu: SkipSeconds(15); break;
            case VirtualKey.Left: await MoveAsync(-1); break;
            case VirtualKey.Right: await MoveAsync(1); break;
        }
    }

    private void Rewind15(object sender, RoutedEventArgs args) => SkipSeconds(-15);
    private void Forward15(object sender, RoutedEventArgs args) => SkipSeconds(15);

    private void SkipSeconds(int seconds)
    {
        if (_closed || _pending != null || _current == null || _audio == null) return;
        double total = _audio.TotalTime.TotalSeconds;
        if (total <= 0) return;
        double start = _seekDelay.IsEnabled ? SeekSlider.Value * total / 100 : _audio.CurrentTime.TotalSeconds;
        SeekSlider.Value = Math.Clamp((start + seconds) * 100 / total, 0, 100);
    }

    private void FilesDragged(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        args.AcceptedOperation = DataPackageOperation.Copy;
        args.DragUIOverride.Caption = "Добавить музыку в медиатеку";
        args.Handled = true;
    }

    private async void FilesDropped(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        args.Handled = true;
        var deferral = args.GetDeferral();
        try
        {
            var files = await args.DataView.GetStorageItemsAsync();
            if (_closed) return;
            var paths = files.OfType<StorageFile>().Select(file => file.Path)
                .Where(path => LocalExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)).ToArray();
            if (paths.Length == 0)
            {
                ShowNotice("Перетащите аудиофайл. Для папки выберите «Добавить папку» в медиатеке.");
                return;
            }
            Navigation.SelectedItem = LibraryItem;
            ImportLocalPaths(paths);
        }
        catch (Exception ex)
        {
            if (!_closed) ShowError("Не удалось прочитать файлы из Проводника.", ex);
        }
        finally { deferral.Complete(); }
    }
}

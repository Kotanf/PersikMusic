using PersikMusic.Core;
using PersikMusic.Core.Networking;
using PersikMusic.Models;
using System;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Wpf.Ui.Controls;

namespace PersikMusic
{
    [SupportedOSPlatform("windows")]
    public partial class LoginWindow : FluentWindow
    {
        private BackendApiClient? _db;
        private bool _isBusy;
        private bool _isLoginPasswordRevealed;
        private bool _isRegPasswordRevealed;
        private bool _isRegConfirmPasswordRevealed;

        public LoginWindow()
        {
            InitializeComponent();
            Loaded += LoginWindow_Loaded;
        }

        #region Жизненный цикл и анимации --------------------------------------------

        private void LoginWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // Плавное появление карточки формы (Fade + SlideUp)
            if (CardContainer != null && CardTranslate != null)
            {
                CardContainer.Opacity = 0;
                CardTranslate.Y = 20;

                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease };
                var slideUp = new DoubleAnimation(20, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease };

                CardContainer.BeginAnimation(UIElement.OpacityProperty, fadeIn);
                CardTranslate.BeginAnimation(TranslateTransform.YProperty, slideUp);
            }

            try
            {
                _db = BackendApiClient.Instance;

                // Загружаем сохранённую сессию если есть
                var savedSession = SessionService.LoadSession();
                if (savedSession != null && !string.IsNullOrWhiteSpace(savedSession.Username))
                {
                    UsernameBox.Text = savedSession.Username;
                }
                else if (string.IsNullOrWhiteSpace(UsernameBox.Text))
                {
                    UsernameBox.Text = !string.IsNullOrWhiteSpace(Environment.UserName)
                        ? Environment.UserName
                        : "Persik";
                }

                if (string.IsNullOrWhiteSpace(UsernameBox.Text))
                {
                    UsernameBox.Focus();
                }
                else
                {
                    PasswordBox.Focus();
                }
            }
            catch (Exception ex)
            {
                ShowStatus($"Ошибка инициализации: {ex.Message}", isError: true);
                SetButtonsEnabled(false);
            }
        }

        private void InputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (LoginFormContainer.Visibility == Visibility.Visible)
                {
                    Login_Click(this, new RoutedEventArgs());
                }
                else
                {
                    Register_Click(this, new RoutedEventArgs());
                }
                e.Handled = true;
            }
        }

        #endregion

        #region Переключение табов (Вход / Регистрация) ------------------------------

        private void TabLogin_Click(object sender, RoutedEventArgs e)
        {
            if (LoginFormContainer.Visibility == Visibility.Visible) return;

            // Синхронизируем имя если ввели на вкладке регистрации
            if (!string.IsNullOrWhiteSpace(RegUsernameBox.Text))
            {
                UsernameBox.Text = RegUsernameBox.Text;
            }

            // Переключаем стили кнопок
            TabLoginBtn.Appearance = ControlAppearance.Primary;
            TabLoginBtn.Background = (Brush)FindResource("GrooveAccentBrush");
            TabLoginBtn.Foreground = Brushes.White;

            TabRegisterBtn.Appearance = ControlAppearance.Transparent;
            TabRegisterBtn.Background = Brushes.Transparent;
            TabRegisterBtn.Foreground = new SolidColorBrush(Color.FromRgb(136, 142, 157));

            CrossFade(RegisterFormContainer, LoginFormContainer);
            HideStatus();
            UsernameBox.Focus();
        }

        private void TabRegister_Click(object sender, RoutedEventArgs e)
        {
            if (RegisterFormContainer.Visibility == Visibility.Visible) return;

            // Синхронизируем имя из вкладки входа
            if (!string.IsNullOrWhiteSpace(UsernameBox.Text))
            {
                RegUsernameBox.Text = UsernameBox.Text;
            }

            // Переключаем стили кнопок
            TabRegisterBtn.Appearance = ControlAppearance.Primary;
            TabRegisterBtn.Background = (Brush)FindResource("GrooveAccentBrush");
            TabRegisterBtn.Foreground = Brushes.White;

            TabLoginBtn.Appearance = ControlAppearance.Transparent;
            TabLoginBtn.Background = Brushes.Transparent;
            TabLoginBtn.Foreground = new SolidColorBrush(Color.FromRgb(136, 142, 157));

            CrossFade(LoginFormContainer, RegisterFormContainer);
            HideStatus();
            RegUsernameBox.Focus();
        }

        private static void CrossFade(FrameworkElement hideEl, FrameworkElement showEl)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120));
            fadeOut.Completed += (_, _) =>
            {
                hideEl.Visibility = Visibility.Collapsed;
                showEl.Visibility = Visibility.Visible;
                showEl.Opacity = 0;

                var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
                showEl.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            };
            hideEl.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }

        #endregion

        #region Показ / Скрытие пароля ----------------------------------------------

        private void TogglePassword_Click(object sender, RoutedEventArgs e)
        {
            _isLoginPasswordRevealed = !_isLoginPasswordRevealed;
            if (_isLoginPasswordRevealed)
            {
                PasswordTextBox.Text = PasswordBox.Password;
                PasswordBox.Visibility = Visibility.Collapsed;
                PasswordTextBox.Visibility = Visibility.Visible;
                TogglePasswordIcon.Symbol = SymbolRegular.EyeOff24;
                PasswordTextBox.Focus();
                PasswordTextBox.CaretIndex = PasswordTextBox.Text.Length;
            }
            else
            {
                PasswordBox.Password = PasswordTextBox.Text;
                PasswordTextBox.Visibility = Visibility.Collapsed;
                PasswordBox.Visibility = Visibility.Visible;
                TogglePasswordIcon.Symbol = SymbolRegular.Eye24;
                PasswordBox.Focus();
            }
        }

        private void RegTogglePassword_Click(object sender, RoutedEventArgs e)
        {
            _isRegPasswordRevealed = !_isRegPasswordRevealed;
            if (_isRegPasswordRevealed)
            {
                RegPasswordTextBox.Text = RegPasswordBox.Password;
                RegPasswordBox.Visibility = Visibility.Collapsed;
                RegPasswordTextBox.Visibility = Visibility.Visible;
                RegTogglePasswordIcon.Symbol = SymbolRegular.EyeOff24;
                RegPasswordTextBox.Focus();
                RegPasswordTextBox.CaretIndex = RegPasswordTextBox.Text.Length;
            }
            else
            {
                RegPasswordBox.Password = RegPasswordTextBox.Text;
                RegPasswordTextBox.Visibility = Visibility.Collapsed;
                RegPasswordBox.Visibility = Visibility.Visible;
                RegTogglePasswordIcon.Symbol = SymbolRegular.Eye24;
                RegPasswordBox.Focus();
            }
        }

        private void RegToggleConfirmPassword_Click(object sender, RoutedEventArgs e)
        {
            _isRegConfirmPasswordRevealed = !_isRegConfirmPasswordRevealed;
            if (_isRegConfirmPasswordRevealed)
            {
                RegConfirmPasswordTextBox.Text = RegConfirmPasswordBox.Password;
                RegConfirmPasswordBox.Visibility = Visibility.Collapsed;
                RegConfirmPasswordTextBox.Visibility = Visibility.Visible;
                RegToggleConfirmPasswordIcon.Symbol = SymbolRegular.EyeOff24;
                RegConfirmPasswordTextBox.Focus();
                RegConfirmPasswordTextBox.CaretIndex = RegConfirmPasswordTextBox.Text.Length;
            }
            else
            {
                RegConfirmPasswordBox.Password = RegConfirmPasswordTextBox.Text;
                RegConfirmPasswordTextBox.Visibility = Visibility.Collapsed;
                RegConfirmPasswordBox.Visibility = Visibility.Visible;
                RegToggleConfirmPasswordIcon.Symbol = SymbolRegular.Eye24;
                RegConfirmPasswordBox.Focus();
            }
        }

        private void RegPassword_PasswordChanged(object sender, RoutedEventArgs e)
        {
            UpdatePasswordMatchIndicator();
        }

        private void RegPasswordText_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdatePasswordMatchIndicator();
        }

        private void UpdatePasswordMatchIndicator()
        {
            string p1 = _isRegPasswordRevealed ? RegPasswordTextBox.Text : RegPasswordBox.Password;
            string p2 = _isRegConfirmPasswordRevealed ? RegConfirmPasswordTextBox.Text : RegConfirmPasswordBox.Password;

            if (string.IsNullOrEmpty(p1) && string.IsNullOrEmpty(p2))
            {
                RegPasswordMatchText.Text = "";
                return;
            }

            if (!string.IsNullOrEmpty(p1) && p1 == p2)
            {
                RegPasswordMatchText.Text = "Пароли совпадают ✓";
                RegPasswordMatchText.Foreground = new SolidColorBrush(Color.FromRgb(56, 229, 255));
            }
            else if (!string.IsNullOrEmpty(p2))
            {
                RegPasswordMatchText.Text = "Пароли не совпадают";
                RegPasswordMatchText.Foreground = new SolidColorBrush(Color.FromRgb(255, 110, 110));
            }
            else
            {
                RegPasswordMatchText.Text = "";
            }
        }

        private string GetCurrentLoginPassword()
        {
            return _isLoginPasswordRevealed ? PasswordTextBox.Text : PasswordBox.Password;
        }

        private string GetCurrentRegPassword()
        {
            return _isRegPasswordRevealed ? RegPasswordTextBox.Text : RegPasswordBox.Password;
        }

        private string GetCurrentRegConfirmPassword()
        {
            return _isRegConfirmPasswordRevealed ? RegConfirmPasswordTextBox.Text : RegConfirmPasswordBox.Password;
        }

        #endregion

        #region Авторизация (Вход) ---------------------------------------------------

        private async void Login_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _db == null) return;

            string username = UsernameBox.Text.Trim();
            string password = GetCurrentLoginPassword();

            if (string.IsNullOrWhiteSpace(username))
            {
                ShowStatus("Введите имя пользователя", isError: true);
                ShakeCard();
                UsernameBox.Focus();
                return;
            }

            _isBusy = true;
            SetButtonsEnabled(false);
            ShowStatus("Вход в аккаунт…");

            try
            {
                User? user = await Task.Run(() => _db.LoginAsync(username, password));

                if (user == null)
                {
                    ShowStatus("Не удалось войти. Проверьте имя или пароль", isError: true);
                    ShakeCard();
                    return;
                }

                ShowStatus("Успешный вход! Запуск плеера…", isSuccess: true);

                if (RememberMeCheck.IsChecked == true)
                {
                    SessionService.SaveSession(user.Username, _db.AccessToken ?? string.Empty);
                }

                await Task.Delay(250);
                LaunchMainWindow(user);
            }
            catch (Exception ex)
            {
                ShowStatus(ex.Message, isError: true);
                ShakeCard();
            }
            finally
            {
                if (IsLoaded)
                {
                    _isBusy = false;
                    SetButtonsEnabled(true);
                }
            }
        }

        #endregion

        #region Быстрый вход (в 1 клик) ----------------------------------------------

        private async void QuickLogin_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _db == null) return;

            _isBusy = true;
            SetButtonsEnabled(false);
            ShowStatus("Быстрое подключение к Persik Hi-Fi…");

            try
            {
                string username = !string.IsNullOrWhiteSpace(UsernameBox.Text)
                    ? UsernameBox.Text.Trim()
                    : (!string.IsNullOrWhiteSpace(Environment.UserName) ? Environment.UserName : "Persik");

                User user = await _db.GetOrCreateDefaultUserAsync(username);
                SessionService.SaveSession(user.Username, _db.AccessToken ?? string.Empty);

                ShowStatus("Вход выполнен ✓", isSuccess: true);
                await Task.Delay(200);

                LaunchMainWindow(user);
            }
            catch (Exception ex)
            {
                ShowStatus($"Ошибка входа: {ex.Message}", isError: true);
                _isBusy = false;
                SetButtonsEnabled(true);
                ShakeCard();
            }
        }

        #endregion

        #region Регистрация (Создать профиль) ----------------------------------------

        private async void Register_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _db == null) return;

            string username = RegUsernameBox.Text.Trim();
            string password = GetCurrentRegPassword();
            string confirm = GetCurrentRegConfirmPassword();

            if (username.Length < 3 || username.Length > 32)
            {
                ShowStatus("Имя пользователя должно содержать от 3 до 32 символов", isError: true);
                ShakeCard();
                RegUsernameBox.Focus();
                return;
            }

            if (password.Length is < 12 or > 128)
            {
                ShowStatus("Пароль должен содержать от 12 до 128 символов", isError: true);
                ShakeCard();
                return;
            }

            if (password != confirm)
            {
                ShowStatus("Введенные пароли не совпадают", isError: true);
                ShakeCard();
                return;
            }

            _isBusy = true;
            SetButtonsEnabled(false);
            ShowStatus("Создание профиля пользователя…");

            try
            {
                User? user = await Task.Run(() => _db.RegisterAsync(username, password));
                if (user == null)
                {
                    ShowStatus("Пользователь с таким именем уже существует", isError: true);
                    ShakeCard();
                    return;
                }

                ShowStatus("Профиль успешно создан ✓ Запуск…", isSuccess: true);
                SessionService.SaveSession(user.Username, _db.AccessToken ?? string.Empty);

                await Task.Delay(300);
                LaunchMainWindow(user);
            }
            catch (Exception ex)
            {
                ShowStatus($"Ошибка регистрации: {ex.Message}", isError: true);
                ShakeCard();
            }
            finally
            {
                if (IsLoaded)
                {
                    _isBusy = false;
                    SetButtonsEnabled(true);
                }
            }
        }

        #endregion

        #region Запуск главного окна -------------------------------------------------

        private void LaunchMainWindow(User user)
        {
            var main = new MainWindow();
            main.SetUser(user);
            Application.Current.MainWindow = main;
            main.Show();
            Close();
        }

        #endregion

        #region Вспомогательные методы и анимация ошибок -----------------------------

        private void SetButtonsEnabled(bool enabled)
        {
            LoginButton.IsEnabled = enabled;
            RegisterButton.IsEnabled = enabled;
            if (QuickLoginButton != null) QuickLoginButton.IsEnabled = enabled;
            UsernameBox.IsEnabled = enabled;
            PasswordBox.IsEnabled = enabled;
            PasswordTextBox.IsEnabled = enabled;
            RegUsernameBox.IsEnabled = enabled;
            RegPasswordBox.IsEnabled = enabled;
            RegPasswordTextBox.IsEnabled = enabled;
            RegConfirmPasswordBox.IsEnabled = enabled;
            RegConfirmPasswordTextBox.IsEnabled = enabled;
            TabLoginBtn.IsEnabled = enabled;
            TabRegisterBtn.IsEnabled = enabled;
        }

        private void ShowStatus(string message, bool isError = false, bool isSuccess = false)
        {
            if (StatusBorder == null || StatusText == null || StatusIcon == null) return;

            StatusText.Text = message;
            StatusBorder.Visibility = Visibility.Visible;

            if (isError)
            {
                StatusBorder.Background = new SolidColorBrush(Color.FromArgb(40, 255, 60, 60));
                StatusBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(80, 255, 60, 60));
                StatusIcon.Symbol = SymbolRegular.ErrorCircle24;
                StatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(255, 100, 100));
            }
            else if (isSuccess)
            {
                StatusBorder.Background = new SolidColorBrush(Color.FromArgb(40, 56, 229, 255));
                StatusBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(80, 56, 229, 255));
                StatusIcon.Symbol = SymbolRegular.CheckmarkCircle24;
                StatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(56, 229, 255));
            }
            else
            {
                StatusBorder.Background = new SolidColorBrush(Color.FromArgb(35, 0, 134, 240));
                StatusBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(70, 0, 134, 240));
                StatusIcon.Symbol = SymbolRegular.Info24;
                StatusIcon.Foreground = (Brush)FindResource("GrooveAccentBrush");
            }
        }

        private void HideStatus()
        {
            if (StatusBorder != null) StatusBorder.Visibility = Visibility.Collapsed;
        }

        private void ShakeCard()
        {
            if (CardTranslate == null) return;

            var anim = new DoubleAnimationUsingKeyFrames();
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(-8, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(50))));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(8, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100))));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(-5, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(150))));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(5, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200))));
            anim.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250))));

            CardTranslate.BeginAnimation(TranslateTransform.XProperty, anim);
        }

        #endregion
    }
}

using System.Runtime.Versioning;
using System.Windows;

namespace PersikMusic.Dialogs
{
    [SupportedOSPlatform("windows")]
    public partial class InputDialog : Window
    {
        public string Result { get; private set; } = string.Empty;

        public InputDialog(string title, string prompt, string defaultValue = "")
        {
            InitializeComponent();
            Title = title;
            PromptText.Text = prompt;
            InputBox.Text = defaultValue;
            Loaded += (_, _) => InputBox.Focus();
        }

        public static string? Show(Window owner, string title, string prompt, string defaultValue = "")
        {
            var dialog = new InputDialog(title, prompt, defaultValue)
            {
                Owner = owner
            };

            return dialog.ShowDialog() == true ? dialog.Result : null;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            Result = InputBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(Result))
            {
                MessageBox.Show("Поле не может быть пустым.", Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TransactionMonitor.Services;

namespace TransactionMonitor.Views
{
    public sealed partial class LoginPage : Page
    {
        public LoginPage()
        {
            this.InitializeComponent();
            this.Loaded += (s, e) =>
            {
                LeftFadeIn.Begin();
                RightFadeIn.Begin();
                UsernameBox.Focus(FocusState.Programmatic);
            };
        }

        private void Login_Click(object sender, RoutedEventArgs e) => DoLogin();

        private void Input_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
                DoLogin();
        }

        private void DoLogin()
        {
            var username = UsernameBox.Text.Trim();
            var password = PasswordBox.Password;

            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            {
                ShowError("Введите логин и пароль");
                return;
            }

            LoginButton.IsEnabled = false;
            try
            {
                var result = SessionService.Login(username, password);

                if (result.Status == LoginStatus.Success)
                {
                    ErrorBorder.Visibility = Visibility.Collapsed;
                    Frame.Navigate(typeof(MainShellPage));
                    return;
                }

                ShowError(result.Message);
                PasswordBox.Password = "";

                if (result.Status == LoginStatus.Blocked)
                {
                    // Для заблокированной учётной записи поле пароля блокируем,
                    // чтобы исключить повторные попытки подбора.
                    UsernameBox.IsEnabled = true;
                }
            }
            finally
            {
                LoginButton.IsEnabled = true;
            }
        }

        private void ShowError(string message)
        {
            ErrorText.Text = message;
            ErrorBorder.Visibility = Visibility.Visible;
        }
    }
}

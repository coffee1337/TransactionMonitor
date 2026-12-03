using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TransactionMonitor.Models;
using TransactionMonitor.Services;

namespace TransactionMonitor.Views
{
    public sealed partial class AdminPage : Page
    {
        private readonly DatabaseService _db = new();
        private List<UserViewModel> _users = new();
        private List<AuditLogEntry> _audit = new();
        private bool _dialogOpen;

        /// <summary>Разметка полностью разобрана (защита от событий внутри InitializeComponent).</summary>
        private bool _uiReady;

        public AdminPage()
        {
            this.InitializeComponent();
            _uiReady = true;
            this.Loaded += (_, _) =>
            {
                if (!SessionService.CanAdminister)
                {
                    // Страница доступна только администратору
                    if (Frame.CanGoBack)
                        Frame.GoBack();
                    return;
                }

                LoadUsers();
                LoadAuditFilters();
                LoadAudit();
            };
        }

        // =====================================================================
        // ПОЛЬЗОВАТЕЛИ
        // =====================================================================

        private void LoadUsers()
        {
            try
            {
                _users = _db.GetUsers().Select(u => new UserViewModel(u)).ToList();
                UsersList.ItemsSource = _users;
            }
            catch (SqlException ex)
            {
                _ = ShowErrorAsync("Не удалось загрузить пользователей", ex.Message);
            }
        }

        private async void CreateUser_Click(object sender, RoutedEventArgs e)
        {
            if (_dialogOpen)
                return;

            _dialogOpen = true;
            try
            {
                var usernameBox = new TextBox { PlaceholderText = "user_name" };
                var fullNameBox = new TextBox { PlaceholderText = "Иванов Иван Иванович" };
                var emailBox = new TextBox { PlaceholderText = "user@example.ru" };
                var passwordBox = new PasswordBox { PlaceholderText = "Пароль не короче 6 символов" };

                var roleCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var roleName in new[] { "Admin", "Analyst", "Operator" })
                    roleCombo.Items.Add(roleName);
                roleCombo.SelectedIndex = 2;

                var form = new StackPanel { Spacing = 10, MinWidth = 400 };
                form.Children.Add(new TextBlock { Text = "Логин" });
                form.Children.Add(usernameBox);
                form.Children.Add(new TextBlock { Text = "ФИО" });
                form.Children.Add(fullNameBox);
                form.Children.Add(new TextBlock { Text = "Email (необязательно)" });
                form.Children.Add(emailBox);
                form.Children.Add(new TextBlock { Text = "Пароль" });
                form.Children.Add(passwordBox);
                form.Children.Add(new TextBlock { Text = "Роль" });
                form.Children.Add(roleCombo);

                var dialog = new ContentDialog
                {
                    Title = "Новый пользователь",
                    Content = new ScrollViewer { Content = form, MaxHeight = 520 },
                    PrimaryButtonText = "Создать",
                    CloseButtonText = "Отмена",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = this.XamlRoot
                };

                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                    return;

                var username = usernameBox.Text.Trim();
                var fullName = fullNameBox.Text.Trim();
                var password = passwordBox.Password;
                var role = roleCombo.SelectedItem?.ToString() ?? "Operator";
                var email = emailBox.Text.Trim();

                if (username.Length < 3)
                {
                    await ShowErrorAsync("Проверьте данные", "Логин должен содержать не менее 3 символов.");
                    return;
                }

                if (string.IsNullOrWhiteSpace(fullName))
                {
                    await ShowErrorAsync("Проверьте данные", "Укажите ФИО пользователя.");
                    return;
                }

                if (password.Length < 6)
                {
                    await ShowErrorAsync("Проверьте данные", "Пароль должен содержать не менее 6 символов.");
                    return;
                }

                var userId = _db.CreateUser(username, password, fullName, role,
                    string.IsNullOrWhiteSpace(email) ? null : email);

                _db.LogAudit(SessionService.UserId, SessionService.Username,
                    "USER_CREATED", "Users", userId,
                    $"Создан пользователь «{username}» с ролью {role}");

                LoadUsers();
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Не удалось создать пользователя", ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private async void UsersList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (_dialogOpen || e.ClickedItem is not UserViewModel vm)
                return;

            _dialogOpen = true;
            try
            {
                var roleCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var roleName in new[] { "Admin", "Analyst", "Operator" })
                    roleCombo.Items.Add(roleName);
                roleCombo.SelectedItem = vm.RoleCode;

                var activeSwitch = new ToggleSwitch
                {
                    Header = "Учётная запись активна",
                    IsOn = vm.IsActive,
                    IsEnabled = vm.UserID != SessionService.CurrentUser?.UserID
                };

                var panel = new StackPanel { Spacing = 10, MinWidth = 400 };
                panel.Children.Add(MakeRow("Пользователь", $"#{vm.UserID} — {vm.Username}"));
                panel.Children.Add(MakeRow("ФИО", vm.FullName));
                panel.Children.Add(MakeRow("Email", vm.Email ?? "—"));
                panel.Children.Add(new TextBlock { Text = "Роль", Margin = new Thickness(0, 6, 0, 0) });
                panel.Children.Add(roleCombo);
                panel.Children.Add(activeSwitch);

                if (vm.UserID == SessionService.CurrentUser?.UserID)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "Нельзя заблокировать собственную учётную запись.",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = (SolidColorBrush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                    });
                }

                var dialog = new ContentDialog
                {
                    Title = "Карточка пользователя",
                    Content = panel,
                    PrimaryButtonText = "Сохранить",
                    CloseButtonText = "Закрыть",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = this.XamlRoot
                };

                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                    return;

                var newRole = roleCombo.SelectedItem?.ToString() ?? vm.RoleCode;
                var newActive = activeSwitch.IsOn;

                if (newRole != vm.RoleCode)
                {
                    _db.UpdateUserRole(vm.UserID, newRole);
                    _db.LogAudit(SessionService.UserId, SessionService.Username,
                        "USER_ROLE_CHANGED", "Users", vm.UserID,
                        $"Пользователь «{vm.Username}»: роль {vm.RoleCode} -> {newRole}");
                }

                if (newActive != vm.IsActive)
                {
                    _db.SetUserActive(vm.UserID, newActive);
                    _db.LogAudit(SessionService.UserId, SessionService.Username,
                        newActive ? "USER_UNBLOCKED" : "USER_BLOCKED", "Users", vm.UserID,
                        $"Учётная запись «{vm.Username}» " +
                        (newActive ? "разблокирована" : "заблокирована"));
                }

                LoadUsers();
                LoadAudit();
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Не удалось сохранить изменения", ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        // =====================================================================
        // ЖУРНАЛ АУДИТА
        // =====================================================================

        private void LoadAuditFilters()
        {
            try
            {
                var types = _db.GetAuditActionTypes();
                var items = new List<string> { "Все события" };
                items.AddRange(types);

                AuditActionFilter.ItemsSource = items;
                AuditActionFilter.SelectedIndex = 0;
            }
            catch (SqlException ex)
            {
                _ = ShowErrorAsync("Не удалось загрузить фильтры журнала", ex.Message);
            }
        }

        private void LoadAudit()
        {
            if (!_uiReady)
                return;

            try
            {
                var search = AuditSearchBox.Text?.Trim();
                var action = AuditActionFilter.SelectedItem?.ToString();
                if (action == "Все события")
                    action = null;

                _audit = _db.GetAuditLog(string.IsNullOrWhiteSpace(search) ? null : search,
                    action, 300);

                AuditList.ItemsSource = _audit;
                AuditCountText.Text = $"Записей: {_audit.Count}";
            }
            catch (SqlException ex)
            {
                _ = ShowErrorAsync("Не удалось загрузить журнал аудита", ex.Message);
            }
        }

        private void AuditFilter_Changed(object sender, object e) => LoadAudit();

        // =====================================================================
        // ВСПОМОГАТЕЛЬНЫЕ
        // =====================================================================

        private static StackPanel MakeRow(string label, string value)
        {
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = (SolidColorBrush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
            panel.Children.Add(new TextBlock
            {
                Text = value,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            return panel;
        }

        private async Task ShowErrorAsync(string title, string message)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "Закрыть",
                XamlRoot = this.XamlRoot
            };
            await dialog.ShowAsync();
        }
    }

    public class UserViewModel
    {
        public int UserID { get; set; }
        public string Username { get; set; } = "";
        public string FullName { get; set; } = "";
        public string RoleCode { get; set; } = "Operator";
        public string RoleDisplayName { get; set; } = "";
        public string? Email { get; set; }
        public bool IsActive { get; set; }

        public string IdText => $"#{UserID}";
        public string StatusText => IsActive ? "Активен" : "Заблокирован";

        public SolidColorBrush StatusBg => IsActive
            ? new SolidColorBrush(ColorHelper.FromArgb(30, 76, 175, 80))
            : new SolidColorBrush(ColorHelper.FromArgb(30, 244, 67, 54));

        public SolidColorBrush StatusFg => IsActive
            ? new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80))
            : new SolidColorBrush(ColorHelper.FromArgb(255, 244, 67, 54));

        public UserViewModel(User user)
        {
            UserID = user.UserID;
            Username = user.Username;
            FullName = user.FullName;
            RoleCode = user.RoleCode;
            RoleDisplayName = user.RoleDisplayName;
            Email = user.Email;
            IsActive = user.IsActive;
        }
    }
}

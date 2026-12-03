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
    public sealed partial class MainShellPage : Page
    {
        private readonly DatabaseService _db = new();
        private List<AlertItem> _alerts = new();

        /// <summary>Идентификаторы оценок, уведомления по которым скрыты пользователем.</summary>
        private readonly HashSet<int> _dismissedAlerts = new();

        public MainShellPage()
        {
            this.InitializeComponent();
            SetupUser();
            SetupNavigation();
            ContentFrame.Navigate(typeof(DashboardPage));
            NavView.SelectedItem = NavView.MenuItems[0];
            LoadAlerts();
            LoadModelVersion();
            InitializeMachineLearning();

            // Мгновенное обновление индикатора модели при её смене в реестре
            MlRiskService.Instance.ActiveVersionChanged += OnActiveVersionChanged;
            this.Unloaded += (_, _) =>
                MlRiskService.Instance.ActiveVersionChanged -= OnActiveVersionChanged;
        }

        private void OnActiveVersionChanged(object? sender, string version)
        {
            DispatcherQueue.TryEnqueue(() => ModelVersionText.Text = $"ML: {version}");
        }

        /// <summary>Фрейм контента (используется автосъёмкой экранов).</summary>
        public Frame ContentFramePublic => ContentFrame;

        /// <summary>Программный переход к разделу по тегу меню.</summary>
        public bool NavigateToTag(string tag)
        {
            foreach (var item in NavView.MenuItems.OfType<NavigationViewItem>())
            {
                if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    NavView.SelectedItem = item;
                    NavigateByTag(tag);
                    return true;
                }
            }

            if (string.Equals(tag, "admin", StringComparison.OrdinalIgnoreCase) &&
                SessionService.CanAdminister)
            {
                NavigateByTag(tag);
                return true;
            }

            return false;
        }

        /// <summary>
        /// При старте приложения гарантируем готовность ML-модуля:
        /// если файлов моделей нет, они обучаются и сохраняются автоматически.
        /// </summary>
        private async void InitializeMachineLearning()
        {
            try
            {
                ModelVersionText.Text = "ML: загрузка...";
                await MlRiskService.Instance.EnsureInitializedAsync();
                LoadModelVersion();
            }
            catch (Exception ex)
            {
                ModelVersionText.Text = "ML: недоступен";
                TryLogStartupError(ex);
            }
        }

        private static void TryLogStartupError(Exception exception)
        {
            try
            {
                var path = System.IO.Path.Combine(AppContext.BaseDirectory, "ml-init.log");
                System.IO.File.AppendAllText(path,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exception}{Environment.NewLine}");
            }
            catch
            {
                // диагностический файл не критичен
            }
        }

        private void SetupUser()
        {
            var user = SessionService.CurrentUser;
            if (user == null)
                return;

            UserNameText.Text = user.FullName;
            RoleText.Text = user.RoleDisplayName;

            RoleBadge.Background = user.Role switch
            {
                UserRole.Admin => new SolidColorBrush(ColorHelper.FromArgb(40, 220, 53, 69)),
                UserRole.Analyst => new SolidColorBrush(ColorHelper.FromArgb(40, 255, 193, 7)),
                UserRole.Operator => new SolidColorBrush(ColorHelper.FromArgb(40, 40, 167, 69)),
                _ => new SolidColorBrush(ColorHelper.FromArgb(40, 128, 128, 128))
            };

            RoleText.Foreground = user.Role switch
            {
                UserRole.Admin => new SolidColorBrush(ColorHelper.FromArgb(255, 255, 100, 100)),
                UserRole.Analyst => new SolidColorBrush(ColorHelper.FromArgb(255, 255, 200, 0)),
                UserRole.Operator => new SolidColorBrush(ColorHelper.FromArgb(255, 100, 220, 100)),
                _ => new SolidColorBrush(ColorHelper.FromArgb(255, 180, 180, 180))
            };
        }

        private void SetupNavigation()
        {
            AdminNavItem.Visibility = SessionService.CanAdminister
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void LoadModelVersion()
        {
            try
            {
                var version = MlRiskService.Instance.ActiveVersion;
                ModelVersionText.Text = $"ML: {version}";
            }
            catch
            {
                ModelVersionText.Text = "ML: —";
            }
        }

        // =====================================================================
        // ПАНЕЛЬ УВЕДОМЛЕНИЙ
        // =====================================================================

        private void LoadAlerts()
        {
            try
            {
                _alerts = _db.GetAlerts();
            }
            catch (SqlException ex)
            {
                ShowError("Не удалось загрузить уведомления", ex.Message);
                return;
            }

            // После перезагрузки показываем всё заново, кроме явно скрытых
            RenderAlerts();
        }

        /// <summary>
        /// Перестраивает панель уведомлений. Каждую плашку можно закрыть,
        /// есть кнопки «Скрыть всё» и «Показать все», поэтому панель
        /// полностью убирается с экрана.
        /// </summary>
        private void RenderAlerts()
        {
            var visible = _alerts.Where(a => !_dismissedAlerts.Contains(a.ScoreID)).ToList();

            AlertsPanel.Children.Clear();

            AlertBadge.Value = visible.Count;
            AlertBadge.Visibility = visible.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AlertIcon.Foreground = new SolidColorBrush(visible.Count > 0
                ? ColorHelper.FromArgb(255, 244, 67, 54)
                : ColorHelper.FromArgb(255, 180, 180, 180));

            if (visible.Count == 0)
            {
                AlertsPanel.Visibility = Visibility.Collapsed;
                return;
            }

            AlertsPanel.Visibility = Visibility.Visible;

            // Заголовок панели с кнопкой «Скрыть всё»
            var header = new Grid { Margin = new Thickness(4, 0, 4, 2) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var headerText = new TextBlock
            {
                Text = $"Непроверенные операции: {visible.Count}",
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(headerText, 0);

            var hideAllButton = new Button
            {
                Content = "Скрыть всё",
                FontSize = 12,
                Padding = new Thickness(10, 2, 10, 2)
            };
            hideAllButton.Click += (_, _) =>
            {
                foreach (var alert in visible)
                    _dismissedAlerts.Add(alert.ScoreID);
                RenderAlerts();
            };
            Grid.SetColumn(hideAllButton, 1);

            header.Children.Add(headerText);
            header.Children.Add(hideAllButton);
            AlertsPanel.Children.Add(header);

            foreach (var alert in visible.Take(3))
            {
                var bar = new InfoBar
                {
                    IsOpen = true,
                    IsClosable = true,
                    Severity = alert.RiskLevel == "Critical"
                        ? InfoBarSeverity.Error
                        : InfoBarSeverity.Warning,
                    Title = $"Транзакция #{alert.TransactionID} — {alert.RiskLevel}",
                    Message = $"{alert.SenderClientName} | {alert.Amount:N0} ₽ | " +
                              $"риск {(alert.RiskScore * 100):F0}% | {alert.ScoredAt:dd.MM.yyyy HH:mm}"
                };

                if (SessionService.CanReviewRisks)
                {
                    var reviewButton = new Button
                    {
                        Content = "Проверить",
                        Tag = alert,
                        Margin = new Thickness(0, 4, 0, 0)
                    };
                    reviewButton.Click += ReviewAlert_Click;
                    bar.ActionButton = reviewButton;
                }

                // Закрытие плашки убирает её из панели окончательно
                var capturedAlert = alert;
                bar.Closed += (_, _) =>
                {
                    _dismissedAlerts.Add(capturedAlert.ScoreID);
                    DispatcherQueue.TryEnqueue(RenderAlerts);
                };

                AlertsPanel.Children.Add(bar);
            }

            if (visible.Count > 3)
            {
                var showAllLink = new HyperlinkButton
                {
                    Content = $"Показать все ({visible.Count})",
                    FontSize = 12,
                    Padding = new Thickness(8, 2, 8, 2),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                showAllLink.Click += (_, _) =>
                {
                    if (ContentFrame.CurrentSourcePageType != typeof(RiskScoresPage))
                        Navigate(typeof(RiskScoresPage), "Оценки риска");
                };
                AlertsPanel.Children.Add(showAllLink);
            }
        }

        private async void ReviewAlert_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: AlertItem alert })
                return;

            await ShowReviewDialogAsync(alert.ScoreID, alert.TransactionID);
            LoadAlerts();
        }

        private async Task ShowReviewDialogAsync(int scoreId, int transactionId)
        {
            var fraudRadio = new RadioButton { Content = "Мошенничество подтверждено", GroupName = "verdict" };
            var legitRadio = new RadioButton { Content = "Ложное срабатывание", GroupName = "verdict", IsChecked = true };
            var commentBox = new TextBox
            {
                PlaceholderText = "Комментарий аналитика",
                AcceptsReturn = true,
                Height = 90,
                TextWrapping = TextWrapping.Wrap
            };

            var panel = new StackPanel { Spacing = 12, MinWidth = 380 };
            panel.Children.Add(new TextBlock
            {
                Text = $"Транзакция #{transactionId}",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            panel.Children.Add(fraudRadio);
            panel.Children.Add(legitRadio);
            panel.Children.Add(commentBox);

            var dialog = new ContentDialog
            {
                Title = "Проверка оценки риска",
                Content = panel,
                PrimaryButtonText = "Сохранить вердикт",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
                return;

            var userId = SessionService.CurrentUser?.UserID;
            if (userId is null)
            {
                await ShowErrorAsync("Сессия завершена",
                    "Не удалось определить пользователя. Войдите в систему заново.");
                return;
            }

            try
            {
                var isFraud = fraudRadio.IsChecked == true;
                _db.ReviewRiskScore(scoreId, userId.Value, isFraud,
                    string.IsNullOrWhiteSpace(commentBox.Text) ? null : commentBox.Text.Trim());

                await ShowInfoAsync("Вердикт сохранён",
                    isFraud ? "Операция отмечена как мошенническая." : "Операция отмечена как ложное срабатывание.");
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Не удалось сохранить вердикт", ex.Message);
            }
        }

        // =====================================================================
        // НАВИГАЦИЯ
        // =====================================================================

        private void NavView_SelectionChanged(NavigationView sender,
            NavigationViewSelectionChangedEventArgs args)
        {
            if (args.SelectedItem is not NavigationViewItem item)
                return;

            NavigateByTag(item.Tag?.ToString());
        }

        private void NavigateByTag(string? tag)
        {
            switch (tag)
            {
                case "dashboard":
                    Navigate(typeof(DashboardPage), "Дашборд");
                    break;
                case "clients":
                    Navigate(typeof(ClientsPage), "Клиенты");
                    break;
                case "accounts":
                    Navigate(typeof(AccountsPage), "Счета");
                    break;
                case "transactions":
                    Navigate(typeof(TransactionsPage), "Транзакции");
                    break;
                case "counterparties":
                    Navigate(typeof(CounterpartiesPage), "Контрагенты");
                    break;
                case "risks":
                    Navigate(typeof(RiskScoresPage), "Оценки риска");
                    break;
                case "labels":
                    Navigate(typeof(RiskLabelsPage), "Метки риска");
                    break;
                case "calculator":
                    Navigate(typeof(RiskCalculatorPage), "ML-калькулятор и модели");
                    break;
                case "charts":
                    Navigate(typeof(ChartsPage), "Графики");
                    break;
                case "reports":
                    Navigate(typeof(ReportsPage), "Отчёты");
                    break;
                case "admin":
                    if (SessionService.CanAdminister)
                        Navigate(typeof(AdminPage), "Администрирование");
                    break;
                case "alerts":
                    Navigate(typeof(RiskScoresPage), "Оценки риска");
                    LoadAlerts();
                    break;
                case "logout":
                    SessionService.Logout();
                    Frame.Navigate(typeof(LoginPage));
                    break;
            }
        }

        private void Navigate(Type pageType, string title)
        {
            ContentFrame.Navigate(pageType);
            PageTitle.Text = title;
        }

        // =====================================================================
        // ДИАЛОГИ
        // =====================================================================

        private async Task ShowInfoAsync(string title, string message)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = "OK",
                XamlRoot = this.XamlRoot
            };
            await dialog.ShowAsync();
        }

        private async Task ShowErrorAsync(string title, string message)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = "Закрыть",
                XamlRoot = this.XamlRoot
            };
            await dialog.ShowAsync();
        }

        private void ShowError(string title, string message)
        {
            AlertsPanel.Children.Clear();
            AlertsPanel.Visibility = Visibility.Visible;
            AlertsPanel.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = true,
                Severity = InfoBarSeverity.Error,
                Title = title,
                Message = message
            });
        }
    }
}

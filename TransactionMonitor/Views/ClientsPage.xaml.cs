using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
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
    public sealed partial class ClientsPage : Page
    {
        private readonly DatabaseService _db = new();
        private List<Client> _all = new();
        private bool _dialogOpen;

        /// <summary>Разметка полностью разобрана (защита от событий внутри InitializeComponent).</summary>
        private bool _uiReady;

        private static readonly Regex PhoneRegex = new(@"^\+7\d{10}$", RegexOptions.Compiled);
        private static readonly Regex SeriesRegex = new(@"^\d{4}$", RegexOptions.Compiled);
        private static readonly Regex NumberRegex = new(@"^\d{6}$", RegexOptions.Compiled);

        public ClientsPage()
        {
            this.InitializeComponent();
            _uiReady = true;
            this.Loaded += (_, _) => LoadData();
        }

        private void LoadData()
        {
            try
            {
                _all = _db.GetClients();
                ApplyFilter();
                AddClientButton.Visibility = SessionService.CanManageDictionaries
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            catch (SqlException ex)
            {
                _ = ShowErrorAsync("Не удалось загрузить клиентов", ex.Message);
            }
        }

        private void ApplyFilter()
        {
            if (!_uiReady)
                return;

            var query = SearchBox.Text?.Trim().ToLowerInvariant() ?? "";
            var filtered = string.IsNullOrEmpty(query)
                ? _all
                : _all.Where(c =>
                    (c.FullName?.ToLowerInvariant().Contains(query) ?? false) ||
                    (c.Phone?.Contains(query) ?? false) ||
                    (c.Email?.ToLowerInvariant().Contains(query) ?? false)).ToList();

            ClientsList.ItemsSource = filtered;
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        // =====================================================================
        // ДОБАВЛЕНИЕ КЛИЕНТА
        // =====================================================================

        private async void AddClient_Click(object sender, RoutedEventArgs e)
        {
            if (_dialogOpen || !SessionService.CanManageDictionaries)
                return;

            _dialogOpen = true;
            try
            {
                await ShowAddDialogAsync();
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Ошибка базы данных", ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private async Task ShowAddDialogAsync()
        {
            var nameBox = new TextBox { PlaceholderText = "Иванов Иван Иванович" };
            var phoneBox = new TextBox { PlaceholderText = "+79001234567", Text = "+7" };
            var emailBox = new TextBox { PlaceholderText = "client@example.ru" };
            var seriesBox = new TextBox { PlaceholderText = "4510", MaxLength = 4 };
            var numberBox = new TextBox { PlaceholderText = "123456", MaxLength = 6 };

            var birthPicker = new DatePicker
            {
                Date = new DateTimeOffset(new DateTime(1995, 1, 1)),
                MinYear = new DateTimeOffset(new DateTime(1930, 1, 1)),
                MaxYear = new DateTimeOffset(DateTime.Today.AddYears(-14))
            };

            var form = new StackPanel { Spacing = 10, MinWidth = 400 };
            form.Children.Add(new TextBlock { Text = "ФИО" });
            form.Children.Add(nameBox);
            form.Children.Add(new TextBlock { Text = "Телефон (+7XXXXXXXXXX)" });
            form.Children.Add(phoneBox);
            form.Children.Add(new TextBlock { Text = "Email (необязательно)" });
            form.Children.Add(emailBox);
            form.Children.Add(new TextBlock { Text = "Серия паспорта (4 цифры)" });
            form.Children.Add(seriesBox);
            form.Children.Add(new TextBlock { Text = "Номер паспорта (6 цифр)" });
            form.Children.Add(numberBox);
            form.Children.Add(new TextBlock { Text = "Дата рождения" });
            form.Children.Add(birthPicker);

            var dialog = new ContentDialog
            {
                Title = "Новый клиент",
                Content = new ScrollViewer { Content = form, MaxHeight = 560 },
                PrimaryButtonText = "Создать",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            var fullName = nameBox.Text.Trim();
            var phone = phoneBox.Text.Trim();
            var email = emailBox.Text.Trim();
            var series = seriesBox.Text.Trim();
            var number = numberBox.Text.Trim();
            var birthDate = birthPicker.Date.DateTime;

            if (string.IsNullOrWhiteSpace(fullName) || fullName.Length < 5)
            {
                await ShowErrorAsync("Проверьте данные", "Укажите корректное ФИО клиента.");
                return;
            }

            if (!PhoneRegex.IsMatch(phone))
            {
                await ShowErrorAsync("Проверьте данные",
                    "Телефон должен быть в формате +7XXXXXXXXXX (11 цифр, начиная с +7).");
                return;
            }

            if (!SeriesRegex.IsMatch(series))
            {
                await ShowErrorAsync("Проверьте данные", "Серия паспорта должна состоять из 4 цифр.");
                return;
            }

            if (!NumberRegex.IsMatch(number))
            {
                await ShowErrorAsync("Проверьте данные", "Номер паспорта должен состоять из 6 цифр.");
                return;
            }

            if (birthDate >= DateTime.Today.AddYears(-14))
            {
                await ShowErrorAsync("Проверьте данные",
                    "Клиент должен быть старше 14 лет.");
                return;
            }

            var clientId = _db.CreateClient(
                fullName, phone,
                string.IsNullOrWhiteSpace(email) ? null : email,
                series, number, birthDate);

            try
            {
                _db.LogAudit(SessionService.UserId, SessionService.Username,
                    "CLIENT_CREATED", "Clients", clientId,
                    $"Создан клиент «{fullName}»");
            }
            catch
            {
                // журналирование не критично
            }

            LoadData();
        }

        // =====================================================================
        // КАРТОЧКА КЛИЕНТА
        // =====================================================================

        private async void ClientsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (_dialogOpen || e.ClickedItem is not Client client)
                return;

            _dialogOpen = true;
            try
            {
                var summary = _db.GetClient(client.ClientID);
                if (summary == null)
                    return;

                var (accounts, transactions) = _db.GetClientDetails(client.ClientID);

                var panel = new StackPanel { Spacing = 10, MinWidth = 460 };
                panel.Children.Add(MakeRow("Клиент", $"#{summary.ClientID} — {summary.FullName}"));
                panel.Children.Add(MakeRow("Телефон", summary.Phone ?? "—"));
                panel.Children.Add(MakeRow("Email", summary.Email ?? "—"));
                panel.Children.Add(MakeRow("Дата регистрации", summary.RegistrationFormatted));
                panel.Children.Add(MakeRow("Статус", summary.StatusDisplay));
                panel.Children.Add(MakeRow("Скоринг клиента", summary.ScoringFormatted));
                panel.Children.Add(MakeRow("Счетов", summary.AccountsCount.ToString()));
                panel.Children.Add(MakeRow("Суммарный баланс", $"{summary.TotalBalance:N2} ₽"));
                panel.Children.Add(MakeRow("Операций", $"{summary.TransactionsCount} на сумму {summary.TotalTransactionsAmount:N2} ₽"));
                panel.Children.Add(MakeRow("Средний риск", $"{summary.AvgRiskScore * 100:F1}%"));
                panel.Children.Add(MakeRow("Мошеннических операций", summary.FraudCount.ToString()));
                panel.Children.Add(MakeRow("Непроверенных High/Critical", summary.UnreviewedHighRiskCount.ToString()));

                if (accounts.Count > 0)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "Счета",
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Margin = new Thickness(0, 8, 0, 0)
                    });

                    foreach (var account in accounts)
                    {
                        panel.Children.Add(new TextBlock
                        {
                            Text = $"• {account.AccountNumber} — {account.AccountType}, " +
                                   $"{account.Balance:N2} {account.Currency}, {account.Status}",
                            FontSize = 13
                        });
                    }
                }

                if (transactions.Count > 0)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "Последние операции",
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Margin = new Thickness(0, 8, 0, 0)
                    });

                    foreach (var transaction in transactions)
                    {
                        panel.Children.Add(new TextBlock
                        {
                            Text = $"• #{transaction.TransactionID} от {transaction.DateFormatted}: " +
                                   $"{transaction.TransactionType} {transaction.Amount:N2} ₽ " +
                                   $"({transaction.Status}, риск {transaction.RiskLevel})",
                            FontSize = 13,
                            TextWrapping = TextWrapping.Wrap
                        });
                    }
                }

                var dialog = new ContentDialog
                {
                    Title = "Карточка клиента",
                    Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
                    CloseButtonText = "Закрыть",
                    XamlRoot = this.XamlRoot
                };

                if (SessionService.CanManageDictionaries)
                {
                    dialog.PrimaryButtonText = summary.IsBlocked ? "Разблокировать" : "Заблокировать";
                }

                var result = await dialog.ShowAsync();

                if (result == ContentDialogResult.Primary && SessionService.CanManageDictionaries)
                {
                    var newState = !summary.IsBlocked;
                    _db.SetClientBlocked(summary.ClientID, newState);

                    try
                    {
                        _db.LogAudit(SessionService.UserId, SessionService.Username,
                            newState ? "CLIENT_BLOCKED" : "CLIENT_UNBLOCKED",
                            "Clients", summary.ClientID,
                            $"Клиент «{summary.FullName}» " +
                            (newState ? "заблокирован" : "разблокирован") + " вручную");
                    }
                    catch
                    {
                        // журналирование не критично
                    }

                    LoadData();
                }
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Ошибка базы данных", ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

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
}

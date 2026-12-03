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
    public sealed partial class TransactionsPage : Page
    {
        private readonly DatabaseService _db = new();
        private List<TransactionViewModel> _allTransactions = new();
        private bool _dialogOpen;

        /// <summary>Разметка полностью разобрана (защита от событий внутри InitializeComponent).</summary>
        private bool _uiReady;

        private static readonly string[] TransactionTypes =
            { "Payment", "Transfer", "Withdrawal", "Deposit" };

        public TransactionsPage()
        {
            this.InitializeComponent();
            _uiReady = true;
            this.Loaded += (_, _) => LoadData();
        }

        private void LoadData()
        {
            try
            {
                var transactions = _db.GetTransactions();
                _allTransactions = transactions.Select(t => new TransactionViewModel(t)).ToList();
                TransactionsList.ItemsSource = _allTransactions;
                CountText.Text = $"Всего: {_allTransactions.Count}";
                AddTransactionButton.Visibility = SessionService.CanCreateTransaction
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            catch (SqlException ex)
            {
                _ = ShowErrorAsync("Не удалось загрузить транзакции", ex.Message);
            }
        }

        private void ApplyFilters()
        {
            if (!_uiReady || _allTransactions.Count == 0)
                return;

            var query = SearchBox.Text?.Trim().ToLowerInvariant() ?? "";
            var status = (StatusFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Все статусы";
            var risk = (RiskFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Все уровни";

            var filtered = _allTransactions.Where(t =>
            {
                var matchSearch = string.IsNullOrEmpty(query) ||
                                  (t.SenderName?.ToLowerInvariant().Contains(query) ?? false) ||
                                  (t.Description?.ToLowerInvariant().Contains(query) ?? false) ||
                                  (t.CounterpartyName?.ToLowerInvariant().Contains(query) ?? false) ||
                                  (t.CounterpartyDisplay?.ToLowerInvariant().Contains(query) ?? false) ||
                                  (t.IdText?.Contains(query) ?? false);
                var matchStatus = status == "Все статусы" || t.Status == status;
                var matchRisk = risk == "Все уровни" || t.RiskLevel == risk;
                return matchSearch && matchStatus && matchRisk;
            }).ToList();

            TransactionsList.ItemsSource = filtered;
            CountText.Text = $"Показано: {filtered.Count} из {_allTransactions.Count}";
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilters();

        private void Filter_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilters();

        // =====================================================================
        // НОВАЯ ТРАНЗАКЦИЯ
        // =====================================================================

        private async void AddTransaction_Click(object sender, RoutedEventArgs e)
        {
            if (_dialogOpen)
                return;

            _dialogOpen = true;
            try
            {
                await ShowCreateTransactionDialogAsync();
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Ошибка базы данных", ex.Message);
            }
            catch (Exception ex)
            {
                await ShowErrorAsync("Не удалось создать транзакцию", ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private async Task ShowCreateTransactionDialogAsync()
        {
            var accounts = _db.GetAllActiveAccounts();
            if (accounts.Count == 0)
            {
                await ShowErrorAsync("Нет активных счетов",
                    "Для регистрации операции необходим хотя бы один активный счёт клиента.");
                return;
            }

            var counterparties = _db.GetCounterparties();

            var senderCombo = new ComboBox
            {
                PlaceholderText = "Счёт отправителя",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = accounts,
                DisplayMemberPath = "DisplayName",
                SelectedIndex = 0
            };

            var typeCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 0
            };
            foreach (var type in TransactionTypes)
                typeCombo.Items.Add(type);

            var receiverCombo = new ComboBox
            {
                PlaceholderText = "Счёт получателя",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                DisplayMemberPath = "DisplayName"
            };

            var counterpartyCombo = new ComboBox
            {
                PlaceholderText = "Контрагент",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = counterparties,
                DisplayMemberPath = "Name"
            };

            var amountBox = new NumberBox
            {
                PlaceholderText = "Сумма",
                Minimum = 1,
                Maximum = 99_999_999,
                Value = 10_000,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var descriptionBox = new TextBox
            {
                PlaceholderText = "Назначение платежа",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var ipBox = new TextBox
            {
                Text = "127.0.0.1",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var deviceBox = new TextBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = "DEV-00001"
            };

            var receiverPanel = MakeField("Счёт получателя", receiverCombo);
            var counterpartyPanel = MakeField("Контрагент", counterpartyCombo);
            var devicePanel = MakeField("Устройство (DeviceID)", deviceBox);

            var form = new StackPanel { Spacing = 10, MinWidth = 420 };
            form.Children.Add(MakeField("Счёт отправителя", senderCombo));
            form.Children.Add(MakeField("Тип операции", typeCombo));
            form.Children.Add(receiverPanel);
            form.Children.Add(counterpartyPanel);
            form.Children.Add(MakeField("Сумма, ₽", amountBox));
            form.Children.Add(MakeField("Назначение платежа", descriptionBox));
            form.Children.Add(MakeField("IP-адрес", ipBox));
            form.Children.Add(devicePanel);

            var hintText = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (SolidColorBrush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            };
            form.Children.Add(hintText);

            void UpdateParticipants()
            {
                var type = typeCombo.SelectedItem?.ToString() ?? "Payment";

                receiverPanel.Visibility = type == "Transfer" ? Visibility.Visible : Visibility.Collapsed;
                counterpartyPanel.Visibility = type == "Payment" ? Visibility.Visible : Visibility.Collapsed;
                devicePanel.Visibility = type == "Withdrawal" || type == "Payment" || type == "Transfer"
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                if (type == "Transfer" && senderCombo.SelectedItem is Account sender)
                {
                    var targets = _db.GetTransferTargets(sender.AccountID);
                    receiverCombo.ItemsSource = targets;
                    if (receiverCombo.SelectedIndex < 0 && targets.Count > 0)
                        receiverCombo.SelectedIndex = 0;
                }

                hintText.Text = type switch
                {
                    "Transfer" => "Перевод между счетами клиентов: указывается счёт получателя, контрагент не используется.",
                    "Payment" => "Платёж контрагенту: указывается контрагент, счёт получателя не используется.",
                    "Withdrawal" => "Снятие наличных: участники, кроме счёта клиента, не указываются.",
                    _ => "Пополнение счёта клиента: участники, кроме счёта клиента, не указываются."
                };
            }

            void UpdateDevice()
            {
                if (senderCombo.SelectedItem is not Account sender)
                    return;

                var lastDevice = _db.GetClientLastDevice(sender.ClientID);
                deviceBox.Text = string.IsNullOrWhiteSpace(lastDevice)
                    ? "DEV-" + Random.Shared.Next(10000, 99999)
                    : lastDevice;
            }

            senderCombo.SelectionChanged += (_, _) =>
            {
                try
                {
                    UpdateParticipants();
                    UpdateDevice();
                }
                catch (Exception ex)
                {
                    _ = ShowErrorAsync("Не удалось обновить форму", ex.Message);
                }
            };

            typeCombo.SelectionChanged += (_, _) =>
            {
                try
                {
                    UpdateParticipants();
                }
                catch (Exception ex)
                {
                    _ = ShowErrorAsync("Не удалось обновить форму", ex.Message);
                }
            };

            UpdateParticipants();
            UpdateDevice();

            var dialog = new ContentDialog
            {
                Title = "Новая транзакция",
                Content = new ScrollViewer { Content = form, MaxHeight = 560 },
                PrimaryButtonText = "Зарегистрировать",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            // --- Валидация ввода ---
            if (senderCombo.SelectedItem is not Account selectedSender)
            {
                await ShowErrorAsync("Проверьте данные", "Не выбран счёт отправителя.");
                return;
            }

            if (double.IsNaN(amountBox.Value) || amountBox.Value <= 0)
            {
                await ShowErrorAsync("Проверьте данные", "Сумма операции должна быть больше нуля.");
                return;
            }

            var transactionType = typeCombo.SelectedItem?.ToString() ?? "Payment";
            Account? selectedReceiver = null;
            Counterparty? selectedCounterparty = null;

            if (transactionType == "Transfer")
            {
                selectedReceiver = receiverCombo.SelectedItem as Account;
                if (selectedReceiver == null)
                {
                    await ShowErrorAsync("Проверьте данные", "Для перевода выберите счёт получателя.");
                    return;
                }
            }
            else if (transactionType == "Payment")
            {
                selectedCounterparty = counterpartyCombo.SelectedItem as Counterparty;
                if (selectedCounterparty == null)
                {
                    await ShowErrorAsync("Проверьте данные", "Для платежа выберите контрагента.");
                    return;
                }
            }

            var amount = (decimal)amountBox.Value;
            var deviceId = string.IsNullOrWhiteSpace(deviceBox.Text) ? null : deviceBox.Text.Trim();

            // --- 1. Расчёт признаков по фактическому состоянию БД ---
            var features = _db.ComputeFeatures(
                selectedSender.AccountID,
                selectedCounterparty?.CounterpartyID,
                amount,
                transactionType,
                deviceId);

            // --- 2. Оценка активной ML-моделью ---
            var assessment = MlRiskService.Instance.Score(features);

            // --- 3. Рекомендуемый статус по уровню риска ---
            var recommendedStatus = assessment.RiskLevel switch
            {
                "Critical" => "Rejected",
                "High" => "Pending",
                _ => "Completed"
            };

            // --- 4. Проведение через хранимую процедуру ---
            var (newId, actualStatus) = _db.ProcessTransaction(
                selectedSender.AccountID,
                selectedReceiver?.AccountID,
                selectedCounterparty?.CounterpartyID,
                amount,
                transactionType,
                recommendedStatus,
                string.IsNullOrWhiteSpace(descriptionBox.Text) ? null : descriptionBox.Text.Trim(),
                string.IsNullOrWhiteSpace(ipBox.Text) ? null : ipBox.Text.Trim(),
                deviceId,
                SessionService.UserId,
                SessionService.Username);

            if (newId <= 0)
            {
                await ShowErrorAsync("Операция не создана",
                    "Хранимая процедура не вернула идентификатор операции.");
                return;
            }

            // --- 5. Сохранение оценки риска и меток ---
            try
            {
                _db.InsertRiskScore(newId, assessment);
                _db.AssignLabels(newId, assessment.LabelCodes, SessionService.Username);
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Операция проведена, но оценка риска не сохранена", ex.Message);
            }

            // --- 6. Обновление списка ---
            LoadData();

            await ShowResultDialogAsync(newId, actualStatus, assessment);
        }

        private async Task ShowResultDialogAsync(int transactionId, string status, RiskAssessment assessment)
        {
            var panel = new StackPanel { Spacing = 12, MinWidth = 420 };

            panel.Children.Add(new TextBlock
            {
                Text = $"Операция #{transactionId} зарегистрирована",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });

            panel.Children.Add(MakeRow("Фактический статус", status));
            panel.Children.Add(MakeRow("Модель", $"{assessment.ModelVersion} — {assessment.AlgorithmName}"));
            panel.Children.Add(MakeRow("Риск-скор", $"{assessment.Score * 100:F1}%"));
            panel.Children.Add(MakeRow("Уровень риска", assessment.LevelDisplay));

            if (assessment.LabelCodes.Count > 0)
                panel.Children.Add(MakeRow("Назначенные метки", string.Join(", ", assessment.LabelCodes)));

            panel.Children.Add(new TextBlock
            {
                Text = "Факторы риска",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 0)
            });

            foreach (var factor in assessment.Factors.Take(8))
                panel.Children.Add(new TextBlock { Text = "• " + factor.Display, TextWrapping = TextWrapping.Wrap, FontSize = 13 });

            panel.Children.Add(new TextBlock
            {
                Text = assessment.Recommendation,
                FontStyle = Windows.UI.Text.FontStyle.Italic,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = (SolidColorBrush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });

            var dialog = new ContentDialog
            {
                Title = "Результат ML-оценки",
                Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
                CloseButtonText = "Закрыть",
                XamlRoot = this.XamlRoot
            };
            await dialog.ShowAsync();
        }

        // =====================================================================
        // КАРТОЧКА ТРАНЗАКЦИИ
        // =====================================================================

        private async void TransactionsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (_dialogOpen || e.ClickedItem is not TransactionViewModel vm)
                return;

            _dialogOpen = true;
            try
            {
                var transaction = _db.GetTransaction(vm.TransactionID);
                if (transaction == null)
                    return;

                var panel = new StackPanel { Spacing = 10, MinWidth = 440 };

                panel.Children.Add(MakeRow("Транзакция", $"#{transaction.TransactionID}"));
                panel.Children.Add(MakeRow("Дата и время", transaction.DateFormatted));
                panel.Children.Add(MakeRow("Тип операции", transaction.TransactionType ?? "—"));
                panel.Children.Add(MakeRow("Статус", transaction.Status ?? "—"));
                panel.Children.Add(MakeRow("Сумма", transaction.AmountFormatted));
                panel.Children.Add(MakeRow("Описание", transaction.Description ?? "—"));
                panel.Children.Add(MakeRow("Отправитель",
                    $"{transaction.SenderName} — {transaction.SenderAccountNumber}"));

                if (transaction.ReceiverAccountID.HasValue)
                {
                    panel.Children.Add(MakeRow("Получатель",
                        $"{transaction.ReceiverClientName} — {transaction.ReceiverAccountNumber}"));
                }

                if (transaction.CounterpartyID.HasValue)
                {
                    panel.Children.Add(MakeRow("Контрагент",
                        $"{transaction.CounterpartyName} ({transaction.CounterpartyCountry})"));
                    panel.Children.Add(MakeRow("Риск контрагента",
                        $"{transaction.CounterpartyRiskLevel}" +
                        (transaction.CounterpartyIsBlacklisted == true ? " (чёрный список)" : "")));
                }

                panel.Children.Add(MakeRow("IP-адрес", transaction.IPAddress ?? "—"));
                panel.Children.Add(MakeRow("Устройство", transaction.DeviceID ?? "—"));
                panel.Children.Add(MakeRow("ML-модель", transaction.ModelVersion ?? "—"));
                panel.Children.Add(MakeRow("Риск-скор",
                    transaction.RiskScore.HasValue ? $"{transaction.RiskScore.Value * 100:F1}%" : "—"));
                panel.Children.Add(MakeRow("Уровень риска", transaction.RiskLevel ?? "—"));
                panel.Children.Add(MakeRow("Метки риска", transaction.RiskLabelsList ?? "—"));
                panel.Children.Add(MakeRow("Мошенничество",
                    transaction.IsFraud == true ? "Да" : "Нет"));
                panel.Children.Add(MakeRow("Проверено аналитиком",
                    transaction.ReviewedByAnalyst == true
                        ? $"Да, {transaction.ReviewedByAnalystName} ({transaction.ReviewedAt:dd.MM.yyyy HH:mm})"
                        : "Нет"));

                if (!string.IsNullOrWhiteSpace(transaction.AnalystComment))
                    panel.Children.Add(MakeRow("Комментарий аналитика", transaction.AnalystComment));

                var dialog = new ContentDialog
                {
                    Title = $"Карточка транзакции #{transaction.TransactionID}",
                    Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
                    CloseButtonText = "Закрыть",
                    XamlRoot = this.XamlRoot
                };
                await dialog.ShowAsync();
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Не удалось загрузить карточку", ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        // =====================================================================
        // ВСПОМОГАТЕЛЬНЫЕ
        // =====================================================================

        private static StackPanel MakeField(string label, FrameworkElement control)
        {
            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            panel.Children.Add(control);
            return panel;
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

    public class TransactionViewModel
    {
        public int TransactionID { get; set; }
        public string? SenderName { get; set; }
        public string? CounterpartyName { get; set; }
        public string? CounterpartyDisplay { get; set; }
        public string? Description { get; set; }
        public decimal Amount { get; set; }
        public DateTime TransactionDate { get; set; }
        public string? TransactionType { get; set; }
        public string? Status { get; set; }
        public string? RiskLevel { get; set; }
        public double? RiskScore { get; set; }

        public string IdText => $"#{TransactionID}";
        public string AmountFormatted => Amount.ToString("N2") + " ₽";

        public SolidColorBrush StatusBg => Status switch
        {
            "Completed" => new SolidColorBrush(ColorHelper.FromArgb(30, 76, 175, 80)),
            "Pending" => new SolidColorBrush(ColorHelper.FromArgb(30, 255, 193, 7)),
            "Rejected" => new SolidColorBrush(ColorHelper.FromArgb(30, 244, 67, 54)),
            "Cancelled" => new SolidColorBrush(ColorHelper.FromArgb(30, 128, 128, 128)),
            _ => new SolidColorBrush(ColorHelper.FromArgb(30, 128, 128, 128))
        };

        public SolidColorBrush StatusFg => Status switch
        {
            "Completed" => new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80)),
            "Pending" => new SolidColorBrush(ColorHelper.FromArgb(255, 255, 193, 7)),
            "Rejected" => new SolidColorBrush(ColorHelper.FromArgb(255, 244, 67, 54)),
            _ => new SolidColorBrush(ColorHelper.FromArgb(255, 180, 180, 180))
        };

        public SolidColorBrush RiskBg => RiskLevel switch
        {
            "Low" => new SolidColorBrush(ColorHelper.FromArgb(30, 76, 175, 80)),
            "Medium" => new SolidColorBrush(ColorHelper.FromArgb(30, 255, 193, 7)),
            "High" => new SolidColorBrush(ColorHelper.FromArgb(30, 255, 152, 0)),
            "Critical" => new SolidColorBrush(ColorHelper.FromArgb(30, 244, 67, 54)),
            _ => new SolidColorBrush(ColorHelper.FromArgb(30, 128, 128, 128))
        };

        public SolidColorBrush RiskFg => RiskLevel switch
        {
            "Low" => new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80)),
            "Medium" => new SolidColorBrush(ColorHelper.FromArgb(255, 255, 193, 7)),
            "High" => new SolidColorBrush(ColorHelper.FromArgb(255, 255, 152, 0)),
            "Critical" => new SolidColorBrush(ColorHelper.FromArgb(255, 244, 67, 54)),
            _ => new SolidColorBrush(ColorHelper.FromArgb(255, 180, 180, 180))
        };

        public TransactionViewModel(Transaction t)
        {
            TransactionID = t.TransactionID;
            SenderName = t.SenderName;
            CounterpartyName = t.CounterpartyName;
            CounterpartyDisplay = t.CounterpartyDisplay;
            Description = t.Description;
            Amount = t.Amount;
            TransactionDate = t.TransactionDate;
            TransactionType = t.TransactionType;
            Status = t.Status;
            RiskLevel = t.RiskLevel;
            RiskScore = t.RiskScore;
        }
    }
}

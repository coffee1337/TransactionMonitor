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
    public sealed partial class RiskScoresPage : Page
    {
        private readonly DatabaseService _db = new();
        private List<RiskScoreViewModel> _allScores = new();
        private bool _dialogOpen;

        /// <summary>
        /// Признак того, что разметка полностью разобрана. События SelectionChanged
        /// у ComboBox срабатывают ещё ВНУТРИ InitializeComponent(), когда остальные
        /// элементы страницы (FraudFilter, RiskScoresList, CountText) не созданы.
        /// Без этого флага обращение к ним даёт NullReferenceException.
        /// </summary>
        private bool _uiReady;

        public RiskScoresPage()
        {
            this.InitializeComponent();
            _uiReady = true;
            this.Loaded += (_, _) =>
            {
                ApplyPermissions();
                LoadData();
            };
        }

        private void ApplyPermissions()
        {
            RescanButton.Visibility = SessionService.CanReviewRisks
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void LoadData()
        {
            try
            {
                var scores = _db.GetRiskScores();
                _allScores = scores.Select(s => new RiskScoreViewModel(s)).ToList();
                RiskScoresList.ItemsSource = _allScores;

                TotalText.Text = _allScores.Count.ToString();
                FraudText.Text = _allScores.Count(s => s.IsFraud).ToString();
                ReviewedText.Text = _allScores.Count(s => s.ReviewedByAnalyst).ToString();
                CriticalText.Text = _allScores.Count(s => s.RiskLevel == "Critical").ToString();

                ApplyFilters();
            }
            catch (SqlException ex)
            {
                _ = ShowErrorAsync("Не удалось загрузить оценки риска", ex.Message);
            }
        }

        private void ApplyFilters()
        {
            if (!_uiReady)
                return;

            var risk = (RiskFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Все уровни";
            var fraud = (FraudFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Все";

            var filtered = _allScores.Where(s =>
            {
                var matchRisk = risk == "Все уровни" || s.RiskLevel == risk;
                var matchFraud = fraud == "Все"
                                 || (fraud == "Мошенничество" && s.IsFraud)
                                 || (fraud == "Норма" && !s.IsFraud);
                return matchRisk && matchFraud;
            }).ToList();

            RiskScoresList.ItemsSource = filtered;
            CountText.Text = $"Показано: {filtered.Count} из {_allScores.Count}";
        }

        private void Filter_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilters();

        // =====================================================================
        // ПЕРЕСКАНИРОВАНИЕ
        // =====================================================================

        private async void Rescan_Click(object sender, RoutedEventArgs e)
        {
            if (!SessionService.CanReviewRisks)
                return;

            var confirm = new ContentDialog
            {
                Title = "Пересканировать все транзакции?",
                Content = "Все оценки риска будут пересчитаны активной ML-моделью. " +
                          "Вердикты и комментарии аналитиков сохранятся.",
                PrimaryButtonText = "Пересканировать",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            if (await confirm.ShowAsync() != ContentDialogResult.Primary)
                return;

            RescanButton.IsEnabled = false;
            ScanProgress.Visibility = Visibility.Visible;
            ScanProgress.IsActive = true;
            ScanStatusText.Text = "Сканирование...";

            try
            {
                await MlRiskService.Instance.EnsureInitializedAsync();

                var count = await Task.Run(() => _db.RescanAllTransactions(
                    MlRiskService.Instance.Score,
                    SessionService.UserId,
                    SessionService.Username));

                ScanStatusText.Text = $"Обработано: {count}";
                LoadData();
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Ошибка пересканирования", ex.Message);
                ScanStatusText.Text = "Ошибка";
            }
            catch (Exception ex)
            {
                await ShowErrorAsync("Ошибка пересканирования", ex.Message);
                ScanStatusText.Text = "Ошибка";
            }
            finally
            {
                RescanButton.IsEnabled = true;
                ScanProgress.IsActive = false;
                ScanProgress.Visibility = Visibility.Collapsed;
            }
        }

        // =====================================================================
        // КАРТОЧКА ОЦЕНКИ РИСКА
        // =====================================================================

        private async void RiskScoresList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (_dialogOpen || e.ClickedItem is not RiskScoreViewModel vm)
                return;

            _dialogOpen = true;
            try
            {
                var detail = _db.GetRiskScoreDetail(vm.ScoreID);
                if (detail == null)
                    return;

                await ShowDetailDialogAsync(detail);
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Не удалось открыть карточку", ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private async Task ShowDetailDialogAsync(RiskScoreDetail detail)
        {
            var panel = new StackPanel { Spacing = 10, MinWidth = 480 };

            panel.Children.Add(MakeRow("Транзакция", $"#{detail.TransactionID}"));
            panel.Children.Add(MakeRow("Дата операции", detail.Transaction.DateFormatted));
            panel.Children.Add(MakeRow("Тип операции", detail.Transaction.TransactionType ?? "—"));
            panel.Children.Add(MakeRow("Статус", detail.Transaction.Status ?? "—"));
            panel.Children.Add(MakeRow("Сумма", detail.Transaction.AmountFormatted));
            panel.Children.Add(MakeRow("Отправитель",
                $"{detail.Transaction.SenderName} — {detail.Transaction.SenderAccountNumber}"));

            if (detail.Transaction.ReceiverAccountID.HasValue)
            {
                panel.Children.Add(MakeRow("Получатель",
                    $"{detail.Transaction.ReceiverClientName} — {detail.Transaction.ReceiverAccountNumber}"));
            }

            if (detail.Transaction.CounterpartyID.HasValue)
            {
                panel.Children.Add(MakeRow("Контрагент",
                    $"{detail.Transaction.CounterpartyName} ({detail.Transaction.CounterpartyCountry})"));
            }

            panel.Children.Add(MakeRow("Риск-скор", $"{detail.Score * 100:F1}%"));
            panel.Children.Add(MakeRow("Уровень риска", detail.RiskLevel));
            panel.Children.Add(MakeRow("ML-модель", detail.ModelVersion));
            panel.Children.Add(MakeRow("Оценено", detail.ScoredAt.ToString("dd.MM.yyyy HH:mm:ss")));
            panel.Children.Add(MakeRow("Метки риска", detail.RiskLabelsList ?? "—"));
            panel.Children.Add(MakeRow("Мошенничество", detail.IsFraud ? "Да" : "Нет"));
            panel.Children.Add(MakeRow("Проверено аналитиком",
                detail.ReviewedByAnalyst
                    ? $"Да, {detail.ReviewedByName} ({detail.ReviewedAt:dd.MM.yyyy HH:mm})"
                    : "Нет"));

            if (!string.IsNullOrWhiteSpace(detail.AnalystComment))
                panel.Children.Add(MakeRow("Комментарий аналитика", detail.AnalystComment));

            // --- Расшифровка признаков ---
            panel.Children.Add(new TextBlock
            {
                Text = "Признаки, использованные моделью",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 0)
            });

            var features = TransactionFeatures.FromJson(detail.FeatureVectorJson);
            var featurePanel = new StackPanel { Spacing = 2 };
            foreach (var line in DescribeFeatures(features))
                featurePanel.Children.Add(new TextBlock { Text = line, FontSize = 12, TextWrapping = TextWrapping.Wrap });

            panel.Children.Add(new Border
            {
                Background = (SolidColorBrush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Child = featurePanel
            });

            var dialog = new ContentDialog
            {
                Title = $"Оценка риска #{detail.ScoreID}",
                Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
                CloseButtonText = "Закрыть",
                XamlRoot = this.XamlRoot
            };

            if (SessionService.CanReviewRisks)
            {
                dialog.PrimaryButtonText = "Мошенничество";
                dialog.SecondaryButtonText = "Ложное срабатывание";
            }

            var result = await dialog.ShowAsync();

            if (result is ContentDialogResult.Primary or ContentDialogResult.Secondary)
            {
                await SubmitVerdictAsync(detail.ScoreID, result == ContentDialogResult.Primary);
                LoadData();
            }
        }

        private async Task SubmitVerdictAsync(int scoreId, bool isFraud)
        {
            var commentBox = new TextBox
            {
                PlaceholderText = "Комментарий аналитика (необязательно)",
                AcceptsReturn = true,
                Height = 80,
                TextWrapping = TextWrapping.Wrap
            };

            var dialog = new ContentDialog
            {
                Title = isFraud ? "Подтвердить мошенничество" : "Отметить как ложное срабатывание",
                Content = commentBox,
                PrimaryButtonText = "Сохранить",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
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
                _db.ReviewRiskScore(scoreId, userId.Value, isFraud,
                    string.IsNullOrWhiteSpace(commentBox.Text) ? null : commentBox.Text.Trim());
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Не удалось сохранить вердикт", ex.Message);
            }
        }

        private static IEnumerable<string> DescribeFeatures(TransactionFeatures f)
        {
            yield return $"Сумма: {f.Amount:N2} ₽ (log = {f.LogAmount:F3})";
            yield return $"Час операции: {f.Hour}:00, ночное время: {(f.IsNight == 1 ? "да" : "нет")}";
            yield return $"Тип операции: {f.TransactionType}";
            yield return $"Операций по счёту за 24 ч: {f.TxLast24h}";
            yield return $"Отношение к средней сумме: {f.AmountToAvgRatio:F2}";
            yield return $"Уникальных контрагентов за 7 дней: {f.UniqueCp7d}";
            yield return $"Скоринг клиента: {f.ClientScoring:F3}";
            yield return $"Клиент заблокирован: {(f.ClientBlocked == 1 ? "да" : "нет")}";
            yield return $"Дней с момента регистрации: {f.DaysSinceReg}";
            yield return $"Риск контрагента: {f.CounterpartyRisk}";
            yield return $"Контрагент в чёрном списке: {(f.CounterpartyBlacklisted == 1 ? "да" : "нет")}";
            yield return $"Иностранный контрагент: {(f.ForeignCountry == 1 ? "да" : "нет")}";
            yield return $"Круглая сумма: {(f.IsRoundAmount == 1 ? "да" : "нет")}";
            yield return $"Новое устройство: {(f.NewDevice == 1 ? "да" : "нет")}";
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

    public class RiskScoreViewModel
    {
        public int ScoreID { get; set; }
        public int TransactionID { get; set; }
        public string? SenderName { get; set; }
        public double Score { get; set; }
        public string? RiskLevel { get; set; }
        public DateTime ScoredAt { get; set; }
        public bool IsFraud { get; set; }
        public bool ReviewedByAnalyst { get; set; }

        public string IdText => $"#{ScoreID}";
        public string TxIdText => $"#{TransactionID}";
        public string ScoreFormatted => $"{Score * 100:F1}%";
        public double ScoreValue => Score * 100;
        public string DateFormatted => ScoredAt.ToString("dd.MM.yyyy HH:mm");
        public string FraudText => IsFraud ? "Да" : "Нет";
        public string ReviewedText => ReviewedByAnalyst ? "Да" : "Нет";

        public SolidColorBrush FraudBg => IsFraud
            ? new SolidColorBrush(ColorHelper.FromArgb(30, 244, 67, 54))
            : new SolidColorBrush(ColorHelper.FromArgb(30, 128, 128, 128));

        public SolidColorBrush FraudFg => IsFraud
            ? new SolidColorBrush(ColorHelper.FromArgb(255, 244, 67, 54))
            : new SolidColorBrush(ColorHelper.FromArgb(255, 180, 180, 180));

        public SolidColorBrush ReviewedForeground => ReviewedByAnalyst
            ? new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80))
            : new SolidColorBrush(ColorHelper.FromArgb(255, 255, 152, 0));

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

        public RiskScoreViewModel(RiskScore s)
        {
            ScoreID = s.ScoreID;
            TransactionID = s.TransactionID;
            SenderName = s.SenderName;
            Score = s.Score;
            RiskLevel = s.RiskLevel;
            ScoredAt = s.ScoredAt;
            IsFraud = s.IsFraud;
            ReviewedByAnalyst = s.ReviewedByAnalyst;
        }
    }
}

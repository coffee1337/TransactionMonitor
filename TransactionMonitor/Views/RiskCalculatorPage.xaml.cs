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
using Windows.Globalization.NumberFormatting;

namespace TransactionMonitor.Views
{
    public sealed partial class RiskCalculatorPage : Page
    {
        private readonly DatabaseService _db = new();

        public RiskCalculatorPage()
        {
            this.InitializeComponent();
            ApplyNumberFormatters();
            this.Loaded += async (_, _) =>
            {
                ApplyPermissions();
                await LoadModelsAsync();
            };
        }

        /// <summary>
        /// Форматтеры для дробных полей: без них NumberBox показывает
        /// значения вроде «0.3000000119» из-за двоичного представления double.
        /// </summary>
        private void ApplyNumberFormatters()
        {
            ScoringBox.NumberFormatter = new DecimalFormatter
            {
                FractionDigits = 2
            };
            RatioBox.NumberFormatter = new DecimalFormatter
            {
                FractionDigits = 2
            };

            // Явная установка значений уже после подключения форматтера,
            // чтобы NumberBox перерисовал текст с нужным числом знаков.
            ScoringBox.Value = 0.30;
            RatioBox.Value = 1.0;
        }

        private void ApplyPermissions()
        {
            var admin = SessionService.CanAdminister;
            RetrainButton.Visibility = admin ? Visibility.Visible : Visibility.Collapsed;
        }

        // =====================================================================
        // РАСЧЁТ РИСКА
        // =====================================================================

        private async void Calculate_Click(object sender, RoutedEventArgs e)
        {
            await CalculateCoreAsync();
        }

        /// <summary>
        /// Демонстрационный расчёт для автосъёмки скриншотов: заполняет форму
        /// подозрительным кейсом и выполняет оценку риска.
        /// </summary>
        public async Task ShowDemoAssessmentAsync()
        {
            AmountBox.Value = 850_000;
            HourBox.Value = 2;
            FreqBox.Value = 14;
            TypeBox.SelectedIndex = 0;               // Payment
            CounterpartyRiskBox.SelectedIndex = 4;   // Critical
            ScoringBox.Value = 0.85;
            RatioBox.Value = 8.5;
            UniqueCpBox.Value = 6;
            BlacklistSwitch.IsOn = true;
            ForeignSwitch.IsOn = true;
            BlockedSwitch.IsOn = true;
            NewDeviceSwitch.IsOn = true;
            RoundSwitch.IsOn = true;

            await Task.Delay(150);
            await CalculateCoreAsync();
        }

        private async Task CalculateCoreAsync()
        {
            try
            {
                // Защита от пустых NumberBox (double.NaN)
                if (double.IsNaN(AmountBox.Value) || AmountBox.Value <= 0)
                {
                    await ShowErrorAsync("Проверьте данные", "Сумма должна быть положительным числом.");
                    return;
                }

                if (double.IsNaN(HourBox.Value) || HourBox.Value < 0 || HourBox.Value > 23)
                {
                    await ShowErrorAsync("Проверьте данные", "Час должен быть в диапазоне 0–23.");
                    return;
                }

                if (double.IsNaN(FreqBox.Value) || FreqBox.Value < 0)
                {
                    await ShowErrorAsync("Проверьте данные", "Количество операций не может быть отрицательным.");
                    return;
                }

                if (double.IsNaN(ScoringBox.Value) || ScoringBox.Value < 0 || ScoringBox.Value > 1)
                {
                    await ShowErrorAsync("Проверьте данные", "Скоринг клиента должен быть в диапазоне 0–1.");
                    return;
                }

                if (double.IsNaN(RatioBox.Value) || RatioBox.Value < 0)
                {
                    await ShowErrorAsync("Проверьте данные", "Отношение к средней сумме не может быть отрицательным.");
                    return;
                }

                if (double.IsNaN(UniqueCpBox.Value) || UniqueCpBox.Value < 0)
                {
                    await ShowErrorAsync("Проверьте данные", "Количество контрагентов не может быть отрицательным.");
                    return;
                }

                var amount = (decimal)AmountBox.Value;
                var hour = (int)HourBox.Value;
                var type = (TypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Payment";

                var features = new TransactionFeatures
                {
                    Amount = amount,
                    LogAmount = Math.Log(1.0 + (double)amount),
                    Hour = hour,
                    IsNight = hour is >= 0 and <= 5 ? 1 : 0,
                    TransactionType = type,
                    TxLast24h = (int)FreqBox.Value,
                    AmountToAvgRatio = RatioBox.Value,
                    UniqueCp7d = (int)UniqueCpBox.Value,
                    ClientScoring = ScoringBox.Value,
                    ClientBlocked = BlockedSwitch.IsOn ? 1 : 0,
                    DaysSinceReg = 365,
                    CounterpartyRisk = (CounterpartyRiskBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "None",
                    CounterpartyBlacklisted = BlacklistSwitch.IsOn ? 1 : 0,
                    ForeignCountry = ForeignSwitch.IsOn ? 1 : 0,
                    IsRoundAmount = RoundSwitch.IsOn ? 1 : 0,
                    NewDevice = NewDeviceSwitch.IsOn ? 1 : 0
                };

                await MlRiskService.Instance.EnsureInitializedAsync();
                var assessment = MlRiskService.Instance.Score(features);

                ShowResult(assessment);
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Ошибка базы данных", ex.Message);
            }
            catch (Exception ex)
            {
                await ShowErrorAsync("Не удалось рассчитать риск", ex.Message);
            }
        }

        private void ShowResult(RiskAssessment assessment)
        {
            PlaceholderText.Visibility = Visibility.Collapsed;
            ResultPanel.Visibility = Visibility.Visible;

            RiskLevelText.Text = assessment.LevelDisplay;

            RiskLevelBadge.Background = assessment.RiskLevel switch
            {
                "Low" => new SolidColorBrush(ColorHelper.FromArgb(60, 76, 175, 80)),
                "Medium" => new SolidColorBrush(ColorHelper.FromArgb(60, 255, 193, 7)),
                "High" => new SolidColorBrush(ColorHelper.FromArgb(60, 255, 140, 0)),
                "Critical" => new SolidColorBrush(ColorHelper.FromArgb(60, 244, 67, 54)),
                _ => new SolidColorBrush(ColorHelper.FromArgb(60, 128, 128, 128))
            };

            RiskLevelText.Foreground = assessment.RiskLevel switch
            {
                "Low" => new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80)),
                "Medium" => new SolidColorBrush(ColorHelper.FromArgb(255, 255, 193, 7)),
                "High" => new SolidColorBrush(ColorHelper.FromArgb(255, 255, 140, 0)),
                "Critical" => new SolidColorBrush(ColorHelper.FromArgb(255, 244, 67, 54)),
                _ => new SolidColorBrush(ColorHelper.FromArgb(255, 180, 180, 180))
            };

            RiskProgressBar.Value = assessment.Score * 100;
            RiskProgressBar.Foreground = RiskLevelText.Foreground;
            RiskScoreText.Text = $"Скор: {assessment.Score * 100:F1}% из 100%";
            ModelInfoText.Text = $"Модель: {assessment.ModelVersion} — {assessment.AlgorithmName}";
            FactorsList.ItemsSource = assessment.Factors.Select(f => f.Display).ToList();
            LabelsText.Text = assessment.LabelCodes.Count > 0
                ? "Метки риска: " + string.Join(", ", assessment.LabelCodes)
                : "Метки риска: не назначены";
            RecommendationText.Text = assessment.Recommendation;
        }

        // =====================================================================
        // РЕЕСТР МОДЕЛЕЙ
        // =====================================================================

        private async Task LoadModelsAsync()
        {
            try
            {
                var models = await Task.Run(() => _db.GetMlModels());
                ModelsList.ItemsSource = models.Select(m => new MlModelViewModel(m)).ToList();
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Не удалось загрузить реестр моделей", ex.Message);
            }
        }

        private async void Retrain_Click(object sender, RoutedEventArgs e)
        {
            if (!SessionService.CanAdminister)
                return;

            var confirm = new ContentDialog
            {
                Title = "Переобучить модели ML.NET?",
                Content = "Будут обучены FastTree и SdcaLogisticRegression, метрики в реестре " +
                          "и файлы моделей обновятся. Операция может занять несколько секунд.",
                PrimaryButtonText = "Переобучить",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            if (await confirm.ShowAsync() != ContentDialogResult.Primary)
                return;

            RetrainButton.IsEnabled = false;
            TrainProgress.Visibility = Visibility.Visible;
            TrainProgress.IsActive = true;

            try
            {
                var results = await MlRiskService.Instance.TrainAllAsync(
                    SessionService.UserId, SessionService.Username);

                await LoadModelsAsync();

                var summary = string.Join("\n", results.Select(r =>
                    $"{r.ModelVersion}: ROC-AUC {r.RocAuc:F4}, F1 {r.F1:F4}, " +
                    $"выборка {r.Samples}, время {r.TrainingSeconds:F2} с"));

                await ShowInfoAsync("Модели обучены", summary);
            }
            catch (Exception ex)
            {
                await ShowErrorAsync("Ошибка обучения моделей", ex.Message);
            }
            finally
            {
                RetrainButton.IsEnabled = true;
                TrainProgress.IsActive = false;
                TrainProgress.Visibility = Visibility.Collapsed;
            }
        }

        private async void SetActive_Click(object sender, RoutedEventArgs e)
        {
            if (!SessionService.CanAdminister)
                return;
            if ((sender as FrameworkElement)?.Tag is not MlModelViewModel model)
                return;

            try
            {
                _db.SetActiveModel(model.ModelVersion);

                // Немедленно переключаем активную модель в памяти,
                // чтобы расчёт риска и индикатор в шапке обновились без перезапуска.
                MlRiskService.Instance.SetActiveVersion(model.ModelVersion);

                _db.LogAudit(SessionService.UserId, SessionService.Username,
                    "MODEL_ACTIVATED", "MLModels", null,
                    $"Активной назначена модель {model.ModelVersion}");

                await LoadModelsAsync();

                await ShowInfoAsync("Модель активирована",
                    $"Активная модель: {model.ModelVersion}. Новые оценки риска будут выполняться ею.");
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Не удалось сменить активную модель", ex.Message);
            }
        }

        // =====================================================================
        // ДИАЛОГИ
        // =====================================================================

        private async Task ShowInfoAsync(string title, string message)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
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
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "Закрыть",
                XamlRoot = this.XamlRoot
            };
            await dialog.ShowAsync();
        }
    }

    public class MlModelViewModel
    {
        public int ModelID { get; set; }
        public string ModelVersion { get; set; } = "";
        public string AlgorithmName { get; set; } = "";
        public DateTime TrainedAt { get; set; }
        public int TrainingSamplesCount { get; set; }
        public double Accuracy { get; set; }
        public double PrecisionScore { get; set; }
        public double RecallScore { get; set; }
        public double F1Score { get; set; }
        public double RocAuc { get; set; }
        public bool IsActive { get; set; }

        public string StatusText => IsActive ? "Активна" : "Архив";
        public string TrainedAtFormatted => TrainedAt.ToString("dd.MM.yyyy HH:mm");
        public string SamplesText => TrainingSamplesCount.ToString("N0");
        public string AccuracyText => Accuracy.ToString("P1");
        public string PrecisionText => PrecisionScore.ToString("P1");
        public string RecallText => RecallScore.ToString("P1");
        public string F1Text => F1Score.ToString("P1");
        public string RocAucText => RocAuc.ToString("F4");

        public SolidColorBrush StatusBrush => IsActive
            ? new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80))
            : new SolidColorBrush(ColorHelper.FromArgb(255, 160, 160, 160));

        public Visibility ActivateVisible => SessionService.CanAdminister && !IsActive
            ? Visibility.Visible
            : Visibility.Collapsed;

        public MlModelViewModel(MLModelInfo model)
        {
            ModelID = model.ModelID;
            ModelVersion = model.ModelVersion;
            AlgorithmName = model.AlgorithmName;
            TrainedAt = model.TrainedAt;
            TrainingSamplesCount = model.TrainingSamplesCount;
            Accuracy = model.Accuracy;
            PrecisionScore = model.PrecisionScore;
            RecallScore = model.RecallScore;
            F1Score = model.F1Score;
            RocAuc = model.RocAuc;
            IsActive = model.IsActive;
        }
    }
}

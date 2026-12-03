using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TransactionMonitor.Services;

namespace TransactionMonitor.Views
{
    public sealed partial class ReportsPage : Page
    {
        private readonly DatabaseService _db = new();

        public ReportsPage()
        {
            this.InitializeComponent();
            this.Loaded += (_, _) =>
            {
                ApplyPermissions();
                BuildSummaries();
            };
        }

        private void ApplyPermissions()
        {
            // Экспорт доступен только администратору и аналитику
            var visibility = SessionService.CanExport ? Visibility.Visible : Visibility.Collapsed;
            ExportRiskButton.Visibility = visibility;
            ExportTypesButton.Visibility = visibility;
            ExportClientsButton.Visibility = visibility;
            ExportAccountsButton.Visibility = visibility;
        }

        private void BuildSummaries()
        {
            try
            {
                BuildRiskSummary();
                BuildTypeSummary();
                BuildClientsSummary();
            }
            catch (SqlException ex)
            {
                _ = ShowErrorAsync("Не удалось построить отчёты", ex.Message);
            }
        }

        private void BuildRiskSummary()
        {
            RiskSummaryPanel.Children.Clear();

            var data = _db.GetRiskDistribution();
            var total = data.Values.Sum();
            if (total == 0) total = 1;

            var colors = new Dictionary<string, Windows.UI.Color>
            {
                { "Low", ColorHelper.FromArgb(255, 76, 175, 80) },
                { "Medium", ColorHelper.FromArgb(255, 255, 193, 7) },
                { "High", ColorHelper.FromArgb(255, 255, 152, 0) },
                { "Critical", ColorHelper.FromArgb(255, 244, 67, 54) }
            };

            var labels = new Dictionary<string, string>
            {
                { "Low", "Низкий" }, { "Medium", "Средний" },
                { "High", "Высокий" }, { "Critical", "Критический" }
            };

            foreach (var kv in data)
            {
                var pct = (double)kv.Value / total;
                var color = colors.TryGetValue(kv.Key, out var c)
                    ? c : ColorHelper.FromArgb(255, 128, 128, 128);
                var label = labels.TryGetValue(kv.Key, out var l) ? l : kv.Key;
                RiskSummaryPanel.Children.Add(
                    MakeSummaryRow(label, kv.Value.ToString(), $"{(pct * 100):F1}%", color));
            }
        }

        private void BuildTypeSummary()
        {
            TypeSummaryPanel.Children.Clear();

            var data = _db.GetTransactionsByType();
            var colors = new[]
            {
                ColorHelper.FromArgb(255, 66, 165, 245),
                ColorHelper.FromArgb(255, 171, 71, 188),
                ColorHelper.FromArgb(255, 255, 167, 38),
                ColorHelper.FromArgb(255, 38, 198, 218),
                ColorHelper.FromArgb(255, 239, 83, 80)
            };

            for (var i = 0; i < data.Count; i++)
            {
                var d = data[i];
                TypeSummaryPanel.Children.Add(MakeSummaryRow(
                    d.Type, $"{d.Count} оп.", $"{d.Sum:N0} ₽", colors[i % colors.Length]));
            }
        }

        private void BuildClientsSummary()
        {
            ClientsSummaryPanel.Children.Clear();

            var data = _db.GetTopClients();
            var medals = new[] { "1.", "2.", "3.", "4.", "5." };
            var color = ColorHelper.FromArgb(255, 66, 165, 245);

            for (var i = 0; i < data.Count && i < medals.Length; i++)
            {
                var d = data[i];
                ClientsSummaryPanel.Children.Add(MakeSummaryRow(
                    $"{medals[i]} {d.Name}",
                    $"{d.TxCount} оп.",
                    $"риск {(d.Score * 100):F0}%, фрод {d.FraudCount}",
                    color));
            }
        }

        private static Grid MakeSummaryRow(string label, string value, string extra,
                                           Windows.UI.Color color)
        {
            var grid = new Grid { Padding = new Thickness(12, 8, 12, 8), ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });

            var dot = new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(color),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dot, 0);

            var labelText = new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            };
            Grid.SetColumn(labelText, 1);

            var valueText = new TextBlock
            {
                Text = value,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid.SetColumn(valueText, 2);

            var extraText = new TextBlock
            {
                Text = extra,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Foreground = (SolidColorBrush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                FontSize = 13
            };
            Grid.SetColumn(extraText, 3);

            grid.Children.Add(dot);
            grid.Children.Add(labelText);
            grid.Children.Add(valueText);
            grid.Children.Add(extraText);
            return grid;
        }

        // =====================================================================
        // ЭКСПОРТ
        // =====================================================================

        private async void ExportRisk_Click(object sender, RoutedEventArgs e)
        {
            if (!SessionService.CanExport) return;

            var data = _db.GetRiskDistribution();
            var headers = new List<string> { "Уровень риска", "Количество" };
            var rows = data.Select(kv => new List<string> { kv.Key, kv.Value.ToString() }).ToList();
            await DoExportAsync(headers, rows, "risk-distribution", "Распределение уровней риска");
        }

        private async void ExportTypes_Click(object sender, RoutedEventArgs e)
        {
            if (!SessionService.CanExport) return;

            var data = _db.GetTransactionsByType();
            var headers = new List<string> { "Тип операции", "Количество", "Сумма, руб." };
            var rows = data.Select(d => new List<string>
            {
                d.Type, d.Count.ToString(), d.Sum.ToString("N2")
            }).ToList();
            await DoExportAsync(headers, rows, "transactions-by-type", "Сводка по типам транзакций");
        }

        private async void ExportClients_Click(object sender, RoutedEventArgs e)
        {
            if (!SessionService.CanExport) return;

            var data = _db.GetTopClients(20);
            var headers = new List<string>
                { "ID клиента", "Клиент", "Операций", "Сумма операций, руб.", "Средний риск", "Фрод" };
            var rows = data.Select(d => new List<string>
            {
                d.ClientId.ToString(), d.Name, d.TxCount.ToString(),
                d.TotalAmount.ToString("N2"), $"{d.Score * 100:F1}%", d.FraudCount.ToString()
            }).ToList();
            await DoExportAsync(headers, rows, "top-clients", "Топ клиентов");
        }

        private async void ExportAccounts_Click(object sender, RoutedEventArgs e)
        {
            if (!SessionService.CanExport) return;

            var accounts = _db.GetAccountsFull();
            var headers = new List<string>
                { "ID", "Номер счёта", "Клиент", "Баланс", "Валюта", "Тип", "Статус", "Дата открытия" };
            var rows = accounts.Select(a => new List<string>
            {
                a.AccountID.ToString(), a.AccountNumber ?? "", a.OwnerName ?? "",
                a.Balance.ToString("N2"), a.Currency ?? "", a.AccountType ?? "",
                a.Status ?? "", a.OpenDate.ToString("dd.MM.yyyy")
            }).ToList();
            await DoExportAsync(headers, rows, "accounts", "Счета клиентов");
        }

        private async Task DoExportAsync(List<string> headers, List<List<string>> rows,
                                         string filename, string reportName)
        {
            try
            {
                var export = new CsvExportService();
                var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(
                    (Application.Current as App)?.MainWindow);

                var saved = await export.ExportAsync(headers, rows, filename, windowHandle, reportName);
                if (saved)
                {
                    await ShowInfoAsync("Экспорт выполнен",
                        $"Отчёт «{reportName}» сохранён в формате CSV (UTF-8).");
                }
            }
            catch (Exception ex)
            {
                await ShowErrorAsync("Не удалось выполнить экспорт", ex.Message);
            }
        }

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
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "Закрыть",
                XamlRoot = this.XamlRoot
            };
            await dialog.ShowAsync();
        }
    }
}

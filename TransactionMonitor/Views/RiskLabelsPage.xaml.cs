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
    public sealed partial class RiskLabelsPage : Page
    {
        private readonly DatabaseService _db = new();
        private List<RiskLabelViewModel> _all = new();
        private bool _dialogOpen;

        public RiskLabelsPage()
        {
            this.InitializeComponent();
            this.Loaded += (_, _) => LoadData();
        }

        private void LoadData()
        {
            try
            {
                _all = _db.GetRiskLabels().Select(l => new RiskLabelViewModel(l)).ToList();
                LabelsList.ItemsSource = _all;

                TotalText.Text = _all.Count.ToString();
                HighText.Text = _all.Count(l => l.Severity == "High").ToString();
                MediumText.Text = _all.Count(l => l.Severity == "Medium").ToString();
                LowText.Text = _all.Count(l => l.Severity == "Low").ToString();

                AddLabelButton.Visibility = SessionService.CanManageDictionaries
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            catch (SqlException ex)
            {
                _ = ShowErrorAsync("Не удалось загрузить справочник меток", ex.Message);
            }
        }

        private async void Add_Click(object sender, RoutedEventArgs e)
        {
            if (_dialogOpen || !SessionService.CanManageDictionaries)
                return;

            _dialogOpen = true;
            try
            {
                await ShowEditDialogAsync(null);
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

        private async void Edit_Click(object sender, RoutedEventArgs e)
        {
            if (_dialogOpen || !SessionService.CanManageDictionaries)
                return;
            if ((sender as FrameworkElement)?.Tag is not RiskLabelViewModel label)
                return;

            _dialogOpen = true;
            try
            {
                await ShowEditDialogAsync(label);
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

        private async void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (_dialogOpen || !SessionService.CanDelete)
                return;
            if ((sender as FrameworkElement)?.Tag is not RiskLabelViewModel label)
                return;

            _dialogOpen = true;
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "Удалить метку?",
                    Content = $"Удалить метку «{label.LabelName}»? " +
                              "Связи с транзакциями также будут удалены.",
                    PrimaryButtonText = "Удалить",
                    CloseButtonText = "Отмена",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = this.XamlRoot
                };

                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                    return;

                _db.DeleteRiskLabel(label.LabelID);
                LoadData();
            }
            catch (SqlException ex)
            {
                await ShowErrorAsync("Не удалось удалить метку", ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private async Task ShowEditDialogAsync(RiskLabelViewModel? existing)
        {
            var codeBox = new TextBox
            {
                PlaceholderText = "Например, NEW_DEVICE",
                Text = existing?.LabelCode ?? "",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsReadOnly = existing != null
            };

            var nameBox = new TextBox
            {
                PlaceholderText = "Название метки",
                Text = existing?.LabelName ?? "",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var descBox = new TextBox
            {
                PlaceholderText = "Описание",
                Text = existing?.Description ?? "",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 80
            };

            var severityCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            foreach (var severity in new[] { "Low", "Medium", "High", "Critical" })
                severityCombo.Items.Add(severity);
            severityCombo.SelectedItem = existing?.Severity ?? "Medium";

            var form = new StackPanel { Spacing = 10, MinWidth = 380 };
            form.Children.Add(new TextBlock { Text = "Код метки" });
            form.Children.Add(codeBox);
            form.Children.Add(new TextBlock { Text = "Название" });
            form.Children.Add(nameBox);
            form.Children.Add(new TextBlock { Text = "Описание" });
            form.Children.Add(descBox);
            form.Children.Add(new TextBlock { Text = "Серьёзность" });
            form.Children.Add(severityCombo);

            var dialog = new ContentDialog
            {
                Title = existing == null ? "Новая метка риска" : "Редактировать метку",
                Content = form,
                PrimaryButtonText = existing == null ? "Создать" : "Сохранить",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            var code = codeBox.Text.Trim().ToUpperInvariant();
            var name = nameBox.Text.Trim();
            var description = string.IsNullOrWhiteSpace(descBox.Text) ? null : descBox.Text.Trim();
            var severityValue = severityCombo.SelectedItem?.ToString() ?? "Medium";

            if (string.IsNullOrEmpty(name))
            {
                await ShowErrorAsync("Проверьте данные", "Название метки обязательно.");
                return;
            }

            if (existing == null)
            {
                if (string.IsNullOrEmpty(code))
                    code = "CUSTOM_" + DateTime.Now.Ticks.ToString()[^8..];

                _db.CreateRiskLabel(code, name, description, severityValue);
            }
            else
            {
                _db.UpdateRiskLabel(existing.LabelID, name, description, severityValue);
            }

            LoadData();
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

    public class RiskLabelViewModel
    {
        public int LabelID { get; set; }
        public string? LabelCode { get; set; }
        public string? LabelName { get; set; }
        public string? Description { get; set; }
        public string? Severity { get; set; }

        public string IdText => $"#{LabelID}";

        public SolidColorBrush SeverityBackground => Severity switch
        {
            "Critical" => new SolidColorBrush(ColorHelper.FromArgb(30, 183, 28, 28)),
            "High" => new SolidColorBrush(ColorHelper.FromArgb(30, 244, 67, 54)),
            "Medium" => new SolidColorBrush(ColorHelper.FromArgb(30, 255, 152, 0)),
            "Low" => new SolidColorBrush(ColorHelper.FromArgb(30, 76, 175, 80)),
            _ => new SolidColorBrush(ColorHelper.FromArgb(30, 128, 128, 128))
        };

        public SolidColorBrush SeverityForeground => Severity switch
        {
            "Critical" => new SolidColorBrush(ColorHelper.FromArgb(255, 183, 28, 28)),
            "High" => new SolidColorBrush(ColorHelper.FromArgb(255, 244, 67, 54)),
            "Medium" => new SolidColorBrush(ColorHelper.FromArgb(255, 255, 152, 0)),
            "Low" => new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80)),
            _ => new SolidColorBrush(ColorHelper.FromArgb(255, 180, 180, 180))
        };

        public Visibility DeleteVisible => SessionService.CanDelete
            ? Visibility.Visible
            : Visibility.Collapsed;

        public Visibility EditVisible => SessionService.CanManageDictionaries
            ? Visibility.Visible
            : Visibility.Collapsed;

        public RiskLabelViewModel(RiskLabel l)
        {
            LabelID = l.LabelID;
            LabelCode = l.LabelCode;
            LabelName = l.LabelName;
            Description = l.Description;
            Severity = l.Severity;
        }
    }
}

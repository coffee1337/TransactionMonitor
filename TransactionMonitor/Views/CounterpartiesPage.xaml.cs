using System;
using System.Collections.Generic;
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
    public sealed partial class CounterpartiesPage : Page
    {
        private readonly DatabaseService _db = new();
        private List<CounterpartyViewModel> _all = new();
        private bool _dialogOpen;

        /// <summary>Разметка полностью разобрана (защита от событий внутри InitializeComponent).</summary>
        private bool _uiReady;

        private static readonly string[] RiskLevels = { "Low", "Medium", "High", "Critical" };
        private static readonly string[] Countries =
            { "Russia", "Cyprus", "UAE", "Belize", "Kazakhstan", "Panama" };

        private static readonly Regex TaxIdRegex = new(@"^\d{10}$|^\d{12}$", RegexOptions.Compiled);

        public CounterpartiesPage()
        {
            this.InitializeComponent();
            _uiReady = true;
            this.Loaded += (_, _) => LoadData();
        }

        private void LoadData()
        {
            try
            {
                _all = _db.GetCounterparties().Select(c => new CounterpartyViewModel(c)).ToList();
                ApplyFilter();
                AddCounterpartyButton.Visibility = SessionService.CanManageDictionaries
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            catch (SqlException ex)
            {
                _ = ShowErrorAsync("Не удалось загрузить контрагентов", ex.Message);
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
                    (c.Name?.ToLowerInvariant().Contains(query) ?? false) ||
                    (c.TaxID?.Contains(query) ?? false) ||
                    (c.CountryOfRegistry?.ToLowerInvariant().Contains(query) ?? false)).ToList();

            CounterpartiesList.ItemsSource = filtered;
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        // =====================================================================
        // ДОБАВЛЕНИЕ КОНТРАГЕНТА
        // =====================================================================

        private async void AddCounterparty_Click(object sender, RoutedEventArgs e)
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
            var nameBox = new TextBox { PlaceholderText = "ООО «Пример»" };
            var taxBox = new TextBox { PlaceholderText = "7701234567" };
            var categoryBox = new TextBox { PlaceholderText = "Оптовая торговля" };

            var countryCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var countryName in Countries)
                countryCombo.Items.Add(countryName);
            countryCombo.SelectedIndex = 0;

            var riskCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var level in RiskLevels)
                riskCombo.Items.Add(level);
            riskCombo.SelectedIndex = 0;

            var blacklistSwitch = new ToggleSwitch { Header = "Включить в чёрный список" };

            var form = new StackPanel { Spacing = 10, MinWidth = 400 };
            form.Children.Add(new TextBlock { Text = "Наименование" });
            form.Children.Add(nameBox);
            form.Children.Add(new TextBlock { Text = "ИНН (10 или 12 цифр)" });
            form.Children.Add(taxBox);
            form.Children.Add(new TextBlock { Text = "Вид деятельности" });
            form.Children.Add(categoryBox);
            form.Children.Add(new TextBlock { Text = "Страна регистрации" });
            form.Children.Add(countryCombo);
            form.Children.Add(new TextBlock { Text = "Уровень риска" });
            form.Children.Add(riskCombo);
            form.Children.Add(blacklistSwitch);

            var dialog = new ContentDialog
            {
                Title = "Новый контрагент",
                Content = new ScrollViewer { Content = form, MaxHeight = 560 },
                PrimaryButtonText = "Создать",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            var name = nameBox.Text.Trim();
            var taxId = taxBox.Text.Trim();
            var category = categoryBox.Text.Trim();

            if (string.IsNullOrWhiteSpace(name))
            {
                await ShowErrorAsync("Проверьте данные", "Укажите наименование контрагента.");
                return;
            }

            if (!TaxIdRegex.IsMatch(taxId))
            {
                await ShowErrorAsync("Проверьте данные", "ИНН должен состоять из 10 или 12 цифр.");
                return;
            }

            var riskLevel = riskCombo.SelectedItem?.ToString() ?? "Low";
            var isBlacklisted = blacklistSwitch.IsOn;
            var country = countryCombo.SelectedItem?.ToString() ?? "Russia";

            if (isBlacklisted && riskLevel != "Critical")
                riskLevel = "Critical";

            var id = _db.CreateCounterparty(name, taxId,
                string.IsNullOrWhiteSpace(category) ? null : category,
                riskLevel, isBlacklisted, country);

            try
            {
                _db.LogAudit(SessionService.UserId, SessionService.Username,
                    "COUNTERPARTY_CREATED", "Counterparties", id,
                    $"Создан контрагент «{name}», риск {riskLevel}" +
                    (isBlacklisted ? ", чёрный список" : ""));
            }
            catch
            {
                // журналирование не критично
            }

            LoadData();
        }

        // =====================================================================
        // КАРТОЧКА КОНТРАГЕНТА
        // =====================================================================

        private async void CounterpartiesList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (_dialogOpen || e.ClickedItem is not CounterpartyViewModel vm)
                return;

            _dialogOpen = true;
            try
            {
                var riskCombo = new ComboBox
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = SessionService.CanManageDictionaries
                };
                foreach (var level in RiskLevels)
                    riskCombo.Items.Add(level);
                riskCombo.SelectedItem = vm.RiskLevel;

                var blacklistSwitch = new ToggleSwitch
                {
                    Header = "Чёрный список",
                    IsOn = vm.IsBlacklisted,
                    IsEnabled = SessionService.CanManageDictionaries
                };

                var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
                panel.Children.Add(MakeRow("Контрагент", $"#{vm.CounterpartyID} — {vm.Name}"));
                panel.Children.Add(MakeRow("ИНН", vm.TaxID ?? "—"));
                panel.Children.Add(MakeRow("Страна", vm.CountryOfRegistry ?? "—"));
                panel.Children.Add(MakeRow("Вид деятельности", vm.ActivityCategory ?? "—"));
                panel.Children.Add(MakeRow("Дата добавления", vm.AddedDateFormatted));
                panel.Children.Add(new TextBlock
                {
                    Text = "Уровень риска",
                    FontSize = 12,
                    Margin = new Thickness(0, 6, 0, 0),
                    Foreground = (SolidColorBrush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                });
                panel.Children.Add(riskCombo);
                panel.Children.Add(blacklistSwitch);

                if (!SessionService.CanManageDictionaries)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "Изменение уровня риска и чёрного списка доступно администратору и аналитику.",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = (SolidColorBrush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                    });
                }

                var dialog = new ContentDialog
                {
                    Title = "Карточка контрагента",
                    Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
                    CloseButtonText = "Закрыть",
                    XamlRoot = this.XamlRoot
                };

                if (SessionService.CanManageDictionaries)
                {
                    dialog.PrimaryButtonText = "Сохранить";
                    dialog.DefaultButton = ContentDialogButton.Primary;
                }

                var result = await dialog.ShowAsync();
                if (result != ContentDialogResult.Primary || !SessionService.CanManageDictionaries)
                    return;

                var newRisk = riskCombo.SelectedItem?.ToString() ?? vm.RiskLevel ?? "Low";
                var newBlacklist = blacklistSwitch.IsOn;

                _db.UpdateCounterpartyRisk(vm.CounterpartyID, newRisk, newBlacklist);

                try
                {
                    _db.LogAudit(SessionService.UserId, SessionService.Username,
                        "COUNTERPARTY_UPDATED", "Counterparties", vm.CounterpartyID,
                        $"Контрагент «{vm.Name}»: уровень риска {newRisk}, " +
                        $"чёрный список {(newBlacklist ? "да" : "нет")}");
                }
                catch
                {
                    // журналирование не критично
                }

                LoadData();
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

    public class CounterpartyViewModel
    {
        public int CounterpartyID { get; set; }
        public string? Name { get; set; }
        public string? TaxID { get; set; }
        public string? ActivityCategory { get; set; }
        public string? RiskLevel { get; set; }
        public bool IsBlacklisted { get; set; }
        public string? CountryOfRegistry { get; set; }
        public DateTime AddedDate { get; set; }

        public string IdText => $"#{CounterpartyID}";
        public string AddedDateFormatted => AddedDate.ToString("dd.MM.yyyy");
        public string BlacklistText => IsBlacklisted ? "Да" : "Нет";

        public SolidColorBrush BlacklistBg => IsBlacklisted
            ? new SolidColorBrush(ColorHelper.FromArgb(30, 244, 67, 54))
            : new SolidColorBrush(ColorHelper.FromArgb(30, 128, 128, 128));

        public SolidColorBrush BlacklistFg => IsBlacklisted
            ? new SolidColorBrush(ColorHelper.FromArgb(255, 244, 67, 54))
            : new SolidColorBrush(ColorHelper.FromArgb(255, 180, 180, 180));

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

        public CounterpartyViewModel(Counterparty c)
        {
            CounterpartyID = c.CounterpartyID;
            Name = c.Name;
            TaxID = c.TaxID;
            ActivityCategory = c.ActivityCategory;
            RiskLevel = c.RiskLevel;
            IsBlacklisted = c.IsBlacklisted;
            CountryOfRegistry = c.CountryOfRegistry;
            AddedDate = c.AddedDate;
        }
    }
}

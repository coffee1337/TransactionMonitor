using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using TransactionMonitor.Views;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace TransactionMonitor.Services
{
    /// <summary>
    /// Дымовой тест интерфейса: последовательно открывает каждый экран
    /// в реальном окне, фиксирует исключения и сохраняет скриншоты.
    /// Запускается ключом --uismoke.
    /// </summary>
    public sealed class UiSmokeRunner
    {
        private readonly List<object> _results = new();
        private int _failures;
        private string _screenshotDirectory = "";

        public async Task<int> RunAsync(Window window, string outputPath)
        {
            Console.WriteLine("==============================================================");
            Console.WriteLine("  ДЫМОВОЙ ТЕСТ ИНТЕРФЕЙСА");
            Console.WriteLine("==============================================================");

            // Входим администратором, чтобы были доступны все разделы
            var login = SessionService.Login("admin", "admin123");
            Console.WriteLine($"  Вход: {login.Status}");

            var crashLog = Path.Combine(AppContext.BaseDirectory, "crash.log");
            var startCrashLength = File.Exists(crashLog) ? new FileInfo(crashLog).Length : 0;

            var frame = new Frame();
            window.Content = frame;
            window.Activate();
            await Task.Delay(700);

            // Папка для скриншотов (используются в пояснительной записке)
            _screenshotDirectory = Path.Combine(
                AppSettings.FindRepositoryRoot(), "Database", "screenshots");
            Directory.CreateDirectory(_screenshotDirectory);

            var pages = new (string Name, Type Type, string Slug)[]
            {
                ("Вход (LoginPage)", typeof(LoginPage), "01_login"),
                ("Оболочка (MainShellPage)", typeof(MainShellPage), "02_shell"),
                ("Дашборд", typeof(DashboardPage), "03_dashboard"),
                ("Клиенты", typeof(ClientsPage), "04_clients"),
                ("Счета", typeof(AccountsPage), "05_accounts"),
                ("Транзакции", typeof(TransactionsPage), "06_transactions"),
                ("Контрагенты", typeof(CounterpartiesPage), "07_counterparties"),
                ("Оценки риска", typeof(RiskScoresPage), "08_riskscores"),
                ("Метки риска", typeof(RiskLabelsPage), "09_risklabels"),
                ("ML-калькулятор и модели", typeof(RiskCalculatorPage), "10_ml_calculator"),
                ("Графики", typeof(ChartsPage), "11_charts"),
                ("Отчёты", typeof(ReportsPage), "12_reports"),
                ("Администрирование", typeof(AdminPage), "13_admin")
            };

            foreach (var (name, type, slug) in pages)
            {
                var before = File.Exists(crashLog) ? new FileInfo(crashLog).Length : 0;
                var error = "";
                string? screenshot = null;

                try
                {
                    var navigated = frame.Navigate(type);
                    if (!navigated)
                        error = "Frame.Navigate вернул false";

                    // Даём странице загрузиться, выполнить запросы и завершить анимации
                    await Task.Delay(1800);

                    if (frame.Content is not Page page || page.GetType() != type)
                        error = "Страница не стала содержимым Frame";
                    else
                    {
                        page.UpdateLayout();
                        await Task.Delay(400);
                        screenshot = await TryCaptureAsync(page, slug);
                    }
                }
                catch (Exception ex)
                {
                    error = ex.GetType().Name + ": " + ex.Message;
                }

                // Проверяем, не записалось ли необработанное исключение
                await Task.Delay(250);
                if (File.Exists(crashLog))
                {
                    var after = new FileInfo(crashLog).Length;
                    if (after > before)
                        error = string.IsNullOrEmpty(error)
                            ? "Необработанное исключение (см. crash.log)"
                            : error;
                }

                var ok = string.IsNullOrEmpty(error);
                if (!ok) _failures++;

                _results.Add(new { Screen = name, Passed = ok, Error = error, Screenshot = screenshot });
                Console.WriteLine($"  [{(ok ? "OK" : "FAIL")}] {name}" +
                                  (ok ? "" : $" — {error}"));
            }

            var report = new
            {
                GeneratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Total = _results.Count,
                Passed = _results.Count - _failures,
                Failed = _failures,
                CrashLogBytesBefore = startCrashLength,
                CrashLogBytesAfter = File.Exists(crashLog) ? new FileInfo(crashLog).Length : 0,
                Results = _results
            };

            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
            await File.WriteAllTextAsync(outputPath, json, new System.Text.UTF8Encoding(true));

            Console.WriteLine($"\nИТОГО: {report.Passed} из {report.Total} экранов без ошибок.");
            return _failures == 0 ? 0 : 1;
        }

        /// <summary>Снимок экрана через RenderTargetBitmap (без сторонних библиотек).</summary>
        private async Task<string?> TryCaptureAsync(FrameworkElement element, string slug)
        {
            try
            {
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(element);
                var pixels = await bitmap.GetPixelsAsync();

                // IBuffer -> byte[]
                var pixelBytes = new byte[pixels.Length];
                using (var dataReader = Windows.Storage.Streams.DataReader.FromBuffer(pixels))
                {
                    dataReader.ReadBytes(pixelBytes);
                }

                var fileName = slug + ".png";
                var folder = await StorageFolder.GetFolderFromPathAsync(_screenshotDirectory);
                var file = await folder.CreateFileAsync(fileName,
                    CreationCollisionOption.ReplaceExisting);

                using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    (uint)bitmap.PixelWidth,
                    (uint)bitmap.PixelHeight,
                    96, 96,
                    pixelBytes);
                await encoder.FlushAsync();

                return fileName;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"       (скриншот не сохранён: {ex.Message})");
                return null;
            }
        }
    }
}

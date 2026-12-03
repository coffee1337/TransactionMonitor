using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TransactionMonitor.Views;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace TransactionMonitor.Services
{
    /// <summary>
    /// Автоматическая съёмка скриншотов всех экранов приложения.
    /// Рендеринг выполняется внутри процесса через RenderTargetBitmap,
    /// поэтому интерактивный рабочий стол не требуется.
    /// Запускается ключом --screenshots.
    /// </summary>
    public sealed class ScreenshotRunner
    {
        private readonly List<object> _captured = new();

        public async Task<int> RunAsync(Window window, string outputDirectory)
        {
            Console.WriteLine("==============================================================");
            Console.WriteLine("  АВТОМАТИЧЕСКАЯ СЪЁМКА ЭКРАНОВ");
            Console.WriteLine("==============================================================");

            Directory.CreateDirectory(outputDirectory);

            // Размер окна 1440×900
            try
            {
                window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1440, 900));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  (не удалось изменить размер окна: {ex.Message})");
            }

            var frame = new Frame();
            // Для корректного рендеринга без Mica-подложки: тёмная тема и
            // непрозрачный фон, иначе прозрачные области дают белый цвет.
            frame.RequestedTheme = ElementTheme.Dark;
            frame.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 32, 32, 32));
            window.SystemBackdrop = null;
            window.Content = frame;
            window.Activate();
            await Task.Delay(900);

            // 01. Экран входа
            frame.Navigate(typeof(LoginPage));
            await Task.Delay(1400);
            await CaptureAsync(frame.Content as FrameworkElement, outputDirectory, "01_login.png");

            // Вход администратором
            var login = SessionService.Login("admin", "admin123");
            Console.WriteLine($"  Вход: {login.Status}");

            // 02–12. Разделы приложения
            frame.Navigate(typeof(MainShellPage));
            await Task.Delay(1600);

            if (frame.Content is not MainShellPage shell)
            {
                Console.WriteLine("  ОШИБКА: MainShellPage не открылась");
                return 2;
            }

            // Ждём инициализации ML-модуля, чтобы индикатор в шапке был корректным
            await MlRiskService.Instance.EnsureInitializedAsync();
            await Task.Delay(900);

            var sections = new (string Tag, string File)[]
            {
                ("dashboard", "02_dashboard.png"),
                ("clients", "03_clients.png"),
                ("accounts", "04_accounts.png"),
                ("transactions", "05_transactions.png"),
                ("counterparties", "06_counterparties.png"),
                ("risks", "07_risk_scores.png"),
                ("labels", "08_risk_labels.png"),
                ("calculator", "09_ml_calculator.png"),
                ("charts", "10_charts.png"),
                ("reports", "11_reports.png"),
                ("admin", "12_admin.png")
            };

            foreach (var (tag, file) in sections)
            {
                if (!shell.NavigateToTag(tag))
                {
                    Console.WriteLine($"  [FAIL] раздел {tag} не найден");
                    continue;
                }

                await Task.Delay(1400);

                if (tag == "calculator")
                {
                    // Заполняем подозрительный кейс и запускаем расчёт,
                    // чтобы на снимке были видны результат, факторы и реестр моделей
                    if (shell.ContentFramePublic.Content is RiskCalculatorPage calculator)
                    {
                        await calculator.ShowDemoAssessmentAsync();
                        await Task.Delay(900);

                        // Снимаем всё содержимое страницы (вместе с реестром моделей)
                        var scrollViewer = FindDescendant<ScrollViewer>(calculator);
                        var target = scrollViewer?.Content as FrameworkElement
                                     ?? (FrameworkElement)calculator;
                        await CaptureAsync(target, outputDirectory, file);
                        continue;
                    }
                }

                await CaptureAsync(shell, outputDirectory, file);
            }

            var report = new
            {
                GeneratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                WindowSize = "1440x900",
                Directory = outputDirectory,
                Count = _captured.Count,
                Files = _captured
            };

            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            var reportPath = Path.Combine(outputDirectory, "screenshots.json");
            await File.WriteAllTextAsync(reportPath, json, new System.Text.UTF8Encoding(true));

            Console.WriteLine($"\nСохранено снимков: {_captured.Count}");
            return _captured.Count >= 12 ? 0 : 1;
        }

        private async Task CaptureAsync(FrameworkElement? element, string directory, string fileName)
        {
            if (element == null)
            {
                Console.WriteLine($"  [FAIL] {fileName}: элемент не найден");
                return;
            }

            try
            {
                element.UpdateLayout();
                await Task.Delay(250);

                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(element);

                var pixels = await bitmap.GetPixelsAsync();
                var bytes = new byte[pixels.Length];
                using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixels))
                {
                    reader.ReadBytes(bytes);
                }

                // Прозрачные пиксели композитно накладываем на тёмный фон,
                // чтобы в PNG не оставалось «белых» областей.
                for (var i = 0; i + 3 < bytes.Length; i += 4)
                {
                    var alpha = bytes[i + 3];
                    if (alpha == 255)
                        continue;

                    var a = alpha / 255f;
                    bytes[i] = (byte)(bytes[i] * a + 32 * (1 - a));
                    bytes[i + 1] = (byte)(bytes[i + 1] * a + 32 * (1 - a));
                    bytes[i + 2] = (byte)(bytes[i + 2] * a + 32 * (1 - a));
                    bytes[i + 3] = 255;
                }

                var folder = await StorageFolder.GetFolderFromPathAsync(directory);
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
                    bytes);
                await encoder.FlushAsync();

                _captured.Add(new
                {
                    File = fileName,
                    Width = bitmap.PixelWidth,
                    Height = bitmap.PixelHeight
                });

                Console.WriteLine($"  [OK] {fileName} ({bitmap.PixelWidth}×{bitmap.PixelHeight})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  [FAIL] {fileName}: {ex.Message}");
            }
        }

        private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
        {
            if (root == null)
                return null;

            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match)
                    return match;

                var nested = FindDescendant<T>(child);
                if (nested != null)
                    return nested;
            }

            return null;
        }
    }
}

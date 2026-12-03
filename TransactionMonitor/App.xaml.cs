using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using TransactionMonitor.Services;

namespace TransactionMonitor
{
    public partial class App : Application
    {
        public Window? MainWindow { get; private set; }

        private const string BenchmarkArg = "--benchmark";
        private const string RetrainArg = "--retrain";
        private const string SelfTestArg = "--selftest";
        private const string UiSmokeArg = "--uismoke";
        private const string ScreenshotsArg = "--screenshots";

        [DllImport("kernel32.dll")]
        private static extern bool AllocConsole();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        public App()
        {
            this.InitializeComponent();

            // Ни одно исключение не должно приводить к аварийному закрытию приложения:
            // фиксируем его в crash.log и продолжаем работу.
            this.UnhandledException += (_, e) =>
            {
                TryWriteCrashLog(e.Exception);
                e.Handled = true;
            };

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception exception)
                    TryWriteCrashLog(exception);
            };

            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                TryWriteCrashLog(e.Exception);
                e.SetObserved();
            };
        }

        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            var commandArgs = Environment.GetCommandLineArgs()
                .Skip(1)
                .Select(a => a.Trim().ToLowerInvariant())
                .ToArray();

            if (commandArgs.Contains(BenchmarkArg))
            {
                RunCommandLine(BenchmarkPath(), RunBenchmarkAsync);
                return;
            }

            if (commandArgs.Contains(RetrainArg))
            {
                RunCommandLine(RetrainLogPath(), RunRetrainAsync);
                return;
            }

            if (commandArgs.Contains(SelfTestArg))
            {
                RunCommandLine(SelfTestPath(), RunSelfTestAsync);
                return;
            }

            if (commandArgs.Contains(UiSmokeArg))
            {
                // Дымовой тест интерфейса требует реального окна и UI-потока
                if (GetConsoleWindow() == IntPtr.Zero)
                    AllocConsole();

                MainWindow = new MainWindow();
                MainWindow.Activate();
                RunUiSmoke(MainWindow);
                return;
            }

            if (commandArgs.Contains(ScreenshotsArg))
            {
                // Автосъёмка скриншотов также требует окна и UI-потока
                if (GetConsoleWindow() == IntPtr.Zero)
                    AllocConsole();

                MainWindow = new MainWindow();
                MainWindow.Activate();
                RunScreenshots(MainWindow);
                return;
            }

            MainWindow = new MainWindow();
            MainWindow.Activate();
        }

        private static string BenchmarkPath() => Path.Combine(
            AppSettings.FindRepositoryRoot(), "Database",
            "stage2_metrics_and_benchmarks.json");

        private static string RetrainLogPath() => Path.Combine(
            AppContext.BaseDirectory, "retrain.log");

        private static string SelfTestPath() => Path.Combine(
            AppSettings.FindRepositoryRoot(), "Database", "stage2_selftest.json");

        private static string UiSmokePath() => Path.Combine(
            AppSettings.FindRepositoryRoot(), "Database", "stage2_uismoke.json");

        private static void RunCommandLine(string outputPath, Func<string, Task<int>> action)
        {
            if (GetConsoleWindow() == IntPtr.Zero)
                AllocConsole();

            Task.Run(async () =>
            {
                var exitCode = 1;
                try
                {
                    exitCode = await action(outputPath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("ОШИБКА: " + ex);
                    TryWriteText(outputPath + ".error.log", ex.ToString());
                }

                Console.WriteLine($"\nЗавершено с кодом {exitCode}.");
                await Task.Delay(300);
                Environment.Exit(exitCode);
            });
        }

        private static async Task<int> RunBenchmarkAsync(string outputPath)
        {
            var runner = new BenchmarkRunner();
            return await runner.RunAsync(outputPath);
        }

        private static async Task<int> RunSelfTestAsync(string outputPath)
        {
            var runner = new SelfTestRunner();
            return await runner.RunAsync(outputPath);
        }

        private static async void RunUiSmoke(Window window)
        {
            var exitCode = 1;
            try
            {
                var runner = new UiSmokeRunner();
                exitCode = await runner.RunAsync(window, UiSmokePath());
            }
            catch (Exception ex)
            {
                Console.WriteLine("ОШИБКА: " + ex);
                TryWriteText(UiSmokePath() + ".error.log", ex.ToString());
            }

            Console.WriteLine($"\nЗавершено с кодом {exitCode}.");
            await Task.Delay(300);
            Environment.Exit(exitCode);
        }

        private static async void RunScreenshots(Window window)
        {
            var exitCode = 1;
            var directory = Path.Combine(AppSettings.FindRepositoryRoot(), "Docs", "screenshots");
            try
            {
                var runner = new ScreenshotRunner();
                exitCode = await runner.RunAsync(window, directory);
            }
            catch (Exception ex)
            {
                Console.WriteLine("ОШИБКА: " + ex);
                TryWriteText(Path.Combine(directory, "screenshots.error.log"), ex.ToString());
            }

            Console.WriteLine($"\nЗавершено с кодом {exitCode}.");
            await Task.Delay(300);
            Environment.Exit(exitCode);
        }

        private static async Task<int> RunRetrainAsync(string logPath)
        {
            Console.WriteLine("Переобучение моделей ML.NET...");
            var ml = MlRiskService.Instance;
            var results = await ml.TrainAllAsync(null, "system");

            var lines = results.Select(r =>
                $"{r.ModelVersion}: AUC={r.RocAuc:F4}, Acc={r.Accuracy:F4}, " +
                $"Prec={r.Precision:F4}, Rec={r.Recall:F4}, F1={r.F1:F4}, " +
                $"выборка={r.Samples}, время={r.TrainingSeconds:F2} с, путь={r.ModelPath}");

            foreach (var line in lines)
                Console.WriteLine(line);

            TryWriteText(logPath, string.Join(Environment.NewLine, lines));
            return 0;
        }

        private static void TryWriteText(string path, string content)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(path, content);
            }
            catch
            {
                // Игнорируем ошибки записи диагностического файла.
            }
        }

        private static void TryWriteCrashLog(Exception exception)
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "crash.log");
                File.AppendAllText(path,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exception}{Environment.NewLine}");
            }
            catch
            {
                // Игнорируем.
            }
        }
    }
}

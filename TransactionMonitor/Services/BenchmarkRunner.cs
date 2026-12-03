using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using TransactionMonitor.Models;

namespace TransactionMonitor.Services
{
    /// <summary>Результат замера одной функции.</summary>
    public sealed class BenchmarkResult
    {
        public string Function { get; set; } = "";
        public string Description { get; set; } = "";
        public int Iterations { get; set; }
        public List<double> MeasurementsMs { get; set; } = new();
        public double MeanMs { get; set; }
        public double MedianMs { get; set; }
        public double MinMs { get; set; }
        public double MaxMs { get; set; }
        public double StdDevMs { get; set; }
    }

    /// <summary>
    /// Замеры быстродействия основных функций приложения на живой базе данных.
    /// Используется для главы 3 пояснительной записки.
    /// </summary>
    public sealed class BenchmarkRunner
    {
        private readonly DatabaseService _db = new();
        private readonly MlRiskService _ml = MlRiskService.Instance;

        private const int WarmupIterations = 2;

        public async Task<int> RunAsync(string outputPath)
        {
            Console.WriteLine("==============================================================");
            Console.WriteLine("  ЗАМЕРЫ БЫСТРОДЕЙСТВИЯ TRANSACTIONMONITOR");
            Console.WriteLine("==============================================================");

            if (!_db.TestConnection(out var connectionError))
            {
                Console.WriteLine($"ОШИБКА: нет подключения к БД — {connectionError}");
                return 2;
            }

            var iterations = Math.Max(3, AppSettings.BenchmarkIterations);
            Console.WriteLine($"Итераций на функцию: {iterations} (+{WarmupIterations} прогревочных)");

            Console.WriteLine("\nПодготовка моделей ML.NET...");
            await _ml.EnsureInitializedAsync();
            Console.WriteLine($"Активная модель: {_ml.ActiveVersion} — {_ml.ActiveAlgorithm}");

            var results = new List<BenchmarkResult>();

            // Снимок состояния, чтобы замеры не изменили данные в базе
            var riskScoreSnapshot = _db.SnapshotRiskScores();
            var maxAuditLogId = _db.GetMaxAuditLogId();

            // ---------------------------------------------------------------
            // 1. Аутентификация пользователя
            // ---------------------------------------------------------------
            results.Add(Measure("Аутентификация пользователя",
                "Проверка логина/пароля по dbo.Users: SHA-256 + обращение к БД",
                iterations,
                () =>
                {
                    var user = _db.Authenticate("admin", "admin123", out var code);
                    if (user == null || code != "OK")
                        throw new InvalidOperationException("Аутентификация не удалась");
                }));

            // ---------------------------------------------------------------
            // 2. Сводные показатели дашборда
            // ---------------------------------------------------------------
            results.Add(Measure("Загрузка показателей дашборда",
                "dbo.vw_DashboardMetrics + распределение по уровням риска",
                iterations,
                () =>
                {
                    var stats = _db.GetDashboardStats();
                    var distribution = _db.GetRiskDistribution();
                    if (stats.TotalTransactions == 0 || distribution.Count != 4)
                        throw new InvalidOperationException("Некорректные данные дашборда");
                }));

            // ---------------------------------------------------------------
            // 3. Выборка и фильтрация списка транзакций
            // ---------------------------------------------------------------
            List<Transaction>? cachedTransactions = null;
            results.Add(Measure("Выборка списка транзакций",
                "dbo.vw_TransactionFullDetails, 450 записей + фильтрация в памяти",
                iterations,
                () =>
                {
                    var transactions = _db.GetTransactions();
                    var filtered = transactions
                        .Where(t => t.RiskLevel is "High" or "Critical")
                        .Where(t => t.Status != "Cancelled")
                        .ToList();
                    cachedTransactions = transactions;
                    if (transactions.Count == 0 || filtered.Count == 0)
                        throw new InvalidOperationException("Пустая выборка транзакций");
                }));

            // ---------------------------------------------------------------
            // 4. Одиночный ML-скоринг
            // ---------------------------------------------------------------
            var sampleTransaction = cachedTransactions!.FirstOrDefault()
                                    ?? throw new InvalidOperationException("Нет транзакций для скоринга");
            var sampleFeatures = _db.ComputeFeatures(
                sampleTransaction.SenderAccountID,
                sampleTransaction.CounterpartyID,
                sampleTransaction.Amount,
                sampleTransaction.TransactionType ?? "Payment",
                sampleTransaction.DeviceID);

            results.Add(Measure("ML-скоринг одной транзакции",
                "ML.NET PredictionEngine: 16 признаков -> вероятность + уровень риска",
                iterations,
                () =>
                {
                    var assessment = _ml.Score(sampleFeatures);
                    if (assessment.Score < 0 || assessment.Score > 1)
                        throw new InvalidOperationException("Скор вне диапазона [0;1]");
                }));

            // ---------------------------------------------------------------
            // 5. Регистрация и проведение транзакции со скорингом
            // ---------------------------------------------------------------
            var senderAccount = _db.GetAllActiveAccounts().FirstOrDefault()
                                ?? throw new InvalidOperationException("Нет активных счетов");
            var originalBalance = _db.GetAccountBalance(senderAccount.AccountID);

            results.Add(Measure("Регистрация транзакции со скорингом",
                "sp_ProcessTransaction + ML-скоринг + RiskScores + TransactionLabels",
                iterations,
                () =>
                {
                    var features = _db.ComputeFeatures(
                        senderAccount.AccountID, null, 1_250m, "Withdrawal", "DEV-BENCHMARK");
                    var assessment = _ml.Score(features);
                    var status = assessment.RiskLevel switch
                    {
                        "Critical" => "Rejected",
                        "High" => "Pending",
                        _ => "Completed"
                    };

                    var (txId, _) = _db.ProcessTransaction(
                        senderAccount.AccountID, null, null, 1_250m, "Withdrawal", status,
                        "Тестовая операция бенчмарка", "127.0.0.1", "DEV-BENCHMARK",
                        SessionService.UserId, "benchmark");

                    if (txId <= 0)
                        throw new InvalidOperationException("Операция не создана");

                    _db.InsertRiskScore(txId, assessment);
                    _db.AssignLabels(txId, assessment.LabelCodes, "benchmark");
                    _db.CleanupBenchmarkTransaction(txId, senderAccount.AccountID, originalBalance);
                }));

            // ---------------------------------------------------------------
            // 6. Пакетное пересканирование всех транзакций
            // ---------------------------------------------------------------
            results.Add(Measure("Пересканирование всех транзакций",
                "Расчёт признаков на историческую дату + ML-скоринг + пакетное обновление 450 записей",
                iterations,
                () =>
                {
                    var count = _db.RescanAllTransactions(_ml.Score, null, "benchmark");
                    if (count == 0)
                        throw new InvalidOperationException("Пересканирование не выполнено");
                }));

            // ---------------------------------------------------------------
            // 7. Обучение модели FastTree и расчёт метрик
            // ---------------------------------------------------------------
            results.Add(Measure("Обучение модели FastTree",
                "ML.NET: 5-fold кросс-валидация + обучение на полной выборке + сохранение .zip",
                iterations,
                () =>
                {
                    var result = _ml.TrainSingle("FastTree", updateDatabase: false, saveToDisk: false);
                    if (result.RocAuc <= 0)
                        throw new InvalidOperationException("Метрики не рассчитаны");
                }));

            // ---------------------------------------------------------------
            // Восстановление исходного состояния базы данных
            // ---------------------------------------------------------------
            _db.RestoreRiskScores(riskScoreSnapshot);
            _db.DeleteAuditLogAfter(maxAuditLogId);
            Console.WriteLine("  Состояние базы данных восстановлено после замеров.");

            // ---------------------------------------------------------------
            // Итоги
            // ---------------------------------------------------------------
            Console.WriteLine("\n{0,-42} {1,10} {2,10} {3,10} {4,10}",
                "Функция", "Среднее,мс", "Медиана,мс", "Мин,мс", "Макс,мс");
            Console.WriteLine(new string('-', 86));
            foreach (var r in results)
            {
                Console.WriteLine("{0,-42} {1,10:F3} {2,10:F3} {3,10:F3} {4,10:F3}",
                    r.Function, r.MeanMs, r.MedianMs, r.MinMs, r.MaxMs);
            }

            var metrics = await CollectMetricsAsync(results);
            var json = JsonSerializer.Serialize(metrics, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
            await File.WriteAllTextAsync(outputPath, json, new System.Text.UTF8Encoding(true));

            Console.WriteLine($"\nРезультаты сохранены: {outputPath}");
            return 0;
        }

        private static BenchmarkResult Measure(string name, string description, int iterations,
                                               Action action)
        {
            for (var i = 0; i < WarmupIterations; i++)
            {
                try { action(); }
                catch { /* прогрев не влияет на результат */ }
            }

            var result = new BenchmarkResult
            {
                Function = name,
                Description = description,
                Iterations = iterations
            };

            for (var i = 0; i < iterations; i++)
            {
                var stopwatch = Stopwatch.StartNew();
                action();
                stopwatch.Stop();
                result.MeasurementsMs.Add(Math.Round(stopwatch.Elapsed.TotalMilliseconds, 4));
            }

            var sorted = result.MeasurementsMs.OrderBy(x => x).ToList();
            result.MeanMs = Math.Round(sorted.Average(), 4);
            result.MedianMs = Math.Round(sorted[sorted.Count / 2], 4);
            result.MinMs = Math.Round(sorted.First(), 4);
            result.MaxMs = Math.Round(sorted.Last(), 4);
            var mean = sorted.Average();
            result.StdDevMs = Math.Round(
                Math.Sqrt(sorted.Sum(x => (x - mean) * (x - mean)) / sorted.Count), 4);

            Console.WriteLine($"  [OK] {name}: среднее {result.MeanMs:F2} мс");
            return result;
        }

        private async Task<object> CollectMetricsAsync(List<BenchmarkResult> benchmarks)
        {
            var stats = _db.GetDashboardStats();
            var models = new List<object>();

            foreach (var model in _db.GetMlModels())
            {
                models.Add(new
                {
                    model.ModelVersion,
                    model.AlgorithmName,
                    model.TrainedAt,
                    model.TrainingSamplesCount,
                    Accuracy = Math.Round(model.Accuracy, 6),
                    Precision = Math.Round(model.PrecisionScore, 6),
                    Recall = Math.Round(model.RecallScore, 6),
                    F1 = Math.Round(model.F1Score, 6),
                    RocAuc = Math.Round(model.RocAuc, 6),
                    model.ModelFilePath,
                    model.IsActive
                });
            }

            var projectRoot = AppSettings.FindRepositoryRoot();
            var codeStats = CollectCodeStats(projectRoot);

            return new
            {
                GeneratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Machine = Environment.MachineName,
                OsVersion = Environment.OSVersion.VersionString,
                DotNetVersion = Environment.Version.ToString(),
                ProcessorCount = Environment.ProcessorCount,
                Database = new
                {
                    Server = @".\SQLEXPRESS",
                    Name = "TransactionMonitoring",
                    Clients = stats.TotalClients,
                    Accounts = stats.TotalAccounts,
                    Counterparties = stats.TotalCounterparties,
                    Transactions = stats.TotalTransactions,
                    ScoredTransactions = stats.ScoredTransactions,
                    FraudCount = stats.FraudCount,
                    AuditEvents = stats.AuditEvents
                },
                ActiveModel = new
                {
                    Version = _ml.ActiveVersion,
                    Algorithm = _ml.ActiveAlgorithm
                },
                Models = models,
                Benchmarks = benchmarks.Select(b => new
                {
                    b.Function,
                    b.Description,
                    b.Iterations,
                    MeasurementsMs = b.MeasurementsMs,
                    MeanMs = b.MeanMs,
                    MedianMs = b.MedianMs,
                    MinMs = b.MinMs,
                    MaxMs = b.MaxMs,
                    StdDevMs = b.StdDevMs
                }),
                CodeStats = codeStats
            };
        }

        private static object CollectCodeStats(string projectRoot)
        {
            var projectDir = Path.Combine(projectRoot, "TransactionMonitor");
            if (!Directory.Exists(projectDir))
                projectDir = projectRoot;
            int CountLines(string pattern, out int files)
            {
                files = 0;
                var total = 0;
                foreach (var file in Directory.EnumerateFiles(projectDir, pattern, SearchOption.AllDirectories))
                {
                    if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                        file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                        continue;

                    files++;
                    total += File.ReadAllLines(file).Length;
                }
                return total;
            }

            var csLines = CountLines("*.cs", out var csFiles);
            var xamlLines = CountLines("*.xaml", out var xamlFiles);
            var sqlLines = 0;
            var sqlFiles = 0;

            var dbDir = Path.Combine(projectRoot, "Database");
            if (Directory.Exists(dbDir))
            {
                foreach (var file in Directory.EnumerateFiles(dbDir, "*.sql", SearchOption.TopDirectoryOnly))
                {
                    sqlFiles++;
                    sqlLines += File.ReadAllLines(file).Length;
                }
            }

            return new
            {
                CSharpFiles = csFiles,
                CSharpLines = csLines,
                XamlFiles = xamlFiles,
                XamlLines = xamlLines,
                TotalAppLines = csLines + xamlLines,
                SqlFiles = sqlFiles,
                SqlLines = sqlLines
            };
        }
    }
}

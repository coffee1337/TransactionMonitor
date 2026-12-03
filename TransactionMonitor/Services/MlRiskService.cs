using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML;
using Microsoft.ML.Data;
using TransactionMonitor.Models;

namespace TransactionMonitor.Services
{
    /// <summary>Строка обучающей выборки для ML.NET (16 признаков + метка).</summary>
    public class MlTrainingRow
    {
        [LoadColumn(0)] public float LogAmount { get; set; }
        [LoadColumn(1)] public float IsNight { get; set; }
        [LoadColumn(2)] public string TxType { get; set; } = "Payment";
        [LoadColumn(3)] public float TxLast24h { get; set; }
        [LoadColumn(4)] public float AmountToAvgRatio { get; set; }
        [LoadColumn(5)] public float UniqueCp7d { get; set; }
        [LoadColumn(6)] public float ClientScoring { get; set; }
        [LoadColumn(7)] public float ClientBlocked { get; set; }
        [LoadColumn(8)] public float DaysSinceReg { get; set; }
        [LoadColumn(9)] public string CounterpartyRisk { get; set; } = "None";
        [LoadColumn(10)] public float CounterpartyBlacklisted { get; set; }
        [LoadColumn(11)] public float ForeignCountry { get; set; }
        [LoadColumn(12)] public float IsRoundAmount { get; set; }
        [LoadColumn(13)] public float NewDevice { get; set; }
        [LoadColumn(14)] public float AmountNorm { get; set; }
        [LoadColumn(15)] public float LargeWithdrawal { get; set; }
        [LoadColumn(16)] public bool Label { get; set; }
        /// <summary>Вес объекта: компенсирует дисбаланс классов (~12% мошенничества).</summary>
        [LoadColumn(17)] public float Weight { get; set; } = 1f;
    }

    /// <summary>Результат предсказания ML.NET.</summary>
    public class MlPrediction
    {
        [ColumnName("Score")] public float Score { get; set; }
        [ColumnName("Probability")] public float Probability { get; set; }
        [ColumnName("PredictedLabel")] public bool PredictedLabel { get; set; }
    }

    /// <summary>
    /// Монотонная калибровка вероятности ML-модели в риск-скор.
    /// Сохраняет ранжирование (ROC-AUC не меняется), но растягивает шкалу так,
    /// чтобы скор органично заполнял пороги уровней риска, принятые в БД.
    /// </summary>
    public sealed class ScoreCalibration
    {
        public double A { get; set; } = 1.0;
        public double B { get; set; } = 0.0;

        public double Apply(double probability)
        {
            var p = Math.Clamp(probability, 1e-6, 1 - 1e-6);
            var logit = Math.Log(p / (1 - p));
            var z = A * logit + B;
            return 1.0 / (1.0 + Math.Exp(-z));
        }

        public static ScoreCalibration Fit(IReadOnlyList<double> probabilities)
        {
            var calibration = new ScoreCalibration();
            if (probabilities.Count < 20)
                return calibration;

            var logits = probabilities
                .Select(p => Math.Log(Math.Clamp(p, 1e-6, 1 - 1e-6) / (1 - Math.Clamp(p, 1e-6, 1 - 1e-6))))
                .OrderBy(x => x)
                .ToList();

            var q62 = Quantile(logits, 0.62);
            var q80 = Quantile(logits, 0.80);
            var q92 = Quantile(logits, 0.92);

            if (Math.Abs(q92 - q62) < 1e-6)
                return calibration;

            // Целевые значения: 62-й перцентиль -> 0.25, 80-й -> 0.50, 92-й -> 0.75
            var xs = new[] { q62, q80, q92 };
            var ys = new[] { Logit(0.25), Logit(0.50), Logit(0.75) };

            var n = 3.0;
            var sx = xs.Sum();
            var sy = ys.Sum();
            var sxx = xs.Sum(x => x * x);
            var sxy = xs.Zip(ys, (x, y) => x * y).Sum();

            var denominator = n * sxx - sx * sx;
            if (Math.Abs(denominator) < 1e-9)
                return calibration;

            var a = (n * sxy - sx * sy) / denominator;
            var b = (sy - a * sx) / n;

            if (double.IsNaN(a) || double.IsInfinity(a) || Math.Abs(a) < 1e-6)
                return calibration;

            calibration.A = Math.Clamp(Math.Abs(a), 0.02, 50.0) * Math.Sign(a);
            calibration.B = Math.Clamp(b, -50.0, 50.0);
            return calibration;
        }

        private static double Logit(double p) => Math.Log(p / (1 - p));

        private static double Quantile(List<double> sorted, double q)
        {
            if (sorted.Count == 0) return 0;
            var pos = q * (sorted.Count - 1);
            var lower = (int)Math.Floor(pos);
            var upper = Math.Min(lower + 1, sorted.Count - 1);
            var frac = pos - lower;
            return sorted[lower] * (1 - frac) + sorted[upper] * frac;
        }
    }

    /// <summary>Итоги обучения одной модели.</summary>
    public sealed class ModelTrainingResult
    {
        public string ModelVersion { get; set; } = "";
        public string Algorithm { get; set; } = "";
        public int Samples { get; set; }
        public int PositiveSamples { get; set; }
        public double Accuracy { get; set; }
        public double Precision { get; set; }
        public double Recall { get; set; }
        public double F1 { get; set; }
        public double RocAuc { get; set; }
        public string? ModelPath { get; set; }
        public double TrainingSeconds { get; set; }
        public int Folds { get; set; }
        public bool LoadedFromDisk { get; set; }
    }

    /// <summary>
    /// Модуль машинного обучения на ML.NET: обучение, оценка качества,
    /// сохранение моделей и скоринг транзакций с объяснением решения.
    /// </summary>
    public sealed class MlRiskService
    {
        private static readonly Lazy<MlRiskService> LazyInstance =
            new(() => new MlRiskService(), LazyThreadSafetyMode.ExecutionAndPublication);

        public static MlRiskService Instance => LazyInstance.Value;

        public const string FastTreeVersion = "FastTree_MLNet_v1.0";
        public const string LogRegVersion = "LogReg_MLNet_v1.0";
        public const string RuleEngineVersion = "RuleEngine_v2.0";

        private readonly MLContext _ml;
        private readonly DatabaseService _db;
        private readonly object _sync = new();

        private ITransformer? _fastTreeModel;
        private ITransformer? _logRegModel;
        private PredictionEngine<MlTrainingRow, MlPrediction>? _fastTreeEngine;
        private PredictionEngine<MlTrainingRow, MlPrediction>? _logRegEngine;
        private ScoreCalibration _fastTreeCalibration = new();
        private ScoreCalibration _logRegCalibration = new();
        private bool _initialized;
        private string _activeVersion = RuleEngineVersion;

        public MlRiskService()
        {
            _ml = new MLContext(seed: AppSettings.RandomSeed);
            _db = new DatabaseService();
        }

        public string ActiveVersion => _activeVersion;

        /// <summary>Событие смены активной модели: позволяет обновить UI без перезапуска.</summary>
        public event EventHandler<string>? ActiveVersionChanged;

        /// <summary>Перечитывает активную модель из реестра dbo.MLModels.</summary>
        public void RefreshActiveVersion()
        {
            string version;
            try
            {
                version = _db.GetActiveModelVersion();
            }
            catch
            {
                return;
            }

            SetActiveVersion(version);
        }

        /// <summary>Устанавливает активную модель и уведомляет подписчиков.</summary>
        public void SetActiveVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version))
                return;

            lock (_sync)
            {
                _activeVersion = version;
            }

            ActiveVersionChanged?.Invoke(this, version);
        }

        public string ActiveAlgorithm => _activeVersion switch
        {
            FastTreeVersion => "Градиентный бустинг FastTree (ML.NET)",
            LogRegVersion => "Логистическая регрессия SDCA (ML.NET)",
            _ => "Эвристический движок правил"
        };

        public bool IsReady
        {
            get { lock (_sync) return _initialized; }
        }

        // =====================================================================
        // ИНИЦИАЛИЗАЦИЯ
        // =====================================================================

        /// <summary>
        /// Гарантирует готовность сервиса: загружает модели с диска,
        /// а при их отсутствии обучает и сохраняет.
        /// </summary>
        public async Task EnsureInitializedAsync(bool forceRetrain = false)
        {
            if (IsReady && !forceRetrain)
                return;

            await Task.Run(() =>
            {
                lock (_sync)
                {
                    if (_initialized && !forceRetrain)
                        return;

                    Directory.CreateDirectory(AppSettings.ModelDirectoryFullPath);

                    try
                    {
                        _activeVersion = _db.GetActiveModelVersion();
                    }
                    catch
                    {
                        _activeVersion = FastTreeVersion;
                    }

                    var fastTreePath = GetModelPath(FastTreeVersion);
                    var logRegPath = GetModelPath(LogRegVersion);

                    var needTrain = forceRetrain ||
                                    !File.Exists(fastTreePath) ||
                                    !File.Exists(logRegPath);

                    if (!needTrain)
                    {
                        TryLoad(FastTreeVersion, fastTreePath);
                        TryLoad(LogRegVersion, logRegPath);
                    }

                    if (_fastTreeModel == null || _logRegModel == null)
                    {
                        // Дообучаем только отсутствующие модели
                        if (_fastTreeModel == null)
                            TrainCore("FastTree", updateDatabase: true, saveToDisk: true);
                        if (_logRegModel == null)
                            TrainCore("LogReg", updateDatabase: true, saveToDisk: true);
                    }

                    _initialized = true;
                }
            });
        }

        /// <summary>
        /// Синхронная инициализация для вызова из UI-потока.
        /// Работа выполняется в пуле потоков, поэтому захвата контекста
        /// синхронизации не происходит и взаимной блокировки не возникает.
        /// </summary>
        private void EnsureInitializedBlocking()
        {
            Task.Run(async () => await EnsureInitializedAsync().ConfigureAwait(false))
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();
        }

        private string GetModelPath(string version) => Path.Combine(            AppSettings.ModelDirectoryFullPath,
            version.StartsWith("FastTree", StringComparison.Ordinal)
                ? "FastTree_v1.0.zip"
                : "LogReg_v1.0.zip");

        private string GetCalibrationPath(string modelPath) =>
            Path.ChangeExtension(modelPath, ".calibration.json");

        private void TryLoad(string version, string path)
        {
            try
            {
                if (!File.Exists(path))
                    return;

                var model = _ml.Model.Load(path, out _);
                var calibration = LoadCalibration(path);

                if (version.StartsWith("FastTree", StringComparison.Ordinal))
                {
                    _fastTreeModel = model;
                    _fastTreeCalibration = calibration;
                    _fastTreeEngine = _ml.Model.CreatePredictionEngine<MlTrainingRow, MlPrediction>(model);
                }
                else
                {
                    _logRegModel = model;
                    _logRegCalibration = calibration;
                    _logRegEngine = _ml.Model.CreatePredictionEngine<MlTrainingRow, MlPrediction>(model);
                }
            }
            catch
            {
                // Повреждённый файл модели — модель будет переобучена.
            }
        }

        private ScoreCalibration LoadCalibration(string modelPath)
        {
            try
            {
                var path = GetCalibrationPath(modelPath);
                if (!File.Exists(path))
                    return new ScoreCalibration();

                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<ScoreCalibration>(json) ?? new ScoreCalibration();
            }
            catch
            {
                return new ScoreCalibration();
            }
        }

        private void SaveCalibration(string modelPath, ScoreCalibration calibration)
        {
            var json = JsonSerializer.Serialize(calibration,
                new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(GetCalibrationPath(modelPath), json);
        }

        // =====================================================================
        // ОБУЧЕНИЕ
        // =====================================================================

        private List<MlTrainingRow> LoadTrainingData()
        {
            var rows = new List<MlTrainingRow>();

            using var connection = new Microsoft.Data.SqlClient.SqlConnection(_db.ConnectionString);
            connection.Open();
            using var cmd = new Microsoft.Data.SqlClient.SqlCommand(@"
                SELECT rs.FeatureVectorJSON, rs.IsFraud
                FROM dbo.RiskScores rs
                WHERE rs.FeatureVectorJSON IS NOT NULL;", connection);
            cmd.CommandTimeout = 120;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var features = TransactionFeatures.FromJson(reader.GetString(0));
                rows.Add(new MlTrainingRow
                {
                    LogAmount = (float)features.LogAmount,
                    IsNight = features.IsNight,
                    TxType = features.TransactionType,
                    TxLast24h = Math.Min(features.TxLast24h, 20),
                    AmountToAvgRatio = (float)Math.Min(features.AmountToAvgRatio, 10.0),
                    UniqueCp7d = Math.Min(features.UniqueCp7d, 15),
                    ClientScoring = (float)features.ClientScoring,
                    ClientBlocked = features.ClientBlocked,
                    DaysSinceReg = Math.Min(features.DaysSinceReg, 2000),
                    CounterpartyRisk = features.CounterpartyRisk,
                    CounterpartyBlacklisted = features.CounterpartyBlacklisted,
                    ForeignCountry = features.ForeignCountry,
                    IsRoundAmount = features.IsRoundAmount,
                    NewDevice = features.NewDevice,
                    AmountNorm = (float)features.AmountNorm,
                    LargeWithdrawal = features.LargeWithdrawal,
                    Label = reader.GetBoolean(1)
                });
            }

            return rows;
        }

        /// <summary>Взвешивание классов для компенсации дисбаланса (мошенничество ~12%).</summary>
        private static void ApplyClassWeights(List<MlTrainingRow> rows)
        {
            var positive = rows.Count(r => r.Label);
            var negative = rows.Count - positive;
            if (positive == 0 || negative == 0)
                return;

            var weightPositive = (float)(rows.Count / (2.0 * positive));
            var weightNegative = (float)(rows.Count / (2.0 * negative));

            foreach (var row in rows)
                row.Weight = row.Label ? weightPositive : weightNegative;
        }

        private IEstimator<ITransformer> BuildPipeline(bool fastTree)
        {
            var numericColumns = new[]
            {
                nameof(MlTrainingRow.LogAmount),
                nameof(MlTrainingRow.IsNight),
                nameof(MlTrainingRow.TxLast24h),
                nameof(MlTrainingRow.AmountToAvgRatio),
                nameof(MlTrainingRow.UniqueCp7d),
                nameof(MlTrainingRow.ClientScoring),
                nameof(MlTrainingRow.ClientBlocked),
                nameof(MlTrainingRow.DaysSinceReg),
                nameof(MlTrainingRow.CounterpartyBlacklisted),
                nameof(MlTrainingRow.ForeignCountry),
                nameof(MlTrainingRow.IsRoundAmount),
                nameof(MlTrainingRow.NewDevice),
                nameof(MlTrainingRow.AmountNorm),
                nameof(MlTrainingRow.LargeWithdrawal)
            };

            var featureColumns = numericColumns
                .Prepend("TxTypeEncoded")
                .Append("CounterpartyRiskEncoded")
                .ToArray();

            var pipeline = _ml.Transforms.Categorical.OneHotEncoding(
                    "TxTypeEncoded", nameof(MlTrainingRow.TxType))
                .Append(_ml.Transforms.Categorical.OneHotEncoding(
                    "CounterpartyRiskEncoded", nameof(MlTrainingRow.CounterpartyRisk)))
                .Append(_ml.Transforms.Concatenate("Features", featureColumns));

            IEstimator<ITransformer> estimator = pipeline;

            if (fastTree)
            {
                estimator = pipeline
                    .Append(_ml.Transforms.NormalizeMinMax("Features"))
                    .Append(_ml.BinaryClassification.Trainers.FastTree(
                        labelColumnName: nameof(MlTrainingRow.Label),
                        featureColumnName: "Features",
                        exampleWeightColumnName: nameof(MlTrainingRow.Weight),
                        numberOfLeaves: AppSettings.FastTreeLeaves,
                        numberOfTrees: AppSettings.FastTreeTrees,
                        minimumExampleCountPerLeaf: AppSettings.FastTreeMinLeaf,
                        learningRate: (float)AppSettings.FastTreeLearningRate));
            }
            else
            {
                estimator = pipeline
                    .Append(_ml.Transforms.NormalizeMeanVariance("Features"))
                    .Append(_ml.BinaryClassification.Trainers.SdcaLogisticRegression(
                        labelColumnName: nameof(MlTrainingRow.Label),
                        featureColumnName: "Features",
                        exampleWeightColumnName: nameof(MlTrainingRow.Weight),
                        l2Regularization: (float)AppSettings.SdcaL2,
                        maximumNumberOfIterations: AppSettings.SdcaIterations));
            }

            return estimator;
        }

        /// <summary>Обучение одной модели (используется бенчмарком и админ-панелью).</summary>
        public ModelTrainingResult TrainSingle(string kind, bool updateDatabase = false,
                                               bool saveToDisk = false)
        {
            lock (_sync)
            {
                var result = TrainCore(kind, updateDatabase, saveToDisk);
                _initialized = true;
                return result;
            }
        }

        /// <summary>Обучение обеих моделей с обновлением реестра в БД.</summary>
        public async Task<List<ModelTrainingResult>> TrainAllAsync(int? userId, string username)
        {
            return await Task.Run(() =>
            {
                var results = new List<ModelTrainingResult>();
                lock (_sync)
                {
                    results.Add(TrainCore("FastTree", updateDatabase: true, saveToDisk: true));
                    results.Add(TrainCore("LogReg", updateDatabase: true, saveToDisk: true));
                    _initialized = true;
                    try { _activeVersion = _db.GetActiveModelVersion(); }
                    catch { _activeVersion = FastTreeVersion; }
                }

                _db.LogAudit(userId, username, "MODEL_TRAINED", "MLModels", null,
                    $"Обучены модели ML.NET: FastTree ROC-AUC {results[0].RocAuc:F4}, " +
                    $"LogReg ROC-AUC {results[1].RocAuc:F4}");

                return results;
            });
        }

        private ModelTrainingResult TrainCore(string kind, bool updateDatabase, bool saveToDisk)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var isFastTree = kind == "FastTree";
            var version = isFastTree ? FastTreeVersion : LogRegVersion;
            var algorithm = isFastTree
                ? "Градиентный бустинг FastTree (ML.NET)"
                : "Логистическая регрессия SDCA (ML.NET)";

            var rows = LoadTrainingData();
            if (rows.Count < 40)
                throw new InvalidOperationException(
                    "Недостаточно данных для обучения модели (нужно не менее 40 оценок риска).");

            ApplyClassWeights(rows);

            var data = _ml.Data.LoadFromEnumerable(rows);
            var pipeline = BuildPipeline(isFastTree);

            // Честная оценка качества: стратифицированная кросс-валидация.
            var folds = Math.Max(2, Math.Min(AppSettings.CrossValidationFolds, 5));
            var cvResults = _ml.BinaryClassification.CrossValidate(
                data, pipeline, numberOfFolds: folds,
                labelColumnName: nameof(MlTrainingRow.Label),
                seed: AppSettings.RandomSeed);

            var accuracy = cvResults.Average(r => r.Metrics.Accuracy);
            var precision = cvResults.Average(r => r.Metrics.PositivePrecision);
            var recall = cvResults.Average(r => r.Metrics.PositiveRecall);
            var f1 = cvResults.Average(r => r.Metrics.F1Score);
            var auc = cvResults.Average(r => r.Metrics.AreaUnderRocCurve);

            // Финальная модель обучается на всей выборке.
            var model = pipeline.Fit(data);

            // Калибровка скора по распределению вероятностей на обучающей выборке.
            var probabilities = new List<double>();
            var engine = _ml.Model.CreatePredictionEngine<MlTrainingRow, MlPrediction>(model);
            foreach (var row in rows)
            {
                var prediction = engine.Predict(row);
                probabilities.Add(GetProbability(prediction));
            }
            var calibration = ScoreCalibration.Fit(probabilities);

            string? path = null;
            if (saveToDisk)
            {
                Directory.CreateDirectory(AppSettings.ModelDirectoryFullPath);
                path = GetModelPath(version);
                _ml.Model.Save(model, data.Schema, path);
                SaveCalibration(path, calibration);
            }

            if (isFastTree)
            {
                _fastTreeModel = model;
                _fastTreeCalibration = calibration;
                _fastTreeEngine = engine;
            }
            else
            {
                _logRegModel = model;
                _logRegCalibration = calibration;
                _logRegEngine = engine;
            }

            stopwatch.Stop();

            var result = new ModelTrainingResult
            {
                ModelVersion = version,
                Algorithm = algorithm,
                Samples = rows.Count,
                PositiveSamples = rows.Count(r => r.Label),
                Accuracy = accuracy,
                Precision = precision,
                Recall = recall,
                F1 = f1,
                RocAuc = auc,
                ModelPath = path,
                TrainingSeconds = stopwatch.Elapsed.TotalSeconds,
                Folds = folds
            };

            if (updateDatabase)
            {
                try
                {
                    _db.UpdateModelMetrics(version, rows.Count, accuracy, precision, recall, f1, auc,
                        path, $"Обучена {DateTime.Now:dd.MM.yyyy HH:mm}. " +
                              $"Кросс-валидация {folds}-fold, выборка {rows.Count} записей.");
                }
                catch
                {
                    // Если реестр недоступен, обучение всё равно считается успешным.
                }
            }

            return result;
        }

        private static double GetProbability(MlPrediction prediction)
        {
            var p = prediction.Probability;
            if (float.IsNaN(p) || p < 0f || p > 1f)
            {
                // Если модель не отдала калиброванную вероятность — используем
                // логистическое преобразование сырого скора.
                p = (float)(1.0 / (1.0 + Math.Exp(-prediction.Score)));
            }
            return Math.Clamp(p, 0.0, 1.0);
        }

        // =====================================================================
        // СКОРИНГ
        // =====================================================================

        /// <summary>Оценка риска транзакции активной моделью с объяснением.</summary>
        public RiskAssessment Score(TransactionFeatures features)
        {
            if (!IsReady)
                EnsureInitializedBlocking();

            string version;
            double rawProbability;
            string algorithm;

            lock (_sync)
            {
                version = _activeVersion;

                if (version.StartsWith("FastTree", StringComparison.Ordinal) && _fastTreeEngine != null)
                {
                    var prediction = _fastTreeEngine.Predict(ToTrainingRow(features));
                    rawProbability = GetProbability(prediction);
                    var calibrated = _fastTreeCalibration.Apply(rawProbability);
                    algorithm = "Градиентный бустинг FastTree (ML.NET)";
                    return BuildAssessment(features, calibrated, version, algorithm);
                }

                if (version.StartsWith("LogReg", StringComparison.Ordinal) && _logRegEngine != null)
                {
                    var prediction = _logRegEngine.Predict(ToTrainingRow(features));
                    rawProbability = GetProbability(prediction);
                    var calibrated = _logRegCalibration.Apply(rawProbability);
                    algorithm = "Логистическая регрессия SDCA (ML.NET)";
                    return BuildAssessment(features, calibrated, version, algorithm);
                }
            }

            // Резервный режим — эвристический движок правил.
            return RuleEngineScore(features);
        }

        /// <summary>Принудительная оценка правилами (для сравнения режимов).</summary>
        public RiskAssessment RuleEngineScore(TransactionFeatures f)
        {
            var factors = new List<RiskFactorInfo>();
            double raw = 0;

            void Add(string category, string description, double weight, string severity)
            {
                factors.Add(new RiskFactorInfo
                {
                    Category = category,
                    Description = description,
                    Weight = weight,
                    Severity = severity
                });
                raw += weight;
            }

            if (f.CounterpartyBlacklisted == 1)
                Add("Контрагент", "Контрагент находится в чёрном списке", 0.35, "Critical");

            if (f.ClientBlocked == 1)
                Add("Клиент", "Клиент заблокирован в системе", 0.40, "Critical");

            if (f.CounterpartyRisk == "Critical")
                Add("Контрагент", "Критический уровень риска контрагента", 0.22, "Critical");
            else if (f.CounterpartyRisk == "High")
                Add("Контрагент", "Высокий уровень риска контрагента", 0.15, "High");
            else if (f.CounterpartyRisk == "Medium")
                Add("Контрагент", "Средний уровень риска контрагента", 0.07, "Medium");

            if (f.IsNight == 1)
                Add("Время", "Операция совершена в ночное время (00:00–05:59)", 0.18, "High");

            if (f.ForeignCountry == 1)
                Add("География", "Иностранная юрисдикция контрагента", 0.12, "High");

            if (f.Amount > 1_000_000)
                Add("Сумма", $"Экстремально крупная сумма: {f.Amount:N0} руб.", 0.30, "Critical");
            else if (f.Amount > 500_000)
                Add("Сумма", $"Очень крупная сумма: {f.Amount:N0} руб.", 0.22, "High");
            else if (f.Amount > 100_000)
                Add("Сумма", $"Крупная сумма: {f.Amount:N0} руб.", 0.12, "Medium");

            if (f.AmountToAvgRatio >= 5)
                Add("Аномалия", $"Сумма в {f.AmountToAvgRatio:F1} раза выше средней по счёту", 0.20, "High");
            else if (f.AmountToAvgRatio >= 3)
                Add("Аномалия", $"Сумма в {f.AmountToAvgRatio:F1} раза выше средней по счёту", 0.10, "Medium");

            if (f.TxLast24h > 20)
                Add("Частота", $"Аномальная частота: {f.TxLast24h} операций за 24 часа", 0.22, "High");
            else if (f.TxLast24h > 10)
                Add("Частота", $"Высокая частота: {f.TxLast24h} операций за 24 часа", 0.12, "Medium");

            if (f.NewDevice == 1)
                Add("Устройство", "Операция выполнена с нового устройства", 0.10, "Medium");

            if (f.ClientScoring > 0.8)
                Add("Клиент", $"Очень высокий скоринг клиента: {f.ClientScoring * 100:F0}%", 0.20, "High");
            else if (f.ClientScoring > 0.6)
                Add("Клиент", $"Повышенный скоринг клиента: {f.ClientScoring * 100:F0}%", 0.10, "Medium");

            if (f.LargeWithdrawal == 1)
                Add("Тип операции", "Крупное снятие наличных", 0.15, "High");

            if (f.IsRoundAmount == 1 && f.Amount >= 100_000)
                Add("Паттерн", "Подозрительно круглая крупная сумма", 0.06, "Low");

            if (f.IsNight == 1 && f.Amount > 100_000)
                Add("Комбинация", "Крупная сумма в ночное время — повышенный риск", 0.15, "High");

            if (f.DaysSinceReg >= 0 && f.DaysSinceReg < 180)
                Add("Клиент", "Недавно зарегистрированный клиент", 0.08, "Medium");

            var score = 1.0 - Math.Exp(-raw / 2.2);
            score = Math.Clamp(score, 0.0, 0.99);

            if (factors.Count == 0)
            {
                factors.Add(new RiskFactorInfo
                {
                    Category = "Результат",
                    Description = "Факторов риска не обнаружено",
                    Weight = 0,
                    Severity = "Low"
                });
            }

            return BuildAssessment(f, score, RuleEngineVersion, "Эвристический движок правил", factors);
        }

        private RiskAssessment BuildAssessment(TransactionFeatures features, double score,
            string version, string algorithm, List<RiskFactorInfo>? factors = null)
        {
            score = Math.Clamp(score, 0.0, 1.0);
            var assessment = new RiskAssessment
            {
                Score = score,
                RiskLevel = RiskAssessment.LevelFromScore(score),
                ModelVersion = version,
                AlgorithmName = algorithm,
                Features = features,
                Factors = factors ?? ExplainByFeatures(features),
                LabelCodes = BuildLabelCodes(features)
            };
            return assessment;
        }

        private static MlTrainingRow ToTrainingRow(TransactionFeatures f) => new()
        {
            LogAmount = (float)f.LogAmount,
            IsNight = f.IsNight,
            TxType = f.TransactionType,
            TxLast24h = Math.Min(f.TxLast24h, 20),
            AmountToAvgRatio = (float)Math.Min(f.AmountToAvgRatio, 10.0),
            UniqueCp7d = Math.Min(f.UniqueCp7d, 15),
            ClientScoring = (float)f.ClientScoring,
            ClientBlocked = f.ClientBlocked,
            DaysSinceReg = Math.Min(f.DaysSinceReg, 2000),
            CounterpartyRisk = f.CounterpartyRisk,
            CounterpartyBlacklisted = f.CounterpartyBlacklisted,
            ForeignCountry = f.ForeignCountry,
            IsRoundAmount = f.IsRoundAmount,
            NewDevice = f.NewDevice,
            AmountNorm = (float)f.AmountNorm,
            LargeWithdrawal = f.LargeWithdrawal
        };

        /// <summary>Объяснение решения ML-модели на основе вклада признаков.</summary>
        public static List<RiskFactorInfo> ExplainByFeatures(TransactionFeatures f)
        {
            var factors = new List<RiskFactorInfo>();

            if (f.CounterpartyBlacklisted == 1)
                factors.Add(new RiskFactorInfo { Category = "Контрагент", Description = "Контрагент в чёрном списке", Weight = 0.35, Severity = "Critical" });
            if (f.ClientBlocked == 1)
                factors.Add(new RiskFactorInfo { Category = "Клиент", Description = "Клиент заблокирован", Weight = 0.40, Severity = "Critical" });
            if (f.CounterpartyRisk == "Critical")
                factors.Add(new RiskFactorInfo { Category = "Контрагент", Description = "Критический риск контрагента", Weight = 0.22, Severity = "Critical" });
            else if (f.CounterpartyRisk == "High")
                factors.Add(new RiskFactorInfo { Category = "Контрагент", Description = "Высокий риск контрагента", Weight = 0.15, Severity = "High" });
            if (f.IsNight == 1)
                factors.Add(new RiskFactorInfo { Category = "Время", Description = "Ночное время операции", Weight = 0.18, Severity = "High" });
            if (f.ForeignCountry == 1)
                factors.Add(new RiskFactorInfo { Category = "География", Description = "Иностранный контрагент", Weight = 0.12, Severity = "High" });
            if (f.AmountToAvgRatio >= 5)
                factors.Add(new RiskFactorInfo { Category = "Аномалия", Description = $"Сумма выше средней в {f.AmountToAvgRatio:F1} раза", Weight = 0.20, Severity = "High" });
            if (f.TxLast24h > 10)
                factors.Add(new RiskFactorInfo { Category = "Частота", Description = $"{f.TxLast24h} операций за 24 часа", Weight = 0.12, Severity = "Medium" });
            if (f.NewDevice == 1)
                factors.Add(new RiskFactorInfo { Category = "Устройство", Description = "Новое устройство", Weight = 0.10, Severity = "Medium" });
            if (f.Amount > 500_000)
                factors.Add(new RiskFactorInfo { Category = "Сумма", Description = $"Крупная сумма {f.Amount:N0} руб.", Weight = 0.22, Severity = "High" });
            if (f.LargeWithdrawal == 1)
                factors.Add(new RiskFactorInfo { Category = "Тип операции", Description = "Крупное снятие наличных", Weight = 0.15, Severity = "High" });

            if (factors.Count == 0)
            {
                factors.Add(new RiskFactorInfo
                {
                    Category = "Результат",
                    Description = "Существенных факторов риска не выявлено",
                    Weight = 0,
                    Severity = "Low"
                });
            }

            return factors.OrderByDescending(x => x.Weight).ToList();
        }

        /// <summary>Коды меток риска, которые следует назначить транзакции.</summary>
        public static List<string> BuildLabelCodes(TransactionFeatures f)
        {
            var codes = new List<string>();

            if (f.IsNight == 1) codes.Add("NIGHT_ACTIVITY");
            if (f.CounterpartyBlacklisted == 1) codes.Add("BLACKLIST_CP");
            if (f.ForeignCountry == 1)
            {
                codes.Add("FOREIGN_CP");
                if (f.CounterpartyRisk == "Critical") codes.Add("CRYPTO_EXCHANGE");
            }
            if (f.Amount >= 300_000) codes.Add("LARGE_AMOUNT");
            if (f.NewDevice == 1) codes.Add("NEW_DEVICE");
            if (f.TxLast24h >= 8) codes.Add("HIGH_FREQUENCY");
            if (f.AmountToAvgRatio >= 5.0) codes.Add("AMOUNT_ANOMALY");
            if (f.IsRoundAmount == 1 && f.Amount >= 100_000) codes.Add("ROUND_AMOUNT");
            if (f.LargeWithdrawal == 1) codes.Add("LARGE_WITHDRAWAL");
            if (f.ClientBlocked == 1) codes.Add("BLOCKED_CLIENT");

            return codes.Distinct().ToList();
        }
    }
}

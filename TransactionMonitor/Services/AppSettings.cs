using System;
using System.IO;
using System.Text.Json;

namespace TransactionMonitor.Services
{
    /// <summary>
    /// Настройки приложения, загружаемые из appsettings.json.
    /// При отсутствии файла или отдельных параметров используются значения
    /// по умолчанию, совпадающие с параметрами развёртывания базы данных.
    /// </summary>
    public static class AppSettings
    {
        public const string DefaultConnectionString =
            @"Server=.\SQLEXPRESS;Database=TransactionMonitoring;Trusted_Connection=True;TrustServerCertificate=True;";

        public static string ConnectionString { get; private set; } = DefaultConnectionString;
        public static string ModelDirectory { get; private set; } = "ML";
        public static int CrossValidationFolds { get; private set; } = 5;
        public static double TestFraction { get; private set; } = 0.2;
        public static int RandomSeed { get; private set; } = 42;
        public static int BenchmarkIterations { get; private set; } = 10;

        public static int FastTreeLeaves { get; private set; } = 24;
        public static int FastTreeTrees { get; private set; } = 120;
        public static int FastTreeMinLeaf { get; private set; } = 5;
        public static double FastTreeLearningRate { get; private set; } = 0.2;

        public static double SdcaL2 { get; private set; } = 0.1;
        public static int SdcaIterations { get; private set; } = 100;

        /// <summary>Абсолютный путь к папке с обученными моделями.</summary>
        public static string ModelDirectoryFullPath =>
            Path.IsPathRooted(ModelDirectory)
                ? ModelDirectory
                : Path.Combine(AppContext.BaseDirectory, ModelDirectory);

        /// <summary>
        /// Корневая папка решения (та, что содержит каталог Database).
        /// Ищется подъёмом по дереву каталогов от папки сборки.
        /// </summary>
        public static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 8 && directory != null; i++, directory = directory.Parent)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, "Database")))
                    return directory.FullName;
            }
            return AppContext.BaseDirectory;
        }

        static AppSettings()
        {
            Reload();
        }

        public static void Reload()
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
                if (!File.Exists(path))
                    return;

                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;

                if (root.TryGetProperty("ConnectionStrings", out var cs) &&
                    cs.TryGetProperty("TransactionMonitor", out var csValue) &&
                    !string.IsNullOrWhiteSpace(csValue.GetString()))
                {
                    ConnectionString = csValue.GetString()!;
                }

                if (root.TryGetProperty("MachineLearning", out var ml))
                {
                    ModelDirectory = ReadString(ml, "ModelDirectory", ModelDirectory);
                    TestFraction = ReadDouble(ml, "TestFraction", TestFraction);
                    CrossValidationFolds = ReadInt(ml, "CrossValidationFolds", CrossValidationFolds);
                    RandomSeed = ReadInt(ml, "RandomSeed", RandomSeed);

                    if (ml.TryGetProperty("FastTree", out var ft))
                    {
                        FastTreeLeaves = ReadInt(ft, "NumberOfLeaves", FastTreeLeaves);
                        FastTreeTrees = ReadInt(ft, "NumberOfTrees", FastTreeTrees);
                        FastTreeMinLeaf = ReadInt(ft, "MinimumExampleCountPerLeaf", FastTreeMinLeaf);
                        FastTreeLearningRate = ReadDouble(ft, "LearningRate", FastTreeLearningRate);
                    }

                    if (ml.TryGetProperty("SdcaLogisticRegression", out var sdca))
                    {
                        SdcaL2 = ReadDouble(sdca, "L2Regularization", SdcaL2);
                        SdcaIterations = ReadInt(sdca, "MaximumNumberOfIterations", SdcaIterations);
                    }
                }

                if (root.TryGetProperty("Application", out var app))
                {
                    BenchmarkIterations = ReadInt(app, "BenchmarkIterations", BenchmarkIterations);
                }
            }
            catch
            {
                // При повреждении конфигурации используем значения по умолчанию,
                // чтобы приложение осталось работоспособным.
            }
        }

        private static string ReadString(JsonElement e, string name, string fallback) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? fallback
                : fallback;

        private static int ReadInt(JsonElement e, string name, int fallback) =>
            e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : fallback;

        private static double ReadDouble(JsonElement e, string name, double fallback) =>
            e.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : fallback;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using TransactionMonitor.Models;

namespace TransactionMonitor.Services
{
    /// <summary>
    /// Автоматическая самопроверка ключевой логики приложения:
    /// аутентификация по БД, матрица прав, ML-скоринг, журнал аудита.
    /// Запускается ключом --selftest и сохраняет отчёт в JSON.
    /// </summary>
    public sealed class SelfTestRunner
    {
        private readonly DatabaseService _db = new();
        private readonly List<object> _results = new();

        public async Task<int> RunAsync(string outputPath)
        {
            Console.WriteLine("==============================================================");
            Console.WriteLine("  САМОПРОВЕРКА TRANSACTIONMONITOR");
            Console.WriteLine("==============================================================");

            var failures = 0;

            void Check(string name, bool ok, string detail = "")
            {
                if (!ok) failures++;
                _results.Add(new { Test = name, Passed = ok, Detail = detail });
                Console.WriteLine($"  [{(ok ? "OK" : "FAIL")}] {name}" +
                                  (string.IsNullOrEmpty(detail) ? "" : $" — {detail}"));
            }

            // --- 1. Аутентификация ---
            var adminLogin = SessionService.Login("admin", "admin123");
            Check("Вход admin/admin123", adminLogin.Status == LoginStatus.Success &&
                                         adminLogin.User?.Role == UserRole.Admin,
                adminLogin.Status.ToString());

            var adminRights = new
            {
                SessionService.CanAdminister,
                SessionService.CanManageDictionaries,
                SessionService.CanReviewRisks,
                SessionService.CanExport,
                SessionService.CanDelete,
                SessionService.CanCreateTransaction
            };
            Check("Права администратора: полный доступ",
                adminRights.CanAdminister && adminRights.CanManageDictionaries &&
                adminRights.CanReviewRisks && adminRights.CanExport &&
                adminRights.CanDelete && adminRights.CanCreateTransaction);

            var badLogin = SessionService.Login("admin", "wrong-password");
            Check("Неверный пароль отклонён",
                badLogin.Status == LoginStatus.InvalidCredentials, badLogin.Status.ToString());

            var blockedLogin = SessionService.Login("operator2", "operator789");
            Check("Заблокированная учётная запись отклонена",
                blockedLogin.Status == LoginStatus.Blocked, blockedLogin.Status.ToString());

            var unknownLogin = SessionService.Login("no_such_user", "x");
            Check("Несуществующий пользователь отклонён",
                unknownLogin.Status == LoginStatus.InvalidCredentials, unknownLogin.Status.ToString());

            // --- 2. Роли ---
            var operatorLogin = SessionService.Login("operator", "operator123");
            Check("Вход operator/operator123", operatorLogin.Status == LoginStatus.Success);
            Check("Оператор может регистрировать транзакции",
                SessionService.CanCreateTransaction);
            Check("Оператор не может администрировать", !SessionService.CanAdminister);
            Check("Оператор не может экспортировать отчёты", !SessionService.CanExport);
            Check("Оператор не может проверять риски", !SessionService.CanReviewRisks);
            Check("Оператор не может управлять справочниками",
                !SessionService.CanManageDictionaries);

            var analystLogin = SessionService.Login("analyst", "analyst123");
            Check("Вход analyst/analyst123", analystLogin.Status == LoginStatus.Success);
            Check("Аналитик может проверять риски", SessionService.CanReviewRisks);
            Check("Аналитик может экспортировать отчёты", SessionService.CanExport);
            Check("Аналитик не может администрировать", !SessionService.CanAdminister);

            // --- 3. Аудит неудачных входов ---
            var audit = _db.GetAuditLog(null, null, 500);
            Check("Журнал содержит USER_LOGIN_FAILED",
                audit.Any(a => a.ActionType == "USER_LOGIN_FAILED"));
            Check("Журнал содержит USER_LOGIN_BLOCKED",
                audit.Any(a => a.ActionType == "USER_LOGIN_BLOCKED"));

            // --- 4. ML-модель ---
            await MlRiskService.Instance.EnsureInitializedAsync();

            var lowFeatures = new TransactionFeatures
            {
                Amount = 1_200m,
                LogAmount = Math.Log(1.0 + 1200),
                Hour = 14,
                IsNight = 0,
                TransactionType = "Payment",
                TxLast24h = 1,
                AmountToAvgRatio = 0.8,
                UniqueCp7d = 1,
                ClientScoring = 0.10,
                ClientBlocked = 0,
                DaysSinceReg = 800,
                CounterpartyRisk = "Low",
                CounterpartyBlacklisted = 0,
                ForeignCountry = 0,
                IsRoundAmount = 0,
                NewDevice = 0
            };

            var highFeatures = new TransactionFeatures
            {
                Amount = 850_000m,
                LogAmount = Math.Log(1.0 + 850_000),
                Hour = 2,
                IsNight = 1,
                TransactionType = "Payment",
                TxLast24h = 14,
                AmountToAvgRatio = 8.5,
                UniqueCp7d = 6,
                ClientScoring = 0.85,
                ClientBlocked = 1,
                DaysSinceReg = 120,
                CounterpartyRisk = "Critical",
                CounterpartyBlacklisted = 1,
                ForeignCountry = 1,
                IsRoundAmount = 1,
                NewDevice = 1
            };

            var lowScore = MlRiskService.Instance.Score(lowFeatures);
            var highScore = MlRiskService.Instance.Score(highFeatures);

            Check("ML-скор в диапазоне [0;1]",
                lowScore.Score is >= 0 and <= 1 && highScore.Score is >= 0 and <= 1,
                $"{lowScore.Score:F4} / {highScore.Score:F4}");
            Check("Низкорисковая операция оценена ниже высокорисковой",
                lowScore.Score < highScore.Score,
                $"{lowScore.Score:F4} < {highScore.Score:F4}");
            Check("Уровень риска соответствует порогам БД",
                lowScore.RiskLevel == RiskAssessment.LevelFromScore(lowScore.Score) &&
                highScore.RiskLevel == RiskAssessment.LevelFromScore(highScore.Score));
            Check("Модель объясняет решение (факторы риска)",
                highScore.Factors.Count > 0);
            Check("Модель формирует метки риска",
                highScore.LabelCodes.Count > 0,
                string.Join(",", highScore.LabelCodes));
            Check("Активная модель — FastTree_MLNet_v1.0",
                MlRiskService.Instance.ActiveVersion == MlRiskService.FastTreeVersion,
                MlRiskService.Instance.ActiveVersion);

            // --- 5. Реестр моделей ---
            var models = _db.GetMlModels();
            Check("В реестре три модели", models.Count == 3, models.Count.ToString());
            Check("Ровно одна активная модель", models.Count(m => m.IsActive) == 1);
            Check("Метрики моделей заполнены",
                models.All(m => m.RocAuc > 0 && m.Accuracy > 0));

            // --- 6. Целостность БД ---
            var stats = _db.GetDashboardStats();
            Check("Количество транзакций — 450", stats.TotalTransactions == 450,
                stats.TotalTransactions.ToString());
            Check("Количество оценок риска — 450", stats.ScoredTransactions == 450,
                stats.ScoredTransactions.ToString());
            Check("Непроверенных High/Critical — 8", stats.UnreviewedHighRisk == 8,
                stats.UnreviewedHighRisk.ToString());

            // --- Итог ---
            var report = new
            {
                GeneratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Total = _results.Count,
                Passed = _results.Count - failures,
                Failed = failures,
                ActiveModel = MlRiskService.Instance.ActiveVersion,
                ActiveAlgorithm = MlRiskService.Instance.ActiveAlgorithm,
                Models = models.Select(m => new
                {
                    m.ModelVersion,
                    m.AlgorithmName,
                    m.TrainingSamplesCount,
                    Accuracy = Math.Round(m.Accuracy, 4),
                    Precision = Math.Round(m.PrecisionScore, 4),
                    Recall = Math.Round(m.RecallScore, 4),
                    F1 = Math.Round(m.F1Score, 4),
                    RocAuc = Math.Round(m.RocAuc, 4),
                    m.IsActive
                }),
                Results = _results
            };

            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            await File.WriteAllTextAsync(outputPath, json, new System.Text.UTF8Encoding(true));

            Console.WriteLine($"\nИТОГО: {report.Passed} из {report.Total} проверок пройдено.");
            Console.WriteLine($"Отчёт: {outputPath}");
            return failures == 0 ? 0 : 1;
        }
    }
}

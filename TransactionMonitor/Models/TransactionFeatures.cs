using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace TransactionMonitor.Models
{
    /// <summary>
    /// Признаки транзакции — ровно тот же набор из 16 полей, что хранится
    /// в dbo.RiskScores.FeatureVectorJSON и рассчитывается в seed_database.py.
    /// Целевая переменная (IsFraud) и риск-скор в признаки не входят.
    /// </summary>
    public class TransactionFeatures
    {
        public decimal Amount { get; set; }
        public double LogAmount { get; set; }
        public int Hour { get; set; }
        public int IsNight { get; set; }
        public string TransactionType { get; set; } = "Payment";
        public int TxLast24h { get; set; }
        public double AmountToAvgRatio { get; set; }
        public int UniqueCp7d { get; set; }
        public double ClientScoring { get; set; }
        public int ClientBlocked { get; set; }
        public int DaysSinceReg { get; set; }
        public string CounterpartyRisk { get; set; } = "None";
        public int CounterpartyBlacklisted { get; set; }
        public int ForeignCountry { get; set; }
        public int IsRoundAmount { get; set; }
        public int NewDevice { get; set; }

        // Производные признаки для ML-модели (в JSON не сохраняются)
        public double AmountNorm => (double)Math.Min(Amount, 1_000_000m) / 1_000_000.0;
        public int LargeWithdrawal =>
            TransactionType == "Withdrawal" && Amount > 100_000m ? 1 : 0;

        /// <summary>Сериализация в JSON в том же формате, что и в БД.</summary>
        public string ToJson()
        {
            var payload = new Dictionary<string, object>
            {
                ["amount"] = Math.Round((double)Amount, 2),
                ["log_amount"] = Math.Round(LogAmount, 4),
                ["hour"] = Hour,
                ["is_night"] = IsNight,
                ["tx_type"] = TransactionType,
                ["tx_last_24h"] = TxLast24h,
                ["amount_to_avg_ratio"] = Math.Round(AmountToAvgRatio, 4),
                ["unique_cp_7d"] = UniqueCp7d,
                ["client_scoring"] = Math.Round(ClientScoring, 4),
                ["client_blocked"] = ClientBlocked,
                ["days_since_reg"] = DaysSinceReg,
                ["counterparty_risk"] = CounterpartyRisk,
                ["counterparty_blacklisted"] = CounterpartyBlacklisted,
                ["foreign_country"] = ForeignCountry,
                ["is_round_amount"] = IsRoundAmount,
                ["new_device"] = NewDevice
            };
            return JsonSerializer.Serialize(payload);
        }

        /// <summary>Разбор FeatureVectorJSON из базы данных.</summary>
        public static TransactionFeatures FromJson(string? json)
        {
            var f = new TransactionFeatures();
            if (string.IsNullOrWhiteSpace(json))
                return f;

            try
            {
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;

                f.Amount = GetDecimal(r, "amount");
                f.LogAmount = GetDouble(r, "log_amount");
                f.Hour = GetInt(r, "hour");
                f.IsNight = GetInt(r, "is_night");
                f.TransactionType = GetString(r, "tx_type", "Payment");
                f.TxLast24h = GetInt(r, "tx_last_24h");
                f.AmountToAvgRatio = GetDouble(r, "amount_to_avg_ratio");
                f.UniqueCp7d = GetInt(r, "unique_cp_7d");
                f.ClientScoring = GetDouble(r, "client_scoring");
                f.ClientBlocked = GetInt(r, "client_blocked");
                f.DaysSinceReg = GetInt(r, "days_since_reg");
                f.CounterpartyRisk = GetString(r, "counterparty_risk", "None");
                f.CounterpartyBlacklisted = GetInt(r, "counterparty_blacklisted");
                f.ForeignCountry = GetInt(r, "foreign_country");
                f.IsRoundAmount = GetInt(r, "is_round_amount");
                f.NewDevice = GetInt(r, "new_device");
            }
            catch (JsonException)
            {
                // Повреждённый JSON — возвращаем значения по умолчанию.
            }

            return f;
        }

        private static double GetDouble(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return 0;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
            if (v.ValueKind == JsonValueKind.String &&
                double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
                return s;
            return 0;
        }

        private static int GetInt(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return 0;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
            if (v.ValueKind == JsonValueKind.True) return 1;
            if (v.ValueKind == JsonValueKind.False) return 0;
            if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var s)) return s;
            return 0;
        }

        private static decimal GetDecimal(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return 0m;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return d;
            if (v.ValueKind == JsonValueKind.String &&
                decimal.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
                return s;
            return 0m;
        }

        private static string GetString(JsonElement e, string name, string fallback)
        {
            if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString() ?? fallback;
            return fallback;
        }
    }

    /// <summary>Человекочитаемый фактор риска.</summary>
    public class RiskFactorInfo
    {
        public string Category { get; set; } = "";
        public string Description { get; set; } = "";
        public double Weight { get; set; }
        public string Severity { get; set; } = "Low";

        public string Display => $"[{Severity}] {Category}: {Description} (+{Weight:F2})";
    }

    /// <summary>Результат оценки риска: скор, уровень, объяснение и метки.</summary>
    public class RiskAssessment
    {
        public double Score { get; set; }
        public string RiskLevel { get; set; } = "Low";
        public string ModelVersion { get; set; } = "";
        public string AlgorithmName { get; set; } = "";
        public List<RiskFactorInfo> Factors { get; set; } = new();
        public List<string> LabelCodes { get; set; } = new();
        public TransactionFeatures Features { get; set; } = new();

        public string LevelDisplay => RiskLevel switch
        {
            "Low" => "Низкий",
            "Medium" => "Средний",
            "High" => "Высокий",
            "Critical" => "Критический",
            _ => RiskLevel
        };

        public string Recommendation => RiskLevel switch
        {
            "Low" => "Рекомендация: операция безопасна, проводится автоматически.",
            "Medium" => "Рекомендация: операция требует наблюдения, проводится автоматически.",
            "High" => "Рекомендация: высокий риск, операция направляется на проверку аналитику.",
            "Critical" => "Рекомендация: критический риск, операция отклоняется автоматически.",
            _ => ""
        };

        /// <summary>Уровень риска по порогам, принятым в БД (CK_RiskScores_LevelMatchesScore).</summary>
        public static string LevelFromScore(double score) => score switch
        {
            < 0.25 => "Low",
            < 0.50 => "Medium",
            < 0.75 => "High",
            _ => "Critical"
        };
    }
}

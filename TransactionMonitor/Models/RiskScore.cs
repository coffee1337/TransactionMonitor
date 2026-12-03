using System;

namespace TransactionMonitor.Models
{
    /// <summary>Строка списка оценок риска.</summary>
    public class RiskScore
    {
        public int ScoreID { get; set; }
        public int TransactionID { get; set; }
        public string? SenderName { get; set; }
        public double Score { get; set; }
        public string? RiskLevel { get; set; }
        public string? ModelVersion { get; set; }
        public DateTime ScoredAt { get; set; }
        public bool IsFraud { get; set; }
        public bool ReviewedByAnalyst { get; set; }
        public string? AnalystComment { get; set; }
        public string? ReviewedByName { get; set; }
        public DateTime? ReviewedAt { get; set; }

        public string IdText => $"#{ScoreID}";
        public string TxIdText => $"#{TransactionID}";
        public string ScoreFormatted => $"{Score * 100:F1}%";
        public double ScoreValue => Score * 100;
        public string DateFormatted => ScoredAt.ToString("dd.MM.yyyy HH:mm");
        public string FraudText => IsFraud ? "Да" : "Нет";
        public string ReviewedText => ReviewedByAnalyst ? "Да" : "Нет";
    }
}

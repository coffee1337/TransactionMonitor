using System;

namespace TransactionMonitor.Models
{
    /// <summary>Элемент панели уведомлений (dbo.vw_HighRiskAlerts).</summary>
    public class AlertItem
    {
        public int ScoreID { get; set; }
        public int TransactionID { get; set; }
        public DateTime TransactionDate { get; set; }
        public decimal Amount { get; set; }
        public string? TransactionType { get; set; }
        public string? Status { get; set; }
        public string? SenderClientName { get; set; }
        public string? SenderPhone { get; set; }
        public string? SenderAccountNumber { get; set; }
        public string? CounterpartyName { get; set; }
        public string? CounterpartyCountry { get; set; }
        public bool? CounterpartyIsBlacklisted { get; set; }
        public double RiskScore { get; set; }
        public string? RiskLevel { get; set; }
        public string? ModelVersion { get; set; }
        public DateTime ScoredAt { get; set; }
        public int HoursInQueue { get; set; }
    }
}

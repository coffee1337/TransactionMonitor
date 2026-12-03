using System;

namespace TransactionMonitor.Models
{
    /// <summary>Клиент банка (dbo.Clients + сводка dbo.vw_ClientRiskSummary).</summary>
    public class Client
    {
        public int ClientID { get; set; }
        public string? FullName { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? PassportSeries { get; set; }
        public string? PassportNumber { get; set; }
        public DateTime DateOfBirth { get; set; }
        public DateTime RegistrationDate { get; set; }
        public bool IsBlocked { get; set; }
        public double ScoringScore { get; set; }

        // Сводные показатели (vw_ClientRiskSummary)
        public int AccountsCount { get; set; }
        public decimal TotalBalance { get; set; }
        public int TransactionsCount { get; set; }
        public decimal TotalTransactionsAmount { get; set; }
        public double AvgRiskScore { get; set; }
        public int FraudCount { get; set; }
        public int UnreviewedHighRiskCount { get; set; }

        public string PassportDisplay => $"{PassportSeries} {PassportNumber}";
        public string ScoringFormatted => $"{ScoringScore * 100:F0}%";
        public string StatusDisplay => IsBlocked ? "Заблокирован" : "Активен";
        public string BirthDateFormatted => DateOfBirth.ToString("dd.MM.yyyy");
        public string RegistrationFormatted => RegistrationDate.ToString("dd.MM.yyyy");
    }
}

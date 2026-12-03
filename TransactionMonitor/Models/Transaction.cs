using System;

namespace TransactionMonitor.Models
{
    /// <summary>
    /// Транзакция в объёме представления dbo.vw_TransactionFullDetails:
    /// содержит данные отправителя и получателя, контрагента, оценку риска
    /// и агрегированную строку меток.
    /// </summary>
    public class Transaction
    {
        public int TransactionID { get; set; }
        public DateTime TransactionDate { get; set; }
        public string? TransactionType { get; set; }
        public string? Status { get; set; }
        public decimal Amount { get; set; }
        public string? Description { get; set; }
        public string? IPAddress { get; set; }
        public string? DeviceID { get; set; }

        // Отправитель
        public int SenderAccountID { get; set; }
        public string? SenderAccountNumber { get; set; }
        public int SenderClientID { get; set; }
        public string? SenderName { get; set; }

        // Получатель (только для Transfer)
        public int? ReceiverAccountID { get; set; }
        public string? ReceiverAccountNumber { get; set; }
        public string? ReceiverClientName { get; set; }

        // Контрагент (только для Payment)
        public int? CounterpartyID { get; set; }
        public string? CounterpartyName { get; set; }
        public string? CounterpartyCountry { get; set; }
        public string? CounterpartyRiskLevel { get; set; }
        public bool? CounterpartyIsBlacklisted { get; set; }

        // Оценка риска
        public int? ScoreID { get; set; }
        public double? RiskScore { get; set; }
        public string? RiskLevel { get; set; }
        public string? ModelVersion { get; set; }
        public bool? IsFraud { get; set; }
        public bool? ReviewedByAnalyst { get; set; }
        public string? ReviewedByAnalystName { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string? AnalystComment { get; set; }
        public DateTime? ScoredAt { get; set; }
        public string? RiskLabelsList { get; set; }

        public string AmountFormatted => Amount.ToString("N2") + " ₽";
        public string DateFormatted => TransactionDate.ToString("dd.MM.yyyy HH:mm");

        /// <summary>Описание второй стороны операции для списка.</summary>
        public string CounterpartyDisplay => TransactionType switch
        {
            "Transfer" => ReceiverClientName ?? "—",
            "Payment" => CounterpartyName ?? "—",
            _ => "—"
        };
    }
}

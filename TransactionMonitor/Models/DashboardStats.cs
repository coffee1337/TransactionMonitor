namespace TransactionMonitor.Models
{
    /// <summary>Показатели дашборда из представления dbo.vw_DashboardMetrics.</summary>
    public class DashboardStats
    {
        public int TotalClients { get; set; }
        public int BlockedClients { get; set; }
        public int TotalAccounts { get; set; }
        public int ActiveAccounts { get; set; }
        public int FrozenAccounts { get; set; }
        public decimal TotalBalance { get; set; }
        public int TotalCounterparties { get; set; }
        public int BlacklistedCounterparties { get; set; }
        public int TotalTransactions { get; set; }
        public decimal CompletedAmount { get; set; }
        public int PendingTransactions { get; set; }
        public int RejectedTransactions { get; set; }
        public int CancelledTransactions { get; set; }
        public int ScoredTransactions { get; set; }
        public double AvgRiskScore { get; set; }
        public int FraudCount { get; set; }
        public int UnreviewedHighRisk { get; set; }
        public int ReviewedCount { get; set; }
        public int AuditEvents { get; set; }
    }
}

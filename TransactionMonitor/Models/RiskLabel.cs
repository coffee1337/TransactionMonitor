namespace TransactionMonitor.Models
{
    /// <summary>Метка риска из справочника dbo.RiskLabels.</summary>
    public class RiskLabel
    {
        public int LabelID { get; set; }
        public string? LabelCode { get; set; }
        public string? LabelName { get; set; }
        public string? Description { get; set; }
        public string? Severity { get; set; }

        public string SeverityDisplay => Severity switch
        {
            "Low" => "Низкая",
            "Medium" => "Средняя",
            "High" => "Высокая",
            "Critical" => "Критическая",
            _ => Severity ?? ""
        };
    }
}

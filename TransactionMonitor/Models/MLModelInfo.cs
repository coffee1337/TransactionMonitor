using System;

namespace TransactionMonitor.Models
{
    /// <summary>Запись реестра моделей машинного обучения (dbo.MLModels).</summary>
    public class MLModelInfo
    {
        public int ModelID { get; set; }
        public string ModelVersion { get; set; } = "";
        public string AlgorithmName { get; set; } = "";
        public DateTime TrainedAt { get; set; }
        public int TrainingSamplesCount { get; set; }
        public double Accuracy { get; set; }
        public double PrecisionScore { get; set; }
        public double RecallScore { get; set; }
        public double F1Score { get; set; }
        public double RocAuc { get; set; }
        public string? ModelFilePath { get; set; }
        public bool IsActive { get; set; }
        public string? Notes { get; set; }

        public string StatusText => IsActive ? "Активна" : "Архив";
        public string TrainedAtFormatted => TrainedAt.ToString("dd.MM.yyyy HH:mm");
        public string AccuracyText => Accuracy.ToString("P1");
        public string PrecisionText => PrecisionScore.ToString("P1");
        public string RecallText => RecallScore.ToString("P1");
        public string F1Text => F1Score.ToString("P1");
        public string RocAucText => RocAuc.ToString("P4");
        public string SamplesText => TrainingSamplesCount.ToString("N0");
    }
}

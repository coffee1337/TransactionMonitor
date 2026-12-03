using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using TransactionMonitor.Models;

namespace TransactionMonitor.Services
{
    /// <summary>Запись журнала аудита (dbo.AuditLog).</summary>
    public class AuditLogEntry
    {
        public int LogID { get; set; }
        public int? UserID { get; set; }
        public string Username { get; set; } = "";
        public string ActionType { get; set; } = "";
        public string? EntityName { get; set; }
        public int? EntityID { get; set; }
        public string? Details { get; set; }
        public DateTime CreatedAt { get; set; }

        public string CreatedAtFormatted => CreatedAt.ToString("dd.MM.yyyy HH:mm:ss");
        public string EntityDisplay => EntityName == null ? "—" : $"{EntityName}#{EntityID}";
    }

    /// <summary>Подробная карточка оценки риска с признаками модели.</summary>
    public class RiskScoreDetail
    {
        public int ScoreID { get; set; }
        public int TransactionID { get; set; }
        public double Score { get; set; }
        public string RiskLevel { get; set; } = "";
        public string ModelVersion { get; set; } = "";
        public DateTime ScoredAt { get; set; }
        public bool IsFraud { get; set; }
        public bool ReviewedByAnalyst { get; set; }
        public string? ReviewedByName { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string? AnalystComment { get; set; }
        public string? FeatureVectorJson { get; set; }
        public Transaction Transaction { get; set; } = new();
        public string? RiskLabelsList { get; set; }
    }

    /// <summary>
    /// Доступ к базе данных TransactionMonitoring.
    /// Чтение выполняется через представления, запись — через хранимые процедуры
    /// и параметризованные команды. Экземпляр не хранит состояния подключения.
    /// </summary>
    public class DatabaseService
    {
        private readonly string _connectionString;

        public DatabaseService()
        {
            _connectionString = AppSettings.ConnectionString;
        }

        public DatabaseService(string connectionString)
        {
            _connectionString = connectionString;
        }

        public string ConnectionString => _connectionString;

        private SqlConnection CreateConnection() => new(_connectionString);

        private SqlConnection OpenConnection()
        {
            var connection = CreateConnection();
            connection.Open();
            return connection;
        }

        /// <summary>Проверка доступности базы данных.</summary>
        public bool TestConnection(out string? error)
        {
            try
            {
                using var connection = OpenConnection();
                using var cmd = new SqlCommand("SELECT 1", connection);
                cmd.ExecuteScalar();
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // =====================================================================
        // АУТЕНТИФИКАЦИЯ И ПОЛЬЗОВАТЕЛИ
        // =====================================================================

        /// <summary>Хэш пароля: SHA256(UTF8(salt + ":" + password)) в нижнем регистре hex.</summary>
        public static string ComputePasswordHash(string salt, string password)
        {
            var bytes = Encoding.UTF8.GetBytes($"{salt}:{password}");
            return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }

        /// <summary>Генерация 32-символьной hex-соли.</summary>
        public static string GenerateSalt()
        {
            var bytes = RandomNumberGenerator.GetBytes(16);
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        /// <summary>
        /// Проверка учётных данных по таблице dbo.Users.
        /// Возвращает пользователя либо null; причина отказа — в resultCode:
        /// NOT_FOUND, BAD_PASSWORD, BLOCKED.
        /// </summary>
        public User? Authenticate(string username, string password, out string resultCode)
        {
            resultCode = "NOT_FOUND";

            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT UserID, Username, PasswordSalt, PasswordHash, FullName, Role, Email, IsActive
                FROM dbo.Users
                WHERE Username = @username;", connection);
            cmd.Parameters.Add("@username", SqlDbType.NVarChar, 50).Value = username;

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;

            var user = new User
            {
                UserID = reader.GetInt32(0),
                Username = reader.GetString(1),
                FullName = reader.GetString(4),
                Role = User.ParseRole(reader.GetString(5)),
                Email = reader.IsDBNull(6) ? null : reader.GetString(6),
                IsActive = reader.GetBoolean(7)
            };

            var salt = reader.GetString(2);
            var expectedHash = reader.GetString(3);
            reader.Close();

            if (!string.Equals(ComputePasswordHash(salt, password), expectedHash,
                               StringComparison.OrdinalIgnoreCase))
            {
                resultCode = "BAD_PASSWORD";
                return null;
            }

            if (!user.IsActive)
            {
                resultCode = "BLOCKED";
                return null;
            }

            resultCode = "OK";
            return user;
        }

        public void UpdateLastLogin(int userId)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(
                "UPDATE dbo.Users SET LastLoginAt = GETDATE() WHERE UserID = @id;", connection);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = userId;
            cmd.ExecuteNonQuery();
        }

        public List<User> GetUsers()
        {
            var list = new List<User>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT UserID, Username, FullName, Role, Email, IsActive
                FROM dbo.Users ORDER BY UserID;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new User
                {
                    UserID = reader.GetInt32(0),
                    Username = reader.GetString(1),
                    FullName = reader.GetString(2),
                    Role = User.ParseRole(reader.GetString(3)),
                    Email = reader.IsDBNull(4) ? null : reader.GetString(4),
                    IsActive = reader.GetBoolean(5)
                });
            }
            return list;
        }

        public int CreateUser(string username, string password, string fullName,
                              string role, string? email)
        {
            var salt = GenerateSalt();
            var hash = ComputePasswordHash(salt, password);

            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                INSERT INTO dbo.Users (Username, PasswordSalt, PasswordHash, FullName, Role, Email)
                VALUES (@username, @salt, @hash, @fullName, @role, @email);
                SELECT CAST(SCOPE_IDENTITY() AS INT);", connection);
            cmd.Parameters.Add("@username", SqlDbType.NVarChar, 50).Value = username;
            cmd.Parameters.Add("@salt", SqlDbType.NVarChar, 64).Value = salt;
            cmd.Parameters.Add("@hash", SqlDbType.NVarChar, 64).Value = hash;
            cmd.Parameters.Add("@fullName", SqlDbType.NVarChar, 150).Value = fullName;
            cmd.Parameters.Add("@role", SqlDbType.NVarChar, 20).Value = role;
            cmd.Parameters.Add("@email", SqlDbType.NVarChar, 100).Value =
                (object?)email ?? DBNull.Value;

            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        public void UpdateUserRole(int userId, string role)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(
                "UPDATE dbo.Users SET Role = @role WHERE UserID = @id;", connection);
            cmd.Parameters.Add("@role", SqlDbType.NVarChar, 20).Value = role;
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = userId;
            cmd.ExecuteNonQuery();
        }

        public void SetUserActive(int userId, bool isActive)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(
                "UPDATE dbo.Users SET IsActive = @active WHERE UserID = @id;", connection);
            cmd.Parameters.Add("@active", SqlDbType.Bit).Value = isActive;
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = userId;
            cmd.ExecuteNonQuery();
        }

        // =====================================================================
        // ЖУРНАЛ АУДИТА
        // =====================================================================

        public void LogAudit(int? userId, string username, string actionType,
                             string? entityName = null, int? entityId = null,
                             string? details = null)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand("dbo.sp_LogAuditEvent", connection)
            {
                CommandType = CommandType.StoredProcedure
            };
            cmd.Parameters.Add("@UserID", SqlDbType.Int).Value = (object?)userId ?? DBNull.Value;
            cmd.Parameters.Add("@Username", SqlDbType.NVarChar, 50).Value = username;
            cmd.Parameters.Add("@ActionType", SqlDbType.NVarChar, 50).Value = actionType;
            cmd.Parameters.Add("@EntityName", SqlDbType.NVarChar, 50).Value =
                (object?)entityName ?? DBNull.Value;
            cmd.Parameters.Add("@EntityID", SqlDbType.Int).Value = (object?)entityId ?? DBNull.Value;
            cmd.Parameters.Add("@Details", SqlDbType.NVarChar, 500).Value =
                (object?)details ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }

        public List<AuditLogEntry> GetAuditLog(string? search, string? actionType, int limit = 300)
        {
            var list = new List<AuditLogEntry>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT TOP (@limit) LogID, UserID, Username, ActionType, EntityName,
                       EntityID, Details, CreatedAt
                FROM dbo.AuditLog
                WHERE (@actionType IS NULL OR ActionType = @actionType)
                  AND (@search IS NULL
                       OR Username LIKE @pattern
                       OR Details LIKE @pattern
                       OR ActionType LIKE @pattern
                       OR EntityName LIKE @pattern)
                ORDER BY CreatedAt DESC, LogID DESC;", connection);
            cmd.Parameters.Add("@limit", SqlDbType.Int).Value = limit;
            cmd.Parameters.Add("@actionType", SqlDbType.NVarChar, 50).Value =
                (object?)actionType ?? DBNull.Value;
            cmd.Parameters.Add("@search", SqlDbType.NVarChar, 200).Value =
                (object?)search ?? DBNull.Value;
            cmd.Parameters.Add("@pattern", SqlDbType.NVarChar, 210).Value =
                (object?)("%" + search + "%") ?? DBNull.Value;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AuditLogEntry
                {
                    LogID = reader.GetInt32(0),
                    UserID = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                    Username = reader.GetString(2),
                    ActionType = reader.GetString(3),
                    EntityName = reader.IsDBNull(4) ? null : reader.GetString(4),
                    EntityID = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                    Details = reader.IsDBNull(6) ? null : reader.GetString(6),
                    CreatedAt = reader.GetDateTime(7)
                });
            }
            return list;
        }

        public List<string> GetAuditActionTypes()
        {
            var list = new List<string>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(
                "SELECT DISTINCT ActionType FROM dbo.AuditLog ORDER BY ActionType;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(reader.GetString(0));
            return list;
        }

        // =====================================================================
        // ДАШБОРД
        // =====================================================================

        public DashboardStats GetDashboardStats()
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT TotalClients, BlockedClients, TotalAccounts, ActiveAccounts,
                       FrozenAccounts, TotalBalance, TotalCounterparties,
                       BlacklistedCounterparties, TotalTransactions, CompletedAmount,
                       PendingTransactions, RejectedTransactions, CancelledTransactions,
                       ScoredTransactions, AvgRiskScore, FraudCount, UnreviewedHighRisk,
                       ReviewedCount, AuditEvents
                FROM dbo.vw_DashboardMetrics;", connection);

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return new DashboardStats();

            return new DashboardStats
            {
                TotalClients = reader.GetInt32(0),
                BlockedClients = reader.GetInt32(1),
                TotalAccounts = reader.GetInt32(2),
                ActiveAccounts = reader.GetInt32(3),
                FrozenAccounts = reader.GetInt32(4),
                TotalBalance = reader.GetDecimal(5),
                TotalCounterparties = reader.GetInt32(6),
                BlacklistedCounterparties = reader.GetInt32(7),
                TotalTransactions = reader.GetInt32(8),
                CompletedAmount = reader.GetDecimal(9),
                PendingTransactions = reader.GetInt32(10),
                RejectedTransactions = reader.GetInt32(11),
                CancelledTransactions = reader.GetInt32(12),
                ScoredTransactions = reader.GetInt32(13),
                AvgRiskScore = reader.GetDouble(14),
                FraudCount = reader.GetInt32(15),
                UnreviewedHighRisk = reader.GetInt32(16),
                ReviewedCount = reader.GetInt32(17),
                AuditEvents = reader.GetInt32(18)
            };
        }

        public Dictionary<string, int> GetRiskDistribution()
        {
            var dict = new Dictionary<string, int>
            {
                { "Low", 0 }, { "Medium", 0 }, { "High", 0 }, { "Critical", 0 }
            };
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(
                "SELECT RiskLevel, COUNT(*) FROM dbo.RiskScores GROUP BY RiskLevel;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var level = reader.GetString(0);
                if (dict.ContainsKey(level))
                    dict[level] = reader.GetInt32(1);
            }
            return dict;
        }

        // =====================================================================
        // ТРАНЗАКЦИИ
        // =====================================================================

        public List<Transaction> GetTransactions()
        {
            var list = new List<Transaction>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT TransactionID, TransactionDate, TransactionType, Status, Amount,
                       Description, IPAddress, DeviceID,
                       SenderAccountID, SenderAccountNumber, SenderClientID, SenderClientName,
                       ReceiverAccountID, ReceiverAccountNumber, ReceiverClientName,
                       CounterpartyID, CounterpartyName, CounterpartyCountry,
                       CounterpartyRiskLevel, CounterpartyIsBlacklisted,
                       ScoreID, RiskScore, RiskLevel, ModelVersion, IsFraud,
                       ReviewedByAnalyst, ReviewedByAnalystName, ReviewedAt,
                       AnalystComment, ScoredAt, RiskLabelsList
                FROM dbo.vw_TransactionFullDetails
                ORDER BY TransactionDate DESC, TransactionID DESC;", connection);
            cmd.CommandTimeout = 60;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadTransaction(reader));
            return list;
        }

        public Transaction? GetTransaction(int transactionId)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT TransactionID, TransactionDate, TransactionType, Status, Amount,
                       Description, IPAddress, DeviceID,
                       SenderAccountID, SenderAccountNumber, SenderClientID, SenderClientName,
                       ReceiverAccountID, ReceiverAccountNumber, ReceiverClientName,
                       CounterpartyID, CounterpartyName, CounterpartyCountry,
                       CounterpartyRiskLevel, CounterpartyIsBlacklisted,
                       ScoreID, RiskScore, RiskLevel, ModelVersion, IsFraud,
                       ReviewedByAnalyst, ReviewedByAnalystName, ReviewedAt,
                       AnalystComment, ScoredAt, RiskLabelsList
                FROM dbo.vw_TransactionFullDetails
                WHERE TransactionID = @id;", connection);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = transactionId;

            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadTransaction(reader) : null;
        }

        private static Transaction ReadTransaction(SqlDataReader reader) => new()
        {
            TransactionID = reader.GetInt32(0),
            TransactionDate = reader.GetDateTime(1),
            TransactionType = reader.GetString(2),
            Status = reader.GetString(3),
            Amount = reader.GetDecimal(4),
            Description = reader.IsDBNull(5) ? null : reader.GetString(5),
            IPAddress = reader.IsDBNull(6) ? null : reader.GetString(6),
            DeviceID = reader.IsDBNull(7) ? null : reader.GetString(7),
            SenderAccountID = reader.GetInt32(8),
            SenderAccountNumber = reader.IsDBNull(9) ? null : reader.GetString(9),
            SenderClientID = reader.GetInt32(10),
            SenderName = reader.IsDBNull(11) ? null : reader.GetString(11),
            ReceiverAccountID = reader.IsDBNull(12) ? null : reader.GetInt32(12),
            ReceiverAccountNumber = reader.IsDBNull(13) ? null : reader.GetString(13),
            ReceiverClientName = reader.IsDBNull(14) ? null : reader.GetString(14),
            CounterpartyID = reader.IsDBNull(15) ? null : reader.GetInt32(15),
            CounterpartyName = reader.IsDBNull(16) ? null : reader.GetString(16),
            CounterpartyCountry = reader.IsDBNull(17) ? null : reader.GetString(17),
            CounterpartyRiskLevel = reader.IsDBNull(18) ? null : reader.GetString(18),
            CounterpartyIsBlacklisted = reader.IsDBNull(19) ? null : reader.GetBoolean(19),
            ScoreID = reader.IsDBNull(20) ? null : reader.GetInt32(20),
            RiskScore = reader.IsDBNull(21) ? null : reader.GetDouble(21),
            RiskLevel = reader.IsDBNull(22) ? null : reader.GetString(22),
            ModelVersion = reader.IsDBNull(23) ? null : reader.GetString(23),
            IsFraud = reader.IsDBNull(24) ? null : reader.GetBoolean(24),
            ReviewedByAnalyst = reader.IsDBNull(25) ? null : reader.GetBoolean(25),
            ReviewedByAnalystName = reader.IsDBNull(26) ? null : reader.GetString(26),
            ReviewedAt = reader.IsDBNull(27) ? null : reader.GetDateTime(27),
            AnalystComment = reader.IsDBNull(28) ? null : reader.GetString(28),
            ScoredAt = reader.IsDBNull(29) ? null : reader.GetDateTime(29),
            RiskLabelsList = reader.IsDBNull(30) ? null : reader.GetString(30)
        };

        /// <summary>Проведение операции через хранимую процедуру sp_ProcessTransaction.</summary>
        public (int TransactionId, string Status) ProcessTransaction(
            int senderAccountId, int? receiverAccountId, int? counterpartyId,
            decimal amount, string transactionType, string status,
            string? description, string? ipAddress, string? deviceId,
            int? userId, string username)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand("dbo.sp_ProcessTransaction", connection)
            {
                CommandType = CommandType.StoredProcedure,
                CommandTimeout = 60
            };
            cmd.Parameters.Add("@SenderAccountID", SqlDbType.Int).Value = senderAccountId;
            cmd.Parameters.Add("@ReceiverAccountID", SqlDbType.Int).Value =
                (object?)receiverAccountId ?? DBNull.Value;
            cmd.Parameters.Add("@CounterpartyID", SqlDbType.Int).Value =
                (object?)counterpartyId ?? DBNull.Value;
            cmd.Parameters.Add("@Amount", SqlDbType.Decimal).Value = amount;
            cmd.Parameters["@Amount"].Precision = 18;
            cmd.Parameters["@Amount"].Scale = 2;
            cmd.Parameters.Add("@TransactionType", SqlDbType.NVarChar, 50).Value = transactionType;
            cmd.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value = status;
            cmd.Parameters.Add("@Description", SqlDbType.NVarChar, 300).Value =
                (object?)description ?? DBNull.Value;
            cmd.Parameters.Add("@IPAddress", SqlDbType.NVarChar, 45).Value =
                (object?)ipAddress ?? DBNull.Value;
            cmd.Parameters.Add("@DeviceID", SqlDbType.NVarChar, 100).Value =
                (object?)deviceId ?? DBNull.Value;
            cmd.Parameters.Add("@UserID", SqlDbType.Int).Value = (object?)userId ?? DBNull.Value;

            var outId = cmd.Parameters.Add("@NewTransactionID", SqlDbType.Int);
            outId.Direction = ParameterDirection.Output;

            cmd.ExecuteNonQuery();

            var newId = outId.Value == DBNull.Value ? 0 : Convert.ToInt32(outId.Value);
            var actualStatus = status;
            if (newId > 0)
            {
                using var statusCmd = new SqlCommand(
                    "SELECT Status FROM dbo.Transactions WHERE TransactionID = @id;", connection);
                statusCmd.Parameters.Add("@id", SqlDbType.Int).Value = newId;
                actualStatus = statusCmd.ExecuteScalar()?.ToString() ?? status;
            }
            return (newId, actualStatus);
        }

        /// <summary>Сохранение результата ML-оценки в dbo.RiskScores.</summary>
        public int InsertRiskScore(int transactionId, RiskAssessment assessment)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                INSERT INTO dbo.RiskScores
                    (TransactionID, RiskScore, RiskLevel, ModelVersion, FeatureVectorJSON, IsFraud)
                OUTPUT CAST(inserted.ScoreID AS INT)
                VALUES (@txId, @score, @level, @model, @features, @fraud);", connection);
            cmd.Parameters.Add("@txId", SqlDbType.Int).Value = transactionId;
            cmd.Parameters.Add("@score", SqlDbType.Float).Value =
                Math.Clamp(assessment.Score, 0.0, 1.0);
            cmd.Parameters.Add("@level", SqlDbType.NVarChar, 20).Value = assessment.RiskLevel;
            cmd.Parameters.Add("@model", SqlDbType.NVarChar, 50).Value = assessment.ModelVersion;
            cmd.Parameters.Add("@features", SqlDbType.NVarChar, -1).Value =
                assessment.Features.ToJson();
            cmd.Parameters.Add("@fraud", SqlDbType.Bit).Value = assessment.RiskLevel == "Critical";

            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        /// <summary>Назначение меток риска транзакции по кодам справочника.</summary>
        public void AssignLabels(int transactionId, IEnumerable<string> labelCodes, string assignedBy)
        {
            var codes = labelCodes.Distinct().ToList();
            if (codes.Count == 0)
                return;

            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                INSERT INTO dbo.TransactionLabels (TransactionID, LabelID, AssignedBy)
                SELECT @txId, rl.LabelID, @assignedBy
                FROM dbo.RiskLabels rl
                WHERE rl.LabelCode = @code
                  AND NOT EXISTS (SELECT 1 FROM dbo.TransactionLabels tl
                                  WHERE tl.TransactionID = @txId AND tl.LabelID = rl.LabelID);", connection);
            cmd.Parameters.Add("@txId", SqlDbType.Int).Value = transactionId;
            cmd.Parameters.Add("@code", SqlDbType.NVarChar, 50);
            cmd.Parameters.Add("@assignedBy", SqlDbType.NVarChar, 50).Value = assignedBy;

            foreach (var code in codes)
            {
                cmd.Parameters["@code"].Value = code;
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Расчёт 16 признаков для НОВОЙ транзакции по фактическому состоянию БД.
        /// Используются только строки, предшествующие моменту операции.
        /// </summary>
        public TransactionFeatures ComputeFeatures(
            int senderAccountId, int? counterpartyId, decimal amount,
            string transactionType, string? deviceId, DateTime? at = null)
        {
            var moment = at ?? DateTime.Now;

            using var connection = OpenConnection();

            // Сведения о счёте и клиенте
            int clientId;
            double scoring;
            bool blocked;
            DateTime registrationDate;
            using (var cmd = new SqlCommand(@"
                SELECT a.ClientID, c.ScoringScore, c.IsBlocked, c.RegistrationDate
                FROM dbo.Accounts a
                JOIN dbo.Clients c ON c.ClientID = a.ClientID
                WHERE a.AccountID = @acc;", connection))
            {
                cmd.Parameters.Add("@acc", SqlDbType.Int).Value = senderAccountId;
                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                    throw new InvalidOperationException("Счёт отправителя не найден.");
                clientId = reader.GetInt32(0);
                scoring = reader.GetDouble(1);
                blocked = reader.GetBoolean(2);
                registrationDate = reader.GetDateTime(3);
            }

            // История операций по счёту
            int txLast24h;
            double avgAmount;
            int txCount;
            int uniqueCp7d;
            using (var cmd = new SqlCommand(@"
                SELECT
                    SUM(CASE WHEN DATEDIFF(SECOND, TransactionDate, @moment) <= 86400
                              AND TransactionDate < @moment THEN 1 ELSE 0 END) AS Last24h,
                    ISNULL(AVG(CAST(Amount AS FLOAT)), 0) AS AvgAmount,
                    COUNT(*) AS Cnt,
                    COUNT(DISTINCT CASE WHEN TransactionDate >= DATEADD(DAY, -7, @moment)
                                        AND CounterpartyID IS NOT NULL
                                   THEN CounterpartyID END) AS UniqueCp
                FROM dbo.Transactions
                WHERE SenderAccountID = @acc AND TransactionDate < @moment;", connection))
            {
                cmd.Parameters.Add("@acc", SqlDbType.Int).Value = senderAccountId;
                cmd.Parameters.Add("@moment", SqlDbType.DateTime).Value = moment;
                using var reader = cmd.ExecuteReader();
                reader.Read();
                txLast24h = reader.IsDBNull(0) ? 0 : Convert.ToInt32(reader.GetValue(0));
                avgAmount = reader.IsDBNull(1) ? 0 : Convert.ToDouble(reader.GetValue(1));
                txCount = reader.IsDBNull(2) ? 0 : Convert.ToInt32(reader.GetValue(2));
                uniqueCp7d = reader.IsDBNull(3) ? 0 : Convert.ToInt32(reader.GetValue(3));
            }

            // Новое ли устройство для клиента
            var newDevice = 0;
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                using var cmd = new SqlCommand(@"
                    SELECT COUNT(*) FROM dbo.Transactions t
                    JOIN dbo.Accounts a ON a.AccountID = t.SenderAccountID
                    WHERE a.ClientID = @clientId AND t.DeviceID = @device
                      AND t.TransactionDate < @moment;", connection);
                cmd.Parameters.Add("@clientId", SqlDbType.Int).Value = clientId;
                cmd.Parameters.Add("@device", SqlDbType.NVarChar, 100).Value = deviceId;
                cmd.Parameters.Add("@moment", SqlDbType.DateTime).Value = moment;
                newDevice = Convert.ToInt32(cmd.ExecuteScalar()) == 0 ? 1 : 0;
            }

            // Контрагент
            var cpRisk = "None";
            var cpBlacklisted = 0;
            var foreign = 0;
            if (counterpartyId.HasValue)
            {
                using var cmd = new SqlCommand(@"
                    SELECT RiskLevel, IsBlacklisted, CountryOfRegistry
                    FROM dbo.Counterparties WHERE CounterpartyID = @id;", connection);
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = counterpartyId.Value;
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    cpRisk = reader.GetString(0);
                    cpBlacklisted = reader.GetBoolean(1) ? 1 : 0;
                    foreign = reader.GetString(2) != "Russia" ? 1 : 0;
                }
            }

            var features = new TransactionFeatures
            {
                Amount = amount,
                LogAmount = Math.Log(1.0 + (double)amount),
                Hour = moment.Hour,
                IsNight = moment.Hour is >= 0 and <= 5 ? 1 : 0,
                TransactionType = transactionType,
                TxLast24h = txLast24h,
                AmountToAvgRatio = (txCount > 0 && avgAmount > 0)
                    ? (double)amount / avgAmount
                    : 0.0,
                UniqueCp7d = uniqueCp7d,
                ClientScoring = scoring,
                ClientBlocked = blocked ? 1 : 0,
                DaysSinceReg = (int)(moment.Date - registrationDate.Date).TotalDays,
                CounterpartyRisk = cpRisk,
                CounterpartyBlacklisted = cpBlacklisted,
                ForeignCountry = foreign,
                IsRoundAmount = (amount % 10_000m == 0 || amount % 50_000m == 0) ? 1 : 0,
                NewDevice = newDevice
            };

            return features;
        }

        // =====================================================================
        // СЧЕТА
        // =====================================================================

        public List<Account> GetAllActiveAccounts()
        {
            var list = new List<Account>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT a.AccountID, a.ClientID, a.AccountNumber, a.Balance, a.Currency,
                       a.Status, a.AccountType, a.OpenDate, c.FullName
                FROM dbo.Accounts a
                JOIN dbo.Clients c ON c.ClientID = a.ClientID
                WHERE a.Status = N'Active' AND c.IsBlocked = 0
                ORDER BY c.FullName, a.AccountID;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadAccount(reader));
            return list;
        }

        public List<Account> GetTransferTargets(int excludeAccountId)
        {
            var list = new List<Account>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT a.AccountID, a.ClientID, a.AccountNumber, a.Balance, a.Currency,
                       a.Status, a.AccountType, a.OpenDate, c.FullName
                FROM dbo.Accounts a
                JOIN dbo.Clients c ON c.ClientID = a.ClientID
                WHERE a.Status = N'Active' AND c.IsBlocked = 0
                  AND a.AccountID <> @exclude
                ORDER BY c.FullName, a.AccountID;", connection);
            cmd.Parameters.Add("@exclude", SqlDbType.Int).Value = excludeAccountId;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadAccount(reader));
            return list;
        }

        public List<Account> GetAccountsFull()
        {
            var list = new List<Account>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT a.AccountID, a.ClientID, a.AccountNumber, a.Balance, a.Currency,
                       a.Status, a.AccountType, a.OpenDate, c.FullName
                FROM dbo.Accounts a
                JOIN dbo.Clients c ON c.ClientID = a.ClientID
                ORDER BY a.OpenDate DESC;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadAccount(reader));
            return list;
        }

        private static Account ReadAccount(SqlDataReader reader) => new()
        {
            AccountID = reader.GetInt32(0),
            ClientID = reader.GetInt32(1),
            AccountNumber = reader.GetString(2),
            Balance = reader.GetDecimal(3),
            Currency = reader.GetString(4).Trim(),
            Status = reader.GetString(5),
            AccountType = reader.GetString(6),
            OpenDate = reader.GetDateTime(7),
            OwnerName = reader.GetString(8)
        };

        public int CreateAccount(int clientId, string accountNumber, decimal balance, string accountType)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                INSERT INTO dbo.Accounts (ClientID, AccountNumber, Balance, Currency, OpenDate, Status, AccountType)
                VALUES (@clientId, @number, @balance, N'RUB', CAST(GETDATE() AS DATE), N'Active', @type);
                SELECT CAST(SCOPE_IDENTITY() AS INT);", connection);
            cmd.Parameters.Add("@clientId", SqlDbType.Int).Value = clientId;
            cmd.Parameters.Add("@number", SqlDbType.NVarChar, 20).Value = accountNumber;
            cmd.Parameters.Add("@balance", SqlDbType.Decimal).Value = balance;
            cmd.Parameters["@balance"].Precision = 18;
            cmd.Parameters["@balance"].Scale = 2;
            cmd.Parameters.Add("@type", SqlDbType.NVarChar, 30).Value = accountType;
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        // =====================================================================
        // КЛИЕНТЫ
        // =====================================================================

        public List<Client> GetClients()
        {
            var list = new List<Client>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT ClientID, FullName, Phone, Email, IsBlocked, ScoringScore,
                       RegistrationDate, AccountsCount, TotalBalance, TransactionsCount,
                       TotalTransactionsAmount, AvgRiskScore, FraudCount, UnreviewedHighRiskCount
                FROM dbo.vw_ClientRiskSummary
                ORDER BY RegistrationDate DESC;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Client
                {
                    ClientID = reader.GetInt32(0),
                    FullName = reader.GetString(1),
                    Phone = reader.GetString(2),
                    Email = reader.IsDBNull(3) ? null : reader.GetString(3),
                    IsBlocked = reader.GetBoolean(4),
                    ScoringScore = reader.GetDouble(5),
                    RegistrationDate = reader.GetDateTime(6),
                    AccountsCount = reader.GetInt32(7),
                    TotalBalance = reader.GetDecimal(8),
                    TransactionsCount = reader.GetInt32(9),
                    TotalTransactionsAmount = reader.GetDecimal(10),
                    AvgRiskScore = reader.GetDouble(11),
                    FraudCount = reader.GetInt32(12),
                    UnreviewedHighRiskCount = reader.GetInt32(13)
                });
            }
            return list;
        }

        public Client? GetClient(int clientId)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT ClientID, FullName, Phone, Email, IsBlocked, ScoringScore,
                       RegistrationDate, AccountsCount, TotalBalance, TransactionsCount,
                       TotalTransactionsAmount, AvgRiskScore, FraudCount, UnreviewedHighRiskCount
                FROM dbo.vw_ClientRiskSummary WHERE ClientID = @id;", connection);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = clientId;
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;

            return new Client
            {
                ClientID = reader.GetInt32(0),
                FullName = reader.GetString(1),
                Phone = reader.GetString(2),
                Email = reader.IsDBNull(3) ? null : reader.GetString(3),
                IsBlocked = reader.GetBoolean(4),
                ScoringScore = reader.GetDouble(5),
                RegistrationDate = reader.GetDateTime(6),
                AccountsCount = reader.GetInt32(7),
                TotalBalance = reader.GetDecimal(8),
                TransactionsCount = reader.GetInt32(9),
                TotalTransactionsAmount = reader.GetDecimal(10),
                AvgRiskScore = reader.GetDouble(11),
                FraudCount = reader.GetInt32(12),
                UnreviewedHighRiskCount = reader.GetInt32(13)
            };
        }

        public (List<Account> Accounts, List<Transaction> Transactions) GetClientDetails(int clientId)
        {
            var accounts = new List<Account>();
            var transactions = new List<Transaction>();

            using var connection = OpenConnection();

            using (var cmd = new SqlCommand(@"
                SELECT AccountID, ClientID, AccountNumber, Balance, Currency, Status,
                       AccountType, OpenDate, N''
                FROM dbo.Accounts WHERE ClientID = @id ORDER BY AccountID;", connection))
            {
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = clientId;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    accounts.Add(new Account
                    {
                        AccountID = reader.GetInt32(0),
                        ClientID = reader.GetInt32(1),
                        AccountNumber = reader.GetString(2),
                        Balance = reader.GetDecimal(3),
                        Currency = reader.GetString(4).Trim(),
                        Status = reader.GetString(5),
                        AccountType = reader.GetString(6),
                        OpenDate = reader.GetDateTime(7),
                        OwnerName = ""
                    });
                }
            }

            using (var cmd = new SqlCommand(@"
                SELECT TOP 10 TransactionID, TransactionDate, TransactionType, Status, Amount,
                       ISNULL(RiskLevel, N'—')
                FROM dbo.vw_TransactionFullDetails
                WHERE SenderClientID = @id
                ORDER BY TransactionDate DESC;", connection))
            {
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = clientId;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    transactions.Add(new Transaction
                    {
                        TransactionID = reader.GetInt32(0),
                        TransactionDate = reader.GetDateTime(1),
                        TransactionType = reader.GetString(2),
                        Status = reader.GetString(3),
                        Amount = reader.GetDecimal(4),
                        RiskLevel = reader.GetString(5)
                    });
                }
            }

            return (accounts, transactions);
        }

        public int CreateClient(string fullName, string phone, string? email,
                                string passportSeries, string passportNumber, DateTime dateOfBirth)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                INSERT INTO dbo.Clients (FullName, Phone, Email, PassportSeries, PassportNumber, DateOfBirth)
                VALUES (@name, @phone, @email, @series, @number, @dob);
                SELECT CAST(SCOPE_IDENTITY() AS INT);", connection);
            cmd.Parameters.Add("@name", SqlDbType.NVarChar, 150).Value = fullName;
            cmd.Parameters.Add("@phone", SqlDbType.NVarChar, 20).Value = phone;
            cmd.Parameters.Add("@email", SqlDbType.NVarChar, 100).Value = (object?)email ?? DBNull.Value;
            cmd.Parameters.Add("@series", SqlDbType.NChar, 4).Value = passportSeries;
            cmd.Parameters.Add("@number", SqlDbType.NChar, 6).Value = passportNumber;
            cmd.Parameters.Add("@dob", SqlDbType.Date).Value = dateOfBirth;
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        public void SetClientBlocked(int clientId, bool isBlocked)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(
                "UPDATE dbo.Clients SET IsBlocked = @blocked WHERE ClientID = @id;", connection);
            cmd.Parameters.Add("@blocked", SqlDbType.Bit).Value = isBlocked;
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = clientId;
            cmd.ExecuteNonQuery();
        }

        // =====================================================================
        // КОНТРАГЕНТЫ
        // =====================================================================

        public List<Counterparty> GetCounterparties()
        {
            var list = new List<Counterparty>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT CounterpartyID, Name, TaxID, ActivityCategory, RiskLevel,
                       IsBlacklisted, CountryOfRegistry, AddedDate
                FROM dbo.Counterparties ORDER BY AddedDate DESC;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Counterparty
                {
                    CounterpartyID = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    TaxID = reader.GetString(2),
                    ActivityCategory = reader.IsDBNull(3) ? null : reader.GetString(3),
                    RiskLevel = reader.GetString(4),
                    IsBlacklisted = reader.GetBoolean(5),
                    CountryOfRegistry = reader.GetString(6),
                    AddedDate = reader.GetDateTime(7)
                });
            }
            return list;
        }

        public int CreateCounterparty(string name, string taxId, string? category,
                                      string riskLevel, bool isBlacklisted, string country)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                INSERT INTO dbo.Counterparties (Name, TaxID, ActivityCategory, RiskLevel, IsBlacklisted, CountryOfRegistry)
                VALUES (@name, @tax, @cat, @risk, @bl, @country);
                SELECT CAST(SCOPE_IDENTITY() AS INT);", connection);
            cmd.Parameters.Add("@name", SqlDbType.NVarChar, 200).Value = name;
            cmd.Parameters.Add("@tax", SqlDbType.NVarChar, 12).Value = taxId;
            cmd.Parameters.Add("@cat", SqlDbType.NVarChar, 100).Value = (object?)category ?? DBNull.Value;
            cmd.Parameters.Add("@risk", SqlDbType.NVarChar, 20).Value = riskLevel;
            cmd.Parameters.Add("@bl", SqlDbType.Bit).Value = isBlacklisted;
            cmd.Parameters.Add("@country", SqlDbType.NVarChar, 50).Value = country;
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        public void UpdateCounterpartyRisk(int counterpartyId, string riskLevel, bool isBlacklisted)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                UPDATE dbo.Counterparties
                SET RiskLevel = @risk, IsBlacklisted = @bl
                WHERE CounterpartyID = @id;", connection);
            cmd.Parameters.Add("@risk", SqlDbType.NVarChar, 20).Value = riskLevel;
            cmd.Parameters.Add("@bl", SqlDbType.Bit).Value = isBlacklisted;
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = counterpartyId;
            cmd.ExecuteNonQuery();
        }

        // =====================================================================
        // МЕТКИ РИСКА
        // =====================================================================

        public List<RiskLabel> GetRiskLabels()
        {
            var list = new List<RiskLabel>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(
                "SELECT LabelID, LabelCode, LabelName, Description, Severity FROM dbo.RiskLabels ORDER BY LabelID;",
                connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new RiskLabel
                {
                    LabelID = reader.GetInt32(0),
                    LabelCode = reader.GetString(1),
                    LabelName = reader.GetString(2),
                    Description = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Severity = reader.GetString(4)
                });
            }
            return list;
        }

        public int CreateRiskLabel(string code, string name, string? description, string severity)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                INSERT INTO dbo.RiskLabels (LabelCode, LabelName, Description, Severity)
                VALUES (@code, @name, @desc, @sev);
                SELECT CAST(SCOPE_IDENTITY() AS INT);", connection);
            cmd.Parameters.Add("@code", SqlDbType.NVarChar, 50).Value = code;
            cmd.Parameters.Add("@name", SqlDbType.NVarChar, 100).Value = name;
            cmd.Parameters.Add("@desc", SqlDbType.NVarChar, 300).Value = (object?)description ?? DBNull.Value;
            cmd.Parameters.Add("@sev", SqlDbType.NVarChar, 20).Value = severity;
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        public void UpdateRiskLabel(int labelId, string name, string? description, string severity)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                UPDATE dbo.RiskLabels SET LabelName = @name, Description = @desc, Severity = @sev
                WHERE LabelID = @id;", connection);
            cmd.Parameters.Add("@name", SqlDbType.NVarChar, 100).Value = name;
            cmd.Parameters.Add("@desc", SqlDbType.NVarChar, 300).Value = (object?)description ?? DBNull.Value;
            cmd.Parameters.Add("@sev", SqlDbType.NVarChar, 20).Value = severity;
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = labelId;
            cmd.ExecuteNonQuery();
        }

        public void DeleteRiskLabel(int labelId)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand("DELETE FROM dbo.RiskLabels WHERE LabelID = @id;", connection);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = labelId;
            cmd.ExecuteNonQuery();
        }

        // =====================================================================
        // ОЦЕНКИ РИСКА
        // =====================================================================

        public List<RiskScore> GetRiskScores()
        {
            var list = new List<RiskScore>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT rs.ScoreID, rs.TransactionID, sc.FullName, rs.RiskScore, rs.RiskLevel,
                       rs.ModelVersion, rs.ScoredAt, rs.IsFraud, rs.ReviewedByAnalyst,
                       rs.AnalystComment, ru.FullName, rs.ReviewedAt
                FROM dbo.RiskScores rs
                JOIN dbo.Transactions t ON t.TransactionID = rs.TransactionID
                JOIN dbo.Accounts a ON a.AccountID = t.SenderAccountID
                JOIN dbo.Clients sc ON sc.ClientID = a.ClientID
                LEFT JOIN dbo.Users ru ON ru.UserID = rs.ReviewedByUserID
                ORDER BY rs.ScoredAt DESC, rs.ScoreID DESC;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new RiskScore
                {
                    ScoreID = reader.GetInt32(0),
                    TransactionID = reader.GetInt32(1),
                    SenderName = reader.GetString(2),
                    Score = reader.GetDouble(3),
                    RiskLevel = reader.GetString(4),
                    ModelVersion = reader.GetString(5),
                    ScoredAt = reader.GetDateTime(6),
                    IsFraud = reader.GetBoolean(7),
                    ReviewedByAnalyst = reader.GetBoolean(8),
                    AnalystComment = reader.IsDBNull(9) ? null : reader.GetString(9),
                    ReviewedByName = reader.IsDBNull(10) ? null : reader.GetString(10),
                    ReviewedAt = reader.IsDBNull(11) ? null : reader.GetDateTime(11)
                });
            }
            return list;
        }

        public RiskScoreDetail? GetRiskScoreDetail(int scoreId)
        {
            using var connection = OpenConnection();
            RiskScoreDetail? detail = null;

            using (var cmd = new SqlCommand(@"
                SELECT rs.ScoreID, rs.TransactionID, rs.RiskScore, rs.RiskLevel, rs.ModelVersion,
                       rs.ScoredAt, rs.IsFraud, rs.ReviewedByAnalyst, ru.FullName,
                       rs.ReviewedAt, rs.AnalystComment, rs.FeatureVectorJSON,
                       (SELECT STRING_AGG(rl.LabelName, N', ')
                        FROM dbo.TransactionLabels tl
                        JOIN dbo.RiskLabels rl ON rl.LabelID = tl.LabelID
                        WHERE tl.TransactionID = rs.TransactionID) AS Labels
                FROM dbo.RiskScores rs
                LEFT JOIN dbo.Users ru ON ru.UserID = rs.ReviewedByUserID
                WHERE rs.ScoreID = @id;", connection))
            {
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = scoreId;
                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                    return null;

                detail = new RiskScoreDetail
                {
                    ScoreID = reader.GetInt32(0),
                    TransactionID = reader.GetInt32(1),
                    Score = reader.GetDouble(2),
                    RiskLevel = reader.GetString(3),
                    ModelVersion = reader.GetString(4),
                    ScoredAt = reader.GetDateTime(5),
                    IsFraud = reader.GetBoolean(6),
                    ReviewedByAnalyst = reader.GetBoolean(7),
                    ReviewedByName = reader.IsDBNull(8) ? null : reader.GetString(8),
                    ReviewedAt = reader.IsDBNull(9) ? null : reader.GetDateTime(9),
                    AnalystComment = reader.IsDBNull(10) ? null : reader.GetString(10),
                    FeatureVectorJson = reader.IsDBNull(11) ? null : reader.GetString(11),
                    RiskLabelsList = reader.IsDBNull(12) ? null : reader.GetString(12)
                };
            }

            detail.Transaction = GetTransaction(detail.TransactionID) ?? new Transaction();
            return detail;
        }

        public void ReviewRiskScore(int scoreId, int userId, bool isFraud, string? comment)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand("dbo.sp_ReviewRiskScore", connection)
            {
                CommandType = CommandType.StoredProcedure
            };
            cmd.Parameters.Add("@ScoreID", SqlDbType.Int).Value = scoreId;
            cmd.Parameters.Add("@UserID", SqlDbType.Int).Value = userId;
            cmd.Parameters.Add("@IsFraud", SqlDbType.Bit).Value = isFraud;
            cmd.Parameters.Add("@AnalystComment", SqlDbType.NVarChar, 500).Value =
                (object?)comment ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }

        public List<AlertItem> GetAlerts()
        {
            var list = new List<AlertItem>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT ScoreID, TransactionID, TransactionDate, Amount, TransactionType, Status,
                       SenderClientName, SenderPhone, SenderAccountNumber, CounterpartyName,
                       CounterpartyCountry, CounterpartyIsBlacklisted, RiskScore, RiskLevel,
                       ModelVersion, ScoredAt, HoursInQueue
                FROM dbo.vw_HighRiskAlerts
                ORDER BY RiskScore DESC;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AlertItem
                {
                    ScoreID = reader.GetInt32(0),
                    TransactionID = reader.GetInt32(1),
                    TransactionDate = reader.GetDateTime(2),
                    Amount = reader.GetDecimal(3),
                    TransactionType = reader.GetString(4),
                    Status = reader.GetString(5),
                    SenderClientName = reader.IsDBNull(6) ? null : reader.GetString(6),
                    SenderPhone = reader.IsDBNull(7) ? null : reader.GetString(7),
                    SenderAccountNumber = reader.IsDBNull(8) ? null : reader.GetString(8),
                    CounterpartyName = reader.IsDBNull(9) ? null : reader.GetString(9),
                    CounterpartyCountry = reader.IsDBNull(10) ? null : reader.GetString(10),
                    CounterpartyIsBlacklisted = reader.IsDBNull(11) ? null : reader.GetBoolean(11),
                    RiskScore = reader.GetDouble(12),
                    RiskLevel = reader.GetString(13),
                    ModelVersion = reader.GetString(14),
                    ScoredAt = reader.GetDateTime(15),
                    HoursInQueue = reader.GetInt32(16)
                });
            }
            return list;
        }

        /// <summary>
        /// Пакетное пересканирование всех транзакций: признаки рассчитываются
        /// на историческую дату операции за один проход, проверенные аналитиком
        /// записи сохраняют вердикт и комментарий.
        /// </summary>
        public int RescanAllTransactions(
            Func<TransactionFeatures, RiskAssessment> scorer,
            int? userId, string username)
        {
            // 1. Загрузка исходных данных
            var rows = new List<(int TxId, int SenderAccountId, int? CpId, decimal Amount,
                                 DateTime Date, string Type, int ClientId, double Scoring,
                                 bool Blocked, DateTime RegDate,
                                 string? CpRisk, bool CpBlack, string? Country)>();
            var existing = new Dictionary<int, (bool IsFraud, bool Reviewed, int? ReviewedBy,
                                                DateTime? ReviewedAt, string? Comment)>();

            using var connection = OpenConnection();
            using (var cmd = new SqlCommand(@"
                SELECT t.TransactionID, t.SenderAccountID, t.CounterpartyID, t.Amount,
                       t.TransactionDate, t.TransactionType,
                       a.ClientID, c.ScoringScore, c.IsBlocked, c.RegistrationDate,
                       cp.RiskLevel, cp.IsBlacklisted, cp.CountryOfRegistry
                FROM dbo.Transactions t
                JOIN dbo.Accounts a ON a.AccountID = t.SenderAccountID
                JOIN dbo.Clients c ON c.ClientID = a.ClientID
                LEFT JOIN dbo.Counterparties cp ON cp.CounterpartyID = t.CounterpartyID
                ORDER BY t.TransactionDate, t.TransactionID;", connection))
            {
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add((
                        reader.GetInt32(0), reader.GetInt32(1),
                        reader.IsDBNull(2) ? null : reader.GetInt32(2),
                        reader.GetDecimal(3), reader.GetDateTime(4), reader.GetString(5),
                        reader.GetInt32(6), reader.GetDouble(7), reader.GetBoolean(8),
                        reader.GetDateTime(9),
                        reader.IsDBNull(10) ? null : reader.GetString(10),
                        !reader.IsDBNull(11) && reader.GetBoolean(11),
                        reader.IsDBNull(12) ? null : reader.GetString(12)));
                }
            }

            using (var cmd = new SqlCommand(@"
                SELECT TransactionID, IsFraud, ReviewedByAnalyst, ReviewedByUserID,
                       ReviewedAt, AnalystComment
                FROM dbo.RiskScores;", connection))
            {
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    existing[reader.GetInt32(0)] = (
                        reader.GetBoolean(1), reader.GetBoolean(2),
                        reader.IsDBNull(3) ? null : reader.GetInt32(3),
                        reader.IsDBNull(4) ? null : reader.GetDateTime(4),
                        reader.IsDBNull(5) ? null : reader.GetString(5));
                }
            }

            // 2. Расчёт признаков в памяти, хронологический проход
            var history = new Dictionary<int, List<(DateTime Date, decimal Amount, int? CpId)>>();
            var deviceHistory = new Dictionary<string, HashSet<string>>();
            var updates = new List<(int TxId, RiskAssessment A, bool IsFraud, bool Reviewed,
                                    int? ReviewedBy, DateTime? ReviewedAt, string? Comment)>();

            foreach (var r in rows)
            {
                if (!history.TryGetValue(r.SenderAccountId, out var hist))
                {
                    hist = new List<(DateTime, decimal, int?)>();
                    history[r.SenderAccountId] = hist;
                }

                var prior24 = hist.Count(h => (r.Date - h.Date).TotalSeconds is >= 0 and <= 86400);
                var prior7 = hist.Where(h => (r.Date - h.Date).TotalSeconds is >= 0 and <= 7 * 86400).ToList();
                var uniqueCp = prior7.Where(h => h.CpId.HasValue).Select(h => h.CpId!.Value).Distinct().Count();
                var avg = hist.Count > 0 ? (double)hist.Average(h => h.Amount) : 0.0;

                var features = new TransactionFeatures
                {
                    Amount = r.Amount,
                    LogAmount = Math.Log(1.0 + (double)r.Amount),
                    Hour = r.Date.Hour,
                    IsNight = r.Date.Hour is >= 0 and <= 5 ? 1 : 0,
                    TransactionType = r.Type,
                    TxLast24h = prior24,
                    AmountToAvgRatio = avg > 0 ? (double)r.Amount / avg : 0.0,
                    UniqueCp7d = uniqueCp,
                    ClientScoring = r.Scoring,
                    ClientBlocked = r.Blocked ? 1 : 0,
                    DaysSinceReg = (int)(r.Date.Date - r.RegDate.Date).TotalDays,
                    CounterpartyRisk = r.CpRisk ?? "None",
                    CounterpartyBlacklisted = r.CpBlack ? 1 : 0,
                    ForeignCountry = r.Country is not null && r.Country != "Russia" ? 1 : 0,
                    IsRoundAmount = (r.Amount % 10_000m == 0 || r.Amount % 50_000m == 0) ? 1 : 0,
                    NewDevice = 0
                };

                var assessment = scorer(features);
                var reviewed = existing.TryGetValue(r.TxId, out var ex) && ex.Reviewed;
                var isFraud = reviewed ? ex.IsFraud : assessment.RiskLevel == "Critical";

                // Для проверенных записей сохраняем вердикт: если мошенничество
                // подтверждено, скор не может опуститься ниже порога Critical.
                if (reviewed && ex.IsFraud && assessment.Score < 0.75)
                {
                    assessment.Score = 0.75;
                    assessment.RiskLevel = "Critical";
                }

                updates.Add((r.TxId, assessment, isFraud, reviewed,
                             reviewed ? ex.ReviewedBy : null,
                             reviewed ? ex.ReviewedAt : null,
                             reviewed ? ex.Comment : null));

                hist.Add((r.Date, r.Amount, r.CpId));
            }

            // 3. Пакетное обновление в одной транзакции
            using var tx = connection.BeginTransaction();
            try
            {
                using var cmd = new SqlCommand(@"
                    UPDATE dbo.RiskScores
                    SET RiskScore = @score, RiskLevel = @level, ModelVersion = @model,
                        FeatureVectorJSON = @features, IsFraud = @fraud,
                        ReviewedByAnalyst = @reviewed, ReviewedByUserID = @reviewedBy,
                        ReviewedAt = @reviewedAt, AnalystComment = @comment
                    WHERE TransactionID = @txId;", connection, tx);

                cmd.Parameters.Add("@score", SqlDbType.Float);
                cmd.Parameters.Add("@level", SqlDbType.NVarChar, 20);
                cmd.Parameters.Add("@model", SqlDbType.NVarChar, 50);
                cmd.Parameters.Add("@features", SqlDbType.NVarChar, -1);
                cmd.Parameters.Add("@fraud", SqlDbType.Bit);
                cmd.Parameters.Add("@reviewed", SqlDbType.Bit);
                cmd.Parameters.Add("@reviewedBy", SqlDbType.Int);
                cmd.Parameters.Add("@reviewedAt", SqlDbType.DateTime);
                cmd.Parameters.Add("@comment", SqlDbType.NVarChar, 500);
                cmd.Parameters.Add("@txId", SqlDbType.Int);

                foreach (var u in updates)
                {
                    cmd.Parameters["@score"].Value = Math.Clamp(u.A.Score, 0.0, 1.0);
                    cmd.Parameters["@level"].Value = u.A.RiskLevel;
                    cmd.Parameters["@model"].Value = u.A.ModelVersion;
                    cmd.Parameters["@features"].Value = u.A.Features.ToJson();
                    cmd.Parameters["@fraud"].Value = u.IsFraud;
                    cmd.Parameters["@reviewed"].Value = u.Reviewed;
                    cmd.Parameters["@reviewedBy"].Value = (object?)u.ReviewedBy ?? DBNull.Value;
                    cmd.Parameters["@reviewedAt"].Value = (object?)u.ReviewedAt ?? DBNull.Value;
                    cmd.Parameters["@comment"].Value = (object?)u.Comment ?? DBNull.Value;
                    cmd.Parameters["@txId"].Value = u.TxId;
                    cmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }

            LogAudit(userId, username, "TRANSACTIONS_RESCANNED", "RiskScores", null,
                     $"Пересканировано транзакций: {updates.Count}");

            return updates.Count;
        }

        // =====================================================================
        // РЕЕСТР МОДЕЛЕЙ МО
        // =====================================================================

        public List<MLModelInfo> GetMlModels()
        {
            var list = new List<MLModelInfo>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT ModelID, ModelVersion, AlgorithmName, TrainedAt, TrainingSamplesCount,
                       Accuracy, PrecisionScore, RecallScore, F1Score, RocAuc,
                       ModelFilePath, IsActive, Notes
                FROM dbo.MLModels ORDER BY IsActive DESC, TrainedAt DESC;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new MLModelInfo
                {
                    ModelID = reader.GetInt32(0),
                    ModelVersion = reader.GetString(1),
                    AlgorithmName = reader.GetString(2),
                    TrainedAt = reader.GetDateTime(3),
                    TrainingSamplesCount = reader.GetInt32(4),
                    Accuracy = reader.GetDouble(5),
                    PrecisionScore = reader.GetDouble(6),
                    RecallScore = reader.GetDouble(7),
                    F1Score = reader.GetDouble(8),
                    RocAuc = reader.GetDouble(9),
                    ModelFilePath = reader.IsDBNull(10) ? null : reader.GetString(10),
                    IsActive = reader.GetBoolean(11),
                    Notes = reader.IsDBNull(12) ? null : reader.GetString(12)
                });
            }
            return list;
        }

        public void UpdateModelMetrics(string modelVersion, int samples, double accuracy,
                                       double precision, double recall, double f1, double rocAuc,
                                       string? modelFilePath, string? notes)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                UPDATE dbo.MLModels
                SET TrainedAt = GETDATE(), TrainingSamplesCount = @samples,
                    Accuracy = @acc, PrecisionScore = @prec, RecallScore = @rec,
                    F1Score = @f1, RocAuc = @auc, ModelFilePath = @path, Notes = @notes
                WHERE ModelVersion = @version;", connection);
            cmd.Parameters.Add("@samples", SqlDbType.Int).Value = samples;
            cmd.Parameters.Add("@acc", SqlDbType.Float).Value = accuracy;
            cmd.Parameters.Add("@prec", SqlDbType.Float).Value = precision;
            cmd.Parameters.Add("@rec", SqlDbType.Float).Value = recall;
            cmd.Parameters.Add("@f1", SqlDbType.Float).Value = f1;
            cmd.Parameters.Add("@auc", SqlDbType.Float).Value = rocAuc;
            cmd.Parameters.Add("@path", SqlDbType.NVarChar, 260).Value =
                (object?)modelFilePath ?? DBNull.Value;
            cmd.Parameters.Add("@notes", SqlDbType.NVarChar, 500).Value =
                (object?)notes ?? DBNull.Value;
            cmd.Parameters.Add("@version", SqlDbType.NVarChar, 50).Value = modelVersion;
            cmd.ExecuteNonQuery();
        }

        public void SetActiveModel(string modelVersion)
        {
            using var connection = OpenConnection();
            using var tx = connection.BeginTransaction();
            try
            {
                using (var cmd = new SqlCommand("UPDATE dbo.MLModels SET IsActive = 0;", connection, tx))
                    cmd.ExecuteNonQuery();

                using (var cmd = new SqlCommand(
                    "UPDATE dbo.MLModels SET IsActive = 1 WHERE ModelVersion = @v;", connection, tx))
                {
                    cmd.Parameters.Add("@v", SqlDbType.NVarChar, 50).Value = modelVersion;
                    cmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        public string GetActiveModelVersion()
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(
                "SELECT ModelVersion FROM dbo.MLModels WHERE IsActive = 1;", connection);
            return cmd.ExecuteScalar()?.ToString() ?? "RuleEngine_v2.0";
        }

        // =====================================================================
        // ОТЧЁТЫ И АНАЛИТИКА
        // =====================================================================

        public List<(string Type, int Count, decimal Sum)> GetTransactionsByType()
        {
            var list = new List<(string, int, decimal)>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT TransactionType, COUNT(*), SUM(Amount)
                FROM dbo.Transactions
                GROUP BY TransactionType
                ORDER BY COUNT(*) DESC;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add((reader.GetString(0), reader.GetInt32(1), reader.GetDecimal(2)));
            return list;
        }

        public List<(int ClientId, string Name, int TxCount, decimal TotalAmount, double Score, int FraudCount)>
            GetTopClients(int top = 5)
        {
            var list = new List<(int, string, int, decimal, double, int)>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT TOP (@top) ClientID, FullName, TransactionsCount,
                       TotalTransactionsAmount, AvgRiskScore, FraudCount
                FROM dbo.vw_ClientRiskSummary
                WHERE TransactionsCount > 0
                ORDER BY TransactionsCount DESC, TotalTransactionsAmount DESC;", connection);
            cmd.Parameters.Add("@top", SqlDbType.Int).Value = top;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add((reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2),
                          reader.GetDecimal(3), reader.GetDouble(4), reader.GetInt32(5)));
            }
            return list;
        }

        public List<(string Status, int Count)> GetStatusDistribution()
        {
            var list = new List<(string, int)>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(
                "SELECT Status, COUNT(*) FROM dbo.Transactions GROUP BY Status ORDER BY COUNT(*) DESC;",
                connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add((reader.GetString(0), reader.GetInt32(1)));
            return list;
        }

        /// <summary>
        /// Полная очистка тестовой транзакции, созданной бенчмарком:
        /// удаляются метки, оценка риска, сама операция и записи журнала,
        /// восстанавливается исходный баланс счёта.
        /// </summary>
        public void CleanupBenchmarkTransaction(int transactionId, int accountId, decimal originalBalance)
        {
            using var connection = OpenConnection();
            using var tx = connection.BeginTransaction();
            try
            {
                using (var cmd = new SqlCommand(
                    "DELETE FROM dbo.TransactionLabels WHERE TransactionID = @id;", connection, tx))
                {
                    cmd.Parameters.Add("@id", SqlDbType.Int).Value = transactionId;
                    cmd.ExecuteNonQuery();
                }

                using (var cmd = new SqlCommand(
                    "DELETE FROM dbo.RiskScores WHERE TransactionID = @id;", connection, tx))
                {
                    cmd.Parameters.Add("@id", SqlDbType.Int).Value = transactionId;
                    cmd.ExecuteNonQuery();
                }

                using (var cmd = new SqlCommand(
                    "DELETE FROM dbo.Transactions WHERE TransactionID = @id;", connection, tx))
                {
                    cmd.Parameters.Add("@id", SqlDbType.Int).Value = transactionId;
                    cmd.ExecuteNonQuery();
                }

                using (var cmd = new SqlCommand(@"
                    DELETE FROM dbo.AuditLog
                    WHERE EntityName = N'Transactions' AND EntityID = @id;", connection, tx))
                {
                    cmd.Parameters.Add("@id", SqlDbType.Int).Value = transactionId;
                    cmd.ExecuteNonQuery();
                }

                using (var cmd = new SqlCommand(
                    "UPDATE dbo.Accounts SET Balance = @balance WHERE AccountID = @acc;", connection, tx))
                {
                    cmd.Parameters.Add("@balance", SqlDbType.Decimal).Value = originalBalance;
                    cmd.Parameters["@balance"].Precision = 18;
                    cmd.Parameters["@balance"].Scale = 2;
                    cmd.Parameters.Add("@acc", SqlDbType.Int).Value = accountId;
                    cmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        public decimal GetAccountBalance(int accountId)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(
                "SELECT Balance FROM dbo.Accounts WHERE AccountID = @id;", connection);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = accountId;
            return Convert.ToDecimal(cmd.ExecuteScalar() ?? 0m);
        }

        // =====================================================================
        // СНИМОК СОСТОЯНИЯ ДЛЯ БЕНЧМАРКА (неразрушающие замеры)
        // =====================================================================

        public sealed class RiskScoreSnapshot
        {
            public int ScoreID;
            public double Score;
            public string Level = "";
            public string Model = "";
            public string? Json;
            public bool IsFraud;
            public bool Reviewed;
            public int? ReviewedBy;
            public DateTime? ReviewedAt;
            public string? Comment;
            public DateTime ScoredAt;
        }

        public List<RiskScoreSnapshot> SnapshotRiskScores()
        {
            var list = new List<RiskScoreSnapshot>();
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT ScoreID, RiskScore, RiskLevel, ModelVersion, FeatureVectorJSON,
                       IsFraud, ReviewedByAnalyst, ReviewedByUserID, ReviewedAt,
                       AnalystComment, ScoredAt
                FROM dbo.RiskScores;", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new RiskScoreSnapshot
                {
                    ScoreID = reader.GetInt32(0),
                    Score = reader.GetDouble(1),
                    Level = reader.GetString(2),
                    Model = reader.GetString(3),
                    Json = reader.IsDBNull(4) ? null : reader.GetString(4),
                    IsFraud = reader.GetBoolean(5),
                    Reviewed = reader.GetBoolean(6),
                    ReviewedBy = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    ReviewedAt = reader.IsDBNull(8) ? null : reader.GetDateTime(8),
                    Comment = reader.IsDBNull(9) ? null : reader.GetString(9),
                    ScoredAt = reader.GetDateTime(10)
                });
            }
            return list;
        }

        public void RestoreRiskScores(List<RiskScoreSnapshot> snapshot)
        {
            using var connection = OpenConnection();
            using var tx = connection.BeginTransaction();
            try
            {
                using var cmd = new SqlCommand(@"
                    UPDATE dbo.RiskScores
                    SET RiskScore = @score, RiskLevel = @level, ModelVersion = @model,
                        FeatureVectorJSON = @json, IsFraud = @fraud,
                        ReviewedByAnalyst = @reviewed, ReviewedByUserID = @reviewedBy,
                        ReviewedAt = @reviewedAt, AnalystComment = @comment,
                        ScoredAt = @scoredAt
                    WHERE ScoreID = @id;", connection, tx);

                cmd.Parameters.Add("@score", SqlDbType.Float);
                cmd.Parameters.Add("@level", SqlDbType.NVarChar, 20);
                cmd.Parameters.Add("@model", SqlDbType.NVarChar, 50);
                cmd.Parameters.Add("@json", SqlDbType.NVarChar, -1);
                cmd.Parameters.Add("@fraud", SqlDbType.Bit);
                cmd.Parameters.Add("@reviewed", SqlDbType.Bit);
                cmd.Parameters.Add("@reviewedBy", SqlDbType.Int);
                cmd.Parameters.Add("@reviewedAt", SqlDbType.DateTime);
                cmd.Parameters.Add("@comment", SqlDbType.NVarChar, 500);
                cmd.Parameters.Add("@scoredAt", SqlDbType.DateTime);
                cmd.Parameters.Add("@id", SqlDbType.Int);

                foreach (var s in snapshot)
                {
                    cmd.Parameters["@score"].Value = s.Score;
                    cmd.Parameters["@level"].Value = s.Level;
                    cmd.Parameters["@model"].Value = s.Model;
                    cmd.Parameters["@json"].Value = (object?)s.Json ?? DBNull.Value;
                    cmd.Parameters["@fraud"].Value = s.IsFraud;
                    cmd.Parameters["@reviewed"].Value = s.Reviewed;
                    cmd.Parameters["@reviewedBy"].Value = (object?)s.ReviewedBy ?? DBNull.Value;
                    cmd.Parameters["@reviewedAt"].Value = (object?)s.ReviewedAt ?? DBNull.Value;
                    cmd.Parameters["@comment"].Value = (object?)s.Comment ?? DBNull.Value;
                    cmd.Parameters["@scoredAt"].Value = s.ScoredAt;
                    cmd.Parameters["@id"].Value = s.ScoreID;
                    cmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        public int GetMaxAuditLogId()
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand("SELECT ISNULL(MAX(LogID), 0) FROM dbo.AuditLog;", connection);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        public void DeleteAuditLogAfter(int logId)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand("DELETE FROM dbo.AuditLog WHERE LogID > @id;", connection);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = logId;
            cmd.ExecuteNonQuery();
        }

        /// <summary>Последнее известное устройство клиента (для формы операции).</summary>
        public string? GetClientLastDevice(int clientId)
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand(@"
                SELECT TOP 1 t.DeviceID
                FROM dbo.Transactions t
                JOIN dbo.Accounts a ON a.AccountID = t.SenderAccountID
                WHERE a.ClientID = @id AND t.DeviceID IS NOT NULL
                ORDER BY t.TransactionDate DESC;", connection);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = clientId;
            return cmd.ExecuteScalar()?.ToString();
        }

        /// <summary>Счётчик транзакций (для проверок и отчётов).</summary>
        public int GetTransactionCount()
        {
            using var connection = OpenConnection();
            using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.Transactions;", connection);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }
}

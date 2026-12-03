/* ============================================================================
   TransactionMonitor — Курсовой проект по дисциплине «Технологии программирования»
   ГБОУ ВО НГИЭУ, институт ИТиСС, кафедра «Информационные системы и технологии»
   Студент: Трефилов Е. А., группа Б-24ИВО-2.  Руководитель: доц. Балдов Д. В.

   Файл: 01_Schema_And_Objects.sql
   Назначение: полное пересоздание базы данных TransactionMonitoring
               (SQL Server, .\SQLEXPRESS, COLLATE Cyrillic_General_CI_AS)
   Состав: 10 таблиц (3НФ), ограничения целостности, индексы,
           4 представления, 3 хранимые процедуры, 2 триггера,
           3 роли БД + 3 пользователя БД (для главы 4 пояснительной записки).

   ВНИМАНИЕ: скрипт УДАЛЯЕТ существующую базу данных TransactionMonitoring.
   Резервная копия старой БД сохранена в C:\TransactionMonitor\Database\backup\
   ============================================================================ */

SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* ---------------------------------------------------------------------------
   0. Пересоздание базы данных
   --------------------------------------------------------------------------- */
USE [master];
GO

IF DB_ID(N'TransactionMonitoring') IS NOT NULL
BEGIN
    ALTER DATABASE [TransactionMonitoring] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE [TransactionMonitoring];
END
GO

CREATE DATABASE [TransactionMonitoring]
    COLLATE Cyrillic_General_CI_AS;
GO

ALTER DATABASE [TransactionMonitoring] SET RECOVERY SIMPLE;
GO

USE [TransactionMonitoring];
GO

/* ---------------------------------------------------------------------------
   1. ТАБЛИЦЫ
   Порядок создания соответствует зависимостям по внешним ключам.
   --------------------------------------------------------------------------- */

/* --- 1.1. Users — пользователи приложения ---------------------------------- */
CREATE TABLE dbo.Users
(
    UserID          INT             IDENTITY(1,1)   NOT NULL,
    Username        NVARCHAR(50)                    NOT NULL,
    PasswordSalt    NVARCHAR(64)                    NOT NULL,
    PasswordHash    NVARCHAR(64)                    NOT NULL,
    FullName        NVARCHAR(150)                   NOT NULL,
    Role            NVARCHAR(20)                    NOT NULL,
    Email           NVARCHAR(100)                   NULL,
    IsActive        BIT                             NOT NULL CONSTRAINT DF_Users_IsActive    DEFAULT (1),
    CreatedAt       DATETIME                        NOT NULL CONSTRAINT DF_Users_CreatedAt   DEFAULT (GETDATE()),
    LastLoginAt     DATETIME                        NULL,
    CONSTRAINT PK_Users              PRIMARY KEY CLUSTERED (UserID),
    CONSTRAINT UQ_Users_Username     UNIQUE (Username),
    CONSTRAINT CK_Users_Role         CHECK (Role IN (N'Admin', N'Analyst', N'Operator')),
    CONSTRAINT CK_Users_HashFormat   CHECK (LEN(PasswordHash) = 64 AND PasswordHash NOT LIKE N'%[^0-9a-f]%'),
    CONSTRAINT CK_Users_SaltFormat   CHECK (LEN(PasswordSalt) = 32 AND PasswordSalt NOT LIKE N'%[^0-9a-f]%')
);
GO

-- Фильтрованный уникальный индекс: электронная почта уникальна, но NULL-значения не конфликтуют
CREATE UNIQUE NONCLUSTERED INDEX UX_Users_Email
    ON dbo.Users (Email)
    WHERE Email IS NOT NULL;
GO

/* --- 1.2. Clients — клиенты банка ------------------------------------------ */
CREATE TABLE dbo.Clients
(
    ClientID            INT             IDENTITY(1,1)   NOT NULL,
    FullName            NVARCHAR(150)                   NOT NULL,
    Phone               NVARCHAR(20)                    NOT NULL,
    Email               NVARCHAR(100)                   NULL,
    PassportSeries      NCHAR(4)                        NOT NULL,
    PassportNumber      NCHAR(6)                        NOT NULL,
    DateOfBirth         DATE                            NOT NULL,
    RegistrationDate    DATETIME                        NOT NULL CONSTRAINT DF_Clients_RegistrationDate DEFAULT (GETDATE()),
    IsBlocked           BIT                             NOT NULL CONSTRAINT DF_Clients_IsBlocked        DEFAULT (0),
    ScoringScore        FLOAT                           NOT NULL CONSTRAINT DF_Clients_ScoringScore     DEFAULT (0.20),
    CONSTRAINT PK_Clients               PRIMARY KEY CLUSTERED (ClientID),
    CONSTRAINT UQ_Clients_Phone         UNIQUE (Phone),
    CONSTRAINT UQ_Clients_Passport      UNIQUE (PassportSeries, PassportNumber),
    CONSTRAINT CK_Clients_Phone         CHECK (Phone LIKE N'+7[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]'),
    CONSTRAINT CK_Clients_PassportSer   CHECK (PassportSeries LIKE N'[0-9][0-9][0-9][0-9]'),
    CONSTRAINT CK_Clients_PassportNum   CHECK (PassportNumber LIKE N'[0-9][0-9][0-9][0-9][0-9][0-9]'),
    CONSTRAINT CK_Clients_DateOfBirth   CHECK (DateOfBirth >= '1930-01-01'
                                               AND DateOfBirth <= DATEADD(YEAR, -14, CAST(GETDATE() AS DATE))),
    CONSTRAINT CK_Clients_ScoringScore  CHECK (ScoringScore >= 0.0 AND ScoringScore <= 1.0),
    CONSTRAINT CK_Clients_DobBeforeReg  CHECK (DateOfBirth < CAST(RegistrationDate AS DATE))
);
GO

-- Фильтрованный уникальный индекс по Email (обход особенности MS SQL: UNIQUE не допускает несколько NULL)
CREATE UNIQUE NONCLUSTERED INDEX UX_Clients_Email
    ON dbo.Clients (Email)
    WHERE Email IS NOT NULL;
GO

/* --- 1.3. Accounts — банковские счета клиентов ----------------------------- */
CREATE TABLE dbo.Accounts
(
    AccountID       INT             IDENTITY(1,1)   NOT NULL,
    ClientID        INT                             NOT NULL,
    AccountNumber   NVARCHAR(20)                    NOT NULL,
    Balance         DECIMAL(18,2)                   NOT NULL CONSTRAINT DF_Accounts_Balance   DEFAULT (0.00),
    Currency        NCHAR(3)                        NOT NULL CONSTRAINT DF_Accounts_Currency  DEFAULT (N'RUB'),
    OpenDate        DATE                            NOT NULL CONSTRAINT DF_Accounts_OpenDate  DEFAULT (CAST(GETDATE() AS DATE)),
    Status          NVARCHAR(20)                    NOT NULL CONSTRAINT DF_Accounts_Status    DEFAULT (N'Active'),
    AccountType     NVARCHAR(30)                    NOT NULL,
    CONSTRAINT PK_Accounts              PRIMARY KEY CLUSTERED (AccountID),
    CONSTRAINT UQ_Accounts_Number       UNIQUE (AccountNumber),
    CONSTRAINT FK_Accounts_Clients      FOREIGN KEY (ClientID) REFERENCES dbo.Clients (ClientID) ON DELETE NO ACTION,
    CONSTRAINT CK_Accounts_Number       CHECK (LEN(AccountNumber) = 20 AND AccountNumber NOT LIKE N'%[^0-9]%'),
    CONSTRAINT CK_Accounts_Currency     CHECK (Currency IN (N'RUB', N'USD', N'EUR', N'CNY')),
    CONSTRAINT CK_Accounts_Status       CHECK (Status IN (N'Active', N'Frozen', N'Closed')),
    CONSTRAINT CK_Accounts_Type         CHECK (AccountType IN (N'Debit', N'Credit', N'Savings', N'Corporate')),
    CONSTRAINT CK_Accounts_Balance      CHECK (AccountType = N'Credit' OR Balance >= 0.00),
    -- Кредитный счёт допускает овердрафт, но не более установленного лимита
    CONSTRAINT CK_Accounts_CreditLimit  CHECK (AccountType <> N'Credit' OR Balance >= -300000.00)
);
GO

/* --- 1.4. Counterparties — внешние контрагенты ----------------------------- */
CREATE TABLE dbo.Counterparties
(
    CounterpartyID      INT             IDENTITY(1,1)   NOT NULL,
    Name                NVARCHAR(200)                   NOT NULL,
    TaxID               NVARCHAR(12)                    NOT NULL,
    ActivityCategory    NVARCHAR(100)                   NULL,
    RiskLevel           NVARCHAR(20)                    NOT NULL CONSTRAINT DF_Counterparties_RiskLevel    DEFAULT (N'Low'),
    IsBlacklisted       BIT                             NOT NULL CONSTRAINT DF_Counterparties_Blacklisted  DEFAULT (0),
    CountryOfRegistry   NVARCHAR(50)                    NOT NULL CONSTRAINT DF_Counterparties_Country      DEFAULT (N'Russia'),
    AddedDate           DATETIME                        NOT NULL CONSTRAINT DF_Counterparties_AddedDate    DEFAULT (GETDATE()),
    CONSTRAINT PK_Counterparties            PRIMARY KEY CLUSTERED (CounterpartyID),
    CONSTRAINT UQ_Counterparties_TaxID      UNIQUE (TaxID),
    CONSTRAINT CK_Counterparties_TaxID      CHECK (LEN(TaxID) IN (10, 12) AND TaxID NOT LIKE N'%[^0-9]%'),
    CONSTRAINT CK_Counterparties_RiskLevel  CHECK (RiskLevel IN (N'Low', N'Medium', N'High', N'Critical'))
);
GO

/* --- 1.5. MLModels — реестр моделей машинного обучения --------------------- */
CREATE TABLE dbo.MLModels
(
    ModelID                 INT             IDENTITY(1,1)   NOT NULL,
    ModelVersion            NVARCHAR(50)                    NOT NULL,
    AlgorithmName           NVARCHAR(100)                   NOT NULL,
    TrainedAt               DATETIME                        NOT NULL CONSTRAINT DF_MLModels_TrainedAt  DEFAULT (GETDATE()),
    TrainingSamplesCount    INT                             NOT NULL,
    Accuracy                FLOAT                           NOT NULL,
    PrecisionScore          FLOAT                           NOT NULL,
    RecallScore             FLOAT                           NOT NULL,
    F1Score                 FLOAT                           NOT NULL,
    RocAuc                  FLOAT                           NOT NULL,
    ModelFilePath           NVARCHAR(260)                   NULL,
    IsActive                BIT                             NOT NULL CONSTRAINT DF_MLModels_IsActive   DEFAULT (0),
    Notes                   NVARCHAR(500)                   NULL,
    CONSTRAINT PK_MLModels                  PRIMARY KEY CLUSTERED (ModelID),
    CONSTRAINT UQ_MLModels_Version          UNIQUE (ModelVersion),
    CONSTRAINT CK_MLModels_Samples          CHECK (TrainingSamplesCount >= 0),
    CONSTRAINT CK_MLModels_Accuracy         CHECK (Accuracy         BETWEEN 0.0 AND 1.0),
    CONSTRAINT CK_MLModels_Precision        CHECK (PrecisionScore   BETWEEN 0.0 AND 1.0),
    CONSTRAINT CK_MLModels_Recall           CHECK (RecallScore      BETWEEN 0.0 AND 1.0),
    CONSTRAINT CK_MLModels_F1               CHECK (F1Score          BETWEEN 0.0 AND 1.0),
    CONSTRAINT CK_MLModels_RocAuc           CHECK (RocAuc           BETWEEN 0.0 AND 1.0)
);
GO

/* --- 1.6. RiskLabels — справочник меток риска (на русском языке) ----------- */
CREATE TABLE dbo.RiskLabels
(
    LabelID     INT             IDENTITY(1,1)   NOT NULL,
    LabelCode   NVARCHAR(50)                    NOT NULL,
    LabelName   NVARCHAR(100)                   NOT NULL,
    Description NVARCHAR(300)                   NULL,
    Severity    NVARCHAR(20)                    NOT NULL CONSTRAINT DF_RiskLabels_Severity DEFAULT (N'Medium'),
    CONSTRAINT PK_RiskLabels            PRIMARY KEY CLUSTERED (LabelID),
    CONSTRAINT UQ_RiskLabels_Code       UNIQUE (LabelCode),
    CONSTRAINT UQ_RiskLabels_Name       UNIQUE (LabelName),
    CONSTRAINT CK_RiskLabels_Severity   CHECK (Severity IN (N'Low', N'Medium', N'High', N'Critical'))
);
GO

/* --- 1.7. Transactions — денежные операции --------------------------------- */
CREATE TABLE dbo.Transactions
(
    TransactionID       INT             IDENTITY(1,1)   NOT NULL,
    SenderAccountID     INT                             NOT NULL,
    ReceiverAccountID   INT                             NULL,
    CounterpartyID      INT                             NULL,
    Amount              DECIMAL(18,2)                   NOT NULL,
    TransactionDate     DATETIME                        NOT NULL CONSTRAINT DF_Transactions_Date    DEFAULT (GETDATE()),
    TransactionType     NVARCHAR(50)                    NOT NULL,
    Status              NVARCHAR(30)                    NOT NULL CONSTRAINT DF_Transactions_Status  DEFAULT (N'Completed'),
    Description         NVARCHAR(300)                   NULL,
    IPAddress           NVARCHAR(45)                    NULL,
    DeviceID            NVARCHAR(100)                   NULL,
    CONSTRAINT PK_Transactions                  PRIMARY KEY CLUSTERED (TransactionID),
    CONSTRAINT FK_Transactions_Sender           FOREIGN KEY (SenderAccountID)   REFERENCES dbo.Accounts (AccountID)        ON DELETE NO ACTION,
    CONSTRAINT FK_Transactions_Receiver         FOREIGN KEY (ReceiverAccountID) REFERENCES dbo.Accounts (AccountID)        ON DELETE NO ACTION,
    CONSTRAINT FK_Transactions_Counterparty     FOREIGN KEY (CounterpartyID)    REFERENCES dbo.Counterparties (CounterpartyID) ON DELETE NO ACTION,
    CONSTRAINT CK_Transactions_Amount           CHECK (Amount > 0),
    CONSTRAINT CK_Transactions_Type             CHECK (TransactionType IN (N'Transfer', N'Payment', N'Withdrawal', N'Deposit')),
    CONSTRAINT CK_Transactions_Status           CHECK (Status IN (N'Completed', N'Pending', N'Rejected', N'Cancelled')),
    -- Бизнес-правило: состав участников операции определяется её типом
    CONSTRAINT CK_Transactions_Participants     CHECK (
           (TransactionType = N'Transfer'
                AND ReceiverAccountID IS NOT NULL
                AND CounterpartyID IS NULL
                AND SenderAccountID <> ReceiverAccountID)
        OR (TransactionType = N'Payment'
                AND CounterpartyID IS NOT NULL
                AND ReceiverAccountID IS NULL)
        OR (TransactionType IN (N'Withdrawal', N'Deposit')
                AND ReceiverAccountID IS NULL
                AND CounterpartyID IS NULL)
    )
);
GO

/* --- 1.8. RiskScores — результаты скоринга транзакций ---------------------- */
CREATE TABLE dbo.RiskScores
(
    ScoreID             INT             IDENTITY(1,1)   NOT NULL,
    TransactionID       INT                             NOT NULL,
    RiskScore           FLOAT                           NOT NULL,
    RiskLevel           NVARCHAR(20)                    NOT NULL,
    ModelVersion        NVARCHAR(50)                    NOT NULL CONSTRAINT DF_RiskScores_ModelVersion DEFAULT (N'FastTree_MLNet_v1.0'),
    FeatureVectorJSON   NVARCHAR(MAX)                   NULL,
    ScoredAt            DATETIME                        NOT NULL CONSTRAINT DF_RiskScores_ScoredAt     DEFAULT (GETDATE()),
    IsFraud             BIT                             NOT NULL CONSTRAINT DF_RiskScores_IsFraud      DEFAULT (0),
    ReviewedByAnalyst   BIT                             NOT NULL CONSTRAINT DF_RiskScores_Reviewed     DEFAULT (0),
    ReviewedByUserID    INT                             NULL,
    ReviewedAt          DATETIME                        NULL,
    AnalystComment      NVARCHAR(500)                   NULL,
    CONSTRAINT PK_RiskScores                PRIMARY KEY CLUSTERED (ScoreID),
    CONSTRAINT UQ_RiskScores_Transaction    UNIQUE (TransactionID),
    CONSTRAINT FK_RiskScores_Transactions   FOREIGN KEY (TransactionID)    REFERENCES dbo.Transactions (TransactionID) ON DELETE CASCADE,
    CONSTRAINT FK_RiskScores_MLModels       FOREIGN KEY (ModelVersion)     REFERENCES dbo.MLModels (ModelVersion)      ON UPDATE CASCADE,
    CONSTRAINT FK_RiskScores_Users          FOREIGN KEY (ReviewedByUserID) REFERENCES dbo.Users (UserID)              ON DELETE NO ACTION,
    CONSTRAINT CK_RiskScores_ScoreRange     CHECK (RiskScore >= 0.0 AND RiskScore <= 1.0),
    CONSTRAINT CK_RiskScores_Json           CHECK (FeatureVectorJSON IS NULL OR ISJSON(FeatureVectorJSON) = 1),
    -- Единое правило согласованности числового скора и уровня риска
    CONSTRAINT CK_RiskScores_LevelMatchesScore CHECK (
           (RiskLevel = N'Low'      AND RiskScore >= 0.00 AND RiskScore < 0.25)
        OR (RiskLevel = N'Medium'   AND RiskScore >= 0.25 AND RiskScore < 0.50)
        OR (RiskLevel = N'High'     AND RiskScore >= 0.50 AND RiskScore < 0.75)
        OR (RiskLevel = N'Critical' AND RiskScore >= 0.75 AND RiskScore <= 1.00)
    )
);
GO

/* --- 1.9. TransactionLabels — связь «многие ко многим» --------------------- */
CREATE TABLE dbo.TransactionLabels
(
    TransactionID   INT             NOT NULL,
    LabelID         INT             NOT NULL,
    AssignedAt      DATETIME        NOT NULL CONSTRAINT DF_TransactionLabels_AssignedAt DEFAULT (GETDATE()),
    AssignedBy      NVARCHAR(50)    NOT NULL CONSTRAINT DF_TransactionLabels_AssignedBy DEFAULT (N'System'),
    CONSTRAINT PK_TransactionLabels             PRIMARY KEY CLUSTERED (TransactionID, LabelID),
    CONSTRAINT FK_TransactionLabels_Transactions FOREIGN KEY (TransactionID) REFERENCES dbo.Transactions (TransactionID) ON DELETE CASCADE,
    CONSTRAINT FK_TransactionLabels_RiskLabels   FOREIGN KEY (LabelID)       REFERENCES dbo.RiskLabels (LabelID)         ON DELETE CASCADE
);
GO

/* --- 1.10. AuditLog — журнал действий пользователей и системных событий ---- */
CREATE TABLE dbo.AuditLog
(
    LogID       INT             IDENTITY(1,1)   NOT NULL,
    UserID      INT                             NULL,
    Username    NVARCHAR(50)                    NOT NULL,
    ActionType  NVARCHAR(50)                    NOT NULL,
    EntityName  NVARCHAR(50)                    NULL,
    EntityID    INT                             NULL,
    Details     NVARCHAR(500)                   NULL,
    CreatedAt   DATETIME                        NOT NULL CONSTRAINT DF_AuditLog_CreatedAt DEFAULT (GETDATE()),
    CONSTRAINT PK_AuditLog          PRIMARY KEY CLUSTERED (LogID),
    CONSTRAINT FK_AuditLog_Users    FOREIGN KEY (UserID) REFERENCES dbo.Users (UserID) ON DELETE SET NULL
);
GO

/* ---------------------------------------------------------------------------
   2. ПРИКЛАДНЫЕ ИНДЕКСЫ
   --------------------------------------------------------------------------- */
CREATE NONCLUSTERED INDEX IX_Accounts_ClientID
    ON dbo.Accounts (ClientID);
GO

CREATE NONCLUSTERED INDEX IX_Transactions_SenderDate
    ON dbo.Transactions (SenderAccountID, TransactionDate DESC);
GO

CREATE NONCLUSTERED INDEX IX_Transactions_Receiver
    ON dbo.Transactions (ReceiverAccountID);
GO

CREATE NONCLUSTERED INDEX IX_Transactions_Counterparty
    ON dbo.Transactions (CounterpartyID);
GO

CREATE NONCLUSTERED INDEX IX_Transactions_DateStatus
    ON dbo.Transactions (TransactionDate DESC, Status);
GO

CREATE NONCLUSTERED INDEX IX_RiskScores_LevelReviewed
    ON dbo.RiskScores (RiskLevel, ReviewedByAnalyst);
GO

CREATE NONCLUSTERED INDEX IX_RiskScores_ScoreDesc
    ON dbo.RiskScores (RiskScore DESC);
GO

CREATE NONCLUSTERED INDEX IX_Counterparties_BlacklistRisk
    ON dbo.Counterparties (IsBlacklisted, RiskLevel);
GO

CREATE NONCLUSTERED INDEX IX_TransactionLabels_LabelID
    ON dbo.TransactionLabels (LabelID);
GO

CREATE NONCLUSTERED INDEX IX_AuditLog_CreatedAt
    ON dbo.AuditLog (CreatedAt DESC);
GO

/* ---------------------------------------------------------------------------
   3. ПРЕДСТАВЛЕНИЯ
   --------------------------------------------------------------------------- */
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* 3.1. Полная карточка транзакции */
CREATE VIEW dbo.vw_TransactionFullDetails
AS
SELECT
    t.TransactionID,
    t.TransactionDate,
    t.TransactionType,
    t.Status,
    t.Amount,
    t.Description,
    t.IPAddress,
    t.DeviceID,
    sa.AccountID            AS SenderAccountID,
    sa.AccountNumber        AS SenderAccountNumber,
    sc.ClientID             AS SenderClientID,
    sc.FullName             AS SenderClientName,
    ra.AccountID            AS ReceiverAccountID,
    ra.AccountNumber        AS ReceiverAccountNumber,
    rc.ClientID             AS ReceiverClientID,
    rc.FullName             AS ReceiverClientName,
    cp.CounterpartyID,
    cp.Name                 AS CounterpartyName,
    cp.CountryOfRegistry    AS CounterpartyCountry,
    cp.RiskLevel            AS CounterpartyRiskLevel,
    cp.IsBlacklisted        AS CounterpartyIsBlacklisted,
    rs.ScoreID,
    rs.RiskScore,
    rs.RiskLevel,
    rs.ModelVersion,
    rs.IsFraud,
    rs.ReviewedByAnalyst,
    ru.FullName             AS ReviewedByAnalystName,
    rs.ReviewedAt,
    rs.AnalystComment,
    rs.ScoredAt,
    lbl.Labels              AS RiskLabelsList
FROM dbo.Transactions AS t
LEFT JOIN dbo.Accounts       AS sa ON sa.AccountID      = t.SenderAccountID
LEFT JOIN dbo.Clients        AS sc ON sc.ClientID       = sa.ClientID
LEFT JOIN dbo.Accounts       AS ra ON ra.AccountID      = t.ReceiverAccountID
LEFT JOIN dbo.Clients        AS rc ON rc.ClientID       = ra.ClientID
LEFT JOIN dbo.Counterparties AS cp ON cp.CounterpartyID = t.CounterpartyID
LEFT JOIN dbo.RiskScores     AS rs ON rs.TransactionID  = t.TransactionID
LEFT JOIN dbo.Users          AS ru ON ru.UserID         = rs.ReviewedByUserID
OUTER APPLY
(
    SELECT STRING_AGG(rl.LabelName, N', ') WITHIN GROUP (ORDER BY rl.LabelName) AS Labels
    FROM dbo.TransactionLabels AS tl
    JOIN dbo.RiskLabels        AS rl ON rl.LabelID = tl.LabelID
    WHERE tl.TransactionID = t.TransactionID
) AS lbl;
GO

/* 3.2. Непроверенные операции высокого и критического уровня риска */
CREATE VIEW dbo.vw_HighRiskAlerts
AS
SELECT
    rs.ScoreID,
    rs.TransactionID,
    t.TransactionDate,
    t.Amount,
    t.TransactionType,
    t.Status,
    sc.FullName         AS SenderClientName,
    sc.Phone            AS SenderPhone,
    sa.AccountNumber    AS SenderAccountNumber,
    cp.Name             AS CounterpartyName,
    cp.CountryOfRegistry AS CounterpartyCountry,
    cp.IsBlacklisted    AS CounterpartyIsBlacklisted,
    rs.RiskScore,
    rs.RiskLevel,
    rs.ModelVersion,
    rs.ScoredAt,
    DATEDIFF(HOUR, rs.ScoredAt, GETDATE()) AS HoursInQueue
FROM dbo.RiskScores AS rs
JOIN dbo.Transactions   AS t  ON t.TransactionID  = rs.TransactionID
JOIN dbo.Accounts       AS sa ON sa.AccountID     = t.SenderAccountID
JOIN dbo.Clients        AS sc ON sc.ClientID      = sa.ClientID
LEFT JOIN dbo.Counterparties AS cp ON cp.CounterpartyID = t.CounterpartyID
WHERE rs.RiskLevel IN (N'High', N'Critical')
  AND rs.ReviewedByAnalyst = 0;
GO

/* 3.3. Сводная аналитика по клиентам */
CREATE VIEW dbo.vw_ClientRiskSummary
AS
WITH AccAgg AS
(
    SELECT ClientID,
           COUNT(*)     AS AccountsCount,
           SUM(Balance) AS TotalBalance
    FROM dbo.Accounts
    GROUP BY ClientID
),
TxAgg AS
(
    SELECT a.ClientID,
           COUNT(t.TransactionID) AS TransactionsCount,
           SUM(t.Amount)          AS TotalTransactionsAmount
    FROM dbo.Transactions AS t
    JOIN dbo.Accounts     AS a ON a.AccountID = t.SenderAccountID
    GROUP BY a.ClientID
),
RiskAgg AS
(
    SELECT a.ClientID,
           AVG(rs.RiskScore) AS AvgRiskScore,
           SUM(CASE WHEN rs.IsFraud = 1 THEN 1 ELSE 0 END) AS FraudCount,
           SUM(CASE WHEN rs.RiskLevel IN (N'High', N'Critical') AND rs.ReviewedByAnalyst = 0
                    THEN 1 ELSE 0 END) AS UnreviewedHighRiskCount
    FROM dbo.RiskScores   AS rs
    JOIN dbo.Transactions AS t ON t.TransactionID = rs.TransactionID
    JOIN dbo.Accounts     AS a ON a.AccountID     = t.SenderAccountID
    GROUP BY a.ClientID
)
SELECT
    c.ClientID,
    c.FullName,
    c.Phone,
    c.Email,
    c.IsBlocked,
    c.ScoringScore,
    c.RegistrationDate,
    ISNULL(acc.AccountsCount, 0)              AS AccountsCount,
    ISNULL(acc.TotalBalance, 0)               AS TotalBalance,
    ISNULL(tx.TransactionsCount, 0)           AS TransactionsCount,
    ISNULL(tx.TotalTransactionsAmount, 0)     AS TotalTransactionsAmount,
    ISNULL(rk.AvgRiskScore, 0)                AS AvgRiskScore,
    ISNULL(rk.FraudCount, 0)                  AS FraudCount,
    ISNULL(rk.UnreviewedHighRiskCount, 0)     AS UnreviewedHighRiskCount
FROM dbo.Clients AS c
LEFT JOIN AccAgg  AS acc ON acc.ClientID = c.ClientID
LEFT JOIN TxAgg   AS tx  ON tx.ClientID  = c.ClientID
LEFT JOIN RiskAgg AS rk  ON rk.ClientID  = c.ClientID;
GO

/* 3.4. Единая строка показателей для дашборда */
CREATE VIEW dbo.vw_DashboardMetrics
AS
SELECT
    (SELECT COUNT(*) FROM dbo.Clients)                                                          AS TotalClients,
    (SELECT COUNT(*) FROM dbo.Clients WHERE IsBlocked = 1)                                      AS BlockedClients,
    (SELECT COUNT(*) FROM dbo.Accounts)                                                         AS TotalAccounts,
    (SELECT COUNT(*) FROM dbo.Accounts WHERE Status = N'Active')                                AS ActiveAccounts,
    (SELECT COUNT(*) FROM dbo.Accounts WHERE Status = N'Frozen')                                AS FrozenAccounts,
    (SELECT ISNULL(SUM(Balance), 0) FROM dbo.Accounts)                                          AS TotalBalance,
    (SELECT COUNT(*) FROM dbo.Counterparties)                                                   AS TotalCounterparties,
    (SELECT COUNT(*) FROM dbo.Counterparties WHERE IsBlacklisted = 1)                           AS BlacklistedCounterparties,
    (SELECT COUNT(*) FROM dbo.Transactions)                                                     AS TotalTransactions,
    (SELECT ISNULL(SUM(Amount), 0) FROM dbo.Transactions WHERE Status = N'Completed')           AS CompletedAmount,
    (SELECT COUNT(*) FROM dbo.Transactions WHERE Status = N'Pending')                           AS PendingTransactions,
    (SELECT COUNT(*) FROM dbo.Transactions WHERE Status = N'Rejected')                          AS RejectedTransactions,
    (SELECT COUNT(*) FROM dbo.Transactions WHERE Status = N'Cancelled')                         AS CancelledTransactions,
    (SELECT COUNT(*) FROM dbo.RiskScores)                                                       AS ScoredTransactions,
    (SELECT ISNULL(AVG(RiskScore), 0) FROM dbo.RiskScores)                                      AS AvgRiskScore,
    (SELECT COUNT(*) FROM dbo.RiskScores WHERE IsFraud = 1)                                     AS FraudCount,
    (SELECT COUNT(*) FROM dbo.RiskScores WHERE RiskLevel IN (N'High', N'Critical')
                                            AND ReviewedByAnalyst = 0)                          AS UnreviewedHighRisk,
    (SELECT COUNT(*) FROM dbo.RiskScores WHERE ReviewedByAnalyst = 1)                           AS ReviewedCount,
    (SELECT COUNT(*) FROM dbo.AuditLog)                                                         AS AuditEvents;
GO

/* ---------------------------------------------------------------------------
   4. ХРАНИМЫЕ ПРОЦЕДУРЫ
   --------------------------------------------------------------------------- */
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* 4.1. Проведение денежной операции.
   Атомарно: проверка блокировки клиента, статуса счетов, достаточности средств,
   изменение балансов и запись транзакции. При невозможности проведения
   операция сохраняется со статусом Rejected без изменения балансов.
   Кредитный счёт допускает овердрафт до -300000.00.                        */
CREATE PROCEDURE dbo.sp_ProcessTransaction
    @SenderAccountID    INT,
    @ReceiverAccountID  INT             = NULL,
    @CounterpartyID     INT             = NULL,
    @Amount             DECIMAL(18,2),
    @TransactionType    NVARCHAR(50),
    @Status             NVARCHAR(30)    = N'Completed',
    @Description        NVARCHAR(300)   = NULL,
    @IPAddress          NVARCHAR(45)    = NULL,
    @DeviceID           NVARCHAR(100)   = NULL,
    @UserID             INT             = NULL,
    @NewTransactionID   INT             OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @SenderClientID     INT,
            @SenderStatus       NVARCHAR(20),
            @SenderBalance      DECIMAL(18,2),
            @SenderAccountType  NVARCHAR(30),
            @SenderBlocked      BIT,
            @ReceiverStatus     NVARCHAR(20),
            @EffectiveStatus    NVARCHAR(30),
            @RejectReason       NVARCHAR(300),
            @Username           NVARCHAR(50) = N'System';

    BEGIN TRY
        IF @Amount IS NULL OR @Amount <= 0
            THROW 50001, N'Сумма операции должна быть больше нуля.', 1;

        IF @TransactionType NOT IN (N'Transfer', N'Payment', N'Withdrawal', N'Deposit')
            THROW 50002, N'Недопустимый тип операции.', 1;

        IF @Status NOT IN (N'Completed', N'Pending', N'Rejected', N'Cancelled')
            THROW 50003, N'Недопустимый статус операции.', 1;

        SELECT @Username = ISNULL(u.Username, N'System')
        FROM dbo.Users AS u
        WHERE u.UserID = @UserID;

        BEGIN TRANSACTION;

        /* --- Сведения о счёте отправителя (с блокировкой строки) --- */
        SELECT @SenderClientID    = a.ClientID,
               @SenderStatus      = a.Status,
               @SenderBalance     = a.Balance,
               @SenderAccountType = a.AccountType,
               @SenderBlocked     = c.IsBlocked
        FROM dbo.Accounts AS a WITH (UPDLOCK, HOLDLOCK)
        JOIN dbo.Clients  AS c ON c.ClientID = a.ClientID
        WHERE a.AccountID = @SenderAccountID;

        IF @SenderClientID IS NULL
            THROW 50004, N'Счёт отправителя не найден.', 1;

        /* --- Сведения о счёте получателя (для перевода) --- */
        IF @TransactionType = N'Transfer'
        BEGIN
            IF @ReceiverAccountID IS NULL
                THROW 50005, N'Для перевода необходимо указать счёт получателя.', 1;

            IF @ReceiverAccountID = @SenderAccountID
                THROW 50006, N'Счета отправителя и получателя должны различаться.', 1;

            SELECT @ReceiverStatus = a.Status
            FROM dbo.Accounts AS a WITH (UPDLOCK, HOLDLOCK)
            WHERE a.AccountID = @ReceiverAccountID;

            IF @ReceiverStatus IS NULL
                THROW 50007, N'Счёт получателя не найден.', 1;
        END

        /* --- Определение фактического статуса операции --- */
        SET @EffectiveStatus = @Status;

        IF @EffectiveStatus = N'Completed'
        BEGIN
            IF @SenderBlocked = 1
            BEGIN
                SET @EffectiveStatus = N'Rejected';
                SET @RejectReason = N'Клиент заблокирован в системе.';
            END
            ELSE IF @SenderStatus <> N'Active'
            BEGIN
                SET @EffectiveStatus = N'Rejected';
                SET @RejectReason = CONCAT(N'Счёт отправителя находится в статусе ', @SenderStatus, N'.');
            END
            ELSE IF @TransactionType = N'Transfer' AND @ReceiverStatus <> N'Active'
            BEGIN
                SET @EffectiveStatus = N'Rejected';
                SET @RejectReason = CONCAT(N'Счёт получателя находится в статусе ', @ReceiverStatus, N'.');
            END
            ELSE IF @TransactionType <> N'Deposit'
            BEGIN
                -- Проверка достаточности средств с учётом кредитного лимита
                IF @SenderAccountType = N'Credit'
                BEGIN
                    IF (@SenderBalance - @Amount) < -300000.00
                    BEGIN
                        SET @EffectiveStatus = N'Rejected';
                        SET @RejectReason = N'Превышен кредитный лимит счёта (максимальный овердрафт 300000 руб.).';
                    END
                END
                ELSE IF (@SenderBalance - @Amount) < 0.00
                BEGIN
                    SET @EffectiveStatus = N'Rejected';
                    SET @RejectReason = N'Недостаточно средств на счёте.';
                END
            END
        END
        ELSE IF @EffectiveStatus = N'Rejected'
        BEGIN
            SET @RejectReason = N'Операция отклонена инициатором.';
        END

        /* --- Регистрация операции --- */
        INSERT INTO dbo.Transactions
            (SenderAccountID, ReceiverAccountID, CounterpartyID, Amount,
             TransactionDate, TransactionType, Status, Description, IPAddress, DeviceID)
        VALUES
            (@SenderAccountID, @ReceiverAccountID, @CounterpartyID, @Amount,
             GETDATE(), @TransactionType, @EffectiveStatus,
             COALESCE(@Description, @RejectReason), @IPAddress, @DeviceID);

        SET @NewTransactionID = CAST(SCOPE_IDENTITY() AS INT);

        /* --- Изменение балансов только для проведённых операций --- */
        IF @EffectiveStatus = N'Completed'
        BEGIN
            IF @TransactionType = N'Deposit'
            BEGIN
                UPDATE dbo.Accounts
                SET Balance = Balance + @Amount
                WHERE AccountID = @SenderAccountID;
            END
            ELSE
            BEGIN
                UPDATE dbo.Accounts
                SET Balance = Balance - @Amount
                WHERE AccountID = @SenderAccountID;

                IF @TransactionType = N'Transfer'
                BEGIN
                    UPDATE dbo.Accounts
                    SET Balance = Balance + @Amount
                    WHERE AccountID = @ReceiverAccountID;
                END
            END
        END

        /* --- Журналирование --- */
        INSERT INTO dbo.AuditLog (UserID, Username, ActionType, EntityName, EntityID, Details)
        VALUES (@UserID, @Username,
                CASE @EffectiveStatus
                     WHEN N'Completed' THEN N'TRANSACTION_COMPLETED'
                     WHEN N'Pending'   THEN N'TRANSACTION_PENDING'
                     WHEN N'Rejected'  THEN N'TRANSACTION_REJECTED'
                     ELSE N'TRANSACTION_CANCELLED'
                END,
                N'Transactions', @NewTransactionID,
                CONCAT(@TransactionType, N' на сумму ', FORMAT(@Amount, N'N2'), N' руб.; статус ', @EffectiveStatus,
                       CASE WHEN @RejectReason IS NULL THEN N'' ELSE CONCAT(N'; причина: ', @RejectReason) END));

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0
            ROLLBACK TRANSACTION;

        THROW;
    END CATCH
END
GO

/* 4.2. Решение аналитика по оценке риска.
   Обновляет RiskScores; если транзакция ожидала проверки (Pending),
   переводит её в Rejected (при IsFraud = 1) либо проводит в Completed.   */
CREATE PROCEDURE dbo.sp_ReviewRiskScore
    @ScoreID        INT,
    @UserID         INT,
    @IsFraud        BIT,
    @AnalystComment NVARCHAR(500) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @TransactionID  INT,
            @TxStatus       NVARCHAR(30),
            @TxType         NVARCHAR(50),
            @TxAmount       DECIMAL(18,2),
            @SenderAccID    INT,
            @ReceiverAccID  INT,
            @SenderType     NVARCHAR(30),
            @SenderBalance  DECIMAL(18,2),
            @Username       NVARCHAR(50),
            @NewStatus      NVARCHAR(30) = NULL,
            @ResultMessage  NVARCHAR(300);

    BEGIN TRY
        IF NOT EXISTS (SELECT 1 FROM dbo.Users WHERE UserID = @UserID)
            THROW 50101, N'Пользователь не найден.', 1;

        BEGIN TRANSACTION;

        SELECT @TransactionID = rs.TransactionID
        FROM dbo.RiskScores AS rs WITH (UPDLOCK, HOLDLOCK)
        WHERE rs.ScoreID = @ScoreID;

        IF @TransactionID IS NULL
            THROW 50102, N'Оценка риска не найдена.', 1;

        SELECT @TxStatus      = t.Status,
               @TxType        = t.TransactionType,
               @TxAmount      = t.Amount,
               @SenderAccID   = t.SenderAccountID,
               @ReceiverAccID = t.ReceiverAccountID
        FROM dbo.Transactions AS t WITH (UPDLOCK, HOLDLOCK)
        WHERE t.TransactionID = @TransactionID;

        SELECT @Username = Username FROM dbo.Users WHERE UserID = @UserID;

        UPDATE dbo.RiskScores
        SET IsFraud           = @IsFraud,
            ReviewedByAnalyst = 1,
            ReviewedByUserID  = @UserID,
            ReviewedAt        = GETDATE(),
            AnalystComment    = COALESCE(@AnalystComment,
                                         CASE WHEN @IsFraud = 1 THEN N'Подтверждено как мошенническая операция.'
                                              ELSE N'Отклонено как ложное срабатывание.' END)
        WHERE ScoreID = @ScoreID;

        /* --- Проведение отложенной операции --- */
        IF @TxStatus = N'Pending'
        BEGIN
            IF @IsFraud = 1
            BEGIN
                SET @NewStatus = N'Rejected';

                UPDATE dbo.Transactions
                SET Status      = N'Rejected',
                    Description = COALESCE(Description, N'') + N' [отклонено аналитиком]'
                WHERE TransactionID = @TransactionID;

                SET @ResultMessage = N'Операция отклонена как мошенническая, балансы не изменены.';
            END
            ELSE
            BEGIN
                SET @NewStatus = N'Completed';

                SELECT @SenderType    = AccountType,
                       @SenderBalance = Balance
                FROM dbo.Accounts WITH (UPDLOCK, HOLDLOCK)
                WHERE AccountID = @SenderAccID;

                IF @TxType = N'Deposit'
                BEGIN
                    UPDATE dbo.Accounts SET Balance = Balance + @TxAmount WHERE AccountID = @SenderAccID;
                END
                ELSE
                BEGIN
                    IF @SenderType = N'Credit' AND (@SenderBalance - @TxAmount) < -300000.00
                        THROW 50103, N'Недостаточно средств для проведения операции после проверки аналитиком.', 1;

                    IF @SenderType <> N'Credit' AND (@SenderBalance - @TxAmount) < 0.00
                        THROW 50104, N'Недостаточно средств для проведения операции после проверки аналитиком.', 1;

                    UPDATE dbo.Accounts SET Balance = Balance - @TxAmount WHERE AccountID = @SenderAccID;

                    IF @TxType = N'Transfer' AND @ReceiverAccID IS NOT NULL
                        UPDATE dbo.Accounts SET Balance = Balance + @TxAmount WHERE AccountID = @ReceiverAccID;
                END

                UPDATE dbo.Transactions
                SET Status      = N'Completed',
                    Description = COALESCE(Description, N'') + N' [подтверждено аналитиком]'
                WHERE TransactionID = @TransactionID;

                SET @ResultMessage = N'Операция проведена, балансы счетов обновлены.';
            END
        END
        ELSE
        BEGIN
            SET @ResultMessage = CONCAT(N'Статус операции ', @TxStatus, N' не изменялся.');
        END

        INSERT INTO dbo.AuditLog (UserID, Username, ActionType, EntityName, EntityID, Details)
        VALUES (@UserID, @Username, N'RISK_SCORE_REVIEWED', N'RiskScores', @ScoreID,
                CONCAT(N'Транзакция #', @TransactionID,
                       CASE WHEN @IsFraud = 1 THEN N': мошенничество подтверждено' ELSE N': ложное срабатывание' END,
                       N'. ', @ResultMessage));

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0
            ROLLBACK TRANSACTION;

        THROW;
    END CATCH
END
GO

/* 4.3. Запись события в журнал аудита */
CREATE PROCEDURE dbo.sp_LogAuditEvent
    @UserID     INT             = NULL,
    @Username   NVARCHAR(50),
    @ActionType NVARCHAR(50),
    @EntityName NVARCHAR(50)    = NULL,
    @EntityID   INT             = NULL,
    @Details    NVARCHAR(500)   = NULL
AS
BEGIN
    SET NOCOUNT ON;

    INSERT INTO dbo.AuditLog (UserID, Username, ActionType, EntityName, EntityID, Details, CreatedAt)
    VALUES (@UserID, @Username, @ActionType, @EntityName, @EntityID, @Details, GETDATE());
END
GO

/* ---------------------------------------------------------------------------
   5. ТРИГГЕРЫ АУДИТА
   --------------------------------------------------------------------------- */
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* 5.1. Контрагенты: чёрный список и уровень риска */
CREATE TRIGGER dbo.trg_Counterparties_Audit
ON dbo.Counterparties
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    INSERT INTO dbo.AuditLog (UserID, Username, ActionType, EntityName, EntityID, Details)
    SELECT
        NULL,
        N'System (trigger)',
        CASE
            WHEN i.IsBlacklisted <> d.IsBlacklisted AND i.IsBlacklisted = 1 THEN N'COUNTERPARTY_BLACKLISTED'
            WHEN i.IsBlacklisted <> d.IsBlacklisted AND i.IsBlacklisted = 0 THEN N'COUNTERPARTY_UNBLACKLISTED'
            ELSE N'COUNTERPARTY_RISKLEVEL_CHANGED'
        END,
        N'Counterparties',
        i.CounterpartyID,
        LEFT(CONCAT(
            N'Контрагент "', i.Name, N'": ',
            CASE WHEN i.IsBlacklisted <> d.IsBlacklisted
                 THEN CONCAT(N'чёрный список ', CAST(d.IsBlacklisted AS NVARCHAR(1)),
                             N' -> ', CAST(i.IsBlacklisted AS NVARCHAR(1)), N'. ')
                 ELSE N'' END,
            CASE WHEN i.RiskLevel <> d.RiskLevel
                 THEN CONCAT(N'уровень риска ', d.RiskLevel, N' -> ', i.RiskLevel, N'.')
                 ELSE N'' END
        ), 500)
    FROM inserted AS i
    JOIN deleted  AS d ON d.CounterpartyID = i.CounterpartyID
    WHERE i.IsBlacklisted <> d.IsBlacklisted
       OR i.RiskLevel     <> d.RiskLevel;
END
GO

/* 5.2. Клиенты: блокировка и разблокировка */
CREATE TRIGGER dbo.trg_Clients_AuditBlock
ON dbo.Clients
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    INSERT INTO dbo.AuditLog (UserID, Username, ActionType, EntityName, EntityID, Details)
    SELECT
        NULL,
        N'System (trigger)',
        CASE WHEN i.IsBlocked = 1 THEN N'CLIENT_BLOCKED' ELSE N'CLIENT_UNBLOCKED' END,
        N'Clients',
        i.ClientID,
        LEFT(CONCAT(
            N'Клиент "', i.FullName, N'" ',
            CASE WHEN i.IsBlocked = 1 THEN N'заблокирован.' ELSE N'разблокирован.' END,
            N' Прежнее значение: ', CAST(d.IsBlocked AS NVARCHAR(1)), N'.'
        ), 500)
    FROM inserted AS i
    JOIN deleted  AS d ON d.ClientID = i.ClientID
    WHERE i.IsBlocked <> d.IsBlocked;
END
GO

/* ---------------------------------------------------------------------------
   6. РОЛИ И ПОЛЬЗОВАТЕЛИ БАЗЫ ДАННЫХ (разграничение прав доступа)
   --------------------------------------------------------------------------- */
CREATE ROLE role_tm_admin;
GO
CREATE ROLE role_tm_analyst;
GO
CREATE ROLE role_tm_operator;
GO

/* --- 6.1. Администратор: полный доступ к данным и объектам --- */
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.Users             TO role_tm_admin;
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.Clients           TO role_tm_admin;
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.Accounts          TO role_tm_admin;
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.Counterparties    TO role_tm_admin;
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.Transactions      TO role_tm_admin;
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.RiskScores        TO role_tm_admin;
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.RiskLabels        TO role_tm_admin;
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.TransactionLabels TO role_tm_admin;
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.MLModels          TO role_tm_admin;
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.AuditLog          TO role_tm_admin;
GRANT SELECT ON dbo.vw_TransactionFullDetails TO role_tm_admin;
GRANT SELECT ON dbo.vw_HighRiskAlerts         TO role_tm_admin;
GRANT SELECT ON dbo.vw_ClientRiskSummary      TO role_tm_admin;
GRANT SELECT ON dbo.vw_DashboardMetrics       TO role_tm_admin;
GRANT EXECUTE ON dbo.sp_ProcessTransaction TO role_tm_admin;
GRANT EXECUTE ON dbo.sp_ReviewRiskScore    TO role_tm_admin;
GRANT EXECUTE ON dbo.sp_LogAuditEvent      TO role_tm_admin;
GO

/* --- 6.2. Аналитик: чтение данных, проверка рисков, журнал --- */
GRANT SELECT ON dbo.Clients           TO role_tm_analyst;
GRANT SELECT ON dbo.Accounts          TO role_tm_analyst;
GRANT SELECT ON dbo.Counterparties    TO role_tm_analyst;
GRANT SELECT ON dbo.Transactions      TO role_tm_analyst;
GRANT SELECT ON dbo.RiskScores        TO role_tm_analyst;
GRANT SELECT ON dbo.RiskLabels        TO role_tm_analyst;
GRANT SELECT ON dbo.TransactionLabels TO role_tm_analyst;
GRANT SELECT ON dbo.MLModels          TO role_tm_analyst;
GRANT SELECT ON dbo.AuditLog          TO role_tm_analyst;
GRANT UPDATE ON dbo.RiskScores        TO role_tm_analyst;
GRANT INSERT ON dbo.AuditLog          TO role_tm_analyst;
GRANT SELECT ON dbo.vw_TransactionFullDetails TO role_tm_analyst;
GRANT SELECT ON dbo.vw_HighRiskAlerts         TO role_tm_analyst;
GRANT SELECT ON dbo.vw_ClientRiskSummary      TO role_tm_analyst;
GRANT SELECT ON dbo.vw_DashboardMetrics       TO role_tm_analyst;
GRANT EXECUTE ON dbo.sp_ReviewRiskScore TO role_tm_analyst;
GRANT EXECUTE ON dbo.sp_LogAuditEvent   TO role_tm_analyst;
-- Запреты: учётные записи недоступны, справочники и операции не изменяются
DENY SELECT ON dbo.Users TO role_tm_analyst;
DENY INSERT, UPDATE, DELETE ON dbo.Clients        TO role_tm_analyst;
DENY INSERT, UPDATE, DELETE ON dbo.Accounts       TO role_tm_analyst;
DENY INSERT, UPDATE, DELETE ON dbo.Counterparties TO role_tm_analyst;
DENY INSERT, UPDATE, DELETE ON dbo.Transactions   TO role_tm_analyst;
DENY INSERT, UPDATE, DELETE ON dbo.MLModels       TO role_tm_analyst;
DENY DELETE ON dbo.AuditLog    TO role_tm_analyst;
DENY DELETE ON dbo.RiskScores  TO role_tm_analyst;
GO

/* --- 6.3. Оператор: регистрация операций, просмотр справочников --- */
GRANT SELECT ON dbo.Clients           TO role_tm_operator;
GRANT SELECT ON dbo.Accounts          TO role_tm_operator;
GRANT SELECT ON dbo.Counterparties    TO role_tm_operator;
GRANT SELECT ON dbo.Transactions      TO role_tm_operator;
GRANT SELECT ON dbo.RiskScores        TO role_tm_operator;
GRANT SELECT ON dbo.RiskLabels        TO role_tm_operator;
GRANT SELECT ON dbo.TransactionLabels TO role_tm_operator;
GRANT INSERT ON dbo.Transactions      TO role_tm_operator;
GRANT INSERT ON dbo.AuditLog          TO role_tm_operator;
GRANT SELECT ON dbo.vw_TransactionFullDetails TO role_tm_operator;
GRANT SELECT ON dbo.vw_DashboardMetrics       TO role_tm_operator;
GRANT EXECUTE ON dbo.sp_ProcessTransaction TO role_tm_operator;
GRANT EXECUTE ON dbo.sp_LogAuditEvent      TO role_tm_operator;
-- Запреты: персональные данные учётных записей, реестр моделей, правка истории
DENY SELECT ON dbo.Users    TO role_tm_operator;
DENY SELECT ON dbo.MLModels TO role_tm_operator;
DENY SELECT ON dbo.AuditLog TO role_tm_operator;
DENY SELECT ON dbo.vw_HighRiskAlerts    TO role_tm_operator;
DENY SELECT ON dbo.vw_ClientRiskSummary TO role_tm_operator;
DENY UPDATE, DELETE ON dbo.Transactions TO role_tm_operator;
DENY INSERT, UPDATE, DELETE ON dbo.Clients        TO role_tm_operator;
DENY INSERT, UPDATE, DELETE ON dbo.Accounts       TO role_tm_operator;
DENY INSERT, UPDATE, DELETE ON dbo.Counterparties TO role_tm_operator;
DENY INSERT, UPDATE, DELETE ON dbo.RiskScores     TO role_tm_operator;
DENY INSERT, UPDATE, DELETE ON dbo.RiskLabels     TO role_tm_operator;
GO

/* --- 6.4. SQL-логины и пользователи БД (видны в SSMS: «Защищаемые объекты») --- */
USE [master];
GO

IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'tm_admin_login')
    CREATE LOGIN tm_admin_login    WITH PASSWORD = N'Tm_Admin#2026',    CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF;
IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'tm_analyst_login')
    CREATE LOGIN tm_analyst_login  WITH PASSWORD = N'Tm_Analyst#2026',  CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF;
IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'tm_operator_login')
    CREATE LOGIN tm_operator_login WITH PASSWORD = N'Tm_Operator#2026', CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF;
GO

USE [TransactionMonitoring];
GO

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'tm_admin_db')
    CREATE USER tm_admin_db FOR LOGIN tm_admin_login;
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'tm_analyst_db')
    CREATE USER tm_analyst_db FOR LOGIN tm_analyst_login;
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'tm_operator_db')
    CREATE USER tm_operator_db FOR LOGIN tm_operator_login;
GO

ALTER ROLE role_tm_admin    ADD MEMBER tm_admin_db;
ALTER ROLE role_tm_analyst  ADD MEMBER tm_analyst_db;
ALTER ROLE role_tm_operator ADD MEMBER tm_operator_db;
GO

/* ---------------------------------------------------------------------------
   7. КОНТРОЛЬНЫЙ ВЫВОД
   --------------------------------------------------------------------------- */
SELECT N'Таблиц создано'        AS Показатель, CAST(COUNT(*) AS NVARCHAR(10)) AS Значение
FROM sys.tables
UNION ALL SELECT N'Представлений создано', CAST(COUNT(*) AS NVARCHAR(10)) FROM sys.views
UNION ALL SELECT N'Хранимых процедур',     CAST(COUNT(*) AS NVARCHAR(10)) FROM sys.procedures
UNION ALL SELECT N'Триггеров',             CAST(COUNT(*) AS NVARCHAR(10)) FROM sys.triggers
UNION ALL SELECT N'Ролей БД',              CAST(COUNT(*) AS NVARCHAR(10)) FROM sys.database_principals WHERE type = 'R'
UNION ALL SELECT N'Пользователей БД',      CAST(COUNT(*) AS NVARCHAR(10)) FROM sys.database_principals WHERE type = 'S'
UNION ALL SELECT N'Внешних ключей',        CAST(COUNT(*) AS NVARCHAR(10)) FROM sys.foreign_keys
UNION ALL SELECT N'CHECK-ограничений',     CAST(COUNT(*) AS NVARCHAR(10)) FROM sys.check_constraints
UNION ALL SELECT N'Индексов (без PK)',     CAST(COUNT(*) AS NVARCHAR(10)) FROM sys.indexes
          WHERE name IS NOT NULL AND name NOT LIKE 'PK_%';
GO

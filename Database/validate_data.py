# -*- coding: utf-8 -*-
"""
=============================================================================
 TransactionMonitor — проверка целостности и согласованности данных
 Файл: validate_data.py

 Все содержательные проверки выполняются на стороне СУБД (T-SQL), чтобы
 исключить влияние ограничений утилиты sqlcmd на длину выводимых значений.
 Негативные тесты проверяют срабатывание ограничений целостности.
=============================================================================
"""
import subprocess
import sys

SQLCMD = r"C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE"
SERVER = r".\SQLEXPRESS"
DB = "TransactionMonitoring"

FAIL = []
OK = []


def q(sql):
    cmd = [SQLCMD, "-S", SERVER, "-E", "-C", "-d", DB, "-h", "-1",
           "-W", "-s", "\x1f", "-f", "65001",
           "-Q", "SET NOCOUNT ON; SET LANGUAGE us_english; " + sql]
    r = subprocess.run(cmd, capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    if r.returncode != 0:
        raise RuntimeError(r.stdout + r.stderr)
    out = []
    for line in r.stdout.splitlines():
        line = line.rstrip("\r")
        if not line.strip():
            continue
        if line.startswith("Changed language setting"):
            continue
        out.append([c.strip() for c in line.split("\x1f")])
    return out


def one(sql):
    return q(sql)[0][0]


def check(name, condition, detail=""):
    if condition:
        OK.append(name)
        print(f"  [OK]   {name}")
    else:
        FAIL.append((name, detail))
        print(f"  [FAIL] {name}   {detail}")


def neg(name, sql):
    cmd = [SQLCMD, "-S", SERVER, "-E", "-C", "-d", DB, "-b", "-f", "65001",
           "-Q", "SET NOCOUNT ON; SET QUOTED_IDENTIFIER ON; SET LANGUAGE us_english; " + sql]
    r = subprocess.run(cmd, capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    blocked = r.returncode != 0
    check(f"Отклонено ограничением: {name}", blocked,
          "ограничение НЕ сработало" if not blocked else "")
    return r.stdout + r.stderr


print("=" * 78)
print("  ПРОВЕРКА ЦЕЛОСТНОСТИ И СОГЛАСОВАННОСТИ ДАННЫХ")
print("  База данных: TransactionMonitoring (SQL Server, .\\SQLEXPRESS)")
print("=" * 78)

# ---------------------------------------------------------------- 1
print("\n1. Структура данных и бизнес-правила")
check("Все операции соответствуют правилам участников по типу",
      int(one("""
SELECT COUNT(*) FROM dbo.Transactions t
WHERE NOT (
      (t.TransactionType=N'Transfer' AND t.ReceiverAccountID IS NOT NULL
        AND t.CounterpartyID IS NULL AND t.SenderAccountID<>t.ReceiverAccountID)
   OR (t.TransactionType=N'Payment' AND t.CounterpartyID IS NOT NULL
        AND t.ReceiverAccountID IS NULL)
   OR (t.TransactionType IN (N'Withdrawal',N'Deposit')
        AND t.ReceiverAccountID IS NULL AND t.CounterpartyID IS NULL))""")) == 0)

check("Все оценки риска привязаны к существующим транзакциям (1:1)",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores rs
LEFT JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
WHERE t.TransactionID IS NULL""")) == 0)

check("Каждая транзакция имеет ровно одну оценку риска",
      int(one("""SELECT COUNT(*) FROM (SELECT TransactionID FROM dbo.RiskScores
GROUP BY TransactionID HAVING COUNT(*)>1) x""")) == 0)

# ---------------------------------------------------------------- 2
print("\n2. Согласованность балансов счетов")
check("Начальные балансы воспроизводимы из истории операций",
      int(one("""
WITH delta AS (
  SELECT a.AccountID,
         ISNULL(SUM(CASE WHEN t.TransactionType=N'Deposit' THEN t.Amount ELSE -t.Amount END),0) AS d
  FROM dbo.Accounts a
  LEFT JOIN dbo.Transactions t ON t.SenderAccountID=a.AccountID AND t.Status=N'Completed'
  GROUP BY a.AccountID
),
recv AS (
  SELECT ReceiverAccountID AS AccountID, SUM(Amount) AS d
  FROM dbo.Transactions WHERE Status=N'Completed' AND TransactionType=N'Transfer'
  GROUP BY ReceiverAccountID
)
SELECT COUNT(*) FROM dbo.Accounts a
JOIN delta dl ON dl.AccountID=a.AccountID
LEFT JOIN recv r ON r.AccountID=a.AccountID
WHERE (a.Balance - dl.d - ISNULL(r.d,0)) < 0 AND a.AccountType <> N'Credit'""")) == 0)

check("Нет дебетовых счетов с отрицательным балансом",
      int(one("""SELECT COUNT(*) FROM dbo.Accounts
WHERE AccountType <> N'Credit' AND Balance < 0""")) == 0)

check("Кредитные счета не выходят за лимит овердрафта -300000",
      int(one("""SELECT COUNT(*) FROM dbo.Accounts
WHERE AccountType = N'Credit' AND Balance < -300000.00""")) == 0)

check("Сумма балансов положительна и реалистична",
      float(one("SELECT SUM(Balance) FROM dbo.Accounts")) > 10_000_000)

# ---------------------------------------------------------------- 3
print("\n3. Честность расчёта признаков (FeatureVectorJSON)")
check("tx_last_24h = число предшествующих операций счёта за 24 часа",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
CROSS APPLY (SELECT CAST(JSON_VALUE(rs.FeatureVectorJSON,'$.tx_last_24h') AS INT) AS v) j
WHERE j.v <> (SELECT COUNT(*) FROM dbo.Transactions p
              WHERE p.SenderAccountID=t.SenderAccountID
                AND p.TransactionDate < t.TransactionDate
                AND DATEDIFF(SECOND,p.TransactionDate,t.TransactionDate) <= 86400)""")) == 0)

check("amount_to_avg_ratio = сумма / средняя по предшествующим операциям счёта",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
CROSS APPLY (SELECT CAST(JSON_VALUE(rs.FeatureVectorJSON,'$.amount_to_avg_ratio') AS FLOAT) AS v) j
CROSS APPLY (SELECT AVG(CAST(p.Amount AS FLOAT)) AS a FROM dbo.Transactions p
             WHERE p.SenderAccountID=t.SenderAccountID AND p.TransactionDate < t.TransactionDate) s
WHERE ABS(j.v - CASE WHEN s.a IS NULL OR s.a=0 THEN 0 ELSE CAST(t.Amount AS FLOAT)/s.a END) > 0.01""")) == 0)

check("log_amount = ln(1 + amount)",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
CROSS APPLY (SELECT CAST(JSON_VALUE(rs.FeatureVectorJSON,'$.log_amount') AS FLOAT) AS v) j
WHERE ABS(j.v - LOG(1.0+CAST(t.Amount AS FLOAT))) > 0.001""")) == 0)

check("is_night = 1 только для часов 00..05",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
CROSS APPLY (SELECT CAST(JSON_VALUE(rs.FeatureVectorJSON,'$.is_night') AS INT) AS v) j
WHERE j.v <> CASE WHEN DATEPART(HOUR,t.TransactionDate) BETWEEN 0 AND 5 THEN 1 ELSE 0 END""")) == 0)

check("hour совпадает с часом TransactionDate",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
CROSS APPLY (SELECT CAST(JSON_VALUE(rs.FeatureVectorJSON,'$.hour') AS INT) AS v) j
WHERE j.v <> DATEPART(HOUR,t.TransactionDate)""")) == 0)

check("counterparty_blacklisted соответствует справочнику контрагентов",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
LEFT JOIN dbo.Counterparties c ON c.CounterpartyID=t.CounterpartyID
CROSS APPLY (SELECT CAST(JSON_VALUE(rs.FeatureVectorJSON,'$.counterparty_blacklisted') AS INT) AS v) j
WHERE j.v <> CASE WHEN c.IsBlacklisted=1 THEN 1 ELSE 0 END""")) == 0)

check("foreign_country соответствует стране регистрации контрагента",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
LEFT JOIN dbo.Counterparties c ON c.CounterpartyID=t.CounterpartyID
CROSS APPLY (SELECT CAST(JSON_VALUE(rs.FeatureVectorJSON,'$.foreign_country') AS INT) AS v) j
WHERE j.v <> CASE WHEN c.CountryOfRegistry IS NOT NULL
                   AND c.CountryOfRegistry <> N'Russia' THEN 1 ELSE 0 END""")) == 0)

check("client_blocked соответствует признаку блокировки клиента",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
JOIN dbo.Accounts a ON a.AccountID=t.SenderAccountID
JOIN dbo.Clients cl ON cl.ClientID=a.ClientID
CROSS APPLY (SELECT CAST(JSON_VALUE(rs.FeatureVectorJSON,'$.client_blocked') AS INT) AS v) j
WHERE j.v <> CASE WHEN cl.IsBlocked=1 THEN 1 ELSE 0 END""")) == 0)

check("client_scoring соответствует текущему скорингу клиента",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
JOIN dbo.Accounts a ON a.AccountID=t.SenderAccountID
JOIN dbo.Clients cl ON cl.ClientID=a.ClientID
CROSS APPLY (SELECT CAST(JSON_VALUE(rs.FeatureVectorJSON,'$.client_scoring') AS FLOAT) AS v) j
WHERE ABS(j.v - cl.ScoringScore) > 0.0001""")) == 0)

check("tx_type совпадает с типом транзакции",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
WHERE JSON_VALUE(rs.FeatureVectorJSON,'$.tx_type') <> t.TransactionType""")) == 0)

check("Единый набор из 16 полей во всех FeatureVectorJSON",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores
WHERE (SELECT COUNT(*) FROM OPENJSON(FeatureVectorJSON)) <> 16""")) == 0)

check("Все FeatureVectorJSON валидны (ISJSON = 1)",
      int(one("SELECT COUNT(*) FROM dbo.RiskScores WHERE ISJSON(FeatureVectorJSON) <> 1")) == 0)

# ---------------------------------------------------------------- 4
print("\n4. Хронологическая непротиворечивость")
check("Транзакции в диапазоне 01.01.2025 — 01.12.2026",
      int(one("""SELECT COUNT(*) FROM dbo.Transactions
WHERE TransactionDate < '2025-01-01' OR TransactionDate > '2026-12-01'""")) == 0)

check("Нет транзакций в будущем относительно текущей даты",
      int(one("SELECT COUNT(*) FROM dbo.Transactions WHERE TransactionDate > GETDATE()")) == 0)

check("Контрагенты добавлены раньше первой транзакции",
      one("SELECT CONVERT(VARCHAR(10),MAX(AddedDate),126) FROM dbo.Counterparties") <= "2024-12-31")

check("Дата открытия счёта не раньше даты регистрации клиента",
      int(one("""SELECT COUNT(*) FROM dbo.Accounts a JOIN dbo.Clients c ON c.ClientID=a.ClientID
WHERE a.OpenDate < CAST(c.RegistrationDate AS DATE)""")) == 0)

check("Все счета открыты до первой операции (OpenDate <= 2024-12-28)",
      int(one("""SELECT COUNT(*) FROM dbo.Accounts
WHERE OpenDate > '2024-12-28'""")) == 0)

check("Все клиенты зарегистрированы до первой операции (RegistrationDate <= 2024-11-15)",
      int(one("""SELECT COUNT(*) FROM dbo.Clients
WHERE CAST(RegistrationDate AS DATE) > '2024-11-15'""")) == 0)

check("Счёт каждой операции открыт не позже даты самой операции",
      int(one("""SELECT COUNT(*) FROM dbo.Transactions t
JOIN dbo.Accounts a ON a.AccountID = t.SenderAccountID
WHERE a.OpenDate > CAST(t.TransactionDate AS DATE)""")) == 0)

check("Счёт получателя открыт не позже даты операции (для переводов)",
      int(one("""SELECT COUNT(*) FROM dbo.Transactions t
JOIN dbo.Accounts a ON a.AccountID = t.ReceiverAccountID
WHERE a.OpenDate > CAST(t.TransactionDate AS DATE)""")) == 0)

check("days_since_reg >= 0 во всех FeatureVectorJSON",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores
WHERE CAST(JSON_VALUE(FeatureVectorJSON,'$.days_since_reg') AS INT) < 0""")) == 0)

check("days_since_reg соответствует разнице дат регистрации и операции",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
JOIN dbo.Accounts a ON a.AccountID=t.SenderAccountID
JOIN dbo.Clients c ON c.ClientID=a.ClientID
CROSS APPLY (SELECT CAST(JSON_VALUE(rs.FeatureVectorJSON,'$.days_since_reg') AS INT) AS v) j
WHERE j.v <> DATEDIFF(DAY, CAST(c.RegistrationDate AS DATE), CAST(t.TransactionDate AS DATE))""")) == 0)

check("Дата рождения клиента раньше даты регистрации",
      int(one("""SELECT COUNT(*) FROM dbo.Clients
WHERE DateOfBirth >= CAST(RegistrationDate AS DATE)""")) == 0)

check("ScoredAt на 1..3 секунды позже TransactionDate",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
WHERE DATEDIFF(SECOND,t.TransactionDate,rs.ScoredAt) NOT BETWEEN 1 AND 3""")) == 0)

check("AssignedAt на 1..3 секунды позже TransactionDate",
      int(one("""SELECT COUNT(*) FROM dbo.TransactionLabels tl
JOIN dbo.Transactions t ON t.TransactionID=tl.TransactionID
WHERE DATEDIFF(SECOND,t.TransactionDate,tl.AssignedAt) NOT BETWEEN 1 AND 3""")) == 0)

check("ReviewedAt позже TransactionDate",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
WHERE rs.ReviewedAt IS NOT NULL AND rs.ReviewedAt <= t.TransactionDate""")) == 0)

# ---------------------------------------------------------------- 5
print("\n5. Очередь проверки аналитика")
check("Непроверенных High/Critical ровно 8",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores
WHERE RiskLevel IN (N'High',N'Critical') AND ReviewedByAnalyst=0""")) == 8)

check("Все 8 непроверенных — за ноябрь 2026",
      int(one("""
SELECT COUNT(*) FROM dbo.RiskScores rs JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
WHERE rs.RiskLevel IN (N'High',N'Critical') AND rs.ReviewedByAnalyst=0
  AND (t.TransactionDate < '2026-11-01' OR t.TransactionDate >= '2026-12-01')""")) == 0)

check("У проверенных заполнены ReviewedByUserID, ReviewedAt, AnalystComment",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores
WHERE ReviewedByAnalyst=1 AND (ReviewedByUserID IS NULL OR ReviewedAt IS NULL OR AnalystComment IS NULL)""")) == 0)

check("У непроверенных отсутствуют следы проверки",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores
WHERE ReviewedByAnalyst=0 AND (ReviewedByUserID IS NOT NULL OR ReviewedAt IS NOT NULL OR AnalystComment IS NOT NULL)""")) == 0)

check("ReviewedByUserID ссылается на пользователя с ролью Analyst/Admin",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores rs JOIN dbo.Users u ON u.UserID=rs.ReviewedByUserID
WHERE u.Role NOT IN (N'Analyst',N'Admin')""")) == 0)

# ---------------------------------------------------------------- 6
print("\n6. Согласованность оценки риска")
check("Уровень риска соответствует числовому скору",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores WHERE NOT (
     (RiskLevel=N'Low' AND RiskScore>=0.00 AND RiskScore<0.25)
  OR (RiskLevel=N'Medium' AND RiskScore>=0.25 AND RiskScore<0.50)
  OR (RiskLevel=N'High' AND RiskScore>=0.50 AND RiskScore<0.75)
  OR (RiskLevel=N'Critical' AND RiskScore>=0.75 AND RiskScore<=1.00))""")) == 0)

check("Скоры лежат в диапазоне [0, 1]",
      int(one("SELECT COUNT(*) FROM dbo.RiskScores WHERE RiskScore<0 OR RiskScore>1")) == 0)

check("Все оценки ссылаются на активную модель FastTree_MLNet_v1.0",
      int(one("SELECT COUNT(*) FROM dbo.RiskScores WHERE ModelVersion <> N'FastTree_MLNet_v1.0'")) == 0)

check("IsFraud отсутствует в зоне Low (задача не вырождена)",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores
WHERE IsFraud=1 AND RiskLevel=N'Low'""")) == 0)

check("Мошенничество концентрируется в High/Critical (>= 80%)",
      float(one("""SELECT CAST(SUM(CASE WHEN RiskLevel IN (N'High',N'Critical') THEN 1 ELSE 0 END) AS FLOAT)
/ COUNT(*) FROM dbo.RiskScores WHERE IsFraud=1""")) >= 0.80)

check("Не все High/Critical являются мошенничеством (есть ложные срабатывания)",
      int(one("""SELECT COUNT(*) FROM dbo.RiskScores
WHERE IsFraud=0 AND RiskLevel IN (N'High',N'Critical')""")) > 0)

# ---------------------------------------------------------------- 7
print("\n7. Справочники и классификаторы")
check("Ровно одна активная модель МО",
      int(one("SELECT COUNT(*) FROM dbo.MLModels WHERE IsActive=1")) == 1)
check("Активная модель — FastTree_MLNet_v1.0",
      one("SELECT ModelVersion FROM dbo.MLModels WHERE IsActive=1") == "FastTree_MLNet_v1.0")
check("В реестре 3 модели (правила, логрег, бустинг)",
      int(one("SELECT COUNT(*) FROM dbo.MLModels")) == 3)
check("Метки риска на русском языке",
      int(one("""SELECT COUNT(*) FROM dbo.RiskLabels WHERE LabelName LIKE '%[A-Za-z]%'""")) == 0)
check("12 меток риска в справочнике",
      int(one("SELECT COUNT(*) FROM dbo.RiskLabels")) == 12)
check("Иностранных контрагентов 5",
      int(one("SELECT COUNT(*) FROM dbo.Counterparties WHERE CountryOfRegistry <> N'Russia'")) == 5)
check("Контрагентов в чёрном списке 5",
      int(one("SELECT COUNT(*) FROM dbo.Counterparties WHERE IsBlacklisted=1")) == 5)
check("Все контрагенты в ЧС имеют уровень Critical",
      int(one("""SELECT COUNT(*) FROM dbo.Counterparties
WHERE IsBlacklisted=1 AND RiskLevel<>N'Critical'""")) == 0)
check("Заблокированных клиентов 4",
      int(one("SELECT COUNT(*) FROM dbo.Clients WHERE IsBlocked=1")) == 4)
check("Счета: 47 Active / 5 Frozen / 3 Closed",
      one("""SELECT CAST(SUM(CASE WHEN Status=N'Active' THEN 1 ELSE 0 END) AS VARCHAR)
+ '/' + CAST(SUM(CASE WHEN Status=N'Frozen' THEN 1 ELSE 0 END) AS VARCHAR)
+ '/' + CAST(SUM(CASE WHEN Status=N'Closed' THEN 1 ELSE 0 END) AS VARCHAR)
FROM dbo.Accounts""") == "47/5/3")
check("Все счета в валюте RUB",
      int(one("SELECT COUNT(*) FROM dbo.Accounts WHERE Currency <> N'RUB'")) == 0)
check("Все телефоны клиентов в формате +7XXXXXXXXXX",
      int(one("""SELECT COUNT(*) FROM dbo.Clients
WHERE Phone NOT LIKE N'+7[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]'""")) == 0)
check("Все 20-значные номера счетов состоят из цифр",
      int(one("""SELECT COUNT(*) FROM dbo.Accounts
WHERE LEN(AccountNumber)<>20 OR AccountNumber LIKE '%[^0-9]%'""")) == 0)
check("В названиях российских контрагентов нет латинских букв в ОПФ",
      int(one("""SELECT COUNT(*) FROM dbo.Counterparties
WHERE CountryOfRegistry=N'Russia' AND (Name LIKE N'OOO%' OR Name LIKE N'AO %' OR Name LIKE N'PAO %')""")) == 0)
check("Уникальность Email при NULL-значениях (фильтрованный индекс)",
      int(one("""SELECT COUNT(*) FROM (SELECT Email FROM dbo.Clients
WHERE Email IS NOT NULL GROUP BY Email HAVING COUNT(*)>1) x""")) == 0)

# ---------------------------------------------------------------- 8
print("\n8. Пользователи и хэширование паролей")
users = {r[0]: (r[1], r[2]) for r in q("SELECT Username, Role, IsActive FROM dbo.Users")}
check("admin — Admin, активен", users.get("admin") == ("Admin", "1"), str(users.get("admin")))
check("analyst — Analyst, активен", users.get("analyst") == ("Analyst", "1"), str(users.get("analyst")))
check("operator — Operator, активен", users.get("operator") == ("Operator", "1"), str(users.get("operator")))
check("analyst2 — Analyst, активен", users.get("analyst2") == ("Analyst", "1"), str(users.get("analyst2")))
check("operator2 — Operator, заблокирован", users.get("operator2") == ("Operator", "0"), str(users.get("operator2")))

import hashlib
pwd_map = {"admin": "admin123", "analyst": "analyst123", "operator": "operator123",
           "analyst2": "analyst456", "operator2": "operator789"}
bad = []
for uname, salt, h in q("SELECT Username, PasswordSalt, PasswordHash FROM dbo.Users"):
    if hashlib.sha256(f"{salt}:{pwd_map[uname]}".encode()).hexdigest() != h:
        bad.append(uname)
check("Хэши = SHA256(salt + ':' + пароль), lowercase hex", len(bad) == 0, str(bad))
check("Все PasswordHash длиной 64 символа в нижнем регистре",
      int(one("""SELECT COUNT(*) FROM dbo.Users
WHERE LEN(PasswordHash)<>64 OR PasswordHash LIKE '%[^0-9a-f]%'""")) == 0)

# ---------------------------------------------------------------- 9
print("\n9. Журнал аудита")
check("В журнале не менее 50 записей",
      int(one("SELECT COUNT(*) FROM dbo.AuditLog")) >= 50)
check("Все записи журнала имеют автора и тип действия",
      int(one("""SELECT COUNT(*) FROM dbo.AuditLog
WHERE Username IS NULL OR ActionType IS NULL""")) == 0)
check("Журнал содержит события всех ключевых типов",
      int(one("""SELECT COUNT(DISTINCT ActionType) FROM dbo.AuditLog""")) >= 8)
check("UserID в журнале ссылается на существующего пользователя или NULL",
      int(one("""SELECT COUNT(*) FROM dbo.AuditLog l
LEFT JOIN dbo.Users u ON u.UserID=l.UserID
WHERE l.UserID IS NOT NULL AND u.UserID IS NULL""")) == 0)

# ---------------------------------------------------------------- 10
print("\n10. Негативные тесты: срабатывание ограничений целостности")
neg("Дубликат телефона клиента",
    "INSERT INTO dbo.Clients (FullName,Phone,PassportSeries,PassportNumber,DateOfBirth) "
    "VALUES (N'Тест',(SELECT TOP 1 Phone FROM dbo.Clients),N'9999',N'999999','1990-01-01')")
neg("Некорректный формат телефона",
    "INSERT INTO dbo.Clients (FullName,Phone,PassportSeries,PassportNumber,DateOfBirth) "
    "VALUES (N'Тест',N'89161234567',N'9998',N'999998','1990-01-01')")
neg("Дата рождения в будущем",
    "INSERT INTO dbo.Clients (FullName,Phone,PassportSeries,PassportNumber,DateOfBirth) "
    "VALUES (N'Тест',N'+79990001122',N'9997',N'999997',DATEADD(YEAR,5,GETDATE()))")
neg("Сумма операции <= 0",
    "INSERT INTO dbo.Transactions (SenderAccountID,Amount,TransactionType) "
    "VALUES (1,-100,N'Deposit')")
neg("Payment без контрагента",
    "INSERT INTO dbo.Transactions (SenderAccountID,Amount,TransactionType) "
    "VALUES (1,100,N'Payment')")
neg("Transfer без счёта получателя",
    "INSERT INTO dbo.Transactions (SenderAccountID,Amount,TransactionType) "
    "VALUES (1,100,N'Transfer')")
neg("Transfer на тот же счёт",
    "INSERT INTO dbo.Transactions (SenderAccountID,ReceiverAccountID,Amount,TransactionType) "
    "VALUES (1,1,100,N'Transfer')")
neg("Withdrawal с контрагентом",
    "INSERT INTO dbo.Transactions (SenderAccountID,CounterpartyID,Amount,TransactionType) "
    "VALUES (1,1,100,N'Withdrawal')")
neg("Недопустимый статус транзакции",
    "INSERT INTO dbo.Transactions (SenderAccountID,Amount,TransactionType,Status) "
    "VALUES (1,100,N'Deposit',N'Unknown')")
neg("Недопустимый тип транзакции",
    "INSERT INTO dbo.Transactions (SenderAccountID,Amount,TransactionType) "
    "VALUES (1,100,N'Cashback')")
neg("RiskLevel не соответствует числовому скору",
    "UPDATE dbo.RiskScores SET RiskScore=0.10, RiskLevel=N'Critical' WHERE ScoreID=1")
neg("Некорректный JSON в FeatureVectorJSON",
    "UPDATE dbo.RiskScores SET FeatureVectorJSON=N'{bad json' WHERE ScoreID=1")
neg("Отрицательный баланс дебетового счёта",
    "UPDATE dbo.Accounts SET Balance=-5 WHERE AccountType<>N'Credit' AND AccountID=1")
neg("Овердрафт кредитного счёта свыше 300000",
    "UPDATE dbo.Accounts SET Balance=-400000 WHERE AccountType=N'Credit'")
neg("Некорректный номер счёта",
    "INSERT INTO dbo.Accounts (ClientID,AccountNumber,AccountType) VALUES (1,N'ABC',N'Debit')")
neg("Недопустимая валюта счёта",
    "INSERT INTO dbo.Accounts (ClientID,AccountNumber,Currency,AccountType) "
    "VALUES (1,N'40817810999999999999',N'GBP',N'Debit')")
neg("Недопустимая роль пользователя",
    "INSERT INTO dbo.Users (Username,PasswordSalt,PasswordHash,FullName,Role) VALUES "
    "(N'test',N'a1b2c3d4e5f60718293a4b5c6d7e8f90',REPLICATE('0',64),N'Тест',N'Superuser')")
neg("Некорректный ИНН контрагента",
    "INSERT INTO dbo.Counterparties (Name,TaxID) VALUES (N'ООО «Тест»',N'ABC')")
neg("Недопустимый уровень риска контрагента",
    "INSERT INTO dbo.Counterparties (Name,TaxID,RiskLevel) "
    "VALUES (N'ООО «Тест2»',N'1234567890',N'SuperHigh')")
neg("Удаление клиента со счетами (нарушение FK)",
    "DELETE FROM dbo.Clients WHERE ClientID=1")
neg("Дубликат ИНН контрагента",
    "INSERT INTO dbo.Counterparties (Name,TaxID) "
    "VALUES (N'ООО «Дубль»',(SELECT TOP 1 TaxID FROM dbo.Counterparties))")
neg("Оценка риска для несуществующей транзакции",
    "INSERT INTO dbo.RiskScores (TransactionID,RiskScore,RiskLevel) "
    "VALUES (999999,0.5,N'High')")

# ---------------------------------------------------------------- Итог
print("\n" + "=" * 78)
print(f"  ИТОГО: пройдено {len(OK)} проверок, провалено {len(FAIL)}")
if FAIL:
    print("\n  ПРОВАЛЕННЫЕ ПРОВЕРКИ:")
    for n, d in FAIL:
        print(f"    - {n}: {d}")
print("=" * 78)
sys.exit(1 if FAIL else 0)

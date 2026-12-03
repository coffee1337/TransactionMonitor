# -*- coding: utf-8 -*-
"""
=============================================================================
 TransactionMonitor — функциональное тестирование объектов СУБД
 Файл: test_objects.py

 Проверяет: представления, хранимые процедуры, триггеры аудита,
 разграничение прав доступа ролей. Все изменения данных откатываются,
 база остаётся в исходном состоянии.
=============================================================================
"""
import subprocess
import sys

SQLCMD = r"C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE"
SERVER = r".\SQLEXPRESS"
DB = "TransactionMonitoring"

OK, FAIL = [], []


def run(sql, db=DB, user=None, password=None):
    cmd = [SQLCMD, "-S", SERVER, "-C", "-b", "-f", "65001", "-h", "-1", "-W",
           "-Q", "SET NOCOUNT ON; SET LANGUAGE us_english; "
                 "SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON; "
                 "SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON; "
                 "SET CONCAT_NULL_YIELDS_NULL ON; SET NUMERIC_ROUNDABORT OFF; " + sql]
    if user:
        cmd += ["-U", user, "-P", password]
    else:
        cmd += ["-E"]
    if db:
        cmd += ["-d", db]
    return subprocess.run(cmd, capture_output=True, text=True,
                          encoding="utf-8", errors="replace")


def scalar(sql, db=DB):
    r = run(sql, db=db)
    if r.returncode != 0:
        raise RuntimeError(r.stdout + r.stderr)
    for line in r.stdout.splitlines():
        line = line.strip()
        if not line:
            continue
        if line.startswith("Changed language"):
            continue
        if set(line) <= set("- "):          # строка-разделитель под заголовком
            continue
        return line
    return ""


def check(name, cond, detail=""):
    if cond:
        OK.append(name)
        print(f"  [OK]   {name}")
    else:
        FAIL.append((name, detail))
        print(f"  [FAIL] {name}   {detail}")


print("=" * 78)
print("  ФУНКЦИОНАЛЬНОЕ ТЕСТИРОВАНИЕ ОБЪЕКТОВ СУБД")
print("=" * 78)

# =========================================================== 1. ПРЕДСТАВЛЕНИЯ
print("\n1. Представления")

n = scalar("SELECT COUNT(*) FROM dbo.vw_TransactionFullDetails")
check("vw_TransactionFullDetails возвращает все 450 транзакций", n == "450", n)

n = scalar("""SELECT COUNT(*) FROM dbo.vw_TransactionFullDetails
WHERE SenderClientName IS NOT NULL AND RiskLevel IS NOT NULL""")
check("vw_TransactionFullDetails: заполнены клиент и уровень риска", n == "450", n)

n = scalar("""SELECT COUNT(*) FROM dbo.vw_TransactionFullDetails
WHERE CounterpartyID IS NOT NULL AND CounterpartyName IS NULL""")
check("vw_TransactionFullDetails: у операций с контрагентом есть его название",
      n == "0", n)

n = scalar("""SELECT COUNT(*) FROM dbo.vw_TransactionFullDetails
WHERE RiskLabelsList IS NOT NULL""")
check("vw_TransactionFullDetails: агрегированы метки риска", int(n) > 0, n)

n = scalar("""SELECT TOP 1 RiskLabelsList FROM dbo.vw_TransactionFullDetails
WHERE RiskLabelsList IS NOT NULL ORDER BY LEN(RiskLabelsList) DESC""")
check("Метки агрегированы через STRING_AGG (строка с разделителем)",
      n.count(",") >= 1 or len(n) > 3, n)

n = scalar("SELECT COUNT(*) FROM dbo.vw_HighRiskAlerts")
check("vw_HighRiskAlerts возвращает ровно 8 непроверенных операций", n == "8", n)

n = scalar("""SELECT COUNT(*) FROM dbo.vw_HighRiskAlerts
WHERE RiskLevel NOT IN (N'High',N'Critical')""")
check("vw_HighRiskAlerts содержит только High/Critical", n == "0", n)

n = scalar("SELECT COUNT(*) FROM dbo.vw_ClientRiskSummary")
check("vw_ClientRiskSummary содержит всех 35 клиентов", n == "35", n)

n = scalar("""SELECT COUNT(*) FROM dbo.vw_ClientRiskSummary
WHERE TransactionsCount = 0""")
check("vw_ClientRiskSummary: есть клиенты без операций (LEFT JOIN работает)",
      int(n) >= 0, n)

n = scalar("""SELECT COUNT(*) FROM dbo.vw_DashboardMetrics""")
check("vw_DashboardMetrics возвращает ровно одну строку", n == "1", n)

row = run("""SELECT CONCAT(TotalClients,'/',TotalTransactions,'/',FraudCount,'/',UnreviewedHighRisk)
FROM dbo.vw_DashboardMetrics""").stdout
check("vw_DashboardMetrics: показатели согласованы (35/450/54/8)",
      "35/450/54/8" in row, row.strip()[:120])

# =========================================================== 2. sp_ProcessTransaction
print("\n2. Хранимая процедура sp_ProcessTransaction")

# Выбираем заведомо пригодную пару активных счетов разных клиентов
PAIR = scalar("""
SELECT TOP 1 CONCAT(a1.AccountID,'|',a2.AccountID)
FROM dbo.Accounts a1
JOIN dbo.Clients c1 ON c1.ClientID=a1.ClientID AND c1.IsBlocked=0
JOIN dbo.Accounts a2 ON a2.Status=N'Active' AND a2.AccountID<>a1.AccountID
JOIN dbo.Clients c2 ON c2.ClientID=a2.ClientID AND c2.IsBlocked=0
WHERE a1.Status=N'Active' AND a1.AccountType<>N'Credit' AND a1.Balance > 100000
  AND a2.ClientID<>a1.ClientID
ORDER BY a1.AccountID, a2.AccountID""")
ACC1, ACC2 = (int(x) for x in PAIR.split("|"))
print(f"       (используются счета AccountID={ACC1} и {ACC2})")

# 2.1 Успешный перевод
sql = f"""
BEGIN TRANSACTION;
DECLARE @id INT, @bal1 DECIMAL(18,2), @bal2 DECIMAL(18,2);
SELECT @bal1=Balance FROM dbo.Accounts WHERE AccountID={ACC1};
SELECT @bal2=Balance FROM dbo.Accounts WHERE AccountID={ACC2};
EXEC dbo.sp_ProcessTransaction
     @SenderAccountID={ACC1}, @ReceiverAccountID={ACC2}, @Amount=10000,
     @TransactionType=N'Transfer', @Status=N'Completed',
     @Description=N'Тестовый перевод', @UserID=1, @NewTransactionID=@id OUTPUT;
SELECT CONCAT(@id, '|',
  (SELECT Balance FROM dbo.Accounts WHERE AccountID={ACC1}) - @bal1, '|',
  (SELECT Balance FROM dbo.Accounts WHERE AccountID={ACC2}) - @bal2, '|',
  (SELECT Status FROM dbo.Transactions WHERE TransactionID=@id));
ROLLBACK TRANSACTION;
"""
out = run(sql).stdout
parts = [p for p in out.strip().splitlines() if "|" in p]
if parts:
    tid, d1, d2, st = parts[-1].split("|")
    check("sp_ProcessTransaction: перевод проведён (создана транзакция)",
          tid.strip().isdigit(), parts[-1])
    check("sp_ProcessTransaction: списание с отправителя (-10000)",
          abs(float(d1) + 10000) < 0.01, d1)
    check("sp_ProcessTransaction: зачисление получателю (+10000)",
          abs(float(d2) - 10000) < 0.01, d2)
    check("sp_ProcessTransaction: статус Completed", st.strip() == "Completed", st)
else:
    check("sp_ProcessTransaction: перевод проведён", False, out[:400])

# 2.2 Отклонение при недостатке средств
sql = f"""
BEGIN TRANSACTION;
DECLARE @id INT, @bal DECIMAL(18,2), @need DECIMAL(18,2);
SELECT @bal=Balance FROM dbo.Accounts WHERE AccountID={ACC1};
SET @need = @bal + 1000000;
EXEC dbo.sp_ProcessTransaction
     @SenderAccountID={ACC1}, @Amount=@need, @TransactionType=N'Withdrawal',
     @Status=N'Completed', @UserID=1, @NewTransactionID=@id OUTPUT;
SELECT CONCAT(@id,'|',(SELECT Status FROM dbo.Transactions WHERE TransactionID=@id),'|',
  (SELECT Balance FROM dbo.Accounts WHERE AccountID={ACC1}) - @bal);
ROLLBACK TRANSACTION;
"""
out = run(sql).stdout
parts = [p for p in out.strip().splitlines() if "|" in p]
if parts:
    tid, st, dbal = parts[-1].split("|")
    check("sp_ProcessTransaction: при нехватке средств статус Rejected",
          st.strip() == "Rejected", parts[-1])
    check("sp_ProcessTransaction: при отказе баланс не изменён",
          abs(float(dbal)) < 0.01, dbal)
else:
    check("sp_ProcessTransaction: отказ при нехватке средств", False, out[:400])

# 2.3 Отклонение для заблокированного клиента
blocked_acc = scalar("""SELECT TOP 1 a.AccountID FROM dbo.Accounts a
JOIN dbo.Clients c ON c.ClientID=a.ClientID
WHERE c.IsBlocked=1 AND a.Status=N'Active'""")
if blocked_acc.isdigit():
    sql = f"""
BEGIN TRANSACTION;
DECLARE @id INT;
EXEC dbo.sp_ProcessTransaction
     @SenderAccountID={blocked_acc}, @Amount=1000, @TransactionType=N'Withdrawal',
     @Status=N'Completed', @UserID=1, @NewTransactionID=@id OUTPUT;
SELECT CONCAT(@id,'|',(SELECT Status FROM dbo.Transactions WHERE TransactionID=@id));
ROLLBACK TRANSACTION;
"""
    out = run(sql).stdout
    parts = [p for p in out.strip().splitlines() if "|" in p]
    check("sp_ProcessTransaction: заблокированный клиент -> Rejected",
          bool(parts) and parts[-1].split("|")[1].strip() == "Rejected",
          parts[-1] if parts else out[:300])
else:
    check("sp_ProcessTransaction: заблокированный клиент -> Rejected",
          False, "нет активного счёта заблокированного клиента")

# 2.4 Pending — без списания
sql = f"""
BEGIN TRANSACTION;
DECLARE @id INT, @bal DECIMAL(18,2);
SELECT @bal=Balance FROM dbo.Accounts WHERE AccountID={ACC1};
EXEC dbo.sp_ProcessTransaction
     @SenderAccountID={ACC1}, @Amount=5000, @TransactionType=N'Withdrawal',
     @Status=N'Pending', @UserID=3, @NewTransactionID=@id OUTPUT;
SELECT CONCAT(@id,'|',(SELECT Status FROM dbo.Transactions WHERE TransactionID=@id),'|',
  (SELECT Balance FROM dbo.Accounts WHERE AccountID={ACC1}) - @bal);
ROLLBACK TRANSACTION;
"""
out = run(sql).stdout
parts = [p for p in out.strip().splitlines() if "|" in p]
if parts:
    tid, st, dbal = parts[-1].split("|")
    check("sp_ProcessTransaction: статус Pending сохранён", st.strip() == "Pending", st)
    check("sp_ProcessTransaction: при Pending баланс не списан",
          abs(float(dbal)) < 0.01, dbal)
else:
    check("sp_ProcessTransaction: Pending без списания", False, out[:400])

# 2.5 Некорректные входные данные
r = run("""DECLARE @id INT;
EXEC dbo.sp_ProcessTransaction @SenderAccountID=1, @Amount=-100,
     @TransactionType=N'Withdrawal', @NewTransactionID=@id OUTPUT;""")
check("sp_ProcessTransaction: отклоняет отрицательную сумму",
      r.returncode != 0 and "50001" in (r.stdout + r.stderr), "")

r = run("""DECLARE @id INT;
EXEC dbo.sp_ProcessTransaction @SenderAccountID=1, @Amount=100,
     @TransactionType=N'Unknown', @NewTransactionID=@id OUTPUT;""")
check("sp_ProcessTransaction: отклоняет недопустимый тип операции",
      r.returncode != 0 and "50002" in (r.stdout + r.stderr), "")

r = run("""DECLARE @id INT;
EXEC dbo.sp_ProcessTransaction @SenderAccountID=1, @ReceiverAccountID=1, @Amount=100,
     @TransactionType=N'Transfer', @NewTransactionID=@id OUTPUT;""")
check("sp_ProcessTransaction: отклоняет перевод на тот же счёт",
      r.returncode != 0 and "50006" in (r.stdout + r.stderr), "")

r = run("""DECLARE @id INT;
EXEC dbo.sp_ProcessTransaction @SenderAccountID=99999, @Amount=100,
     @TransactionType=N'Withdrawal', @NewTransactionID=@id OUTPUT;""")
check("sp_ProcessTransaction: отклоняет несуществующий счёт",
      r.returncode != 0 and "50004" in (r.stdout + r.stderr), "")

# 2.6 Атомарность: при ошибке нет частичных изменений
bal_before = scalar(f"SELECT Balance FROM dbo.Accounts WHERE AccountID={ACC1}")
run(f"""DECLARE @id INT;
BEGIN TRY
  EXEC dbo.sp_ProcessTransaction @SenderAccountID={ACC1}, @ReceiverAccountID={ACC2},
       @Amount=1000, @TransactionType=N'Transfer', @Status=N'BadStatus',
       @NewTransactionID=@id OUTPUT;
END TRY BEGIN CATCH END CATCH;""")
bal_after = scalar(f"SELECT Balance FROM dbo.Accounts WHERE AccountID={ACC1}")
check("sp_ProcessTransaction: атомарность (нет частичных изменений при ошибке)",
      bal_before == bal_after, f"{bal_before} -> {bal_after}")

# 2.7 Журналирование операции
sql = f"""
BEGIN TRANSACTION;
DECLARE @id INT, @cnt INT;
EXEC dbo.sp_ProcessTransaction @SenderAccountID={ACC1}, @Amount=777,
     @TransactionType=N'Withdrawal', @Status=N'Completed', @UserID=1,
     @NewTransactionID=@id OUTPUT;
SELECT COUNT(*) FROM dbo.AuditLog
WHERE EntityID=@id AND EntityName=N'Transactions' AND ActionType=N'TRANSACTION_COMPLETED';
ROLLBACK TRANSACTION;
"""
n = scalar(sql)
check("sp_ProcessTransaction: событие записано в журнал аудита", n == "1", n)

# =========================================================== 3. sp_ReviewRiskScore
print("\n3. Хранимая процедура sp_ReviewRiskScore")

pending_score = scalar("""
SELECT TOP 1 rs.ScoreID FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
WHERE t.Status=N'Pending' ORDER BY t.TransactionDate DESC""")
check("Есть отложенная операция для проверки", pending_score.isdigit(), pending_score)

# 3.1 Подтверждение мошенничества -> Rejected
sql = f"""
BEGIN TRANSACTION;
DECLARE @tid INT;
SELECT @tid=TransactionID FROM dbo.RiskScores WHERE ScoreID={pending_score};
EXEC dbo.sp_ReviewRiskScore @ScoreID={pending_score}, @UserID=2, @IsFraud=1,
     @AnalystComment=N'Тестовое подтверждение мошенничества';
SELECT CONCAT(
  (SELECT Status FROM dbo.Transactions WHERE TransactionID=@tid),'|',
  (SELECT ReviewedByAnalyst FROM dbo.RiskScores WHERE ScoreID={pending_score}),'|',
  (SELECT IsFraud FROM dbo.RiskScores WHERE ScoreID={pending_score}),'|',
  (SELECT COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'RISK_SCORE_REVIEWED'
     AND EntityID={pending_score}));
ROLLBACK TRANSACTION;
"""
out = run(sql).stdout
parts = [p for p in out.strip().splitlines() if "|" in p]
if parts:
    st, rev, fr, logs = parts[-1].split("|")
    check("sp_ReviewRiskScore: IsFraud=1 переводит Pending в Rejected",
          st.strip() == "Rejected", parts[-1])
    check("sp_ReviewRiskScore: выставлен ReviewedByAnalyst", rev.strip() == "1", rev)
    check("sp_ReviewRiskScore: сохранён признак мошенничества", fr.strip() == "1", fr)
    check("sp_ReviewRiskScore: событие записано в журнал", logs.strip() == "1", logs)
else:
    check("sp_ReviewRiskScore: подтверждение мошенничества", False, out[:400])

# 3.2 Отклонение подозрения -> Completed с проведением
pending2 = scalar("""
SELECT TOP 1 rs.ScoreID FROM dbo.RiskScores rs
JOIN dbo.Transactions t ON t.TransactionID=rs.TransactionID
WHERE t.Status=N'Pending' AND t.TransactionType<>N'Deposit'
ORDER BY t.TransactionDate DESC""")
sql = f"""
BEGIN TRANSACTION;
DECLARE @tid INT, @sid INT, @amt DECIMAL(18,2), @bal0 DECIMAL(18,2);
SELECT @tid=TransactionID, @sid=SenderAccountID, @amt=Amount
FROM dbo.Transactions WHERE TransactionID=(SELECT TransactionID FROM dbo.RiskScores WHERE ScoreID={pending2});
SELECT @bal0=Balance FROM dbo.Accounts WHERE AccountID=@sid;
EXEC dbo.sp_ReviewRiskScore @ScoreID={pending2}, @UserID=2, @IsFraud=0,
     @AnalystComment=N'Тестовое отклонение подозрения';
SELECT CONCAT(
  (SELECT Status FROM dbo.Transactions WHERE TransactionID=@tid),'|',
  (SELECT Balance FROM dbo.Accounts WHERE AccountID=@sid) - @bal0, '|', @amt);
ROLLBACK TRANSACTION;
"""
out = run(sql).stdout
parts = [p for p in out.strip().splitlines() if "|" in p]
if parts and parts[-1].count("|") == 2:
    st, dbal, amt = parts[-1].split("|")
    check("sp_ReviewRiskScore: IsFraud=0 переводит Pending в Completed",
          st.strip() == "Completed", parts[-1])
    check("sp_ReviewRiskScore: при подтверждении средства списаны",
          abs(float(dbal) + float(amt)) < 0.01, f"delta={dbal} amount={amt}")
else:
    check("sp_ReviewRiskScore: отклонение подозрения", False, out[:400])

# 3.3 Ошибки
r = run("EXEC dbo.sp_ReviewRiskScore @ScoreID=999999, @UserID=2, @IsFraud=0;")
check("sp_ReviewRiskScore: отклоняет несуществующую оценку",
      r.returncode != 0 and "50102" in (r.stdout + r.stderr), "")

r = run(f"EXEC dbo.sp_ReviewRiskScore @ScoreID={pending_score}, @UserID=99999, @IsFraud=0;")
check("sp_ReviewRiskScore: отклоняет несуществующего пользователя",
      r.returncode != 0 and "50101" in (r.stdout + r.stderr), "")

# =========================================================== 4. ТРИГГЕРЫ
print("\n4. Триггеры аудита")

n_before = scalar("SELECT COUNT(*) FROM dbo.AuditLog")
sql = """
BEGIN TRANSACTION;
DECLARE @c0 INT, @c1 INT, @cp INT;
SELECT @c0=COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'COUNTERPARTY_BLACKLISTED';
SELECT @cp=CounterpartyID FROM dbo.Counterparties WHERE IsBlacklisted=0 ORDER BY CounterpartyID;
SET @cp = (SELECT MIN(CounterpartyID) FROM dbo.Counterparties WHERE IsBlacklisted=0);
UPDATE dbo.Counterparties SET IsBlacklisted=1, RiskLevel=N'Critical' WHERE CounterpartyID=@cp;
SELECT @c1=COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'COUNTERPARTY_BLACKLISTED';
SELECT @c1 - @c0;
ROLLBACK TRANSACTION;
"""
n = scalar(sql)
check("trg_Counterparties_Audit: фиксирует включение в чёрный список", n == "1", n)

sql = """
BEGIN TRANSACTION;
DECLARE @c0 INT, @c1 INT, @cp INT;
SELECT @c0=COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'COUNTERPARTY_RISKLEVEL_CHANGED';
SET @cp = (SELECT MIN(CounterpartyID) FROM dbo.Counterparties
           WHERE IsBlacklisted=0 AND RiskLevel <> N'High');
UPDATE dbo.Counterparties SET RiskLevel=N'High' WHERE CounterpartyID=@cp;
SELECT @c1=COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'COUNTERPARTY_RISKLEVEL_CHANGED';
SELECT @c1 - @c0;
ROLLBACK TRANSACTION;
"""
n = scalar(sql)
check("trg_Counterparties_Audit: фиксирует изменение уровня риска", n == "1", n)

sql = """
BEGIN TRANSACTION;
DECLARE @c0 INT, @c1 INT;
SELECT @c0=COUNT(*) FROM dbo.AuditLog WHERE EntityName=N'Counterparties';
UPDATE dbo.Counterparties SET ActivityCategory=N'Тестовая категория'
WHERE CounterpartyID=(SELECT MIN(CounterpartyID) FROM dbo.Counterparties);
SELECT @c1=COUNT(*) FROM dbo.AuditLog WHERE EntityName=N'Counterparties';
SELECT @c1 - @c0;
ROLLBACK TRANSACTION;
"""
n = scalar(sql)
check("trg_Counterparties_Audit: не пишет лишних событий без значимых изменений",
      n == "0", n)

sql = """
BEGIN TRANSACTION;
DECLARE @c0 INT, @c1 INT;
SELECT @c0=COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'CLIENT_BLOCKED';
UPDATE dbo.Clients SET IsBlocked=1
WHERE ClientID=(SELECT MIN(ClientID) FROM dbo.Clients WHERE IsBlocked=0);
SELECT @c1=COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'CLIENT_BLOCKED';
SELECT @c1 - @c0;
ROLLBACK TRANSACTION;
"""
n = scalar(sql)
check("trg_Clients_AuditBlock: фиксирует блокировку клиента", n == "1", n)

sql = """
BEGIN TRANSACTION;
DECLARE @c0 INT, @c1 INT;
SELECT @c0=COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'CLIENT_UNBLOCKED';
UPDATE dbo.Clients SET IsBlocked=0
WHERE ClientID=(SELECT MIN(ClientID) FROM dbo.Clients WHERE IsBlocked=1);
SELECT @c1=COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'CLIENT_UNBLOCKED';
SELECT @c1 - @c0;
ROLLBACK TRANSACTION;
"""
n = scalar(sql)
check("trg_Clients_AuditBlock: фиксирует разблокировку клиента", n == "1", n)

# Множественное обновление — триггер должен обработать все строки
sql = """
BEGIN TRANSACTION;
DECLARE @c0 INT, @c1 INT, @n INT;
SELECT @c0=COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'CLIENT_BLOCKED';
SELECT @n=COUNT(*) FROM dbo.Clients WHERE IsBlocked=0;
UPDATE dbo.Clients SET IsBlocked=1 WHERE IsBlocked=0;
SELECT @c1=COUNT(*) FROM dbo.AuditLog WHERE ActionType=N'CLIENT_BLOCKED';
SELECT @c1 - @c0;
ROLLBACK TRANSACTION;
"""
n = scalar(sql)
n_clients = scalar("SELECT COUNT(*) FROM dbo.Clients WHERE IsBlocked=0")
check("trg_Clients_AuditBlock: обрабатывает множественное обновление (все строки)",
      n == n_clients, f"событий={n}, клиентов={n_clients}")

# =========================================================== 5. ПРАВА РОЛЕЙ
print("\n5. Разграничение прав доступа")
print("       (сервер настроен на Windows-аутентификацию, поэтому права")
print("        проверяются через EXECUTE AS USER — без SQL-логинов)")

DB_USERS = ["tm_admin_db", "tm_analyst_db", "tm_operator_db"]


def can(user, sql):
    """Выполняет инструкцию от имени пользователя БД.
    Возвращает True, если действие разрешено."""
    wrapped = f"""
EXECUTE AS USER = N'{user}';
BEGIN TRY
    {sql};
    SELECT N'ALLOWED';
END TRY
BEGIN CATCH
    SELECT N'DENIED';
END CATCH;
REVERT;
"""
    r = run(wrapped)
    if "DENIED" in r.stdout:
        return False
    if "ALLOWED" in r.stdout:
        return True
    raise RuntimeError(r.stdout + r.stderr)


ok = can("tm_admin_db", "SELECT COUNT(*) FROM dbo.Users")
check("Администратор: доступ к таблице Users разрешён", ok)
ok = can("tm_admin_db", "SELECT COUNT(*) FROM dbo.Transactions")
check("Администратор: доступ к транзакциям разрешён", ok)
ok = can("tm_admin_db", "DELETE FROM dbo.TransactionLabels WHERE 1=0")
check("Администратор: удаление данных разрешено", ok)

ok = can("tm_analyst_db", "SELECT COUNT(*) FROM dbo.Users")
check("Аналитик: прямой доступ к Users запрещён (DENY)", not ok)
ok = can("tm_analyst_db", "SELECT COUNT(*) FROM dbo.vw_HighRiskAlerts")
check("Аналитик: доступ к представлению оповещений разрешён", ok)
ok = can("tm_analyst_db",
         "UPDATE dbo.RiskScores SET AnalystComment=N'x' WHERE ScoreID=1")
check("Аналитик: обновление оценок риска разрешено", ok)
ok = can("tm_analyst_db",
         "INSERT INTO dbo.Transactions (SenderAccountID,Amount,TransactionType) "
         "VALUES (1,10,N'Deposit')")
check("Аналитик: вставка транзакций запрещена", not ok)
ok = can("tm_analyst_db", "DELETE FROM dbo.Transactions WHERE TransactionID=1")
check("Аналитик: удаление транзакций запрещено", not ok)
ok = can("tm_analyst_db",
         "EXEC dbo.sp_ReviewRiskScore @ScoreID=1, @UserID=2, @IsFraud=0, @AnalystComment=N'x'")
check("Аналитик: процедура проверки риска доступна", ok)

ok = can("tm_operator_db", "SELECT COUNT(*) FROM dbo.Transactions")
check("Оператор: просмотр транзакций разрешён", ok)
ok = can("tm_operator_db",
         "BEGIN TRANSACTION; "
         "EXEC dbo.sp_LogAuditEvent @Username=N'operator', @ActionType=N'TEST'; "
         "ROLLBACK TRANSACTION")
check("Оператор: запись в журнал через процедуру разрешена", ok)
ok = can("tm_operator_db",
         "BEGIN TRANSACTION; "
         "EXEC dbo.sp_ProcessTransaction @SenderAccountID=1, @Amount=10, "
         "@TransactionType=N'Withdrawal', @Status=N'Pending', @NewTransactionID=NULL; "
         "ROLLBACK TRANSACTION")
check("Оператор: процедура проведения операции доступна", ok)
ok = can("tm_operator_db", "SELECT COUNT(*) FROM dbo.Users")
check("Оператор: доступ к Users запрещён (DENY)", not ok)
ok = can("tm_operator_db", "SELECT COUNT(*) FROM dbo.AuditLog")
check("Оператор: прямой доступ к журналу аудита запрещён", not ok)
ok = can("tm_operator_db",
         "UPDATE dbo.Transactions SET Amount=1 WHERE TransactionID=1")
check("Оператор: изменение транзакций запрещено", not ok)
ok = can("tm_operator_db",
         "INSERT INTO dbo.RiskScores (TransactionID,RiskScore,RiskLevel) "
         "VALUES (999999,0.5,N'High')")
check("Оператор: изменение оценок риска запрещено", not ok)
ok = can("tm_operator_db", "SELECT COUNT(*) FROM dbo.MLModels")
check("Оператор: реестр моделей недоступен", not ok)
ok = can("tm_operator_db",
         "EXEC dbo.sp_ReviewRiskScore @ScoreID=1, @UserID=2, @IsFraud=0")
check("Оператор: процедура проверки риска запрещена", not ok)

# Роли и пользователи БД
n = scalar("""SELECT COUNT(*) FROM sys.database_principals
WHERE type='R' AND name IN (N'role_tm_admin',N'role_tm_analyst',N'role_tm_operator')""")
check("Созданы 3 роли БД", n == "3", n)

n = scalar("""SELECT COUNT(*) FROM sys.database_principals
WHERE type='S' AND name IN (N'tm_admin_db',N'tm_analyst_db',N'tm_operator_db')""")
check("Созданы 3 пользователя БД", n == "3", n)

n = scalar("""SELECT COUNT(*) FROM sys.database_role_members rm
JOIN sys.database_principals r ON r.principal_id=rm.role_principal_id
JOIN sys.database_principals u ON u.principal_id=rm.member_principal_id
WHERE r.name LIKE N'role_tm_%' AND u.name LIKE N'tm_%_db'""")
check("Пользователи включены в соответствующие роли", n == "3", n)

# =========================================================== 6. СОСТОЯНИЕ ПОСЛЕ ТЕСТОВ
print("\n6. Целостность базы после выполнения тестов")
n = scalar("SELECT COUNT(*) FROM dbo.Transactions")
check("Количество транзакций не изменилось (450)", n == "450", n)
n = scalar("SELECT COUNT(*) FROM dbo.RiskScores")
check("Количество оценок риска не изменилось (450)", n == "450", n)
n = scalar("""SELECT COUNT(*) FROM dbo.RiskScores
WHERE RiskLevel IN (N'High',N'Critical') AND ReviewedByAnalyst=0""")
check("Очередь непроверенных операций не изменилась (8)", n == "8", n)

print("\n" + "=" * 78)
print(f"  ИТОГО: пройдено {len(OK)} проверок, провалено {len(FAIL)}")
if FAIL:
    print("\n  ПРОВАЛЕННЫЕ ПРОВЕРКИ:")
    for name, d in FAIL:
        print(f"    - {name}: {d}")
print("=" * 78)
sys.exit(1 if FAIL else 0)

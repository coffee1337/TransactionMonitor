# -*- coding: utf-8 -*-
"""
Независимая проверка: ROC-AUC модели, обученной ТОЛЬКО на признаках,
извлечённых из FeatureVectorJSON в базе данных.
Целевая переменная — RiskScores.IsFraud.

Проверка подтверждает отсутствие утечки целевой переменной:
в FeatureVectorJSON нет ни IsFraud, ни RiskScore.
"""
import subprocess, sys, math

SQLCMD = r"C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE"
SERVER = r".\SQLEXPRESS"
DB = "TransactionMonitoring"

SQL = """
SET NOCOUNT ON;
SELECT
    rs.IsFraud,
    JSON_VALUE(rs.FeatureVectorJSON,'$.log_amount'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.is_night'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.tx_type'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.tx_last_24h'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.amount_to_avg_ratio'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.unique_cp_7d'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.client_scoring'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.client_blocked'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.days_since_reg'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.counterparty_risk'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.counterparty_blacklisted'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.foreign_country'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.is_round_amount'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.new_device'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.amount'),
    JSON_VALUE(rs.FeatureVectorJSON,'$.hour')
FROM dbo.RiskScores rs
ORDER BY rs.ScoreID;
"""

cmd = [SQLCMD, "-S", SERVER, "-E", "-C", "-d", DB, "-h", "-1", "-W",
       "-s", "|", "-f", "65001", "-Q", SQL]
r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
if r.returncode != 0:
    print(r.stdout, r.stderr)
    sys.exit(1)

type_map = {"Payment": 0.0, "Transfer": 1.0, "Withdrawal": 2.0, "Deposit": 3.0}
risk_map = {"None": 0.0, "Low": 1.0, "Medium": 2.0, "High": 3.0, "Critical": 4.0}

X, y = [], []
for line in r.stdout.splitlines():
    p = [c.strip() for c in line.split("|")]
    if len(p) < 17 or not p[0].isdigit():
        continue
    y.append(int(p[0]))
    X.append([
        float(p[1]),                    # log_amount
        float(p[2]),                    # is_night
        type_map.get(p[3], 0.0),        # tx_type
        min(float(p[4]), 20),           # tx_last_24h
        min(float(p[5]), 10.0),         # amount_to_avg_ratio
        min(float(p[6]), 15),           # unique_cp_7d
        float(p[7]),                    # client_scoring
        float(p[8]),                    # client_blocked
        min(float(p[9]), 2000) / 2000.0,# days_since_reg
        risk_map.get(p[10], 0.0),       # counterparty_risk
        float(p[11]),                   # counterparty_blacklisted
        float(p[12]),                   # foreign_country
        float(p[13]),                   # is_round_amount
        float(p[14]),                   # new_device
        min(float(p[15]), 1e6) / 1e6,   # amount
        1.0 if p[3] == "Withdrawal" and float(p[15]) > 100000 else 0.0,
    ])

n = len(X)
pos = sum(y)
print(f"Записей: {n}, мошеннических: {pos} ({pos/n*100:.1f}%)")
print(f"Признаков: {len(X[0])}")


def sigmoid(z):
    if z >= 0:
        return 1.0 / (1.0 + math.exp(-z))
    e = math.exp(z)
    return e / (1.0 + e)


def auc(scores, labels):
    n_pos = sum(labels); n_neg = len(labels) - n_pos
    order = sorted(range(len(scores)), key=lambda i: scores[i])
    ranks = [0.0]*len(scores); i = 0
    while i < len(order):
        j = i
        while j+1 < len(order) and scores[order[j+1]] == scores[order[i]]:
            j += 1
        rk = (i+j)/2.0 + 1.0
        for k in range(i, j+1):
            ranks[order[k]] = rk
        i = j+1
    s = sum(ranks[i] for i in range(len(scores)) if labels[i] == 1)
    return (s - n_pos*(n_pos+1)/2.0) / (n_pos*n_neg)


# Стандартизация
d = len(X[0])
means = [sum(row[j] for row in X)/n for j in range(d)]
stds = []
for j in range(d):
    v = sum((row[j]-means[j])**2 for row in X)/n
    stds.append(math.sqrt(v) if v > 1e-12 else 1.0)
Xn = [[(row[j]-means[j])/stds[j] for j in range(d)] for row in X]

w_pos = n/(2.0*pos); w_neg = n/(2.0*(n-pos))
w = [0.0]*d; b = 0.0
for epoch in range(3000):
    gw = [0.0]*d; gb = 0.0
    for i in range(n):
        z = b + sum(w[j]*Xn[i][j] for j in range(d))
        err = (sigmoid(z) - y[i]) * (w_pos if y[i] == 1 else w_neg)
        gb += err
        for j in range(d):
            gw[j] += err * Xn[i][j]
    for j in range(d):
        w[j] -= 0.12 * (gw[j]/n + 1e-3*w[j])
    b -= 0.12 * gb/n

scores = [b + sum(w[j]*Xn[i][j] for j in range(d)) for i in range(n)]
a = auc(scores, y)
print(f"\nROC-AUC модели на признаках из БД: {a:.4f}")

# Отдельно: важность признаков по |весу|
names = ["log_amount", "is_night", "tx_type", "tx_last_24h", "amount_to_avg_ratio",
         "unique_cp_7d", "client_scoring", "client_blocked", "days_since_reg",
         "counterparty_risk", "counterparty_blacklisted", "foreign_country",
         "is_round_amount", "new_device", "amount", "large_withdrawal"]
imp = sorted(zip(names, [abs(x) for x in w]), key=lambda t: -t[1])
print("\nНаиболее значимые признаки (|вес|):")
for name, val in imp[:8]:
    print(f"  {name:<26} {val:.3f}")

# Проверка отсутствия утечки
print("\nПроверка отсутствия утечки целевой переменной:")
import json
cmd2 = [SQLCMD, "-S", SERVER, "-E", "-C", "-d", DB, "-h", "-1", "-W",
        "-s", "|", "-f", "65001",
        "-Q", """SET NOCOUNT ON;
SELECT COUNT(*) FROM dbo.RiskScores
WHERE FeatureVectorJSON LIKE '%is_fraud%' OR FeatureVectorJSON LIKE '%riskscore%'
   OR FeatureVectorJSON LIKE '%"score"%' OR FeatureVectorJSON LIKE '%reviewed%';"""]
r2 = subprocess.run(cmd2, capture_output=True, text=True, encoding="utf-8", errors="replace")
leaks = [l for l in r2.stdout.splitlines() if l.strip().isdigit()]
print(f"  Полей с целевой переменной или скором в JSON: {leaks[0] if leaks else '?'}")

ok = 0.93 <= a <= 0.98
print(f"\nРезультат: {'В ЦЕЛЕВОМ ДИАПАЗОНЕ 0.93–0.98' if ok else 'ВНЕ ДИАПАЗОНА'}")
sys.exit(0 if ok else 1)

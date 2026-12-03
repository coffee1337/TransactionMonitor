using System;
using Microsoft.Data.SqlClient;
using TransactionMonitor.Models;

namespace TransactionMonitor.Services
{
    public enum LoginStatus
    {
        Success,
        InvalidCredentials,
        Blocked,
        Error
    }

    public sealed class LoginResult
    {
        public LoginStatus Status { get; init; }
        public User? User { get; init; }
        public string Message { get; init; } = "";
    }

    /// <summary>
    /// Сессия пользователя: аутентификация по таблице dbo.Users,
    /// журналирование входов и матрица прав доступа.
    /// </summary>
    public static class SessionService
    {
        private static readonly DatabaseService Db = new();

        public static User? CurrentUser { get; private set; }
        public static bool IsLoggedIn => CurrentUser != null;

        // =====================================================================
        // МАТРИЦА ПРАВ
        // =====================================================================

        /// <summary>Регистрация транзакций — разрешена всем ролям, включая оператора.</summary>
        public static bool CanCreateTransaction => IsLoggedIn;

        /// <summary>Ведение справочников (клиенты, счета, контрагенты, метки).</summary>
        public static bool CanManageDictionaries =>
            CurrentUser?.Role is UserRole.Admin or UserRole.Analyst;

        /// <summary>Проверка оценок риска, пересканирование, вердикт аналитика.</summary>
        public static bool CanReviewRisks =>
            CurrentUser?.Role is UserRole.Admin or UserRole.Analyst;

        /// <summary>Экспорт отчётов в CSV.</summary>
        public static bool CanExport =>
            CurrentUser?.Role is UserRole.Admin or UserRole.Analyst;

        /// <summary>Удаление записей справочника меток.</summary>
        public static bool CanDelete => CurrentUser?.Role == UserRole.Admin;

        /// <summary>Администрирование: пользователи, полный журнал, управление моделями.</summary>
        public static bool CanAdminister => CurrentUser?.Role == UserRole.Admin;

        public static int? UserId => CurrentUser?.UserID;
        public static string Username => CurrentUser?.Username ?? "System";
        public static string FullName => CurrentUser?.FullName ?? "";

        // =====================================================================
        // ВХОД И ВЫХОД
        // =====================================================================

        public static LoginResult Login(string username, string password)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            {
                return new LoginResult
                {
                    Status = LoginStatus.InvalidCredentials,
                    Message = "Введите логин и пароль"
                };
            }

            try
            {
                var user = Db.Authenticate(username.Trim(), password, out var resultCode);

                switch (resultCode)
                {
                    case "BLOCKED":
                        TryLogAudit(null, username.Trim(), "USER_LOGIN_BLOCKED", "Users", null,
                            "Попытка входа в заблокированную учётную запись");
                        return new LoginResult
                        {
                            Status = LoginStatus.Blocked,
                            Message = "Учётная запись заблокирована администратором"
                        };

                    case "NOT_FOUND":
                    case "BAD_PASSWORD":
                        TryLogAudit(null, username.Trim(), "USER_LOGIN_FAILED", "Users", null,
                            resultCode == "NOT_FOUND"
                                ? "Пользователь не найден"
                                : "Неверный пароль");
                        return new LoginResult
                        {
                            Status = LoginStatus.InvalidCredentials,
                            Message = "Неверный логин или пароль"
                        };
                }

                if (user == null)
                {
                    return new LoginResult
                    {
                        Status = LoginStatus.InvalidCredentials,
                        Message = "Неверный логин или пароль"
                    };
                }

                Db.UpdateLastLogin(user.UserID);
                TryLogAudit(user.UserID, user.Username, "USER_LOGIN", "Users", user.UserID,
                    $"Успешный вход в систему (роль {user.RoleCode})");

                CurrentUser = user;
                return new LoginResult { Status = LoginStatus.Success, User = user };
            }
            catch (SqlException ex)
            {
                return new LoginResult
                {
                    Status = LoginStatus.Error,
                    Message = $"Ошибка подключения к базе данных: {ex.Message}"
                };
            }
            catch (Exception ex)
            {
                return new LoginResult
                {
                    Status = LoginStatus.Error,
                    Message = $"Не удалось выполнить вход: {ex.Message}"
                };
            }
        }

        public static void Logout()
        {
            if (CurrentUser != null)
            {
                TryLogAudit(CurrentUser.UserID, CurrentUser.Username, "USER_LOGOUT", "Users",
                    CurrentUser.UserID, "Выход из системы");
            }
            CurrentUser = null;
        }

        private static void TryLogAudit(int? userId, string username, string actionType,
                                        string? entityName, int? entityId, string? details)
        {
            try
            {
                Db.LogAudit(userId, username, actionType, entityName, entityId, details);
            }
            catch
            {
                // Сбой журналирования не должен блокировать вход пользователя.
            }
        }
    }
}

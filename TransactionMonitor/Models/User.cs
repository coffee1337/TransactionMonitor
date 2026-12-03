namespace TransactionMonitor.Models
{
    public enum UserRole
    {
        Admin,
        Analyst,
        Operator
    }

    /// <summary>
    /// Пользователь приложения. Соответствует строке таблицы dbo.Users.
    /// Пароль в модели не хранится: проверка выполняется по соли и хэшу в БД.
    /// </summary>
    public class User
    {
        public int UserID { get; set; }
        public string Username { get; set; } = "";
        public string FullName { get; set; } = "";
        public UserRole Role { get; set; }
        public string? Email { get; set; }
        public bool IsActive { get; set; } = true;

        public string RoleDisplayName => Role switch
        {
            UserRole.Admin => "Администратор",
            UserRole.Analyst => "Аналитик",
            UserRole.Operator => "Оператор",
            _ => ""
        };

        public string RoleCode => Role switch
        {
            UserRole.Admin => "Admin",
            UserRole.Analyst => "Analyst",
            UserRole.Operator => "Operator",
            _ => "Operator"
        };

        public static UserRole ParseRole(string? value) => value switch
        {
            "Admin" => UserRole.Admin,
            "Analyst" => UserRole.Analyst,
            _ => UserRole.Operator
        };
    }
}

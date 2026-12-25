namespace ContasMensais.API.Models;

// OwnerId das finanças identifica o espaço. O pessoal conserva o ID original do usuário.
public sealed class FinancialSpace
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public bool IsHousehold { get; set; }
    public string? Name { get; set; }

    public static FinancialSpace Personal(Guid userId) => new() { Id = userId, UserId = userId };
}

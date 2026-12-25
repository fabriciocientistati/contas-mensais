namespace ContasMensais.API.Models;

// Dados adicionais em tabelas novas. Não se altera nem se reinterpreta o cadastro antigo.
public sealed class AccessProfile
{
    public Guid UserId { get; set; }
    public bool Active { get; set; } = true;
    public string TimeZone { get; set; } = "America/Cuiaba";
    public DateTime? DeletionRequestedUtc { get; set; }
    public string? RecoveryHash { get; set; }
    public int Version { get; set; } = 1;
    public int SessionGeneration { get; set; }
}

public sealed class PrivateSession
{
    public string Id { get; set; } = "";
    public Guid UserId { get; set; }
    public int Generation { get; set; }
    public DateTime ExpiresUtc { get; set; }
}

public sealed class SignupInvitation
{
    public string CodeHash { get; set; } = "";
    public Guid IssuerId { get; set; }
    public string Email { get; set; } = "";
    public DateTime ExpiresUtc { get; set; }
}

public sealed class Membership
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid? UserId { get; set; }
    public string Email { get; set; } = "";
    public string Role { get; set; } = "";
    public string? CodeHash { get; set; }
    public DateTime ExpiresUtc { get; set; }
}

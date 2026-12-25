namespace ContasMensais.API.Models;

public sealed class AuthSettings
{
    public int SessionMinutes { get; set; } = 480;
    public string? AccessAdminId { get; set; }
    public string? LegacyOwnerId { get; set; }
}

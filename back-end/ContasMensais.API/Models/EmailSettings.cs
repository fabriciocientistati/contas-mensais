namespace ContasMensais.API.Models;

public sealed class EmailSettings
{
    public bool Enabled { get; init; }
    public string Remetente { get; init; } = string.Empty;
}

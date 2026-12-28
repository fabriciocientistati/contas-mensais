using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Planning;

/// <summary>Conta cujo saldo mostra o progresso de uma meta de reserva. Não movimenta dinheiro.</summary>
internal sealed class GoalAccount
{
    internal const string Table = "GoalAccounts";
    public Guid GoalId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid WalletId { get; set; }

    internal static void Configure(ModelBuilder model)
    {
        var link = model.Entity<GoalAccount>().ToTable(Table);
        link.HasKey(x => x.GoalId);
        // O mesmo dinheiro não pode contar em duas metas.
        link.HasIndex(x => new { x.OwnerId, x.WalletId }).IsUnique();
        link.HasOne<Goal>().WithMany().HasForeignKey(x => x.GoalId).OnDelete(DeleteBehavior.Cascade);
        // Sem a conta, a meta volta ao último progresso gravado.
        link.HasOne<Wallet>().WithMany().HasForeignKey(x => new { x.OwnerId, x.WalletId })
            .HasPrincipalKey(x => new { x.OwnerId, x.Id }).OnDelete(DeleteBehavior.Cascade);
    }

    /// <returns>Uma recusa, ou nulo quando o vínculo pode ser gravado.</returns>
    internal static async Task<IResult?> Link(AppDbContext db, Goal goal, Guid? walletId)
    {
        var links = db.Set<GoalAccount>();
        var current = await links.SingleOrDefaultAsync(x => x.GoalId == goal.Id);
        if (walletId is not { } id)
        {
            if (current != null) links.Remove(current);
            return null;
        }
        if (goal.Kind != "reserva")
            return Results.Problem(detail: "Só uma meta de reserva acompanha o saldo de uma conta.", statusCode: 400);
        if (!await db.Set<Wallet>().AnyAsync(x => x.OwnerId == goal.OwnerId && x.Id == id))
            return Results.Problem(detail: "Registro não encontrado.", statusCode: 404);
        if (await links.AnyAsync(x => x.OwnerId == goal.OwnerId && x.WalletId == id && x.GoalId != goal.Id))
            return Results.Problem(detail: "Esta conta já acompanha outra meta. O mesmo dinheiro contaria duas vezes.", statusCode: 409);
        if (current != null) current.WalletId = id;
        else links.Add(new GoalAccount { GoalId = goal.Id, OwnerId = goal.OwnerId, WalletId = id });
        return null;
    }
}

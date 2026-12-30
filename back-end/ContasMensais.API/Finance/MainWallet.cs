using ContasMensais.API.DbContext;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Finance;

/// <summary>Conta do dia a dia que aparece como saldo atual do espaço. Não movimenta dinheiro.</summary>
internal sealed class MainWallet
{
    internal const string Table = "MainWallets";
    public Guid OwnerId { get; set; }
    public Guid WalletId { get; set; }

    internal static void Configure(ModelBuilder model)
    {
        var main = model.Entity<MainWallet>().ToTable(Table);
        main.HasKey(x => x.OwnerId);
        main.Property(x => x.OwnerId).ValueGeneratedNever();
        main.HasOne<Wallet>().WithMany().HasForeignKey(x => new { x.OwnerId, x.WalletId })
            .HasPrincipalKey(x => new { x.OwnerId, x.Id }).OnDelete(DeleteBehavior.Cascade);
    }

    /// <summary>Reserva e investimento são dinheiro guardado e não pagam as contas do mês.</summary>
    internal static bool Everyday(string kind) => kind is "banco" or "carteira";

    /// <summary>A conta escolhida. Sem escolha, a única do dia a dia, se houver só uma.</summary>
    internal static async Task<Guid?> Find(AppDbContext db, Guid owner, IEnumerable<(Guid Id, string Kind)> wallets,
        CancellationToken ct)
    {
        var everyday = wallets.Where(w => Everyday(w.Kind)).Select(w => w.Id).ToList();
        var chosen = await db.Set<MainWallet>().AsNoTracking().Where(x => x.OwnerId == owner)
            .Select(x => (Guid?)x.WalletId).SingleOrDefaultAsync(ct);
        return chosen is { } id && everyday.Contains(id) ? id : everyday.Count == 1 ? everyday[0] : null;
    }

    /// <summary>Uma conta principal só perde o lugar para outra, ou quando passa a guardar dinheiro.</summary>
    internal static async Task Choose(AppDbContext db, Wallet wallet, bool chosen)
    {
        var current = await db.Set<MainWallet>().SingleOrDefaultAsync(x => x.OwnerId == wallet.OwnerId);
        if (!Everyday(wallet.Kind))
        {
            if (current?.WalletId == wallet.Id) db.Remove(current);
        }
        else if (chosen && current is null) db.Add(new MainWallet { OwnerId = wallet.OwnerId, WalletId = wallet.Id });
        else if (chosen) current!.WalletId = wallet.Id;
    }
}

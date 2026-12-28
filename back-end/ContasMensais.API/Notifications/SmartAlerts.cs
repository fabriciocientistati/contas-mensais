using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ContasMensais.API.Authorization;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using ContasMensais.API.Planning;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.Notifications;

/// <summary>Registro do que já foi avisado a cada pessoa, para não repetir o mesmo aviso todo dia.</summary>
internal sealed class AlertDelivery
{
    internal const string Table = "AlertDeliveries";
    public Guid UserId { get; set; }
    public Guid OwnerId { get; set; }
    public string Key { get; set; } = "";
    public DateOnly LocalDay { get; set; }

    internal static void Configure(ModelBuilder model)
    {
        var entity = model.Entity<AlertDelivery>().ToTable(Table);
        entity.HasKey(x => new { x.UserId, x.OwnerId, x.Key });
        entity.Property(x => x.Key).HasMaxLength(120);
        entity.HasIndex(x => x.LocalDay);
        entity.HasOne<Usuario>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<FinancialSpace>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Avisos de orçamento, aumento de contas e saldo negativo. Somente leitura dos lançamentos.</summary>
internal static class SmartAlerts
{
    internal const string Limit = "limite";
    internal const string Increase = "aumento";
    internal const string Negative = "negativo";
    internal static readonly string[] Kinds = [Limit, Increase, Negative];
    private const string Checked = "verificacao";
    private const int Horizon = 30;

    internal sealed record Alert(string Key, string Kind, bool Reached = false, DateOnly? Date = null);
    internal sealed record Message(string Payload, IReadOnlyList<AlertDelivery> Deliveries);

    /// <summary>Reserva a verificação do dia. Só uma réplica prossegue, e uma falha não se repete a cada minuto.</summary>
    internal static async Task<bool> Reserve(AppDbContext db, Guid user, DateOnly today, CancellationToken ct)
    {
        var marker = db.Set<AlertDelivery>().Where(x => x.UserId == user && x.OwnerId == user && x.Key == Checked);
        if (await marker.AnyAsync(ct))
            return await marker.Where(x => x.LocalDay != today)
                .ExecuteUpdateAsync(x => x.SetProperty(d => d.LocalDay, today), ct) == 1;
        var created = new AlertDelivery { UserId = user, OwnerId = user, Key = Checked, LocalDay = today };
        db.Add(created);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            if (await marker.AnyAsync(ct)) return false;
            throw;
        }
        finally { db.Entry(created).State = EntityState.Detached; }
    }

    internal static async Task<Message?> Build(AppDbContext db, Guid user, DateOnly today, string[] kinds, CancellationToken ct)
    {
        var history = db.Set<AlertDelivery>();
        var spaces = await Family.Accessible(db, user).OrderBy(s => s.Id == user).ThenBy(s => s.Name)
            .Select(s => new { s.Id, s.Name }).ToListAsync(ct);
        var lines = new List<string>();
        var deliveries = new List<AlertDelivery>();
        foreach (var space in spaces)
        {
            var alerts = await Evaluate(db, space.Id, today, kinds, ct);
            // O saldo voltou a ficar positivo. Uma nova queda merece outro aviso.
            if (kinds.Contains(Negative) && alerts.All(a => a.Kind != Negative))
                await history.Where(x => x.UserId == user && x.OwnerId == space.Id && x.Key == Negative).ExecuteDeleteAsync(ct);
            var keys = alerts.Select(a => a.Key).ToArray();
            var known = await history.Where(x => x.UserId == user && x.OwnerId == space.Id && keys.Contains(x.Key))
                .Select(x => x.Key).ToListAsync(ct);
            var fresh = alerts.Where(a => !known.Contains(a.Key)).ToList();
            if (fresh.Count == 0) continue;
            lines.Add($"{(space.Id == user ? "Meu espaço" : space.Name)}: {Describe(fresh)}.");
            deliveries.AddRange(fresh.Select(a => new AlertDelivery
            {
                UserId = user, OwnerId = space.Id, Key = a.Key, LocalDay = today
            }));
        }
        return lines.Count == 0 ? null
            : new(JsonSerializer.Serialize(new { tag = "alertas", body = string.Join("\n", lines) }), deliveries);
    }

    // A tela bloqueada fica visível a terceiros. O texto não leva categoria, descrição nem valor.
    internal static string Describe(IReadOnlyCollection<Alert> alerts)
    {
        var parts = new List<string>();
        var reached = alerts.Count(a => a is { Kind: Limit, Reached: true });
        var near = alerts.Count(a => a is { Kind: Limit, Reached: false });
        var increases = alerts.Count(a => a.Kind == Increase);
        if (reached > 0) parts.Add(reached == 1 ? "um limite do mês foi atingido" : $"{reached} limites do mês foram atingidos");
        if (near > 0) parts.Add(near == 1 ? "um limite do mês passou de 80%" : $"{near} limites do mês passaram de 80%");
        if (increases > 0) parts.Add(increases == 1 ? "uma conta ficou mais cara" : $"{increases} contas ficaram mais caras");
        if (alerts.FirstOrDefault(a => a.Kind == Negative) is { Date: { } date })
            parts.Add($"o saldo previsto fica negativo em {date:dd/MM}");
        return parts.Count == 1 ? parts[0] : string.Join(", ", parts.SkipLast(1)) + " e " + parts[^1];
    }

    internal static async Task<List<Alert>> Evaluate(AppDbContext db, Guid owner, DateOnly today, string[] kinds,
        CancellationToken ct)
    {
        var alerts = new List<Alert>();
        if (kinds.Contains(Limit))
        {
            var month = new DateOnly(today.Year, today.Month, 1);
            var limits = await db.Set<Budget>().AsNoTracking().Where(b => b.OwnerId == owner && b.Month == month)
                .Select(b => new { b.CategoryId, b.LimitCents }).ToListAsync(ct);
            if (limits.Count > 0)
            {
                var spent = (await FinanceModule.SpendingBetween(db, owner, month, month.AddMonths(1), ct))
                    .Where(s => s.CategoryId != null).GroupBy(s => s.CategoryId!.Value)
                    .ToDictionary(g => g.Key, g => g.Sum(s => s.AmountCents));
                foreach (var limit in limits)
                {
                    var amount = spent.GetValueOrDefault(limit.CategoryId);
                    if (amount * 5 < limit.LimitCents * 4) continue;
                    var reached = amount >= limit.LimitCents;
                    // O valor do limite entra na chave. Um limite novo volta a avisar.
                    alerts.Add(new($"{Limit}:{limit.CategoryId:N}:{month:yyyyMM}:{limit.LimitCents}:{(reached ? 100 : 80)}",
                        Limit, reached));
                }
            }
        }
        if (kinds.Contains(Increase))
            foreach (var charge in await FinanceModule.RecurringChargesOf(db, owner, today, ct))
                if (charge.Increase is { } increase)
                    alerts.Add(new($"{Increase}:{Merchant(charge.Description)}:{increase.Date:yyyyMM}", Increase));
        // Sem conta financeira não há saldo para comparar, e qualquer despesa pareceria um problema.
        if (kinds.Contains(Negative) && await db.Set<Wallet>().AnyAsync(w => w.OwnerId == owner, ct))
        {
            var pending = await FinanceModule.PendingUntil(db, owner, today.AddDays(Horizon + 1), ct);
            var balance = await FinanceModule.BalanceAt(db, owner, today, ct);
            if (DailyForecast.Build(balance, today, today, pending).NegativeDate is { } date)
                alerts.Add(new(Negative, Negative, Date: date));
        }
        return alerts;
    }

    private static string Merchant(string description) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(RecurringCharges.Key(description))))[..24];
}

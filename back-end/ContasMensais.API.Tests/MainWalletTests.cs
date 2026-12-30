using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.DbContext;
using Xunit;

namespace ContasMensais.API.Tests;

public sealed class MainWalletTests
{
    [Fact]
    public async Task ContaPrincipalMudaSomentePorEscolhaESemAlterarOsTotais()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var other = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        static object Account(string name, string kind, long cents, bool main = false, int? version = null) => new
        {
            requestId = Guid.NewGuid(), name, kind, openingCents = cents, openingDate = "2024-01-01", main, version
        };
        async Task<Guid> New(string name, string kind, long cents, bool main = false)
        {
            using var response = await client.PostAsJsonAsync("/carteiras", Account(name, kind, cents, main));
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }
        async Task<(Guid? Main, long Balance, long Projected)> Summary(HttpClient? who = null)
        {
            var now = DateTime.UtcNow;
            var data = await (who ?? client).GetFromJsonAsync<JsonElement>($"/financeiro/resumo?ano={now.Year}&mes={now.Month}");
            var main = data.GetProperty("mainWalletId");
            return (main.ValueKind == JsonValueKind.Null ? null : main.GetGuid(),
                data.GetProperty("balanceCents").GetInt64(), data.GetProperty("projectedCents").GetInt64());
        }

        // Dinheiro guardado nunca é a principal. A única conta do dia a dia é, mesmo sem escolha.
        await New("Reserva", "reserva", 500_000, main: true);
        Assert.Null((await Summary()).Main);
        var wallet = await New("Carteira", "carteira", 20_000);
        await New("Tesouro", "investimento", 1_000_000);
        Assert.Equal((wallet, 1_520_000, 1_520_000), await Summary());

        // Com duas, a escolha é da pessoa.
        var bank = await New("Banco", "banco", 30_000);
        Assert.Null((await Summary()).Main);
        async Task Save(Guid id, object data) =>
            (await client.PutAsJsonAsync($"/carteiras/{id}", data)).EnsureSuccessStatusCode();
        await Save(bank, Account("Banco", "banco", 30_000, main: true, version: 1));
        Assert.Equal((bank, 1_550_000, 1_550_000), await Summary());
        // Renomear sem marcar mantém a principal, e marcar outra troca.
        await Save(bank, Account("Banco novo", "banco", 30_000, version: 2));
        Assert.Equal(bank, (await Summary()).Main);
        await Save(wallet, Account("Carteira", "carteira", 20_000, main: true, version: 1));
        Assert.Equal(wallet, (await Summary()).Main);

        // Ao virar investimento, deixa o lugar para a conta que restou.
        await Save(wallet, Account("Carteira", "investimento", 20_000, version: 2));
        Assert.Equal((bank, 1_550_000, 1_550_000), await Summary());
        await Save(bank, Account("Banco novo", "banco", 30_000, main: true, version: 3));
        (await client.PostAsJsonAsync($"/carteiras/{bank}/excluir", new { requestId = Guid.NewGuid(), version = 4 }))
            .EnsureSuccessStatusCode();
        Assert.Null((await Summary()).Main);

        Assert.Null((await Summary(other)).Main);
        using var foreign = await other.PutAsJsonAsync($"/carteiras/{wallet}", Account("X", "banco", 0, main: true, version: 3));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Fact]
    public void IncrementoCriaSomenteAContaPrincipal()
    {
        var sql = Schema.Generate("postgresql", "principal");
        Assert.Equal(1, sql.Split("CREATE TABLE").Length - 1);
        Assert.Contains("\"MainWallets\"", sql);
        Assert.DoesNotContain("ALTER", sql);
        Assert.DoesNotContain("DROP", sql);
    }
}

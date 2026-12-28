using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.DbContext;
using Xunit;

namespace ContasMensais.API.Tests;

public sealed class GoalAccountTests
{
    [Fact]
    public async Task MetaAcompanhaUmaContaDoProprioEspacoSemRepetirOMesmoDinheiro()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var other = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        static async Task<Guid> Created(HttpClient who, string route, object data)
        {
            using var response = await who.PostAsJsonAsync(route, data);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }
        static object Account(string name) => new { name, kind = "reserva", openingCents = 5_000, openingDate = "2024-01-01" };
        static object Goal(string name, Guid? walletId, int version = 0, string kind = "reserva") => new
        {
            requestId = Guid.NewGuid(), name, kind, targetCents = 20_000, currentCents = 5_000, version, walletId
        };
        var reserve = await Created(client, "/carteiras", Account("Reserva"));
        var foreign = await Created(other, "/carteiras", Account("Alheia"));
        var goal = await Created(client, "/metas", Goal("Viagem", reserve));
        async Task<Guid?> Linked()
        {
            var item = (await client.GetFromJsonAsync<JsonElement>("/metas")).EnumerateArray()
                .Single(x => x.GetProperty("id").GetGuid() == goal);
            Assert.Equal(5_000, item.GetProperty("currentCents").GetInt64());
            return item.GetProperty("walletId").ValueKind == JsonValueKind.Null ? null : item.GetProperty("walletId").GetGuid();
        }
        async Task<HttpStatusCode> New(object data)
        {
            using var response = await client.PostAsJsonAsync("/metas", data);
            return response.StatusCode;
        }
        Assert.Equal(reserve, await Linked());
        Assert.Equal(HttpStatusCode.Conflict, await New(Goal("Repetida", reserve)));
        Assert.Equal(HttpStatusCode.NotFound, await New(Goal("De outra pessoa", foreign)));
        var free = await Created(client, "/carteiras", Account("Livre"));
        Assert.Equal(HttpStatusCode.BadRequest, await New(Goal("Dívida", free, kind: "divida")));
        Assert.Single((await client.GetFromJsonAsync<JsonElement>("/metas")).EnumerateArray());

        // Trocar, desligar e excluir a conta preserva a meta.
        (await client.PutAsJsonAsync($"/metas/{goal}", Goal("Viagem", free, 1))).EnsureSuccessStatusCode();
        Assert.Equal(free, await Linked());
        (await client.PutAsJsonAsync($"/metas/{goal}", Goal("Viagem", null, 2))).EnsureSuccessStatusCode();
        Assert.Null(await Linked());
        (await client.PutAsJsonAsync($"/metas/{goal}", Goal("Viagem", free, 3))).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/carteiras/{free}/excluir", new { requestId = Guid.NewGuid(), version = 1 }))
            .EnsureSuccessStatusCode();
        Assert.Null(await Linked());
    }

    [Fact]
    public void IncrementoCriaSomenteOVinculoDasMetas()
    {
        var sql = Schema.Generate("postgresql", "metas");
        Assert.Equal(1, sql.Split("CREATE TABLE").Length - 1);
        Assert.Contains("\"GoalAccounts\"", sql);
        Assert.DoesNotContain("ALTER", sql);
        Assert.DoesNotContain("DROP", sql);
    }
}

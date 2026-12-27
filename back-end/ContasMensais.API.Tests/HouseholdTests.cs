using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.DbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;
using static System.Net.HttpStatusCode;

namespace ContasMensais.API.Tests;

public sealed class HouseholdTests
{
    private const string Summary = "/financeiro/resumo?ano=2025&mes=4";
    private static readonly object Home = new { nome = "  Nossa casa  " };

    private static async Task<JsonElement> Post(HttpClient client, string path, object body)
    {
        using var result = await client.PostAsJsonAsync(path, body);
        result.EnsureSuccessStatusCode();
        return await result.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement[]> Spaces(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement[]>("/espacos"))!;

    private static async Task<Guid> NewHouse(HttpClient owner)
    {
        using var response = await owner.PostAsJsonAsync("/espacos", Home);
        Assert.Equal(Created, response.StatusCode);
        var house = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Nossa casa", house.GetProperty("nome").GetString());
        Assert.True(house.GetProperty("isHousehold").GetBoolean());
        Assert.Equal("proprietario", house.GetProperty("role").GetString());
        var id = house.GetProperty("ownerId").GetGuid();
        Assert.NotEqual(Dono, id);
        owner.DefaultRequestHeaders.Add("X-Espaco", id.ToString());
        return id;
    }

    private static async Task Join(HttpClient owner, HttpClient member, Guid espacoId, string role)
    {
        member.DefaultRequestHeaders.Add("X-Espaco", espacoId.ToString());
        var invitation = await Post(owner, "/familia", new { espacoId, role, email = Email(Comum) });
        Assert.Equal(Forbidden, (await member.GetAsync(Summary)).StatusCode);
        Assert.Single(await Spaces(member));
        var codigo = invitation.GetProperty("codigo").GetString();
        Assert.Equal(NoContent, (await member.PostAsJsonAsync("/familia/aceitar", new { codigo })).StatusCode);
        var spaces = await Spaces(member);
        Assert.Equal(2, spaces.Length);
        Assert.Equal(Comum, spaces[0].GetProperty("ownerId").GetGuid());
        Assert.Equal(espacoId, spaces[1].GetProperty("ownerId").GetGuid());
        Assert.True(spaces[1].GetProperty("isHousehold").GetBoolean());
        Assert.Equal(role, spaces[1].GetProperty("role").GetString());
    }

    [Fact]
    public async Task UmaCasaSemCompartilharContasPessoaisNemDuplicarPagamento()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        using var spouse = await api.EntrarAsync(Comum);
        using var admin = await api.EntrarAsync(Gestor);
        var date = new DateOnly(2025, 4, 5);
        var wallet = new { name = "Banco", openingCents = 10000, kind = "banco", openingDate = date };
        var privateWallet = (await Post(owner, "/carteiras", wallet)).GetProperty("id").GetGuid();
        var privateEntry = await Post(owner, "/lancamentos", new
        {
            kind = "despesa", dueDate = date, amountCents = 9900, description = "Só pessoal",
            walletId = privateWallet, requestId = Guid.NewGuid()
        });

        Assert.Equal(BadRequest, (await owner.PostAsJsonAsync("/espacos", new { nome = "  " })).StatusCode);
        var id = await NewHouse(owner);
        Assert.Equal(Conflict, (await owner.PostAsJsonAsync("/espacos", Home)).StatusCode);
        Assert.Equal(2, (await Spaces(owner)).Length);
        admin.DefaultRequestHeaders.Add("X-Espaco", id.ToString());
        Assert.Equal(Forbidden, (await admin.GetAsync(Summary)).StatusCode);
        await Join(owner, spouse, id, "editor");
        var empty = await spouse.GetFromJsonAsync<JsonElement>(Summary);
        Assert.Equal(8, empty.GetProperty("categories").GetArrayLength());
        Assert.Equal(0, empty.GetProperty("wallets").GetArrayLength());
        Assert.Equal(0, empty.GetProperty("payableCents").GetInt64());
        var privateId = privateEntry.GetProperty("id").GetGuid();
        Assert.Equal(NotFound, (await spouse.GetAsync($"/lancamentos/{privateId}")).StatusCode);
        var mail = await spouse.GetFromJsonAsync<JsonElement>("/avisos-email");
        Assert.False(mail.GetProperty("own").GetBoolean());
        Assert.Single(mail.EnumerateObject());
        var mailPreview = await spouse.GetFromJsonAsync<JsonElement>("/avisos-email/previa");
        Assert.Equal(JsonValueKind.Null, mailPreview.GetProperty("html").ValueKind);
        var walletId = (await Post(owner, "/carteiras", wallet)).GetProperty("id").GetGuid();
        var expense = new { kind = "despesa", dueDate = date, amountCents = 3400, description = "Água",
            walletId, requestId = Guid.NewGuid() };
        Assert.Equal(NotFound, (await spouse.PostAsJsonAsync("/lancamentos", expense with
            { walletId = privateWallet })).StatusCode);
        var item = await Post(owner, "/lancamentos", expense);
        var path = "/lancamentos/" + item.GetProperty("id").GetGuid();
        var pay = new { walletId, date, version = item.GetProperty("version").GetInt32(), requestId = Guid.NewGuid() };
        await Post(spouse, path + "/pagar", pay);
        Assert.Equal(Conflict, (await owner.PostAsJsonAsync(path + "/pagar",
            pay with { requestId = Guid.NewGuid() })).StatusCode);
        var history = await owner.GetFromJsonAsync<JsonElement[]>(path + "/historico");
        Assert.Equal(new[] { Dono, Comum }, history!.Select(e => e.GetProperty("actorId").GetGuid()));
        foreach (var person in new[] { owner, spouse })
        {
            var summary = await person.GetFromJsonAsync<JsonElement>(Summary);
            Assert.Equal(6600, summary.GetProperty("balanceCents").GetInt64());
            Assert.Equal(3400, summary.GetProperty("paidCents").GetInt64());
            Assert.Equal(0, summary.GetProperty("payableCents").GetInt64());
            person.DefaultRequestHeaders.Remove("X-Espaco");
            Assert.Equal(NotFound, (await person.GetAsync(path)).StatusCode);
        }
        var personal = await owner.GetFromJsonAsync<JsonElement>(Summary);
        Assert.Equal(9900, personal.GetProperty("payableCents").GetInt64());
        Assert.Equal(10000, personal.GetProperty("balanceCents").GetInt64());
        spouse.DefaultRequestHeaders.Add("X-Espaco", Dono.ToString());
        Assert.Equal(Forbidden, (await spouse.GetAsync(Summary)).StatusCode);
    }

    [Theory]
    [InlineData("leitor")]
    [InlineData("editor")]
    public async Task SomenteTitularControlaMembrosEARevogacaoSeAplicaTambemAosAvisos(string role)
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        using var person = await api.EntrarAsync(Comum);
        var id = await NewHouse(owner);
        await Join(owner, person, id, role);
        var members = "/familia?espacoId=" + id;
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement[]>("/familia"))!);
        Assert.Equal(NotFound, (await person.GetAsync(members)).StatusCode);
        Assert.Equal(NotFound, (await person.PostAsJsonAsync("/familia",
            new { email = Email(Gestor), role = "editor", espacoId = id })).StatusCode);
        var accepted = Assert.Single((await owner.GetFromJsonAsync<JsonElement[]>(members))!);
        var path = "/familia/" + accepted.GetProperty("id").GetGuid();
        Assert.Equal(NotFound, (await person.DeleteAsync(path)).StatusCode);
        if (role == "leitor")
        {
            Assert.Equal(Forbidden, (await person.PostAsJsonAsync("/categorias",
                new { name = "Teste", color = "#123456" })).StatusCode);
            var settings = new { daysBefore = 5, created = false, paid = true, changes = true, version = 0 };
            Assert.Equal(NoContent, (await person.PutAsJsonAsync("/notificacoes/preferencias", settings)).StatusCode);
            var data = await person.GetFromJsonAsync<JsonElement>("/notificacoes");
            Assert.Equal(NoContent, (await person.PostAsJsonAsync("/notificacoes/lidas",
                new { all = true, through = data.GetProperty("asOf") })).StatusCode);
        }
        Assert.Equal(NoContent, (await owner.DeleteAsync(path)).StatusCode);
        Assert.Single(await Spaces(person));
        Assert.Equal(Forbidden, (await person.GetAsync("/notificacoes/resumo")).StatusCode);
        Assert.Equal(Forbidden, (await person.GetAsync(Summary)).StatusCode);
    }

    [Fact]
    public async Task SuspensaoDoTitularEscondeACasaEExclusaoRevogaInclusiveConvitesPendentes()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        using var admin = await api.EntrarAsync(Gestor);
        using var member = await api.EntrarAsync(Comum);
        var id = await NewHouse(owner);
        await Join(owner, member, id, "editor");
        var pending = await Post(owner, "/familia", new { email = Email(Gestor), role = "leitor", espacoId = id });
        var access = $"/usuarios/{Dono}/acesso";
        Assert.Equal(NoContent, (await admin.PutAsJsonAsync(access, new { ativo = false })).StatusCode);
        Assert.Single(await Spaces(member));
        Assert.Equal(Forbidden, (await member.GetAsync(Summary)).StatusCode);
        Assert.Equal(BadRequest, (await admin.PostAsJsonAsync("/familia/aceitar",
            new { codigo = pending.GetProperty("codigo") })).StatusCode);
        Assert.Equal(NoContent, (await admin.PutAsJsonAsync(access, new { ativo = true })).StatusCode);
        Assert.Equal(OK, (await member.GetAsync(Summary)).StatusCode);
        using var restored = await api.EntrarAsync(Dono);
        Assert.Equal(Accepted, (await restored.PostAsJsonAsync("/auth/exclusao",
            new { password = api.Senha })).StatusCode);
        Assert.Equal(Forbidden, (await member.GetAsync(Summary)).StatusCode);
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Memberships.AnyAsync(m => m.OwnerId == id));
    }
}

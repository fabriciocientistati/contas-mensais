using System.Net.Http.Json;
using System.Text.Json;
using ContasMensais.API.DbContext;
using ContasMensais.API.Finance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;
using static System.Net.HttpStatusCode;

namespace ContasMensais.API.Tests;

public sealed class AcessoPrivadoTests
{
    private const string Legado = "/legado?ano=2025&mes=1";
    private const string Resumo = "/financeiro/resumo?ano=2025&mes=1";

    [Fact]
    public async Task AnonimoOuCookieInvalidoNaoAcessaRotasPrivadas()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", "contas-local=" + new string('A', 43));
        foreach (var url in new[] { "/", "/auth/me", "/usuarios", "/auth/permissoes", Legado, Resumo,
                     "/familia", "/espacos", "/lancamentos/exportar/pdf", "/lancamentos/exportar/csv" })
        {
            using var result = await client.GetAsync(url);
            Assert.Equal(Unauthorized, result.StatusCode);
            Assert.True(result.Headers.CacheControl?.NoStore);
        }
        using var login = await client.PostAsJsonAsync("/auth/login", new { email = Email(Comum), password = api.Senha });
        Assert.Equal(Forbidden, login.StatusCode);
    }

    [Fact]
    public async Task AcessoAoLegadoEAdministracaoSaoIndependentes()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        using var admin = await api.EntrarAsync(Gestor);
        using var user = await api.EntrarAsync(Comum);
        Assert.Equal(Forbidden, (await user.GetAsync(Legado)).StatusCode);
        Assert.Equal(Forbidden, (await user.GetAsync("/usuarios")).StatusCode);
        Assert.Equal(Forbidden, (await owner.GetAsync("/usuarios")).StatusCode);
        Assert.Equal(OK, (await admin.GetAsync("/usuarios")).StatusCode);
        Assert.Equal(Forbidden, (await admin.GetAsync(Legado)).StatusCode);
        Assert.Equal(Forbidden, (await user.PostAsJsonAsync("/usuarios/convites", new {email = Email(Guid.NewGuid())})).StatusCode);
        var archive = await owner.GetFromJsonAsync<JsonElement>(Legado);
        Assert.Equal(2, archive.GetProperty("contas").GetArrayLength());
        Assert.Equal(500m, archive.GetProperty("receitas")[0].GetProperty("valorTotal").GetDecimal());
        Assert.Equal(NotFound, (await owner.GetAsync("/contas")).StatusCode);
        Assert.Equal(NotFound, (await owner.GetAsync("/receitas")).StatusCode);
        Assert.Equal(NotFound, (await owner.PostAsync("/email/test", null)).StatusCode);
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await db.Set<Entry>().ToListAsync());
        Assert.Equal(1, await db.Receitas.CountAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalido")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task SemPermissoesEspeciaisNovoUsuarioTemApenasDadosProprios(string invalid)
    {
        await using var api = new ApiPrivadaFactory(invalid, invalid);
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(Comum);
        var me = await client.GetFromJsonAsync<JsonElement>("/auth/me");
        Assert.False(me.GetProperty("podeGerenciarUsuarios").GetBoolean());
        Assert.False(me.GetProperty("podeAcessarLegado").GetBoolean());
        Assert.True(me.GetProperty("podeAcessarFinanceiro").GetBoolean());
        Assert.Equal(Forbidden, (await client.GetAsync(Legado)).StatusCode);
        Assert.Equal(Forbidden, (await client.GetAsync("/usuarios")).StatusCode);
        Assert.Equal(OK, (await client.GetAsync(Resumo)).StatusCode);
    }

    [Fact]
    public async Task CookieNaoSubstituiCsrfERevogacaoInvalidaTodasAsSessoes()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var first = await api.EntrarAsync(Comum);
        using var second = await api.EntrarAsync(Comum);
        first.DefaultRequestHeaders.Remove("X-CSRF-Token");
        first.DefaultRequestHeaders.Add("X-CSRF-Token", second.DefaultRequestHeaders.GetValues("X-CSRF-Token"));
        Assert.Equal(Forbidden, (await first.PostAsync("/auth/logout-all", null)).StatusCode);
        Assert.Equal(OK, (await first.GetAsync("/auth/me")).StatusCode);
        Assert.Equal(NoContent, (await second.PostAsync("/auth/logout-all", null)).StatusCode);
        Assert.Equal(Unauthorized, (await first.GetAsync("/auth/me")).StatusCode);
        Assert.Equal(Unauthorized, (await second.GetAsync("/auth/me")).StatusCode);
    }

    [Fact]
    public async Task ConviteDeUsoUnicoNaoAutorizaEscolherPerfilNemUsuarioId()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var admin = await api.EntrarAsync(Gestor);
        using var anonymous = api.NovoCliente();
        var email = Email(Guid.NewGuid());
        using var result = await admin.PostAsJsonAsync("/usuarios/convites", new { email });
        result.EnsureSuccessStatusCode();
        var codigo = (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codigo").GetString();
        var input = new { email, nome = "Cadastro", password = api.Senha, codigo, id = Gestor, isAdmin = true };
        Assert.Equal(NoContent, (await anonymous.PostAsJsonAsync("/auth/aceitar-convite", input)).StatusCode);
        Assert.Equal(BadRequest, (await anonymous.PostAsJsonAsync("/auth/aceitar-convite", input)).StatusCode);
        using var user = await api.EntrarAsync(email, api.Senha);
        var me = await user.GetFromJsonAsync<JsonElement>("/auth/me");
        var id = me.GetProperty("id").GetGuid();
        Assert.NotEqual(Gestor, id);
        Assert.Equal(Forbidden, (await user.GetAsync("/usuarios")).StatusCode);
        Assert.Equal(Forbidden, (await user.GetAsync(Legado)).StatusCode);
        Assert.Equal(NoContent, (await admin.PutAsJsonAsync($"/usuarios/{id}/acesso", new { ativo = false })).StatusCode);
        Assert.Equal(Unauthorized, (await user.GetAsync(Resumo)).StatusCode);
        Assert.Equal(Unauthorized, (await anonymous.PostAsJsonAsync("/auth/login", new { email, password = api.Senha })).StatusCode);
    }

    [Fact]
    public async Task RecuperacaoExigeCodigoUnicoEInvalidaSessoes()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var user = await api.EntrarAsync(Comum);
        using var anonymous = api.NovoCliente();
        using var result = await user.PostAsJsonAsync("/auth/codigo-recuperacao", new { password = api.Senha });
        result.EnsureSuccessStatusCode();
        var codigo = (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codigo").GetString();
        var input = new { email = Email(Comum), codigo, newPassword = Guid.NewGuid().ToString("N") };
        Assert.Equal(NoContent, (await anonymous.PostAsJsonAsync("/auth/recuperar", input)).StatusCode);
        Assert.Equal(BadRequest, (await anonymous.PostAsJsonAsync("/auth/recuperar", input)).StatusCode);
        Assert.Equal(Unauthorized, (await user.GetAsync("/auth/me")).StatusCode);
        using var restored = await api.EntrarAsync(input.email, input.newPassword);
        Assert.Equal(OK, (await restored.GetAsync("/auth/me")).StatusCode);
    }

    [Theory]
    [InlineData("editor", true)]
    [InlineData("leitor", false)]
    public async Task CompartilhamentoExigeAceiteDoDestinatarioERespeitaRevogacao(string role, bool edit)
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        using var other = await api.EntrarAsync(Gestor);
        using var member = await api.EntrarAsync(Comum);
        member.DefaultRequestHeaders.Add("X-Espaco", Dono.ToString());
        Assert.Equal(Forbidden, (await member.GetAsync(Resumo)).StatusCode);
        using var invitation = await owner.PostAsJsonAsync("/familia", new { email = Email(Comum), role });
        invitation.EnsureSuccessStatusCode();
        var codigo = (await invitation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codigo").GetString();
        Assert.Equal(BadRequest, (await other.PostAsJsonAsync("/familia/aceitar", new { codigo })).StatusCode);
        Assert.Equal(Forbidden, (await member.GetAsync(Resumo)).StatusCode);
        Assert.Equal(NoContent, (await member.PostAsJsonAsync("/familia/aceitar", new { codigo })).StatusCode);
        Assert.Equal(BadRequest, (await member.PostAsJsonAsync("/familia/aceitar", new { codigo })).StatusCode);
        Assert.Equal(OK, (await member.GetAsync(Resumo)).StatusCode);
        Assert.Equal(Forbidden, (await member.GetAsync(Legado)).StatusCode);
        using var change = await member.PostAsJsonAsync("/categorias", new { name = "Compartilhada", color = "#123456" });
        if (edit) change.EnsureSuccessStatusCode();
        else Assert.Equal(Forbidden, change.StatusCode);
        Assert.Empty((await member.GetFromJsonAsync<JsonElement[]>("/familia"))!);
        var membership = Assert.Single((await owner.GetFromJsonAsync<JsonElement[]>("/familia"))!);
        var id = membership.GetProperty("id").GetGuid();
        Assert.Equal(NotFound, (await member.DeleteAsync($"/familia/{id}")).StatusCode);
        Assert.Equal(NoContent, (await owner.DeleteAsync($"/familia/{id}")).StatusCode);
        Assert.Equal(Forbidden, (await member.GetAsync(Resumo)).StatusCode);
    }

    [Fact]
    public async Task AtualizacaoPreservaEsquemaMistoEPermiteArquivarERetomar()
    {
        await using var api = new ApiPrivadaFactory(gestor: Dono.ToString());
        await api.InicializarAsync(legacy: true);
        using var owner = await api.EntrarAsync(Dono);
        var archive = await owner.GetFromJsonAsync<JsonElement>(Legado);
        Assert.Equal(100m, archive.GetProperty("contas")[0].GetProperty("valorParcela").GetDecimal());
        Assert.True(archive.GetProperty("contas")[0].GetProperty("paga").GetBoolean());
        Assert.Equal(246.90m, archive.GetProperty("receitas")[0].GetProperty("valorTotal").GetDecimal());
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var provider = db.Database.IsSqlite() ? "sqlite" : "postgresql";
        await db.Database.ExecuteSqlRawAsync(Schema.Generate(provider, "archive"));
        Assert.Equal(3, await db.Usuarios.CountAsync());
        await db.Database.ExecuteSqlRawAsync(Schema.Generate(provider, "resume"));
        Assert.Equal(archive.GetRawText(), (await owner.GetFromJsonAsync<JsonElement>(Legado)).GetRawText());
        Assert.Equal(OK, (await owner.GetAsync(Resumo)).StatusCode);
    }
}

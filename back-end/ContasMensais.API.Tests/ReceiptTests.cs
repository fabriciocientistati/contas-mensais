using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ContasMensais.API.Finance;
using Xunit;
using static ContasMensais.API.Tests.ApiPrivadaFactory;

namespace ContasMensais.API.Tests;

public sealed class ReceiptTests
{
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7 comprovante");

    private static MultipartFormDataContent Form(byte[] content, string name, Guid? requestId = null)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/html");
        return new MultipartFormDataContent
        {
            { new StringContent((requestId ?? Guid.NewGuid()).ToString()), "requestId" }, { file, "file", name }
        };
    }

    private static async Task<Guid> NewEntry(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/lancamentos", new
        {
            requestId = Guid.NewGuid(), kind = "despesa", description = "Luz", amountCents = 1000, dueDate = "2025-01-10"
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task ComprovanteFicaPrivadoEUsaOTipoRealDoArquivo()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(Dono);
        using var other = await api.EntrarAsync(Comum);
        var route = $"/lancamentos/{await NewEntry(owner)}/comprovantes";

        var request = Guid.NewGuid();
        using var created = await owner.PostAsync(route, Form(Pdf, "..\\pasta/recibo <luz>.html", request));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var replay = await owner.PostAsync(route, Form(Pdf, "..\\pasta/recibo <luz>.html", request));
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        var item = Assert.Single((await owner.GetFromJsonAsync<JsonElement>(route)).EnumerateArray());
        Assert.Equal("recibo luz.pdf", item.GetProperty("fileName").GetString());
        Assert.False(item.TryGetProperty("content", out _));

        var download = $"/comprovantes/{item.GetProperty("id").GetGuid()}";
        using var file = await owner.GetAsync(download);
        Assert.Equal(Pdf, await file.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/pdf", file.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", file.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("sandbox", file.Headers.GetValues("Content-Security-Policy").Single());

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(download)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync(route, Form(Pdf, "a.pdf"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsJsonAsync(download + "/excluir", new { requestId = Guid.NewGuid() })).StatusCode);
        using var guest = api.NovoCliente();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(download)).StatusCode);

        (await owner.PostAsJsonAsync(download + "/excluir", new { requestId = Guid.NewGuid() })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(download)).StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement>(route)).EnumerateArray());
    }

    [Fact]
    public async Task RecusaTiposPerigososTamanhoExcessivoEFaltaDoTokenDaSessao()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(Dono);
        var route = $"/lancamentos/{await NewEntry(client)}/comprovantes";
        foreach (var content in new[] { "<html><script>1</script>", "<svg xmlns='http://www.w3.org/2000/svg'/>", "MZ", "" })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.PostAsync(route, Form(Encoding.ASCII.GetBytes(content), "recibo.pdf"))).StatusCode);
        var large = new byte[FinanceModule.ReceiptBytes + 1];
        Pdf.CopyTo(large, 0);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(route, Form(large, "a.pdf"))).StatusCode);

        for (var i = 0; i < FinanceModule.ReceiptsPerEntry; i++)
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync(route, Form(Pdf, $"{i}.pdf"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(route, Form(Pdf, "mais.pdf"))).StatusCode);

        client.DefaultRequestHeaders.Remove("X-CSRF-Token");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(route, Form(Pdf, "a.pdf"))).StatusCode);
    }

    [Fact]
    public void ReconheceImagensENomesVazios()
    {
        Assert.Equal("image/jpeg", FinanceModule.ReceiptType([0xFF, 0xD8, 0xFF, 0xE0])?.ContentType);
        Assert.Equal("image/png", FinanceModule.ReceiptType([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])?.ContentType);
        Assert.Equal("image/webp", FinanceModule.ReceiptType("RIFF1234WEBPVP8 "u8)?.ContentType);
        Assert.Null(FinanceModule.ReceiptType("RIFF1234WAVEfmt "u8));
        Assert.Equal("comprovante.png", FinanceModule.ReceiptName("..", ".png"));
        Assert.Equal(104, FinanceModule.ReceiptName(new string('a', 300) + ".exe", ".pdf").Length);
    }
}

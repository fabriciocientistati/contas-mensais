using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ContasMensais.API.Planning;
using Xunit;

namespace ContasMensais.API.Tests;

public sealed class PlanningTests
{
    private const string Month = "?ano=2025&mes=1";
    private const string Summary = "/financeiro/resumo" + Month;
    private const string Header = "data;tipo;descricao;valor;categoria;conta;liquidacao\n";
    private static async Task<JsonElement> Post(HttpClient client, string route, object data)
    {
        using var response = await client.PostAsJsonAsync(route, data);
        Assert.True(response.IsSuccessStatusCode, $"{route} retornou {response.StatusCode}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<(Guid Wallet, Guid Category)> Setup(HttpClient client)
    {
        var account = await Post(client, "/carteiras", new
        {
            name = "Principal", kind = "banco", openingCents = 50000, openingDate = "2024-01-01"
        });
        var category = await Post(client, "/categorias", new { name = "Categoria teste", color = "#006644" });
        return (account.GetProperty("id").GetGuid(), category.GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData("2024-02-28", 31, 10, 0, "2024-03-10")]
    [InlineData("2024-02-29", 31, 10, 0, "2024-04-10")]
    [InlineData("2024-01-10", 15, 31, 1, "2024-02-29")]
    [InlineData("2024-01-10", 15, 31, 2, "2024-03-31")]
    [InlineData("2024-12-20", 20, 27, 0, "2025-01-27")]
    public void FechamentoNoProprioDiaJaPertenceAoProximoCiclo(string date, int close, int due, int offset, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), PlanningModule.InvoiceDate(DateOnly.Parse(date), close, due, offset));

    [Fact]
    public async Task ClassificacaoEmLoteValidaVersoesEAtualizaParcelasPagasEFuturas()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        var (walletId, categoryId) = await Setup(client);
        var card = await Post(client, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Lote", limitCents = 50000,
            closingDay = 10, dueDay = 15, walletId
        });
        var cardId = card.GetProperty("id").GetGuid();
        await Post(client, $"/cartoes/{cardId}/compras", new
        {
            requestId = Guid.NewGuid(), description = "Loja de teste", purchaseDate = "2025-01-03",
            amountCents = 1000, count = 2, defaultToOther = true
        });
        await Post(client, $"/cartoes/{cardId}/faturas/2025-01-15/pagar",
            new { requestId = Guid.NewGuid(), date = "2025-01-15", version = 2, walletId });
        var entries = "/lancamentos" + Month;
        var original = Assert.Single((await client.GetFromJsonAsync<JsonElement>(entries)).GetProperty("items").EnumerateArray());
        var id = original.GetProperty("id").GetGuid();
        var version = original.GetProperty("version").GetInt32();
        var route = "/lancamentos/classificar";
        var input = new { requestId = Guid.NewGuid(), categoryId, items = new[] { new { id, version } } };
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(route,
            input with { requestId = Guid.NewGuid(), items = new[] { new { id, version = version - 1 } } })).StatusCode);
        var result = await Post(client, route, input);
        Assert.Equal(2, result.GetProperty("updated").GetInt32());
        Assert.Equal(2, (await Post(client, route, input)).GetProperty("updated").GetInt32());
        foreach (var month in new[] { 1, 2 })
        {
            var rows = await client.GetFromJsonAsync<JsonElement>($"/lancamentos?ano=2025&mes={month}");
            var entry = Assert.Single(rows.GetProperty("items").EnumerateArray());
            Assert.Equal(categoryId, entry.GetProperty("categoryId").GetGuid());
            Assert.Equal(500, entry.GetProperty("amountCents").GetInt32());
            if (month == 1) Assert.Equal("2025-01-15", entry.GetProperty("paidDate").GetString());
        }
    }

    [Fact]
    public async Task VisaoDoCartaoSomaProximoVencimentoEParcelasDosMesesSeguintes()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        var (walletId, categoryId) = await Setup(client);
        var card = await Post(client, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Cartão da visão", limitCents = 50000,
            closingDay = 10, dueDay = 15, walletId
        });
        var path = $"/cartoes/{card.GetProperty("id").GetGuid()}/compras";
        await Post(client, path, new
        {
            requestId = Guid.NewGuid(), description = "Parcelada", categoryId,
            purchaseDate = "2025-01-03", amountCents = 9000, count = 3, invoiceDue = "2025-01-15"
        });
        await Post(client, path, new
        {
            requestId = Guid.NewGuid(), description = "À vista na próxima", categoryId,
            purchaseDate = "2025-01-08", amountCents = 2000, count = 1, invoiceDue = "2025-02-15"
        });
        var data = (await client.GetFromJsonAsync<JsonElement>("/cartoes" + Month + "&visao=true"))[0];
        var outlook = data.GetProperty("outlook");
        Assert.Single(data.GetProperty("items").EnumerateArray());
        Assert.Equal("2025-02-15", outlook.GetProperty("nextDueDate").GetString());
        Assert.Equal(5000, outlook.GetProperty("nextCents").GetInt64());
        Assert.Equal(2, outlook.GetProperty("installmentCount").GetInt32());
        Assert.Equal(6000, outlook.GetProperty("installmentCents").GetInt64());
    }

    [Fact]
    public async Task EditaCartaoSemMoverParcelasEAplicaNovaContaAoPagar()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var other = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (oldWalletId, categoryId) = await Setup(owner);
        var newWalletId = (await Post(owner, "/carteiras", new
        {
            name = "Conta para pagar", kind = "banco", openingCents = 50000, openingDate = "2024-01-01"
        })).GetProperty("id").GetGuid();
        var (foreignWalletId, _) = await Setup(other);
        var created = await Post(owner, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Cartão editável", limitCents = 10000, closingDay = 10,
            dueDay = 15, walletId = oldWalletId
        });
        var path = $"/cartoes/{created.GetProperty("id").GetGuid()}";
        await Post(owner, path + "/compras", new
        {
            requestId = Guid.NewGuid(), description = "Compra antiga", categoryId,
            purchaseDate = "2025-01-05", amountCents = 2000, count = 1
        });
        var edit = new
        {
            requestId = Guid.NewGuid(), version = 2, limitCents = 3000, closingDay = 20, dueDay = 28, walletId = newWalletId
        };
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(path, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync(path, edit with { walletId = foreignWalletId })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(path, edit with { dueDay = 32 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(path, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(path, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(path, edit with { requestId = Guid.NewGuid() })).StatusCode);

        await Post(owner, path + "/compras", new
        {
            requestId = Guid.NewGuid(), description = "Compra nova", categoryId,
            purchaseDate = "2025-01-12", amountCents = 1000, count = 1
        });
        var card = (await owner.GetFromJsonAsync<JsonElement>("/cartoes" + Month))[0];
        Assert.Equal(3000, card.GetProperty("limitCents").GetInt64());
        Assert.Equal(20, card.GetProperty("closingDay").GetInt32());
        Assert.Equal(28, card.GetProperty("dueDay").GetInt32());
        Assert.Equal(newWalletId, card.GetProperty("walletId").GetGuid());
        Assert.Equal(new[] { "2025-01-15", "2025-01-28" },
            card.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("dueDate").GetString()));

        var paid = await Post(owner, path + "/faturas/2025-01-15/pagar", new
        {
            requestId = Guid.NewGuid(), date = "2025-01-15", version = card.GetProperty("version").GetInt32()
        });
        Assert.Equal(2000, paid.GetProperty("paidCents").GetInt64());
        var rows = (await owner.GetFromJsonAsync<JsonElement>("/lancamentos" + Month)).GetProperty("items");
        Assert.Equal(oldWalletId, rows[0].GetProperty("walletId").GetGuid());
        Assert.Equal(newWalletId, rows[0].GetProperty("paidWalletId").GetGuid());
        Assert.Equal(newWalletId, rows[1].GetProperty("walletId").GetGuid());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("paidDate").ValueKind);
    }

    [Fact]
    public async Task EdicaoRevisaParcelasPreservaPagamentoEAceitaReativarParcela()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var other = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (walletId, categoryId) = await Setup(owner);
        var card = await Post(owner, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Cartão de revisão", limitCents = 50000,
            closingDay = 10, dueDay = 15, walletId
        });
        var cardPath = $"/cartoes/{card.GetProperty("id").GetGuid()}";
        var imported = new
        {
            requestId = Guid.NewGuid(), description = "Descrição do banco", categoryId,
            purchaseDate = "2025-01-03", amountCents = 9000, count = 3, invoiceDue = "2025-01-15",
            firstInstallment = 1
        };
        var purchase = await Post(owner, cardPath + "/compras", imported);
        var path = $"{cardPath}/compras/{purchase.GetProperty("id").GetGuid()}";
        var paid = await Post(owner, cardPath + "/faturas/2025-01-15/pagar", new
        {
            requestId = Guid.NewGuid(), date = "2025-01-15", version = purchase.GetProperty("version").GetInt32()
        });
        var edit = new
        {
            requestId = Guid.NewGuid(), version = paid.GetProperty("version").GetInt32(),
            description = "Descrição corrigida", amountCents = 6001, count = 2
        };
        async Task<JsonElement> Item(int month) =>
            Assert.Single((await owner.GetFromJsonAsync<JsonElement>($"/cartoes?ano=2025&mes={month}"))[0]
                .GetProperty("items").EnumerateArray());

        var before = await Item(1);
        var march = await Item(3);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(path, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(path + "/previa",
            edit with { amountCents = 3000 })).StatusCode);
        var preview = await Post(owner, path + "/previa", edit);
        var changes = preview.GetProperty("installments");
        Assert.Equal(3000, changes[0].GetProperty("amountCents").GetInt64());
        Assert.Equal(3001, changes[1].GetProperty("amountCents").GetInt64());
        Assert.Equal(JsonValueKind.Null, changes[2].GetProperty("amountCents").ValueKind);
        Assert.Equal("Descrição do banco", (await Item(1)).GetProperty("description").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(path, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(path, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(path, edit with { requestId = Guid.NewGuid() })).StatusCode);
        var january = await Item(1);
        foreach (var key in new[] { "id", "paidDate", "amountCents", "dueDate" })
            Assert.Equal(before.GetProperty(key).ToString(), january.GetProperty(key).ToString());
        Assert.Equal("Descrição corrigida", january.GetProperty("description").GetString());
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement>("/cartoes?ano=2025&mes=3"))[0]
            .GetProperty("items").EnumerateArray());

        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(cardPath + "/compras", imported with
        {
            requestId = Guid.NewGuid(), invoiceDue = "2025-02-15", firstInstallment = 2
        })).StatusCode);
        var extend = edit with
        {
            requestId = Guid.NewGuid(), version = edit.version + 1, amountCents = 12001, count = 4
        };
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(path, extend)).StatusCode);
        Assert.Equal(march.GetProperty("id").GetGuid(), (await Item(3)).GetProperty("id").GetGuid());
        Assert.Equal(3000, (await Item(4)).GetProperty("amountCents").GetInt64());
        var refund = await Post(owner, path + "/estornar", new
        {
            requestId = Guid.NewGuid(), version = extend.version + 1, date = "2025-01-16"
        });
        Assert.Equal(extend.version + 2, refund.GetProperty("version").GetInt32());
        Assert.Equal("2025-01-16", (await Item(1)).GetProperty("reversedDate").GetString());
    }

    [Fact]
    public async Task EdicaoPreservaValorENumeracaoDasParcelasAnterioresAImportacao()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        var (walletId, categoryId) = await Setup(owner);
        var card = await Post(owner, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Cartão importado", limitCents = 50000,
            closingDay = 10, dueDay = 28, walletId
        });
        var cardPath = $"/cartoes/{card.GetProperty("id").GetGuid()}";
        var purchase = await Post(owner, cardPath + "/compras", new
        {
            requestId = Guid.NewGuid(), description = "Importada a partir de 3/4", categoryId,
            purchaseDate = "2024-11-03", amountCents = 8000, count = 4, invoiceDue = "2025-01-31",
            firstInstallment = 3
        });
        var path = $"{cardPath}/compras/{purchase.GetProperty("id").GetGuid()}";
        var edit = new
        {
            requestId = Guid.NewGuid(), version = purchase.GetProperty("version").GetInt32(),
            description = "Compra importada corrigida", amountCents = 10001, count = 5
        };
        var preview = await Post(owner, path + "/previa", edit);
        var rows = preview.GetProperty("installments").EnumerateArray().ToArray();
        Assert.Equal(new[] { 3, 4, 5 }, rows.Select(row => row.GetProperty("number").GetInt32()));
        Assert.Equal(new[] { "2025-01-31", "2025-02-28", "2025-03-28" },
            rows.Select(row => row.GetProperty("dueDate").GetString()));
        Assert.Equal(new long[] { 2001, 2000, 2000 }, rows.Select(row => row.GetProperty("amountCents").GetInt64()));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(path, edit)).StatusCode);
        var edited = await owner.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(4000, edited.GetProperty("priorCents").GetInt64());
        Assert.Equal(3, edited.GetProperty("firstInstallment").GetInt32());
    }

    [Fact]
    public async Task CorrecaoClassificaCompraInteiraELembraCategoriaApenasNoEspaco()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var other = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (walletId, originalCategory) = await Setup(owner);
        var correctedCategory = (await Post(owner, "/categorias", new { name = "Categoria corrigida", color = "#008855" }))
            .GetProperty("id").GetGuid();
        var cardId = (await Post(owner, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Cartão de ensaio", limitCents = 50000,
            closingDay = 10, dueDay = 15, walletId
        })).GetProperty("id").GetGuid();
        var buy = $"/cartoes/{cardId}/compras";
        var purchase = (await Post(owner, buy, new
        {
            requestId = Guid.NewGuid(), description = "MP * CAFÉ DO BAIRRO", categoryId = originalCategory,
            purchaseDate = "2025-01-03", amountCents = 9000, count = 3
        })).GetProperty("id").GetGuid();
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement>("/categorias/regras")).EnumerateArray());
        var items = (await owner.GetFromJsonAsync<JsonElement>("/lancamentos" + Month)).GetProperty("items");
        var first = Assert.Single(items.EnumerateArray());
        var edit = new
        {
            requestId = Guid.NewGuid(), entryId = first.GetProperty("id").GetGuid(),
            version = first.GetProperty("version").GetInt32(), categoryId = correctedCategory
        };
        var editPath = $"{buy}/{purchase}/categoria";
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(editPath, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(editPath, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(editPath, edit)).StatusCode);
        var next = (await owner.GetFromJsonAsync<JsonElement>("/lancamentos?ano=2025&mes=2")).GetProperty("items");
        var nextItem = Assert.Single(next.EnumerateArray());
        Assert.Equal(correctedCategory, nextItem.GetProperty("categoryId").GetGuid());
        Assert.Equal(3000, nextItem.GetProperty("amountCents").GetInt64());
        var remembered = Assert.Single((await owner.GetFromJsonAsync<JsonElement>("/categorias/regras")).EnumerateArray());
        Assert.Equal(correctedCategory, remembered.GetProperty("categoryId").GetGuid());
        Assert.Empty((await other.GetFromJsonAsync<JsonElement>("/categorias/regras")).EnumerateArray());
        await Post(owner, buy, new
        {
            requestId = Guid.NewGuid(), description = "Cafe do Bairro", categoryId = originalCategory,
            purchaseDate = "2025-01-08", amountCents = 1200, count = 1, rememberCategory = true
        });
        var updated = Assert.Single((await owner.GetFromJsonAsync<JsonElement>("/categorias/regras")).EnumerateArray());
        Assert.Equal(originalCategory, updated.GetProperty("categoryId").GetGuid());
    }

    [Fact]
    public async Task FiltraFormaDeCompraECartaoNaListaENaExportacao()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        var (walletId, categoryId) = await Setup(client);
        var cardId = (await Post(client, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Cartão de ensaio", limitCents = 50000,
            closingDay = 10, dueDay = 15, walletId
        })).GetProperty("id").GetGuid();
        var path = $"/cartoes/{cardId}/compras";
        await Post(client, path, new { requestId = Guid.NewGuid(), description = "Compra à vista", categoryId,
            purchaseDate = "2025-01-03", amountCents = 1000, count = 1 });
        await Post(client, path, new { requestId = Guid.NewGuid(), description = "Cartão parcelado", categoryId,
            purchaseDate = "2025-01-03", amountCents = 2000, count = 2 });
        await Post(client, "/lancamentos", new { requestId = Guid.NewGuid(), description = "Boleto parcelado",
            kind = "despesa", dueDate = "2025-01-20", amountCents = 3000, seriesKind = "parcelada", count = 2 });
        await Post(client, "/lancamentos", new { requestId = Guid.NewGuid(), description = "Boleto simples",
            kind = "despesa", dueDate = "2025-01-21", amountCents = 1000 });
        await Post(client, "/lancamentos", new { requestId = Guid.NewGuid(), description = "Receita de ensaio",
            kind = "receita", dueDate = "2025-01-21", amountCents = 1000 });
        var otherCardId = (await Post(client, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Outro cartão", limitCents = 50000,
            closingDay = 10, dueDay = 15, walletId
        })).GetProperty("id").GetGuid();

        var cash = await client.GetFromJsonAsync<JsonElement>("/lancamentos" + Month + "&paymentMode=credito-avista");
        Assert.Equal(1, cash.GetProperty("total").GetInt32());
        Assert.Equal("Compra à vista", cash.GetProperty("items")[0].GetProperty("description").GetString());
        var split = await client.GetFromJsonAsync<JsonElement>("/lancamentos" + Month + "&paymentMode=parcelada");
        Assert.Equal(2, split.GetProperty("total").GetInt32());
        Assert.Equal(2500, split.GetProperty("expenseCents").GetInt64());

        var csv = await client.GetStringAsync("/lancamentos/exportar/csv" + Month + "&paymentMode=credito-avista");
        Assert.Contains("Compra à vista", csv);
        Assert.DoesNotContain("Boleto", csv);
        Assert.DoesNotContain("Cartão parcelado", csv);

        await Post(client, $"/cartoes/{otherCardId}/compras", new
        {
            requestId = Guid.NewGuid(), description = "Compra do segundo cartão", categoryId,
            purchaseDate = "2025-01-03", amountCents = 1000, count = 1
        });
        var options = await client.GetFromJsonAsync<JsonElement>("/cartoes/opcoes");
        Assert.Equal(2, options.GetArrayLength());
        var standalone = await client.GetFromJsonAsync<JsonElement>("/lancamentos" + Month + "&paymentMode=sem-cartao");
        Assert.Equal(2, standalone.GetProperty("total").GetInt32());
        Assert.All(standalone.GetProperty("items").EnumerateArray(),
            item => Assert.StartsWith("Boleto", item.GetProperty("description").GetString()));
        var singleCard = await client.GetFromJsonAsync<JsonElement>("/lancamentos" + Month + $"&cardId={cardId}");
        Assert.Equal(2, singleCard.GetProperty("total").GetInt32());
        Assert.All(singleCard.GetProperty("items").EnumerateArray(),
            item => Assert.Equal(cardId, item.GetProperty("cardId").GetGuid()));
        var cardCsv = await client.GetStringAsync("/lancamentos/exportar/csv" + Month + $"&cardId={cardId}&paymentMode=parcelada");
        Assert.Contains("Cartão parcelado", cardCsv);
        Assert.DoesNotContain("Compra", cardCsv);
        Assert.DoesNotContain("Boleto", cardCsv);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/lancamentos" + Month + "&paymentMode=errado")).StatusCode);
    }

    [Fact]
    public async Task ImportarFaturaGeraSomenteParcelasApartirDaExibidaEReconheceReenvios()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        var (walletId, categoryId) = await Setup(client);
        var cardId = (await Post(client, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Cartão de ensaio", limitCents = 15000,
            closingDay = 10, dueDay = 31, walletId
        })).GetProperty("id").GetGuid();
        var route = $"/cartoes/{cardId}/compras";
        var import = new
        {
            requestId = Guid.NewGuid(), description = "Mesa", categoryId, purchaseDate = "2024-11-02",
            amountCents = 20000, count = 4, invoiceDue = "2025-01-31", firstInstallment = 3
        };
        var result = await Post(client, route, import);
        Assert.Equal(result.GetProperty("id").GetGuid(), (await Post(client, route, import)).GetProperty("id").GetGuid());
        var january = (await client.GetFromJsonAsync<JsonElement>("/cartoes" + Month))[0];
        var januaryItem = Assert.Single(january.GetProperty("items").EnumerateArray());
        Assert.Equal(3, januaryItem.GetProperty("installment").GetInt32());
        Assert.Equal(10000, january.GetProperty("openCents").GetInt64());
        var february = (await client.GetFromJsonAsync<JsonElement>("/cartoes?ano=2025&mes=2"))[0];
        var februaryItem = Assert.Single(february.GetProperty("items").EnumerateArray());
        Assert.Equal(4, februaryItem.GetProperty("installment").GetInt32());
        Assert.Equal("2025-02-28", februaryItem.GetProperty("dueDate").GetString());
        var duplicate = import with { requestId = Guid.NewGuid(), invoiceDue = "2025-02-28", firstInstallment = 4 };
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(route, duplicate)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/cartoes?ano=2024&mes=12"))[0].GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task CompraFaturaEEstornoPreservamCentavosCaixaELimite()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var a = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var b = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (walletId, categoryId) = await Setup(a);
        object Card() => new { requestId = Guid.NewGuid(), name = "Uso diário", limitCents = 15000, closingDay = 10, dueDay = 15, walletId };
        var cardId = (await Post(a, "/cartoes", Card())).GetProperty("id").GetGuid();
        var purchasePath = $"/cartoes/{cardId}/compras";
        object Purchase() => new
        {
            requestId = Guid.NewGuid(), description = "Notebook", categoryId, purchaseDate = "2025-01-05", amountCents = 10000, count = 3
        };
        var purchase = Purchase();
        var bought = await Post(a, purchasePath, purchase);
        var purchaseId = bought.GetProperty("id").GetGuid();
        Assert.Equal(purchaseId, (await Post(a, purchasePath, purchase)).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync(purchasePath, Purchase())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync("/cartoes", Card())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync(purchasePath, Purchase())).StatusCode);
        Assert.Empty((await b.GetFromJsonAsync<JsonElement>("/cartoes" + Month)).EnumerateArray());

        var january = (await a.GetFromJsonAsync<JsonElement>("/cartoes" + Month))[0];
        Assert.Equal(10000, january.GetProperty("openCents").GetInt64());
        Assert.Equal(3334, january.GetProperty("items")[0].GetProperty("amountCents").GetInt64());
        Assert.Equal(50000, (await a.GetFromJsonAsync<JsonElement>(Summary)).GetProperty("balanceCents").GetInt64());
        var payPath = $"/cartoes/{cardId}/faturas/2025-01-15/pagar";
        var pay = new { requestId = Guid.NewGuid(), date = "2025-01-15", version = 2, walletId };
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync(payPath, pay)).StatusCode);
        await Post(a, payPath, pay);
        await Post(a, payPath, pay);
        var paid = await a.GetFromJsonAsync<JsonElement>(Summary);
        Assert.Equal(46666, paid.GetProperty("balanceCents").GetInt64());
        Assert.Equal(3334, paid.GetProperty("paidCents").GetInt64());
        Assert.Equal(3334, paid.GetProperty("byCategory")[0].GetProperty("amountCents").GetInt64());
        Assert.Equal(6666, (await a.GetFromJsonAsync<JsonElement>("/cartoes" + Month))[0].GetProperty("openCents").GetInt64());

        var refundPath = $"{purchasePath}/{purchaseId}/estornar";
        var refund = new { requestId = Guid.NewGuid(), date = "2025-01-16", version = 3 };
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync(refundPath, refund)).StatusCode);
        await Post(a, refundPath, refund);
        await Post(a, refundPath, refund);
        var restored = await a.GetFromJsonAsync<JsonElement>(Summary);
        Assert.Equal(50000, restored.GetProperty("balanceCents").GetInt64());
        Assert.Equal(0, restored.GetProperty("receivedCents").GetInt64());
        Assert.Equal(0, restored.GetProperty("paidCents").GetInt64());
        Assert.Equal(0, (await a.GetFromJsonAsync<JsonElement>("/cartoes" + Month))[0].GetProperty("openCents").GetInt64());
    }

    [Fact]
    public async Task PlanejamentoNaoAlteraPatrimonioERespeitaVersaoEUsuario()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var a = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var b = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (walletId, categoryId) = await Setup(a);
        object Limit() => new { requestId = Guid.NewGuid(), year = 2025, month = 1, categoryId, limitCents = 10000, version = 0 };
        Assert.Equal(HttpStatusCode.NotFound, (await b.PutAsJsonAsync("/orcamentos", Limit())).StatusCode);
        (await a.PutAsJsonAsync("/orcamentos", Limit())).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await a.PutAsJsonAsync("/orcamentos", Limit())).StatusCode);
        await Post(a, "/lancamentos", new
        {
            requestId = Guid.NewGuid(), description = "Mensalidade", categoryId, walletId,
            dueDate = "2025-01-15", amountCents = 8000, kind = "despesa"
        });
        var budget = (await a.GetFromJsonAsync<JsonElement>("/orcamentos" + Month))[0];
        Assert.Equal(8000, budget.GetProperty("spentCents").GetInt64());
        Assert.Empty((await b.GetFromJsonAsync<JsonElement>("/orcamentos" + Month)).EnumerateArray());
        var goal = await Post(a, "/metas", new
        {
            requestId = Guid.NewGuid(), name = "Reserva", kind = "reserva", currentCents = 5000, targetCents = 20000
        });
        Assert.Equal(HttpStatusCode.NotFound, (await b.PutAsJsonAsync("/metas/" + goal.GetProperty("id").GetGuid(),
            new { requestId = Guid.NewGuid(), name = "Teste", kind = "reserva", currentCents = 0, targetCents = 1, version = 1 })).StatusCode);
        Assert.Empty((await b.GetFromJsonAsync<JsonElement>("/metas")).EnumerateArray());
        Assert.Equal(50000, (await a.GetFromJsonAsync<JsonElement>(Summary)).GetProperty("balanceCents").GetInt64());
        (await a.PutAsJsonAsync("/lembretes", new { requestId = Guid.NewGuid(), enabled = true, daysBefore = 3, version = 0 })).EnsureSuccessStatusCode();
        Assert.Single((await a.GetFromJsonAsync<JsonElement>("/lembretes")).GetProperty("items").EnumerateArray());
        Assert.Empty((await b.GetFromJsonAsync<JsonElement>("/lembretes")).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task CopiaDeLimitesPreservaOsJaDefinidosEFicaNoProprioEspaco()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var a = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var b = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (_, first) = await Setup(a);
        async Task<Guid> Category(string name) =>
            (await Post(a, "/categorias", new { name, color = "#006644" })).GetProperty("id").GetGuid();
        var second = await Category("Segunda");
        var third = await Category("Terceira");
        async Task Limit(int year, int month, Guid categoryId, long limitCents) =>
            (await a.PutAsJsonAsync("/orcamentos", new
            {
                requestId = Guid.NewGuid(), year, month, categoryId, limitCents, version = 0
            })).EnsureSuccessStatusCode();
        await Limit(2024, 11, third, 999);
        await Limit(2024, 12, first, 10000);
        await Limit(2024, 12, second, 20000);
        await Limit(2024, 12, third, 30000);
        await Limit(2025, 1, second, 25000);

        const string route = "/orcamentos/copiar";
        var input = new { requestId = Guid.NewGuid(), year = 2025, month = 1, categoryIds = new[] { first, second } };
        Assert.Equal(1, (await Post(a, route, input)).GetProperty("copied").GetInt32());
        // Repetir o mesmo pedido devolve a resposta original, sem copiar de novo.
        Assert.Equal(1, (await Post(a, route, input)).GetProperty("copied").GetInt32());
        var january = (await a.GetFromJsonAsync<JsonElement>("/orcamentos" + Month)).EnumerateArray()
            .ToDictionary(x => x.GetProperty("categoryId").GetGuid(), x => x.GetProperty("limitCents").GetInt64());
        Assert.Equal(new Dictionary<Guid, long> { [first] = 10000, [second] = 25000 }, january);

        Assert.Equal(HttpStatusCode.Conflict,
            (await a.PostAsJsonAsync(route, input with { requestId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await b.PostAsJsonAsync(route,
            input with { requestId = Guid.NewGuid(), categoryIds = new[] { third } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync(route,
            input with { requestId = Guid.NewGuid(), categoryIds = Array.Empty<Guid>() })).StatusCode);
        Assert.Empty((await b.GetFromJsonAsync<JsonElement>("/orcamentos" + Month)).EnumerateArray());

        const string removal = "/orcamentos/excluir";
        var remove = new { requestId = Guid.NewGuid(), year = 2025, month = 1, categoryId = first, version = 1 };
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync(removal, remove)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await a.PostAsJsonAsync(removal, remove with { requestId = Guid.NewGuid(), version = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await a.PostAsJsonAsync(removal, remove)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await a.PostAsJsonAsync(removal, remove)).StatusCode);
        // Sai somente o limite daquele mês e daquela categoria.
        Assert.Equal(second, Assert.Single((await a.GetFromJsonAsync<JsonElement>("/orcamentos" + Month)).EnumerateArray())
            .GetProperty("categoryId").GetGuid());
        Assert.Equal(3, (await a.GetFromJsonAsync<JsonElement>("/orcamentos?ano=2024&mes=12")).GetArrayLength());
    }

    [Fact]
    public async Task BuscaAceitaNomeExibidoEOriginalEAgrupaPendenciasPorFatura()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var client = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        var (walletId, categoryId) = await Setup(client);
        var card = await Post(client, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Cartão teste", limitCents = 50000,
            closingDay = 10, dueDay = 15, walletId
        });
        var cardId = card.GetProperty("id").GetGuid();
        const string original = "KelluSComercioE .VARZEA GRA BRA";
        foreach (var description in new[] { original, "Outra loja" })
            await Post(client, $"/cartoes/{cardId}/compras", new
            {
                requestId = Guid.NewGuid(), description, purchaseDate = "2025-01-03", amountCents = 589,
                count = 1, categoryId
            });

        foreach (var term in new[] { "Comércio", "KelluS Comércio", "KelluSComercioE" })
        {
            var query = Month + "&q=" + Uri.EscapeDataString(term);
            var data = await client.GetFromJsonAsync<JsonElement>("/lancamentos" + query);
            var match = Assert.Single(data.GetProperty("items").EnumerateArray());
            Assert.Equal(original, match.GetProperty("description").GetString());
            var grouped = await client.GetFromJsonAsync<JsonElement>("/lancamentos" + query + "&grouped=true");
            var header = Assert.Single(grouped.GetProperty("rows").EnumerateArray());
            Assert.Equal(589, header.GetProperty("amountCents").GetInt64());
        }
        var csv = await client.GetStringAsync("/lancamentos/exportar/csv" + Month + "&q=" + Uri.EscapeDataString("Comércio"));
        Assert.Contains(original, csv);
        Assert.DoesNotContain("Outra loja", csv);

        using var save = await client.PutAsJsonAsync("/lembretes", new
        {
            requestId = Guid.NewGuid(), enabled = true, daysBefore = 3, version = 0
        });
        save.EnsureSuccessStatusCode();
        var pending = await client.GetFromJsonAsync<JsonElement>("/lembretes");
        var invoice = Assert.Single(pending.GetProperty("items").EnumerateArray());
        Assert.True(invoice.GetProperty("invoice").GetBoolean());
        Assert.Equal("Cartão teste", invoice.GetProperty("description").GetString());
        Assert.Equal(1178, invoice.GetProperty("amountCents").GetInt64());
    }

    [Fact]
    public async Task ExcluiCadastrosSemUsoEPreservaVinculosNoEspaco()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var other = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (walletId, categoryId) = await Setup(owner);
        async Task<Guid> MakeCard(string name) => (await Post(owner, "/cartoes",
            new { requestId = Guid.NewGuid(), walletId, name, limitCents = 50000, closingDay = 5, dueDay = 12 }))
            .GetProperty("id").GetGuid();
        var unusedCard = await MakeCard("Cartão sem compras");
        var cardDelete = $"/cartoes/{unusedCard}/excluir";
        var walletDelete = $"/carteiras/{walletId}/excluir";
        var command = new { requestId = Guid.NewGuid(), version = 1 };
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(cardDelete, command)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(walletDelete, command)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(cardDelete, command with { version = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(walletDelete, command)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(cardDelete, command)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(cardDelete, command)).StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement>("/cartoes/opcoes")).EnumerateArray());

        var unusedWallet = (await Post(owner, "/carteiras", new
        {
            name = "Conta sem uso", kind = "banco", openingCents = 0, openingDate = "2025-01-01"
        })).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"/carteiras/{unusedWallet}/excluir",
            new { requestId = Guid.NewGuid(), version = 1 })).StatusCode);

        var usedCard = await MakeCard("Cartão com compras");
        await Post(owner, $"/cartoes/{usedCard}/compras", new
        {
            requestId = Guid.NewGuid(), description = "Compra preservada", categoryId,
            purchaseDate = "2025-01-03", amountCents = 1000, count = 1
        });
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/cartoes/{usedCard}/excluir",
            new { requestId = Guid.NewGuid(), version = 2 })).StatusCode);
        Assert.Single((await owner.GetFromJsonAsync<JsonElement>("/cartoes/opcoes")).EnumerateArray());
        var summary = await owner.GetFromJsonAsync<JsonElement>(Summary);
        Assert.DoesNotContain(summary.GetProperty("wallets").EnumerateArray(), x => x.GetProperty("id").GetGuid() == unusedWallet);
        Assert.Contains(summary.GetProperty("wallets").EnumerateArray(), x => x.GetProperty("id").GetGuid() == walletId);
    }

    [Fact]
    public async Task ImportacaoUsaOutrosQuandoNaoHaCategoriaERecriaSomenteAoConfirmar()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var owner = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        var (walletId, _) = await Setup(owner);
        async Task<JsonElement> Categories() => (await owner.GetFromJsonAsync<JsonElement>(Summary)).GetProperty("categories");
        var original = Assert.Single((await Categories()).EnumerateArray(), c => c.GetProperty("name").GetString() == "Outros");
        using var rename = await owner.PutAsJsonAsync($"/categorias/{original.GetProperty("id").GetGuid()}",
            new { requestId = Guid.NewGuid(), name = "Diversos", color = "#667085", version = 1 });
        rename.EnsureSuccessStatusCode();

        var content = Header + "05/01/2025;despesa;Descrição desconhecida;10,51;Categoria externa;;\n";
        var preview = await Post(owner, "/importacao/previa", new { content });
        Assert.Equal("Outros", preview.GetProperty("rows")[0].GetProperty("category").GetString());
        Assert.DoesNotContain((await Categories()).EnumerateArray(), c => c.GetProperty("name").GetString() == "Outros");
        await Post(owner, "/importacao/confirmar", new
        {
            content, previewId = preview.GetProperty("previewId").GetString(), requestId = Guid.NewGuid()
        });
        var other = Assert.Single((await Categories()).EnumerateArray(), c => c.GetProperty("name").GetString() == "Outros");
        var otherId = other.GetProperty("id").GetGuid();
        var imported = await Post(owner, "/lancamentos", new
        {
            requestId = Guid.NewGuid(), description = "Documento sem categoria", kind = "despesa",
            dueDate = "2025-01-06", amountCents = 100, fromDocument = true, defaultToOther = true
        });
        Assert.Equal(otherId, imported.GetProperty("categoryId").GetGuid());
        var card = await Post(owner, "/cartoes", new
        {
            requestId = Guid.NewGuid(), name = "Cartão ensaio", closingDay = 6, dueDay = 12, walletId, limitCents = 10000
        });
        await Post(owner, $"/cartoes/{card.GetProperty("id").GetGuid()}/compras", new
        {
            requestId = Guid.NewGuid(), description = "Compra sem categoria", purchaseDate = "2025-01-03",
            invoiceDue = "2025-01-12", amountCents = 100, count = 1, defaultToOther = true
        });
        var january = await owner.GetFromJsonAsync<JsonElement>("/lancamentos" + Month);
        Assert.Equal(3, january.GetProperty("total").GetInt32());
        Assert.All(january.GetProperty("items").EnumerateArray(), item => Assert.Equal(otherId, item.GetProperty("categoryId").GetGuid()));
    }

    [Fact]
    public async Task CsvSomenteGravaAposPreviaConfereDuplicatasEIsolaRelatorios()
    {
        await using var api = new ApiPrivadaFactory();
        await api.InicializarAsync();
        using var a = await api.EntrarAsync(ApiPrivadaFactory.Dono);
        using var b = await api.EntrarAsync(ApiPrivadaFactory.Comum);
        var (walletId, categoryId) = await Setup(a);
        var row = "02/01/2025;receita;\"Trabalho; extra\";1.000,50;;;02/01/2025\n";
        var content = Header + row + row + "05/01/2025;despesa;=SOMA(1);10,51;;;\n";
        var request = new { content, walletId, categoryId };
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync("/importacao/previa", request)).StatusCode);
        var preview = await Post(a, "/importacao/previa", request);
        Assert.Equal("duplicado", preview.GetProperty("rows")[1].GetProperty("status").GetString());
        Assert.Equal(50000, (await a.GetFromJsonAsync<JsonElement>(Summary)).GetProperty("balanceCents").GetInt64());
        var previewId = preview.GetProperty("previewId").GetString();
        var confirm = new { content, walletId, categoryId, previewId, requestId = Guid.NewGuid() };
        var changed = new { content = Header + row, walletId, categoryId, previewId, requestId = Guid.NewGuid() };
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync("/importacao/confirmar", changed)).StatusCode);
        Assert.Equal(2, (await Post(a, "/importacao/confirmar", confirm)).GetProperty("imported").GetInt32());
        await Post(a, "/importacao/confirmar", confirm);
        Assert.Equal(150050, (await a.GetFromJsonAsync<JsonElement>(Summary)).GetProperty("balanceCents").GetInt64());
        var again = await Post(a, "/importacao/previa", request);
        Assert.All(again.GetProperty("rows").EnumerateArray(), x => Assert.Equal("duplicado", x.GetProperty("status").GetString()));
        var bad = await Post(a, "/importacao/previa", new { content = Header + "31/02/2025;despesa;Teste;1,234;;;" });
        Assert.Equal("erro", bad.GetProperty("rows")[0].GetProperty("status").GetString());

        const string csv = "/lancamentos/exportar/csv" + Month;
        var exported = await a.GetStringAsync(csv);
        Assert.Contains("\"Trabalho; extra\"", exported);
        Assert.Contains("\"'=SOMA(1)\"", exported);
        Assert.DoesNotContain("Trabalho", await a.GetStringAsync(csv + "&kind=despesa"));
        Assert.DoesNotContain("Trabalho", await b.GetStringAsync(csv));
        var pdf = await a.GetByteArrayAsync("/lancamentos/exportar/pdf" + Month);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
    }
}

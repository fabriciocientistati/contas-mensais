# Contas Mensais

Aplicativo de finanças pessoais em português do Brasil. A visão geral separa o dinheiro disponível hoje dos compromissos previstos. Cada pessoa começa em um espaço próprio, com categorias editáveis e sem movimentações de terceiros.

O acesso é por convite. A abertura de um piloto no Railway depende da validação da base real em cópia, do ambiente HTTPS e dos procedimentos de privacidade e recuperação. O projeto não publica a aplicação nem configura backups na nuvem automaticamente.

## O que está disponível

| Etapa | Funcionalidade | Limite atual |
| --- | --- | --- |
| 1 · Acesso privado | Sessões revogáveis, recuperação por código, convites, bloqueio e consulta restrita ao arquivo antigo | O titular precisa guardar o código de recuperação. A exclusão definitiva requer tratamento pelo responsável. |
| 2 · Movimentações | Receitas e despesas individuais, contas financeiras, transferências, liquidação, estorno, histórico e painel | Pagamentos e recebimentos integrais. |
| 3 · Planejamento | Parcelas, recorrências mensais, orçamento por categoria, projeções, avisos no aplicativo, resumo diário por e-mail, PDF e CSV | Recorrências sem término têm horizonte de geração limitado. O e-mail é opcional e exige confirmação do endereço. |
| 4 · Organização e família | Cartões, compras e faturas, metas, importação CSV com prévia e compartilhamento opcional | Sem crédito rotativo, juros automáticos ou integração bancária direta. O extrato OFX é importado por arquivo. |

Um convite de **cadastro** cria acesso ao aplicativo. Para ver o dinheiro de outra pessoa, é preciso aceitar um segundo convite, de **compartilhamento**. O titular pode revogar a associação. O leitor pode consultar e exportar. O editor também pode alterar movimentações. Administrar cadastros não dá acesso ao extrato de outras pessoas. Veja a [matriz completa de acesso](ACESSO-PRIVADO.md#modelo-de-acesso).

## Contas em casal

Em **Configurações → Compartilhamento**, crie **Nossa casa** e convide a outra pessoa como **Editor** para que ela também possa registrar pagamentos. Cada pessoa usa o próprio login. Escolha o espaço pelo nome abaixo do título da página. Os lançamentos pessoais continuam onde estavam. Cadastre a carteira e as despesas da casa uma única vez no espaço compartilhado.

O sino e **Ver agenda** abrem a mesma central. **Vencimentos** reúne despesas em aberto de todos os meses, com filtros por prazo e acesso ao pagamento ou à fatura. **Atividades** identifica quem fez cada mudança. A leitura é individual. Abra **Meus avisos** no ícone de ajustes da central para configurar a antecedência e quais atividades entram no contador.

Consulte [convites, funcionamento e migração da casa](CASA-MIGRACAO.md) antes de atualizar uma instalação existente. O servidor precisa das novas tabelas mesmo para usuários sem casa compartilhada.

## Vencimentos por e-mail

Veja [ativação no Railway, migração, diagnóstico do Gmail e pausa dos avisos](AVISOS-EMAIL.md). A prévia em **Planejamento → Vencimentos por e-mail** funciona sem credenciais de envio. O antigo agendamento com destinatários globais foi substituído por um resumo pessoal no horário escolhido. A estrutura da API exige as tabelas de e-mail mesmo quando o disparo está desligado.

## Como iniciar em desenvolvimento

Use o SDK .NET 10, Node.js 24 com npm e PowerShell 7. Execute os comandos a partir da pasta que contém este arquivo e `docker-compose.yaml`. O exemplo cria um SQLite local exclusivo para testes com dados fictícios. Para atualizar uma instalação existente, siga o [guia de operação](ACESSO-PRIVADO.md#postgresql-migração-e-retorno).

### 1. Compilar a API e executar os testes locais

```powershell
$tests = '.\back-end\ContasMensais.API.Tests\ContasMensais.API.Tests.csproj'
dotnet restore $tests --locked-mode
dotnet build $tests --no-restore -c Release
dotnet test $tests --no-build -c Release
```

A suíte usa SQLite em memória por padrão. Para testar PostgreSQL, há um [ensaio local em bancos descartáveis com backup e restauração](ACESSO-PRIVADO.md#backup-e-ensaio).

### 2. Criar uma base nova e iniciar a API

Em um terminal dedicado, use uma pasta privada vazia. Guarde o caminho e o UUID administrativo local para reinicializações. A senha solicitada deve ter entre 12 e 128 caracteres. Evite usar uma senha real, incluir a senha no comando ou imprimir as variáveis do processo.

```powershell
$local = Join-Path ([IO.Path]::GetTempPath()) ('contas-' + [guid]::NewGuid().ToString('D'))
New-Item -ItemType Directory -Path $local | Out-Null
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DOTNET_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5179'
$env:AllowedOrigins__0 = 'http://127.0.0.1:3000'
$env:ConnectionStrings__DefaultConnection = 'Data Source=' + (Join-Path $local 'desenvolvimento.db')
$env:AuthSettings__AccessAdminId = [guid]::NewGuid().ToString('D')
$env:AuthSettings__AdminEmail = 'administracao@example.invalid'
$env:AuthSettings__AdminPassword = Read-Host 'Senha temporária do ambiente local' -MaskInput
$env:Database__InitializeNew = 'true'
Push-Location .\back-end\ContasMensais.API
try {
    dotnet .\bin\Release\net10.0\ContasMensais.API.dll
} finally {
    Pop-Location
    $env:Database__InitializeNew = 'false'
    $env:AuthSettings__AdminEmail = $null
    $env:AuthSettings__AdminPassword = $null
}
```

Verifique [a saúde da API](http://127.0.0.1:5179/health). O caminho dentro da pasta temporária serve para uma demonstração descartável. Para reutilizar a base no mesmo terminal, interrompa o processo com Ctrl+C e execute somente o bloco a partir de `Push-Location`. Para continuar em outro terminal, restaure também as variáveis de ambiente, o caminho exato e o UUID originais, com inicialização desativada e sem credenciais de provisionamento. O processo não sobrescreve um arquivo SQLite existente.

### 3. Iniciar a interface

Em outro terminal, na raiz do projeto, execute

```powershell
Set-Location .\front-end\ContasMensais.Web
npm ci
npm run dev
```

Abra [http://127.0.0.1:3000](http://127.0.0.1:3000) e entre com o e-mail fictício do passo anterior e a senha escolhida. Use **Contas financeiras** para cadastrar o saldo inicial e **Novo lançamento** para registrar uma entrada ou saída. Para testar o isolamento, crie um convite de cadastro e aceite-o em um perfil de navegador separado, sem compartilhar o espaço.

O [guia do frontend](front-end/ContasMensais.Web/README.md) cobre compilação, testes, PWA e proxy. Para a composição local, consulte também [docker-compose.yaml](docker-compose.yaml) e as [variáveis de desenvolvimento](ACESSO-PRIVADO.md#desenvolvimento-isolado). As portas do fluxo Vite acima diferem da porta 5000 da imagem da API.

## Como conferir os valores

| Indicador | Regra |
| --- | --- |
| Saldo atual | Saldos iniciais mais as entradas de caixa e menos as saídas até hoje, considerando estornos. O saldo negativo continua no período seguinte. |
| Receitas recebidas e despesas pagas | Movimentações efetivas no mês escolhido, conforme a data de liquidação e de eventuais estornos. |
| A receber e a pagar | Lançamentos em aberto com vencimento no mês escolhido. Vencidos continuam pendentes até a baixa ou o cancelamento. |
| Saldo previsto | Total de hoje em todas as contas, mais entradas pendentes e menos saídas pendentes até o fim do mês escolhido, incluindo atrasos de meses anteriores. Meses encerrados mostram o saldo efetivo de fechamento. |
| Menor saldo e saldo dia a dia | Saldo ao fim de cada dia do mês atual ou futuro, supondo cada lançamento em aberto quitado no vencimento. Atrasos entram hoje. O último dia coincide com o saldo previsto. O menor saldo desconta só as contas que vencem até aquele dia. **Ver quanto sobra**, em A pagar, desconta todas as contas do período sem contar as receitas. |
| Gráfico anual de receitas e despesas | Vencimento dos lançamentos ativos, pagos ou pendentes. |
| Gastos por categoria, média e orçamento | Mês do gasto. No cartão, vale a data da compra, e cada parcela conta em um mês a partir dela. Contas avulsas usam o vencimento. O alerta de orçamento começa em 80% do limite. |
| Subtotal em Lançamentos | Resultado de todos os registros do período que atendem aos filtros, sem somar os cancelados. A busca afeta a lista e a exportação. Os indicadores gerais continuam independentes. |

**Exemplo de conferência.** Uma conta financeira começa com R$ 500,00. Um salário de R$ 3.000,00 já recebido e pagamentos de R$ 1.000,00 resultam em R$ 2.500,00 hoje. Com mais R$ 800,00 a pagar e nenhuma entrada pendente, a projeção é R$ 1.700,00. Transferir R$ 300,00 da conta principal para a reserva reduz o saldo atual para R$ 2.200,00 e mantém o total das contas e a projeção. As metas não movimentam caixa.

- **Conta principal** é a que aparece como saldo atual e vem sugerida nos lançamentos. Com uma única conta do tipo banco ou carteira, ela é a principal. Com mais de uma, a pessoa escolhe em **Contas financeiras**. Contas de reserva e investimento ficam no grupo **Dinheiro guardado**. Saldo previsto, alertas e **Posso comprar?** continuam somando todas as contas.
- **Liquidação** registra a data e a conta financeira efetiva. Para corrigir um lançamento liquidado, desfaça a baixa e então edite. O histórico permanece disponível.
- **Parcelamento** divide o total contratado em centavos. R$ 100,00 em três vezes gera R$ 33,34, R$ 33,33 e R$ 33,33. A série tem identificador próprio, mesmo se houver outras compras com descrição igual.
- **Recorrência** repete o valor mensal. Sem término, a criação gera até doze meses após a data inicial ou hoje, usando a mais recente. Amplie o horizonte em **Lançamentos → Gerar recorrências**. Uma ocorrência do dia 31 vai para o último dia de fevereiro e volta ao dia 31 em março. Alterações em série preservam ocorrências já liquidadas.
- **Receitas previstas** são cadastradas no cartão de receitas da Visão geral ou na previsão do saldo. O salário vira uma recorrência mensal a partir da próxima data, sem lançar meses passados. A opção **Último dia do mês** acompanha os meses de 28 a 31 dias. O saldo só muda ao confirmar o recebimento, que pode ser antes da data prevista.
- **Valor real** pode ser corrigido ao confirmar um recebimento ou pagamento. A mudança vale só para aquela ocorrência. Em lançamentos mensais, uma opção leva o novo valor para os próximos meses, como em um aumento de salário.
- **Orçamento** vale por mês. Em **Planejamento**, **Copiar limites do mês anterior** traz os limites escolhidos que ainda não existem no mês aberto. Os já definidos não mudam.
- **Média de gastos** compara cada categoria com os três meses anteriores. Quem tem menos histórico usa os meses com registros, sem o primeiro, que costuma estar incompleto.
- **Assinaturas e contas mensais** são reconhecidas por três meses seguidos com uma única cobrança da mesma descrição, ou por uma recorrência cadastrada. Parcelas ficam fora. Valores fixos avisam qualquer aumento a partir de R$ 1,00 e 1%. Valores variáveis avisam quando passam de 20% da média de três meses.
- **Avisos no celular** chegam no máximo uma vez por dia, a partir das 8h: limite do mês em 80% ou atingido, conta mais cara e saldo previsto negativo nos próximos 30 dias. Cada situação avisa uma vez, sem mostrar valores nem descrições. Cada tipo pode ser desligado em **Configurações → Avisos**.
- **Posso comprar?**, em Planejamento, simula uma compra feita hoje, à vista ou parcelada, no saldo previsto, no orçamento e no limite do cartão. Avisa quando a compra usaria dinheiro de contas de reserva, de investimento ou ligadas a metas. Nada é gravado.
- **Metas** de reserva podem acompanhar o saldo de uma conta, que só pode servir a uma meta. As demais têm progresso manual. Com prazo, o aplicativo divide o que falta pelos meses até lá.
- **Comprovantes** aceitam PDF, JPG, PNG e WebP de até 5 MB, com cinco arquivos por lançamento e 50 MB por espaço. O conteúdo fica no banco e exige acesso ao espaço.
- **Extrato OFX** compara movimentações da conta com lançamentos e faturas em aberto de mesmo valor. Nada é gravado sem confirmação. Movimentações já registradas em até três dias não se repetem. OFX de cartão de crédito não é aceito.
- **Cartão** reconhece cada parcela no mês de vencimento da fatura. Com fechamento no dia 20 e vencimento no dia 28, uma compra no dia 19 entra na fatura daquele mês. Uma compra no dia 20 entra na seguinte. Se o dia de vencimento for anterior ou igual ao de fechamento, o vencimento ocorre no mês posterior ao fechamento. Quitar a fatura baixa as parcelas uma vez. O estorno integral cancela o que ainda estiver em aberto e devolve ao caixa o que já foi pago. Use-o para valores pagos somente após a devolução efetiva.

## Onde estão as regras

- [Program.cs](back-end/ContasMensais.API/Program.cs) configura provedor, autenticação, HTTPS, limites de requisições e rotas do monólito .NET 10.
- [FinanceAccess.cs](back-end/ContasMensais.API/Authorization/FinanceAccess.cs) verifica a identidade e a associação a cada operação financeira. A seleção de espaço no navegador passa por essa autorização.
- [EntryCommands.cs](back-end/ContasMensais.API/Finance/EntryCommands.cs) trata séries e alterações. [FinanceModule.cs](back-end/ContasMensais.API/Finance/FinanceModule.cs) registra efeitos no caixa e identifica repetições. [FinanceQueries.cs](back-end/ContasMensais.API/Finance/FinanceQueries.cs) calcula saldo, filtros e projeção.
- [Planning](back-end/ContasMensais.API/Planning) reúne cartões, metas, orçamentos, lembretes e arquivos. Valores novos usam centavos inteiros. Vencimentos usam datas civis, com fuso inicial `America/Cuiaba`, e a auditoria usa instantes UTC.
- [Testes da API](back-end/ContasMensais.API.Tests) e [CI](.github/workflows/ci-build.yml) descrevem as verificações dos dois provedores, do cliente web e das imagens.

## Antes de ativar no Railway

1. Confira em privado o UUID do titular do arquivo antigo e o UUID do administrador. O arquivo anterior permanece separado e somente para leitura. Saldos carregados como receita, datas efetivas desconhecidas e parcelas homônimas precisam de reconciliação antes de qualquer conversão. Registre uma data de corte para evitar duplicar o saldo inicial.
2. Planeje a pausa de escritas, faça backup, restaure em outra base e ensaie o [SQL adequado ao esquema instalado](CASA-MIGRACAO.md#qual-script-usar). Compare os [totais do legado](back-end/ContasMensais.API/DbContext/conciliar-postgresql.sql) antes e depois. A inicialização da API não executa a atualização do esquema de produção.
3. Configure a conexão privada apenas na API e valide HTTPS, encaminhamento de IP, proteção dos cookies, acesso por convite, isolamento entre usuários, expiração de sessão e revogação. Defina rotina de backup e restauração, prazos de retenção, aviso de privacidade e tratamento de exclusões. Valide também a licença de distribuição do QuestPDF.
4. Em caso de falha, suspenda novas escritas. O SQL de arquivamento preserva as novas tabelas e o de retomada restaura seus nomes. Para recuperação integral, restaure uma cópia verificada em base separada e reconcilie os eventos posteriores. Mantenha a versão sem isolamento fora do acesso de terceiros.

Consulte o [procedimento de migração e retorno](ACESSO-PRIVADO.md#postgresql-migração-e-retorno) antes de aplicar qualquer script. O funcionamento em produção depende da execução e verificação desse procedimento no ambiente correspondente.

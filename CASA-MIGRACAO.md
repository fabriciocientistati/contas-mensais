# Espaço da casa e notificações

## Atualização das categorias lembradas e códigos de pagamento

Para uma instalação que já tem os espaços financeiros da casa, gere o incremento com
`dotnet <DLL da API> --schema postgresql categorias`. Ele cria somente `CategoryRules`.
Em desenvolvimento, use `--schema sqlite categorias` para atualizar um SQLite existente.
As opções `new`, `upgrade` e `casa` da compilação atual já incluem a tabela.
Para os códigos de boleto e Pix, gere o incremento com
`dotnet <DLL da API> --schema postgresql pagamento`. Ele cria somente `EntryPaymentCodes`.
Em desenvolvimento, use `--schema sqlite pagamento` para atualizar um SQLite existente.
Para os comprovantes, gere o incremento com
`dotnet <DLL da API> --schema postgresql comprovantes`. Ele cria somente `EntryReceipts`, com o
conteúdo dos arquivos no próprio banco. Aplique antes de publicar a API: sem a tabela, `/health`
responde 503 e a nova versão não deve receber tráfego. Os arquivos passam a fazer parte do backup do banco.
Para os avisos de limite, aumento e saldo negativo, gere o incremento com
`dotnet <DLL da API> --schema postgresql alertas`. Ele cria somente `AlertDeliveries`, que registra o que já foi
avisado. Também é obrigatório antes de publicar a API.
Para ligar metas a contas, gere o incremento com `dotnet <DLL da API> --schema postgresql metas`. Ele cria
somente `GoalAccounts` e também é obrigatório antes de publicar a API.
Para a conta principal, gere o incremento com `dotnet <DLL da API> --schema postgresql principal`. Ele cria
somente `MainWallets` e também é obrigatório antes de publicar a API.
Valide o incremento em uma cópia antes de publicar a API.

## Como compartilhar

Cada pessoa entra com seu próprio login. Quem já tem conta pode aceitar o código de compartilhamento. Quem ainda precisa se cadastrar deve receber primeiro o convite de cadastro do administrador. O código da casa é separado, vinculado ao e-mail convidado e vale por 48 horas.

Crie a casa, escolha o espaço da casa ao convidar e conceda **Editor** a quem vai lançar despesas e registrar pagamentos. **Leitor** permite consultar os dados e cuidar das próprias notificações. Só o titular pode gerenciar convites e revogar o acesso. Cada titular pode criar uma casa e aceitar convites de outros titulares.

Uma despesa da casa é a mesma para todos os membros. Há um saldo comum por carteira, sem divisão automática de valores. No espaço da casa, cadastre uma carteira para o pagamento e registre cada despesa uma vez. Os dados pessoais e o arquivo legado permanecem separados. Convites anteriores para o espaço pessoal continuam válidos conforme seu prazo e permissões. Revise os acessos pessoais que quiser retirar.

O dia de vencimento é determinado pelo fuso do titular do espaço. Suspender o titular interrompe o acesso à casa enquanto durar a suspensão. Solicitar exclusão bloqueia o titular e revoga as associações e os convites dos seus espaços. Os lançamentos permanecem preservados. A caixa do aplicativo tem leitura e preferências individuais por espaço. O resumo por e-mail continua restrito ao espaço pessoal e à opção de arquivo legado autorizada.

## Central de notificações

- Use o nome abaixo do título da página para alternar entre **Meu espaço** e **Nossa casa**. A seleção indica onde uma alteração será gravada. Ao entrar no aplicativo, o espaço inicial é o pessoal.
- O número no sino soma as atividades não lidas nos espaços autorizados. Quando não há nenhuma, um ponto destaca prazos próximos, vencidos ou de hoje. A central começa no espaço aberto. Toque no nome do espaço na central para mudar de agenda.
- **Vencimentos** mostra as despesas em aberto de todos os meses, por ordem de vencimento. Selecione um resumo para filtrar. **Pagar** abre uma confirmação de conta e data. Registra a baixa no aplicativo, sem movimentar dinheiro no banco. **Fatura** abre o cartão no mês da parcela. Se outro participante já pagou, o saldo não é descontado duas vezes.
- **Atividades** inclui cadastros, importações, pagamentos, estornos, alterações e cancelamentos de despesas feitos após a atualização. Uma série ou uma fatura pode aparecer em grupo com o total, e o detalhe abre o primeiro lançamento do grupo. As ações próprias aparecem como lidas. Abrir a central não marca tudo como lido.
- Em **Meus avisos**, configure de 0 a 30 dias de antecedência e os tipos de atividade que deseja contar. As preferências e leituras são independentes para cada pessoa em cada espaço. A lista de pendências de Planejamento é compartilhada e tem configuração própria.
- Com o aplicativo aberto e visível, o navegador consulta os contadores a cada 15 segundos e ao retomar o foco. Ao voltar, consulte o histórico para ver o que aconteceu durante sua ausência. Com o aplicativo fechado, só chegam as notificações dos aparelhos ativados em **Configurações → Avisos**.

## Qual script usar

O comando `--schema` só produz texto. Não há migração na inicialização da produção. Confira o estado real do banco antes de escolher um caminho. Use a DLL da versão que será instalada.

| Banco antes da instalação | Caminho |
| --- | --- |
| Vazio | `new` já inclui a casa, os avisos e o e-mail. |
| Legado com `Usuarios`, `Contas` e `Receitas` | Siga o [guia de acesso privado](ACESSO-PRIVADO.md) com `upgrade`. |
| Privado V2 sem `MailPreferences` e `MailDeliveries` | Aplique primeiro [o incremento de e-mail](AVISOS-EMAIL.md) e depois `casa`. |
| Privado V2 com as duas tabelas de e-mail e sem `FinancialSpaces` e `InApp*` | Aplique apenas `casa`. |
| Quatro novas tabelas e vínculos já presentes | Confira a conciliação. Não reaplique. |

Se encontrar uma implantação parcial ou nomes de tabelas e vínculos divergentes, investigue em cópia. Não adapte o SQL removendo restrições para forçar a execução.

## PostgreSQL no Railway

Gere o SQL em um diretório privado e confira versão, hash e conteúdo antes de aplicar. Exemplo no PowerShell, partindo da raiz após o build Release.

```powershell
$api = '.\back-end\ContasMensais.API\bin\Release\net10.0\ContasMensais.API.dll'
dotnet $api --schema postgresql casa | Set-Content -Encoding utf8 .\casa.sql
Get-FileHash .\casa.sql
```

1. Ensaie em uma restauração isolada, com e-mail desativado e sem acesso externo. Consulte a referência estrutural anterior em [HouseholdV2.sql](back-end/ContasMensais.API.Tests/HouseholdV2.sql). Ela serve aos testes e não deve ser aplicada na base existente.
2. Para a janela de manutenção, suspenda escritas e tarefas. Faça backup consistente e teste a restauração. Use conexão privada, credencial de migração e cliente configurado para abortar no primeiro erro. Execute o script revisado em uma única sessão. O script usa uma transação e limita a espera por bloqueios a cinco segundos.
3. O incremento cria `FinancialSpaces`, `InAppActivities`, `InAppReads` e `InAppPreferences`. Para cada registro de `Profiles`, cria o espaço pessoal com o mesmo UUID. Em dez tabelas, o vínculo de `OwnerId` passa a apontar para o espaço após validar a nova chave estrangeira. Nenhuma dívida troca de identificador, o arquivo antigo permanece intacto e nenhuma casa é criada automaticamente. Uma inconsistência de vínculo impede a conclusão.
4. Compare os resultados privados das consultas abaixo antes e depois da migração. Confira também as [contagens do legado](back-end/ContasMensais.API/DbContext/conciliar-postgresql.sql), carteiras, categorias, cartões e convites. O total de espaços pessoais após a migração deve coincidir com a quantidade de perfis. Antes de reabrir o acesso, confira `/health`, login, resumo e agenda. As atividades passam a registrar as novas ações. Dívidas em aberto anteriores já aparecem na agenda.
5. Se houver divergência, mantenha as escritas suspensas. Em caso de falha transacional, descarte a transação e confirme a versão anterior. Após a confirmação do script, o retorno exige a versão anterior com a restauração do backup validado em banco separado. Se já houve novas escritas, preserve também a base atual e reconcilie antes de trocar a conexão. Evite iniciar a versão anterior sobre o esquema novo.

```sql
SELECT COUNT(*) FROM "Profiles";
SELECT "OwnerId", COUNT(*), SUM("AmountCents"), COUNT("PaidDate"),
       SUM("AmountCents") FILTER (WHERE "PaidDate" IS NOT NULL)
FROM "Entries" GROUP BY "OwnerId" ORDER BY "OwnerId";
SELECT "OwnerId", COUNT(*), SUM("DeltaCents")
FROM "EntryEvents" GROUP BY "OwnerId" ORDER BY "OwnerId";
SELECT "OwnerId", COUNT(*), COUNT("UserId")
FROM "Memberships" GROUP BY "OwnerId" ORDER BY "OwnerId";
```

Logo após a migração, antes de liberar escritas, confira os vínculos novos.

```sql
SELECT COUNT(*) FILTER (WHERE NOT "IsHousehold" AND "Id" = "UserId") AS pessoais,
       COUNT(*) FILTER (WHERE "IsHousehold") AS casas
FROM "FinancialSpaces";
```

## SQLite de desenvolvimento

Para o incremento em uma base V2 de desenvolvimento com e-mail, use `--schema sqlite casa` em **um arquivo novo e vazio**. O SQLite não permite trocar diretamente essas chaves estrangeiras. Com o aplicativo parado e backup validado, abra o destino no cliente SQLite com interrupção em caso de erro, anexe a cópia de origem em modo leitura e aplique o script na mesma conexão.

```sql
ATTACH DATABASE 'file:/caminho/absoluto/copia-v2.db?mode=ro' AS anterior;
```

O script cria o esquema e copia os dados no destino, preservando a origem. Use apenas bases locais com as colunas da versão privada V2. Ao terminar, confirme que `PRAGMA foreign_key_check;` não retorna linhas e que `PRAGMA integrity_check;` retorna `ok`. Concilie os dados antes de apontar o aplicativo ao arquivo novo. Para uma nova prévia com dados fictícios, use o fluxo de inicialização local descrito no [guia de acesso privado](ACESSO-PRIVADO.md).

# Vencimentos por e-mail no Railway

O aplicativo envia no máximo um resumo por endereço, espaço e dia local. Em **Configurações → Avisos → Vencimentos por e-mail**, o e-mail já confirmado da conta aparece em **Meu espaço**. Em **Nossa casa**, cada integrante pode confirmar e ativar os próprios destinatários. Cada resumo inclui somente despesas do espaço correspondente. O histórico antigo só pode ser incluído na entrega do e-mail principal.

Em uma instalação com `MailPreferences`, `MailDeliveries` e `FinancialSpaces` já existentes, gere e aplique `dotnet <DLL da API> --schema postgresql destinatarios` antes de subir esta versão. A migração cria `MailRecipients` e amplia a chave de deduplicação de `MailDeliveries`, preservando os registros anteriores. Nenhum destinatário adicional é ativado pela migração.

## 1. Antes de publicar

Trabalhe primeiro com uma restauração isolada. Desligue o envio em desenvolvimento, cópias de produção, homologação e ensaios. Remova o agendamento antigo de todas as instâncias antes de habilitar o novo. Confira o [procedimento de backup, conciliação e retorno](ACESSO-PRIVADO.md#postgresql-migração-e-retorno).

Verifique a estrutura do PostgreSQL com uma consulta de leitura. A consulta abaixo indica as tabelas presentes sem listar endereços ou valores.

```sql
SELECT table_name
FROM information_schema.tables
WHERE table_schema = current_schema()
  AND table_name IN ('Usuarios','Contas','Receitas','Profiles','Entries','MailPreferences','MailDeliveries',
    'FinancialSpaces','InAppActivities','InAppReads','InAppPreferences')
ORDER BY table_name;
```

Confira a [sequência de atualização da casa](CASA-MIGRACAO.md#qual-script-usar) para a versão instalada. Confirme também o restante da estrutura e as chaves existentes. A presença de uma tabela isolada não garante compatibilidade.

| Situação | Ação de `--schema` |
| --- | --- |
| Aplicação antiga com `Usuarios`, `Contas` e `Receitas` e sem o núcleo privado | `upgrade` inclui o núcleo completo e as duas tabelas de e-mail. Confirme primeiro a compatibilidade da base antiga e o UUID do titular. |
| Núcleo privado anterior já instalado, sem as duas tabelas de e-mail | `email` cria `MailPreferences`, `MailDeliveries`, vínculos e índices. Depois, aplique `casa`. |
| Núcleo privado e ambas as tabelas já presentes na mesma versão | Se ainda não há espaços e central, aplique `casa`. Se já existem, confira a estrutura antes de validar o serviço. |
| Instalação completamente vazia | `new` e provisionamento conforme o guia da API. Nunca use em banco já populado. |
| Migração parcial, estrutura diferente ou titular ambíguo | Interrompa a publicação até conferir a cópia e preparar o ajuste específico. |

Exemplo para **gerar** o ajuste de uma instalação privada anterior. Execute na raiz do projeto, com PowerShell 7. Altere `$acao` somente conforme a tabela. O gerador não abre conexão. Revise o SQL, valide em cópia e faça o procedimento aprovado de migração antes de subir a API. O aplicativo não aplica SQL automaticamente.

```powershell
dotnet build .\back-end\ContasMensais.API\ContasMensais.API.csproj -c Release
if ($LASTEXITCODE) { throw 'Falha ao compilar a API' }
$api = '.\back-end\ContasMensais.API\bin\Release\net10.0\ContasMensais.API.dll'
$acao = 'email'
$sql = dotnet $api --schema postgresql $acao
if ($LASTEXITCODE) { throw 'Falha ao gerar o SQL' }
$sql | Set-Content -Encoding utf8NoBOM -Path (Join-Path $env:TEMP "contas-$acao.sql")
```

O serviço precisa de leitura, inclusão e atualização nas duas novas tabelas. O operador de migração cria a estrutura. A rota `/health` verifica o acesso do serviço ao banco, incluindo essas tabelas. Ela não testa a conexão com o Google.

## 2. Configurar o serviço da API

Em **Variables** no serviço da API, configure as chaves abaixo. Use o mecanismo de segredos do ambiente. Nunca copie as credenciais para o frontend, a URL, o repositório ou o chat.

| Variável | Valor esperado |
| --- | --- |
| `EmailSettings__Enabled` | `false` durante a preparação, `true` ao liberar a integração no serviço principal |
| `EmailSettings__Remetente` | Endereço simples da conta Gmail autorizada a enviar |
| `GmailSettings__ClientId` | ID do cliente OAuth do projeto Google |
| `GmailSettings__ClientSecret` | Segredo do mesmo cliente OAuth |
| `GmailSettings__RefreshToken` | Autorização de acesso offline da conta remetente, emitida para o mesmo cliente |
| `AuthSettings__AccessAdminId` | UUID privado do administrador para liberar o diagnóstico |
| `AuthSettings__LegacyOwnerId` | UUID do titular confirmado dos dados antigos, somente se usar essa função |

A API ignora a lista antiga `EmailSettings__Destinatarios__*`, a senha SMTP e o token de teste antigo. Confira se a [API do Gmail está ativada e autorizada a enviar](https://developers.google.com/workspace/gmail/api/reference/rest/v1/users.messages/send). Prefira o escopo `https://www.googleapis.com/auth/gmail.send`. O [fluxo OAuth com acesso offline](https://developers.google.com/identity/protocols/oauth2/web-server#offline) precisa gerar uma autorização renovável para o remetente correto. Não use o token de acesso temporário como refresh token.

O serviço verifica a agenda a cada minuto enquanto a API está ativa. Garanta disponibilidade no horário esperado. Revise [Serverless no Railway](https://docs.railway.com/deployments/serverless) e mantenha a API ativa se precisar de pontualidade. Não crie um segundo cron para chamar uma rota de envio. Uma reinicialização posterior ao horário pode recuperar o resumo no mesmo dia. Não são enviados resumos atrasados de dias anteriores.

## 3. Validar no aplicativo

1. Entre no espaço pessoal e abra **Configurações → Avisos → Vencimentos por e-mail**. **Ver prévia** consulta as pendências de hoje, com a antecedência salva. Não envia mensagens, não altera o banco e não consome a cota diária do resumo.
2. Como administrador, clique em **Verificar conexão**. Essa ação solicita autorização ao Google sem enviar e-mail. O sucesso não confirma recebimento pela caixa postal.
3. Escolha **Enviar código por e-mail**. Este é o primeiro envio real, destinado exclusivamente ao endereço cadastrado da sessão. Insira o código de seis dígitos em **Confirmar endereço**. Ele vale dez minutos, com no máximo cinco tentativas. Para outro código, espere pelo menos um minuto.
4. Abra **Configurar envio**, escolha o horário, o intervalo de 0 a 30 dias e confirme em **Ativar envio diário**. O fuso vem de Configurações. Se a hora de hoje já tiver passado, o serviço poderá processar o resumo no próximo ciclo.
5. Confira **Última atividade** e a caixa de entrada. Se o Gmail aceitou e a mensagem não aparece, confira spam, filtros e o endereço cadastrado. O código recebido valida o canal. A entrega do resumo precisa ser conferida separadamente em um dia com pendências.

O resumo inclui somente despesas em aberto, vencidas, de hoje e dentro do intervalo, inclusive parcelas de cartão no vencimento da fatura. Receitas, despesas pagas e canceladas são excluídas. As compras do mesmo cartão e vencimento formam uma fatura, e o e-mail separa contas avulsas de faturas, cada bloco com seu total. Exibe até 30 pagamentos: faturas, hoje e próximos vencimentos, seguidos pelos atrasos mais recentes. Os totais consideram todos. Após o processamento diário, novas despesas entram no próximo resumo. Se não houver despesas, o sistema registra a verificação sem enviar e-mail.

O **histórico anterior** só entra mediante escolha do titular mapeado. Trata-se de um arquivo somente para leitura. Enquanto os registros antigos estiverem marcados como pendentes, podem continuar aparecendo. Desmarque a opção quando passar a controlar essas mesmas pendências no núcleo novo. O sistema não tenta combinar registros pelo nome.

**Enviar agora** manda o resumo das contas vencidas e dos próximos sete dias. Em **Cartões**, **Enviar por e-mail** manda a fatura com todas as compras. Os dois aceitam somente endereços confirmados pela própria pessoa, esperam dois minutos para repetir o mesmo envio, param em 20 envios por pessoa a cada 24 horas e não alteram o controle do resumo diário. Essa contagem fica em memória e recomeça quando a API reinicia.

## 4. Se o envio parar

| Sinal | Ação |
| --- | --- |
| Serviço desativado ou incompleto | Confira as cinco variáveis do Gmail na API da versão ativa e reinicie o serviço após a alteração. |
| Google recusou a autorização, `invalid_grant` | Verifique revogação, vencimento ou troca de senha do remetente. Renove a autorização e atualize o segredo na API. [Projetos OAuth externos em modo de teste com permissão do Gmail podem expirar em sete dias](https://developers.google.com/identity/protocols/oauth2#expiration). |
| `invalid_client`, escopo ou permissão insuficiente | Confira se o cliente e o segredo pertencem ao mesmo projeto da autorização. Verifique API, conta remetente e permissão de envio. |
| Limite temporário ou autorização indisponível | Há até três tentativas no mesmo dia. Os intervalos são de 5 e 20 minutos. A situação financeira e as permissões são conferidas novamente. Consulte as [orientações de erros do Gmail](https://developers.google.com/workspace/gmail/api/guides/handle-errors). |
| Envio sem confirmação | Uma perda de resposta pode ocorrer após a aceitação pelo Gmail. Confira a pasta de enviados. O serviço não repete esse resumo automaticamente. |
| Nenhuma atividade no horário esperado | Confira ativação, endereço confirmado, conta ativa, fuso, disponibilidade da API e última atividade. Verifique se há despesas na prévia e se o resumo do dia já foi processado. |

## 5. Pausar e reverter

O titular pode **Desativar envio** no aplicativo. Para pausar o serviço inteiro, defina `EmailSettings__Enabled=false` e reinicie as instâncias. Uma mensagem já aceita pelo Google não pode ser recolhida. Em caso de retorno à versão privada anterior, preserve as duas tabelas novas e mantenha os avisos desativados. Não reative o agendador global antigo.

A tabela de controle armazena titular, data local, tentativas e estado da operação. Não guarda conteúdo da mensagem. A confirmação mantém o endereço e um resumo criptográfico do desafio com sal, com validade limitada. O provedor de e-mail processa o conteúdo enviado. Considere as cópias e a retenção no provedor ao comunicar a política de privacidade.


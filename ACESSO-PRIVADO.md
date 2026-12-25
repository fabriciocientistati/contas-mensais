# Acesso privado e operação da API

Este guia substitui o procedimento da etapa 1A. A aplicação .NET 10 usa SQLite em `Development`, PostgreSQL nos demais ambientes operacionais e um banco descartável fornecido pela suíte em `Testing`. A inicialização normal não aplica migrations nem cria um administrador. O [resumo por e-mail](AVISOS-EMAIL.md) vem desligado. Quando ativado, o serviço pode processar o resumo do dia assim que iniciar. Em cópias, restaurações e ensaios use `EmailSettings__Enabled=false`.

## Modelo de acesso

Cada usuário tem um espaço próprio e pode criar [um espaço separado para as contas da casa](CASA-MIGRACAO.md). Os primeiros dados são categorias editáveis. Para acessá-lo, a API obtém a identidade de uma sessão ativa. Um convite de cadastro e um convite familiar são operações independentes.

| Operação | Autorização |
|---|---|
| Consultar ou modificar o próprio espaço | Usuário ativo |
| Consultar outro espaço | Convite do titular aceito pelo e-mail indicado e associação vigente de leitor ou editor |
| Alterar outro espaço | Associação vigente de editor |
| Convidar para a família e revogar acesso | Titular do espaço escolhido, pessoal ou da casa |
| Consultar o arquivo legado, sem editar | UUID de `AuthSettings__LegacyOwnerId` |
| Listar cadastros, convidar ou bloquear | UUID de `AuthSettings__AccessAdminId` |

Os dois UUIDs devem ser confirmados em ambiente privado. São independentes e, se vazios ou inválidos, não liberam a respectiva função. Nunca use o primeiro cadastro, o nome ou um e-mail como critério automático de autorização. Não publique esses valores em variáveis do frontend. Cada convite vale por 48 horas e pode ser aceito uma vez. Entregue o código por um canal privado verificado. A administração de cadastros não permite escolher a senha de terceiros. Não existe cadastro público aberto.

Um leitor pode consultar relatórios, baixar exportações do espaço compartilhado e atualizar a própria leitura e as preferências da central. Uma revogação impede novas consultas, mas não remove cópias já exportadas. Para operações financeiras, o servidor valida a associação indicada por `X-Espaco` em cada requisição. Sem o cabeçalho, usa o espaço próprio. O legado é inacessível para um membro da família sem autorização específica de titular.

## Sessões e segurança

- Cookie opaco aleatório de 256 bits, HttpOnly, SameSite Strict, caminho raiz e prefixo `__Host-` com Secure em HTTPS. O banco guarda só o hash da chave. Tokens JWT e o desbloqueio biométrico local antigo não autenticam esta API.
- Por padrão a sessão expira após 8 horas. `AuthSettings__SessionMinutes` aceita 5 a 1440 minutos. Após o prazo, a pessoa precisa de novo login. O encerramento global, a troca de senha e o bloqueio invalidam a geração de sessões anterior.
- Operações de escrita exigem `X-App-Request: 1`. Escritas autenticadas exigem ainda `X-CSRF-Token` vinculado à sessão entregue pelo login ou por `GET /auth/me`. Use credenciais na requisição e mantenha o token CSRF em memória. As respostas da API usam `no-store`.
- Novas senhas usam PBKDF2-SHA256 com sal aleatório, 600 mil iterações e 12 a 128 caracteres. Um hash antigo com 100 mil iterações é atualizado no próximo login válido. O código de recuperação exige a senha atual para emissão. Guarde-o fora do dispositivo. Gerar outro código, usá-lo ou trocar a senha invalida o anterior.
- A limitação é local à instância por IP. Até 20 tentativas em cinco minutos para credenciais e convites, e 600 requisições por minuto no total. Antes de ampliar a audiência, valide o IP encaminhado e configure proteção coordenada entre instâncias.
- A solicitação de exclusão suspende o acesso, remove compartilhamentos e deixa uma pendência para tratamento pelo responsável. Não apaga automaticamente finanças, auditorias e backups. Antes de convidar terceiros, publique as condições de privacidade, exportação prévia, retenção, exclusão definitiva e tratamento de cópias restauradas. Sem código de recuperação guardado, não há redefinição automática. Não use uma senha imposta pelo administrador.
- Os mecanismos antigos de JWT, Quartz e envio global foram descontinuados. O agendamento atual usa um serviço em segundo plano com consulta por titular. Mantenha a fila e os caches antigos isolados até examinar as pendências com o titular.

## Desenvolvimento isolado

Na raiz, com SDK .NET 10, PowerShell 7 e sem configurações de produção, execute

```powershell
$tests = '.\back-end\ContasMensais.API.Tests\ContasMensais.API.Tests.csproj'
dotnet restore $tests --locked-mode
dotnet build $tests --no-restore -c Release
dotnet test $tests --no-build -c Release
```

Para uma base SQLite nova, configure em um processo local os valores abaixo. Preserve o UUID escolhido ao reiniciar.

| Variável | Configuração |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development` |
| `ASPNETCORE_URLS` | `http://127.0.0.1:5179` |
| `ConnectionStrings__DefaultConnection` | `Data Source=` seguido de caminho absoluto para arquivo novo em pasta existente, fora da cópia do legado |
| `Database__InitializeNew` | `true` apenas na criação. Nunca substitui um arquivo presente |
| `AuthSettings__AccessAdminId` | Novo UUID com hífens, gerado uma vez para o ambiente sintético |
| `AuthSettings__AdminEmail` e `AuthSettings__AdminPassword` | E-mail sintético e senha privada efêmera, somente na criação |
| `AllowedOrigins__0` | Origem exata do frontend, como `http://127.0.0.1:3000`, sem barra final |

Em `back-end/ContasMensais.API`, execute `dotnet bin/Release/net10.0/ContasMensais.API.dll`. Abra o frontend com o mesmo hostname. Remova a senha e o e-mail de inicialização e desligue `InitializeNew` depois do primeiro uso. Em Docker Compose local, o caminho interno é `/app/data/contas-v2.db`. Confira as permissões da pasta para o usuário sem privilégios do contêiner. O volume antigo podia estar em outro caminho. Localize o arquivo original antes de recriar qualquer contêiner.

## PostgreSQL, migração e retorno

**Para quem já instalou o núcleo privado anterior**, siga a [tabela de versões da migração da casa](CASA-MIGRACAO.md#qual-script-usar). Se faltarem as duas tabelas de e-mail, gere primeiro o incremento `email`. No PostgreSQL privado anterior com e-mail, use o incremento `casa`. A versão atual de `upgrade` já inclui ambos os recursos para instalações que ainda têm somente o legado.

O comando `--schema` gera SQL a partir dos metadados do EF para o provedor escolhido, sem conexão com banco. Gere os arquivos em pasta privada, registre o hash e a versão do aplicativo usada e revise o SQL antes de aplicar. O modo `new` é exclusivo de uma instalação vazia. O modo `upgrade` parte das três tabelas antigas e adiciona somente tabelas, índices e vínculos novos. Não combine os dois modos. Cada script é transacional e deve ser aplicado uma única vez no ambiente correspondente, por credencial de migração separada.

```powershell
$api = '.\back-end\ContasMensais.API\bin\Release\net10.0\ContasMensais.API.dll'
dotnet $api --schema postgresql upgrade
dotnet $api --schema postgresql archive
dotnet $api --schema postgresql resume
```

Substitua `postgresql` por `sqlite` para obter SQL específico desse provedor. O projeto preserva o histórico misto anterior, que não deve ser reaplicado no início do serviço. Para versões posteriores, congele uma referência de esquema por provedor e gere deltas novos. O script inicial de atualização não substitui um histórico de futuras migrations.

1. Confirme ambiente, serviço, versão e origem de cada banco. Liste em privado os tipos reais das três tabelas e `__EFMigrationsHistory` quando existir. Confira `Usuarios.Id` como UUID no PostgreSQL, e-mail normalizado único, hash e data de criação. Se houver divergências, pare e prepare a conversão compatível em uma cópia. Não confie no snapshot misto como descrição do banco real.
2. Registre a confirmação do titular e o mapeamento em local privado com origem, tabela, ID de origem, UUID conferido e decisão. A autorização em `LegacyOwnerId` libera todo o arquivo. Se houver dúvida de titularidade, deixe-a vazia. Identidade de administrador e acesso ao histórico são decisões separadas.
3. Suspenda as escritas na janela de manutenção. Faça um backup consistente e criptografe o arquivo em armazenamento separado com acesso restrito. Restaure em uma base descartável sem acesso externo e com sessões antigas invalidadas antes de abrir a aplicação. Compare as contagens e os totais privados de `back-end/ContasMensais.API/DbContext/conciliar-postgresql.sql` antes e depois. Em SQLite, use o mecanismo de backup do próprio SQLite ou uma cópia consistente com a aplicação parada, incluindo os arquivos auxiliares quando existirem.
4. Em cópia, aplique exclusivamente o SQL de atualização revisado com `psql -X -v ON_ERROR_STOP=1 -f <arquivo>` e conexão injetada por canal privado. Verifique contagens, IDs únicos, valores por mês e situação, quantidades de parcelas, pagamentos e cadastros. O valor mensal de cada parcela é o próprio valor daquela linha. Divergências bloqueiam a liberação.
5. Mantenha `Contas` e `Receitas` em leitura para o titular confirmado. Valores agregados antigos podem incluir saldo carregado por leituras. Nomes iguais não identificam contratos. Data de pagamento não pode ser inferida do vencimento. Nenhuma dessas linhas vira um lançamento novo automaticamente. Para começar o novo controle, escolha uma data de corte, confira saldos por carteira e registre somente pendências confirmadas. Guarde a correspondência entre IDs de origem e destino. Uma receita já refletida no saldo inicial não pode ser lançada novamente. Revise individualmente qualquer parcela sem série inequívoca, receita repetida, divergência de centavos ou pagamento sem data.
6. Só numa instalação inteiramente vazia, depois de `--schema postgresql new`, o comando `dotnet $api --provision` cria o primeiro cadastro com os três parâmetros administrativos de inicialização. Ele recusa uma base que já contenha usuários. Preserve o UUID e retire e-mail e senha da configuração. Não execute esse comando sobre o banco antigo.
7. Para retorno, bloqueie o tráfego e capture as novas escritas. `archive` renomeia apenas as tabelas adicionais, preservando os registros. `resume` reverte a renomeação. Não rode `upgrade` sobre um banco arquivado. A versão antiga não tem isolamento suficiente para terceiros. O arquivamento não desfaz alterações legítimas em `Usuarios`, como trocas de senha. Para recuperação integral, restaure o backup verificado em outra base e reconcilie os eventos posteriores antes de reabrir.

## Backup e ensaio

Em PostgreSQL, planeje uma rotina externa de `pg_dump --format=custom` com versão compatível, armazenamento criptografado separado, verificação de integridade e alerta de falha. Use conexão privada sem credenciais em argumentos ou logs. Restaure sempre em banco vazio separado com `pg_restore --no-owner --no-privileges --exit-on-error`. A proposta inicial é backup diário, cópia adicional antes de cada alteração e ensaio mensal. Frequência, retenção e prazo máximo de recuperação devem ser pactuados antes do piloto. Não há agendamento real configurado por este projeto.

Para validar em computador com binários PostgreSQL locais, defina `$PgBin` como diretório contendo `initdb`, `pg_ctl`, `createdb`, `psql`, `pg_dump` e `pg_restore`. Após a compilação Release dos testes, execute na raiz

```powershell
pwsh -NoProfile -File .\back-end\ContasMensais.API.Tests\Ensaio-Postgres.ps1 -PgBin $PgBin -RunTests
```

O ensaio abre uma instância temporária em loopback com porta dinâmica e credencial aleatória. Cria dois bancos sintéticos, executa a suíte em esquemas independentes, gera backup, restaura na segunda base, compara os totais e para o processo. A pasta `contas-ensaio-*` permanece no diretório temporário quando o ambiente não a descarta. O teste não acessa o serviço instalado ou o Railway. Para usar uma instância de teste já preparada, a suíte aceita `CONTAS_TEST_POSTGRES` apenas em loopback e no banco `contas_test`.

## Proxy e Railway

- Execute a API como serviço privado e mantenha a interface e `/api/` no mesmo site HTTPS. O proxy deve retirar o prefixo `/api`, preservar os cookies e repassar o protocolo e a origem da conexão. O proxy final deve remover valores de encaminhamento fornecidos pelo cliente. Aceite `X-Forwarded-Proto` e `X-Forwarded-For` exclusivamente de uma origem de rede confiável. Esta API confia em um salto e aceita endereços IP explícitos em `TrustedProxies__0`, `TrustedProxies__1` e assim por diante, além do loopback padrão. Se os IPs forem efêmeros, valide uma estratégia de proxy privado estável antes de liberar o tráfego.
- A imagem escuta na porta 5000. Configure o destino do serviço para essa porta ou defina `ASPNETCORE_URLS` com a porta correspondente. A rota `/health` verifica acesso ao banco e à tabela de perfis. Fora de desenvolvimento, as demais rotas exigem HTTPS reconhecido pela API. Não abra todas as origens ou confie em qualquer proxy para resolver uma resposta 400.
- Configure `ASPNETCORE_ENVIRONMENT=Production` e `ConnectionStrings__DefaultConnection` no serviço da API, com conexão Npgsql privada e proteção de transporte verificada. Use conta sem permissão de DDL em operação normal. Autorize somente leitura em `Contas` e `Receitas`. O serviço web não recebe a conexão. Se a interface estiver em origem distinta, use origens HTTPS exatas em `AllowedOrigins__0` e mesmo site para o cookie Strict.
- Desative cache do proxy para a API e não registre parâmetros de busca, corpos, credenciais ou cookies. Investigue erros com o cabeçalho `X-Request-Id`. Confirme configuração de HTTPS, IP de origem, escopo dos cookies, coleta mínima de logs, política de privacidade, restauração e revogação em ambiente privado antes do piloto.
- A CI compila e testa sem publicar. Confirme a elegibilidade da licença Community do QuestPDF e revise dependências e licenças antes de distribuir. Nenhuma configuração de hospedagem, contratação ou alteração de produção é executada por este guia.

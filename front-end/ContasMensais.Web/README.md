# Interface do Contas Mensais

Aplicação React 19 e TypeScript, compilada pelo Vite. O cliente apresenta os valores em reais e envia centavos inteiros à API. O servidor calcula os saldos e confere a autorização em cada operação.

## Executar e verificar

Com a API local já [iniciada na porta 5179](../../README.md#2-criar-uma-base-nova-e-iniciar-a-api), abra outro terminal nesta pasta. Use Node.js 24 e npm.

```powershell
npm ci
npm run dev
```

Acesse [http://127.0.0.1:3000](http://127.0.0.1:3000). O proxy de desenvolvimento envia `/api/health` para `http://127.0.0.1:5179/health`. Se houver erro de conexão, compare a resposta desses dois endereços e confira a porta indicada pelo Vite. Mantenha o mesmo hostname no navegador e na origem permitida.

Para verificar o cliente e inspecionar a versão compilada, execute

```powershell
npm run lint
npm test
npm run build
npm run preview -- --port 3000
```

Pare o servidor de desenvolvimento antes de reutilizar a porta. A compilação valida os tipos, gera `dist/` e prepara o manifesto e o service worker da PWA. O servidor de prévia serve apenas para validação local.

## Configuração de rede

| Ambiente | Comportamento |
| --- | --- |
| Vite | [vite.config.ts](vite.config.ts) remove o prefixo `/api` antes de encaminhar a requisição à API local. |
| Aplicação compilada | [src/services/api.ts](src/services/api.ts) usa `/api` por padrão. Se necessário, `VITE_API_URL` define a base pública **durante a compilação**. Alterá-la depois exige recompilar. |
| Contêiner web | Com a base relativa, o proxy de produção deve encaminhar `/api/` ao serviço privado sem o prefixo. Em Compose, confira a configuração efetiva de [docker-compose.yaml](../../docker-compose.yaml). |
| Railway | Prefira uma única origem HTTPS. Verifique o terminador TLS, os IPs dos proxies e a preservação dos cookies no [guia do serviço](../../ACESSO-PRIVADO.md#proxy-e-railway). |

O [Nginx](nginx.conf.template) usa `API_UPSTREAM=http://contas-api:5000` por padrão. Informe a origem interna da API sem barra final. Em desenvolvimento, `API_PROTO=http`. Use `API_PROTO=https` somente com entrada exclusiva por um terminador TLS confiável que impeça acesso público em HTTP. Na API, cadastre o IP efetivo do proxy em `TrustedProxies__0`. O servidor web encaminha o endereço do par imediato. Quando houver outro proxy entre o cliente e o Nginx, valide a configuração de IP real e os limites de requisições antes do piloto.

Variáveis com prefixo `VITE_` são públicas. Nunca inclua chaves, senhas, conexão do banco ou identificadores administrativos no cliente. O modo de demonstração restrito ao loopback depende de um servidor local separado com dados sintéticos. Deixe `VITE_DEMO` desativado nas compilações normais.

O cliente envia cookies com as requisições, mantém o token CSRF em memória e inclui o espaço selecionado somente nas rotas financeiras correspondentes. Mudanças de sessão e de espaço invalidam respostas antigas. Em outras origens, a API precisa aceitar explicitamente a origem da interface e o navegador precisa permitir o cookie `SameSite=Strict`. Consulte as [regras de sessão](../../ACESSO-PRIVADO.md#sessões-e-segurança).

## Roteiro de conferência da interface

1. **Primeiro acesso.** Crie uma conta financeira com saldo inicial. Em **Novo lançamento**, registre uma receita recebida e uma despesa pendente. Confira os valores com o [exemplo de conciliação](../../README.md#como-conferir-os-valores).
2. **Lista e agenda.** Pague a despesa, abra os detalhes e desfaça a baixa. Confira o histórico. Filtre a lista por descrição, categoria e conta. Verifique que os subtotais e os arquivos exportados correspondem ao filtro e que a visão geral continua representando o período.
3. **Planejamento e cartões.** Defina um orçamento e confira o alerta ao atingir 80%. Simule uma compra na data de fechamento e confira a fatura seguinte. A baixa da fatura deve movimentar o saldo apenas uma vez.
4. **Acesso.** Use perfis separados do navegador para contas independentes. Confira que o segundo perfil começa vazio. Aceite um convite familiar de leitura, verifique o bloqueio das alterações e revogue a associação no perfil do titular.
5. **Celular e teclado.** Confira menu, seleção de mês, conteúdo dos diálogos, retorno do foco e fechamento por Escape. Revise estados vazios, erros e valores longos em uma tela estreita.
6. **Sem conexão.** Em uma sessão aberta, interrompa a rede e confira o aviso e o bloqueio de alterações. A consulta é limitada ao que já estiver carregado em memória. O service worker guarda arquivos da interface. Não há fila de escritas, sincronização posterior ou garantia de reabrir o extrato sem rede. Se a saída local ocorrer sem contato com o servidor, encerre as sessões ao recuperar a conexão.

## Relatórios e importação

Em **Lançamentos**, PDF e CSV exportam todas as páginas do mês conforme os filtros. Guarde os arquivos em local privado. Uma exportação mensal não substitui o backup completo do banco.

Use **Importar → Baixar modelo** para obter o CSV. A prévia aceita UTF-8, separador de ponto e vírgula, até 250 lançamentos individuais e 512 KB. As quatro primeiras colunas são obrigatórias. As demais podem ser acrescentadas em ordem, seguindo o modelo.

```csv
data;tipo;descricao;valor;categoria;conta;liquidacao
05/03/2026;despesa;Exemplo de compra;12,50;;;
```

- Informe a data de vencimento em `dd/MM/aaaa` ou `aaaa-MM-dd`, o tipo `receita` ou `despesa` e um valor positivo com vírgula decimal.
- Use os nomes exatos de categorias e contas existentes. Para uma linha já paga ou recebida, informe a conta financeira e uma data de liquidação entre a abertura e hoje.
- A prévia procura repetições pelo tipo, descrição normalizada, vencimento, valor e conta financeira. Confira as linhas repetidas antes de confirmar. Operações distintas com todos esses campos iguais podem ser tratadas como duplicadas. Corrija os erros antes de continuar.
- A confirmação importa apenas registros novos e revalida a prévia. Cancelamentos, séries e compras de cartão exigem tratamento pelas telas próprias.

## Mapa do código

- [App.tsx](src/App.tsx) coordena autenticação, espaço, navegação, mês e estado de conexão. [ui.tsx](src/ui.tsx) concentra diálogos, carregamento, avisos e escolha de período.
- [finance.ts](src/finance.ts) define os tipos e as conversões de dinheiro e datas. [Dashboard.tsx](src/components/Dashboard.tsx) e [GraficoTotais.tsx](src/components/GraficoTotais.tsx) exibem o resumo calculado pelo servidor.
- [ListaContas.tsx](src/components/ListaContas.tsx) aplica filtros e paginação. [FormularioNovaConta.tsx](src/components/FormularioNovaConta.tsx) reúne criação, alteração, baixa, estorno e histórico.
- [Accounts.tsx](src/components/Accounts.tsx) gerencia contas financeiras, transferências e categorias. [planning](src/planning) contém cartões, metas, orçamentos, lembretes, importação e exportação.
- [GerenciadorUsuarios.tsx](src/components/GerenciadorUsuarios.tsx) reúne perfil, segurança, convites, privacidade e os recursos restritos ao titular ou administrador.

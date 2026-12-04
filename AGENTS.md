# CardVoz API — Guia de referência para pessoas e agentes de IA

Leia este arquivo inteiro antes de alterar a API. Ele vale para qualquer pessoa do grupo e para qualquer ferramenta (Claude Code, Cursor, Copilot, Codex etc.). O `CLAUDE.md` só aponta para cá. Como rodar, variáveis de ambiente e a lista de rotas estão no [`README.md`](README.md).

O CardVoz é um app de **fichas de estudo (flashcards) para pessoas cegas e com baixa visão**, que estudam com o leitor de tela do aparelho (TalkBack, NVDA). Esta API guarda as contas, os baralhos, as fichas e o histórico de estudo de quem tem conta.

---

## 1. Regras inegociáveis

1. **Cada pessoa só acessa o que é dela.** Toda consulta de baralho, ficha ou sessão filtra por `UserId` da pessoa logada (`User.GetUserId()`). Recurso de outra pessoa responde **404**, nunca 403 (não revela que existe).
2. **Todas as rotas exigem login** (`[Authorize]`), exceto as de `/api/auth` (menos `/me`). Rotas de admin usam `[AdminOnly]`, que confere `IsAdmin` no banco a cada chamada.
3. **A API não cria nem altera tabelas.** O esquema mora no `cardvoz-db`. Mudança de tabela ou coluna começa lá, numa migration nova, e o modelo do Entity Framework daqui precisa bater com ela (nomes em PascalCase: `"Decks"`, `"Cards"`, `"StudySessions"`, `"StudyReviews"`, `"Users"`, `"RefreshTokens"`).
4. **Todos os IDs são UUID v4.** Nada de IDs numéricos ou sequenciais.
5. **Segredos fora do repositório.** `JWT_SIGNING_KEY`, `GOOGLE_CLIENT_SECRET` e a conexão do banco ficam no `.env` (local) e nas variáveis do Render. Nunca registre token, senha ou hash em log ou em mensagem de erro.
6. **Commits sem atribuição a IA.** Sem `Co-Authored-By`, "Generated with…" ou menção a IA em commits e PRs.
7. **Push na `main` publica em produção** (GitHub Actions → Render, a partir de `gvtenberg/cardvoz-api`). Nunca faça push direto na `main`: trabalhe numa branch e abra PR (seção 6); o build da imagem Docker precisa passar.

---

## 2. O sistema (4 repositórios)

| Repositório | Papel | Hospedagem |
|---|---|---|
| `cardvoz` | Site Next.js estático. Funciona sem conta (dados no aparelho); com conta, envia as mudanças para esta API por uma fila | Render — Static Site |
| **`cardvoz-api`** (este) | API REST em C# (.NET 9) | Render — Web Service (Docker) |
| `cardvoz-db` | Esquema do banco, como migrations do Supabase CLI | Supabase (PostgreSQL) |
| `cardvoz-admin` | Painel da equipe: usuários e baralhos compartilhados (`/api/admin/*`) | Render — Static Site |

- O site libera o domínio na API por `CORS_ALLOWED_ORIGINS` (sem barra no final).
- **Ordem de publicação** de mudança que mexe em tabela: migration no `cardvoz-db` → API → site. O site chama rotas que precisam existir.
- Desde a 0.11.0 o site não tem mais "caminho antigo": erro de uma rota é erro de verdade. Rota ou campo novo precisa estar publicado na API antes do site que o usa (campo a mais no pedido a API antiga ignora).

---

## 3. Arquitetura

```
Auth/          JWT, Google, limite por IP (RateLimitPolicies), [AdminOnly], GetUserId()
Controllers/   Rotas REST finas: validam a entrada e chamam o serviço
DTOs/          Request/Response por assunto (Auth, Decks, Cards, StudySessions, Admin)
Models/        Entidades do EF Core
Data/          CardVozDbContext (mapeamento fluente) e conexão com o Supabase
Services/      Regras de negócio, cada uma com interface (IDeckService...)
Program.cs     Injeção de dependências, autenticação, CORS, limites e Swagger
```

- Controller não acessa o `DbContext`: chama o serviço.
- DTOs saem em camelCase no JSON; o site espelha esses nomes em `src/lib/api.ts`. Renomear campo quebra o site: combine antes.
- Comentários `/// <summary>` em português, explicando o porquê.

---

## 4. Login e sessão

- Token de acesso JWT de 15 minutos (HS256, algoritmo fixo) e token de renovação de 30 dias, aleatório (256 bits), guardado só como hash SHA-256.
- A renovação troca o token (rotação). Token já trocado reapresentado depois de 30 segundos é tratado como roubo e encerra todas as sessões da pessoa. Dentro dos 30 segundos ele renova de novo, se o substituto ainda não foi usado nem revogado: é a resposta que não chegou (página recarregada no meio do pedido). Só token **trocado** conta como roubo: o revogado por logout, senha nova ou pela própria limpeza responde 401 e não derruba mais nada (senão cada aparelho com sessão antiga encerrava a sessão nova do outro). O site garante uma renovação por vez, inclusive entre abas.
- Toda escrita que a fila do site pode repetir aceita o id gerado no aparelho e responde 200 com o que já foi salvo: `/decks/import`, `/study-sessions/complete` e, desde dez/2026, `POST /cards`. Rota de escrita nova que entre na fila segue a mesma regra.
- Erro de campo acrescentado no controller sai com `ValidationProblem(ModelState)`, nunca `BadRequest(ModelState)`: o site só lê `errors.Campo`.
- Senha com hash PBKDF2-SHA512 (100 mil iterações, com salt). 5 erros seguidos bloqueiam por 15 minutos.
- **Só junte contas com o e-mail confirmado:** entrar com o Google num e-mail que tem conta com senha liga o Google a ela quando o e-mail já foi confirmado (`EmailConfirmedAt`); sem confirmar, responde 409. Juntar sem confirmar deixaria quem cadastrou o e-mail de outra pessoa entrar na conta dela.
- **Duas gravações ao mesmo tempo:** estudo (`/complete` e `/review`) trava o baralho, e criar, importar, renomear e copiar travam os baralhos da pessoa (`Data/DbLocks.cs`, `pg_advisory_xact_lock` dentro de uma transação). Sem isso, dois aparelhos enviando juntos perdiam acertos e erros, e o mesmo pedido repetido dava 500 em vez de 200. A renovação de sessão revoga o token antigo e cria o novo na mesma transação.
- Limite por IP: 10/min em login e cadastro com senha; 60/min em Google, renovação e logout (rede da escola divide o mesmo IP).

---

## 5. Fluxo de trabalho

```bash
dotnet restore
dotnet build
dotnet run          # http://localhost:5000/swagger
docker build -t cardvoz-api .   # o mesmo build do GitHub Actions
```

- **Antes de concluir:** `dotnet build` sem erros, rota conferida no Swagger (com e sem login, e com recurso de outra pessoa → 404) e `docker build` passando.
- **Commits:** Conventional Commits em português (`feat:`, `fix:`, `docs:`, `refactor:`), sem atribuição a IA.
- **Documentação em toda mudança:** atualize o `README.md` (rotas, variáveis, erros) e este arquivo. Rota nova que o site vai usar precisa da seção "Como o frontend deve usar" atualizada.
- **Tarefas de outras pessoas** chegam descritas em `docs/tarefas/`. Ao concluir uma, apague o "A fazer" do README e diga no PR.

---

## 6. Combinados da equipe

Estas regras vieram de conversas da equipe com assistentes de IA e valem para todo mundo, use ou não uma ferramenta de IA. O `AGENTS.md` do `cardvoz` tem a mesma seção, adaptada ao site.

- **Português do Brasil** em respostas, comentários, commits, PRs e documentação. Quando a pessoa disser que entendeu, siga para o próximo passo sem repetir a explicação.
- **Quem usa o CardVoz:** a cliente é cega e estuda com o TalkBack; o público inclui pessoas com baixa visão. Mensagens de erro da API podem aparecer na tela e ser lidas pelo leitor de tela: escreva em português, curtas e dizendo o que fazer.
- **Trabalho dividido:** este repositório tem dono no grupo (`fiuzaheitor`, repositório `upstream`). Mudança de código aqui só depois de combinar com ele; quem precisa de algo descreve a tarefa em `docs/tarefas/` e abre PR para ele. Correções só de documentação podem ir direto em PR.
- **Fluxo de branch e PR (vale para pessoas e para qualquer agente de IA):**
  - **Nunca faça push direto na `main`.** Commits numa branch (`feat/...`, `fix/...`, `docs/...`), push para o repositório de publicação e PR para a `main` dele. Quem faz o merge é uma pessoa da equipe, pelo PR.
  - **Repositórios de publicação (nov/2026):** site `gvtenberg/cardvoz` e API `gvtenberg/cardvoz-api` (o merge na `main` publica no Render); banco `gvtenberg/cardvoz-db` (a migration vai ao Supabase com `npx supabase db push --remote`, antes do merge da API que a usa); painel `gvtenberg/cardvoz-admin` (fork do `fiuzaheitor/cardvoz-admin`, criado em nov/2026 para publicar no Render). Os repositórios `fiuzaheitor/cardvoz-api` e `fiuzaheitor/cardvoz-db` são os originais: não abra PR neles sem combinar com o dono. Ao abrir PR a partir de um fork, confira o **base repository**: o GitHub sugere o original.
  - **Mudança que depende de outra:** um PR por repositório, na ordem **banco → API → site → painel**, e cada PR diz do que depende.
  - **Ao terminar** (resposta de um agente de IA, mensagem no grupo ou descrição do PR), informe sempre, no mesmo formato: (1) o que foi enviado, com repositório e branch; (2) os links dos PRs, numerados na ordem de merge; (3) o que cada merge publica; (4) o que precisa ser configurado ou feito à mão (migration, variáveis de ambiente, Google Cloud, Render). Sem a ferramenta `gh`, o link do PR é `https://github.com/<dono>/<repo>/compare/main...<branch>?expand=1` (dá para preencher `&title=` e `&body=`). A pessoa não deve precisar perguntar o que foi feito.
- **Problemas** viram issue no GitHub do repositório certo. O commit que corrige cita a issue (`Closes #10`), e ela fecha sozinha quando o PR entra na `main`.
- **Pedidos da cliente em andamento:** em nov/2026, o idioma das fichas ([`docs/tarefas/idioma-das-fichas.md`](docs/tarefas/idioma-das-fichas.md)) e a revisão espaçada ([`docs/tarefas/revisao-espacada.md`](docs/tarefas/revisao-espacada.md)) foram implementados na branch `feat/revisao-espacada`. Antes, as rotas da parte 4 ([`docs/tarefas/parte-4-menos-chamadas.md`](docs/tarefas/parte-4-menos-chamadas.md)) e os acertos e erros das fichas ([`docs/tarefas/estatisticas-das-fichas.md`](docs/tarefas/estatisticas-das-fichas.md)) foram implementados na branch `feat/estatisticas-das-fichas`, aguardando a revisão do dono.
- **Nov/2026 (branch `feat/revisao-espacada`):** revisão espaçada ([`docs/tarefas/revisao-espacada.md`](docs/tarefas/revisao-espacada.md)), idioma das fichas, `GET /api/health` com a Action "Manter ativo", e "Esqueci minha senha", baixar os dados e excluir a conta ([`docs/tarefas/conta-e-senha.md`](docs/tarefas/conta-e-senha.md)). A tabela de intervalos da revisão existe também no site (`src/lib/studyStats.ts`): mude as duas juntas.
- **Nov/2026 (branch `feat/revisao-tipo-anki`):** a revisão espaçada deixou a caixa de Leitner e passou a seguir o Anki (intervalo × facilidade; regra completa em [`docs/tarefas/revisao-espacada.md`](docs/tarefas/revisao-espacada.md)). A conta fica em `Card.RecordAnswer` e, igual, no site (`src/lib/studyStats.ts`), com os mesmos casos de teste nos dois: mude os dois juntos. Depende da migration `20261116000000_revisao_tipo_anki.sql`.
- **Acertos e erros:** a soma de uma resposta na ficha fica em `Card.RecordAnswer` (só troca a "última resposta" se a nova for mais recente); use-o em toda rota que registra resposta. Rotas que aceitam o mesmo pedido duas vezes recebem um `id` do aparelho e devolvem `CreateOutcome` (`Created` 201, `Existing` 200, `Conflict` 409).

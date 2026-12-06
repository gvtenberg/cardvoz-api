# Revisão geral (dez/2026)

Auditoria da API, do banco, do site e do painel pedida pelo dono do repositório. O modelo do Entity Framework e as migrations batem (colunas, tipos, índices, chaves e RLS); nenhuma rota deixa uma conta ler ou alterar recurso de outra. As correções abaixo são de funcionamento, conferidas com a API rodando e cobertas por testes (`RefreshTokenTests.cs`, `RevisaoGeralTests.cs`, `CardTests.cs`).

## O que mudou

1. **Sessões que se derrubavam em cadeia** (`AuthService.RefreshAsync`). Um token revogado por "encerrar todas as sessões" (senha nova, suspeita de roubo), reapresentado depois, contava como roubo de novo e encerrava a sessão recém-criada em outro aparelho; o outro aparelho fazia o mesmo de volta, sem fim. Agora só o token **trocado** e reapresentado conta como roubo.
2. **Resposta da renovação que não chegou** (página recarregada ou internet que caiu no meio do pedido): a tentativa seguinte, com o token antigo, deslogava a pessoa. Dentro de 30 segundos da troca, e enquanto o token novo não tiver sido usado nem revogado, o antigo renova a sessão de novo.
3. **Ficha duplicada no reenvio** (`POST /api/cards`): aceita `id` do aparelho e responde 200 com a ficha já criada. Era a única escrita da fila do site que não podia ser repetida.
4. **Caractere NUL dava 500** e travava a fila do site: é tirado de todo texto recebido (`DTOs/NoNulStringConverter.cs`).
5. **Erro 500 sem CORS**: o navegador bloqueava a resposta e o site mostrava "Confira sua internet". Agora há `UseExceptionHandler` depois do CORS, com mensagem em JSON.
6. **"Senha incorreta." de excluir conta não chegava ao campo**: `BadRequest(ModelState)` devolvia `{ "Password": [...] }`, fora do formato `errors` que o site lê. Trocado por `ValidationProblem`.
7. **E-mail sem tempo limite**: servidor SMTP lento segurava o cadastro. Limite de 15 segundos; se a confirmação não sair, o código criado é apagado e o reenvio responde 503 (antes, a segunda tentativa respondia "Já enviamos um link" sem nada ter sido enviado).
8. **Nome da conta fora do e-mail de confirmação**: o cadastro é aberto, e o nome era um texto livre enviado pelo remetente do CardVoz ao e-mail de outra pessoa.
9. **Revisão espaçada**: ficha com acerto e sem `NextReviewAt` (respondida por uma API anterior) vence 1 dia depois da última resposta, como o site assume. Era a única diferença entre `Card.RecordAnswer` e `studyStats.ts`.
10. **Painel**: `GET /api/admin/users` devolve `emailConfirmed`.

## O que ficou para decidir ou conferir

- **Junção de contas** (`LoginWithGoogleAsync`): se alguém cadastra o e-mail de outra pessoa e ela abre o link de confirmação, o Google dela é ligado a uma conta cuja senha é de quem cadastrou. Opções: exigir login para confirmar o e-mail, ou, ao ligar o Google, apagar a senha e encerrar as sessões anteriores (a pessoa recria a senha por "Esqueci minha senha"). É decisão da equipe.
- **Limite por IP no Render** (`ForwardedHeadersOptions`): com `ForwardLimit` 1, se o Render mandar mais de um endereço em `X-Forwarded-For`, o limite de 10 por minuto conta o IP do proxy e vira um balde quase global. Registrar o cabeçalho uma vez em produção e ajustar.
- **Teto por conta** nas rotas de dados (`/decks/import`, `/cards`): hoje não há; uma conta pode encher o banco do plano gratuito.
- **Rotas sem cliente**: `study-sessions/start`, `review`, `finish`, `history`, `GET /decks`, `categories`, `POST /decks`, `{id}/cards` e `cards/batch` não são chamadas pelo site nem pelo painel.

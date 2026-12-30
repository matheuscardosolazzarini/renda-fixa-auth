# Spec de execução — A1: serviço de login

Status: aprovada (24/12/2026)

Revisada pelo `revisor-seguranca` (nenhum bloqueante, 5 importantes) e pelo `revisor-arquitetura` (3 bloqueantes, 9
importantes), que a aprovou na segunda leitura. Os achados bloqueantes e importantes foram incorporados. O mínimo de 15
caracteres e a lista de senhas comuns entraram com a aprovação.

Documento de execução para agente. Objetivo: entregar cadastro, login, renovação, saída e chave pública, prontos para a
`renda-fixa-api` e o front usarem. A fonte é a [ESPECIFICACAO](ESPECIFICACAO.md) (RN-01 a RN-20) e a seção A1 do
[ROADMAP](ROADMAP.md). "Como na API" quer dizer: abra o arquivo indicado em `../renda-fixa-api` e siga o padrão dele.

## Contexto

Linha de base em 24/12/2026: repositório sem commit, pastas de `src/` e `tests/` vazias, zero testes. As portas 8081 e
5433 estão livres; 8080, 5432 e 8090 são das stacks `renda-fixa-api` e `rende`, que não podem ser tocadas. A máquina só
tinha o SDK 8; o SDK do .NET 10 (10.0.405) foi instalado antes do P1. O Docker precisa estar no ar para os testes de
Infrastructure e de Api.

### Medições

Feitas em 24/12/2026 num protótipo descartável, fora do repositório, com o SDK 10.0.405, os pacotes desta spec e o
PostgreSQL 16. Valem como fato, sem refazer:

| O que foi medido | Resultado | Decisão |
|---|---|---|
| 20 chamadas simultâneas a `UserManager.AccessFailedAsync` | 16 falharam com `ConcurrencyFailure` e não contaram | D-5 |
| 20 erros simultâneos contados com `UPDATE ... RETURNING` | 4 contaram, 1 bloqueou, 15 não alteraram nada; o retorno distingue os três casos | D-5 |
| 20 trocas simultâneas do mesmo token com `SELECT ... FOR UPDATE` e o índice único parcial | 1 trocou, 19 viram o token já trocado, 1 token válido no banco | D-8 |
| As mesmas trocas sem `ValueGeneratedNever()` no `Id` | as 20 falham: o EF toma o token novo por linha existente e emite `UPDATE` | D-8 |
| As mesmas trocas sem o `FOR UPDATE` | 17 terminam em erro `23505`, e ainda assim sobra 1 token válido: contar os válidos não prova a regra | D-8, Testes |
| 8 cadastros simultâneos com o mesmo e-mail | 1 conta | D-3 |
| Conferência de hash no notebook: 100.000 e 220.000 iterações | 89 ms e 209 ms | D-4 |
| Assinatura ES256 com `JsonWebTokenHandler` e validação só com o JWKS | válida, com exatamente as claims da RN-06 | D-6 |
| Cookie `Secure` com prefixo `__Secure-` em `http://localhost` e `http://127.0.0.1` | aceito e devolvido no Chromium e no Firefox; Safari não testado | D-9 |
| `xunit.v3` 4 com `dotnet test` no SDK 10 | falha; `xunit.v3.mtp-off` passa e gera a cobertura | Pacotes |
| `dotnet ef migrations bundle` sem connection string, ou sem `RuntimeIdentifiers` com restauração travada | falha nos dois casos | Compose |
| Validador da biblioteca no segundo exato do `exp` | ainda aceita; recusa 1 segundo depois | Testes |

## Fora de escopo

O que está em "Fora do escopo" da ESPECIFICACAO e nas pendências do ROADMAP. Em especial: nada em `../renda-fixa-api`
nem em `../renda-fixa-web`, nenhum código de login com Google, nenhuma rota que exija token de acesso, nenhuma rotina de
limpeza e nenhuma troca programada de chave.

## Regras

As da ESPECIFICACAO, sem mudança. A seção [Testes](#testes) liga cada uma ao teste que a cobre.

## Decisões de segurança

**D-1. Senha: tamanho e conteúdo (RN-02).**

- Conte com `EnumerateRunes()`, não com `Length`, que conta um emoji como dois. O `RequiredLength` do Identity fica em
  15 como segunda trava, com todas as exigências de composição desligadas e `RequiredUniqueChars` em 1.
- A senha vai para o hash como chegou. O NIST sugere normalizar o Unicode (NFC) e o ASVS 6.2.8 manda conferir a senha
  exatamente como recebida: vale o ASVS. Uma senha com acento digitada em sistemas que compõem o acento de formas
  diferentes pode não bater, o que é raro em teclado comum.
- `PasswordRules` recebe a senha e o `EmailAddress` e responde com o primeiro problema, nesta ordem: não informada,
  curta, longa, igual ao e-mail, comum. É chamada por `Register` e `EnsureDemoUser`, nunca por `Login`. Com o e-mail
  malformado, a comparação com ele não roda: o pedido já é recusado por ele.
- As comparações com o e-mail e com a lista usam a senha inteira e `StringComparer.OrdinalIgnoreCase`. Não procure
  trechos nem troque letras parecidas: o NIST manda comparar a senha inteira.
- Fontes: [NIST SP 800-63B-4](https://pages.nist.gov/800-63-4/sp800-63b.html#passwordver) (mínimo de 15 quando a senha é
  o único fator, ponto de código, sem regra de composição, máximo de pelo menos 64, lista de bloqueio) e
  [ASVS 5.0, V6.2](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x15-V6-Authentication.md) (6.2.4: comparar com pelo
  menos as 3.000 senhas mais comuns que cabem na política).

Lista de senhas comuns, em `src/Rende.Auth.Application/Passwords/common-passwords.txt`, como recurso embutido:

- Fonte: `Passwords/Common-Credentials/Pwdb_top-1000000.txt` do
  [SecLists](https://github.com/danielmiessler/SecLists/tree/d3d6b5508b08e469e2e59560e6251b9f0fbf10f3/Passwords/Common-Credentials),
  no commit `d3d6b5508b08e469e2e59560e6251b9f0fbf10f3`. SHA-256 do arquivo:
  `e9a88f67aafe65496682dc374559ee714e978bee50314767494c3e37a18c9fc8`. É o milhão de senhas mais usadas do
  [Pwdb-Public](https://github.com/ignis-sec/Pwdb-Public), em ordem de frequência.
- Por que não a `xato-net-10-million`, mais conhecida: as senhas longas dela acabam num bloco empatado em ordem
  alfabética. As 3.000 primeiras teriam cerca de mil textos raros começados em `z`, e faltaria `iloveyouiloveyou`.
- Licença: MIT nos dois repositórios, "Copyright (c) 2018 Daniel Miessler" e "Copyright (c) 2020 Ata Hakçıl". Ela
  permite redistribuir e exige manter o aviso: os dois avisos com o texto da licença, a fonte e o modo de gerar vão no
  começo do próprio arquivo, em linhas com `#`, que a leitura ignora. Nenhuma senha da lista começa com `#`.
- Geração, na ordem da fonte: ficam as linhas ASCII de 15 a 128 caracteres; passam a minúsculas; saem as repetidas;
  ficam as 3.000 primeiras, uma por linha, com quebra `LF`.
- Saem também as linhas que parecem dado pessoal, porque este repositório é público: com `@`, no formato
  `nome.sobrenome` ou `nome_sobrenome`, e com 10 ou mais dígitos seguidos junto de letras, que podem ser telefone, salvo
  sequências como `1234567890`. O filtro reduz esses dados, mas não garante que não sobre nenhum. O comando, com o GNU
  awk:

  ```bash
  LC_ALL=C awk '{ k = tolower($0) }
    length(k) < 15 || length(k) > 128 || k ~ /[^ -~]/ || k ~ /@/ { next }
    k ~ /^[a-z]+([._][a-z]+)+[._]?[0-9]*$/ { next }
    k ~ /[a-z]/ && k ~ /[0-9]{10}/ && k !~ /1234567890|0123456789|0987654321/ { next }
    !seen[k]++ { print k; if (++n == 3000) exit }' fonte.txt
  ```

- Conferência: `grep -v '^#' common-passwords.txt | sha256sum` dá
  `4e774b5198f215924a02b7f4443fe49469e927c3518b5c6e44ed4d3776ccf6e9` (medido). A senha de demonstração não está na
  lista.
- A lista é lida na partida. Recurso ausente, vazio ou só com linhas `#` encerra o serviço com código 1: nunca vira uma
  lista vazia que deixa tudo passar.

**D-2. E-mail (RN-01).** Um tipo `EmailAddress` na Application, com `TryCreate`, usado no cadastro, no login e no
usuário de demonstração. Só ASCII visível, por dois motivos: letras parecidas de outros alfabetos criariam contas que se
confundem, e um caractere nulo faria o PostgreSQL recusar a consulta com erro 500. No login, um e-mail malformado recebe
400, porque o formato não depende de a conta existir. O `AllowedUserNameCharacters` do Identity fica vazio: o padrão
dele recusa endereços válidos com apóstrofo.

**D-3. Conta única.** O índice de e-mail do Identity não é único. A configuração cria um índice único em
`NORMALIZED_EMAIL`, além do `RequireUniqueEmail`. `DuplicateEmail`, `DuplicateUserName` e a violação de unicidade do
banco (`23505`) viram a mesma resposta 409. O `UserName` recebe o e-mail.

**D-4. Hash.** O do Identity, PBKDF2 com HMAC-SHA512, com `PasswordHasherOptions.IterationCount` em **220.000**, em
constante. O padrão do Identity 10 é 100.000. Fonte: [OWASP Password
Storage](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html#pbkdf2), conferida em
24/12/2026. A mesma página põe o Argon2id em primeiro lugar; o PBKDF2 fica porque é o hasher do Identity, e o Argon2id
exigiria um pacote de terceiros para guardar senha. Ao mudar esse número numa fase futura, as contas antigas precisam
ter o hash refeito no login, ou o tempo delas passa a diferir do da conta inexistente.

**D-5. Login com o mesmo trabalho e bloqueio atômico (RN-04, RN-05).** Em `IdentityAccountService.AuthenticateAsync`:

1. Busca a conta pelo e-mail normalizado.
2. Confere a senha **sempre**, com `IPasswordHasher.VerifyHashedPassword`: contra o hash da conta ou, se ela não existe
   ou não tem senha, contra um hash falso. O hash falso é gerado na partida, com o mesmo hasher e uma senha aleatória
   descartada. Não use `CheckPasswordAsync`: ele responde sem conferir hash quando falta conta ou senha.
3. Executa **um** comando de gravação, e só um:
   - se a senha confere, um `UPDATE` zera a contagem **se** a conta não está bloqueada. Zero linhas é recusa e termina
     aqui, sem o outro comando: um comando a mais denunciaria, pelo tempo, a senha certa de uma conta bloqueada. A
     condição também barra a senha certa que chega junto com o quinto erro;
   - se não confere, ou se a conta não existe ou não tem senha, um `UPDATE` soma um erro se a conta não está bloqueada,
     e no quinto grava o fim do bloqueio e zera a contagem.
     Nos outros erros, grava o fim do bloqueio como nulo: a data de um bloqueio já vencido faria o log acusar um bloqueio
     que não houve. Para conta inexistente, roda com um id que não existe.

O primeiro é `ExecuteUpdateAsync`. O segundo é SQL parametrizado com `RETURNING "LOCKOUT_END"`, por `Database.SqlQuery`:
sem linha, com nulo ou com data é o que diz ao log se a tentativa não contou, contou ou bloqueou. O motivo da recusa é
registrado aqui, porque a interface só devolve `null`. A hora vem do `TimeProvider`. **Não use
`AccessFailedAsync` nem `IsLockedOutAsync`**: o primeiro perde erros simultâneos (medido), e os dois leem o relógio do
sistema.

- Cinco erros e 5 minutos são o padrão do Identity
  ([LockoutOptions](https://learn.microsoft.com/dotnet/api/microsoft.aspnetcore.identity.lockoutoptions)). O prazo curto
  limita o estrago de quem erra de propósito para trancar a conta de outra pessoa, como pede o [OWASP
  Authentication](https://cheatsheetseries.owasp.org/cheatsheets/Authentication_Cheat_Sheet.html#account-lockout).
- O texto do 401 é o mesmo para todos e já avisa que várias tentativas bloqueiam a entrada por alguns minutos.

**D-6. Token de acesso (RN-06).** `JsonWebTokenHandler`, com `SetDefaultTimesOnTokenCreation = false`, para não sair
`nbf`, e `TokenType` igual a `at+jwt`, para que outro tipo de token futuro, assinado com a mesma chave, não passe por
token de acesso. `iat` e `exp` em segundos inteiros; `expiresAt` na resposta é igual ao `exp`. `jti` é um `Guid`, que
identifica e não é segredo. `iss` é `rende-auth` e `aud` é `rende-api`, em `Jwt:Issuer` e `Jwt:Audience` do
`appsettings.json`; vazios, impedem a partida. Fontes: [RFC 7519](https://www.rfc-editor.org/rfc/rfc7519), [RFC
8725](https://www.rfc-editor.org/rfc/rfc8725) (algoritmo fixo, `iss` e `aud` conferidos, tipo explícito).

**D-7. Chave de assinatura (RN-07, RN-17).**

- PEM lido com `ECDsa.ImportFromPem`. Só chave **privada** e curva P-256: chave pública, RSA, outra curva, arquivo
  vazio, PEM quebrado e arquivo sem permissão de leitura impedem a partida, cada um sem repetir o conteúdo e sem pilha.
- `kid` é o thumbprint da [RFC 7638](https://www.rfc-editor.org/rfc/rfc7638), com `ComputeJwkThumbprint`.
- O JWKS é montado campo a campo, a partir de `ExportParameters(includePrivateParameters: false)`. Nunca serialize um
  `JsonWebKey` da biblioteca, que tem campos privados.
- Geração: só com `SigningKey:GenerateIfMissing` igual a `true` e só se o arquivo não existe. Grava num arquivo
  temporário na mesma pasta, com nome aleatório, criado já com permissão `0600` (`FileMode.CreateNew` e
  `UnixCreateMode`, este só fora do Windows), e o move para o nome final sem sobrescrever. O temporário é apagado se
  algo falhar. Se outra instância chegou antes, usa a chave dela.
- Avisos no log (`Warning`): geração automática ligada, com o `kid`; e, fora do Windows, arquivo que outros usuários
  podem ler.
- A pasta não pode se chamar `Keys` no código: o `.gitignore` ignora `keys/`, e no Windows a comparação não diferencia
  maiúsculas.

**D-8. Sessão e troca atômica (RN-08 a RN-11).** O token é `RandomNumberGenerator.GetBytes(32)` em base64url. O banco
guarda o SHA-256 dele, que basta porque o valor já tem 256 bits de acaso.

As regras ficam no domínio, e a atomicidade, no repositório:

```csharp
public sealed class Session : BaseEntity
{
    public static Session Start(Guid userId, byte[] tokenHash, DateTimeOffset now);
    public DateTimeOffset ExpiresAt { get; }   // o menor entre último uso + 7 dias e início + 30 dias
    public TokenExchange Exchange(byte[] presentedHash, byte[] newHash, DateTimeOffset now);
    public void Revoke(DateTimeOffset now);    // repetir não muda nada
}

public enum TokenExchange { SessionEnded, Reused, JustExchanged, Exchanged }   // o valor 0 é uma recusa

public interface ISessionRepository
{
    Task AddAsync(Session session);
    // null: nenhuma sessão tem esse token
    Task<TResult?> ChangeByTokenAsync<TResult>(byte[] tokenHash, Func<Session, TResult> change) where TResult : class;
}
```

O `where TResult : class` é obrigatório: com um enum, o `null` de "token desconhecido" viraria o primeiro valor dele. O
`Refresh` devolve um record com o resultado, o `UserId` e o `ExpiresAt`; o `Logout` e o login, um com o `UserId`.

`ChangeByTokenAsync` é o único caminho para mudar uma sessão. Numa transação:

1. acha o id da sessão pelo hash, numa consulta sem rastreamento;
2. trava a linha com `SELECT ... FROM "SESSIONS" WHERE "ID" = ... FOR UPDATE`;
3. **só depois da trava** carrega o token apresentado, para enxergar a troca de quem passou antes;
4. roda `change`, grava e confirma, também quando o resultado é recusa: a revogação da RN-10 precisa ficar gravada.

Ordem das perguntas em `Exchange`: sessão revogada ou vencida (`SessionEnded`); token já trocado há até 10 segundos
(`JustExchanged`); trocado há mais tempo (`Reused`, e revoga); senão, troca. A hora é lida dentro de `change`, depois da
trava. Uma diferença negativa, por ajuste do relógio, conta como "há pouco".

O `Id` de `Session` e de `RefreshToken` é mapeado com `ValueGeneratedNever()`: ele nasce no construtor, e sem isso toda
troca falha (medido).

Segunda trava, no banco: índice único em `REFRESH_TOKENS (SESSION_ID)` só para as linhas com `EXCHANGED_AT` nulo. Mesmo
com um erro no código, uma sessão nunca tem dois tokens válidos.

- 30 dias é o teto do [NIST SP 800-63B-4](https://pages.nist.gov/800-63-4/sp800-63b.html) para um fator só (AAL1). Os 7
  dias sem uso passam das faixas da OWASP para aplicações de baixo risco, de 15 a 30 minutos. O motivo: o Rende é um app
  de consulta pessoal, e pedir a senha a cada visita levaria a senhas mais fracas. A troca a cada uso compensa em parte.
- Troca e revogação no reuso: [RFC 9700, 4.14.2](https://www.rfc-editor.org/rfc/rfc9700#section-4.14.2).

Um login ou cadastro que dá certo revoga antes a sessão do cookie recebido, pelo mesmo `ChangeByTokenAsync`, e só depois
cria a nova. Sem isso, quem tivesse copiado o cookie antigo continuaria dentro até o teto de 30 dias, porque o navegador
da dona nunca mais o apresentaria e o reuso não seria notado. Fonte: [ASVS 5.0,
7.2.4](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x16-V7-Session-Management.md).

**D-9. Cookie (RN-12).** Nome `__Secure-rende-refresh`: com o prefixo, o navegador recusa o cookie sem `Secure`, e uma
página em `http` não consegue plantar um, salvo em `localhost`. O prefixo `__Host-`, mais forte, exigiria `Path=/`.
`Max-Age` é o tempo até `ExpiresAt`. Fonte: [OWASP Session
Management](https://cheatsheetseries.owasp.org/cheatsheets/Session_Management_Cheat_Sheet.html).

O valor do token não pode ir para o corpo por engano. O caso de uso devolve um tipo com a parte pública e a do cookie, e
o controller monta a resposta só com a pública (`ApiResponse<T>.Map`). O tipo que vira JSON não tem o campo.

**D-10. Pedido de outro site (RN-13).** Um filtro nas ações `refresh` e `logout`, que roda antes do caso de uso. `login`
e `register` não precisam dele: só aceitam `application/json`, que um site alheio só envia com permissão de CORS, e o
serviço não configura CORS. Fonte: [OWASP
CSRF](https://cheatsheetseries.owasp.org/cheatsheets/Cross-Site_Request_Forgery_Prevention_Cheat_Sheet.html#fetch-metadata-headers).

**D-11. Limite de pedidos (RN-14).** O `RateLimiter` do ASP.NET Core, janela fixa de 1 minuto, partição por IP, como na
API (`Program.cs`). Um `GlobalLimiter` para o total e uma política por ação, com `[EnableRateLimiting]`, para login e
cadastro. Cada política tem o próprio `OnRejected`, com o texto dela; o do limite total é o do limitador global. O texto
nunca depende do caminho escrito na URL. `KnownNetworks` está obsoleto no .NET 10: use `KnownIPNetworks`. `ForwardLimit`
é 1. Um login custa cerca de 0,2 s de CPU: 10 por minuto limitam um IP a 2 s de CPU por minuto.

**D-12. Log (RN-20).** Bloqueio, reuso de token e partida com `DemoUser` em `Warning`; o resto, em `Information`.
`EnableSensitiveDataLogging` e `Include Error Detail` nunca são ligados: o segundo poria o e-mail duplicado na exceção
do Npgsql.

## Desenho

### Camadas

| Projeto | Conteúdo |
|---|---|
| Domain | `Session`, `RefreshToken`, `SessionRules` (7 dias, 30 dias, 10 segundos), `TokenExchange`, `BaseEntity` e `DomainException` como na API |
| Application | `ApiResponse<T>` como na API, mais `Map`; `EmailAddress`, `PasswordRules` e a lista de senhas comuns embutida, `RefreshTokenSecret` (gera e calcula o hash); interfaces `IAccountService`, `ISessionRepository`, `IAccessTokenIssuer` e `IPublicKeySource`; casos de uso `Register`, `Login`, `Refresh`, `Logout` e `EnsureDemoUser` |
| Infrastructure | `AuthDbContext`, `AuthUser` e `IdentityAccountService` (`Identity/`), `SigningKey` e `AccessTokenIssuer` (`Security/`), `SessionRepository`, configurações e migração |
| Api | `AuthController`, `JwksController`, cookie, filtro, middlewares e `Program.cs` |

```csharp
public sealed record Account(Guid Id, string Email);

public interface IAccountService
{
    Task<Account?> CreateAsync(EmailAddress email, string password);        // null: o e-mail já tem conta
    Task<Account?> AuthenticateAsync(EmailAddress email, string password);  // null: qualquer recusa da RN-04
    Task<Account?> FindAsync(Guid id);
}
```

Nenhuma dessas interfaces recebe o `CancellationToken` do pedido: todas participam de escrita, e parar no meio deixaria
o cliente sem saber se gravou.

No cadastro, a conta e a sessão são gravadas em passos separados. Se o banco cair entre os dois, a pessoa recebe 500, a
conta existe e ela entra com a senha que acabou de escolher.

### Banco

`IdentityUserContext<AuthUser, Guid>`, a versão sem papéis. As tabelas de claims e de tokens do Identity são retiradas
do modelo com `Ignore`: nada as usa. Nomes em SNAKE_CASE, inclusive as colunas do Identity.

| Tabela | Colunas próprias |
|---|---|
| `USERS` | as do `IdentityUser<Guid>`, com `PASSWORD_HASH` anulável |
| `USER_LOGINS` | as do Identity; vazia na A1 |
| `SESSIONS` | `ID`, `USER_ID` (chave estrangeira, com exclusão em cascata), `STARTED_AT`, `LAST_USED_AT`, `REVOKED_AT` |
| `REFRESH_TOKENS` | `ID`, `SESSION_ID` (chave estrangeira, com exclusão em cascata), `TOKEN_HASH` (`bytea`, único), `EXCHANGED_AT` |

### Ordem do pipeline

`UseForwardedHeaders` → `Cache-Control: no-store` em `/api/auth` → `ExceptionHandlingMiddleware` → `UseStatusCodePages`
→ `UseRateLimiter` → controllers. Sem `UseHttpsRedirection`: o TLS termina no proxy, e redirecionar um `POST` já teria
mandado a senha em claro.

`ExceptionHandlingMiddleware`, `StatusCodeMessage`, `InvalidModelStateResponse`, `ErrorDetailLoggingFilter` e
`ReadableContentTypeJsonInputFormatter` seguem os da API. Os três últimos ficam em `Api/Errors`.

### Configuração

| Chave | Padrão | Inválida quando |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | nenhum | ausente, vazia ou que o Npgsql não consegue ler (conferido na Infrastructure: a Api não pode depender do Npgsql) |
| `SigningKey:Path` | nenhum | ausente, ou arquivo que a D-7 recusa |
| `SigningKey:GenerateIfMissing` | `false` | diferente de `true` e `false` |
| `Jwt:Issuer`, `Jwt:Audience` | `rende-auth`, `rende-api` | vazias |
| `Registration:Enabled` | `false` | diferente de `true` e `false` |
| `DemoUser:Email`, `DemoUser:Password` | nenhum | só uma das duas, ou fora da RN-01 e da RN-02, inclusive senha comum ou igual ao e-mail |
| `RateLimiting:LoginsPerMinute` | 10 | não é inteiro positivo |
| `RateLimiting:RegistrationsPerMinute` | 5 | não é inteiro positivo |
| `RateLimiting:RequestsPerMinute` | 120 | não é inteiro positivo |
| `ForwardedHeaders:KnownNetworks` | vazio: só o loopback | CIDR inválido |
| `AllowedHosts` | `localhost;127.0.0.1;[::1];auth` | vazia ou ausente |

Tudo que falta ou está errado segue a RN-18. O EF 10 cria o contexto pela fábrica de design e não executa o `Program.cs`
(medido), então a posição das checagens não afeta a migração.

Para o `dotnet run` e o `dotnet ef` locais, o `appsettings.Development.json` tem a conexão do Compose na porta 5433,
lida também pela fábrica, e não vai para a imagem (`CopyToPublishDirectory="Never"`), como na API. O usuário de
demonstração é criado depois das checagens e antes de aceitar pedidos; se o banco falhar nesse ponto, o serviço sai com
código 1.

### Mensagens

| Situação | Status | Texto | `fields` |
|---|---|---|---|
| Campo não informado | 400 | Informe o e-mail. / Informe a senha. | o campo |
| E-mail malformado | 400 | Confira o e-mail: ele precisa ser parecido com nome@exemplo.com. | `email` |
| Senha curta | 400 | A senha precisa ter pelo menos 15 caracteres. | `password` |
| Senha longa | 400 | A senha pode ter no máximo 128 caracteres. | `password` |
| Senha igual ao e-mail, no cadastro | 400 | A senha não pode ser igual ao e-mail. | `password` |
| Senha comum, no cadastro | 400 | Esta senha é muito comum. Escolha outra. | `password` |
| Cadastro fechado | 403 | O cadastro de novas contas está fechado no momento. | |
| E-mail já cadastrado | 409 | Já existe uma conta com este e-mail. Entre com a sua senha. | `email` |
| Login recusado | 401 | E-mail ou senha incorretos. Depois de várias tentativas seguidas, a entrada fica bloqueada por alguns minutos. | |
| Sessão ausente ou encerrada | 401 | Sua sessão terminou. Entre de novo. | |
| Token trocado há pouco | 409 | Sua sessão acabou de ser renovada em outra aba. Tente de novo. | |
| Pedido de outro site | 403 | Este pedido só pode ser feito pelo próprio Rende. | |
| Limite de login | 429 | Foram muitas tentativas de entrar em pouco tempo. Espere um minuto e tente de novo. | |
| Limite de cadastro | 429 | Foram muitos cadastros em pouco tempo. Espere um minuto e tente de novo. | |
| Limite total | 429 | Foram muitos pedidos em pouco tempo. Espere um minuto e tente de novo. | |

Os erros do framework (404, 405, 408, 413, 415, 500 e JSON ilegível) usam os textos da API.

### Compose e imagens

- Projeto `rende-auth`, com `db` (`127.0.0.1:5433`, volume `db-data`), `migrator` (roda uma vez e sai) e `auth`
  (`127.0.0.1:8081`, volume `signing-key`). O `auth` espera a migração terminar bem.
- Só aqui: `Registration__Enabled=true`, `SigningKey__GenerateIfMissing=true`, `ASPNETCORE_ENVIRONMENT=Development` e o
  usuário `demo@example.com` com a senha `rende-demonstracao`, com um comentário dizendo que os valores são públicos.
  Desligar a configuração não remove a conta já criada: o `EXECUCAO.md` diz como removê-la.
- Bases fixadas por versão e digest, a partir de `sdk:10.0.405`, `aspnet:10.0.16` e `runtime-deps:10.0.16`. A
  GHSA-jhxf-6qff-p2jg, de JSON que consome CPU sem limite, atinge o runtime até a 10.0.15, e login e cadastro leem JSON
  de qualquer um. A API usa a tag `8.0`, que uma máquina com cache antigo não atualiza.
- O `.dockerignore` parte do da API e exclui também `.env`, `*.pem`, `*.key`, `*.p8`, `*.p12` e `keys/`.
- O `migrator` usa `platform: linux/amd64`, porque o bundle é `linux-x64`. Num Mac com ARM ele roda por emulação (não
  testado).
- As imagens rodam com o usuário `app` (UID 1654), que já vem nas bases do .NET 10. A pasta da chave é criada no
  `Dockerfile` com esse dono, para o volume nascer gravável.
- **Diferença em relação à API:** o `Dockerfile.migrator` gera o migration bundle a partir do código, em dois estágios.
  Na API, ele recebe o bundle pronto de um job do pipeline, e o Compose dela não migra sozinho. Aqui, `docker compose
  up` precisa funcionar sem passo manual, e a mesma receita serve ao Compose e ao pipeline. O `release.yml` fica sem o
  job `bundle`, que na API isola a compilação do token de escrita. Aqui ela roda dentro do `docker build`, que não
  recebe o token, e antes do login no GHCR.

### Pipeline

`ci.yml`, `release.yml` e `dependabot.yml` como na API: ações fixadas por SHA, `contents: read` por padrão,
`packages: write` só no job que publica, smoke na imagem baixada do GHCR e trava da `latest`. Diferenças:

- .NET 10. A imagem é `ghcr.io/matheuscardosolazzarini/renda-fixa-auth`, com a tag do SHA e `<sha>-migrator`.
- O smoke usa uma chave criada na hora com `openssl` e montada só para leitura, sem a geração automática: prova o
  caminho de produção. O `openssl` a cria com permissão `0600`, então o dono passa a ser o UID 1654. O cadastro é ligado
  com `Registration__Enabled=true`.
- `scripts/smoke.mjs`, só com módulos do Node: cadastro, login, renovação, token antigo com 409, saída, renovação depois
  da saída com 401 e assinatura conferida com a chave do JWKS. Não imprime token. Serve também de teste do Compose no
  P12.
- Dependabot de `github-actions`, `docker`, `docker-compose` e `nuget`, semanal, com `cooldown` de 7 dias. As imagens
  `dotnet/sdk`, `dotnet/aspnet` e `dotnet/runtime-deps` ficam presas ao major 10. O Dependabot não abre correção de
  segurança para imagem: uma base com vulnerabilidade conhecida é atualizada à mão, sem esperar o ciclo semanal.
- No `nuget`, que a API não tem, um grupo só com todos os pacotes. Os que acompanham o .NET ficam no major 10, com
  `ignore` de `version-update:semver-major`: `Microsoft.AspNetCore.*`, `Microsoft.EntityFrameworkCore.*`,
  `Microsoft.Extensions.*`, `Microsoft.Bcl.Cryptography`, `Npgsql.EntityFrameworkCore.PostgreSQL` e `dotnet-ef`. O PR
  dele pode falhar no `--locked-mode`: a causa e a correção estão no
  [ROADMAP](ROADMAP.md#limitação-conhecida-dependabot-e-packageslockjson).

## Pacotes autorizados

Versões estáveis conferidas no NuGet em 24/12/2026. Os pacotes da Microsoft que acompanham o .NET ficam na linha 10.0; a
11 já existe e exige .NET 11. `packages.lock.json` em todos os projetos, com `restore --locked-mode` no pipeline e nas
imagens.

| Pacote | Versão | Projeto | Motivo |
|---|---|---|---|
| `Microsoft.AspNetCore.Identity.EntityFrameworkCore` | 10.0.16 | Infrastructure | `UserManager`, hasher e tabelas de conta |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | 10.0.4 | Infrastructure | EF Core com PostgreSQL |
| `Microsoft.EntityFrameworkCore.Design` | 10.0.16 | Infrastructure, Api | gerar a migração e o bundle; não vai para a imagem |
| `Microsoft.IdentityModel.JsonWebTokens` | 8.25.0 | Infrastructure | assinar o JWT sem criptografia própria |
| `Microsoft.Bcl.Cryptography` | 10.0.16 | Infrastructure | só para fixar a versão: o pacote acima traz a 10.0.2, listada na GHSA-jhxf-6qff-p2jg (alta), e o build sairia com aviso. Sai quando ele trouxer uma corrigida |
| `Microsoft.AspNetCore.OpenApi` | 10.0.16 | Api | documento OpenAPI em `Development` |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | 10.0.16 | Application | registro dos casos de uso, como na API |
| `Microsoft.Extensions.Logging.Abstractions` | 10.0.16 | Application | log dos eventos da RN-20, como na API |
| `xunit.v3.mtp-off` | 4.0.4 | testes | xUnit 3. O `xunit` 2 está descontinuado no NuGet, e o `xunit.v3` comum não roda no `dotnet test` clássico do SDK 10 |
| `xunit.runner.visualstudio` | 4.0.2 | testes | execução pelo `dotnet test` |
| `Microsoft.NET.Test.Sdk` | 18.13.0 | testes | execução pelo `dotnet test` |
| `coverlet.collector` | 10.1.1 | testes | cobertura |
| `Testcontainers.PostgreSql` | 4.17.0 | Infrastructure.Tests, Api.Tests | PostgreSQL real |
| `Microsoft.AspNetCore.Mvc.Testing` | 10.0.16 | Api.Tests | serviço em memória, por HTTPS |
| `NetArchTest.Rules` | 1.3.2 | Architecture.Tests | regras de camada, como na API |
| `dotnet-ef` (ferramenta) | 10.0.16 | `.config/` | migração e bundle |

## Implementação em passos

Cada passo começa pelo teste, visto falhando. No fim de cada um, `dotnet build` sem warning e `dotnet test` verde. P1,
P12, P13 e P14 não têm regra para testar antes; a verificação deles está no próprio passo.

**P1. Esqueleto (Haiku).** Solução, nove projetos (os de `src/` com `RuntimeIdentifiers` igual a `linux-x64`),
`global.json` (SDK 10.0.405, `latestFeature`), `Directory.Build.props` com lock file, `coverlet.runsettings`,
`.config/dotnet-tools.json` e `.dockerignore`. Para os testes de arquitetura da API terem o que avaliar: `BaseEntity`,
`DomainException`, os `DependencyInjection` e um `Program.cs` mínimo. Uma regra a mais: `Application` não depende do
Identity nem do `Microsoft.IdentityModel`. As regras de controller entram no P9. Verificação: `dotnet restore
--locked-mode`, build e testes de arquitetura.

**P2. Domínio (Sonnet).** D-8: `Session`, `RefreshToken`, `SessionRules`, `TokenExchange`.

**P3. Base da Application (Sonnet).** `ApiResponse<T>` com `Map`, `EmailAddress`, `RefreshTokenSecret` e a RN-02 inteira
(D-1): `PasswordRules` e o arquivo `common-passwords.txt`, gerado pelo comando da D-1. Verificação a mais: o SHA-256 da
lista é o da D-1.

**P4. Banco (Sonnet).** `AuthDbContext`, `AuthUser`, configurações (com o índice único parcial e o
`ValueGeneratedNever()` da D-8), fábrica de design como na API, primeira migração e `tests/Shared/PostgreSqlFixture.cs`
como na API. No xUnit 3, `IAsyncLifetime` usa `ValueTask`, e toda chamada assíncrona de teste recebe
`TestContext.Current.CancellationToken`, senão o build sai com o aviso `xUnit1051`.

**P5. Contas (Sonnet).** D-3, D-4 e D-5: `IdentityAccountService`.

**P6. Sessões (Sonnet).** D-8: `SessionRepository`.

**P7. Chave e token (Sonnet).** D-6 e D-7: `SigningKey`, `AccessTokenIssuer` e a lista de chaves públicas.

**P8. Casos de uso (Sonnet).** `Register`, `Login`, `Refresh`, `Logout` e `EnsureDemoUser`, com os textos da tabela.
Todos devolvem `ApiResponse<T>`, inclusive o último, que o `Program.cs` lê na partida.

**P9. Rotas e cookie (Sonnet).** Controllers, cookie, filtro de outro site, `no-store` e as regras de arquitetura dos
controllers.

**P10. Limites e erros (Sonnet).** Limite de pedidos, proxy confiável, hosts, tamanho do corpo e envelope nos erros do
framework.

**P11. Partida (Sonnet).** Checagens da RN-18 (com a senha de demonstração pela RN-02 e a leitura da lista), usuário de
demonstração e OpenAPI.

**P12. Compose e imagens (Sonnet).** `Dockerfile`, `Dockerfile.migrator`, `docker-compose.yml` e `scripts/smoke.mjs`.
Verificação: a stack sobe do zero e de novo, e o smoke passa contra ela.

**P13. Pipeline (Sonnet).** `ci.yml`, `release.yml` e `dependabot.yml`. Verificação: `actionlint` e, depois do PR, o CI
verde.

**P14. Documentação (Haiku).** `docs/API.md`, `docs/EXECUCAO.md` (com a criação da chave por `openssl` e a permissão de
que ela precisa), `docs/TESTES.md` e README. Verificação: cada comando do `EXECUCAO.md` executado.

## Testes

Banco e concorrência sempre contra PostgreSQL real, com conexões separadas. Os de Api usam `https://localhost`: em
`http`, o cliente de teste não devolve cookie `Secure`.

| Regra | Testes | Projeto |
|---|---|---|
| RN-01 | 254 e 255 caracteres; espaços nas pontas; sem `@`, dois `@`, nada antes dele, domínio sem ponto ou com ponto na ponta, acento e caractere nulo; apóstrofo e `+` aceitos; mesma conta com maiúsculas trocadas; a resposta mostra o e-mail como foi cadastrado; de cadastros simultâneos, um dá certo e os outros recebem 409 | Application, Infrastructure |
| RN-02, tamanho e hash | 14, 15, 128 e 129 caracteres; os mesmos limites com emoji; só minúsculas aceita; só espaços recusada; espaço nas pontas faz parte da senha; o hash gravado tem 220.000 iterações | Application, Infrastructure |
| RN-02, senha comum e igual ao e-mail | senha da lista recusada, também com maiúsculas trocadas; aceita a que só contém uma da lista; senha igual ao e-mail recusada, também com maiúsculas trocadas; aceita a que só contém o e-mail; no cadastro, 400 com o texto e o campo de cada caso, sem criar conta; conta que já existe com senha da lista, ou igual ao e-mail, entra no login; a lista embutida tem 3.000 senhas, e o SHA-256 delas é o da D-1; a leitura de conteúdo vazio ou só com linhas `#` falha | Application, Api |
| RN-03 | 201 com corpo e cookie; 409; sem a chave de configuração, 403, também para e-mail já cadastrado e para e-mail ou senha inválidos | Api |
| RN-04 | respostas idênticas, com cabeçalhos, para conta inexistente, senha errada, conta sem senha e conta bloqueada, esta com senha errada e com a certa; em cada caso, uma conferência de hash e um comando de gravação, contado por interceptor do EF; senha de 14 e de 129 caracteres dá 401 | Api, Infrastructure |
| RN-05 | 4 erros não bloqueiam e o quinto bloqueia; login certo zera a contagem; um instante antes do fim e no fim do prazo, já com a contagem em zero; tentativa durante o bloqueio não o estende; 20 erros simultâneos bloqueiam; senha certa não entra se o bloqueio foi gravado durante a conferência do hash; a sessão aberta continua | Infrastructure, Api |
| RN-06 | lista exata de cabeçalhos e claims; `exp` menos `iat` igual a 900 e `expiresAt` igual ao `exp`; sem tolerância de relógio, token emitido há 14 minutos vale e há 16 não; token alterado, de outro emissor, outra audiência, `none` e HS256 assinado com a chave pública são recusados | Infrastructure, Api |
| RN-07 | lista exata de campos; o mesmo `kid` depois de reiniciar; token do login validado só com o JWKS | Api |
| RN-08 | 7 dias e 30 dias, um instante antes e no instante exato; o uso empurra o primeiro prazo e nunca o segundo | Domain, Api |
| RN-09 | o token novo vale e o antigo não; de 20 trocas simultâneas, 1 `Exchanged` e 19 `JustExchanged`, sem exceção, e o único token válido no banco é o entregue; token desconhecido dá 401; troca e saída simultâneas terminam com a sessão revogada; o banco recusa um segundo token válido | Domain, Infrastructure |
| RN-10 | 10 segundos exatos dão 409 e um instante depois revoga; o token mais novo para de valer depois do reuso; sessão encerrada dá 401 dentro dos 10 segundos; o 409 não tem `Set-Cookie` | Domain, Infrastructure, Api |
| RN-11 | revoga e apaga; sem cookie, com token desconhecido e repetida, 204; token já trocado encerra a sessão; outra sessão da mesma conta continua; login e cadastro certos encerram a sessão do cookie recebido, e os recusados não | Api |
| RN-12 | cada atributo do `Set-Cookie` ao criar, trocar e apagar; `Max-Age` perto do teto de 30 dias; o corpo não contém o valor; o banco só tem o hash | Api |
| RN-13 | `cross-site` e `same-site` dão 403 e a sessão continua; `same-origin`, `none` e sem cabeçalho passam | Api |
| RN-14 | no limite e um acima, para login, cadastro e total; `Retry-After`; `X-Forwarded-For` forjado não muda a partição; IPs diferentes atrás de proxy configurado têm limites separados; `/health` nunca | Api |
| RN-15 | envelope em 400, 401, 403, 404, 405, 408, 409, 413, 415, 429 e 500; `no-store` no sucesso e nos erros, inclusive no 500; OpenAPI dá 404 fora de `Development`; host fora da lista; corpo de 16.384 e 16.385 bytes, com processo real | Api |
| RN-16 | cria uma vez, também com o cadastro fechado; duas partidas, uma conta; e-mail com outra senha não muda; sem as chaves, nenhuma conta; senha curta, longa, comum ou igual ao e-mail impede a partida | Api |
| RN-17 | cada arquivo recusado da D-7; gera só com a opção; não sobrescreve arquivo inválido; nenhum temporário sobra; permissão `0600` | Infrastructure, Api |
| RN-18 | cada linha da tabela de configuração: código 1, nome da chave e valor ausente da saída | Api |
| RN-19 | não há código na A1; conta sem senha é aceita no banco | Infrastructure |
| RN-20 | cada evento da regra aparece, com o nível e o id da conta; vencido um bloqueio, o primeiro erro sai como senha errada, e não como bloqueio; o mesmo log não tem a senha, os tokens nem o e-mail | Api, Infrastructure |

- A hora controlada vem de um `TimeProvider` de teste, `private sealed` com sufixo `Stub`. Nenhum teste espera o
  relógio.
- "Um instante" é 1 microssegundo, a precisão do PostgreSQL, e as horas-base são em segundos inteiros.
- A skill `testes-xunit` proíbe dublê do Identity. A exceção autorizada aqui é um decorador `private sealed` do
  `IPasswordHasher` que chama o hasher real: ele conta as chamadas e, no teste da senha certa durante o bloqueio, grava
  o bloqueio por outra conexão no meio da conferência. Com `Task.WhenAll`, esse teste passaria quase sempre sem a regra.
- A permissão `0600` só existe fora do Windows. O teste usa `[Fact(SkipUnless = ...)]` e aparece como pulado na máquina
  do Matheus: é a única exceção ao "nenhum `Skip`" do verificador, e a evidência vem do CI, em Linux.

## Ajustes durante a implementação

De 24/12/2026. Nenhum muda uma regra da especificação.

| Onde | O que mudou | Motivo |
|---|---|---|
| D-7 | No Linux, o arquivo temporário da chave recebe o nome final com `link(2)`, da libc, e não com `File.Move` | Fora do Windows, o `File.Move` sem sobrescrever confere e move em dois passos: duas instâncias juntas poderiam trocar a chave uma da outra |
| D-7 | O PEM é aceito só com um bloco, sem nada em volta; chave cifrada é recusada | Um arquivo com mais de um bloco deixa dúvida sobre qual chave vale |
| D-8 | Se o servidor ou a rede derrubar a conexão com o banco, a operação recomeça do zero, no máximo duas vezes. Tempo esgotado, banco parado e recusa do banco não se repetem | Depois de um reinício do banco, o primeiro pedido respondia 500 (QA, B2). A troca continua atômica: cada tentativa refaz a trava, e uma troca já confirmada volta como 409 |
| D-12 | As linhas de pedido do ASP.NET Core só saem a partir de `Warning`, sem depender da configuração. `Include Error Detail` e `Log Parameters` são desligados no código, mesmo que a connection string os peça | O padrão seguro não depende de configuração |
| Tabelas | A tabela de passkeys do Identity 10 também sai do modelo com `Ignore` | Nada a usa |
| Pipeline | Dependabot também de `docker-compose` | O ecossistema `docker` não lê o Compose, e a imagem do PostgreSQL ficaria parada |

## Critérios

Os da seção A1 do [ROADMAP](ROADMAP.md#a1-serviço-de-login).

## Riscos aceitos

| Risco | Motivo |
|---|---|
| O cadastro revela que um e-mail já tem conta (409) | Sem envio de e-mail, não há como avisar só o dono. O limite de 5 cadastros por minuto por IP freia a varredura |
| A lista tem 3.000 senhas: outras fáceis de adivinhar, como `letmeinletmein1`, passam | É a quantidade que o ASVS 5.0 pede no nível 1. Consultar uma base de senhas vazadas exigiria chamada externa. O limite por IP freia as tentativas; o bloqueio não alcança quem testa uma senha por conta |
| O cadastro aceita o e-mail de outra pessoa | Falta a confirmação de e-mail, que está fora da fase. A RN-19 impede que isso vire acesso a uma conta futura |
| Depois da saída, ou da revogação por reuso, o token de acesso vale até expirar, no máximo 15 minutos | A API valida sem consultar este serviço. Consultar a cada pedido desfaria a separação |
| Quem sabe o e-mail consegue manter uma conta bloqueada, errando a senha a cada 5 minutos | Prazo curto, e quem já está dentro continua. Uma saída melhor depende de recuperação por e-mail |
| Sem teto de 100 erros seguidos, que o NIST pede | Desativar a senha exigiria recuperação de conta. Com 5 erros a cada 5 minutos são no máximo 1.440 tentativas por dia numa conta |
| O comando de gravação só altera linha em conta existente, e a espera do disco pode dar uma diferença de poucos milissegundos no login. Com o cadastro fechado, é o único sinal de que a conta existe | O hash, de cerca de 200 ms, domina o tempo, e o limite de 10 logins por minuto por IP dificulta juntar medidas. Igualar também o disco exigiria gravar para contas que não existem |
| Quem descobre que a senha vazou não consegue trocá-la nem encerrar as outras sessões | Resolvido pela [A2](SPEC-A2-EXECUCAO.md), com a troca de senha (RN-21) e a saída de todos (RN-24). Na A1, as duas estavam fora da fase |
| Em domínio próprio, um subdomínio vizinho comprometido poderia plantar o cookie e pôr a pessoa na conta de outra | Só o prefixo `__Host-` impede, e ele exige `Path=/`, contra a decisão de limitar o cookie a `/api/auth`. Hoje o app só roda em `localhost` |
| Resposta da renovação perdida na rede: repetir depois de 10 segundos encerra a sessão | É o preço de detectar token copiado. A pessoa entra de novo |
| Navegador sem `Sec-Fetch-Site` não passa pela RN-13 | Todos os principais o enviam desde março de 2023, e o `SameSite=Strict` continua valendo |
| O limite por IP usa o endereço IPv6 inteiro | Como na API (F17): nenhum ambiente suportado recebe IPv6 |
| Sessões e tokens vencidos ficam no banco | Só há hashes, e o volume é pequeno. A limpeza está no ROADMAP |

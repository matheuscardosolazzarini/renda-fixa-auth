# Spec de execução — A2: trocar a senha e sair de todos os aparelhos

Status: aprovada em 30/12/2026

Revisada pelo `revisor-seguranca` (1 bloqueante, 2 importantes) e pelo `revisor-arquitetura` (2 bloqueantes, 11
importantes), que a aprovaram na segunda leitura. Os achados foram incorporados, menos um, explicado na D-18.

Documento de execução para agente. Objetivo: quem está dentro troca a senha sabendo a atual, e encerra as sessões dos
outros aparelhos. A fonte é a [ESPECIFICACAO](ESPECIFICACAO.md) (RN-21 a RN-24, e os ajustes em RN-02, RN-13, RN-14,
RN-12, RN-16 e RN-20) e a seção A2 do [ROADMAP](ROADMAP.md). As decisões da [spec da A1](SPEC-A1-EXECUCAO.md) continuam
valendo; as desta fase seguem a numeração dela, a partir da D-13.

## Contexto

Linha de base em 30/12/2026, na branch `a2-conta`: build sem warning e 787 testes, 786 verdes e 1 pulado, o da permissão
`0600`, que só roda fora do Windows (Architecture 10, Domain 31, Application 177, Infrastructure 185, Api 384).

Hoje o login confere a senha e grava a sessão em passos separados, e `ChangeByTokenAsync` trava uma sessão por vez, sem
travar a conta. As duas coisas bastavam na A1, em que nada mudava a senha nem mexia em mais de uma sessão.

### Medições

Feitas em 30/12/2026 com SQL num PostgreSQL 16 descartável, fora do repositório. Valem como fato, sem refazer:

| O que foi medido | Resultado | Decisão |
|---|---|---|
| Encerrar as sessões da conta com filtro de validade, enquanto outra transação renova uma que está vencendo | o comando não espera, pula a sessão, e ela continua viva depois | D-16 |
| O mesmo comando sem o filtro | espera a renovação terminar e encerra a sessão | D-16 |
| Login que pede a trava da conta durante uma troca de senha | espera, e lê o `SECURITY_STAMP` novo | D-17 |
| Acrescentar as duas colunas a uma tabela com 200 mil sessões | 2 ms; as linhas antigas leem 0 e nulo, e um `INSERT` sem as colunas funciona | Banco |
| Encerrar 200 mil sessões de uma conta num comando só, sem devolver as linhas | 0,8 s | D-16 |

## Fora de escopo

Recuperação de senha, aviso por e-mail, lista de sessões abertas, histórico de senhas, login com Google (A3), limpeza de
sessões vencidas e qualquer validação do token de acesso neste serviço. Nada em `../renda-fixa-api` nem em
`../renda-fixa-web`: as pendências do front estão no [ROADMAP](ROADMAP.md#renda-fixa-web-depois-da-a2).

## Regras

As da ESPECIFICACAO. A seção [Testes](#testes) liga cada uma ao teste que a cobre.

## Decisões de segurança

**D-13. Quem prova a sessão, e o que se exige (RN-21).** O cookie de renovação, como em `refresh` e `logout`: o serviço
não passa a validar o token de acesso. A senha atual é obrigatória. A nova passa pela `PasswordRules` inteira, com o
e-mail da conta, e depois é comparada com a atual do pedido, sem ignorar maiúsculas (`StringComparison.Ordinal`): os
dois valores vêm de quem pediu, então não há segredo do servidor na comparação.

- Fontes: [ASVS 5.0, V6.2](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x15-V6-Authentication.md) (6.2.3, senha
  atual e nova; 6.2.4, lista de senhas comuns também na troca) e [OWASP
  Authentication](https://cheatsheetseries.owasp.org/cheatsheets/Authentication_Cheat_Sheet.html#change-password-feature)
  (sessão ativa e senha atual).
- O DTO `ChangePasswordRequest` é classe, e não record, como o `LoginRequest`: o `ToString` de um record imprimiria as
  senhas.

**D-14. Encerrar as outras e trocar o token desta (RN-21).** Encerrar é automático. O ASVS 5.0,
[7.4.3](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x16-V7-Session-Management.md), pede só que se ofereça; aqui
vale o mais seguro. O token desta sessão é trocado pelo mesmo `Session.Exchange` da renovação ([OWASP Session
Management](https://cheatsheetseries.owasp.org/cheatsheets/Session_Management_Cheat_Sheet.html#renew-the-session-id-after-any-privilege-level-change)
cita a troca de senha entre os casos de renovar o identificador). A sessão não é revogada e recriada: outra aba que
renove com o cookie antigo recebe o 409 da RN-10, e não um 401 que apagaria o cookie novo. O `STARTED_AT` não muda, e o
teto de 30 dias não recomeça.

**D-15. Limite de erros por sessão (RN-22).** Cinco erros e 5 minutos, os números da RN-05 (D-5). A contagem fica na
sessão, e não na conta, porque quem sabe o e-mail consegue manter o login da conta bloqueado de propósito (risco aceito
da A1), e o dono, já dentro, precisa conseguir trocar a senha nessa hora. A troca não lê nem escreve `LOCKOUT_END` e
`ACCESS_FAILED_COUNT`. A regra fica no domínio, e a trava da linha faz os erros simultâneos serem todos contados. A
pausa não encerra a sessão: sem recuperação de senha, quem esqueceu a atual perderia o único acesso.

O quinto erro responde 400, porque a senha daquele pedido foi conferida e estava errada; o 429 começa no pedido
seguinte. De vinte erradas simultâneas saem cinco 400 e quinze 429.

**D-16. Uma ordem de travas: primeiro a conta, depois as sessões (RN-23, RN-24).** Toda operação que mexe em mais de uma
sessão, ou que depende da senha para abrir uma, trava antes a linha em `USERS` com `FOR UPDATE`:

| Operação | Trava, nesta ordem |
|---|---|
| Trocar a senha, contar um erro, sair de todos | conta, sessão do cookie, outras sessões |
| Abrir sessão (login e cadastro) | conta |
| Renovar, sair, revogar a sessão do cookie antigo | uma sessão, e nada mais |
| Contar erro ou acerto do login (D-5) | conta, num comando só |

- Não há impasse: quem trava mais de uma sessão de uma conta está com a conta travada, então só há um por vez; e quem
  trava uma sessão sem a conta nunca pede outra linha travada. Por isso a ordem das sessões entre si não importa. Uma
  operação nova que trave a sessão e depois a conta quebraria isto: a regra vai num comentário do repositório.
- Nenhuma sessão escapa. Com a conta travada, nenhuma sessão nova nasce. Uma renovação em andamento segura a linha da
  sessão dela: ou termina antes, e a sessão renovada é encerrada em seguida, ou espera e encontra a sessão encerrada.
- **O fim das sessões não filtra as vencidas.** `UPDATE "SESSIONS" ... WHERE "USER_ID" = ... AND "ID" <> <a do cookie>
  AND "REVOKED_AT" IS NULL`, e nada sobre validade: com o filtro, uma sessão que vence enquanto outra transação a renova
  é avaliada pela versão antiga da linha, pulada sem esperar, e continua viva depois da troca de senha (medido). A
  quantidade que vai ao log conta só as que ainda valiam, pelo `Session.ExpiresAt` das linhas do `RETURNING`, sem
  repetir em SQL os 7 e os 30 dias.

**D-17. Login em andamento (RN-23).** A leitura que traz o hash da senha traz também o `SECURITY_STAMP` do Identity, que
existe para isto: um valor que muda a cada mudança de credencial. Quem abre a sessão entrega o valor que leu, e a
gravação, com a conta travada, só insere a sessão se ele ainda é o mesmo. Se mudou, o login responde o 401 comum da
RN-04 e registra o motivo no log. O valor nunca sai do serviço, nem no log: `Account` continua record, porque os testes
a comparam por valor, mas com o `ToString` sobrescrito, sem o e-mail nem o `CredentialStamp`.

- O log de "Login certo" passa para depois da abertura da sessão. Onde está hoje, um login recusado aqui sairia como
  certo e como recusado.
- No cadastro, o mesmo caso só existe se alguém entrar e trocar a senha entre a criação da conta e a da sessão. A
  resposta é o 409 de e-mail já cadastrado, cujo texto ("Entre com a sua senha") é o que a pessoa deve fazer.
- **Muda a ordem da RN-11 na abertura de sessão:** a nova é gravada primeiro, e a do cookie recebido é revogada depois.
  Na ordem da A1, um login recusado por este motivo já teria encerrado a sessão do cookie, e a RN-11 diz que um login
  que falha não encerra nada. Se o banco cair entre os dois passos, a resposta é 500, a sessão nova fica sem dono (o
  token nunca saiu) e a pessoa segue com a do cookie, que ela ainda tem.

**D-18. Hash fora da trava (RN-23).** Conferir a senha atual e calcular o hash da nova custam cerca de 200 ms cada. Os
dois rodam sem transação aberta:

1. **Consulta.** Numa transação curta, pelo `ChangeByTokenAsync` da A1: o token vale? A troca está pausada? É aqui que o
   reuso revoga a sessão (RN-10). Recusado, responde sem calcular hash.
2. **Conta e campos.** Conta de demonstração, conta sem senha, pausa e campos, na ordem da RN-21.
3. **Hash.** Confere a senha atual e calcula o hash da nova, **sempre os dois**, confira ou não a atual.
4. **Gravação.** Com a conta e a sessão travadas, pergunta tudo de novo: token, pausa, e se o `SECURITY_STAMP` ainda é o
   da leitura do passo 3. Então conta o erro ou grava a troca.

O passo 4 é o que decide; o 1 só evita trabalho.

**Por que sempre os dois hashes.** O passo 4 pode responder 409 ou 429 a uma senha certa e a uma errada. Se o segundo
hash só rodasse com a certa, o dobro do tempo diria qual era. Quem copiou o cookie renovaria a sessão no meio do cálculo
e testaria senhas pelo tempo do 409, sem que nenhum erro fosse contado. É a regra da D-5 aplicada aqui: o mesmo trabalho
para a senha certa e para a errada, até a gravação.

**Senha mudada no meio.** Nenhuma operação do serviço muda a senha e deixa esta sessão valendo com o mesmo token: a
troca feita por outro aparelho a encerra, e a feita por esta troca o token. A comparação fica como segunda trava, e
porque o pedido da fase a exige, para uma mudança direta no banco ou uma operação futura que esqueça de encerrar as
sessões. Se o `SECURITY_STAMP` mudou e mesmo assim esta sessão vale com o mesmo token, responde 409 com texto próprio,
sem contar erro nem gravar nada. O `revisor-arquitetura` sugeriu tirar a comparação, por ser inalcançável hoje: é o
achado não incorporado.

Não use o `UserManager.ChangePasswordAsync`: ele confere, calcula e grava numa chamada só, então rodaria com as linhas
travadas, e não conhece as sessões. O hash sai do mesmo `IPasswordHasher` da A1 (D-4). A gravação troca `PASSWORD_HASH`,
`SECURITY_STAMP` e `CONCURRENCY_STAMP`; os dois últimos vêm do `RandomNumberGenerator`.

**D-19. Conexão derrubada depois de gravar (RN-23).** A repetição da A1 refaz o bloco do zero. Na troca de senha isso
diria 409 a quem acabou de trocar, e a pessoa ficaria sem o cookie novo. O token novo é gerado uma vez por pedido, antes
da primeira tentativa, e tem 256 bits de acaso: se o hash dele está no banco, uma tentativa anterior deste mesmo pedido
foi confirmada. A repetição pergunta por ele depois de travar a conta, porque só então a transação anterior terminou com
certeza, e devolve o resultado que aquela tentativa tinha produzido: 200, com o cookie certo.

- O repositório tira o hash do token novo da própria sessão, logo depois de `change` rodar, e o guarda junto com o
  resultado, fora do que a limpeza do contexto apaga quando a tentativa falha.
- Vale para a troca que deu certo e para a abertura de sessão no login e no cadastro, que hoje daria 500. Funciona com
  qualquer número de quedas seguidas.
- Foi preferido ao `pg_xact_status` do PostgreSQL, que exigiria guardar o número de cada tentativa e, depois de uma
  queda brusca do banco, poderia responder pela transação de outro.
- Um **erro de senha** confirmado com a resposta perdida pode ser contado duas vezes, como no login da A1: é o lado
  seguro. Um **sair de todos** nessa situação responde 401 em vez de 204, sem o evento no log. O efeito para a pessoa é
  o mesmo: todas as sessões encerradas e o cookie apagado.

Se as três tentativas falharem, a resposta é 500 e a senha pode ter mudado. O pedido repetido pela pessoa cai na
conferência do token, que vem antes da senha: 409 ou 401, nunca "senha atual errada".

**D-20. Conta de demonstração (RN-21).** A Application recebe o `DemoUser:Email` já validado, num
`DemoAccountOptions(EmailAddress? Email)` registrado como o `RegistrationOptions`. A comparação ignora maiúsculas, como
a RN-01. Sem a configuração, nenhuma conta é de demonstração.

**D-21. Sair de todos sem pedir a senha (RN-24).** Desvio do ASVS 5.0, 7.5.2, que pede nova autenticação; está nos
[riscos aceitos](#riscos-aceitos). Exige sessão válida, com o mesmo `Session.FindRefusal`: um token antigo copiado não
serve para derrubar a pessoa de todos os aparelhos. Reapresentado depois de 10 segundos, ele revoga só a própria sessão
(RN-10).

Pedir a senha protegeria só as sessões dos outros aparelhos. A saída comum (RN-11) já encerra a sessão copiada sem pedir
senha: para quem usa um aparelho só, quem copiou o cookie consegue o mesmo efeito de qualquer jeito. Decisão do Matheus,
30/12/2026: sair de todos não pede a senha.

**D-22. Superfície HTTP.** As duas rotas levam `RejectOtherSite`, `no-store` e envelope. `change-password` leva também
`RequireJsonContentType` e uma política própria de 5 por minuto por IP. Cada pedido custa dois hashes, cerca de 0,4
s de CPU: 5 por minuto limitam um IP a 2 s de CPU por minuto, o mesmo teto do login (D-11). `logout-all` não lê corpo e
fica só no limite total, como o `logout`.

**D-23. Log (RN-20).** Senha trocada e saída de todos, com a quantidade de sessões, e senha atual errada em
`Information`; pausa e reuso de token em `Warning`. A quantidade da troca são as outras sessões; a da saída de todos
inclui a deste aparelho. O log é escrito depois da gravação, fora do bloco que se repete.

## Desenho

### Domínio

```csharp
public sealed class Session : BaseEntity
{
    public int PasswordFailures { get; private set; }
    public DateTimeOffset? PasswordPausedUntil { get; private set; }

    // null: o token apresentado vale. Reuso revoga (RN-10). O Exchange passa a usá-lo.
    public TokenExchange? FindRefusal(byte[] presentedHash, DateTimeOffset now);

    public bool IsPasswordChangePaused(DateTimeOffset now);       // no instante exato do fim, já não está
    public PasswordAttempt AttemptPassword(bool matches, DateTimeOffset now);
}

public enum PasswordAttempt { Paused, Wrong, WrongAndPaused, Accepted }   // o valor 0 é uma recusa
```

`SessionRules` ganha `MaxPasswordFailures` (5) e `PasswordPause` (5 minutos).

### Application

```csharp
// ToString sobrescrito: só o Id.
public sealed record Account(Guid Id, string Email, bool HasPassword, string? CredentialStamp);

// Classes, e não records: o ToString gerado imprimiria o CredentialStamp ou o hash.
public sealed class PasswordCheck(bool matches, string? credentialStamp);                        // só leitura
public sealed class PasswordHash(string value);                                                  // só leitura

public interface IAccountService                       // os três métodos da A1, mais:
{
    // O resultado e o CredentialStamp saem da mesma leitura da conta. null: a conta ou a senha dela não existe mais.
    Task<PasswordCheck?> CheckPasswordAsync(Guid accountId, string password);
    PasswordHash HashPassword(string password);
}

public interface ISessionRepository                    // o ChangeByTokenAsync da A1, mais:
{
    // false: a credencial mudou desde que foi conferida, e nada foi gravado.
    Task<bool> AddAsync(Session session, string? credentialStamp);

    // null: nenhuma sessão tem esse token.
    Task<AccountChange<TResult>?> ChangeWithAccountAsync<TResult>(
        byte[] tokenHash, Func<Session, LockedAccount, TResult> change) where TResult : class;
}

public sealed record AccountChange<TResult>(TResult Result, int OtherSessionsEnded);

public sealed class LockedAccount(string? credentialStamp)
{
    public string? CredentialStamp { get; }
    public void EndOtherSessions(DateTimeOffset now);
    public void ReplacePassword(PasswordHash hash, DateTimeOffset now);   // encerra as outras também

    // O que foi pedido, para quem grava.
    public DateTimeOffset? OtherSessionsEndedAt { get; }
    public PasswordHash? NewPassword { get; }
}
```

- `LockedAccount` só guarda o que foi pedido; quem grava é o repositório, na mesma transação. A hora é a que `change`
  leu depois da trava, a mesma da sessão. Um `LockedAccount` novo a cada tentativa.
- `CheckPasswordAsync` nulo responde como conta sem senha.
- Casos de uso `ChangePassword` e `LogoutAll`. As respostas de sessão encerrada, token trocado há pouco e reuso, que
  hoje estão no `RefreshUseCase`, passam a um ponto só, usado pelos três.
- `ApiResponse` ganha `RetryAfter`, com `[JsonIgnore]` como o `LogDetail`, e a fábrica `TooManyRequests`. O `Map`, por
  onde o controller passa toda resposta, copia o `RetryAfter`. O JSON do envelope não muda. O controller escreve o
  cabeçalho, com os segundos arredondados para cima.

### Infrastructure

`ChangeWithAccountAsync` e `AddAsync` usam o mesmo bloco, que trava a conta e trata a repetição (D-19). Numa transação:

1. acha a sessão e a conta pelo hash do token, sem rastreamento (no `AddAsync`, a conta já é conhecida);
2. trava a conta com `FOR UPDATE`, lendo o `SECURITY_STAMP`;
3. se é repetição e o token novo já está no banco, devolve o resultado da tentativa que o gravou. A busca é pelo hash,
   porque o `Id` do token muda a cada tentativa, e vem antes de comparar o `SECURITY_STAMP`;
4. trava a sessão e carrega o token apresentado, como na A1;
5. roda `change`, grava a sessão, a senha e o fim das outras, e confirma, também quando o resultado é recusa.

### Banco: migração `AddPasswordChangePause`

A única mudança de esquema da fase. Só acrescenta duas colunas em `SESSIONS`:

```sql
ALTER TABLE "SESSIONS" ADD "PASSWORD_FAILED_COUNT" integer NOT NULL DEFAULT 0;
ALTER TABLE "SESSIONS" ADD "PASSWORD_PAUSED_UNTIL" timestamp with time zone NULL;
```

- Sessões que já existem ficam com contagem 0 e sem pausa. Nenhuma linha é apagada nem revogada: ninguém é deslogado.
- O valor padrão fica no banco. A versão da A1, que não conhece as colunas, continua gravando sessões: dá para voltar a
  imagem sem desfazer a migração.
- Nenhum índice novo: o `IX_SESSIONS_USER_ID` da A1 atende à busca por conta.

### Configuração

| Chave | Padrão | Inválida quando |
|---|---|---|
| `RateLimiting:PasswordChangesPerMinute` | 5 | não é inteiro positivo |

### Mensagens

| Situação | Status | Texto | `fields` |
|---|---|---|---|
| Senha atual não informada | 400 | Informe a senha atual. | `currentPassword` |
| Senha atual errada | 400 | A senha atual está incorreta. Depois de várias tentativas seguidas, a troca fica pausada por alguns minutos. | `currentPassword` |
| Senha nova não informada | 400 | Informe a senha nova. | `newPassword` |
| Senha nova curta, longa, igual ao e-mail ou comum | 400 | os textos da A1 | `newPassword` |
| Senha nova igual à atual | 400 | A senha nova precisa ser diferente da atual. | `newPassword` |
| Campo com valor ilegível | 400 | Confira a senha atual: o valor enviado não é válido. / Confira a senha nova: o valor enviado não é válido. | o campo |
| Conta de demonstração | 403 | A senha da conta de demonstração não pode ser trocada. | |
| Senha da conta mudada no meio (D-18) | 409 | A senha desta conta acabou de mudar. Tente de novo. | |
| Conta sem senha | 403 | Esta conta não tem senha para trocar. | |
| Troca pausada | 429 | A troca de senha está pausada, porque a senha atual foi informada errada várias vezes. Espere alguns minutos e tente de novo. | |
| Limite por IP | 429 | Foram muitas tentativas de trocar a senha em pouco tempo. Espere um minuto e tente de novo. | |
| Sessão encerrada, token trocado há pouco, outro site | 401, 409, 403 | os textos da A1 | |

O 409 da D-18 mantém o cookie, como o da RN-10. Com as duas senhas não informadas, a resposta aponta só a atual: como na
A1, sai o primeiro problema.

## Pacotes autorizados

Nenhum novo. Os `packages.lock.json` não mudam.

## Implementação em passos

Cada passo começa pelo teste, visto falhando. No fim de cada um, `dotnet build` sem warning e `dotnet test` verde. Uma
verificação pesada por vez, nunca em paralelo: a máquina tem pouca memória.

**P1. Domínio e migração (Sonnet).** `FindRefusal`, a contagem e a pausa (D-15), o mapeamento das duas colunas e a
migração. Um passo só: o EF mapeia sozinho as propriedades novas, e sem as colunas toda leitura de sessão falharia. Os
testes da A1 de `Exchange` não mudam.

**P2. Conta e abertura de sessão (Sonnet).** D-17: `Account` com o `CredentialStamp`, `AddAsync` com a conta travada, o
bloco da D-19, a nova ordem no `SessionOpener` e o log no `Login`.

**P3. Troca com a conta travada (Sonnet).** D-16, D-18 e D-19: `ChangeWithAccountAsync`, `CheckPasswordAsync` e
`HashPassword`.

**P4. Casos de uso (Sonnet).** `ChangePassword` e `LogoutAll`, com os textos da tabela, o ponto único das recusas de
sessão, o `RetryAfter` e o `DemoAccountOptions`, que o `AddApplication` recebe num parâmetro opcional: sem ele, nenhuma
conta é de demonstração.

**P5. Rotas, limite e configuração (Sonnet).** D-22, a ligação do `DemoUser:Email` no `Program.cs`, o cabeçalho
`Retry-After`, OpenAPI e os rótulos de `currentPassword` e `newPassword` no `InvalidModelStateResponse`.

**P6. Fluxo completo e concorrência (Sonnet).** Os testes por HTTP de concorrência e de log. Verificação a mais: as
classes de concorrência 20 vezes seguidas, uma execução por vez.

**P7. Smoke e documentação (Sonnet).** `scripts/smoke.mjs`, `API.md`, `EXECUCAO.md`, `TESTES.md` e README. O `API.md`
diz: os outros aparelhos caem em até 15 minutos; o que fazer com cada recusa; e, sem resposta, não repetir sozinho e
orientar a entrar com a senha nova. Na [spec da A1](SPEC-A1-EXECUCAO.md#riscos-aceitos), o risco de não conseguir trocar
a senha nem encerrar as outras sessões passa a constar como resolvido pela A2. Verificação: a stack deste repositório
sobe sobre o volume que já existe, e o smoke passa contra ela.

**P8. CI sem repetição (Sonnet).** Separado do resto, para um commit próprio. Sai o gatilho `push: main` do `ci.yml`, e
o comentário do `paths-ignore` no `release.yml` deixa de dizer que o CI roda no push à `main`. O nome "Build e testes"
não muda. Verificação: `actionlint`. Consequência: um push à `main` que só mexe no que o `paths-ignore` lista não roda o
CI de novo; ele já rodou no PR.

Testes da A1 que mudam, e só estes:

| Passo | Teste | Motivo |
|---|---|---|
| P1 | `AuthDbSchemaTests`, a lista exata de colunas | duas colunas novas |
| P2 | `LoginUseCaseTests` e `RegisterUseCaseTests`, os que conferem revogar antes de criar | a ordem se inverte (D-17) |
| P2 | `DroppedConnectionTests.Tempo_esgotado_nao_e_repetido` | o contador passa a olhar só o `FOR UPDATE` de `SESSIONS` |
| P2 e P3 | `UseCaseTestBase` e os preparos que chamam `AddAsync` ou criam `Account` | assinaturas novas |
| P5 | `OpenApiTests`, as listas exatas de rotas, status e campos | duas rotas e dois campos |

## Testes

Banco e concorrência contra PostgreSQL real, em conexões separadas. Continuam as convenções da A1: hora por
`TimeProvider` de teste, "um instante" é 1 microssegundo, e o decorador do `IPasswordHasher` que chama o hasher real é o
único dublê do Identity autorizado. Aqui ele também serve para fazer algo acontecer no meio do cálculo do hash. Os
testes por HTTP de pausa, de simultaneidade e em rodadas aumentam `PasswordChangesPerMinute` e `RequestsPerMinute`, e
conferem o texto do 429, para não confundir o da pausa com o do limite por IP.

| Regra | Testes | Projeto |
|---|---|---|
| RN-02 na troca | 14, 15, 128 e 129 caracteres; senha comum e igual ao e-mail, também com maiúsculas trocadas; senha nova que só difere da atual em maiúsculas é aceita, e idêntica não; nenhuma destas recusas gasta tentativa nem calcula hash; a senha atual fora da RN-02 é conferida normalmente | Application, Api |
| RN-13 e RN-14 | nas duas rotas, `cross-site` e `same-site` dão 403 sem mudar nada, e `same-origin`, `none` e sem cabeçalho passam; o quinto e o sexto pedido de troca no mesmo minuto; o limite de troca não gasta o de login; 413 e 415 na troca; `no-store` nas duas rotas, no sucesso e nas recusas; as duas no OpenAPI | Api |
| RN-21, sucesso | 200 com o corpo da renovação e cookie novo; a sessão tem o mesmo id e o mesmo `STARTED_AT`; `Max-Age` perto do teto de 30 dias; as outras sessões dão 401, e as de outra conta continuam; a senha antiga não entra e a nova entra; o hash novo tem 220.000 iterações; o cookie anterior dá 409 sem `Set-Cookie` até 10 segundos | Api, Infrastructure |
| RN-21, recusas | cada linha da tabela de mensagens, com status, `fields`, cookie mantido ou apagado e o banco sem mudança; a ordem entre elas; token antigo depois de 10 segundos revoga a sessão e não troca a senha; e-mail de demonstração com maiúsculas trocadas; sem `DemoUser`, a mesma conta troca; conta sem senha continua sem senha | Application, Api |
| RN-22 | quarto e quinto erro; depois do quinto, 429 com a senha certa e com a errada; `Retry-After` no começo e no último instante; um instante antes do fim e no fim, já com a contagem em zero; tentativa na pausa não a estende; troca certa zera; renovar não zera; outra sessão da mesma conta não é pausada; pausada, a sessão renova e sai | Domain, Application, Api |
| D-18, mesmo trabalho | uma conferência e um cálculo de hash, contados pelo decorador, com a senha certa e com a errada, em três casos: sem interferência, pausa gravada durante o hash e token renovado durante o hash. Nos dois últimos, a resposta (429 e 409) é idêntica para a certa e a errada | Infrastructure, Api |
| `ToString` | o de `Account`, `PasswordCheck`, `PasswordHash` e `ChangePasswordRequest` não mostra e-mail, `CredentialStamp`, hash nem senha | Application |
| D-22, `Retry-After` | o `Map` conserva o valor, e ele não aparece no JSON | Application |
| RN-22 e RN-05 separadas | com o login bloqueado, a troca funciona e o bloqueio continua até o fim do prazo; cinco erros na troca não mudam `ACCESS_FAILED_COUNT` nem `LOCKOUT_END`, e o login entra | Api |
| RN-22, simultâneas | 20 senhas erradas na mesma sessão: cinco 400, quinze 429, uma pausa; a senha certa cuja conferência termina depois de a pausa ser gravada é recusada (pelo decorador do hasher) | Infrastructure, Api |
| RN-23, tudo ou nada | falha provocada em cada gravação (senha, token, outras sessões) por gatilho no banco: nada muda, e a senha antiga continua entrando | Infrastructure |
| RN-23, login em andamento | a senha é trocada no meio da conferência do hash do login: 401 comum, nenhuma sessão nova, e a do cookie recebido continua, e o log não tem "Login certo". No cadastro, com o dublê do repositório recusando a abertura, 409 | Infrastructure, Application, Api |
| RN-23 e RN-24, renovação simultânea | com a renovação de outro aparelho segurando a linha, a troca espera e a sessão renovada acaba; o mesmo quando a sessão vence durante a espera (D-16); renovações e trocas juntas por HTTP, em rodadas: no fim, só a sessão de quem trocou vale | Infrastructure, Api |
| RN-23, travas | dois aparelhos trocando a senha ao mesmo tempo: um 200 e um 401; um trocando e outro saindo de todos: um dá certo e o outro recebe 401; na mesma sessão, duas trocas juntas dão um 200 e um 409, com uma senha só gravada, e uma troca junto com uma renovação dá um 200 e um 409; logins junto com trocas; em rodadas, sem 500 e com `deadlocks` igual a zero em `pg_stat_database` | Api |
| RN-23, conexão derrubada | o interceptor derruba a conexão depois do commit da **gravação**, e não do da consulta, e o teste confere qual foi: a troca responde 200, com um só token válido, que é o entregue; o mesmo com duas quedas seguidas, a primeira depois do commit; um pedido novo com o cookie antigo dá 409, sem contar erro; o login abre uma sessão só; sair de todos termina com todas encerradas. Queda antes do commit: repete e grava uma vez | Infrastructure |
| RN-23, senha mudada por fora | `SECURITY_STAMP` alterado durante a conferência: 409, sem contar erro nem gravar | Infrastructure |
| RN-24 | 204 com o cookie apagado e todas as sessões encerradas, sem tocar nas de outra conta; sem cookie, token desconhecido, sessão vencida ou encerrada dão 401; token trocado dá 409 até 10 segundos sem encerrar nada, e depois encerra só a própria sessão | Application, Infrastructure, Api |
| RN-20 | cada evento novo, com o nível, o id e a quantidade de sessões, sem contar as já vencidas; o log do fluxo completo não tem senha atual, nova ou errada, tokens, cookies, e-mail nem `SECURITY_STAMP` | Api |
| RN-18 | `RateLimiting:PasswordChangesPerMinute` com zero, negativo e texto impede a partida | Api |
| Migração | banco levado de volta à `InitialCreate` pelo `IMigrator`, com conta e sessões: depois da migração, as sessões estão com contagem 0 e renovam (P1), e trocam a senha (P6); `INSERT` sem as colunas novas, como o da versão A1, funciona | Infrastructure |

## Critérios

Os da seção A2 do [ROADMAP](ROADMAP.md#a2-trocar-a-senha-e-sair-de-todos-os-aparelhos).

## Riscos aceitos

| Risco | Motivo |
|---|---|
| O token de acesso já emitido vale até expirar, no máximo 15 minutos: os outros aparelhos não caem na hora | A API valida sem consultar este serviço, como na A1. O `API.md` diz isso, porque o texto do front depende disso |
| Ninguém é avisado de que a senha mudou, e quem esqueceu a atual não a recupera | Não há envio de e-mail. O aviso é o ASVS 5.0, 6.3.7, nível 3 |
| Resposta perdida na rede: a senha pode ter mudado sem a pessoa saber | O `API.md` diz ao cliente para não repetir sozinho e orientar a entrar com a senha nova |
| Sair de todos não pede a senha, ao contrário do que diz o ASVS 5.0, 7.5.2, nível 2 | A ação derruba também quem a pediu: quem roubou a sessão não consegue expulsar o dono e continuar dentro |
| Quem copiou a sessão **e** sabe o e-mail pode sair de todos e manter o login bloqueado, errando a senha a cada 5 minutos: o dono fica do lado de fora enquanto isso durar | Na A1, o bloqueio era aceitável porque quem já estava dentro continuava; esta combinação tira isso. Exige um cookie roubado, que é `HttpOnly`, e não dá acesso à conta. Pedir a senha na saída de todos não fecharia o caso: a saída comum (RN-11) já encerra a sessão copiada sem pedir senha, e para quem usa um aparelho só o efeito é o mesmo. Protegeria só as sessões dos outros aparelhos |
| Sair de todos não impede quem sabe a senha de entrar de novo | É o papel da troca de senha. Um login que termina logo depois da saída de todos também fica de pé: a senha dele ainda vale |
| Quem roubou uma sessão pode testar senhas atuais: 5 a cada 5 minutos por sessão, no máximo 1.440 por dia, além das do login | Mesma ordem de grandeza aceita na A1. A senha tem no mínimo 15 caracteres, e o limite por IP também vale |
| Quem tem a sessão **e** a senha expulsa o dono, que não tem como recuperar a conta | Com a senha, já podia entrar quando quisesse. A saída é a recuperação por e-mail, sem fase definida |
| Qualquer pessoa que use a conta de demonstração derruba as outras com "sair de todos" | Só existe no Compose local, e a senha pública deixa entrar de novo |

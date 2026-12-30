# Especificação: serviço de login do Rende

Atualizada em 30/12/2026.

## Problema

O [Rende](https://github.com/matheuscardosolazzarini/renda-fixa-web) mostra uma carteira só, igual para quem abrir o
app. Para cada pessoa ter a sua, o sistema precisa saber quem está pedindo.

Este serviço guarda as contas, confere a senha e emite tokens de acesso assinados. A
[`renda-fixa-api`](https://github.com/matheuscardosolazzarini/renda-fixa-api) valida o token só com a chave pública,
sem chamar este serviço a cada pedido e sem nunca ver uma senha.

## Escopo

### Dentro do escopo

- Criar conta com e-mail e senha e já entrar.
- Entrar, renovar a sessão e sair.
- Trocar a senha, sabendo a atual, e sair de todos os aparelhos.
- Emitir o token de acesso (JWT) e publicar a chave pública (JWKS).
- Bloqueio temporário da conta e limite de pedidos por IP.
- Usuário de demonstração, só no Compose local.

### Fora do escopo

Do serviço, por enquanto. As pendências e o lugar de cada uma estão no [ROADMAP](ROADMAP.md).

- Validar o token na `renda-fixa-api` e separar os dados por usuário: é trabalho no repositório da API.
- Telas, rotas protegidas, proxy no Nginx e CSP completa: é trabalho no repositório do front.
- Login com Google. O modelo já aceita conta sem senha e guarda a tabela de logins externos, mas nada a usa (RN-19).
- Confirmação de e-mail, recuperação de senha, lista das sessões abertas, exclusão de conta, papéis e segundo fator.
- Filas e envio de e-mail.
- Troca programada da chave de assinatura e limpeza das sessões vencidas.

## Domínio

| Termo | O que é |
|---|---|
| Conta | E-mail e hash da senha. A senha pode faltar, para o login externo de uma fase futura |
| Sessão | Uma entrada da pessoa num navegador. Começa no login ou no cadastro e termina ao sair, vencer ou ser revogada |
| Token de renovação | Valor secreto que prova a sessão. Vive num cookie e é trocado a cada uso |
| Token de acesso | JWT de vida curta que o front manda à `renda-fixa-api` |

Uma conta pode ter várias sessões ao mesmo tempo, uma por navegador, sem limite de quantidade. Sair de uma não encerra
as outras; trocar a senha (RN-21) e sair de todos (RN-24), sim.

## Regras de negócio

**RN-01. E-mail.** Os espaços das pontas são ignorados. O e-mail tem no máximo 254 caracteres, só ASCII visível, um
único `@` com texto antes e, depois dele, um domínio com ponto que não começa nem termina em ponto. Dois e-mails que só
diferem em maiúsculas são o mesmo. Existe no máximo uma conta por e-mail, garantida pelo banco. A resposta mostra o
e-mail como foi cadastrado.

**RN-02. Senha.** De 15 a 128 caracteres, contados por ponto de código Unicode (um emoji simples conta como um). Não se
exige símbolo, número nem maiúscula. A senha é conferida exatamente como foi enviada: sem cortar, sem tirar espaços e
sem mudar maiúsculas. Uma senha só de espaços conta como não informada. O banco guarda só o hash.

A senha nova é recusada se for igual ao próprio e-mail ou se estiver na lista de senhas comuns embutida no serviço. As
duas comparações usam a senha inteira e não diferenciam maiúsculas: uma senha que apenas contém uma da lista é aceita.
O tamanho e estas duas recusas valem para toda senha nova: no cadastro, no usuário de demonstração e na troca de senha
(RN-21). Nunca valem no login (RN-04) nem para a senha atual informada na troca.

**RN-03. Cadastro.** Cria a conta e já abre uma sessão. E-mail já cadastrado responde 409. O cadastro é fechado por
padrão, e fechado responde 403 sem dizer se o e-mail existe. O 403 vem antes de conferir o e-mail e a senha. Só
`Registration:Enabled` com `true` o abre.

**RN-04. Login.** E-mail inexistente, senha errada, conta sem senha e conta bloqueada recebem a mesma resposta (status,
texto e cabeçalhos) depois do mesmo trabalho: uma busca, uma conferência de hash e um comando de gravação, que em conta
inexistente ou bloqueada não altera nada. O login não valida a senha pela RN-02, nem o tamanho, nem a lista: ele só a
confere com o hash da conta. Antes disso, só são recusados a senha não informada e o e-mail não informado ou malformado.

**RN-05. Bloqueio.** O quinto erro de senha seguido bloqueia a entrada na conta por 5 minutos. Um login certo zera a
contagem. Durante o bloqueio, nem a senha certa entra, e novas tentativas não contam nem estendem o prazo. No instante
em que os 5 minutos se completam, a conta volta a aceitar login, com a contagem em zero. Tentativas simultâneas são
todas contadas. O bloqueio não encerra as sessões já abertas.

**RN-06. Token de acesso.** JWT assinado com ES256, válido por 15 minutos. O cabeçalho leva `alg`, `typ` (`at+jwt`) e
`kid`; o conteúdo leva exatamente `iss`, `aud`, `sub` (id da conta), `jti`, `iat` e `exp`. Nenhum dado pessoal vai no
token.

**RN-07. Chave pública.** `GET /.well-known/jwks.json` publica a chave pública com `kty`, `crv`, `x`, `y`, `kid`, `use`
e `alg`, e nada mais. O `kid` é calculado da própria chave: a mesma chave tem sempre o mesmo `kid`.

**RN-08. Validade da sessão.** A sessão vence 7 dias depois do último uso ou 30 dias depois do login, o que vier
primeiro. Uso é o login, o cadastro ou uma troca de token. No instante exato do vencimento, a sessão já não vale.

**RN-09. Troca do token de renovação.** Cada renovação troca o token: o apresentado deixa de valer e um novo vai no
cookie. A troca é atômica. De dois pedidos simultâneos com o mesmo token, um troca e o outro cai na RN-10; nunca saem
dois tokens válidos.

**RN-10. Token já trocado.** Reapresentado até 10 segundos depois da troca (inclusive), responde 409 sem revogar e sem
mexer no cookie: são duas abas renovando juntas. Depois disso, a sessão inteira é revogada e a resposta é 401, porque
alguém pode ter copiado o token. Se a sessão já acabou, a resposta é 401 em qualquer caso.

**RN-11. Saída.** Revoga a sessão do cookie e apaga o cookie. Responde sucesso também sem cookie, com token desconhecido
ou com sessão já encerrada. Um token já trocado também encerra a sessão a que pertence. Um login ou cadastro que dá
certo também encerra a sessão do cookie que veio no pedido; um que falha não encerra nada.

**RN-12. Cookie.** O token de renovação só sai no cookie, nunca no corpo. O cookie é `HttpOnly`, `Secure`,
`SameSite=Strict`, com `Path=/api/auth`, sem `Domain`, e vence junto com a sessão. É apagado com os mesmos atributos.
Toda resposta 401 da renovação, da troca de senha e da saída de todos o apaga.

**RN-13. Pedido de outro site.** Renovação, saída, troca de senha e saída de todos recusam com 403 o pedido com
`Sec-Fetch-Site` igual a `cross-site` ou `same-site`, sem tocar na sessão. Sem o cabeçalho, o pedido segue.

**RN-14. Limite de pedidos.** Por IP e por minuto: 10 logins, 5 cadastros, 5 trocas de senha e 120 pedidos no total,
configuráveis. Acima do limite, 429 no envelope com `Retry-After`. `/health` não tem limite. O `X-Forwarded-For` só vale
quando vem de um proxy configurado.

**RN-15. Respostas.** Toda resposta usa o envelope da `renda-fixa-api`: `statusCode`, `success`, `message`, `data` e
`fields`. A `message` é um texto para uma pessoa comum. Exceções: `/health` (texto puro), o JWKS e o OpenAPI (formatos
próprios), o 204 (sem corpo) e o 400 por `Host` recusado (sem corpo, porque quem responde é o filtro do framework). Toda
resposta de `/api/auth` leva `Cache-Control: no-store`.

O que o servidor web recusa antes de o serviço ver o pedido fica fora das duas regras e sai sem corpo e sem `no-store`:
400 (linha ou cabeçalho malformado), 414 (URL grande demais), 431 (cabeçalhos grandes demais) e 505 (versão de HTTP
recusada). Essas respostas não têm token nem dado de conta (decisão de 24/12/2026).

**RN-16. Usuário de demonstração.** Criado na partida só se `DemoUser:Email` e `DemoUser:Password` estiverem
configurados, mesmo com o cadastro fechado. Os dois seguem a RN-01 e a RN-02. Se o e-mail já tem conta, nada muda, nem a
senha. Enquanto o e-mail estiver configurado, a senha dessa conta não pode ser trocada (RN-21). Só o
`docker-compose.yml` os define, com valores públicos. Cada partida com ele configurado deixa um aviso no log.

**RN-17. Chave de assinatura.** Lida do arquivo indicado em `SigningKey:Path`: PEM com chave privada EC P-256. Sem ela,
o serviço não sobe. Com `SigningKey:GenerateIfMissing` igual a `true`, o arquivo ausente é gerado na primeira partida.
Um arquivo que existe nunca é sobrescrito, nem inválido. Só o Compose liga essa opção.

**RN-18. Configuração inválida.** Impede a partida, com mensagem direta na saída de erro e código de saída 1. A mensagem
diz qual chave está errada e não repete o valor.

**RN-19. Login externo (futuro).** Um login externo nunca é vinculado sozinho a uma conta que já existe por ter o mesmo
e-mail. O vínculo só pode ser pedido por quem já entrou na conta.

**RN-20. Registro.** O log tem conta criada, login certo e recusado (com o motivo), bloqueio, reuso de token, saída,
senha trocada, senha atual errada, pausa da troca de senha e saída de todos, com o id da conta quando ela existe. A
troca de senha e a saída de todos dizem quantas sessões acabaram. Nunca tem senha, token, cookie, chave, connection
string nem e-mail: há quem digite a senha no campo do e-mail.

**RN-21. Troca de senha.** Quem prova a sessão é o cookie de renovação, como na renovação e na saída. O pedido leva a
senha atual e a nova. Deu certo: a senha muda, todas as **outras** sessões da conta acabam, sem opção de mantê-las, e o
token desta é trocado como numa renovação (RN-09), com o mesmo corpo e o cookie novo. Esta sessão continua a mesma: o
teto de 30 dias dela não recomeça, e outra aba com o cookie anterior cai na RN-10.

Um corpo que não dá para ler responde 400 antes de tudo. Depois, as recusas são conferidas nesta ordem, e nenhuma troca
a senha, troca o token ou encerra outra sessão:

1. Sem cookie, token desconhecido, sessão encerrada ou token já trocado: as respostas da renovação, com a RN-10 e a
   RN-12.
2. Conta de demonstração (o e-mail de `DemoUser:Email`, quando configurado): 403. A senha dela é pública e não há
   recuperação: quem a trocasse trancaria os outros para fora.
3. Conta sem senha: 403, sem criar senha.
4. Troca pausada (RN-22): 429.
5. Senha atual não informada: 400 com `fields` igual a `currentPassword`. Senha nova fora da RN-02 ou igual à atual: 400
   com `newPassword`. Nenhuma das duas gasta tentativa. A comparação da nova com a atual usa só os dois valores do
   pedido, então não revela qual é a senha da conta.
6. Senha atual errada: 400 com `currentPassword`, nunca 401, que o front lê como sessão encerrada. Conta na RN-22.

O trabalho feito é o mesmo para a senha atual certa e a errada: quando a resposta não diz qual era, o tempo também não
diz.

**RN-22. Limite de erros da senha atual.** Vale por sessão. O quinto erro seguido pausa a troca de senha naquela sessão
por 5 minutos: o próprio quinto erro ainda responde 400, e dali em diante a resposta é 429 com `Retry-After`, mesmo com
a senha certa. Tentativas durante a pausa não contam nem estendem o prazo. No instante em que os 5 minutos se completam,
a troca volta, com a contagem em zero. Uma troca que dá certo também zera; uma renovação, não. Tentativas simultâneas
são todas contadas. A pausa não encerra a sessão e não impede renovar nem sair.

A contagem é separada da RN-05 nos dois sentidos: errar aqui não bloqueia o login, e o bloqueio do login não impede a
troca nem é desfeito por ela.

**RN-23. Troca de senha sem meio-termo.** A senha nova, a troca do token e o fim das outras sessões são gravados juntos,
ou nada é gravado. Depois da troca, nenhuma sessão aberta com a senha antiga vale: nem a que estava renovando naquele
momento, nem a de um login que conferiu a senha antiga e ainda não tinha aberto a sessão, que recebe a recusa comum da
RN-04. Se a senha da conta mudar no meio do pedido e a sessão continuar valendo, a resposta é 409, sem gravar nada nem
contar erro. Se a conexão com o banco cair depois de gravada a troca, a repetição reconhece o que ela mesma gravou e
responde o sucesso: nunca "senha atual errada", nem outro erro contado.

**RN-24. Sair de todos.** Encerra todas as sessões da conta, inclusive a deste aparelho, responde 204 e apaga o cookie.
Ao contrário da saída (RN-11), exige uma sessão válida: nos outros casos responde como a renovação, e um token antigo
não derruba as demais. Não pede a senha.

## Rotas

| Rota | Sucesso | Erros próprios |
|---|---|---|
| `POST /api/auth/register` | 201, com corpo e cookie | 400, 403 fechado, 409 e-mail já cadastrado |
| `POST /api/auth/login` | 200, com corpo e cookie | 400, 401 |
| `POST /api/auth/refresh` | 200, com corpo e cookie novo | 401, 403 outro site, 409 trocado há pouco |
| `POST /api/auth/logout` | 204, apaga o cookie | 403 outro site |
| `POST /api/auth/change-password` | 200, com corpo e cookie novo | 400, 401, 403 outro site, conta de demonstração ou sem senha, 409 trocado há pouco ou senha mudada no meio, 429 troca pausada |
| `POST /api/auth/logout-all` | 204, apaga o cookie | 401, 403 outro site, 409 trocado há pouco |
| `GET /.well-known/jwks.json` | 200 | |
| `GET /health` | 200, `Healthy`, sem consultar o banco | |

As seis primeiras também respondem 429 pelo limite de pedidos; `register`, `login` e `change-password`, que leem corpo,
413 e 415. O corpo de `change-password` é `{ "currentPassword": "...", "newPassword": "..." }`. Corpo de sucesso de
`register`, `login`, `refresh` e `change-password`:

```json
{
  "statusCode": 200,
  "success": true,
  "message": null,
  "data": {
    "accessToken": "eyJ...",
    "expiresAt": "2026-12-24T12:15:00+00:00",
    "user": { "id": "7c1f0e52-3a4b-4e0d-9b8a-2d5c6f1a9e01", "email": "pessoa@example.com" }
  },
  "fields": []
}
```

## Decisões técnicas

| Decisão | Escolha e motivo |
|---|---|
| Plataforma | .NET 10 (LTS, com suporte até 14/11/2028), ASP.NET Core, EF Core. O .NET 11 já saiu, mas não é LTS |
| Banco | PostgreSQL 16, separado do banco da `renda-fixa-api`: as senhas não ficam ao lado dos dados da carteira |
| Contas | ASP.NET Core Identity com `UserManager` e endpoints próprios. O `MapIdentityApi` foi descartado: o token dele não é JWT, e a API não conseguiria validá-lo pela chave pública |
| Senha | Mínimo de 15 caracteres e lista de senhas comuns, decididos em 24/12/2026. A senha é o único fator, e para esse caso o NIST SP 800-63B-4 exige os dois. A lista vai embutida, sem pacote nem chamada externa |
| Assinatura | ES256, assimétrica: a API valida com a chave pública e não consegue emitir token |
| Migração | Separada da partida, na imagem `-migrator`, como na `renda-fixa-api` |
| Tamanho do corpo | 16 KB para o serviço inteiro, como na `renda-fixa-api` |
| Hosts permitidos | `localhost`, `127.0.0.1`, `[::1]` e `auth`, o nome do serviço na rede do Compose. Lista vazia impede a partida |
| OpenAPI | O nativo do ASP.NET Core, só em `Development` |

## Decisões em aberto

Nenhuma no momento. Uma decisão nova entra aqui com a fase que depende dela. Ao decidir, registre a escolha na regra e
remova o item desta lista.

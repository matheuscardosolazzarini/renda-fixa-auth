# Contrato da API

Para quem consome o serviço: o front e a `renda-fixa-api`. Rotas, corpos, erros, cookie e token. A fonte das regras é a
[especificação](ESPECIFICACAO.md), que as numera de RN-01 a RN-20; os números citados aqui são os dela. Para subir o
serviço, veja [EXECUCAO.md](EXECUCAO.md).

Os exemplos têm a forma exata das respostas do serviço rodando no Compose local. Datas, ids e valores são de exemplo, e
tokens e cookies estão cortados.

**Índice**

- [Rotas](#rotas)
- [Envelope de resposta](#envelope-de-resposta)
- [Cadastro](#cadastro)
- [Login](#login)
- [Renovação](#renovação)
- [Saída](#saída)
- [Cookie do token de renovação](#cookie-do-token-de-renovação)
- [Token de acesso](#token-de-acesso)
- [Chave pública (JWKS)](#chave-pública-jwks)
- [Limite de pedidos](#limite-de-pedidos)
- [Pedido de outro site](#pedido-de-outro-site)
- [Rotas de apoio](#rotas-de-apoio)

## Rotas

| Rota | Sucesso | Erros próprios | Também pode responder |
|---|---|---|---|
| `POST /api/auth/register` | 201, com corpo e cookie | 400, 403 (cadastro fechado), 409 (e-mail já cadastrado) | 413, 415, 429 |
| `POST /api/auth/login` | 200, com corpo e cookie | 400, 401 | 413, 415, 429 |
| `POST /api/auth/refresh` | 200, com corpo e cookie novo | 401, 403 (outro site), 409 (token trocado há pouco) | 429 |
| `POST /api/auth/logout` | 204, sem corpo, apaga o cookie | 403 (outro site) | 429 |
| `GET /.well-known/jwks.json` | 200, chave pública | | |
| `GET /health` | 200, texto `Healthy` | | |
| `GET /openapi/v1.json` | 200, só em `Development` | | |

Rotas que não existem, métodos errados e outros erros do framework saem no envelope abaixo (404, 405, 415, 413).

## Envelope de resposta

Toda resposta JSON do serviço tem o mesmo formato da `renda-fixa-api`:

```json
{
  "statusCode": 400,
  "success": false,
  "message": "Informe o e-mail.",
  "data": null,
  "fields": ["email"]
}
```

- `statusCode` repete o status HTTP.
- `success` é `true` só nas respostas de 2xx.
- `message` é um texto para a pessoa final. Nos sucessos, é `null`.
- `data` leva o corpo de sucesso, ou `null` em erro.
- `fields` lista os campos do pedido que causaram o erro, com os nomes do JSON (`email`, `password`). Vazia quando o
  erro não é de um campo.

Exceções ao envelope:

- `204` não tem corpo.
- `/health` responde texto puro.
- O JWKS e o OpenAPI têm formato próprio, sem o envelope.
- O `400` por `Host` recusado não tem corpo, porque quem recusa é o filtro do framework antes de chegar ao serviço.
- O que o servidor web recusa antes de o serviço ver o pedido também sai sem corpo: `400` por linha ou cabeçalho
  malformado, `414` por URL grande demais, `431` por cabeçalhos grandes demais e `505` por versão de HTTP recusada.

Toda resposta de `/api/auth` leva `Cache-Control: no-store`, inclusive os erros. Só ficam de fora as recusas do servidor
web, do último item acima.

Os textos de erro do framework (404, 405, 413, 415) são os mesmos da `renda-fixa-api`. Um corpo JSON que não dá para ler
responde 400 com `Não conseguimos ler os dados enviados. Confira e tente de novo.` Quando dá para apontar o campo, como
num valor de tipo errado ou num corpo cortado em `{"email":`, a mensagem é `Confira o e-mail: o valor enviado não é
válido.` ou `Confira a senha: o valor enviado não é válido.`, com o campo em `fields`.

## Cadastro

`POST /api/auth/register` cria a conta e já abre a sessão. O corpo precisa ser `application/json`.

```json
{ "email": "pessoa@example.com", "password": "uma senha com 15 ou mais" }
```

Resposta `201`, com o token de acesso no corpo e o token de renovação só no cookie:

```json
{
  "statusCode": 201,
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

O `email` do corpo é o que a pessoa digitou, sem os espaços das pontas. Dois e-mails que só diferem em maiúsculas são a
mesma conta (RN-01).

| Situação | Status | `message` | `fields` |
|---|---|---|---|
| `email` não informado | 400 | Informe o e-mail. | `email` |
| `email` malformado | 400 | Confira o e-mail: ele precisa ser parecido com nome@exemplo.com. | `email` |
| `password` não informada (ou só espaços) | 400 | Informe a senha. | `password` |
| Senha com menos de 15 caracteres | 400 | A senha precisa ter pelo menos 15 caracteres. | `password` |
| Senha com mais de 128 caracteres | 400 | A senha pode ter no máximo 128 caracteres. | `password` |
| Senha igual ao e-mail (sem diferenciar maiúsculas) | 400 | A senha não pode ser igual ao e-mail. | `password` |
| Senha da lista de senhas comuns | 400 | Esta senha é muito comum. Escolha outra. | `password` |
| Cadastro fechado (`Registration:Enabled` diferente de `true`) | 403 | O cadastro de novas contas está fechado no momento. | |
| E-mail já cadastrado | 409 | Já existe uma conta com este e-mail. Entre com a sua senha. | `email` |

O 403 vem antes de qualquer conferência do e-mail e da senha, e não diz se o e-mail existe (RN-03). O 409 diz que o
e-mail existe: sem envio de e-mail não há outro jeito de avisar só o dono (ver os
[riscos aceitos](SPEC-A1-EXECUCAO.md#riscos-aceitos)).

As regras de senha (tamanho, igual ao e-mail, lista) valem só aqui e no usuário de demonstração, nunca no login (RN-02).

## Login

`POST /api/auth/login` confere a senha de uma conta existente e abre uma sessão nova.

```json
{ "email": "pessoa@example.com", "password": "uma senha com 15 ou mais" }
```

Resposta `200`, com o mesmo corpo do cadastro (`accessToken`, `expiresAt` e `user`) e o cookie novo.

| Situação | Status | `message` | `fields` |
|---|---|---|---|
| `email` não informado ou malformado | 400 | o mesmo texto do cadastro | `email` |
| `password` não informada | 400 | Informe a senha. | `password` |
| E-mail inexistente, senha errada, conta sem senha ou conta bloqueada | 401 | E-mail ou senha incorretos. Depois de várias tentativas seguidas, a entrada fica bloqueada por alguns minutos. | |

As quatro recusas de `401` têm o mesmo status, o mesmo texto e os mesmos cabeçalhos, e fazem o mesmo trabalho no banco e
na conferência do hash (RN-04). Quem chama não consegue dizer, pela resposta, se a conta existe ou se está bloqueada.

**Bloqueio (RN-05).** O quinto erro de senha seguido bloqueia a entrada na conta por 5 minutos. Durante o bloqueio, nem
a senha certa entra, e as tentativas não estendem o prazo. Depois dos 5 minutos, a conta volta a aceitar login. Um login
certo zera a contagem. O bloqueio não encerra as sessões que já estavam abertas. O cliente não recebe um aviso separado
para o bloqueio: a mensagem do `401` já diz que várias tentativas bloqueiam a entrada por alguns minutos.

Uma senha com menos de 15 caracteres não recebe o erro de tamanho no login: ela só é conferida com o hash, e dá `401`.

## Renovação

`POST /api/auth/refresh` não tem corpo. O token de renovação vem no cookie, e o navegador o envia sozinho. A resposta de
sucesso é igual à do login, com um token de acesso novo e um cookie novo.

```json
{
  "statusCode": 200,
  "success": true,
  "message": null,
  "data": {
    "accessToken": "eyJ...",
    "expiresAt": "2026-12-24T12:30:00+00:00",
    "user": { "id": "7c1f0e52-3a4b-4e0d-9b8a-2d5c6f1a9e01", "email": "pessoa@example.com" }
  },
  "fields": []
}
```

Cada renovação troca o token de renovação. O token que chegou deixa de valer, e o cookie passa a ter o novo (RN-09). O
cliente deve trocar o token de acesso que tem pelo do corpo, e guardar o `expiresAt` para renovar antes do vencimento.

| Situação | Status | `message` | Cookie |
|---|---|---|---|
| Sem cookie, token desconhecido, ou sessão vencida ou encerrada | 401 | Sua sessão terminou. Entre de novo. | apagado |
| Token já trocado há 10 segundos ou menos | 409 | Sua sessão acabou de ser renovada em outra aba. Tente de novo. | mantido |
| Token já trocado há mais de 10 segundos | 401 | Sua sessão terminou. Entre de novo. | apagado, e a sessão inteira é revogada |
| Pedido de outro site | 403 | Este pedido só pode ser feito pelo próprio Rende. | mantido |

**O que o cliente faz com o 409.** O 409 quer dizer que outra aba, ou outro pedido do mesmo navegador, acabou de renovar
a sessão. Nesse caso o navegador já tem o cookie novo. O cliente espera um instante e repete a renovação, sem apagar o
cookie e sem mandar a pessoa entrar de novo. Se o cookie que o navegador tem ainda é o antigo, a repetição também dá 409
ou, depois de 10 segundos, 401.

**Segundo 409 seguido.** Com três ou mais abas renovando juntas, a repetição de uma pode encontrar o token que a
repetição de outra acabou de trocar. A sessão continua válida. O cliente mantém o cookie, não pede a senha e tenta de
novo depois de uma espera curta e variável, para as abas não repetirem juntas outra vez. Depois de algumas tentativas,
mostra um erro temporário, e não a tela de entrada: só o 401 encerra a sessão.

**Renovação sem resposta.** O cliente não deve repetir sozinho uma renovação que ficou sem resposta depois de 10
segundos. O servidor pode já ter trocado o token, e aí a repetição conta como reuso e revoga a sessão.

**O que o cliente faz com o 401.** Quando a renovação dá 401, o cookie já foi apagado. O cliente leva a pessoa para a
tela de entrada e não tenta renovar de novo.

**Reuso de token.** Um token já trocado, apresentado depois dos 10 segundos, revoga a sessão inteira, porque alguém pode
tê-lo copiado (RN-10). Quem estava logado nesse navegador precisa entrar de novo. Outras sessões da mesma conta, em
outros navegadores, continuam abertas.

## Saída

`POST /api/auth/logout` revoga a sessão do cookie e apaga o cookie. Não tem corpo.

- `204` sem corpo, com `Set-Cookie` apagando o cookie.
- Responde `204` também sem cookie, com token desconhecido ou com sessão já encerrada (RN-11).
- `403` para pedido de outro site, sem tocar na sessão nem no cookie.

Sair de um navegador não encerra as sessões da mesma conta em outros navegadores.

## Cookie do token de renovação

O token de renovação sai só no cookie. Nunca vai no corpo de resposta (RN-12).

Nome: `__Secure-rende-refresh`.

Atributos de uma resposta que cria ou troca o cookie:

```
Set-Cookie: __Secure-rende-refresh=...; max-age=604799; path=/api/auth; secure; samesite=strict; httponly
```

O valor de `max-age` é o tempo que falta até o vencimento da sessão. Pouco abaixo de 604800 (7 dias) é o normal logo
depois do login.

| Atributo | Valor | Motivo |
|---|---|---|
| `HttpOnly` | sim | JavaScript da página não lê o cookie |
| `Secure` | sim | só vai em HTTPS; alguns navegadores tratam `localhost` como confiável e o aceitam em `http` |
| `SameSite` | `Strict` | o navegador não manda o cookie em pedido de outro site |
| `Path` | `/api/auth` | o cookie só vai para as rotas de autenticação |
| `Domain` | ausente | o cookie vale só para o endereço que o criou |
| `Max-Age` | até o vencimento da sessão | vence junto com a sessão (RN-08) |

O prefixo `__Secure-` faz o navegador recusar um cookie sem `Secure`. Ele não é `__Host-` porque este cookie não usa
`Path=/` (ver os [riscos aceitos](SPEC-A1-EXECUCAO.md#riscos-aceitos)).

Quando o cookie é trocado, apagado ou mantido:

| Resposta | Cookie |
|---|---|
| `201` do cadastro, `200` do login e `200` da renovação | criado ou trocado, com `Max-Age` até o vencimento da sessão |
| `204` da saída | apagado |
| `401` da renovação | apagado |
| `409` da renovação | mantido, sem `Set-Cookie` |
| `400`, `403` e `409` do cadastro; `400` e `401` do login | mantido, sem `Set-Cookie` |
| `403` de pedido de outro site | mantido, sem `Set-Cookie` |
| `429` de cadastro, login, renovação e saída | mantido, sem `Set-Cookie` |
| Outros erros: `404`, `405`, `408`, `413`, `415` e `500` | mantido, sem `Set-Cookie` |

O apagamento usa os mesmos atributos da criação, com valor vazio e `expires` no passado:

```
Set-Cookie: __Secure-rende-refresh=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/api/auth; secure; samesite=strict; httponly
```

## Token de acesso

É o JWT que o front manda à `renda-fixa-api`, no cabeçalho `Authorization: Bearer`. Vale 15 minutos (RN-06). A resposta
de login, cadastro e renovação traz o token em `accessToken` e o instante do vencimento em `expiresAt`. O `expiresAt`
é o mesmo instante do `exp` do token.

Cabeçalho:

```json
{ "alg": "ES256", "kid": "...", "typ": "at+jwt" }
```

Conteúdo: exatamente estas claims, sem nenhum dado pessoal além do id da conta. A ordem no JSON não é contrato.

```json
{
  "aud": "rende-api",
  "iss": "rende-auth",
  "exp": 1798034100,
  "iat": 1798033200,
  "sub": "7c1f0e52-3a4b-4e0d-9b8a-2d5c6f1a9e01",
  "jti": "..."
}
```

- `iss` é `rende-auth` e `aud` é `rende-api`, nos valores de `Jwt:Issuer` e `Jwt:Audience`.
- `sub` é o id da conta. `jti` identifica o token e não é segredo.
- `exp - iat` é 900 segundos. Não há `nbf`.
- O token é válido até `exp` mesmo depois de uma saída. A API não consulta este serviço a cada pedido, então o token
  vale até vencer, no máximo 15 minutos (ver os [riscos aceitos](SPEC-A1-EXECUCAO.md#riscos-aceitos)).

### Como validar na API

A `renda-fixa-api` valida o token só com a chave pública do JWKS, sem chamar este serviço. Para aceitar um token, ela
confere:

1. O `alg` do cabeçalho é `ES256`. Qualquer outro valor, inclusive `none` e `HS256`, é recusado.
2. O `typ` do cabeçalho é `at+jwt` (RFC 8725, 3.11). Outro token assinado com a mesma chave não passa.
3. O `kid` do cabeçalho existe no JWKS, e a assinatura confere com a chave desse `kid`.
4. `iss` é `rende-auth` e `aud` é `rende-api`.
5. `exp` não passou. O token deixa de valer depois do `exp`. A validação não deve aceitar tolerância de relógio.

As fontes são a [RFC 7519](https://www.rfc-editor.org/rfc/rfc7519) e a [RFC
8725](https://www.rfc-editor.org/rfc/rfc8725).

## Chave pública (JWKS)

`GET /.well-known/jwks.json` publica a chave pública que confere a assinatura. Não tem envelope, e cada chave tem
exatamente estes campos (RN-07):

```json
{
  "keys": [
    {
      "kty": "EC",
      "crv": "P-256",
      "x": "...",
      "y": "...",
      "kid": "...",
      "use": "sig",
      "alg": "ES256"
    }
  ]
}
```

O `kid` é o thumbprint da própria chave (RFC 7638). A mesma chave tem sempre o mesmo `kid`, inclusive depois de
reiniciar o serviço. Uma troca de chave muda o `kid`. A troca programada de chave está fora desta fase (ver a
especificação).

## Limite de pedidos

O limite é por IP, em janelas fixas de 1 minuto (RN-14):

| Limite | Padrão | Vale para |
|---|---|---|
| Logins | 10 por minuto | `POST /api/auth/login` |
| Cadastros | 5 por minuto | `POST /api/auth/register` |
| Total | 120 por minuto | todos os pedidos, exceto `/health` |

Acima do limite, a resposta é `429` no envelope, com o cabeçalho `Retry-After` em segundos:

```json
{
  "statusCode": 429,
  "success": false,
  "message": "Foram muitas tentativas de entrar em pouco tempo. Espere um minuto e tente de novo.",
  "data": null,
  "fields": []
}
```

Os textos de `429` são três: um para cada limite (login, cadastro e total). O `X-Forwarded-For` só conta quando o pedido
vem de um proxy configurado em `ForwardedHeaders:KnownNetworks` (ver [EXECUCAO.md](EXECUCAO.md#proxy)).

## Pedido de outro site

A renovação e a saída recusam com `403` o pedido que o navegador marca como vindo de outro site (RN-13). A recusa
acontece antes de qualquer coisa tocar a sessão ou o cookie.

| `Sec-Fetch-Site` | Resultado |
|---|---|
| `cross-site` ou `same-site` | 403 |
| `same-origin`, `none` ou ausente | o pedido segue |

Login e cadastro não têm essa conferência. Eles só aceitam `application/json`, e um site alheio não envia esse tipo sem
permissão de CORS, que o serviço não dá.

## Rotas de apoio

**`GET /health`** responde `200` com o texto `Healthy` enquanto o processo está de pé. `HEAD` responde o mesmo, sem
corpo. Não consulta o banco e não tem limite de pedidos.

**`GET /openapi/v1.json`** é o documento OpenAPI. Só existe com `ASPNETCORE_ENVIRONMENT=Development`. Fora dele, a rota
dá `404` no envelope. O Compose local roda em `Development`, então o documento responde lá.

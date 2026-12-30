# Contrato da API

Para quem consome o serviço: o front e a `renda-fixa-api`. Rotas, corpos, erros, cookie e token. A fonte das regras é a
[especificação](ESPECIFICACAO.md), que as numera de RN-01 a RN-24; os números citados aqui são os dela. Para subir o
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
- [Troca de senha](#troca-de-senha)
- [Saída de todos os aparelhos](#saída-de-todos-os-aparelhos)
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
| `POST /api/auth/change-password` | 200, com corpo e cookie novo | 400, 401, 403 (outro site, demonstração, sem senha), 409, 429 (troca pausada) | 413, 415, 429 |
| `POST /api/auth/logout-all` | 204, sem corpo, apaga o cookie | 401, 403 (outro site), 409 (token trocado há pouco) | 429 |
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
- `fields` lista os campos do pedido que causaram o erro, com os nomes do JSON (`email`, `password`,
  `currentPassword` e `newPassword`). Vazia quando o erro não é de um campo.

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
válido.` ou `Confira a senha: o valor enviado não é válido.`, com o campo em `fields`. Na troca de senha, os textos são
`Confira a senha atual: o valor enviado não é válido.` e `Confira a senha nova: o valor enviado não é válido.`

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

As regras de senha (tamanho, igual ao e-mail, lista) valem para toda senha nova: aqui, no usuário de demonstração e na
[troca de senha](#troca-de-senha). Nunca valem no login (RN-02).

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

Se a senha da conta é trocada enquanto o login a confere, a resposta é o mesmo `401`, e nenhuma sessão é aberta (RN-23).
A pessoa entra com a senha nova.

**Bloqueio (RN-05).** O quinto erro de senha seguido bloqueia a entrada na conta por 5 minutos. Durante o bloqueio, nem
a senha certa entra, e as tentativas não estendem o prazo. Depois dos 5 minutos, a conta volta a aceitar login. Um login
certo zera a contagem. O bloqueio não encerra as sessões que já estavam abertas, nem impede quem está dentro de [trocar
a senha](#troca-de-senha). O cliente não recebe um aviso separado para o bloqueio: a mensagem do `401` já diz que várias
tentativas bloqueiam a entrada por alguns minutos.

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

Sair de um navegador não encerra as sessões da mesma conta em outros navegadores. Para isso, há a [saída de todos os
aparelhos](#saída-de-todos-os-aparelhos).

## Troca de senha

`POST /api/auth/change-password` troca a senha de quem já está dentro. Quem prova a sessão é o cookie do token de
renovação, e não o token de acesso: o serviço não olha o cabeçalho `Authorization`. O corpo precisa ser
`application/json`.

```json
{ "currentPassword": "a senha de agora", "newPassword": "outra senha com 15 ou mais" }
```

Resposta `200`, com o mesmo corpo e o mesmo tipo de cookie da renovação:

```json
{
  "statusCode": 200,
  "success": true,
  "message": null,
  "data": {
    "accessToken": "eyJ...",
    "expiresAt": "2026-12-24T12:45:00+00:00",
    "user": { "id": "7c1f0e52-3a4b-4e0d-9b8a-2d5c6f1a9e01", "email": "pessoa@example.com" }
  },
  "fields": []
}
```

Com o `200`:

- A senha antiga não entra mais, e a nova entra.
- Todas as **outras** sessões da conta acabam, sem opção de mantê-las (RN-21).
- Esta sessão continua a mesma, com o token de renovação trocado. O teto de 30 dias dela não recomeça.
- O cliente troca o token de acesso que tem pelo do corpo, como na renovação. Outra aba que renove com o cookie anterior
  recebe o `409` por até 10 segundos; depois disso, o reuso revoga a sessão (RN-10).

**Os outros aparelhos caem em até 15 minutos, e não na hora.** A renovação deles passa a dar `401` imediatamente, mas o
token de acesso que cada um já tem continua valendo na API até vencer (ver os [riscos
aceitos](SPEC-A2-EXECUCAO.md#riscos-aceitos)). O texto que o cliente mostra à pessoa não deve prometer mais que isso.

A senha nova segue as regras do cadastro (RN-02) e precisa ser diferente da atual. A atual é só conferida com o hash.

### Recusas

Nenhuma destas respostas troca a senha, troca o token ou encerra outra sessão. A única sessão que uma recusa encerra é a
do próprio token reapresentado depois de 10 segundos.

| Situação | Status | `message` | `fields` | Cookie |
|---|---|---|---|---|
| Sem cookie, token desconhecido, sessão vencida ou encerrada, ou token trocado há mais de 10 segundos | 401 | Sua sessão terminou. Entre de novo. | | apagado |
| Token trocado há 10 segundos ou menos | 409 | Sua sessão acabou de ser renovada em outra aba. Tente de novo. | | mantido |
| Conta de demonstração (o e-mail de `DemoUser:Email`) | 403 | A senha da conta de demonstração não pode ser trocada. | | mantido |
| Conta sem senha | 403 | Esta conta não tem senha para trocar. | | mantido |
| Troca pausada nesta sessão | 429 | A troca de senha está pausada, porque a senha atual foi informada errada várias vezes. Espere alguns minutos e tente de novo. | | mantido |
| `currentPassword` não informada (ou só espaços) | 400 | Informe a senha atual. | `currentPassword` | mantido |
| `newPassword` não informada (ou só espaços) | 400 | Informe a senha nova. | `newPassword` | mantido |
| Senha nova com menos de 15 caracteres | 400 | A senha precisa ter pelo menos 15 caracteres. | `newPassword` | mantido |
| Senha nova com mais de 128 caracteres | 400 | A senha pode ter no máximo 128 caracteres. | `newPassword` | mantido |
| Senha nova igual ao e-mail (sem diferenciar maiúsculas) | 400 | A senha não pode ser igual ao e-mail. | `newPassword` | mantido |
| Senha nova da lista de senhas comuns | 400 | Esta senha é muito comum. Escolha outra. | `newPassword` | mantido |
| Senha nova igual à atual | 400 | A senha nova precisa ser diferente da atual. | `newPassword` | mantido |
| Senha atual errada | 400 | A senha atual está incorreta. Depois de várias tentativas seguidas, a troca fica pausada por alguns minutos. | `currentPassword` | mantido |
| A senha da conta mudou durante o pedido | 409 | A senha desta conta acabou de mudar. Tente de novo. | | mantido |

A ordem das conferências é a da tabela: sessão, conta de demonstração, conta sem senha, pausa, campos e senha atual. Sai
o primeiro problema. Antes delas vêm o [limite por IP](#limite-de-pedidos), o [pedido de outro
site](#pedido-de-outro-site) (`403`) e a leitura do corpo (`400`, `413` ou `415`).

A senha atual errada responde `400`, **nunca `401`**: a sessão continua válida, e o cliente não deve mandar a pessoa
para a tela de entrada.

### O que o cliente faz com cada recusa

| Resposta | O que fazer |
|---|---|
| `401` | O cookie já foi apagado. Levar a pessoa para a tela de entrada, sem repetir |
| `409` de token trocado há pouco | Esperar um instante e enviar de novo, uma vez, com o cookie atual, sem pedir a senha outra vez. Num segundo `409`, mostrar um erro temporário e manter a sessão. Não reenviar se outra troca deste navegador está em andamento ou já deu certo: a senha pode já ser a nova |
| `409` de senha mudada | Mostrar a mensagem e deixar a pessoa conferir a senha atual e tentar de novo. Não repetir sozinho |
| `403` de demonstração ou de conta sem senha | Mostrar a mensagem. Repetir não adianta |
| `403` de outro site | Não acontece num pedido do próprio app. Mostrar a mensagem |
| `429` | Mostrar a mensagem e só liberar o envio depois do `Retry-After`. A sessão continua: não apagar nada nem mandar entrar |
| `400` | Mostrar a mensagem junto do campo de `fields` |
| `413` e `415` | Erro de quem programa o cliente: conferir o corpo e o `Content-Type` |
| `500`, ou nenhuma resposta | Ver [abaixo](#sem-resposta-ou-com-500) |

Repetir depois de um `409` só vale para um pedido que teve resposta. Sem resposta, o cliente não repete.

O cliente bloqueia o envio duplo do formulário. No segundo envio, a senha digitada como atual já é a antiga: a resposta
seria "senha atual incorreta", contada como erro, embora a troca tenha dado certo.

### Pausa da troca (RN-22)

O quinto erro seguido da senha atual, na mesma sessão, pausa a troca naquela sessão por 5 minutos. O quinto pedido ainda
responde o `400` de senha errada; o `429` começa no seguinte, mesmo com a senha certa. Tentativas durante a pausa não
contam nem a estendem. No fim dos 5 minutos a contagem volta a zero. Uma troca que dá certo também zera; uma renovação,
não. A pausa não encerra a sessão, não impede renovar nem sair, não atinge as outras sessões da conta e não se soma ao
[bloqueio do login](#login): um não mexe no outro.

**Os dois `429` da troca.** O da pausa e o do limite por IP têm o mesmo status e o mesmo envelope, com `fields` vazia, e
só o texto os distingue:

| `429` | `message` | `Retry-After` |
|---|---|---|
| Pausa da sessão | A troca de senha está pausada, porque a senha atual foi informada errada várias vezes. Espere alguns minutos e tente de novo. | o que falta da pausa, até 300 segundos |
| Limite por IP | Foram muitas tentativas de trocar a senha em pouco tempo. Espere um minuto e tente de novo. | 60 segundos, a janela inteira |

O cliente não precisa saber qual é: basta mostrar a `message` e respeitar o `Retry-After`. Com os limites padrão, o
pedido que vem logo depois do quinto erro, no mesmo minuto, bate antes no limite por IP; o texto da pausa aparece quando
a janela do IP vira. O `Retry-After` vem em segundos inteiros, arredondados para cima.

### Sem resposta ou com 500

Se a conexão cair, o tempo esgotar ou a resposta for `500`, **a senha pode ter mudado ou não**. O cliente **não deve
repetir o pedido sozinho**. Ele orienta a pessoa a entrar com a senha nova. Se ela não entrar, ou a
senha não mudou, ou a entrada na conta está [bloqueada](#login), e a resposta é a mesma nos dois casos. A pessoa espera
alguns minutos e tenta a nova outra vez antes de voltar à antiga.

O motivo: se a troca foi gravada e a resposta se perdeu, o navegador ainda tem o cookie antigo. Repetir com ele dá
`409` e, depois de 10 segundos, `401` com a sessão revogada.

## Saída de todos os aparelhos

`POST /api/auth/logout-all` encerra **todas** as sessões da conta, inclusive a deste aparelho (RN-24). Não tem corpo e
não pede a senha.

- `204` sem corpo, com `Set-Cookie` apagando o cookie.
- Os tokens de acesso já emitidos valem até vencer: os aparelhos caem em até 15 minutos.
- Quem sabe a senha continua podendo entrar de novo. Para impedir, a pessoa [troca a senha](#troca-de-senha).

Ao contrário da [saída](#saída), exige uma sessão válida:

| Situação | Status | `message` | Cookie | O que o cliente faz |
|---|---|---|---|---|
| Sem cookie, token desconhecido, sessão vencida ou encerrada | 401 | Sua sessão terminou. Entre de novo. | apagado | Levar para a tela de entrada |
| Token trocado há 10 segundos ou menos | 409 | Sua sessão acabou de ser renovada em outra aba. Tente de novo. | mantido | Esperar um instante e repetir com o cookie atual. Nada foi encerrado |
| Token trocado há mais de 10 segundos | 401 | Sua sessão terminou. Entre de novo. | apagado | Só a sessão deste token é revogada; as outras continuam |
| Pedido de outro site | 403 | Este pedido só pode ser feito pelo próprio Rende. | mantido | Mostrar a mensagem |
| Limite total por IP | 429 | Foram muitos pedidos em pouco tempo. Espere um minuto e tente de novo. | mantido | Esperar o `Retry-After` e repetir. Nada foi encerrado |

Um `401` diz que esta sessão já não vale, e não prova que as outras acabaram. Se a pessoa queria encerrar todas e não
recebeu o `204`, o cliente deve dizer isso: ela entra de novo e repete.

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
| `201` do cadastro; `200` do login, da renovação e da troca de senha | criado ou trocado, com `Max-Age` até o vencimento da sessão |
| `204` da saída e da saída de todos | apagado |
| `401` da renovação, da troca de senha e da saída de todos | apagado |
| `409` da renovação, da troca de senha e da saída de todos | mantido, sem `Set-Cookie` |
| `400`, `403` e `409` do cadastro; `400` e `401` do login | mantido, sem `Set-Cookie` |
| `400` e `403` da troca de senha | mantido, sem `Set-Cookie` |
| `403` de pedido de outro site | mantido, sem `Set-Cookie` |
| `429` de qualquer rota | mantido, sem `Set-Cookie` |
| Outros erros: `404`, `405`, `408`, `413`, `415` e `500` | mantido, sem `Set-Cookie` |

O apagamento usa os mesmos atributos da criação, com valor vazio e `expires` no passado:

```
Set-Cookie: __Secure-rende-refresh=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/api/auth; secure; samesite=strict; httponly
```

## Token de acesso

É o JWT que o front manda à `renda-fixa-api`, no cabeçalho `Authorization: Bearer`. Vale 15 minutos (RN-06). A resposta
de login, cadastro, renovação e troca de senha traz o token em `accessToken` e o instante do vencimento em `expiresAt`.
O `expiresAt` é o mesmo instante do `exp` do token.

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
- O token é válido até `exp` mesmo depois de uma saída, de uma troca de senha ou de uma saída de todos. A API não
  consulta este serviço a cada pedido, então o token vale até vencer, no máximo 15 minutos (ver os [riscos
  aceitos](SPEC-A1-EXECUCAO.md#riscos-aceitos)).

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
reiniciar o serviço. Uma troca de chave muda o `kid`. A troca programada de chave está fora do escopo (ver a
especificação).

## Limite de pedidos

O limite é por IP, em janelas fixas de 1 minuto (RN-14):

| Limite | Padrão | Vale para |
|---|---|---|
| Logins | 10 por minuto | `POST /api/auth/login` |
| Cadastros | 5 por minuto | `POST /api/auth/register` |
| Trocas de senha | 5 por minuto | `POST /api/auth/change-password` |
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

Os textos de `429` por IP são quatro, um para cada limite (login, cadastro, troca de senha e total). A troca de senha
tem ainda o da [pausa por sessão](#pausa-da-troca-rn-22). Um cadastro ou uma troca recusados por um campo errado também
contam no limite da rota. O `X-Forwarded-For` só conta quando o pedido vem de um proxy configurado em
`ForwardedHeaders:KnownNetworks` (ver [EXECUCAO.md](EXECUCAO.md#proxy)).

## Pedido de outro site

A renovação, a saída, a troca de senha e a saída de todos recusam com `403` o pedido que o navegador marca como vindo de
outro site (RN-13). A recusa acontece antes de qualquer coisa tocar a sessão ou o cookie.

| `Sec-Fetch-Site` | Resultado |
|---|---|
| `cross-site` ou `same-site` | 403 |
| `same-origin`, `none` ou ausente | o pedido segue |

Login e cadastro não têm essa conferência. Eles, como a troca de senha, só aceitam `application/json`, e um site alheio
não envia esse tipo sem permissão de CORS, que o serviço não dá.

## Rotas de apoio

**`GET /health`** responde `200` com o texto `Healthy` enquanto o processo está de pé. `HEAD` responde o mesmo, sem
corpo. Não consulta o banco e não tem limite de pedidos.

**`GET /openapi/v1.json`** é o documento OpenAPI. Só existe com `ASPNETCORE_ENVIRONMENT=Development`. Fora dele, a rota
dá `404` no envelope. O Compose local roda em `Development`, então o documento responde lá.

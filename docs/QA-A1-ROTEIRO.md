# Roteiro de QA: fase A1

## Objetivo

Procurar o que a [validação](VALIDACAO-A1.md) não cobriu e o que a [spec](SPEC-A1-EXECUCAO.md) pode não ter previsto. As
regras (RN) são as da [especificação](ESPECIFICACAO.md). O contrato é o [API.md](API.md).

A pergunta de cada caso: **uma pessoa comum, com duas abas, rede ruim ou um erro de digitação, fica sem saída? E um
pedido estranho recebe uma resposta clara, ou um erro 500?**

Os casos são perguntas, não achados. Nada aqui afirma que o serviço falha.

| Roteiro | O que procura | Logins | Cadastros | Espera |
|---|---|---|---|---|
| [R1](#r1-pedidos-estranhos) | corpo, cookie, cabeçalho e rota fora do comum | 21 | 1 | 3 min |
| [R2](#r2-contas-e-senhas-no-limite) | Unicode, espaços, cadastros simultâneos, conta apagada | 7 | 14 | 3 min |
| [R3](#r3-abas-corridas-e-rede-ruim) | três abas, login, saída e renovação juntos, pedido abandonado | 20 | 6 | 4 min |
| [R4](#r4-limites-vistos-por-quem-usa) | quem erra o cadastro, insiste no login ou sai no limite | até 40 | até 9 | 5 min |
| [R5](#r5-bloqueio-da-conta) | contagem com e-mail escrito de vários jeitos e volta | 20 | 3 | 7 min |
| [R6](#r6-banco-fora-do-ar-e-reinício) | banco reiniciado, parado e pausado; serviço reiniciado | 3 | 2 | 4 min |
| [R7](#r7-registro) | dado pessoal ou segredo no log, depois de tudo acima | 3 | 0 | 1 min |
| [R8](#r8-atrás-de-um-proxy) | limite por pessoa atrás do proxy do front | até 46 | 0 | 1 min |

São cerca de 28 minutos de espera. Com a leitura dos resultados e a repetição do que parecer errado, até 1h30.

## Ambiente

- A stack `rende-auth` deste repositório, em `http://127.0.0.1:8081`, com os limites padrão, já no ar conforme o
  [EXECUCAO.md](EXECUCAO.md#subir-com-o-compose).
- Git Bash, Docker com Compose v2 e Node.js 26. Tudo roda da **raiz deste repositório**.
- Só o R8 troca a configuração, com um arquivo de override fora do repositório. O `docker-compose.yml` não muda.

## Regras de execução

1. Um roteiro por vez, na ordem. O limite por IP e o bloqueio fariam um interferir no outro. O R6 para o banco, o R7 lê
   o log de todos e o R8 recria o contêiner, o que apaga o log. Por isso vêm no fim.
2. Só a stack `rende-auth`. Nunca `rende` nem `renda-fixa-api`. Nunca `down -v` nem `prune`.
3. Não abra `src/` nem `tests/` antes de reproduzir um achado. Não corrija nada.
4. Escreva só no arquivo de QA que o coordenador indicar. Scripts e saídas ficam na pasta temporária.
5. Os scripts já cortam token e cookie da saída. Nunca copie o `marcas.txt` para o relatório.
6. Resultado de cada caso: `OK`, `BUG`, `RISCO` ou `NÃO EXECUTADO`, com a linha da saída como evidência. Se o caso rodou
   mas a situação não aconteceu (por exemplo, a corrida não coincidiu), use `NÃO EXECUTADO` e diga por quê.
7. **Erro 500 é sempre achado**, mesmo onde não há expectativa. A exceção é o banco parado de propósito (R6.2 e R6.4).
8. "Sem expectativa" quer dizer: sem expectativa na especificação, registrar o que acontece. Vira `RISCO` se deixar a
   pessoa sem saída.
9. Desconfie do script. Eles só rodaram contra um servidor de imitação, nunca contra o serviço. Se algo parecer errado,
   repita o caso sozinho antes de chamar de `BUG`. Se o erro for do script, corrija a cópia e registre a mudança.
10. Leia cada `message` como uma pessoa leiga: ela diz o que houve e o que fazer? Termo técnico é achado (RN-15).
11. Comportamento perigoso não é detalhado no relatório, porque o repositório é público. Avise o coordenador.

**Janelas do limite.** Os scripts esperam 61 segundos sempre que precisam de cota nova. Se um `429` aparecer fora do R4
e do R8, espere um minuto e repita o script. A janela pode virar no meio de uma sequência: por isso os casos de limite
seguem até o `429`, com um teto, em vez de contar pedidos exatos.

### Já conhecido, não é bug

- Os [riscos aceitos](SPEC-A1-EXECUCAO.md#riscos-aceitos). Os que mais aparecem aqui: o 409 do cadastro revela que o
  e-mail tem conta; renovação sem resposta repetida depois de 10 segundos encerra a sessão; o token de acesso vale até
  vencer, mesmo depois da saída.
- Senha com acento composto de outra forma (NFC e NFD) pode não bater (D-1 da spec).
- As [diferenças de documentação](VALIDACAO-A1.md#diferenças-entre-a-documentação-e-o-que-foi-visto) já registradas.
- `Host` recusado responde 400 sem corpo (RN-15).

### Contas

Cada script cria as próprias, com e-mail `qa-<roteiro>-<marca de tempo>@example.com`. Nenhum roteiro depende da conta de
outro, com uma exceção: o **R7 procura no log o que os R1 a R6 usaram**, e lê isso de `marcas.txt` e `contas.txt`. A
conta de demonstração não é usada.

## Preparo

Uma vez, no Git Bash, na raiz do repositório. O segundo comando extrai para a pasta temporária os scripts deste arquivo.

```bash
export QA="${TMPDIR:-/tmp}/rende-auth-qa" && mkdir -p "$QA"
node -e '
const fs = require("fs"), path = require("path");
const text = fs.readFileSync("docs/QA-A1-ROTEIRO.md", "utf8").replaceAll("\r\n", "\n");
for (const [, code, name] of text.matchAll(/^```js\n(\/\/ (\S+\.mjs)\n[\s\S]*?)^```$/gm)) {
  fs.writeFileSync(path.join(process.argv[1], name), code);
  console.log(name);
}' "$QA"
git rev-parse --short HEAD && node -v && docker compose ps -a && curl -si http://127.0.0.1:8081/health
```

Esperado: `qa.mjs` e `r1.mjs` a `r8.mjs` na lista; `db` `healthy`, `migrator` com saída 0, `auth` no ar; `/health` com
200. Anote o commit e a versão do Node no relatório.

O `export` não passa de um terminal para outro. Em cada comando novo, repita a primeira linha:

```bash
export QA="${TMPDIR:-/tmp}/rende-auth-qa"; node "$QA/r1.mjs" > "$QA/r1.txt" 2>&1; cat "$QA/r1.txt"
```

Troque `r1` pelo roteiro da vez. Quase todos passam de 2 minutos, e o R5 passa de 7. Rode **todos** em segundo plano ou
com limite de tempo de 10 minutos, e espere o fim antes do próximo. Se o R6 for interrompido, rode à mão o comando de
recuperação dele. Se for o R8, rode `docker compose up -d --no-deps --no-build auth`. Só depois siga.

Cada linha da saída tem o caso, o status, se o corpo segue o envelope, se há `no-store`, o que houve com o cookie, o
tempo e a mensagem. O método, a rota, os cabeçalhos e o corpo exatos estão no script de cada roteiro. Em todos, `body`
em objeto vai como JSON, com `Content-Type: application/json`.

```js
// qa.mjs
import http from 'node:http';
import { execFile } from 'node:child_process';
import { appendFileSync, existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';
import { promisify } from 'node:util';

export { sleep };
export const COOKIE = '__Secure-rende-refresh';
export const REGISTER = '/api/auth/register';
export const LOGIN = '/api/auth/login';
export const REFRESH = '/api/auth/refresh';
export const LOGOUT = '/api/auth/logout';
export const JWKS = '/.well-known/jwks.json';
export const stamp = Date.now().toString(36);
export const folder = import.meta.dirname;

const base = new URL(process.env.QA_URL ?? 'http://127.0.0.1:8081');
const run = promisify(execFile);

// Só o R7 lê este arquivo: é o que não pode aparecer no log. Ele tem segredo de teste e é apagado no fim.
export function mark(...values) {
  for (const value of values) {
    if (typeof value === 'string' && value.trim().length >= 10) {
      appendFileSync(join(folder, 'marcas.txt'), JSON.stringify(value.trim()) + '\n');
    }
  }
}

export function readLines(name) {
  const file = join(folder, name);
  return existsSync(file) ? [...new Set(readFileSync(file, 'utf8').split('\n').filter(Boolean))] : [];
}

// type null: sem Content-Type. abortAfter: derruba a conexão tantos ms depois de mandar o pedido inteiro.
export function send(method, path, options = {}) {
  const { body, type, cookie, headers = {}, chunked = false, abortAfter, patience = 60_000 } = options;
  const isObject = body !== null && typeof body === 'object' && !Buffer.isBuffer(body);
  const payload = body === undefined ? undefined : Buffer.isBuffer(body) ? body
    : Buffer.from(isObject ? JSON.stringify(body) : String(body));
  const all = { ...headers };

  if (isObject) mark(body.email, body.password);
  if (payload && type !== null) all['Content-Type'] = type ?? 'application/json';
  if (cookie !== undefined) all.Cookie = cookie.includes(`${COOKIE}=`) ? cookie : `${COOKIE}=${cookie}`;
  if (chunked) all['Transfer-Encoding'] = 'chunked';
  else if (method !== 'GET' && method !== 'HEAD') all['Content-Length'] = payload?.length ?? 0;

  const start = performance.now();

  return new Promise(resolve => {
    const finish = result => {
      const end = performance.now();
      resolve({ headers: {}, text: '', end, ms: Math.round(end - start), ...result });
    };
    const request = http.request(
      { host: base.hostname, port: base.port, method, path, headers: all, agent: false },
      response => {
        const parts = [];
        response.on('data', part => parts.push(part));
        response.on('error', error => finish({ status: error.code ?? 'ERRO' }));
        response.on('end', () => {
          const text = Buffer.concat(parts).toString('utf8');
          const line = (response.headers['set-cookie'] ?? []).find(item => item.startsWith(`${COOKIE}=`));
          const token = line?.slice(COOKIE.length + 1).split(';')[0];
          let json;
          try { json = JSON.parse(text); } catch { /* resposta que não é JSON */ }
          mark(token, json?.data?.accessToken);
          if (response.statusCode === 201 && json?.data?.user) {
            appendFileSync(join(folder, 'contas.txt'), `${json.data.user.id}\n`);
          }
          finish({ status: response.statusCode, headers: response.headers, text, json, token });
        });
      });
    const drop = code => request.destroy(Object.assign(new Error(code), { code }));
    request.on('error', error => finish({ status: error.code ?? 'ERRO' }));
    request.setTimeout(patience, () => drop('SEM_RESPOSTA'));
    if (abortAfter !== undefined) request.on('finish', () => setTimeout(drop, abortAfter, 'ABANDONADO'));
    request.end(payload);
  });
}

export const post = (path, body, options) => send('POST', path, { body, ...options });
export const hide = text => text.replace(/eyJ[\w.-]+/g, 'eyJ...');

// Escreve a linha do caso e devolve a resposta.
export function show(id, what, r) {
  const keys = 'data,fields,message,statusCode,success';
  const isEnvelope = r.json && typeof r.json === 'object' && Object.keys(r.json).sort().join() === keys
    && r.json.statusCode === r.status && r.json.success === r.status < 300;
  const body = isEnvelope ? 'envelope' : r.text ? 'FORA DO ENVELOPE' : 'sem corpo';
  const store = r.headers['cache-control']?.includes('no-store') ? 'no-store' : 'sem no-store';
  const cookie = r.token === undefined ? 'cookie mantido' : r.token === '' ? 'cookie apagado' : 'cookie novo';
  const wait = r.headers['retry-after'] ? ` | retry-after ${r.headers['retry-after']}` : '';
  const text = isEnvelope ? `${r.json.message ?? ''} ${JSON.stringify(r.json.fields)}` : hide(r.text).slice(0, 160);
  console.log(`${id} | ${what} | ${r.status} | ${body} | ${store} | ${cookie}${wait} | ${r.ms} ms | ${text}`);
  return r;
}

export function say(id, text) {
  console.log(`${id} | ${text}`);
}

export async function freshWindow() {
  console.log('... 61 s para a janela do limite virar');
  await sleep(61_000);
}

export const account = id => ({
  email: `qa-${id}-${stamp}@example.com`,
  password: `senha do roteiro ${id} ${stamp}`,
});

// O cookie de um navegador: só muda quando a resposta traz Set-Cookie.
export function keep(jar, r) {
  if (r.token !== undefined) jar.cookie = r.token || undefined;
  return r;
}

export async function docker(...args) {
  const { stdout, stderr } = await run('docker', args, { maxBuffer: 64 * 1024 * 1024 });
  return stdout + stderr;
}

// Os repositórios vizinhos também têm um serviço "db": projeto e arquivo fixos, qualquer que seja o ambiente.
const composeFile = join(process.cwd(), 'docker-compose.yml');
if (!existsSync(composeFile) || !/^name: rende-auth\r?$/m.test(readFileSync(composeFile, 'utf8'))) {
  throw new Error('rode da raiz do renda-fixa-auth');
}
// Só a saída de erro do contêiner, sem o log comum.
export const errorOutput = async (since, id) => (await run('docker', ['logs', '--since', since, id])).stderr;

export const compose = (...args) => docker('compose', '-p', 'rende-auth', '-f', composeFile, ...args);

export async function waitService() {
  for (let i = 0; i < 120; i++) {
    if ((await send('GET', '/health', { patience: 2_000 })).status === 200) return;
    await sleep(500);
  }
  throw new Error('o serviço não respondeu em /health');
}

export async function waitDatabase() {
  const id = (await compose('ps', '-aq', 'db')).trim();
  for (let i = 0; i < 120; i++) {
    if ((await docker('inspect', '-f', '{{.State.Health.Status}}', id)).trim() === 'healthy') return;
    await sleep(500);
  }
  throw new Error('o banco não ficou healthy');
}
```

## R1. Pedidos estranhos

Gasta 21 logins e 1 cadastro, em três janelas. Espera 3 minutos. O `S` é o cookie válido da conta.

| Caso | Pedido | Esperado | Origem |
|---|---|---|---|
| R1.1 | login com corpo vazio | 400 no envelope, mensagem útil | RN-15 |
| R1.2 | login com `null`, `[]` e `"texto"` | 400 no envelope, mensagem útil | RN-15 |
| R1.3 | login com `{}` | 400, "Informe o e-mail."; se `fields` cita também a senha: sem expectativa | API.md, Cadastro e Login |
| R1.4 | senha em número; e-mail em objeto | 400 no envelope, sem termo técnico | RN-15 |
| R1.5 | `email` repetido e campos a mais (`id`, `isAdmin`) | sem expectativa | |
| R1.6 | nomes `EMAIL` e `Password` | sem expectativa | |
| R1.7 | senha com meio emoji (`\ud83d` sozinho) | 4xx no envelope, nunca 500 | RN-15 |
| R1.8 | senha com bytes que não são UTF-8 | 400 no envelope | RN-15 e API.md, Envelope |
| R1.9 | senha com caractere nulo; senha de 15.000 letras | 401 nos dois: o login não valida a senha | RN-04 |
| R1.10 | senha com 15 espaços não separáveis (U+00A0) | sem expectativa: "só de espaços" não diz quais | RN-02 |
| R1.11 | corpo em UTF-16 e em ISO-8859-1, com o `charset` certo | sem expectativa | |
| R1.12 | 20.000 bytes em `Transfer-Encoding: chunked` | 413 no envelope | "Tamanho do corpo" na especificação |
| R1.13 | JSON com 200 níveis; JSON com texto depois do fim | 400 no envelope | API.md, Envelope |
| R1.14 | JSON com BOM no começo | sem expectativa | |
| R1.15 | JSON válido sem `Content-Type` | 415 no envelope | API.md, Pedido de outro site |
| R1.16 | `OPTIONS` de outra origem no login | 405 no envelope, sem `Access-Control-*` | API.md, Rotas e Pedido de outro site |
| R1.17 | renovação com cookie vazio, de 5.000 letras, `%00`, e com o token de acesso no lugar | 401, cookie apagado | API.md, Renovação |
| R1.18 | token de acesso em `Authorization`, sem cookie | 401, cookie apagado | API.md, Renovação |
| R1.19 | `S` com a última letra trocada, 3 variações | 401: é outro token | API.md, Renovação |
| R1.20 | `S` com `=` no fim e `S` entre aspas | sem expectativa | |
| R1.21 | dois cookies com o mesmo nome: falso e `S`; `S` e falso | sem expectativa: anote qual dos dois vale | |
| R1.22 | `GET` na renovação com `S`, e depois `POST` | 405 sem mexer no cookie; o `POST` dá 200 | API.md, Cookie |
| R1.23 | renovação com corpo de texto e com corpo de 20.000 bytes | sem expectativa: a rota "não tem corpo" | API.md, Renovação |
| R1.24 | `Sec-Fetch-Site` com maiúsculas, e enviado duas vezes | sem expectativa | RN-13 |
| R1.25 | cabeçalho de 40.000 bytes; URL de 9.000 letras | 4xx no envelope. Sem corpo é `RISCO` de documentação, exceção que falta na RN-15. Conexão caída sem status é `NÃO EXECUTADO` | RN-15 |
| R1.26 | `/API/AUTH/REFRESH/` e `/api/auth/nada`, sem cookie | `no-store` nas duas; 404 na segunda | RN-15 |
| R1.27 | rotas e status do OpenAPI | os mesmos da tabela de rotas | API.md, Rotas |
| R1.28 | `HEAD` e cabeçalhos do JWKS | sem expectativa | |
| R1.29 | `S` num cookie chamado `__%53ecure-rende-refresh`; depois, `__secure-rende-refresh` | 401 no primeiro. No segundo, sem expectativa: anote se é aceito | D-9 da spec |

O R1.19 existe porque um valor em base64url de 32 bytes tem 2 bits sobrando na última letra: textos diferentes podem
virar os mesmos bytes, se alguém os decodificar.

```js
// r1.mjs
import { COOKIE, JWKS, LOGIN, LOGOUT, REFRESH, REGISTER, account, freshWindow, post, say, send, show } from './qa.mjs';

const who = account('r1');
const raw = password => `{"email":"${who.email}","password":"${password}"}`;

await freshWindow();
show('R1.1', 'corpo vazio', await post(LOGIN, ''));
show('R1.2', 'null', await post(LOGIN, 'null'));
show('R1.2', '[]', await post(LOGIN, '[]'));
show('R1.2', '"texto"', await post(LOGIN, '"texto"'));
show('R1.3', '{}', await post(LOGIN, '{}'));
show('R1.4', 'senha em número', await post(LOGIN, `{"email":"${who.email}","password":123456789012345}`));
show('R1.4', 'e-mail em objeto', await post(LOGIN, '{"email":{"a":1},"password":"uma senha qualquer"}'));
show('R1.5', 'repetido e a mais', await post(LOGIN,
  `{"email":"outro","email":"${who.email}","password":"uma senha qualquer","id":"1","isAdmin":true}`));
show('R1.6', 'nomes com maiúsculas', await post(LOGIN, `{"EMAIL":"${who.email}","Password":"uma senha qualquer"}`));
show('R1.7', 'meio emoji', await post(LOGIN, raw('uma senha qualquer \\ud83d')));

await freshWindow();
show('R1.8', 'bytes que não são UTF-8', await post(LOGIN, Buffer.from(raw('uma senha \xff\xfe qualquer'), 'latin1')));
show('R1.9', 'caractere nulo', await post(LOGIN, raw('uma senha\\u0000 qualquer')));
show('R1.9', '15.000 letras', await post(LOGIN, raw('a'.repeat(15_000))));
show('R1.10', '15 x U+00A0', await post(LOGIN, raw('\u00a0'.repeat(15))));
show('R1.11', 'UTF-16', await post(LOGIN, Buffer.from(raw('uma senha qualquer'), 'utf16le'),
  { type: 'application/json; charset=utf-16' }));
show('R1.11', 'ISO-8859-1', await post(LOGIN, Buffer.from(raw('uma senha é qualquer'), 'latin1'),
  { type: 'application/json; charset=iso-8859-1' }));
show('R1.12', 'chunked de 20.000 bytes', await post(LOGIN, raw('a'.repeat(20_000)), { chunked: true }));
show('R1.13', '200 níveis', await post(LOGIN, `{"email":${'['.repeat(200)}${']'.repeat(200)}}`));
show('R1.13', 'texto depois do fim', await post(LOGIN, `${raw('uma senha qualquer')} sobra`));

await freshWindow();
show('R1.14', 'BOM', await post(LOGIN, `\ufeff${raw('uma senha qualquer')}`));
show('R1.15', 'sem Content-Type', await post(LOGIN, raw('uma senha qualquer'), { type: null }));

const preflight = show('R1.16', 'OPTIONS', await send('OPTIONS', LOGIN, {
  headers: {
    Origin: 'https://outro.example', 'Access-Control-Request-Method': 'POST',
    'Access-Control-Request-Headers': 'content-type',
  },
}));
say('R1.16', `Access-Control-*: ${Object.keys(preflight.headers).filter(n => n.startsWith('access-control')).join() || 'nenhum'}`);

const created = show('preparo', 'cadastro', await post(REGISTER, who));
const access = created.json.data.accessToken;
let s = created.token;
const refresh = (cookie, options) => send('POST', REFRESH, { cookie, ...options });

// Renova com S e guarda o novo. Se um caso anterior já gastou S, a linha mostra.
async function follow(id, what, r) {
  show(id, what, r);
  if (r.token) s = r.token;
}

show('R1.17', 'vazio', await refresh(''));
show('R1.17', '5.000 letras', await refresh('A'.repeat(5_000)));
show('R1.17', '%00', await refresh('%00'));
show('R1.17', 'token de acesso no cookie', await refresh(access));
show('R1.18', 'token de acesso em Authorization', await send('POST', REFRESH, { headers: { Authorization: `Bearer ${access}` } }));

const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_';
for (const bits of [1, 2, 3]) {
  const last = alphabet[alphabet.indexOf(s.at(-1)) ^ bits];
  await follow('R1.19', `última letra, variação ${bits} (${s.length} letras)`, await refresh(s.slice(0, -1) + last));
}

await follow('controle', 'S ainda vale', await refresh(s));
await follow('R1.20', '= no fim', await refresh(`${s}=`));
await follow('R1.20', 'entre aspas', await refresh(`"${s}"`));
await follow('R1.21', 'falso; S', await refresh(`${COOKIE}=falso; ${COOKIE}=${s}`));
await follow('R1.21', 'S; falso', await refresh(`${COOKIE}=${s}; ${COOKIE}=falso`));
show('R1.22', 'GET com S', await send('GET', REFRESH, { cookie: s }));
await follow('R1.22', 'POST depois do GET', await refresh(s));
await follow('R1.23', 'corpo de texto', await refresh(s, { body: 'oi', type: 'text/plain' }));
await follow('R1.23', '20.000 bytes', await refresh(s, { body: 'a'.repeat(20_000) }));
await follow('controle', 'S ainda vale', await refresh(s));
await follow('R1.24', 'Cross-Site', await refresh(s, { headers: { 'Sec-Fetch-Site': 'Cross-Site' } }));
await follow('R1.24', 'duas vezes', await refresh(s, { headers: { 'Sec-Fetch-Site': ['same-origin', 'cross-site'] } }));
await follow('R1.29', 'nome codificado', await send('POST', REFRESH, { headers: { Cookie: `__%53ecure-rende-refresh=${s}` } }));
await follow('controle', 'S ainda vale', await refresh(s));
await follow('R1.29', 'nome em minúsculas', await send('POST', REFRESH, { headers: { Cookie: `__secure-rende-refresh=${s}` } }));
show('R1.25', 'cabeçalho de 40.000 bytes', await send('GET', JWKS, { headers: { 'X-Qa': 'a'.repeat(40_000) } }));
show('R1.25', 'URL de 9.000 letras', await send('GET', `/api/auth/${'a'.repeat(9_000)}`));
show('R1.26', '/API/AUTH/REFRESH/', await send('POST', '/API/AUTH/REFRESH/'));
show('R1.26', '/api/auth/nada', await send('GET', '/api/auth/nada'));

const openApi = await send('GET', '/openapi/v1.json');
for (const [path, actions] of Object.entries(openApi.json?.paths ?? {})) {
  for (const [method, action] of Object.entries(actions)) {
    say('R1.27', `${method.toUpperCase()} ${path}: ${Object.keys(action.responses ?? {}).join(', ')}`);
  }
}

const head = await send('HEAD', JWKS);
const jwks = await send('GET', JWKS);
say('R1.28', `HEAD ${head.status}; GET ${jwks.status}, ${jwks.headers['content-type']}, cache-control ${jwks.headers['cache-control'] ?? 'ausente'}`);
show('fim', 'saída', await send('POST', LOGOUT, { cookie: s }));
```

## R2. Contas e senhas no limite

Gasta 14 cadastros e 7 logins, em três janelas. Espera 3 minutos.

| Caso | Pedido | Esperado | Origem |
|---|---|---|---|
| R2.1 | cadastro com e-mail de 254 letras, com `+`, apóstrofo, maiúsculas e espaços nas pontas; senha de 128 emojis | 201; `email` como digitado, sem os espaços | RN-01, RN-02 |
| R2.2 | login do R2.1 com o e-mail todo em maiúsculas e espaços | 200, mesmo `id` | RN-01 |
| R2.3 | senha com três emojis de família (cinco pontos de código cada) e login | 201 e 200: são 15 pontos de código | RN-02 |
| R2.4 | senha com espaço nas pontas, tabulação e caractere nulo; login exato e login sem as pontas | 201, 200 e 401 | RN-02 |
| R2.5 | senha com 15 caracteres invisíveis (U+200B) e login | cadastro sem expectativa; se aceitar, o login dá 200 | RN-02 |
| R2.6 | o mesmo texto, com espaços nas pontas, no e-mail e na senha; login igual | sem expectativa: o e-mail perde os espaços, a senha não. Se der 201, o login dá 200 | RN-02 |
| R2.7 | 5 cadastros ao mesmo tempo, com o mesmo e-mail em maiúsculas diferentes | um 201 e quatro 409, nenhum 500 | RN-01, RN-03 |
| R2.8 | e-mail `qa-<b>...</b>@example.com` | 201: só tem ASCII visível. A resposta é `application/json` | RN-01 |
| R2.9 | e-mail com tabulação antes e quebra de linha depois | sem expectativa: a regra fala em "espaços das pontas" | RN-01 |
| R2.10 | conta apagada pelo banco com a sessão aberta: renovar, entrar, sair e cadastrar de novo | 401 com cookie apagado, 401, 204, e 201 com outro `id` | EXECUCAO.md, Remover a conta; RN-04, RN-11 |

O R2.10 usa o mesmo caminho do EXECUCAO.md para apagar a conta, com o e-mail de teste no lugar do de demonstração.

```js
// r2.mjs
import { LOGIN, LOGOUT, REFRESH, REGISTER, compose, freshWindow, post, say, send, show, stamp } from './qa.mjs';

const idOf = r => r.json?.data?.user?.id;

await freshWindow();
const start = `qa-R2+O'Neil-${stamp}-`;
const longEmail = `${start}${'x'.repeat(254 - start.length - '@example.com'.length)}@example.com`;
const emojis = '\u{1F600}'.repeat(128);
const long = show('R2.1', `${longEmail.length} letras, 128 emojis`, await post(REGISTER, { email: `  ${longEmail} `, password: emojis }));
say('R2.1', `e-mail da resposta igual ao digitado, sem as pontas: ${long.json?.data?.user?.email === longEmail}`);
const upper = show('R2.2', 'e-mail em maiúsculas', await post(LOGIN, { email: ` ${longEmail.toUpperCase()}  `, password: emojis }));
say('R2.2', `mesmo id: ${idOf(long) !== undefined && idOf(long) === idOf(upper)}`);

const family = { email: `qa-r2-familia-${stamp}@example.com`, password: '\u{1F468}\u200D\u{1F469}\u200D\u{1F467}'.repeat(3) };
show('R2.3', '3 famílias, cadastro', await post(REGISTER, family));
show('R2.3', '3 famílias, login', await post(LOGIN, family));

const edges = { email: `qa-r2-pontas-${stamp}@example.com`, password: `  senha\tcom\u0000pontas ${stamp}  ` };
show('R2.4', 'pontas, cadastro', await post(REGISTER, edges));
show('R2.4', 'pontas, login exato', await post(LOGIN, edges));
show('R2.4', 'pontas, login cortado', await post(LOGIN, { ...edges, password: edges.password.trim() }));

const invisible = { email: `qa-r2-invisivel-${stamp}@example.com`, password: '\u200B'.repeat(15) };
show('R2.5', 'invisível, cadastro', await post(REGISTER, invisible));
show('R2.5', 'invisível, login', await post(LOGIN, invisible));

const same = ` qa-r2-igual-${stamp}@example.com `;
show('R2.6', 'igual com espaços, cadastro', await post(REGISTER, { email: same, password: same }));
show('R2.6', 'igual com espaços, login', await post(LOGIN, { email: same, password: same }));

await freshWindow();
const password = `senha simultanea ${stamp}`;
const spellings = ['qa-r2-junto', 'QA-r2-junto', 'qa-R2-junto', 'qa-r2-JUNTO', 'QA-R2-JUNTO'];
const together = await Promise.all(spellings.map(name =>
  post(REGISTER, { email: `${name}-${stamp}@example.com`, password })));
together.forEach((r, i) => show('R2.7', spellings[i], r));
const winner = together.find(r => r.status === 201);
if (winner) show('R2.7', 'a sessão criada renova', await send('POST', REFRESH, { cookie: winner.token }));

await freshWindow();
const html = show('R2.8', 'e-mail com <b>', await post(REGISTER, { email: `qa-<b>r2-${stamp}</b>@example.com`, password }));
say('R2.8', `content-type: ${html.headers['content-type']}`);
show('R2.9', 'tabulação e quebra de linha', await post(REGISTER, { email: `\tqa-r2-tab-${stamp}@example.com\n`, password }));

const gone = { email: `qa-r2-apagada-${stamp}@example.com`, password };
const first = show('R2.10', 'cadastro', await post(REGISTER, gone));
const sql = `DELETE FROM "USERS" WHERE "NORMALIZED_EMAIL" = '${gone.email.toUpperCase()}';`;
say('R2.10', (await compose('exec', '-T', 'db', 'psql', '-U', 'rende_auth', '-d', 'rende_auth', '-c', sql)).trim());
show('R2.10', 'renovar', await send('POST', REFRESH, { cookie: first.token }));
show('R2.10', 'entrar', await post(LOGIN, gone));
show('R2.10', 'sair', await send('POST', LOGOUT, { cookie: first.token }));
const second = show('R2.10', 'cadastrar de novo', await post(REGISTER, gone));
say('R2.10', `outro id: ${idOf(second) !== undefined && idOf(second) !== idOf(first)}`);
```

## R3. Abas, corridas e rede ruim

Gasta 6 cadastros e 20 logins, em três janelas. Espera 4 minutos, contando as pausas de 11 segundos. O script guarda o
cookie como um navegador: na ordem em que as respostas chegam.

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R3.1 | a mesma conta nos navegadores A e B; B sai | A renova com 200, B recebe 401 | RN-11 |
| R3.2 | o navegador C reapresenta um token trocado há 11 segundos | C perde a sessão (401 também no token mais novo); A continua | RN-10 |
| R3.3 | duas trocas seguidas (T0, T1, T2) e, em menos de 10 segundos, T0, T1 e T2 | 409, 409 e 200 | RN-10 |
| R3.4 | três abas renovam juntas, 8 vezes; quem recebe 409 repete uma vez | nenhum 401. Quantas abas recebem 409 também na repetição: sem expectativa, e o API.md não diz o que fazer aí | RN-10; API.md, Renovação |
| R3.5 | uma aba entra enquanto outra renova com o cookie antigo, com 5 atrasos | o cookie da sessão antiga morre (RN-11). Se o navegador fica com um cookie que não vale, ou sem cookie, logo depois de entrar: sem expectativa | RN-11, RN-12 |
| R3.6 | duplo clique em Entrar: dois logins juntos, com o mesmo cookie | 200 nos dois e a sessão antiga encerrada. Quantas sessões sobram: sem expectativa | RN-11 |
| R3.7 | renovação abandonada pelo cliente, ou com a resposta ignorada se ela chegar antes; repetição em 1 e em 12 segundos | 200, ou 409 e depois 401 (risco aceito) | API.md, Renovação sem resposta |
| R3.8 | login abandonado durante a conferência da senha, com um cookie válido | se a sessão antiga continua: sem expectativa | RN-11 |
| R3.9 | cadastro abandonado, repetido e seguido de login | a pessoa consegue entrar: 201, ou 409 e login com 200 | spec, Camadas |
| R3.10 | três contas, três navegadores cada: 9 logins juntos e depois 3 rodadas de 9 renovações juntas | 9 de 9 em todas as linhas: `user.id`, `user.email` e `sub` do token são os da conta que pediu | RN-04, RN-06, RN-09; API.md, Login e Renovação |
| R3.11 | sair e renovar ao mesmo tempo, com o mesmo cookie, nas duas ordens | saída 204; renovação 200 ou 401; depois, só 401, com o cookie antigo e com o que a renovação entregou | RN-10, RN-11 |

No R3.5, o caso a procurar é a pessoa que acabou de entrar com a senha certa e volta para a tela de entrada na próxima
renovação. Um `RISCO` aqui interessa ao front.

No R3.11, se as cinco linhas derem a renovação com o mesmo status, só uma ordem aconteceu: registre a outra como
`NÃO EXECUTADO`.

```js
// r3.mjs
import { LOGIN, LOGOUT, REFRESH, REGISTER, account, freshWindow, keep, post, say, send, show, sleep } from './qa.mjs';

const who = account('r3');
const refresh = cookie => send('POST', REFRESH, cookie === undefined ? {} : { cookie });
const login = (cookie, options) => post(LOGIN, who, cookie === undefined ? options : { cookie, ...options });

await freshWindow();
const a = {}, b = {}, c = {};
keep(a, show('R3.1', 'A cadastra', await post(REGISTER, who)));
keep(b, show('R3.1', 'B entra', await login()));
const left = b.cookie;
keep(b, show('R3.1', 'B sai', await send('POST', LOGOUT, { cookie: left })));
show('R3.1', 'B renova', await refresh(left));
keep(a, show('R3.1', 'A renova', await refresh(a.cookie)));

keep(c, await login());
const copied = c.cookie;
keep(c, await refresh(copied));
keep(c, await refresh(c.cookie));
await sleep(11_000);
show('R3.2', 'C reapresenta o antigo', await refresh(copied));
show('R3.2', 'C com o mais novo', await refresh(c.cookie));
keep(a, show('R3.2', 'A renova', await refresh(a.cookie)));

const t0 = a.cookie;
const t1 = (await refresh(t0)).token;
const t2 = (await refresh(t1)).token;
show('R3.3', 'T0', await refresh(t0));
show('R3.3', 'T1', await refresh(t1));
keep(a, show('R3.3', 'T2', await refresh(t2)));

const firstTry = [], secondTry = [];
for (let round = 0; round < 8; round++) {
  await Promise.all([1, 2, 3].map(async () => {
    const r = keep(a, await refresh(a.cookie));
    firstTry.push(r.status);
    if (r.status === 409) {
      await sleep(300);
      secondTry.push(keep(a, await refresh(a.cookie)).status);
    }
  }));
  await sleep(500);
}
say('R3.4', `primeira tentativa: ${firstTry.join()}`);
say('R3.4', `repetição: ${secondTry.join()}`);
keep(a, show('R3.4', 'a sessão continua', await refresh(a.cookie)));

let session = a.cookie;
for (const delay of [0, 100, 180, 240, 320]) {
  const jar = { cookie: session };
  const order = [];
  const arrive = name => r => { order.push(`${name} ${r.status}`); return keep(jar, r); };
  const [entered, renewed] = await Promise.all([
    login(session).then(arrive('login')),
    sleep(delay).then(() => refresh(session)).then(arrive('renovação')),
  ]);
  const holds = jar.cookie === entered.token ? 'o do login' : jar.cookie ? 'o da renovação' : 'nenhum';
  if (renewed.token) show('R3.5', `${delay} ms: cookie que a renovação deu`, await refresh(renewed.token));
  const next = await refresh(entered.token);
  say('R3.5', `${delay} ms: chegaram ${order.join(', ')}; o navegador ficou com ${holds}; a sessão do login: ${next.status}`);
  session = next.token || entered.token;
}

await freshWindow();
const [one, two] = await Promise.all([login(session), login(session)]);
say('R3.6', `logins: ${one.status} e ${two.status}`);
show('R3.6', 'sessão antiga', await refresh(session));
const oneNext = show('R3.6', 'sessão do primeiro', await refresh(one.token));
const twoNext = show('R3.6', 'sessão do segundo', await refresh(two.token));

const lost = oneNext.token || (await login()).token;
show('R3.7', 'renovação abandonada', await send('POST', REFRESH, { cookie: lost, abortAfter: 5 }));
await sleep(1_000);
const retry = show('R3.7', 'repetição em 1 s', await refresh(lost));
await sleep(11_000);
show('R3.7', 'repetição em 12 s', await refresh(retry.token || lost));

const old = twoNext.token || (await login()).token;
show('R3.8', 'login abandonado', await login(old, { abortAfter: 60 }));
await sleep(2_000);
show('R3.8', 'cookie de antes', await refresh(old));

const quick = account('r3-abandono');
show('R3.9', 'cadastro abandonado', await post(REGISTER, quick, { abortAfter: 60 }));
await sleep(2_000);
show('R3.9', 'cadastro repetido', await post(REGISTER, quick));
show('R3.9', 'login', await post(LOGIN, quick));

await freshWindow();
const people = ['r3-p1', 'r3-p2', 'r3-p3'].map(account);
const ids = [];
for (const person of people) ids.push(show('R3.10', 'cadastro', await post(REGISTER, person)).json?.data?.user?.id);

// Só compara: não imprime token nem id.
const belongs = (r, i) => {
  const data = r.json?.data;
  if (r.status !== 200 || !data?.accessToken || !ids[i]) return false;
  const { sub } = JSON.parse(Buffer.from(data.accessToken.split('.')[1], 'base64url').toString('utf8'));
  return data.user.id === ids[i] && data.user.email === people[i].email && sub === ids[i];
};
const open = await Promise.all(Array.from({ length: 9 }, async (_, n) => {
  const r = await post(LOGIN, people[n % 3]);
  return { person: n % 3, cookie: r.token, right: belongs(r, n % 3) };
}));
say('R3.10', `logins com a conta certa: ${open.filter(item => item.right).length} de 9`);
for (let round = 1; round <= 3; round++) {
  const right = await Promise.all(open.map(async item => {
    const r = await refresh(item.cookie);
    if (r.token) item.cookie = r.token;
    return belongs(r, item.person);
  }));
  say('R3.10', `rodada ${round}, renovações com a conta certa: ${right.filter(Boolean).length} de 9`);
}

for (const [n, [renewDelay, leaveDelay]] of [[0, 0], [0, 5], [0, 20], [5, 0], [20, 0]].entries()) {
  const before = open[n].cookie;
  const [renewed, gone] = await Promise.all([
    sleep(renewDelay).then(() => refresh(before)),
    sleep(leaveDelay).then(() => send('POST', LOGOUT, { cookie: before })),
  ]);
  const after = [];
  for (const cookie of [before, renewed.token].filter(Boolean)) after.push((await refresh(cookie)).status);
  say('R3.11', `renovar em ${renewDelay} ms, sair em ${leaveDelay} ms: ${renewed.status} e ${gone.status}; depois ${after.join()}`);
}
```

## R4. Limites vistos por quem usa

Gasta até 40 logins, 9 cadastros e 250 leituras do JWKS. É só o que falta para passar do limite. Espera até 5 minutos.

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R4.1 | a pessoa erra o cadastro 5 vezes (curta, comum, e-mail sem ponto, sem senha, igual ao e-mail) e acerta na sexta | sem expectativa: a regra não diz se tentativa recusada conta | RN-14 |
| R4.2 | depois de um 429, ela espera o `Retry-After` e cadastra | 201 | RN-14 |
| R4.3 | logins alternando `/api/auth/login`, `/API/AUTH/LOGIN` e `/api/auth/login/` | 429 em até 21 pedidos, com o texto do login | RN-14; D-11 da spec |
| R4.4 | no 429 do login: renovar, cadastrar com senha curta e ler o JWKS | 200, 400 e 200: os limites são separados | API.md, Limite de pedidos |
| R4.5 | ela insiste a cada 5 segundos durante o 429 | volta a responder 401 em até 1 minuto: insistir não estende | API.md, Limite de pedidos (janela fixa) |
| R4.6 | com o limite total esgotado: renovar, sair e `/health` | 429, 429 e 200; o cookie fica; texto do limite total | RN-14; API.md, Cookie |
| R4.7 | espera o `Retry-After` e renova com o mesmo cookie | 200: o 429 não gastou o token nem encerrou a sessão | API.md, Cookie |

No R4.6, leia a mensagem como quem clicou em Sair: ela dá a entender que a sessão continua aberta?

```js
// r4.mjs
import { JWKS, LOGIN, LOGOUT, REFRESH, REGISTER, account, freshWindow, post, say, send, show, sleep } from './qa.mjs';

const who = account('r4');
const obey = r => sleep((Number(r.headers['retry-after'] ?? 60) + 1) * 1_000);

await freshWindow();
const mistakes = [
  ['curta', { ...who, password: 'curta' }],
  ['comum', { ...who, password: 'iloveyouiloveyou' }],
  ['e-mail sem ponto', { ...who, email: 'qa-r4@example' }],
  ['sem senha', { email: who.email }],
  ['igual ao e-mail', { ...who, password: who.email }],
];
for (const [what, body] of mistakes) show('R4.1', what, await post(REGISTER, body));
let created = show('R4.1', 'agora certo', await post(REGISTER, who));

if (created.status === 429) {
  await obey(created);
  created = show('R4.2', 'depois do Retry-After', await post(REGISTER, who));
}
let session = created.token;

const wrong = { email: `qa-r4-ninguem-${Date.now()}@example.com`, password: 'uma senha qualquer' };
const paths = [LOGIN, '/API/AUTH/LOGIN', '/api/auth/login/'];
let limited, count = 0;
do limited = await post(paths[count % 3], wrong); while (++count < 21 && limited.status !== 429);
const since = performance.now();
show('R4.3', `pedido ${count}, em ${paths[(count - 1) % 3]}`, limited);

const renewed = show('R4.4', 'renovar', await send('POST', REFRESH, { cookie: session }));
session = renewed.token || session;
show('R4.4', 'cadastro com senha curta', await post(REGISTER, { ...who, password: 'curta' }));
say('R4.4', `JWKS: ${(await send('GET', JWKS)).status}`);

let again = limited;
while (again.status === 429 && performance.now() - since < 90_000) {
  await sleep(5_000);
  again = await post(LOGIN, wrong);
}
show('R4.5', `voltou ${Math.round((performance.now() - since) / 1_000)} s depois do primeiro 429`, again);

let total = 0, full;
while (!full && total < 250) {
  const batch = await Promise.all(Array.from({ length: 10 }, () => send('GET', JWKS)));
  total += batch.length;
  full = batch.find(r => r.status === 429);
}
if (full) show('R4.6', `leitura do JWKS, em até ${total} pedidos`, full);
else say('R4.6', `NÃO EXECUTADO: ${total} pedidos sem 429`);
const blocked = show('R4.6', 'renovar', await send('POST', REFRESH, { cookie: session }));
session = blocked.token || session;
show('R4.6', 'sair', await send('POST', LOGOUT, { cookie: session }));
say('R4.6', `/health: ${(await send('GET', '/health')).status}`);
await obey(blocked);
show('R4.7', 'renovar depois da espera', await send('POST', REFRESH, { cookie: session }));
```

Se o "renovar" ou o "sair" do R4.6 não der 429, a janela virou no meio. Repita o script antes de concluir.

## R5. Bloqueio da conta

Gasta 3 cadastros e 20 logins, em três janelas. Espera 7 minutos, sendo 5 do bloqueio. Não mande outros pedidos enquanto
ele roda.

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R5.1 | 4 senhas erradas, 3 logins com a senha vazia ou só de espaços, e a senha certa | três 400 e depois 200: senha não informada não é erro de senha | RN-04, RN-05 |
| R5.2 | 5 senhas erradas, com o mesmo e-mail em maiúsculas, em minúsculas e com espaços; depois, a certa | seis 401: é a mesma conta | RN-01, RN-05 |
| R5.3 | no bloqueio, cadastrar com o mesmo e-mail e tentar entrar | 409 igual ao de sempre e 401: o cadastro não desbloqueia | RN-03, RN-05 |
| R5.4 | passados os 5 minutos: 4 senhas erradas e a certa | quatro 401 e 200: a contagem voltou a zero | RN-05 |

```js
// r5.mjs
import { LOGIN, REGISTER, account, freshWindow, post, say, show, sleep } from './qa.mjs';

const first = account('r5-a');
const second = account('r5-b');

await freshWindow();
show('preparo', 'cadastro A', await post(REGISTER, first));
const created = show('preparo', 'cadastro B', await post(REGISTER, second));
say('preparo', `id da conta B, para o R7: ${created.json?.data?.user?.id}`);

for (let i = 1; i <= 4; i++) show('R5.1', `erro ${i}`, await post(LOGIN, { ...first, password: `errada de proposito ${i}` }));
show('R5.1', 'senha vazia', await post(LOGIN, { ...first, password: '' }));
show('R5.1', 'só espaços', await post(LOGIN, { ...first, password: ' '.repeat(15) }));
show('R5.1', 'sem senha', await post(LOGIN, { email: first.email }));
show('R5.1', 'senha certa', await post(LOGIN, first));

await freshWindow();
const spellings = [
  second.email, second.email.toUpperCase(), `  ${second.email}`, `${second.email}  `, ` ${second.email.replace('qa-', 'Qa-')} `,
];
for (const email of spellings) show('R5.2', JSON.stringify(email), await post(LOGIN, { email, password: 'errada de proposito' }));
const lockedAt = performance.now();
show('R5.2', 'senha certa', await post(LOGIN, second));
show('R5.3', 'cadastro com o mesmo e-mail', await post(REGISTER, second));
show('R5.3', 'senha certa', await post(LOGIN, second));

console.log('... 5 minutos e 5 segundos desde o quinto erro');
await sleep(305_000 - (performance.now() - lockedAt));
for (let i = 1; i <= 4; i++) show('R5.4', `erro ${i}`, await post(LOGIN, { ...second, password: `errada de proposito ${i}` }));
show('R5.4', 'senha certa', await post(LOGIN, second));
```

## R6. Banco fora do ar e reinício

Gasta 2 cadastros e 3 logins. Espera 4 minutos. O script para, pausa e reinicia só o `db` e o `auth` desta stack, e no
fim, mesmo com erro, sobe tudo de novo. Se ele for interrompido, rode à mão:

```bash
unset COMPOSE_PROJECT_NAME COMPOSE_FILE
grep -q '^name: rende-auth' docker-compose.yml || { echo "pasta errada"; exit 1; }
docker compose unpause db; docker compose up -d --no-build; docker compose ps -a
```

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R6.1 | o banco reinicia enquanto ninguém usa o serviço; depois, três renovações e um login | tudo 200, sem 500 no primeiro uso | API.md, Renovação e Login; regra 7 |
| R6.2 | banco parado: renovar, sair e cadastrar | 500 no envelope, com `no-store` e sem mexer no cookie; o tempo de espera: sem expectativa | API.md, Cookie; RN-15 |
| R6.3 | banco de volta: renovar com os mesmos dois cookies | 200 nos dois: nada foi gasto nem encerrado | API.md, Cookie |
| R6.4 | banco travado (pausado) durante uma renovação; depois, o mesmo cookie | o tempo e o status: sem expectativa. Depois, 200, ou 409 se a troca chegou a ser gravada | RN-09, RN-10 |
| R6.5 | o serviço reinicia com alguém renovando a cada meio segundo | nenhum 500. Se a sessão terminar em 401, veja se uma resposta se perdeu (risco aceito) | API.md, Renovação sem resposta |
| R6.6 | o serviço parte com o banco parado | sai com código 1; a **saída de erro** tem uma mensagem direta. Pilha no log comum é esperada. Nenhuma das duas tem senha nem connection string | spec, Configuração; RN-18, RN-20 |
| R6.7 | tudo de volta | `/health` 200, mesmo `kid`, a sessão do R6.5 ainda renova | RN-07; ROADMAP, critérios |

```js
// r6.mjs
import {
  JWKS, LOGIN, LOGOUT, REFRESH, REGISTER, account, compose, docker, errorOutput, freshWindow, hide, keep, post, say, send, show, sleep,
  waitDatabase, waitService,
} from './qa.mjs';

const who = account('r6');
const refresh = (cookie, options) => send('POST', REFRESH, { cookie, ...options });
const kid = async () => (await send('GET', JWKS)).json?.keys?.[0]?.kid;

await freshWindow();
const kidBefore = await kid();
const jars = [{}, {}, {}];
keep(jars[0], show('preparo', 'cadastro', await post(REGISTER, who)));
keep(jars[1], show('preparo', 'login', await post(LOGIN, who)));
keep(jars[2], show('preparo', 'login', await post(LOGIN, who)));
await Promise.all(jars.map(async jar => keep(jar, await refresh(jar.cookie))));

try {
  await compose('restart', 'db');
  await waitDatabase();
  for (const [i, jar] of jars.entries()) keep(jar, show('R6.1', `renovação ${i + 1}`, await refresh(jar.cookie)));
  show('R6.1', 'login', await post(LOGIN, who));
  for (const [i, jar] of jars.entries()) keep(jar, show('R6.1', `segunda renovação ${i + 1}`, await refresh(jar.cookie)));

  await compose('stop', 'db');
  keep(jars[0], show('R6.2', 'renovar', await refresh(jars[0].cookie)));
  keep(jars[1], show('R6.2', 'sair', await send('POST', LOGOUT, { cookie: jars[1].cookie })));
  show('R6.2', 'cadastrar', await post(REGISTER, account('r6-parado')));
  await compose('start', 'db');
  await waitDatabase();
  keep(jars[0], show('R6.3', 'mesmo cookie da renovação', await refresh(jars[0].cookie)));
  keep(jars[1], show('R6.3', 'mesmo cookie da saída', await refresh(jars[1].cookie)));

  await compose('pause', 'db');
  const stuck = show('R6.4', 'renovar com o banco travado', await refresh(jars[2].cookie, { patience: 90_000 }));
  await compose('unpause', 'db');
  await sleep(2_000);
  if (!stuck.token) keep(jars[2], show('R6.4', 'mesmo cookie', await refresh(jars[2].cookie)));

  const jar = jars[0], seen = [];
  let running = true;
  const loop = (async () => {
    while (running && seen.at(-1) !== 401) {
      seen.push(keep(jar, await refresh(jar.cookie, { patience: 5_000 })).status);
      await sleep(500);
    }
  })();
  await sleep(2_000);
  await compose('restart', 'auth');
  await waitService();
  await sleep(4_000);
  running = false;
  await loop;
  say('R6.5', `respostas, na ordem: ${seen.join()}`);

  await compose('stop', 'db');
  const id = (await compose('ps', '-aq', 'auth')).trim();
  const since = new Date().toISOString();
  const begin = performance.now();
  await docker('restart', id);
  let state;
  do {
    await sleep(1_000);
    state = (await docker('inspect', '-f', '{{.State.Running}} {{.State.ExitCode}}', id)).trim();
  } while (state.startsWith('true') && performance.now() - begin < 120_000);
  say('R6.6', `em execução e código: ${state}, em ${Math.round((performance.now() - begin) / 1_000)} s`);
  say('R6.6', `saída de erro: ${hide(await errorOutput(since, id)).trim().slice(0, 600) || 'vazia'}`);
  const log = await docker('logs', '--since', since, id);
  say('R6.6', `linhas de pilha: ${log.match(/^\s+at /gm)?.length ?? 0}; "Password=": ${log.includes('Password=')}; "Host=": ${log.includes('Host=')}`);
  console.log(hide(log).split('\n').slice(-12).join('\n'));
} finally {
  await compose('unpause', 'db').catch(() => {});
  await compose('up', '-d', '--no-build');
  await waitService();
}

say('R6.7', `mesmo kid: ${kidBefore !== undefined && kidBefore === await kid()}`);
if (jars[0].cookie) show('R6.7', 'sessão do R6.5', await refresh(jars[0].cookie));
console.log(await compose('ps', '-a'));
```

No R6.1, um 500 na primeira renovação com 200 na segunda ainda é achado: quem abrir o app logo depois de uma manutenção
do banco vê um erro.

## R7. Registro

Gasta 3 logins. Espera 1 minuto. Roda depois do R6 e antes do R8. A validação já procurou segredos no log do fluxo
comum. Aqui entram os casos que ela não teve: corpo estranho, cadastro simultâneo, pedido abandonado e banco fora do ar.

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R7.1 | senha digitada no campo do e-mail, sem e com `@` | 400 e 401 | RN-01, RN-04 |
| R7.2 | e-mails, senhas, cookies e tokens dos R1 a R7 no log do `auth` | nenhum | RN-20 |
| R7.3 | os mesmos, no log do `db` e do `migrator` | nenhum. A RN-20 não diz se vale para o log do banco: se aparecer, registre o serviço, a quantidade e o tipo da linha | RN-20 e a validação, que procurou nos três |
| R7.4 | erros do `auth` | só os do R6, com o banco fora do ar. Um erro causado por corpo estranho, cadastro simultâneo ou pedido abandonado é achado | regra 7 |
| R7.5 | eventos com o `id` das contas do R3 e do R5 | conta criada, login certo, login recusado com o motivo, bloqueio, reuso e saída | RN-20 |
| R7.6 | formulário enviado com e-mail e senha na URL, por `GET` e por `POST` | 405 e 415 no envelope; o R7.2 não acha nenhum dos dois valores no log | RN-20; API.md, Rotas e Pedido de outro site |

```js
// r7.mjs
import { LOGIN, compose, freshWindow, hide, mark, post, readLines, say, send, show, stamp } from './qa.mjs';

await freshWindow();
const typed = `minha senha no lugar errado ${stamp}`;
const typedWithAt = `minha-senha-errada-${stamp}@casa.example.com`;
show('R7.1', 'senha no campo do e-mail', await post(LOGIN, { email: typed, password: typed }));
show('R7.1', 'senha com @', await post(LOGIN, { email: typedWithAt, password: typedWithAt }));

const inUrl = `senha-na-url-${stamp}`;
const emailInUrl = `qa-r7-url-${stamp}`;
mark(inUrl, emailInUrl);
const query = `email=${emailInUrl}%40example.com&password=${inUrl}`;
show('R7.6', 'GET com a senha na URL', await send('GET', `${LOGIN}?${query}`));
show('R7.6', 'formulário com a senha na URL',
  await post(`${LOGIN}?${query}`, query, { type: 'application/x-www-form-urlencoded' }));

const marks = [...readLines('marcas.txt').map(line => JSON.parse(line)), 'Password=', 'PRIVATE KEY', 'eyJ'];
const kind = value => value.includes('@') ? 'e-mail' : /\s/.test(value) ? 'senha' : value.length > 40 ? 'token' : 'outro';
const clean = line => {
  let text = line;
  for (const value of marks) {
    for (let at; (at = text.toLowerCase().indexOf(value.toLowerCase())) >= 0;) {
      text = `${text.slice(0, at)}[MARCA]${text.slice(at + value.length)}`;
    }
  }
  return hide(text).slice(0, 220);
};

say('R7.2', `${marks.length} valores procurados`);
const logs = {};
for (const service of ['auth', 'db', 'migrator']) {
  logs[service] = (await compose('logs', '--no-color', '--no-log-prefix', service)).split('\n');
  const text = logs[service].join('\n').toLowerCase();
  const found = marks.filter(value => text.includes(value.toLowerCase()));
  const kinds = Object.entries(Object.groupBy(found, kind)).map(([name, values]) => `${name}: ${values.length}`);
  say(service === 'auth' ? 'R7.2' : 'R7.3', `${service}: ${logs[service].length} linhas, ${found.length} valores achados ${kinds.join(', ')}`);
  const lines = logs[service].filter(line => found.some(value => line.toLowerCase().includes(value.toLowerCase())));
  [...new Set(lines.map(clean))].slice(0, 8).forEach(line => console.log(`    ${line}`));
}

const errors = {};
logs.auth.forEach((line, i) => {
  if (/^(fail|crit)\b/.test(line)) {
    const text = clean(`${line} ${logs.auth[i + 1]?.trim() ?? ''}`);
    errors[text] = (errors[text] ?? 0) + 1;
  }
});
say('R7.4', `${Object.keys(errors).length} erros diferentes no auth`);
Object.entries(errors).forEach(([text, times]) => console.log(`    ${times}x ${text}`));

const ids = readLines('contas.txt');
const events = new Set(logs.auth.filter(line => ids.some(id => line.includes(id)))
  .map(line => clean(line.trim().replace(/[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}/gi, '[ID]'))));
say('R7.5', `textos diferentes com o id de uma conta do QA: ${events.size}`);
events.forEach(line => console.log(`    ${line}`));
```

A saída troca cada valor achado por `[MARCA]`. Se o R7.4 vier vazio mesmo depois do R6, o formato do log é outro:
procure os erros à mão com `docker compose logs auth`. Para saber de que roteiro veio um erro, use `docker compose logs
-t auth`.

## R8. Atrás de um proxy

Gasta até 46 logins, todos para contas que não existem. Espera 1 minuto. O front vai usar um Nginx na frente deste
serviço (ver as [pendências do ROADMAP](ROADMAP.md#renda-fixa-web)). Aqui a máquina faz o papel do proxy.

O script grava um override do Compose na pasta temporária, fora do repositório, com **uma chave**:
`ForwardedHeaders__KnownNetworks__0`, com o endereço do gateway da rede da stack em `/32`. Os limites continuam os
padrões. No fim, ele recria o `auth` sem o override.

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R8.1 | controle: 12 logins, cada um com um `X-Forwarded-For` diferente | nenhum 429. Se houver, o Docker mostra outro endereço de origem: os demais são `NÃO EXECUTADO` | EXECUCAO.md, Proxy |
| R8.2 | logins com o mesmo endereço até o 429; depois, com outro endereço e sem o cabeçalho | 429 em até 21; 401 nos outros dois | RN-14 |
| R8.3 | lista com o endereço esgotado no fim; lista com ele no começo; duas linhas do cabeçalho, com ele na última | 429, 401 e 429: só o último conta | EXECUCAO.md, Proxy |
| R8.4 | endereço esgotado com porta (`198.51.100.7:5555`) | sem expectativa | |
| R8.5 | cabeçalho vazio, `abc`, `198.51.100.999`, IPv6 com porta e 300 endereços | sem expectativa; nunca 500 | regra 7 |
| R8.6 | `X-Forwarded-Host` e `X-Forwarded-Proto` com outros valores | sem expectativa: a documentação só fala do `X-Forwarded-For` | EXECUCAO.md, Proxy |

```js
// r8.mjs
import { writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { LOGIN, compose, docker, folder, freshWindow, post, say, show, stamp, waitService } from './qa.mjs';

const nobody = { email: `qa-r8-ninguem-${stamp}@example.com`, password: 'uma senha qualquer' };
const from = (address, more = {}) =>
  post(LOGIN, nobody, { headers: { ...(address === undefined ? {} : { 'X-Forwarded-For': address }), ...more } });

const gateway = (await docker('network', 'inspect', 'rende-auth_default', '-f', '{{(index .IPAM.Config 0).Gateway}}')).trim();
const override = join(folder, 'override.yml');
writeFileSync(override, `services:\n  auth:\n    environment:\n      ForwardedHeaders__KnownNetworks__0: "${gateway}/32"\n`);

try {
  await compose('-f', override, 'up', '-d', '--no-deps', '--no-build', 'auth');
  await waitService();
  await freshWindow();

  const control = [];
  for (let i = 1; i <= 12; i++) control.push((await from(`203.0.113.${i}`)).status);
  say('R8.1', control.join());

  let r, count = 0;
  do r = await from('198.51.100.7'); while (++count < 21 && r.status !== 429);
  show('R8.2', `198.51.100.7, pedido ${count}`, r);
  show('R8.2', 'outro endereço', await from('198.51.100.8'));
  show('R8.2', 'sem o cabeçalho', await from());
  show('R8.3', 'esgotado no fim da lista', await from('203.0.113.200, 198.51.100.7'));
  show('R8.3', 'esgotado no começo da lista', await from('198.51.100.7, 203.0.113.200'));
  show('R8.3', 'duas linhas, esgotado na última', await from(['203.0.113.202', '198.51.100.7']));
  show('R8.4', 'esgotado com porta', await from('198.51.100.7:5555'));
  show('R8.5', 'vazio', await from(''));
  show('R8.5', 'abc', await from('abc'));
  show('R8.5', '198.51.100.999', await from('198.51.100.999'));
  show('R8.5', 'IPv6 com porta', await from('[2001:db8::1]:443'));
  show('R8.5', '300 endereços', await from(Array.from({ length: 300 }, (_, i) => `203.0.113.${i % 250}`).join(', ')));
  show('R8.6', 'outro host e https', await from('203.0.113.201', { 'X-Forwarded-Host': 'outro.example', 'X-Forwarded-Proto': 'https' }));
} finally {
  await compose('up', '-d', '--no-deps', '--no-build', 'auth');
  await waitService();
}

const id = (await compose('ps', '-q', 'auth')).trim();
const settings = await docker('inspect', '-f', '{{json .Config.Env}}', id);
say('fim', `override fora da configuração: ${!settings.includes('KnownNetworks')}`);
```

Se `rende-auth_default` não existir, veja o nome certo com `docker network ls --filter name=rende-auth` e ajuste a cópia
do script.

## Encerramento

Apague as contas de teste e a pasta temporária, que guarda senhas e tokens de teste. As saídas de que o relatório
precisa já devem estar nele. A stack continua no ar, com a configuração padrão.

```bash
unset COMPOSE_PROJECT_NAME COMPOSE_FILE
grep -q '^name: rende-auth' docker-compose.yml || { echo "pasta errada"; exit 1; }
echo "DELETE FROM \"USERS\" WHERE \"NORMALIZED_EMAIL\" LIKE 'QA-%@EXAMPLE.COM';" \
  | docker compose exec -T db psql -U rende_auth -d rende_auth
rm -rf "${TMPDIR:-/tmp}/rende-auth-qa"
docker compose ps -a && curl -s http://127.0.0.1:8081/health
git status --short docs docker-compose.yml
```

Esperado: `DELETE` com o número de contas, `db` e `auth` no ar, `Healthy`, e o relatório como único arquivo novo.

## Fora do roteiro

| O que | Por quê |
|---|---|
| Cookie em navegadores: `Secure` em `http://127.0.0.1`, prefixo `__Secure-`, `SameSite=Strict` e `Sec-Fetch-Site` reais | Só um navegador aplica essas regras. O R3 imita só a guarda do cookie. Conferir com as telas do front |
| Nginx real, com o TLS e o cabeçalho que ele acrescenta | É trabalho no repositório do front. O R8 cobre só o lado deste serviço |
| CI, imagens no GHCR, smoke do pipeline, trava da `latest` e Dependabot | Só o GitHub executa. São as pendências da validação |
| Token de acesso alterado, vencido, de outro emissor, com `alg` trocado ou `none` | Nenhuma rota deste serviço recebe o token. A validação já testou com o JWKS, e quem recusa é a `renda-fixa-api` |
| Sessão de 7 e de 30 dias | Exigiria mudar o relógio ou os dados. Os testes cobrem os dois lados de cada limite |
| Diferença de tempo entre as recusas do login | A validação mediu. Medir melhor exige volume, e o que sobra é risco aceito |
| Volume, ataque distribuído e negação de serviço | Fora das regras do QA |
| Mac com ARM e Linux nativo | Não há máquina para isso neste QA |

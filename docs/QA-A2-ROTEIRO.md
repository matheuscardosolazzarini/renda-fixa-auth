# Roteiro de QA: fase A2

## Objetivo

Procurar o que a [validação](VALIDACAO-A2.md) não cobriu na troca de senha e na saída de todos os aparelhos. As regras
são a RN-21, a RN-22, a RN-23 e a RN-24 da [especificação](ESPECIFICACAO.md#regras-de-negócio). O contrato é o
[API.md](API.md).

As perguntas de cada caso: **uma pessoa comum fica sem saída? Alguma sessão ou senha sobrevive à revogação? Sai um erro
500?**

Os casos são perguntas, não achados. Nada aqui afirma que o serviço falha.

| Roteiro | O que procura | Trocas | Logins | Cadastros | Espera |
|---|---|---|---|---|---|
| [R1](#r1-pedidos-estranhos-e-dois-problemas-juntos) | corpo, método e tipo fora do comum; ordem das recusas | 19 | até 11 | 2 | 3 min |
| [R2](#r2-senha-nova-como-digitada) | Unicode, espaços, limites, e entrar depois | 18 | 9 | 1 | 4 min |
| [R3](#r3-cookie-e-origem-do-pedido) | cookie alterado, duplicado, trocado, vencido, de outra conta | 17 | 10 | 3 | 3 min |
| [R4](#r4-pausa-da-troca) | contagem, limite por IP no caminho, fim da pausa, bloqueio do login | 38 | 11 | 3 | 9 min |
| [R5](#r5-corridas-e-pedido-abandonado) | envio duplo, pedidos juntos, resposta perdida | até 25 | até 45 | 5 | 7 min |
| [R6](#r6-banco-e-serviço-no-meio-de-uma-troca) | banco e serviço reiniciados, parados ou pausados | 6 | até 10 | 5 | 2 min |
| [R7](#r7-demonstração-registro-e-mensagens) | conta de demonstração, log, textos | 6 | 3 | 0 | 1 min |
| [R8](#r8-leitura-por-uma-pessoa-leiga) | mensagens e documentação ao pé da letra | 3 | 6 | 1 | 1 min |

São cerca de 30 minutos, com os pedidos incluídos. Com a leitura dos resultados e a repetição do que parecer errado, até
1h30.

### Regra e casos

| Regra | Casos |
|---|---|
| RN-21, troca de senha | R1.1 a R1.13, R2 e R3 inteiros, R7.1 |
| RN-22, limite de erros da senha atual | R4.1 a R4.10 |
| RN-23, sem meio-termo | R5.1 a R5.7, R6.1 a R6.6 |
| RN-24, sair de todos | R1.14 a R1.16, R3.6, R3.7, R4.8, R5.8 a R5.11, R6.1, R6.2, R6.7, R7.2 |
| Apoio: RN-02 (senha), RN-05 (bloqueio), RN-10 (token trocado) | R2; R4.9; R3.6 e R5 |
| Apoio: RN-12 e RN-15 (cookie, envelope e `no-store`), RN-13 (outro site) | todas as linhas, pelo `check`; R1.12, R1.15 e R3.9 |
| Apoio: RN-14 (limite por IP), RN-16 (demonstração), RN-20 (log) | R4.4; R7.1 e R7.2; R7.3 a R7.5 |

## Ambiente

- Só a stack deste repositório: projeto Compose `rende-auth`, em `http://127.0.0.1:8081`, com os **limites padrão**, já
  no ar, com o banco em `healthy`.
- Git Bash, Docker com Compose v2 e Node.js 26. Tudo roda da **raiz deste repositório**.
- Na época do QA, dois nomes de contêiner coincidiam com os da stack `rende`; o `docker-compose.yml` foi corrigido
  depois ([EXECUCAO.md](EXECUCAO.md#subir-com-o-compose)). Quem sobe a stack usa um override fora do repositório, que só muda o
  `container_name` do `db` e do `migrator`. Por isso os scripts acham o contêiner pelo **projeto e serviço**, nunca pelo
  nome, e **nunca rodam `docker compose up`**: sem o override, ele tentaria recriar os contêineres.

## Regras de execução

Valem as [regras do roteiro da A1](QA-A1-ROTEIRO.md#regras-de-execução), da 3 à 11. No lugar das duas primeiras:

1. Um roteiro por vez, na ordem. Os limites por IP são divididos por todos. O R7 lê o log dos anteriores, e recriar o
   contêiner apagaria esse log.
2. Só a stack `rende-auth`, sempre com `docker compose -p rende-auth`. Nenhum comando nas stacks `rende`, `rende-dev` e
   `renda-fixa-api`. Nunca `down -v`, `prune` nem `up`. Os volumes `rende_auth-*`, com sublinhado, não são deste
   repositório.

A exceção da regra 7 da A1 (erro 500 esperado) aqui vale só para o banco parado ou reiniciado de propósito: R6.2 e R6.3.

### Cotas

| Limite por IP e por minuto (RN-14) | Serviço | Os scripts usam no máximo |
|---|---|---|
| Trocas de senha, inclusive as recusadas | 5 | 5 a cada 61 segundos |
| Logins | 10 | 10 a cada 61 segundos |
| Cadastros | 5 | 5 a cada 61 segundos |
| Total | 120 | 110 a cada 61 segundos |

O próprio script conta os pedidos e espera quando a cota acaba. A conta fica em `cotas.json`, na pasta temporária, e
vale de um script para o outro: não é preciso esperar entre eles, e a conta dos minutos acima já conta com isso. Só o
R4.4 passa do limite de propósito. **Não mande outros pedidos ao serviço enquanto um script roda.** Um `429` por IP fora
do R4.4 sai com `CONFERIR`: espere um minuto e repita o script.

### Como ler a saída

As linhas têm a forma do [roteiro da A1](QA-A1-ROTEIRO.md#preparo). Além disso, o `check` compara cada resposta com o
esperado: status, `fields`, texto, envelope, `no-store`, `Retry-After`, e se o cookie foi trocado, apagado ou mantido,
com os atributos do [API.md](API.md#cookie-do-token-de-renovação). O que não bate aparece na linha seguinte, com
`CONFERIR` e o motivo. A última linha traz o total.

`CONFERIR` não é veredito: pode ser o serviço, o script ou a janela do limite. Uma saída sem `CONFERIR` também não
basta: leia as linhas "sem expectativa" e as mensagens.

### Já conhecido, não é bug

- Os [riscos aceitos da A2](SPEC-A2-EXECUCAO.md#riscos-aceitos) e os da
  [A1](SPEC-A1-EXECUCAO.md#riscos-aceitos), inclusive: token de acesso que vale até vencer, resposta perdida na rede,
  saída de todos sem pedir a senha, e login que termina logo depois da saída de todos e fica de pé.
- Senha com acento composto de outra forma (NFC e NFD) pode não bater (D-1 da spec da A1).
- Uma saída de todos cuja gravação foi confirmada, mas com a resposta perdida entre o banco e o serviço, pode responder
  401 em vez de 204 (D-19 da spec).
- As decisões K1, K2 e K3 do [ROADMAP](ROADMAP.md#riscos-baixos-do-qa-decididos-em-24122026).

### Contas

Cada script cria as próprias, `qa-<roteiro>-<marca de tempo>@example.com`. A conta de demonstração só é usada no R7, e a
senha dela nunca muda. Dois atalhos mexem no banco, sempre pelo `id` de uma conta criada pelo próprio script:

- o R3.8 envelhece a data de uma sessão, porque esperar 7 ou 30 dias não dá;
- o R5.7, o R5.11 e o R6 seguram por alguns segundos a linha da conta em `USERS`, para a interrupção cair no meio da
  gravação.

## Preparo

Uma vez, no Git Bash, na raiz do repositório. O segundo comando extrai o `qa.mjs` do roteiro da A1 e os scripts deste.

```bash
export QA="${TMPDIR:-/tmp}/rende-auth-qa-a2" && mkdir -p "$QA"
node -e '
const fs = require("fs"), path = require("path");
for (const [file, only] of [["docs/QA-A1-ROTEIRO.md", "qa.mjs"], ["docs/QA-A2-ROTEIRO.md"]]) {
  const text = fs.readFileSync(file, "utf8").replaceAll("\r\n", "\n");
  for (const [, code, name] of text.matchAll(/^```js\n(\/\/ (\S+\.mjs)\n[\s\S]*?)^```$/gm)) {
    if (only && name !== only) continue;
    fs.writeFileSync(path.join(process.argv[1], name), code);
    console.log(name);
  }
}' "$QA"
unset QA_URL COMPOSE_PROJECT_NAME COMPOSE_FILE
git rev-parse --short HEAD && node -v && docker compose -p rende-auth ps -a && curl -si http://127.0.0.1:8081/health
```

Esperado: `qa.mjs`, `a2.mjs` e `r1.mjs` a `r7.mjs` na lista; `db` `healthy`, `migrator` com saída 0, `auth` no ar;
`/health` com 200. Anote o commit e a versão do Node. Se os contêineres não aparecerem, pare: a stack no ar não é a
deste repositório.

Em cada comando novo, repita a primeira linha, e troque `r1` pelo roteiro da vez:

```bash
export QA="${TMPDIR:-/tmp}/rende-auth-qa-a2"; node "$QA/r1.mjs" > "$QA/r1.txt" 2>&1; cat "$QA/r1.txt"
```

Rode **todos** em segundo plano, e espere o fim antes do próximo. O R4 e o R5 podem passar de 10 minutos.

O `a2.mjs` completa o `qa.mjs` com as rotas novas, as cotas e a conferência:

```js
// a2.mjs
import { appendFileSync, existsSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import * as qa from './qa.mjs';

export * from './qa.mjs';
const { COOKIE, LOGIN, REFRESH, REGISTER, folder, mark, say, sleep } = qa;

export const CHANGE = '/api/auth/change-password';
export const LEAVE_ALL = '/api/auth/logout-all';

// Trechos dos textos do API.md, para conferir qual recusa saiu.
export const TEXT = {
  ended: 'Sua sessão terminou. Entre de novo.',
  exchanged: 'Sua sessão acabou de ser renovada em outra aba.',
  otherSite: 'Este pedido só pode ser feito pelo próprio Rende.',
  demo: 'A senha da conta de demonstração não pode ser trocada.',
  paused: 'A troca de senha está pausada',
  ipLimit: 'Foram muitas tentativas de trocar a senha em pouco tempo.',
  wrong: 'A senha atual está incorreta.',
  noCurrent: 'Informe a senha atual.',
  noNew: 'Informe a senha nova.',
  short: 'pelo menos 15 caracteres',
  long: 'no máximo 128 caracteres',
  email: 'A senha não pode ser igual ao e-mail.',
  common: 'Esta senha é muito comum.',
  same: 'A senha nova precisa ser diferente da atual.',
};

// Cotas por IP: a lista guarda a hora de cada pedido e vale entre os scripts.
const SPAN = 61_000;
const limits = { change: 5, register: 5, login: 10, all: 110 };
const bookFile = join(folder, 'cotas.json');
const book = existsSync(bookFile) ? JSON.parse(readFileSync(bookFile, 'utf8')) : {};
const totals = {};
let waited = 0;
let doubts = 0;

function kindOf(path) {
  const route = path.split('?')[0].toLowerCase().replace(/\/$/, '');
  return { [CHANGE]: 'change', [REGISTER]: 'register', [LOGIN]: 'login' }[route];
}

function used(kind) {
  book[kind] = (book[kind] ?? []).filter(time => Date.now() - time < SPAN);
  return book[kind].length;
}

function take(kinds) {
  for (const kind of kinds) {
    used(kind);
    book[kind].push(Date.now());
    totals[kind] = (totals[kind] ?? 0) + 1;
  }
  writeFileSync(bookFile, JSON.stringify(book));
}

// Espera até caberem todos os pedidos de uma corrida: room({ change: 2, login: 1 }).
export async function room(needs) {
  const all = Object.values(needs).reduce((sum, count) => sum + count, 0);
  for (;;) {
    const waits = Object.entries({ all, ...needs })
      .map(([kind, count]) => [kind, used(kind) + count - limits[kind]])
      .filter(([, excess]) => excess > 0)
      .map(([kind, excess]) => [kind, book[kind][Math.min(excess, book[kind].length) - 1] + SPAN - Date.now()]);
    if (waits.length === 0) return;
    const [kind, wait] = waits.reduce((a, b) => (a[1] > b[1] ? a : b));
    console.log(`... ${Math.ceil(wait / 1_000)} s pela cota (${kind})`);
    waited += Math.max(wait, 50);
    await sleep(Math.max(wait, 50));
  }
}

// overLimit: manda mesmo sem cota.
export async function send(method, path, options = {}) {
  const kinds = ['all', kindOf(path)].filter(Boolean);
  if (options.overLimit !== true) {
    while (kinds.some(kind => used(kind) + 1 > limits[kind])) {
      await room(Object.fromEntries(kinds.filter(kind => kind !== 'all').map(kind => [kind, 1])));
      if (kinds.length === 1 && used('all') + 1 > limits.all) await room({ all: 1 });
    }
  }
  take(kinds);
  const { body } = options;
  let fields = body;
  if (typeof body === 'string') {
    try { fields = JSON.parse(body); } catch { fields = undefined; }
  }
  // O id da conta pode sair no log (RN-20): não é marca.
  const isId = value => /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value);
  if (fields && typeof fields === 'object' && !Buffer.isBuffer(fields)) mark(...Object.values(fields).filter(value => !isId(value)));
  const r = await qa.send(method, path, options);
  return Object.assign(r, { path, overLimit: options.overLimit });
}

export const post = (path, body, options) => send('POST', path, { body, ...options });
export const refresh = (cookie, options) => send('POST', REFRESH, { cookie, ...options });
export const leaveAll = (cookie, options) => send('POST', LEAVE_ALL, { cookie, ...options });
export const change = (cookie, currentPassword, newPassword, options) =>
  post(CHANGE, { currentPassword, newPassword }, { cookie, ...options });

export function doubt(text) {
  doubts++;
  console.log(`    CONFERIR: ${text}`);
}

function cookieProblem(r, expected) {
  const lines = (r.headers['set-cookie'] ?? []).filter(line => line.startsWith(`${COOKIE}=`));
  const seen = r.token === undefined ? 'mantido' : r.token === '' ? 'apagado' : 'novo';
  if (lines.length > 1) return `${lines.length} cookies na mesma resposta`;
  if (seen !== expected) return `cookie ${seen}, esperado ${expected}`;
  if (seen === 'mantido') return undefined;
  const attributes = lines[0].toLowerCase().split(';').slice(1).map(part => part.trim());
  const missing = ['path=/api/auth', 'secure', 'httponly', 'samesite=strict'].filter(part => !attributes.includes(part));
  if (missing.length > 0) return `cookie sem ${missing.join(', ')}`;
  return attributes.some(part => part.startsWith('domain')) ? 'cookie com Domain' : undefined;
}

// status: número, lista, ou null (sem expectativa). As regras gerais valem em todos.
export function check(id, what, r, status, { field, text } = {}) {
  qa.show(id, what, r);
  const allowed = status === null ? undefined : [status].flat();
  if (allowed && !allowed.includes(r.status)) doubt(`status ${r.status}, esperado ${allowed.join(' ou ')}`);
  if (typeof r.status !== 'number') return r;
  if (r.status >= 500 && !allowed?.includes(r.status)) doubt('erro 500 é sempre achado');

  const message = r.json?.message ?? '';
  if (r.json?.message) appendFileSync(join(folder, 'mensagens.txt'), `${JSON.stringify([r.status, message])}\n`);
  if (allowed?.includes(r.status)) {
    if (text !== undefined && !message.includes(text)) doubt(`texto esperado: ${text}`);
    if (field !== undefined && r.json?.fields?.join() !== field) doubt(`fields esperado: ${field || 'vazia'}`);
  }

  if (!r.path.toLowerCase().startsWith('/api/auth')) return r;
  if (!r.headers['cache-control']?.includes('no-store')) doubt('sem no-store');
  if (r.status === 204 ? r.text !== '' : r.json?.statusCode !== r.status) doubt('corpo fora do contrato');
  if (r.status === 429 && !(Number(r.headers['retry-after']) > 0)) doubt('429 sem Retry-After');
  if (r.status === 429 && message.startsWith('Foram muit') && !r.overLimit) doubt('limite por IP fora de hora');
  const expected = r.status === 200 || r.status === 201 ? 'novo'
    : r.status === 204 || (r.status === 401 && kindOf(r.path) !== 'login') ? 'apagado' : 'mantido';
  const problem = cookieProblem(r, expected);
  if (problem) doubt(problem);
  return r;
}

// Entra com cada senha: exatamente uma tem de valer. Devolve a que valeu, com o cookie da sessão aberta.
export async function entersWith(id, email, passwords) {
  const open = [];
  for (const [name, password] of Object.entries(passwords)) {
    const r = await post(LOGIN, { email, password });
    if (r.status === 200) open.push({ name, password, cookie: r.token });
    else if (r.status !== 401) doubt(`login com a senha ${name}: ${r.status}`);
  }
  say(id, `entra com a senha: ${open.map(item => item.name).join(' e ') || 'nenhuma'}`);
  if (open.length !== 1) doubt('uma senha, e só uma, deveria entrar');
  return open[0] ?? {};
}

export async function newAccount(id) {
  const who = qa.account(id);
  const r = check('preparo', `cadastro ${id}`, await post(REGISTER, who), 201);
  return { ...who, id: r.json?.data?.user?.id, cookie: r.token };
}

export async function openSession(who, password = who.password) {
  const r = await post(LOGIN, { email: who.email, password });
  if (r.status !== 200) doubt(`login de preparo: ${r.status}`);
  return r.token;
}

// SQL só com id de conta, nunca com e-mail: o banco escreve no log o comando que falha.
export const sql = async text => (await qa.compose('exec', '-T', 'db', 'psql', '-U', 'rende_auth', '-d', 'rende_auth',
  '-At', '-c', text)).trim();

// Segura a linha da conta: a troca e a saída de todos param na gravação até o prazo acabar.
export async function holdAccount(id, seconds) {
  const done = sql(`BEGIN; SELECT 1 FROM "USERS" WHERE "ID" = '${id}' FOR UPDATE; SELECT pg_sleep(${seconds}); COMMIT;`)
    .catch(() => {});
  await sleep(1_500);
  return { done };
}

// Guarda carimbos e hashes, que não podem sair no log: o R7 procura.
export async function saveStamps() {
  const stamps = (await sql(
    'SELECT unnest(ARRAY["SECURITY_STAMP", "CONCURRENCY_STAMP", "PASSWORD_HASH"]::text[]) FROM "USERS"')).split('\n');
  mark(...stamps);
}

// Última linha de cada script.
export async function finish() {
  await saveStamps();
  say('fim', `pedidos ${JSON.stringify(totals)}; espera pelas cotas ${Math.round(waited / 1_000)} s; CONFERIR: ${doubts}`);
}
```

Nas tabelas, "`S`" é o cookie válido da sessão. O método, a rota, os cabeçalhos e o corpo exatos estão no script: a
função `change` manda `POST /api/auth/change-password` com `{ "currentPassword", "newPassword" }` em JSON e o cookie, e
a `leaveAll` manda `POST /api/auth/logout-all` com o cookie e sem corpo.

## R1. Pedidos estranhos e dois problemas juntos

A validação já viu `{`, `[]`, `null`, corpo grande com tamanho declarado e `GET`. Aqui, sempre com sessão válida, o
"controle" prova que nada mudou.

| Caso | Pedido | Esperado | Origem |
|---|---|---|---|
| R1.1 | troca com `"texto"` | 400 no envelope, mensagem útil | API.md, Envelope |
| R1.2 | `{}`; `currentPassword` nulo | 400, `currentPassword`, "Informe a senha atual." | API.md, Recusas |
| R1.3 | senha nova em lista; corpo cortado em `{"currentPassword":` | 400, com o rótulo e o campo de cada uma | API.md, Envelope |
| R1.4 | senha nova com meio emoji; senha atual com bytes que não são UTF-8 | 400 no envelope, nunca 500 | RN-15; API.md, Envelope |
| R1.5 | sem `Content-Type`; formulário | 415 | API.md, Troca de senha |
| R1.6 | 20.000 bytes em `Transfer-Encoding: chunked` | 413 | especificação, Tamanho do corpo |
| R1.7 | `OPTIONS` de outra origem | 405, sem `Access-Control-*` | API.md, Rotas e Pedido de outro site |
| R1.8 | controle: renovar com `S` e entrar com a senha de sempre | 200 e 200 | API.md, Recusas |
| R1.9 | token de acesso em `Authorization`, sem cookie | 401, cookie apagado | API.md, Troca de senha |
| R1.10 | cookie da conta A, com `Authorization`, `email` e `userId` da conta B e `keepOtherSessions` | 200 para a A, e o outro aparelho da A cai; a B não muda. Se o campo a mais for recusado: 400 | RN-21 |
| R1.11 | nomes em maiúsculas e `newPassword` repetida | sem expectativa; no fim, uma senha só entra | |
| R1.12 | dois problemas: sem cookie e `{}`; sem cookie e corpo cortado; outro site com `text/plain` | 401; 400; 403 | RN-21; API.md, Recusas (ordem) |
| R1.13 | senha atual errada e nova curta; atual vazia e nova curta | 400 em `newPassword`; 400 em `currentPassword` | RN-21, item 5 antes do 6 |
| R1.14 | sair de todos por `GET` e `PUT` | 405; a sessão continua | API.md, Rotas e Cookie |
| R1.15 | sair de todos com `cross-site`, `same-site` e `Cross-Site`, com `S` | 403 nos dois primeiros; o terceiro, sem expectativa; `S` renova | RN-13 |
| R1.16 | sair de todos com corpo JSON, de texto, de 20.000 bytes e cortado; e com `none` em `/API/AUTH/LOGOUT-ALL/` | a rota "não tem corpo": com corpo, sem expectativa além de 204 ou 4xx. Com 204, a sessão acabou | RN-24; API.md, Saída de todos |
| R1.17 | as duas rotas no OpenAPI | status da tabela de rotas | API.md, Rotas |

```js
// r1.mjs
import {
  CHANGE, LEAVE_ALL, TEXT, change, check, doubt, entersWith, finish, leaveAll, newAccount, openSession, post, refresh, say,
  send, stamp,
} from './a2.mjs';

const a = await newAccount('r1-a');
const b = await newAccount('r1-b');
const next = `outra senha do roteiro ${stamp}`;
let s = a.cookie;
const raw = (body, options) => post(CHANGE, body, { cookie: s, ...options });
const good = JSON.stringify({ currentPassword: a.password, newPassword: next });

check('R1.1', '"texto"', await raw('"texto"'), 400, { field: '' });
check('R1.2', '{}', await raw('{}'), 400, { field: 'currentPassword', text: TEXT.noCurrent });
check('R1.2', 'atual nula', await raw(`{"currentPassword":null,"newPassword":"${next}"}`), 400, { field: 'currentPassword' });
check('R1.3', 'nova em lista', await raw(`{"currentPassword":"${a.password}","newPassword":["${next}"]}`), 400,
  { field: 'newPassword', text: 'Confira a senha nova' });
check('R1.3', 'corpo cortado', await raw('{"currentPassword":'), 400, { field: 'currentPassword', text: 'Confira a senha atual' });
check('R1.4', 'meio emoji na nova', await raw(`{"currentPassword":"${a.password}","newPassword":"${next} \\ud83d"}`), 400);
check('R1.4', 'bytes que não são UTF-8 na atual',
  await raw(Buffer.from(`{"currentPassword":"senha \xff\xfe qualquer","newPassword":"${next}"}`, 'latin1')), 400);
check('R1.5', 'sem Content-Type', await raw(good, { type: null }), 415);
check('R1.5', 'formulário', await raw(new URLSearchParams(JSON.parse(good)).toString(),
  { type: 'application/x-www-form-urlencoded' }), 415);
check('R1.6', 'chunked de 20.000 bytes', await raw(JSON.stringify({ currentPassword: a.password, newPassword: 'a'.repeat(20_000) }),
  { chunked: true }), 413);
const preflight = check('R1.7', 'OPTIONS', await send('OPTIONS', CHANGE, {
  headers: {
    Origin: 'https://outro.example', 'Access-Control-Request-Method': 'POST', 'Access-Control-Request-Headers': 'content-type',
  },
}), 405);
if (Object.keys(preflight.headers).some(name => name.startsWith('access-control'))) doubt('há Access-Control-* na resposta');

const control = check('R1.8', 'controle: S renova', await refresh(s), 200);
s = control.token || s;
const other = await openSession(a);
say('R1.8', `controle: a senha de sempre entra: ${Boolean(other)}`);

const access = control.json?.data?.accessToken;
check('R1.9', 'Authorization sem cookie', await post(CHANGE, good, { headers: { Authorization: `Bearer ${access}` } }), 401,
  { text: TEXT.ended });

const accessB = (await refresh(b.cookie));
b.cookie = accessB.token || b.cookie;
const mixed = check('R1.10', 'cookie da A, o resto da B', await raw(JSON.stringify({
  currentPassword: a.password, newPassword: next, email: b.email, userId: b.id, keepOtherSessions: true,
}), { headers: { Authorization: `Bearer ${accessB.json?.data?.accessToken}` } }), [200, 400]);
if (mixed.status === 200) {
  s = mixed.token;
  if (mixed.json.data.user.id !== a.id) doubt('a resposta é de outra conta');
  check('R1.10', 'outro aparelho da A', await refresh(other), 401);
}
const stillB = check('R1.10', 'sessão da B', await refresh(b.cookie), 200);
b.cookie = stillB.token || b.cookie;
const now = mixed.status === 200 ? next : a.password;

const first = `primeira repetida ${stamp}`, second = `segunda repetida ${stamp}`;
const repeated = check('R1.11', 'maiúsculas e repetida',
  await raw(`{"CURRENTPASSWORD":"${now}","newPassword":"${first}","NewPassword":"${second}"}`), null);
s = repeated.token || s;
const valid = await entersWith('R1.11', a.email, { antiga: now, primeira: first, segunda: second });

check('R1.12', 'sem cookie e {}', await post(CHANGE, '{}'), 401, { text: TEXT.ended });
check('R1.12', 'sem cookie e corpo cortado', await post(CHANGE, '{"currentPassword":'), 400);
check('R1.12', 'outro site e text/plain', await raw('oi', { type: 'text/plain', headers: { 'Sec-Fetch-Site': 'cross-site' } }), 403,
  { text: TEXT.otherSite });
check('R1.13', 'atual errada e nova curta', await change(s, 'errada de proposito', 'curta'), 400,
  { field: 'newPassword', text: TEXT.short });
check('R1.13', 'atual vazia e nova curta', await change(s, '', 'curta'), 400, { field: 'currentPassword', text: TEXT.noCurrent });

check('R1.14', 'GET', await send('GET', LEAVE_ALL, { cookie: s }), 405);
check('R1.14', 'PUT', await send('PUT', LEAVE_ALL, { cookie: s }), 405);
for (const [site, status] of [['cross-site', 403], ['same-site', 403], ['Cross-Site', null]]) {
  const r = check('R1.15', site, await leaveAll(s, { headers: { 'Sec-Fetch-Site': site } }), status);
  if (r.status === 204) s = await openSession(a, valid.password);
}
s = check('R1.15', 'controle: S renova', await refresh(s), 200).token || s;

const bodies = [
  ['JSON', { body: { currentPassword: 'qualquer coisa aqui' } }],
  ['texto', { body: 'oi', type: 'text/plain' }],
  ['20.000 bytes', { body: 'a'.repeat(20_000) }],
  ['JSON cortado', { body: '{"a":' }],
];
for (const [what, options] of bodies) {
  const r = check('R1.16', `corpo: ${what}`, await leaveAll(s, options), [204, 400, 413, 415]);
  const after = check('R1.16', 'a mesma sessão depois', await refresh(s), r.status === 204 ? 401 : 200);
  s = after.token || await openSession(a, valid.password);
}
check('R1.16', '/API/AUTH/LOGOUT-ALL/ com none', await send('POST', '/API/AUTH/LOGOUT-ALL/',
  { cookie: s, headers: { 'Sec-Fetch-Site': 'none' } }), 204);
check('R1.16', 'a mesma sessão depois', await refresh(s), 401);

const openApi = await send('GET', '/openapi/v1.json');
for (const path of [CHANGE, LEAVE_ALL]) {
  for (const [method, action] of Object.entries(openApi.json?.paths?.[path] ?? {})) {
    say('R1.17', `${method.toUpperCase()} ${path}: ${Object.keys(action.responses ?? {}).join(', ')}`);
  }
}
await finish();
```

## R2. Senha nova como digitada

Uma conta só, que troca de senha em sequência. Depois de cada troca aceita, a pessoa entra com a nova **exatamente como
digitou**. Uma troca aceita com uma senha que depois não entra deixa a pessoa trancada: seria `BUG` de severidade alta.

| Caso | Senha nova (ou atual) | Esperado | Origem |
|---|---|---|---|
| R2.1 | 14 e 15 emojis | 400 "pelo menos 15"; 200, e entra | RN-02: conta ponto de código |
| R2.2 | 129 e 128 emojis | 400 "no máximo 128"; 200, e entra | RN-02 |
| R2.3 | espaços e tabulação nas pontas | 200; entra igual (200); sem as pontas, 401 | RN-02 |
| R2.4 | a **atual** sem as pontas | 400 em `currentPassword` | RN-02, RN-21 |
| R2.5 | acentos em NFC; entrar em NFC e em NFD | 200 em NFC. Em NFD, já conhecido: anote | RN-02; D-1 |
| R2.6 | a **atual** em NFD, com a conta em NFC | sem expectativa (já conhecido). A mensagem ajuda? | D-1 |
| R2.7 | de NFC para NFD da mesma frase | 200: não é a mesma sequência; entra em NFD | RN-02, "exatamente como foi enviada" |
| R2.8 | o e-mail em maiúsculas; o e-mail com espaços nas pontas | 400 "igual ao e-mail"; o segundo, sem expectativa | RN-02 |
| R2.9 | senha comum em maiúsculas | 400 "muito comum" | RN-02 |
| R2.10 | igual à atual | 400 em `newPassword` | RN-21 |
| R2.11 | 15 espaços não separáveis (U+00A0) | sem expectativa: na A1 contou como não informada | RN-02 |
| R2.12 | **atual** com 15.000 letras; atual com 3 letras | 400 "atual está incorreta" nas duas, nunca erro de tamanho nem 500 | RN-02: o tamanho não vale para a atual |
| R2.13 | caractere nulo no meio | 200, e entra | RN-02 |
| R2.14 | voltar à primeira senha da conta | 200: não há histórico de senhas | spec da A2, Fora de escopo |

```js
// r2.mjs
import { LOGIN, TEXT, change, check, finish, newAccount, post, stamp } from './a2.mjs';

const who = await newAccount('r2');
const jar = { cookie: who.cookie, password: who.password };

// Troca a partir da senha que vale agora, ou da informada em current.
async function swap(id, what, newPassword, status, expected = {}, current = jar.password) {
  const r = check(id, what, await change(jar.cookie, current, newPassword), status, expected);
  if (r.status === 200) Object.assign(jar, { cookie: r.token, password: newPassword });
  return r.status === 200;
}
const enter = async (id, what, password, status = 200) =>
  check(id, `entrar: ${what}`, await post(LOGIN, { email: who.email, password }), status);

const emoji = '\u{1F512}';
const refused = text => ({ field: 'newPassword', text });
await swap('R2.1', '14 emojis', emoji.repeat(14), 400, refused(TEXT.short));
if (await swap('R2.1', '15 emojis', emoji.repeat(15), 200)) await enter('R2.1', '15 emojis', jar.password);
await swap('R2.2', '129 emojis', emoji.repeat(129), 400, refused(TEXT.long));
if (await swap('R2.2', '128 emojis', emoji.repeat(128), 200)) await enter('R2.2', '128 emojis', jar.password);

const edges = `  \tpontas da senha ${stamp}  `;
if (await swap('R2.3', 'espaços nas pontas', edges, 200)) {
  await enter('R2.3', 'igual', edges);
  await enter('R2.3', 'sem as pontas', edges.trim(), 401);
  await swap('R2.4', 'atual sem as pontas', `nova qualquer ${stamp}`, 400, { field: 'currentPassword', text: TEXT.wrong }, edges.trim());
}

const phrase = `não é só café à noite ${stamp}`;
const nfc = phrase.normalize('NFC'), nfd = phrase.normalize('NFD');
if (await swap('R2.5', 'NFC', nfc, 200)) {
  await enter('R2.5', 'NFC', nfc);
  await enter('R2.5', 'NFD', nfd, null);
  await swap('R2.6', 'atual em NFD', `depois do acento ${stamp}`, null, {}, nfd);
  if (jar.password === nfc && await swap('R2.7', 'de NFC para NFD', nfd, 200)) await enter('R2.7', 'NFD', nfd);
}

await swap('R2.8', 'e-mail em maiúsculas', who.email.toUpperCase(), 400, refused(TEXT.email));
await swap('R2.8', 'e-mail com espaços', ` ${who.email} `, null);
await swap('R2.9', 'comum em maiúsculas', 'ILOVEYOUILOVEYOU', 400, refused(TEXT.common));
await swap('R2.10', 'igual à atual', jar.password, 400, refused(TEXT.same));
await swap('R2.11', '15 x U+00A0', '\u00a0'.repeat(15), null);
const spare = `senha de reserva ${stamp}`;
const wrong = { field: 'currentPassword', text: TEXT.wrong };
await swap('R2.12', 'atual com 15.000 letras', spare, 400, wrong, 'a'.repeat(15_000));
await swap('R2.12', 'atual com 3 letras', spare, 400, wrong, 'abc');

const withNull = `senha com\u0000nulo ${stamp}`;
if (await swap('R2.13', 'caractere nulo', withNull, 200)) await enter('R2.13', 'com o nulo', withNull);
if (await swap('R2.14', 'a primeira de novo', who.password, 200)) await enter('R2.14', 'a primeira', who.password);
await finish();
```

## R3. Cookie e origem do pedido

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R3.1 | troca com a última letra de `S` alterada | 401, cookie apagado: é outro token | API.md, Recusas |
| R3.2 | dois cookies com o mesmo nome: falso e `S`; `S` e falso | sem expectativa. A A1 viu que vale o último: confira se aqui é igual | |
| R3.3 | cookie da conta B com a senha da conta A | 400 em `currentPassword`; as duas contas entram com a senha de sempre | RN-21 |
| R3.4 | cookie de uma sessão que saiu | 401 | RN-10, "se a sessão já acabou" |
| R3.5 | depois da troca, o outro aparelho tenta trocar com a senha nova | 401, cookie apagado: entra de novo | RN-21 |
| R3.6 | cookie de antes da troca, em menos de 10 s: trocar e sair de todos | 409 e 409, e nada encerrado: o cookie novo e outra sessão renovam | RN-10, RN-24 |
| R3.7 | o mesmo cookie depois de 11 s, em sair de todos | 401; cai só a sessão dele, e a outra continua. A pessoa entra com a nova | RN-10, RN-24 |
| R3.8 | sessão vencida há 1 minuto, nas duas rotas; e sessão a 1 hora do teto de 30 dias | 401 e 401. Na troca, 200 com `Max-Age` de até 3.600: o teto não recomeça | RN-08, RN-21 |
| R3.9 | `Sec-Fetch-Site` `same-origin`, `none`, `cross-site`, `same-site`, desconhecido e repetido | os dois primeiros passam (400 da senha curta); os dois do meio, 403; os últimos, sem expectativa | RN-13 |
| R3.10 | cookies das contas A e B no mesmo pedido, com a senha da A | sem expectativa. No máximo uma conta muda, a do corpo da resposta | |

```js
// r3.mjs
import {
  COOKIE, LOGOUT, TEXT, change, check, doubt, entersWith, finish, leaveAll, newAccount, openSession, refresh, room, say, send,
  sleep, sql, stamp,
} from './a2.mjs';

const a = await newAccount('r3-a');
const b = await newAccount('r3-b');
const next = `senha nova do r3 ${stamp}`;
const weak = (cookie, headers) => change(cookie, 'errada de proposito', 'curta', { headers });

const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_';
const altered = a.cookie.slice(0, -1) + alphabet[alphabet.indexOf(a.cookie.at(-1)) ^ 1];
check('R3.1', 'última letra alterada', await change(altered, a.password, next), 401, { text: TEXT.ended });
check('R3.2', 'falso; S', await weak(`${COOKIE}=falso; ${COOKIE}=${a.cookie}`), [400, 401]);
check('R3.2', 'S; falso', await weak(`${COOKIE}=${a.cookie}; ${COOKIE}=falso`), [400, 401]);
check('R3.3', 'cookie da B, senha da A', await change(b.cookie, a.password, next), 400, { field: 'currentPassword', text: TEXT.wrong });
await entersWith('R3.3 conta A', a.email, { 'de sempre': a.password });
await entersWith('R3.3 conta B', b.email, { 'de sempre': b.password });

const left = await openSession(a);
check('R3.4', 'sai', await send('POST', LOGOUT, { cookie: left }), 204);
check('R3.4', 'troca depois de sair', await change(left, a.password, next), 401, { text: TEXT.ended });

const other = await openSession(a);
const before = a.cookie;
await room({ change: 2 });
const done = check('R3.5', 'troca', await change(before, a.password, next), 200);
const doneAt = performance.now();
check('R3.6', 'troca com o cookie de antes', await change(before, next, `${next} 2`), 409, { text: TEXT.exchanged });
check('R3.6', 'sair de todos com o cookie de antes', await leaveAll(before), 409, { text: TEXT.exchanged });
say('R3.6', `${Math.round(performance.now() - doneAt)} ms depois da troca (acima de 10.000, repita)`);
const kept = check('R3.6', 'o cookie novo renova', await refresh(done.token), 200);
check('R3.5', 'outro aparelho troca com a nova', await change(other, next, `${next} 3`), 401, { text: TEXT.ended });
let friend = await openSession(a, next);
await sleep(Math.max(0, 11_000 - (performance.now() - doneAt)));
check('R3.7', 'sair de todos com o cookie de antes', await leaveAll(before), 401, { text: TEXT.ended });
check('R3.7', 'a sessão dele', await refresh(kept.token), 401);
friend = check('R3.7', 'a outra sessão', await refresh(friend), 200).token || friend;
await entersWith('R3.7', a.email, { antiga: a.password, nova: next });

const old = await newAccount('r3-velha');
say('R3.8', await sql(`UPDATE "SESSIONS" SET "STARTED_AT" = now() - interval '8 days', `
  + `"LAST_USED_AT" = now() - interval '7 days 1 minute' WHERE "USER_ID" = '${old.id}'`));
check('R3.8', 'vencida: trocar', await change(old.cookie, old.password, next), 401, { text: TEXT.ended });
check('R3.8', 'vencida: sair de todos', await leaveAll(old.cookie), 401, { text: TEXT.ended });
const near = await openSession(old);
say('R3.8', await sql(`UPDATE "SESSIONS" SET "STARTED_AT" = now() - interval '29 days 23 hours' `
  + `WHERE "USER_ID" = '${old.id}' AND "LAST_USED_AT" > now() - interval '1 hour'`));
const ceiling = check('R3.8', 'perto do teto: trocar', await change(near, old.password, next), 200);
const age = Number(/max-age=(\d+)/i.exec(ceiling.headers['set-cookie']?.join() ?? '')?.[1]);
say('R3.8', `Max-Age ${age}`);
if (!(age > 3_400 && age <= 3_600)) doubt('Max-Age deveria ser o que falta para os 30 dias, cerca de 3.600');

const sites = [
  ['same-origin', 400], ['none', 400], ['cross-site', 403], ['same-site', 403], ['outra-coisa', null],
  [['same-origin', 'cross-site'], null],
];
for (const [site, status] of sites) check('R3.9', String(site), await weak(friend, { 'Sec-Fetch-Site': site }), status);
friend = check('R3.9', 'controle: a sessão renova', await refresh(friend), 200).token || friend;

const last = `ultima senha do r3 ${stamp}`;
const both = check('R3.10', 'cookies A; B, senha da A', await change(`${COOKIE}=${friend}; ${COOKIE}=${b.cookie}`, next, last), null);
if (both.status === 200 && both.json.data.user.id !== a.id) doubt('a resposta é de outra conta');
await entersWith('R3.10 conta A', a.email, both.status === 200 ? { nova: last } : { antiga: next });
await entersWith('R3.10 conta B', b.email, { 'de sempre': b.password });
await finish();
```

## R4. Pausa da troca

Três contas: A percorre a pausa inteira, B sai de todos durante a pausa, C troca a senha com o login bloqueado. As
esperas das três correm juntas. O script reinicia o `auth` no meio da pausa da A.

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R4.1 | 4 erros, com renovações e 3 recusas de campo no meio (nova curta, nova vazia, nova igual à atual errada); depois a certa | 200: recusa de campo não conta, e a renovação não zera nem soma | RN-21, item 5; RN-22 |
| R4.2 | mais 4 erros e a certa | 200: a troca certa zerou a contagem | RN-22 |
| R4.3 | 5 erros seguidos, no mesmo minuto | cinco 400; o quinto ainda é 400 | RN-22 |
| R4.4 | o sexto pedido, logo em seguida, com a senha certa | 429. Quase sempre o texto do limite por IP, com `Retry-After` 60; se a janela virou, o da pausa | API.md, Pausa da troca |
| R4.5 | passado um minuto, na sessão pausada: a certa; nova curta; `{}`; outro site | 429 da pausa nas três primeiras, com o prazo que falta; 403 na última | RN-21, ordem; API.md, Recusas |
| R4.6 | durante a pausa: a pessoa renova, entra em outro aparelho, e outra sessão da conta erra | 200; 200; 400, e não 429 | RN-22 |
| R4.7 | o serviço reinicia no meio da pausa | a pausa continua, com o mesmo fim (até 3 s de diferença); as tentativas não a estenderam | RN-22 |
| R4.8 | B, pausada, sai de todos, entra de novo e troca com a certa | 204, 200 e 200: quem sabe a senha tem saída antes dos 5 minutos | RN-22, RN-24 |
| R4.9 | C, com o login bloqueado por 5 erros, troca a senha na sessão aberta e tenta entrar com a nova | 200, e o login ainda 401. Passados os 5 minutos do bloqueio, a nova entra | RN-05, RN-22 |
| R4.10 | A espera exatamente o `Retry-After`; depois, 4 erros e a certa | quatro 400 e 200: voltou na hora prometida, com a contagem em zero | RN-22; API.md, Pausa da troca |

No R4.9, leia como a pessoa: ela acabou de trocar a senha e a nova não entra, com "E-mail ou senha incorretos". O texto
ajuda a entender que é preciso esperar?

```js
// r4.mjs
import {
  CHANGE, LOGIN, LOGOUT, TEXT, change, check, compose, doubt, finish, leaveAll, newAccount, openSession, post, refresh, room,
  say, send, sleep, stamp, waitService,
} from './a2.mjs';

const a = await newAccount('r4-a');
const b = await newAccount('r4-b');
const c = await newAccount('r4-c');
const second = `segunda senha do r4 ${stamp}`, third = `terceira senha do r4 ${stamp}`, last = `ultima senha do r4 ${stamp}`;
let s = a.cookie;
let count = 0;
const wrong = { field: 'currentPassword', text: TEXT.wrong };
const fail = async (id, cookie = s) =>
  check(id, `erro ${++count}`, await change(cookie, `errada de proposito ${count}`, last), 400, wrong);
const renew = async id => { s = check(id, 'renova', await refresh(s), 200).token || s; };
const swap = async (id, what, from, to) => { s = check(id, what, await change(s, from, to), 200).token || s; };

for (let i = 1; i <= 5; i++) await post(LOGIN, { email: c.email, password: `errada de proposito ${i}` });
const lockedAt = performance.now();
check('R4.9', 'C bloqueada: senha certa', await post(LOGIN, { email: c.email, password: c.password }), 401);

await fail('R4.1');
await renew('R4.1');
await fail('R4.1');
check('R4.1', 'atual errada e nova curta', await change(s, 'errada de proposito', 'curta'), 400, { field: 'newPassword' });
await fail('R4.1');
check('R4.1', 'atual errada e nova vazia', await change(s, 'errada de proposito', ''), 400, { field: 'newPassword', text: TEXT.noNew });
await renew('R4.1');
await fail('R4.1');
check('R4.1', 'nova igual à atual, as duas erradas', await change(s, 'errada de proposito', 'errada de proposito'), 400,
  { field: 'newPassword', text: TEXT.same });
await swap('R4.1', 'a certa', a.password, second);

count = 0;
for (let i = 0; i < 4; i++) await fail('R4.2');
await swap('R4.2', 'a certa', second, third);
check('R4.9', 'C troca com o login bloqueado', await change(c.cookie, c.password, second), 200);
check('R4.9', 'C entra com a nova, ainda bloqueada', await post(LOGIN, { email: c.email, password: second }), 401);

const otherDevice = await openSession(a, third);
count = 0;
await room({ change: 5 });
for (let i = 0; i < 5; i++) await fail('R4.3');
const pausedAt = performance.now();
const sixth = check('R4.4', 'sexto pedido, com a certa', await change(s, third, last, { overLimit: true }), 429);
say('R4.4', `texto: ${sixth.json?.message?.startsWith(TEXT.ipLimit) ? 'do limite por IP' : 'da pausa'}`);

await renew('R4.6');
const visitor = check('R4.6', 'entra em outro aparelho', await post(LOGIN, { email: a.email, password: third }), 200);
check('R4.6', 'e sai dele', await send('POST', LOGOUT, { cookie: visitor.token }), 204);

let deadline;
function pausedUntil(r) {
  const end = performance.now() + Number(r.headers['retry-after']) * 1_000;
  say('prazo', `faltam ${r.headers['retry-after']} s; fim ${Math.round((end - pausedAt) / 1_000)} s depois do quinto erro`);
  if (deadline !== undefined && Math.abs(end - deadline) > 3_000) doubt('o fim da pausa mudou');
  deadline ??= end;
  return end;
}
const paused = { field: '', text: TEXT.paused };
pausedUntil(check('R4.5', 'a certa', await change(s, third, last), 429, paused));
pausedUntil(check('R4.5', 'nova curta', await change(s, third, 'curta'), 429, paused));
pausedUntil(check('R4.5', '{}', await post(CHANGE, '{}', { cookie: s }), 429, paused));
check('R4.5', 'outro site', await change(s, third, last, { headers: { 'Sec-Fetch-Site': 'cross-site' } }), 403, { text: TEXT.otherSite });
count = 0;
await fail('R4.6', otherDevice);

count = 0;
for (let i = 0; i < 5; i++) await fail('R4.8', b.cookie);
check('R4.8', 'B pausada', await change(b.cookie, b.password, second), 429, paused);
check('R4.8', 'B sai de todos', await leaveAll(b.cookie), 204);
const again = await openSession(b);
check('R4.8', 'B entra e troca', await change(again, b.password, second), 200);

await compose('restart', 'auth');
await waitService();
const final = check('R4.7', 'depois do reinício do serviço', await change(s, third, last), 429, paused);
const end = pausedUntil(final);
await renew('R4.7');

await room({ change: 5 });
const left = end - performance.now();
say('R4.10', `espera o Retry-After: ${Math.max(0, Math.round(left / 1_000))} s`);
await sleep(Math.max(0, left));
count = 0;
for (let i = 0; i < 4; i++) await fail('R4.10');
await swap('R4.10', 'a certa', third, last);

await sleep(Math.max(0, 301_000 - (performance.now() - lockedAt)));
check('R4.9', 'C entra com a nova, depois do bloqueio', await post(LOGIN, { email: c.email, password: second }), 200);
await finish();
```

Se o prazo do R4.7 já tiver passado quando o pedido sair, a resposta será 200 ou 400, e não 429: registre `NÃO
EXECUTADO` e repita. O R4.7 usa a sessão da A, que só renova com 200 se o reinício não encerrou nada.

## R5. Corridas e pedido abandonado

O `jar` guarda o cookie como um navegador: na ordem em que as respostas chegam. Em toda corrida, a pergunta final é a
mesma: **uma senha, e só uma, entra**, e nenhum cookie que devia ter caído ainda renova.

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R5.1 | duplo clique em Trocar, com o mesmo cookie; depois, um terceiro envio igual, já com o cookie novo | 200 e 409; o terceiro, 400 "atual incorreta". A nova entra e a sessão continua | API.md, O que o cliente faz; RN-09 |
| R5.2 | uma aba troca enquanto outra renova, com 3 atrasos; quem recebe 409 espera e repete uma vez | a troca acaba em 200 e a sessão continua: nenhum 401 | RN-10; API.md, 409 de token trocado |
| R5.3 | dois aparelhos trocam juntos, com senhas novas diferentes | um 200 e um 401. Vale a senha de quem recebeu 200, e quem perdeu entra com ela | RN-21, RN-23 |
| R5.4 | login com a senha antiga durante a troca, com 4 atrasos | login 200 ou 401; a sessão que ele abriu **não renova** depois da troca | RN-23 |
| R5.5 | outro aparelho renova durante a troca, com 2 atrasos | nenhum cookie do outro aparelho vale depois | RN-23 |
| R5.6 | trocar e sair juntos, no mesmo navegador, nas duas ordens | saída 204; troca 200 ou 401; depois, nenhum cookie vale | RN-10, RN-11 |
| R5.7 | troca abandonada em 5 ms, em 250 ms e já na gravação; a pessoa segue o API.md. Em uma delas, a tela reenvia com o cookie velho em 1 s e em 12 s | entra com a nova ou, se ela não entrar, com a antiga. O reenvio nunca diz "senha atual incorreta" | API.md, Sem resposta; RN-23 |
| R5.8 | sair de todos e entrar juntos, 3 atrasos | 204. As sessões de antes caem; a do login que terminou junto: anote (risco aceito) | RN-24 |
| R5.9 | duplo clique em Sair de todos | 204 e 401, com o cookie apagado nos dois | RN-24 |
| R5.10 | sair de todos enquanto outro aparelho renova, 3 atrasos | nenhum cookie do outro aparelho vale depois | RN-24 |
| R5.11 | sair de todos abandonado em 5 ms e já na gravação; a pessoa repete | ou todas as sessões caíram, ou todas continuam e a repetição dá 204 | RN-24; API.md, Saída de todos |

```js
// r5.mjs
import {
  LOGIN, LOGOUT, TEXT, change, check, doubt, entersWith, finish, holdAccount, keep, leaveAll, newAccount, openSession, post,
  refresh, room, say, send, sleep, stamp,
} from './a2.mjs';

let serial = 0;
const fresh = () => `senha nova ${++serial} do r5 ${stamp}`;
const late = (delay, action) => sleep(delay).then(action);

const a = await newAccount('r5-a');
let password = a.password;
const jar = { cookie: a.cookie };

const twice = fresh();
await room({ change: 2 });
const clicks = await Promise.all([1, 2].map(async () => keep(jar, await change(jar.cookie, password, twice))));
clicks.forEach((r, i) => check('R5.1', `envio ${i + 1}`, r, [200, 409]));
if (clicks.filter(r => r.status === 200).length !== 1) doubt('um envio, e só um, deveria dar 200');
check('R5.1', 'terceiro envio, com o cookie novo', await change(jar.cookie, password, twice), 400,
  { field: 'currentPassword', text: TEXT.wrong });
keep(jar, check('R5.1', 'a sessão continua', await refresh(jar.cookie), 200));
password = (await entersWith('R5.1', a.email, { antiga: password, nova: twice })).password ?? password;

for (const delay of [0, 150, 350]) {
  const next = fresh();
  await room({ change: 2 });
  const [swapped, renewed] = await Promise.all([
    (async () => {
      const first = keep(jar, await change(jar.cookie, password, next));
      if (first.status !== 409) return [first];
      await sleep(300);
      return [first, keep(jar, await change(jar.cookie, password, next))];
    })(),
    late(delay, async () => keep(jar, await refresh(jar.cookie))),
  ]);
  say('R5.2', `renovação em ${delay} ms: troca ${swapped.map(r => r.status).join(' e depois ')}; renovação ${renewed.status}`);
  if (swapped.at(-1).status === 200) password = next;
  else doubt('a troca não terminou em 200');
  if (![200, 409].includes(renewed.status)) doubt('renovação inesperada');
  keep(jar, check('R5.2', 'a sessão continua', await refresh(jar.cookie), 200));
}

const phone = { cookie: await openSession(a, password) };
const [mine, theirs] = [fresh(), fresh()];
await room({ change: 2 });
const devices = await Promise.all([
  change(jar.cookie, password, mine).then(r => keep(jar, r)),
  change(phone.cookie, password, theirs).then(r => keep(phone, r)),
]);
devices.forEach((r, i) => check('R5.3', `aparelho ${i + 1}`, r, [200, 401]));
if (devices.filter(r => r.status === 200).length !== 1) doubt('um aparelho, e só um, deveria trocar');
const winner = await entersWith('R5.3', a.email, { antiga: password, 'do aparelho 1': mine, 'do aparelho 2': theirs });
if (winner.password !== (devices[0].status === 200 ? mine : theirs)) doubt('vale a senha de quem não recebeu 200');
password = winner.password ?? password;
jar.cookie = winner.cookie;

for (const delay of [0, 120, 250, 380]) {
  const next = fresh();
  await room({ change: 1, login: 1 });
  const [swapped, entered] = await Promise.all([
    change(jar.cookie, password, next).then(r => keep(jar, r)),
    late(delay, () => post(LOGIN, { email: a.email, password })),
  ]);
  say('R5.4', `login em ${delay} ms: troca ${swapped.status}; login ${entered.status}`);
  if (swapped.status !== 200 || ![200, 401].includes(entered.status)) doubt('status inesperado');
  if (entered.token) check('R5.4', 'a sessão do login', await refresh(entered.token), 401, { text: TEXT.ended });
  if (swapped.status === 200) password = next;
}
await entersWith('R5.4', a.email, { nova: password });

for (const delay of [200, 380]) {
  const other = await openSession(a, password);
  const next = fresh();
  await room({ change: 1 });
  const [swapped, renewed] = await Promise.all([
    change(jar.cookie, password, next).then(r => keep(jar, r)),
    late(delay, () => refresh(other)),
  ]);
  say('R5.5', `renovação em ${delay} ms: troca ${swapped.status}; renovação ${renewed.status}`);
  if (swapped.status === 200) password = next;
  else doubt('a troca não deu 200');
  for (const cookie of [renewed.token, other].filter(Boolean)) check('R5.5', 'outro aparelho', await refresh(cookie), 401);
}

for (const [swapDelay, leaveDelay] of [[0, 0], [0, 700]]) {
  const cookie = await openSession(a, password);
  const next = fresh();
  await room({ change: 1 });
  const [swapped, left] = await Promise.all([
    late(swapDelay, () => change(cookie, password, next)),
    late(leaveDelay, () => send('POST', LOGOUT, { cookie })),
  ]);
  say('R5.6', `saída em ${leaveDelay} ms: troca ${swapped.status}; saída ${left.status}`);
  if (![200, 401].includes(swapped.status) || left.status !== 204) doubt('status inesperado');
  for (const item of [swapped.token, cookie].filter(Boolean)) check('R5.6', 'depois', await refresh(item), 401);
  password = (await entersWith('R5.6', a.email, { antiga: password, nova: next })).password ?? password;
}

for (const moment of [5, 250, 'gravação']) {
  const who = await newAccount(`r5-abandono-${moment === 'gravação' ? 'g' : moment}`);
  const next = fresh();
  await room({ change: moment === 250 ? 3 : 1 });
  const hold = moment === 'gravação' ? await holdAccount(who.id, 5) : undefined;
  check('R5.7', `troca abandonada: ${moment}`, await change(who.cookie, who.password, next,
    { abortAfter: hold ? 1_500 : moment }), ['ABANDONADO', 200]);
  await hold?.done;
  await sleep(1_000);
  let current = who.cookie;
  if (moment === 250) {
    const soon = check('R5.7', 'reenvio em 1 s', await change(current, who.password, next), [200, 409]);
    current = soon.token || current;
    await sleep(11_000);
    if (soon.status === 409) check('R5.7', 'reenvio em 12 s', await change(current, who.password, next), 401, { text: TEXT.ended });
  }
  const valid = await entersWith('R5.7', who.email, { nova: next, antiga: who.password });
  if (valid.cookie) check('R5.7', 'a pessoa está dentro', await refresh(valid.cookie), 200);
}

const z = await newAccount('r5-todos');
let here = z.cookie;
for (const delay of [0, 120, 240]) {
  const there = await openSession(z);
  await room({ login: 1 });
  const [gone, entered] = await Promise.all([
    late(delay, () => leaveAll(here)),
    post(LOGIN, { email: z.email, password: z.password }),
  ]);
  check('R5.8', `sair de todos em ${delay} ms`, gone, 204);
  for (const cookie of [here, there]) check('R5.8', 'sessão de antes', await refresh(cookie), 401);
  const survivor = await refresh(entered.token);
  say('R5.8', `login ${entered.status}; a sessão dele depois: ${survivor.status}`);
  here = survivor.token || await openSession(z);
}

const pair = await Promise.all([leaveAll(here), leaveAll(here)]);
pair.forEach((r, i) => check('R5.9', `envio ${i + 1}`, r, [204, 401]));
if (!pair.some(r => r.status === 204)) doubt('nenhum dos dois deu 204');

for (const delay of [0, 5, 20]) {
  const [one, two] = [await openSession(z), await openSession(z)];
  const [gone, renewed] = await Promise.all([late(delay, () => leaveAll(one)), refresh(two)]);
  say('R5.10', `sair de todos em ${delay} ms: ${gone.status}; renovação do outro: ${renewed.status}`);
  if (gone.status !== 204) doubt('sair de todos não deu 204');
  for (const cookie of [renewed.token, two].filter(Boolean)) check('R5.10', 'outro aparelho', await refresh(cookie), 401);
}

for (const moment of [5, 'gravação']) {
  const [one, two] = [await openSession(z), await openSession(z)];
  const hold = moment === 'gravação' ? await holdAccount(z.id, 5) : undefined;
  check('R5.11', `abandonado: ${moment}`, await leaveAll(one, { abortAfter: hold ? 1_500 : moment }), ['ABANDONADO', 204]);
  await hold?.done;
  await sleep(1_000);
  const repeated = check('R5.11', 'a pessoa repete', await leaveAll(one), [204, 401]);
  say('R5.11', repeated.status === 204 ? 'a primeira não valeu' : 'a primeira valeu');
  check('R5.11', 'o outro aparelho', await refresh(two), 401);
}
await finish();
```

Se as linhas do R5.4 trouxerem sempre o mesmo status no login, só uma ordem aconteceu: registre a outra como `NÃO
EXECUTADO`. O mesmo vale para a renovação do R5.5 e do R5.10. No R5.7, `ABANDONADO` é o cliente que desistiu; se
aparecer 200, a resposta chegou antes e a situação não aconteceu.

## R6. Banco e serviço no meio de uma troca

O script reinicia, para e pausa só o `db` e o `auth` do projeto `rende-auth`, e no fim, mesmo com erro, põe tudo de
volta no ar. Se ele for interrompido, rode à mão:

```bash
docker compose -p rende-auth unpause db; docker compose -p rende-auth start db auth; docker compose -p rende-auth ps -a
```

Para a interrupção cair no meio da gravação, e não por sorte, o script segura a linha da conta (`holdAccount`), manda o
pedido e só então mexe no banco ou no serviço. Se o pedido responder em menos de 1 segundo, a situação não aconteceu:
`NÃO EXECUTADO`.

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R6.1 | o banco reinicia sem ninguém usar, e o primeiro pedido é uma troca; de novo, e o primeiro é sair de todos | 200 e 204, sem 500 no primeiro uso (o B2 da A1) | QA da A1, B2; RN-23 |
| R6.2 | banco parado: trocar e sair de todos. Banco de volta: os mesmos cookies | 500 no envelope, com o cookie mantido. Depois, 200 e 204: nada foi gasto | API.md, Cookie |
| R6.3 | o banco reinicia com a troca na gravação | 200 ou 500, **nunca** 400 "atual incorreta". Depois, uma senha só entra; com 200, é a nova | RN-23 |
| R6.4 | o banco fica pausado 5 segundos com a troca na gravação | 200, atrasado; a nova entra | RN-23 |
| R6.5 | o serviço reinicia com a troca na gravação | 200, ou conexão caída. A pessoa segue o API.md e entra com uma das duas; com 200, a nova | API.md, Sem resposta; RN-23 |
| R6.6 | depois do R6.5, a sessão antiga e a nova | sem meio-termo: se a nova entra, o outro aparelho caiu; se a antiga entra, ele continua | RN-23 |
| R6.7 | o serviço reinicia com a saída de todos na gravação; a pessoa repete | 204, ou conexão caída. Depois da repetição, nenhuma sessão vale | RN-24 |

```js
// r6.mjs
import {
  change, check, compose, doubt, entersWith, finish, holdAccount, leaveAll, newAccount, openSession, refresh, room, say, sleep,
  stamp, waitDatabase, waitService,
} from './a2.mjs';

const dropped = ['ECONNRESET', 'ECONNREFUSED', 'EPIPE', 'SEM_RESPOSTA'];
const next = `senha nova do r6 ${stamp}`;
const [a, b, c, d, e] = [
  await newAccount('r6-a'), await newAccount('r6-b'), await newAccount('r6-c'), await newAccount('r6-d'), await newAccount('r6-e'),
];

// Segura a conta, manda o pedido e interrompe com ele parado na gravação.
async function interrupt(id, what, who, request, disturb, status) {
  await room({ change: 1 });
  const hold = await holdAccount(who.id, 8);
  const pending = request();
  await sleep(1_000);
  await disturb();
  const r = check(id, what, await pending, status);
  await hold.done;
  if (r.ms < 1_000) say(id, 'NÃO EXECUTADO: a resposta saiu antes da interrupção');
  await waitDatabase();
  await waitService();
  return r;
}

async function settle(id, who, r) {
  const valid = await entersWith(id, who.email, { nova: next, antiga: who.password });
  if (r.status === 200 && valid.name !== 'nova') doubt('a resposta foi 200, e a senha nova não entra');
  return valid;
}

try {
  await room({ change: 1 });
  await compose('restart', 'db');
  await waitDatabase();
  a.cookie = check('R6.1', 'primeiro pedido: trocar', await change(a.cookie, a.password, next), 200).token || a.cookie;
  await compose('restart', 'db');
  await waitDatabase();
  check('R6.1', 'primeiro pedido: sair de todos', await leaveAll(a.cookie), 204);

  await room({ change: 1 });
  await compose('stop', 'db');
  check('R6.2', 'parado: trocar', await change(b.cookie, b.password, next), 500);
  check('R6.2', 'parado: sair de todos', await leaveAll(b.cookie), 500);
  await compose('start', 'db');
  await waitDatabase();
  b.cookie = check('R6.2', 'de volta: trocar', await change(b.cookie, b.password, next), 200).token || b.cookie;
  check('R6.2', 'de volta: sair de todos', await leaveAll(b.cookie), 204);

  await settle('R6.3', c, await interrupt('R6.3', 'banco reiniciado', c, () => change(c.cookie, c.password, next),
    () => compose('restart', 'db'), [200, 500]));

  await settle('R6.4', d, await interrupt('R6.4', 'banco pausado', d, () => change(d.cookie, d.password, next), async () => {
    await compose('pause', 'db');
    await sleep(5_000);
    await compose('unpause', 'db');
  }, 200));

  const other = await openSession(e);
  const swapped = await interrupt('R6.5', 'serviço reiniciado', e, () => change(e.cookie, e.password, next),
    () => compose('restart', 'auth'), [200, ...dropped]);
  const before = await refresh(other);
  const valid = await settle('R6.5', e, swapped);
  say('R6.6', `entra com a ${valid.name}; o outro aparelho renovou com ${before.status}`);
  if (before.status !== (valid.name === 'nova' ? 401 : 200)) doubt('a senha e as sessões não mudaram juntas');

  const [one, two] = [valid.cookie, await openSession(e, valid.password)];
  await interrupt('R6.7', 'serviço reiniciado na saída de todos', e, () => leaveAll(one), () => compose('restart', 'auth'),
    [204, ...dropped]);
  check('R6.7', 'a pessoa repete', await leaveAll(one), [204, 401]);
  check('R6.7', 'o outro aparelho', await refresh(two), 401);
} finally {
  await compose('unpause', 'db').catch(() => {});
  await compose('start', 'db');
  await waitDatabase();
  await compose('start', 'auth');
  await waitService();
}
await finish();
console.log(await compose('ps', '-a'));
```

## R7. Demonstração, registro e mensagens

Roda depois do R6 e **sem recriar o contêiner**, para o log ter tudo. A busca no log cobre senhas atuais, novas e
erradas, tokens, cookies, e-mails, carimbos (`SECURITY_STAMP` e `CONCURRENCY_STAMP`) e hashes dos R1 a R7. Nenhum valor
é impresso: a saída troca cada um por `[MARCA]`.

| Caso | Situação | Esperado | Origem |
|---|---|---|---|
| R7.1 | conta de demonstração: trocar com a certa; com a atual errada e a nova curta; depois de entrar com o e-mail em maiúsculas | três 403 com o texto da demonstração; a senha pública continua entrando | RN-16, RN-21 (ordem) |
| R7.2 | demonstração sai de todos; o serviço reinicia; entrar de novo e tentar trocar | 204, e os dois aparelhos caem; 200 com o mesmo `id`; 403 | RN-16, RN-24 |
| R7.3 | senhas na URL da troca, por `GET` e por formulário; depois, tudo no log do `auth`, do `db` e do `migrator` | 405 e 415; nenhum valor achado nos três logs | RN-20 |
| R7.4 | erros do `auth` no log | só os do R6, com o banco fora do ar | regra 7 da A1 |
| R7.5 | eventos com o `id` das contas do QA | senha trocada e saída de todos, com a quantidade de sessões; senha atual errada; pausa da troca | RN-20 |
| R7.6 | toda mensagem vista nos R1 a R7 está no API.md | de fora, só os textos do 405, 413 e 415, que o API.md diz serem os da `renda-fixa-api`, e o do 500, que ele não traz: anote | API.md, Envelope |

```js
// r7.mjs
import { readFileSync } from 'node:fs';
import {
  CHANGE, LOGIN, TEXT, change, check, compose, doubt, finish, hide, leaveAll, mark, post, readLines, refresh, saveStamps, say, send,
  stamp, waitService,
} from './a2.mjs';

const demo = { email: 'demo@example.com', password: 'rende-demonstracao' };
const next = `senha nova da demonstracao ${stamp}`;
const one = check('R7.1', 'entra', await post(LOGIN, demo), 200);
const two = check('R7.1', 'entra em maiúsculas', await post(LOGIN, { ...demo, email: demo.email.toUpperCase() }), 200);
check('R7.1', 'a certa', await change(one.token, demo.password, next), 403, { field: '', text: TEXT.demo });
check('R7.1', 'atual errada e nova curta', await change(one.token, 'errada de proposito', 'curta'), 403, { text: TEXT.demo });
check('R7.1', 'na sessão aberta em maiúsculas', await change(two.token, demo.password, next), 403, { text: TEXT.demo });
check('R7.2', 'sai de todos', await leaveAll(one.token), 204);
check('R7.2', 'o outro aparelho', await refresh(two.token), 401);
await compose('restart', 'auth');
await waitService();
const back = check('R7.2', 'entra depois do reinício', await post(LOGIN, demo), 200);
if (back.json?.data?.user?.id !== one.json?.data?.user?.id) doubt('a conta de demonstração mudou de id');
check('R7.2', 'trocar depois do reinício', await change(back.token, demo.password, next), 403, { text: TEXT.demo });

const inUrl = `senha-atual-na-url-${stamp}`, newInUrl = `senha-nova-na-url-${stamp}`;
mark(inUrl, newInUrl);
const query = `currentPassword=${inUrl}&newPassword=${newInUrl}`;
check('R7.3', 'GET com as senhas na URL', await send('GET', `${CHANGE}?${query}`), 405);
check('R7.3', 'formulário com as senhas na URL', await post(`${CHANGE}?${query}`, query,
  { cookie: back.token, type: 'application/x-www-form-urlencoded' }), 415);
await saveStamps();

const marks = [...readLines('marcas.txt').map(line => JSON.parse(line)), 'Password=', 'PRIVATE KEY', 'eyJ']
  .map(value => value.toLowerCase());
const clean = line => {
  let text = line;
  for (const value of marks) {
    for (let at; (at = text.toLowerCase().indexOf(value)) >= 0;) text = `${text.slice(0, at)}[MARCA]${text.slice(at + value.length)}`;
  }
  return hide(text).slice(0, 220);
};
const logs = {};
for (const service of ['auth', 'db', 'migrator']) {
  const text = await compose('logs', '--no-color', '--no-log-prefix', service);
  logs[service] = text.split('\n');
  const found = marks.filter(value => text.toLowerCase().includes(value));
  say('R7.3', `${service}: ${logs[service].length} linhas, ${marks.length} valores procurados, ${found.length} achados`);
  if (found.length === 0) continue;
  doubt(`valores no log do ${service}`);
  const lines = logs[service].filter(line => found.some(value => line.toLowerCase().includes(value)));
  [...new Set(lines.map(clean))].slice(0, 8).forEach(line => console.log(`    ${line}`));
}

const errors = {};
logs.auth.forEach((line, i) => {
  if (!/^(fail|crit)\b/.test(line)) return;
  const text = clean(`${line} ${logs.auth[i + 1]?.trim() ?? ''}`);
  errors[text] = (errors[text] ?? 0) + 1;
});
say('R7.4', `${Object.keys(errors).length} erros diferentes no auth`);
Object.entries(errors).forEach(([text, times]) => console.log(`    ${times}x ${text}`));

const ids = readLines('contas.txt');
const events = new Set(logs.auth.filter(line => ids.some(id => line.includes(id)))
  .map(line => clean(line.trim().replace(/[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}/gi, '[ID]'))));
say('R7.5', `textos diferentes com o id de uma conta do QA: ${events.size}`);
events.forEach(line => console.log(`    ${line}`));

const contract = readFileSync('docs/API.md', 'utf8').replace(/\s+/g, ' ');
const seen = readLines('mensagens.txt').map(line => JSON.parse(line));
say('R7.6', `${seen.length} mensagens diferentes`);
for (const [status, message] of seen) {
  console.log(`    ${status} | ${contract.includes(message) ? 'no API.md' : 'FORA DO API.md'} | ${message}`);
}
await finish();
```

Se o R7.4 vier vazio mesmo depois do R6, o formato do log é outro: procure os erros à mão com `docker compose -p
rende-auth logs auth`. Para saber de que roteiro veio um erro, acrescente `-t`. Um achado no R7.3 segue a regra 11 da
A1: avise o coordenador, sem detalhar no relatório.

## R8. Leitura por uma pessoa leiga

Sem script próprio. Use a lista do R7.6 e os documentos.

| Caso | O que fazer | Esperado | Origem |
|---|---|---|---|
| R8.1 | ler cada mensagem do R7.6 como quem não programa: o que houve, e o que faço agora? | nenhum termo técnico nem nome de campo em inglês; toda recusa indica um próximo passo, ou ele é óbvio | RN-15 |
| R8.2 | comparar os dois `429` da troca (R4.4 e R4.5) | dá para saber quanto esperar em cada um | API.md, Pausa da troca |
| R8.3 | com as saídas do R5.7 e do R6.5, seguir "Sem resposta ou com 500" passo a passo | a pessoa sempre termina dentro da conta | API.md, Sem resposta ou com 500 |
| R8.4 | conferir a tabela "O que o cliente faz com cada recusa" contra os R1 a R7 | toda resposta vista tem uma linha, e a orientação dela funciona | API.md |
| R8.5 | rodar os dois comandos abaixo, um minuto depois do R7 | o login de demonstração dá 200; o smoke termina com `Smoke concluído.`, com 1 cadastro, 5 logins e 3 trocas | EXECUCAO.md |

O primeiro comando mostra só o status, para o token não ir para a saída:

```bash
curl -s -o /dev/null -w '%{http_code}\n' -X POST http://127.0.0.1:8081/api/auth/login \
  -H "Content-Type: application/json" -d '{"email":"demo@example.com","password":"rende-demonstracao"}'
node scripts/smoke.mjs
```

## Encerramento

Apague as contas de teste e a pasta temporária, que guarda senhas e tokens de teste. As saídas de que o relatório
precisa já devem estar nele. A stack continua no ar.

```bash
echo "DELETE FROM \"USERS\" WHERE \"NORMALIZED_EMAIL\" LIKE 'QA-%@EXAMPLE.COM';" \
  | docker compose -p rende-auth exec -T db psql -U rende_auth -d rende_auth
rm -rf "${TMPDIR:-/tmp}/rende-auth-qa-a2"
docker compose -p rende-auth ps -a && curl -s http://127.0.0.1:8081/health
git status --short docs docker-compose.yml
```

Esperado: `DELETE` com o número de contas, `db` e `auth` no ar, `Healthy`, e só o relatório como mudança do QA.

## Fora do roteiro

| O que | Por quê |
|---|---|
| Conta sem senha (403) | Nenhuma rota cria uma. A validação já viu, pelo banco |
| `409` de senha mudada no meio do pedido | Só uma mudança direta no banco o provoca (D-18). Os testes cobrem |
| Vinte erros simultâneos na mesma sessão | Com os limites padrão, só cinco passam por minuto. A validação fez, com limites altos |
| Conexão que cai exatamente entre a gravação e a confirmação | Não dá para acertar o instante por fora. Os testes cobrem; o R6.3 chega perto |
| Espera longa com o banco pausado até a troca desistir | A A1 mediu cerca de 45 segundos na renovação (R6.4 dela). Aqui, só uma pausa curta |
| Diferença de tempo entre a senha atual certa e a errada | Exige volume que o limite de 5 por minuto não deixa fazer |
| Token de acesso depois da troca e da saída de todos | Risco aceito, e nenhuma rota deste serviço recebe o token |
| Atualização da A1 para a A2 | A validação fez, numa stack descartável |
| Cookie e `Sec-Fetch-Site` em navegadores, telas do front, CI e imagens publicadas | Os motivos do [roteiro da A1](QA-A1-ROTEIRO.md#fora-do-roteiro) |

#!/usr/bin/env node
// Smoke do serviço de login no ar: cadastro, login, renovação, token antigo, saída e a assinatura do token conferida
// com a chave pública. Exige o cadastro aberto (Registration:Enabled=true) e cria uma conta nova a cada execução.
//
//   node scripts/smoke.mjs [endereço]     ou SMOKE_URL; o padrão é http://127.0.0.1:8081
//
// SMOKE_WAIT_SECONDS (padrão 60) é quanto esperar o serviço responder. Sai com código 1 em qualquer falha, e nunca
// imprime token, cookie ou senha.
import { createPublicKey, randomBytes, verify } from 'node:crypto';
import { setTimeout as sleep } from 'node:timers/promises';

const COOKIE = '__Secure-rende-refresh';
const ISSUER = 'rende-auth';
const AUDIENCE = 'rende-api';
const TOKEN_SECONDS = 15 * 60;
const SESSION_SECONDS = 7 * 24 * 60 * 60;

// Só o texto desta classe é impresso, e ele não leva nada que o serviço tenha enviado além de status e contagem.
class Failure extends Error {}

function check(condition, problem) {
  if (!condition) {
    throw new Failure(problem);
  }
}

let step = 'endereço do serviço';
let baseUrl;

async function send(method, path, { body, cookie } = {}) {
  const headers = {};

  if (body) {
    headers['content-type'] = 'application/json';
  }

  if (cookie) {
    headers.cookie = `${COOKIE}=${cookie}`;
  }

  const response = await fetch(new URL(path, baseUrl), {
    method,
    headers,
    body: body && JSON.stringify(body),
    redirect: 'manual',
    signal: AbortSignal.timeout(10_000),
  });

  return { status: response.status, headers: response.headers, text: await response.text() };
}

function parseJson(text, what) {
  try {
    return JSON.parse(text);
  } catch {
    throw new Failure(`${what} não é JSON`);
  }
}

function expectStatus(response, status) {
  const hint = response.status === 429 ? ' (limite de pedidos: espere um minuto)' : '';
  check(response.status === status, `esperava o status ${status} e veio ${response.status}${hint}`);
}

// Toda resposta de /api/auth usa o envelope e não pode ser guardada em cache.
function envelope(response, status) {
  expectStatus(response, status);
  check(response.headers.get('cache-control')?.includes('no-store'), 'a resposta está sem Cache-Control: no-store');

  const body = parseJson(response.text, 'o corpo da resposta');
  check(
    body?.statusCode === status && body.success === status < 300 && Array.isArray(body.fields),
    'o corpo não segue o envelope',
  );

  return body;
}

// O fetch do Node não guarda cookie: o Set-Cookie é lido à mão.
function setCookies(response) {
  return response.headers.getSetCookie().filter((line) => line.startsWith(`${COOKIE}=`));
}

function readCookie(response) {
  const lines = setCookies(response);
  check(lines.length === 1, `esperava um Set-Cookie do token de renovação e vieram ${lines.length}`);

  const [pair, ...rest] = lines[0].split(';').map((part) => part.trim());
  const attributes = new Map(
    rest.map((part) => {
      const [name, ...value] = part.split('=');
      return [name.toLowerCase(), value.join('=')];
    }),
  );

  check(attributes.has('httponly'), 'o cookie está sem HttpOnly');
  check(attributes.has('secure'), 'o cookie está sem Secure');
  check(attributes.get('samesite')?.toLowerCase() === 'strict', 'o cookie está sem SameSite=Strict');
  check(attributes.get('path') === '/api/auth', 'o cookie não está limitado a Path=/api/auth');
  check(!attributes.has('domain'), 'o cookie não pode ter Domain');

  return { value: pair.slice(COOKIE.length + 1), attributes };
}

function issuedCookie(response) {
  const { value, attributes } = readCookie(response);
  check(value.length > 0, 'o cookie veio vazio');

  // Sessão recém-criada ou recém-usada: vence em 7 dias, com folga para a duração do pedido.
  const maxAge = Number(attributes.get('max-age'));
  check(maxAge > SESSION_SECONDS - 300 && maxAge <= SESSION_SECONDS, 'o Max-Age do cookie não é de 7 dias');
  check(!response.text.includes(value), 'o token de renovação apareceu no corpo');

  return value;
}

function expectClearedCookie(response) {
  const { value, attributes } = readCookie(response);
  check(value === '', 'o cookie apagado veio com valor');
  check(Date.parse(attributes.get('expires')) < Date.now(), 'o cookie apagado não veio vencido');
}

function session(response, status, email) {
  const { data } = envelope(response, status);
  check(
    typeof data?.accessToken === 'string' && typeof data.expiresAt === 'string' && typeof data.user?.id === 'string',
    'o corpo está sem accessToken, expiresAt ou user',
  );
  check(data.user.email === email, 'o e-mail da resposta não é o da conta');

  return { data, cookie: issuedCookie(response) };
}

function sameNames(object, names) {
  return Object.keys(object ?? {}).sort().join() === [...names].sort().join();
}

async function publicKeys() {
  const response = await send('GET', '/.well-known/jwks.json');
  expectStatus(response, 200);

  const { keys } = parseJson(response.text, 'o JWKS') ?? {};
  check(Array.isArray(keys) && keys.length > 0, 'o JWKS está sem chave');

  for (const key of keys) {
    check(sameNames(key, ['kty', 'crv', 'x', 'y', 'kid', 'use', 'alg']), 'o JWKS não tem exatamente os campos da chave pública');
    check(
      key.kty === 'EC' && key.crv === 'P-256' && key.use === 'sig' && key.alg === 'ES256',
      'o JWKS não descreve uma chave ES256',
    );
  }

  return keys;
}

function signatureIsValid(token, jwk) {
  const [header, payload, signature] = token.split('.');

  return verify(
    'sha256',
    Buffer.from(`${header}.${payload}`),
    // O JWT leva a assinatura ECDSA como r || s, e não em DER.
    { key: createPublicKey({ key: jwk, format: 'jwk' }), dsaEncoding: 'ieee-p1363' },
    Buffer.from(signature, 'base64url'),
  );
}

async function checkAccessToken({ accessToken, expiresAt, user }) {
  const parts = accessToken.split('.');
  check(parts.length === 3, 'o token de acesso não é um JWT');

  const decode = (part, what) => parseJson(Buffer.from(part, 'base64url').toString('utf8'), what);
  const header = decode(parts[0], 'o cabeçalho do token');
  const claims = decode(parts[1], 'o conteúdo do token');

  check(sameNames(header, ['alg', 'typ', 'kid']), 'o cabeçalho do token não tem exatamente alg, typ e kid');
  check(header.alg === 'ES256', 'o alg do token não é ES256');
  check(header.typ === 'at+jwt', 'o typ do token não é at+jwt');

  const key = (await publicKeys()).find((candidate) => candidate.kid === header.kid);
  check(key, 'o kid do token não está no JWKS');
  check(signatureIsValid(accessToken, key), 'a assinatura do token não confere com a chave do JWKS');

  check(sameNames(claims, ['iss', 'aud', 'sub', 'jti', 'iat', 'exp']), 'o token não tem exatamente iss, aud, sub, jti, iat e exp');
  check(claims.iss === ISSUER, `o iss do token não é ${ISSUER}`);
  check(claims.aud === AUDIENCE, `o aud do token não é ${AUDIENCE}`);
  check(claims.sub === user.id, 'o sub do token não é o id da conta');
  check(claims.exp - claims.iat === TOKEN_SECONDS, 'o token não vale 15 minutos');
  check(claims.exp * 1000 > Date.now(), 'o token já veio vencido');
  check(Date.parse(expiresAt) === claims.exp * 1000, 'o expiresAt da resposta não é o exp do token');

  // Prova que a conferência acima não aceita qualquer coisa: o mesmo token com outro dono é recusado.
  const otherClaims = Buffer.from(JSON.stringify({ ...claims, sub: 'outra-conta' })).toString('base64url');
  check(!signatureIsValid(`${parts[0]}.${otherClaims}.${parts[2]}`, key), 'um token alterado passou pela conferência');
}

async function waitForService() {
  const seconds = Number(process.env.SMOKE_WAIT_SECONDS ?? 60);
  check(Number.isFinite(seconds) && seconds >= 0, 'SMOKE_WAIT_SECONDS não é um número de segundos');

  const deadline = Date.now() + seconds * 1000;

  for (;;) {
    let problem;

    try {
      const response = await send('GET', '/health');

      if (response.status === 200 && response.text === 'Healthy') {
        return;
      }

      problem = `o /health respondeu ${response.status}`;
    } catch (error) {
      problem = `o serviço não respondeu (${errorCode(error)})`;
    }

    check(Date.now() < deadline, problem);
    await sleep(1000);
  }
}

// De um erro que não é daqui sai só o código: a mensagem dele pode repetir um cabeçalho ou um pedaço do corpo.
function errorCode(error) {
  return error?.cause?.code ?? error?.code ?? error?.name ?? 'sem código';
}

async function run(name, action) {
  step = name;
  const result = await action();
  console.log(`ok  ${name}`);

  return result;
}

async function main() {
  const address = process.argv[2] ?? process.env.SMOKE_URL ?? 'http://127.0.0.1:8081';
  check(URL.canParse(address) && /^https?:$/.test(new URL(address).protocol), 'o endereço não é uma URL http ou https');
  baseUrl = new URL(address);

  await run('serviço no ar', waitForService);

  const credentials = {
    email: `smoke-${randomBytes(8).toString('hex')}@example.com`,
    password: randomBytes(24).toString('base64url'),
  };

  await run('cadastro', async () => {
    const response = await send('POST', '/api/auth/register', { body: credentials });
    await checkAccessToken(session(response, 201, credentials.email).data);
  });

  const login = await run('login', async () => {
    const response = await send('POST', '/api/auth/login', { body: credentials });
    const opened = session(response, 200, credentials.email);
    await checkAccessToken(opened.data);

    return opened;
  });

  const renewed = await run('renovação', async () => {
    const response = await send('POST', '/api/auth/refresh', { cookie: login.cookie });
    const next = session(response, 200, credentials.email);
    check(next.cookie !== login.cookie, 'a renovação não trocou o token');
    await checkAccessToken(next.data);

    return next;
  });

  // Logo em seguida, dentro dos 10 segundos: duas abas renovando juntas. Não revoga nem mexe no cookie.
  await run('token antigo', async () => {
    const response = await send('POST', '/api/auth/refresh', { cookie: login.cookie });
    envelope(response, 409);
    check(setCookies(response).length === 0, 'o 409 não pode mexer no cookie');
  });

  await run('saída', async () => {
    const response = await send('POST', '/api/auth/logout', { cookie: renewed.cookie });
    expectStatus(response, 204);
    expectClearedCookie(response);
  });

  await run('renovação depois da saída', async () => {
    const response = await send('POST', '/api/auth/refresh', { cookie: renewed.cookie });
    envelope(response, 401);
    expectClearedCookie(response);
  });
}

try {
  await main();
  console.log('Smoke concluído.');
} catch (error) {
  const reason = error instanceof Failure ? error.message : `erro inesperado (${errorCode(error)})`;
  console.error(`Falhou no passo "${step}": ${reason}.`);
  process.exitCode = 1;
}

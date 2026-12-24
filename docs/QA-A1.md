# QA da fase A1

Resultado do [roteiro de QA](QA-A1-ROTEIRO.md).

## Veredito

**SEM BUGS BLOQUEANTES**, depois do [reteste](#reteste). A primeira execução achou dois, o
[B1](#b1-achado-de-segurança) e o [B2](#b2-500-no-primeiro-uso-depois-de-o-banco-reiniciar), corrigidos com o teste
antes da correção. Ficam três riscos de severidade baixa, que esperam a decisão do Matheus.

Resultado da primeira execução:

| Resultado | Casos |
|---|---|
| OK | 74 |
| BUG | 3 casos, de 2 bugs |
| RISCO | 3 |
| NÃO EXECUTADO | 0 |

Nos casos sem expectativa na especificação, `OK` quer dizer: o que aconteceu foi registrado, a resposta foi clara e a
pessoa não ficou sem saída.

## Ambiente

- **Data:** 24/12/2026.
- **Commit:** `3275dbf`, na branch `a1-login`, com o código da fase ainda não commitado.
- **Máquina:** Windows 11, Git Bash, Docker Compose v5.8.1, Node.js 26.13.1.
- **Serviço:** stack `rende-auth` já no ar (`docker compose up -d`), em `http://127.0.0.1:8081`, com os limites padrão.
- O R6 e as repetições pararam, pausaram ou reiniciaram só o `db` e o `auth` desta stack.
- O R8 usou um override fora do repositório. No fim, a configuração voltou à padrão.
- Os contêineres das outras stacks não foram reiniciados (mesma hora de início antes do R6 e no fim).

## Reteste

Em 24/12/2026, com o código corrigido e a stack recriada do zero. Rodaram de novo os roteiros que as correções podiam
afetar, com os scripts sem alteração.

| Roteiro | Resultado |
|---|---|
| R1 | igual à primeira execução, linha a linha (fora os tempos) |
| R3 | mesmos resultados; os riscos K1 e K2 continuam |
| R6 | R6.1 corrigido: as três renovações e o login depois do reinício do banco deram 200. Os demais, iguais |
| R7 | R7.2 e R7.6 corrigidos: 275 valores procurados, nenhum achado no `auth`, no `db` nem no `migrator` |

R2, R4, R5 e R8 não foram repetidos: as correções não mudam as regras de cadastro, limite de pedidos, bloqueio nem
proxy, e as suítes que cobrem essas regras passaram.

## Scripts

Os scripts do roteiro rodaram sem alteração. Repetições e extra usaram scripts à parte, na pasta temporária:

- **R3.5:** o script do roteiro manda a renovação sempre com o cookie antigo, mesmo quando a resposta do login já
  chegou. Um navegador mandaria o novo. A repetição lê o cookie na hora do envio e anota os tempos. O risco se
  confirmou.
- **R1.25 e R6.1:** repetidos sozinhos, com o mesmo resultado.
- **Extra:** saída e cadastro como primeiro pedido depois de o banco reiniciar.

## R1. Pedidos estranhos

| Caso | Resultado | Evidência |
|---|---|---|
| R1.1 | OK | 400, "Não conseguimos ler os dados enviados." |
| R1.2 | OK | `null`, `[]` e `"texto"`: 400 com o mesmo texto |
| R1.3 | OK | 400, "Informe o e-mail.", `fields` só com `email` |
| R1.4 | OK | 400, "Confira a senha" e "Confira o e-mail: o valor enviado não é válido." |
| R1.5 | OK | 401: valeu o último `email`, e os campos a mais foram ignorados |
| R1.6 | OK | 401: `EMAIL` e `Password` foram aceitos |
| R1.7 | OK | 400, "Confira a senha: o valor enviado não é válido." |
| R1.8 | OK | 400, mesmo texto |
| R1.9 | OK | 401 nos dois |
| R1.10 | OK | 400, "Informe a senha.": U+00A0 conta como espaço |
| R1.11 | OK | UTF-16 lido (401); ISO-8859-1 recusado com 415 |
| R1.12 | OK | 413 no envelope |
| R1.13 | OK | 400 nos dois |
| R1.14 | OK | BOM aceito (401) |
| R1.15 | OK | 415 no envelope |
| R1.16 | OK | 405, nenhum `Access-Control-*` |
| R1.17 | OK | quatro 401 com o cookie apagado |
| R1.18 | OK | 401 com o cookie apagado |
| R1.19 | OK | três 401; o `S` original ainda renovou |
| R1.20 | OK | `=` no fim e aspas: 401 |
| R1.21 | OK | com dois cookies do mesmo nome, vale o último: `falso; S` 200, `S; falso` 401 |
| R1.22 | OK | `GET` 405 com o cookie mantido; `POST` 200 |
| R1.23 | OK | 200 com corpo de texto e com 20.000 bytes: o corpo é ignorado |
| R1.24 | OK | `Cross-Site` e cabeçalho repetido: 403 |
| R1.25 | RISCO | 431 e 414 sem corpo e sem `no-store` ([K3](#k3-pedido-grande-demais-sai-sem-corpo)) |
| R1.26 | OK | 401 e 404, os dois com `no-store` |
| R1.27 | OK | rotas e status do OpenAPI iguais à tabela do API.md |
| R1.28 | OK | `HEAD` 405; `GET` 200, `application/json`, sem `Cache-Control` |
| R1.29 | OK | nome codificado: 401. Nome em minúsculas: aceito (200) |

## R2. Contas e senhas no limite

| Caso | Resultado | Evidência |
|---|---|---|
| R2.1 | OK | 201; `email` igual ao digitado, sem as pontas |
| R2.2 | OK | 200, mesmo `id` |
| R2.3 | OK | 201 e 200 |
| R2.4 | OK | 201, 200 e 401 |
| R2.5 | OK | 15 caracteres invisíveis: 201 e 200 |
| R2.6 | OK | 201 e 200 |
| R2.7 | OK | um 201, quatro 409, nenhum 500; a sessão criada renovou |
| R2.8 | OK | 201, `application/json; charset=utf-8` |
| R2.9 | OK | 201: tabulação e quebra de linha nas pontas foram aceitas |
| R2.10 | OK | `DELETE 1`, 401 com o cookie apagado, 401, 204 e 201 com outro `id` |

## R3. Abas, corridas e rede ruim

| Caso | Resultado | Evidência |
|---|---|---|
| R3.1 | OK | A renovou (200); B recebeu 401 |
| R3.2 | OK | C: 401 no antigo e no mais novo; A: 200 |
| R3.3 | OK | 409, 409 e 200 |
| R3.4 | RISCO | nenhum 401; nas 8 rodadas, uma aba levou 409 também na repetição ([K2](#k2-segundo-409-com-três-abas)) |
| R3.5 | RISCO | o navegador ficou sem cookie logo depois de entrar ([K1](#k1-login-numa-aba-e-renovação-em-outra)) |
| R3.6 | OK | 200 e 200; a sessão antiga deu 401; as duas novas renovaram |
| R3.7 | OK | a resposta chegou antes do abandono; repetição: 409 em 1 s e 401 em 12 s (risco aceito) |
| R3.8 | OK | login abandonado; o cookie de antes deu 401: a sessão antiga foi encerrada mesmo assim |
| R3.9 | OK | cadastro abandonado; repetido 409; login 200 |
| R3.10 | OK | 9 de 9 nos logins e nas três rodadas de renovação |
| R3.11 | OK | as duas ordens aconteceram: renovação 200 ou 401, saída 204, depois só 401 |

## R4. Limites vistos por quem usa

| Caso | Resultado | Evidência |
|---|---|---|
| R4.1 | OK | cinco 400; a sexta, certa, levou 429: tentativa recusada conta no limite de cadastro |
| R4.2 | OK | 201 depois do `Retry-After` |
| R4.3 | OK | 429 no 11º pedido, em `/API/AUTH/LOGIN`, com o texto do login |
| R4.4 | OK | 200, 400 e 200 |
| R4.5 | OK | insistindo a cada 5 s, voltou a 401 em 60 s |
| R4.6 | OK | renovar e sair 429, `/health` 200, cookie mantido, "Espere um minuto e tente de novo." |
| R4.7 | OK | 200 com o mesmo cookie |

## R5. Bloqueio da conta

| Caso | Resultado | Evidência |
|---|---|---|
| R5.1 | OK | quatro 401, três 400 e 200 |
| R5.2 | OK | seis 401, com o e-mail escrito de cinco jeitos |
| R5.3 | OK | 409 igual ao de sempre e 401 |
| R5.4 | OK | passados os 5 minutos: quatro 401 e 200 |

## R6. Banco fora do ar e reinício

| Caso | Resultado | Evidência |
|---|---|---|
| R6.1 | BUG | renovação 1: 500; as seguintes: 200 ([B2](#b2-500-no-primeiro-uso-depois-de-o-banco-reiniciar)) |
| R6.2 | OK | três 500 no envelope, `no-store`, cookie mantido; 25 ms, 7,9 s e 4,0 s |
| R6.3 | OK | 200 nos dois cookies |
| R6.4 | OK | banco pausado: 500 depois de 45 s, cookie mantido; em seguida, 200 |
| R6.5 | OK | 200, conexões recusadas durante o reinício e 200; nenhum 500 |
| R6.6 | OK | saiu com código 1 em 8 s; mensagem direta na saída de erro; sem `Password=` nem `Host=` |
| R6.7 | OK | mesmo `kid`; a sessão do R6.5 renovou |

## R7. Registro

| Caso | Resultado | Evidência |
|---|---|---|
| R7.1 | OK | 400 e 401 |
| R7.2 | BUG | [B1](#b1-achado-de-segurança): detalhe com o coordenador |
| R7.3 | OK | `db` e `migrator`: nenhum valor achado |
| R7.4 | OK | 7 textos de erro no `auth`, todos no horário do R6 |
| R7.5 | OK | conta criada, login certo, senha errada, reuso, bloqueio, conta bloqueada e saída |
| R7.6 | BUG | [B1](#b1-achado-de-segurança): detalhe com o coordenador |

## R8. Atrás de um proxy

| Caso | Resultado | Evidência |
|---|---|---|
| R8.1 | OK | 12 respostas 401 |
| R8.2 | OK | 429 no 11º pedido; outro endereço e sem cabeçalho: 401 |
| R8.3 | OK | 429, 401 e 429 |
| R8.4 | OK | com porta, conta como o mesmo endereço (429) |
| R8.5 | OK | cinco 401, nenhum 500 |
| R8.6 | OK | 401: os dois cabeçalhos não mudaram a resposta |

## Bugs

Os dois são de severidade alta e estão **corrigidos** ([reteste](#reteste)).

**Triagem do coordenador (24/12/2026).** Os dois se reproduziram fora dos scripts. O QA os tinha marcado como média. Pela
régua do projeto, segredo exposto e erro 500 são alta, e a severidade foi corrigida aqui.

### B1. Achado de segurança

- **Severidade:** alta. **Situação:** corrigido antes de qualquer commit, com teste, e retestado.
- **Casos:** R7.2 e R7.6.
- **Detalhe:** fora do repositório, com o coordenador.

### B2. 500 no primeiro uso depois de o banco reiniciar

- **Severidade:** alta. O pedido repetido funcionava. **Situação:** corrigido, com teste, e retestado.
- **Caso:** R6.1 e extra.
- **Passos:**
  1. Cadastrar uma conta e renovar a sessão, com o serviço no ar.
  2. `docker compose restart db` e esperar o banco ficar `healthy`.
  3. `POST /api/auth/refresh` com o cookie `__Secure-rende-refresh` válido, sem corpo.
- **Esperado:** 200. O roteiro trata um 500 aqui como achado, e todo 500 é achado (regra 7).
- **Obtido:** 500, "Ocorreu um erro interno. Tente novamente mais tarde.", cookie mantido. O mesmo pedido, repetido,
  dá 200.
- **Alcance visto:**
  - Renovação sozinha: 500 e depois 200, em duas rodadas, além da rodada do R6.
  - Três renovações juntas: as três deram 500, em duas rodadas.
  - Login, saída e cadastro como primeiro pedido: 500. O pedido repetido deu 200, 204 e 201.
- **Causa vista no log:** `PostgresException 57P01`. A conexão guardada no pool tinha sido encerrada pelo reinício.
- **Teste sugerido:** `Primeiro_pedido_depois_de_o_banco_reiniciar_responde_sem_erro` e
  `Renovacoes_juntas_depois_de_o_banco_reiniciar_nao_respondem_500`, com PostgreSQL real.
- **Correção:** a operação recomeça do zero quando a conexão cai, no máximo duas vezes, e a troca do token continua
  atômica. O que se repete e o que não se repete está nos
  [ajustes da spec](SPEC-A1-EXECUCAO.md#ajustes-durante-a-implementação).
- **Para o front:** ler 500 na renovação como "tente de novo", e não como sessão encerrada.

## Riscos

Nenhum risco de severidade alta ou média.

### K1. Login numa aba e renovação em outra

- **Severidade:** baixa. A janela é de poucos milissegundos, e entrar de novo resolve.
- **Passos:**
  1. O navegador tem o cookie `S`, válido.
  2. A aba 1 envia `POST /api/auth/login` com e-mail, senha certa e o cookie `S`.
  3. Antes de essa resposta chegar, a aba 2 envia `POST /api/auth/refresh` com `S`.
- **Esperado:** sem expectativa na especificação (RN-11 e RN-12).
- **Obtido:** o login dá 200. A renovação dá 401 depois dele e apaga o cookie que o login acabou de entregar.
  O navegador
  fica sem cookie.
- **Quantas vezes:** 1 em 10 atrasos, na repetição com o cookie lido na hora do envio (renovação enviada aos 192 ms,
  resposta do login aos 199 ms). No script do roteiro, 3 de 5, contando atrasos que um navegador não repetiria.
- **Teste sugerido (no front):** `Renovacao_nao_sai_enquanto_um_login_esta_em_andamento`.
- **Recomendação:** registrar como pendência do front: coordenar as abas para não renovar durante um login.

### K2. Segundo 409 com três abas

- **Severidade:** baixa.
- **Passos:** três `POST /api/auth/refresh` juntos, com o mesmo cookie. As duas que levam 409 esperam 300 ms e repetem
  juntas, com o cookie novo.
- **Esperado:** nenhum 401. Sobre o segundo 409, sem expectativa.
- **Obtido:** uma das duas repetições leva 409 de novo, em 8 de 8 rodadas. A sessão continua. O
  [API.md](API.md#renovação) manda repetir uma vez e não diz o que fazer depois.
- **Teste sugerido (no front):** `Segundo_409_na_renovacao_nao_leva_para_a_tela_de_entrada`.
- **Recomendação:** dizer no API.md o que fazer no segundo 409: manter o cookie, não pedir a senha e tentar de novo
  depois de uma espera curta e variável.

### K3. Pedido grande demais sai sem corpo

- **Severidade:** baixa. Só um pedido fora do comum chega aí.
- **Passos:** `GET /.well-known/jwks.json` com um cabeçalho `X-Qa` de 40.000 letras; `GET /api/auth/` seguido de 9.000
  letras.
- **Esperado:** 4xx no envelope (RN-15).
- **Obtido:** 431 e 414, sem corpo e sem `Cache-Control: no-store`, mesmo em `/api/auth`. Duas vezes cada, na repetição.
- **Teste sugerido:** `Cabecalho_ou_url_grande_demais_e_recusado_sem_corpo`, sobre o Kestrel real.
- **Recomendação:** acrescentar as exceções à RN-15 e ao [API.md](API.md#envelope-de-resposta). A
  [validação](VALIDACAO-A1.md#diferenças-entre-a-documentação-e-o-que-foi-visto) viu o mesmo em pedido malformado (400) e
  versão de HTTP recusada (505).

## Observações para o front

Não são bugs nem riscos do serviço.

- Cadastro recusado conta no limite. Quem erra cinco vezes lê "Foram muitos cadastros" sem ter criado nenhum (R4.1).
- Um 429 na saída não encerra a sessão. A tela não deve dar a pessoa como saída (R4.6).
- Com o banco travado, a renovação levou 45 s para responder (R6.4).

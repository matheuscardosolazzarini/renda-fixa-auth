# QA da fase A2

Resultado do [roteiro de QA](QA-A2-ROTEIRO.md).

## Veredito

**SEM BUGS BLOQUEANTES**, depois do [reteste](#reteste). A primeira execução achou dois desvios do contrato, o
[B1](#b1-outro-site-com-corpo-que-não-é-json-responde-415) e o
[B2](#b2-corpo-que-não-é-json-não-conta-no-limite-da-rota), com a mesma causa, corrigidos com teste. Fica um risco de
severidade baixa, o [K1](#k1-achado-de-segurança), aceito pelo Matheus em 30/12/2026. Em nenhum caso uma senha ou uma
sessão sobreviveu à revogação, a pessoa ficou sem saída ou saiu um 500 não previsto.

| Resultado, nos casos do roteiro | Primeira execução | Depois do reteste |
|---|---|---|
| OK | 79 | 80 |
| BUG | 1 (R1.12) | 0 |
| RISCO | 0 | 0 |
| NÃO EXECUTADO | 0 | 0 |

O B2 e o K1 apareceram fora do roteiro. Os casos não repetidos no reteste mantêm o resultado da primeira execução. Nos
casos sem expectativa na especificação, `OK` quer dizer: o que aconteceu foi registrado, a resposta foi clara e a pessoa
não ficou sem saída.

## Ambiente

- **Data:** 30/12/2026.
- **Commit:** `c13c565`, na branch `a2-conta`, com o código da fase ainda não commitado.
- **Máquina:** Windows 11, Git Bash, Docker Compose v5.8.1, Node.js 26.13.1.
- **Serviço:** stack `rende-auth` já no ar, reconstruída da árvore de trabalho, em `http://127.0.0.1:8081`, com os
  limites padrão. Os contêineres do `db` e do `migrator` têm os nomes do override fora do repositório.
- Nenhum `docker compose up` foi executado. O R4, o R6 e o R7 reiniciaram, pararam ou pausaram só o `db` e o `auth`
  desta stack.
- Os contêineres das outras stacks ficaram como estavam, parados e com a mesma hora de início.

## Reteste

Em 30/12/2026, sobre o mesmo commit, com a correção ainda não commitada e a stack reconstruída, com os limites padrão. A
recusa do tipo do corpo passou a sair depois do limite por IP e do filtro de outro site. Rodaram de novo o R1, o R3, o
R4 e o R8.5, com os scripts extraídos outra vez e sem alteração, e um script à parte para o B1 e o B2.

| O que | Resultado | Evidência |
|---|---|---|
| B1, com sessão aberta e a senha certa no corpo: `cross-site` e `same-site`, com `text/plain`, formulário, `multipart` e sem `Content-Type` | OK | 403 nos oito; a sessão continuou renovando, e só a senha de sempre entra |
| B1, sem cookie (o `curl` do achado) e com 20.000 bytes em `text/plain` | OK | 403 |
| Sem outro site (sem cabeçalho, `same-origin` e `none`), `application/problem+json` e `text/json` | OK | 415; `application/json; charset=utf-8` e `APPLICATION/JSON` continuam aceitos |
| B2, troca | OK | cinco 415; depois, 429 para `text/plain` e para JSON |
| B2, cadastro | OK | cinco 415; depois, 429 para os dois |
| B2, login | OK | dez 415; depois, 429 para os dois |
| B2, ordem inversa, nas três rotas | OK | cota gasta com JSON, e `text/plain` recebe 429 |
| OpenAPI das três rotas | OK | o corpo declarado é só `application/json`; os status são os do API.md |
| R1 | OK | 17 de 17, `CONFERIR: 0` |
| R3 | OK | 10 de 10, `CONFERIR: 0` |
| R4 | OK | 10 de 10, `CONFERIR: 0` |
| R8.5 | OK | login de demonstração 200; `Smoke concluído.` |
| Log do `auth` | OK | nenhuma linha `fail:`; nenhum token, cookie, e-mail ou senha de teste entre os padrões procurados |

Diferenças para a primeira execução, comparando linha a linha o R1, o R3 e o R4, fora os tempos de resposta:

| Linha | Primeira | Reteste | Motivo |
|---|---|---|---|
| R1.12, outro site com `text/plain` | 415, com `CONFERIR` | 403 | a correção do B1 |
| Fim do R1 | `CONFERIR: 1` | `CONFERIR: 0` | o mesmo |
| R3.6 | 27 ms depois da troca | 23 ms | tempo entre a troca e o reenvio |
| R3.8 | `Max-Age` 3595 | 3599 | tempo entre envelhecer a sessão e trocar; o teto é o mesmo |
| R4.5, nova curta | `Retry-After` 241 | 240 | segundos inteiros do que falta da pausa |
| R4.7 | `Retry-After` 114 | 113 | o que faltava quando o serviço voltou; o fim é o mesmo, 301 s |
| Fim do R3 e do R4 | 207 e 468 s de espera | 218 e 469 s | espera pelas cotas, que depende do que rodou antes |

Status, envelope, `no-store`, cookie, `message` e `fields` das outras linhas são iguais.

Não foram repetidos o R2, o R5, o R6, o R7 e o R8.1 a R8.4: a correção só muda onde o tipo do corpo é recusado, e eles
mandam JSON. O único formulário entre eles, o do R7.3, não leva o cabeçalho de outro site, e esse caso segue em 415. Os
testes automatizados não fazem parte do QA; os nomes citados nos bugs foram conferidos no código.

## Scripts

Os scripts extraídos do roteiro rodaram **sem alteração**, um de cada vez. O que está abaixo é da primeira execução.

- **Pasta temporária:** a do QA ficou na pasta de rascunho da sessão, e não em `${TMPDIR:-/tmp}`.
- **R6:** a primeira execução foi interrompida por quem rodava, ainda nos cadastros de preparo, antes de tocar no banco
  ou no serviço. O roteiro rodou de novo, inteiro, e é esse o resultado abaixo.
- **Scripts à parte:** repetição do R1.12, a outra ordem das corridas do R5.2 e do R5.10, e os casos de
  [fora do roteiro](#fora-do-roteiro).

## R1. Pedidos estranhos e dois problemas juntos

| Caso | Resultado | Evidência |
|---|---|---|
| R1.1 | OK | 400, "Não conseguimos ler os dados enviados." |
| R1.2 | OK | `{}` e atual nula: 400, "Informe a senha atual.", `currentPassword` |
| R1.3 | OK | lista e corpo cortado: 400, com o rótulo e o campo de cada um |
| R1.4 | OK | meio emoji e bytes que não são UTF-8: 400 no envelope |
| R1.5 | OK | sem `Content-Type` e formulário: 415 |
| R1.6 | OK | chunked de 20.000 bytes: 413 |
| R1.7 | OK | `OPTIONS`: 405, nenhum `Access-Control-*` |
| R1.8 | OK | `S` renovou e a senha de sempre entrou |
| R1.9 | OK | só `Authorization`: 401, cookie apagado |
| R1.10 | OK | 200 para a conta do cookie; o outro aparelho dela caiu; a sessão da outra conta renovou |
| R1.11 | OK | nomes em maiúsculas aceitos; com `newPassword` repetida, vale a última, e só ela entra |
| R1.12 | BUG | sem cookie e `{}`: 401; corpo cortado: 400; outro site com `text/plain`: **415**, e não 403 ([B1](#b1-outro-site-com-corpo-que-não-é-json-responde-415)) |
| R1.13 | OK | 400 em `newPassword`; 400 em `currentPassword` |
| R1.14 | OK | `GET` e `PUT`: 405, cookie mantido |
| R1.15 | OK | `cross-site`, `same-site` e `Cross-Site`: 403; `S` renovou |
| R1.16 | OK | com os quatro corpos e em `/API/AUTH/LOGOUT-ALL/`: 204, e a sessão acabou (401) |
| R1.17 | OK | troca: 200, 400, 401, 403, 409, 413, 415, 429; saída de todos: 204, 401, 403, 409, 429 |

## R2. Senha nova como digitada

| Caso | Resultado | Evidência |
|---|---|---|
| R2.1 | OK | 14 emojis: 400; 15: 200, e entra |
| R2.2 | OK | 129 emojis: 400; 128: 200, e entra |
| R2.3 | OK | pontas com espaço e tabulação: entra igual (200); sem as pontas, 401 |
| R2.4 | OK | atual sem as pontas: 400 em `currentPassword` |
| R2.5 | OK | NFC: 200 e entra; em NFD, 401 (já conhecido, D-1) |
| R2.6 | OK | atual em NFD: 400, "A senha atual está incorreta." (já conhecido) |
| R2.7 | OK | de NFC para NFD: 200, e entra em NFD |
| R2.8 | OK | e-mail em maiúsculas: 400; com espaços nas pontas: **aceito** (200), e entra exatamente assim |
| R2.9 | OK | comum em maiúsculas: 400 |
| R2.10 | OK | igual à atual: 400 |
| R2.11 | OK | 15 × U+00A0: 400, "Informe a senha nova." |
| R2.12 | OK | atual com 15.000 e com 3 letras: 400, "A senha atual está incorreta." |
| R2.13 | OK | caractere nulo: 200, e entra |
| R2.14 | OK | a primeira senha de novo: 200, e entra |

## R3. Cookie e origem do pedido

| Caso | Resultado | Evidência |
|---|---|---|
| R3.1 | OK | última letra alterada: 401, cookie apagado |
| R3.2 | OK | `falso; S`: 400 da senha curta; `S; falso`: 401. Vale o último, como na A1 |
| R3.3 | OK | 400 em `currentPassword`; as duas contas entram com a senha de sempre |
| R3.4 | OK | troca depois de sair: 401 |
| R3.5 | OK | outro aparelho, com a senha nova: 401, cookie apagado |
| R3.6 | OK | 409 e 409 (27 ms depois da troca); o cookie novo renovou |
| R3.7 | OK | depois de 11 s: 401; caiu só aquela sessão, a outra renovou, e a senha nova entra |
| R3.8 | OK | vencida: 401 e 401; perto do teto: 200, `Max-Age` 3595 |
| R3.9 | OK | `same-origin`, `none` e desconhecido passam; `cross-site`, `same-site` e repetido: 403 |
| R3.10 | OK | valeu o último cookie (conta B), e a senha da A foi recusada: 400; nenhuma conta mudou |

## R4. Pausa da troca

| Caso | Resultado | Evidência |
|---|---|---|
| R4.1 | OK | quatro erros, três recusas de campo e duas renovações; a certa: 200 |
| R4.2 | OK | mais quatro erros e a certa: 200 |
| R4.3 | OK | cinco 400 seguidos; o quinto ainda é 400 |
| R4.4 | OK | 429 do limite por IP, `Retry-After: 60` |
| R4.5 | OK | três 429 da pausa (241, 241 e 240 s, fim 300 a 301 s depois do quinto erro); outro site: 403 |
| R4.6 | OK | renovou, entrou em outro aparelho e a outra sessão errou com 400, sem pausa |
| R4.7 | OK | depois do reinício: 429, `Retry-After: 114`, mesmo fim; a sessão renovou |
| R4.8 | OK | B pausada: 429; saiu de todos (204), entrou e trocou (200) |
| R4.9 | OK | C trocou com o login bloqueado (200); a nova deu 401 no bloqueio e 200 depois |
| R4.10 | OK | depois do `Retry-After`: quatro 400 e 200 |

## R5. Corridas e pedido abandonado

| Caso | Resultado | Evidência |
|---|---|---|
| R5.1 | OK | 200 e 409; terceiro envio: 400; a sessão renova e só a nova entra |
| R5.2 | OK | renovação em 0, 150 e 350 ms: troca 409 e, repetida, 200; nenhum 401. Na outra ordem (à parte), a renovação com o cookie antigo deu 409, e o cookie novo renovou |
| R5.3 | OK | um 200 e um 401; só a senha de quem recebeu 200 entra |
| R5.4 | OK | login 200 (0 e 120 ms) e 401 (250 e 380 ms); a sessão aberta por ele não renova |
| R5.5 | OK | renovação 200 (200 ms) e 401 (380 ms); nenhum cookie do outro aparelho vale depois |
| R5.6 | OK | saída 204; troca 401 numa ordem e 200 na outra; nenhum cookie vale |
| R5.7 | OK | abandonada nos três momentos, a nova entra; reenvio: 409 em 1 s e 401 em 12 s, nunca "atual incorreta" |
| R5.8 | OK | 204 e sessões de antes caídas; a do login junto ficou de pé em 0 e 120 ms (risco aceito) e caiu em 240 ms |
| R5.9 | OK | um 204 e um 401, os dois com o cookie apagado |
| R5.10 | OK | renovação 200 antes e 401 depois (a segunda ordem, à parte); com a saída parada na gravação, 200; em todos, o outro aparelho caiu |
| R5.11 | OK | nos dois momentos a primeira valeu (repetição 401), e o outro aparelho caiu |

## R6. Banco e serviço no meio de uma troca

| Caso | Resultado | Evidência |
|---|---|---|
| R6.1 | OK | primeiro pedido depois do reinício do banco: 200 na troca e 204 na saída de todos |
| R6.2 | OK | banco parado: dois 500 no envelope, cookie mantido; de volta: 200 e 204 |
| R6.3 | OK | 500 (previsto no roteiro), e só a antiga entra |
| R6.4 | OK | 200 em 6,7 s, e a nova entra |
| R6.5 | OK | conexão caída (`ECONNRESET`), e a antiga entra: nada foi gravado |
| R6.6 | OK | entra com a antiga, e o outro aparelho renova: os dois ficaram como antes |
| R6.7 | OK | conexão caída; a repetição deu 204, e o outro aparelho caiu |

## R7. Demonstração, registro e mensagens

| Caso | Resultado | Evidência |
|---|---|---|
| R7.1 | OK | três 403 com o texto da demonstração |
| R7.2 | OK | 204, o outro aparelho caiu; depois do reinício, 200 com o mesmo `id` e 403 |
| R7.3 | OK | 405 e 415; 614 valores procurados no `auth`, no `db` e no `migrator`, nenhum achado |
| R7.4 | OK | 6 textos de erro no `auth`, todos entre as 07:28:09 e as 07:28:27 UTC (R6.2 e R6.3) |
| R7.5 | OK | senha trocada e saída de todos com a quantidade de sessões, senha atual errada, pausa, reuso e bloqueio |
| R7.6 | OK | 22 mensagens; fora do API.md, só as do 405, 413, 415 e 500 |

## R8. Leitura por uma pessoa leiga

| Caso | Resultado | Evidência |
|---|---|---|
| R8.1 | OK | nenhum termo técnico nem nome de campo em inglês |
| R8.2 | OK | "Espere um minuto" no limite por IP e "Espere alguns minutos" na pausa; o prazo exato vai no `Retry-After` |
| R8.3 | OK | nas saídas do R5.7 (nova) e do R6.5 (antiga), os passos levam para dentro da conta |
| R8.4 | OK | as recusas vistas na troca têm linha, e a orientação funcionou. O 405, que só um erro de quem programa provoca, não está na tabela |
| R8.5 | OK | login de demonstração 200; `Smoke concluído.` |

## Fora do roteiro

| O que | Resultado |
|---|---|
| Limite de troca com o caminho em maiúsculas, com barra no fim, com consulta e com letra codificada | 429 em todos; `//api/...` dá 404 |
| Outro site com `text/plain` em renovar, sair e sair de todos | 403; a sessão continua |
| Token de acesso no lugar do cookie, na troca e na saída de todos | 401 |
| Duas abas trocam juntas para senhas novas diferentes, duas rodadas | 200 e 409; só a senha de quem recebeu 200 entra |
| Quatro erros juntos e mais um; na janela seguinte, a certa | cinco 400 e 429 da pausa: os erros simultâneos contaram |
| Outra sessão da conta durante a pausa | troca (200), e a sessão pausada acaba |
| `text/json`, `application/problem+json` e `text/plain` com parâmetro na troca | 415 |
| Tipo de corpo errado e o limite da rota | [B2](#b2-corpo-que-não-é-json-não-conta-no-limite-da-rota) |

Depois de tudo: nenhuma linha `fail:` no `auth` desde o fim do R6, nenhum `ERROR` no `db` e nenhum `deadlock`.

## Bugs

Nenhum de severidade alta. Os dois estão **corrigidos** ([reteste](#reteste)). Antes da correção, reproduziam-se com
`curl`, sem cookie e sem conta. O "obtido" de cada um é o da primeira execução.

### B1. Outro site com corpo que não é JSON responde 415

- **Severidade:** média: diferente da especificação, sem efeito na segurança. O pedido era recusado de qualquer jeito,
  sem tocar na sessão nem no cookie. **Situação:** corrigido, com teste, e retestado.
- **Caso:** R1.12, repetido sozinho.
- **Passos:**

  ```bash
  curl -si -X POST http://127.0.0.1:8081/api/auth/change-password \
    -H 'Sec-Fetch-Site: cross-site' -H 'Content-Type: text/plain' --data 'oi'
  ```

- **Esperado:** 403, "Este pedido só pode ser feito pelo próprio Rende.". A
  [RN-13](ESPECIFICACAO.md#regras-de-negócio) diz que a troca recusa com 403 o pedido de outro site, e o
  [API.md](API.md#recusas) põe essa recusa antes da leitura do corpo.
- **Obtido:** `415`, `Cache-Control: no-store`, sem `Set-Cookie`:
  `{"statusCode":415,"success":false,"message":"Não reconhecemos o formato dos dados enviados.","data":null,"fields":[]}`
- **Alcance:** 415 com `text/plain` (`cross-site`) e com formulário (`same-site`), com e sem cookie. O 403 sai certo com
  JSON válido, JSON cortado, 20.000 bytes e sem `Content-Type`. Renovar, sair e sair de todos, que não têm corpo, dão
  403.
- **Causa**, vista no código depois de reproduzir: o `[Consumes("application/json")]` da ação recusava o tipo antes de o
  filtro `RejectOtherSite` rodar.
- **Correção:** o `[Consumes]` saiu das rotas com corpo, e o tipo é recusado depois do limite por IP e do filtro.
- **Teste:** `Troca_de_outro_site_com_corpo_que_nao_e_json_responde_403`.

### B2. Corpo que não é JSON não conta no limite da rota

- **Severidade:** baixa: contrato. A recusa não conferia senha nem tocava no banco, e o limite total por IP (120 por
  minuto) continuava valendo. **Situação:** corrigido, com teste, e retestado.
- **Caso:** fora do roteiro.
- **Passos:** em uma janela nova, sete vezes o pedido abaixo e, em seguida, seis com `Content-Type: application/json` e
  corpo `{}`.

  ```bash
  curl -si -X POST http://127.0.0.1:8081/api/auth/change-password -H 'Content-Type: text/plain' --data 'oi'
  ```

- **Esperado:** 429 a partir do sexto pedido da janela. A [RN-14](ESPECIFICACAO.md#regras-de-negócio) limita a 5 trocas
  por minuto, e o [API.md](API.md#recusas) põe o limite por IP antes das outras recusas.
- **Obtido:** sete 415; depois, cinco 401 e o 429 só no sexto JSON. Na ordem inversa, com a cota já gasta por cinco
  pedidos em JSON, `text/plain` e formulário ainda dão 415. Já o pedido sem `Content-Type` dá 429.
- **Alcance:** o login, que é da A1, faz o mesmo: 12 pedidos em `text/plain` na mesma janela deram 415. O cadastro não
  foi testado.
- **Causa e correção:** as mesmas do B1.
- **Teste:** `Corpo_que_nao_e_json_conta_no_limite_da_rota`, nas três rotas.

## Riscos

Visto no reteste. Não é bug: não contraria a especificação.

### K1. Achado de segurança

- **Severidade:** baixa. **Situação:** aceito em 30/12/2026, com a decisão no
  [ROADMAP](ROADMAP.md#riscos-baixos-do-qa-da-a2-decididos-em-30122026).
- **Efeito:** não dá acesso à conta e passa sozinho em cerca de um minuto.
- **Detalhe:** fora do repositório.

## Observações para o front

Não são bugs nem riscos do serviço.

- O 500 da troca diz "Tente novamente mais tarde.", mas a senha pode ter mudado ou não. O front não deve mostrar só essa
  frase nem repetir sozinho: segue [Sem resposta ou com 500](API.md#sem-resposta-ou-com-500).
- No envio duplo, a mesma aba recebe "Sua sessão acabou de ser renovada em outra aba." (R5.1). Bloquear o botão evita.
- Logo depois do quinto erro, a pessoa lê "Espere um minuto" e, passado o minuto, "Espere alguns minutos" (R4.4 e R4.5).
  É o que o API.md descreve.
- Uma senha nova igual ao e-mail com um espaço em cada ponta é aceita, na troca e no cadastro (R2.8). Segue a RN-02, que
  compara a senha inteira.

## Encerramento

30 contas `qa-` apagadas na primeira execução e 9 no reteste, e a pasta temporária do QA também. A stack ficou no ar: `db`
`healthy`, `migrator` com saída 0, `auth` no ar e `/health` com `Healthy`. Cada smoke do R8.5 deixa uma conta `smoke-`,
que a limpeza do roteiro não apaga.

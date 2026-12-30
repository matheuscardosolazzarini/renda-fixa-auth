# Validação da fase A2

Segunda passagem, feita depois das correções do [QA](QA-A2.md). Substitui a primeira.

- **Data:** 30/12/2026.
- **Commit:** `c13c565`, na branch `a2-conta`. É o fim da A1.
- **Árvore:** com alterações não commitadas. Todo o código da A2 está só na máquina, sem commit.
- **Ambiente:** Windows 11, SDK .NET 10.0.405, Docker 29.10.1, Docker Compose v5.8.1, Node.js 26.13.1.

## Veredito

**APROVADA** para seguir ao commit e ao PR, com dois itens **PENDENTES** que só o GitHub Actions fecha:

1. O CI deste código. Não há PR nem branch `a2-conta` no remoto, então nenhuma execução existe. Falta, em especial, o
   teste da permissão `0600` executado e verde no CI (o Windows o pula).
2. O efeito do último passo (o CI não rodar duas vezes na `main`), que só se vê depois do merge.

Nenhum critério foi reprovado. Os critérios ligados a esses dois itens não devem ser marcados no ROADMAP antes da prova.

O [QA](QA-A2.md#k1-achado-de-segurança) deixou um risco de severidade baixa, o K1, aceito em 30/12/2026, depois desta
validação ([ROADMAP](ROADMAP.md#riscos-baixos-do-qa-da-a2-decididos-em-30122026)). O detalhe está fora do repositório, e
esta validação não o avaliou.

## O que mudou desde a primeira passagem

- Correção dos bugs B1 e B2 do [QA](QA-A2.md#bugs): o `[Consumes]` saiu das três rotas com corpo; o filtro do tipo do
  corpo passou a rodar depois do filtro de outro site; e o leitor de JSON aceita só `application/json`. Agora outro
  site recebe 403 com qualquer tipo de corpo, e um tipo recusado conta no limite da rota.
- Os testes foram de 1.075 para 1.086, os 11 no projeto de Api.
- **Refeitos sobre o código final:** build, `dotnet test`, cobertura de Domain e Application, as 20 voltas, a stack
  reconstruída com o smoke, o 403, o 415 e o 429 por HTTP, e a busca de segredos na árvore.
- **Mantidos da primeira passagem, anteriores à correção** (marcados como tal abaixo): a atualização da A1, o percurso
  completo das rotas, a busca no log do fluxo completo, os pacotes, o `actionlint` e o Linux local.

## Comandos

### Build e testes

`dotnet build --no-incremental` terminou com `0 Aviso(s)` e `0 Erro(s)`. Os passos do `ci.yml` também rodaram na
máquina: `dotnet restore --locked-mode -warnaserror` e
`dotnet build --configuration Release --no-restore -warnaserror`, com o mesmo resultado.

`dotnet test Rende.Auth.sln`:

| Projeto | Linha de base | Aprovados | Pulados | Total |
|---|---|---|---|---|
| `Rende.Auth.Domain.Tests` | 31 | 48 | 0 | 48 |
| `Rende.Auth.Application.Tests` | 177 | 261 | 0 | 261 |
| `Rende.Auth.Architecture.Tests` | 10 | 10 | 0 | 10 |
| `Rende.Auth.Infrastructure.Tests` | 185 | 246 | 1 | 247 |
| `Rende.Auth.Api.Tests` | 384 | 520 | 0 | 520 |
| **Total** | **787** | **1085** | **1** | **1086** |

Nenhuma falha. A contagem subiu 299 em relação à linha de base. O único pulado é
`SigningKeyTests.Chave_gerada_so_pode_ser_lida_e_escrita_pelo_dono`, a exceção prevista.

Anterior à correção: num contêiner Linux local (SDK 10.0.405, UID 1000, `xUnit.FailSkips=true`), o restore travado
e o build com `-warnaserror` passaram, e rodaram: `SigningKeyTests` (51 de 51, nenhum pulado), Domain (48), Application (261) e
Architecture (10). É evidência **local**: não substitui a do CI.

### Cobertura

Cada projeto rodou sozinho, em `Release`, com o `coverlet.runsettings`.

| Camada | Projeto de teste da própria camada | Linhas | Ramos | Mínimo |
|---|---|---|---|---|
| Domain | `Rende.Auth.Domain.Tests` | 91,6% (76 de 83) | 88,2% (30 de 34) | acima de 80% |
| Application | `Rende.Auth.Application.Tests` | 94,1% (366 de 389) | 98,7% (148 de 150) | acima de 80% |

A cobertura de Infrastructure e de Api não foi medida: o critério não pede número para elas.

### Concorrência, 20 vezes seguidas

Os dois filtros de [TESTES.md](TESTES.md#testes-de-concorrência), uma execução por vez, com `--no-build`:

| Filtro | Testes por volta | Voltas | Falhas |
|---|---|---|---|
| `Rende.Auth.Api.Tests`, `~ConcurrencyTests` | 9 | 20 | 0 |
| `Rende.Auth.Infrastructure.Tests`, `~SessionRepositoryTests` | 46 | 20 | 0 |

Com o código final, as 20 voltas terminaram com código 0 (das 05:33 às 05:52): 1.100 execuções de teste, nenhuma falha e
nenhum pulado. A primeira passagem, antes da correção, também fechou 20 de 20.

### Pacotes com vulnerabilidade

Anterior à correção: `dotnet list package --vulnerable --include-transitive` respondeu, nos nove projetos, que não há
pacote vulnerável nas fontes atuais. Nenhum `.csproj` nem `packages.lock.json` mudou na fase.

### Segredos na árvore

Busca nos 213 arquivos versionados ou não ignorados, com os dois do QA:

- nenhum `.pem`, `.key`, `.p8`, `.p12`, `.pfx`, `.env` ou pasta `keys/`;
- nenhuma chave privada. Os blocos PEM que aparecem nos testes e no EXECUCAO.md são cabeçalhos, sem chave;
- as senhas de banco são só as do Compose local, do banco descartável do smoke no `release.yml` e dos testes. A da
  conta de demonstração, pública, também aparece no roteiro do QA;
- nenhum JWT, token de provedor ou caminho pessoal de máquina.

### actionlint

Anterior à correção, que não mexeu nos workflows: `rhysd/actionlint:1.7.7`, com o repositório montado como somente
leitura: `Found 0 errors in 2 files`. O job continua se chamando `Build e testes`.

## Stacks

### A stack do repositório, sobre os volumes que já existiam

Com o código final, `docker compose up -d --build` reconstruiu a stack sobre `rende-auth_db-data` e
`rende-auth_signing-key`: `db` `healthy`, `migrator` com código 0 e `auth` no ar. `node scripts/smoke.mjs` terminou com
`Smoke concluído.` Na primeira passagem, ele passou duas vezes, com 75 segundos entre elas. No log dos três serviços,
depois do smoke e dos [pedidos refeitos](#refeito-depois-da-correção): 0 ocorrências das senhas, dos tokens e do e-mail
usados por esses pedidos, da senha de demonstração, de `Password=`, de `PRIVATE KEY`, de `eyJ` e do nome do cookie, e
nenhuma linha `fail:`. No fim, `docker compose down` sem `-v`; os dois volumes continuam.

Esses volumes foram criados em 30/12/2026 e já estavam com a migração da A2 aplicada (`No migrations were applied`).
Eles não provam a migração sobre dados da A1: a prova é a do item seguinte.

**Nomes de contêiner.** O `up` daqui conflita com `rende-auth-db-1` e `rende-auth-migrator-1`, da stack `rende`. Foi
usado um arquivo de override fora do repositório, que só dá outro `container_name` a `db` e `migrator`. Os contêineres
da `rende` não foram tocados. O defeito é anterior à fase e estava anotado no
[EXECUCAO.md](EXECUCAO.md#subir-com-o-compose).

**Corrigido depois desta validação, em 30/12/2026.** O `docker-compose.yml` passou a dar nome fixo aos dois:
`rende-auth-local-db` e `rende-auth-local-migrator`. Conferido sem o override, com os contêineres da `rende` existindo e
parados: `docker compose up -d --build` subiu a stack, com `db` `healthy` e `migrator` com código 0, e o smoke terminou
com `Smoke concluído.` Depois do `docker compose down`, sem `-v`, os volumes continuam, e os contêineres da `rende`
ficaram como estavam.

### Atualização de uma instalação da A1, numa stack descartável

Anterior à correção, que não mexeu no banco nem na migração.

Projeto Compose próprio, com volumes próprios, apagados no fim.

1. A imagem da A1 foi construída do `HEAD` (`git archive`), e subiu do zero. Só a `InitialCreate` aplicada. Por HTTP:
   duas contas, cinco sessões (uma encerrada pela saída) e uma renovação.
2. A imagem da A2 subiu sobre os mesmos volumes. O `migrator` aplicou `AddPasswordChangePause`. As cinco sessões ficaram
   com contagem 0 e sem pausa.
3. As quatro sessões abertas renovaram (200), e a encerrada continuou 401. Uma delas trocou a senha (200), as outras da
   conta passaram a 401, a da outra conta continuou, a senha antiga deu 401 e a nova, 200.
4. A imagem da A1 voltou sobre o banco já migrado e continuou criando conta, entrando, renovando e saindo.

### Percurso das rotas novas, na mesma stack

Anterior à correção. As linhas do 403, do 415 e do 429 por IP foram refeitas
[abaixo](#refeito-depois-da-correção). Primeiro com os limites padrão; depois com limites altos, por override. Nenhuma
verificação falhou.

| Pedido | Resposta vista |
|---|---|
| 6º pedido de troca no mesmo minuto, limite padrão | 429 no envelope, `Retry-After: 60`, sem `Set-Cookie`; o login continua |
| `cross-site` e `same-site`, nas duas rotas | 403, sem `Set-Cookie` |
| `text/plain`; corpo de mais de 16.384 bytes; `GET` | 415, 413 e 405 no envelope |
| Corpo vazio, `{`, `null`, `[]` | 400 antes de olhar a sessão |
| Campo com tipo errado | 400, com o rótulo e o campo |
| Sem cookie ou token desconhecido, nas duas rotas | 401, com o cookie apagado |
| Nove recusas de campo (RN-02 e RN-21) | 400 com o texto e o `fields` de cada uma; banco sem mudança |
| Senha atual errada | 400 com `currentPassword`; só a contagem muda |
| Troca certa, com `same-origin` | 200, corpo da renovação, cookie novo `max-age` de cerca de 7 dias, `path=/api/auth; secure; samesite=strict; httponly`, sem `Domain`; mesma sessão e mesmo `STARTED_AT` |
| Cookie anterior até 10 s, em renovar, trocar e sair de todos | 409, sem `Set-Cookie` |
| Cookie anterior depois de 11 s | 401, apaga o cookie, revoga só a própria sessão |
| Login bloqueado, pessoa já dentro | troca 200; o bloqueio continua, com o mesmo fim |
| 5 erros na troca | login entra; `ACCESS_FAILED_COUNT` 0 e sem `LOCKOUT_END` |
| 4 erros e depois a certa | 200 |
| 5 erros; depois a certa e a errada | cinco 400; 429 com `Retry-After: 300` |
| Outra sessão da conta durante a pausa; a pausada renovando | 400 (não pausada); renova 200 e continua 429 |
| Fim da pausa, em tempo real | 429 com `Retry-After: 10` perto do fim; 200 depois dele |
| Conta de demonstração, completa e sem campos | 403 |
| Conta sem senha | 403, e continua sem senha |
| 20 senhas erradas juntas | cinco 400 e quinze 429 |
| 3 rodadas: duas trocas de aparelhos; troca e saída de todos; duas trocas na mesma sessão | 200 e 401; 401 e 204; 200 e 409. `deadlocks` 0 |
| Sair de todos com token trocado há pouco | 409, nada encerrado |
| Sair de todos | 204 sem corpo, cookie apagado, `no-store`; todas as sessões da conta encerradas; a outra conta continua |
| Sair de todos repetido | 401, com o cookie apagado |
| `RateLimiting:PasswordChangesPerMinute` igual a `0`, `-1` e `abc` | saída 1, com mensagem que diz a chave |

As recusas e a troca certa saíram no envelope e com `Cache-Control: no-store`; o 204, sem corpo e com `no-store`.

### Refeito depois da correção

Na stack do repositório reconstruída, com os limites padrão, reiniciando só o `auth` dela para zerar as cotas. Nenhuma
verificação falhou. Toda recusa saiu no envelope, com `no-store` e sem `Set-Cookie`.

| Pedido | Resposta vista |
|---|---|
| Troca com `cross-site` e `same-site`, em `text/plain`, formulário, `multipart` e sem `Content-Type` | 403 nos oito; a sessão continuou renovando |
| Outro site sem cookie, e com 20.000 bytes em `text/plain` | 403 |
| Renovar, sair e sair de todos, de outro site, com `text/plain` | 403 |
| Troca sem outro site, em `text/plain`, formulário, `application/problem+json`, `text/json` e sem `Content-Type` | 415 |
| Login e cadastro em `text/json` e `application/problem+json` | 415 |
| Troca, login e cadastro: 5, 10 e 5 corpos que não são JSON, e mais um | 415 até o limite; depois 429 com `Retry-After: 60`, para `text/plain` e para JSON |
| As mesmas três, com a cota gasta em JSON | `text/plain` recebe 429 |
| `application/json; charset=utf-8` na troca e `APPLICATION/JSON` no login | 200 |
| OpenAPI de cadastro, login e troca | o corpo declarado é só `application/json` |

## Critérios do ROADMAP

| Critério | Evidência | Resultado |
|---|---|---|
| Trocar a senha mantém este aparelho e encerra os outros; a senha antiga não entra mais, e a nova entra | Percurso, antes da correção: 200; outros aparelhos 401, outra conta 200; login antigo 401 e novo 200. Também na sessão nascida na A1. No código final, o smoke e os testes | ATENDIDO |
| Com o login bloqueado, quem já está dentro troca a senha; errar a senha atual não bloqueia o login | Percurso, antes da correção: bloqueio depois de 5 logins errados, troca 200 e bloqueio mantido; depois de 5 erros na troca, login 200 e `USERS` sem contagem. `Com_o_login_bloqueado_a_troca_funciona_...`, `Cinco_erros_na_troca_nao_mexem_na_contagem_...`, verdes no código final | ATENDIDO |
| Sair de todos encerra todas as sessões, inclusive esta | Percurso, antes da correção: 204, nenhuma sessão da conta aberta no banco, este e o outro aparelho 401. No código final, o smoke e os testes | ATENDIDO |
| Cada recusa da RN-21 à RN-24 tem o status, os `fields` e o efeito descritos, com os dois lados de cada limite | Tabela do percurso, [o que foi refeito](#refeito-depois-da-correção) e tabela de [regras](#regras-da-especificação). Limites com os dois lados: 14/15 e 128/129 caracteres, 10 s do token trocado, quarto e quinto erro, um instante antes e no fim dos 5 minutos, 5º e 6º pedido | ATENDIDO |
| Os testes de concorrência passam 20 vezes seguidas, sem 500 | [20 voltas](#concorrência-20-vezes-seguidas) com o código final, 0 falhas. Os testes por HTTP só aceitam os status esperados, então um 500 os faria falhar | ATENDIDO |
| A migração roda num banco com contas e sessões da A1, e elas continuam valendo | Antes da correção, [atualização real A1 para A2](#atualização-de-uma-instalação-da-a1-numa-stack-descartável) e, no código final, `AddPasswordChangePauseMigrationTests` | ATENDIDO |
| Senhas, tokens e cookies não aparecem no log do fluxo completo | Antes da correção, busca de 135 senhas, 64 tokens de renovação, 64 de acesso e 21 e-mails usados no percurso, mais `Password=`, `PRIVATE KEY`, `eyJ` e o nome do cookie, nos logs do `auth`, do `db` e do `migrator`: 0 ocorrências. No dump dos dados, 0 senhas e 0 tokens; `TOKEN_HASH` com 32 bytes. `O_fluxo_completo_da_troca_e_da_saida_de_todos_nao_leva_segredo_ao_log` cobre o nível mais detalhado e passou no código final | ATENDIDO |
| O smoke cobre as duas rotas, e `API.md`, `EXECUCAO.md` e `TESTES.md` estão atualizados | Smoke com os passos de troca e de saída de todos, verde no código final (e duas vezes antes da correção). Os três documentos têm as rotas, a chave nova, a atualização da A1 e os filtros de concorrência, e o visto no percurso bate com o `API.md` | ATENDIDO |
| `dotnet build` sem warning, `dotnet test` verde, Domain e Application acima de 80% | [Build e testes](#build-e-testes) e [cobertura](#cobertura), no código final. O teste pulado no Windows passou no Linux local, mas ainda não no CI deste código | PENDENTE, só a prova no CI |
| As pendências do front estão registradas em "renda-fixa-web, depois da A2" | Seção no [ROADMAP](ROADMAP.md#renda-fixa-web-depois-da-a2), com seis itens | ATENDIDO |
| O CI não roda duas vezes na `main`; o comentário do `paths-ignore` é corrigido; o nome `Build e testes` não muda | Visto no diff: o `ci.yml` perdeu o `push: main`, mantém `pull_request` e `workflow_call`; o `release.yml` o chama e teve o comentário corrigido; nome igual; `actionlint` sem erro. O comportamento no GitHub não foi visto | PENDENTE, até depois do merge |

## Regras da especificação

| Regra | Testes que a cobrem |
|---|---|
| RN-02 na troca | `ChangePasswordUseCaseTests.Tamanho_da_senha_nova_tem_os_dois_lados_de_cada_limite`, `Senha_nova_que_so_difere_da_atual_em_maiusculas_e_aceita`; `ChangePasswordEndpointTests.Campo_recusado_responde_400_sem_gastar_tentativa_nem_mudar_nada` |
| RN-12, cookie apagado no 401 | `ChangePasswordEndpointTests.Sem_cookie_ou_com_token_desconhecido_...`; `LogoutAllEndpointTests.Sem_sessao_valida_responde_401_...` |
| RN-13, outro site | `AccountRouteSurfaceTests.Pedido_de_outro_site_responde_403_sem_mudar_nada`, `Pedido_do_proprio_site_ou_sem_o_cabecalho_passa`, `Troca_de_outro_site_com_corpo_que_nao_e_json_responde_403` |
| RN-14, limites | `AccountRouteSurfaceTests.O_sexto_pedido_de_troca_...`, `O_limite_de_troca_nao_gasta_o_de_login_...`, `A_saida_de_todos_fica_so_no_limite_total`; `RateLimitTests.Corpo_que_nao_e_json_conta_no_limite_da_rota` |
| RN-15, tipo do corpo | `AccountRouteSurfaceTests.Troca_com_outro_content_type_responde_415_sem_mudar_nada`; `RegisterEndpointTests`; `OpenApiTests.O_corpo_do_pedido_e_anunciado_so_como_application_json` |
| RN-16, demonstração | `ChangePasswordEndpointTests.Conta_de_demonstracao_responde_403_antes_dos_campos`; `AuthUseCasesTests.So_o_e_mail_de_demonstracao_...` |
| RN-18, configuração | `StartupRefusalTests`, com a chave nova em `StartupRefusals` |
| RN-20, log | `AccountEventLogTests` |
| RN-21, troca | `ChangePasswordEndpointTests`, `ChangePasswordUseCaseTests` (inclusive a ordem das recusas), `SessionPasswordTests` |
| RN-22, erros da senha atual | `SessionPasswordTests`; `PasswordPauseEndpointTests`; `SessionRepositoryTests.De_20_erros_simultaneos_...`; `SessionConcurrencyTests.Vinte_senhas_erradas_ao_mesmo_tempo_...` |
| RN-23, tudo ou nada | `SessionRepositoryTests.Falha_em_qualquer_gravacao_da_troca_nao_muda_nada` |
| RN-23, sessões que escapariam | `SessionRepositoryTests.Troca_espera_a_renovacao_de_outro_aparelho_...`, `A_quantidade_encerrada_conta_a_sessao_que_ainda_nao_venceu`; `DeviceConcurrencyTests`; `LoginEndpointTests.Senha_mudada_no_meio_do_login_...` |
| RN-23, mesmo trabalho e senha mudada no meio | `AuthUseCasesTests.Troca_faz_uma_conferencia_e_um_calculo_de_hash_...`, `Senha_mudada_por_fora_durante_a_conferencia_responde_409_...` |
| RN-23, conexão derrubada | `DroppedConnectionTests` de Infrastructure e de Api (`Troca_de_senha_com_a_confirmacao_da_gravacao_perdida_responde_200_...`) |
| RN-24, sair de todos | `LogoutAllEndpointTests`, `LogoutAllUseCaseTests`, `SessionRepositoryTests.Sair_de_todos_encerra_todas_as_sessoes_da_conta_...` |

## Diferenças entre a documentação e o que foi visto

Nenhuma nas rotas. O README diz que "a verificação da fase ainda não foi feita", e o ROADMAP mostra a A2 como "em
andamento": os dois ficam para o fechamento da fase.

## O que não foi verificado

- Depois da correção: a atualização da A1, o percurso completo das rotas, o fim da pausa em tempo real, o Linux local, o
  `actionlint` e a auditoria de pacotes. Os testes automatizados cobrem o código final.
- O roteiro do [QA](QA-A2-ROTEIRO.md) e o risco K1.
- Qualquer execução no GitHub Actions ou no GHCR (o `gh` está sem login, e a branch não foi publicada), e a regra de
  proteção da `main`.
- As suítes completas de Infrastructure e de Api no Linux.
- A cobertura de Infrastructure e de Api.
- A queda de conexão numa stack real: só pelos testes, com interceptador.
- O comportamento do cookie em navegadores e o `migrator` num Mac com ARM.
- Os comandos do EXECUCAO.md e do TESTES.md no PowerShell, o `dotnet run` e o `dotnet ef`.

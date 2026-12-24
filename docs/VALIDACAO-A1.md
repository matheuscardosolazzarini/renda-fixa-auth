# Validação da fase A1

Segunda passagem, feita depois das correções do [QA](QA-A1.md). Substitui a primeira.

- **Data:** 24/12/2026.
- **Commit:** `3275dbf`, na branch `a1-login`.
- **Árvore:** com alterações não commitadas. Todo o código da fase está só na máquina, sem commit.
- **Ambiente:** Windows 11, SDK .NET 10.0.405, Docker 29.10.1, Docker Compose v5.8.1, Node.js 26.13.1.

## Veredito

**APROVADA.** As duas pendências que só o GitHub Actions fechava foram atendidas no mesmo dia, depois desta passagem: a
evidência está em [Fechamento no GitHub](#fechamento-no-github). O resto deste arquivo descreve o que foi visto na
máquina, antes do commit.

Nenhum critério foi reprovado. Restam duas diferenças pequenas entre a documentação e o que foi visto, na
[seção própria](#diferenças-entre-a-documentação-e-o-que-foi-visto).

## Fechamento no GitHub

Conferido em 24/12/2026, depois do PR #1.

| Pendência | Evidência | Resultado |
|---|---|---|
| Teste da permissão `0600` executado e verde no CI, e o CI inteiro verde | CI #1 e CI #2 do PR #1 verdes, em 2m34s e 3m. O `ci.yml` usa `xUnit.FailSkips=true`: com o teste pulado, o job falharia. O build e a auditoria de pacotes rodam com `-warnaserror` | ATENDIDO |
| Imagens no GHCR, smoke do pipeline e trava da `latest` | [Release #1](https://github.com/matheuscardosolazzarini/renda-fixa-auth/actions/runs/51637270599) verde na segunda tentativa, sobre o commit `b640bea`. No GHCR, com o pacote público: a tag do SHA, a `<sha>-migrator` e a `latest`, que aponta para a mesma imagem da tag do SHA. A `latest` só é empurrada depois do smoke | ATENDIDO |

A primeira tentativa da Release #1 falhou no push das imagens, com `denied`. O pacote estava sendo criado naquele momento;
a segunda, sem mudança nenhuma no código nem nas permissões, passou.

Também conferidos no repositório: "Dependabot alerts", "Dependabot security updates", "Secret Protection" e "Push
protection" ligados; o token do Actions só com leitura por padrão; e a regra `proteger-main`, que exige PR com o check
"Build e testes" e proíbe force push e exclusão da `main`.

## O que mudou desde a primeira passagem

- O [QA](QA-A1.md) achou dois bugs, corrigidos com testes. Um é o 500 no primeiro pedido depois de o banco reiniciar
  (B2): agora a operação recomeça quando o servidor ou a rede derruba a conexão. Para o outro, o log foi verificado, e o
  resultado está na linha do log da tabela de critérios.
- A spec ganhou a seção [Ajustes durante a implementação](SPEC-A1-EXECUCAO.md#ajustes-durante-a-implementação).
- Os testes foram de 751 para 787: 17 a mais em Infrastructure e 19 a mais em Api. A linha de base da fase era de 0.

## Comandos

### Build e testes

`dotnet restore --locked-mode`, `dotnet build --no-incremental` e `dotnet test` por projeto, no Windows. Os passos do
`ci.yml` também rodaram na máquina: `dotnet restore --locked-mode -warnaserror` e
`dotnet build --configuration Release --no-restore -warnaserror`. Todos os builds terminaram assim:

```text
0 Aviso(s)
0 Erro(s)
```

| Projeto | Windows: aprovados | Windows: pulados | Linux: aprovados | Linux: pulados | Total |
|---|---|---|---|---|---|
| `Rende.Auth.Domain.Tests` | 31 | 0 | 31 | 0 | 31 |
| `Rende.Auth.Application.Tests` | 177 | 0 | 177 | 0 | 177 |
| `Rende.Auth.Architecture.Tests` | 10 | 0 | 10 | 0 | 10 |
| `Rende.Auth.Infrastructure.Tests` | 184 | 1 | 185 | 0 | 185 |
| `Rende.Auth.Api.Tests` | 384 | 0 | 384 | 0 | 384 |
| **Total** | **786** | **1** | **787** | **0** | **787** |

Nenhuma falha. O único pulado no Windows é `SigningKeyTests.Chave_gerada_so_pode_ser_lida_e_escrita_pelo_dono`, a
exceção escrita na spec.

Linux foi um contêiner local com o SDK 10.0.405, usuário sem privilégio (UID 1000), `xUnit.FailSkips=true` e build com
`-warnaserror` (0 avisos, 0 erros). O teste da permissão `0600` executou e passou. É uma evidência **local**: ela não
substitui a do CI, conferida depois no [fechamento](#fechamento-no-github).

### Cobertura

Cada projeto rodou sozinho, em `Release`, com o `coverlet.runsettings`.

| Camada | Projeto de teste da própria camada | Linhas cobertas | Mínimo |
|---|---|---|---|
| Domain | `Rende.Auth.Domain.Tests` | 88,9% (56 de 63) | acima de 80% |
| Application | `Rende.Auth.Application.Tests` | 91,6% (208 de 227) | acima de 80% |

Só para informação: Infrastructure 96,4% e Api 78,6%, cada uma pelo próprio projeto de teste. O critério não pede número
para elas.

### Pacotes com vulnerabilidade

`dotnet list package --vulnerable --include-transitive` respondeu, nos nove projetos, que não há pacote vulnerável nas
fontes atuais. As referências dos `.csproj` são as da tabela de pacotes autorizados da spec, nas mesmas versões.

### Segredos na árvore

Busca nos 182 arquivos versionados ou não ignorados:

- nenhum `.pem`, `.key`, `.p8`, `.p12`, `.pfx`, `.env` ou pasta `keys/`;
- nenhuma chave privada. Os blocos PEM que aparecem nos testes são cabeçalhos com conteúdo quebrado de propósito;
- as senhas são só as do Compose local, do banco descartável do smoke no `release.yml`, dos testes e do roteiro de QA;
- nenhum caminho pessoal de máquina.

## Stack local

A stack `rende-auth` subiu do zero (`down -v` e `docker compose up -d --build`): `db` `healthy`, `migrator` com código
0 e `auth` no ar. `node scripts/smoke.mjs` terminou com `Smoke concluído.` No fim, ela foi recriada do zero com a
configuração padrão e ficou **no ar**, só com a conta de demonstração. As outras stacks não foram reiniciadas.

O percurso usou os limites padrão (10 logins, 5 cadastros e 120 pedidos por minuto). Os trechos de bloqueio, respostas
idênticas e banco fora do ar usaram limites maiores, por um arquivo de override fora do repositório.

## Critérios do ROADMAP

| Critério | Evidência | Resultado |
|---|---|---|
| `docker compose up` sobe banco, migração e serviço sem passo manual, com o usuário de demonstração; subir de novo não duplica a conta nem troca a chave | Subida do zero sem passo manual; login de `demo@example.com` 200. Depois de `down` seguido de `up -d`: mesmo `kid`, uma conta de demonstração, o cookie de antes ainda renova (200) | ATENDIDO |
| Cadastro, login, renovação e saída por HTTP, com o corpo, o status e o cookie da especificação | 201, 200, 200 e 204 no envelope. `Set-Cookie`: `max-age=604799; path=/api/auth; secure; samesite=strict; httponly`, sem `Domain`; apagado com os mesmos atributos e `expires` de 1970. `Cache-Control: no-store`. O token de renovação não aparece no corpo | ATENDIDO |
| Token de acesso validado só com o JWKS; alterado, vencido, de outro emissor, de outra audiência ou com outro algoritmo é recusado | Validador próprio, só com o JWKS: original válido; `sub` alterado e outra chave recusados pela assinatura; `exp + 1 s`, outro `iss` e outra `aud` recusados; `alg` `none` e `HS256` com a chave pública recusados. Cabeçalho `alg,kid,typ` (`ES256`, `at+jwt`), claims `aud,exp,iat,iss,jti,sub`, `exp - iat` = 900 | ATENDIDO |
| De vinte renovações simultâneas com o mesmo token, uma troca e dezenove recebem 409, sem 500; o único token válido no banco é o entregue | Por HTTP: `{"200":1,"409":19}`, nenhum `Set-Cookie` nos 409. No banco: 1 token sem `EXCHANGED_AT` na sessão, e o hash dele é o SHA-256 do cookie entregue | ATENDIDO |
| Token já trocado: 409 até 10 segundos, revogação da sessão e 401 depois | Na stack: 409 aos 2,0 s e aos 9,3 s, sem `Set-Cookie`; 401 aos 10,4 s, com o cookie apagado; o token mais novo passa a dar 401. Os limites exatos estão em `SessionTests` e `SessionEndpointTests` | ATENDIDO |
| Login com e-mail inexistente, senha errada e conta bloqueada dá respostas idênticas, e a conferência de hash roda nos três casos | Status, corpo e cabeçalhos (sem `Date`) iguais nos casos inexistente, senha errada, conta sem senha, bloqueada com senha errada e com a certa, e senha de 1 e de 129 caracteres. Mediana de 9 pedidos entre 167 e 183 ms. A conferência do hash é contada em teste | ATENDIDO |
| Vinte senhas erradas simultâneas bloqueiam a conta, e ela volta sozinha depois de 5 minutos | Por HTTP: vinte 401; no banco, contagem 0 e bloqueio com 299 s restantes. Senha certa 401 a 4,7 s do fim e 200 a 1,7 s depois dele. A sessão aberta antes continuou renovando. 4 erros não bloquearam | ATENDIDO |
| Sem `Registration:Enabled`, o cadastro responde 403; sem `DemoUser`, nenhuma conta é criada; sem chave de assinatura, o serviço não sobe e diz por quê | Evidência da primeira passagem (contêiner sem essas chaves: 403, `USERS` vazia, saída 1 com a mensagem da chave). As correções não mudam esse caminho, e as suítes que o cobrem passaram | ATENDIDO |
| Limites de login e cadastro respondem 429 com `Retry-After`, e um `X-Forwarded-For` forjado não os contorna | 6º cadastro e 11º login: 429, `retry-after=60`, texto de cada limite. Com `X-Forwarded-For` forjado, continua 429. O limite total respondeu 429, e `/health` continuou 200 | ATENDIDO |
| Senha, tokens e chave não aparecem no log do fluxo completo, e o banco só tem os hashes | O log foi verificado no nível padrão. Busca nos logs do `auth`, do `db` e do `migrator` pelas senhas, tokens de renovação e de acesso, e-mails, chave privada, hash de senha, `Password=`, nome do cookie e `eyJ`: 0 ocorrências. Dump dos dados: 0 senhas e 0 tokens; `TOKEN_HASH` com 32 bytes | ATENDIDO |
| O pipeline publica no GHCR a imagem e a `-migrator`, e a `latest` só se move depois do smoke | Não há PR nem execução do Actions, e o `gh` está sem login. Pela leitura do `release.yml` feita na primeira passagem, a `latest` só é empurrada depois do smoke | ATENDIDO depois, no [fechamento](#fechamento-no-github) |
| `dotnet build` sem warning, `dotnet test` verde, Domain e Application acima de 80% e nenhum pacote vulnerável | Tudo verde na máquina, nas seções acima. Falta a prova, no CI, do teste que o Windows pula | ATENDIDO depois, no [fechamento](#fechamento-no-github) |

## Banco fora do ar e reinício

| Situação, com conexões guardadas no serviço | Resposta vista |
|---|---|
| `restart db`, renovação como primeiro pedido | 200, com cookie novo |
| `restart db`, 3 e 8 renovações juntas | todas 200 |
| `restart db`, login certo e login errado como primeiro pedido | 200 e 401 |
| `restart db`, saída como primeiro pedido | 204; a renovação seguinte dá 401 |
| `restart db`, cadastro como primeiro pedido | 201 |
| `kill db` e `start db`, 3 renovações juntas | todas 200 |
| Banco parado: login, renovação, saída e cadastro | 500 no envelope, com `no-store`, em cerca de 4 s |
| Banco parado: `/health` e JWKS | 200 |
| Banco de volta, renovação com o mesmo cookie | 200 |

As linhas com `restart db` rodaram três vezes cada, e a do `kill db`, duas. Nenhum 500 fora do banco parado.

## Outros caminhos de erro percorridos por HTTP

| Pedido | Resposta vista |
|---|---|
| Cadastro repetido, com maiúsculas trocadas | 409, `fields: ["email"]` |
| Senha de 14 caracteres, comum ou igual ao e-mail | 400 com o texto de cada caso, `fields: ["password"]` |
| Sem e-mail, e-mail malformado, senha só de espaços | 400 com o campo |
| JSON ilegível, cortado em um campo ou com tipo errado | 400 com os textos do [API.md](API.md#envelope-de-resposta) |
| `text/plain`, formulário | 415 no envelope |
| Corpo de 16.384 e de 16.385 bytes | lido (401) e 413 |
| Rota inexistente e método errado | 404 e 405 no envelope |
| `Host` fora da lista | 400 sem corpo |
| Renovação e saída com `cross-site` e `same-site` | 403; a sessão continuou |
| Renovação com `same-origin` e `none` | 200 |
| Renovação sem cookie, depois da saída e depois do reuso | 401 com o cookie apagado |
| Saída repetida, sem cookie e com token desconhecido | 204 |
| Saída com token já trocado | 204, e o token novo deixa de valer |
| Login certo com o cookie de outra sessão; login recusado | a sessão antiga acaba; no recusado, continua |

## Regras da especificação

| Regra | Testes que a cobrem |
|---|---|
| RN-01, e-mail | `EmailAddressTests.Email_tem_no_maximo_254_caracteres`, `Email_malformado_e_recusado`; `Cadastros_simultaneos_com_o_mesmo_e_mail_criam_uma_conta_so` |
| RN-02, senha | `PasswordRulesTests.Senha_tem_de_15_a_128_caracteres`, `Emoji_conta_como_um_caractere`, `Senha_que_so_contem_uma_da_lista_e_aceita`; `CommonPasswordsTests.As_senhas_da_lista_embutida_tem_o_sha256_da_spec` |
| RN-03, cadastro | `RegisterEndpointTests.Cadastro_fechado_responde_403_antes_de_conferir_o_email_e_a_senha`, `Email_ja_cadastrado_responde_409_...` |
| RN-04, login | `LoginEndpointTests.Conta_inexistente_senha_errada_conta_sem_senha_e_bloqueada_recebem_a_mesma_resposta`; `Toda_recusa_faz_uma_busca_uma_conferencia_de_hash_e_um_comando_de_gravacao` |
| RN-05, bloqueio | `IdentityAccountServiceTests.Quatro_erros_nao_bloqueiam`, `O_quinto_erro_bloqueia_...`, `Um_instante_antes_do_fim_...`, `No_instante_em_que_o_bloqueio_termina_...`, `Vinte_erros_simultaneos_bloqueiam_a_conta` |
| RN-06, token de acesso | `AccessTokenIssuerTests.Cabecalho_leva_exatamente_alg_typ_e_kid`, `Conteudo_leva_exatamente_...`, `Token_vale_por_15_minutos_sem_tolerancia_de_relogio` |
| RN-07, chave pública | `AccessTokenEndpointTests.O_jwks_publica_so_os_campos_da_chave_publica_sem_envelope`; `SigningKeyTests.O_kid_e_o_thumbprint_da_RFC_7638` |
| RN-08, validade | `SessionTests` (um instante antes e no instante de 7 e de 30 dias); `SessionEndpointTests.O_uso_nao_empurra_o_teto_de_30_dias` |
| RN-09, troca | `SessionRepositoryTests.De_20_trocas_simultaneas_...`, `Segunda_troca_no_meio_da_primeira_...`; `AuthDbContextTests.Um_segundo_token_valido_na_mesma_sessao_e_recusado` |
| RN-10, reuso | `SessionTests.Token_trocado_ha_ate_10_segundos_...`, `Token_trocado_ha_um_instante_mais_de_10_segundos_revoga_a_sessao`; `SessionEndpointTests.Sessao_encerrada_responde_401_mesmo_dentro_dos_10_segundos` |
| RN-11, saída | `SessionEndpointTests.Saida_*`, `Entrar_de_novo_encerra_a_sessao_do_cookie_recebido`, `Entrada_recusada_nao_encerra_...` |
| RN-12, cookie | `RefreshCookieTests` |
| RN-13, outro site | `CrossSiteRequestTests` |
| RN-14, limites | `RateLimitTests`, `ForwardedHeadersTests` |
| RN-15, respostas | `ErrorEnvelopeTests`, `HttpSurfaceTests`, `KestrelTests`, `ExceptionHandlingMiddlewareTests`, `OpenApiTests` |
| RN-16, demonstração | `DemoUserTests`, `EnsureDemoUserUseCaseTests` |
| RN-17, chave | `SigningKeyTests` (o da permissão `0600` é o pulado no Windows) |
| RN-18, configuração | `StartupRefusalTests`, com os casos de `StartupRefusals` para cada chave da tabela |
| RN-19, login externo | `AuthDbContextTests.Conta_sem_senha_e_aceita`. A fase não tem código de login externo |
| RN-20, log | `SecurityLogTests.O_fluxo_completo_registra_cada_evento_com_o_id_e_nenhum_segredo`; `UnreadableBodyLogTests`; `Os_eventos_de_seguranca_saem_no_log_padrao` |
| D-8, conexão derrubada | `DroppedConnectionTests` de Infrastructure (o que se repete e o que não se repete, no máximo duas vezes) e de Api (`Renovacoes_juntas_depois_da_queda_nao_respondem_500`, `Troca_com_a_confirmacao_perdida_responde_409_e_a_sessao_continua`) |

No log padrão da stack aparecem os eventos da RN-20: conta criada, login certo, login recusado (senha errada, sem conta,
sem senha e bloqueada) e saída em `info`; bloqueio e reuso de token em `warn`; todos com o id da conta quando ela
existe.

## Diferenças entre a documentação e o que foi visto

As quatro diferenças de texto da primeira passagem (`docker compose ps -a`, cobertura no projeto Architecture, JSON
cortado e Dependabot do `docker-compose`) foram corrigidas. Restam:

1. O [API.md](API.md#envelope-de-resposta) diz que toda resposta de `/api/auth` leva `Cache-Control: no-store`,
   inclusive os erros, e a RN-15 só abre exceção ao envelope para `/health`, JWKS, OpenAPI, 204 e `Host` recusado. O que
   o servidor web recusa antes de o serviço ver o pedido sai sem corpo e sem `no-store`: 400 (linha ou cabeçalho
   malformado), 414, 431 e 505. O [QA](QA-A1.md#k3-pedido-grande-demais-sai-sem-corpo) já registrou parte disso (K3).
2. O [ROADMAP](ROADMAP.md) ainda diz "implementação por começar" para a A1, e o item do SDK em "Antes de começar" segue
   desmarcado. (Atualizado no fechamento da fase, depois desta passagem.)

Observação, sem regra contrariada: depois de um reinício do banco, o log traz linhas `fail:` do EF Core pela tentativa
que foi repetida, mesmo quando o pedido termina bem.

## O que não foi verificado

- Qualquer execução no GitHub Actions, no GHCR ou no Dependabot, e as opções de segurança do repositório. Conferidas
  depois, no [fechamento](#fechamento-no-github).
- O `actionlint`, pedido no passo P13 da spec: não está instalado na máquina.
- O comportamento do cookie em navegadores e o `migrator` num Mac com ARM.
- Nesta passagem, não foram refeitos: as partidas recusadas fora das suítes, os comandos de `dotnet run`, `dotnet ef`,
  `openssl` e remoção da conta de demonstração do [EXECUCAO.md](EXECUCAO.md), e o `dotnet test` pela solução inteira.

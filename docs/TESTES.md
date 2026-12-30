# Testes

Os testes de cada regra da [especificação](ESPECIFICACAO.md) e das specs da [A1](SPEC-A1-EXECUCAO.md#testes) e da
[A2](SPEC-A2-EXECUCAO.md#testes) estão em cinco projetos. Este documento diz o que cada um cobre, como rodar e o que
precisa de Docker. Os comandos foram executados no PowerShell 5.1 e no Git Bash, a partir da raiz deste repositório.
Cada bloco serve aos dois.

**Índice**

- [Projetos](#projetos)
- [Como rodar](#como-rodar)
- [Testes de concorrência](#testes-de-concorrência)
- [Docker](#docker)
- [O teste pulado no Windows](#o-teste-pulado-no-windows)
- [Rodar como root](#rodar-como-root)
- [Cobertura](#cobertura)
- [Convenções](#convenções)

## Projetos

| Projeto | O que cobre | Precisa de Docker |
|---|---|---|
| `Rende.Auth.Architecture.Tests` | as dependências entre camadas: `Api → Application → Domain`, `Domain` sem pacote, `Application` sem o Identity nem o `Microsoft.IdentityModel` | não |
| `Rende.Auth.Domain.Tests` | `Session`, `RefreshToken`, `SessionRules` e a troca de token: validade de 7 e 30 dias, troca, reuso e revogação, e a contagem de senha atual errada com a pausa (RN-22), com a hora recebida por parâmetro | não |
| `Rende.Auth.Application.Tests` | e-mail (RN-01), senha (RN-02), lista de senhas comuns, segredo do token de renovação, envelope `ApiResponse<T>` e os casos de uso, inclusive a ordem das recusas da troca de senha e a saída de todos, com dublês escritos à mão | não |
| `Rende.Auth.Infrastructure.Tests` | Identity contra PostgreSQL real: conta, bloqueio e hash (RN-04, RN-05), sessão e troca atômica com concorrência (RN-09), troca de senha e saída de todos com a conta travada (RN-23, RN-24), conexão derrubada no meio da gravação, migrações, chave de assinatura (RN-17), emissão do token (RN-06) e a configuração do banco | sim |
| `Rende.Auth.Api.Tests` | rotas, cookie, envelope, limites, filtro de outro site, OpenAPI, recusas de partida, tamanho do corpo e registro de log, a pausa da troca de senha e pedidos simultâneos de um e de vários aparelhos, com o serviço em memória e como processo real | sim |

A especificação pede um teste para cada regra, nos dois lados de cada limite. As tabelas que ligam cada regra aos seus
testes estão nas specs da [A1](SPEC-A1-EXECUCAO.md#testes) e da [A2](SPEC-A2-EXECUCAO.md#testes).

O que a fase A2 acrescentou:

- **Regras novas.** Troca de senha, pausa por sessão e saída de todos (RN-21, RN-22 e RN-24), e os dois lados de cada
  limite delas.
- **Tudo ou nada (RN-23).** Um gatilho no banco provoca a falha em cada gravação da troca (senha, token e outras
  sessões), e nada pode mudar.
- **Mesmo trabalho.** A troca confere um hash e calcula outro com a senha atual certa e com a errada, contados pelo
  `PasswordHasherStub`, inclusive quando algo acontece no meio do cálculo.
- **Conexão derrubada.** Um interceptor do EF derruba a conexão antes e depois do commit, e a repetição tem de
  responder o que a primeira tentativa gravou.
- **Migração.** O banco volta à `InitialCreate` com contas e sessões, recebe a `AddPasswordChangePause`, e as sessões
  continuam valendo. Um `INSERT` sem as colunas novas, como o da versão A1, funciona.
- **Log.** Os eventos novos, sem senha, token, cookie, e-mail nem o carimbo de segurança.

Os testes de Infrastructure e de Api usam PostgreSQL real, com o Testcontainers. A hora controlada vem de um
`TimeProvider` de teste, e nenhum teste espera o relógio do sistema.

## Como rodar

Tudo, pela solução:

```bash
dotnet test Rende.Auth.sln
```

Um projeto:

```bash
dotnet test tests/Rende.Auth.Domain.Tests
```

Uma classe ou um teste, pelo nome completo ou pelo filtro:

```bash
dotnet test tests/Rende.Auth.Infrastructure.Tests --filter "FullyQualifiedName~SessionRepositoryTests"
```

Antes dos testes, a alteração precisa compilar sem aviso:

```bash
dotnet build --configuration Release
```

Na pipeline, o build é `--configuration Release` com `-warnaserror`, e os testes rodam um projeto por vez, com o
parâmetro `-- xUnit.FailSkips=true`. Veja [o teste pulado no Windows](#o-teste-pulado-no-windows).

## Testes de concorrência

Os pedidos simultâneos rodam contra PostgreSQL real, cada um com a própria conexão. Eles são segurados numa trava até
todos chegarem, para a corrida acontecer de fato, e os de vários aparelhos conferem que o banco não teve impasse
(`deadlocks` em `pg_stat_database`). São as classes terminadas em `ConcurrencyTests`, no projeto de Api
(`SessionConcurrencyTests` e `DeviceConcurrencyTests`), e a `SessionRepositoryTests`, no de Infrastructure.

Uma passada só não prova que uma corrida não falha. O critério da fase é passar 20 vezes seguidas, uma execução por vez.
No Git Bash:

```bash
for i in $(seq 1 20); do
  dotnet test tests/Rende.Auth.Api.Tests --filter "FullyQualifiedName~ConcurrencyTests" || break
  dotnet test tests/Rende.Auth.Infrastructure.Tests --filter "FullyQualifiedName~SessionRepositoryTests" || break
done
```

No PowerShell:

```powershell
foreach ($i in 1..20) {
  dotnet test tests/Rende.Auth.Api.Tests --filter "FullyQualifiedName~ConcurrencyTests"
  if ($LASTEXITCODE -ne 0) { break }
  dotnet test tests/Rende.Auth.Infrastructure.Tests --filter "FullyQualifiedName~SessionRepositoryTests"
  if ($LASTEXITCODE -ne 0) { break }
}
```

O laço para na primeira falha. Os testes por HTTP aumentam os limites por minuto, para o `429` visto neles ser o da
pausa, e não o do IP.

## Docker

Os projetos de Infrastructure e de Api sobem um PostgreSQL 16 com o Testcontainers, e o Ryuk, que limpa o container ao
fim do teste. O Docker precisa estar em execução antes de rodar esses dois projetos. Na primeira vez, a imagem
`postgres:16` é baixada.

Os projetos de Architecture, Domain e Application não usam o Testcontainers, então não dependem do Docker.

## O teste pulado no Windows

O teste de chave com permissão `0600` (`SigningKeyTests`, o que confere o modo do arquivo gerado) é marcado com
`SkipUnless` para fora do Windows. No Windows, a saída mostra esse teste como pulado, com o motivo
`A permissão 0600 só existe fora do Windows.`

Esse é o único teste pulado previsto. Na pipeline, que roda em Linux, o teste deve executar e passar. O
`xUnit.FailSkips=true` faz qualquer teste pulado contar como falha, então um teste que deixou de rodar no Linux
derruba a pipeline. Não passe esse parâmetro no Windows: ele derruba o único teste pulado daqui.

## Rodar como root

O teste do arquivo de chave sem permissão de leitura (`chmod 000`) só prova a recusa quando o processo não é
root. Como root, o Linux lê o arquivo mesmo sem permissão, e o teste não consegue provar a recusa. Em máquina
Linux, rode a suíte com um usuário comum.

## Cobertura

A cobertura usa o `coverlet.runsettings`, que exclui as migrações e os atributos `ExcludeFromCodeCoverage`. Rode um
projeto por vez. Com a solução inteira, o coletor pode deixar o relatório vazio.

```bash
dotnet test tests/Rende.Auth.Domain.Tests --configuration Release --settings coverlet.runsettings --collect:"XPlat Code Coverage" --results-directory ./coverage/Domain
```

Troque o nome do projeto e da pasta de saída para Application, Infrastructure e Api. O de Architecture fica de fora: a
instrumentação da cobertura atrapalha o NetArchTest e faz testes falharem. O relatório sai em formato Cobertura, em um
`coverage.cobertura.xml` dentro de uma subpasta com um GUID, dentro da pasta de resultados. A pasta `coverage/` está no
`.gitignore`.

## Convenções

- Testes em xUnit, no padrão AAA (arrange, act, assert). Os nomes dos testes são em português.
- Sem biblioteca de mock. Os dublês são classes escritas à mão, com sufixo `Stub`. O único dublê de componente do
  Identity é o `PasswordHasherStub`, que embrulha o `IPasswordHasher`, chama o hasher verdadeiro e conta as chamadas
  (RN-04, RN-05, RN-23). Na troca de senha, ele também faz algo acontecer no meio do cálculo do hash. Os interceptadores
  do EF Core seguram um comando na trava ou derrubam a conexão, sem mudar o que o comando faz.
- Banco e concorrência sempre contra PostgreSQL real, com conexões separadas.
- Os testes de Api que precisam de HTTPS usam `https://localhost`: o cliente de teste não devolve cookie `Secure` em
  `http`.

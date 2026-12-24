# renda-fixa-auth

Serviço de login do Rende: guarda as contas, confere a senha e emite os tokens que a `renda-fixa-api` valida. Leia
antes de qualquer tarefa:

- `docs/ESPECIFICACAO.md`: regras e escopo. É a fonte de verdade; não invente requisito que não esteja nela.
- `docs/ROADMAP.md`: fases (A1, A2...), critérios e riscos aceitos.
- `docs/SPEC-Ax-EXECUCAO.md`: a spec da fase em andamento.

## Repositórios vizinhos

- `../renda-fixa-api` (.NET 8) e `../renda-fixa-web` (Angular) são só leitura a partir daqui. Se um deles precisar
  mudar, registre a pendência no ROADMAP e pare.
- A API é a referência de padrão. Na dúvida sobre como fazer algo, veja como ela faz.
- **Nunca** rode `docker compose down -v` nos projetos `rende` e `renda-fixa-api`, nem apague volume deles: guardam os
  dados do Matheus. Só a stack deste repositório e as de teste podem ser derrubadas com `down -v`.

## Fluxo de trabalho

Uma fase por vez, conduzida por `/executar-fase` com a fase como argumento (ex.: `/executar-fase A1`), que coordena os
agentes de `.claude/agents/`. A spec vem antes do código, e o teste vem antes da implementação. Não antecipe código de
fase seguinte.

Ao final de cada alteração, rode `dotnet build` (sem warning) e `dotnet test`, e corrija o que falhar.

Não faça `git add`, `git commit` nem `git push`: commits, PRs e merges são do Matheus. Mensagem de commit em português,
sem `Co-Authored-By`; descrição de PR sem "Generated with Claude Code".

## Idioma

Comentários, mensagens de commit e textos para a pessoa em português. Identificadores (classes, métodos, variáveis,
colunas) em inglês. Nome de teste em português.

Comente só o que o código não diz: decisão, motivo de uma exceção, origem de uma regra de segurança.

## Arquitetura

Projetos `Rende.Auth.*`. Dependências apontam para dentro: `Api → Application → Domain`, com `Infrastructure`
implementando interfaces declaradas em `Application`. O `Domain` não referencia projeto nem pacote. Os testes de
`Rende.Auth.Architecture.Tests` garantem isso.

- **Domain**: regras da sessão (validade, troca, reuso, revogação). Recebe a hora por parâmetro; nunca lê o relógio.
- **Application**: casos de uso e interfaces. Não conhece o ASP.NET Core Identity, o EF Core nem o cookie.
- **Infrastructure**: EF Core, Identity (`Identity/`), assinatura do token e chaves (`Security/`), repositórios.
- **Api**: controllers, cookie, limites de pedido e composição.

## Padrões de código

**Controller** herda `ControllerBase` e retorna `StatusCode(response.StatusCode, response)`. Sem regra de negócio.

**Resposta** em `ApiResponse<T>`, com o mesmo JSON da `renda-fixa-api`: `statusCode`, `success`, `message`, `data` e
`fields`. O front lê o mesmo envelope dos dois serviços. Erros do framework (404, 405, 415, 429) também saem nele.

**Mensagem de erro** é para uma pessoa comum: sem nome de campo em inglês, id, chave de configuração ou termo técnico.
O detalhe técnico vai para o log.

**Caso de uso** implementa uma interface, recebe dependências por construtor e retorna `ApiResponse<T>`.

**Entidade** do domínio valida as próprias invariantes e nunca fica em estado inválido.

**Configuração de entidade** via `IEntityTypeConfiguration<T>`, com `ToTable`, `HasKey` e `HasColumnName` em SNAKE_CASE,
inclusive nas tabelas do Identity.

**Hora** sempre por `TimeProvider` injetado, em UTC.

**Configuração inválida** impede a partida, com mensagem direta na saída de erro e código de saída 1. A mensagem diz qual
chave está errada e não repete o valor.

## Segurança

Este serviço guarda senhas. Estas regras valem em todas as fases:

- Senha, token, cookie, chave privada e connection string nunca vão para log, mensagem de erro, URL ou repositório.
- Não implemente criptografia própria. Senha pelo hasher do Identity; assinatura, hash e valores aleatórios
  pelas classes do .NET (`RandomNumberGenerator`, nunca `Random` nem `Guid` como segredo).
- Token de renovação só existe em claro na resposta que o entrega. No banco, só o hash.
- Comparação de segredo em tempo constante (`CryptographicOperations.FixedTimeEquals`), quando não for busca por hash.
- A resposta do login não revela se a conta existe, nem pelo texto, nem pelo status, nem pelo tempo.
- Mudança de estado da sessão é atômica no banco. Ler, decidir e gravar em passos soltos é bug.
- Recurso de demonstração ou de conveniência vem desligado por padrão e só o Compose local o liga.
- O padrão seguro não depende de configuração: sem a chave de configuração, vale o comportamento mais restrito.
- Escolha de algoritmo, validade, iterações ou política de senha cita a fonte (OWASP, NIST ou RFC) na spec.
- Senha e chave que aparecem no repositório são só as do Compose local e dos testes, identificadas como tal.
- Vulnerabilidade encontrada não é descrita em issue, PR ou `docs/`: o repositório é público. Vai para
  a pasta security-audits, fora dos repositórios.

## Testes

xUnit em AAA, sem biblioteca de mock, conforme a skill `testes-xunit`. Repositório, Identity e concorrência rodam contra
PostgreSQL real, com Testcontainers. Cada regra da especificação tem teste, com os dois lados de cada limite.

## Documentação

O `README.md` é para quem avalia o portfólio e tem no máximo 200 linhas. O resto fica em `docs/`: `API.md` (rotas,
erros, cookie e token), `EXECUCAO.md` (como subir, configuração, chave de assinatura) e `TESTES.md`.

## Restrições

Não adicione pacote NuGet que a spec da fase não autorize. Todo pacote tem o motivo escrito na spec.

Não crie camada, abstração ou padrão que a especificação não pede. Interface com uma única implementação só existe
quando serve à inversão de dependência entre camadas.

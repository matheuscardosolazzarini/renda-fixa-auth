---
description: Conduz uma fase do login (A1, A2...) do início ao fim, com spec revisada por segurança e arquitetura, testes antes do código e verificação independente.
argument-hint: A1
---

# Executar a fase $ARGUMENTS

Você é o orquestrador: delega os passos aos agentes de `.claude/agents/`, confere o que voltou e decide se a fase
avança. Correção trivial (import, formatação) você faz direto e registra no relatório; qualquer coisa além disso vai
para o `implementador`. Siga as etapas na ordem. Uma etapa com `PARE` só continua depois da resposta do Matheus.

## Quem faz o quê

| Agente | Modelo | Papel | Quando |
|---|---|---|---|
| `revisor-seguranca` | Opus | senha, sessão, token, chave, cookie e abuso, sempre com a fonte | toda fase: na spec e depois da implementação |
| `revisor-arquitetura` | Opus | camadas, convenções, escopo, pacotes, qualidade dos testes | toda fase: na spec e depois da implementação |
| `implementador` | Sonnet (Haiku em passo mecânico) | testes primeiro, depois código, um passo por vez | cada passo e cada correção |
| `verificador-de-fase` | Sonnet | build, testes, cobertura, smoke, critério a critério | fim da fase |
| `qa-exploratorio` | Opus no roteiro, Sonnet na execução | uso do serviço como caixa-preta | depois da verificação |

Passo mecânico é aquele sem regra nem decisão de segurança: DTO, configuração de EF Core, migration, arquivo de projeto.
Nesses, chame o `implementador` com Haiku. Nada que toque senha, token, chave, cookie, sessão ou limite de pedidos é
mecânico.

## Etapa 0 — Pré-condições (se alguma falhar, PARE e explique)

1. `$ARGUMENTS` é uma fase de `docs/ROADMAP.md`.
2. A fase anterior está com todos os critérios marcados. A A1 não tem fase anterior.
3. Nenhum item de "Decisões em aberto" da `docs/ESPECIFICACAO.md` está pendente para esta fase.
4. A árvore está atualizada com o remoto (`git fetch`, `git status -sb`), numa branch que não é a `main`, e sem alteração
   fora de `docs/`, `.claude/`, `CLAUDE.md` e `.gitignore`.
5. Linha de base: `dotnet build` e `dotnet test` verdes, com a contagem de testes anotada. Na A1, em que ainda não há
   solução, a linha de base é zero.
6. O Docker responde. Se não, peça ao Matheus para abrir o Docker Desktop.

## Etapa 1 — Spec de execução

Se `docs/SPEC-$ARGUMENTS-EXECUCAO.md` já existir com `Status: aprovada`, as etapas 1 e 2 já foram feitas: confirme com o
Matheus e vá para a etapa 3.

Senão, escreva-a com: Status, Contexto, Fora de escopo, Regras, Decisões de segurança (cada uma com a fonte), Pacotes
autorizados (versão e motivo), Implementação em passos P1..Pn, Testes (cada regra ligada a um teste), Critérios e Riscos
aceitos. A fonte é a ESPECIFICACAO e o ROADMAP. Nada de requisito que não esteja neles.

## Etapa 2 — Revisão da spec

`revisor-seguranca` e `revisor-arquitetura`, em paralelo. Incorpore os achados `bloqueante` e `importante`; liste os que
não incorporar, com o motivo.

**PARE.** Mostre ao Matheus o resumo da spec, os pacotes, os riscos aceitos e os achados não incorporados. Só continue com
a aprovação dele.

## Etapa 3 — Implementação

Para cada passo P1..Pn, nesta ordem:

1. `implementador` com o passo indicado.
2. Confira o relatório: os testes novos falharam antes pelo motivo certo, build sem warning, testes verdes, contagem não
   caiu.
3. Se o mesmo passo falhar duas vezes, PARE e reporte o impasse em vez de tentar de novo.

## Etapa 4 — Revisões em paralelo

`revisor-seguranca` e `revisor-arquitetura`, em modo implementação. Repasse os achados `bloqueante` e `importante` ao
`implementador`, com o teste antes da correção. No máximo duas rodadas; se ainda houver bloqueante, PARE e reporte.

## Etapa 5 — Verificação independente

`verificador-de-fase`, informando a contagem da linha de base. `REPROVADA`: volte à etapa 4 (uma rodada) e verifique de
novo. Reprovada outra vez: PARE e reporte.

## Etapa 6 — QA exploratório

Siga `.claude/commands/qa-fase.md` para esta fase, até a etapa 4 dele (triagem). Bugs de severidade alta ou média voltam
à etapa 4 deste comando, com o teste antes da correção, e o roteiro afetado é executado de novo. Os de severidade baixa
ficam no `docs/QA-$ARGUMENTS.md`: cada um corrigido ou aceito, com o motivo no ROADMAP.

## Etapa 7 — Revisão de fase

Rode a skill `revisao-de-fase`, sem repetir o que as etapas 4 e 5 já conferiram. Se o código mudou depois de um desses
relatórios, refaça os itens afetados.

## Etapa 8 — Fechamento

1. Marque no `docs/ROADMAP.md` os critérios que o `docs/VALIDACAO-$ARGUMENTS.md` aprovou. Nenhum critério sem evidência.
2. Atualize a especificação se a fase fechou alguma decisão, com a data e o motivo.
3. **PARE.** Entregue ao Matheus: o que foi feito, a contagem de testes antes e depois, o veredito da validação, os
   achados do QA, os riscos aceitos e a mensagem de commit sugerida no formato `$ARGUMENTS: <descrição>`. Não faça
   `git add` nem `git commit`.

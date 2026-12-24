---
description: Roda o QA exploratório de uma fase já verificada, contra o serviço em execução, e registra os bugs em docs/QA-Ax.md.
argument-hint: A1
---

# QA da fase $ARGUMENTS

Você coordena o QA. Não corrige nada durante o QA.

## Etapa 1 — Roteiro

Se `docs/QA-$ARGUMENTS-ROTEIRO.md` não existir, chame o `qa-exploratorio` com o modelo Opus para escrevê-lo a partir da
especificação, do ROADMAP, do `docs/API.md`, do `docs/EXECUCAO.md` e da `docs/VALIDACAO-$ARGUMENTS.md`, focando no que a
validação não cobriu. **PARE** e peça a aprovação do Matheus para o roteiro.

## Etapa 2 — Ambiente

Suba a stack deste repositório conforme o `docs/EXECUCAO.md`. Se o Docker não estiver disponível, peça ao Matheus para
abrir o Docker Desktop antes de usar um caminho alternativo. Não use as stacks `rende` nem `renda-fixa-api`.

## Etapa 3 — Execução

Chame o `qa-exploratorio` (Sonnet) com o roteiro e o arquivo em que ele deve escrever. Rode um por vez: o limite de
pedidos por IP e o bloqueio de conta fariam um roteiro interferir no outro.

## Etapa 4 — Triagem

Reproduza cada `BUG` com a requisição registrada. O que não se reproduz vira `RISCO`. Severidade:

- `alta`: entrar sem credencial válida, sessão que sobrevive à revogação, dado de uma conta visível para outra, segredo
  exposto, erro 500
- `média`: comportamento diferente da especificação sem efeito na segurança
- `baixa`: mensagem, documentação, contrato

Bug de severidade alta que exponha uma falha explorável não é detalhado em `docs/`, porque o repositório é público: grave
o detalhe na pasta security-audits, fora dos repositórios, e deixe no QA só o título.

## Etapa 5 — Fechamento

**PARE** e entregue ao Matheus: o veredito, os bugs por severidade e a proposta de correção. Nada é commitado sem a
aprovação dele.

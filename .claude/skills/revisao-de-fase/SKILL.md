---
name: revisao-de-fase
description: Revisa uma fase concluída do serviço de login antes do commit. Use quando o usuário pedir para revisar a fase, verificar se está pronto para commitar ou conferir se a implementação seguiu a spec, e ao final de qualquer fase. Verifica escopo, camadas, pacotes, segredos, testes e resíduos.
---

# Revisão de fase

Execute na ordem e reporte o resultado de cada item. Não corrija nada antes de reportar: a decisão de corrigir é do usuário.
Se um relatório da fase já conferiu um item e o código não mudou depois, cite o relatório em vez de repetir.

## 1. Escopo

Compare os arquivos alterados com o escopo da spec. Liste o que foi modificado fora dele e o que estava fora de escopo e foi
feito mesmo assim. Confira se `../renda-fixa-api` e `../renda-fixa-web` continuam sem alteração desta fase.

Confira se a documentação afetada foi atualizada no arquivo certo, conforme a seção "Documentação" do `CLAUDE.md`.

## 2. Camadas

```bash
dotnet list src/Rende.Auth.Domain reference
dotnet list src/Rende.Auth.Domain package
```

`Domain` não pode ter referência a projeto nem pacote. `Application` não referencia `Infrastructure`.

## 3. Pacotes

Liste os pacotes adicionados e confronte com os autorizados na spec. Rode
`dotnet list package --vulnerable --include-transitive`.

## 4. Segredos

O repositório é público, e o que entra no histórico não sai. Procure nos arquivos que irão para o commit, inclusive os
ainda não rastreados (`git status --short`, `git diff`):

- chave privada, certificado, `.env`, token ou cookie colado em documentação;
- senha que não seja a do Compose local ou dos testes, identificada como tal;
- detalhe de vulnerabilidade ainda não corrigida em `docs/`.

Qualquer um impede o commit.

## 5. Build e testes

```bash
dotnet build
dotnet test
```

Sem erro e sem warning. Reporte a contagem e qualquer teste marcado como `Skip`, com o motivo.

## 6. Regras cobertas

Para cada regra da especificação tocada pela fase, indique o teste que a cobre. Regra sem teste é o achado mais grave desta
revisão, principalmente se for de segurança. Reporte em vez de deduzir que está coberta indiretamente.

## 7. Resíduos

Arquivo de template, código comentado, `TODO` sem contexto, membro público nunca usado, comentário que só repete o nome do
identificador.

## 8. Relatório

1. Itens que impedem o commit
2. Itens que merecem atenção, mas não bloqueiam
3. Decisões tomadas durante a fase que não estavam na spec
4. Mensagem de commit sugerida, no formato `A<n>: <descrição>`

Não execute `git add` nem `git commit`.

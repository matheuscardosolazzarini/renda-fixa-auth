---
name: testes-xunit
description: Escreve ou revisa testes em xUnit no serviço de login. Use quando a tarefa envolver criar arquivo de teste, adicionar caso, cobrir uma regra com teste ou revisar testes existentes. Cobre AAA, nomenclatura, dublês sem biblioteca de mock, controle de tempo, concorrência e testes de segurança.
---

# Testes

## Padrão obrigatório

Estrutura AAA, com as três seções separadas por linha em branco e identificadas por comentário:

```csharp
[Fact]
public void Sessao_no_limite_da_validade_ainda_e_aceita()
{
    // Arrange
    var start = new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);
    var session = SessionStartedAt(start);

    // Act
    var isActive = session.IsActiveAt(start + SessionRules.IdleLifetime);

    // Assert
    Assert.True(isActive);
}
```

Os nomes do exemplo são ilustrativos: os tipos e o lado inclusivo de cada limite vêm da spec.

## Nomenclatura

Descreva o comportamento esperado, não o método. Nome em português com underline: é o único lugar em que o identificador não
é em inglês, porque aqui ele documenta a regra.

Bom: `Token_ja_trocado_revoga_a_sessao_inteira`
Ruim: `TestRefresh`, `Refresh_ShouldWork`

## Dublês

Não use Moq nem qualquer biblioteca de mock. Quando precisar, declare uma classe `private sealed` com sufixo `Stub` no
próprio arquivo de teste. Teste de domínio quase nunca precisa.

Não crie dublê do Identity nem do banco: teste contra o PostgreSQL real, com Testcontainers.

## Tempo

Nenhum teste espera o relógio (`Task.Delay`, `Thread.Sleep`) para uma validade vencer. No domínio, a hora é parâmetro. Nos
demais, injete um `TimeProvider` controlado pelo teste.

Todo prazo tem teste nos dois lados do limite: um instante antes e um depois. Vale para a validade do token, para a
inatividade, para o teto da sessão, para a janela de reuso e para o fim do bloqueio.

## Concorrência

Regra que promete "uma vez só" (trocar o token, criar a conta) tem teste com pedidos simultâneos de verdade, em conexões
separadas do PostgreSQL. Confira o estado final no banco, e não só as respostas. Um teste sequencial não prova a regra.

## Segurança

Cada regra de segurança tem um teste que falha se alguém a remover. Em particular:

- **Token:** valide como a `renda-fixa-api` validaria, só com a chave pública do JWKS. Inclua token alterado, vencido, com
  outro emissor, outra audiência e outro algoritmo.
- **JWKS:** compare a lista exata de campos publicados. Procurar só a ausência de `d` deixa passar outro campo privado.
- **Cookie:** leia o `Set-Cookie` e confira cada atributo. Use `https://localhost` como endereço base: com `http`, o cliente
  de teste não devolve um cookie `Secure`.
- **Login:** compare a resposta inteira entre conta inexistente, senha errada e conta bloqueada, inclusive cabeçalhos. Não
  meça tempo, que deixa o teste instável; prove que a verificação de hash roda também para conta inexistente.
- **Log:** capture o log do fluxo completo e procure a senha e os tokens usados.
- **Banco:** depois do login, procure o valor do token de renovação na tabela. Só o hash pode estar lá.

Senhas e chaves de teste são geradas no próprio teste ou claramente falsas.

## Limites

Use `[Theory]` com `[InlineData]` para faixas (tamanho de senha, número de tentativas) e `[Fact]` para comportamento único.
Sempre os dois lados do limite.

## Antes de concluir

Rode `dotnet test` e reporte a contagem. Se um teste falhar, descubra qual dos dois está errado, o código ou o teste, antes
de mudar qualquer um. Nunca ajuste o valor esperado só para casar com a saída atual.

# renda-fixa-auth

Serviço de login do [Rende](https://github.com/matheuscardosolazzarini/renda-fixa-web), o app de controle de
investimentos em renda fixa. Guarda as contas, confere a senha e emite os tokens que a
[renda-fixa-api](https://github.com/matheuscardosolazzarini/renda-fixa-api) valida só com a chave pública, sem chamar
este serviço a cada pedido.

**Situação:** a fase A1 (cadastro, login, renovação e saída) está concluída, com a imagem publicada em
`ghcr.io/matheuscardosolazzarini/renda-fixa-auth`. A fase A2 (troca de senha e saída de todos os aparelhos) está
implementada e [validada localmente](docs/VALIDACAO-A2.md); a imagem com ela sai quando a fase chegar à `main`. A
`renda-fixa-api` e o front ainda não usam este serviço: a integração está descrita no [roadmap](docs/ROADMAP.md).

## O que faz

- Cria conta com e-mail e senha, já com a sessão aberta, e permite entrar, renovar a sessão e sair.
- Troca a senha de quem sabe a atual, encerrando as sessões dos outros aparelhos, e sai de todos os aparelhos de uma
  vez.
- Emite um token de acesso de 15 minutos, assinado com ES256. A API valida com a chave pública publicada em JWKS.
- Mantém a sessão num cookie `HttpOnly`, trocado a cada uso. Um token de renovação reapresentado depois da troca derruba
  a sessão inteira.
- Bloqueia a conta por 5 minutos depois de 5 senhas erradas seguidas, e limita os pedidos por IP.
- Responde sempre no mesmo envelope da `renda-fixa-api`, com mensagens para quem usa o app, não para quem programa.

Feito com .NET 10, ASP.NET Core Identity, EF Core e PostgreSQL 16. Fica de fora por enquanto: login com Google,
confirmação de e-mail, recuperação de senha e segundo fator.

## Decisões de segurança

As decisões estão, com as fontes, nas specs da [A1](docs/SPEC-A1-EXECUCAO.md#decisões-de-segurança) e da
[A2](docs/SPEC-A2-EXECUCAO.md#decisões-de-segurança).

- **Senha de 15 a 128 caracteres, sem regra de composição.** O NIST SP 800-63B-4 fixa 15 para senha como único fator,
  sem exigir símbolo, número nem maiúscula.
- **Lista de 3.000 senhas comuns embutida.** Recusa as mais usadas, sem depender de chamada externa.
- **PBKDF2-HMAC-SHA512 com 220.000 iterações.** É o hasher do Identity, com o número da OWASP.
- **Login com o mesmo trabalho para conta inexistente, senha errada e conta bloqueada.** A resposta é a mesma, e a
  conferência do hash acontece em todos os casos, para não revelar se a conta existe.
- **Bloqueio gravado num único comando no banco.** Contagem e bloqueio não se perdem em tentativas simultâneas.
- **Token de acesso com tipo `at+jwt` e validade de 15 minutos.** O tipo impede que outro token assinado com a mesma
  chave passe por token de acesso (RFC 8725).
- **Chave privada EC P-256 com ES256, e a API só tem a pública.** Quem valida o token não consegue emiti-lo.
- **Token de renovação guardado só como SHA-256 no banco.** Um vazamento do banco não entrega sessões.
- **Troca do token a cada uso, com revogação no reuso.** Segue o RFC 9700: um token trocado que volta revoga a sessão. A
  janela de 10 segundos deixa duas abas renovarem juntas sem derrubar a sessão.
- **Cookie `__Secure-`, `HttpOnly`, `SameSite=Strict`, com `Path=/api/auth`.** O prefixo impede o cookie sem `Secure`; o
  caminho restrito limita onde ele vai.
- **Login e cadastro encerram a sessão do cookie recebido.** Quem copiou o cookie antigo não continua dentro.
- **Renovação, saída, troca de senha e saída de todos recusam `Sec-Fetch-Site` de outro site.** É a proteção contra CSRF
  que o navegador informa.
- **Trocar a senha exige a sessão e a senha atual, e encerra as outras sessões.** Não há opção de mantê-las.
- **Cinco erros da senha atual pausam a troca por 5 minutos, só naquela sessão.** É uma contagem separada do bloqueio do
  login: quem está dentro troca a senha mesmo com o login bloqueado.
- **Senha, token e fim das outras sessões gravados juntos, com a conta travada no banco.** Um login ou uma renovação em
  andamento não deixa sobrar sessão da senha antiga.
- **Sair de todos exige uma sessão válida.** Um token antigo copiado não derruba a pessoa dos outros aparelhos.
- **Cadastro fechado por padrão e conta de demonstração só no Compose local.** Nada aberto por esquecimento.
- **Chave de assinatura nunca gerada sem pedido explícito.** Só o Compose liga a geração, e um arquivo existente nunca é
  sobrescrito.
- **Configuração inválida impede a partida.** O serviço não sobe com uma chave errada ou com a conexão sem formato.
- **Senha, token, cookie, chave e connection string fora do log.** O log registra o id da conta, não o e-mail.

## Como subir

Com Docker, num comando da raiz deste repositório:

```bash
docker compose up -d --build
```

O serviço responde em `http://127.0.0.1:8081`. A conta de demonstração é `demo@example.com`, com a senha
`rende-demonstracao`. As duas são públicas e valem só para este ambiente.

```bash
curl -s -X POST http://127.0.0.1:8081/api/auth/login \
  -H "Content-Type: application/json" \
  -d '{"email":"demo@example.com","password":"rende-demonstracao"}'
```

Para rodar o fluxo inteiro, com cadastro, renovação, token antigo, saída, troca de senha, saída de todos os aparelhos e
a assinatura conferida com o JWKS:

```bash
node scripts/smoke.mjs
```

O guia completo, com `dotnet run`, migração, configuração, chave e proxy, está em [docs/EXECUCAO.md](docs/EXECUCAO.md).

## Arquitetura

Quatro projetos em `src/`, com as dependências apontando para dentro:

- **Domain:** sessão, token de renovação e as regras de validade, troca e revogação. Recebe a hora por parâmetro.
- **Application:** casos de uso (cadastro, login, renovação, saída, troca de senha, saída de todos e usuário de
  demonstração), regras de e-mail e senha, e as interfaces que a infraestrutura implementa.
- **Infrastructure:** EF Core, Identity, repositório de sessões, assinatura do token e leitura da chave.
- **Api:** controllers, cookie, filtros, limites de pedidos, middleware de erro e a partida do serviço.

`Api → Application → Domain`, com `Infrastructure` implementando as interfaces de `Application`. Testes de arquitetura
garantem isso e impedem que o `Domain` referencie pacote.

O banco é separado do da `renda-fixa-api`: as senhas não ficam ao lado dos dados da carteira.

## Testes

Cinco projetos: arquitetura, domínio, aplicação, infraestrutura e API. Os de infraestrutura e de API usam PostgreSQL
real, com o Testcontainers, e por isso precisam do Docker. O CI roda tudo a cada PR, e a cobertura sai em relatório. O
que cada projeto cobre e como rodar está em [docs/TESTES.md](docs/TESTES.md).

## Documentação

- [API](docs/API.md): rotas, erros, envelope, cookie, token de acesso e como validá-lo pelo JWKS.
- [Execução](docs/EXECUCAO.md): subir, configurar, criar a chave, rodar fora do Compose e remover a conta de
  demonstração.
- [Testes](docs/TESTES.md): o que cada projeto cobre, como rodar e o que precisa de Docker.
- [Especificação](docs/ESPECIFICACAO.md): regras de negócio (RN-01 a RN-24), rotas e o que fica de fora.
- Specs das fases [A1](docs/SPEC-A1-EXECUCAO.md) e [A2](docs/SPEC-A2-EXECUCAO.md): decisões de segurança, passos e
  testes.
- [Roadmap](docs/ROADMAP.md): fases, critérios de conclusão e pendências.

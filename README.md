# renda-fixa-auth

Serviço de login do [Rende](https://github.com/matheuscardosolazzarini/renda-fixa-web), o app de controle de
investimentos em renda fixa. Guarda as contas, confere a senha e emite os tokens que a
[renda-fixa-api](https://github.com/matheuscardosolazzarini/renda-fixa-api) valida só com a chave pública.

**Situação:** em construção. A especificação e a spec da primeira fase estão escritas; o código ainda não começou.

## O que vai fazer

- Criar conta, entrar, renovar a sessão e sair.
- Emitir um token de acesso de 15 minutos, assinado com ES256, e publicar a chave pública em JWKS.
- Manter a sessão num cookie `HttpOnly`, trocado a cada uso. Um token de renovação copiado e reutilizado derruba a sessão
  inteira.
- Bloquear por alguns minutos a conta que recebe senhas erradas em sequência, sem revelar se a conta existe.

Feito com .NET 10, ASP.NET Core Identity, EF Core e PostgreSQL 16.

## Documentação

- [Especificação](docs/ESPECIFICACAO.md): regras, rotas e o que fica de fora
- [Roadmap](docs/ROADMAP.md): fases, critérios de conclusão e pendências
- [Spec da fase A1](docs/SPEC-A1-EXECUCAO.md): decisões de segurança com a fonte de cada uma, passos e testes

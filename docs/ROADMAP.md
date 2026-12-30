# Roadmap do renda-fixa-auth

Atualizado em 30/12/2026.

## Como usar

- Uma fase por vez. A próxima só começa com todos os critérios da anterior marcados.
- Cada fase é conduzida por `/executar-fase` (ex.: `/executar-fase A1`): spec revisada por segurança e arquitetura,
  testes antes do código, verificação independente e QA.
- Um critério só é marcado quando o `docs/VALIDACAO-Ax.md` traz a evidência.

## Visão geral

| Fase | O que entrega | Situação |
|---|---|---|
| A1 | Cadastro, login, renovação, saída e chave pública | concluída em 24/12/2026 (PR #1) e publicada no GHCR. Evidência na [validação](VALIDACAO-A1.md) |
| A2 | Trocar a senha e sair de todos os aparelhos | validada na máquina em 30/12/2026; faltam o CI, o PR e a imagem. Entrou no lugar do login com Google em 30/12/2026 |
| A3 | Login com Google | depois das telas do front |

Entre a A1 e a A3 há trabalho nos outros dois repositórios, descrito em
[Pendências nos repositórios vizinhos](#pendências-nos-repositórios-vizinhos).

## A1: serviço de login

Spec: [SPEC-A1-EXECUCAO.md](SPEC-A1-EXECUCAO.md).

### Antes de começar

- [x] DA-1 e DA-2 decididas em 24/12/2026: senha de 15 a 128 caracteres e lista de senhas comuns embutida (RN-02 da
  [ESPECIFICACAO](ESPECIFICACAO.md#regras-de-negócio))
- [x] Commit da base na `main`, repositório criado no GitHub, com "Dependabot alerts" e "Dependabot security updates"
  ligados nas configurações, e branch da fase
- [x] SDK do .NET 10 instalado na máquina (10.0.405, em 24/12/2026; antes só havia o 8)

### Critérios de conclusão

Evidência em [VALIDACAO-A1.md](VALIDACAO-A1.md).

- [x] `docker compose up`, numa máquina só com Docker, sobe banco, migração e serviço sem passo manual, com o usuário de
  demonstração; subir de novo não duplica a conta nem troca a chave
- [x] Cadastro, login, renovação e saída funcionam por HTTP, com o corpo, o status e o cookie da especificação
- [x] O token de acesso é validado só com o JWKS; token alterado, vencido, de outro emissor, de outra audiência ou com
  outro algoritmo é recusado
- [x] De vinte renovações simultâneas com o mesmo token, uma troca e dezenove recebem 409, sem erro 500; o único token
  válido no banco é o que foi entregue
- [x] Token já trocado: 409 até 10 segundos, revogação da sessão e 401 depois
- [x] Login com e-mail inexistente, senha errada e conta bloqueada dá respostas idênticas, e a conferência de hash roda
  nos três casos
- [x] Vinte senhas erradas simultâneas bloqueiam a conta, e ela volta sozinha depois de 5 minutos
- [x] Sem `Registration:Enabled`, o cadastro responde 403; sem `DemoUser`, nenhuma conta é criada; sem chave de
  assinatura, o serviço não sobe e diz por quê
- [x] Limites de login e cadastro respondem 429 com `Retry-After`, e um `X-Forwarded-For` forjado não os contorna
- [x] Senha, tokens e chave não aparecem no log do fluxo completo, e o banco só tem os hashes
- [x] O pipeline publica no GHCR a imagem e a `-migrator`, e a `latest` só se move depois do smoke, que valida a
  assinatura do token pelo JWKS (só dá para conferir depois do merge: o `release.yml` roda na `main`)
- [x] `dotnet build` sem warning, `dotnet test` verde, Domain e Application acima de 80% de cobertura e nenhum pacote
  com vulnerabilidade conhecida

### Riscos aceitos

Estão na [spec](SPEC-A1-EXECUCAO.md#riscos-aceitos). Revisar todos antes de publicar o serviço de forma permanente.

### Riscos baixos do QA, decididos em 24/12/2026

Os três estão descritos no [QA](QA-A1.md#riscos).

| Risco | Decisão |
|---|---|
| K1: entrar numa aba enquanto outra renova pode apagar o cookie novo | Fica para o front, nas telas de login. Entrar de novo resolve, e a janela é de poucos milissegundos |
| K2: com três abas renovando juntas, uma recebe um segundo 409 | O [API.md](API.md#renovação) passa a dizer o que o cliente faz. A sessão continua válida |
| K3: URL ou cabeçalho grande demais é recusado sem o envelope | Aceito, com a exceção escrita na RN-15. A recusa é do servidor web, antes de o serviço ver o pedido |

### Limitação conhecida: Dependabot e `packages.lock.json`

O Dependabot propõe as atualizações do NuGet, mas a [documentação do
GitHub](https://docs.github.com/en/code-security/reference/supply-chain-security/dependabot-options-reference) não diz
se ele atualiza o `packages.lock.json`. Na prática, atualiza só em parte: os projetos que recebem o pacote por
referência a outro projeto podem ficar com o arquivo antigo
([dependabot-core#13950](https://github.com/dependabot/dependabot-core/issues/13950), ainda aberta em 24/12/2026). Aqui
isso atinge a Api e os testes, que dependem da Infrastructure.

- Efeito: o CI do PR falha no `dotnet restore --locked-mode`, com `NU1004`. Nada desatualizado entra sem aviso.
- Correção: na branch do PR, rodar `dotnet restore --force-evaluate` e commitar os `packages.lock.json`.
- Não tirar o `--locked-mode` para o PR passar. Rever quando a issue for fechada.
- As correções de segurança do NuGet não esperam o cooldown. As das imagens base não têm esse caminho: uma base com
  vulnerabilidade conhecida é atualizada à mão.

## A2: trocar a senha e sair de todos os aparelhos

Decisão do Matheus, 30/12/2026: esta fase passa à frente do login com Google, que vira a A3. Regras: RN-21 a RN-24 da
[ESPECIFICACAO](ESPECIFICACAO.md#regras-de-negócio).

### Critérios de conclusão

Evidência na [validação](VALIDACAO-A2.md). Os dois itens abertos dependem do GitHub Actions: o primeiro, do CI do PR,
onde roda o teste da permissão `0600`; o do CI duplicado, do merge.

- [x] Trocar a senha mantém este aparelho e encerra os outros; a senha antiga não entra mais, e a nova entra
- [x] Com o login da conta bloqueado, quem já está dentro consegue trocar a senha; e errar a senha atual não bloqueia o
  login
- [x] Sair de todos encerra todas as sessões, inclusive esta
- [x] Cada recusa da RN-21 à RN-24 tem o status, os `fields` e o efeito descritos, com os dois lados de cada limite
- [x] Os testes de concorrência passam 20 vezes seguidas, sem 500
- [x] A migração roda num banco com contas e sessões da A1, e elas continuam valendo
- [x] Senhas, tokens e cookies não aparecem no log do fluxo completo
- [x] O smoke cobre as duas rotas, e `API.md`, `EXECUCAO.md` e `TESTES.md` estão atualizados
- [ ] `dotnet build` sem warning, `dotnet test` verde, Domain e Application acima de 80% de cobertura
- [x] As pendências do front estão registradas em [renda-fixa-web, depois da A2](#renda-fixa-web-depois-da-a2)

### Último passo, separado do resto

- [ ] O CI não roda duas vezes na `main`: o `ci.yml` perde o gatilho `push: main`, porque o `release.yml` já o chama, e
  o comentário do `paths-ignore` no `release.yml` é corrigido. O nome do check "Build e testes" não muda, porque a
  proteção da `main` depende dele

### Riscos baixos do QA da A2, decididos em 30/12/2026

| Risco | Decisão |
|---|---|
| [K1](QA-A2.md#k1-achado-de-segurança): severidade baixa | Aceito. Não dá acesso à conta e passa sozinho em cerca de um minuto. Será revisto antes de publicar o serviço de forma permanente |

## A3: login com Google

Só depois das telas de login no front. O modelo da A1 já aceita conta sem senha e tem a tabela de logins externos. A
regra que vale desde já é a RN-19: **nunca vincular contas automaticamente por terem o mesmo e-mail**. Sem ela, quem
cadastrasse antes o e-mail de outra pessoa ficaria com acesso à conta quando ela entrasse pelo Google.

## Pendências nos repositórios vizinhos

Nada disso é feito a partir deste repositório.

### renda-fixa-api, na fase F18 dela

A API continua no .NET 8, por decisão do Matheus (24/12/2026). Não muda nada na validação do token.

- [ ] Validar o token de acesso pelo JWKS: aceitar só ES256 e `typ` igual a `at+jwt`, conferir `iss`, `aud` e `exp` e
  definir a tolerância de relógio (o padrão do ASP.NET Core soma 5 minutos aos 15 do token)
- [ ] Buscar o JWKS só por rede interna confiável; fora dela, com TLS. Quem alterar essa resposta emite tokens aceitos
- [ ] Separar os dados por usuário, pelo `sub` do token
- [ ] Todo investimento nasce com dono. Os investimentos e depósitos que já existem são apagados antes da migração, e não
  atribuídos a uma conta (decisão de 24/12/2026)

### renda-fixa-web

- [ ] Telas de entrar e de criar conta, saída e rotas protegidas
- [ ] No Nginx, encaminhar `/api/auth/` para este serviço e o resto de `/api/` para a API, com o `X-Forwarded-For`
- [ ] No Compose do front, configurar `ForwardedHeaders:KnownNetworks` neste serviço. Sem isso, todas as pessoas dividem
  o mesmo limite por IP. Confiar só no IP do Nginx e não publicar a porta do serviço: com a sub-rede inteira do Docker,
  um pedido direto da máquina também poderia forjar o endereço
- [ ] Guardar o token de acesso só em memória; no 409 da renovação, esperar um instante e renovar de novo com o cookie
  atual. Um segundo 409 seguido não leva para a tela de entrada (QA, K2)
- [ ] Coordenar as abas para nenhuma renovar a sessão enquanto outra entra ou cria conta (QA, K1)
- [ ] Seguir as [observações do QA para o front](QA-A1.md#observações-para-o-front): cadastro recusado conta no limite, e
  um 429 na saída não encerra a sessão
- [ ] Não repetir sozinho um `POST /api/auth/refresh` que ficou sem resposta depois de 10 segundos: a repetição encerra
  a sessão
- [ ] CSP completa: um script injetado na página conseguiria usar a sessão mesmo sem ler o cookie

### renda-fixa-web, depois da A2

- [ ] Botões no menu Conta (trocar a senha e sair de todos os aparelhos) e a tela de troca, sob a mesma trava entre abas
  de entrar e renovar
- [ ] Campos com `autocomplete` igual a `current-password` e `new-password`, colar permitido e botão de mostrar a senha
- [ ] `/.well-known/change-password` redirecionando para a tela de troca, para os gerenciadores de senha
- [ ] Texto dizendo que os outros aparelhos podem levar até 15 minutos para cair
- [ ] Avisar as outras abas depois da troca e da saída de todos
- [ ] Atualizar o SHA do serviço de login nos dois Compose

## Sem fase definida

- Confirmação de e-mail e recuperação de senha: dependem de envio de e-mail e, com ele, de filas. Recuperar a senha deve
  encerrar todas as sessões da conta. Trocar a senha sabendo a atual não depende de e-mail, e é a A2
- Exclusão de conta, papéis e segundo fator
- Ver as sessões abertas ([ASVS 5.0,
  7.5.2](https://github.com/OWASP/ASVS/blob/v5.0.0/5.0/en/0x16-V7-Session-Management.md), nível 2): exige guardar dados
  do aparelho
- Troca da chave de assinatura sem derrubar tokens válidos: o JWKS já é uma lista, mas a A1 publica uma chave só
- Limpeza das sessões e dos tokens vencidos, que na A1 ficam no banco

## Definição de pronto

1. A especificação e a spec da fase batem com o que foi implementado.
2. `dotnet build` sem warning e `dotnet test` verde.
3. Cada regra nova tem teste, com os dois lados de cada limite.
4. A `revisao-de-fase` rodou sem pendência.
5. A documentação está atualizada no arquivo certo: `API.md`, `EXECUCAO.md` ou `TESTES.md`.
6. Existe um PR que descreve o que mudou e por quê.
7. A imagem foi publicada e passou no smoke do pipeline.

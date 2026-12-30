# Execução

Como subir o serviço de login, entrar com a conta de demonstração, rodar o smoke, derrubar a stack, atualizar uma
instalação, rodar fora do Compose e configurar. Para as rotas e os erros, veja [API.md](API.md); para rodar os testes,
[TESTES.md](TESTES.md).

Os comandos foram executados no PowerShell 5.1 e no Git Bash, a partir da raiz deste repositório. Um bloco sozinho serve
aos dois. Onde a sintaxe muda, aparecem os dois.

**Índice**

- [Pré-requisitos](#pré-requisitos)
- [Subir com o Compose](#subir-com-o-compose)
- [Entrar com a conta de demonstração](#entrar-com-a-conta-de-demonstração)
- [Rodar o smoke](#rodar-o-smoke)
- [Derrubar a stack](#derrubar-a-stack)
- [Atualizar uma instalação da A1](#atualizar-uma-instalação-da-a1)
- [Rodar com dotnet run, contra o banco do Compose](#rodar-com-dotnet-run-contra-o-banco-do-compose)
- [Migração com dotnet ef](#migração-com-dotnet-ef)
- [Configuração](#configuração)
- [Chave de assinatura](#chave-de-assinatura)
- [Proxy](#proxy)
- [Remover a conta de demonstração](#remover-a-conta-de-demonstração)
- [O que muda fora do Compose](#o-que-muda-fora-do-compose)

## Pré-requisitos

- Docker com Compose v2, em execução. Testado com o Compose v5.8.1.
- Git.
- Para rodar fora do Compose: o SDK do .NET 10. O `global.json` fixa a versão `10.0.405` com `rollForward` em
  `latestFeature`.
- Para criar a chave de assinatura: `openssl`. No Windows, o que vem com o Git for Windows serve, em `C:\Program
  Files\Git\mingw64\bin\openssl.exe`. Esse caminho não fica no `PATH` do PowerShell por padrão.
- Para o smoke: Node.js com `fetch` e `Headers.getSetCookie`. Testado com o Node.js 26.13.1.

## Subir com o Compose

```bash
docker compose up -d --build
docker compose ps -a
```

O arquivo `docker-compose.yml` tem `name: rende-auth`, então a stack se chama `rende-auth`, e os volumes dela são
separados dos da `rende` e da `renda-fixa-api`. Rode sempre da raiz deste repositório.

Os containers do `db` e do `migrator` têm nome fixo, `rende-auth-local-db` e `rende-auth-local-migrator`. Os nomes
padrão coincidiriam com os da stack `rende`, e o `up` falharia com `Conflict` quando os dela existissem na máquina.

Três serviços sobem, nesta ordem:

| Serviço | O que faz | Porta na máquina |
|---|---|---|
| `db` | PostgreSQL 16, com o volume `db-data` | `127.0.0.1:5433` |
| `migrator` | aplica a migração e sai com código 0 | nenhuma |
| `auth` | o serviço de login, com o volume `signing-key` | `127.0.0.1:8081` |

O `auth` só sobe depois que o `migrator` termina bem. Na primeira vez, o `--build` baixa as imagens base e compila o
serviço, e leva alguns minutos. Em `docker compose ps -a`, `db` aparece `healthy`, `migrator` aparece `exited (0)` e
`auth` aparece `running`.

Na primeira partida, o `auth` gera a chave de assinatura no volume `signing-key` e cria a conta de demonstração. Os
avisos de geração automática e de conta pública aparecem no log:

```bash
docker compose logs auth
```

## Entrar com a conta de demonstração

A conta de demonstração é `demo@example.com`, com a senha `rende-demonstracao`. As duas são públicas: estão no
`docker-compose.yml`, e qualquer pessoa que leia o repositório as tem. Servem só a este ambiente local.

```bash
curl -s -X POST http://127.0.0.1:8081/api/auth/login \
  -H "Content-Type: application/json" \
  -d '{"email":"demo@example.com","password":"rende-demonstracao"}'
```

```powershell
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:8081/api/auth/login -ContentType 'application/json' `
  -Body '{"email":"demo@example.com","password":"rende-demonstracao"}'
```

A resposta tem o envelope de [API.md](API.md#envelope-de-resposta). O `accessToken` vem em `data`, e o cookie do token
de renovação não aparece no corpo. Para ver o cookie no Git Bash, use `curl -i`.

A senha da conta de demonstração não pode ser trocada: a [troca de senha](API.md#troca-de-senha) responde `403`.

## Rodar o smoke

O smoke percorre o fluxo inteiro contra o serviço no ar: cadastro, login, renovação, token antigo com 409, saída,
renovação depois da saída com 401, e a assinatura do token conferida com a chave do JWKS. Depois, a troca de senha
(senha atual errada recusada, sessão nova, cookie anterior e outro aparelho sem renovar, senha antiga recusada e nova
aceita) e a saída de todos os aparelhos. Ele cria uma conta nova a cada execução e só troca a senha dela, por isso exige
o cadastro aberto, que o Compose local já tem.

Por último, ele confere que a conta de demonstração é recusada na troca de senha, sem alterar essa conta. Num serviço
que não aceita o login de demonstração, a linha sai com `--` no lugar de `ok`, com o aviso de que não foi conferida, e o
smoke segue.

```bash
node scripts/smoke.mjs
```

O padrão é `http://127.0.0.1:8081`. Para outro endereço, passe como argumento ou pela variável `SMOKE_URL`:

```bash
node scripts/smoke.mjs http://127.0.0.1:8082
```

```powershell
$env:SMOKE_URL = 'http://127.0.0.1:8082'; node scripts/smoke.mjs
```

Quando tudo passa, a saída lista cada passo com `ok` e termina com `Smoke concluído.`. Uma falha sai com código 1 e diz
o passo, sem imprimir token, cookie nem senha. Se o serviço ainda não respondeu, o smoke espera até 60 segundos
(`SMOKE_WAIT_SECONDS`).

Cada execução faz 1 cadastro, 5 logins e 3 trocas de senha, e passa com os limites padrão. Duas seguidas no mesmo
minuto passam do limite de 5 trocas de senha: espere um minuto entre elas. Veja [API.md](API.md#limite-de-pedidos).

## Derrubar a stack

Sem apagar os dados:

```bash
docker compose down
```

Os containers saem, e os volumes `db-data` e `signing-key` ficam. Na próxima subida, as contas e a chave são as mesmas.

Apagando os dados:

```bash
docker compose down -v
```

O `-v` apaga os volumes desta stack: o banco com as contas e a chave de assinatura. Na próxima subida, o banco nasce
vazio e a chave nova tem outro `kid`. Confira antes com `docker compose ps`: a lista mostra só os serviços de
`rende-auth`. Não rode `down -v` nem `docker system prune` em `rende` e `renda-fixa-api`: essas stacks guardam dados.

## Atualizar uma instalação da A1

A A2 tem uma migração, `AddPasswordChangePause`, que só acrescenta duas colunas à tabela `SESSIONS`:
`PASSWORD_FAILED_COUNT`, com padrão 0, e `PASSWORD_PAUSED_UNTIL`, que pode ficar vazia. Nenhuma linha é apagada nem
revogada: as contas, a chave e as sessões abertas continuam, e ninguém é desconectado. A chave de configuração nova,
`RateLimiting:PasswordChangesPerMinute`, tem padrão, então nada precisa mudar na configuração.

No Compose, com o código novo na pasta, suba de novo sobre os mesmos volumes, sem `-v`:

```bash
docker compose up -d --build
docker compose logs migrator
```

O `migrator` aplica a migração antes de o `auth` subir.

Fora do Compose, aplique a migração, pela imagem `-migrator` da versão nova ou pelo [`dotnet
ef`](#migração-com-dotnet-ef), **antes** de subir o serviço novo: sem as colunas, ele não lê as sessões.

Se houver mais de uma instância, pare todas as da A1 antes de subir a A2. As duas versões não devem atender ao mesmo
tempo, porque só a A2 confere, ao abrir uma sessão, se a senha mudou durante o login.

A versão da A1 continua funcionando com as colunas no banco, então dá para voltar a imagem sem desfazer a migração.

## Rodar com dotnet run, contra o banco do Compose

Para depurar, o serviço pode rodar direto no SDK, com o banco do Compose. Antes, suba só o banco e a migração:

```bash
docker compose up -d db migrator
```

O `dotnet run` não lê o `appsettings.Development.json` se o ambiente não for `Development`. Ele é que tem a conexão com
o banco do Compose na porta `5433`. Por isso o ambiente é definido na mesma linha, junto com a chave e a porta:

```bash
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://127.0.0.1:8082 Registration__Enabled=true \
  SigningKey__Path=/caminho/fora/do/repositorio/signing-key.pem SigningKey__GenerateIfMissing=true \
  dotnet run --project src/Rende.Auth.Api
```

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:8082'
$env:Registration__Enabled = 'true'
$env:SigningKey__Path = 'C:\caminho\fora\do\repositorio\signing-key.pem'
$env:SigningKey__GenerateIfMissing = 'true'
dotnet run --project src/Rende.Auth.Api
```

`Registration__Enabled=true` abre o cadastro só neste processo. Sem ele, o cadastro responde 403, como fora do Compose.
No PowerShell, as variáveis `$env:` ficam na sessão. Para limpar, use `Remove-Item Env:Registration__Enabled` e as
outras.

Com `SigningKey__GenerateIfMissing=true`, a pasta do arquivo precisa existir, e o arquivo é gerado se não existir. Se o
arquivo já existe, o serviço usa a chave dele e nunca a sobrescreve. Para usar uma chave criada antes, veja [Chave de
assinatura](#chave-de-assinatura) e deixe `GenerateIfMissing` fora.

O cadastro fica fechado por padrão, e o smoke cria uma conta. Por isso o `dotnet run` precisa de
`Registration__Enabled=true`, além das variáveis acima. Sem ela, o smoke falha no passo `cadastro` com 403. Com a
variável, o smoke passa contra a porta 8082:

```bash
node scripts/smoke.mjs http://127.0.0.1:8082
```

O Ctrl+C encerra o `dotnet run`.

Sem `ASPNETCORE_ENVIRONMENT=Development` e sem a variável `ConnectionStrings__DefaultConnection`, a partida recusa a
configuração e sai com código 1. A mensagem diz qual chave falta.

## Migração com dotnet ef

A ferramenta está fixada em `.config/dotnet-tools.json`. Restaure-a uma vez:

```bash
dotnet tool restore
```

Ver as migrações e quais estão aplicadas no banco:

```bash
dotnet ef migrations list --project src/Rende.Auth.Infrastructure --startup-project src/Rende.Auth.Api
```

Aplicar as migrações pendentes no banco do Compose. Rodar de novo não faz nada se ele já está atualizado:

```bash
dotnet ef database update --project src/Rende.Auth.Infrastructure --startup-project src/Rende.Auth.Api
```

A conexão vem da variável `ConnectionStrings__DefaultConnection`, se estiver definida, e senão do
`appsettings.Development.json`, que aponta para `localhost:5433`. A fábrica de contexto de design
(`AuthDbContextFactory`) faz essa leitura, e a partida do serviço não entra nela.

Para criar uma migração nova, use `dotnet ef migrations add NomeDaMigracao` com os mesmos dois `--project`. Esse comando
escreve arquivos em `src/Rende.Auth.Infrastructure/Migrations`, por isso não foi executado na verificação deste
documento.

A imagem `Dockerfile.migrator` gera o bundle de migração a partir do código. Ela não depende da ferramenta instalada na
máquina.

## Configuração

O serviço lê a configuração nesta ordem, da menor para a maior prioridade: `appsettings.json`,
`appsettings.{Environment}.json`, variáveis de ambiente e argumentos da linha de comando. Em variável de ambiente, o `:`
vira `__`, como em `ConnectionStrings__DefaultConnection`.

Se uma chave está errada, a partida para com código de saída 1 e uma mensagem na saída de erro. A mensagem diz qual
chave está errada e não repete o valor (RN-18).

| Chave | Padrão | Recusada quando |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | nenhum | ausente, vazia ou fora do formato que o Npgsql lê |
| `SigningKey:Path` | nenhum | ausente, aponta para uma pasta, para arquivo que não existe ou não se lê, ou não é uma chave privada EC P-256 em PEM |
| `SigningKey:GenerateIfMissing` | `false` | diferente de `true` e `false` |
| `Jwt:Issuer` | `rende-auth` | vazia |
| `Jwt:Audience` | `rende-api` | vazia |
| `Registration:Enabled` | `false` | diferente de `true` e `false` |
| `DemoUser:Email` | nenhum | informada sem `DemoUser:Password`, ou fora da RN-01 |
| `DemoUser:Password` | nenhum | informada sem `DemoUser:Email`, ou fora da RN-02: curta, longa, comum ou igual ao e-mail |
| `RateLimiting:LoginsPerMinute` | `10` | não é inteiro maior que zero |
| `RateLimiting:RegistrationsPerMinute` | `5` | não é inteiro maior que zero |
| `RateLimiting:PasswordChangesPerMinute` | `5` | não é inteiro maior que zero |
| `RateLimiting:RequestsPerMinute` | `120` | não é inteiro maior que zero |
| `ForwardedHeaders:KnownNetworks` | vazio: só o loopback | item que não é uma rede CIDR com o endereço da rede, ou valor único no lugar da lista |
| `AllowedHosts` | `localhost;127.0.0.1;[::1];auth` | vazia ou ausente |

`ASPNETCORE_ENVIRONMENT` não é uma chave do serviço, mas muda o comportamento. Com `Development`, o documento OpenAPI
existe e o `appsettings.Development.json` é lido. O Compose local define `Development`. O `appsettings.Development.json`
não vai para a imagem.

O `DemoUser` só é criado se as duas chaves estão presentes. A senha da conta de demonstração é gravada só no hash, e a
conta criada não muda se a senha da configuração mudar depois (RN-16). Enquanto `DemoUser:Email` estiver configurado, a
senha da conta com esse e-mail não pode ser trocada (RN-21).

## Chave de assinatura

O serviço assina os tokens de acesso com uma chave privada EC P-256 em PEM. O arquivo fica fora do repositório: o
`.gitignore` ignora `*.pem` e `keys/`, e o `.dockerignore` também. Quem tem o arquivo pode emitir tokens.

Criar a chave:

```bash
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out /caminho/fora/do/repositorio/signing-key.pem
```

```powershell
& 'C:\Program Files\Git\mingw64\bin\openssl.exe' genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out C:\caminho\fora\do\repositorio\signing-key.pem
```

O arquivo começa com `-----BEGIN PRIVATE KEY-----`, que é o formato PKCS#8 aceito.

Não use `openssl ecparam -genkey` sem `-noout`. Esse comando grava um bloco `EC PARAMETERS` antes do bloco da chave, e o
serviço recusa o arquivo porque ele tem dois blocos:

```bash
openssl ecparam -genkey -name prime256v1 -out /caminho/fora/do/repositorio/signing-key.pem
```

A partida sai com código 1 e a mensagem `SigningKey:Path não tem uma chave aceita`. Com `-noout` (`openssl ecparam
-genkey -name prime256v1 -noout -out ...`), o arquivo tem só o bloco `EC PRIVATE KEY`, e o serviço aceita.

**Permissão.** No Linux e no macOS, o arquivo deve ter permissão `0600`: só o dono lê. O serviço avisa no log se outros
usuários podem ler o arquivo:

```bash
chmod 0600 /caminho/fora/do/repositorio/signing-key.pem
```

No Windows, o modo Unix não existe, e o serviço não confere a permissão. Deixe o arquivo só na sua conta de usuário.

**Dono no container.** O serviço roda no container com o usuário `app`, de UID `1654`. Um arquivo montado do host
precisa ser lido por esse UID. No Linux, com o arquivo montado num caminho do container:

```bash
sudo chown 1654:1654 /caminho/fora/do/repositorio/signing-key.pem
sudo chmod 0600 /caminho/fora/do/repositorio/signing-key.pem
```

O volume `signing-key` do Compose não precisa disso: a pasta `/var/lib/rende-auth` é criada no `Dockerfile` com o dono
`app`, e o arquivo gerado nasce com `0600`.

**Gerada pelo serviço.** Com `SigningKey:GenerateIfMissing=true`, a chave é criada na primeira partida, se o arquivo não
existe. O serviço grava num arquivo temporário com permissão `0600`, na mesma pasta, e só depois dá o nome final, sem
sobrescrever. Se outra instância criou o arquivo antes, a chave dela é a que vale. Esse modo fica ligado só no Compose
local. Em produção, a chave é criada antes, pelo comando acima.

## Proxy

O serviço não redireciona HTTP para HTTPS. Quem termina o TLS é o proxy, que deve servir o site em HTTPS. Um
redirecionamento de um `POST` já mandaria a senha em claro antes do redirecionamento.

O endereço de quem chamou vem do `X-Forwarded-For`, mas só quando o pedido vem de um proxy listado em
`ForwardedHeaders:KnownNetworks`. Sem a lista, só o loopback é confiável. Com um proxy na rede do Docker, por exemplo, a
variável `ForwardedHeaders__KnownNetworks__0` recebe o IP do proxy com `/32`, como `172.18.0.5/32`, no `environment` do
serviço ou no terminal de onde sobe o `dotnet run`.

Confie só no IP do proxy, e não publique a porta do serviço. Não use a sub-rede inteira do Docker: com ela, um pedido
direto da máquina também poderia forjar o endereço.

Cada rede vai numa posição, como `ForwardedHeaders__KnownNetworks__0`, `ForwardedHeaders__KnownNetworks__1`. Um valor
único no lugar da lista, ou um endereço com bits de máquina como `10.0.0.1/8`, é recusado com código 1. Escreva o
endereço da rede, como `10.0.0.0/8`.

Sem a lista certa, todos os pedidos que chegam pelo proxy contam como um só IP, e o limite de pedidos (ver
[API.md](API.md#limite-de-pedidos)) passa a valer para todos juntos. Com a lista, o proxy deve acrescentar o IP real ao
fim do `X-Forwarded-For`, porque o serviço usa só o último endereço.

## Remover a conta de demonstração

Tirar `DemoUser__Email` e `DemoUser__Password` da configuração não apaga a conta que já foi criada. O serviço não tem
nenhum caminho que a apague. A conta fica no banco, com a senha pública. Para removê-la, apague o usuário pelo banco. A
exclusão em cascata leva as sessões dele.

O SQL vai pela entrada padrão do `psql`. Assim as aspas são as mesmas nos dois terminais, e o PowerShell não as remove.
Primeiro, confira a conta sem alterar nada:

```bash
echo 'SELECT "ID", "EMAIL" FROM "USERS" WHERE "NORMALIZED_EMAIL" = '"'"'DEMO@EXAMPLE.COM'"'"';' | docker compose exec -T db psql -U rende_auth -d rende_auth
```

```powershell
'SELECT "ID", "EMAIL" FROM "USERS" WHERE "NORMALIZED_EMAIL" = ''DEMO@EXAMPLE.COM'';' | docker compose exec -T db psql -U rende_auth -d rende_auth
```

Depois, apague. A saída `DELETE 1` confirma a remoção:

```bash
echo 'DELETE FROM "USERS" WHERE "NORMALIZED_EMAIL" = '"'"'DEMO@EXAMPLE.COM'"'"';' | docker compose exec -T db psql -U rende_auth -d rende_auth
```

```powershell
'DELETE FROM "USERS" WHERE "NORMALIZED_EMAIL" = ''DEMO@EXAMPLE.COM'';' | docker compose exec -T db psql -U rende_auth -d rende_auth
```

Com a configuração ainda no Compose, o serviço recria a conta na próxima partida, com outro id. Para a conta não voltar,
tire as duas chaves `DemoUser__` do `docker-compose.yml`, suba a stack de novo com `docker compose up -d` e só então
apague a conta. Quem fizer essa edição no `docker-compose.yml` local não deve commitá-la com as chaves tiradas.

## O que muda fora do Compose

O Compose local liga coisas que, fora dele, ficam desligadas por padrão:

- **Cadastro fechado.** `Registration:Enabled` é `false`, e o cadastro responde `403`. Ligue só se for preciso, com
  `Registration__Enabled=true`.
- **Sem conta de demonstração.** Ela só é criada se as duas chaves `DemoUser__` estão configuradas.
- **Sem geração de chave.** `SigningKey:GenerateIfMissing` é `false`. O serviço precisa de um arquivo de chave já
  existente em `SigningKey:Path`, senão sai com código 1.
- **Sem `Development`.** O OpenAPI não existe, e o `appsettings.Development.json` não é lido.
- **Sem proxy confiável.** `ForwardedHeaders:KnownNetworks` fica vazio, e só o loopback é confiável.
- **Hosts.** `AllowedHosts` aceita `localhost`, `127.0.0.1`, `[::1]` e `auth`. Outro nome de host recebe `400` sem
  corpo. Para o seu domínio, informe-o em `AllowedHosts`, separado por ponto e vírgula.

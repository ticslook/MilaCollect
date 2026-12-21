# MilaCollect: servidor (API + site)

Um único processo ASP.NET Core (.NET 10) serve o **site** (Blazor, páginas públicas em SSR estático) e a **API** em `/api`.
Esta pasta **não** faz parte do app MAUI (o `MilaCollect.csproj` da raiz exclui `server\**`).

```
server/
  MilaCollect.Server.sln
  Dockerfile, .dockerignore        imagem única para o Render (porta pela variável PORT)
  dotnet-tools.json                dotnet-ef (dotnet tool restore)
  src/MilaCollect.Shared/          Forms/ = modelos do questionário e regras da planilha (ExportCore), compilados também pelo app; contratos da API
  src/MilaCollect.Api/             API: login Google, tokens, EF Core + PostgreSQL (Neon), armazenamento B2
    ApiSetup.cs                    AddMilaCollectApi / UseMilaCollectApi / MapMilaCollectApi / MigrateDatabaseAsync
    Auth/                          /mobileauth/Google, /conta/entrar, /api/auth/refresh, /api/auth/logout, /api/me
    Sync/                          /api/sync (respostas do app em lotes), /api/sync/media/confirm, /api/sync/responses
    Forms/                         FormService (pesquisas, papéis, convites), ResponseService (filtros, exportação XLSX/CSV),
                                   PublicLinkService (link /r/{slug}: configuração, envio anônimo, fotos), FormEndpoints
    Dashboard/                     painel em tempo real: DashboardBuilder (contas por tipo de pergunta, em memória),
                                   DashboardService (só dono e editor), DashboardNotifier (avisa o painel aberto quando
                                   /api/sync ou o link público recebem respostas; vale para uma instância só)
    Data/                          AppDbContext, entidades e Migrations
    Storage/MediaStorage.cs        Backblaze B2 (S3) com URLs pré-assinadas
  src/MilaCollect.Web/             site: página inicial, /privacidade, /termos, /entrar, /baixar
    Components/Pages/Pesquisa*.razor   painel (login Google): /pesquisas, /pesquisas/{id} (respostas, filtros, exportar),
                                   /pesquisas/{id}/respostas/{uid} (fotos, áudios, mapa), /pesquisas/{id}/compartilhar
                                   (link, QR code, código, visibilidade, equipe, convites); /convite/{codigo}
    Components/Painel/PesquisaPainel   /pesquisas/{id}/painel: gráficos em SVG/CSS que se atualizam sozinhos (Blazor
                                   interativo, como o editor; recarrega 2 s depois do aviso, sem consultar o banco em intervalos)
    Components/Pages/Responder*.razor  /r/{slug} e /r/{slug}/termo (layout leve PublicoLayout)
    wwwroot/js/responder.js        desenha o questionário no navegador com as mesmas regras do app (sem bibliotecas)
  tools/gerar-mapa.ps1             gera o mapa do Brasil em pontos (malha do IBGE) e as rotas do topo da página
  tools/gerar-prints.ps1           prints do site com o Chrome headless (docs/prints; os do painel usaram um servidor local com banco em memória)
  docs/prints/                     capturas 1440 px e 390 px
```
O backup diário do banco fica em `.github/workflows/backup.yml` (raiz do repositório).

## Variáveis de ambiente

Nenhum segredo fica no código. Em produção, configure no Render (Environment). Localmente, use
`dotnet user-secrets` (o projeto Web e o Api compartilham o mesmo UserSecretsId), por exemplo:

```powershell
cd server
dotnet user-secrets --project src\MilaCollect.Web set "ConnectionStrings:Default" "<connection string do Neon>"
```

| Variável | Obrigatória | Para quê |
|---|---|---|
| `ConnectionStrings__Default` | para login e dados | Banco Neon. Aceita `postgresql://usuario:senha@host/banco?sslmode=require` ou o formato `Host=...;Username=...`. O SSL é sempre exigido. Sem ela, o site e o `/api/health` funcionam; o login não. |
| `Jwt__SigningKey` | para o login do app | Chave HS256 dos access tokens, **mínimo 32 caracteres** aleatórios (no Render, botão "Generate"; no Windows PowerShell 5.1: `$b = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)`). Trocar a chave desconecta os apps (eles renovam pelo refresh token). |
| `Authentication__Google__ClientId` | para o login | OAuth do Google (Console do Google Cloud → Credenciais → ID do cliente OAuth, tipo "Aplicativo da Web"). |
| `Authentication__Google__ClientSecret` | para o login | Segredo do mesmo cliente OAuth. |
| `B2__KeyId` | para fotos/áudios | Application Key do Backblaze com acesso só ao bucket `milacollect`. |
| `B2__ApplicationKey` | para fotos/áudios | Segredo dessa Application Key. |
| `PORT` | não | Porta HTTP (o Render define sozinho). Padrão do container: 8080. |
| `Database__MigrateOnStartup` | não | `true` (padrão) aplica as migrations ao iniciar. |
| `Jwt__AccessTokenMinutes` / `Jwt__RefreshTokenDays` | não | Padrão 60 minutos / 60 dias. |
| `B2__Bucket`, `B2__ServiceUrl`, `B2__Region` | não | Padrão `milacollect`, `https://s3.us-east-005.backblazeb2.com`, `us-east-005`. |
| `Site__ApkUrl` | não | Link HTTPS do APK; com ele, `/baixar` redireciona para o arquivo. |
| `Site__ApkVersao` | não | Versão mostrada em `/baixar` e no aviso de atualização do app (ex.: `1.5.0`). |
| `Site__ApkTamanho` | não | Tamanho mostrado em `/baixar` e no aviso (ex.: `37,5 MB`). |
| `Site__ApkVersionCode` | não | versionCode do APK publicado (ex.: `7`). Com ele e o `Site__ApkUrl`, o app 1.5.0+ oferece a atualização (`GET /api/app/latest`). Suba **só depois** de anexar o APK ao release. |
| `Site__ApkNotas` | não | O que mudou, mostrado no aviso do app; itens separados por `\|`. |
| `Site__ApkMinimoObrigatorio` | não | versionCode mínimo: abaixo dele o app só deixa continuar depois de atualizar. Vazio = nunca obrigatório. |
| `Site__CanonicalHost` | não | Endereço principal (ex.: `milacollect.com`). Com ele, páginas abertas por outro domínio redirecionam com 301 para `https://milacollect.com` e os links de convite/compartilhar usam esse endereço. Vazio = desligado. Ligue só depois que o DNS e o certificado de `milacollect.com` estiverem ativos no Render. |
| `Admin__Emails` | não | E-mails (separados por vírgula) das contas que veem a administração `/admin` (visão geral, usuários, pesquisas, aplicativo, armazenamento e registro; bloquear conta, encerrar sessões, desativar link e restaurar pesquisa). Vazio = ninguém; para os outros a página "não existe" (404). |
| `Admin__LimiteBancoMb` / `Admin__LimiteMidiaGb` | não | Limites mostrados em Administração → Armazenamento (padrão 512 MB do Neon e 10 GB do B2; alerta acima de 80%). |
| `Site__GoogleVerificacao` | não | Código do Google Search Console (método "Tag HTML": só o valor de `content`). Vazio = sem a tag. |
| `Site__LattesEdson` | não | Endereço do Currículo Lattes do Edson. Vazio = o link não aparece (página inicial e Sobre). |
| `Site__ContatoEmail` | não | E-mail de contato exibido na política de privacidade e nos termos. |
| `Auth__LoginAntigo` | não | `true` (padrão) ainda aceita o login dos APKs 1.1/1.2, que recebem os tokens direto na URL `milacollect://`. Quando todos estiverem no APK 1.3 (código de uso único + PKCE), defina `false`. |
| `Limites__RequestsPerMinute` | não | Envios por minuto de cada conta em sincronizar, publicar e convites. Padrão 60. |
| `Limites__FormsPerAccount` | não | Pesquisas que uma conta pode ter como dona. Padrão 100. |
| `Limites__MediaMegabytesPerAccount` | não | Fotos e áudios (MB) somados nas pesquisas de um dono. Padrão 5000. |
| `Limites__LinkPublicoPorIp` | não | Envios pelo link público a cada 10 minutos, por IP e por pesquisa (num evento a plateia sai pelo mesmo Wi-Fi). Padrão 600. |
| `Limites__MaxAnswersJsonChars` | não | Tamanho máximo das respostas de uma entrevista vinda do app. Padrão 524288. |

**Domínios**: `milacollect.com` é o endereço principal. `www.milacollect.com`, `milacollect.com.br`,
`www.milacollect.com.br`, `milacollect.ticslook.com` e o endereço `*.onrender.com` apontam para o mesmo serviço e, com
`Site__CanonicalHost=milacollect.com`, redirecionam (301, mesmo caminho e query) para `https://milacollect.com`.
Não redirecionam (continuam respondendo em qualquer domínio): `/api/*`, `/mobileauth/*`, `/signin-google`, `/_blazor/*`,
`/_framework/*` e métodos que não sejam GET/HEAD. Assim o APK 1.1 (que chama `milacollect.ticslook.com`) segue
funcionando e o UptimeRobot (`/api/health`) não segue redirecionamento. Os APKs a partir do próximo usam `milacollect.com`.

No Render (Settings → Custom Domains), adicione `milacollect.com`, `www.milacollect.com`, `milacollect.com.br` e
`www.milacollect.com.br` (mantenha `milacollect.ticslook.com`) e crie no registro.br os registros DNS que o Render indicar.

**Google OAuth**: em "URIs de redirecionamento autorizados", cadastre:
- `https://milacollect.com/signin-google` (principal: site e APKs novos);
- `https://milacollect.ticslook.com/signin-google` (manter enquanto houver APK 1.1 em uso: o login do app começa nesse domínio);
- `http://localhost:5215/signin-google` (testes locais).

Em "Origens JavaScript autorizadas" não é preciso nada. Os domínios `.com.br` e `www.` não precisam de URI própria: o login
começa em `/conta/entrar`, que é redirecionado para `milacollect.com` antes. Na tela de consentimento OAuth (Branding),
inclua `milacollect.com` em "Domínios autorizados".

**Segredos do GitHub** (backup): `NEON_DATABASE_URL` (de preferência um usuário só de leitura), `B2_KEY_ID` e
`B2_APPLICATION_KEY` (chave com acesso só ao bucket `milacollect-backups`).

## Login (fluxo do app)

1. O app abre `{BaseUrl}/mobileauth/Google` (WebAuthenticator).
2. O servidor faz o OAuth com o Google, cria/atualiza o usuário e emite:
   - **access token** (JWT, 60 min);
   - **refresh token** (aleatório, 60 dias, **rotativo**; no banco só o hash SHA-256).
3. Redireciona para `milacollect://#access_token=…&expires_in=…&refresh_token=…&refresh_expires_in=…&name=…&email=…&picture=…`.
4. O app renova com `POST /api/auth/refresh {"refreshToken":"…"}` → novo par. Reusar um refresh token já trocado
   encerra a sessão inteira (proteção contra roubo). `POST /api/auth/logout` encerra a sessão.

Sem as variáveis do Google ou do JWT, `/mobileauth/Google` responde 503 com mensagem em português.

## Endpoints desta fase (5.1)

| Método | Rota | Observação |
|---|---|---|
| GET | `/api/health` | **Não acessa o banco** (para o UptimeRobot não acordar o Neon). |
| GET | `/mobileauth/Google` | Login do app. Com `?code_challenge=` (APK 1.3+) volta só com um código de uso único (`milacollect://#code=...`). |
| POST | `/api/auth/troca` | Troca o código + `codeVerifier` (PKCE) pelos tokens. |
| GET | `/conta/entrar`, `/conta/sair` | Login do site (cookie). |
| POST | `/api/auth/refresh`, `/api/auth/logout` | Tokens do app. |
| GET | `/api/me` | Perfil (JWT ou cookie). |
| DELETE | `/api/me` | Exclui a conta, as pesquisas próprias, as respostas e a mídia no B2 (LGPD). |
| POST | `/api/sync` | Lote (até 50) de respostas de uma pesquisa, idempotente por `ResponseUid`; a mais recente (`updatedAt`) vence. Na 1ª vez leva o `.milacollect` em `definition` (vira a pesquisa da conta; se a mesma pesquisa é de outra conta, cria uma cópia separada). Devolve, por resposta, o status (`criada`/`atualizada`/`igual`/`outra_conta`/`erro`) e URLs pré-assinadas (PUT, 15 min) para a mídia que falta (até 100 MB por arquivo). |
| POST | `/api/sync/media/confirm` | `{responseUid, fileNames}`: confere no B2 e diz se a mídia da resposta está completa. |
| GET | `/api/sync/responses?formId=` | Últimas 500 respostas enviadas pela pessoa (conferência). |

## Pesquisas, equipe e link (5.2)

Papéis: **Dono** (tudo, inclusive equipe e link), **Editor** (publica versões, vê/exporta respostas, configura o link),
**Entrevistador** (baixa a pesquisa e sincroniza nela; vê só as próprias respostas). Quem não é da equipe e sincroniza a
pesquisa de outra pessoa ganha uma cópia na própria conta (regra da cópia). O `/api/sync` aceita `serverFormId`: a resposta
entra na pesquisa da equipe indicada.

| Método | Rota | Observação |
|---|---|---|
| GET | `/api/forms` | Pesquisas da conta e das equipes (papel, versão, nº de respostas). |
| GET | `/api/forms/public?busca=` | Públicas, sem login. |
| POST | `/api/forms/publish` | `{formId, serverFormId?, version, schemaVersion, title, definition}`. Dono/editor; versão menor que a do servidor = 409 `versao_antiga`; a mesma versão substitui o texto. |
| GET | `/api/forms/{id}`, `/api/forms/code/{codigo}` | Baixar (membro, ou pública pelo código). |
| GET/POST | `/api/forms/{id}/members`, `/api/forms/{id}/invites` | Equipe; convite com e-mail opcional, vale 7 dias. |
| DELETE | `/api/forms/{id}/members/{userId}` | Dono remove; qualquer um sai. O último dono não sai. |
| GET/POST | `/api/invites/{codigo}`, `/api/invites/{codigo}/accept` | Ver e aceitar convite. |
| POST | `/api/public/{slug}/responses` | Resposta do link, sem login. Limite de 30 envios por 10 min por IP, isca `website`, mínimo de 3 s na página. |
| POST | `/api/public/{slug}/responses/{uid}/media?name=` | Foto da resposta do link (JPEG/PNG até 15 MB, até 2 h depois). |
| GET | `/pesquisas/{id}/exportar?formato=xlsx\|csv&valores=codigos&de=&ate=&entrevistador=&origem=` | Planilha no formato do app (+ origem); mídia como link. |
| GET | `/midia/{uid}/{arquivo}` | Redireciona para o B2 (URL de leitura de 10 min) para quem pode ver a resposta. |

Link: ativar/desativar, encerrar no fim de um dia (horário de Rondônia), limite de respostas e mensagem final.
No navegador: todos os tipos menos áudio (aviso no lugar), foto por arquivo/câmera (reduzida para 1600 px), GPS opcional,
termo com "Li e concordo" (leitura completa em `/r/{slug}/termo` quando exigida), rascunho no próprio navegador.

Tabelas (migration `Inicial`): `Users`, `RefreshTokens`, `Forms`, `FormVersions` (o .milacollect completo em jsonb),
`FormMembers` (Dono/Editor/Entrevistador), `Invites`, `Responses` (**`ResponseUid` único**: reenviar não duplica),
`MediaFiles`, `PublicLinks` e `DataProtectionKeys`.

## Comandos

```powershell
cd server
dotnet tool restore
dotnet build
dotnet run --project src\MilaCollect.Web            # http://localhost:5215
dotnet ef migrations add NomeDaMudanca -p src\MilaCollect.Api -s src\MilaCollect.Api -o Data\Migrations
docker build -t milacollect .                       # a partir de server\
docker run -p 8080:8080 -e PORT=8080 milacollect
```

Hospedagem planejada: Render (Docker, Virgínia) + Neon (us-east-1) + Backblaze B2 (US East) + UptimeRobot em `/api/health`.

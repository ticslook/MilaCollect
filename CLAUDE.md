# MilaCollect

App **.NET MAUI (.NET 10)** para coleta de dados de pesquisa em campo, **offline-first**. Foco principal: Android.
Público: entrevistadores aplicando questionários (ex.: "Rastreabilidade do Cacau", São Felipe D'Oeste/RO).
Toda a interface e as mensagens são em **português (pt-BR)**. A Mileni é quem avalia o app e dá sugestões.

## Visão do produto (decisões tomadas)

- **O app abre direto na tela inicial e funciona sem login** (modo "Visitante"). Não existe mais login local.
- **Login opcional com conta Google**, pelo menu/atalho "Entrar". Com login, o cabeçalho mostra foto, "Olá, <primeiro nome>" e o e-mail; sem login, só "Bem-vindo(a)!".
  O login pede `prompt=select_account` ao Google: depois de "Sair", "Entrar" deixa escolher outra conta.
- **Backend: API própria em ASP.NET Core** (escolha do usuário; nada de Supabase/Firebase).
  - Ainda **não existe**. Sugestão: pasta irmã `D:\Desenvolvimento\Android\MilaCollect.Api`.
    **Nunca dentro desta pasta**: o projeto MAUI compila todo `.cs` abaixo dela.
- **Site para criar pesquisas**, possivelmente em Blazor. As pesquisas podem ser **públicas** (busca sem login) ou **privadas**.
- **Pesquisas são criadas no app e no site.** No site: `/pesquisas/nova` (criar ou importar .milacollect) e o editor
  `/pesquisas/{id}/editar` (Blazor interativo só nessa página; rascunho em `Form.DraftJson`, salvo sozinho; "Publicar"
  valida com o `FormValidator` e cria a versão 1 ou a seguinte; o app só lista pesquisas publicadas). No app: editor completo (aba Pesquisas → "Nova" → "Criar no aparelho").
  "Nova" também tem "Importar de arquivo" (.milacollect ou .milabackup) e "Baixar do servidor" (minhas e das equipes,
  por código, convite ou públicas; `ServerFormsService` + `Views/MainPage.Server.cs`). Menu → "Aceitar convite de equipe".
  Menu da pesquisa → "Publicar no servidor" (grava ServerId/PublishedVersion; a mesma versão substitui o texto).
  Baixada: Origin = Downloaded, editável só para dono/editor; versão maior no servidor = atualiza no lugar.
- **Pesquisa embutida (1.5.1+)**: só a "Pesquisa de exemplo" (`Resources/Raw/forms/exemplo-milacollect.milacollect`, id
  `exemplo-milacollect`, 9 perguntas genéricas). A da UNIR (pesquisa da Mileni) saiu do app: quem já tinha continua com ela e
  as respostas; na abertura ela vira "Importada" (`FormRepository.FormerEmbeddedIds`). Nada da UNIR em conteúdo novo público.
- **Título da pesquisa (1.5.3+)**: até 110 caracteres (`FormValidator.MaxTitleLength`/`TitleProblem`), com contador "N/110" e
  placeholder "Nova pesquisa" (o campo começa vazio) no app e no site. Vale para salvar no app e publicar (app e site); pesquisas
  antigas com título maior continuam abrindo e sendo aplicadas (não entra no `Validate`).
- **Pesquisa importada ou baixada não é editável**: só aplicar ou "Duplicar para editar" (cópia com novo id GUID).
  A embutida também não é editável; pode duplicar.
- **Regra de versão**: com respostas na versão atual, mudanças de texto são livres; mudanças de estrutura
  (excluir pergunta, trocar tipo, alterar/excluir opção, trocar código da variável, mudar pontos da escala)
  incrementam `Version` e o editor avisa antes. Cada resposta guarda `FormVersion`.
- **Exportação**: XLSX (padrão; abas Respostas, Dicionário e Sobre) ou CSV (UTF-8 com BOM, `;`, mais `_dicionario.csv`).
  Valores como rótulos (padrão) ou códigos. Múltipla escolha: uma coluna por opção `codigo__valor` com 1/0.
  Pergunta oculta ou não respondida = vazio. Rascunhos só se o usuário pedir.
  Grades: múltipla escolha `{id}__{linha}` (rótulo/código); caixas `{id}__{linha}__{coluna}` com 1/0.
  Dicionário com coluna "regras" (validações, unidade, limites de mídia).
  Mídia: "Incluir fotos e áudios" gera um .zip (planilha + `fotos/` + `audios/`) e as células trazem o caminho relativo
  (`fotos/r12_q3_1.jpg`); sem a opção, só o nome do arquivo. Foto: `{id}` (ou `{id}_1..N` se aceita várias).
  Áudio: `{id}` + `{id}_duracao_s`; áudio da resposta: `{id}_audio` + `{id}_audio_duracao_s`.
  GPS: `{id}_lat`, `{id}_lon`, `{id}_precisao_m`, `{id}_capturado_em` (CSV com ponto decimal).
  Entrevista: `loc_entrevista_*` e `audio_entrevista` (+ `_duracao_s`), logo depois das colunas fixas.
  Cabeçalho da aba Respostas em duas cores (`XlsxHeaderColors`, no Shared, depois do MiniExcel): colunas da coleta
  (fixas + loc/áudio da entrevista; `ExportCore.CollectionColumnCount`) em cinza-azulado, respostas em verde claro;
  Dicionário com as colunas fixas no topo e a coluna "grupo" (Coleta/Resposta); aba Sobre explica as cores.
  Colunas fixas: id_resposta, coletado_em, entrevistador, **aparelho** (nome do aparelho que coletou), status
  (finalizada / em andamento / recusou participar), versao_questionario.
  Termo: `{id}` = Concordou/Não concordou e `{id}_em` = data/hora do aceite. Recusas ficam fora das "finalizadas".
  Listas com mais de 50 opções: o Dicionário só resume ("N opções…") e a lista completa vai para a aba **Listas**
  (XLSX) ou `_listas.csv` (colunas pergunta, codigo, rotulo, codigo_mae, rotulo_mae).
- **Transferir respostas entre aparelhos (.milabackup)**: menu da pesquisa → "Transferir para outro aparelho"
  (Compartilhar ou Salvar no aparelho). É um .zip com `manifest.json` (formato `milacollect-backup`, versao 1, aparelho,
  contagens), `questionario.milacollect`, `responses.json` (todas: finalizadas, em andamento e recusas, com ResponseUid,
  DeviceId/DeviceName, FormVersion, datas) e `media/{uid}/arquivo`. Importar (Nova → Importar de arquivo, ou "Abrir com";
  o tipo é reconhecido pelo conteúdo: começa com "PK" = backup) mostra prévia ("N respostas (…), fotos, áudios;
  X novas, Y atualizadas, Z iguais"). Identifica pelo `ResponseUid` (não duplica); se difere, vence o `UpdatedAt` mais
  recente (a local mais nova é mantida). Mídia renomeada para o id local (`r4_` → `r7_`) e referências reescritas.
  Pesquisa inexistente é criada como Importada; se existe em outra versão, fica como está (cada resposta guarda a sua).
- **App e atualização (1.5.0+)**: `ApplicationId` = `com.milacollect.app` (até a 1.4.0 era `com.companyname.milacollect`,
  assinado com a chave de debug; a 1.5.0 entra ao lado do antigo). `AppUpdater` + `Views/UpdatePage.cs`: 1x/dia ao abrir com
  internet (3 s), `GET /api/app/latest` (variáveis `Site__ApkVersao`, `Site__ApkVersionCode`, `Site__ApkUrl`, `Site__ApkTamanho`,
  `Site__ApkNotas`, `Site__ApkMinimoObrigatorio`), baixa o APK no cache, confere pacote/versionCode/assinatura e abre o instalador
  (FileProvider da MAUI; Android 8+ pede "instalar desta fonte"). Menu → Sobre → "Procurar atualização". Nunca no meio de entrevista.
- **Aparelho**: `DeviceIdentity` = id estável (Preferences `device_id`) e nome (padrão fabricante + modelo;
  Menu → Configurações → "Nome deste aparelho"). Respostas antigas ganham ResponseUid na 1ª abertura.
- **Mídia** (fotos/áudios) fica em `AppDataDirectory/media/{idResposta}/`, nomes `r12_q3_1.jpg`, `r12_q7.m4a`,
  `r12_entrevista.m4a`. Nomes nunca são reaproveitados: o que a resposta deixou de usar é apagado ao finalizar/sair
  (`MediaService.CleanupUnreferenced`); na edição de resposta finalizada, "Descartar" mantém os arquivos originais.
  Excluir resposta (ou a pesquisa) apaga a pasta. "Sobre o MilaCollect" mostra o espaço usado.

## Arquivo de questionário (.milacollect)

JSON (camelCase, indentado) com cabeçalho em português e o `FormDefinition` em `formulario`:

```json
{ "formato": "milacollect-form", "versaoEsquema": 2, "id": "...", "versao": 1, "autor": "...",
  "criadoEm": "...", "exportadoEm": "...", "formulario": { "id": "...", "title": "...", "blocks": [ ... ] } }
```

- `versaoEsquema` atual = 2 (`FormDefinition.CurrentSchemaVersion`); arquivos v1 continuam sendo lidos.
- `type` como texto: `SingleChoice`, `MultiChoice`, `Text`, `Number`, `Likert`, `Date`, `YesNo`, `Paragraph`, `Dropdown`,
  `Time`, `Rating`, `ChoiceGrid`, `CheckboxGrid`, `Photo`, `Audio`, `Location` (números também são aceitos; novos tipos sempre no fim do enum).
- "Outro" embutido (escolha única/caixas): `allowOther`, `otherLabel`, `otherValue`, `otherCode` (coluna do texto, padrão `{id}_outro`).
- Escala: `likertStart` (0 ou 1), `likertPoints` (2..10). Classificação: `ratingMax` (3..10), `ratingIcon` (`estrela`/`coracao`/`joinha`).
  Grades: `rows` = linhas, `options` = colunas. Número: `unit`.
- `validation`: `textFormat` (`email`/`telefone`), `maxLength`, `min`, `max`, `decimals`, `minSelected`, `maxSelected`,
  `minDate`/`maxDate` (yyyy-MM-dd). `Question.ValidateAnswer` dá o motivo em pt-BR; o Próximo fica desativado.
- Mídia: `maxPhotos` (padrão 1), `allowGallery`, `desiredAccuracyMeters`, `maxAudioMinutes` (padrão 5), `recordAudio`
  ("Gravar áudio da resposta" em qualquer pergunta que não seja de mídia). No formulário: `recordLocation`,
  `recordInterviewAudio`, `interviewAudioMaxMinutes` (padrão 60).
- Formato das respostas (`AnswersJson`): grade `linha=col1,col2;linha2=col`; foto `a.jpg;b.jpg`; áudio `arquivo|segundos`;
  GPS `lat|lon|precisão|yyyy-MM-ddTHH:mm:ss` (ponto decimal); áudio da resposta na chave `{id}__audio`;
  entrevista nas chaves `_loc_entrevista` e `_audio_entrevista` (chaves com "_" não contam como resposta). Ver `MediaValue`.
- Termo de consentimento (`type` `Consent`): `consentText` (formatação simples: `#` títulos, `**negrito**`, `*itálico*`,
  listas `-` e `1.`), `requireFullRead` (o "Li e concordo" só libera após rolar até o fim, na tela `ConsentReaderPage`),
  `consentRefusal` (vazio/"encerrar" = "Não concordo em participar" salva a resposta como recusa; "continuar").
  Resposta `sim`/`nao` + data/hora em `{id}__em`. A gravação da entrevista só começa depois do aceite.
- Lista suspensa: busca automática com 15+ opções (`Question.SearchThreshold`; ignora acentos e maiúsculas) via
  `Sheets.PickAsync` (CollectionView virtualizada). Encadeada: `listParentId` (lista suspensa anterior) e `parent` em cada
  opção (= value da opção mãe); `Question.OptionsFor(respostas)` filtra; mudar a mãe apaga a filha (vários níveis).
  Editor: "Colar opções" (uma por linha; encadeada `mãe;item` ou tabulação), "Importar CSV/XLSX" (`ListSources`) e
  "Estados e municípios (IBGE)": transforma a pergunta em `q{n}_uf` (27 UFs) e cria `q{n+1}_municipio` (5.571), value =
  código IBGE. Dados embutidos em `Resources/Raw/lists/ibge_municipios.json` (API de localidades do IBGE, 12/12/2026).
- Campos opcionais: `note`, `likertPoints`/`likertMinLabel`/`likertMaxLabel`, `dependsOnQuestionId` + `dependsOnEquals`/`dependsOnNotEquals`,
  `isFollowUp` (subitem, ex. "Outros, especificar": sem número próprio) e, no formulário, `showNumbers` (numeração automática
  contínua "1.", "2."… só das perguntas que não são subitens; também vira a coluna "nº" do Dicionário).
- Pesquisa embutida: se o arquivo em Resources/Raw/forms tiver `versao` maior que a gravada no banco, o app atualiza
  no lugar ao abrir (mesmo id; respostas mantidas). Para mudar a embutida, suba a versão do arquivo.
- `versaoEsquema` maior que `FormDefinition.CurrentSchemaVersion` é recusado com mensagem para atualizar o app.
- Importar: prévia (título, autor, versão, blocos, perguntas). Se o id já existe: "Atualizar para versão N"/"Substituir" ou "Manter as duas" (a cópia ganha novo id).

## Estrutura

```
App.xaml(.cs)        Força tema claro; restaura a sessão (AuthService.RestoreAsync)
AppShell.xaml(.cs)   Início = Views/MainPage; rotas: FormListPage, FormIntroPage, FormRunnerPage, ResponsesListPage,
                     ExportPage, ImportPreviewPage, FormEditorPage, QuestionEditorPage
MauiProgram.cs       UseMauiCommunityToolkit (FileSaver)
Models/
  FormModels.cs      FormDefinition (SchemaVersion, Version, Author, CreatedAt) → FormBlock → Question
                     Tipos: SingleChoice, MultiChoice, Text, Number, Likert, Date (yyyy-MM-dd), YesNo (sim/nao).
                     Novos tipos sempre no FIM do enum. Likert configurável (LikertPoints, padrão 5; rótulos min/max).
                     Lógica de pulo: Question.IsVisible(respostas). DependsOnEquals (em múltipla escolha = "marcou")
                     e DependsOnNotEquals. Helpers: ValueOptions(), LabelFor(), AllQuestions(), Clone()
  FormModels.cs (+)  QuestionValidation; MediaValue (formatos de foto/áudio/GPS e ReferencedFiles)
  FormJson.cs        Opções JSON (camelCase, enum como texto) + Slug (códigos e nomes de arquivo sem acento,
                     cortados em limite de palavra)
  LocalForm.cs       Tabela SQLite das pesquisas: DefinitionJson, Version, Origin (Embedded/Local/Imported/Downloaded),
                     IsEditable, AuthorName, ServerId/PublishedVersion/Visibility (futuro), IsArchived
  FormListItem.cs    Dados do cartão de pesquisa (selo de origem, versão, nº de respostas)
  SavedResponse.cs   Tabela SQLite. AnswersJson (Dictionary<string,string>; multi-escolha separada por ';'),
                     SyncedAt, IsDraft, DraftBlockIndex, UpdatedAt, FormVersion (0 = registro antigo = versão 1),
                     Refused (recusou o termo), ResponseUid (UUID), DeviceId, DeviceName
  ResponseListItem.cs  Dados para exibir na lista; ResponseListItem.From(SavedResponse) (sem pesquisa = "Pesquisa removida")
  ResponseGroup.cs   Grupo da aba Respostas (uma pesquisa, contadores, recolhível)
Services/
  DatabaseService.cs SQLite (milacollect.db3 em AppDataDirectory), instância única; tabelas SavedResponse e LocalForm
  BackupService.cs   .milabackup: CreateAsync, ReadAsync (prévia + comparação por ResponseUid), ImportAsync
  DeviceIdentity.cs  Id estável e nome amigável do aparelho
  ListSources.cs     Colar/importar opções (texto, CSV, XLSX), casamento com a lista mãe; IBGE (LoadIbgeAsync)
  FormRepository.cs  Pesquisas com cache em memória (EnsureLoadedAsync antes dos métodos síncronos). Na 1ª execução
                     grava as embutidas de Resources/Raw/forms/*.milacollect (UNIR). RetiredFormIds: pesquisas
                     retiradas (a antiga "cacau-rastreabilidade") são apagadas com as respostas uma vez, com cópia
                     em AppDataDirectory/backup. Criar, salvar,
                     duplicar, excluir (embutida é só arquivada). PreviewDefinition = pré-visualização do editor
  FormValidator.cs   (em server\src\MilaCollect.Shared\Forms, junto com FormFileCodec: Serialize/Parse do .milacollect;
                     usados pelo app e pelo site) Validate (pronta para aplicar?) e StructuralChanges (regra de versão)
  FormFileService.cs Ler/gravar .milacollect, compartilhar (Share); IncomingFiles = arquivo vindo do "Abrir com"
  ExportService.cs   XLSX (MiniExcel, API legada MiniExcelLibs.MiniExcel.SaveAs com várias abas) e CSV
  MediaService.cs    Pastas media/{id}, nomes livres, foto reduzida (1600 px, JPEG 85, gira pelo EXIF), limpeza, espaço usado
  AudioService.cs    AudioRecorder (MediaRecorder AAC .m4a 64 kbps mono; pausar exige Android 7+), AudioPlayer,
                     AudioFiles (duração; Concatenate junta trechos com MediaExtractor/MediaMuxer, sem recodificar)
  LocationCapture.cs GPS (Geolocation Best, 30 s, sem internet); precisão pior que a desejada → "Tentar de novo"/"Usar assim"
  DevicePermissions  Câmera, localização, microfone, notificações: pede no 1º uso; negado → "Abrir configurações"
  AuthService.cs     Sessão Google em SecureStorage (access + refresh token, expirações, nome, e-mail, foto) + SessionChanged.
                     GetAccessTokenAsync renova por POST /api/auth/refresh; SendAsync repete uma vez após 401;
                     SignOutAsync chama /api/auth/logout. Sem internet a sessão continua (vale o refresh token)
  SyncService.cs     RunAsync(only:) sincroniza só uma resposta ou uma pesquisa (Views/SyncUi.cs: login e mensagens;
                     botão no grupo da aba Respostas, no menu da pesquisa e em cada resposta da ResponsesListPage).
                     Sincronização: respostas finalizadas e recusas com SyncedAt nulo, por pesquisa, lotes de 20 em POST /api/sync
                     (1º lote leva o .milacollect; manda ServerFormId quando a pesquisa veio/foi para o servidor). Mídia por PUT nas URLs pré-assinadas do B2 + /api/sync/media/confirm;
                     só marca "Sincronizada" com toda a mídia confirmada e se a resposta não foi editada no meio
                     (MarkSyncedAsync com UpdatedAt). Acorda o servidor antes (/api/health, aviso após 4 s). Automática ao
                     abrir com Wi-Fi e login (Configurações → "Sincronizar sozinho no Wi-Fi", padrão ligado)
  ServerFormsService Publicar/listar/baixar pesquisas e aceitar convite (/api/forms, /api/invites; enums como texto)
  ApiConfig.cs       BaseUrl = https://milacollect.com (Render; servidor em server\; o APK 1.1 ainda usa milacollect.ticslook.com), CallbackScheme = "milacollect"
Views/
  MainPage           Cabeçalho + 4 abas (Início, Pesquisas, Respostas, Menu) com barra inferior flutuante.
                     Respostas agrupadas por pesquisa (grupos recolhíveis, "Ver todas" e "Exportar").
                     Cartão de pesquisa com menu (três pontos): Aplicar, Editar/Duplicar para editar, Duplicar,
                     Compartilhar questionário, Exportar respostas, Transferir para outro aparelho, Excluir
  FormActions.cs     Menu do cartão, transferência (.milabackup) e importação pelo FilePicker (OpenImportFileAsync
                     escolhe ImportPreviewPage ou BackupImportPage pelo conteúdo)
  BackupImportPage.cs Prévia e importação do .milabackup (página em C#, query "path")
  FormIntroPage      Descrição, selo de origem, versão; valida antes de aplicar; "Continuar em andamento"
  FormRunnerPage     Aplica o questionário bloco a bloco, com rascunho automático. Sim/Não e Likert como botões;
                     Data com DatePicker (nullable no MAUI 10). formId=__preview__ = modo teste (não salva; mídia em media/teste)
                     .Media.cs: foto (miniaturas, Refazer/Remover), GPS (Atualizar localização + Latitude/Longitude/Precisão),
                     áudio (Gravar/Pausar/Parar, Ouvir/Regravar/Remover) e a barra da entrevista (local + gravação inteira).
                     Só uma gravação por vez. Ao sair/finalizar/trocar de bloco, a gravação em andamento é parada e salva;
                     "Continuar" a gravação da entrevista grava outro trecho e junta no mesmo arquivo.
                     .Consent.cs: termo (Ler o termo completo, Li e concordo, Não concordo em participar)
  ConsentReaderPage  Termo em tela cheia (MarkdownLite.cs); avisa quando a leitura chegou ao fim
  Sheets.cs          Folhas inferiores e diálogos próprios (ChooseAsync com grupos/ícones, ConfirmAsync, AlertAsync, PromptAsync,
                     PromptMultilineAsync, PickAsync = lista com busca virtualizada). Fechar uma folha esconde o teclado
  QuestionTypeCatalog Tipos do editor agrupados (Texto, Escolha, Escala, Grade, Data e hora, Campo, Mídia e localização)
  FormEditorPage     Título, descrição, blocos e perguntas (menus de ações). Cópia de trabalho com rascunho do
                     editor em AppDataDirectory/editor/{id}.json; "Salvar" valida e aplica a regra de versão.
                     Blocos recolhíveis; "Expandir todos"/"Recolher todos" acompanha o estado dos blocos
  QuestionEditorPage Texto, tipo, obrigatória, observação, código (q{n}_slug, único), opções, escala, condição.
                     Recebe a pergunta por QuestionEditorSession.Current (Extra = perguntas criadas junto, ex. município).
                     .Lists.cs: ferramentas de lista (colar, importar, IBGE, lista mãe, lista grande resumida com busca);
                     .Consent.cs: painel do termo
  ExportPage         Formato, rótulos/códigos, incluir rascunhos; "Salvar no aparelho" (FileSaver) e "Compartilhar"
  ImportPreviewPage  Prévia do .milacollect antes de gravar (query "path" = arquivo copiado para o cache)
  ResponsesListPage  Respostas de uma pesquisa (editar/excluir) + "Exportar" na barra
  FormListPage       Lista antiga de pesquisas (substituída pela aba Pesquisas; rota mantida)
  Layouts.cs         CenterContent: limita a largura do conteúdo em tablets (760)
Platforms/Android/
  InterviewRecordingService.cs         Serviço em primeiro plano (tipo microphone) com notificação "Gravação em andamento"
  WebAuthenticatorCallbackActivity.cs  Recebe o retorno milacollect:// do login
  AndroidManifest.xml                  <queries> CustomTabs (WebAuthenticator) e IMAGE_CAPTURE (MediaPicker); permissões CAMERA,
                                       localização, RECORD_AUDIO, FOREGROUND_SERVICE(_MICROPHONE), POST_NOTIFICATIONS
  MainActivity.cs                      LaunchMode SingleTask + IntentFilters VIEW/SEND (octet-stream, json, zip,
                                       *.milacollect, *.milabackup): copia o arquivo para o cache e chama
                                       IncomingFiles.Enqueue → FormActions.OpenImportFileAsync
Resources/Raw/forms/ Questionários embutidos (.milacollect)
Resources/Raw/lists/ ibge_municipios.json (UFs e municípios: [id, sigla, nome] e [id7, nome, idUF])
Resources/Styles/
  Colors.xaml  Paleta     Styles.xaml  Estilos nomeados no fim do arquivo     Icons.cs  Ícones vetoriais
```

Pacotes: MiniExcel 2.0.1 e CommunityToolkit.Maui 16.0.0 (a 17.x já exige .NET 11).

## Login Google (o que a API precisa implementar)

O app usa `WebAuthenticator`:
1. Abre `{BaseUrl}/mobileauth/Google`.
2. A API faz o OAuth com o Google e emite um **token próprio**.
3. A API redireciona para
   `milacollect://#access_token=...&expires_in=...&name=...&email=...&picture=...`
   (`picture` = URL da foto do perfil Google; os valores vêm codificados para URL).

## Design (padrão a seguir)

- Estilo minimalista inspirado em app de banco: cabeçalho verde, corpo claro com cantos superiores arredondados, cartões brancos, **barra inferior flutuante** em que a pílula da aba ativa **desliza** e a aba entra com animação.
- **Paleta** (`Colors.xaml`):
  - `Green950` #051F20
  - `Green900` #0B2B26
  - `Green800` #163832: cabeçalho, barras e status bar
  - `Green700` #235347: botão principal e ícones
  - `Green300` #8EB69B
  - `Green100` #DAF1DE: pílula ativa e botões suaves
  - `Surface` #F3F8F4: fundo das telas
  - `TextDark`, `TextMuted`, `CardStroke`
  - `StatusSynced`, `StatusPending`, `StatusDraft`
  - As chaves antigas (`Primary`, `Secondary`, `Cream`…) foram remapeadas para a paleta.
- **Estilos**:
  - Cartões: `Card`, `Tile`, `MenuItem`, `IconBadge`
  - Ícones: `Icon`, `Chevron`
  - Botões: `PrimaryButton`, `SoftButton`, `PillButton`, `IconButton` (Border 44x44 com Path)
  - Textos: `PageTitle`, `SectionTitle`, `CardTitle`, `Muted`, `TileLabel`, `NavLabel`, `FieldLabel`
  - Selos: `Chip` + `ChipLabel`
- **Ícones**: `Path` com `Data="{x:Static icons:Icons.Nome}"`, sem emojis.
- Só tema claro (`UserAppTheme = Light`).
- **Cuidado**: `BoxView` com cor translúcida desenha PRETO no Android; use `Border`/`ContentView`.
  Botão destrutivo: estilo `DangerButton` (o `PrimaryButton` tem VisualStateManager que sobrepõe a cor).

## Rascunhos (comportamento atual)

- **Salvamento automático**: no `FormRunnerPage`, as respostas são salvas como rascunho (`IsDraft = true`) cerca de 600 ms após cada alteração, ao trocar de bloco e quando o app vai para segundo plano.
- **Ao sair pelo voltar**: o app avisa que as respostas ficam salvas e pergunta "Sair" ou "Continuar preenchendo".
- **No Início**: a seção "Continue de onde parou" retoma o rascunho no bloco salvo.
- **Rascunhos ficam fora** da contagem de coletadas e da sincronização.
- **Botão Próximo/Finalizar**: fica desativado enquanto houver pergunta obrigatória visível do bloco sem resposta
  (texto só com espaços não conta); um aviso discreto mostra "Faltam N respostas obrigatórias". "Voltar" sempre ativo.
- **Editar uma resposta finalizada**: não salva sozinho. "Salvar alterações" só fica ativo se as respostas forem diferentes
  das salvas (mudar e voltar ao original = sem alteração). Ao sair com alteração real, avisa "Descartar alterações?".
- **Descartar um rascunho**: pelo "Excluir" na `ResponsesListPage`.

## Pendências / próximos passos

1. Retorno da Mileni sobre o APK com editor estilo Forms, tipos novos, validações, foto, GPS e áudio
   (fases 1 a 4 do editor/mídia feitas em 12/12/2026). Testar em aparelho real: câmera de verdade, precisão do GPS
   em campo, gravação longa com a tela apagada e a notificação.
   Sugestões da Mileni (12/12/2026) feitas: blocos expansíveis, termo de consentimento, lista com busca/encadeada/IBGE,
   transferência .milabackup. Testar em aparelho real: "Abrir com" de um .milabackup recebido pelo WhatsApp/Drive e
   importação de opções de um CSV/XLSX de verdade. Fora por ora: importar respostas de planilha XLSX e responder por link.
2. Servidor (server\README.md): login, sincronização, pesquisas/equipe/convites, painel no site (respostas, filtros,
   exportação, compartilhar com QR code) e responder pelo link `/r/{slug}` feitos. Falta testar fotos/áudios no B2 de verdade.
3. App: publicar, baixar (lista, código, públicas), convite e sincronizar na pesquisa da equipe (`ServerFormId`) feitos.
4. Site: editor de pesquisas feito (18/12/2026). Falta testar com a Mileni; os prints do início (`inicio-*`) são antigos.
5. Ajustes menores:
   - RadioButtons do questionário ainda na cor padrão (cinza);
   - no emulador em inglês o teclado numérico não aceita vírgula (em aparelho pt-BR aceita; a exportação lê 7,5 e 7.5).

## Comandos úteis (Windows / PowerShell)

O `git` não está no PATH. Emulador via adb em `C:\Program Files (x86)\Android\android-sdk\platform-tools\adb.exe`.

```powershell
# Compilar (se o Visual Studio estiver travando obj\Debug, use pastas próprias:
#   "-p:IntermediateOutputPath=obj\DebugCli\" "-p:OutputPath=bin\DebugCli\"; no Release NÃO mude o obj, os RIDs colidem)
dotnet build -f net10.0-android

# Compilar e rodar no emulador/aparelho conectado
dotnet build -t:Run -f net10.0-android

# APK (Release) assinado com a chave definitiva (D:\Desenvolvimento\Android\MilaCollect-chave, fora do repo;
#   ver o LEIA-ME de lá). A senha vai só na variável do terminal; sem ela o Release para de propósito.
#   Teste local sem a chave: -p:AssinaturaTeste=true (NUNCA publicar esse APK)
$env:MILACOLLECT_KEYSTORE_PASS = (Get-Content 'D:\Desenvolvimento\Android\MilaCollect-chave\senha.txt' -Raw).Trim()
dotnet publish -f net10.0-android -c Release -p:AndroidPackageFormat=apk
# Saída: bin\Release\net10.0-android\publish\com.milacollect.app-Signed.apk
# Cópia com nome amigável: MilaCollect-preview.apk (mesma pasta)
```

Captura de tela do emulador: `adb shell screencap -p /sdcard/x.png` e depois `adb pull` (não use `exec-out` com `>` no PowerShell: corrompe o binário).

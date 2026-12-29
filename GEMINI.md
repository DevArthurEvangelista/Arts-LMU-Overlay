# GEMINI.md — Contexto Completo do Sistema (`Arts LMU OVERLAY`)

> **Finalidade deste arquivo:** servir como mapa técnico e funcional definitivo do projeto **Arts LMU OVERLAY** (de **Arthur Gabriel Evangelista Santos**) para que qualquer conversa ou agente de IA compreenda imediatamente **todas as funcionalidades, arquitetura, fluxos de dados, telas, regras de negócio, restrições e convenções** sem precisar adivinhar ou redescobrir o projeto do zero.

---

## 1. Visão Geral e Regras Fundamentais

- **Aplicativo:** `Arts LMU OVERLAY` (`v0.14.0`, `AssemblyName = LMUOverlay`, `RootNamespace = Arthur.LmuOverlay`).
- **Objetivo:** overlay local, 100% offline, sem login, para **Le Mans Ultimate (LMU)** em Treino, Classificação e Corrida — reunindo telemetria ao vivo, estratégia de corrida (Combustível + Energia Virtual + Pneus), Delta 1:1, Assistente de Ponto de Frenagem (BPA), Coach IA + Spotter 3D com voz neural em português, Chat por Voz com tradução offline, Treino por Trecho offline (Sector) e Análise de Voltas com Replay Pro.
- **Idioma das respostas ao usuário:** sempre **Português do Brasil (pt-BR)**, claro e objetivo.
- **Stack técnico:**
  - **C# 5 (`<LangVersion>5</LangVersion>`)** sobre **.NET Framework 4.8**, alvo **Windows x64** (`LMUOverlay.csproj`).
  - **Interface e Overlays:** Windows Forms + GDI+ custom-drawn (`UpdateLayeredWindow` com superfície DIB 32-bit `PArgb` persistente por painel — zero alocação de bitmap por frame).
  - **Áudio:** `NAudio 2.2.1` (NuGet), síntese de bipes/tons BPA em PCM 16-bit, **Piper TTS** neural offline (voz pt-BR) e **whisper.cpp** (`whisper-cli.exe`) para ditado/tradução no chat.
- **Restrições obrigatórias de sintaxe C# 5:**
  - **NUNCA** usar recursos de C# 6+: interpolação de string (`$""`), null-conditional (`?.`), `out var`, `nameof(...)`, `??=`, expression-bodied members (`=>` em métodos/propriedades), pattern matching (`is int x`), tuplas `(a, b)`, `using var`.
- **Regras de segurança de dados e Git:**
  - Sempre preservar configurações, layouts, posições e bases já salvas do usuário (`%LOCALAPPDATA%\ArthurLMUOverlay\`).
  - **Nunca commitar** no Git a menos que o usuário peça explicitamente.
  - **Nunca versionar** `bin/`, `obj/`, `Whisper/` (modelos `.bin` > 100 MB), `BaseFrenagem/` (tempos pessoais), instaladores `.exe`/`.msi`, diagnósticos ou voltas gravadas do usuário.
  - **Empacotamento oficial:** instalador nativo Windows Installer per-user via WiX v5 (`installer/ArtsLmuOverlay.wxs` -> `Instalar-Arts-LMU-Overlay-0.14.0.msi`, ~14 MB, contendo `LMUOverlay.exe`, todas as DLLs `NAudio*.dll` + `Microsoft.Win32.Registry.dll` + `System.Security.*.dll`, `SectorRuntime-1.0.0.zip`, `Whisper\whisper-cli.exe` + DLLs sem `.bin`).
  - **Spotter no Qualy e FCY:** em sessões de Qualificação (`Session 5..8`), silencia avisos laterais, bandeira azul e acidentes (carros-fantasma do LMU), mantendo Track Limits e Danos; Full Course Yellow (`Phase == 6`) mantém avisos de FCY e danos ativos.
  - **Assistente de Frenagem (`BrakingDesign.cs`):** exibe porcentagem (`XX%`) centralizada dentro do círculo (pico esperado no `Prepare`, pressão-alvo viva no `BrakeNow`, e `"REC"` discreto enquanto aguarda a 1ª volta limpa).
  - **Nunca confundir** testes automatizados com validação real dentro do LMU com hardware físico.

---

## 2. Fontes de Dados e Arquitetura em Tempo Real

O sistema lê dados do LMU usando **múltiplas camadas assíncronas**, mantendo a thread de UI e o desenho dos overlays sempre livres de bloqueio:

1. **Memória Compartilhada Nativa (`LMU_Data`) — ~125 Hz (`src/Core.cs`, `src/Layout.Generated.cs`, `src/TelemetryPump.cs`):**
   - `NativeReader` abre `MemoryMappedFile.OpenExisting("LMU_Data")` somente quando o processo `Le Mans Ultimate` está ativo, fazendo leitura atômica dupla verificando `EventScoring` e `EventTelemetry` (até 3 tentativas) para descartar pacotes rasgados.
   - Campos principais lidos:
     - **Pedais e Motor:** `mUnfilteredThrottle`, `mUnfilteredBrake`, `mUnfilteredSteering`/`mFilteredSteering`, `mEngineRPM`, `mEngineMaxRPM`, `mGear`, `mMaxGears`, `mSpeedLimiter` (somente chave real do limitador, nunca `mSpeedLimiterActive`), `mABSActive`, `mTCActive`, `mLocalVel`, `mLocalAccel`, `mPhysicalSteeringWheelRange`, `mVisualSteeringWheelRange`.
     - **Combustível e Energia Virtual (WEC):** `mFuel`, `mFuelCapacity`, **`mVirtualEnergy`** (offset `776`, float normalizado `0..1`), **`mStateOfCharge`** (offset `772`, float `0..100%`).
     - **Pneus e Rodas (4 rodas — DE/DD/TE/TD):** temperatura (interna/central/externa + ideal), pressão, desgaste (`mWear`), rotação (`mRotation`), raio estático (`mStaticUndeflectedRadius`), deflexão vertical, tipo de superfície (`mSurfaceType` — detecção de zebra/grama), furo (`mFlat`), roda solta (`mDetached`), compostos dianteiro/traseiro.
     - **Scoring e Sessão:** lista completa de pilotos (`Drivers`), posição geral e na classe, voltas, última/melhor/setores, `LapDistance`, `WorldX/Y/Z`, `TrackLength`, `TrackName`, `Session`, `GamePhase`, `InRealtime`, `mRaining`, `mAvgPathWetness`, bandeiras amarelas por setor, `TrackLimitsSteps`, `CountLapFlag` (volta válida/inválida/saída), `InPits`/`InGarage`, `FinishStatus`.
   - **Detecção de travamento de rodas (frente/trás):** calculada por comparação de velocidade angular da roda vs velocidade longitudinal do carro, distinguindo travamento real em asfalto vs salto em zebra (`FrontLockOnKerb`).
   - `TelemetryPump` executa em thread própria, alimenta `InputHistory` (janela de 10 s), `RaceWidgets`, `DeltaTracker`, `BrakingTracker`, `SpotterTracker`, `CoachTracker` e `LearningPump` (`25 Hz`), publicando snapshots imutáveis (`Frame`) para a UI.

2. **APIs Locais do LMU (`127.0.0.1:6397`) em Workers Dedicados:**
   - **Punições e Compostos via WebSocket (`src/Penalties.cs`):** conecta ao tópico `LiveStandings` do LMU para exibir `DT` (Drive Through), `SG` (Stop & Go), `T` (tempo) e compostos dos adversários.
   - **Danos de Veículo (`src/VehicleDamage.cs`):** consulta periódica em background retornando dano geral de aerodinâmica (`vehicleDamage`, `0..1`) e dano de suspensão por roda (`suspensionDamage[4]`). Só roda quando o card Pneus/Danos está ligado.
   - **Nacionalidades / Bandeiras (`src/Nationalities.cs`, `src/CountryCodes.Generated.cs`):** consulta `http://127.0.0.1:6397/rest/multiplayer/teams` para exibir bandeiras dos pilotos na Classificação.
   - **Faixa de Direção da Garagem (`src/SteeringSetup.cs`):** consulta `http://127.0.0.1:6397/rest/garage/getPlayerGarageData` para conhecer o ângulo configurado no setup do carro.
   - **Estado de Navegação para Treino Offline (`src/SectorIntegration.cs`):** consulta `http://127.0.0.1:6397/navigation/state` para checar compatibilidade do Sector.

3. **Hardware Físico DirectInput (`src/WheelInput.cs`, `src/WheelPump.cs`, `src/WheelCalibrationDialog.cs`):**
   - Lê eixo físico do volante em 1:1 (além de ±90°, até 2880°) e botões físicos do volante para atalhos do Chat por Voz e Treino por Trecho.

---

## 3. Ciclo de Vida, Visibilidade, Multimônitor e Atalhos

- **Regras de visibilidade (`src/OverlayVisibility.cs`, `src/WindowsApp.cs`, `src/OverlayWindow.cs`):**
  - Overlays **nunca** aparecem quando `Le Mans Ultimate` não está aberto (`GameRunning()`).
  - Na pista (`InRealtime`, jogo em foco ou visível), todos os painéis ativados aparecem automaticamente com `WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE` (clique passa direto para o jogo, nunca rouba foco).
  - Ocultam-se automaticamente nos menus, garagem, replay, pausa ou `Alt+Tab`.
  - Enquanto o usuário abre o modo **Posicionar painéis na pista** ou abre o diálogo de engrenagem (`⚙`) de um painel com o jogo rodando, o painel fica visível para pré-visualização ao vivo.
  - Fechar a janela principal no `X` minimiza/mantém o app rodando na **bandeja do Windows (NotifyIcon)** com overlays ativos; para fechar completamente, usar o botão **Encerrar app** ou o menu da bandeja.
- **Acompanhamento automático de monitor (`FollowGameMonitor`, `OverlayMonitorMap`):**
  - Ao mover o LMU de um monitor para outro (mesmo com resoluções diferentes), os painéis remapeiam proporcionalmente suas posições para o monitor atual do jogo, respeitando as bordas reais da tela inteira (sem barreira invisível da barra de tarefas!).
- **Atalhos globais:**
  - `F8` (configurável na aba `07 · Sistema`): mostrar/ocultar todos os overlays na pista.
  - `Ctrl + Alt + O`: abrir/trazer para frente a janela principal do Arts LMU Overlay.
  - `Ctrl + Alt + L`: entrar/sair do modo de posicionamento e redimensionamento dos cards.
  - `Esc`: travar/concluir posicionamento.
  - `F6` / `F7`: salvar ponto / retornar ponto no Treino Offline (Sector), quando ativo.

---

## 4. Os 8 Painéis de Overlay na Pista (+ 3 Módulos Separados de Pedais)

Todos os painéis compartilham uma **única fonte global** (escolhida no topo da aba `01 · Cockpit` entre `Segoe UI`, `Arial`, `Tahoma`, `Verdana`, `Trebuchet MS` e `Consolas`; números sempre usam `Consolas` monoespaçada para não tremer). Cada painel possui:
- Botão **liga/desliga** na aba Cockpit;
- Botão de **engrenagem (`⚙`)** abrindo `PanelGearDialog` com **Opacidade do fundo (%)** (independente por padrão, ou unificada se **Opacidade compartilhada** estiver marcada no topo) e **Tamanho da fonte (%)** (`60..200%`);
- Reposicionamento e redimensionamento livre pelas bordas/cantos via **Posicionar painéis na pista**.

### 4.1 `0 · Pedais e Motor` (`src/PedalDesign.cs`, `src/Renderer.cs`, `src/WheelStyles.cs`, `src/RaceView.cs`)
- Pode rodar **combinado em 1 painel** (`PanelKind.Pedals`, `760×280`) OU **separado em 3 painéis independentes** (`PedalTelemetry`, `PedalWheel`, `PedalGear`) posicionáveis livremente.
- **Padrões fixos (não desmarcáveis na UI):**
  - **Visual limpo expandido** sempre ativo (sem rótulos extras, sem `0–10 s`, área de gráficos e marcha maximizada).
  - **Linha amarela de ABS / travamento** sempre ativa no gráfico de 10 s:
    - Em carros com ABS (LMGT3): acompanha a altura real do freio quando `mABSActive` dispara (sem bater artificialmente no 100%).
    - Em carros sem ABS (Hypercar, LMP2, LMP3, GTE): sobe progressivamente de `0%` a `100%` conforme o travamento real das rodas.
    - **Ordem de camadas:** a linha amarela (`#FFD426`) + preenchimento suave são desenhados **por baixo**, enquanto as curvas verde (acelerador) e vermelha (freio) ficam **levemente sobrepostas por cima**.
  - **Barras verticais de pedal:** freio à esquerda (vermelho), acelerador à direita (verde), com porcentagem instantânea.
  - **Volante 1:1 + Arco de RPM circular:**
    - **8 estilos 100% vetoriais:** GT Aberto (Padrão Arts), iRacing Clássico, G29, G920, MOZA/Monza KS/GS, Fanatec ClubSport GT3, Thrustmaster GT, PXN Sport D-Shape.
    - **Troca de marcha otimizada automática (`Instruments.OptimalGt3ShiftRpm`):** tabela de RPM ótimo para os **10 carros LMGT3 do LMU** (Aston Martin `6950`, BMW M4 `7000`, Mercedes-AMG `7050`, Lexus RC F `6950`, Ferrari 296 `7300`, McLaren 720S `7550`, Corvette Z06 `7650`, Ford Mustang `7950`, Lamborghini Huracán `8150`, Porsche 911 `8850`) e `96%` do limite nos demais carros, com arco pulsando em vermelho na hora da troca (`PulseShift = true` fixo) e suavização de movimento (`SmoothMotion = true` fixo).
  - **Bloco Marcha / Velocidade / Limitador:** marcha gigante, velocidade em `km/h` e destaque âmbar `LIMITADOR` quando o pit limiter real está ativo.

### 4.2 `1 · Classificação` (`src/Renderer.cs`, `src/RaceView.cs`)
- **Timing Tower estilo transmissão WEC (`800 px` de largura, altura dinâmica):**
  - Cabeçalho com nome do circuito, **badge de clima/umidade** (Seco/Úmido/Molhado + temperatura), badge da sessão (`TREINO` / `CLASSIFICAÇÃO` / `CORRIDA`), cronômetro regressivo, melhor volta da classe e status `AO VIVO / PAUSADO`.
  - Mostra **sua classe completa/vizinhos com líder fixo** + **Top 3 de cada outra classe** (Hypercar vermelho, LMP2 azul, LMP3 ciano, LMGT3/GTE laranja).
  - Colunas: `POS`, `+/−`, logo da montadora (`CarLogos.zip`), nome do piloto (com abreviação inteligente se longo), `ÚLTIMA`, `MELHOR`, ícones de pneu dianteiro/traseiro (`TyreIcons.zip`), `DELTA` (`LÍDER` / gap), `PEN.` (`DT`/`SG`/`T`), `BOX`.

### 4.3 `2 · Lap Timer` (`src/WidgetRenderer.cs`, `320×282`)
- Hero com **Volta Atual** (indica `VOLTA ATUAL · INVÁLIDA` em vermelho se cortou pista ou `VOLTA DE SAÍDA` em âmbar na out-lap), seguido por `ÚLTIMA`, `MELHOR`, `PREVISTA · EST.` (colorida verde se abaixo da melhor, vermelha se acima) e `VOLTAS FEITAS`.

### 4.4 `3 · Pneus e Danos` (`src/TyreDamageRenderer.cs`, `src/RaceWidgets.cs`, `420×436`)
- **Diagrama top-down do carro:**
  - Badge de composto no canto superior direito (`S`, `M`, `H`, `W`).
  - Por roda (`DE`, `DD`, `TE`, `TD`): taxa de desgaste por volta (`-X,X%/v`), temperatura colorida pela faixa ótima real do LMU (Frio azul / Ideal verde / Quente âmbar / Crítico vermelho), pressão em `bar`, barra vertical de borracha restante (`%`), dano de suspensão (`SUSP X,X%`) e no centro **AERO GERAL (`%`)**.
- **Faixa inferior de Estratégia de Pneus (`ESTRATÉGIA DE PNEUS`):**
  - Calcula desgaste médio das últimas 5 voltas limpas por roda, identifica o **pior pneu**, calcula **voltas de vida até o limite seguro de 25%**, estima **% restante ao final da corrida** e dá o veredito de pit: **`OK`** (verde) ou **`TROCAR`** (vermelho).

### 4.5 `4 · Combustível · VE` (`src/WidgetRenderer.cs`, `src/RaceWidgets.cs`, `320×282`)
- Lê nativamente **Combustível (`L`)** e **Energia Virtual (`mVirtualEnergy`, `%`)** do LMU.
- **Selo superior de Pit Stops restantes:** `SEM PIT` (verde), `1 PIT`, `2 PITS`, etc. (considerando o pior limitador entre Combustível e VE, com margem de segurança de **+0,5 volta**).
- **Modo Dual (Hypercar & LMGT3 com VE ativo):** exibe lado a lado hero de **TANQUE (`L`)** e **ENERGIA VE (`%`)**, e colunas duplas para `MÉDIA / V`, `AUTONOMIA` (destacando o limitador do stint: `VE`, `COMB.` ou `PNEU`), `ATÉ O FIM` e `PIT (+0,5v)`.
- **Modo Combustível puro (LMP2 / LMP3 / GTE sem VE):** mantém layout limpo focado em litros.

### 4.6 `5 · Mapa da Pista` (`src/WidgetRenderer.cs`, `src/RaceWidgets.cs`, `340×310`)
- Constrói o traçado real em 720 bins a partir das posições de todos os carros na pista.
- **Orientação real Norte-Cima** (`+X` Leste para direita, `+Z` Norte para cima — sentido horário/anti-horário real de todas as pistas).
- Exibe todos os carros coloridos pela classe com posição dentro da classe, destaque com halo branco para **VOCÊ** e legenda dinâmica multiclasse no rodapé.

### 4.7 `6 · Delta Central` (`src/DeltaDesign.cs`, `src/DeltaTiming.cs`, `src/DeltaRepository.cs`, `460×154`)
- **Espelho 1:1 do delta nativo do LMU**, comparando por distância ao longo da volta.
- **3 referências** (configuráveis dentro da engrenagem `⚙` do card Delta Central):
  - `0`: Melhor da sessão (espelho LMU)
  - `1`: Melhor pessoal salva (persistida por pista + carro + classe em `%LOCALAPPDATA%\ArthurLMUOverlay\ReferenciasDelta\`)
  - `2`: Última volta válida
- Barra horizontal centralizada com marcações de quarto de escala, agulha central branca (fica âmbar quando a volta atual está invalidada) e **banner animado (flash)** de Setor 1/2/3, volta fechada (roxo/verde/laranja/vermelho) e aviso de **Track Limits / Volta Invalidada**.
- Fundo suporta transparência total (`0%` = vidro transparente) via `⚙`.

### 4.8 `7 · Assistente de Frenagem — BPA` (`src/BrakingAssist.cs`, `src/BrakingAudio.cs`, `src/BrakingDatabase.cs`, `src/BrakingDesign.cs`, `src/BrakingImporter.cs`, `96×96`)
- **Visual minimalista estilo Trophi.ai** posicionável sob o retrovisor:
  - Em reta/ocioso: anel fino branco vazado (tracejado suave enquanto ainda não há referência gravada para a pista).
  - Contagem regressiva antes do ponto de freada: **3 etapas visuais + 3 bipes ascendentes (sem voz!)**:
    1. `-1,5 s`: círculo **verde menta** + bipe 1
    2. `-1,0 s`: círculo **amarelo ouro** + bipe 2
    3. `-0,5 s`: círculo **laranja vivo** + bipe 3
  - **Na freada e Trail Braking (`BrakeNow`):** círculo **vermelho** cujo diâmetro acompanha em tempo real a 125 Hz a **curva real de pressão de freio (`BrakeCurve`)** da referência — mantendo grande na freada máxima e diminuindo suavemente durante o alívio (trail braking) até o apex — acompanhado de **tom contínuo de alívio** proporcional à pressão alvo!
- **Isolamento rigoroso de perfis (`BrakingDatabase`):**
  - Chave de 5 partes: **`Circuito Canônico` (todos os 20 circuitos do LMU mapeados) + `Layout` (tolerância estrita de `±14 m`, isolando todos os 40 layouts jogáveis!) + `Classe` (Hypercar, LMP2, LMP3, LMGT3, LMGTE) + `Slot` (`Meu melhor tempo` vs `Melhor tempo da pista`) + `Clima` (`Seco` vs `Molhado`)**.
  - **Detecção automática Seco vs Molhado:** monitora `mRaining` e `mAvgPathWetness` ao vivo no LMU (com histerese e reset ao trocar sessão/desconectar) e canais `Minimum Path Wetness` / `Rain` em arquivos MoTeC `.ld`. Referência no seco **nunca** é carregada em pista molhada.
- **Auto-save atômico e à prova de corrupção:**
  - Voltas limpas mais rápidas (em Treino, Qualy ou Corrida) salvam automaticamente em `Meu melhor tempo` e `Melhor da pista` sem precisar abrir o app, gravando em arquivo temporário `.tmp`, dando `Flush(true)`, verificando integridade JSON e trocando atomicamente via `File.Replace` mantendo backup `.bak` (com autorrecuperação automática se o principal corromper).
  - **Base integrada na pasta do app:** `BaseFrenagem\PontosFrenagemReais.json` (15 perfis validados, incluindo os 12 `.ld` reais da LapVault) é carregada automaticamente em instalações novas onde `%LOCALAPPDATA%\ArthurLMUOverlay\PontosFrenagemReais.json` ainda não existe.
- **Importador MoTeC / Telemetria (`src/BrakingImporter.cs`):**
  - Lê arquivos MoTeC `.ld` (binário nativo com suporte a `.ldx`, múltiplos canais em taxas diferentes 10–100 Hz, GPS lat/lon sintético centrado em 60°N), pacotes `.zip`, `.csv` e `.duckdb`, extraindo simultaneamente **zonas + curvas reais de frenagem** (para o BPA) e **voltas completas em 25 Hz** (para o Análise de Voltas).

---

## 5. As 7 Abas da Janela Principal (`Controller`)

A janela principal (`src/WindowsApp.cs`, `src/SettingsDesign.cs`, `src/UiControls.cs`) usa barra lateral fixa (`PITWALL`) com 7 seções numeradas (`01` a `07`) + botão **Análise de Voltas** em `FERRAMENTAS` + cabeçalho com logo `ARTS / LMU TELEMETRY`, pílula de status ao vivo e botão **Encerrar app**:

1. **`01 · Cockpit` (`src/SettingsDesign.cs`):**
   - Card superior de ações e globais: **Posicionar painéis na pista**, **Restaurar posições**, toggle **Acompanhar o monitor do LMU automaticamente**, toggle **Opacidade compartilhada** (desmarcado por padrão) e dropdown **Fonte geral** (única para todos os painéis).
   - Grade de cards dos 4 **Painéis Principais** (`Pedais e Motor`, `Classificação`, `Delta Central`, `Assistente de Frenagem (BPA)`) e 4 **Painéis Auxiliares** (`Lap Timer`, `Pneus e Danos`, `Combustível · VE`, `Mapa da Pista`) — cada um com **engrenagem `⚙`** + **switch liga/desliga**.
   - Card **Montagem de Pedais e Motor**: toggle **Separar em 3 painéis independentes**; quando desativado, oculta completamente as sub-opções; quando ativado, exibe os 4 toggles (`1 · Telemetria 10 s`, `Mostrar barras`, `2 · Volante e arco de RPM`, `3 · Marcha, Velocidade e Limitador`).
2. **`02 · Volante e Pedais` (`src/SettingsDesign.cs`, `src/WheelCalibrationDialog.cs`):**
   - Seletor dos **8 estilos vetoriais de volante** com **prévia animada ao vivo** respondendo ao giro físico.
   - Toggle **Acompanhar meu volante físico via DirectInput**, botão **Calibrar volante** (assistente guiado) e status ao vivo do dispositivo.
3. **`03 · Chat por Voz` (`src/VoiceChat.cs`, `src/VoiceChatSettings.cs`, `src/VoiceStatusOverlay.cs`):**
   - Ditado 100% offline com `NAudio` + `whisper.cpp` (`Whisper\whisper-cli.exe` + `Whisper\ggml-small.bin` resolvidos automaticamente junto ao executável ou pasta local; botão de download aparece somente se o modelo faltar).
   - **3 modos de idioma/tradução:** `PT → EN` (fala português, traduz e envia em inglês), `PT → PT` e `EN → EN`.
   - **Operação inteligente com 1 botão principal** (volante ou tecla): **toque rápido (< 0,25 s)** alterna o modo na pista; **segurar e falar** grava e envia ao soltar (limite 12 s).
   - **Atalhos diretos opcionais** (seção recolhível) para vincular botões dedicados a cada modo (`PT→EN`, `PT→PT`, `EN→EN`).
   - **Filtro anti-áudio vazio (`VoiceTranscriptFilter`):** bloqueia alucinações do Whisper (`[BLANK_AUDIO]`, `(silence)`, ruídos vazios) — não envia lixo ao chat e exibe aviso âmbar **"Voz não localizada"** no indicador flutuante na pista.
   - **Envio padrão fixo:** digitação automática nativa por *scan codes* direto no chat do LMU (sem aba avançada).
4. **`04 · Frenagem` (`src/BrakingSettings.cs`):**
   - Toggle mestre **Ativar Assistente de Frenagem (BPA) na pista** (sincronizado nos dois sentidos com o card do Cockpit).
   - Seletor **Referência ativa na pista** (`Meu melhor tempo` / `Melhor tempo da pista`), **Volume dos bipes BPA (%)**, **Ajuste fino (± metros)**, botões **Testar som BPA** e **Centralizar sob o retrovisor**, além de resumo ao vivo do circuito/layout/classe/clima (Seco/Molhado) e base ativa.
5. **`05 · Coach IA` (`src/CoachSettings.cs`, `src/CoachEngine.cs`, `src/SpotterEngine.cs`, `src/CoachAudio.cs`):**
   - **Interface simplificada:** 1 toggle mestre (**Ativar Coach IA e Spotter 3D na pista**), seletor da **Voz Neural Piper pt-BR** (`Faber` recomendada, `Cadu`, `Jeff`), **Volume (%)**, botões **Testar voz do Coach** e **Baixar/Reinstalar voz selecionada (~63 MB)** + feed ao vivo dos últimos avisos do Spotter e Coach.
   - **Motor de voz neural offline (`PiperVoiceEngine`):** síntese 100% em RAM (zero arquivos WAV acumulados em disco), cache LRU limitado a 20 frases (~2–3 MB RAM) + banco pré-aquecido de **0 ms** para chamadas críticas do Spotter lateral (< 1,5 MB RAM).
   - **Hierarquia estrita de prioridade de áudio:** `BPA (bipes)` > `Spotter Lateral / Perigo` > `Coach de Pilotagem`.
   - **Spotter 3D em tempo real (`SpotterEngine.cs`):**
     - **Lateral 3D com histerese:** *"Carro na esquerda"*, *"Carro na direita"*, *"Ainda na esquerda/direita"*, *"Três alinhados"*, *"Livre na esquerda/direita"*.
     - **Acidentes e bandeiras:** detecção de carro lento/parado à frente ou atrás, bandeira amarela por setor, Full Course Yellow (FCY) e retorno à bandeira verde.
     - **Bandeira Azul Multiclasse (WEC/ELMS):** avisa quando carro de classe mais rápida (Hypercar/LMP2) está encostando em GT3/LMP2 (*"Bandeira azul, carro mais rápido chegando, mantenha sua linha"*).
     - **Track Limits e Danos:** alerta de corte/volta invalidada, pneu furado ou peça solta.
   - **Coach IA de Telemetria a 125 Hz (`CoachEngine.cs` — modo Automático acompanhando Treino / Qualy / Corrida):**
     - **Travamento por eixo + Balanço de Freio:** detecta travamento dianteiro ou traseiro (ignorando falsos travamentos em zebra!) e informa a % exata de freio + sugestão de ajuste de brake bias.
     - **Trail braking, ABS excessivo (GT3) e ponto de freada:** identifica soltar o freio abruptamente, frear esterçando demais, abuso de ABS ou frear cedo/tarde em relação à referência.
     - **Saída de curva / Coasting inteligente:** avalia retomada de acelerador sem penalizar curvas onde o piloto precisa esperar naturalmente o carro apontar.
     - **Temperatura de pneus:** alerta quando pneus estão frios ou superaquecidos.
     - **Resumo falado pós-volta (reta principal):** ao cruzar a linha de chegada em voltas cronometradas, fala **1 frase curta** indicando a pior curva da volta, quantos décimos foram perdidos e o motivo principal (com pausa natural de 4,5 s após dicas recentes e proteção na virada de volta).
6. **`06 · Treino Offline` (`src/SectorSettings.cs`, `src/SectorIntegration.cs`, `src/LmuOfflineLauncher.cs`, `src/TrainingButtonsSettings.cs`, `src/TrainingWheelButtons.cs`):**
   - Integra o runtime original **Sector `v1.0.0`** (`assets/SectorRuntime-1.0.0.zip`) para salvar qualquer ponto da pista (`F6` ou botão do volante) e retornar instantaneamente (`F7` ou botão do volante) para treinar uma curva repetidamente.
   - **Regras estritas de segurança:** funciona **SOMENTE** em treino offline (Practice 1–4) sem EAC; nunca habilita em online/qualy/corrida, nunca mata EAC nem modifica executáveis do jogo. Permite selecionar a pasta do LMU e abrir `Le Mans Ultimate.exe` diretamente sem EAC.
7. **`07 · Sistema` (`src/SettingsDesign.cs`):**
   - Configuração do atalho global de mostrar/ocultar overlay (padrão `F8`), tabela dos atalhos globais fixos (`Ctrl+Alt+O`, `Ctrl+Alt+L`, `Esc`) e orientações de modo Janela sem Bordas e bandeja.

---

## 6. Ferramenta `Análise de Voltas & Replay` (`src/Learning*.cs`)

Janela dedicada acessível pelo botão **Análise de Voltas** na barra lateral ou pela bandeja:

- **Gravação automática em background (`LearningPump`, `LearningStore`, `LearningData`):**
  - Grava automaticamente todas as sessões e voltas a **25 Hz** em `%LOCALAPPDATA%\ArthurLMUOverlay\Aprendizado\<sessionGuid>\` (`.lap.gz` compactado em GZip + metadados `.xml`), incluindo `Distance`, `Time`, `X`, `Z`, `Speed`, `Throttle`, `Brake`, `Steering` e `Gear`.
- **Banco de Voltas de Referência MoTeC `.ld` (`LearningReferenceStore`):**
  - Salvo em `%LOCALAPPDATA%\ArthurLMUOverlay\ReferenciasVoltas\` (atualmente já populado com as **12 voltas reais da LapVault** cobrindo Spa Hypercar/GT3, Interlagos, Monza, Bahrain, Ímola, Portimão, Laguna Seca, Silverstone, Paul Ricard, Watkins Glen e Indianápolis).
  - Botão **Importar .ld** direto na janela para importar novos arquivos `.ld`/`.zip`.
- **Alinhamento 2D Procrustes (`LearningComparison.AlignTrackBToA`):**
  - Permite comparar sua volta gravada no LMU (`WorldX/Z`) contra uma volta `.ld` externa (GPS sintético MoTeC) com **alinhamento ortogonal 2D (rotação + reflexão + escala)** atingindo **1,37 m a 2,23 m de RMS** em circuitos reais de 4–7 km.
- **Visualização Pro & Replay Sincronizado (`LearningPainter`, `LearningWindow`):**
  - **Mapa Norte-Cima** com faixa de asfalto, traçado da referência (ciano `#1FD8E6`) vs seu traçado (colorido por ganho/perda ou laranja `#FF7A18` no zoom), selos `#1..#5` das 5 maiores perdas e **miniaturas orientadas dos 2 carros** (chassi, cockpit, asa, faróis e **luz de freio vermelha acesa durante a frenagem**) em modo ghost em tempo real.
  - **Barra de Replay:** `▶ Play / Pausar` (`Espaço`), velocidades `0,25× / 0,5× / 1× / 2×`, scrubber arrastável, relógio `0:00.000` e botão **Zoom carros / Mapa inteiro** com câmera seguindo os dois carros lado a lado.
  - **3 Gráficos sincronizados por distância:** Delta Acumulado (`A − B`), Velocidade (`km/h`), e **Freio & Acelerador (%)** (sólida = você, tracejada = referência) com cursor vertical clicável/arrastável.
  - **Ranking "Onde mais perdeu tempo (Top 5)"** com diagnóstico automático (*"Freou X m antes/tarde"*, *"-Y km/h no apex"*, *"Perda na saída / traçado"*) clicável para focar direto na curva, alternável com **Todos os microsetores** (`100 / 200 / 500 m`) e tabela de **Setores Oficiais** (`S1`, `S2`, `S3`, `Volta`).
- **Nota sobre redesign em andamento:** existe um briefing completo com 4 capturas reais pronto em `docs/design-analise-de-voltas/BRIEFING_DESIGN_ANALISE_DE_VOLTAS.md` para evoluir o layout visual desta janela (eliminando chrome nativo claro do Windows).

---

## 7. Identidade Visual & Paleta de Cores (`Theme` em `src/Renderer.cs`)

Tema **WEC Broadcast / Le Mans Pitwall** (Deep Carbon Obsidian + Endurance Amber):

| Token | HEX | Uso |
|---|---|---|
| `Background` | `#0B0C0F` | Fundo principal das janelas e overlays |
| `Sidebar` | `#0E1015` | Barra lateral e rodapé |
| `Surface` | `#14171E` | Cards, canvas de mapa e gráficos |
| `SurfaceRaised` | `#1C202A` | Inputs, comboboxes, botões secundários |
| `Grid` | `#282D38` | Bordas 1 px e linhas de grade |
| `Text` | `#F4F6F9` | Texto primário e valores |
| `Muted` | `#9098A8` | Rótulos secundários e legendas |
| `Accent` | `#FF7A18` | Cor da marca, CTAs, Carro A (Você), GT3/GTE |
| `Throttle` | `#1EE37A` | Acelerador, ganho de delta, status OK / ao vivo |
| `Brake` | `#FF3B4E` | Freio, perda de delta, shift alert, Hypercar |
| `Fuel` | `#F5B82E` | Combustível, limitador de boxes, avisos |
| `VeColor / CarBColor` | `#1FD8E6` | Energia Virtual (VE), Carro B (Ref), LMP3 |
| `ABS / Lockup` | `#FFD426` | Curva amarela de ABS e travamento nos pedais |
| `TyreSoft / Med / Hard / Wet` | `#D8DDE6` / `#FFCC00` / `#EE2828` / `#1AA7FF` | Compostos de pneus |

**Tipografia padrão:** `Bahnschrift` (Display/Títulos), `Segoe UI` (Interface), `Consolas` (Dados numéricos tabulares).

---

## 8. Mapa Completo de Arquivos e Pastas

### Código-fonte (`src/` — 60 arquivos C#)
- **Núcleo & Telemetria:** `Core.cs`, `Layout.Generated.cs`, `TelemetryPump.cs`, `InputMotion.cs`, `RaceView.cs`, `RaceWidgets.cs`, `CarIdentity.cs`, `AppLog.cs`, `AssemblyInfo.cs`, `Branding.cs`.
- **APIs Locais LMU:** `Penalties.cs`, `VehicleDamage.cs`, `Nationalities.cs`, `CountryCodes.Generated.cs`, `SteeringSetup.cs`.
- **Overlays & Renderização:** `OverlayWindow.cs`, `OverlayVisibility.cs`, `PanelSizing.cs`, `PanelAppearance.cs`, `PanelAppearanceDialog.cs`, `Renderer.cs`, `PedalDesign.cs`, `WheelStyles.cs`, `WidgetRenderer.cs`, `TyreDamageRenderer.cs`, `DeltaDesign.cs`, `BrakingDesign.cs`.
- **Janela Principal & UI:** `WindowsApp.cs`, `SettingsDesign.cs`, `UiControls.cs`.
- **Volante Físico:** `WheelInput.cs`, `WheelPump.cs`, `WheelCalibrationDialog.cs`.
- **Delta:** `DeltaTiming.cs`, `DeltaRepository.cs`, `DeltaSettings.cs`.
- **Assistente de Frenagem (BPA):** `BrakingAssist.cs`, `BrakingAudio.cs`, `BrakingDatabase.cs`, `BrakingImporter.cs`, `BrakingSettings.cs`.
- **Coach IA & Spotter 3D:** `CoachEngine.cs`, `SpotterEngine.cs`, `CoachAudio.cs`, `CoachSettings.cs`.
- **Chat por Voz:** `VoiceChat.cs`, `VoiceChatSettings.cs`, `VoiceStatusOverlay.cs`.
- **Treino Offline (Sector):** `SectorIntegration.cs`, `SectorSettings.cs`, `SectorStatusReader.cs`, `SectorButtonCommand.cs`, `LmuOfflineLauncher.cs`, `TrainingButtonsSettings.cs`, `TrainingWheelButtons.cs`.
- **Análise de Voltas & Replay:** `LearningData.cs`, `LearningStore.cs`, `LearningComparison.cs`, `LearningPainter.cs`, `LearningWindow.cs`.

### Recursos, Pastas do Projeto e Dados Locais do Usuário
- `assets/`: `App.ico`, `BrandLogo.png`, `CarLogos.zip`, `Flags.zip`, `TyreIcons.zip` (embutidos no `.exe`) e `SectorRuntime-1.0.0.zip`.
- `BaseFrenagem/PontosFrenagemReais.json`: base padrão de frenagem embutida junto ao app.
- `Whisper/`: binário `whisper-cli.exe` e modelo local `ggml-small.bin` (não versionar modelos grandes no Git).
- `docs/`: documentação técnica (`MASTER_PROJECT.md`, `DELTA-SECTOR.md`, `design-analise-de-voltas/`).
- `tests/`: `Checks.csproj`, fixture binária real `lmu-fixture.bin` e 15 suítes (`V05Checks` até `V0141BrakingVoiceChecks`, totalizando **907 asserções** + geração de imagens de validação em `tests/render-check/`).
- `installer/Setup.nsi` e `COMPILAR.cmd`: empacotamento e instalador NSIS.
- **Pasta de dados persistidos do usuário (`%LOCALAPPDATA%\ArthurLMUOverlay\`):**
  - `config.xml` (+ `.bak`): todas as preferências, posições, tamanhos, opacidades, fonte global e vínculos de volante/teclas (`SchemaVersion = 14`).
  - `PontosFrenagemReais.json` (+ `.bak`): base definitiva de frenagem com auto-save atômico.
  - `ReferenciasDelta\`: voltas de referência do Delta pessoal.
  - `ReferenciasVoltas\`: voltas completas `.lap.gz` + `.xml` importadas de MoTeC `.ld`.
  - `Aprendizado\`: sessões e voltas gravadas automaticamente em 25 Hz.
  - `Piper\`: binário e modelos `.onnx` das vozes neurais pt-BR.
  - `diagnostico.txt` e `erro.txt`: logs de diagnóstico e erros recuperáveis.

---

## 9. Build, Testes e Implantação (Deploy)

Sempre executar a partir de `c:\Users\Arthur\Documents\VS CODE\Arts-LMU-Overlay` (PowerShell 5.1 — usar `;`, nunca `&&`):

```powershell
# 1. Compilar Release em staging (0 avisos, 0 erros)
dotnet build LMUOverlay.csproj -c Release -p:OutDir="bin\Release\staging\" --nologo

# 2. Rodar suíte completa (907 asserções + renders em tests\render-check)
dotnet run --project tests\Checks.csproj --no-restore -- tests\lmu-fixture.bin tests\render-check
```

### Caminhos de implantação do `LMUOverlay.exe` (manter os 3 sempre sincronizados ao publicar atualização local!)
1. `c:\Users\Arthur\Documents\VS CODE\Arts-LMU-Overlay\LMUOverlay.exe`
2. `c:\Users\Arthur\Documents\VS CODE\Arts-LMU-Overlay\bin\Release\net48\LMUOverlay.exe`
3. `%LOCALAPPDATA%\Programs\ArthurLMUOverlay\LMUOverlay.exe` (atalho da área de trabalho do Arthur aponta para esta pasta!)

*(Ao preparar nova release formal, atualizar também a versão em `src/Branding.cs`, `LMUOverlay.csproj`, `src/app.manifest` e `installer/Setup.nsi`.)*

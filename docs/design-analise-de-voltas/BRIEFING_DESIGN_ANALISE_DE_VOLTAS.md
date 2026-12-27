# Briefing de Redesign — Análise de Voltas & Replay (`Arts LMU Overlay`)

> **Como usar este arquivo com o GPT / designer:**
> Envie este arquivo `.md` junto com as **4 imagens PNG** desta mesma pasta (`01-portimao-visao-geral.png`, `02-portimao-zoom-carros.png`, `03-portimao-microsetores.png` e `04-spa-visao-geral.png`) e cole o prompt sugerido abaixo.

---

## Prompt pronto para mandar ao GPT

```text
Estou anexando 4 capturas reais da janela "Análise de Voltas & Replay" do meu app de telemetria para Le Mans Ultimate (Arts LMU Overlay) e o arquivo BRIEFING_DESIGN_ANALISE_DE_VOLTAS.md com toda a paleta de cores, tipografia, estrutura atual, dados disponíveis em 25 Hz e restrições técnicas (C# WinForms + GDI+ custom drawing).

Quero um REDESIGN COMPLETO dessa janela. Hoje ela está com "cara genérica de tela gerada por IA" e com elementos nativos do Windows (abas brancas, barra de rolagem branca, slider azul padrão, botões soltos e tabelas apertadas) que quebram a imersão.

Quero um visual autêntico de engenharia de pista / telemetria profissional (estilo WEC Pitwall / MoTeC / Track Titan / Garage 61 / F1 TV Telemetry), limpo, denso onde precisa, hierarquia visual forte e zero chrome branco do Windows.

Por favor, me entregue:
1. Diagnóstico objetivo do que deixa o layout atual com cara genérica/desconexa;
2. Proposta de arquitetura de tela (wireframe / proporções exatas em 1360×900 e 1920×1080) reorganizando: cabeçalho/seletores de sessão e voltas, mapa + replay + zoom, os 3 gráficos sincronizados, setores oficiais e o ranking "Onde mais perdeu tempo (Top 5)" / microsetores;
3. Paleta de cores refinada (HEX exatos) coerente com o tema Pitwall do app (preto carbono + âmbar/laranja #FF7A18), definindo superfícies, bordas, textos, Carro A (Você), Carro B (Referência), Delta (+/-), Freio, Acelerador e destaques;
4. Especificação de componentes custom-drawn (abas escuras, controles de replay/timeline, cards de KPI/setores, tabelas, tooltips/badges no mapa) que sejam viáveis em GDI+ / WinForms sem depender de navegador/WebView;
5. Se possível, gere também um mockup visual (imagem) da nova tela para eu aprovar antes de mandar implementar no código.
```

---

## 1. Capturas reais da tela atual (1400 × 880 px)

### 1.1 Visão geral — Portimão (Arthur vs Referência `.ld` LapVault)
![Visão Geral Portimão](01-portimao-visao-geral.png)

### 1.2 Modo Zoom acompanhando os 2 carros e linhas lado a lado
![Zoom nos Carros Portimão](02-portimao-zoom-carros.png)

### 1.3 Tabela alternada para "Todos os microsetores"
![Todos os Microsetores Portimão](03-portimao-microsetores.png)

### 1.4 Visão geral — Spa-Francorchamps (GT3 vs Referência `.ld` GT3)
![Visão Geral Spa-Francorchamps](04-spa-visao-geral.png)

---

## 2. Problemas visuais já identificados na versão atual

1. **Chrome nativo claro do Windows misturado com tema escuro:**
   - `TabControl` padrão (`Histórico de voltas` / `Comparar no mapa`) exibe abas brancas e borda branca em volta de todo o conteúdo escuro.
   - Botões de seta dos `ComboBox`, barra de rolagem vertical das `DataGridView` e o `TrackBar` (slider azul nativo do Windows) destoam completamente do tema carbono escuro.
2. **Topo muito alto e fragmentado (3 linhas empilhadas de seletores):**
   - Título + status + linha `SESSÃO GRAVADA` + linha `PILOTO A / VOLTA A` + aba branca + linha `REFERÊNCIA B / VOLTA B / TRECHO (m)` + frase de status consomem quase **32% da altura útil** antes mesmo do mapa e dos gráficos começarem.
3. **Proporção desequilibrada entre Mapa, Replay e Setores:**
   - Na coluna esquerda, o mapa divide espaço com a barra de replay e uma tabela de `Setor 1 / 2 / 3 / Volta` espremida embaixo com barra de rolagem.
   - No modo visão geral, a etiqueta `VOCÊ` pode encostar na borda superior quando o carro passa perto do topo do traçado.
4. **Estética de "dashboard genérico":**
   - Botões laranja muito saturados competindo visualmente entre si (`▶ Play`, `Onde mais perdeu tempo (Top 5)`, `Mapa inteiro`, etc.).
   - Falta de hierarquia de superfície (muitas linhas brancas/cinzas cruas nas grades `DataGridView` e pouca separação de ritmo visual entre cabeçalho, área principal de análise e inspetor de telemetria).

---

## 3. Identidade visual e Paleta de Cores atual do Arts LMU Overlay

O restante do aplicativo segue a identidade **WEC Broadcast / Le Mans Pitwall** ("Deep Carbon Obsidian + Endurance Amber"), definida em `src/Renderer.cs` (`Theme`) e `src/LearningPainter.cs`:

### 3.1 Superfícies, Estrutura e Tipografia (`Theme`)

| Token | HEX | RGB | Uso atual |
|---|---|---|---|
| `Background` | `#0B0C0F` | `11, 12, 15` | Fundo principal da janela e HUD inferior do mapa |
| `Sidebar` | `#0E1015` | `14, 16, 21` | Rail lateral e rodapé da janela principal de configurações |
| `Surface` | `#14171E` | `20, 23, 30` | Fundo dos cards, canvas do mapa e canvas dos gráficos |
| `SurfaceRaised` | `#1C202A` | `28, 32, 42` | Inputs, comboboxes, cabeçalhos de tabela e botões secundários |
| `Grid` | `#282D38` | `40, 45, 56` | Bordas de 1 px, divisórias e linhas de grade dos gráficos |
| `Text` | `#F4F6F9` | `244, 246, 249` | Texto primário, títulos e números principais |
| `Muted` | `#9098A8` | `144, 152, 168` | Rótulos secundários, eixos e textos auxiliares |
| `Accent` | `#FF7A18` | `255, 122, 24` | Cor assinatura da marca, CTAs primários, **Carro A (VOCÊ)** |
| `AccentDim` | `#2E1A0C` | `46, 26, 12` | Fundo sutil de seleção / linha ativa |
| `Player` | `#2E1A0B` | `46, 26, 11` | Destaque de linha do piloto |

### 3.2 Semântica de Telemetria & Pista (`Theme` + `LearningPainter`)

| Token | HEX | RGB | Uso atual |
|---|---|---|---|
| `CarAColor` (Você) | `#FF7A18` | `255, 122, 24` | Traçado, miniatura do carro, curva de velocidade e selo `VOCÊ` |
| `CarBColor` (Referência) | `#1FD8E6` | `31, 216, 230` | Traçado, miniatura do carro, curva de velocidade/pedais tracejada e selo `REF` |
| `Throttle` (Ganho / Acelerador) | `#1EE37A` | `30, 227, 122` | Curva do acelerador (0–100%), delta negativo (você à frente) |
| `Brake` (Perda / Freio) | `#FF3B4E` | `255, 59, 78` | Curva do freio (0–100%), delta positivo (perda), selos `#1..#5` e luz de freio |
| `Fuel` (Alerta / Atenção) | `#F5B82E` | `245, 184, 46` | Avisos e destaques de alerta |
| `AsphaltColor` | `#222732` | `34, 39, 50` | Faixa de asfalto desenhada sob as duas linhas no mapa |
| `AsphaltEdge` | `#4C566A` (`α=145`) | `76, 86, 106` | Borda/meio-fio sutil da pista no mapa |

### 3.3 Cores por Classe WEC/ELMS (caso deseje badges de classe)

| Classe | HEX |
|---|---|
| Hypercar (`LMH / LMDh`) | `#FF3B4E` |
| `LMP2` | `#2D9CFF` |
| `LMP3` | `#1FD8E6` |
| `LMGT3 / GTE` | `#FF7A18` |

---

## 4. Tipografia atual

| Papel | Família | Tamanhos usados | Observações |
|---|---|---|---|
| Títulos / Display (`Theme.DisplayFont`) | `Bahnschrift` | `21 pt Bold` (título da janela) | Visual técnico condensado de automobilismo |
| Interface (`Theme.BodyFont`) | `Segoe UI` | `8.5–12.5 px` (rótulos, botões, textos) | Fonte padrão nativa do Windows |
| Dados / Números (`Theme.DataFont`) | `Consolas` | `9.5–11 px Bold` (deltas, tempos, km/h, `0:21.107`, HUD) | Monoespaçada para números nunca tremerem durante o replay |

---

## 5. Estrutura funcional atual (inventário completo)

### 5.1 Controles de seleção (topo)
- **Sessão gravada:** lista todas as sessões salvas localmente (`Aprendizado\`), com data/hora, circuito e modo (`TREINO`, `CLASSIFICAÇÃO`, `CORRIDA`).
- **Botões de ação rápida:** `Importar .ld` (importa voltas MoTeC `.ld`/`.zip` para referência) e `Atualizar`.
- **Piloto A & Volta A:** escolhe a sua volta (ou de qualquer piloto da sessão).
- **Aba 1 (`Histórico de voltas`):** tabela de todas as voltas da sessão (número, tempo, S1, S2, S3, combustível, estado válida/invalidada/boxes).
- **Aba 2 (`Comparar no mapa`):** tela principal de telemetria:
  - **Referência B:** aceita tanto **outro piloto da mesma sessão** quanto **referências externas `.ld`** (`★ REF .LD`) importadas da LapVault/MoTeC para o mesmo circuito e layout (±14 m).
  - **Volta B** e **Trecho (m)** (`100 m`, `200 m`, `500 m`).

### 5.2 Coluna Esquerda (Mapa + Replay + Setores)
- **Canvas do Mapa (`LearningPainter.Map`):**
  - Orientação real **Norte-Cima** (sentido horário/anti-horário real da pista) com alinhamento 2D Procrustes entre GPS do MoTeC `.ld` e coordenadas `WorldX/Z` do LMU (precisão ~1,4–2,2 m RMS).
  - Faixa de asfalto + linha da referência (ciano) + sua linha (colorida por ganho/perda na visão geral, ou laranja sólido no modo Zoom).
  - Selos vermelhos `#1` a `#5` nos 5 pontos onde mais perdeu tempo.
  - Miniaturas orientadas dos 2 carros (chassi, cockpit, asa traseira, faróis e luz de freio vermelha acendendo quando `Brake > 12%`) em modo **ghost sincronizado pelo tempo real**.
  - **Mini-HUD no rodapé do mapa:** distância (`739 m`), delta no cursor (`Δ +5,380 s`), e leitura instantânea `A` vs `B` (`km/h`, `Freio %`, `Acelerador %`, `Marcha`).
- **Barra de Replay:**
  - `▶ Play / Pausar` (atalho `Espaço`), seletor de velocidade (`0.25×`, `0.5×`, `1×`, `2×`), barra de progresso arrastável, relógio (`0:21.107`) e botão `Zoom carros / Mapa inteiro`.
- **Tabela de Setores Oficiais:** `Setor 1`, `Setor 2`, `Setor 3`, `Volta` (`VOCÊ (A)`, `REF (B)`, `A − B`).

### 5.3 Coluna Direita (Gráficos + Diagnóstico)
- **3 Gráficos sincronizados por distância (`LearningPainter.Charts`):**
  1. **Delta Acumulado (A − B)** com área preenchida verde (você na frente) / vermelha (perda).
  2. **Velocidade (km/h):** Laranja (`VOCÊ`) vs Ciano (`REF`).
  3. **Freio & Acelerador (%):** Sólida (`VOCÊ`) vs Tracejada (`REF`).
  - Linha vertical tracejada sincronizada com os carros no mapa; clicar/arrastar em qualquer gráfico move os carros em tempo real.
- **Painel de diagnóstico com 2 modos:**
  1. **Onde mais perdeu tempo (Top 5):** `#1..#5`, trecho em metros, perda em segundos e diagnóstico automático (ex.: `Freou 30 m tarde`, `-29 km/h no apex`, `Perda na saída / traçado`). Clicar foca e dá zoom direto na curva!
  2. **Todos os microsetores:** lista completa trecho a trecho (`0–200`, `200–400`, ...) com tempos `A`, `B`, `A − B` e status.

---

## 6. Dados disponíveis em tempo real (25 Hz) para o redesign

Cada amostra (`LearningSample`) das duas voltas contém exatamente estes canais — o novo layout pode explorar qualquer combinação deles:
- `Distance` (metros ao longo da volta, `0..TrackLength`)
- `Time` (segundos desde a linha de chegada)
- `X, Z` (coordenadas métricas da pista, já alinhadas entre LMU e MoTeC `.ld`)
- `Speed` (`km/h`)
- `Throttle` (`0..1` -> `0..100%`)
- `Brake` (`0..1` -> `0..100%`)
- `Steering` (`-1..+1`, ângulo de esterçamento — **já gravado nas voltas novas e nos `.ld`, mas ainda não exibido como gráfico ou indicador visual!**)
- `Gear` (`-1, 0, 1..8` — marcha engatada)
- **Derivados já calculados (`LearningComparison`):**
  - Delta acumulado em qualquer distância (`A − B`)
  - Velocidade, freio, acelerador, marcha e direção instantâneos de `A` e `B` no cursor
  - Posição sincronizada pelo tempo real (mostrando exatamente quantos metros um carro abre na frente do outro!)
  - Top 5 zonas de maior perda de tempo (início, fim, ponto focal, segundos perdidos, diferença de ponto de frenagem em metros, diferença de velocidade mínima no apex em `km/h`, diagnóstico textual)
  - Setores oficiais (`S1`, `S2`, `S3`, `Volta`), nome do piloto, carro, classe, circuito e condição (`Seco` / `Molhado`).

---

## 7. Restrições técnicas importantes para a proposta de design

- **Stack:** C# 5 / `.NET Framework 4.8` / **Windows Forms + GDI+** (sem Electron, sem WebView2, sem frameworks web).
- **O que é fácil e fica impecável em GDI+:**
  - Controles custom-drawn com `DoubleBuffer` e `AntiAlias` (abas customizadas escuras estilo segmented bar, timeline/scrubber customizado com marcadores de curva `#1..#5`, cards de KPI/setores desenhados em GDI+, indicadores de volante/pedais ao vivo, barras de comparação, gráficos de telemetria incluindo Steering ou RPM/Gear).
  - Resoluções-alvo: **1360 × 900** (padrão) até **1920 × 1080 / 2560 × 1440** (responsivo, High-DPI safe).
- **O que evitar na proposta:**
  - Blur/glassmorphism pesado (GDI+ não tem backdrop blur nativo).
  - Sombras difusas CSS complexas ou fontes pagas/externas que não existem no Windows (preferir `Bahnschrift`, `Segoe UI`, `Consolas` ou `Segoe UI Variable` / `Arial`).
  - Excesso de bordas neon ou "cards flutuantes com glow" — preferir precisão técnica, superfícies chapadas com contraste sutil, linhas finas de 1 px e tipografia tabular afiada de engenharia de pista.

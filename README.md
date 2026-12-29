<div align="center">

<img src="assets/BrandLogo.png" alt="Arts LMU OVERLAY" width="96" />

# Arts LMU OVERLAY

**Telemetria ao vivo, Assistente de Frenagem, Coach IA + Spotter 3D em português, Estratégia de Corrida e Análise de Voltas para Le Mans Ultimate.**

![Windows x64](https://img.shields.io/badge/Windows-10%2F11%20x64-0078D6?style=for-the-badge&logo=windows)
![.NET Framework 4.8](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=for-the-badge)
![100% Offline](https://img.shields.io/badge/100%25%20Offline-Sem%20Login-1FA968?style=for-the-badge)
![Versão](https://img.shields.io/badge/Vers%C3%A3o-0.14.0-FF7A18?style=for-the-badge)

</div>

---

## Instalação em 3 Passos (Sem precisar de nada extra)

O instalador oficial (`.msi`, **~14 MB**) já vem pronto para usar — **não precisa de administrador**, não precisa instalar Python e preserva suas configurações em atualizações.

1. **Baixe o instalador:** acesse a aba [**Releases**](https://github.com/DevArthurEvangelista/Arts-LMU-Overlay/releases/latest) e baixe **`Instalar-Arts-LMU-Overlay-0.14.0.msi`**.
2. **Instale normalmente:** dê dois cliques no `.msi` e clique em **Instalar** (ele cria o atalho **Arts LMU OVERLAY** na Área de Trabalho e no Menu Iniciar).
3. **Configure o LMU e vá para a pista:** no Le Mans Ultimate, deixe o vídeo em **Janela sem Bordas (*Borderless*)**, abra o **Arts LMU OVERLAY** e entre na pista! Os painéis aparecem automaticamente quando você está pilotando e somem sozinhos nos menus e pausas.

> **Aviso sobre o Windows SmartScreen:** por ser um projeto independente gratuito (sem certificado comercial pago), o Windows pode exibir *"O Windows protegeu o computador"* na primeira execução. Clique em **Mais informações** → **Executar assim mesmo**. O instalador usa o formato nativo do Windows Installer (`.msi`) e todo o código-fonte está aberto neste repositório para conferência.

> **Recursos opcionais baixados em 1 clique dentro do app:** para manter o instalador bem leve (~14 MB), dois pacotes opcionais são baixados **só se você quiser usá-los**, diretamente pela interface do app:
> - **Voz natural em português (Coach IA & Spotter):** ~85 MB na aba `05 · Coach & Spotter` (funciona 100% offline depois).
> - **Pacote de voz PT/EN (Chat por Voz no jogo):** ~488 MB na aba `03 · Chat por Voz` (funciona 100% offline com tradução `PT → EN`).

---

## Prévia Visual dos Painéis

> *As imagens abaixo são geradas diretamente pelo motor gráfico nativo do aplicativo.*

### Pedais, ABS / Travamento Progressivo, Volante 1:1 e Motor
![Painel de pedais, ABS, volante, RPM, marcha e velocidade](docs/previews/pedais-abs.png)

### Assistente de Frenagem (Círculo no Retrovisor com % de Freio + Trail Braking)
Verde (`-1,5 s`) → Amarelo (`-1,0 s`) → Laranja (`-0,5 s`) mostrando a **pressão de pico esperada (`%`)** → Vermelho diminuindo em tempo real com a **porcentagem de alívio (*trail braking*)** até o ápice + bipes sincronizados.

![Progressão do círculo de frenagem com porcentagem de freio](docs/previews/frenagem-bpa.png)

### Estratégia de Corrida: Combustível + Energia Virtual (VE) + Pneus e Danos
![Painéis de Combustível, Energia Virtual VE e Pneus e Danos](docs/previews/estrategia-ve-pneus.png)

### Classificação WEC da Classe + Top 3 das Outras Classes
![Classificação WEC com clima, bandeiras, marcas, compostos e punições](docs/previews/classificacao.png)

### Análise de Voltas & Replay Pro (Mapa Norte-Acima + Carros Lado a Lado + Top 5 Perdas)
![Análise de Voltas com mapa, zoom nos carros e gráficos sincronizados](docs/previews/analise-voltas.png)

### 8 Estilos Visuais de Volante
![Catálogo dos 8 estilos de volantes disponíveis](docs/previews/catalogo-volantes.png)

---

## Tudo que o App Faz

### 8 Painéis Independentes na Pista (`01 · Cockpit`)
Cada painel pode ser ligado/desligado, arrastado e redimensionado livremente, com engrenagem **`⚙`** individual para **opacidade** e **tamanho da fonte**, além de **fonte geral** e acompanhamento automático de monitor (troque o LMU de tela sem reajustar nada):

- **Pedais e Motor:** gráfico dos últimos **10 segundos** (Acelerador verde, Freio vermelho, linha amarela de **ABS** em GT3 e **travamento progressivo de roda** em Hypercar/LMP2/GTE), barras verticais, volante 1:1 com arco de RPM e **pontos ótimos de troca para todos os 10 LMGT3**, marcha, velocidade e limitador de box. Pode ser usado **junto** ou **separado em 3 painéis independentes**.
- **Classificação:** sua classe + Top 3 das outras classes em multiclasse, cabeçalho de clima/pista, bandeiras, logos das montadoras, compostos de pneus por cor, gap/delta, punições (`DT`, `SG`, tempo) e status de box.
- **Delta Central:** espelho 1:1 do delta nativo do LMU (`Melhor da sessão`, `Melhor pessoal` ou `Última volta válida`), aviso colorido de setores (`S1`/`S2`/`S3`) e alertas inteligentes de *Track Limits* em tempo real (`PROCESSANDO • TIRE O PÉ` / `OK` / pontos acumulados na corrida).
- **Assistente de Frenagem:** círculo minimalista sob o retrovisor com **porcentagem (`%`) de pressão de freio**, 3 bipes de preparação e som contínuo de alívio (*trail braking*). **Não vem com voltas pré-gravadas de terceiros** — na sua 1ª volta limpa na pista (ou de outro piloto rápido da mesma classe na sessão), ele grava automaticamente os pontos reais separados por **circuito, layout, categoria e clima (seco/chuva)**!
- **Lap Timer:** volta atual, última, melhor tempo, previsão da volta e contador de voltas.
- **Pneus e Danos:** composto, temperaturas térmicas fiéis ao LMU, pressão (`bar`), desgaste por volta (`%/v`), previsão do pior pneu até o fim da corrida (com recomendação de troca) e danos de suspensão/aerodinâmica.
- **Combustível · VE:** tanque, **Energia Virtual (VE)** nativa em Hypercar/LMGT3, média das últimas 5 voltas, autonomia, pit stops restantes, fator limitante (`VE` vs `COMB.`) e recarga segura no box (`+0,5 v`).
- **Mapa da Pista:** traçado real com orientação correta (Norte para cima) e carros coloridos por classe.

### Coach IA & Spotter 3D em Português (`05 · Coach & Spotter`)
- **Spotter 3D instantâneo:** *"Carro na esquerda/direita"*, *"Ainda na esquerda/direita"*, *"Três alinhados"*, *"Livre"*, *"Acidente na frente/atrás"*, *"Bandeira amarela no setor X"*, *"Full course yellow"*, *"Bandeira azul, carro mais rápido chegando"*, *"Track limits"* e *"Furo de pneu / peça solta"*.
  - Em **Classificação (Qualy)**, onde no LMU os outros carros são fantasmas, o Spotter silencia automaticamente avisos laterais, acidentes e bandeira azul, mantendo ativos apenas alertas do seu carro (*track limits* e danos).
- **Coach IA de Telemetria:** analisa suas curvas a 125 Hz e fala dicas objetivas em português — travamento dianteiro/traseiro com sugestão de **Balanço de Freio (Brake Bias)**, soltura brusca do freio (*trail braking*), ABS excessivo, patinagem na saída, pneu frio/superaquecido e **resumo de 1 frase na reta principal** apontando a curva onde você mais perdeu tempo na volta anterior.

### Chat por Voz Offline com Tradução (`03 · Chat por Voz`)
- Segure um botão do volante (ou tecla) na pista, fale e solte — o texto é transcrito localmente (sem nuvem) e enviado automaticamente no chat do LMU.
- **3 modos na ponta do dedo:** toque rápido alterna entre **`PT → EN`** (fala em português, envia traduzido para inglês), **`PT → PT`** e **`EN → EN`**, ou configure atalhos diretos para cada idioma.
- Filtro inteligente bloqueia ruído/silêncio (`[BLANK_AUDIO]`) para nunca mandar mensagens vazias no chat.

### Análise de Voltas & Replay Pro (`Análise de Voltas`)
- Grava automaticamente suas voltas e de outros pilotos na sessão (25 Hz).
- Compare sua volta com outra volta sua, com o mais rápido da pista ou importe referências **MoTeC `.ld` / `.zip`** (alinhamento automático no mapa).
- **Top 5 Maiores Perdas** clicável, replay em tempo real com **miniaturas dos 2 carros**, modo **Zoom nos Carros** para ver traçado/linha lado a lado e gráficos sincronizados de Delta, Velocidade e Pedais.

### Treino por Trecho Offline (`06 · Treino Offline`)
- Integração supervisionada com o runtime [Sector](https://github.com/sector-lmu/Sector) (`v1.0.0`): salve qualquer ponto antes de uma curva (`F6` ou botão do volante) e volte instantaneamente (`F7`) para repetir a curva dezenas de vezes.
- Detecta automaticamente a pasta do LMU na Steam. Funciona **exclusivamente em treino offline sem EAC**; modos online são bloqueados por segurança.

---

## Atalhos Rápidos

| Atalho | Ação | Onde funciona |
| :--- | :--- | :--- |
| **`F8`** *(configurável)* | Mostrar / ocultar todos os overlays | Na pista |
| **`Ctrl + Alt + L`** | Posicionar / redimensionar painéis na tela | Global *(funciona até com o LMU fechado)* |
| **`Esc`** | Travar painéis após posicionar | Modo posicionar |
| **`Ctrl + Alt + O`** | Reabrir a janela de configurações | Global |
| **`F6` / `F7`** *(ou volante)* | Salvar ponto / Voltar ao ponto salvo | Somente Treino Offline conectado |

> **Dica:** fechar a janela de configurações no **`X`** minimiza o app para a **bandeja do Windows** (junto ao relógio) mantendo os overlays ativos na pista. Para fechar completamente, clique em **Encerrar app**.

---

## Perguntas Frequentes (FAQ)

**Os painéis não aparecem no jogo. O que fazer?**
Verifique se o Le Mans Ultimate está em modo **Janela sem Bordas (*Borderless*)** nas configurações de vídeo. Em Tela Cheia Exclusiva o Windows bloqueia qualquer overlay.

**O Assistente de Frenagem está só com um círculo tracejado escrito `REC` na 1ª volta. É normal?**
Sim! O instalador não traz tempos pessoais de terceiros. Complete **1 volta limpa** na pista (ou deixe algum piloto da mesma classe completar 1 volta na sessão) que o círculo ativa automaticamente na volta seguinte e salva essa pista/layout/classe no seu PC.

**Onde ficam salvos meus ajustes, voltas e vozes baixadas?**
Tudo fica salvo em `%LOCALAPPDATA%\ArthurLMUOverlay\` (suas configurações, voltas gravadas, pontos de frenagem e modelos de voz baixados). Atualizar ou reinstalar o app pelo `.msi` **nunca apaga** seus dados.

**Posso compilar direto do código-fonte?**
Sim! Requisitos: Windows x64 + [.NET SDK](https://dotnet.microsoft.com/download) (com suporte a `.NET Framework 4.8`).
```powershell
dotnet build LMUOverlay.csproj -c Release
dotnet run --project tests\Checks.csproj -c Release -- tests\lmu-fixture.bin
```
Para gerar o instalador `.msi` localmente com [WiX Toolset v5](https://wixtoolset.org/):
```powershell
wix build installer\ArtsLmuOverlay.wxs -ext WixToolset.UI.wixext -ext WixToolset.Util.wixext -culture pt-BR -arch x64 -o Instalar-Arts-LMU-Overlay-0.14.0.msi
```

---

## Créditos e Licenças

Consulte a pasta [`third_party/`](third_party/) para todas as licenças de componentes integrados:
- Leitura de memória compartilhada baseada no ecossistema rFactor 2 / LMU Shared Memory (MIT).
- [Sector](https://github.com/sector-lmu/Sector) `v1.0.0` empacotado sem modificações em `assets/SectorRuntime-1.0.0.zip` (MIT).
- [NAudio](https://github.com/naudio/NAudio) `2.2.1` (MIT), [whisper.cpp](https://github.com/ggml-org/whisper.cpp) (MIT) e [Piper TTS](https://github.com/rhasspy/piper) (MIT).
- Bandeiras [flag-icons](https://github.com/lipis/flag-icons) (MIT) e ícones automotivos [Simple Icons](https://simpleicons.org/) (CC0).

**Projeto independente.** Não é um produto oficial do Le Mans Ultimate nem possui vínculo com Studio 397 ou Motorsport Games.

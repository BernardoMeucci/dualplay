# DualPlay — Software Multiseat Plug-and-Play para Windows 10/11

O **DualPlay** transforma um segundo display conectado ao PC (como uma TV via HDMI ou um monitor secundário) em uma estação isolada para jogos single-player, co-op local ou emuladores — permitindo que uma pessoa jogue na TV enquanto outra usa o monitor principal normalmente (navegador, trabalho, vídeos), sem roubo de foco, sem cruzamento de cursores e sem interferência de áudio ou controles.

---

## Visão Geral

Em um PC comum com duas ou mais telas, o Windows trata todas elas como uma única sessão de foco: clicar no monitor principal pausa ou minimiza o jogo na TV, e o jogo pode prender ou puxar o cursor do mouse de volta.

O **DualPlay** resolve isso combinando:
- **Isolamento de controles** (ocultando o controle físico e espelhando um controle virtual dedicado com baixíssima latência);
- **Foco em segundo plano nativo** (mantendo o jogo na TV ativo mesmo quando você clica e digita no monitor principal);
- **Roteamento de áudio por processo** (direcionando o som do jogo para o HDMI da TV sem alterar o áudio padrão do PC);
- **Proteção transacional (*Watchdog*)** com atalho de emergência global para restaurar tudo instantaneamente.

---

## Principais Funcionalidades

### 1. Interface Visual Plug-and-Play (`DualPlay.UI`)
- Dashboard moderno em **WPF (tema escuro)** com detecção automática de monitores, saídas de áudio e dispositivos de entrada conectados.
- **Drag-and-Drop / botão "Enviar p/ TV":** associe controles, mouses ou teclados à TV com um clique e salve tudo automaticamente em perfil local (`profiles.json`).
- **Execução em instância única** com ícone na bandeja do sistema (*tray*), minimizando o uso de espaço na barra de tarefas.
- **Seletor manual de jogo alvo:** caso você tenha vários aplicativos ou janelas abertas na TV, pode escolher exatamente qual janela deve manter o foco isolado.

### 2. Isolamento de Controles com Baixa Latência (`HidHide` + `ViGEmBus`)
- Monitora dispositivos em tempo real via `WM_DEVICECHANGE`, `SetupAPI` e `GetRawInputDeviceList`, identificando controles Xbox, DualSense, DualShock 4 e genéricos (ignorando controles virtuais para evitar loops).
- Oculta o controle físico da sessão principal usando **HidHide** (para que o jogo não receba entrada duplicada nem interfira em outros aplicativos).
- Cria um controle virtual **Xbox 360** ou **DualShock 4** via **ViGEmBus** com:
  - **Taxa de leitura de 1000 Hz** (intervalo de `1 ms` com `timeBeginPeriod(1)`);
  - **Envio atômico** (`AutoSubmitReport = false`), enviando apenas quando há alteração real de estado;
  - **Reset neutro automático** em caso de desconexão do controle físico;
  - **Vibração (*rumble*) assíncrona** devolvida ao controle físico em tempo real (e zerada automaticamente ao encerrar a sessão).

### 3. Foco em Segundo Plano sem Roubar o Mouse (`DualPlay.FocusHook`)
- Módulo nativo em **C++17** com suporte tanto a jogos **64-bit (`x64`)** quanto **32-bit (`x86` / WOW64)**.
- A injeção é feita de forma elevada pelo serviço Windows (`DualPlay.Service` com `SeDebugPrivilege`), permitindo atuar mesmo em jogos executados como administrador.
- Instala hooks inline leves em `win32u.dll` e `user32.dll` (além de subclassificação `GWLP_WNDPROC`) para interceptar:
  - `ClipCursor`, `SetCursorPos` e `ShowCursor` (impedindo que o jogo prenda ou mova o cursor para a TV);
  - `GetForegroundWindow`, `GetActiveWindow` e `GetFocus` (fazendo o jogo acreditar que continua em primeiro plano);
  - `GetAsyncKeyState`, `GetKeyState` e `GetRawInputData` (evitando vazamento de comandos quando o foco está no monitor principal).
- O **`TvGameWindowDetector`** identifica automaticamente qual janela de jogo está exibida na TV (via `MonitorFromWindow`), filtrando navegadores para não anexar hooks em janelas erradas.

### 4. Roteamento Automático de Áudio HDMI (`WasapiAudioRouter`)
- Utiliza a API **WASAPI** / `IAudioPolicyConfigFactory` do Windows para vincular automaticamente os processos do jogo/sessão da TV à saída de áudio selecionada (ex.: HDMI da TV).
- O áudio do monitor principal continua saindo normalmente nos fones ou caixas de som padrão.

### 5. Isolamento Opcional de 2º Mouse e Teclado (`Interception`)
- Integração opcional com o driver **Interception** (`InterceptionInputBridge` + `TargetWindowInputInjector`) para filtrar exclusivamente os `HardwareId`s atribuídos à TV.
- Mantém um cursor virtual confinado à área da TV e envia eventos de teclado/mouse diretamente para a janela do jogo (`PostMessage`), sem mover o cursor global do monitor principal.

### 6. Estratégias de Sessão e Launchers
- **Estratégias disponíveis:**
  - `Auto`: escolhe automaticamente a melhor estratégia para o ambiente;
  - `VirtualDisplayHost`: posiciona o jogo/launcher na TV e gerencia seu `HWND`;
  - `RdpLoopback`: cria um usuário local oculto (`DualPlay_TV`) com senha gerada aleatoriamente em tempo de execução, configura credencial temporária via `cmdkey` (`TERMSRV/127.0.0.2`), consulta o `SessionId` real (`WTSQuerySessionInformation`) e enumera PIDs (`WTSEnumerateProcesses`) para vincular o áudio HDMI;
  - `Simulated`: modo simulado usado para testes e validação sem alterar dispositivos físicos.
- **Launchers integrados:** `SteamBigPicture`, `PlayniteFullscreen`, `CustomExecutable` (qualquer executável escolhido por você) ou `None` (para usar com um jogo já aberto na TV).

### 7. Segurança, Watchdog e Atalho de Emergência
- **Watchdog transacional (`SafetyWatchdogService`):** a interface envia um sinal de *heartbeat* a cada `2s` pelo Named Pipe `\\.\pipe\DualPlayIPC`. Antes de ocultar qualquer dispositivo, o `SessionOrchestrator` grava o estado em `%ProgramData%\DualPlay\recovery_state.json`.
- Em caso de fechamento inesperado, travamento ou reinício após queda de energia, o serviço desfaz automaticamente todas as alterações (reexibe dispositivos no HidHide, encerra loops ViGEm/Interception, remove hooks e restaura o áudio).
- **Atalho de emergência global:** pressione **`Ctrl + Alt + Backspace`** a qualquer momento para encerrar a sessão da TV e devolver todos os dispositivos ao monitor principal imediatamente.

### 8. Setup Automatizado (`DualPlay.Setup`)
- Verifica silenciosamente os pré-requisitos do sistema e instala dependências ausentes via `winget` (com fallback direto quando necessário).
- Copia e registra o serviço Windows (`DualPlayService`) em `%ProgramData%\DualPlay\Service`, evitando problemas de permissão ao rodar como `LocalSystem`.

---

## Arquitetura da Solução (`DualPlay.sln`)

```text
DualPlay/
├── DualPlay.sln
├── Directory.Build.props
├── scripts/
│   ├── build-all.ps1             # Compila toda a solução .NET
│   ├── build-focushook.ps1       # Compila os binários nativos x64 e x86 do FocusHook
│   ├── run-tests.ps1             # Executa a suíte de testes automatizados
│   ├── publish-standalone.ps1    # Gera o pacote self-contained pronto para uso
│   └── dev-register-service.ps1  # Registra o serviço em ambiente de desenvolvimento
├── src/
│   ├── DualPlay.Core/            # Modelos, contratos IPC, abstrações, ProfileStore e RecoveryStateStore
│   ├── DualPlay.FocusHook/       # DLLs nativas C++17 (x64 e x86) + injetor 32-bit para foco em segundo plano
│   ├── DualPlay.InputRouter/     # Descoberta PnP, HidHide, ViGEmBus 1000Hz, Interception e detector de jogos
│   ├── DualPlay.Service/         # Serviço Windows (LocalSystem), áudio WASAPI, sessão, IPC e Watchdog
│   ├── DualPlay.UI/              # Dashboard WPF escuro, Drag-and-Drop, Tray e atalho global
│   └── DualPlay.Setup/           # Verificação/instalação de drivers e registro do serviço no Windows SCM
└── tests/
    └── DualPlay.Tests/           # Testes unitários e de integração via Named Pipes
```

| Módulo | Responsabilidade |
| :--- | :--- |
| **`DualPlay.Core`** | Modelos de domínio (`DualPlayProfile`, `DisplayMonitorInfo`, `InputDeviceInfo`), contratos IPC e persistência segura em JSON. |
| **`DualPlay.InputRouter`** | Detecção Plug-and-Play, ocultação via HidHide, ponte XInput → ViGEmBus a 1000 Hz, ponte Interception, detecção de janelas na TV e gerenciamento de hooks. |
| **`DualPlay.FocusHook`** | Hooks inline nativos C++17 (`x64` e `x86` WOW64) + injetor `DualPlay.Injector.x86.exe` para impedir que o jogo roube foco ou prenda o cursor. |
| **`DualPlay.Service`** | Serviço Windows em segundo plano responsável por privilégios elevados, áudio WASAPI, estratégias de sessão, servidor Named Pipe e Watchdog. |
| **`DualPlay.UI`** | Interface gráfica Plug-and-Play, configuração visual de monitores/dispositivos, seletor de jogo alvo e atalho de emergência. |
| **`DualPlay.Setup`** | Instalador automatizado de pré-requisitos (`ViGEmBus`, `HidHide`, `Interception`) e registro do `DualPlayService`. |

---

## Pré-requisitos e Dependências

| Dependência | Obrigatório | Função | Instalação |
| :--- | :---: | :--- | :--- |
| **.NET 8 Desktop Runtime** | Não no standalone | Executar UI, Serviço e Setup em build de desenvolvimento | `winget install Microsoft.DotNet.DesktopRuntime.8` |
| **ViGEmBus** (`ViGEm.ViGEmBus`) | Sim | Emular controle virtual Xbox 360 / DualShock 4 | Automática via `DualPlay.Setup --install-missing` |
| **HidHide** (`Nefarius.HidHide`) | Sim | Ocultar o controle físico do monitor principal | Automática via `DualPlay.Setup --install-missing` |
| **Interception** | Opcional | Isolar 2º mouse/teclado (requer reinicialização) | `DualPlay.Setup --install-missing --with-interception` |
| **Virtual Display Driver** (`IddSampleDriver` / `SudoVDA`) | Opcional | Criar display virtual dedicado quando necessário | Instalador do driver WDDM |
| **MinGW `g++` + `Zig`** | Apenas para compilar | Gerar `DualPlay.FocusHook.dll` (x64), `.x86.dll` e injetor x86 | `scripts/build-focushook.ps1` |

---

## Guia Rápido de Uso

1. **Instalação inicial (uma única vez):**
   - No pacote standalone (`publish\DualPlay-win-x64\`), execute **`Instalar-Drivers-Admin.bat`** (ele solicita elevação UAC, instala **ViGEmBus** e **HidHide** e registra/inicia o `DualPlayService`).
2. **Configurar as telas:**
   - Conecte a TV via HDMI e configure o Windows no modo **Estender vídeo** (`Win + P`).
3. **Abrir o DualPlay:**
   - Execute **`Iniciar-DualPlay.bat`** ou **`DualPlay.UI.exe`**.
4. **Mapear dispositivos:**
   - Selecione o **Display TV** e a **Saída de Áudio HDMI**.
   - Arraste seu controle (ou clique em **Enviar p/ TV**).
   - Escolha o **Launcher** (`SteamBigPicture`, `PlayniteFullscreen`, executável customizado ou `None` se o jogo já estiver aberto na TV).
5. **Ativar e encerrar:**
   - Clique em **Ativar Modo DualPlay**.
   - Para encerrar a qualquer momento e restaurar tudo ao estado original, clique no botão de emergência ou pressione **`Ctrl + Alt + Backspace`**.

---

## Como Compilar, Testar e Gerar o Pacote Standalone

### Compilar o hook nativo (`x64` e `x86`)
```powershell
.\scripts\build-focushook.ps1
```

### Compilar a solução e rodar os testes
```powershell
.\scripts\build-all.ps1
.\scripts\run-tests.ps1
```

### Publicar o pacote standalone (self-contained para Windows x64)
```powershell
dotnet restore DualPlay.sln -r win-x64
.\scripts\publish-standalone.ps1
```
O pacote gerado em `publish\DualPlay-win-x64\` não exige .NET pré-instalado e inclui:
- `Instalar-Drivers-Admin.bat` (instala drivers e registra o serviço com UAC);
- `Instalar-Drivers.ps1` (script executado pelo instalador elevado);
- `Iniciar-DualPlay.bat` / `DualPlay.UI.exe` (abre o dashboard diretamente).

---

## Dicas, Escopo e Limitações

- **Recomendação nos jogos:** sempre que possível, configure o jogo para rodar em modo **Janela sem Bordas (*Borderless Windowed*)** na TV. Isso evita que o Windows minimize o jogo ao perder foco nativo do sistema operacional.
- **Escopo suportado:** jogos single-player, co-op local, jogos offline e emuladores.
- **Compatibilidade com anti-cheat:** o DualPlay **não é compatível** com jogos que usam anti-cheat em nível de kernel (como Vanguard, Easy Anti-Cheat ou BattlEye), pois esses sistemas bloqueiam injeção de hooks em memória por segurança. O projeto não tenta contornar nenhum anti-cheat.
- **Hardware suportado:** em alguns jogos mais antigos ou motores específicos, o comportamento de foco em segundo plano pode variar; use o seletor manual de jogo alvo no dashboard quando necessário.

---

## Arquivos de Log e Configuração

| Caminho | Descrição |
| :--- | :--- |
| `%AppData%\DualPlay\profiles.json` | Perfis salvos automaticamente (display, áudio, dispositivos e opções). |
| `%AppData%\DualPlay\dualplay-ui.log` | Log de diagnóstico da interface gráfica. |
| `%ProgramData%\DualPlay\recovery_state.json` | Estado transacional usado pelo Watchdog para rollback seguro. |
| `%ProgramData%\DualPlay\Service\` | Binários do `DualPlayService` registrados com privilégio `LocalSystem`. |

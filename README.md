# DualPlay — Software Multiseat Plug-and-Play para Windows 10/11

O **DualPlay** transforma um segundo display conectado ao PC (como uma TV via HDMI ou monitor secundário) em uma estação isolada para jogos single-player, co-op local ou emuladores, mantendo o monitor principal totalmente livre para trabalho, navegação ou vídeos — sem roubo de foco, cruzamento de cursores ou vazamento de áudio e controles.

---

## 1. Arquitetura da Solução (`DualPlay.sln`)

```text
DualPlay/
├── DualPlay.sln
├── Directory.Build.props
├── scripts/
│   ├── build-all.ps1
│   ├── run-tests.ps1
│   ├── publish-standalone.ps1
│   └── dev-register-service.ps1
├── src/
│   ├── DualPlay.Core/          # Modelos, contratos IPC, abstrações, ProfileStore e RecoveryStateStore
│   ├── DualPlay.InputRouter/   # SetupAPI/RawInput PnP, HidHide, ViGEmBus + XInput 250Hz, Interception e TargetWindowInputInjector
│   ├── DualPlay.Service/       # Serviço Windows (LocalSystem), WASAPI Audio, Display, Sessão, IPC e Watchdog
│   ├── DualPlay.UI/            # Dashboard WPF Fluent Dark, Drag-and-Drop, Tray e Hotkey Ctrl+Alt+Backspace
│   └── DualPlay.Setup/         # Verificação e instalação silenciosa de drivers + registro no Windows SCM
└── tests/
    └── DualPlay.Tests/         # Testes unitários e de integração real via Named Pipes
```

### Fluxo Plug-and-Play e Segurança (*Safety Watchdog*)
1. **Monitoramento Plug-and-Play (`DualPlay.InputRouter`):** `Win32DeviceDiscoveryService` combina `WM_DEVICECHANGE`, `SetupAPI` e `GetRawInputDeviceList` para detectar controles (Xbox, DualSense, DualShock 4, Genéricos), mouses e teclados em tempo real, ignorando dispositivos virtuais (`ViGEmBus`) para evitar loops.
2. **Ocultação + Repasse em Tempo Real (XInput → ViGEmBus + Rumble):**
   - `SessionOrchestrator` grava `recovery_state.json` em `%ProgramData%\DualPlay\` antes de alterar qualquer dispositivo.
   - `HidHideController` oculta o controle físico da sessão principal.
   - `ViGEmGamepadService` + `GamepadForwardingLoop` leem o controle físico via `XInputPhysicalGamepadReader` (~250Hz), espelham botões, gatilhos e analógicos via `GamepadStateMapper` no controle virtual Xbox 360 / DualShock 4 e devolvem vibração (*rumble*) em tempo real (zerando os motores automaticamente ao encerrar).
3. **Injetor de Entrada para 2º Mouse/Teclado (`InterceptionInputBridge` + `TargetWindowInputInjector`):**
   - Filtra exclusivamente os `HardwareId`s atribuídos à TV, mantém o cursor virtual confinado às coordenadas do Monitor 2 e injeta teclado/mouse (`PostMessage`) diretamente na janela da TV sem mover o cursor global.
   - Intercepta `Ctrl + Alt + Backspace` em nível de driver para parada de emergência imediata.
4. **Estratégias de Sessão e Áudio HDMI (`WasapiAudioRouter`):**
   - `VirtualDisplaySessionStrategy` posiciona o launcher na TV e captura seu `HWND` para injeção.
   - `RdpLoopbackSessionStrategy` provisiona credencial automática via `cmdkey` (`TERMSRV/127.0.0.2`), consulta o `SessionId` real (`WTSQuerySessionInformation`) e enumera PIDs da sessão (`WTSEnumerateProcesses`) para vincular o áudio HDMI via `IAudioPolicyConfigFactory`.
5. **Watchdog & Rollback Automático (`SafetyWatchdogService`):**
   - A UI envia `Heartbeat` a cada `2s` pelo Named Pipe `\\.\pipe\DualPlayIPC`.
   - Em crash, timeout ou reinício após queda de energia, o Watchdog executa rollback transacional (`UnhideAllAsync`, encerramento dos loops ViGEm/Interception e restauração do áudio).

---

## 2. Pré-requisitos e Setup Automatizado

| Dependência | Obrigatório | Função | Instalação |
| :--- | :---: | :--- | :--- |
| **.NET 8 Desktop Runtime** | Sim (não exigido no pacote standalone) | Execução da UI, Serviço e Setup | `winget install Microsoft.DotNet.DesktopRuntime.8` |
| **ViGEmBus** (`ViGEm.ViGEmBus`) | Sim | Controle virtual Xbox 360 / DualShock 4 | `DualPlay.Setup --install-missing` |
| **HidHide** (`Nefarius.HidHide`) | Sim | Ocultar controle físico do monitor principal | `DualPlay.Setup --install-missing` |
| **Interception** | Opcional | Isolar 2º mouse/teclado (requer reinicialização) | `DualPlay.Setup --install-missing --with-interception` |
| **Virtual Display Driver** (`IddSampleDriver` / `SudoVDA`) | Opcional | Criar display virtual dedicado quando necessário | Instalador do driver WDDM |

---

## 3. Como Compilar, Testar e Publicar Standalone

### Compilar e Testar
```powershell
.\scripts\build-all.ps1
.\scripts\run-tests.ps1
```

### Gerar Pacote Plug-and-Play Standalone (Duplo Clique)
```powershell
dotnet restore DualPlay.sln -r win-x64
.\scripts\publish-standalone.ps1
```
Isso gera a pasta `publish\DualPlay-win-x64\` (self-contained para `win-x64`, sem depender de `DOTNET_ROOT` ou runtime pré-instalado), contendo:
- `Instalar-Drivers-Admin.bat`: instala ViGEmBus/HidHide e registra o `DualPlayService` com elevação UAC automática.
- `Iniciar-DualPlay.bat` / `DualPlay.UI.exe`: abre o dashboard pronto para uso com duplo clique.

---

## 4. Como Testar o Fluxo Completo em 2 Monitores

1. Execute `publish\DualPlay-win-x64\Instalar-Drivers-Admin.bat` (na primeira vez) para instalar **ViGEmBus** + **HidHide** e iniciar o `DualPlayService`.
2. Conecte a TV via HDMI (Windows em modo **Estender vídeo**) e abra `DualPlay.UI.exe`.
3. Arraste ou clique em **Enviar p/ TV** no seu controle (Xbox/DualSense), selecione a saída de áudio HDMI e o launcher (`SteamBigPicture`, `PlayniteFullscreen` ou executável customizado).
4. Clique em **Ativar Modo DualPlay** e teste o retorno imediato pressionando **`Ctrl + Alt + Backspace`**.

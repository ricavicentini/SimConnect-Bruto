# SimConnect Bruto

Aplicação web para Microsoft Flight Simulator 2024 (MSFS 2024) com HUD de voo funcional e configurável, comandos integrados ao simulador via SimConnect e monitoramento de controles físicos conectados ao PC, incluindo dispositivos Logitech, como o HOTAS X56.

O servidor roda no Windows e disponibiliza a interface pelo navegador do PC, celular ou tablet na mesma rede local.

## Funcionalidades

### HUD de voo configurável

- Indicadores de compensação (trim) do leme, aileron e profundor, com botões para zerar os ajustes.
- Indicador do ângulo dos flaps.
- Indicadores da posição do trem de pouso, luzes de pouso, táxi, navegação e estrobo, além do freio de estacionamento.
- Painel interativo do piloto automático com modos AP, HDG, NAV, APR, ALT e VS.
- Seletores de proa, altitude e velocidade vertical, ajustáveis pelos botões, pela roda do mouse ou por digitação.
- Opção de centralizar automaticamente o leme ao soltar os botões associados no perfil de controle selecionado.

Use **Editar HUD** para adicionar, remover e reposicionar componentes em uma grade de três colunas. O layout é salvo no navegador e recuperado na próxima visita.

Os indicadores e comandos disponíveis dependem dos dados e eventos suportados pela aeronave em uso.

### Monitoramento de controles físicos

- Detecção automática de dispositivos de voo via DirectInput, incluindo o Logitech HOTAS X56, yokes, manetes de potência e joysticks.
- Organização dos dispositivos em abas por tipo de controle.
- Visualização do estado de até 128 botões por dispositivo e da direção do primeiro seletor POV (hat switch), quando disponível.
- Histórico de eventos de pressionamento e soltura para identificar os botões físicos.
- Funcionamento independente do simulador, permitindo identificar os controles mesmo com o MSFS fechado.

### Perfis de controle do MSFS 2024

- Leitura dos perfis salvos localmente pelo MSFS 2024 na pasta WGS.
- Identificação das funções atribuídas aos botões e filtro pela aeronave em uso.
- Exportação das atribuições de botões como um novo perfil XML ou para outro perfil do mesmo dispositivo.
- Importação manual do XML exportado em **Configurações → Controles** no simulador.

## Requisitos

- Windows x64.
- SDK do .NET 10.
- Microsoft Flight Simulator 2024 e DLL nativa de 64 bits do SimConnect para as funções integradas ao simulador. O instalador do SDK do simulador fica no menu **Help** do **Developer Mode**. [Instruções oficiais](https://docs.flightsimulator.com/msfs2024/retail/devmode/menus/help/).

## Rodar no PC

1. Abra o PowerShell na pasta do projeto e execute:

```powershell
dotnet run
```

2. Abra [http://localhost:5000](http://localhost:5000). A porta efetiva também aparece no terminal.
3. Para usar o painel de voo, abra o MSFS 2024, carregue uma aeronave (por exemplo, o TBM 930) e entre em **HUDs**.
4. Para detectar e identificar os botões dos dispositivos conectados ao PC, entre em **Controles**, selecione a aba correspondente e pressione os botões que deseja identificar.

Se o SDK foi instalado em outra pasta, indique a DLL nativa de 64 bits antes de iniciar:

```powershell
$env:SIMCONNECT_DLL = 'D:\MSFS 2024 SDK\SimConnect SDK\lib\SimConnect.dll'
dotnet run
```

## Abrir no celular ou tablet

Inicie com o endereço IPv4 do PC na rede local, que pode ser consultado com `ipconfig`. Use o mesmo endereço no navegador do dispositivo móvel, conectado à mesma rede. Se o Windows solicitar acesso pelo firewall, selecione a rede privada.

```powershell
# Use o endereço do seu PC no lugar do exemplo.
dotnet run -- --urls http://192.168.1.23:5000
```

Nesse exemplo, acesse **http://192.168.1.23:5000** no navegador do celular ou tablet.

## Tecnologias

- ASP.NET Core e C# (.NET 10).
- SimConnect para leitura de SimVars e envio de comandos ao simulador.
- Vortice.DirectInput para detecção e leitura de controles físicos.
- HTML, CSS e JavaScript para a interface web e a configuração do HUD.

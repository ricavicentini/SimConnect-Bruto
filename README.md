# SimConnect bruto

Prova de conceito para observar as atualizações do SimConnect no navegador. Depois da primeira amostra, o Flight Simulator envia um novo conjunto de valores quando detecta uma mudança na checagem feita a cada segundo. A página mostra as últimas 30 amostras com o horário de recebimento, os nomes das SimVars e as unidades solicitadas.

## Rodar no PC

1. Use Windows x64 com o SDK do .NET 10. No Flight Simulator 2024, o instalador do SDK do simulador fica no menu **Help** do **Developer Mode**. [Instruções oficiais](https://docs.flightsimulator.com/msfs2024/retail/devmode/menus/help/)
2. Com o simulador aberto e o TBM 930 carregado, abra o PowerShell na pasta do projeto e execute o comando abaixo.

```powershell
dotnet run
```

3. Abra [http://localhost:5000](http://localhost:5000) e entre em **HUDs** para acompanhar as variáveis e testar o botão **Centralizar** do compensador do leme. A porta efetiva também aparece no terminal.
4. Entre em **Controles** para ver os botões dos dispositivos conectados ao PC. Pressione e solte um botão para identificar o número dele no histórico. Essa tela funciona com o simulador fechado.

Se o SDK foi instalado em outra pasta, indique a DLL nativa de 64 bits antes de iniciar.

```powershell
$env:SIMCONNECT_DLL = 'D:\MSFS 2024 SDK\SimConnect SDK\lib\SimConnect.dll'
dotnet run
```

## Abrir no celular

Inicie com o endereço IPv4 do PC na rede local, que pode ser consultado com `ipconfig`. Use o mesmo endereço no navegador do celular, conectado à mesma rede. Se o Windows solicitar acesso pelo firewall, selecione a rede privada.

```powershell
# Use o endereço do seu PC no lugar do exemplo.
dotnet run -- --urls http://192.168.1.23:5000
```

As amostras mostram as variáveis de estado solicitadas, como o índice da alavanca e o ângulo do flap. Um acionamento mais curto do que o intervalo de coleta pode passar entre duas amostras.

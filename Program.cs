using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHostedService<SimConnectReader>();
builder.Services.AddSingleton<Readings>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals);

var app = builder.Build();
app.MapGet("/", () => Results.Content("""
    <!doctype html>
    <html lang="pt-BR">
    <meta charset="utf-8">
    <meta name="viewport" content="width=device-width, initial-scale=1">
    <title>SimConnect bruto</title>
    <style>
        #status { overflow-wrap: anywhere; }
        #status.error { color: #b00020; }
        #variables {
            display: grid;
            grid-template-columns: repeat(auto-fit, minmax(min(100%, 24rem), 1fr));
            gap: 1rem;
        }
        .variable { border: 1px solid #ccc; border-radius: 0.5rem; padding: 1rem; }
        .variable h2 { font-size: 1rem; margin: 0 0 0.25rem; }
        .variable pre { margin-bottom: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
    </style>
    <h1>SimConnect bruto</h1>
    <p id="status" role="status">Conectando…</p>
    <div id="variables"></div>
    <script>
    const statusLine = document.querySelector('#status');
    const variables = document.querySelector('#variables');

    function renderVariable(name, unit, samples) {
        const group = document.createElement('div');
        group.className = 'variable';
        const heading = document.createElement('h2');
        heading.textContent = name;
        const unitLabel = document.createElement('small');
        unitLabel.textContent = unit;
        const history = document.createElement('pre');
        history.textContent = samples.map(({ receivedAt, values }) =>
            `${receivedAt}  ${values[name]}`).join('\n');
        group.append(heading, unitLabel, history);
        return group;
    }

    async function refresh() {
        try {
            const response = await fetch('/samples', { cache: 'no-store' });
            if (!response.ok) throw new Error(response.status);
            const { status, isError, units, samples } = await response.json();
            statusLine.textContent = status;
            statusLine.classList.toggle('error', isError);
            variables.replaceChildren(...Object.entries(units).map(([name, unit]) =>
                renderVariable(name, unit, samples)));
        } catch {
            statusLine.textContent = 'Sem conexão com o programa no PC. Tentando novamente…';
            statusLine.classList.remove('error');
            variables.replaceChildren();
        } finally {
            setTimeout(refresh, 1000);
        }
    }
    refresh();
    </script>
    </html>
    """, "text/html; charset=utf-8"));
app.MapGet("/samples", (Readings readings) => readings.Snapshot());
app.Run();

sealed class Readings
{
    internal static readonly (string Name, string Unit)[] Variables =
    [
        ("FLAPS HANDLE INDEX", "Number"),
        ("TRAILING EDGE FLAPS LEFT ANGLE", "Radians"),
        ("ELEVATOR TRIM POSITION", "Radians"),
        ("RUDDER TRIM", "Radians"),
        ("AILERON TRIM PCT", "Percent Over 100")
    ];

    private readonly Queue<Sample> samples = new();
    private readonly object gate = new();
    private string status = "Procurando o simulador…";
    private bool isError;

    public void SetStatus(string value, bool isError = false)
    {
        lock (gate)
        {
            status = value;
            this.isError = isError;
        }
    }

    public void Add(Sample sample)
    {
        lock (gate)
        {
            status = "Recebendo dados do SimConnect";
            isError = false;
            if (samples.Count == 30)
                samples.Dequeue();
            samples.Enqueue(sample);
        }
    }

    public object Snapshot()
    {
        lock (gate)
            return new
            {
                Status = status,
                IsError = isError,
                Units = Variables.ToDictionary(variable => variable.Name, variable => variable.Unit),
                Samples = samples.Reverse().ToArray()
            };
    }
}

sealed record Sample(DateTimeOffset ReceivedAt, Dictionary<string, double> Values);

sealed class SimConnectReader(Readings readings) : BackgroundService
{
    private const uint RequestId = 1;
    private const uint DefinitionId = 1;
    private const uint UserAircraft = 0;
    private const uint OncePerSecond = 4;
    private const uint Changed = 1;
    private const uint Float64 = 4;
    private const int HeaderSize = 12;
    private const int ExceptionSize = HeaderSize + 3 * sizeof(uint);
    private const int DataOffset = HeaderSize + 7 * sizeof(uint);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        InstallDllResolver();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReadSession(stoppingToken);
                readings.SetStatus("Simulador desconectado. Tentando novamente…");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (DllNotFoundException)
            {
                ReportError("SimConnect.dll indisponível. Confira a configuração no README.");
                return;
            }
            catch (Exception error) when (error is BadImageFormatException or EntryPointNotFoundException)
            {
                ReportError("DLL incompatível. Use a SimConnect.dll de 64 bits do SDK.");
                return;
            }
            catch (InvalidOperationException error)
            {
                ReportError(error.Message);
            }

            await Task.Delay(2000, stoppingToken);
        }
    }

    private async Task ReadSession(CancellationToken stoppingToken)
    {
        int result = SimConnect_Open(out var handle, "SimConnect Bruto", IntPtr.Zero, 0, IntPtr.Zero, 0);
        Check(result, "Aguardando o Flight Simulator");

        try
        {
            var sentCalls = new Dictionary<uint, string>();
            foreach (var variable in Readings.Variables)
            {
                var call = $"SimConnect_AddToDataDefinition(\"{variable.Name}\", \"{variable.Unit}\")";
                CheckAndTrack(SimConnect_AddToDataDefinition(handle, DefinitionId, variable.Name, variable.Unit,
                    Float64, 0, uint.MaxValue), call);
            }

            CheckAndTrack(SimConnect_RequestDataOnSimObject(handle, RequestId, DefinitionId, UserAircraft,
                OncePerSecond, Changed, 0, 0, 0),
                $"SimConnect_RequestDataOnSimObject(requestId={RequestId}, definitionId={DefinitionId})");
            readings.SetStatus("Conectado. Aguardando a primeira amostra…");

            while (!stoppingToken.IsCancellationRequested)
            {
                while (SimConnect_GetNextDispatch(handle, out var message, out var length) == 0
                    && message != IntPtr.Zero && length >= HeaderSize)
                {
                    var kind = (MessageKind)Marshal.ReadInt32(message, 8);
                    if (kind == MessageKind.Quit)
                        return;

                    if (kind == MessageKind.Exception && length >= ExceptionSize)
                        ReportException(message, sentCalls);

                    if (kind == MessageKind.SimObjectData)
                        ReadSample(message, length);
                }

                await Task.Delay(100, stoppingToken);
            }

            void CheckAndTrack(int result, string call)
            {
                Check(result, $"Falha em {call}");
                if (SimConnect_GetLastSentPacketID(handle, out var sendId) == 0 && sendId != 0)
                    sentCalls[sendId] = call;
            }
        }
        finally
        {
            SimConnect_Close(handle);
        }
    }

    private void ReportException(IntPtr message, Dictionary<uint, string> sentCalls)
    {
        var code = unchecked((uint)Marshal.ReadInt32(message, HeaderSize));
        var sendId = unchecked((uint)Marshal.ReadInt32(message, HeaderSize + sizeof(uint)));
        var index = unchecked((uint)Marshal.ReadInt32(message, HeaderSize + 2 * sizeof(uint)));
        sentCalls.TryGetValue(sendId, out var call);

        var detail = $"SIMCONNECT_RECV_EXCEPTION (dwException={code}, dwSendID={sendId}, dwIndex={index})";
        if (call is not null)
            detail += $" em {call}";

        ReportError(detail);
    }

    private void ReportError(string detail)
    {
        Console.Error.WriteLine(detail);
        Debug.WriteLine(detail);
        readings.SetStatus(detail, isError: true);
    }

    private void ReadSample(IntPtr message, uint length)
    {
        int count = Readings.Variables.Length;
        if (length < DataOffset + count * sizeof(double)
            || Marshal.ReadInt32(message, HeaderSize) != RequestId
            || Marshal.ReadInt32(message, DataOffset - sizeof(uint)) != count)
            return;

        var values = new double[count];
        Marshal.Copy(IntPtr.Add(message, DataOffset), values, 0, count);
        var namedValues = new Dictionary<string, double>(count);
        for (int index = 0; index < count; index++)
            namedValues.Add(Readings.Variables[index].Name, values[index]);

        readings.Add(new Sample(DateTimeOffset.UtcNow, namedValues));
    }

    private static void Check(int result, string message)
    {
        if (result < 0)
            throw new InvalidOperationException($"{message} (HRESULT 0x{result:X8}).");
    }

    private static void InstallDllResolver()
    {
        NativeLibrary.SetDllImportResolver(typeof(SimConnectReader).Assembly, (name, _, _) =>
        {
            if (name != "SimConnect.dll")
                return IntPtr.Zero;

            var configured = Environment.GetEnvironmentVariable("SIMCONNECT_DLL");
            if (!string.IsNullOrWhiteSpace(configured))
                return NativeLibrary.Load(Path.GetFullPath(configured));

            var besideProject = Path.Combine(Directory.GetCurrentDirectory(), name);
            if (File.Exists(besideProject))
                return NativeLibrary.Load(besideProject);

            var sdk = Path.Combine(@"C:\MSFS 2024 SDK", "SimConnect SDK", "lib", name);
            return File.Exists(sdk) ? NativeLibrary.Load(sdk) : IntPtr.Zero;
        });
    }

    private enum MessageKind { Exception = 1, Quit = 3, SimObjectData = 8 }

    [DllImport("SimConnect.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int SimConnect_Open(out IntPtr handle, string name, IntPtr window,
        uint messageId, IntPtr eventHandle, uint configIndex);

    [DllImport("SimConnect.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int SimConnect_AddToDataDefinition(IntPtr handle, uint definitionId,
        string variable, string units, uint type, float epsilon, uint datumId);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_RequestDataOnSimObject(IntPtr handle, uint requestId,
        uint definitionId, uint objectId, uint period, uint flags, uint origin, uint interval, uint limit);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_GetNextDispatch(IntPtr handle, out IntPtr message, out uint length);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_GetLastSentPacketID(IntPtr handle, out uint sendId);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_Close(IntPtr handle);
}

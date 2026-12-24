using System.Diagnostics;
using System.Runtime.InteropServices;

sealed class SimConnectSession(Readings readings, SimConnectReader reader, SimConnectWriter writer,
    ILogger<SimConnectSession> logger) : BackgroundService
{
    internal const int HeaderSize = 12;
    private const int ExceptionSize = HeaderSize + 3 * sizeof(uint);
    private readonly Dictionary<uint, string> sentCalls = new();
    private uint lastCommandPacket;

    internal IntPtr Handle { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        InstallDllResolver();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunSession(stoppingToken);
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

    private async Task RunSession(CancellationToken stoppingToken)
    {
        Check(SimConnect_Open(out var handle, "SimConnect Bruto", IntPtr.Zero, 0, IntPtr.Zero, 0),
            "Aguardando o Flight Simulator");
        Handle = handle;
        sentCalls.Clear();
        lastCommandPacket = 0;
        try
        {
            reader.RequestTelemetry(this);
            writer.MapCenterEvents(this);
            try
            {
                writer.MapAutopilotEvents(this);
                reader.RequestAutopilot(this);
            }
            catch (InvalidOperationException error)
            {
                logger.LogWarning("{Message}", error.Message);
            }
            reader.RequestAircraftIdentity(this);
            reader.BeginSession();
            writer.BeginSession();

            while (!stoppingToken.IsCancellationRequested)
            {
                if (!reader.ReadAvailable(this))
                    return;

                if (writer.ProcessNext(this))
                    await Task.Delay(100, stoppingToken);
            }
        }
        finally
        {
            reader.EndSession();
            writer.EndSession();
            SimConnect_Close(handle);
            Handle = IntPtr.Zero;
        }
    }

    internal bool TryReadMessage(out IntPtr message, out uint length, out MessageKind kind)
    {
        while (SimConnect_GetNextDispatch(Handle, out message, out length) == 0
            && message != IntPtr.Zero && length >= HeaderSize)
        {
            kind = (MessageKind)Marshal.ReadInt32(message, 8);
            if (kind != MessageKind.Exception)
                return true;

            if (length >= ExceptionSize)
                ReportException(message);
        }

        kind = default;
        return false;
    }

    internal uint CheckAndTrack(int result, string call)
    {
        Check(result, $"Falha em {call}");
        if (SimConnect_GetLastSentPacketID(Handle, out var sendId) == 0 && sendId != 0)
        {
            sentCalls[sendId] = call;
            return sendId;
        }
        return 0;
    }

    internal void TrackCommand(int result, string eventName)
    {
        sentCalls.Remove(lastCommandPacket);
        lastCommandPacket = CheckAndTrack(result, eventName);
    }

    private void ReportException(IntPtr message)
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

    internal void ReportError(string detail)
    {
        Console.Error.WriteLine(detail);
        Debug.WriteLine(detail);
        readings.SetStatus(detail, isError: true);
    }

    private static void Check(int result, string message)
    {
        if (result < 0)
            throw new InvalidOperationException($"{message} (HRESULT 0x{result:X8}).");
    }

    private static void InstallDllResolver()
    {
        NativeLibrary.SetDllImportResolver(typeof(SimConnectSession).Assembly, (name, _, _) =>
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

    internal enum MessageKind { Exception = 1, Quit = 3, SimObjectData = 8, SystemState = 15 }

    [DllImport("SimConnect.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int SimConnect_Open(out IntPtr handle, string name, IntPtr window,
        uint messageId, IntPtr eventHandle, uint configIndex);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_GetNextDispatch(IntPtr handle, out IntPtr message, out uint length);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_GetLastSentPacketID(IntPtr handle, out uint sendId);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_Close(IntPtr handle);
}

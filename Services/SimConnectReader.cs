using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;

sealed class SimConnectReader(Readings readings, RudderRelease rudderRelease, ILogger<SimConnectReader> logger) : BackgroundService
{
    private const uint RequestId = 1;
    private const uint DefinitionId = 1;
    private const uint AircraftRequestId = 2;
    private const uint AircraftDefinitionId = 2;
    private const uint AircraftPathRequestId = 3;
    private const uint SimulationStateRequestId = 4;
    private const uint HudRequestId = 5;
    private const uint HudDefinitionId = 3;
    private const uint AutopilotRequestId = 6;
    private const uint AutopilotDefinitionId = 4;
    private const uint UserAircraft = 0;
    private const uint OncePerSecond = 4;
    private const uint SimFrame = 3;
    private const uint Changed = 1;
    private const uint HighestPriority = 1;
    private const uint GroupIdIsPriority = 0x10;
    private const int HeaderSize = 12;
    private const int ExceptionSize = HeaderSize + 3 * sizeof(uint);
    private const int DataOffset = HeaderSize + 7 * sizeof(uint);
    private const int SystemStateTextOffset = HeaderSize + 3 * sizeof(uint);
    private const string CommandUnavailable = "Comando indisponível. Verifique a conexão ou tente novamente.";
    private const string AutopilotUnavailable = "Piloto automático indisponível para a aeronave atual.";
    private static readonly Dictionary<CenterEvent, string> CenterEvents = new()
    {
        [CenterEvent.RudderTrim] = "RUDDER_TRIM_SET",
        [CenterEvent.Rudder] = "RUDDER_CENTER",
        [CenterEvent.AileronTrim] = "AILERON_TRIM_SET",
        [CenterEvent.ElevatorTrim] = "ELEVATOR_TRIM_SET"
    };
    private volatile ChannelWriter<SimulatorCommand>? simulatorCommands;

    public bool CenterAvailable => simulatorCommands is not null;

    public Task<string?> CenterTrim(CenterEvent centerEvent, CancellationToken cancellationToken) =>
        SendCommand(CenterEvents[centerEvent], 0, cancellationToken);

    public Task<string?> SetAutopilot(string eventName, uint data, string? slot, CancellationToken cancellationToken) =>
        readings.CurrentAircraft is { } aircraft && readings.AutopilotSlot(aircraft, slot) is not null
            ? SendCommand(eventName, data, cancellationToken, requiredAircraft: aircraft, referenceSlot: slot)
            : Task.FromResult<string?>(AutopilotUnavailable);

    private async Task<string?> SendCommand(string eventName, uint data, CancellationToken cancellationToken,
        AircraftIdentity? requiredAircraft = null, string? referenceSlot = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var command = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => command.TrySetCanceled(cancellationToken));
        if (simulatorCommands?.TryWrite(new SimulatorCommand(eventName, data, command,
            RequiredAircraft: requiredAircraft, ReferenceSlot: referenceSlot)) != true)
            return CommandUnavailable;

        return await command.Task;
    }

    public void QueueRudderRelease(ReleaseRule rule)
    {
        var aircraft = readings.CurrentAircraft;
        if (rule.CanRun(aircraft))
            simulatorCommands?.TryWrite(new SimulatorCommand(CenterEvents[CenterEvent.Rudder], 0, null, rule, aircraft));
    }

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

        var commands = Channel.CreateBounded<SimulatorCommand>(1);
        try
        {
            var sentCalls = new Dictionary<uint, string>();
            RequestSamples(SimVariables.Readings, RequestId, DefinitionId, OncePerSecond, 0);
            RequestSamples(SimVariables.Hud, HudRequestId, HudDefinitionId, SimFrame, 2);
            var eventIds = new Dictionary<string, uint>();
            foreach (var (centerEvent, name) in CenterEvents)
                MapEvent(name, (uint)centerEvent);
            try
            {
                uint eventId = 100;
                foreach (var name in Autopilot.Events)
                    MapEvent(name, eventId++);
                RequestSamples(SimVariables.Autopilot, AutopilotRequestId, AutopilotDefinitionId, SimFrame, 8, flags: 0);
            }
            catch (InvalidOperationException error)
            {
                logger.LogWarning("{Message}", error.Message);
            }
            RequestAircraftIdentity();
            readings.BeginSession();
            simulatorCommands = commands.Writer;

            uint lastCommandPacket = 0;
            long nextAircraftPoll = 0;
            var aircraftTitle = "";
            var aircraftCategory = "";
            var aircraftPath = "";
            var inFlight = false;
            while (!stoppingToken.IsCancellationRequested)
            {
                var now = Environment.TickCount64;
                if (now >= nextAircraftPoll)
                {
                    SimConnect_RequestSystemState(handle, AircraftPathRequestId, "AircraftLoaded");
                    SimConnect_RequestSystemState(handle, SimulationStateRequestId, "Sim");
                    nextAircraftPoll = now + 2000;
                }

                var aircraftChanged = false;
                Sample? autopilotSample = null;
                while (SimConnect_GetNextDispatch(handle, out var message, out var length) == 0
                    && message != IntPtr.Zero && length >= HeaderSize)
                {
                    var kind = (MessageKind)Marshal.ReadInt32(message, 8);
                    if (kind == MessageKind.Quit)
                        return;

                    if (kind == MessageKind.Exception && length >= ExceptionSize)
                        ReportException(message, sentCalls);

                    if (kind == MessageKind.SystemState && length >= SystemStateTextOffset + 260)
                    {
                        var request = Marshal.ReadInt32(message, HeaderSize);
                        if (request == AircraftPathRequestId)
                            aircraftPath = ReadText(message, SystemStateTextOffset, 260);
                        else if (request == SimulationStateRequestId)
                            inFlight = Marshal.ReadInt32(message, HeaderSize + sizeof(uint)) == 1;
                        aircraftChanged = true;
                    }

                    if (kind == MessageKind.SimObjectData && length >= DataOffset)
                    {
                        var request = Marshal.ReadInt32(message, HeaderSize);
                        if (request == AircraftRequestId)
                        {
                            if (length < DataOffset + 256 + 32)
                                continue;
                            aircraftTitle = ReadText(message, DataOffset, 256);
                            aircraftCategory = ReadText(message, DataOffset + 256, 32);
                            aircraftChanged = true;
                        }
                        else if (request == RequestId && ReadSample(message, length, SimVariables.Readings) is { } sample)
                        {
                            readings.Add(sample);
                        }
                        else if (request == HudRequestId && ReadSample(message, length, SimVariables.Hud) is { } hud)
                        {
                            readings.AddHud(hud);
                        }
                        else if (request == AutopilotRequestId)
                        {
                            autopilotSample = ReadSample(message, length, SimVariables.Autopilot);
                        }
                    }
                }

                var previousAircraft = readings.CurrentAircraft;
                var currentAircraft = previousAircraft;
                if (aircraftChanged)
                    currentAircraft = inFlight && aircraftTitle.Length > 0
                        ? AircraftIdentity.FromPath(aircraftTitle, aircraftCategory, aircraftPath)
                        : null;
                if (currentAircraft != previousAircraft)
                {
                    readings.SetAutopilotSample(null);
                    readings.CurrentAircraft = currentAircraft;
                }
                else if (currentAircraft is not null && autopilotSample is not null)
                {
                    readings.SetAutopilotSample(autopilotSample);
                }

                if (commands.Reader.TryRead(out var command) && command.Completion?.Task.IsCompleted != true
                    && (command.Rule is null || (ReferenceEquals(command.Rule, rudderRelease.Current)
                        && command.Aircraft == currentAircraft)))
                {
                    try
                    {
                        var slot = command.RequiredAircraft is { } aircraft
                            ? readings.AutopilotSlot(aircraft, command.ReferenceSlot) : 0;
                        if (slot is null)
                        {
                            command.Completion?.TrySetResult(AutopilotUnavailable);
                            continue;
                        }

                        var eventName = command.Event;
                        var eventId = eventIds[eventName];
                        var sendResult = command.ReferenceSlot is null
                            ? SimConnect_TransmitClientEvent(handle, UserAircraft, eventId, command.Data,
                                HighestPriority, GroupIdIsPriority)
                            : SimConnect_TransmitClientEvent_EX1(handle, UserAircraft, eventId,
                                HighestPriority, GroupIdIsPriority, command.Data, slot.Value, 0, 0, 0);
                        if (sendResult >= 0)
                        {
                            sentCalls.Remove(lastCommandPacket);
                            lastCommandPacket = CheckAndTrack(sendResult, eventName);
                            command.Completion?.TrySetResult(null);
                            if (command.Rule is not null)
                                logger.LogInformation("RUDDER_CENTER enviado na soltura do botão do leme.");
                        }
                        else
                        {
                            var error = $"Falha ao enviar {eventName} (HRESULT 0x{sendResult:X8}).";
                            if (command.Completion is not null)
                                command.Completion.TrySetResult(error);
                            else
                                ReportError(error);
                        }
                    }
                    finally
                    {
                        command.Completion?.TrySetResult(CommandUnavailable);
                    }
                }

                await Task.Delay(100, stoppingToken);
            }

            uint CheckAndTrack(int result, string call)
            {
                Check(result, $"Falha em {call}");
                if (SimConnect_GetLastSentPacketID(handle, out var sendId) == 0 && sendId != 0)
                {
                    sentCalls[sendId] = call;
                    return sendId;
                }
                return 0;
            }

            void MapEvent(string name, uint eventId)
            {
                CheckAndTrack(SimConnect_MapClientEventToSimEvent(handle, eventId, name),
                    $"SimConnect_MapClientEventToSimEvent({name})");
                eventIds.Add(name, eventId);
            }

            void RequestSamples(SimVariable[] variables, uint request, uint definition, uint period, uint interval,
                uint flags = Changed)
            {
                foreach (var variable in variables)
                    CheckAndTrack(SimConnect_AddToDataDefinition(handle, definition, variable.Name, variable.UnitName, SimConnectDataType.Float64, 0, uint.MaxValue),
                        $"SimConnect_AddToDataDefinition(\"{variable.Name}\", \"{variable.UnitName}\")");

                CheckAndTrack(SimConnect_RequestDataOnSimObject(handle, request, definition, UserAircraft,
                    period, flags, 0, interval, 0),
                    $"SimConnect_RequestDataOnSimObject(requestId={request}, definitionId={definition})");
            }

            void RequestAircraftIdentity()
            {
                try
                {
                    CheckAndTrack(SimConnect_AddToDataDefinition(handle, AircraftDefinitionId, "TITLE", null,
                        SimConnectDataType.String256, 0, uint.MaxValue), "SimConnect_AddToDataDefinition(TITLE)");
                    CheckAndTrack(SimConnect_AddToDataDefinition(handle, AircraftDefinitionId, "AIRCRAFT OBJECT CLASS", null,
                        SimConnectDataType.String32, 0, uint.MaxValue), "SimConnect_AddToDataDefinition(AIRCRAFT OBJECT CLASS)");
                    CheckAndTrack(SimConnect_RequestDataOnSimObject(handle, AircraftRequestId, AircraftDefinitionId,
                        UserAircraft, OncePerSecond, Changed, 0, 0, 0), "SimConnect_RequestDataOnSimObject(aircraft)");
                }
                catch (InvalidOperationException error)
                {
                    ReportError(error.Message);
                }
            }
        }
        finally
        {
            readings.CurrentAircraft = null;
            simulatorCommands = null;
            commands.Writer.TryComplete();
            while (commands.Reader.TryRead(out var command))
                command.Completion?.TrySetResult(CommandUnavailable);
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

    private static Sample? ReadSample(IntPtr message, uint length, SimVariable[] variables)
    {
        int count = variables.Length;
        if (length < DataOffset + count * sizeof(double)
            || Marshal.ReadInt32(message, DataOffset - sizeof(uint)) != count)
            return null;

        var values = new double[count];
        Marshal.Copy(IntPtr.Add(message, DataOffset), values, 0, count);
        var namedValues = new Dictionary<string, double>(count);
        for (int index = 0; index < count; index++)
            namedValues.Add(variables[index].Name, values[index]);

        return new Sample(DateTimeOffset.UtcNow, namedValues);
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

    private static string ReadText(IntPtr message, int offset, int length)
    {
        var value = Marshal.PtrToStringAnsi(IntPtr.Add(message, offset), length);
        return value.Split('\0', 2)[0].Trim();
    }

    private enum MessageKind { Exception = 1, Quit = 3, SimObjectData = 8, SystemState = 15 }

    private sealed record SimulatorCommand(string Event, uint Data, TaskCompletionSource<string?>? Completion,
        ReleaseRule? Rule = null, AircraftIdentity? Aircraft = null, AircraftIdentity? RequiredAircraft = null,
        string? ReferenceSlot = null);

    [DllImport("SimConnect.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int SimConnect_Open(out IntPtr handle, string name, IntPtr window,
        uint messageId, IntPtr eventHandle, uint configIndex);

    [DllImport("SimConnect.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int SimConnect_AddToDataDefinition(IntPtr handle, uint definitionId,
        string variable, string? units, SimConnectDataType type, float epsilon, uint datumId);

    [DllImport("SimConnect.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int SimConnect_RequestSystemState(IntPtr handle, uint requestId, string state);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_RequestDataOnSimObject(IntPtr handle, uint requestId,
        uint definitionId, uint objectId, uint period, uint flags, uint origin, uint interval, uint limit);

    [DllImport("SimConnect.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int SimConnect_MapClientEventToSimEvent(IntPtr handle, uint eventId, string eventName);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_TransmitClientEvent(IntPtr handle, uint objectId, uint eventId,
        uint data, uint groupId, uint flags);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_TransmitClientEvent_EX1(IntPtr handle, uint objectId, uint eventId,
        uint groupId, uint flags, uint data0, uint data1, uint data2, uint data3, uint data4);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_GetNextDispatch(IntPtr handle, out IntPtr message, out uint length);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_GetLastSentPacketID(IntPtr handle, out uint sendId);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_Close(IntPtr handle);
}
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Threading.Channels;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<SimConnectReader>();
builder.Services.AddHostedService(services => services.GetRequiredService<SimConnectReader>());
builder.Services.AddSingleton<Readings>();
builder.Services.AddSingleton<FlightControls>();
builder.Services.AddSingleton<RudderRelease>();
builder.Services.AddHostedService(services => services.GetRequiredService<FlightControls>());
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals);

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/controls", (FlightControls controls, Readings readings) =>
    controls.Snapshot(readings.CurrentAircraft));
app.MapGet("/api/control-profiles", FlightSimulatorProfiles.Load);
app.MapPost("/api/control-profiles/export", FlightSimulatorProfiles.Export);
app.MapPost("/api/control-profile", (SelectControlProfile selection, RudderRelease rudderRelease,
    CancellationToken cancellationToken) =>
{
    var profile = selection.ProfileId is null ? null : FlightSimulatorProfiles.Load(cancellationToken)
        .FirstOrDefault(profile => profile.Id == selection.ProfileId);
    if (selection.ProfileId is not null && profile is null)
        return Results.NotFound(new { message = "Perfil indisponível. Atualize a página e selecione novamente." });

    rudderRelease.SelectProfile(profile);
    return Results.Ok(new { selectedProfileId = profile?.Id });
});
app.MapGet("/samples", (Readings readings, SimConnectReader simConnect, FlightControls controls) =>
    readings.Snapshot(simConnect.CenterAvailable, controls.RudderReleaseStatus(readings.CurrentAircraft)));
app.MapGet("/api/hud", (Readings readings, SimConnectReader simConnect, FlightControls controls) =>
    readings.HudSnapshot(simConnect.CenterAvailable, controls.RudderReleaseStatus(readings.CurrentAircraft)));
app.MapPost("/api/autopilot/{control}", async (
    string control, AutopilotCommand command, SimConnectReader simConnect, CancellationToken cancellationToken) =>
{
    if (Autopilot.Resolve(control, command) is not { } action)
        return Results.BadRequest(new { message = "Comando ou valor de piloto automático inválido." });

    var error = await simConnect.SetAutopilot(action.Event, action.Data, action.Slot, cancellationToken);
    return error is null
        ? Results.Ok(new { message = "Comando enviado ao simulador." })
        : Results.Json(new { message = error }, statusCode: 503);
});
app.MapPost("/rudder/auto-center", (SetRudderRelease setting, RudderRelease rudderRelease,
    Readings readings, FlightControls controls) =>
{
    if (!rudderRelease.SetEnabled(setting.Enabled))
        return Results.BadRequest(new { message = "Selecione um perfil com botões de leme à esquerda ou à direita." });

    return Results.Ok(controls.RudderReleaseStatus(readings.CurrentAircraft));
});
app.MapPost("/{trim}-trim/center", async (
    string trim, HttpRequest request, SimConnectReader simConnect, CancellationToken cancellationToken) =>
{
    CenterEvent? command = trim switch
    {
        "rudder" => CenterEvent.RudderTrim,
        "aileron" => CenterEvent.AileronTrim,
        "elevator" => CenterEvent.ElevatorTrim,
        _ => null
    };
    if (command is null)
        return Results.NotFound();
    if (!request.HasJsonContentType())
        return Results.Json(new { message = "Envie a solicitação como JSON." }, statusCode: 415);

    var error = await simConnect.CenterTrim(command.Value, cancellationToken);
    return error is null
        ? Results.Ok(new { message = "Comando enviado." })
        : Results.Json(new { message = error }, statusCode: 503);
});
app.Run();

sealed record SelectControlProfile(string? ProfileId);
sealed record SetRudderRelease(bool Enabled);

sealed class Readings
{
    private volatile AircraftIdentity? currentAircraft;

    public AircraftIdentity? CurrentAircraft
    {
        get => currentAircraft;
        set => currentAircraft = value;
    }

    internal static readonly (string Name, string Unit)[] Variables =
    [
        ("FLAPS HANDLE INDEX", "Number"),
        ("TRAILING EDGE FLAPS LEFT ANGLE", "Radians"),
        ("ELEVATOR TRIM POSITION", "Radians"),
        ("RUDDER POSITION", "Position"),
        ("RUDDER TRIM", "Radians"),
        ("AILERON TRIM PCT", "Percent Over 100"),
        ("RUDDER TRIM PCT", "Number"),
        ("ELEVATOR TRIM PCT EX2", "Percent Over 100"),
        ("GEAR LEFT POSITION", "Percent Over 100"),
        ("GEAR CENTER POSITION", "Percent Over 100"),
        ("GEAR RIGHT POSITION", "Percent Over 100"),
        ("LIGHT ON STATES", "Mask"),
        ("BRAKE PARKING POSITION", "Bool")
    ];

    internal static readonly (string Name, string Unit)[] HudVariables =
        Variables.Where(variable => variable.Name is "RUDDER TRIM PCT" or "AILERON TRIM PCT"
            or "ELEVATOR TRIM PCT EX2" or "TRAILING EDGE FLAPS LEFT ANGLE"
            or "GEAR LEFT POSITION" or "GEAR CENTER POSITION" or "GEAR RIGHT POSITION"
            or "LIGHT ON STATES" or "BRAKE PARKING POSITION").ToArray();

    private readonly Queue<Sample> samples = new();
    private readonly object gate = new();
    private string status = "Procurando o simulador…";
    private bool isError;
    private Sample? latest;
    private Sample? autopilotSample;

    public void BeginSession()
    {
        lock (gate)
        {
            latest = null;
            autopilotSample = null;
            status = "Conectado. Aguardando a primeira amostra…";
            isError = false;
        }
    }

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
            latest ??= sample;
            if (samples.Count == 30)
                samples.Dequeue();
            samples.Enqueue(sample);
        }
    }

    public void AddHud(Sample sample)
    {
        lock (gate)
            latest = sample;
    }

    public void SetAutopilotSample(Sample? sample)
    {
        lock (gate)
            autopilotSample = sample;
    }

    public uint? AutopilotSlot(AircraftIdentity aircraft, string? slot)
    {
        lock (gate)
        {
            var sample = FreshAutopilotSample();
            return CurrentAircraft == aircraft && Autopilot.IsAvailable(sample) ? Autopilot.Slot(sample, slot) : null;
        }
    }

    private Sample? FreshAutopilotSample() =>
        autopilotSample is { } sample && DateTimeOffset.UtcNow - sample.ReceivedAt < TimeSpan.FromSeconds(3)
            ? sample : null;

    public object Snapshot(bool rudderTrimAvailable, RudderReleaseStatus rudderRelease)
    {
        lock (gate)
            return new
            {
                Status = status,
                IsError = isError,
                RudderTrimAvailable = rudderTrimAvailable,
                RudderRelease = rudderRelease,
                Units = Variables.ToDictionary(variable => variable.Name, variable => variable.Unit),
                Samples = samples.Reverse().ToArray()
            };
    }

    public object HudSnapshot(bool rudderTrimAvailable, RudderReleaseStatus rudderRelease)
    {
        lock (gate)
        {
            var values = rudderTrimAvailable ? latest?.Values : null;
            return new
            {
                Status = status,
                IsError = isError,
                Aircraft = CurrentAircraft?.Title,
                HasData = values is not null,
                RudderTrimAvailable = rudderTrimAvailable,
                RudderRelease = rudderRelease,
                RudderTrim = Value("RUDDER TRIM PCT"),
                AileronTrim = Value("AILERON TRIM PCT"),
                ElevatorTrim = Value("ELEVATOR TRIM PCT EX2"),
                FlapDegrees = Value("TRAILING EDGE FLAPS LEFT ANGLE") * (180 / Math.PI),
                Gear = new[] { Value("GEAR LEFT POSITION"), Value("GEAR CENTER POSITION"), Value("GEAR RIGHT POSITION") },
                LandingLights = LightState(0x0004),
                TaxiLights = LightState(0x0008),
                NavLights = LightState(0x0001),
                StrobeLights = LightState(0x0010),
                ParkingBrake = Value("BRAKE PARKING POSITION") is double brake ? brake != 0 : (bool?)null,
                Autopilot = rudderTrimAvailable && CurrentAircraft is not null
                    ? global::Autopilot.Snapshot(FreshAutopilotSample()) : null
            };

            double? Value(string name) =>
                values is not null && values.TryGetValue(name, out var value) && double.IsFinite(value) ? value : null;

            bool? LightState(uint mask) =>
                Value("LIGHT ON STATES") is double state && state is >= 0 and <= uint.MaxValue
                    ? ((uint)state & mask) != 0 : null;
        }
    }
}

sealed record Sample(DateTimeOffset ReceivedAt, Dictionary<string, double> Values);

enum CenterEvent : uint { RudderTrim = 1, Rudder = 2, AileronTrim = 3, ElevatorTrim = 4 }

sealed record AircraftIdentity(string Title, string Category, string? Package, string? SimObject)
{
    public static AircraftIdentity FromPath(string title, string category, string path)
    {
        var segments = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var simObjects = Array.FindIndex(segments, name => name.Equals("SimObjects", StringComparison.OrdinalIgnoreCase));
        var package = simObjects > 0 ? segments[simObjects - 1] : null;
        var simObject = simObjects >= 0 && simObjects + 2 < segments.Length ? segments[simObjects + 2] : null;
        return new AircraftIdentity(title, category, package, simObject);
    }
}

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
    private const uint Float64 = 4;
    private const uint String32 = 6;
    private const uint String256 = 9;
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
            RequestSamples(Readings.Variables, RequestId, DefinitionId, OncePerSecond, 0);
            RequestSamples(Readings.HudVariables, HudRequestId, HudDefinitionId, SimFrame, 2);
            var eventIds = new Dictionary<string, uint>();
            foreach (var (centerEvent, name) in CenterEvents)
                MapEvent(name, (uint)centerEvent);
            try
            {
                uint eventId = 100;
                foreach (var name in Autopilot.Events)
                    MapEvent(name, eventId++);
                RequestSamples(Autopilot.Variables, AutopilotRequestId, AutopilotDefinitionId, SimFrame, 8, flags: 0);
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
                        else if (request == RequestId && ReadSample(message, length, Readings.Variables) is { } sample)
                        {
                            readings.Add(sample);
                        }
                        else if (request == HudRequestId && ReadSample(message, length, Readings.HudVariables) is { } hud)
                        {
                            readings.AddHud(hud);
                        }
                        else if (request == AutopilotRequestId)
                        {
                            autopilotSample = ReadSample(message, length, Autopilot.Variables);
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

            void RequestSamples((string Name, string Unit)[] variables, uint request, uint definition, uint period, uint interval,
                uint flags = Changed)
            {
                foreach (var (name, unit) in variables)
                    CheckAndTrack(SimConnect_AddToDataDefinition(handle, definition, name, unit, Float64, 0, uint.MaxValue),
                        $"SimConnect_AddToDataDefinition(\"{name}\", \"{unit}\")");

                CheckAndTrack(SimConnect_RequestDataOnSimObject(handle, request, definition, UserAircraft,
                    period, flags, 0, interval, 0),
                    $"SimConnect_RequestDataOnSimObject(requestId={request}, definitionId={definition})");
            }

            void RequestAircraftIdentity()
            {
                try
                {
                    CheckAndTrack(SimConnect_AddToDataDefinition(handle, AircraftDefinitionId, "TITLE", null,
                        String256, 0, uint.MaxValue), "SimConnect_AddToDataDefinition(TITLE)");
                    CheckAndTrack(SimConnect_AddToDataDefinition(handle, AircraftDefinitionId, "AIRCRAFT OBJECT CLASS", null,
                        String32, 0, uint.MaxValue), "SimConnect_AddToDataDefinition(AIRCRAFT OBJECT CLASS)");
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

    private static Sample? ReadSample(IntPtr message, uint length, (string Name, string Unit)[] variables)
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
        string variable, string? units, uint type, float epsilon, uint datumId);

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

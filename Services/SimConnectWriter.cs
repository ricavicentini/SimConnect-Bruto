using System.Runtime.InteropServices;
using System.Threading.Channels;

sealed class SimConnectWriter(Readings readings, RudderRelease rudderRelease, ILogger<SimConnectWriter> logger)
{
    private const uint UserAircraft = 0;
    private const uint HighestPriority = 1;
    private const uint GroupIdIsPriority = 0x10;
    private const string CommandUnavailable = "Comando indisponível. Verifique a conexão ou tente novamente.";
    private const string AutopilotUnavailable = "Piloto automático indisponível para a aeronave atual.";
    private static readonly Dictionary<CenterEvent, string> CenterEvents = new()
    {
        [CenterEvent.RudderTrim] = "RUDDER_TRIM_SET",
        [CenterEvent.Rudder] = "RUDDER_CENTER",
        [CenterEvent.AileronTrim] = "AILERON_TRIM_SET",
        [CenterEvent.ElevatorTrim] = "ELEVATOR_TRIM_SET"
    };

    private readonly Dictionary<string, uint> eventIds = new();
    private volatile Channel<SimulatorCommand>? commands;

    public bool CenterAvailable => commands is not null;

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
        if (commands?.Writer.TryWrite(new SimulatorCommand(eventName, data, command,
            RequiredAircraft: requiredAircraft, ReferenceSlot: referenceSlot)) != true)
            return CommandUnavailable;

        return await command.Task;
    }

    public void QueueRudderRelease(ReleaseRule rule)
    {
        var aircraft = readings.CurrentAircraft;
        if (rule.CanRun(aircraft))
            commands?.Writer.TryWrite(new SimulatorCommand(CenterEvents[CenterEvent.Rudder], 0, null, rule, aircraft));
    }

    public void MapCenterEvents(SimConnectSession session)
    {
        eventIds.Clear();
        foreach (var (centerEvent, name) in CenterEvents)
            MapEvent(session, name, (uint)centerEvent);
    }

    public void MapAutopilotEvents(SimConnectSession session)
    {
        uint eventId = 100;
        foreach (var name in Autopilot.Events)
            MapEvent(session, name, eventId++);
    }

    private void MapEvent(SimConnectSession session, string name, uint eventId)
    {
        session.CheckAndTrack(SimConnect_MapClientEventToSimEvent(session.Handle, eventId, name),
            $"SimConnect_MapClientEventToSimEvent({name})");
        eventIds.Add(name, eventId);
    }

    public void BeginSession() => commands = Channel.CreateBounded<SimulatorCommand>(1);

    public void EndSession()
    {
        var pending = commands;
        commands = null;
        if (pending is null)
            return;

        pending.Writer.TryComplete();
        while (pending.Reader.TryRead(out var command))
            command.Completion?.TrySetResult(CommandUnavailable);
    }

    // A rejected autopilot command skips the polling delay so the next iteration can run immediately.
    public bool ProcessNext(SimConnectSession session)
    {
        var currentAircraft = readings.CurrentAircraft;
        if (commands?.Reader.TryRead(out var command) == true && command.Completion?.Task.IsCompleted != true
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
                    return false;
                }

                var eventName = command.Event;
                var eventId = eventIds[eventName];
                var sendResult = command.ReferenceSlot is null
                    ? SimConnect_TransmitClientEvent(session.Handle, UserAircraft, eventId, command.Data,
                        HighestPriority, GroupIdIsPriority)
                    : SimConnect_TransmitClientEvent_EX1(session.Handle, UserAircraft, eventId,
                        HighestPriority, GroupIdIsPriority, command.Data, slot.Value, 0, 0, 0);
                if (sendResult >= 0)
                {
                    session.TrackCommand(sendResult, eventName);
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
                        session.ReportError(error);
                }
            }
            finally
            {
                command.Completion?.TrySetResult(CommandUnavailable);
            }
        }

        return true;
    }

    private sealed record SimulatorCommand(string Event, uint Data, TaskCompletionSource<string?>? Completion,
        ReleaseRule? Rule = null, AircraftIdentity? Aircraft = null, AircraftIdentity? RequiredAircraft = null,
        string? ReferenceSlot = null);

    [DllImport("SimConnect.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int SimConnect_MapClientEventToSimEvent(IntPtr handle, uint eventId, string eventName);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_TransmitClientEvent(IntPtr handle, uint objectId, uint eventId,
        uint data, uint groupId, uint flags);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_TransmitClientEvent_EX1(IntPtr handle, uint objectId, uint eventId,
        uint groupId, uint flags, uint data0, uint data1, uint data2, uint data3, uint data4);
}

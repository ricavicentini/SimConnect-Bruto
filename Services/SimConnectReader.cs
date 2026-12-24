using System.Runtime.InteropServices;

sealed class SimConnectReader(Readings readings)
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
    private const int HeaderSize = SimConnectSession.HeaderSize;
    private const int DataOffset = HeaderSize + 7 * sizeof(uint);
    private const int SystemStateTextOffset = HeaderSize + 3 * sizeof(uint);

    private long nextAircraftPoll;
    private string aircraftTitle = "";
    private string aircraftCategory = "";
    private string aircraftPath = "";
    private bool inFlight;

    public void RequestTelemetry(SimConnectSession session)
    {
        RequestSamples(session, SimVariables.Readings, RequestId, DefinitionId, OncePerSecond, 0);
        RequestSamples(session, SimVariables.Hud, HudRequestId, HudDefinitionId, SimFrame, 2);
    }

    public void RequestAutopilot(SimConnectSession session) =>
        RequestSamples(session, SimVariables.Autopilot, AutopilotRequestId, AutopilotDefinitionId, SimFrame, 8, flags: 0);

    public void BeginSession()
    {
        nextAircraftPoll = 0;
        aircraftTitle = "";
        aircraftCategory = "";
        aircraftPath = "";
        inFlight = false;
        readings.BeginSession();
    }

    public void EndSession() => readings.CurrentAircraft = null;

    public bool ReadAvailable(SimConnectSession session)
    {
        var now = Environment.TickCount64;
        if (now >= nextAircraftPoll)
        {
            SimConnect_RequestSystemState(session.Handle, AircraftPathRequestId, "AircraftLoaded");
            SimConnect_RequestSystemState(session.Handle, SimulationStateRequestId, "Sim");
            nextAircraftPoll = now + 2000;
        }

        var aircraftChanged = false;
        SimConnectTelemetry? autopilotSample = null;
        while (session.TryReadMessage(out var message, out var length, out var kind))
        {
            if (kind == SimConnectSession.MessageKind.Quit)
                return false;

            if (kind == SimConnectSession.MessageKind.SystemState && length >= SystemStateTextOffset + 260)
            {
                var request = Marshal.ReadInt32(message, HeaderSize);
                if (request == AircraftPathRequestId)
                    aircraftPath = ReadText(message, SystemStateTextOffset, 260);
                else if (request == SimulationStateRequestId)
                    inFlight = Marshal.ReadInt32(message, HeaderSize + sizeof(uint)) == 1;
                aircraftChanged = true;
            }

            if (kind == SimConnectSession.MessageKind.SimObjectData && length >= DataOffset)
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

        return true;
    }

    private void RequestSamples(SimConnectSession session, SimVariable[] variables, uint request, uint definition, uint period, uint interval,
        uint flags = Changed)
    {
        foreach (var variable in variables)
            session.CheckAndTrack(SimConnect_AddToDataDefinition(session.Handle, definition, variable.Name, variable.UnitName, SimConnectDataType.Float64, 0, uint.MaxValue),
                $"SimConnect_AddToDataDefinition(\"{variable.Name}\", \"{variable.UnitName}\")");

        session.CheckAndTrack(SimConnect_RequestDataOnSimObject(session.Handle, request, definition, UserAircraft,
            period, flags, 0, interval, 0),
            $"SimConnect_RequestDataOnSimObject(requestId={request}, definitionId={definition})");
    }

    public void RequestAircraftIdentity(SimConnectSession session)
    {
        try
        {
            session.CheckAndTrack(SimConnect_AddToDataDefinition(session.Handle, AircraftDefinitionId, "TITLE", null,
                SimConnectDataType.String256, 0, uint.MaxValue), "SimConnect_AddToDataDefinition(TITLE)");
            session.CheckAndTrack(SimConnect_AddToDataDefinition(session.Handle, AircraftDefinitionId, "AIRCRAFT OBJECT CLASS", null,
                SimConnectDataType.String32, 0, uint.MaxValue), "SimConnect_AddToDataDefinition(AIRCRAFT OBJECT CLASS)");
            session.CheckAndTrack(SimConnect_RequestDataOnSimObject(session.Handle, AircraftRequestId, AircraftDefinitionId,
                UserAircraft, OncePerSecond, Changed, 0, 0, 0), "SimConnect_RequestDataOnSimObject(aircraft)");
        }
        catch (InvalidOperationException error)
        {
            session.ReportError(error.Message);
        }
    }

    private static SimConnectTelemetry? ReadSample(IntPtr message, uint length, SimVariable[] variables)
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

        return new SimConnectTelemetry(DateTimeOffset.UtcNow, namedValues);
    }

    private static string ReadText(IntPtr message, int offset, int length)
    {
        var value = Marshal.PtrToStringAnsi(IntPtr.Add(message, offset), length);
        return value.Split('\0', 2)[0].Trim();
    }

    [DllImport("SimConnect.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int SimConnect_AddToDataDefinition(IntPtr handle, uint definitionId,
        string variable, string? units, SimConnectDataType type, float epsilon, uint datumId);

    [DllImport("SimConnect.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int SimConnect_RequestSystemState(IntPtr handle, uint requestId, string state);

    [DllImport("SimConnect.dll", ExactSpelling = true)]
    private static extern int SimConnect_RequestDataOnSimObject(IntPtr handle, uint requestId,
        uint definitionId, uint objectId, uint period, uint flags, uint origin, uint interval, uint limit);
}

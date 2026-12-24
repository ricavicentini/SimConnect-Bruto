sealed class Readings
{
    private const int TelemetryHistoryCapacity = 30;

    private volatile AircraftIdentity? currentAircraft;

    public AircraftIdentity? CurrentAircraft
    {
        get => currentAircraft;
        set => currentAircraft = value;
    }

    private readonly Queue<SimConnectTelemetry> telemetryHistory = new(TelemetryHistoryCapacity);
    private readonly object gate = new();
    private string status = "Procurando o simulador…";
    private bool isError;
    private SimConnectTelemetry? latest;
    private SimConnectTelemetry? autopilotSample;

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

    public void Add(SimConnectTelemetry sample)
    {
        lock (gate)
        {
            status = "Recebendo dados do SimConnect";
            isError = false;
            latest ??= sample;
            if (telemetryHistory.Count == TelemetryHistoryCapacity)
                telemetryHistory.Dequeue();
            telemetryHistory.Enqueue(sample);
        }
    }

    public void AddHud(SimConnectTelemetry sample)
    {
        lock (gate)
            latest = sample;
    }

    public void SetAutopilotSample(SimConnectTelemetry? sample)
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

    private SimConnectTelemetry? FreshAutopilotSample() =>
        autopilotSample is { } sample && DateTimeOffset.UtcNow - sample.ReceivedAt < TimeSpan.FromSeconds(3)
            ? sample : null;

    public ReadingsSnapshot Snapshot(bool rudderTrimAvailable, RudderReleaseStatus rudderRelease)
    {
        lock (gate)
            return new ReadingsSnapshot(
                Status: status,
                IsError: isError,
                RudderTrimAvailable: rudderTrimAvailable,
                RudderRelease: rudderRelease,
                Units: SimVariables.Readings.ToDictionary(variable => variable.Name, variable => variable.UnitName),
                Samples: telemetryHistory.Reverse().ToArray());
    }

    public HudData GetHudData(bool rudderTrimAvailable, RudderReleaseStatus rudderRelease)
    {
        lock (gate)
        {
            var values = rudderTrimAvailable ? latest?.Values : null;
            return new HudData(
                Status: status,
                IsError: isError,
                Aircraft: CurrentAircraft?.Title,
                HasData: values is not null,
                RudderTrimAvailable: rudderTrimAvailable,
                RudderRelease: rudderRelease,
                RudderTrim: Value("RUDDER TRIM PCT"),
                AileronTrim: Value("AILERON TRIM PCT"),
                ElevatorTrim: Value("ELEVATOR TRIM PCT EX2"),
                FlapDegrees: Value("TRAILING EDGE FLAPS LEFT ANGLE") * (180 / Math.PI),
                Gear: [Value("GEAR LEFT POSITION"), Value("GEAR CENTER POSITION"), Value("GEAR RIGHT POSITION")],
                LandingLights: LightState(0x0004),
                TaxiLights: LightState(0x0008),
                NavLights: LightState(0x0001),
                StrobeLights: LightState(0x0010),
                ParkingBrake: Value("BRAKE PARKING POSITION") is double brake ? brake != 0 : null,
                Autopilot: rudderTrimAvailable && CurrentAircraft is not null
                    ? Autopilot.Snapshot(FreshAutopilotSample()) : null);

            double? Value(string name) =>
                values is not null && values.TryGetValue(name, out var value) && double.IsFinite(value) ? value : null;

            bool? LightState(uint mask) =>
                Value("LIGHT ON STATES") is double state && state is >= 0 and <= uint.MaxValue
                    ? ((uint)state & mask) != 0 : null;
        }
    }
}

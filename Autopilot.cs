sealed record AutopilotCommand(bool? Enabled, int? Value);

static class Autopilot
{
    private const string Available = "AUTOPILOT AVAILABLE";
    private const string Master = "AUTOPILOT MASTER";
    private const string Heading = "AUTOPILOT HEADING LOCK";
    private const string Navigation = "AUTOPILOT NAV1 LOCK";
    private const string Approach = "AUTOPILOT APPROACH HOLD";
    private const string ApproachArmed = "AUTOPILOT APPROACH ARM";
    private const string Altitude = "AUTOPILOT ALTITUDE LOCK";
    private const string VerticalSpeed = "AUTOPILOT VERTICAL HOLD";
    private const string HeadingTarget = "AUTOPILOT HEADING LOCK DIR";
    private const string AltitudeTarget = "AUTOPILOT ALTITUDE LOCK VAR";
    private const string VerticalSpeedTarget = "AUTOPILOT VERTICAL HOLD VAR";
    private const string HeadingSlot = "AUTOPILOT HEADING SLOT INDEX";
    private const string AltitudeSlot = "AUTOPILOT ALTITUDE SLOT INDEX";
    private const string VerticalSpeedSlot = "AUTOPILOT VS SLOT INDEX";

    public static readonly (string Name, string Unit)[] Variables =
    [
        (Available, "Bool"), (Master, "Bool"), (Heading, "Bool"), (Navigation, "Bool"),
        (Approach, "Bool"), (ApproachArmed, "Bool"), (Altitude, "Bool"), (VerticalSpeed, "Bool"),
        (HeadingTarget, "Degrees"), (AltitudeTarget, "Feet"), (VerticalSpeedTarget, "ft/min"),
        (HeadingSlot, "Number"), (AltitudeSlot, "Number"), (VerticalSpeedSlot, "Number")
    ];

    private static readonly Dictionary<string, (string On, string Off)> Modes = new()
    {
        ["ap"] = ("AUTOPILOT_ON", "AUTOPILOT_OFF"),
        ["hdg"] = ("AP_PANEL_HEADING_ON", "AP_PANEL_HEADING_OFF"),
        ["nav"] = ("AP_NAV1_HOLD_ON", "AP_NAV1_HOLD_OFF"),
        ["apr"] = ("AP_APR_HOLD_ON", "AP_APR_HOLD_OFF"),
        ["alt"] = ("AP_ALT_HOLD_ON", "AP_ALT_HOLD_OFF"),
        ["vs"] = ("AP_VS_ON", "AP_VS_OFF")
    };

    private static readonly Dictionary<string, (string Event, string Slot, int Min, int Max)> Targets = new()
    {
        ["heading"] = ("HEADING_BUG_SET", HeadingSlot, 0, 359),
        ["altitude"] = ("AP_ALT_VAR_SET_ENGLISH", AltitudeSlot, -1000, 60000),
        ["vertical-speed"] = ("AP_VS_VAR_SET_ENGLISH", VerticalSpeedSlot, -6000, 6000)
    };

    public static IEnumerable<string> Events =>
        Modes.Values.SelectMany(mode => new[] { mode.On, mode.Off }).Concat(Targets.Values.Select(target => target.Event));

    public static bool IsAvailable(Sample? sample) => Flag(sample, Available) == true;

    public static uint Slot(Sample? sample, string? name) =>
        name is not null && Value(sample, name) is double slot && slot is >= 1 and <= 3 ? (uint)slot : 0;

    public static object? Snapshot(Sample? sample)
    {
        if (sample is null) return null;

        var available = IsAvailable(sample);
        return new
        {
            Available = available,
            Ap = Mode(Master),
            Hdg = Mode(Heading),
            Nav = Mode(Navigation),
            Apr = Mode(Approach) == true || Mode(ApproachArmed) == true,
            Alt = Mode(Altitude),
            Vs = Mode(VerticalSpeed),
            Heading = available ? Value(sample, HeadingTarget) : null,
            Altitude = available ? Value(sample, AltitudeTarget) : null,
            VerticalSpeed = available ? Value(sample, VerticalSpeedTarget) : null
        };

        bool? Mode(string name) => available ? Flag(sample, name) : null;
    }

    public static (string Event, uint Data, string? Slot)? Resolve(string control, AutopilotCommand command)
    {
        if (command is { Enabled: bool enabled, Value: null } && Modes.TryGetValue(control, out var mode))
            return (enabled ? mode.On : mode.Off, 0, null);

        if (command is { Value: int value, Enabled: null } && Targets.TryGetValue(control, out var target)
            && value >= target.Min && value <= target.Max)
            return (target.Event, unchecked((uint)value), target.Slot);

        return null;
    }

    private static bool? Flag(Sample? sample, string name) =>
        Value(sample, name) is double value ? value != 0 : null;

    private static double? Value(Sample? sample, string name) =>
        sample is not null && sample.Values.TryGetValue(name, out var value) && double.IsFinite(value) ? value : null;
}

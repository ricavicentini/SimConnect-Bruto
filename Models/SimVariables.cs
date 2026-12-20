using static VariableUnit;

static class SimVariables
{
    public const string Available = "AUTOPILOT AVAILABLE";
    public const string Master = "AUTOPILOT MASTER";
    public const string Heading = "AUTOPILOT HEADING LOCK";
    public const string Navigation = "AUTOPILOT NAV1 LOCK";
    public const string Approach = "AUTOPILOT APPROACH HOLD";
    public const string ApproachArmed = "AUTOPILOT APPROACH ARM";
    public const string Altitude = "AUTOPILOT ALTITUDE LOCK";
    public const string VerticalSpeed = "AUTOPILOT VERTICAL HOLD";
    public const string HeadingTarget = "AUTOPILOT HEADING LOCK DIR";
    public const string AltitudeTarget = "AUTOPILOT ALTITUDE LOCK VAR";
    public const string VerticalSpeedTarget = "AUTOPILOT VERTICAL HOLD VAR";
    public const string HeadingSlot = "AUTOPILOT HEADING SLOT INDEX";
    public const string AltitudeSlot = "AUTOPILOT ALTITUDE SLOT INDEX";
    public const string VerticalSpeedSlot = "AUTOPILOT VS SLOT INDEX";

    public static readonly SimVariable[] Readings =
    [
        new("FLAPS HANDLE INDEX", Number),
        new("TRAILING EDGE FLAPS LEFT ANGLE", Radians),
        new("ELEVATOR TRIM POSITION", Radians),
        new("RUDDER POSITION", Position),
        new("RUDDER TRIM", Radians),
        new("AILERON TRIM PCT", PercentOver100),
        new("RUDDER TRIM PCT", Number),
        new("ELEVATOR TRIM PCT EX2", PercentOver100),
        new("GEAR LEFT POSITION", PercentOver100),
        new("GEAR CENTER POSITION", PercentOver100),
        new("GEAR RIGHT POSITION", PercentOver100),
        new("LIGHT ON STATES", Mask),
        new("BRAKE PARKING POSITION", Bool)
    ];

    public static readonly SimVariable[] Hud =
        Readings.Where(variable => variable.Name is "RUDDER TRIM PCT" or "AILERON TRIM PCT"
            or "ELEVATOR TRIM PCT EX2" or "TRAILING EDGE FLAPS LEFT ANGLE"
            or "GEAR LEFT POSITION" or "GEAR CENTER POSITION" or "GEAR RIGHT POSITION"
            or "LIGHT ON STATES" or "BRAKE PARKING POSITION").ToArray();

    public static readonly SimVariable[] Autopilot =
    [
        new(Available, Bool),
        new(Master, Bool),
        new(Heading, Bool),
        new(Navigation, Bool),
        new(Approach, Bool),
        new(ApproachArmed, Bool),
        new(Altitude, Bool),
        new(VerticalSpeed, Bool),
        new(HeadingTarget, Degrees),
        new(AltitudeTarget, Feet),
        new(VerticalSpeedTarget, FeetPerMinute),
        new(HeadingSlot, Number),
        new(AltitudeSlot, Number),
        new(VerticalSpeedSlot, Number)
    ];
}

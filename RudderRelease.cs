sealed class RudderRelease
{
    private readonly object gate = new();
    private volatile ReleaseRule current = new(null, [], false);

    public ReleaseRule Current => current;

    public void SelectProfile(ControlProfile? profile)
    {
        var buttons = profile?.Buttons
            .Where(entry => entry.Key is >= 1 and <= 128 &&
                entry.Value.Any(action => action is "KEY_RUDDER_LEFT" or "KEY_RUDDER_RIGHT"))
            .Select(entry => entry.Key).ToArray() ?? [];

        lock (gate)
            current = new ReleaseRule(profile, buttons, current.Enabled && buttons.Length > 0);
    }

    public bool SetEnabled(bool enabled)
    {
        lock (gate)
        {
            if (enabled && current.Buttons.Length == 0)
                return false;

            if (current.Enabled != enabled)
                current = current with { Enabled = enabled };
            return true;
        }
    }
}

sealed record ReleaseRule(ControlProfile? Profile, int[] Buttons, bool Enabled)
{
    public bool CanRun(AircraftIdentity? aircraft) =>
        Enabled && Profile is not null && aircraft is not null && Profile.MatchesAircraft(aircraft);

    public IEnumerable<int> ButtonsFor(string device, int buttonCount) =>
        Profile is not null && Profile.Device.Trim().Equals(device.Trim(), StringComparison.OrdinalIgnoreCase)
            ? Buttons.Where(button => button <= buttonCount)
            : [];

    public bool ReleasedLastButton(string device, bool[] previous, bool[] current)
    {
        var buttons = ButtonsFor(device, Math.Min(previous.Length, current.Length));
        return buttons.Any(button => previous[button - 1]) && !buttons.Any(button => current[button - 1]);
    }
}

sealed record RudderReleaseStatus(bool Enabled, bool Available, bool Active, string Message);

sealed class RudderRelease
{
    private readonly object gate = new();
    private volatile ReleaseRule current = new(null, 0, false);

    public ReleaseRule Current => current;

    public void SelectProfile(ControlProfile? profile)
    {
        uint mask = 0;
        if (profile is not null)
        {
            foreach (var (button, actions) in profile.Buttons)
            {
                if (button is >= 1 and <= 32 &&
                    actions.Any(action => action is "KEY_RUDDER_LEFT" or "KEY_RUDDER_RIGHT"))
                    mask |= 1u << (button - 1);
            }
        }

        lock (gate)
            current = new ReleaseRule(profile, mask, current.Enabled && mask != 0);
    }

    public bool SetEnabled(bool enabled)
    {
        lock (gate)
        {
            if (enabled && current.Buttons == 0)
                return false;

            if (current.Enabled != enabled)
                current = current with { Enabled = enabled };
            return true;
        }
    }
}

sealed record ReleaseRule(ControlProfile? Profile, uint Buttons, bool Enabled)
{
    public bool CanRun(AircraftIdentity? aircraft) =>
        Enabled && Profile is not null && aircraft is not null && Profile.MatchesAircraft(aircraft);

    public uint ButtonsFor(string device, int buttonCount) =>
        Profile is not null && Profile.Device.Trim().Equals(device.Trim(), StringComparison.OrdinalIgnoreCase)
            ? Buttons & (uint)((1ul << buttonCount) - 1)
            : 0;

    public bool ReleasedLastButton(string device, int buttonCount, uint previous, uint current)
    {
        var mask = ButtonsFor(device, buttonCount);
        return (previous & mask) != 0 && (current & mask) == 0;
    }
}

sealed record RudderReleaseStatus(bool Enabled, bool Available, bool Active, string Message);

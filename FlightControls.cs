using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

sealed class FlightControls(RudderRelease rudderRelease, SimConnectReader simConnect) : BackgroundService
{
    private const uint ReturnButtons = 0x80;
    private const uint ReturnPov = 0x40;
    private const uint HasPov = 0x10;
    private const uint PovCentered = 0xFFFF;
    private const int HistorySize = 40;
    private const string JoystickRegistry = @"System\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick";

    private static readonly uint PositionSize = (uint)Marshal.SizeOf<JoyPosition>();
    private static readonly uint CapabilitiesSize = (uint)Marshal.SizeOf<JoyCapabilities>();
    private static readonly string[] PovDirections =
        ["Cima", "Cima e direita", "Direita", "Baixo e direita", "Baixo", "Baixo e esquerda", "Esquerda", "Cima e esquerda"];

    private readonly object gate = new();
    private readonly SortedDictionary<uint, Controller> devices = new();
    private readonly Queue<ControlEvent> history = new();

    public object Snapshot(AircraftIdentity? aircraft)
    {
        lock (gate)
            return new
            {
                Supported = OperatingSystem.IsWindows(),
                Aircraft = aircraft,
                SelectedProfileId = rudderRelease.Current.Profile?.Id,
                Devices = devices.Values.ToArray(),
                Events = history.Reverse().ToArray()
            };
    }

    public RudderReleaseStatus RudderReleaseStatus(AircraftIdentity? aircraft)
    {
        var rule = rudderRelease.Current;
        if (rule.Profile is null)
            return new(false, false, false, "Selecione um perfil na página Controles.");
        if (rule.Buttons == 0)
            return new(false, false, false, "O perfil selecionado não tem botões de leme à esquerda ou à direita.");
        if (!rule.Enabled)
            return new(false, true, false, "");
        if (!simConnect.CenterAvailable || !rule.CanRun(aircraft))
            return new(true, true, false, "Aguardando um voo compatível com o perfil selecionado.");

        lock (gate)
        {
            if (!devices.Values.Any(device => rule.ButtonsFor(device.Name, device.ButtonCount) != 0))
                return new(true, true, false, "Aguardando o controle do perfil selecionado.");
        }

        return new(true, true, true, "Aguardando a soltura dos botões do leme.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(16));
        long nextScan = 0;
        uint slots = 0;
        do
        {
            var now = Environment.TickCount64;
            var scan = now >= nextScan;
            if (scan)
            {
                slots = joyGetNumDevs();
                nextScan = now + 1000;
            }

            lock (gate)
            {
                for (uint id = 0; id < slots; id++)
                {
                    devices.TryGetValue(id, out var device);
                    if (scan || device is not null)
                        PollDevice(id, device);
                }
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [SupportedOSPlatform("windows")]
    private void PollDevice(uint id, Controller? previous)
    {
        var position = new JoyPosition { Size = PositionSize, Flags = ReturnButtons | ReturnPov };
        if (joyGetPosEx(id, ref position) != 0)
        {
            devices.Remove(id);
            return;
        }

        if (previous is null)
        {
            if (joyGetDevCapsW((nuint)id, out var caps, CapabilitiesSize) != 0)
                return;

            var hasPov = (caps.Flags & HasPov) != 0;
            devices[id] = new Controller(id, DeviceName(id, caps), (int)Math.Min(caps.ButtonCount, 32u),
                position.Buttons, hasPov ? PovDirection(position.Pov) : null);
            return;
        }

        var pov = previous.Pov is null ? null : PovDirection(position.Pov);
        if (previous.Buttons == position.Buttons && previous.Pov == pov)
            return;

        var current = previous with { Buttons = position.Buttons, Pov = pov };
        devices[id] = current;
        RecordChanges(previous, current);

        var rule = rudderRelease.Current;
        if (rule.Enabled && rule.ReleasedLastButton(current.Name, current.ButtonCount, previous.Buttons, current.Buttons))
            simConnect.QueueRudderRelease(rule);
    }

    private void RecordChanges(Controller previous, Controller current)
    {
        var changed = previous.Buttons ^ current.Buttons;
        var time = DateTimeOffset.UtcNow;
        for (var index = 0; index < current.ButtonCount; index++)
        {
            uint bit = 1u << index;
            if ((changed & bit) != 0)
                AddEvent($"Botão {index + 1}", (current.Buttons & bit) != 0);
        }

        if (previous.Pov != current.Pov)
        {
            if (previous.Pov is not null and not "Centro")
                AddEvent($"POV · {previous.Pov}", false);
            if (current.Pov is not null and not "Centro")
                AddEvent($"POV · {current.Pov}", true);
        }

        void AddEvent(string control, bool pressed)
        {
            if (history.Count == HistorySize)
                history.Dequeue();
            history.Enqueue(new ControlEvent(time, current.Name, current.Id, control, pressed));
        }
    }

    private static string PovDirection(uint pov) =>
        pov == PovCentered ? "Centro" : PovDirections[((pov + 2250) / 4500) % 8];

    [SupportedOSPlatform("windows")]
    private static string DeviceName(uint id, JoyCapabilities caps)
    {
        var deviceKey = $@"{JoystickRegistry}\OEM\VID_{caps.ManufacturerId:X4}&PID_{caps.ProductId:X4}";
        if ((Registry.GetValue($@"HKEY_CURRENT_USER\{deviceKey}", "OEMName", null)
            ?? Registry.GetValue($@"HKEY_LOCAL_MACHINE\{deviceKey}", "OEMName", null)) is string name)
            return name;

        return string.IsNullOrWhiteSpace(caps.ProductName) ? $"Controle {id + 1}" : caps.ProductName;
    }

    private sealed record Controller(uint Id, string Name, int ButtonCount, uint Buttons, string? Pov);
    private sealed record ControlEvent(DateTimeOffset Time, string Device, uint DeviceId, string Control, bool Pressed);

    [StructLayout(LayoutKind.Sequential)]
    private struct JoyPosition
    {
        public uint Size, Flags, X, Y, Z, R, U, V, Buttons, ButtonNumber, Pov, Reserved1, Reserved2;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct JoyCapabilities
    {
        public ushort ManufacturerId, ProductId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ProductName;
        public uint XMin, XMax, YMin, YMax, ZMin, ZMax, ButtonCount, PeriodMin, PeriodMax;
        public uint RMin, RMax, UMin, UMax, VMin, VMax, Flags, MaxAxes, Axes, MaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string RegistryKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string OemDriver;
    }

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint joyGetNumDevs();

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint joyGetPosEx(uint id, ref JoyPosition position);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint joyGetDevCapsW(nuint id, out JoyCapabilities caps, uint size);
}

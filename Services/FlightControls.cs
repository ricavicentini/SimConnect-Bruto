using SharpGen.Runtime;
using Vortice.DirectInput;

sealed class FlightControls(RudderRelease rudderRelease, SimConnectWriter simConnect) : BackgroundService
{
    private const int HistorySize = 40;
    private const int MaxButtons = 128;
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
        if (rule.Buttons.Length == 0)
            return new(false, false, false, "O perfil selecionado não tem botões de leme à esquerda ou à direita.");
        if (!rule.Enabled)
            return new(false, true, false, "");
        if (!simConnect.CenterAvailable || !rule.CanRun(aircraft))
            return new(true, true, false, "Aguardando um voo compatível com o perfil selecionado.");

        lock (gate)
        {
            if (!devices.Values.Any(device => rule.ButtonsFor(device.Name, device.ButtonCount).Any()))
                return new(true, true, false, "Aguardando o controle do perfil selecionado.");
        }

        return new(true, true, true, "");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var input = DInput.DirectInput8Create();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(16));
        var controllers = new Dictionary<Guid, InputController>();
        uint nextId = 0;
        long nextScan = 0;
        try
        {
            do
            {
                var now = Environment.TickCount64;
                if (now >= nextScan)
                {
                    var attached = input.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly);
                    var attachedIds = attached.Select(instance => instance.InstanceGuid).ToHashSet();
                    foreach (var guid in controllers.Keys.Where(guid => !attachedIds.Contains(guid)).ToArray())
                    {
                        var removed = controllers[guid];
                        removed.Device.Dispose();
                        controllers.Remove(guid);
                        lock (gate)
                            devices.Remove(removed.Id);
                    }

                    foreach (var instance in attached)
                    {
                        if (controllers.ContainsKey(instance.InstanceGuid))
                            continue;

                        var controller = OpenController(input, instance, nextId);
                        if (controller is not null)
                        {
                            controllers.Add(instance.InstanceGuid, controller);
                            nextId++;
                        }
                    }

                    nextScan = now + 1000;
                }

                lock (gate)
                {
                    foreach (var controller in controllers.Values)
                        PollDevice(controller);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        finally
        {
            foreach (var controller in controllers.Values)
                controller.Device.Dispose();
        }
    }

    private static InputController? OpenController(IDirectInput8 input, DeviceInstance instance, uint id)
    {
        IDirectInputDevice8? device = null;
        try
        {
            device = input.CreateDevice(instance.InstanceGuid);
            device.SetDataFormat<RawJoystickState>().CheckError();
            device.SetCooperativeLevel(IntPtr.Zero, CooperativeLevel.NonExclusive | CooperativeLevel.Background).CheckError();
            var caps = device.Capabilities;
            device.Acquire();
            return new InputController(id, instance.InstanceName, Math.Clamp(caps.ButtonCount, 0, MaxButtons),
                caps.PovCount > 0, device);
        }
        catch (SharpGenException)
        {
            device?.Dispose();
            return null;
        }
    }

    private void PollDevice(InputController controller)
    {
        JoystickState state;
        try
        {
            if (controller.Device.Poll().Failure)
            {
                controller.Device.Acquire().CheckError();
                controller.Device.Poll().CheckError();
            }
            state = controller.Device.GetCurrentJoystickState();
        }
        catch (SharpGenException)
        {
            devices.Remove(controller.Id);
            controller.Device.Acquire();
            return;
        }

        var buttons = state.Buttons.Take(controller.ButtonCount).ToArray();
        var pov = controller.HasPov ? PovDirection(state.PointOfViewControllers[0]) : null;
        var current = new Controller(controller.Id, controller.Name, buttons.Length, buttons, pov);

        if (!devices.TryGetValue(controller.Id, out var previous))
        {
            devices[controller.Id] = current;
            return;
        }

        if (previous.ButtonStates.SequenceEqual(buttons) && previous.Pov == pov)
            return;

        devices[controller.Id] = current;
        RecordChanges(previous, current);

        var rule = rudderRelease.Current;
        if (rule.Enabled && rule.ReleasedLastButton(current.Name, previous.ButtonStates, current.ButtonStates))
            simConnect.QueueRudderRelease(rule);
    }

    private void RecordChanges(Controller previous, Controller current)
    {
        var time = DateTimeOffset.UtcNow;
        for (var index = 0; index < current.ButtonCount; index++)
        {
            if (previous.ButtonStates[index] != current.ButtonStates[index])
                AddEvent($"Botão {index + 1}", current.ButtonStates[index]);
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

    private static string PovDirection(int pov) =>
        pov < 0 || pov == 0xFFFF ? "Centro" : PovDirections[((pov + 2250) / 4500) % 8];

    private sealed record InputController(uint Id, string Name, int ButtonCount, bool HasPov, IDirectInputDevice8 Device);
    private sealed record Controller(uint Id, string Name, int ButtonCount, bool[] ButtonStates, string? Pov)
    {
        // Keep the original 32-bit field for existing API clients.
        public uint Buttons
        {
            get
            {
                uint mask = 0;
                for (var index = 0; index < Math.Min(ButtonCount, 32); index++)
                    if (ButtonStates[index])
                        mask |= 1u << index;
                return mask;
            }
        }
    }

    private sealed record ControlEvent(DateTimeOffset Time, string Device, uint DeviceId, string Control, bool Pressed);
}

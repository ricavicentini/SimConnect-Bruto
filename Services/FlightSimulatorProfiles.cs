using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

static class FlightSimulatorProfiles
{
    private const string ButtonPrefix = "Joystick Button ";

    public static IReadOnlyList<ControlProfile> Load(CancellationToken cancellationToken) =>
        ReadProfiles(cancellationToken).Select(file => file.Profile)
            .OrderBy(profile => profile.Device)
            .ThenBy(profile => profile.Name)
            .ThenBy(profile => profile.Scope)
            .ToArray();

    public static IResult Export(ProfileExport request, HttpContext context, CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Any(char.IsControl))
            return Results.BadRequest(new { message = "Informe um nome válido para o perfil." });

        var files = ReadProfiles(cancellationToken).ToArray();
        var source = files.FirstOrDefault(file => file.Profile.Id == request.SourceId);
        var destination = request.DestinationId is null ? null
            : files.FirstOrDefault(file => file.Profile.Id == request.DestinationId);
        if (source is null || (request.DestinationId is not null && destination is null))
            return Results.NotFound(new { message = "Perfil indisponível. Atualize a página e selecione novamente." });
        if (ReferenceEquals(source, destination) || (destination is not null && !SameDevice(source, destination)))
            return Results.BadRequest(new { message = "Escolha outro perfil do mesmo controle como destino." });

        var output = destination ?? source;
        if (files.Any(file => SameDevice(file, output) && SameScope(file, output)
            && file.Profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return Results.Conflict(new { message = "Já existe um perfil com esse nome nessa categoria." });

        try
        {
            XmlConvert.VerifyXmlChars(name);
        }
        catch (XmlException)
        {
            return Results.BadRequest(new { message = "O nome contém caracteres inválidos." });
        }

        var counts = destination is null ? KeepOnlyButtons(output.Device) : CopyButtons(source, destination);
        if (destination is not null && counts.Exported == 0)
            return Results.BadRequest(new { message = "Nenhuma atribuição de botão da origem é compatível com o destino." });

        output.FriendlyName.Value = name;
        output.FriendlyName.SetAttributeValue("Locked", "false");
        // MSFS exports the profile as an XML fragment with several top-level elements.
        var xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + string.Join("\n", output.Xml.Elements().Select(element => element.ToString())) + "\n";
        var invalidNameChars = Path.GetInvalidFileNameChars();
        var filename = string.Concat(name.Select(character => invalidNameChars.Contains(character) ? '-' : character))
            .TrimEnd('.', ' ');
        context.Response.Headers["X-Exported-Bindings"] = counts.Exported.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["X-Skipped-Bindings"] = counts.Skipped.ToString(CultureInfo.InvariantCulture);
        return Results.File(Encoding.UTF8.GetBytes(xml), "application/xml", filename + ".xml");
    }

    private static IEnumerable<ProfileDocument> ReadProfiles(CancellationToken cancellationToken)
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Packages", "Microsoft.Limitless_8wekyb3d8bbwe", "SystemAppData", "wgs");
        if (!OperatingSystem.IsWindows() || !Directory.Exists(directory))
            yield break;

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var file in Directory.EnumerateFiles(directory, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProfileDocument? profile = null;
            try
            {
                var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetRelativePath(directory, file))));
                profile = ReadProfile(file, id);
            }
            catch (Exception error) when (error is XmlException or IOException or UnauthorizedAccessException)
            {
                // WGS also contains binary files and can replace files during synchronization.
            }
            if (profile is not null)
                yield return profile;
        }
    }

    private static ProfileDocument? ReadProfile(string file, string id)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Fragment });
        var xml = new XElement("Profile");
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != 0)
                continue;

            // WGS profiles store Version, FriendlyName and Device as sibling elements.
            using var subtree = reader.ReadSubtree();
            xml.Add(XElement.Load(subtree));
        }

        var device = xml.Element("Device") ?? xml.Elements().Elements("Device").FirstOrDefault();
        var friendlyName = device?.Parent?.Element("FriendlyName");
        var name = friendlyName?.Value.Trim();
        var deviceName = (string?)device?.Attribute("DeviceName");
        if (friendlyName is null || device is null || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(deviceName))
            return null;

        var aircraft = device.Element("AircraftInfo");
        var aircraftPackage = (string?)aircraft?.Attribute("AircraftPackageName");
        var aircraftCategory = (string?)aircraft?.Attribute("CategoryName");
        var scope = aircraftPackage ?? aircraftCategory ?? "Geral";
        if (scope == "AIRPLANE")
            scope = "Aviões";

        var assignments = new Dictionary<int, HashSet<string>>();
        foreach (var action in device.Descendants("Action"))
        {
            var actionName = (string?)action.Attribute("ActionName");
            if (string.IsNullOrWhiteSpace(actionName))
                continue;

            foreach (var key in action.Descendants("KEY"))
            {
                if ((string?)key.Attribute("Information") is not { } input
                    || !input.StartsWith(ButtonPrefix, StringComparison.OrdinalIgnoreCase)
                    || !int.TryParse(input.AsSpan(ButtonPrefix.Length), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var button)
                    || button <= 0)
                    continue;

                if (!assignments.TryGetValue(button, out var actions))
                    assignments[button] = actions = new HashSet<string>(StringComparer.Ordinal);
                actions.Add(actionName);
            }
        }

        var profile = new ControlProfile(id, name, deviceName, scope, aircraftPackage, aircraftCategory,
            assignments.ToDictionary(entry => entry.Key, entry => entry.Value.ToArray()));
        return new ProfileDocument(profile, xml, device, friendlyName);
    }

    private static bool SameDevice(ProfileDocument left, ProfileDocument right) =>
        string.Equals(left.Profile.Device.Trim(), right.Profile.Device.Trim(), StringComparison.OrdinalIgnoreCase)
        && (string?)left.Device.Attribute("ProductID") == (string?)right.Device.Attribute("ProductID")
        && (string?)left.Device.Attribute("CompositeID") == (string?)right.Device.Attribute("CompositeID");

    private static bool SameScope(ProfileDocument left, ProfileDocument right) =>
        string.Equals(left.Profile.AircraftPackage, right.Profile.AircraftPackage, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.Profile.AircraftCategory, right.Profile.AircraftCategory, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<XElement> Actions(XElement device) => device.Elements("Context").Elements("Action");

    private static IEnumerable<XElement> Slots(XElement action) =>
        action.Elements().Where(element => element.Name.LocalName is "Primary" or "Secondary");

    private static bool IsButton(XElement binding) =>
        binding.Element("Axis") is null && binding.Elements("KEY").Any(key =>
            ((string?)key.Attribute("Information"))?.StartsWith(ButtonPrefix, StringComparison.OrdinalIgnoreCase) == true
            || ((string?)key.Attribute("Information"))?.StartsWith("Joystick Pov ", StringComparison.OrdinalIgnoreCase) == true
            || ((string?)key.Attribute("Information"))?.StartsWith("JoystickPov ", StringComparison.OrdinalIgnoreCase) == true);

    private static (int Exported, int Skipped) KeepOnlyButtons(XElement device)
    {
        var slots = Actions(device).SelectMany(Slots).ToArray();
        foreach (var slot in slots.Where(slot => !IsButton(slot)))
            slot.Remove();
        return (slots.Count(IsButton), 0);
    }

    private static (int Exported, int Skipped) CopyButtons(ProfileDocument source, ProfileDocument destination)
    {
        var sources = Actions(source.Device).ToLookup(ActionKey);
        var targets = Actions(destination.Device).ToLookup(ActionKey);
        var sameAttachments = SameScope(source, destination)
            && XNode.DeepEquals(source.Device.Element("SimAttachments"), destination.Device.Element("SimAttachments"));
        var copied = 0;
        foreach (var group in sources)
        {
            var matches = targets[group.Key];
            if (group.Count() != 1 || matches.Count() != 1 || (group.Key.Attachment is not null && !sameAttachments))
                continue;

            copied += CopyActionButtons(group.Single(), matches.Single());
        }
        return (copied, Actions(source.Device).SelectMany(Slots).Count(IsButton) - copied);
    }

    private static int CopyActionButtons(XElement source, XElement destination)
    {
        var sourceButtons = Slots(source).Where(IsButton).ToArray();
        var destinationSlots = Slots(destination).ToArray();
        var nonButtonSlots = destinationSlots.Where(slot => !IsButton(slot)).ToArray();
        string[] settings = ["Flag", "ValueEvent", "Delay"];
        if (sourceButtons.Length > 0 && nonButtonSlots.Length > 0
            && settings.Any(name => (string?)source.Attribute(name) != (string?)destination.Attribute(name)))
            return 0;

        destinationSlots.Where(IsButton).Remove();
        var copied = 0;
        foreach (var binding in sourceButtons)
        {
            var slot = destination.Element(binding.Name) is null ? binding.Name.LocalName
                : binding.Name == "Primary" ? "Secondary" : "Primary";
            if (destination.Element(slot) is null)
            {
                var copy = new XElement(slot, binding.Attributes(), binding.Nodes());
                if (slot == "Primary" && destination.Element("Secondary") is { } secondary)
                    secondary.AddBeforeSelf(copy);
                else
                    destination.Add(copy);
                copied++;
            }
        }

        if (copied > 0 && nonButtonSlots.Length == 0)
        {
            foreach (var name in settings)
                destination.SetAttributeValue(name, (string?)source.Attribute(name));
        }
        return copied;
    }

    private static (string? Context, string? Action, string? Attachment) ActionKey(XElement action) =>
        ((string?)action.Parent?.Attribute("ContextName"), (string?)action.Attribute("ActionName"),
            (string?)action.Attribute("SimAttachmentIdx"));

    private sealed record ProfileDocument(ControlProfile Profile, XElement Xml, XElement Device, XElement FriendlyName);
}

sealed record ProfileExport(string? SourceId, string? DestinationId, string? Name);

sealed record ControlProfile(string Id, string Name, string Device, string Scope, string? AircraftPackage,
    string? AircraftCategory, Dictionary<int, string[]> Buttons)
{
    public bool MatchesAircraft(AircraftIdentity aircraft)
    {
        if (AircraftPackage is null)
            return AircraftCategory is null || AircraftCategory.Equals(aircraft.Category, StringComparison.OrdinalIgnoreCase);

        var package = AircraftId(AircraftPackage);
        return package == AircraftId(aircraft.Package) || package == AircraftId(aircraft.SimObject);
    }

    private static string? AircraftId(string? name) => name is null ? null
        : string.Concat(name.ToLowerInvariant().Replace("-aircraft-", "-").Where(char.IsAsciiLetterOrDigit));
}

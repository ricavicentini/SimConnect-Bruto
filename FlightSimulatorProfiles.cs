using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

static class FlightSimulatorProfiles
{
    private const string ButtonPrefix = "Joystick Button ";

    public static IReadOnlyList<ControlProfile> Load(CancellationToken cancellationToken)
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Packages", "Microsoft.Limitless_8wekyb3d8bbwe", "SystemAppData", "wgs");
        if (!OperatingSystem.IsWindows() || !Directory.Exists(directory))
            return [];

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var profiles = new List<ControlProfile>();
        foreach (var file in Directory.EnumerateFiles(directory, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetRelativePath(directory, file))));
                if (ReadProfile(file, id) is { } profile)
                    profiles.Add(profile);
            }
            catch (Exception error) when (error is XmlException or IOException or UnauthorizedAccessException)
            {
                // WGS also contains binary files and can replace files during synchronization.
            }
        }

        return profiles.OrderBy(profile => profile.Device)
            .ThenBy(profile => profile.Name)
            .ThenBy(profile => profile.Scope)
            .ToArray();
    }

    private static ControlProfile? ReadProfile(string file, string id)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Fragment });
        string? name = null;
        XElement? device = null;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.Name is not ("FriendlyName" or "Device"))
                continue;

            // WGS profiles store Version, FriendlyName and Device as sibling elements.
            using var subtree = reader.ReadSubtree();
            var element = XElement.Load(subtree);
            if (element.Name == "FriendlyName")
                name = element.Value.Trim();
            else
                device = element;
        }

        var deviceName = (string?)device?.Attribute("DeviceName");
        if (device is null || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(deviceName))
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

        return new ControlProfile(id, name, deviceName, scope, aircraftPackage, aircraftCategory,
            assignments.ToDictionary(entry => entry.Key, entry => entry.Value.ToArray()));
    }
}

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

sealed record AircraftIdentity(string Title, string Category, string? Package, string? SimObject)
{
    public static AircraftIdentity FromPath(string title, string category, string path)
    {
        var segments = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var simObjects = Array.FindIndex(segments, name => name.Equals("SimObjects", StringComparison.OrdinalIgnoreCase));
        var package = simObjects > 0 ? segments[simObjects - 1] : null;
        var simObject = simObjects >= 0 && simObjects + 2 < segments.Length ? segments[simObjects + 2] : null;
        return new AircraftIdentity(title, category, package, simObject);
    }
}
sealed record ReadingsSnapshot(
    string Status,
    bool IsError,
    bool RudderTrimAvailable,
    RudderReleaseStatus RudderRelease,
    Dictionary<string, string> Units,
    SimConnectTelemetry[] Samples);

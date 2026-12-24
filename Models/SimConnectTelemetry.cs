sealed record SimConnectTelemetry(DateTimeOffset ReceivedAt, Dictionary<string, double> Values);

sealed record AutopilotSnapshot(
    bool Available,
    bool? Ap,
    bool? Hdg,
    bool? Nav,
    bool Apr,
    bool? Alt,
    bool? Vs,
    double? Heading,
    double? Altitude,
    double? VerticalSpeed);

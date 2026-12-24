var app = Builder.BuildWebApp(args).Build();

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/controls", (FlightControls controls, Readings readings) =>
    controls.Snapshot(readings.CurrentAircraft));
app.MapGet("/api/control-profiles", FlightSimulatorProfiles.Load);
app.MapPost("/api/control-profiles/export", FlightSimulatorProfiles.Export);
app.MapPost("/api/control-profile", (SelectControlProfile selection, RudderRelease rudderRelease,
    CancellationToken cancellationToken) =>
{
    var profile = selection.ProfileId is null ? null : FlightSimulatorProfiles.Load(cancellationToken)
        .FirstOrDefault(profile => profile.Id == selection.ProfileId);
    if (selection.ProfileId is not null && profile is null)
        return Results.NotFound(new { message = "Perfil indisponível. Atualize a página e selecione novamente." });

    rudderRelease.SelectProfile(profile);
    return Results.Ok(new { selectedProfileId = profile?.Id });
});
app.MapGet("/samples", (Readings readings, SimConnectWriter simConnect, FlightControls controls) =>
    readings.Snapshot(simConnect.CenterAvailable, controls.RudderReleaseStatus(readings.CurrentAircraft)));
app.MapGet("/api/hud", (Readings readings, SimConnectWriter simConnect, FlightControls controls) =>
    readings.HudSnapshot(simConnect.CenterAvailable, controls.RudderReleaseStatus(readings.CurrentAircraft)));
app.MapPost("/api/autopilot/{control}", async (
    string control, AutopilotCommand command, SimConnectWriter simConnect, CancellationToken cancellationToken) =>
{
    if (Autopilot.Resolve(control, command) is not { } action)
        return Results.BadRequest(new { message = "Comando ou valor de piloto automático inválido." });

    var error = await simConnect.SetAutopilot(action.Event, action.Data, action.Slot, cancellationToken);
    return error is null
        ? Results.Ok(new { message = "Comando enviado ao simulador." })
        : Results.Json(new { message = error }, statusCode: 503);
});
app.MapPost("/rudder/auto-center", (SetRudderRelease setting, RudderRelease rudderRelease,
    Readings readings, FlightControls controls) =>
{
    if (!rudderRelease.SetEnabled(setting.Enabled))
        return Results.BadRequest(new { message = "Selecione um perfil com botões de leme à esquerda ou à direita." });

    return Results.Ok(controls.RudderReleaseStatus(readings.CurrentAircraft));
});
app.MapPost("/{trim}-trim/center", async (
    string trim, HttpRequest request, SimConnectWriter simConnect, CancellationToken cancellationToken) =>
{
    CenterEvent? command = trim switch
    {
        "rudder" => CenterEvent.RudderTrim,
        "aileron" => CenterEvent.AileronTrim,
        "elevator" => CenterEvent.ElevatorTrim,
        _ => null
    };
    if (command is null)
        return Results.NotFound();
    if (!request.HasJsonContentType())
        return Results.Json(new { message = "Envie a solicitação como JSON." }, statusCode: 415);

    var error = await simConnect.CenterTrim(command.Value, cancellationToken);
    return error is null
        ? Results.Ok(new { message = "Comando enviado." })
        : Results.Json(new { message = error }, statusCode: 503);
});
app.Run();

sealed record SelectControlProfile(string? ProfileId);
sealed record SetRudderRelease(bool Enabled);

using System.Text.Json.Serialization;

public static class Builder
{
    public static WebApplicationBuilder BuildWebApp(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton<SimConnectReader>();
        builder.Services.AddSingleton<SimConnectWriter>();
        builder.Services.AddHostedService<SimConnectSession>();
        builder.Services.AddSingleton<Readings>();
        builder.Services.AddSingleton<FlightControls>();
        builder.Services.AddSingleton<RudderRelease>();
        builder.Services.AddHostedService(services => services.GetRequiredService<FlightControls>());
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals);
        return builder;
    }
}

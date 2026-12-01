using System.Diagnostics;
using OpenTelemetry.Trace;

namespace NeurocentricAI.Api.Observability;

public static class Telemetry
{
    public static readonly ActivitySource Source = new("NeurocentricAI");

    public static void AddTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOpenTelemetry()
            .WithTracing(builder => builder
                .AddSource("NeurocentricAI")
                .AddAspNetCoreInstrumentation()
                .AddOtlpExporter(options =>
                {
                    options.Endpoint = new Uri(configuration["Otlp:Endpoint"] ?? "http://localhost:4317");
                }));
    }
}

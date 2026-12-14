using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace FileWatcherService;

public static class TelemetryHosting
{
    public static IHostApplicationBuilder AddFileWatcherTelemetry(this IHostApplicationBuilder builder, string instanceName)
    {
        builder.Services.AddSingleton<TelemetryState>();
        builder.Services.AddSingleton<FileWatcherMetrics>();

        var connectionString = GetConnectionString(builder.Configuration);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.WriteLine("Application Insights is not configured; the service will run without Azure telemetry.");
            return builder;
        }

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(
                    serviceName: "FileWatcherService",
                    serviceNamespace: "ETC",
                    serviceVersion: "1.1.0",
                    serviceInstanceId: instanceName)
                .AddAttributes(new KeyValuePair<string, object>[]
                {
                    new("deployment.environment", builder.Environment.EnvironmentName),
                    new("host.name", Environment.MachineName),
                    new("service.instance.id", instanceName)
                }))
            .WithTracing(tracing => tracing
                .AddSource(FileWatcherMetrics.ActivitySourceName)
                .AddHttpClientInstrumentation()
                .AddAzureMonitorTraceExporter(options => options.ConnectionString = connectionString))
            .WithMetrics(metrics => metrics
                .AddMeter(FileWatcherMetrics.MeterName)
                .AddRuntimeInstrumentation()
                .AddHttpClientInstrumentation()
                .AddAzureMonitorMetricExporter(options => options.ConnectionString = connectionString));

        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
            logging.ParseStateValues = true;
            logging.AddAzureMonitorLogExporter(options => options.ConnectionString = connectionString);
        });

        Console.WriteLine("Application Insights OpenTelemetry export enabled.");
        return builder;
    }

    public static string? GetConnectionString(IConfiguration configuration)
    {
        var fromConfig = configuration["ApplicationInsights:ConnectionString"];
        if (!string.IsNullOrWhiteSpace(fromConfig))
            return fromConfig;

        return Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING");
    }
}

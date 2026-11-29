using System.Text.Json;
using Clinical.Api.Grpc;
using Clinical.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddClinicalCore(builder.Configuration);

builder.Services
    .AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy("Process is running."), tags: ["live", "ready"]);

var internalGrpcOptions = new InternalGrpcOptions();
builder.Configuration.GetSection(InternalGrpcOptions.SectionName).Bind(internalGrpcOptions);

LoadedInternalGrpcMaterial? grpcMaterial = null;
if (internalGrpcOptions.Enabled)
{
    grpcMaterial = internalGrpcOptions.ValidateAndLoadMaterial();
    builder.Services.AddSingleton(grpcMaterial);
    builder.Services.AddSingleton(new InternalServiceKeyAuthenticator(grpcMaterial.InternalServiceKeyBytes));
    builder.Services.AddGrpc();

    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        var httpPort = ResolveHttpPort(builder.Configuration);
        kestrel.ListenAnyIP(httpPort, listen =>
        {
            listen.Protocols = HttpProtocols.Http1;
        });

        kestrel.Listen(grpcMaterial.BindAddress, grpcMaterial.Port, listen =>
        {
            listen.Protocols = HttpProtocols.Http2;
            listen.UseHttps(grpcMaterial.ServerCertificate);
        });
    });
}

var app = builder.Build();

// Technical probes report process availability only ("process-only").
// They do not imply PostgreSQL connectivity, tenant provisioning, or clinical readiness.
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live"),
    ResponseWriter = (context, report) => WriteHealthResponseAsync(context, report, probe: "live", scope: "process-only")
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = (context, report) => WriteHealthResponseAsync(context, report, probe: "ready", scope: "process-only")
});

if (internalGrpcOptions.Enabled && grpcMaterial is not null)
{
    app.MapGrpcService<ClinicalProvisioningGrpcService>();
    app.Logger.LogInformation(
        "Clinical.Api internal TLS gRPC service enabled (Port={GrpcPort}, TlsEnabled=true).",
        grpcMaterial.Port);
}

app.Logger.LogInformation(
    "Clinical.Api initialized (Environment={EnvironmentName}, HealthScope={HealthScope}, InternalGrpcEnabled={InternalGrpcEnabled}).",
    app.Environment.EnvironmentName,
    "process-only",
    internalGrpcOptions.Enabled);

await app.RunAsync();

static int ResolveHttpPort(IConfiguration configuration)
{
    var urls = configuration["ASPNETCORE_URLS"];
    if (!string.IsNullOrWhiteSpace(urls)
        && Uri.TryCreate(urls.Split(';', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), UriKind.Absolute, out var uri)
        && uri.Port > 0)
    {
        return uri.Port;
    }

    return InternalGrpcOptions.DefaultHttpPort;
}

static Task WriteHealthResponseAsync(HttpContext context, HealthReport report, string probe, string scope)
{
    context.Response.ContentType = "application/json; charset=utf-8";

    var payload = new
    {
        status = report.Status.ToString(),
        service = "saas-clinical",
        probe,
        scope
    };

    return context.Response.WriteAsync(JsonSerializer.Serialize(payload), context.RequestAborted);
}

public partial class Program;

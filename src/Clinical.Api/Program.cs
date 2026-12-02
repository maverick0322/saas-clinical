using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using Clinical.Api.Auth;
using Clinical.Api.Endpoints;
using Clinical.Api.Grpc;
using Clinical.Api.Http;
using Clinical.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

JwtSecurityTokenHandler.DefaultMapInboundClaims = false;

builder.Services.AddClinicalCore(builder.Configuration);
builder.Services.AddScoped<ClinicalAuthorizationRequestExecutor>();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ClinicalHttpExceptionHandler>();
builder.Services.AddOpenApi();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services
    .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IConfiguration>((options, configuration) =>
    {
        var jwtOptions = new ClinicalJwtOptions();
        configuration.GetSection(ClinicalJwtOptions.SectionName).Bind(jwtOptions);
        options.MapInboundClaims = false;
        options.TokenValidationParameters = jwtOptions.CreateTokenValidationParameters();
    });

builder.Services.AddAuthorization();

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
    builder.Services.AddSingleton(new InternalServiceKeyAuthenticator(grpcMaterial));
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

ValidateJwtConfigurationAtStartup(app);

app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment() || app.Configuration.GetValue("OpenApi:Enabled", false))
{
    app.MapOpenApi("/openapi/v1.json");
}

// Technical probes report process availability only ("process-only").
// They do not imply PostgreSQL connectivity, tenant provisioning, or clinical readiness.
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live"),
    ResponseWriter = (context, report) => WriteHealthResponseAsync(context, report, probe: "live", scope: "process-only")
}).AllowAnonymous();

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = (context, report) => WriteHealthResponseAsync(context, report, probe: "ready", scope: "process-only")
}).AllowAnonymous();

app.MapPatientEndpoints();
app.MapClinicalRecordEndpoints();
app.MapTreatingSpecialistEndpoints();
app.MapClinicalHistoryEndpoints();
app.MapPreparationEndpoints();
app.MapEncounterEndpoints();
app.MapClinicalNoteEndpoints();
app.MapIndicationEndpoints();
app.MapTimelineEndpoints();
app.MapMetricsEndpoints();

if (internalGrpcOptions.Enabled && grpcMaterial is not null)
{
    app.MapGrpcService<ClinicalProvisioningGrpcService>();
    app.MapGrpcService<ClinicalAccessGrpcService>();
    app.MapGrpcService<ClinicalEncounterGrpcService>();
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

static void ValidateJwtConfigurationAtStartup(WebApplication app)
{
    var jwtOptions = new ClinicalJwtOptions();
    app.Configuration.GetSection(ClinicalJwtOptions.SectionName).Bind(jwtOptions);

    try
    {
        _ = app.Services
            .GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
    }
    catch (Exception ex)
    {
        app.Logger.LogCritical(
            "Clinical.Api failed JWT configuration validation at startup ({ExceptionType}).",
            ex.GetType().Name);
        throw;
    }

    if (!jwtOptions.AuthenticationEnabled)
    {
        app.Logger.LogWarning(
            "Clinical JWT authentication is explicitly disabled (Jwt:AuthenticationEnabled=false). Protected clinical endpoints will reject all requests.");
    }
}

public partial class Program;

using Aspire.Hosting.Dotnet;

var builder = DistributedApplication.CreateBuilder(args);

// 1. Database: managed PostgreSQL 18 container with version-scoped persistent local volume
//    (PG 18+ mounts /var/lib/postgresql automatically when WithImageTag precedes WithDataVolume).
//    Resource name "PocketMoney" injects ConnectionStrings__PocketMoney into API.
var postgres = builder.AddPostgres("postgres")
    .WithImageTag("18")
    .WithDataVolume("pocketmoney-postgres18-data")
    .WithLifetime(ContainerLifetime.Persistent);

var db = postgres.AddDatabase("PocketMoney", databaseName: "pocketmoney_dev");

// 2. API: depends on and waits for PostgreSQL before starting.
//    Applies EF Core migrations on startup and exposes /healthz once DB is reachable.
var api = builder.AddDotnetProject(
        "api",
        "../../Presentation/PocketMoney.Api/PocketMoney.Api.csproj",
        options => options.LaunchProfileName = "http")
    .WithReference(db)
    .WaitFor(db)
    .WithHttpHealthCheck("/healthz")
    .WithExternalHttpEndpoints();

// 3. Client (Blazor WASM): depends on and waits for API to pass /healthz.
var client = builder.AddDotnetProject(
        "client",
        "../../Presentation/PocketMoney.Client/PocketMoney.Client.csproj",
        options => options.LaunchProfileName = "http")
    .WithReference(api)
    .WaitFor(api)
    .WithHttpHealthCheck("/")
    .WithExternalHttpEndpoints();

// Wire the client's HTTP endpoint into API's ClientBaseUrl so invitation links
// generated under Aspire resolve to the orchestrated Blazor client (C5, L11).
api.WithEnvironment("ClientBaseUrl", client.GetEndpoint("http"));

builder.Build().Run();

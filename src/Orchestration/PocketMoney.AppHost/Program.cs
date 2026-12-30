using Aspire.Hosting.Dotnet;

var builder = DistributedApplication.CreateBuilder(args);

// 1. Database: managed PostgreSQL 16 container with persistent local volume.
//    Resource name "PocketMoney" injects ConnectionStrings__PocketMoney into API.
var postgres = builder.AddPostgres("postgres")
    .WithImageTag("16")
    .WithDataVolume("pocketmoney-postgres-data")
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
builder.AddDotnetProject(
        "client",
        "../../Presentation/PocketMoney.Client/PocketMoney.Client.csproj",
        options => options.LaunchProfileName = "http")
    .WithReference(api)
    .WaitFor(api)
    .WithHttpHealthCheck("/")
    .WithExternalHttpEndpoints();

builder.Build().Run();

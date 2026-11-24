using System.Text.Json;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if (args.Length != 5 || (args[4] != "--apply" && args[4] != "--report"))
    throw new ArgumentException("Usage: RealPropertyDocumentSeed <API directory> <tenant ID> <matter ID> <administrative actor ID> --apply|--report");
var apiDirectory = Path.GetFullPath(args[0]);
var tenantId = Guid.Parse(args[1]);
var matterId = Guid.Parse(args[2]);
var actorId = Guid.Parse(args[3]);
if (tenantId == Guid.Empty || actorId == Guid.Empty) throw new ArgumentException("A real tenant and administrative actor ID are required.");
var configuration = new ConfigurationBuilder().SetBasePath(apiDirectory)
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", optional: true)
    .AddEnvironmentVariables().Build();
var services = new ServiceCollection();
services.AddSingleton<IConfiguration>(configuration);
services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Error));
services.AddLegalInfrastructure(configuration);
await using var provider = services.BuildServiceProvider();
using var scope = provider.CreateScope();
var samples = scope.ServiceProvider.GetRequiredService<ILegalSampleCorpusService>();
if (args[4] == "--report")
    Console.WriteLine(JsonSerializer.Serialize(await samples.InspectLegacyAsync(tenantId, matterId), new JsonSerializerOptions { WriteIndented = true }));
else
    Console.WriteLine(JsonSerializer.Serialize(await samples.GenerateAsync(tenantId, actorId, matterId), new JsonSerializerOptions { WriteIndented = true }));

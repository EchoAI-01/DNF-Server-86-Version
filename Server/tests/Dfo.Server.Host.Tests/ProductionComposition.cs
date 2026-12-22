using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Dfo.Server.Host.Tests;

/// <summary>The executable's composition over a throwaway database, with listeners selected by the fixture.</summary>
internal sealed class ProductionComposition : IDisposable
{
    private readonly string directory;
    private readonly IHost host;
    private readonly ConfigurationManager configuration;

    private ProductionComposition(string directory, IHost host, IServiceCollection services, ConfigurationManager configuration) =>
        (this.directory, this.host, Services, this.configuration) = (directory, host, services, configuration);

    public IServiceCollection Services { get; }

    public IServiceProvider Provider => host.Services;

    public Task StartAsync(CancellationToken token) => host.StartAsync(token);
    public Task StopAsync(CancellationToken token) => host.StopAsync(token);

    /// <summary>
    /// This server's classes the container constructs: registered implementation types, and the instances factory
    /// registrations produce. Objects a service assembles for itself are not here; their owner holds the dependency.
    /// </summary>
    public IReadOnlyList<Type> Built()
    {
        using var scope = host.Services.CreateScope();
        var produced = Services
            .Where(x => !x.IsKeyedService && x.ImplementationFactory is not null && !x.ServiceType.ContainsGenericParameters)
            .Select(x => x.ServiceType).Distinct()
            .SelectMany(x => scope.ServiceProvider.GetServices(x)).OfType<object>().Select(x => x.GetType());
        return Services.Where(x => !x.IsKeyedService).Select(x => x.ImplementationType).OfType<Type>().Concat(produced)
            .Where(x => x.Assembly.GetName().Name!.StartsWith("Dfo.", StringComparison.Ordinal) && !x.ContainsGenericParameters)
            .Distinct().ToArray();
    }

    public static ProductionComposition Build(Action<IServiceCollection>? configure = null, IReadOnlyList<string>? hostArgs = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"required-dependencies-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        // Build the shipped composition with both HTTP features by default so graph assertions cover them.
        var configuration = ServerConfiguration.Load(
        [
            $"--Database:Path={Path.Combine(directory, "test.db")}", "--ContentWarmup:Enabled=false", "--Networking:Enabled=false",
            "--LauncherAuth:Enabled=true", "--LauncherAuth:ListenUrl=http://127.0.0.1:41831/",
            "--GmWeb:Enabled=true", "--GmWeb:ListenUrl=http://127.0.0.1:41832/",
            .. hostArgs ?? [],
        ], out _);
        IServiceCollection? captured = null;
        try
        {
            var host = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
                .UseEnvironment(Environments.Production)
                .UseContentRoot(AppContext.BaseDirectory)
                .ConfigureAppConfiguration((_, sources) =>
                {
                    sources.Sources.Clear();
                    sources.AddConfiguration(configuration);
                })
                .Compose(configuration)
                .ConfigureServices(services =>
                {
                    configure?.Invoke(services);
                    captured = services;
                })
                .Build();
            return new(directory, host, captured!, configuration);
        }
        catch
        {
            configuration.Dispose();
            Directory.Delete(directory, recursive: true);
            throw;
        }
    }

    public void Dispose()
    {
        host.Dispose();
        configuration.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
    }
}

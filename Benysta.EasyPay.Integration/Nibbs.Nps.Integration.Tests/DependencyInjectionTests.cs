using Microsoft.Extensions.DependencyInjection;
using Nibbs.Nps.Integration.Abstractions;
using Nibbs.Nps.Integration.Configuration;
using Nibbs.Nps.Integration.Inbound;

namespace Nibbs.Nps.Integration.Tests;

public class DependencyInjectionTests
{
    [Fact]
    public void Resolves_the_client_and_webhook_processor_with_their_loggers()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<NpsOptions>(o =>
        {
            o.BaseUrl = "https://nps.example.test/nps";
            o.SourceId = "999999";
        });
        services.AddNpsIntegration();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INpsApiClient>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INpsWebhookProcessor>());
    }
}

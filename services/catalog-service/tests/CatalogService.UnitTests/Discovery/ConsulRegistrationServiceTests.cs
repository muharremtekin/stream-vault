using Consul;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using CatalogService.Api.Discovery;
using CatalogService.Infrastructure.Discovery;
using Xunit;

namespace CatalogService.UnitTests.Discovery;

public sealed class ConsulRegistrationServiceTests : IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly Mock<IAgentEndpoint> _agent = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConsulRegistrationService _service;

    public ConsulRegistrationServiceTests()
    {
        var consulClient = new Mock<IConsulClient>();
        consulClient.Setup(client => client.Agent).Returns(_agent.Object);
        var lifetime = new Mock<IHostApplicationLifetime>();
        lifetime.Setup(l => l.ApplicationStopping).Returns(_stopping.Token);

        _service = new ConsulRegistrationService(
            consulClient.Object,
            new ConsulRegistrationSettings("catalog-service", "catalog-service.internal", 5000),
            lifetime.Object,
            NullLogger<ConsulRegistrationService>.Instance)
        {
            RetryDelay = TimeSpan.FromMilliseconds(1)
        };
    }

    [Fact]
    public async Task Execute_WhenConsulFailsAtFirst_RegistersUnderServiceName()
    {
        var accepted = new TaskCompletionSource<AgentServiceRegistration>();
        var attempts = 0;
        _agent.Setup(agent => agent.ServiceRegister(It.IsAny<AgentServiceRegistration>(), It.IsAny<CancellationToken>()))
            .Returns((AgentServiceRegistration registration, CancellationToken _) =>
            {
                if (++attempts < 3)
                    return Task.FromException<WriteResult>(new HttpRequestException("Connection refused"));
                accepted.SetResult(registration);
                return Task.FromResult(new WriteResult());
            });

        await _service.StartAsync(CancellationToken.None);
        var registration = await accepted.Task.WaitAsync(WaitLimit);

        Assert.Equal("catalog-service", registration.ID);
        Assert.Equal("catalog-service", registration.Name);
        Assert.Equal("http://catalog-service.internal:5000/health/live", registration.Check.HTTP);
        await StopAsync();
        Assert.Equal(3, attempts);
        _agent.Verify(agent => agent.ServiceDeregister("catalog-service", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Stop_WhileRegistrationRetries_DeregistersLast()
    {
        var calls = new List<string>();
        var firstAttempt = new TaskCompletionSource();
        _agent.Setup(agent => agent.ServiceRegister(It.IsAny<AgentServiceRegistration>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                calls.Add("register");
                firstAttempt.TrySetResult();
                return Task.FromException<WriteResult>(new HttpRequestException("Connection refused"));
            });
        _agent.Setup(agent => agent.ServiceDeregister("catalog-service", It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("deregister"))
            .ReturnsAsync(new WriteResult());

        await _service.StartAsync(CancellationToken.None);
        await firstAttempt.Task.WaitAsync(WaitLimit);
        await StopAsync();

        Assert.True(_service.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Equal("deregister", calls[^1]);
        Assert.Single(calls, "deregister");
    }

    public void Dispose()
    {
        _service.Dispose();
        _stopping.Dispose();
    }

    // The host cancels ApplicationStopping before it stops the services.
    private async Task StopAsync()
    {
        await _stopping.CancelAsync();
        await _service.StopAsync(CancellationToken.None).WaitAsync(WaitLimit);
    }
}

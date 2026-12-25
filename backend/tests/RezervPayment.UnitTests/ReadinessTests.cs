using RezervPayment.Application;
using Xunit;

namespace RezervPayment.UnitTests;

public class ReadinessTests
{
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task RequiresBothServices(bool mysql, bool redis, bool expected)
    {
        var check = new CheckReadiness([new Probe(mysql), new Probe(redis)]);
        Assert.Equal(expected, await check.ExecuteAsync(default));
    }

    private sealed class Probe(bool ready) : IReadinessProbe
    {
        public Task<bool> IsReadyAsync(CancellationToken token) => Task.FromResult(ready);
    }
}

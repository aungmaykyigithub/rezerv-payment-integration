namespace RezervPayment.Application;

public interface IReadinessProbe
{
    Task<bool> IsReadyAsync(CancellationToken cancellationToken);
}

public sealed class CheckReadiness(IEnumerable<IReadinessProbe> probes)
{
    public async Task<bool> ExecuteAsync(CancellationToken cancellationToken)
    {
        var results = await Task.WhenAll(probes.Select(p => p.IsReadyAsync(cancellationToken)));
        return results.Length > 0 && results.All(ready => ready);
    }
}

namespace OdinBench;

// One instance per recording. The sampling loop only reads the latest immutable result.
internal sealed class ScalingMonitor(Func<CancellationToken, Task<string>> read)
{
    private volatile NeuralScale latest = NeuralScale.Missing;
    public NeuralScale Latest => latest;

    public async Task RunAsync(string serial, ContainerSnapshot? game, CancellationToken stop)
    {
        if (serial != ContainerReader.Trusted || game == null) return;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    limit.CancelAfter(TimeSpan.FromSeconds(2));
                    try
                    {
                        var result = NeuralScale.Parse(await read(limit.Token).ConfigureAwait(false));
                        limit.Token.ThrowIfCancellationRequested();
                        latest = result;
                    }
                    catch (Exception) when (!stop.IsCancellationRequested) { latest = NeuralScale.Missing; }
                }
                await Task.Delay(TimeSpan.FromSeconds(2), stop).ConfigureAwait(false);
            }
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
    }
}

namespace SoulCore.Host.Loop;

/// <summary>
/// One piece of model work at a time. Chat and the assignment runner share it
/// so they never drive the desktop together.
/// </summary>
public sealed class WorkTurnGate
{
    private readonly SemaphoreSlim _sem = new(1, 1);
    private readonly object _interruptGate = new();
    private CancellationTokenSource _interrupt = new();

    public Task WaitAsync(CancellationToken cancellationToken) => _sem.WaitAsync(cancellationToken);

    public void Release() => _sem.Release();

    /// <summary>Token for the pass that currently holds the gate. Cancelled by <see cref="Interrupt"/>.</summary>
    public CancellationToken WorkToken
    {
        get
        {
            lock (_interruptGate)
                return _interrupt.Token;
        }
    }

    /// <summary>
    /// Kayleigh said stop (or closed the course) while a tool pass is in flight.
    /// Cancels that pass so her message does not wait out the round.
    /// </summary>
    public void Interrupt()
    {
        CancellationTokenSource previous;
        lock (_interruptGate)
        {
            previous = _interrupt;
            _interrupt = new CancellationTokenSource();
        }

        try
        {
            previous.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // already released
        }
    }
}

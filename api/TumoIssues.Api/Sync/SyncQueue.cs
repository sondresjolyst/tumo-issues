using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;

namespace TumoIssues.Api.Sync;

/// <summary>
/// Repositories waiting for a first sync, such as ones just added to the installation, and a request for a full run
/// when the App is installed. A singleton.
/// When the queue is full the repository is left out, and the next catch-up run syncs it because it has never been synced.
/// </summary>
[SuppressMessage("Naming", "CA1711", Justification = "It is a queue, and the catch-up sync reads it by this name.")]
public sealed class SyncQueue
{
    public const int Capacity = 1000;

    private readonly Channel<long> _channel = Channel.CreateBounded<long>(new BoundedChannelOptions(Capacity)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
    });

    private int _fullRunRequested;

    /// <summary>Queues a repository by its GitHub ID. Returns false when the queue is full.</summary>
    public bool TryEnqueue(long repositoryId) => _channel.Writer.TryWrite(repositoryId);

    /// <summary>Asks the catch-up service to start a full run now. It wakes the service even when the queue is full.</summary>
    public void RequestFullRun()
    {
        Volatile.Write(ref _fullRunRequested, 1);
        _channel.Writer.TryWrite(WakeUp);
    }

    /// <summary>Returns true once for each request, however many came before it.</summary>
    public bool TryTakeFullRunRequest() => Interlocked.Exchange(ref _fullRunRequested, 0) == 1;

    /// <summary>Queued instead of a repository ID to wake the reader. GitHub IDs are never zero.</summary>
    public const long WakeUp = 0;

    public ChannelReader<long> Reader => _channel.Reader;
}

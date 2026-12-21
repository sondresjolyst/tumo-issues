using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;

namespace TumoIssues.Api.Sync;

/// <summary>
/// Repositories waiting for a first sync, such as ones just added to the installation. A singleton.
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

    /// <summary>Queues a repository by its GitHub ID. Returns false when the queue is full.</summary>
    public bool TryEnqueue(long repositoryId) => _channel.Writer.TryWrite(repositoryId);

    public ChannelReader<long> Reader => _channel.Reader;
}

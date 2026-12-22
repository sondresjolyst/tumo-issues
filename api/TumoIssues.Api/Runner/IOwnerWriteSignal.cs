namespace TumoIssues.Api.Runner;

/// <summary>Tells the owner write runner that new writes are queued. Callers wake it after their transaction commits.</summary>
public interface IOwnerWriteSignal
{
    void Wake();
}

/// <summary>Stands in until the runner exists, so the callers can wake it already.</summary>
public sealed class IdleOwnerWriteSignal : IOwnerWriteSignal
{
    public void Wake()
    {
    }
}

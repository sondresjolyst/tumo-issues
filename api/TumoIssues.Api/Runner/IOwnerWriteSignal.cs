namespace TumoIssues.Api.Runner;

/// <summary>Tells the owner write runner that new writes are queued. Callers wake it after their transaction commits.</summary>
public interface IOwnerWriteSignal
{
    void Wake();
}

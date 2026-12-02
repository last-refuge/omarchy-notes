namespace OmarchyNotes.Core;

/// <summary>Cancellation flows with a single background operation, never across unrelated requests.</summary>
public static class OperationCancellation
{
    private static readonly AsyncLocal<CancellationToken> Current = new();
    public static IDisposable Begin(CancellationToken token)
    {
        var scope=new Scope(Current.Value);Current.Value=token;return scope;
    }
    public static void Check() => Current.Value.ThrowIfCancellationRequested();
    private sealed class Scope(CancellationToken previous):IDisposable
    {
        private int disposed;
        public void Dispose() { if(Interlocked.Exchange(ref disposed,1)==0)Current.Value=previous; }
    }
}

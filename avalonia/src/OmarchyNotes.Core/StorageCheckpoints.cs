namespace OmarchyNotes.Core;

/// <summary>Internal phase observer for deterministic owned-process interruption tests.</summary>
internal static class StorageCheckpoints
{
    private static readonly AsyncLocal<Action<string>?> Observer=new();
    internal static IDisposable Begin(Action<string> observer)
    { var scope=new Scope(Observer.Value);Observer.Value=observer;return scope; }
    internal static void Notify(string phase)=>Observer.Value?.Invoke(phase);
    private sealed class Scope(Action<string>? previous):IDisposable
    { public void Dispose()=>Observer.Value=previous; }
}

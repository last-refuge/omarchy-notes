namespace OmarchyNotes.Core;

/// <summary>Definitive ownership contention before this opener has sent or written anything.</summary>
public sealed class LibraryBusyException(string message="This library is owned by another Notes process. Close it or wait for its endpoint to become ready."):IOException(message);

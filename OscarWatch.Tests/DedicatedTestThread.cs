namespace OscarWatch.Tests;

/// <summary>
/// Runs a test TCP accept loop off the thread pool. A full <c>dotnet test</c>
/// run keeps the pool busy, and a five-second wait for <c>Task.Run</c> then
/// fails even though the listener is already bound.
/// </summary>
internal static class DedicatedTestThread
{
    public static Task Run(Func<Task> work) =>
        Task.Factory.StartNew(
            work,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();
}

using System.Collections.Concurrent;

namespace AudioPanel11;

// All Core Audio control and resource lifetime operations run on one MTA thread.
internal sealed class AudioWorker : IDisposable
{
    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread thread;
    public AudioWorker()
    {
        thread = new Thread(() => { foreach (var action in queue.GetConsumingEnumerable()) action(); }) { IsBackground = true, Name = "AudioPanel control" };
        thread.SetApartmentState(ApartmentState.MTA); thread.Start();
    }
    public Task<T> InvokeAsync<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try { queue.Add(() => { try { completion.SetResult(work()); } catch (Exception ex) { completion.SetException(ex); } }); }
        catch (InvalidOperationException) { completion.SetException(new ObjectDisposedException(nameof(AudioWorker))); }
        return completion.Task;
    }
    public Task InvokeAsync(Action work) => InvokeAsync(() => { work(); return true; });
    public void Dispose() => queue.CompleteAdding();
}

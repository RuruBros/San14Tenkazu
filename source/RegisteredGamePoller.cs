using System.Collections.Concurrent;

namespace San14Tenkazu;

// A registered-officer window and its owner both need timely process checks
// while other background work occupies the shared thread pool. Each window
// creates its worker on the first poll and stops it on Closed. Only the UI
// thread submits requests and closes the queue, never blocking on a scan.
internal sealed class RegisteredGamePoller
{
    private readonly BlockingCollection<TaskCompletionSource<bool>> requests = new();

    internal RegisteredGamePoller(Func<bool> detect)
    {
        var worker = new Thread(() =>
        {
            using (requests)
            {
                foreach (var result in requests.GetConsumingEnumerable())
                {
                    try { result.SetResult(detect()); }
                    catch (Exception error) { result.SetException(error); }
                }
            }
        }) { IsBackground = true, Name = "Registered officer game detection" };
        worker.Start();
    }

    internal Task<bool> ReadAsync()
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.Add(result);
        return result.Task;
    }

    internal void Stop() => requests.CompleteAdding();
}

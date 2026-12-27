namespace Services.Interfaces
{
    public interface IBackgroundWorkQueue
    {
        void Enqueue(Func<IServiceProvider, CancellationToken, Task> workItem);
        ValueTask<Func<IServiceProvider, CancellationToken, Task>> DequeueAsync(CancellationToken cancellationToken);
    }
}

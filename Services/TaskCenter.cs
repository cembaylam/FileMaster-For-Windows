namespace FileMaster.Services;

/// <summary>Background file operations (paste, delete, link), shared by all tabs. <c>w</c> lists them, the status bar shows the
/// running count, and quitting asks first while any are running. UI thread only.</summary>
public static class TaskCenter
{
    public enum State { Running, Finished, Failed }

    public sealed class Item
    {
        public int Id { get; init; }
        public required string Title { get; init; }
        public State State { get; set; }
        public int Done { get; set; }
        public int Total { get; set; }
        public string? Error { get; set; }
        public DateTime Started { get; } = DateTime.Now;
        public CancellationTokenSource Cancel { get; } = new();
    }

    private static readonly List<Item> _items = new();
    private static int _nextId;

    public static event Action? Changed;
    public static IReadOnlyList<Item> Items => _items;
    public static int Running => _items.Count(i => i.State == State.Running);

    public static Item Start(string title, int total)
    {
        var item = new Item { Id = ++_nextId, Title = title, Total = total };
        _items.Add(item);
        if (_items.Count > 50) _items.RemoveRange(0, _items.Count - 50);
        Changed?.Invoke();
        return item;
    }

    public static void Progress(Item item, int done)
    {
        item.Done = done;
        Changed?.Invoke();
    }

    public static void Finish(Item item, string? error)
    {
        item.State = error is null ? State.Finished : State.Failed;
        item.Error = error;
        Changed?.Invoke();
    }
}

namespace FileMaster.Keys;

/// <summary>A key sequence bound to an action. Keys use yazi notation: <c>j</c>, <c>G</c>, <c>&lt;Up&gt;</c>, <c>&lt;C-d&gt;</c>,
/// <c>&lt;Space&gt;</c>.</summary>
public sealed record KeyBinding(IReadOnlyList<string> Keys, KeyAction Action, string Desc)
{
    /// <summary><c>"g g"</c> style sequence, or a single token.</summary>
    public static KeyBinding? From(string on, string run, string desc)
    {
        var action = KeyAction.Parse(run);
        return action is null ? null : new KeyBinding(on.Split(' ', StringSplitOptions.RemoveEmptyEntries), action, desc);
    }
}

public enum KeyOutcome { Action, Pending, Cancelled, Unbound }

/// <summary>Trie-based multi-key dispatcher (<c>gg</c>, <c>,m</c>, <c>Cc</c>). UI thread only.</summary>
public sealed class KeyEngine
{
    private sealed class Node
    {
        public readonly Dictionary<string, Node> Children = new(StringComparer.Ordinal);
        public KeyAction? Action;
        public string Desc = "";
    }

    private readonly Node _root = new();
    private Node _node;
    private readonly List<string> _sequence = new();

    public KeyEngine(IEnumerable<KeyBinding> bindings)
    {
        _node = _root;
        foreach (var b in bindings) Add(b);
    }

    public void Add(KeyBinding binding)
    {
        var n = _root;
        foreach (var k in binding.Keys)
        {
            if (!n.Children.TryGetValue(k, out var next)) n.Children[k] = next = new Node();
            n = next;
        }
        n.Action = binding.Action;
        n.Desc = binding.Desc;
    }

    public bool IsPending => _sequence.Count > 0;
    public string Sequence => string.Concat(_sequence);

    /// <summary>Whether <paramref name="key"/> would do something right now (so unbound keys can fall through to the focused
    /// control).</summary>
    public bool Accepts(string key) => _node.Children.ContainsKey(key);

    /// <summary>Continuations of the pending sequence, for the which-key popup.</summary>
    public List<(string Key, string Desc)> Choices =>
        _node.Children.Select(c => (c.Key, c.Value.Action is not null ? c.Value.Desc : "…"))
            .OrderBy(c => c.Key, StringComparer.Ordinal).ToList();

    public KeyOutcome Feed(string key, out KeyAction? action)
    {
        action = null;
        if (!_node.Children.TryGetValue(key, out var next))
        {
            bool was = IsPending;
            Reset();
            return was ? KeyOutcome.Cancelled : KeyOutcome.Unbound;
        }
        if (next.Children.Count == 0)
        {
            Reset();
            action = next.Action;
            return action is null ? KeyOutcome.Unbound : KeyOutcome.Action;
        }
        _node = next;
        _sequence.Add(key);
        return KeyOutcome.Pending;
    }

    public void Reset()
    {
        _node = _root;
        _sequence.Clear();
    }
}

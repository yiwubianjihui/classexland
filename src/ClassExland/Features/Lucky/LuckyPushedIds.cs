namespace ClassExland.Features.Lucky;

/// <summary>
/// LuckyPicker 推送 id 的去重集合：有界 FIFO，超上限丢最旧。
///
/// 原实现是 <c>Add</c> 之后 <c>if (Count &gt; 200) Clear()</c>：第 201 次推送会把刚登记的自己一起清掉，
/// 集合归零后同一次抽选的重复推送就能再播一遍。这里改成按登记顺序淘汰，容量与去重语义同时保住。
/// </summary>
public sealed class LuckyPushedIds
{
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private readonly object _gate = new();

    public LuckyPushedIds(int cap = 200) => Cap = Math.Max(1, cap);

    public int Cap { get; }

    public int Count
    {
        get { lock (_gate) return _ids.Count; }
    }

    /// <summary>登记一条推送 id。返回 false 表示此前已登记过（调用方应跳过广播）。</summary>
    public bool Register(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return true;   // 没有 id 时无从去重，照常广播
        lock (_gate)
        {
            if (!_ids.Add(id)) return false;
            _order.Enqueue(id);
            while (_order.Count > Cap) _ids.Remove(_order.Dequeue());
            return true;
        }
    }

    public bool Contains(string id)
    {
        lock (_gate) return _ids.Contains(id);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _ids.Clear();
            _order.Clear();
        }
    }
}

using System;
using System.Collections.Generic;

namespace Sts2LanConnect.Scripts;

// A fingerprint includes the message ID and every field rendered by a row.
// Consume equal entries in FIFO order so duplicate items never share a node.
internal sealed record ChatRowPlan(int[] Source, List<int> Removed)
{
    internal static ChatRowPlan Build(IReadOnlyList<string>? before, IReadOnlyList<string> after)
    {
        before ??= Array.Empty<string>();
        int[] source = new int[after.Count];
        int prefix = 0;
        while (prefix < before.Count && prefix < after.Count && before[prefix] == after[prefix])
        {
            source[prefix] = prefix;
            prefix++;
        }
        if (prefix == before.Count)
        {
            Array.Fill(source, -1, prefix, after.Count - prefix);
            return new(source, new());
        }

        Dictionary<string, Queue<int>> available = new(StringComparer.Ordinal);
        for (int i = prefix; i < before.Count; i++)
        {
            if (!available.TryGetValue(before[i], out Queue<int>? indices))
                available.Add(before[i], indices = new());
            indices.Enqueue(i);
        }

        for (int i = prefix; i < after.Count; i++)
            source[i] = available.TryGetValue(after[i], out Queue<int>? indices)
                && indices.TryDequeue(out int old) ? old : -1;

        List<int> removed = new();
        foreach (Queue<int> indices in available.Values)
            removed.AddRange(indices);
        return new(source, removed);
    }
}

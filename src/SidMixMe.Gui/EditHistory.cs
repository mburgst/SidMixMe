using System.IO.Compression;
using System.Runtime.InteropServices;

namespace SidMixMe.Gui;

/// <summary>Each group has an independent checkpoint. Every patch refers directly to
/// its checkpoint, so jumping a hundred steps only decodes the chosen project.</summary>
internal sealed class EditHistory(long budget = 32 * 1024 * 1024)
{
    internal const int Limit = 100;
    private const int Interval = 12;
    private readonly List<Step> _past = [], _future = [];
    private sealed record Step(DateTime Time, string Name, State Project);
    private sealed record State(string Basis, int Prefix, int Suffix, int Length, byte[] Changes)
    {
        public static State Pack(string text, string? basis)
        {
            if (basis is null || basis == text) return new(text, 0, 0, text.Length, []);
            int start = basis.AsSpan().CommonPrefixLength(text.AsSpan());
            int end = 0, limit = Math.Min(basis.Length, text.Length) - start;
            while (end < limit && basis[^(end + 1)] == text[^(end + 1)]) end++;
            using var bytes = new MemoryStream();
            using (var stream = new BrotliStream(bytes, CompressionLevel.Fastest, true))
                stream.Write(MemoryMarshal.AsBytes(text.AsSpan(start, text.Length - start - end)));
            return new(basis, start, end, text.Length, bytes.ToArray());
        }

        public string Read() => Changes.Length == 0 ? Basis : string.Create(Length, this, static (dest, state) =>
        {
            state.Basis.AsSpan(0, state.Prefix).CopyTo(dest);
            state.Basis.AsSpan(state.Basis.Length - state.Suffix).CopyTo(dest[^state.Suffix..]);
            using var stream = new BrotliStream(new MemoryStream(state.Changes), CompressionMode.Decompress);
            stream.ReadExactly(MemoryMarshal.AsBytes(dest[state.Prefix..^state.Suffix]));
        });
    }

    public int Past => _past.Count;
    public int Future => _future.Count;
    public long Bytes
    {
        get
        {
            var bases = new HashSet<string>(ReferenceEqualityComparer.Instance);
            long bytes = 0;
            foreach (var item in _past.Concat(_future))
            {
                if (bases.Add(item.Project.Basis)) bytes += 2L * item.Project.Basis.Length;
                bytes += item.Project.Changes.Length + 2L * item.Name.Length;
            }
            return bytes;
        }
    }

    public void Clear()
    {
        _past.Clear();
        _future.Clear();
    }

    private static State Store(List<Step> stack, string text)
    {
        if (stack.Count == 0) return State.Pack(text, null);
        string basis = stack[^1].Project.Basis;
        int i = stack.Count;
        while (i > 0 && ReferenceEquals(stack[i - 1].Project.Basis, basis)) i--;
        return State.Pack(text, stack.Count - i >= Interval ? null : basis);
    }

    public void Record(string before, string name)
    {
        _future.Clear();
        _past.Add(new(DateTime.Now, name, Store(_past, before)));
        Trim();
    }

    // Always retain one inverse operation, even for an unusually large project.
    private void Trim()
    {
        while (Past + Future > Limit || (Past + Future > 1 && Bytes > budget))
        {
            var longest = Past >= Future ? _past : _future;
            longest.RemoveAt(0);
        }
    }

    public string Move(int offset, string current)
    {
        if (offset == 0 || offset < -Past || offset > Future) return current;
        var (from, to) = offset < 0 ? (_past, _future) : (_future, _past);
        int count = Math.Abs(offset);
        var target = from[^count].Project.Read();
        State previous = Store(to, current);
        for (int i = 0; i < count; i++)
        {
            Step step = from[^1];
            from.RemoveAt(from.Count - 1);
            to.Add(step with { Project = previous });
            previous = step.Project;
        }
        Trim();
        return target;
    }

    public string? UndoName => Past > 0 ? _past[^1].Name : null;
    public string? RedoName => Future > 0 ? _future[^1].Name : null;

    internal sealed record Row(int Offset, string Text)
    {
        public override string ToString() => Text;
    }

    public IEnumerable<Row> Rows()
    {
        int position = -Past;
        Row Line(string text) => new(position, (position == 0 ? "●  " : "    ") + text);
        yield return Line("Oldest available state");
        foreach (var step in _past.Concat(_future.AsEnumerable().Reverse()))
        {
            position++;
            yield return Line($"{step.Time:HH:mm:ss}    {step.Name}");
        }
    }
}

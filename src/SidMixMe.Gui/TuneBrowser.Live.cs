using System.Collections.Immutable;
using SidMixMe.Library;

namespace SidMixMe.Gui;

internal sealed partial class TuneBrowser
{
    private LiveOrder? _live;

    // Retain one search, including currently unknown or excluded songs. A ranked
    // tree supports both keyed updates and direct access to an arbitrary page.
    internal sealed class LiveOrder(string query, LibrarySearch search, string[] notes)
    {
        private sealed record Entry(Row Row, int Ordinal, IComparable? Value = null);
        private readonly Dictionary<string, List<Entry>> _byFile = new();
        private readonly SortedSet<int> _unknown = [];
        private readonly List<Entry> _source = [];
        private ImmutableSortedSet<Entry> _hits = ImmutableSortedSet.Create<Entry>(
            Comparer<Entry>.Create((a, b) =>
            {
                if (a.Value is null != (b.Value is null)) return a.Value is null ? 1 : -1;
                int order = a.Value?.CompareTo(b.Value) ?? 0;
                return order == 0 ? a.Ordinal.CompareTo(b.Ordinal) : search.Descending ? -order : order;
            }));
        private long _revision = search.Revision;
        internal string[] Notes => notes;
        internal bool Matches(string text, LibrarySearch filter) => query == text && filter.SameQuery(search);

        internal void Add(FoundTune tune, string file)
        {
            if (!_byFile.TryGetValue(file, out var group)) _byFile.Add(file, group = []);
            var entry = new Entry(new Row(tune, file, null), _source.Count);
            _source.Add(entry);
            group.Add(entry);
            Update(entry, group, group.Count - 1);
        }

        private void Update(Entry previous, List<Entry> group, int index)
        {
            var row = previous.Row;
            int song = search.Songs.GetValueOrDefault(row.File);
            bool? keep = search.Accept(row.File, song);
            _hits = _hits.Remove(previous);
            if (keep == null) _unknown.Add(previous.Ordinal);
            else _unknown.Remove(previous.Ordinal);
            if (keep != true) return;
            var entry = previous with { Value = search.SortKey(row.File, song,
                search.Order == BrowserOrder.Title ? Title(row) : "") };
            group[index] = entry;
            _hits = _hits.Add(entry);
        }

        internal List<Row>? Page(LibrarySearch filter, CancellationToken cancel)
        {
            lock (this)
            {
                cancel.ThrowIfCancellationRequested();
                var changed = search.Facts.ChangesSince(_revision, out long through);
                if (changed is null) return null;
                foreach (string file in changed)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!_byFile.TryGetValue(file, out var group)) continue;
                    for (int i = 0; i < group.Count; i++) Update(group[i], group, i);
                    filter.Updated += group.Count;
                }
                _revision = through;
                filter.SetPending(_unknown.Count, _unknown.Select(i =>
                {
                    string file = _source[i].Row.File;
                    return (file, search.Songs.GetValueOrDefault(file));
                }).Distinct());
                const int size = LibrarySearch.PageSize;
                filter.Total = _hits.Count;
                if (filter.Anchor is { } anchor && _byFile.TryGetValue(anchor.File, out var entries)
                    && entries[0].Row.Song == anchor.Song && _hits.IndexOf(entries[0]) is >= 0 and var rank)
                    filter.Page = rank / size;
                filter.Page = Math.Clamp(filter.Page, 0, Math.Max(0, _hits.Count - 1) / size);
                List<Row> page = [];
                for (int i = filter.Page * size; i < _hits.Count && page.Count < size; i++)
                    page.Add(_hits[i].Row);
                return page;
            }
        }
    }
}

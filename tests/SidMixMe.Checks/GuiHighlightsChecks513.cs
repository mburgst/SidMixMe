using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void Highlights513(MixDocument document)
    {
        var timeline = Named<TimelineView>("Timeline");
        var size = _window.ClientSize;
        var mode = timeline.Mode;
        bool snap = timeline.SnapToBeat;
        double scale = timeline.Scale, left = timeline.OffsetX, top = timeline.OffsetY;
        string original = document.Snapshot;
        int past = document.History.Past;
        var selection = document.Selection.Select(c => c.Id).ToHashSet();
        string? primary = document.SelectedId;
        string hint = "";
        void Hint(string text) => hint = text;
        Clip Deck() => document.Mix.Clips[0];
        Clip Source() => document.Mix.Setlist.Single(c => c.Id == Deck().SourceId);
        Point Header(double seconds) => new(timeline.ToX(MixDocument.PlaceOf(Deck(), seconds)), Top(timeline, Deck()) + 15);
        Rect Band() => timeline.FirstHighlightBand(Deck()) ?? default;
        Point OnBand(double seconds) => new(Header(seconds).X, Band().Center.Y);
        Point WindowPoint(Point at) => timeline.TranslatePoint(at, _window)!.Value;
        timeline.Hint += Hint;
        try
        {
            _window.Width = 960;
            _window.Height = 600;
            Wait(0.15);
            timeline.SetMode(EditMode.Move);
            timeline.SnapToBeat = true;
            // Keep the real tune, time map and setlist link. Use a known source
            // grid and fade so this exercise also works with other input SIDs.
            document.Edit(() =>
            {
                var clip = Deck();
                clip.Bpm = 120;
                clip.FirstBeat = 0;
                clip.GridByHand = true;
                clip.GridAnchors = null;
                clip.Loop = null;
                clip.In = 1;
                clip.Out = Math.Min(clip.Length, 60);
                clip.FadeIn = new BlendMark(1, 6);
            }, "Highlight test grid");
            document.Select(Deck());
            Wait(0.1);
            timeline.Focus();
            timeline.Zoom(timeline.Bounds.Width / (Header(27).X - Header(1).X), 0);
            timeline.OffsetX = Deck().Start;
            timeline.OffsetY = 0;
            int start = document.History.Past;
            Drag(timeline, Header(4.4), Header(9.6), RawInputModifiers.Alt);
            bool created = Deck().MustPlay is [{ From: 4.5, To: 9.5 }] && Source().MustPlay is [{ From: 4.5, To: 9.5 }]
                && document.History.Past == start + 1 && Band().Width > 15;
            Check("Alt-drag snaps both ends to source beats and updates the linked setlist entry", created);
            if (!created) return;

            Drag(timeline, OnBand(7), OnBand(9.1));
            Check("dragging a Must Play band preserves its duration", Deck().MustPlay is [{ From: 6.5, To: 11.5 }]);
            Drag(timeline, new Point(Band().X + 1, Band().Center.Y), OnBand(5.4));
            Check("dragging the left grip changes only the start", Deck().MustPlay is [{ From: 5.5, To: 11.5 }]);
            Drag(timeline, new Point(Band().Right - 1, Band().Center.Y), OnBand(13.1));
            Check("dragging the right grip changes only the end", Deck().MustPlay is [{ From: 5.5, To: 13 }]);
            document.Undo();
            Check("one undo restores the previous grip on deck and source", Deck().MustPlay is [{ From: 5.5, To: 11.5 }]
                && Source().MustPlay is [{ From: 5.5, To: 11.5 }] && document.History.Past == start + 3);

            string before = document.Snapshot;
            Point grab = WindowPoint(OnBand(8)), end = WindowPoint(OnBand(13));
            _window.MouseMove(grab);
            _window.MouseDown(grab, MouseButton.Left);
            _window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            bool moving = timeline.IsDragging && Band().X > Header(9).X;
            Key(PhysicalKey.Escape);
            _window.MouseUp(end, MouseButton.Left);
            Check("Escape cancels a visible Must Play move without recording an edit", moving && !timeline.IsDragging &&
                before == document.Snapshot && document.History.Past == start + 3 && Math.Abs(Band().X - Header(5.5).X) < 1);

            Drag(timeline, Header(15.4), Header(20.7), RawInputModifiers.Alt | RawInputModifiers.Control);
            Check("Ctrl-Alt-drag snaps to complete bars", Deck().MustPlay is [_, { From: 16, To: 20 }]);
            Drag(timeline, Header(25.25), Header(22.25), RawInputModifiers.Alt | RawInputModifiers.Shift);
            Check("Shift allows a free reverse drag between beats", Deck().MustPlay is [_, _, var part] &&
                Math.Abs(part.From - 22.25) < 0.1 && Math.Abs(part.To - 25.25) < 0.1);
            _window.MouseMove(WindowPoint(OnBand(18)));
            bool clear = hint.StartsWith("Must Play") && !hint.Contains("Conflict");
            _window.MouseMove(WindowPoint(Band().Center));
            Check("only the band overlapping the fade reports a conflict", clear && hint.Contains("Conflict"));
            Picture("513-must-play");
        }
        finally
        {
            timeline.Hint -= Hint;
            timeline.CancelDrag();
            document.JumpHistory(past - document.History.Past);
            document.SelectMany(document.Mix.Clips.Where(c => selection.Contains(c.Id)), document.Mix.Clips.Find(c => c.Id == primary));
            _window.Width = size.Width;
            _window.Height = size.Height;
            Wait(0.15);
            timeline.SetMode(mode);
            timeline.SnapToBeat = snap;
            timeline.Zoom(scale / timeline.Scale, 0);
            timeline.OffsetX = left;
            timeline.OffsetY = top;
            Check("the Must Play exercise restores the mixed setlist", document.Snapshot == original);
        }
    }
}

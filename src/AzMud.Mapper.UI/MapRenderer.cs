using System.Globalization;
using AzMud.Mapper.Model;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;

namespace AzMud.Mapper.UI;

/// <summary>What to draw: a level of a zone at a given scale and centre, plus highlights.</summary>
public sealed class MapRenderState
{
    public required ZoneGeometry Geometry { get; init; }
    public int Level { get; init; }

    /// <summary>Pixels per map unit.</summary>
    public double Scale { get; init; } = 0.1;

    /// <summary>Map coordinates shown at the centre of the viewport.</summary>
    public Point Center { get; init; }

    public int CurrentRoomId { get; init; } = -1;
    public IReadOnlyCollection<int> SelectedRoomIds { get; init; } = [];
    public int HoverRoomId { get; init; } = -1;

    /// <summary>
    /// Rooms of a speedwalk path to highlight (cMUD ShowPath). A list in the order walked is drawn, in an app theme, as one
    /// line along the way with a pin where it ends, and dimmed up to the room you are in.
    /// </summary>
    public IReadOnlyCollection<int> PathRoomIds { get; init; } = [];

    public required MapRenderSettings Settings { get; init; }

    /// <summary>Edit mode: the grid is always drawn (rooms snap to it).</summary>
    public bool EditMode { get; init; }

    public IReadOnlyCollection<int> SelectedExitIds { get; init; } = [];
    public IReadOnlyCollection<int> SelectedLabelIds { get; init; } = [];

    /// <summary>A drag in progress (moved rooms, a link being drawn, a selection box).</summary>
    public MapInteraction? Interaction { get; init; }

    /// <summary>The link under the mouse in edit mode (its bend handles are drawn), or -1.</summary>
    public int HoverExitId { get; init; } = -1;

    /// <summary>The selected bend (drawn exit id, index), drawn filled.</summary>
    public (int ExitId, int Index)? SelectedBend { get; init; }

    /// <summary>Location markers (<c>#LOCATION</c>); those on rooms of the drawn level are drawn.</summary>
    public IReadOnlyList<MapLocationMarker> Locations { get; init; } = [];
}

/// <summary>
/// Draws a <see cref="ZoneGeometry"/> level onto an Avalonia <see cref="DrawingContext"/>. Only items intersecting the
/// viewport are drawn. Used by <see cref="MapView"/> and <see cref="MapImageExporter"/>. In cMUD's colours it draws as cMUD
/// does; in an app theme's (<see cref="MapRenderSettings.UsesTheme"/>) it draws rounded, outlined rooms on unbroken links,
/// small names that keep off the rooms, and the way somewhere as a line with a pin.
/// </summary>
public sealed class MapRenderer
{
    private readonly Dictionary<(string, string, double, int, uint), CachedText> _textCache = new();
    private readonly Dictionary<uint, IBrush> _brushes = new();

    /// <summary>Converts map coordinates to viewport pixels.</summary>
    public static Point ToScreen(Point map, MapRenderState s, Size viewport) =>
        new((map.X - s.Center.X) * s.Scale + viewport.Width / 2, (map.Y - s.Center.Y) * s.Scale + viewport.Height / 2);

    /// <summary>Converts viewport pixels to map coordinates.</summary>
    public static Point ToMap(Point screen, MapRenderState s, Size viewport) =>
        new((screen.X - viewport.Width / 2) / s.Scale + s.Center.X, (screen.Y - viewport.Height / 2) / s.Scale + s.Center.Y);

    /// <summary>Renders the state into a viewport of the given size.</summary>
    public void Render(DrawingContext ctx, MapRenderState s, Size viewport)
    {
        NextTriangleFrame();
        var zone = s.Geometry.Zone;
        var settings = s.Settings.ForZone(zone);
        var bg = zone is not null && !zone.Color.IsNone ? MapRenderSettings.ToColor(zone.Color) : settings.Background;
        ctx.FillRectangle(Brush(bg), new Rect(viewport));

        var visible = new Rect(ToMap(new Point(0, 0), s, viewport), ToMap(new Point(viewport.Width, viewport.Height), s, viewport));
        var margin = 200 / Math.Max(s.Scale, 0.0001) * 0.1;
        var cull = visible.Inflate(Math.Max(margin, 240));

        if (settings.ShowGrid) DrawGrid(ctx, s, viewport, visible, zone, settings);

        // Shadows of adjacent levels (cMUD FillBelow / FillAbove).
        if (settings.FillBelow && s.Geometry.GetLevel(s.Level - 1) is { } below) DrawShadow(ctx, s, viewport, below, cull, visible, settings.BelowColor);
        if (settings.FillAbove && s.Geometry.GetLevel(s.Level + 1) is { } above) DrawShadow(ctx, s, viewport, above, cull, visible, settings.AboveColor);

        var level = s.Geometry.GetLevel(s.Level);
        if (level is null) return;

        // Large parts of big levels on screen (zone overview): rooms and links are drawn from cached geometry, one
        // path per colour, under the view transform, instead of one draw call per item.
        var batch = UseBatch(level, visible, s.Scale);
        var soft = settings.UsesTheme ? SoftLevel.Of(level) : null;
        var cache = batch ? CacheFor(level, soft) : null;

        var linePx = soft is null ? Math.Clamp(s.Scale * 10, 1, 2.5) : Math.Clamp(s.Scale * 16, 1, 3);
        var defaultLinePen = new Pen(Brush(settings.LineColor), linePx);
        var pathSet = s.PathRoomIds.Count > 0 ? s.PathRoomIds as ISet<int> ?? s.PathRoomIds.ToHashSet() : null;
        var route = soft is null ? null : Route.Of(s);

        // Links first, rooms on top. Link labels that would overlap an earlier one are skipped (zone edges of
        // continuous maps otherwise print the neighbour zone's name on every room). Arrowheads and door markers are
        // collected into one path per colour and drawn after the lines.
        var labelGrid = new LabelGrid();
        var linkLabels = new List<(CachedText Text, Point At)>();
        var linkLabelPx = FontSizePx(settings.FontSize * 0.85, s);
        // An app theme's names stay a readable size at any zoom, rather than growing over the rooms.
        if (soft is not null && linkLabelPx >= MinTextPixels) linkLabelPx = Math.Clamp(linkLabelPx, 10.5, 13);
        var names = new List<(string Text, Rect From, double Dx, double Dy)>();
        var routeLines = route is null ? null : new List<(Point[] Points, bool Done)>();
        var arrows = new Dictionary<IBrush, (StreamGeometry G, StreamGeometryContext C)>();
        var doors = new Dictionary<(uint Fill, uint Border), (StreamGeometry G, StreamGeometryContext C)>();
        var pens = new Dictionary<(LinkLook, double), (IPen? Outer, IPen? Inner)>();
        (IPen? Outer, IPen? Inner) PensOf(LinkLook look, double px)
        {
            if (!pens.TryGetValue((look, px), out var p)) pens[(look, px)] = p = LinkPens(look, px, settings, bg);
            return p;
        }
        if (cache is not null)
        {
            using (ctx.PushTransform(MapToScreen(s, viewport)))
                foreach (var (look, geometry) in cache.Links)
                {
                    var (outer, inner) = PensOf(look, linePx / s.Scale);
                    if (outer is not null) ctx.DrawGeometry(null, outer, geometry);
                    if (inner is not null) ctx.DrawGeometry(null, inner, geometry);
                }
        }
        foreach (var link in level.Links)
        {
            if (!link.Bounds.Intersects(cull)) continue;
            var (pen, innerPen) = PensOf(LinkLook.Of(link), linePx);
            var highlighted = false;
            if (pathSet is not null && pathSet.Contains(link.Exit.FromId) && pathSet.Contains(link.Exit.ToId))
            {
                pen = new Pen(Brush(settings.PathColor), linePx * 2);
                innerPen = null;
                highlighted = true;
            }
            var pts = link.Points;
            if (soft is not null)
            {
                pts = soft.Line(link);
                if (highlighted)
                {
                    // Drawn with the rest of the way, over the other links; here it is a link like any other.
                    (pen, innerPen) = PensOf(LinkLook.Of(link), linePx);
                    highlighted = false;
                }
                if (route?.Leg(link.Exit.FromId, link.Exit.ToId) is { } done) routeLines!.Add((pts, done));
            }
            // cMUD: the links of the selected room are drawn in the selection colour too.
            // (With an app theme that is for editing: a room picked to go to is marked by the way there.)
            if ((soft is null || s.EditMode) && (s.SelectedExitIds.Count > 0 && (s.SelectedExitIds.Contains(link.Exit.Id) || link.Exit.ReverseId >= 0 && s.SelectedExitIds.Contains(link.Exit.ReverseId)) ||
                s.SelectedRoomIds.Count > 0 && (s.SelectedRoomIds.Contains(link.Exit.FromId) || !link.IsStub && s.SelectedRoomIds.Contains(link.Exit.ToId))))
            {
                pen = new Pen(Brush(settings.SelectColor), linePx); // the link's own thickness, in red
                innerPen = null;
                highlighted = true;
            }
            if (cache is null || highlighted)
                foreach (var linePen in new[] { pen, innerPen })
                {
                    if (linePen is null) continue;
                    for (var i = 0; i + 1 < pts.Length; i++)
                        ctx.DrawLine(linePen, ToScreen(pts[i], s, viewport), ToScreen(pts[i + 1], s, viewport));
                }
            if (link.OneWay && link.Points.Length >= 2 && pen?.Brush is { } arrowBrush)
                AddArrow(Batch(arrows, arrowBrush), ToScreen(link.Points[^2], s, viewport), ToScreen(link.Points[^1], s, viewport), s.Scale);
            foreach (var (at, fill, _, border) in link.Doors)
                AddDoor(Batch(doors, (fill.ToUInt32(), (border ?? settings.LineColor).ToUInt32())), ToScreen(at, s, viewport), s.Scale);
            if (link.Label is { Length: > 0 } label && (link.TargetZoneId is null || settings.ShowZoneLinkLabels) && linkLabelPx >= MinTextPixels)
            {
                var end = ToScreen(link.Points[^1], s, viewport);
                if (end.X < -200 || end.Y < -50 || end.X > viewport.Width + 200 || end.Y > viewport.Height + 50) continue;
                if (soft is not null)
                {
                    var (sideX, sideY, _) = link.Exit.Direction.Delta();
                    names.Add((label, new Rect(end, default(Size)), sideX, sideY));
                    continue;
                }
                var text = Text(label, settings.FontFamily, linkLabelPx, MapFontStyle(settings), MapFontWeight(settings), settings.TextColor);
                var dir = link.Exit.Direction.Delta();
                var pos = new Point(end.X + (dir.Dx < 0 ? -text.Width - 2 : dir.Dx > 0 ? 2 : -text.Width / 2),
                                    end.Y + (dir.Dy < 0 ? -text.Height : dir.Dy > 0 ? 0 : -text.Height / 2));
                if (labelGrid.TryAdd(new Rect(pos, new Size(text.Width, text.Height)))) linkLabels.Add((text, pos));
            }
        }
        foreach (var (brush, (g, gc)) in arrows)
        {
            gc.Dispose();
            ctx.DrawGeometry(brush, null, g);
        }
        foreach (var ((fill, border), (g, gc)) in doors)
        {
            gc.Dispose();
            ctx.DrawGeometry(Brush(Color.FromUInt32(fill)), new Pen(Brush(Color.FromUInt32(border)), linePx), g);
        }
        foreach (var (text, at) in linkLabels) text.Draw(ctx, at);

        if (routeLines is not null)
            foreach (var walked in new[] { true, false })
            {
                var way = new Pen(Brush(walked ? Mix(bg, settings.PathColor, 0.5) : settings.PathColor), Math.Clamp(s.Scale * 52, 3, 8), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                foreach (var (points, done) in routeLines)
                    if (done == walked)
                        for (var i = 0; i + 1 < points.Length; i++) ctx.DrawLine(way, ToScreen(points[i], s, viewport), ToScreen(points[i + 1], s, viewport));
            }

        var borderPen = soft is null ? new Pen(Brush(settings.RoomBorderColor), Math.Clamp(s.Scale * 8, 0.75, 2))
            : new Pen(Brush(settings.RoomBorderColor), Math.Clamp(s.Scale * 13, 0.75, 2), lineJoin: PenLineJoin.Round);
        // The selection is the room's outline in cMUD's red, as thick as any room's; the room you are in is a dot, not a box.
        var selectPen = new Pen(Brush(settings.SelectColor), borderPen.Thickness);
        var hoverPen = new Pen(Brush(Color.FromArgb(160, settings.SelectColor.R, settings.SelectColor.G, settings.SelectColor.B)), 1);
        var roomLabelPx = FontSizePx(settings.FontSize, s);
        RoomVisual? current = null;
        var markersByRoom = s.Locations.Count > 0 ? MarkersByRoom(s.Locations) : null;
        List<(RoomVisual Room, List<MapLocationMarker> Markers)>? markedRooms = null;
        if (cache is not null)
        {
            using (ctx.PushTransform(MapToScreen(s, viewport)))
            {
                var pen = new Pen(Brush(settings.RoomBorderColor), borderPen.Thickness / s.Scale, lineJoin: soft is null ? PenLineJoin.Miter : PenLineJoin.Round);
                foreach (var (fill, geometry) in cache.Rooms) ctx.DrawGeometry(Brush(Color.FromUInt32(fill)), pen, geometry);
            }
        }
        // Names shown at this zoom keep off the rooms.
        var naming = soft is not null && linkLabelPx >= MinTextPixels;
        foreach (var room in level.Rooms)
        {
            if (!room.Bounds.Intersects(cull)) continue;
            var r = ToScreen(room.Bounds, s, viewport);
            if (soft is not null)
            {
                if (naming) labelGrid.Add(r);
                var onWay = pathSet?.Contains(room.Room.Id) == true;
                // A place keeps a colour the map gives it; else it is tinted.
                var place = naming && soft.IsPlace(room.Room.Id);
                if (cache is null || onWay || place) DrawSoftRoom(ctx, room, r, borderPen, settings, onWay, route?.IsDone(room.Room.Id) == true, place, bg);
                if (place && room.Room.Id != s.CurrentRoomId) names.Add((room.Room.Name, r, 0, 1));
            }
            else
            {
                if (cache is null) ctx.DrawRectangle(Brush(room.Fill), borderPen, r);
                if (pathSet is not null && pathSet.Contains(room.Room.Id))
                    ctx.DrawRectangle(null, new Pen(Brush(settings.PathColor), 2), r.Inflate(1));
            }
            DrawMarkers(ctx, room, r, s, settings);
            foreach (var loop in room.Loops) DrawLoop(ctx, defaultLinePen, r, loop);
            if (room.Label is { Length: > 0 } && roomLabelPx >= MinTextPixels) DrawRoomLabel(ctx, room, r, s, settings);
            if (settings.ShowRoomNumbers && r.Width > 18)
            {
                var num = Text(room.Room.Vnum.ToString(CultureInfo.InvariantCulture), settings.FontFamily, Math.Max(6, r.Height * 0.35), MapFontStyle(settings), MapFontWeight(settings), settings.TextColor);
                num.Draw(ctx, new Point(r.Center.X - num.Width / 2, r.Center.Y - num.Height / 2));
            }
            if (s.SelectedRoomIds.Contains(room.Room.Id))
            {
                if (soft is null) ctx.DrawRectangle(null, selectPen, r);
                else ctx.DrawRectangle(null, new Pen(Brush(settings.SelectColor), Math.Max(2, borderPen.Thickness)), r, Corner(r), Corner(r));
            }
            else if (room.Room.Id == s.HoverRoomId) ctx.DrawRectangle(null, hoverPen, r.Inflate(1.5));
            if (room.Room.Id == s.CurrentRoomId) current = room;
            if (markersByRoom is not null && markersByRoom.TryGetValue(room.Room.Id, out var marks)) (markedRooms ??= []).Add((room, marks));
        }

        foreach (var label in level.Labels)
        {
            var p = ToScreen(label.Position, s, viewport);
            if (p.X > viewport.Width + 50 || p.Y > viewport.Height + 50) continue;
            var st = label.Style;
            var color = LabelColor(st, settings);
            var family = st is not null && st.FontName.Length > 0 ? st.FontName + ", " + settings.FontFamily : settings.FontFamily;
            var text = Text(label.Label.Text, family, FontSizePx(st?.FontSize > 0 ? st.FontSize : settings.FontSize, s),
                st?.IsItalic == true ? FontStyle.Italic : FontStyle.Normal, st?.IsBold == true ? FontWeight.Bold : FontWeight.Normal, color);
            if (p.X + text.Width < -50 || p.Y + text.Height < -50) continue;
            if (st is not null && !st.Color2.IsNone)
                ctx.FillRectangle(Brush(MapRenderSettings.ToColor(st.Color2)), new Rect(p, new Size(text.Width, text.Height)));
            text.Draw(ctx, p);
            if (s.SelectedLabelIds.Contains(label.Label.Id))
                ctx.DrawRectangle(null, selectPen, new Rect(p, new Size(text.Width, text.Height)).Inflate(2));
        }

        // The ways out of the area first, then its places; the same name again only a good way off.
        var named = new List<(string Text, Point At)>();
        foreach (var (text, from, dx, dy) in names)
        {
            if (named.Any(n => n.Text == text && Math.Abs(n.At.X - from.Center.X) < 320 && Math.Abs(n.At.Y - from.Center.Y) < 320)) continue;
            if (DrawName(ctx, text, from, dx, dy, linkLabelPx, labelGrid, settings, bg)) named.Add((text, from.Center));
        }

        if (s.EditMode) DrawLinkHandles(ctx, s, viewport, level, cull, settings, bg);
        if (s.Interaction is { } interaction) DrawInteraction(ctx, s, viewport, level, interaction, settings);

        // Location markers (#LOCATION), then the tracked location last so it is never hidden.
        if (markedRooms is not null)
            foreach (var (room, marks) in markedRooms)
                DrawLocationMarkers(ctx, ToScreen(room.Bounds, s, viewport), marks, room.Room.Id == s.CurrentRoomId);
        if (route is not null && level.Rooms.FirstOrDefault(r => r.Room.Id == route.Target) is { } goal && route.Target != s.CurrentRoomId)
            DrawPin(ctx, ToScreen(goal.Bounds, s, viewport), settings.PathColor, bg);
        if (current is not null && soft is not null)
        {
            // Where you are: a glow, and a dot that stays easy to see when the rooms are small.
            var r = ToScreen(current.Bounds, s, viewport);
            var here = settings.CurrentRoomColor;
            var size = Math.Clamp(Math.Min(r.Width, r.Height) * 0.42, 4, 14);
            ctx.DrawEllipse(Brush(Color.FromArgb(64, here.R, here.G, here.B)), null, r.Center, size * 2.1, size * 2.1);
            ctx.DrawEllipse(Brush(here), new Pen(Brushes.White, Math.Clamp(size * 0.32, 1.5, 3)), r.Center, size, size);
        }
        else if (current is not null)
        {
            var r = ToScreen(current.Bounds, s, viewport);
            var dot = Math.Max(3, Math.Min(r.Width, r.Height) * 0.28);
            ctx.DrawEllipse(Brush(settings.CurrentRoomColor), null, r.Center, dot, dot);
        }
    }

    // ------------------------------------------------------------------ an app theme's drawing

    /// <summary>The way somewhere, when it is given in order: which links it takes, and which are behind you.</summary>
    private sealed class Route
    {
        private readonly Dictionary<(int, int), bool> _legs = [];
        private readonly HashSet<int> _done = [];

        public int Target { get; private init; }

        public static Route? Of(MapRenderState s)
        {
            if (s.PathRoomIds is not IReadOnlyList<int> { Count: > 1 } rooms) return null;
            var route = new Route { Target = rooms[^1] };
            var here = -1;
            for (var i = 0; i < rooms.Count; i++)
                if (rooms[i] == s.CurrentRoomId) here = i;
            for (var i = 0; i + 1 < rooms.Count; i++)
            {
                route._legs[(rooms[i], rooms[i + 1])] = i < here;
                if (i < here) route._done.Add(rooms[i]);
            }
            return route;
        }

        /// <summary>Whether the link between two rooms is behind you, or null when the way does not take it.</summary>
        public bool? Leg(int a, int b) => _legs.TryGetValue((a, b), out var done) || _legs.TryGetValue((b, a), out done) ? done : null;

        public bool IsDone(int room) => _done.Contains(room);
    }

    private static readonly Color PlaceColor = Color.FromRgb(0x7C, 0xA6, 0x56);

    private static double Corner(Rect r) => Math.Clamp(r.Width * 0.18, 0, 8);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    private void DrawSoftRoom(DrawingContext ctx, RoomVisual room, Rect r, IPen border, MapRenderSettings settings, bool onWay, bool done, bool place, Color bg)
    {
        var fill = room.Fill;
        if (place && fill == settings.RoomColor)
        {
            fill = Mix(fill, PlaceColor, 0.45);
            border = new Pen(Brush(Mix(settings.RoomBorderColor, PlaceColor, 0.75)), border.Thickness);
        }
        if (onWay)
        {
            var way = done ? Mix(bg, settings.PathColor, 0.5) : settings.PathColor;
            fill = Mix(fill, way, 0.35);
            border = new Pen(Brush(way), Math.Max(1.25, border.Thickness));
        }
        ctx.DrawRectangle(Brush(fill), border, r, Corner(r), Corner(r));
    }

    /// <summary>
    /// A name beside a room or at the end of a link: on the side it belongs, else on another that is free of rooms and other
    /// names, else not at all. The map's colour behind it keeps it legible over links.
    /// </summary>
    private bool DrawName(DrawingContext ctx, string name, Rect from, double dx, double dy, double px, LabelGrid taken, MapRenderSettings settings, Color bg)
    {
        var text = Text(name.Length > 24 ? name[..23].TrimEnd() + "…" : name, settings.FontFamily, px, MapFontStyle(settings), FontWeight.SemiBold, settings.TextColor);
        const double gap = 3;
        double w = text.Width, h = text.Height;
        Point Side(double x, double y) => new(
            x < 0 ? from.Left - w - gap : x > 0 ? from.Right + gap : from.Center.X - w / 2,
            y < 0 ? from.Top - h - (x == 0 ? 1 : 0) : y > 0 ? from.Bottom + (x == 0 ? 1 : 0) : from.Center.Y - h / 2);
        foreach (var at in new[] { Side(dx, dy), Side(0, 1), Side(0, -1), Side(1, 0), Side(-1, 0) })
        {
            // The line's own leading may touch a room; the letters do not. Names keep some room between them.
            var letters = new Rect(at.X, at.Y + h * 0.16, w, h * 0.68);
            if (!taken.TryAdd(letters, letters.Inflate(new Thickness(8, 5)))) continue;
            ctx.DrawRectangle(Brush(Color.FromArgb(200, bg.R, bg.G, bg.B)), null, new Rect(at.X - 2, at.Y + h * 0.1, w + 4, h * 0.8), 3, 3);
            text.Draw(ctx, at);
            return true;
        }
        return false;
    }

    // The point at 0,0, the head above it.
    private static readonly Geometry Pin = StreamGeometry.Parse("M0,0 C-5,-9 -13,-14 -13,-23 A13,13 0 0 1 13,-23 C13,-14 5,-9 0,0 Z");

    private void DrawPin(DrawingContext ctx, Rect room, Color color, Color bg)
    {
        var size = Math.Clamp(room.Width / 17, 0.7, 1.3);
        using (ctx.PushTransform(Matrix.CreateScale(size, size) * Matrix.CreateTranslation(room.Center.X, room.Center.Y)))
        {
            ctx.DrawGeometry(Brush(color), new Pen(Brush(bg), 2), Pin);
            ctx.DrawEllipse(Brush(bg), null, new Point(0, -23), 4.5, 4.5);
        }
    }

    private static Dictionary<int, List<MapLocationMarker>> MarkersByRoom(IReadOnlyList<MapLocationMarker> locations)
    {
        var map = new Dictionary<int, List<MapLocationMarker>>();
        foreach (var l in locations)
        {
            if (l.RoomId < 0) continue;
            if (!map.TryGetValue(l.RoomId, out var list)) map[l.RoomId] = list = [];
            list.Add(l);
        }
        return map;
    }

    /// <summary>
    /// Draws the location markers of one room: a single marker as a ring and a dot in its colour, centred; several
    /// markers (or any marker on the current room, whose own marker is drawn over the centre) as small rings with dots in
    /// the room's corners, then in a row to the right of the room.
    /// </summary>
    private void DrawLocationMarkers(DrawingContext ctx, Rect r, List<MapLocationMarker> markers, bool isCurrent)
    {
        var size = Math.Min(r.Width, r.Height);
        var ring = Math.Clamp(size * 0.08, 1.5, 3);
        if (markers.Count == 1 && !isCurrent)
        {
            var c = markers[0].Color;
            var radius = Math.Max(3.5, size * 0.42);
            ctx.DrawEllipse(null, new Pen(Brush(c), ring), r.Center, radius, radius);
            var dot = Math.Max(2, size * 0.2);
            ctx.DrawEllipse(Brush(c), null, r.Center, dot, dot);
            return;
        }
        var small = Math.Max(2.5, size * 0.2);
        var inset = small + ring / 2 + 0.5;
        Point[] corners =
        [
            new(r.Right - inset, r.Top + inset), new(r.Left + inset, r.Top + inset),
            new(r.Right - inset, r.Bottom - inset), new(r.Left + inset, r.Bottom - inset),
        ];
        var halo = new Pen(Brush(Colors.White), ring + 1);
        for (var i = 0; i < markers.Count; i++)
        {
            var c = markers[i].Color;
            var at = i < corners.Length ? corners[i] : new Point(r.Right + small * (2 * (i - corners.Length) + 1) + ring + 2, r.Top + inset);
            ctx.DrawEllipse(Brush(Colors.White), halo, at, small, small);
            ctx.DrawEllipse(null, new Pen(Brush(c), ring), at, small, small);
            var dot = Math.Max(1.25, small * 0.45);
            ctx.DrawEllipse(Brush(c), null, at, dot, dot);
        }
    }

    /// <summary>
    /// Edit-mode handles: the bends (circles) and ends (squares) of selected links, and the bends of the hovered link.
    /// The selected bend is filled.
    /// </summary>
    private void DrawLinkHandles(DrawingContext ctx, MapRenderState s, Size viewport, LevelGeometry level, Rect cull, MapRenderSettings settings, Color bg)
    {
        if (s.SelectedExitIds.Count == 0 && s.HoverExitId < 0) return;
        var select = Brush(settings.SelectColor);
        var background = Brush(bg);
        var pen = new Pen(select, 1.5);
        foreach (var link in level.Links)
        {
            if (link.IsStub || !link.Bounds.Intersects(cull)) continue;
            var selected = s.SelectedExitIds.Contains(link.Exit.Id) || link.Exit.ReverseId >= 0 && s.SelectedExitIds.Contains(link.Exit.ReverseId);
            if (!selected && link.Exit.Id != s.HoverExitId) continue;
            var pts = link.Points;
            for (var i = 1; i < pts.Length - 1; i++)
            {
                var filled = selected && s.SelectedBend is { } b && b.ExitId == link.Exit.Id && b.Index == i - 1;
                ctx.DrawEllipse(filled ? select : background, pen, ToScreen(pts[i], s, viewport), BendHandleRadius, BendHandleRadius);
            }
            if (!selected) continue;
            foreach (var end in new[] { pts[0], pts[^1] })
            {
                var c = ToScreen(end, s, viewport);
                ctx.DrawRectangle(select, null, new Rect(c.X - EndHandleSize / 2, c.Y - EndHandleSize / 2, EndHandleSize, EndHandleSize));
            }
        }
    }

    /// <summary>Radius of a bend handle, and size of a link-end handle, in pixels.</summary>
    public const double BendHandleRadius = 3.5, EndHandleSize = 5;

    /// <summary>Drag previews: moved rooms and labels as outlines at their new place, a link being drawn, a selection box.</summary>
    private void DrawInteraction(DrawingContext ctx, MapRenderState s, Size viewport, LevelGeometry level, MapInteraction i, MapRenderSettings settings)
    {
        var select = settings.SelectColor;
        var ghostPen = new Pen(Brush(select), 1.5) { DashStyle = new DashStyle([3, 2], 0) };
        var ghostFill = Brush(Color.FromArgb(70, select.R, select.G, select.B));
        if (i.DraggedRoomIds.Count > 0)
        {
            var ids = i.DraggedRoomIds as ISet<int> ?? i.DraggedRoomIds.ToHashSet();
            foreach (var room in level.Rooms)
            {
                if (!ids.Contains(room.Room.Id)) continue;
                var moved = new Rect(room.Bounds.X + i.DragOffset.X, room.Bounds.Y + i.DragOffset.Y, room.Bounds.Width, room.Bounds.Height);
                ctx.DrawRectangle(ghostFill, ghostPen, ToScreen(moved, s, viewport));
            }
        }
        if (i.DraggedLabelIds.Count > 0)
        {
            foreach (var label in level.Labels)
            {
                if (!i.DraggedLabelIds.Contains(label.Label.Id)) continue;
                var p = ToScreen(new Point(label.Position.X + i.DragOffset.X, label.Position.Y + i.DragOffset.Y), s, viewport);
                var text = Text(label.Label.Text, settings.FontFamily, FontSizePx(label.Style?.FontSize > 0 ? label.Style.FontSize : settings.FontSize, s),
                    FontStyle.Normal, FontWeight.Normal, select);
                text.Draw(ctx, p);
            }
        }
        if (i.LinkPreview is { } link)
        {
            var pen = new Pen(Brush(select), 2) { DashStyle = new DashStyle([4, 3], 0) };
            ctx.DrawLine(pen, ToScreen(link.From, s, viewport), ToScreen(link.To, s, viewport));
        }
        if (i.LinkPath is { Count: >= 2 } path)
        {
            var pen = new Pen(Brush(select), 2) { DashStyle = new DashStyle([4, 3], 0) };
            for (var k = 0; k + 1 < path.Count; k++) ctx.DrawLine(pen, ToScreen(path[k], s, viewport), ToScreen(path[k + 1], s, viewport));
            for (var k = 1; k < path.Count - 1; k++) ctx.DrawEllipse(null, pen, ToScreen(path[k], s, viewport), BendHandleRadius, BendHandleRadius);
        }
        if (i.SelectionBox is { } box)
        {
            var r = new Rect(ToScreen(box.TopLeft, s, viewport), ToScreen(box.BottomRight, s, viewport)).Normalize();
            ctx.DrawRectangle(Brush(Color.FromArgb(40, select.R, select.G, select.B)), new Pen(Brush(select), 1), r);
        }
    }

    private static Rect ToScreen(Rect map, MapRenderState s, Size viewport)
    {
        var tl = ToScreen(map.TopLeft, s, viewport);
        return new Rect(tl.X, tl.Y, Math.Max(2, map.Width * s.Scale), Math.Max(2, map.Height * s.Scale));
    }

    private double FontSizePx(double points, MapRenderState s) =>
        Math.Max(1, points * 96.0 / 72.0 * s.Scale / s.Settings.ReferenceScale);

    private void DrawGrid(DrawingContext ctx, MapRenderState s, Size viewport, Rect visible, MapZone? zone, MapRenderSettings settings)
    {
        double incX = zone?.GridXInc > 0 ? zone.GridXInc : 120, incY = zone?.GridYInc > 0 ? zone.GridYInc : 120;
        double offX = (zone?.GridXOff ?? 0) + incX / 2, offY = (zone?.GridYOff ?? 0) + incY / 2;
        if (incX * s.Scale < 4) incX *= Math.Ceiling(4 / (incX * s.Scale));
        if (incY * s.Scale < 4) incY *= Math.Ceiling(4 / (incY * s.Scale));
        var gridColor = zone is not null && !zone.GridColor.IsNone && zone.GridColor.Value != 0
            ? MapRenderSettings.ToColor(zone.GridColor)
            : settings.GridColor;
        var pen = new Pen(Brush(gridColor), s.EditMode ? 1 : 0.5);
        for (var x = Math.Floor((visible.Left - offX) / incX) * incX + offX; x <= visible.Right; x += incX)
        {
            var sx = ToScreen(new Point(x, 0), s, viewport).X;
            ctx.DrawLine(pen, new Point(sx, 0), new Point(sx, viewport.Height));
        }
        for (var y = Math.Floor((visible.Top - offY) / incY) * incY + offY; y <= visible.Bottom; y += incY)
        {
            var sy = ToScreen(new Point(0, y), s, viewport).Y;
            ctx.DrawLine(pen, new Point(0, sy), new Point(viewport.Width, sy));
        }
    }

    private void DrawShadow(DrawingContext ctx, MapRenderState s, Size viewport, LevelGeometry level, Rect cull, Rect visible, Color color)
    {
        var brush = Brush(Color.FromArgb((byte)(s.Settings.UsesTheme ? 70 : 110), color.R, color.G, color.B));
        if (UseBatch(level, visible, s.Scale))
        {
            using (ctx.PushTransform(MapToScreen(s, viewport)))
                ctx.DrawGeometry(brush, null, CacheFor(level, s.Settings.UsesTheme ? SoftLevel.Of(level) : null).AllRooms);
            return;
        }
        foreach (var room in level.Rooms)
            if (room.Bounds.Intersects(cull)) ctx.FillRectangle(brush, ToScreen(room.Bounds, s, viewport));
    }

    // ------------------------------------------------------------------ batched drawing (large levels)

    /// <summary>Levels with at least this many rooms are drawn in batches when much of them is on screen.</summary>
    public const int BatchThreshold = 300;

    // Per level geometry, shared by every renderer (views of one map showing the same zone share the geometry, see
    // ZoneGeometryCache): the paths are immutable once built, and go with their level when no view shows it any more.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LevelGeometry, LevelCache> Caches = new(), SoftCaches = new();

    /// <summary>Rooms and link lines of a level as paths in map units, one per colour (built once per geometry).</summary>
    private sealed class LevelCache
    {
        public readonly List<(LinkLook Look, StreamGeometry Geometry)> Links = new();
        public readonly List<(uint Fill, StreamGeometry Geometry)> Rooms = new();
        public StreamGeometry AllRooms = new();
    }

    /// <summary>The transform from map units to viewport pixels.</summary>
    private static Matrix MapToScreen(MapRenderState s, Size viewport) =>
        Matrix.CreateTranslation(-s.Center.X, -s.Center.Y) * Matrix.CreateScale(s.Scale, s.Scale) *
        Matrix.CreateTranslation(viewport.Width / 2, viewport.Height / 2);

    private static bool UseBatch(LevelGeometry level, Rect visible, double scale)
    {
        if (level.Rooms.Count < BatchThreshold || scale * MapZone.DefaultRoomSize < 2) return false;
        var b = level.Bounds;
        if (b.Width <= 0 || b.Height <= 0) return false;
        var shown = visible.Intersect(b);
        return shown.Width * shown.Height >= 0.15 * b.Width * b.Height;
    }

    private static LevelCache CacheFor(LevelGeometry level, SoftLevel? soft)
    {
        var caches = soft is null ? Caches : SoftCaches;
        if (caches.TryGetValue(level, out var cache)) return cache;
        cache = new LevelCache();
        var links = new Dictionary<LinkLook, StreamGeometryContext>();
        var linkGeometries = new Dictionary<LinkLook, StreamGeometry>();
        foreach (var link in level.Links)
        {
            var key = LinkLook.Of(link);
            if (!links.TryGetValue(key, out var gc))
            {
                var g = new StreamGeometry();
                linkGeometries[key] = g;
                links[key] = gc = g.Open();
            }
            var pts = soft?.Line(link) ?? link.Points;
            gc.BeginFigure(pts[0], false);
            for (var i = 1; i < pts.Length; i++) gc.LineTo(pts[i]);
            gc.EndFigure(false);
        }
        foreach (var (key, gc) in links)
        {
            gc.Dispose();
            cache.Links.Add((key, linkGeometries[key]));
        }

        var rooms = new Dictionary<uint, (StreamGeometry G, StreamGeometryContext C)>();
        using (var all = cache.AllRooms.Open())
        {
            foreach (var room in level.Rooms)
            {
                var fill = room.Fill.ToUInt32();
                if (!rooms.TryGetValue(fill, out var entry))
                {
                    var g = new StreamGeometry();
                    rooms[fill] = entry = (g, g.Open());
                }
                AddRect(entry.C, room.Bounds);
                AddRect(all, room.Bounds);
            }
        }
        foreach (var (fill, (g, c)) in rooms)
        {
            c.Dispose();
            cache.Rooms.Add((fill, g));
        }
        caches.AddOrUpdate(level, cache);
        return cache;
    }

    private static void AddRect(StreamGeometryContext gc, Rect r)
    {
        gc.BeginFigure(r.TopLeft, true);
        gc.LineTo(r.TopRight);
        gc.LineTo(r.BottomRight);
        gc.LineTo(r.BottomLeft);
        gc.EndFigure(true);
    }

    /// <summary>A link that is selected, or a link of a selected room (either end).</summary>
    private static bool IsSelectedLink(MapRenderState s, MapExit exit) =>
        s.SelectedExitIds.Contains(exit.Id) || exit.ReverseId >= 0 && s.SelectedExitIds.Contains(exit.ReverseId) ||
        s.SelectedRoomIds.Contains(exit.FromId) || s.SelectedRoomIds.Contains(exit.ToId);

    /// <summary>The radius of an "other" link's circle (on a side, or the dot off the lower-right corner).</summary>
    private static double OtherRadius(Rect room) => Math.Max(2, Math.Min(room.Width, room.Height) * 0.22);

    /// <summary>cMUD's "other" links with a side: a circle just outside that side of the room.</summary>
    private void DrawOtherSides(DrawingContext ctx, RoomVisual room, Rect r, MapRenderState s, MapRenderSettings settings)
    {
        if (room.OtherSides.Count == 0) return;
        var rad = OtherRadius(r);
        foreach (var (side, exit) in room.OtherSides)
        {
            var edge = ZoneGeometry.Edge(r, side);
            var (dx, dy) = side switch
            {
                MapDir.North => (0.0, -1.0), MapDir.NorthEast => (1.0, -1.0), MapDir.East => (1.0, 0.0), MapDir.SouthEast => (1.0, 1.0),
                MapDir.South => (0.0, 1.0), MapDir.SouthWest => (-1.0, 1.0), MapDir.West => (-1.0, 0.0), _ => (-1.0, -1.0),
            };
            var length = Math.Sqrt(dx * dx + dy * dy);
            var centre = length > 0 ? new Point(edge.X + dx / length * rad, edge.Y + dy / length * rad) : edge;
            ctx.DrawEllipse(Brush(IsSelectedLink(s, exit) ? settings.SelectColor : settings.LineColor), null, centre, rad, rad);
        }
    }

    private void DrawMarkers(DrawingContext ctx, RoomVisual room, Rect r, MapRenderState s, MapRenderSettings settings)
    {
        DrawOtherSides(ctx, room, r, s, settings);
        var m = room.Markers;
        if (m == RoomMarkers.None) return;
        // The up/down arrows and the "other" dot sit on the map background: link colour.
        var lineInk = Brush(settings.UsesTheme ? settings.RoomBorderColor : settings.LineColor);
        // cMUD: up and down links are small arrows just left of the room, up by its top and down by its bottom, in the
        // link colour (on the map background); a stub's arrow is an outline.
        var arrow = Math.Max(2, Math.Min(r.Width, r.Height) * 0.11);
        var ax = r.Left - arrow * 1.6;
        if ((m & (RoomMarkers.Up | RoomMarkers.UpStub)) != 0)
        {
            var top = r.Top + r.Height * 0.2;
            var tri = Triangle(new Point(ax - arrow, top + arrow), new Point(ax + arrow, top + arrow), new Point(ax, top));
            ctx.DrawGeometry((m & RoomMarkers.Up) != 0 ? lineInk : null, new Pen(lineInk, 1), tri);
        }
        if ((m & (RoomMarkers.Down | RoomMarkers.DownStub)) != 0)
        {
            var bottom = r.Bottom - r.Height * 0.2;
            var tri = Triangle(new Point(ax - arrow, bottom - arrow), new Point(ax + arrow, bottom - arrow), new Point(ax, bottom));
            ctx.DrawGeometry((m & RoomMarkers.Down) != 0 ? lineInk : null, new Pen(lineInk, 1), tri);
        }
        if ((m & RoomMarkers.Other) != 0)
        {
            // The size of a side's circle (DrawOtherSides), a little off the lower-right corner, diagonally.
            var rad = OtherRadius(r);
            var off = (rad * 1.35) / Math.Sqrt(2);
            var selected = room.OtherExits.Any(x => IsSelectedLink(s, x));
            ctx.DrawEllipse(selected ? Brush(settings.SelectColor) : lineInk, null, new Point(r.Right + off, r.Bottom + off), rad, rad);
        }
        if ((m & RoomMarkers.DoNotEnter) != 0 && settings.DrawDoNotEnter)
        {
            var pen = new Pen(Brushes.Red, Math.Max(1, r.Width * 0.08));
            var inset = r.Deflate(r.Width * 0.2);
            ctx.DrawLine(pen, inset.TopLeft, inset.BottomRight);
            ctx.DrawLine(pen, inset.TopRight, inset.BottomLeft);
        }
    }

    // ------------------------------------------------------------------ link kinds (ExitKindTbl)

    /// <summary>What a link is drawn with: its kind's colour, line style and inner line, and whether it is untested.</summary>
    private readonly record struct LinkLook(uint? Color, bool Untested, LinkLineStyle Style, int InnerWidth, uint? InnerColor)
    {
        public static LinkLook Of(LinkVisual link) =>
            new(link.Color?.ToUInt32(), link.Untested, link.Style, link.InnerWidth, link.InnerColor?.ToUInt32());
    }

    /// <summary>
    /// The pens of a link kind at a line thickness: the line in the kind's colour and style (dashed while untested, with
    /// ShowTested; none for a clear line), and for a kind with an inner line, a wider line with the inner line over it.
    /// </summary>
    private (IPen? Outer, IPen? Inner) LinkPens(LinkLook look, double thickness, MapRenderSettings settings, Color background)
    {
        if (look.Style == LinkLineStyle.Clear) return (null, null);
        var color = look.Color is { } c ? Color.FromUInt32(c) : settings.LineColor;
        var dashes = look.Untested && settings.ShowTested ? [3, 3] : DashesOf(look.Style);
        if (look.InnerWidth <= 0)
            return (new Pen(Brush(color), thickness) { DashStyle = dashes is null ? null : new DashStyle(dashes, 0) }, null);
        // A double line: the inner width is in pixels at 100% zoom, and grows with the zoom as the line's thickness does.
        var inner = thickness * look.InnerWidth;
        var outer = new Pen(Brush(color), inner + thickness * 2) { DashStyle = dashes is null ? null : new DashStyle(dashes, 0) };
        var innerColor = look.InnerColor is { } ic ? Color.FromUInt32(ic) : background;
        return (outer, new Pen(Brush(innerColor), inner) { DashStyle = dashes is null ? null : new DashStyle(dashes, 0) });
    }

    /// <summary>The dash pattern of a line style (in line thicknesses), or null for a solid line.</summary>
    public static double[]? DashesOf(LinkLineStyle style) => style switch
    {
        LinkLineStyle.Dash => [6, 3],
        LinkLineStyle.Dot => [1, 2],
        LinkLineStyle.DashDot => [6, 2, 1, 2],
        LinkLineStyle.DashDotDot => [6, 2, 1, 2, 1, 2],
        _ => null,
    };

    private static FontStyle MapFontStyle(MapRenderSettings settings) => settings.FontItalic ? FontStyle.Italic : FontStyle.Normal;

    private static FontWeight MapFontWeight(MapRenderSettings settings) => settings.FontBold ? FontWeight.Bold : FontWeight.Normal;

    // The up/down arrows of the previous frame and of this one, by their corners. Each geometry is a native path that
    // only the finalizer frees; a redraw where nothing moved (a move that keeps the view, a hover, a selection) reuses
    // last frame's instead of making new ones for every room with an up or down link.
    private Dictionary<(Point, Point, Point), StreamGeometry> _triangles = new(), _trianglesDrawn = new();

    /// <summary>Starts a frame: the arrows drawn in the last one can be reused, the older ones are let go.</summary>
    private void NextTriangleFrame()
    {
        (_triangles, _trianglesDrawn) = (_trianglesDrawn, _triangles);
        _trianglesDrawn.Clear();
    }

    private StreamGeometry Triangle(Point a, Point b, Point c)
    {
        if (!_triangles.TryGetValue((a, b, c), out var g)) g = NewTriangle(a, b, c);
        _trianglesDrawn[(a, b, c)] = g;
        return g;
    }

    private static StreamGeometry NewTriangle(Point a, Point b, Point c)
    {
        var g = new StreamGeometry();
        using var gc = g.Open();
        gc.BeginFigure(a, true);
        gc.LineTo(b);
        gc.LineTo(c);
        gc.EndFigure(true);
        return g;
    }

    private static void DrawLoop(DrawingContext ctx, IPen pen, Rect r, MapDir side)
    {
        var e = ZoneGeometry.Edge(r, side);
        var (dx, dy, _) = side.Delta();
        var rad = Math.Max(2, r.Width * 0.18);
        ctx.DrawEllipse(null, pen, new Point(e.X + dx * rad, e.Y + dy * rad), rad, rad);
    }

    /// <summary>
    /// A label's text colour: its style's colour, except that with the app theme the map's default style (StyleTbl 0,
    /// the map-wide default rather than a choice for one label) uses the theme's text colour.
    /// </summary>
    private static Color LabelColor(MapStyle? style, MapRenderSettings settings) =>
        style is null || style.Color.IsNone || settings.UsesTheme && style.Id == 0 ? settings.TextColor : MapRenderSettings.ToColor(style.Color);

    /// <summary>Link and room labels smaller than this (pixels) are not drawn: unreadable, and costly on zone overviews.</summary>
    public const double MinTextPixels = 6;

    private static StreamGeometryContext Batch<TKey>(Dictionary<TKey, (StreamGeometry G, StreamGeometryContext C)> batches, TKey key) where TKey : notnull
    {
        if (batches.TryGetValue(key, out var entry)) return entry.C;
        var g = new StreamGeometry();
        entry = (g, g.Open());
        batches[key] = entry;
        return entry.C;
    }

    private static void AddArrow(StreamGeometryContext gc, Point from, Point to, double scale)
    {
        var len = Math.Clamp(scale * 45, 4, 12);
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 0.5) return;
        dx /= d;
        dy /= d;
        var back = new Point(to.X - dx * len, to.Y - dy * len);
        gc.BeginFigure(to, true);
        gc.LineTo(new Point(back.X - dy * len * 0.5, back.Y + dx * len * 0.5));
        gc.LineTo(new Point(back.X + dy * len * 0.5, back.Y - dx * len * 0.5));
        gc.EndFigure(true);
    }

    private static void AddDoor(StreamGeometryContext gc, Point at, double scale)
    {
        var half = Math.Clamp(scale * 18, 2, 6);
        AddRect(gc, new Rect(at.X - half, at.Y - half, half * 2, half * 2));
    }

    /// <summary>Screen rectangles of the labels drawn so far, bucketed so that overlap checks stay cheap.</summary>
    private sealed class LabelGrid
    {
        private const double Cell = 64;
        private readonly Dictionary<(int, int), List<Rect>> _cells = new();

        /// <summary>
        /// Adds <paramref name="r"/> unless it overlaps a label already added; <paramref name="keep"/>, when given, is what it
        /// then keeps later ones out of.
        /// </summary>
        public bool TryAdd(Rect r, Rect? keep = null)
        {
            int x0 = (int)Math.Floor(r.Left / Cell), x1 = (int)Math.Floor(r.Right / Cell);
            int y0 = (int)Math.Floor(r.Top / Cell), y1 = (int)Math.Floor(r.Bottom / Cell);
            for (var x = x0; x <= x1; x++)
                for (var y = y0; y <= y1; y++)
                    if (_cells.TryGetValue((x, y), out var list) && list.Any(o => o.Intersects(r))) return false;
            Add(keep ?? r);
            return true;
        }

        /// <summary>Takes <paramref name="r"/>, whatever is there already (a room).</summary>
        public void Add(Rect r)
        {
            int x0 = (int)Math.Floor(r.Left / Cell), x1 = (int)Math.Floor(r.Right / Cell);
            int y0 = (int)Math.Floor(r.Top / Cell), y1 = (int)Math.Floor(r.Bottom / Cell);
            for (var x = x0; x <= x1; x++)
                for (var y = y0; y <= y1; y++)
                {
                    if (!_cells.TryGetValue((x, y), out var list)) _cells[(x, y)] = list = new List<Rect>();
                    list.Add(r);
                }
        }
    }

    private void DrawRoomLabel(DrawingContext ctx, RoomVisual room, Rect r, MapRenderState s, MapRenderSettings settings)
    {
        var st = room.LabelStyle;
        var color = LabelColor(st, settings);
        var text = Text(room.Label!, settings.FontFamily, FontSizePx(settings.FontSize, s),
            st?.IsItalic == true || settings.FontItalic ? FontStyle.Italic : FontStyle.Normal,
            st?.IsBold == true || settings.FontBold ? FontWeight.Bold : FontWeight.Normal, color);
        var (dx, dy, _) = room.LabelDir.Delta();
        var x = dx < 0 ? r.Left - text.Width - 2 : dx > 0 ? r.Right + 2 : r.Center.X - text.Width / 2;
        var y = dy < 0 ? r.Top - text.Height - 1 : dy > 0 ? r.Bottom + 1 : r.Center.Y - text.Height / 2;
        text.Draw(ctx, new Point(x, y));
    }

    private CachedText Text(string text, string family, double size, FontStyle style, FontWeight weight, Color color)
    {
        var key = (text, family, Math.Round(size, 1), (int)style * 1000 + (int)weight, color.ToUInt32());
        if (_textCache.TryGetValue(key, out var cached)) return cached;
        if (_textCache.Count > 4000) _textCache.Clear();
        cached = new CachedText(text, new Typeface(new FontFamily(family), style, weight), key.Item3, Brush(color));
        _textCache[key] = cached;
        return cached;
    }

    /// <summary>
    /// A label's text, measured and laid out once. <see cref="FormattedText"/> lays its lines out again (text shaping)
    /// every time it is drawn, which on a map with hundreds of labels on screen was a large part of each frame, and
    /// left shaped glyph runs for the finalizer each time; the lines of a <see cref="TextLayout"/> are kept and redrawn.
    /// </summary>
    private sealed class CachedText
    {
        private readonly TextLayout _layout;

        public CachedText(string text, Typeface typeface, double size, IBrush brush)
        {
            _layout = new TextLayout(text, typeface, size, brush);
            // FormattedText's measures: the widest line (without trailing spaces), and the lines' heights added up.
            foreach (var line in _layout.TextLines)
            {
                Width = Math.Max(Width, line.Width);
                Height += line.Height;
            }
        }

        public double Width { get; }

        public double Height { get; }

        /// <summary>Draws the text with its top-left corner at <paramref name="at"/> (as <see cref="DrawingContext.DrawText"/>).</summary>
        public void Draw(DrawingContext ctx, Point at) => _layout.Draw(ctx, at);
    }

    private IBrush Brush(Color c)
    {
        var key = c.ToUInt32();
        if (!_brushes.TryGetValue(key, out var b)) _brushes[key] = b = new ImmutableSolidColorBrush(c);
        return b;
    }
}

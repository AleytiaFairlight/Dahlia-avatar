using Godot;

/// <summary>
/// A display. Its full bounds identify it, and its work area leaves out the system UI.
/// </summary>
internal readonly record struct DisplayArea(Rect2I Bounds, Rect2I WorkArea);

/// <summary>
/// The geometry of the floating chat window, in native window pixels.
/// It matches `apps/stage-tamagotchi/src/main/windows/chat/floating-placement.ts`:
/// the chat attaches by an offset the user chose, and following the main
/// window keeps that offset while it fits instead of re-choosing a side.
/// </summary>
internal static class FloatingChatPlacement
{
    /// <summary>Every edge and corner of a chat that shares none with the main window.</summary>
    public static readonly string[] AllResizeEdges = ["n", "s", "e", "w", "ne", "nw", "se", "sw"];

    /// <summary>
    /// Room an attached chat needs beyond a fit before it returns to where the user attached it, in
    /// pixels. Without it, a main window resting on the threshold would move the chat back and
    /// forth on every small move.
    /// </summary>
    private const int ReturnMargin = 24;

    /// <summary>
    /// Where a chat attaches before the user moves it: on the left of the main window, with the
    /// bottom edges in line, so the chat grows upward beside the character.
    /// </summary>
    public static Vector2I DefaultAttachedOffset(Vector2I mainSize, Vector2I chatSize)
    {
        return new Vector2I(-chatSize.X, mainSize.Y - chatSize.Y);
    }

    /// <summary>
    /// Chooses where an attached chat stays while the main window moves, as an offset from the top
    /// left corner of the main window. The offset stays the same while it fits. One that stops
    /// fitting changes once, in preference order: where the user attached it, the mirror image of
    /// that, the same edge with the chat in line with the main window, the edge across from it,
    /// and the edges around the corner. A better place takes the chat back once it fits with
    /// <see cref="ReturnMargin"/> to spare. Null means that the work area has no such place.
    /// </summary>
    public static Vector2I? FollowingOffset(
        Rect2I main,
        Vector2I chatSize,
        Rect2I workArea,
        Vector2I attached,
        Vector2I current)
    {
        (int Left, int Top, int Right, int Bottom) Room(Vector2I offset) => (
            main.Position.X + offset.X - workArea.Position.X,
            main.Position.Y + offset.Y - workArea.Position.Y,
            workArea.End.X - main.Position.X - offset.X - chatSize.X,
            workArea.End.Y - main.Position.Y - offset.Y - chatSize.Y);
        // A place on an arc has fractions. Less than half a pixel outside is inside, because windows take whole pixels.
        bool Fits(Vector2I offset)
        {
            var room = Room(offset);
            return room.Left > -0.5 && room.Top > -0.5 && room.Right > -0.5 && room.Bottom > -0.5;
        }

        var back = Room(attached);
        var mirrored = new Vector2I(main.Size.X - chatSize.X - attached.X, main.Size.Y - chatSize.Y - attached.Y);
        var aligned = new Vector2I(
            back.Left < 0 ? 0 : back.Right < 0 ? main.Size.X - chatSize.X : attached.X,
            back.Top < 0 ? 0 : back.Bottom < 0 ? main.Size.Y - chatSize.Y : attached.Y);
        var edges = (Left: -chatSize.X, Right: main.Size.X, Top: -chatSize.Y, Bottom: main.Size.Y);
        // How far the chat reaches past the main window. At a corner it does so along both axes, and the longer one decides.
        var pastX = Math.Max(main.Size.X - attached.X - chatSize.X, attached.X) - main.Size.X;
        var pastY = Math.Max(main.Size.Y - attached.Y - chatSize.Y, attached.Y) - main.Size.Y;
        var onSide = pastX >= pastY;
        // At a corner the chat is a little past the edges, so a place along an edge takes the edge itself.
        var (nearX, farX) = attached.X + chatSize.X / 2.0 < main.Size.X / 2.0 ? (edges.Left, edges.Right) : (edges.Right, edges.Left);
        var (nearY, farY) = attached.Y + chatSize.Y / 2.0 < main.Size.Y / 2.0 ? (edges.Top, edges.Bottom) : (edges.Bottom, edges.Top);
        static List<Vector2I> NearestFirst(List<Vector2I> places, Vector2I attached)
        {
            places.Sort((a, b) => Hypot(a.X - attached.X, a.Y - attached.Y).CompareTo(Hypot(b.X - attached.X, b.Y - attached.Y)));
            return places;
        }

        var places = new List<Vector2I>
        {
            attached,
            // The mirror image across the middle of the main window, along the axis that has no room.
            new(
                back.Left < 0 || back.Right < 0 ? mirrored.X : attached.X,
                back.Top < 0 || back.Bottom < 0 ? mirrored.Y : attached.Y),
        };
        if (onSide)
        {
            places.Add(new Vector2I(nearX, aligned.Y));
            places.Add(new Vector2I(farX, aligned.Y));
            places.AddRange(NearestFirst([new Vector2I(aligned.X, edges.Top), new Vector2I(aligned.X, edges.Bottom)], attached));
        }
        else
        {
            places.Add(new Vector2I(aligned.X, nearY));
            places.Add(new Vector2I(aligned.X, farY));
            places.AddRange(NearestFirst([new Vector2I(edges.Left, aligned.Y), new Vector2I(edges.Right, aligned.Y)], attached));
        }

        // The margin applies to the edge that a place moves toward, not to an edge where the user put the chat.
        bool FitsWithMargin(Vector2I offset, Vector2I from)
        {
            var room = Room(offset);
            return Fits(offset)
                && (offset.X >= from.X || room.Left >= ReturnMargin)
                && (offset.X <= from.X || room.Right >= ReturnMargin)
                && (offset.Y >= from.Y || room.Top >= ReturnMargin)
                && (offset.Y <= from.Y || room.Bottom >= ReturnMargin);
        }

        var rank = places.FindIndex(place => place.X == current.X && place.Y == current.Y);
        for (var i = 0; i < (rank == -1 ? places.Count : rank); i++)
        {
            if (FitsWithMargin(places[i], current))
            {
                return places[i];
            }
        }

        if (Fits(current))
        {
            return current;
        }

        foreach (var place in places)
        {
            if (Fits(place))
            {
                return place;
            }
        }

        return null;
    }

    private static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

    /// <summary>
    /// Bounds that keep the chat whole on one display. The chat has no title bar, so no part of it
    /// can leave the work area. The display that holds most of <paramref name="bounds"/> takes the
    /// chat. A chat larger than that work area shrinks to it.
    /// </summary>
    public static Rect2I KeepOnDisplay(Rect2I bounds, IReadOnlyList<DisplayArea> displays)
    {
        DisplayArea? dominant = null;
        long dominantArea = -1;
        foreach (var display in displays)
        {
            // The full display bounds identify the display. The system UI does not change which
            // display owns a chat that crosses the edge of a work area.
            var area = IntersectionArea(bounds, display.Bounds);
            if (area > dominantArea)
            {
                dominant = display;
                dominantArea = area;
            }
        }

        if (dominant is not { } owner)
        {
            return bounds;
        }

        var workArea = owner.WorkArea;
        var width = Math.Min(bounds.Size.X, workArea.Size.X);
        var height = Math.Min(bounds.Size.Y, workArea.Size.Y);
        return new Rect2I(
            Math.Min(Math.Max(bounds.Position.X, workArea.Position.X), workArea.End.X - width),
            Math.Min(Math.Max(bounds.Position.Y, workArea.Position.Y), workArea.End.Y - height),
            width,
            height);
    }

    /// <summary>
    /// Moves the edges that <paramref name="direction"/> names by the delta. The opposite edges
    /// stay in place, and the size does not go below <paramref name="minimumSize"/>.
    /// </summary>
    public static Rect2I ResizeByDelta(
        Rect2I bounds,
        Vector2I delta,
        string direction,
        Vector2I minimumSize)
    {
        var x = bounds.Position.X;
        var y = bounds.Position.Y;
        var width = bounds.Size.X;
        var height = bounds.Size.Y;

        if (direction.Contains('e', StringComparison.Ordinal))
        {
            width = Math.Max(minimumSize.X, width + delta.X);
        }
        else if (direction.Contains('w', StringComparison.Ordinal))
        {
            var newWidth = Math.Max(minimumSize.X, width - delta.X);
            x += width - newWidth;
            width = newWidth;
        }

        if (direction.Contains('s', StringComparison.Ordinal))
        {
            height = Math.Max(minimumSize.Y, height + delta.Y);
        }
        else if (direction.Contains('n', StringComparison.Ordinal))
        {
            var newHeight = Math.Max(minimumSize.Y, height - delta.Y);
            y += height - newHeight;
            height = newHeight;
        }

        return new Rect2I(x, y, width, height);
    }

    /// <summary>
    /// Clamps like `es-toolkit` `clamp`: the maximum wins when the range is empty.
    /// </summary>
    private static int ClampToRange(int value, int minimum, int maximum)
    {
        return Math.Min(Math.Max(value, minimum), maximum);
    }

    private static long IntersectionArea(Rect2I a, Rect2I b)
    {
        var left = Math.Max(a.Position.X, b.Position.X);
        var top = Math.Max(a.Position.Y, b.Position.Y);
        var right = Math.Min(a.End.X, b.End.X);
        var bottom = Math.Min(a.End.Y, b.End.Y);
        if (right <= left || bottom <= top)
        {
            return 0;
        }

        return (long)(right - left) * (bottom - top);
    }
}

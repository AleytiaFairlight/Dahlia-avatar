using Godot;

/// <summary>A point in screen pixels (magnet math runs on fractions along the corner arcs).</summary>
internal readonly record struct MagnetPoint(double X, double Y);

/// <summary>A size in screen pixels.</summary>
internal readonly record struct MagnetSize(double Width, double Height);

/// <summary>A rectangle in screen pixels.</summary>
internal readonly record struct MagnetRect(double X, double Y, double Width, double Height);

/// <summary>
/// A place where the chat touches the main window. Mirrors <c>ChatContact</c>
/// in <c>shared/utils/electron/chat-magnet.ts</c>.
/// </summary>
internal readonly record struct ChatContactPoint(
    double X,
    double Y,
    MagnetPoint Normal,
    double Distance,
    bool Inside);

/// <summary>How a hand at one contact pulls an attached chat. Mirrors <c>pullOnChat</c>.</summary>
internal readonly record struct ChatPull(double Tension, double Pressure, double Shift, bool Torn);

/// <summary>
/// The magnet geometry that holds the floating chat to the main window, in
/// screen pixels. Port of the host half of
/// <c>shared/utils/electron/chat-magnet.ts</c> (the contact search, the pull,
/// the side, and the panel/column rectangles the magnet state carries); the
/// rounded-outline drawing helpers stay in the renderer, which draws both
/// windows' parts of the magnet from the same state.
///
/// An attached chat touches the main window and covers nothing of it. A pull
/// does not move the chat, so no gap opens between the two windows, where
/// neither window can draw.
/// </summary>
internal static class FloatingChatMagnet
{
    /// <summary>The chat attaches within this distance of its place, and follows the hand without a pull up to it.</summary>
    public const int Reach = 28;

    /// <summary>The frame of the main window shows within this distance.</summary>
    public const int Sight = 64;

    /// <summary>The hand tears the chat off at this distance.</summary>
    public const int Tear = 96;

    /// <summary>How far the frame of the main window goes back from a chat that is about to tear off.</summary>
    public const int Peel = 24;

    /// <summary>How far the chat gives way to a hand that pushes it onto the main window, before it comes free.</summary>
    public const int Give = 8;

    /// <summary>How long a chat that the hand let go glides back to its place, in milliseconds.</summary>
    public const int ReleaseGlideMilliseconds = 110;

    /// <summary>The corner radius of the main window frame. It matches the resize border of the main window.</summary>
    public const int MainFrameRadius = 16;

    /// <summary>The corner radius of the chat panel.</summary>
    public const int ChatPanelRadius = 28;

    /// <summary>The width of the column of window buttons and characters beside the chat panel.</summary>
    public const int ColumnWidth = 56;

    /// <summary>The gap between the column and the chat panel.</summary>
    public const int ColumnGap = 8;

    /// <summary>The column moves to the other side once the chat is this far past the middle of the main window.</summary>
    private const int ColumnTurn = 36;

    /// <summary>
    /// Finds the nearest place where the chat touches the main window and
    /// stays inside the work area. Both windows are rounded rectangles: the
    /// centers of all chats that touch the main window lie on one rounded
    /// rectangle, so a chat slides along the edges and around the corners
    /// without a step. Null means the work area has no such place.
    /// </summary>
    public static ChatContactPoint? NearestChatContact(MagnetRect chat, MagnetRect main, MagnetRect workArea)
    {
        var radius = MainFrameRadius + ChatPanelRadius;
        // From here on, positions are chat centers, relative to the center of the main window.
        var halfWidth = (main.Width + chat.Width) / 2;
        var halfHeight = (main.Height + chat.Height) / 2;
        var straightX = halfWidth - radius;
        var straightY = halfHeight - radius;
        var origin = new MagnetPoint(main.X + main.Width / 2, main.Y + main.Height / 2);
        var center = new MagnetPoint(chat.X + chat.Width / 2 - origin.X, chat.Y + chat.Height / 2 - origin.Y);
        var left = workArea.X + chat.Width / 2 - origin.X;
        var right = workArea.X + workArea.Width - chat.Width / 2 - origin.X;
        var top = workArea.Y + chat.Height / 2 - origin.Y;
        var bottom = workArea.Y + workArea.Height - chat.Height / 2 - origin.Y;

        var places = new List<(double X, double Y, MagnetPoint Normal)>();
        foreach (var sign in new[] { -1.0, 1.0 })
        {
            var x = sign * halfWidth;
            var minY = Math.Max(-straightY, top);
            var maxY = Math.Min(straightY, bottom);
            if (x >= left && x <= right && minY <= maxY)
            {
                places.Add((x, Clamp(center.Y, minY, maxY), new MagnetPoint(sign, 0)));
            }

            var y = sign * halfHeight;
            var minX = Math.Max(-straightX, left);
            var maxX = Math.Min(straightX, right);
            if (y >= top && y <= bottom && minX <= maxX)
            {
                places.Add((Clamp(center.X, minX, maxX), y, new MagnetPoint(0, sign)));
            }
        }

        foreach (var signX in new[] { -1.0, 1.0 })
        {
            foreach (var signY in new[] { -1.0, 1.0 })
            {
                var corner = new MagnetPoint(signX * straightX, signY * straightY);
                var away = new MagnetPoint(center.X - corner.X, center.Y - corner.Y);
                var length = Hypot(away.X, away.Y);
                var offsets = new List<MagnetPoint>();
                if (length > 0)
                {
                    offsets.Add(new MagnetPoint(away.X / length * radius, away.Y / length * radius));
                }

                // A work area edge can cut the arc. The nearest place is then where they cross.
                foreach (var x in new[] { left - corner.X, right - corner.X })
                {
                    if (Math.Abs(x) <= radius)
                    {
                        offsets.Add(new MagnetPoint(x, signY * Math.Sqrt(radius * radius - x * x)));
                    }
                }

                foreach (var y in new[] { top - corner.Y, bottom - corner.Y })
                {
                    if (Math.Abs(y) <= radius)
                    {
                        offsets.Add(new MagnetPoint(signX * Math.Sqrt(radius * radius - y * y), y));
                    }
                }

                foreach (var offset in offsets)
                {
                    var place = new MagnetPoint(corner.X + offset.X, corner.Y + offset.Y);
                    var onArc = offset.X * signX >= 0 && offset.Y * signY >= 0;
                    // The crossing with a work area edge can miss that edge by a rounding error.
                    var inWorkArea = place.X >= left - 1e-6 && place.X <= right + 1e-6
                        && place.Y >= top - 1e-6 && place.Y <= bottom + 1e-6;
                    if (onArc && inWorkArea)
                    {
                        places.Add((place.X, place.Y, new MagnetPoint(offset.X / radius, offset.Y / radius)));
                    }
                }
            }
        }

        ChatContactPoint? nearest = null;
        var insideX = Math.Abs(center.X) - straightX;
        var insideY = Math.Abs(center.Y) - straightY;
        var inside = Hypot(Math.Max(insideX, 0), Math.Max(insideY, 0)) + Math.Min(Math.Max(insideX, insideY), 0) < radius;
        foreach (var place in places)
        {
            var distance = Hypot(place.X - center.X, place.Y - center.Y);
            if (nearest is null || distance < nearest.Value.Distance)
            {
                nearest = new ChatContactPoint(
                    origin.X + place.X - chat.Width / 2,
                    origin.Y + place.Y - chat.Height / 2,
                    place.Normal,
                    distance,
                    inside);
            }
        }

        return nearest;
    }

    /// <summary>
    /// How a hand at <paramref name="contact"/>.Distance pulls an attached
    /// chat: tension is 0 within reach and 1 where it tears off, pressure is
    /// the same for a hand that pushes it onto the main window, and shift is
    /// how far the chat moves along the normal (it gives way a little while
    /// pushed, and stays while pulled).
    /// </summary>
    public static ChatPull PullOnChat(ChatContactPoint contact)
    {
        var tension = Clamp((contact.Distance - Reach) / (double)(Tear - Reach), 0, 1);
        var pressure = contact.Inside ? tension : 0;
        return new ChatPull(contact.Inside ? 0 : tension, pressure, GiveOf(pressure), contact.Distance > Tear);
    }

    /// <summary>How far a push moves the chat along the normal. Negative: the chat goes onto the main window.</summary>
    public static double GiveOf(double pressure)
    {
        var rest = 1 - pressure;
        return -Give * (1 - rest * rest);
    }

    /// <summary>How near a free chat is, from 0 to 1, for the magnet frame. A chat that reached 1 attaches.</summary>
    public static double Closeness(double? distance)
    {
        return distance is null ? 0 : Clamp((Sight - distance.Value) / (double)(Sight - Reach), 0, 1);
    }

    /// <summary>
    /// The side of the character that the chat is on. The column of the chat
    /// is on the far side of the panel. Near the middle the current side
    /// stays, so the column does not move back and forth.
    /// </summary>
    public static string ChatSideOf(MagnetRect chat, MagnetRect main, string current)
    {
        var offset = chat.X + chat.Width / 2 - main.X - main.Width / 2;
        if (Math.Abs(offset) <= ColumnTurn)
        {
            return current;
        }

        return offset < 0 ? "left" : "right";
    }

    /// <summary>The rectangle of the chat panel in the chat window, relative to the main window.</summary>
    public static MagnetRect ChatPanelOf(MagnetRect chat, string side)
    {
        var column = ColumnWidth + ColumnGap;
        return new MagnetRect(side == "left" ? chat.X + column : chat.X, chat.Y, chat.Width - column, chat.Height);
    }

    /// <summary>The rectangle of the column in the chat window, relative to the main window.</summary>
    public static MagnetRect ChatColumnOf(MagnetRect chat, string side)
    {
        return new MagnetRect(side == "left" ? chat.X : chat.X + chat.Width - ColumnWidth, chat.Y, ColumnWidth, chat.Height);
    }

    /// <summary>
    /// The edges and corners of an attached chat that do not touch the main
    /// window, from the contact normal that points from the main window to
    /// the chat.
    /// </summary>
    public static string[] AttachedResizeEdges(MagnetPoint normal)
    {
        var shared = Math.Abs(normal.X) > Math.Abs(normal.Y)
            ? normal.X < 0 ? "e" : "w"
            : normal.Y < 0 ? "s" : "n";
        return FloatingChatPlacement.AllResizeEdges.Where(edge => !edge.Contains(shared, StringComparison.Ordinal)).ToArray();
    }

    /// <summary>Converts a native window rectangle to magnet coordinates.</summary>
    public static MagnetRect RectOf(Rect2I rect) => new(rect.Position.X, rect.Position.Y, rect.Size.X, rect.Size.Y);

    /// <summary>Converts magnet coordinates back to a native window position, in whole pixels.</summary>
    public static Vector2I WholePosition(double x, double y)
    {
        return new Vector2I((int)(Math.Round(x) + 0), (int)(Math.Round(y) + 0));
    }

    private static double Clamp(double value, double minimum, double maximum)
    {
        return Math.Min(Math.Max(value, minimum), maximum);
    }

    private static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);
}

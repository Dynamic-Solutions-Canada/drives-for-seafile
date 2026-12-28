using System.Drawing;
using System.Drawing.Drawing2D;
using SeafileSync.Sync;
using WinUIAppKit.Tray;

namespace DrivesForSeafile.Classes;

/// <summary>What the tray icon shows at a glance.</summary>
internal enum TrayState
{
    /// <summary>No account yet, or none has answered yet.</summary>
    Idle,

    Online,

    /// <summary>A server cannot be reached. This ends by itself.</summary>
    Offline,

    /// <summary>The person paused syncing. This ends by itself, or when they resume it.</summary>
    Paused,

    /// <summary>The person has to do something, such as signing in again.</summary>
    NeedsAttention,
}

/// <summary>
/// The tray icon's artwork: a drive with a light, outlined in the taskbar's text colour, faded while a server cannot be
/// reached, with an amber dot when the person is needed, with two bars while syncing is paused, and with arrows while files
/// are sent or downloaded.
/// </summary>
internal static class TrayIconRenderer
{
    private const int FadedOpacity = 130;

    private static readonly Color Amber = Color.FromArgb(245, 158, 11);

    /// <summary>Draws the icon as PNG bytes.</summary>
    /// <param name="state">What it should show.</param>
    /// <param name="transfers">The files on their way. Only shown while nothing is wrong or paused.</param>
    /// <param name="darkTaskbar">From <see cref="TrayIcon.TaskbarIsDark"/>.</param>
    /// <param name="size">The icon's size in pixels, normally <see cref="TrayIcon.IconPixelSize"/>.</param>
    public static byte[] Render(TrayState state, TransferCounts transfers, bool darkTaskbar, int size)
    {
        bool faded = state is TrayState.Idle or TrayState.Offline;
        Color ink = Color.FromArgb(faded ? FadedOpacity : 255, TrayIconRasterizer.Ink(darkTaskbar));

        return TrayIconRasterizer.Render(size, (graphics, side) =>
        {
            DrawDrive(graphics, side, ink);

            if (state == TrayState.NeedsAttention)
            {
                DrawDot(graphics, side, TrayIconRasterizer.Surface(darkTaskbar));
            }
            else if (state == TrayState.Paused)
            {
                DrawPause(graphics, side, ink, TrayIconRasterizer.Surface(darkTaskbar));
            }
            else if (state == TrayState.Online && !transfers.IsNone)
            {
                DrawArrows(graphics, side, ink, TrayIconRasterizer.Surface(darkTaskbar), transfers);
            }
        });
    }

    /// <summary>A drive seen from the front and slightly above, on a canvas <paramref name="side"/> pixels square.</summary>
    private static void DrawDrive(Graphics graphics, float side, Color ink)
    {
        using Pen outline = new(ink, side * 0.09f) { LineJoin = LineJoin.Round };
        using SolidBrush light = new(ink);

        PointF[] top =
        [
            new(side * 0.10f, side * 0.52f),
            new(side * 0.26f, side * 0.18f),
            new(side * 0.74f, side * 0.18f),
            new(side * 0.90f, side * 0.52f),
        ];
        graphics.DrawLines(outline, top);

        using GraphicsPath front = TrayIconRasterizer.RoundedRectangle(new RectangleF(side * 0.08f, side * 0.50f, side * 0.84f, side * 0.34f), side * 0.09f);
        graphics.DrawPath(outline, front);
        graphics.FillEllipse(light, side * 0.66f, side * 0.61f, side * 0.12f, side * 0.12f);
    }

    /// <summary>The two bars of a pause button in the top corner, with room around them so that they stand apart.</summary>
    private static void DrawPause(Graphics graphics, float side, Color ink, Color ring)
    {
        using SolidBrush gap = new(ring);
        using SolidBrush bar = new(ink);
        graphics.FillEllipse(gap, side * 0.46f, side * -0.04f, side * 0.56f, side * 0.56f);
        graphics.FillRectangle(bar, side * 0.60f, side * 0.04f, side * 0.11f, side * 0.38f);
        graphics.FillRectangle(bar, side * 0.80f, side * 0.04f, side * 0.11f, side * 0.38f);
    }

    /// <summary>
    /// An arrow up for files that are sent, down for files that are downloaded, or both next to each other, in the top corner
    /// with room around them.
    /// </summary>
    private static void DrawArrows(Graphics graphics, float side, Color ink, Color ring, TransferCounts transfers)
    {
        using SolidBrush gap = new(ring);
        using SolidBrush arrow = new(ink);

        if (transfers.Uploads > 0 && transfers.Downloads > 0)
        {
            graphics.FillRectangle(gap, side * 0.26f, 0f, side * 0.74f, side * 0.54f);
            graphics.FillPolygon(arrow, Arrow(side, center: 0.47f, width: 0.32f, isUp: true));
            graphics.FillPolygon(arrow, Arrow(side, center: 0.84f, width: 0.32f, isUp: false));
            return;
        }

        graphics.FillRectangle(gap, side * 0.46f, 0f, side * 0.54f, side * 0.54f);
        graphics.FillPolygon(arrow, Arrow(side, center: 0.76f, width: 0.46f, isUp: transfers.Uploads > 0));
    }

    /// <summary>The outline of an arrow at the top of the icon.</summary>
    /// <param name="side">The icon's size in pixels.</param>
    /// <param name="center">Where its middle is from left to right, as a part of the size.</param>
    /// <param name="width">How wide its head is, as a part of the size.</param>
    /// <param name="isUp">Whether it points up.</param>
    private static PointF[] Arrow(float side, float center, float width, bool isUp)
    {
        const float top = 0.02f;
        const float bottom = 0.48f;
        float tip = isUp ? top : bottom;
        float end = isUp ? bottom : top;
        float neck = (top + bottom) / 2;
        float shaft = width * 0.19f;

        return
        [
            new(side * center, side * tip),
            new(side * (center + (width / 2)), side * neck),
            new(side * (center + shaft), side * neck),
            new(side * (center + shaft), side * end),
            new(side * (center - shaft), side * end),
            new(side * (center - shaft), side * neck),
            new(side * (center - (width / 2)), side * neck),
        ];
    }

    /// <summary>An amber dot in the top corner, ringed in the taskbar's colour so that it stands apart.</summary>
    private static void DrawDot(Graphics graphics, float side, Color ring)
    {
        using SolidBrush gap = new(ring);
        using SolidBrush dot = new(Amber);
        graphics.FillEllipse(gap, side * 0.52f, side * 0.0f, side * 0.48f, side * 0.48f);
        graphics.FillEllipse(dot, side * 0.57f, side * 0.05f, side * 0.38f, side * 0.38f);
    }
}

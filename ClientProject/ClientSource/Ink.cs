using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace NuclearReactorsDeluxe;

// Drawing on a virtual canvas that scales into a GUI rectangle: the console's diagram, levers and the CRT use it.
// Coordinates are in canvas units (0..Width, 0..Height), so the layout is written once for every screen size.
sealed class Ink(SpriteBatch sb, Rectangle area, float width, float height)
{
    public readonly SpriteBatch Batch = sb;
    public readonly Rectangle Area = area;
    public readonly float Scale = Math.Max(0.001f, Math.Min(area.Width / width, area.Height / height));
    readonly Vector2 origin = new(area.X + (area.Width - width * Math.Max(0.001f, Math.Min(area.Width / width, area.Height / height))) / 2,
                                  area.Y + (area.Height - height * Math.Max(0.001f, Math.Min(area.Width / width, area.Height / height))) / 2);

    public static readonly Color Text = new(200, 212, 210), Dim = new(120, 132, 132), Amber = new(255, 176, 40), Red = new(230, 60, 46),
        Green = new(90, 220, 120), Teal = new(70, 200, 230), Hot = new(235, 110, 50), Cold = new(70, 140, 235), Steam = new(210, 214, 220),
        Sea = new(40, 150, 140), Metal = new(48, 54, 58), Dark = new(15, 19, 20);

    public Vector2 P(float x, float y) => origin + new Vector2(x, y) * Scale;
    public Vector2 P(Vector2 v) => P(v.X, v.Y);

    public Rectangle R(float x0, float y0, float x1, float y1)
    {
        Vector2 a = P(x0, y0), b = P(x1, y1);
        return new Rectangle((int)a.X, (int)a.Y, (int)(b.X - a.X), (int)(b.Y - a.Y));
    }

    // Canvas position of the mouse.
    public Vector2 Mouse => (PlayerInput.MousePosition - origin) / Scale;

    public bool Over(float x0, float y0, float x1, float y1)
    {
        Vector2 m = Mouse;
        return m.X >= x0 && m.X <= x1 && m.Y >= y0 && m.Y <= y1;
    }

    public void Box(float x0, float y0, float x1, float y1, Color fill, Color? edge = null, float thickness = 2)
    {
        Rectangle r = R(x0, y0, x1, y1);
        if (fill.A > 0) { GUI.DrawRectangle(Batch, r, fill, isFilled: true); }
        if (edge is Color e) { GUI.DrawRectangle(Batch, r, e, thickness: Math.Max(1, thickness * Scale)); }
    }

    public void Line(float x0, float y0, float x1, float y1, Color color, float width = 2) =>
        GUI.DrawLine(Batch, P(x0, y0), P(x1, y1), color, width: Math.Max(1, width * Scale));

    public void Circle(float x, float y, float radius, Color color, float thickness = 2, bool filled = false)
    {
        if (filled)
        {
            for (float r = radius; r > 0; r -= 1.5f / Scale) { Batch.DrawCircle(P(x, y), r * Scale, 24, color, 2); }
            return;
        }
        Batch.DrawCircle(P(x, y), radius * Scale, 32, color, Math.Max(1, thickness * Scale));
    }

    // How big text is drawn. 1 = the font's own size. Scaled() makes text grow and shrink with the drawing,
    // so a layout that fits at one resolution fits at all of them.
    public float TextScale = 1f;

    public Ink Scaled(float min = 0.8f, float max = 1.4f)
    {
        TextScale = Math.Clamp(Scale / Math.Max(0.1f, GUI.Scale), min, max);
        return this;
    }

    // Width of text in canvas units.
    public float Measure(string text, GUIFont? font = null) => (font ?? GUIStyle.SmallFont).MeasureString(text).X * TextScale / Scale;

    // Text at a canvas point; align -1 left, 0 centre, 1 right. Vertically centred on y.
    // With maxWidth the text shrinks until it fits.
    public void Write(string text, float x, float y, Color color, GUIFont? font = null, int align = -1, float maxWidth = 0)
    {
        font ??= GUIStyle.SmallFont;
        float scale = TextScale;
        Vector2 size = font.MeasureString(text) * scale;
        if (maxWidth > 0 && size.X > maxWidth * Scale)
        {
            scale *= maxWidth * Scale / size.X;
            size = font.MeasureString(text) * scale;
        }
        Vector2 at = P(x, y) - new Vector2(align < 0 ? 0 : align == 0 ? size.X / 2 : size.X, size.Y / 2);
        font.DrawString(Batch, text, new Vector2((int)at.X, (int)at.Y), color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
    }

    // A piece of the console's texture sheet over a canvas box (9-sliced if it has a border).
    public void Art(ConsoleArt.Piece piece, float x0, float y0, float x1, float y1, Color? tint = null) =>
        ConsoleArt.Draw(Batch, R(x0, y0, x1, y1), piece, tint);

    // A pipe with water (or steam) dots running along it at the given speed (canvas units per second).
    public void Pipe(Vector2[] points, Color color, float width, float speed)
    {
        for (int i = 1; i < points.Length; i++) { Line(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y, color * 0.35f, width + 4); }
        for (int i = 1; i < points.Length; i++) { Line(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y, color, width); }
        Flow(points, speed, Color.White * 0.9f);
    }

    // Just the moving dots, for pipes that are already painted.
    public void Flow(Vector2[] points, float speed, Color color)
    {
        if (speed <= 0.5f) { return; }
        float offset = (float)(Timing.TotalTime * speed % 24);
        for (int i = 1; i < points.Length; i++)
        {
            Vector2 a = points[i - 1], b = points[i];
            float length = Vector2.Distance(a, b);
            for (float d = offset; d < length; d += 24)
            {
                Vector2 at = a + (b - a) * (d / length);
                Box(at.X - 4.5f, at.Y - 4.5f, at.X + 4.5f, at.Y + 4.5f, Color.Black * 0.6f);
                Box(at.X - 3.5f, at.Y - 3.5f, at.X + 3.5f, at.Y + 3.5f, color);
            }
            offset = (offset - length % 24 + 24) % 24;
        }
    }
}

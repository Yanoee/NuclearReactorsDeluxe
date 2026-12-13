using System.IO;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace NuclearReactorsDeluxe;

// The console's texture sheet, Content/UI/console.png (painted by Art/console_ui.py: keep the rects in step).
// A piece with a border is 9-sliced: its corners keep their size and the middle stretches.
// The sheet is painted at twice the size of these rects (Res), so it stays sharp at 4K.
static class ConsoleArt
{
    const int Res = 2;

    // How big the console is drawn: 1 at 1080p, 2 at 4K. Set by the console every frame.
    public static float Scale = 1f;

    public readonly record struct Piece(int X, int Y, int W, int H, int Border = 0)
    {
        public Rectangle Rect => new(X * Res, Y * Res, W * Res, H * Res);
    }

    public static readonly Piece Plate = new(0, 0, 128, 128, 22), Well = new(128, 0, 96, 96, 16),
        AnnunOff = new(224, 0, 96, 48, 12), AnnunOn = new(224, 48, 96, 48, 12), AnnunFrame = new(192, 256, 96, 48, 12),
        ButtonUp = new(320, 0, 96, 48, 14), ButtonDown = new(320, 48, 96, 48, 14), Bezel = new(416, 0, 64, 48, 12),
        LampOff = new(416, 48, 28, 28), LampOn = new(444, 48, 28, 28), TabOff = new(128, 96, 96, 36, 11), TabOn = new(224, 96, 96, 36, 11),
        Glow = new(320, 96, 64, 64), Toggle = new(384, 96, 40, 40), BatUp = new(424, 96, 18, 40), BatDown = new(442, 96, 18, 40),
        Slot = new(460, 96, 24, 96, 12), ScramBase = new(0, 128, 88, 88), ScramCap = new(88, 128, 64, 64),
        GuardShut = new(152, 132, 88, 88), GuardOpen = new(240, 160, 88, 40), Handle = new(328, 160, 72, 36), Cap = new(328, 196, 64, 12),
        Gauge = new(0, 256, 96, 96), GaugeGlass = new(96, 256, 96, 96);

    public enum Icon { Plant, CoreMap, Electrical, Safety, Alarms, Log, Terminal, Lock, Warn, Fuel, Switchboard }

    public static Piece IconPiece(Icon icon) => new((int)icon * 32, 224, 32, 32);

    // Sheets in Content/UI, loaded once: console.png, and the switchboard's switchboard.png and door0-2.png.
    static readonly Dictionary<string, Texture2D?> sheets = [];
    static readonly string UiDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(ConsoleArt).Assembly.Location)!, "..", "..", "Content", "UI"));

    public static Texture2D? Texture(string file)
    {
        if (!sheets.TryGetValue(file, out var tex))
        {
            string path = Path.Combine(UiDir, file);
            sheets[file] = tex = File.Exists(path) ? Sprite.LoadTexture(path, compress: false) : null;
        }
        return tex;
    }

    public static void Draw(SpriteBatch sb, Rectangle to, Piece piece, Color? tint = null, Texture2D? sheet = null)
    {
        if ((sheet ?? Texture("console.png")) is not Texture2D tex || to.Width <= 0 || to.Height <= 0) { return; }
        Color c = tint ?? Color.White;
        if (piece.Border == 0) { sb.Draw(tex, to, piece.Rect, c); return; }
        Rectangle src = piece.Rect;
        int b = piece.Border * Res, d = (int)Math.Min(piece.Border * Math.Max(0.6f, Scale), Math.Min(to.Width, to.Height) / 2f);
        int[] sx = [src.X, src.X + b, src.Right - b, src.Right], sy = [src.Y, src.Y + b, src.Bottom - b, src.Bottom];
        int[] dx = [to.X, to.X + d, to.Right - d, to.Right], dy = [to.Y, to.Y + d, to.Bottom - d, to.Bottom];
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                if (dx[i + 1] <= dx[i] || dy[j + 1] <= dy[j]) { continue; }
                sb.Draw(tex, new Rectangle(dx[i], dy[j], dx[i + 1] - dx[i], dy[j + 1] - dy[j]), new Rectangle(sx[i], sy[j], sx[i + 1] - sx[i], sy[j + 1] - sy[j]), c);
            }
        }
    }

    // The piece at its own shape, as big as fits in the rectangle, centred.
    public static Rectangle Fit(Rectangle area, Piece piece, float scale = 1f)
    {
        float k = Math.Min(area.Width / (float)piece.W, area.Height / (float)piece.H) * scale;
        int w = (int)(piece.W * k), h = (int)(piece.H * k);
        return new Rectangle(area.Center.X - w / 2, area.Center.Y - h / 2, w, h);
    }
}

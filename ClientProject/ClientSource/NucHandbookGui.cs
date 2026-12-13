using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace NuclearReactorsDeluxe;

// The handbook open in your hands. Right-click while holding it to open it; right-click, Esc, the close tag or a click
// beside the book shuts it. Click a page, scroll or use the arrow keys to turn, or click a thumb tab or a contents line to
// jump. The binder is drawn from book.png (Art/handbook.py) in canvas units: the open book is 1300 x 700, each page
// 600 x 600. It is sized to leave the game showing around it at any resolution. Each book's text is Texts/<book>.txt, laid
// out the first time that book is opened.
public partial class NucHandbook
{
    record Line(string Kind, string Text, float Height, string Extra = "", string More = "");

    sealed class Page
    {
        public readonly List<(Line Line, float Y)> Lines = [];
        public string Chapter = "", Sticky = "", StickyColour = "";
    }

    sealed class Built
    {
        public readonly List<Page> Pages = [];
        public readonly List<(string Name, int Page)> Chapters = [];
        public Color Paper = Color.White;
        public Texture2D? Board;  // Items/Handbook/<book>_board.png: the open binder in this book's own cover
    }

    sealed record Fonts(float Scale, ScalableFont Body, ScalableFont Bold, ScalableFont Head, ScalableFont Pen);

    const float Width = 508, Left = 46, Top = 56, Bottom = 548, StickyTop = 396, TurnTime = 0.35f;
    static readonly Color Print = new(0x1E, 0x22, 0x2E), Red = new(0xA8, 0x22, 0x1A), Biro = new(0x1C, 0x2C, 0x86), Pencil = new Color(0x56, 0x56, 0x58) * 0.85f;
    static readonly Color[] TabColours = [new(0xC8, 0x3A, 0x2A), new(0xD8, 0x8A, 0x22), new(0xD8, 0xC0, 0x30), new(0x5A, 0x9A, 0x48), new(0x3A, 0x8A, 0x9A),
        new(0x3A, 0x5A, 0xA8), new(0x7A, 0x4A, 0x9A), new(0x9A, 0x9A, 0x92), new(0x2E, 0x2E, 0x2A), new(0xB8, 0x6A, 0x8A)];
    static readonly string ContentDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(NucHandbook).Assembly.Location)!, "..", "..", "Content"));

    static readonly Dictionary<string, Built> books = [];
    Built book => books[Book];
    List<Page> pages => book.Pages;
    List<(string Name, int Page)> chapters => book.Chapters;
    static Texture2D? texture, doodles;
    // doodles.png (Art/doodles.py): biro drawings in 400 x 300 cells, in this order; a name twice is two cells wide.
    static readonly string[] Doodles = ["shark", "dick", "kilroy", "skull", "runner", "mushroom", "glowguy", "cutaway", "cutaway",
        "evil", "mustache", "heart", "dick2", "gay", "blood1", "blood2", "burn"];
    static Fonts? layout, screen;
    static NucHandbook? reading;  // one open book at a time, even with one in each hand

    GUICustomComponent? frame;
    readonly List<(Rectangle Area, int Page)> links = [];
    bool open;
    int spread, turnFrom;
    float turn = 1f, scale, fold = 1f;
    int side = -1;  // what At() maps: -1 the whole book, 0 the left page, 1 the right page
    Vector2 origin;

    protected override void RemoveComponentSpecific()
    {
        base.RemoveComponentSpecific();
        if (reading == this) { reading = null; }
        open = false;
    }

    public static void ResetOpen()
    {
        if (reading != null) { reading.open = false; reading = null; }
    }

    public static void DisposeResources()
    {
        ResetOpen();
        texture?.Dispose(); texture = null;
        doodles?.Dispose(); doodles = null;
        foreach (Built b in books.Values) { b.Board?.Dispose(); }
        books.Clear();
        if (layout != null) { foreach (var f in new[] { layout.Body, layout.Bold, layout.Head, layout.Pen }) { f.Dispose(); } layout = null; }
        if (screen != null) { foreach (var f in new[] { screen.Body, screen.Bold, screen.Head, screen.Pen }) { f.Dispose(); } screen = null; }
    }

    public override void Update(float deltaTime, Camera cam)
    {
        if (open && Character.Controlled?.HasEquippedItem(item) != true)
        {
            open = false;
            if (reading == this) { reading = null; }
        }
    }

    public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
    {
        if (character != Character.Controlled) { return; }
        if (PlayerInput.SecondaryMouseButtonClicked() && (open || (GUI.MouseOn == null && reading is not { open: true })))
        {
            Toggle();
            return;
        }
        if (!open) { return; }
        // A full-screen panel, added last so it draws over the crew list and objectives, and keeps clicks off the world.
        frame?.AddToGUIUpdateList(order: 1);
        turn = Math.Min(1f, turn + deltaTime / TurnTime);
        int wheel = PlayerInput.ScrollWheelSpeed;
        if (PlayerInput.KeyHit(Keys.Right) || PlayerInput.KeyHit(Keys.PageDown) || wheel < 0) { GoTo(spread + 1); }
        else if (PlayerInput.KeyHit(Keys.Left) || PlayerInput.KeyHit(Keys.PageUp) || wheel > 0) { GoTo(spread - 1); }
        else if (PlayerInput.PrimaryMouseButtonClicked())
        {
            Vector2 m = (PlayerInput.MousePosition - origin) / scale;
            var link = links.FirstOrDefault(l => l.Area.Contains(PlayerInput.MousePosition));
            if (link.Area.Width > 0) { if (link.Page < 0) { Toggle(); } else { GoTo(link.Page / 2); } }
            else if (m.Y > 45 && m.Y < 645 && m.X > 665 && m.X < 1265) { GoTo(spread + 1); }
            else if (m.Y > 45 && m.Y < 645 && m.X > 35 && m.X < 635) { GoTo(spread - 1); }
            else if (m.X < 0 || m.Y < 0 || m.X > 1300 || m.Y > 700) { Toggle(); }
        }
    }

    void Toggle()
    {
        open = !open;
        reading = open ? this : null;
        ShipAlarms.Play(open ? "book_open" : "book_close", 0.7f);
        if (!open) { return; }
        try { Load(); }
        catch (Exception e)
        {
            open = false;
            reading = null;
            Plugin.DebugConsole.NewMessage($"[NUC] handbook failed to load: {e.Message}", Color.Red);
            return;
        }
        frame ??= new GUICustomComponent(new RectTransform(Vector2.One, GUI.Canvas), (sb, _) => Draw(sb)) { CanBeFocused = true };
        turn = 1f;
    }

    // AutoTest: the book open at one spread, drawn into the batch. Returns how many pages it has.
    public int DrawForTest(SpriteBatch sb, int target)
    {
        Load();
        spread = Math.Clamp(target, 0, (pages.Count - 1) / 2);
        turn = 1f;
        Draw(sb);
        return pages.Count;
    }

    // Esc shuts the book instead of opening the pause menu.
    public static bool CloseOnEscape()
    {
        if (reading is not { open: true } book) { return false; }
        book.Toggle();
        return true;
    }

    void GoTo(int target)
    {
        target = Math.Clamp(target, 0, (pages.Count - 1) / 2);
        if (target == spread) { return; }
        turnFrom = spread;
        spread = target;
        turn = 0f;
        ShipAlarms.Play("book_flip", 0.7f);
    }

    void Load()
    {
        texture ??= TextureLoader.FromFile(Path.Combine(ContentDir, "Items", "Handbook", "book.png"));
        layout ??= LoadFonts(1f);
        doodles ??= TextureLoader.FromFile(Path.Combine(ContentDir, "Items", "Handbook", "doodles.png"));
        if (books.ContainsKey(Book)) { return; }
        var built = Build(File.ReadAllLines(Path.Combine(ContentDir, "Texts", Book + ".txt")));
        string board = Path.Combine(ContentDir, "Items", "Handbook", Book + "_board.png");
        if (File.Exists(board)) { built.Board = TextureLoader.FromFile(board); }
        books[Book] = built;
    }

    static Fonts LoadFonts(float s)
    {
        ScalableFont F(string file, float size) => new(file, (uint)Math.Max(4, Math.Round(size * s)), GameMain.Instance.GraphicsDevice, dynamicLoading: true);
        string dir = Path.Combine(ContentDir, "Fonts");
        return new Fonts(s, F(Path.Combine(dir, "CourierPrime-Regular.ttf"), 15), F(Path.Combine(dir, "CourierPrime-Bold.ttf"), 15),
            F("Content/Fonts/Oswald-Bold.ttf", 26), F(Path.Combine(dir, "PatrickHand-Regular.ttf"), 20));
    }

    // MeasureString first: it loads the letters, and WrapText alone would count them all as zero wide.
    static string[] Wrap(ScalableFont font, float units, string text, float width)
    {
        font.MeasureString(text);
        return font.WrapText(text, width * font.Size / units).Split('\n', StringSplitOptions.RemoveEmptyEntries).DefaultIfEmpty("").ToArray();
    }

    static float Measure(ScalableFont font, float units, string text) => font.MeasureString(text).X * units / font.Size;

    // The markup is explained at the top of each book's text. Page 0 is the front, page 1 the contents, the index comes last.
    static Built Build(string[] text)
    {
        var f = layout!;
        var built = new Built();
        var pages = built.Pages;
        var chapters = built.Chapters;
        pages.Add(new Page());
        var index = new List<(string Name, int Page)>();
        string chapter = "";
        float y = 30, bottom = Bottom;
        void NewPage() { pages.Add(new Page { Chapter = chapter }); y = Top; bottom = Bottom; }
        void Add(Line line)
        {
            if (y + line.Height > bottom && y > Top) { NewPage(); }
            pages[^1].Lines.Add((line, y));
            y += line.Height;
        }
        void Flow(string kind, string body, string extra = "")
        {
            bool whole = kind is "text" or "hi" or "under";  // every line keeps the mark, no indent
            var lines = Wrap(f.Body, 15, body, Width - (whole ? 4 : 26));
            for (int i = 0; i < lines.Length; i++) { Add(new Line(i == 0 || whole ? kind : "indent", lines[i], 19, i == 0 || whole ? extra : "")); }
        }

        foreach (string raw in text)
        {
            string s = raw.Trim();
            if (s.StartsWith("//")) { continue; }
            if (s == "") { y += 8; continue; }
            string word = s.Split(' ')[0], rest = s.Contains(' ') ? s[(s.IndexOf(' ') + 1)..].Trim() : "";
            string[] parts = rest.Split('|', 2, StringSplitOptions.TrimEntries);
            string after = parts.Length > 1 ? parts[1].Replace("\\n", "\n") : "";
            switch (word)
            {
                case "#":
                    if (pages.Count == 1) { pages.Add(new Page { Chapter = "CONTENTS" }); }
                    chapter = rest;
                    NewPage();
                    chapters.Add((rest, pages.Count - 1));
                    Add(new Line("chapter", rest, 56));
                    break;
                case "##":
                    if (y + 34 + 3 * 19 > bottom) { NewPage(); }
                    index.Add((rest, pages.Count - 1));
                    Add(new Line("head", rest, 34));
                    break;
                case "@title":
                    foreach (string l in Wrap(f.Head, 40, rest, Width)) { Add(new Line("title", l, 50)); }
                    break;
                case "@subtitle": Add(new Line("subtitle", rest, 40)); break;
                case "@paper": built.Paper = XMLExtensions.ParseColor(rest); break;
                case "@doodle":
                    // "@doodle name | x" gets its own room; "@doodle name | x y" is drawn over the text, y below this line.
                    string[] at = after.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    Add(new Line("doodle", parts[0], at.Length > 1 ? 0 : 205, at.ElementAtOrDefault(0) ?? "", at.ElementAtOrDefault(1) ?? ""));
                    break;
                case "@sticky":
                    // The note sits on the page's bottom corner, so the text on that page stops above it.
                    if (y > StickyTop) { NewPage(); }
                    bottom = StickyTop;
                    pages[^1].StickyColour = parts[0];
                    pages[^1].Sticky = after;
                    break;
                case "-": Flow("bullet", rest); break;
                case "[" or "[x]" or "[]": Flow("box", s[(s.IndexOf(']') + 1)..].Trim(), s.StartsWith("[x]") ? "x" : ""); break;
                case "!!":
                    var warn = Wrap(f.Bold, 15, rest, Width - 24);
                    Add(new Line("warn", string.Join("\n", warn), warn.Length * 19 + 22));
                    break;
                case ">>" or "~~" or "((" or "->":
                    var note = Wrap(f.Pen, 20, rest, Width - (word == "((" ? 90 : 60));
                    string pen = word switch { "~~" => "pencil", "((" => "circle", "->" => "arrow", _ => "biro" };
                    Add(new Line("pen", string.Join("\n", note), note.Length * 22 + (word == "((" ? 20 : 8), pen));
                    break;
                case "**": Flow("hi", rest, "yellow"); break;
                case "++": Flow("hi", rest, "pink"); break;
                case "__": Flow("under", rest); break;
                case "$":
                    var help = Wrap(f.Body, 15, after, Width - 215);
                    Add(new Line("cmd", parts[0], help.Length * 19 + 5, string.Join("\n", help)));
                    break;
                case "@tile":
                    string colour = rest.Split(' ')[0];
                    string[] tile = rest[colour.Length..].Split('|', 2, StringSplitOptions.TrimEntries);
                    var meaning = Wrap(f.Body, 15, tile.Length > 1 ? tile[1] : "", Width - 162);
                    Add(new Line("tile", tile[0], Math.Max(26, meaning.Length * 19) + 7, string.Join("\n", meaning), colour));
                    break;
                case "=":
                    if (y + 3 * 19 > bottom) { NewPage(); }
                    Add(new Line("term", parts[0], 19));
                    Flow("indent", after);
                    y += 4;
                    break;
                case "@item":
                    var desc = Wrap(f.Body, 15, after, Width - 66);
                    Add(new Line("item", parts[0], Math.Max(58, desc.Length * 19) + 9, string.Join("\n", desc)));
                    break;
                case "---": NewPage(); break;
                default:
                    if (char.IsDigit(s[0]) && s.IndexOf(". ") is int dot and > 0 and < 3) { Flow("step", s[(dot + 2)..], s[..(dot + 1)]); }
                    else { Flow("text", s); }
                    break;
            }
        }

        chapter = "INDEX";
        NewPage();
        int indexPage = pages.Count - 1;
        Add(new Line("chapter", "INDEX", 56));
        foreach (var (name, page) in index.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)) { Add(new Line("link", name, 19, page.ToString())); }

        if (pages.Count < 2) { return built; }
        float ty = Top;
        pages[1].Lines.Add((new Line("chapter", "CONTENTS", 56), ty));
        ty += 70;
        foreach (var (name, page) in chapters.Append(("INDEX", indexPage)))
        {
            pages[1].Lines.Add((new Line("toc", name, 36, page.ToString()), ty));
            ty += 36;
        }
        return built;
    }

    Vector2 At(float x, float y) => origin + scale * (side switch
    {
        0 => new Vector2(650 - (615 - x) * fold, 45 + y),
        1 => new Vector2(665 + x * fold, 45 + y),
        _ => new Vector2(x, y)
    });

    void Tex(SpriteBatch sb, Rectangle src, float x, float y, float w, float h, Color colour, SpriteEffects fx = SpriteEffects.None, float angle = 0f) =>
        sb.Draw(texture, At(x, y), src, colour, angle, Vector2.Zero, new Vector2(w * scale * fold / src.Width, h * scale / src.Height), fx, 0f);

    void Write(SpriteBatch sb, ScalableFont font, float units, string text, Vector2 at, Color colour, float angle = 0f)
    {
        float s = units * scale / font.Size;
        font.DrawString(sb, text, at, colour, angle, Vector2.Zero, new Vector2(s * fold, s), SpriteEffects.None, 0f);
    }

    void Rect(SpriteBatch sb, float x0, float y0, float x1, float y1, Color colour, bool filled = false, float thickness = 1.5f)
    {
        Vector2 a = At(x0, y0), b = At(x1, y1);
        GUI.DrawRectangle(sb, new Rectangle((int)a.X, (int)a.Y, (int)(b.X - a.X), (int)(b.Y - a.Y)), colour, filled, thickness: Math.Max(1f, thickness * scale));
    }

    void Stroke(SpriteBatch sb, float x0, float y0, float x1, float y1, Color colour, float width = 2f) =>
        GUI.DrawLine(sb, At(x0, y0), At(x1, y1), colour, width: Math.Max(1f, width * scale));

    // A clickable spot: remembered for the next click, and lit with a hand cursor while the mouse is on it.
    bool Link(Rectangle area, int page)
    {
        links.Add((area, page));
        if (!area.Contains(PlayerInput.MousePosition)) { return false; }
        GUI.MouseCursor = CursorState.Hand;
        return true;
    }

    void Draw(SpriteBatch sb)
    {
        if (texture == null || layout == null || !books.ContainsKey(Book)) { return; }
        // About two thirds of the screen: 1080p and 1440p both keep a strip of the game showing either side.
        scale = Math.Min(GameMain.GraphicsWidth * 0.68f / 1300, GameMain.GraphicsHeight * 0.8f / 700);
        origin = new Vector2(GameMain.GraphicsWidth - 1300 * scale, GameMain.GraphicsHeight - 700 * scale) / 2;
        if (screen == null || Math.Abs(screen.Scale - scale) > 0.01f)
        {
            if (screen != null) { foreach (var old in new[] { screen.Body, screen.Bold, screen.Head, screen.Pen }) { old.Dispose(); } }
            screen = LoadFonts(scale);
        }
        links.Clear();
        GUI.DrawRectangle(sb, new Rectangle(0, 0, GameMain.GraphicsWidth, GameMain.GraphicsHeight), Color.Black * 0.35f, isFilled: true);

        bool turning = turn < 1f, forward = spread > turnFrom;
        int under = turning && forward ? turnFrom : spread, over = turning && !forward ? turnFrom : spread;
        side = -1;
        fold = 1f;
        sb.Draw(book.Board ?? texture, At(0, 0), new Rectangle(0, 0, 1300, 700), Color.White, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        for (int c = 0; c < Math.Min(chapters.Count, TabColours.Length); c++)
        {
            bool onLeft = chapters[c].Page <= 2 * under;
            float x = onLeft ? 3 : 1251, y = 57 + c * 58;
            var area = new Rectangle(At(x, y).ToPoint(), (new Vector2(46, 56) * scale).ToPoint());
            if (!turning && Link(area, chapters[c].Page)) { x += onLeft ? -5 : 5; }
            Tex(sb, new Rectangle(1440, 0, 69, 84), x, y, 46, 56, TabColours[c], onLeft ? SpriteEffects.FlipHorizontally : SpriteEffects.None);
            Color ink = TabColours[c].R + TabColours[c].G + TabColours[c].B > 380 ? new Color(0x14, 0x14, 0x12) : new Color(0xF0, 0xEE, 0xE6);
            Write(sb, screen.Head, 22, (c + 1).ToString(), At(x + (onLeft ? 8 : 24), y + 12), ink);
        }

        // The close tag: a red thumb tab turned to stand up off the top of the cover, lifting when the mouse is on it.
        bool hot = Link(new Rectangle(At(1190, -34).ToPoint(), (new Vector2(90, 52) * scale).ToPoint()), -1);
        float lift = hot ? 6 : 0;
        Tex(sb, new Rectangle(1440, 0, 69, 84), 1190, 14, 48 + lift, 90, hot ? new Color(0xE0, 0x44, 0x30) : new Color(0xB0, 0x2C, 0x22), angle: -MathHelper.PiOver2);
        Write(sb, screen.Head, 17, "CLOSE  X", At(1205, -27 - lift), new Color(0xF4, 0xEE, 0xE2));

        string hint = "SCROLL OR  <  >  TO TURN   ·   TABS JUMP   ·   ESC OR RIGHT-CLICK TO CLOSE";
        Write(sb, screen.Head, 13, hint, At(650 - Measure(layout.Head, 13, hint) / 2, 712), Color.White * 0.6f);
        DrawPage(sb, 2 * under, 0, 1f, !turning);
        DrawPage(sb, 2 * over + 1, 1, 1f, !turning);
        if (turning)
        {
            if (turn < 0.5f) { DrawPage(sb, forward ? 2 * turnFrom + 1 : 2 * turnFrom, forward ? 1 : 0, 1f - turn * 2f, false); }
            else { DrawPage(sb, forward ? 2 * spread : 2 * spread + 1, forward ? 0 : 1, turn * 2f - 1f, false); }
        }
        side = -1;
        fold = 1f;
        Tex(sb, new Rectangle(1310, 0, 120, 900), 610, 45, 80, 600, Color.White);
    }

    void DrawPage(SpriteBatch sb, int index, int onSide, float k, bool clickable)
    {
        side = onSide;
        fold = Math.Max(k, 0.01f);
        float light = 0.7f + 0.3f * k;
        Tex(sb, new Rectangle(index * 3 % 4 * 900, 1100, 900, 900), 0, 0, 600, 600, new Color(book.Paper.ToVector3() * light),
            index / 4 % 2 == 1 ? SpriteEffects.FlipVertically : SpriteEffects.None);
        // The curl: the sheet darkens as it bends down into the rings.
        Tex(sb, new Rectangle(1440, 400, 400, 16), 0, 0, 600, 600, Color.White, onSide == 1 ? SpriteEffects.None : SpriteEffects.FlipHorizontally);
        if (index >= pages.Count) { return; }

        var f = screen!;
        Page page = pages[index];
        if (index > 0)
        {
            Write(sb, f.Head, 13, page.Chapter, At(Left, 18), Print * 0.85f);
            Stroke(sb, Left, 38, 600 - Left, 38, Print * 0.7f, 1.5f);
            string number = $"p. {index}";
            Write(sb, f.Head, 13, number, At(onSide == 0 ? Left : 600 - Left - Measure(layout!.Head, 13, number), 568), Print);
        }
        foreach (var (line, y) in page.Lines)
        {
            string[] more = line.Extra.Split('\n');
            switch (line.Kind)
            {
                case "title": Write(sb, f.Head, 40, line.Text, At(Left, y), Print); break;
                case "subtitle": Write(sb, f.Head, 16, line.Text, At(Left, y + 6), Red); break;
                case "chapter":
                    Write(sb, f.Head, 30, line.Text, At(Left, y), Red);
                    Stroke(sb, Left, y + 44, 600 - Left, y + 44, Print * 0.9f, 2.5f);
                    break;
                case "head": Write(sb, f.Head, 20, line.Text, At(Left, y + 8), Print); break;
                case "text": Write(sb, f.Body, 15, line.Text, At(Left, y), Print); break;
                case "indent": Write(sb, f.Body, 15, line.Text, At(Left + 26, y), Print); break;
                case "bullet":
                    Write(sb, f.Body, 15, "-", At(Left + 8, y), Print);
                    Write(sb, f.Body, 15, line.Text, At(Left + 26, y), Print);
                    break;
                case "step":
                    Write(sb, f.Bold, 15, line.Extra, At(Left, y), Print);
                    Write(sb, f.Body, 15, line.Text, At(Left + 26, y), Print);
                    break;
                case "box":
                    Rect(sb, Left + 2, y + 2, Left + 16, y + 16, Print * 0.9f);
                    if (line.Extra == "x")
                    {
                        Stroke(sb, Left + 4, y + 9, Left + 9, y + 16, Biro, 2.5f);
                        Stroke(sb, Left + 9, y + 16, Left + 22, y - 3, Biro, 2.5f);
                    }
                    Write(sb, f.Body, 15, line.Text, At(Left + 26, y), Print);
                    break;
                case "warn":
                    Rect(sb, Left, y + 3, 600 - Left, y + line.Height - 5, Red, thickness: 2.2f);
                    string[] warn = line.Text.Split('\n');
                    for (int i = 0; i < warn.Length; i++) { Write(sb, f.Bold, 15, warn[i], At(Left + 12, y + 10 + i * 19), Red); }
                    break;
                case "pen":
                    string[] note = line.Text.Split('\n');
                    float angle = ((index * 3 + (int)y) % 5 - 2) * 0.012f, nx = line.Extra == "circle" ? 46 : 30, ny = line.Extra == "circle" ? 10 : 0;
                    Color ink = line.Extra switch { "pencil" => Pencil, "circle" => Red, _ => Biro };
                    for (int i = 0; i < note.Length; i++) { Write(sb, f.Pen, 20, note[i], At(Left + nx + i * 4, y + ny + i * 22), ink, angle); }
                    if (line.Extra == "circle")
                    {
                        // A loop drawn in one go: a little wider than the words, and it overshoots where it closes.
                        float cx = Left + nx + note.Max(l => Measure(layout!.Pen, 20, l)) / 2, cy = y + line.Height / 2 - 2;
                        float rx = (cx - Left - nx) + 26, ry = line.Height / 2 + 2;
                        Vector2 Ring(float t) => new(cx + MathF.Cos(t) * rx * (1 + 0.04f * MathF.Sin(t * 3)), cy + MathF.Sin(t) * ry);
                        for (int seg = 0; seg < 30; seg++)
                        {
                            Vector2 a0 = Ring(-2.6f + seg * 0.23f), a1 = Ring(-2.6f + (seg + 1) * 0.23f);
                            Stroke(sb, a0.X, a0.Y, a1.X, a1.Y, Red, 2f);
                        }
                    }
                    if (line.Extra == "arrow")
                    {
                        Stroke(sb, Left + 24, y + 10, Left + 8, y - 8, Biro, 2f);
                        Stroke(sb, Left + 8, y - 8, Left + 16, y - 7, Biro, 2f);
                        Stroke(sb, Left + 8, y - 8, Left + 9, y, Biro, 2f);
                    }
                    break;
                case "hi":
                    // A highlighter stroke: a little ragged at the ends, and the letters show through it.
                    float hw = Measure(layout!.Body, 15, line.Text) + 6;
                    Color marker = line.Extra == "pink" ? new Color(0xF2, 0x6A, 0xA8) * 0.42f : new Color(0xF4, 0xE2, 0x30) * 0.5f;
                    Rect(sb, Left - 3 + (int)y % 3, y + 2, Left - 3 + hw, y + 18, marker, filled: true);
                    Write(sb, f.Body, 15, line.Text, At(Left, y), Print);
                    break;
                case "under":
                    float uw = Measure(layout!.Body, 15, line.Text);
                    Write(sb, f.Body, 15, line.Text, At(Left, y), Print);
                    Stroke(sb, Left, y + 18, Left + uw * 0.55f, y + 18.6f, Biro, 1.6f);
                    Stroke(sb, Left + uw * 0.5f, y + 18.6f, Left + uw + 4, y + 17.4f, Biro, 1.6f);
                    break;
                case "cmd":
                    Rect(sb, Left, y, Left + 205, y + 19, Print * 0.08f, filled: true);
                    Write(sb, f.Bold, 15, line.Text, At(Left + 4, y), Print);
                    for (int i = 0; i < more.Length; i++) { Write(sb, f.Body, 15, more[i], At(Left + 215, y + i * 19), Print); }
                    break;
                case "tile":
                    Color fill = line.More switch { "Red" => new Color(0xC8, 0x30, 0x22), "Amber" => new Color(0xE0, 0x98, 0x20), _ => new Color(0xE4, 0xE2, 0xD8) };
                    Rect(sb, Left, y + 2, Left + 150, y + 24, fill, filled: true);
                    Rect(sb, Left, y + 2, Left + 150, y + 24, Print, thickness: 1.5f);
                    Write(sb, f.Bold, 12, line.Text, At(Left + 75 - Measure(layout!.Bold, 12, line.Text) / 2, y + 6), line.More == "Red" ? Color.White : Print);
                    for (int i = 0; i < more.Length; i++) { Write(sb, f.Body, 15, more[i], At(Left + 162, y + 3 + i * 19), Print); }
                    break;
                case "item":
                    Rect(sb, Left, y + 2, Left + 56, y + 58, Print * 0.6f);
                    if (ItemPrefab.Prefabs.TryGet(line.Text.ToIdentifier(), out ItemPrefab? prefab) && (prefab.InventoryIcon ?? prefab.Sprite) is Sprite icon)
                    {
                        float s = 50f / Math.Max(icon.SourceRect.Width, icon.SourceRect.Height) * scale;
                        icon.Draw(sb, At(Left + 28, y + 30), Color.White, icon.size / 2, 0f, new Vector2(s * fold, s));
                    }
                    for (int i = 0; i < more.Length; i++) { Write(sb, f.Body, 15, more[i], At(Left + 66, y + 2 + i * 19), Print); }
                    break;
                case "term":
                    Write(sb, f.Bold, 15, line.Text, At(Left, y), Red);
                    break;
                case "doodle":
                    int cell = Array.IndexOf(Doodles, line.Text), cells = Doodles.Count(n => n == line.Text);
                    if (doodles == null || cell < 0) { break; }
                    float dx = float.TryParse(line.Extra, out float shift) ? shift : 0, tilt = ((index * 7 + (int)y) % 5 - 2) * 0.02f;
                    float dy = float.TryParse(line.More, out float down) ? down : 0;
                    sb.Draw(doodles, At(Left + dx, y + dy), new Rectangle(cell * 400, 0, cells * 400, 300), Color.White, tilt, Vector2.Zero,
                        new Vector2(scale * fold, scale) * 200f / 300, SpriteEffects.None, 0f);
                    break;
                case "toc" or "link":
                    float units = line.Kind == "toc" ? 20 : 15;
                    var font = line.Kind == "toc" ? f.Head : f.Body;
                    Vector2 a = At(Left - 4, y - 2), b = At(600 - Left + 4, y + line.Height - 2);
                    if (clickable && int.TryParse(line.Extra, out int target) && Link(new Rectangle(a.ToPoint(), (b - a).ToPoint()), target))
                    {
                        Rect(sb, Left - 4, y - 2, 600 - Left + 4, y + line.Height - 2, new Color(0xE8, 0xC8, 0x40) * 0.35f, filled: true);
                    }
                    float numberX = 600 - Left - Measure(line.Kind == "toc" ? layout!.Head : layout!.Body, units, line.Extra);
                    Write(sb, font, units, line.Text, At(Left, y), Print);
                    // Dot leaders from the name to the page number, like a printed contents page.
                    float dotsFrom = Left + Measure(line.Kind == "toc" ? layout!.Head : layout!.Body, units, line.Text) + 8;
                    for (float x = dotsFrom; x < numberX - 8; x += 9) { Rect(sb, x, y + units - 2, x + 1.6f, y + units - 0.4f, Print * 0.5f, filled: true); }
                    Write(sb, font, units, line.Extra, At(numberX, y), Print);
                    break;
            }
        }
        if (index % 5 == 3) { Tex(sb, new Rectangle(2080, 0, 300, 300), 330 - index % 3 * 120, 290 + index % 2 * 110, 200, 200, Color.White); }
        if (index % 7 == 5) { Tex(sb, new Rectangle(2390, 0, 300, 300), 50 + index % 4 * 90, 70, 230, 230, Color.White); }
        if (page.Sticky != "")
        {
            float sx = onSide == 1 ? 480 : -10, sy = 410, tilt = onSide == 1 ? 0.06f : -0.05f;
            Tex(sb, new Rectangle(page.StickyColour == "pink" ? 1800 : 1520, 0, 270, 270), sx, sy, 130, 130, Color.White, angle: tilt);
            Vector2 corner = At(sx, sy);
            string[] lines = page.Sticky.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                Vector2 at = corner + Vector2.Transform(new Vector2(10 * fold, 22 + i * 21) * scale, Matrix.CreateRotationZ(tilt));
                Write(sb, f.Pen, 18, lines[i], at, new Color(0x1A, 0x1A, 0x40), tilt);
            }
        }
    }
}

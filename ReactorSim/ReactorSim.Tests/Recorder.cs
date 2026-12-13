using System.Globalization;
using System.Text;

namespace ReactorSim.Tests;

// Runs a plant, keeps two samples per second of the chosen gauges and notes trips,
// then writes the run as CSV (the table view) and as an SVG with one panel per measure.
class Recorder(Plant plant, params (string Name, string Unit, Func<Plant, double> Value)[] columns)
{
    public readonly Plant Plant = plant;
    readonly List<double[]> rows = [];
    readonly List<(double Time, string Text)> events = [];
    public IReadOnlyList<(double Time, string Text)> Events => events;
    bool reactorTripped = plant.ReactorTripped, turbineTripped = plant.TurbineTripped;

    public void Run(double seconds, Action<Plant>? before = null)
    {
        int steps = (int)Math.Round(seconds / Plant.Dt);
        for (int i = 0; i < steps; i++)
        {
            before?.Invoke(Plant);
            Plant.Step();
            if (Plant.ReactorTripped && !reactorTripped) { events.Add((Plant.Time, "reactor trip: " + Plant.TripCause)); }
            else if (Plant.TurbineTripped && !turbineTripped) { events.Add((Plant.Time, "turbine trip: " + Plant.TripCause)); }
            reactorTripped = Plant.ReactorTripped;
            turbineTripped = Plant.TurbineTripped;
            if (Math.Round(Plant.Time / Plant.Dt) % 10 == 0) { rows.Add([Plant.Time, .. columns.Select(c => c.Value(Plant))]); }
        }
    }

    public void Mark(string text) => events.Add((Plant.Time, text));

    public IEnumerable<(double Time, double Value)> Series(string name)
    {
        int i = Array.FindIndex(columns, c => c.Name == name) + 1;
        return rows.Select(r => (r[0], r[i]));
    }

    public double Max(string name) => Series(name).Max(s => s.Value);
    public double Min(string name) => Series(name).Min(s => s.Value);

    public void Save(string dir, string file, string title, params string[][] panels)
    {
        var csv = new StringBuilder("time_s," + string.Join(",", columns.Select(c => $"{c.Name} ({c.Unit})")) + "\n");
        foreach (var row in rows) { csv.AppendLine(string.Join(",", row.Select(v => v.ToString("0.#####", CultureInfo.InvariantCulture)))); }
        File.WriteAllText(Path.Combine(dir, file + ".csv"), csv.ToString());
        File.WriteAllText(Path.Combine(dir, file + ".svg"), Chart(title, panels));
    }

    // Light and dark steps of the first three categorical slots: the most a panel ever shows.
    static readonly string[] Light = ["#257de0", "#f47230", "#00b894"], Dark = ["#338ced", "#e76624", "#00a888"];
    const int Width = 960, PanelHeight = 170, Left = 70, Right = 170, Top = 80, Gap = 40;

    string Chart(string title, string[][] panels)
    {
        static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        double t0 = rows[0][0], t1 = rows[^1][0];
        bool minutes = t1 - t0 > 600;
        double X(double t) => Left + (t - t0) / (t1 - t0) * (Width - Left - Right);
        int height = Top + panels.Length * (PanelHeight + Gap) + 10;

        var svg = new StringBuilder();
        svg.Append($"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {Width} {height}" width="{Width}" height="{height}" font-family="system-ui, sans-serif" font-size="12">
            <style>
              svg {"{"} --surface:#ffffff; --text:#191919; --muted:#666666; --grid:#e6e6e6; --axis:#b3b3b3; {string.Join(" ", Light.Select((c, i) => $"--s{i}:{c};"))} {"}"}
              @media (prefers-color-scheme: dark) {"{"} svg {"{"} --surface:#191919; --text:#efefef; --muted:#9c9c9c; --grid:#2e2e2e; --axis:#555555; {string.Join(" ", Dark.Select((c, i) => $"--s{i}:{c};"))} {"}"} {"}"}
              text {"{"} fill: var(--text); {"}"} .muted {"{"} fill: var(--muted); {"}"}
              .grid {"{"} stroke: var(--grid); {"}"} .axis {"{"} stroke: var(--axis); {"}"}
              .event {"{"} stroke: var(--muted); stroke-dasharray: 4 4; {"}"}
              .line {"{"} fill: none; stroke-width: 2; stroke-linejoin: round; {"}"}
              #cross {"{"} stroke: var(--muted); pointer-events: none; {"}"}
              #tip rect {"{"} fill: var(--surface); stroke: var(--axis); {"}"}
            </style>
            <rect width="100%" height="100%" fill="var(--surface)"/>
            <text x="{Left}" y="24" font-size="16" font-weight="600">{title}</text>
            <text x="{Left}" y="42" class="muted">time in {(minutes ? "minutes" : "seconds")}; dashed lines mark events. Hover for values. The numbers are in the .csv of the same name.</text>

            """);

        for (int p = 0; p < panels.Length; p++)
        {
            int top = Top + p * (PanelHeight + Gap), bottom = top + PanelHeight;
            var cols = panels[p].Select(n => (Index: Array.FindIndex(columns, c => c.Name == n) + 1, Column: columns.First(c => c.Name == n))).ToArray();
            double lo = cols.Min(c => rows.Min(r => r[c.Index])), hi = cols.Max(c => rows.Max(r => r[c.Index]));
            if (hi - lo < 1e-6) { lo -= 0.5; hi += 0.5; }
            double step = NiceStep((hi - lo) / 4);
            lo = Math.Floor(lo / step) * step;
            hi = Math.Ceiling(hi / step) * step;
            double Y(double v) => bottom - (v - lo) / (hi - lo) * PanelHeight;

            string unit = cols[0].Column.Unit == "" ? "" : $" ({cols[0].Column.Unit})";
            svg.Append($"<text x=\"{Left}\" y=\"{top - 12}\" font-weight=\"600\">{string.Join(", ", cols.Select(c => c.Column.Name))}{unit}</text>\n");
            for (double v = lo; v <= hi + step / 2; v += step)
            {
                svg.Append($"<line class=\"grid\" x1=\"{Left}\" x2=\"{Width - Right}\" y1=\"{F(Y(v))}\" y2=\"{F(Y(v))}\"/>");
                svg.Append($"<text class=\"muted\" x=\"{Left - 6}\" y=\"{F(Y(v) + 4)}\" text-anchor=\"end\">{Tick(v, step)}</text>\n");
            }
            double span = minutes ? (t1 - t0) / 60 : t1 - t0, xStep = NiceStep(span / 6);
            for (double k = 0; k <= span + 1e-9; k += xStep)
            {
                svg.Append($"<text class=\"muted\" x=\"{F(X(t0 + (minutes ? k * 60 : k)))}\" y=\"{bottom + 16}\" text-anchor=\"middle\">{F(k)}</text>");
            }
            svg.Append($"<line class=\"axis\" x1=\"{Left}\" x2=\"{Width - Right}\" y1=\"{bottom}\" y2=\"{bottom}\"/>\n");
            foreach (var (time, _) in events) { svg.Append($"<line class=\"event\" x1=\"{F(X(time))}\" x2=\"{F(X(time))}\" y1=\"{top}\" y2=\"{bottom}\"/>"); }

            // End labels in text ink with a colour key beside them, pushed at least 15 px apart.
            var labels = cols.Select((c, s) => (Series: s, Y: Y(rows[^1][c.Index]) + 4)).OrderBy(l => l.Y).ToArray();
            for (int i = 1; i < labels.Length; i++) { labels[i].Y = Math.Max(labels[i].Y, labels[i - 1].Y + 15); }
            foreach (var (s, y) in labels)
            {
                string points = string.Join(" ", rows.Select(r => $"{F(X(r[0]))},{F(Y(r[cols[s].Index]))}"));
                svg.Append($"<polyline class=\"line\" stroke=\"var(--s{s})\" points=\"{points}\"/>\n");
                svg.Append($"<line x1=\"{Width - Right + 6}\" x2=\"{Width - Right + 18}\" y1=\"{F(y - 4)}\" y2=\"{F(y - 4)}\" stroke=\"var(--s{s})\" stroke-width=\"3\"/>");
                svg.Append($"<text x=\"{Width - Right + 22}\" y=\"{F(y)}\">{cols[s].Column.Name} {Tick(rows[^1][cols[s].Index], step / 10)}</text>\n");
            }
        }
        for (int i = 0; i < events.Count; i++)
        {
            var (time, text) = events[i];
            bool flip = X(time) > Width - Right - 220;
            svg.Append($"<text class=\"muted\" x=\"{F(X(time) + (flip ? -4 : 4))}\" y=\"{Top + 12 + 13 * i}\" font-size=\"11\" text-anchor=\"{(flip ? "end" : "start")}\">{text}</text>\n");
        }

        // Hover: a crosshair and a readout of every column at that moment.
        string data = string.Join(",", rows.Select(r => "[" + string.Join(",", r.Select(v => v.ToString("0.###", CultureInfo.InvariantCulture))) + "]"));
        string names = string.Join(",", columns.Select(c => $"\"{c.Name} ({c.Unit})\""));
        svg.Append($"""
            <line id="cross" x1="0" x2="0" y1="{Top}" y2="{height - 10}" visibility="hidden"/>
            <g id="tip" visibility="hidden"><rect rx="4"/><text></text></g>
            <rect x="{Left}" y="{Top}" width="{Width - Left - Right}" height="{height - Top}" fill="transparent" id="hit"/>
            <script><![CDATA[
            const rows=[{data}], names=[{names}], t0={F(t0)}, t1={F(t1)}, L={Left}, W={Width - Left - Right};
            const hit=document.getElementById('hit'), cross=document.getElementById('cross'), tip=document.getElementById('tip');
            const box=tip.querySelector('rect'), txt=tip.querySelector('text');
            hit.addEventListener('mousemove', e => {"{"}
              const pt=new DOMPoint(e.clientX,e.clientY).matrixTransform(hit.getScreenCTM().inverse());
              const t=t0+(pt.x-L)/W*(t1-t0); let r=rows[0];
              for (const row of rows) {"{"} if (Math.abs(row[0]-t) < Math.abs(r[0]-t)) r=row; {"}"}
              const x=L+(r[0]-t0)/(t1-t0)*W; cross.setAttribute('x1',x); cross.setAttribute('x2',x); cross.setAttribute('visibility','visible');
              txt.innerHTML=''; const lines=['t = '+r[0]+' s', ...names.map((n,i)=>n+': '+r[i+1])];
              lines.forEach((l,i)=>{"{"} const s=document.createElementNS('http://www.w3.org/2000/svg','tspan'); s.setAttribute('x',0); s.setAttribute('dy',i?15:0); s.textContent=l; txt.appendChild(s); {"}"});
              const b=txt.getBBox(); box.setAttribute('x',b.x-6); box.setAttribute('y',b.y-4); box.setAttribute('width',b.width+12); box.setAttribute('height',b.height+8);
              tip.setAttribute('transform','translate('+(x+12 > L+W-b.width-20 ? x-b.width-20 : x+12)+','+(pt.y+16)+')'); tip.setAttribute('visibility','visible');
            {"}"});
            hit.addEventListener('mouseleave', () => {"{"} cross.setAttribute('visibility','hidden'); tip.setAttribute('visibility','hidden'); {"}"});
            ]]></script>
            </svg>
            """);
        return svg.ToString();
    }

    static double NiceStep(double raw)
    {
        double power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        return new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * power).First(s => s >= raw);
    }

    static string Tick(double v, double step) =>
        v.ToString(step >= 1 ? "0" : step >= 0.1 ? "0.#" : step >= 0.01 ? "0.##" : "0.####", CultureInfo.InvariantCulture);
}

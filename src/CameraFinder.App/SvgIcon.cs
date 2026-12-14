using System.Drawing.Drawing2D;
using System.Globalization;

namespace CameraFinder.App;

/// <summary>
/// The app's line icons: SVG path data on a 24×24 grid, stroked with round caps and joins (the design's icon set),
/// drawn with GDI+ at any size. Supports M L H V C S A Z, absolute and relative.
/// </summary>
internal static class SvgIcon
{
    /// <summary>The icons by name (24×24, stroke).</summary>
    public static readonly Dictionary<string, string> Paths = new()
    {
        ["dashboard"] = "M3 3h7v9H3zM14 3h7v5h-7zM14 12h7v9h-7zM3 16h7v5H3z",
        ["devices"] = "M3 5h18v11H3zM8 20h8M12 16v4",
        ["cameras"] = "M3 7h12v10H3zM15 10.5l6-3.5v10l-6-3.5",
        ["recorders"] = "M3 5h18v6H3zM3 13h18v6H3zM7 8h.01M7 16h.01M12 8h5M12 16h5",
        ["network"] = "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4",
        ["problems"] = "M12 3l10 18H2zM12 10v5M12 18h.01",
        ["security"] = "M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6zM9 12l2 2 4-4",
        ["shield"] = "M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z",
        ["bulk"] = "M3 7l9-4 9 4-9 4zM3 12l9 4 9-4M3 17l9 4 9-4",
        ["wizard"] = "M4 20L15 9M13 4v3M20 11h-3M18 6l-1.5 1.5M9 6L7.5 4.5",
        ["reports"] = "M6 3h9l4 4v14H6zM14 3v5h5M9 13h7M9 17h5",
        ["sites"] = "M4 21V6l8-3 8 3v15M9 21v-5h6v5M8 9h.01M12 9h.01M16 9h.01M8 12.5h.01M12 12.5h.01M16 12.5h.01",
        ["building"] = "M4 21V6l8-3 8 3v15M9 21v-5h6v5",
        ["settings"] = "M4 6h9M17 6h3M4 12h3M11 12h9M4 18h11M19 18h1M15 4v4M9 10v4M17 16v4",
        ["activity"] = "M3 12h4l3-8 4 16 3-8h4",
        ["web"] = "M3 12a9 9 0 1 0 18 0a9 9 0 1 0-18 0M3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18",
        ["search"] = "M4 11a7 7 0 1 0 14 0a7 7 0 1 0-14 0M20 20l-3.5-3.5",
        ["refresh"] = "M20 12a8 8 0 1 1-2.3-5.6M20 4v5h-5",
        ["bell"] = "M6 16V11a6 6 0 0 1 12 0v5l2 2H4zM10 21h4",
        ["chevron"] = "M6 9l6 6 6-6",
        ["plus"] = "M12 5v14M5 12h14",
        ["filter"] = "M4 5h16l-6 8v6l-4-2v-4z",
        ["columns"] = "M4 5h16M4 12h16M4 19h16M9 3v4M15 10v4M9 17v4",
        ["download"] = "M12 4v11M7 10l5 5 5-5M5 20h14",
        ["play"] = "M7 5l12 7-12 7z",
        ["external"] = "M14 4h6v6M20 4l-9 9M18 14v6H4V6h6",
        ["camera"] = "M2 8l14-3 3 6-14 3zM6 13l1 4h4M19 11l3-1M11 17v3h-4",
        ["snapshot"] = "M4 8h3l2-3h6l2 3h3v11H4zM12 16a3 3 0 1 0 0-6a3 3 0 1 0 0 6z",
        ["fullscreen"] = "M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5",
        ["help"] = "M3 12a9 9 0 1 0 18 0a9 9 0 1 0-18 0M9.5 9.5a2.5 2.5 0 1 1 3.5 2.3c-.6.3-1 .9-1 1.6M12 17h.01",
        ["ethernet"] = "M5 9h14v8H5zM8 9V6h8v3M8 13h.01M12 13h.01M16 13h.01",
        ["info"] = "M3 12a9 9 0 1 0 18 0a9 9 0 1 0-18 0M12 11v6M12 7.5h.01",
        ["check"] = "M5 12l5 5 9-10",
        ["checkCircle"] = "M3 12a9 9 0 1 0 18 0a9 9 0 1 0-18 0M8 12l3 3 5-6",
        ["cross"] = "M6 6l12 12M18 6L6 18",
        ["warning"] = "M12 3l10 18H2zM12 10v5M12 18h.01",
        ["back"] = "M19 12H5M11 6l-6 6 6 6",
        ["next"] = "M5 12h14M13 6l6 6-6 6",
        ["conflict"] = "M4 7h6v6H4zM14 11h6v6h-6zM10 10h4M7 13v4h7",
        ["lock"] = "M6 11h12v9H6zM9 11V8a3 3 0 0 1 6 0v3",
        ["pause"] = "M8 5v14M16 5v14",
        ["record"] = "M6 12a6 6 0 1 0 12 0a6 6 0 1 0-12 0",
        ["more"] = "M5 12h.01M12 12h.01M19 12h.01",
        ["upload"] = "M12 20V9M7 14l5-5 5 5M5 4h14",
    };

    /// <summary>Draws an icon by name (or raw path data) in a box, as a 24×24 grid scaled to fit.</summary>
    public static void Draw(Graphics g, string nameOrPath, RectangleF box, Color color, float stroke = 1.8f)
    {
        string d = Paths.TryGetValue(nameOrPath, out var p) ? p : nameOrPath;
        using var path = Parse(d);
        float scale = Math.Min(box.Width, box.Height) / 24f;
        using var m = new Matrix();
        m.Translate(box.X + (box.Width - 24 * scale) / 2, box.Y + (box.Height - 24 * scale) / 2);
        m.Scale(scale, scale);
        path.Transform(m);
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, stroke * Math.Max(0.75f, scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPath(pen, path);
        g.SmoothingMode = old;
    }

    /// <summary>An icon as a picture (for buttons and menus).</summary>
    public static Bitmap Bitmap(string name, int size, Color color, float stroke = 1.8f)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        Draw(g, name, new RectangleF(0, 0, size, size), color, stroke);
        return bmp;
    }

    private static GraphicsPath Parse(string d)
    {
        var path = new GraphicsPath();
        var t = new Tokens(d);
        float x = 0, y = 0, sx = 0, sy = 0, cx = 0, cy = 0; // current, subpath start, last control point
        char cmd = 'M', last = ' ';
        while (t.More)
        {
            if (t.IsCommand) cmd = t.Command();
            bool rel = char.IsLower(cmd);
            switch (char.ToUpperInvariant(cmd))
            {
                case 'M':
                {
                    float nx = t.Num(), ny = t.Num();
                    if (rel) { nx += x; ny += y; }
                    path.StartFigure();
                    x = sx = nx; y = sy = ny;
                    cmd = rel ? 'l' : 'L'; // further pairs are line-tos
                    break;
                }
                case 'L':
                {
                    float nx = t.Num(), ny = t.Num();
                    if (rel) { nx += x; ny += y; }
                    Line(path, x, y, nx, ny);
                    x = nx; y = ny;
                    break;
                }
                case 'H': { float nx = t.Num(); if (rel) nx += x; Line(path, x, y, nx, y); x = nx; break; }
                case 'V': { float ny = t.Num(); if (rel) ny += y; Line(path, x, y, x, ny); y = ny; break; }
                case 'C':
                {
                    float x1 = t.Num(), y1 = t.Num(), x2 = t.Num(), y2 = t.Num(), nx = t.Num(), ny = t.Num();
                    if (rel) { x1 += x; y1 += y; x2 += x; y2 += y; nx += x; ny += y; }
                    path.AddBezier(x, y, x1, y1, x2, y2, nx, ny);
                    cx = x2; cy = y2; x = nx; y = ny;
                    break;
                }
                case 'S':
                {
                    float x2 = t.Num(), y2 = t.Num(), nx = t.Num(), ny = t.Num();
                    if (rel) { x2 += x; y2 += y; nx += x; ny += y; }
                    float x1 = char.ToUpperInvariant(last) is 'C' or 'S' ? 2 * x - cx : x, y1 = char.ToUpperInvariant(last) is 'C' or 'S' ? 2 * y - cy : y;
                    path.AddBezier(x, y, x1, y1, x2, y2, nx, ny);
                    cx = x2; cy = y2; x = nx; y = ny;
                    break;
                }
                case 'A':
                {
                    float rx = t.Num(), ry = t.Num(), rot = t.Num();
                    bool large = t.Flag(), sweep = t.Flag();
                    float nx = t.Num(), ny = t.Num();
                    if (rel) { nx += x; ny += y; }
                    Arc(path, x, y, rx, ry, rot, large, sweep, nx, ny);
                    x = nx; y = ny;
                    break;
                }
                case 'Z':
                    path.CloseFigure();
                    x = sx; y = sy;
                    if (t.More && !t.IsCommand) return path; // numbers after Z: not valid path data
                    break;
                default:
                    return path; // unknown command: draw what we have
            }
            last = cmd;
        }
        return path;
    }

    /// <summary>A line; a zero-length one (the design's "h.01" dots) still draws as a round dot.</summary>
    private static void Line(GraphicsPath p, float x1, float y1, float x2, float y2)
    {
        if (Math.Abs(x2 - x1) < 0.05f && Math.Abs(y2 - y1) < 0.05f) { p.StartFigure(); p.AddLine(x1 - 0.02f, y1, x1 + 0.02f, y1); p.StartFigure(); return; }
        p.AddLine(x1, y1, x2, y2);
    }

    /// <summary>An SVG elliptical arc, as Bézier curves (endpoint to centre parameterisation, SVG spec F.6.5).</summary>
    private static void Arc(GraphicsPath p, float x1, float y1, float rx, float ry, float rotDeg, bool large, bool sweep, float x2, float y2)
    {
        if (rx == 0 || ry == 0) { p.AddLine(x1, y1, x2, y2); return; }
        double phi = rotDeg * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (x1 - x2) / 2.0, dy = (y1 - y2) / 2.0;
        double x1p = cos * dx + sin * dy, y1p = -sin * dx + cos * dy;
        double rxs = Math.Abs(rx), rys = Math.Abs(ry);
        double lambda = x1p * x1p / (rxs * rxs) + y1p * y1p / (rys * rys);
        if (lambda > 1) { rxs *= Math.Sqrt(lambda); rys *= Math.Sqrt(lambda); }
        double num = rxs * rxs * rys * rys - rxs * rxs * y1p * y1p - rys * rys * x1p * x1p;
        double den = rxs * rxs * y1p * y1p + rys * rys * x1p * x1p;
        double coef = (large == sweep ? -1 : 1) * Math.Sqrt(Math.Max(0, num / den));
        double cxp = coef * rxs * y1p / rys, cyp = -coef * rys * x1p / rxs;
        double cxx = cos * cxp - sin * cyp + (x1 + x2) / 2.0, cyy = sin * cxp + cos * cyp + (y1 + y2) / 2.0;
        double Angle(double ux, double uy, double vx, double vy)
        {
            double a = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
            return a;
        }
        double t1 = Angle(1, 0, (x1p - cxp) / rxs, (y1p - cyp) / rys);
        double dt = Angle((x1p - cxp) / rxs, (y1p - cyp) / rys, (-x1p - cxp) / rxs, (-y1p - cyp) / rys);
        if (!sweep && dt > 0) dt -= 2 * Math.PI;
        else if (sweep && dt < 0) dt += 2 * Math.PI;
        int segs = (int)Math.Ceiling(Math.Abs(dt) / (Math.PI / 2));
        double step = dt / segs;
        double k = 4.0 / 3 * Math.Tan(step / 4);
        double px = x1, py = y1;
        for (int i = 0; i < segs; i++)
        {
            double a1 = t1 + i * step, a2 = a1 + step;
            double c1x = Math.Cos(a1) - k * Math.Sin(a1), c1y = Math.Sin(a1) + k * Math.Cos(a1);
            double c2x = Math.Cos(a2) + k * Math.Sin(a2), c2y = Math.Sin(a2) - k * Math.Cos(a2);
            (double X, double Y) Map(double ux, double uy) => (cos * rxs * ux - sin * rys * uy + cxx, sin * rxs * ux + cos * rys * uy + cyy);
            var (q1x, q1y) = Map(c1x, c1y);
            var (q2x, q2y) = Map(c2x, c2y);
            var (ex, ey) = Map(Math.Cos(a2), Math.Sin(a2));
            p.AddBezier((float)px, (float)py, (float)q1x, (float)q1y, (float)q2x, (float)q2y, (float)ex, (float)ey);
            px = ex; py = ey;
        }
    }

    /// <summary>Reads SVG path data: commands, numbers (with "-" and "." starting a new number), and arc flags.</summary>
    private sealed class Tokens(string s)
    {
        private int _i;

        private void Skip() { while (_i < s.Length && (s[_i] is ' ' or ',' or '\n' or '\t' or '\r')) _i++; }
        public bool More { get { Skip(); return _i < s.Length; } }
        public bool IsCommand { get { Skip(); return _i < s.Length && char.IsLetter(s[_i]) && s[_i] is not ('e' or 'E'); } }
        public char Command() { Skip(); return s[_i++]; }

        public bool Flag()
        {
            Skip();
            return _i < s.Length && s[_i++] == '1';
        }

        public float Num()
        {
            Skip();
            int start = _i;
            if (_i < s.Length && (s[_i] is '-' or '+')) _i++;
            bool dot = false;
            while (_i < s.Length)
            {
                char c = s[_i];
                if (char.IsDigit(c)) { _i++; continue; }
                if (c == '.' && !dot) { dot = true; _i++; continue; }
                if ((c is 'e' or 'E') && _i + 1 < s.Length && (char.IsDigit(s[_i + 1]) || s[_i + 1] == '-')) { _i += 2; continue; }
                break;
            }
            if (start == _i) { _i++; return 0; } // not a number: skip the character rather than loop
            return float.Parse(s.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}

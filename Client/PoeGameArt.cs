using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>
/// The game's own UI art, read from the player's client at runtime (nothing is shipped with the mod).
/// Sprite rectangles come from the client's <c>Art/UIImages1.txt</c>; when the sheets are missing or
/// invalidated the panel retries loading and falls back to its hand-drawn bronze buttons.
/// </summary>
sealed class PoeGameArt
{
    readonly record struct Sprite(int Sheet, int X, int Y, int W, int H);

    static Sprite SpriteFor(string name) => name switch
    {
        "ButtonGenericNormalLeft" => new(3, 499, 640, 32, 58),
        "ButtonGenericNormalMiddle" => new(3, 432, 641, 32, 58),
        "ButtonGenericNormalRight" => new(3, 326, 652, 31, 58),
        "ButtonGenericHoverLeft" => new(1, 925, 1060, 32, 58),
        "ButtonGenericHoverMiddle" => new(3, 8, 642, 32, 58),
        "ButtonGenericHoverRight" => new(3, 113, 642, 31, 58),
        "ButtonGenericPressedLeft" => new(3, 823, 625, 32, 58),
        "ButtonGenericPressedMiddle" => new(3, 375, 641, 32, 58),
        "ButtonGenericPressedRight" => new(3, 748, 666, 31, 58),
        "CheckBoxChecked" => new(3, 351, 400, 60, 60),
        "CheckBoxUnchecked" => new(3, 558, 400, 60, 60),
        "FourDropPanel" => new(1, 529, 1973, 32, 32),
        _ => throw new KeyNotFoundException($"unknown game UI sprite: {name}"),
    };

    const string Sheets = "Art/Textures/Interface/2D/2DArt/UIImages/Common/";
    const int ValidateEveryFrames = 30;
    const int RetryDelayFrames = 120;

    readonly IOverlayService _overlay;
    readonly Action<string> _log;
    readonly Dictionary<int, (OverlayTextureHandle Tex, float W, float H)> _sheets = [];
    readonly HashSet<int> _warned = [];
    int _frame;
    int _retryAtFrame;

    public PoeGameArt(IOverlayService overlay, Action<string> log)
    {
        _overlay = overlay;
        _log = log;
    }

    /// <summary>True once sheet 3 is loaded; buttons and toggles use it.</summary>
    public bool Ready { get; private set; }

    /// <summary>True once sheet 1 is loaded too; it holds the hover-left button cap.</summary>
    public bool CanHover { get; private set; }

    /// <summary>Loads at most one sheet per call, retries failures and reloads invalidated handles.</summary>
    public void LoadNext()
    {
        _frame++;
        if (Ready && _frame % ValidateEveryFrames == 0 && !HandlesStillValid())
        {
            _log("game UI sheets were invalidated; reloading");
            _sheets.Clear();
            Ready = false;
            CanHover = false;
            _retryAtFrame = 0;
        }
        if (Ready && CanHover) return;
        if (_frame < _retryAtFrame) return;
        if (!_sheets.ContainsKey(3))
        {
            if (TryLoadSheet(3, "3.dds")) Ready = true;
            else _retryAtFrame = _frame + RetryDelayFrames;
            return;
        }
        if (!_sheets.ContainsKey(1))
        {
            if (TryLoadSheet(1, "1.dds")) CanHover = true;
            else _retryAtFrame = _frame + RetryDelayFrames;
        }
    }

    bool TryLoadSheet(int sheet, string file)
    {
        string path = Sheets + file;
        try
        {
            OverlayTextureHandle tex = _overlay.LoadGameTexture(path);
            if (_overlay.TryGetTextureSize(tex, out uint w, out uint h) && w > 0 && h > 0)
            {
                _sheets[sheet] = (tex, w, h);
                return true;
            }
            WarnOnce(sheet, $"game UI sheet {path} is unavailable");
        }
        catch (Exception e)
        {
            WarnOnce(sheet, $"game UI sheet {path} failed: {e.Message}");
        }
        return false;
    }

    void WarnOnce(int sheet, string message)
    {
        if (_warned.Add(sheet)) _log(message);
    }

    bool HandlesStillValid()
    {
        foreach (var entry in _sheets.Values)
        {
            if (!_overlay.TryGetTextureSize(entry.Tex, out uint w, out uint h) || w == 0 || h == 0)
                return false;
        }
        return _sheets.Count > 0;
    }

    /// <summary>Draws a sprite, or the part of it between u0..u1 and v0..v1 (0..1), into the active canvas.</summary>
    public void Draw(IOverlayDraw ui, string name, float x0, float y0, float x1, float y1,
        uint tint = 0xFFFFFFFFu, float u0 = 0f, float u1 = 1f, float v0 = 0f, float v1 = 1f)
    {
        Sprite s = SpriteFor(name);
        if (!_sheets.TryGetValue(s.Sheet, out var sheet)) return;
        // Half a texel in from the edges, so a neighbour on the sheet never bleeds in.
        float U(float u) => (s.X + 0.5f + u * (s.W - 1f)) / sheet.W;
        float V(float v) => (s.Y + 0.5f + v * (s.H - 1f)) / sheet.H;
        ui.CanvasImage(sheet.Tex, x0, y0, x1, y1, tint, U(u0), V(v0), U(u1), V(v1));
    }

    /// <summary>A three-part bar (Left, Middle, Right) scaled to the requested size, snapped to whole pixels.</summary>
    public void Bar(IOverlayDraw ui, string name, float x, float y, float w, float h,
        uint tint = 0xFFFFFFFFu)
    {
        if (!Ready || w <= 0f || h <= 0f) return;
        float x0 = MathF.Round(x), y0 = MathF.Round(y);
        float x1 = MathF.Round(x + w), y1 = MathF.Round(y + h);
        float bw = x1 - x0, bh = y1 - y0;
        if (bw < 1f || bh < 1f) return;
        float e = MathF.Min(MathF.Round(bw * 0.5f), MathF.Round(32f * bh / 58f));
        if (bw > 2f * e) Draw(ui, name + "Middle", x0 + e, y0, x1 - e, y1, tint);
        Draw(ui, name + "Left", x0, y0, x0 + e, y1, tint);
        Draw(ui, name + "Right", x1 - e, y0, x1, y1, tint);
    }

    /// <summary>A small framed chip (a three-part slice of FourDropPanel), snapped to whole pixels.</summary>
    public void Chip(IOverlayDraw ui, float x, float y, float w, float h,
        uint tint = 0xFFFFFFFFu)
    {
        if (!Ready || w <= 0f || h <= 0f) return;
        float x0 = MathF.Round(x), y0 = MathF.Round(y);
        float x1 = MathF.Round(x + w), y1 = MathF.Round(y + h);
        float bw = x1 - x0, bh = y1 - y0;
        if (bw < 1f || bh < 1f) return;
        float e = MathF.Min(MathF.Round(bw * 0.5f), 8f);
        if (bw > 2f * e) Draw(ui, "FourDropPanel", x0 + e, y0, x1 - e, y1, tint, 0.25f, 0.75f);
        Draw(ui, "FourDropPanel", x0, y0, x0 + e, y1, tint, 0f, 0.25f);
        Draw(ui, "FourDropPanel", x1 - e, y0, x1, y1, tint, 0.75f, 1f);
    }
}

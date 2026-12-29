using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>
/// The game's own UI art, read from the player's client at runtime (nothing is shipped with the mod).
/// Sprite rectangles come from the client's <c>Art/UIImages1.txt</c>; when a sheet is missing the panel
/// falls back to its hand-drawn bronze buttons.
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
        "CheckBoxUnchecked2Left" => new(3, 450, 575, 32, 58),
        "CheckBoxUnchecked2Middle" => new(3, 401, 575, 32, 58),
        "CheckBoxUnchecked2Right" => new(3, 513, 574, 32, 58),
        "CheckBoxChecked2Left" => new(3, 106, 576, 32, 58),
        "CheckBoxChecked2Middle" => new(3, 57, 576, 32, 58),
        "CheckBoxChecked2Right" => new(3, 8, 576, 32, 58),
        _ => throw new KeyNotFoundException($"unknown game UI sprite: {name}"),
    };

    const string Sheets = "Art/Textures/Interface/2D/2DArt/UIImages/Common/";

    readonly IOverlayService _overlay;
    readonly Action<string> _log;
    readonly Dictionary<int, (OverlayTextureHandle Tex, float W, float H)> _sheets = [];
    int _next;

    public PoeGameArt(IOverlayService overlay, Action<string> log)
    {
        _overlay = overlay;
        _log = log;
    }

    /// <summary>True once both UI sheets are loaded; until then the panel draws its fallback buttons.</summary>
    public bool Ready { get; private set; }

    /// <summary>Loads one sheet per call; called once per frame so the first open does not stutter.</summary>
    public void LoadNext()
    {
        if (_next >= 2) return;
        int at = _next++;
        string path = Sheets + (at == 0 ? "1.dds" : "3.dds");
        try
        {
            OverlayTextureHandle tex = _overlay.LoadGameTexture(path);
            if (_overlay.TryGetTextureSize(tex, out uint w, out uint h) && w > 0 && h > 0)
                _sheets[at == 0 ? 1 : 3] = (tex, w, h);
            else
                _log($"game UI sheet {path} is unavailable");
        }
        catch (Exception e)
        {
            _log($"game UI sheet {path} failed: {e.Message}");
        }
        if (_next >= 2) Ready = _sheets.Count == 2;
    }

    /// <summary>Draws a sprite, or the part of it between u0..u1 and v0..v1 (0..1), into the active canvas.</summary>
    public void Draw(IOverlayDraw ui, string name, float x0, float y0, float x1, float y1,
        uint tint = 0xFFFFFFFFu, float u0 = 0f, float u1 = 1f, float v0 = 0f, float v1 = 1f)
    {
        Sprite s = SpriteFor(name);
        (OverlayTextureHandle tex, float w, float h) = _sheets[s.Sheet];
        // Half a texel in from the edges, so a neighbour on the sheet never bleeds in.
        float U(float u) => (s.X + 0.5f + u * (s.W - 1f)) / w;
        float V(float v) => (s.Y + 0.5f + v * (s.H - 1f)) / h;
        ui.CanvasImage(tex, x0, y0, x1, y1, tint, U(u0), V(v0), U(u1), V(v1));
    }

    /// <summary>A three-part bar (Left, Middle, Right) scaled to the requested size.</summary>
    public void Bar(IOverlayDraw ui, string name, float x, float y, float w, float h,
        uint tint = 0xFFFFFFFFu)
    {
        if (!Ready || w <= 0f || h <= 0f) return;
        float e = MathF.Min(w / 2f, 32f * h / 58f);
        Draw(ui, name + "Middle", x + e, y, x + w - e, y + h, tint);
        Draw(ui, name + "Left", x, y, x + e, y + h, tint);
        Draw(ui, name + "Right", x + w - e, y, x + w, y + h, tint);
    }
}

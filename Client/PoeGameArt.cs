using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>
/// The game's own UI art, read from the player's client at runtime (nothing is shipped with the mod).
/// Sprite rectangles come from the client's <c>Art/UIImages1.txt</c>; on high-resolution displays the
/// 4K sheet variants are used when the client has them. Loading retries on failure and reloads handles
/// invalidated by the game's texture cache; when the sheets are missing the panel falls back to its
/// hand-drawn bronze buttons and default font.
/// </summary>
sealed class PoeGameArt
{
    readonly record struct Sprite(int Sheet, int X, int Y, int W, int H);

    static Sprite SpriteFor(string name, bool highRes)
    {
        if (highRes)
        {
            return name switch
            {
                "ButtonGenericNormalLeft" => new(13, 1970, 325, 43, 78),
                "ButtonGenericNormalMiddle" => new(13, 1978, 755, 43, 78),
                "ButtonGenericNormalRight" => new(14, 216, 81, 42, 78),
                "ButtonGenericHoverLeft" => new(13, 1970, 411, 43, 78),
                "ButtonGenericHoverMiddle" => new(13, 1978, 669, 43, 78),
                "ButtonGenericHoverRight" => new(14, 157, 81, 42, 78),
                "ButtonGenericPressedLeft" => new(13, 1970, 239, 43, 78),
                "ButtonGenericPressedMiddle" => new(13, 1978, 153, 43, 78),
                "ButtonGenericPressedRight" => new(14, 802, 0, 42, 78),
                "CheckBoxChecked" => new(13, 1505, 1940, 81, 81),
                "CheckBoxUnchecked" => new(13, 1595, 1940, 81, 81),
                "FourDropPanel" => new(1, 529, 1973, 32, 32),
                "FakeCursor" => new(1, 488, 1973, 32, 32),
                "PanelTitleBar" => new(11, 8, 687, 1310, 167),
                "PanelFrameBottom" => new(11, 0, 1583, 1265, 62),
                "Background1" => new(11, 1343, 8, 346, 346),
                "OrnateRight" => new(11, 2017, 1297, 14, 86),
                "ButtonCloseNormal" => new(14, 777, 86, 55, 55),
                "ButtonCloseHover" => new(14, 841, 86, 55, 55),
                _ => throw new KeyNotFoundException($"unknown game UI sprite: {name}"),
            };
        }
        return name switch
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
            "FakeCursor" => new(1, 488, 1973, 32, 32),
            "PanelTitleBar" => new(1, 981, 881, 970, 124),
            "PanelFrameBottom" => new(1, 946, 1185, 937, 46),
            "Background1" => new(1, 1700, 476, 256, 256),
            "OrnateRight" => new(1, 1601, 1765, 10, 64),
            "ButtonCloseNormal" => new(3, 300, 718, 41, 41),
            "ButtonCloseHover" => new(3, 629, 723, 41, 41),
            _ => throw new KeyNotFoundException($"unknown game UI sprite: {name}"),
        };
    }

    const string Sheets = "Art/Textures/Interface/2D/2DArt/UIImages/Common/";
    const int ValidateEveryFrames = 30;
    const int RetryDelayFrames = 120;
    static readonly int[] StandardSheets = [3, 1];
    static readonly int[] HighResSheets = [13, 14, 11, 1];

    readonly IOverlayService _overlay;
    readonly Action<string> _log;
    readonly Dictionary<int, (OverlayTextureHandle Tex, float W, float H)> _sheets = [];
    readonly HashSet<int> _warned = [];
    int _frame;
    int _retryAtFrame;
    int _loadStep;
    bool _profileChosen;
    bool _highRes;

    public PoeGameArt(IOverlayService overlay, Action<string> log)
    {
        _overlay = overlay;
        _log = log;
    }

    /// <summary>True once everything needed for sprites and the panel frame is loaded.</summary>
    public bool Ready { get; private set; }

    /// <summary>True once the hover-left button cap is loaded (standard sheets only; 4K has it in 13).</summary>
    public bool CanHover { get; private set; }

    static string SheetPath(int sheet) => sheet switch
    {
        1 => Sheets + "1.dds",
        3 => Sheets + "3.dds",
        11 => Sheets + "4K/1.dds",
        13 => Sheets + "4K/3.dds",
        14 => Sheets + "4K/4.dds",
        _ => throw new ArgumentOutOfRangeException(nameof(sheet)),
    };

    /// <summary>Loads at most one sheet per call; retries failures and reloads invalidated handles.</summary>
    public void LoadNext(bool preferHighRes)
    {
        if (!_profileChosen)
        {
            _profileChosen = true;
            _highRes = preferHighRes;
        }
        _frame++;
        if (Ready && _frame % ValidateEveryFrames == 0 && !HandlesStillValid())
        {
            _log("game UI sheets were invalidated; reloading");
            ResetProfile(_highRes);
        }
        if (Ready && CanHover) return;
        if (_frame < _retryAtFrame) return;
        int[] sequence = _highRes ? HighResSheets : StandardSheets;
        if (_loadStep >= sequence.Length) return;
        int sheet = sequence[_loadStep];
        if (TryLoadSheet(sheet, SheetPath(sheet)))
        {
            _loadStep++;
            UpdateReady();
            return;
        }
        if (_highRes)
        {
            WarnOnce(-1, "4K game UI sheets are unavailable; using standard sheets");
            ResetProfile(false);
        }
        else
        {
            _retryAtFrame = _frame + RetryDelayFrames;
        }
    }

    void ResetProfile(bool highRes)
    {
        _highRes = highRes;
        _sheets.Clear();
        _loadStep = 0;
        _retryAtFrame = 0;
        Ready = false;
        CanHover = false;
    }

    void UpdateReady()
    {
        if (_highRes)
        {
            Ready = _sheets.ContainsKey(13) && _sheets.ContainsKey(14)
                && _sheets.ContainsKey(11) && _sheets.ContainsKey(1);
            CanHover = Ready;
        }
        else
        {
            Ready = _sheets.ContainsKey(3);
            CanHover = Ready && _sheets.ContainsKey(1);
        }
    }

    bool TryLoadSheet(int sheet, string path)
    {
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
        Sprite s = SpriteFor(name, _highRes);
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
        float e = MathF.Min(MathF.Round(bw * 0.5f), MathF.Round(0.552f * bh));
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
        float e = MathF.Min(MathF.Min(MathF.Round(bw * 0.5f), MathF.Round(bh * 0.5f)), 8f);
        if (bw > 2f * e) Draw(ui, "FourDropPanel", x0 + e, y0, x1 - e, y1, tint, 0.25f, 0.75f);
        Draw(ui, "FourDropPanel", x0, y0, x0 + e, y1, tint, 0f, 0.25f);
        Draw(ui, "FourDropPanel", x1 - e, y0, x1, y1, tint, 0.75f, 1f);
    }

    /// <summary>Draws the game's panel backdrop, carved side ornaments and bottom frame on a screen layer.</summary>
    public void Frame(IOverlayDraw ui, float x, float y, float w, float h, float scale)
    {
        if (!Ready || w < 64f || h < 64f) return;
        float x0 = MathF.Round(x), y0 = MathF.Round(y);
        float x1 = MathF.Round(x + w), y1 = MathF.Round(y + h);
        float tile = 256f * MathF.Max(0.75f, scale);
        if (tile >= 16f)
        {
            for (float ty = y0; ty < y1; ty += tile)
            {
                float th = MathF.Min(tile, y1 - ty);
                float v1 = th / tile;
                for (float tx = x0; tx < x1; tx += tile)
                {
                    float tw = MathF.Min(tile, x1 - tx);
                    float u1 = tw / tile;
                    Draw(ui, "Background1", tx, ty, tx + tw, ty + th,
                        0xFFFFFFFFu, 0f, u1, 0f, v1);
                }
            }
        }
        float ornW = 8f * scale, segH = 52f * scale;
        if (ornW >= 2f && segH >= 4f)
        {
            float end = y1 - (6f * scale);
            for (float oy = y0 + (6f * scale); oy < end; oy += segH)
            {
                float part = MathF.Min(segH, end - oy);
                if (part <= 1f) break;
                float v1 = part / segH;
                Draw(ui, "OrnateRight", x0, oy, x0 + ornW, oy + part,
                    0xFFFFFFFFu, 1f, 0f, 0f, v1);
                Draw(ui, "OrnateRight", x1 - ornW, oy, x1, oy + part,
                    0xFFFFFFFFu, 0f, 1f, 0f, v1);
            }
        }
        float bottomH = 38f * scale;
        Draw(ui, "PanelFrameBottom", x0 - (4f * scale), y1 - bottomH,
            x1 + (4f * scale), y1, 0xFFFFFFFFu);
    }
}

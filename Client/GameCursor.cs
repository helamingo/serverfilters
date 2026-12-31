using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>
/// Draws the player's active cursor (the equipped Cursor microtransaction when one is worn, otherwise
/// the Path of Exile config selection) using WindowCursors BMP art on the foreground overlay layer
/// while the panel is open, hiding the Windows pointer with SetCursor. Falls back to the UI
/// FakeCursor sprite when the cursor art cannot be loaded.
/// </summary>
sealed class GameCursor
{
    readonly record struct CursorTex(OverlayTextureHandle Handle, int Width, int Height);

    delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern IntPtr SetCursor(IntPtr cursor);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg,
        IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    const int GwlWndProc = -4;
    const uint MsgSetCursor = 0x0020;

    // 16 px per ratio unit at a 1440-high display (24 px on 4K), matching the game's cursor scale.
    const float BaseCursorPx = 16f;
    const float BaseDisplayHeight = 1440f;

    static readonly uint[] CrcTable = BuildCrcTable();

    CursorTex _default, _click, _hover;
    string _configPath = "";
    DateTime _stamp;
    string _cursorName = "";
    string _mtxCursor = "";
    string _loadedMtxCursor = "";
    bool _hoverEnabled = true;
    bool _pressedEnabled = true;
    float _configRatio = 2f;
    int _frames;
    bool _loaded;
    volatile bool _suppressCursor;
    WndProcDelegate? _wndProc;
    IntPtr _subclassHwnd;
    IntPtr _oldWndProc;

    public bool Ready => _default.Handle.IsValid;
    public float Scale { get; private set; } = 1f;

    public void SetMtxCursor(string art)
    {
        art = (art ?? "").Trim();
        if (!string.Equals(_mtxCursor, art, StringComparison.OrdinalIgnoreCase)) _mtxCursor = art;
    }

    public void Ensure(IClientContext ctx)
    {
        _frames++;
        bool cursorChanged = !string.Equals(_mtxCursor, _loadedMtxCursor,
            StringComparison.OrdinalIgnoreCase);
        if (_loaded && !cursorChanged && _frames % 60 != 0) return;
        string path = _configPath.Length > 0 ? _configPath : FindConfig();
        DateTime stamp = default;
        if (path.Length > 0)
        {
            try { stamp = File.GetLastWriteTimeUtc(path); }
            catch { stamp = default; }
        }
        if (_loaded && !cursorChanged && path == _configPath && stamp == _stamp) return;
        _configPath = path;
        _stamp = stamp;
        Load(ctx);
    }

    static string FindConfig()
    {
        try
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string path = Path.Combine(docs, "My Games", "Path of Exile", "production_Config.ini");
            if (File.Exists(path)) return path;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            path = Path.Combine(home, "Documents", "My Games", "Path of Exile",
                "production_Config.ini");
            return File.Exists(path) ? path : "";
        }
        catch
        {
            return "";
        }
    }

    void Load(IClientContext ctx)
    {
        string cursor = "Default";
        bool hover = true, pressed = true;
        float ratio = 2f;
        try
        {
            if (_configPath.Length > 0)
            {
                foreach (string raw in File.ReadAllLines(_configPath))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || line.StartsWith('#')) continue;
                    string key = line[..eq].Trim();
                    string value = line[(eq + 1)..].Trim();
                    if (key.Equals("default_mouse_cursor", StringComparison.OrdinalIgnoreCase)
                        && value.Length > 0)
                        cursor = value;
                    else if (key.Equals("cursor_hover_image_enabled",
                        StringComparison.OrdinalIgnoreCase))
                        hover = !value.Equals("false", StringComparison.OrdinalIgnoreCase);
                    else if (key.Equals("cursor_pressed_image_enabled",
                        StringComparison.OrdinalIgnoreCase))
                        pressed = !value.Equals("false", StringComparison.OrdinalIgnoreCase);
                    else if (key.Equals("mouse_cursor_size", StringComparison.OrdinalIgnoreCase)
                        && TryParseRatio(value, out float parsed))
                        ratio = Math.Clamp(parsed, 0.5f, 8f);
                }
            }
        }
        catch
        {
        }
        _hoverEnabled = hover;
        _pressedEnabled = pressed;
        _configRatio = ratio;
        string configBase = CursorFile(cursor);
        string baseName = _mtxCursor.Length > 0 ? CursorFile(_mtxCursor) : configBase;
        DisposeTextures(ctx);
        _loaded = true;
        _loadedMtxCursor = _mtxCursor;
        _cursorName = _mtxCursor.Length > 0 ? _mtxCursor : cursor;
        LoadCursorSet(ctx, baseName, out _default, out _click, out _hover);
        if (!_default.Handle.IsValid)
        {
            if (configBase != baseName)
                LoadCursorSet(ctx, configBase, out _default, out _click, out _hover);
            if (!_default.Handle.IsValid && configBase != "Default" && baseName != "Default")
                LoadCursorSet(ctx, "Default", out _default, out _click, out _hover);
        }
        // mouse_cursor_size is the Ratio column of MouseCursorSizeSettings (1.5 / 2.0 / 4.0).
        // The game scales the cursor with the display height relative to a 1440-high screen
        // (the overlay UI scale is unrelated to it).
        Scale = _default.Handle.IsValid
            ? Math.Clamp(_configRatio, 0.5f, 8f) * BaseCursorPx / MathF.Max(1f, _default.Width)
            : 1f;
        if (_default.Handle.IsValid)
        {
            string source = _mtxCursor.Length > 0 ? " (mtx)" : "";
            ctx.Logger.Info($"cursor art: {_cursorName}{source} ratio {_configRatio:0.##}"
                + $" {_default.Width}x{_default.Height} target {_configRatio * BaseCursorPx:0.#}px@1440"
                + $" hover={_hover.Handle.IsValid} click={_click.Handle.IsValid}");
        }
        else
        {
            ctx.Logger.Warn($"cursor art \"{_cursorName}\" could not be loaded; using FakeCursor");
        }
    }

    void LoadCursorSet(IClientContext ctx, string baseName, out CursorTex main,
        out CursorTex click, out CursorTex hover)
    {
        main = LoadState(ctx, baseName, "");
        click = main.Handle.IsValid ? LoadState(ctx, baseName, "_Click") : default;
        hover = main.Handle.IsValid ? LoadState(ctx, baseName, "_Hover") : default;
    }

    static bool TryParseRatio(string value, out float ratio) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out ratio);

    static string CursorFile(string name) => name.Trim().ToLowerInvariant() switch
    {
        "" or "default" => "Default",
        "highcontrast" => "Contrast",
        "contrastgreenarmourinvert" => "ContrastGreenArmourInv",
        "contrastpinkarmourinvert" => "ContrastPinkArmourInv",
        "mtxfirefly" => "Firefly",
        _ => name.Trim(),
    };

    CursorTex LoadState(IClientContext ctx, string baseName, string suffix)
    {
        string virtualPath = "Art/2DArt/Cursors/" + baseName + suffix + ".bmp";
        try
        {
            byte[]? bytes = ctx.Game.Files.ReadStockGameFile(virtualPath);
            if (bytes is null || bytes.Length < 8) return default;
            if (!TryCreateTexture(ctx, bytes, out OverlayTextureHandle tex, out int w, out int h))
            {
                // Some game versions store a PNG/DDS despite the .bmp table name.
                tex = ctx.Game.Overlay.CreateTextureFromPng(bytes);
                if (!tex.IsValid) tex = ctx.Game.Overlay.CreateTextureFromDds(bytes);
                if (!tex.IsValid || !ctx.Game.Overlay.TryGetTextureSize(tex, out uint tw, out uint th))
                    return default;
                return new CursorTex(tex, (int)tw, (int)th);
            }
            return new CursorTex(tex, w, h);
        }
        catch
        {
            return default;
        }
    }

    static bool TryCreateTexture(IClientContext ctx, byte[] bytes, out OverlayTextureHandle tex,
        out int width, out int height)
    {
        tex = default;
        width = 0;
        height = 0;
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E
            && bytes[3] == 0x47)
        {
            tex = ctx.Game.Overlay.CreateTextureFromPng(bytes);
            if (tex.IsValid && ctx.Game.Overlay.TryGetTextureSize(tex, out uint w, out uint h))
            {
                width = (int)w;
                height = (int)h;
                return true;
            }
            return false;
        }
        if (bytes.Length >= 128
            && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 0x20534444u)
        {
            tex = ctx.Game.Overlay.CreateTextureFromDds(bytes);
            if (tex.IsValid && ctx.Game.Overlay.TryGetTextureSize(tex, out uint w, out uint h))
            {
                width = (int)w;
                height = (int)h;
                return true;
            }
            return false;
        }
        if (bytes.Length >= 28 + 128
            && BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(28)) == 0x20534444u)
        {
            tex = ctx.Game.Overlay.CreateTextureFromDds(bytes.AsSpan(28));
            if (tex.IsValid && ctx.Game.Overlay.TryGetTextureSize(tex, out uint w, out uint h))
            {
                width = (int)w;
                height = (int)h;
                return true;
            }
            return false;
        }
        if (bytes.Length >= 54 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            if (!TryDecodeBmp(bytes, out int w, out int h, out byte[] rgba)) return false;
            byte[] png = EncodePng(rgba, w, h);
            tex = ctx.Game.Overlay.CreateTextureFromPng(png);
            if (!tex.IsValid) return false;
            width = w;
            height = h;
            return true;
        }
        return false;
    }

    public bool Draw(IOverlayDraw ui, IClientContext ctx, bool interactive)
    {
        if (!_default.Handle.IsValid) return false;
        OverlayTextureHandle tex = _default.Handle;
        if (_pressedEnabled && _click.Handle.IsValid
            && ctx.Game.Input.IsMouseButtonDown(MouseButton.Left))
            tex = _click.Handle;
        else if (_hoverEnabled && interactive && _hover.Handle.IsValid)
            tex = _hover.Handle;
        (int X, int Y) mouse = ctx.Game.Input.MousePosition;
        CameraState cam = ctx.Game.Camera.GetState();
        float vw = cam.ViewportWidth > 1f ? cam.ViewportWidth : ui.State.DisplayWidth;
        float vh = cam.ViewportHeight > 1f ? cam.ViewportHeight : ui.State.DisplayHeight;
        float scaleX = ui.State.DisplayWidth / MathF.Max(1f, vw);
        float scaleY = ui.State.DisplayHeight / MathF.Max(1f, vh);
        float mx = mouse.X * scaleX;
        float my = mouse.Y * scaleY;
        float screenH = ui.State.DisplayHeight > 1f
            ? ui.State.DisplayHeight
            : (vh > 1f ? vh : 1600f);
        float k = Scale * (screenH / BaseDisplayHeight);
        float w = _default.Width * k;
        float h = _default.Height * k;
        ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
        try
        {
            ui.DrawImage(tex, mx, my, mx + w, my + h, 0xFFFFFFFFu);
        }
        finally
        {
            ui.EndScreenDraw();
        }
        return true;
    }

    void DisposeTextures(IClientContext ctx)
    {
        if (_default.Handle.IsValid) ctx.Game.Overlay.DestroyTexture(_default.Handle);
        if (_click.Handle.IsValid) ctx.Game.Overlay.DestroyTexture(_click.Handle);
        if (_hover.Handle.IsValid) ctx.Game.Overlay.DestroyTexture(_hover.Handle);
        _default = _click = _hover = default;
    }

    public void Dispose(IClientContext? ctx)
    {
        Restore();
        if (ctx is not null) DisposeTextures(ctx);
        else _default = _click = _hover = default;
        _loaded = false;
    }

    public void Hide(ulong windowHandle)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            _suppressCursor = true;
            SubclassWindow(new IntPtr((long)windowHandle));
            SetCursor(IntPtr.Zero);
        }
        catch
        {
        }
    }

    void SubclassWindow(IntPtr hwnd)
    {
        if (_oldWndProc != IntPtr.Zero || hwnd == IntPtr.Zero || IntPtr.Size != 8) return;
        _wndProc ??= WindowProc;
        IntPtr old = SetWindowLongPtr(hwnd, GwlWndProc,
            Marshal.GetFunctionPointerForDelegate(_wndProc));
        if (old == IntPtr.Zero) return;
        _subclassHwnd = hwnd;
        _oldWndProc = old;
    }

    IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // The LECE overlay WndProc answers WM_SETCURSOR with the ImGui arrow; while our panel is
        // open, keep the hardware cursor hidden instead so the drawn game cursor is the only one.
        if (_suppressCursor && msg == MsgSetCursor)
        {
            SetCursor(IntPtr.Zero);
            return (IntPtr)1;
        }
        IntPtr old = _oldWndProc;
        return old != IntPtr.Zero
            ? CallWindowProc(old, hwnd, msg, wParam, lParam)
            : DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public void Restore()
    {
        if (!OperatingSystem.IsWindows()) return;
        _suppressCursor = false;
        IntPtr hwnd = _subclassHwnd;
        IntPtr old = _oldWndProc;
        _subclassHwnd = IntPtr.Zero;
        _oldWndProc = IntPtr.Zero;
        if (hwnd != IntPtr.Zero && old != IntPtr.Zero)
        {
            try { SetWindowLongPtr(hwnd, GwlWndProc, old); }
            catch
            {
            }
        }
    }

    static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    static uint Crc(ReadOnlySpan<byte> data, uint crc = 0xFFFFFFFFu)
    {
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        stream.Write(len);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes, 0, 4);
        stream.Write(data);
        uint crc = Crc(typeBytes);
        crc = Crc(data, crc) ^ 0xFFFFFFFFu;
        Span<byte> c = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(c, crc);
        stream.Write(c);
    }

    static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] row = new byte[width * 4 + 1];
            for (int y = 0; y < height; y++)
            {
                row[0] = 0;
                Buffer.BlockCopy(rgba, y * width * 4, row, 1, width * 4);
                z.Write(row, 0, row.Length);
            }
        }
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        WriteChunk(png, "IHDR", ihdr);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    static bool TryDecodeBmp(byte[] b, out int width, out int height, out byte[] rgba)
    {
        width = 0;
        height = 0;
        rgba = [];
        if (b.Length < 54) return false;
        int dataOffset = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(10));
        int dibSize = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(14));
        if (dibSize < 40) return false;
        int w = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(18));
        int rawH = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(22));
        int bpp = BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(28));
        int compression = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(30));
        if (w <= 0 || w > 512 || rawH == 0 || Math.Abs(rawH) > 512) return false;
        int h = Math.Abs(rawH);
        if ((bpp != 24 && bpp != 32) || (compression != 0 && !(bpp == 32 && compression == 3)))
            return false;
        int stride = ((w * bpp + 31) / 32) * 4;
        if (dataOffset < 0 || dataOffset + (long)stride * h > b.Length) return false;
        bool topDown = rawH < 0;
        rgba = new byte[w * h * 4];
        bool anyAlpha = false;
        for (int y = 0; y < h; y++)
        {
            int src = dataOffset + (topDown ? y : h - 1 - y) * stride;
            int dst = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int p = src + x * (bpp / 8);
                byte bl = b[p], g = b[p + 1], r = b[p + 2];
                byte a = bpp == 32 ? b[p + 3] : (byte)255;
                if (bpp == 32 && a != 0) anyAlpha = true;
                rgba[dst + x * 4] = r;
                rgba[dst + x * 4 + 1] = g;
                rgba[dst + x * 4 + 2] = bl;
                rgba[dst + x * 4 + 3] = a;
            }
        }
        if (bpp == 32 && !anyAlpha)
        {
            for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        }
        width = w;
        height = h;
        return true;
    }
}

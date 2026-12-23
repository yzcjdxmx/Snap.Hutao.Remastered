namespace Personal.Pickup;

internal sealed class Stability
{
    private nint window;
    private string previous = "";
    private int count;
    private long lastSeen, lastAction;
    internal void Clear() { previous = ""; window = 0; }
    internal bool Accept(nint hwnd, string item, HashSet<string> allowed, long now, int wait)
    {
        if (hwnd == 0 || !allowed.Contains(item)) { Clear(); return false; }
        bool same = previous == item && window == hwnd;
        previous = item;
        window = hwnd;
        long gap = now - lastSeen;
        lastSeen = now;
        if (!same || gap > 850)
        {
            if (!same) count = 0;
            return false;
        }
        // Stop after three attempts at a persistent prompt, e.g. inventory full.
        if (count >= 3 || now - lastAction < wait) return false;
        lastAction = now;
        count++;
        return true;
    }
}

// Never use the looser pre-keypress comparison as an OCR cache key.
internal sealed class PromptCache
{
    private Frame? previous;
    private string text = "";
    private long expires;
    private bool confirmed;

    internal void Clear() { previous = null; confirmed = false; text = ""; }

    private bool Same(Frame frame, long now) =>
        previous is { } p && now < expires && p.Window == frame.Window &&
        p.Left == frame.Left && p.Top == frame.Top && p.Width == frame.Width &&
        p.Height == frame.Height && p.Pixels.AsSpan().SequenceEqual(frame.Pixels);

    internal bool TryRead(Frame frame, long now, out string name)
    {
        if (confirmed && Same(frame, now)) { name = text; return true; }
        name = "";
        return false;
    }

    internal void Remember(Frame frame, string name, bool allowed, long now)
    {
        // Require two independent readings before caching an actionable name.
        confirmed = !allowed || (text == name && Same(frame, now));
        text = name;
        previous = frame;
        expires = now + (allowed ? 800 : 600);
    }
}

internal sealed record Frame(nint Window, int Left, int Top, int Width, int Height, byte[] Pixels)
{
    // Reflow just the cropped line; keep the 16 px OCR margin unchanged.
    internal Frame AtTextHeight(int size)
    {
        const int pad = 16;
        int w = Width - 2*pad, h = Height - 2*pad;
        int scaled = Math.Max(1, w*size/h), stride = scaled+2*pad;
        byte[] dest = new byte[stride*(size+2*pad)];
        Array.Fill(dest,(byte)255);
        for (int y=0; y<size; y++)
        for (int x=0; x<scaled; x++)
            dest[(y+pad)*stride + x+pad] = Pixels[(pad+y*h/size)*Width+pad+x*w/scaled];
        return this with { Width=stride, Height=size+2*pad, Pixels=dest };
    }

    internal bool Matches(Frame other)
    {
        if (Window != other.Window || Top != other.Top || Left != other.Left ||
            Width != other.Width || Height != other.Height) return false;
        int ink = 0, delta = 0;
        for (int i = 0; i < Pixels.Length; i++)
        {
            if (Pixels[i] == 0) ink++;
            if (Pixels[i] != other.Pixels[i]) delta++;
        }
        return ink > 30 && delta * 12 < ink;
    }
}

internal static class Prompt
{
    // A smaller rendering may drop trailing text, e.g. 种子袋 becomes 种子.
    internal static bool HasExtraText(string text)
    {
        int last = text.Length - 1;
        while (last >= 0 && text[last] is < '\u3400' or > '\u9fff') last--;
        if (last < 3) return false;
        ReadOnlySpan<char> prefix = text.AsSpan(0, last);
        return prefix.Contains("的种子", StringComparison.Ordinal) || prefix.Contains("的种孑", StringComparison.Ordinal)
            || prefix.Contains("的孢子", StringComparison.Ordinal) || prefix.Contains("的孢孑", StringComparison.Ordinal)
            || prefix.Contains("的样本", StringComparison.Ordinal) || prefix.Contains("的花种", StringComparison.Ordinal);
    }

    // Keep the original package name for both allow/deny checks and notifications.
    // Retry only seed-like prompts. Never accept a suffix or a partial plant name.
    internal static string Resolve(string text, HashSet<string> known, ref bool retrySeed)
    {
        if (text.Length < 4 || known.Contains(text)) return text;
        if (!text.Contains("的种", StringComparison.Ordinal) && !text.Contains("的孢", StringComparison.Ordinal)
            && !text.Contains("的样", StringComparison.Ordinal) && !text.Contains("的花种", StringComparison.Ordinal))
            return text;
        retrySeed = true;
        string tail = text[^3..] switch
        {
            "的种子" or "的种孑" => "的种子",
            "的孢子" or "的孢孑" => "的孢子",
            "的花种" => "的花种",
            "的样本" => "的样本",
            _ => ""
        };
        if (tail.Length == 0) return text;
        string plant = text[..^3];
        if (plant.Length > 0 && plant[0] is '「' or '[' or '【' or '『') plant = plant[1..];
        if (plant.Length > 0 && plant[^1] is '」' or ']' or '】' or '』') plant = plant[..^1];
        if (plant.Length < 2) return text;
        string canonical = $"「{plant}」{tail}";
        if (known.Contains(canonical)) return canonical;
        // Windows zh-Hans at 720p repeatedly reads this specific spore as 金藤.
        if (text == "「金藤」的孢子" && known.Contains("「金蕨」的孢子")) return "「金蕨」的孢子";
        return text;
    }

    internal static string Clean(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c))).Replace('“','「').Replace('”','」');
    internal static HashSet<string> Allowed(IEnumerable<string> lines, bool gather, bool drops, bool chest, string blocked)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (string row in lines)
        {
            string[] parts = row.Split('\t');
            if (parts.Length != 2) continue;
            if (!(parts[0] switch { "gather" => gather, "drops" => drops, "loot" => chest, _ => false })) continue;
            string item = Clean(parts[1]);
            if (item.Length >= 2) names.Add(item);
        }
        foreach (string word in blocked.Split(new[] { ',', '，', ';', '；', '、', '\r', '\n', '|' }))
            names.Remove(Clean(word));
        return names;
    }

    internal static Frame? Find(nint window, int[] pixels, int width, int height, int clientHeight, ref byte[] text)
    {
        bool White(int x, int y, int limit)
        {
            int p = pixels[y * width + x];
            return (p & 255) >= limit && ((p >> 8) & 255) >= limit && ((p >> 16) & 255) >= limit;
        }
        int min = clientHeight / 50, max = clientHeight / 23;
        // Detect the light square F keycap, its two horizontal strokes and the empty lower right.
        for (int y = 1; y < height - min; y++)
        for (int x = 1; x < width / 3; x++)
        {
            if (!White(x,y,225) || White(x-1,y,210)) continue;
            int side = 1;
            while (side <= max && x+side < width && White(x+side,y,225)) side++;
            if (side < min || side > max || y+side >= height) continue;
            int cx = x + side/2, top = y;
            while (top > 0 && y-top <= side/4 && White(cx,top-1,225)) top--;
            if (y-top > side/4 || !White(cx,top+side-3,215)) continue;
            bool Light(int u, int v) => White(x + u*side/100, top + v*side/100, 165);
            bool Ink(int left,int right,int start,int end)
            {
                int total = 0, dark = 0;
                for (int j = start; j <= end; j += 3)
                for (int i = left; i <= right; i += 3)
                {
                    total++;
                    if (!Light(i,j)) dark++;
                }
                return dark*100 > total*24;
            }
            if (!Light(12,50) || !Light(88,50) || !Light(50,88) ||
                !Ink(32,48,27,69) || !Ink(47,66,20,36) || !Ink(46,60,40,56) ||
                Ink(51,73,61,78) || !Ink(31,48,57,74)) continue;
            int startX = x + side*3, endX = Math.Min(width, x+side*13);
            int startY = top + side/15, endY = top + side*14/15;
            if (endX-startX < side*2) continue;
            int scale = Math.Clamp(56 / side + 1, 1, 4);
            int w = (endX-startX)*scale, h = (endY-startY)*scale;
            if (text.Length < w*h) text = new byte[w*h];
            for (int j=0; j<h; j++)
            for (int i=0; i<w; i++)
                text[j*w+i] = White(startX+i/scale, startY+j/scale, side < 28 ? 150 : 202) ? (byte)0 : (byte)255;
            // A tight, padded line keeps the OCR engine from treating it as a panorama.
            int left = w, right = -1, first = h, last = -1;
            for (int j=0; j<h; j++)
            for (int i=0; i<w; i++)
            {
                if (text[j*w+i] != 0) continue;
                left = Math.Min(left,i);
                right = Math.Max(right,i);
                first = Math.Min(first,j);
                last = Math.Max(last,j);
            }
            if (right-left < h*0.6 || last-first < h*0.30 || left > h*1.6) continue;
            const int pad = 16;
            int cw = right-left+1+2*pad, ch = last-first+1+2*pad;
            byte[] cropped = new byte[cw*ch];
            Array.Fill(cropped,(byte)255);
            for (int row=first; row<=last; row++)
                Array.Copy(text,row*w+left,cropped,(row-first+pad)*cw+pad,right-left+1);
            return new(window, x, top, cw, ch, cropped);
        }
        return null;
    }
}

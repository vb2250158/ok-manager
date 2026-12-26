using System.Drawing;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ScriptManager.Agent;

// Read only caller-supplied pixels. Do not activate a window, log recognized text,
// save frames or return text to the caller.
internal static class WeGameOcr
{
    private const int Width = 1920, Height = 1080;
    private static readonly System.Buffers.ArrayPool<byte> Images = System.Buffers.ArrayPool<byte>.Create(Width * Height * 4, 1);
    public static bool IsLaunchPage(byte[] bgr, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var engine = Engine() ?? throw new PlatformNotSupportedException();
        return Ocr(engine, bgr, token) == Screen.Seen;
    }
    internal sealed record Read(string Text, Rectangle Bounds);
    internal enum Screen { Unknown, Duplicate, Attention, Missing, Seen }

    // Keep the calibrated identity, title, home line and QQ tests in the signed
    // manager. OCR is a separate veto and corroboration of the unique launch label.
    internal static Screen CheckText(IEnumerable<Read> words)
    {
        int target = 0;
        var lines = new StringBuilder();
        foreach (var w in words)
        {
            if (w.Bounds.IsEmpty || w.Bounds.Width < 1 || w.Bounds.Height < 1 ||
                !new Rectangle(0, 0, Width, Height).Contains(w.Bounds)) return Screen.Unknown;
            var s = Regex.Replace(w.Text.Normalize(NormalizationForm.FormKC), @"[\s\p{P}\p{Z}]+", "");
            if (string.IsNullOrWhiteSpace(s)) continue;
            // A central delegation prompt is actionable even when OCR loses
            // the end of its request. Do not extend this rule to news cards.
            if (new Rectangle(530, 300, 860, 480).IntersectsWith(w.Bounds) &&
                Regex.IsMatch(s, @"立即.新|修.游戏|委托|请求授|允许授")) return Screen.Attention;
            // Only the measured passive update announcement can mention 更新.
            if (new Rectangle(1070, 815, 650, 95).Contains(w.Bounds) &&
                s.Contains("胜利女神") && s.Contains("新的希望") && s.EndsWith("公告", StringComparison.Ordinal)
                && s.Contains("活动") && !Regex.IsMatch(s, "立即|现在|开始|请|下载|安装|点击|登录|充值|购买|维护|支付|确认|协议|启动|扫码"))
                s = s.Replace("更新", "");
            lines.Append(s);
            var launches = Regex.Matches(s, "启动").Count;
            if (launches > 0)
            {
                if (!new Rectangle(1450, 940, 310, 110).Contains(w.Bounds)) return Screen.Duplicate;
                target += launches;
            }
        }
        if (Regex.IsMatch(lines.ToString(),
           "登录|登陆|注册|实名|验证码|账号|帐号|扫码|二维码|切换|密码|授权|支付|付款|充值|购买|消费|订购|续费|同意|隐私|协议|确定|确认|重试|取消|修复|下载|更新|安装|维护中|运行中|正在启动|已启动|启动中|启动失败|开始游戏|进入游戏|启动游戏|重启|选择区|选择服|换区|微信|[Ll][Oo][Gg][Ii][Nn]")) return Screen.Attention;
        return target switch { 1 => Screen.Seen, 0 => Screen.Missing, _ => Screen.Duplicate };
    }
    internal static OcrEngine? Engine() => OcrEngine.TryCreateFromLanguage(new Language("zh-Hans"));
    internal static Screen Ocr(OcrEngine engine, byte[] bgr, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var full = ReadArea(engine, bgr, new Rectangle(0, 0, Width, Height), 1, ct);
        if (full != Screen.Seen) return full;
        var centre = ReadArea(engine, bgr, new Rectangle(530, 300, 860, 480), 2, ct);
        return centre == Screen.Missing ? Screen.Seen : centre == Screen.Seen ? Screen.Duplicate : centre;
    }
    private static Screen ReadArea(OcrEngine engine, byte[] bgr, Rectangle area, int factor, CancellationToken ct)
    {
        if (bgr.Length != Width * Height * 3) return Screen.Unknown;
        var w = area.Width * factor; var h = area.Height * factor;
        var length = w * h * 4; var image = Images.Rent(length);
        try
        {
            Array.Clear(image, 0, length); // Top account bar and unrelated left navigation are excluded in memory.
            for (int row = 0; row < h; row++)
                for (int col = 0; col < w; col++)
                {
                    int y = area.Y + row / factor, x = area.X + col / factor;
                    if (y < 96 || x < 235 && y > 315) continue;
                    int at = y * Width + x, to = row * w + col;
                    image[4 * to] = bgr[3 * at]; image[4 * to + 1] = bgr[3 * at + 1];
                    image[4 * to + 2] = bgr[3 * at + 2]; image[4 * to + 3] = 255;
                }
            ct.ThrowIfCancellationRequested();
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(image.AsBuffer(0, length), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
            var doc = engine.RecognizeAsync(bitmap).AsTask(ct).GetAwaiter().GetResult();
            ct.ThrowIfCancellationRequested();
            return CheckText(doc.Lines.Select(line =>
            {
                if (line.Words.Count == 0) return new Read("", Rectangle.Empty);
                var rect = Rectangle.FromLTRB((int)line.Words.Min(w => w.BoundingRect.Left), (int)line.Words.Min(w => w.BoundingRect.Top),
                    (int)line.Words.Max(w => w.BoundingRect.Right), (int)line.Words.Max(w => w.BoundingRect.Bottom));
                if (factor != 1) rect = new Rectangle(area.Left + rect.X / factor, area.Top + rect.Y / factor,
                    Math.Max(1, rect.Width / factor), Math.Max(1, rect.Height / factor));
                return new Read(line.Text, rect);
            }));
        }
        finally { Images.Return(image, clearArray: true); }
    }
}

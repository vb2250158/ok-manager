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
    internal sealed record Read(string Text, Rectangle Bounds, int UpdateLeft = 0);
    internal readonly record struct Package(decimal Value, int Unit);

    // The size is corroboration, never a saved per-version binding. Only the
    // numeric separator may be a middle dot in the enlarged Windows OCR pass.
    internal static Package ParsePackage(string text)
    {
        var clean = Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"\s+", "");
        var match = Regex.Match(clean, @"\A更新([0-9]{1,5}(?:[.·][0-9]{1,2})?)(KB|MB|GB)\z");
        if (!match.Success || !decimal.TryParse(match.Groups[1].Value.Replace('·', '.'),
            System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture,
            out var amount) || amount <= 0) return default;
        return new(amount, match.Groups[2].Value switch { "KB" => 1, "MB" => 2, _ => 3 });
    }

    private static readonly Rectangle ActionArea = new(1450, 940, 310, 110);

    // No OCR text leaves this assembly. Progress is strictly a wait signal,
    // including when the channel badge is hidden during installation.
    public static (int Left, decimal Amount, int Unit, bool Busy) ReadUpdate(byte[] bgr, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (bgr.Length != Width * Height * 3) return default;
        var engine = Engine() ?? throw new PlatformNotSupportedException();
        Read? label = null;
        var busy = false;
        var small = ReadArea(engine, bgr, ActionArea, 2, ct, rows =>
        {
            var count = 0;
            foreach (var row in rows)
            {
                var line = Regex.Replace(row.Text.Normalize(NormalizationForm.FormKC), @"\s+", "");
                if (Regex.IsMatch(line, @"\A(?:查询版本信息[1-9]/[1-9]|安装中|下载中|更新中|初始化)\z")) busy = true;
                if (row.UpdateLeft > 0 && ParsePackage(line) != default) { label = row; count++; }
                else if (line.Length != 0) return Screen.Attention;
            }
            return count == 1 ? Screen.Seen : Screen.Unknown;
        }, locateUpdate: true);
        if (busy) return (0, 0, 0, true);
        if (small != Screen.Seen || label == null) return default;
        var offer = ParsePackage(label.Text);
        var full = ReadArea(engine, bgr, new(0, 0, Width, Height), 1, ct,
            rows => CheckText(rows, offer, label.UpdateLeft), locateUpdate: true);
        if (full != Screen.Seen ||
            ReadArea(engine, bgr, new(530, 300, 860, 480), 2, ct) != Screen.Missing) return default;
        return (label.UpdateLeft, offer.Value, offer.Unit, false);
    }
    internal enum Screen { Unknown, Duplicate, Attention, Missing, Seen }

    // OCR can split a short status horizontally or wrap it in a central prompt.
    // Never join separate news items merely because they are next in reading order.
    private static bool SameStatusLabel(Rectangle first, Rectangle next)
    {
        var height = Math.Min(first.Height, next.Height);
        var overlap = Math.Min(first.Bottom, next.Bottom) - Math.Max(first.Top, next.Top);
        if (overlap * 2 >= height)
            return next.Left >= first.Right - height / 2 && next.Left <= first.Right + height;
        var centre = new Rectangle(530, 300, 860, 480);
        return centre.Contains(first) && centre.Contains(next) &&
            next.Top >= first.Bottom && next.Top - first.Bottom <= height / 2 &&
            (Math.Abs(next.Left - first.Left) <= height ||
             Math.Abs(next.Left + next.Right - first.Left - first.Right) <= height * 2);
    }

    private static bool ServiceUnavailable(string label) =>
        label is "停服" or "未开服" ||
        Regex.IsMatch(label,
            "(?:当前|目前|正在|暂时|已)停服(?!(?:维护)?(?:已?结束|已完成|时间|安排|预告|计划))|停服中|" +
            "(?:服务器|游戏|当前|目前)正在维护(?!公告|预告|说明|道具)|正在维护(?:$|请|预计|稍后|暂时|无法|已开服)|" +
            "维护(?:尚|仍|暂)?未结束|(?:服务器|游戏|暂|尚|仍|当前|目前)未开服");

    // Keep the calibrated identity, title, home line and QQ tests in the signed
    // manager. OCR is a separate veto and corroboration of the unique launch label.
    internal static Screen CheckText(IEnumerable<Read> words, Package update = default, int left = 0)
    {
        int target = 0;
        var lines = new StringBuilder();
        var central = new StringBuilder();
        var status = new StringBuilder();
        var previous = Rectangle.Empty;
        foreach (var w in words)
        {
            if (w.Bounds.IsEmpty || w.Bounds.Width < 1 || w.Bounds.Height < 1 ||
                !new Rectangle(0, 0, Width, Height).Contains(w.Bounds)) return Screen.Unknown;
            var s = Regex.Replace(w.Text.Normalize(NormalizationForm.FormKC), @"[\s\p{P}\p{Z}]+", "");
            if (string.IsNullOrWhiteSpace(s)) continue;
            if (status.Length > 0 && !SameStatusLabel(previous, w.Bounds))
            {
                if (ServiceUnavailable(status.ToString())) return Screen.Attention;
                status.Clear();
            }
            status.Append(s);
            previous = w.Bounds;
            // A central delegation prompt is actionable even when OCR loses
            // the end of its request. Do not extend this rule to news cards.
            if (new Rectangle(530, 300, 860, 480).IntersectsWith(w.Bounds))
            {
                if (Regex.IsMatch(s, @"立即.新|修.游戏|委托|请求授|允许授")) return Screen.Attention;
                central.Append(s); // A short verification prompt may be split across OCR rows.
            }
            // Only the exact passive heading and measured news item may mention 更新.
            if (new Rectangle(1335, 720, 160, 52).Contains(w.Bounds) &&
                Regex.Replace(w.Text, @"\s+", "") == "更新说明") continue;
            if (update != default)
            {
                if (s.Contains("启动") || Regex.IsMatch(s, "暂停|继续|付费|扣款|开通|礼包|订阅|购买|人机|验证|扫码"))
                    return Screen.Attention;
                if (ActionArea.Contains(w.Bounds) && left > 0 && Math.Abs(w.UpdateLeft - left) <= 4 &&
                    ParsePackage(w.Text) == update)
                {
                    target++;
                    continue;
                }
            }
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
        if (ServiceUnavailable(status.ToString()) || Regex.IsMatch(central.ToString(), "验证|人机"))
            return Screen.Attention;
        if (Regex.IsMatch(lines.ToString(),
           "登录|登陆|注册|实名|验证码|账号|帐号|扫码|二维码|切换|密码|授权|支付|付款|充值|购买|消费|订购|续费|同意|隐私|协议|确定|确认|重试|取消|修复|下载|更新|安装|维护中|运行中|正在启动|已启动|启动中|启动失败|开始游戏|进入游戏|启动游戏|重启|选择区|选择服|换区|微信|[Ll][Oo][Gg][Ii][Nn]")) return Screen.Attention;
        return target switch { 1 => Screen.Seen, 0 => Screen.Missing, _ => Screen.Duplicate };
    }
    // Only return the current launch label bounds. Do not expose recognized strings.
    public static Rectangle? FindHoyoStart(byte[] bgr, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var engine = Engine() ?? throw new PlatformNotSupportedException();
        Rectangle? target = null;
        Read[]? first = null;
        var main = ReadArea(engine, bgr, new Rectangle(0, 0, Width, Height), 1, token,
            lines => CheckHoyoText(first = lines.ToArray(), out target));
        if (first == null || main is Screen.Duplicate or Screen.Attention ||
            main == Screen.Unknown && target == null) return null;

        // At native scale OCR can join the label to its flanking icons and drop it.
        // Obtain consistent bounds even when hover changes the native segmentation.
        // A local read can only supply a missing label, never override a full-frame veto.
        Read? label = null;
        var local = ReadArea(engine, bgr, HoyoLabel, 2, token, lines =>
            (label = HoyoLocalLabel(lines, target)) == null ? Screen.Unknown : Screen.Seen);
        if (local != Screen.Seen || label == null) return null;
        if (main == Screen.Missing)
        {
            first = [.. first, label];
            main = CheckHoyoText(first, out target);
        }
        // Small news text can be illegible at native scale. Re-read its area only
        // when the launch label was seen, without discarding any original veto.
        if (main == Screen.Unknown && target != null && first != null)
            main = ReadArea(engine, bgr, HoyoNews, 2, token,
                lines => CheckHoyoText(first.Concat(lines), out target));
        if (main != Screen.Seen) return null;
        var centre = ReadArea(engine, bgr, new Rectangle(530, 300, 860, 480), 2, token,
            lines => CheckHoyoText(lines, out _));
        return centre == Screen.Missing ? label.Bounds : null;
    }

    private static readonly Rectangle HoyoLabel = new(1536, 918, 152, 60);
    internal static Read? HoyoLocalLabel(IEnumerable<Read> lines, Rectangle? native)
    {
        var hits = lines.Take(2).ToArray();
        if (hits.Length != 1 || NormalizeHoyo(hits[0].Text) != "开始游戏") return null;
        var hit = hits[0].Bounds;
        if (hit.Width < 65 || hit.Height < 14 || !HoyoLabel.Contains(hit)) return null;
        if (native is { } original && (original.Width < 65 || original.Height < 14 ||
            !HoyoLabel.Contains(original) || !hit.Contains(original.X + original.Width / 2, original.Y + original.Height / 2) ||
            !original.Contains(hit.X + hit.Width / 2, hit.Y + hit.Height / 2))) return null;
        return hits[0];
    }

    private static string NormalizeHoyo(string text) =>
        Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"[\s\p{P}\p{Z}]+", "");

    private static readonly Rectangle HoyoNews = new(180, 120, 850, 920);

    internal static Screen CheckHoyoText(IEnumerable<Read> lines, out Rectangle? target)
    {
        target = null;
        var content = new StringBuilder();
        bool selected = false, dx12 = false;
        foreach (var line in lines)
        {
            var box = line.Bounds;
            if (box.Width <= 0 || box.Height <= 0 || !new Rectangle(0, 0, Width, Height).Contains(box))
                return Screen.Unknown;
            var text = NormalizeHoyo(line.Text);
            if (text.Contains("开始游戏"))
            {
                if (target != null || text != "开始游戏" || !HoyoLabel.Contains(box))
                    return Screen.Duplicate;
                target = box;
                continue;
            }
            if (new Rectangle(1440, 990, 340, 70).Contains(box) &&
                Regex.IsMatch(text, @"^[口囗□]?使用D[Xx×]12启动说明[>〉]?L?\z"))
            {
                if (dx12) return Screen.Duplicate;
                dx12 = true;
                continue;
            }
            if (HoyoNews.Contains(box) &&
                Regex.IsMatch(text, "绝区零|绳匠|邦布|独家频段|音擎|新艾利都|式舆防卫战|代理人秘闻"))
                selected = true;
            content.Append(text);
        }
        if (Regex.IsMatch(content.ToString(),
            "开始游戏|进入游戏|退出游戏|启动|下载|更新|暂停|修复|安装|解压|校验|检查中|维护|服务器|登录|登陆|注册|实名|验证|二维码|扫码|授权|确认|确定|取消|支付|购买|充值|付款|同意|协议|重试|失败|切换账号|选择区服|运行中|崩坏|星穹|星铁|原神|未定事件簿"))
            return Screen.Attention;
        if (target == null) return Screen.Missing;
        return selected && dx12 ? Screen.Seen : Screen.Unknown;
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
    private static Screen ReadArea(OcrEngine engine, byte[] bgr, Rectangle area, int factor, CancellationToken ct,
        Func<IEnumerable<Read>, Screen>? classify = null, bool locateUpdate = false)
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
            var lines = doc.Lines.Select(line =>
            {
                if (line.Words.Count == 0) return new Read("", Rectangle.Empty);
                var rect = Rectangle.FromLTRB((int)line.Words.Min(w => w.BoundingRect.Left), (int)line.Words.Min(w => w.BoundingRect.Top),
                    (int)line.Words.Max(w => w.BoundingRect.Right), (int)line.Words.Max(w => w.BoundingRect.Bottom));
                if (factor != 1) rect = new Rectangle(area.Left + rect.X / factor, area.Top + rect.Y / factor,
                    Math.Max(1, rect.Width / factor), Math.Max(1, rect.Height / factor));
                if (locateUpdate && ActionArea.Contains(rect))
                {
                    // The arrow is sometimes a separate 个. Ignore it only at
                    // the icon position, separated from the two actual glyphs.
                    var words = line.Words;
                    var i = 0;
                    if (words.Count > 1 && words[0].Text is "↑" or "个" &&
                        words[0].BoundingRect.Width <= 30 * factor &&
                        words[1].BoundingRect.Left - words[0].BoundingRect.Right >= 10 * factor) i++;
                    if (words[i].Text.StartsWith('更'))
                    {
                        // Windows reports deskewed word locations. Undo that
                        // rotation before comparing the two physical readings.
                        double angle = (doc.TextAngle ?? 0) * Math.PI / 180;
                        if (!double.IsFinite(angle) || Math.Abs(angle) > 4 * Math.PI / 180)
                            return new Read(line.Text, rect);
                        var word = words[i].BoundingRect;
                        var x = area.X + (int)Math.Round((w / 2.0 + Math.Cos(angle) * (word.Left - w / 2.0)
                            - Math.Sin(angle) * (word.Top + word.Height / 2 - h / 2.0)) / factor);
                        if (x is >= 1480 and <= 1570)
                            return new Read(string.Concat(words.Skip(i).Select(t => t.Text)), rect, x);
                    }
                }
                return new Read(line.Text, rect);
            });
            return classify == null ? CheckText(lines) : classify(lines);
        }
        finally { Images.Return(image, clearArray: true); }
    }
}

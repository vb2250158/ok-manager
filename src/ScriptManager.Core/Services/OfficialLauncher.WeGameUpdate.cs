using System.Drawing;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // This fingerprint only joins consecutive reads. It is not a calibration
    // and cannot replace the pinned launcher files, title, home and QQ masks.
    internal sealed record WeGameOffer(int Left, decimal Amount, int Unit, string Mask)
    {
        internal bool Valid => Left is >= 1480 and <= 1570 && Amount > 0 && Unit is >= 1 and <= 3;
        internal Rectangle Label => new(Left - 2, 987, 61, 31);
        internal Point PointAt(int index) => index == 0 ? new(Left + 11, 1000) : new(Left + 42, 1002);
        internal Rectangle Target => new(PointAt(0).X - 20, PointAt(0).Y - 15, 40, 30);

        internal bool Matches(string? caption)
        {
            if (caption == null || !Valid) return false;
            var value = string.Concat(caption.Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c)));
            var unit = Unit switch { 1 => "KB", 2 => "MB", _ => "GB" };
            return value == "更新" || value == "更新" + Amount.ToString(CultureInfo.InvariantCulture) + unit;
        }
    }

    internal static (WeGameOffer? Offer, bool Busy) ReadWeGameOffer(byte[] pixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (pixels.Length != WeGamePoint.Width * WeGamePoint.Height * 3) return default;
        try
        {
            var read = LoadLauncherOcr<Func<byte[], CancellationToken, (int, decimal, int, bool)>>("ReadUpdate");
            var (left, amount, unit, busy) = read(pixels, token);
            token.ThrowIfCancellationRequested();
            if (busy) return (null, true);
            // Use the actual leading stroke, not subpixel OCR rounding,
            // as the origin of the two-point glyph check.
            if (left is < 1480 or > 1570) return default;
            var stroke = 0;
            for (int x = left - 4; x <= left + 4 && stroke == 0; x++)
            {
                var count = 0;
                for (int y = 987; y < 1018; y++)
                {
                    int i = (y * WeGamePoint.Width + x) * 3;
                    if (pixels[i] + pixels[i + 1] + pixels[i + 2] < 180) count++;
                }
                if (count >= 2) stroke = x;
            }
            var offer = new WeGameOffer(stroke, amount, unit, "");
            if (!offer.Valid) return default;
            var label = offer.Label;
            Span<byte> mask = stackalloc byte[label.Width * label.Height];
            var n = 0;
            for (var y = label.Top; y < label.Bottom; y++)
                for (var x = label.Left; x < label.Right; x++)
                {
                    int i = (y * WeGamePoint.Width + x) * 3;
                    mask[n++] = (byte)(pixels[i] + pixels[i + 1] + pixels[i + 2] < 180 ? 1 : 0);
                }
            return (offer with { Mask = Convert.ToHexString(SHA256.HashData(mask)) }, false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return default; // A missing or mismatched Agent can never supply an update target.
        }
    }

    internal static string? CheckUpdateFrame(WeGameVisual page, byte[] pixels, WeGameOffer offer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (CheckWeGamePixels(page, pixels, offer) is { } issue) return issue;
        return ReadWeGameOffer(pixels, token).Offer == offer ? null : Loc.Get("WG_UpdateCheck");
    }

    // Scoped to the already dispatched shortcut. An update does not confer
    // startup ownership, reset the deadline or authorize another shortcut.
    internal sealed class WeGameUpdateFlow
    {
        private Window? _browser;
        private bool _sent;
        private bool _ready;
        internal bool Pending => _browser != null;
        internal bool SameWindow(Window browser) => _browser == null || _browser == browser;
        internal Observation Wait()
        {
            _ready = false;
            return new(Step.Wait, Reason: Loc.Get(_sent ? "WG_UpdateSent" : Pending ? "WG_Updating" : "WG_Window"));
        }

        internal Observation Observe(Window browser, Observation page, bool offer, bool busy, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!SameWindow(browser)) return Wait();
            if (busy)
            {
                _browser = browser;
                return Wait();
            }
            if (Pending)
            {
                if (offer || page.Step != Step.Start || page.Invoke == null) return Wait();
                // Two distinct clean Start observations, followed by all
                // original control, card and final frame checks.
                if (_ready) return page;
                var waiting = Wait();
                _ready = true;
                return waiting;
            }
            if (!offer) return page;
            if (page.Step != Step.Start || page.Invoke == null)
                return page.Step == Step.Wait ? page : new(Step.Wait, Reason: Loc.Get("WG_Changed"));
            return new(Step.Update, () =>
            {
                token.ThrowIfCancellationRequested();
                if (Pending) throw new InvalidOperationException(Loc.Get("WG_Changed"));
                CheckGameDay();
                _browser = browser;
                page.Invoke();
                _sent = true;
            }, Reason: Loc.Get("WG_UpdateCheck"));
        }
    }
}

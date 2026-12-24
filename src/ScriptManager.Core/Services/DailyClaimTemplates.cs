using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ScriptManager.Core.Services;

/// <summary>
/// Match calibrated, fixed-position screen regions. No template search across the desktop:
/// a tick on a different tier, tab or account must not satisfy the requested region.
/// </summary>
internal sealed class DailyClaimTemplates
{
    private readonly record struct Patch(Rectangle Area, byte[] Bgr);
    private readonly List<Patch> _identity = [], _panel = [], _claimed = [], _pending = [];
    private Size _size;
    public HashSet<string> SourceHashes { get; } = new(StringComparer.Ordinal);

    public static DailyClaimTemplates? Load(string root, DailyClaimProfile profile, ClaimBinding? binding,
        DateTimeOffset? before)
    {
        // A header-only fixture may be inspected without a role. It is never eligible for Verify.
        if (profile.Panel is not { Length: > 0 }) return null;
        if ((before.HasValue || binding is not null) &&
            (binding?.Identity is not { Length: > 0 } || profile.Claimed is not { Length: > 0 } ||
             profile.Pending is not { Length: > 0 })) return null;

        var rules = new DailyClaimTemplates();
        var groups = new (ClaimRegion[] Regions, List<Patch> Patches)[]
        {
            (binding?.Identity ?? [], rules._identity), (profile.Panel, rules._panel),
            (profile.Claimed ?? [], rules._claimed), (profile.Pending ?? [], rules._pending)
        };
        var regions = groups.SelectMany(g => g.Regions.Select(r => (Region: r, g.Patches))).ToList();
        if (regions.Any(r => r.Region is null || string.IsNullOrWhiteSpace(r.Region.File) ||
            r.Region.File.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return null;

        foreach (var source in regions.GroupBy(r => r.Region.File, StringComparer.OrdinalIgnoreCase))
        {
            var file = new FileInfo(Path.Combine(root, source.Key));
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                file.CreationTimeUtc >= before || file.LastWriteTimeUtc >= before ||
                file.Length is 0 or > 32 * 1024 * 1024) return null;
            using var stream = file.OpenRead();
            rules.SourceHashes.Add(Convert.ToHexStringLower(SHA256.HashData(stream)));
            stream.Position = 0;
            using var bitmap = new Bitmap(stream);
            if (rules._size.IsEmpty) rules._size = bitmap.Size;
            if (bitmap.Size != rules._size) return null;
            foreach (var (region, patches) in source)
            {
                var area = new Rectangle(region.X, region.Y, region.Width, region.Height);
                if (area.X < 0 || area.Y < 0 || area.Width < 5 || area.Height < 5 ||
                    area.X > bitmap.Width - area.Width || area.Y > bitmap.Height - area.Height ||
                    (long)area.Width * area.Height > 262144) return null;
                var pixels = ReadPatch(bitmap, area);
                if (!Matches(pixels, pixels, .99)) return null; // Flat regions cannot identify anything.
                patches.Add(new(area, pixels));
            }
        }
        // Reward indicators and panel headings cannot also serve as proof of account identity.
        if (rules._identity.Any(i => rules._panel.Concat(rules._claimed).Concat(rules._pending)
                .Any(marker => i.Area.IntersectsWith(marker.Area))) ||
            rules._panel.Any(p => rules._claimed.Any(c => c.Area.IntersectsWith(p.Area)))) return null;
        return rules;
    }

    public DailyFrameObservation Observe(Bitmap frame)
    {
        bool Hit(Patch template, double threshold) =>
            Matches(template.Bgr, ReadPatch(frame, template.Area), threshold);
        if (frame.Size != _size || !_panel.All(p => Hit(p, .93)))
            return new(false, false, false, false);
        return new(true, _identity.Count > 0 && _identity.All(p => Hit(p, .99)),
            _claimed.Count > 0 && _claimed.All(p => Hit(p, .94)),
            _pending.Any(p => Hit(p, .90)));
    }

    private static byte[] ReadPatch(Bitmap image, Rectangle area)
    {
        var data = image.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var stride = area.Width * 3;
            var pixels = new byte[stride * area.Height];
            for (int y = 0; y < area.Height; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * stride, stride);
            return pixels;
        }
        finally { image.UnlockBits(data); }
    }

    // Centered normalized correlation, plus minimum contrast and an RGB difference guard.
    // A solid panel, a darkened overlay and a visually different icon must fail separately.
    private static bool Matches(byte[] a, byte[] b, double threshold)
    {
        double x = 0, y = 0, xx = 0, yy = 0, xy = 0, difference = 0;
        for (int i = 0; i < a.Length; i += 3)
        {
            int lumaA = (29 * a[i] + 150 * a[i + 1] + 77 * a[i + 2]) >> 8;
            int lumaB = (29 * b[i] + 150 * b[i + 1] + 77 * b[i + 2]) >> 8;
            x += lumaA; y += lumaB;
            xx += lumaA * lumaA; yy += lumaB * lumaB;
            xy += lumaA * lumaB;
            difference += Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
        }
        var n = a.Length / 3;
        var vx = xx - x * x / n;
        var vy = yy - y * y / n;
        return vx >= 64 * n && vy >= 64 * n && difference <= 18 * a.Length &&
            xy - x * y / n >= threshold * Math.Sqrt(vx * vy);
    }
}

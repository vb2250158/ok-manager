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
    private readonly List<List<Patch>> _panelVariants = [];
    private readonly List<List<Patch>> _additionalClaims = [];
    private ClaimIdentityReference[][]? _choices;
    private Size _size;
    internal Size FrameSize => _size;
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
        List<(ClaimRegion[] Regions, List<Patch> Patches)> groups =
        [
            (binding?.Identity ?? [], rules._identity), (profile.Panel, rules._panel),
            (profile.Claimed ?? [], rules._claimed), (profile.Pending ?? [], rules._pending)
        ];
        var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool AddVariants(ClaimRegion[] primary, IReadOnlyList<IClaimVariant> variants, List<List<Patch>> choices)
        {
            if (primary.Any(r => r is null || string.IsNullOrWhiteSpace(r.File)) ||
                primary.Any(r => !string.Equals(r.File, primary[0].File, StringComparison.OrdinalIgnoreCase)) ||
                variants[0] is null) return false;

            var references = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                { [primary[0].File] = variants[0].BaseSha256 };
            foreach (var variant in variants)
            {
                if (variant is null || string.IsNullOrWhiteSpace(variant.File) ||
                    !references.TryAdd(variant.File, variant.Sha256) ||
                    !string.Equals(variant.BaseSha256, variants[0].BaseSha256, StringComparison.OrdinalIgnoreCase))
                    return false;
                var patches = new List<Patch>();
                choices.Add(patches);
                groups.Add((primary.Select(r => r with { File = variant.File }).ToArray(), patches));
            }
            // One file may supply separate identity and heading regions, with the same digest.
            foreach (var (file, digest) in references)
                if (!pins.TryAdd(file, digest) && !string.Equals(pins[file], digest, StringComparison.OrdinalIgnoreCase))
                    return false;
            return true;
        }

        List<List<Patch>>? identities = null;
        if (binding?.IdentityVariants is { Length: > 0 } variants)
        {
            identities = [rules._identity];
            if (variants.Any(v => v is null || v.AccountKey != binding.AccountKey) ||
                !AddVariants(binding.Identity!, variants, identities)) return null;
            // A heading is shared by all accounts. Only files that supply this binding's identity
            // regions are subject to the cross-role check, before merging the panel pins.
            if (UsesAnotherRole(root, profile, binding, pins, pins.Values.ToHashSet(StringComparer.OrdinalIgnoreCase)))
                return null;
        }
        if (profile.PanelVariants is { } panels && !AddVariants(profile.Panel, panels, rules._panelVariants))
            return null;
        // Appearance references stay at primary coordinates. A layout only moves primary pixels.
        if (profile.Rewards?.Variants is { } snapshots && (profile.Claimed is not { Length: > 0 } ||
            !AddVariants(profile.Claimed, snapshots, rules._additionalClaims))) return null;
        if (pins.Count > 0 && pins.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != pins.Count) return null;
        var regions = groups.SelectMany(g => g.Regions.Select(r => (Region: r, g.Patches))).ToList();
        if (regions.Any(r => r.Region is null || string.IsNullOrWhiteSpace(r.Region.File) ||
            r.Region.File.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return null;

        // Loading groups by file, while layout coordinates follow the original JSON order.
        Dictionary<ClaimRegion, Patch>? originals = profile.Rewards?.Layouts is null ? null : [];
        foreach (var source in regions.GroupBy(r => r.Region.File, StringComparer.OrdinalIgnoreCase))
        {
            var file = new FileInfo(Path.Combine(root, source.Key));
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                file.CreationTimeUtc >= before || file.LastWriteTimeUtc >= before ||
                file.Length is 0 or > 32 * 1024 * 1024) return null;
            using var stream = file.OpenRead();
            string digest = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (pins.TryGetValue(source.Key, out var expected) &&
                !string.Equals(digest, expected, StringComparison.OrdinalIgnoreCase)) return null;
            rules.SourceHashes.Add(digest);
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
                var patch = new Patch(area, pixels);
                patches.Add(patch);
                originals?[region] = patch;
            }
        }
        // Reward indicators and panel headings cannot also serve as proof of account identity.
        if (rules._identity.Any(i => rules._panel.Concat(rules._claimed).Concat(rules._pending)
                .Any(marker => i.Area.IntersectsWith(marker.Area))) ||
            rules._panel.Any(p => rules._claimed.Any(c => c.Area.IntersectsWith(p.Area)))) return null;
        if (profile.Rewards?.Layouts is not null || profile.Rewards?.Variants is not null)
            for (int i = 0; i < rules._claimed.Count; i++)
                if (rules._claimed.Take(i).Any(p => p.Area.IntersectsWith(rules._claimed[i].Area))) return null;
        if (profile.Rewards?.Layouts is { } layouts)
        {
            foreach (var layout in layouts)
            {
                if (layout is null ||
                    !rules.Place(profile.Claimed, layout.Claimed, originals!, out var claimed) ||
                    !rules.Place(profile.Pending, layout.Pending, originals!, out var pending)) return null;
                rules._additionalClaims.Add(claimed);
                // A pending marker vetoes the entire frame, even at a different known position.
                foreach (var marker in pending)
                    if (!rules._pending.Contains(marker)) rules._pending.Add(marker);
            }
        }
        if (identities is not null)
        {
            // Each column represents one complete reference. Read the corresponding region from
            // the game only once, even if several independently verified backgrounds are available.
            rules._choices = rules._identity.Select((_, index) => identities.Select(group =>
                new ClaimIdentityReference(group[index].Bgr)).ToArray()).ToArray();
        }
        return rules;
    }

    private bool Place(ClaimRegion[]? regions, ClaimPosition[]? positions,
        Dictionary<ClaimRegion, Patch> originals, out List<Patch> result)
    {
        result = [];
        if (regions is not { Length: > 0 } || positions?.Length != regions.Length) return false;
        for (int i = 0; i < regions.Length; i++)
        {
            if (positions[i] is not { } pos) return false;
            var patch = originals[regions[i]];
            var area = new Rectangle(pos.X, pos.Y, patch.Area.Width, patch.Area.Height);
            if (pos.X < 0 || pos.Y < 0 || pos.X > _size.Width - area.Width || pos.Y > _size.Height - area.Height ||
                result.Any(p => area.IntersectsWith(p.Area)) || _identity.Any(p => area.IntersectsWith(p.Area)) ||
                _panel.Any(p => area.IntersectsWith(p.Area))) return false;
            result.Add(patch with { Area = area });
        }
        return true;
    }

    private static bool UsesAnotherRole(string root, DailyClaimProfile profile, ClaimBinding selected,
        Dictionary<string, string> pins, HashSet<string> digests)
    {
        // Disabled and single-reference roles may have no stored hashes. Check the actual files
        // once per profile load so a renamed copy cannot become another role's lighting variant.
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var other in profile.Bindings ?? [])
        {
            if (other is null || other.AccountKey == selected.AccountKey) continue;
            foreach (var region in other.Identity ?? [])
                if (region?.File is { } file) files.Add(file);
            foreach (var variant in other.IdentityVariants ?? [])
            {
                if (variant is null) continue;
                if (digests.Contains(variant.Sha256) || digests.Contains(variant.BaseSha256)) return true;
                if (variant.File is not null) files.Add(variant.File);
            }
        }
        foreach (var name in files)
        {
            if (pins.ContainsKey(name)) return true;
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            var file = new FileInfo(Path.Combine(root, name));
            if (!file.Exists || file.Length is 0 or > 32 * 1024 * 1024) continue;
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) return true;
            using var stream = file.OpenRead();
            if (digests.Contains(Convert.ToHexStringLower(SHA256.HashData(stream)))) return true;
        }
        return false;
    }

    public DailyFrameObservation Observe(Bitmap frame)
    {
        bool Hit(Patch template, double threshold) =>
            Matches(template.Bgr, ReadPatch(frame, template.Area), threshold);
        bool FullPanel(List<Patch> group) => group.All(p => Hit(p, .93));
        if (frame.Size != _size || (!FullPanel(_panel) && !_panelVariants.Any(FullPanel)))
            return new(false, false, false, false);
        return new(true, MatchesIdentity(frame), MatchesClaim(frame), _pending.Any(p => Hit(p, .90)));
    }

    private bool MatchesClaim(Bitmap frame)
    {
        bool FullSet(List<Patch> group) =>
            group.Count > 0 && group.All(p => Matches(p.Bgr, ReadPatch(frame, p.Area), .94));
        return FullSet(_claimed) || _additionalClaims.Any(FullSet);
    }

    private bool MatchesIdentity(Bitmap frame)
    {
        if (_choices is null)
            return _identity.Count > 0 && _identity.All(p => Matches(p.Bgr, ReadPatch(frame, p.Area), .99));

        // Start afresh for each frame. Once a reference misses one part of the role, another
        // reference cannot supply just that part and keep the first reference eligible.
        var count = _choices[0].Length;
        Span<bool> eligible = count <= 64 ? stackalloc bool[count] : new bool[count];
        eligible.Fill(true);
        for (int i = 0; i < _identity.Count; i++)
            if (!ClaimIdentityReference.Filter(ReadPatch(frame, _identity[i].Area), _choices[i], eligible,
                    lastRegion: i == _identity.Count - 1))
                return false;
        return true;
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

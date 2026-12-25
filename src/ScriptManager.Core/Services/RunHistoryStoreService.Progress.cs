using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed partial class RunHistoryStoreService
{
    // Keep the target handle, not a script id, as the key. Late receipts must not affect a retry.
    private readonly Dictionary<TargetProgress, TargetSnapshot> _targets = [];
    internal enum TargetStage { Preparing, Started, Verifying }
    internal sealed record TargetSnapshot(string ScriptId, string Name, DateTimeOffset Since,
        TargetStage Stage = TargetStage.Preparing, string? AccountKey = null);

    public TargetProgress BeginTarget(ScriptManifest manifest, DateTimeOffset now, string? nativeAccountKey)
    {
        // The first snapshot precedes account resolution. Don't put a private project name or
        // native account label on it, including when preflight fails before dispatch.
        var name = manifest.Source?.Type == DownloadSourceType.Custom || CustomScriptService.IsCustomId(manifest.Id)
            ? "自定义项目" : manifest.GetLocalizedName();
        if (string.IsNullOrWhiteSpace(name) ||
            !string.IsNullOrEmpty(nativeAccountKey) && name.Contains(nativeAccountKey, StringComparison.OrdinalIgnoreCase))
            name = "匿名项目";
        return BeginTarget(manifest.Id, name, now);
    }

    internal TargetProgress BeginTarget(string scriptId, string name, DateTimeOffset now)
    {
        var target = new TargetProgress(this);
        lock (_indexGate)
        {
            _targets.Add(target, new(scriptId, name, now));
            QueueIndex();
        }
        return target;
    }

    public sealed class TargetProgress : IDisposable
    {
        private readonly RunHistoryStoreService _store;
        private bool _observed;
        internal TargetProgress(RunHistoryStoreService store) => _store = store;

        public ScriptManifest Observe(ScriptManifest manifest, DailyAttemptScope scope)
        {
            lock (_store._indexGate)
            {
                if (_observed || !_store._targets.TryGetValue(this, out var row) ||
                    scope.ScriptId != row.ScriptId || manifest.Id != row.ScriptId) return manifest;
                _observed = true;
                if (!string.IsNullOrWhiteSpace(scope.AccountKey))
                {
                    _store._targets[this] = row with { AccountKey = scope.AccountKey };
                    _store.QueueIndex();
                }
            }
            return manifest.WithStartReceipt(at => Move(TargetStage.Preparing, TargetStage.Started, at));
        }

        public void Verifying() => Move(TargetStage.Started, TargetStage.Verifying, DateTimeOffset.Now);

        private void Move(TargetStage from, TargetStage to, DateTimeOffset at)
        {
            lock (_store._indexGate)
            {
                if (!_store._targets.TryGetValue(this, out var row) || row.Stage != from ||
                    at < row.Since || at > DateTimeOffset.Now) return;
                _store._targets[this] = row with { Stage = to, Since = at.ToLocalTime() };
                _store.QueueIndex();
            }
        }

        public void Dispose()
        {
            lock (_store._indexGate)
                if (_store._targets.Remove(this)) _store.QueueIndex();
        }
    }
}

using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed class StateReadException(Exception cause)
    : IOException($"Cannot read state.json ({cause.GetType().Name}). File unchanged. Check access and JSON, then restart.", cause);

public sealed class StateStoreService
{
    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public StateStoreService(AppPaths paths)
    {
        _paths = paths;
    }

    public AppState Load()
    {
        try
        {
            var json = ReadStateFile();
            if (json is null)
                return new AppState();

            return JsonSerializer.Deserialize<AppState>(json, ManifestService.JsonOptions)
                ?? throw new JsonException("Expected a state object.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                   or NotSupportedException or ArgumentException)
        {
            // Startup saves through a different store. Never pass it writable defaults on a read failure.
            var failure = new StateReadException(ex);
            try
            {
                using var logs = new LogHubService(_paths);
                logs.LogError("system", failure.Message, "state");
            }
            catch (Exception logError) when (logError is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceError(failure.Message);
            }
            throw failure;
        }
    }

    private string? ReadStateFile()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return File.ReadAllText(_paths.StateFilePath);
            }
            catch (FileNotFoundException) when (attempt == 0)
            {
                // A file that disappears after a sharing violation is not a first start.
                return null;
            }
            catch (IOException ex) when (attempt < 3 && (uint)ex.HResult is 0x80070020 or 0x80070021)
            {
                // Windows sharing and byte-range locks only. Do not retry a failed save.
                Thread.Sleep(50 << attempt);
            }
        }
    }

    public async Task SaveAsync(AppState state, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _paths.EnsureDirectoriesExist();
            var tempPath = _paths.StateFilePath + ".tmp";
            var json = JsonSerializer.Serialize(state, ManifestService.JsonOptions);
            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, _paths.StateFilePath, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}

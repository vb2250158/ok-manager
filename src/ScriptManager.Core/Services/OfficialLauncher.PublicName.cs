namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // Only the built-in game name is public. Never use a local window title or launcher profile.
    internal static string? PublicGameName(string id) => Games.GetValueOrDefault(id)?.SelectedGame;
}

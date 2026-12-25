using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services.Localization;

namespace TypeWhisper.Linux.Services;

/// <summary>What the prompt palette lists: saved prompts, then the typed words as a one-off instruction.</summary>
internal static class PromptPaletteChoices
{
    /// <summary>The id of an action built from typed words; it is never saved.</summary>
    internal const string OneOffId = "one-off";

    /// <summary>Puts the prompt used last on top and keeps the user's order for the rest.</summary>
    internal static IReadOnlyList<PromptAction> LastUsedFirst(IReadOnlyList<PromptAction> actions, string? lastUsedId) =>
        [.. actions.OrderByDescending(action => action.Id == lastUsedId)];

    internal static IReadOnlyList<PromptAction> For(IReadOnlyList<PromptAction> actions, string query)
    {
        var words = query.Trim();
        if (words.Length == 0)
        {
            return actions;
        }

        // A name match comes before a match inside the instructions.
        var matches = actions
            .Where(action => action.Name.Contains(words, StringComparison.OrdinalIgnoreCase)
                             || action.SystemPrompt.Contains(words, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(action => action.Name.Contains(words, StringComparison.OrdinalIgnoreCase));
        return [.. matches, OneOff(words)];
    }

    private static PromptAction OneOff(string instruction) => new()
    {
        Id = OneOffId,
        Name = Loc.Instance.GetString("PromptPalette.DoOnce", instruction),
        Icon = "✎",
        SystemPrompt =
            $"Apply this instruction to the text: {instruction}\n\n"
            + "Return only the resulting text, with no introduction, quotes or explanation.",
    };
}

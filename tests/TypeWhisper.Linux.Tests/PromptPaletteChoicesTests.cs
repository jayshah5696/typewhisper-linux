using TypeWhisper.Core.Models;
using TypeWhisper.Linux.Services;
using Xunit;

namespace TypeWhisper.Linux.Tests;

public sealed class PromptPaletteChoicesTests
{
    private static readonly PromptAction[] s_actions =
    [
        new() { Id = "a", Name = "Translate", SystemPrompt = "Say it in English" },
        new() { Id = "b", Name = "Reply", SystemPrompt = "Write an answer" },
        new() { Id = "c", Name = "English email", SystemPrompt = "Write an email" },
    ];

    [Theory]
    [InlineData("c", "c a b")]
    [InlineData(null, "a b c")]
    [InlineData("deleted", "a b c")]
    public void The_prompt_used_last_comes_first_and_the_rest_keep_their_order(string? lastUsed, string expected) =>
        Assert.Equal(expected, Ids(PromptPaletteChoices.LastUsedFirst(s_actions, lastUsed)));

    [Fact]
    public void Typed_words_find_prompts_by_name_first_and_always_offer_a_one_off() =>
        Assert.Equal("c a one-off", Ids(PromptPaletteChoices.For(s_actions, " english ")));

    [Fact]
    public void Words_that_match_nothing_become_the_instruction()
    {
        var only = Assert.Single(PromptPaletteChoices.For(s_actions, "make it rhyme"));

        Assert.Equal(PromptPaletteChoices.OneOffId, only.Id);
        Assert.Contains("make it rhyme", only.SystemPrompt);
        Assert.Contains("make it rhyme", only.Name);
    }

    [Fact]
    public void Blank_words_offer_no_one_off() => Assert.Same(s_actions, PromptPaletteChoices.For(s_actions, "  "));

    private static string Ids(IEnumerable<PromptAction> actions) => string.Join(' ', actions.Select(action => action.Id));
}

using TypeWhisper.Linux.ViewModels;
using Xunit;

namespace TypeWhisper.Linux.Tests;

public sealed class UndoBarViewModelTests
{
    [Fact]
    public void Undo_RunsOnceAndHides()
    {
        var undone = 0;
        var sut = new UndoBarViewModel((_, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct));
        sut.Offer("Deleted", () => undone++);

        sut.UndoCommand.Execute(null);
        sut.UndoCommand.Execute(null);

        Assert.Equal(1, undone);
        Assert.False(sut.IsVisible);
    }

    [Fact]
    public void ExpiredOffer_CannotBeUndone()
    {
        var expiry = new TaskCompletionSource();
        var undone = false;
        var sut = new UndoBarViewModel((_, _) => expiry.Task);
        sut.Offer("Deleted", () => undone = true);

        expiry.SetResult();
        sut.UndoCommand.Execute(null);

        Assert.False(sut.IsVisible);
        Assert.False(undone);
    }

    [Fact]
    public void NewerDeletion_ReplacesTheOffer_AndTheOldTimerDoesNotHideIt()
    {
        var delays = new List<TaskCompletionSource>();
        var undone = "";
        var sut = new UndoBarViewModel((_, _) =>
        {
            delays.Add(new TaskCompletionSource());
            return delays[^1].Task;
        });
        sut.Offer("First", () => undone += "first");
        sut.Offer("Second", () => undone += "second");

        delays[0].SetResult();

        Assert.True(sut.IsVisible);
        Assert.Equal("Second", sut.Message);
        sut.UndoCommand.Execute(null);
        Assert.Equal("second", undone);
    }
}

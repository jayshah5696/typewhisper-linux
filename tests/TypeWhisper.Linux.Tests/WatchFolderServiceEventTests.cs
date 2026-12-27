// ReSharper disable MethodSupportsCancellation -- every WaitAsync here uses only a test-guard timeout; there is no ambient cancellation token to pass.
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using TypeWhisper.Linux.Services;
using TypeWhisper.Tests;
using Xunit;

namespace TypeWhisper.Linux.Tests;

/// <summary>How the watch folder reacts to file system events between its periodic rescans.</summary>
public sealed class WatchFolderServiceEventTests : IDisposable
{
    private readonly string _tempDir = TestPaths.CreateTempDirectory(
        "TypeWhisper.WatchFolderServiceEventTests"
    );

    public void Dispose()
    {
        try
        {
            TestPaths.DeleteDirectory(_tempDir);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Theory]
    [InlineData(WatcherChangeTypes.Created)]
    [InlineData(WatcherChangeTypes.Changed)]
    [InlineData(WatcherChangeTypes.Renamed)]
    public async Task FileEvent_ForSupportedFile_QueuesThatFileWithoutWaitingForRescan(
        WatcherChangeTypes changeType
    )
    {
        var (service, run, watchPath) = await StartWithBusyWorkerAsync(existingFiles: 0);
        await using var _ = service;
        run.Watcher.EnableRaisingEvents = false;
        var namedPath = Path.Join(watchPath, "named.wav");
        File.WriteAllBytes(namedPath, [1, 2, 3]);

        RaiseFileEvent(run.Watcher, changeType, watchPath, "named.wav", "named.tmp");

        Assert.Equal([namedPath], run.QueuedFiles.Keys);
        Assert.Equal([namedPath], run.PendingFiles);
    }

    [Fact]
    public async Task FileEvent_ForFileThatCannotBeProcessed_QueuesNothing()
    {
        var (service, run, watchPath) = await StartWithBusyWorkerAsync(existingFiles: 0);
        await using var _ = service;
        File.WriteAllText(Path.Join(watchPath, "notes.txt"), "not audio");
        Directory.CreateDirectory(Path.Join(watchPath, "folder.wav"));

        RaiseFileEvent(run.Watcher, WatcherChangeTypes.Created, watchPath, "notes.txt");
        RaiseFileEvent(run.Watcher, WatcherChangeTypes.Created, watchPath, "folder.wav");
        RaiseFileEvent(run.Watcher, WatcherChangeTypes.Changed, watchPath, "already-gone.wav");

        Assert.Empty(run.QueuedFiles);
        Assert.Empty(run.PendingFiles);
    }

    [Fact]
    public async Task FileEvent_InLargeFolder_DoesNotExamineTheOtherFiles()
    {
        var small = await MeasureFileEventAllocationAsync(existingFiles: 10);
        var large = await MeasureFileEventAllocationAsync(existingFiles: 1000);

        // Listing the folder allocates for every file, which made this ratio about 90.
        Assert.True(
            large < small * 5,
            $"One event allocated {small} bytes with 10 files and {large} bytes with 1000."
        );
    }

    [Fact]
    public async Task WatcherError_ScansTheWholeFolderForMissedFiles()
    {
        var (service, run, watchPath) = await StartWithBusyWorkerAsync(existingFiles: 0);
        await using var _ = service;
        run.Watcher.EnableRaisingEvents = false;
        var missedPath = Path.Join(watchPath, "missed.wav");
        File.WriteAllBytes(missedPath, [1, 2, 3]);

        RaiseError(run.Watcher, new ErrorEventArgs(new InternalBufferOverflowException()));

        Assert.Equal([missedPath], run.QueuedFiles.Keys);
    }

    [Fact]
    public async Task RunningWatch_ProcessesEveryArrivalOnceAndAChangedFileAgain()
    {
        var watchPath = Path.Join(_tempDir, "arrivals-watch");
        var outputPath = Path.Join(_tempDir, "arrivals-output");
        var elsewherePath = Path.Join(_tempDir, "arrivals-elsewhere");
        Directory.CreateDirectory(watchPath);
        Directory.CreateDirectory(elsewherePath);
        File.WriteAllBytes(Path.Join(watchPath, "existing.wav"), [1]);
        var calls = new ConcurrentQueue<string>();
        await using var service = new WatchFolderService(Path.Join(_tempDir, "arrivals-data"));
        service.Start(
            CreateOptions(watchPath, outputPath),
            (request, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                calls.Enqueue(Path.GetFileName(request.FilePath));
                return Task.FromResult(CreateResult());
            }
        );

        File.WriteAllBytes(Path.Join(watchPath, "created.wav"), [1, 2]);
        File.WriteAllBytes(Path.Join(watchPath, "renamed.part"), [1, 2, 3]);
        File.Move(Path.Join(watchPath, "renamed.part"), Path.Join(watchPath, "renamed.wav"));
        File.WriteAllBytes(Path.Join(elsewherePath, "moved.wav"), [1, 2, 3, 4]);
        File.Move(Path.Join(elsewherePath, "moved.wav"), Path.Join(watchPath, "moved.wav"));
        File.WriteAllBytes(Path.Join(watchPath, "deleted.wav"), [1]);
        File.Delete(Path.Join(watchPath, "deleted.wav"));
        await WaitForHistoryCountAsync(service, 4);
        File.WriteAllBytes(Path.Join(watchPath, "created.wav"), [1, 2, 3, 4, 5]);
        await WaitForHistoryCountAsync(service, 5);

        Assert.Equal(
            ["created.wav", "created.wav", "existing.wav", "moved.wav", "renamed.wav"],
            calls.Order(StringComparer.Ordinal)
        );
        Assert.All(service.History, item => Assert.True(item.Success, item.ErrorMessage));
    }

    // Holds the queue worker inside one transcription, so later files stay visible in the queue.
    private async Task<(WatchFolderService, WatchFolderService.WatchFolderRun, string)>
        StartWithBusyWorkerAsync(int existingFiles)
    {
        var root = Path.Join(_tempDir, Guid.NewGuid().ToString("N"));
        var watchPath = Path.Join(root, "watch");
        Directory.CreateDirectory(watchPath);
        File.WriteAllBytes(Path.Join(watchPath, "0-busy.wav"), [1]);
        for (var index = 0; index < existingFiles; index++)
        {
            File.WriteAllBytes(Path.Join(watchPath, $"existing-{index:D4}.wav"), [1]);
        }

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new WatchFolderService(Path.Join(root, "data"));
        service.Start(
            CreateOptions(watchPath, Path.Join(root, "output")),
            async (_, ct) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return CreateResult();
            }
        );
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        return (service, Assert.IsType<WatchFolderService.WatchFolderRun>(service.CurrentRun), watchPath);
    }

    // The handler runs on the calling thread, so the count excludes the background rescan.
    private async Task<long> MeasureFileEventAllocationAsync(int existingFiles)
    {
        var (service, run, watchPath) = await StartWithBusyWorkerAsync(existingFiles);
        await using var _ = service;
        run.Watcher.EnableRaisingEvents = false;
        RaiseFileEvent(run.Watcher, WatcherChangeTypes.Changed, watchPath, "existing-0001.wav");
        var before = GC.GetAllocatedBytesForCurrentThread();
        RaiseFileEvent(run.Watcher, WatcherChangeTypes.Changed, watchPath, "existing-0001.wav");
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static WatchFolderOptions CreateOptions(string watchPath, string outputPath)
    {
        return new WatchFolderOptions(
            watchPath,
            outputPath,
            WatchFolderOutputFormat.PlainText,
            DeleteSource: false
        );
    }

    private static WatchFolderTranscriptionResult CreateResult()
    {
        return new WatchFolderTranscriptionResult("Transcribed", "en", 1, 0.1, [], "fake", "test");
    }

    private static async Task WaitForHistoryCountAsync(WatchFolderService service, int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (service.History.Count < count)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(25), timeout.Token);
        }
    }

    private static void RaiseFileEvent(
        FileSystemWatcher watcher,
        WatcherChangeTypes changeType,
        string folder,
        string name,
        string? oldName = null
    )
    {
        if (changeType == WatcherChangeTypes.Renamed)
        {
            RaiseRenamed(watcher, new RenamedEventArgs(changeType, folder, name, oldName));
        }
        else if (changeType == WatcherChangeTypes.Created)
        {
            RaiseCreated(watcher, new FileSystemEventArgs(changeType, folder, name));
        }
        else
        {
            RaiseChanged(watcher, new FileSystemEventArgs(changeType, folder, name));
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnCreated")]
    private static extern void RaiseCreated(FileSystemWatcher watcher, FileSystemEventArgs args);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnChanged")]
    private static extern void RaiseChanged(FileSystemWatcher watcher, FileSystemEventArgs args);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnRenamed")]
    private static extern void RaiseRenamed(FileSystemWatcher watcher, RenamedEventArgs args);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnError")]
    private static extern void RaiseError(FileSystemWatcher watcher, ErrorEventArgs args);
}

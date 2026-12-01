using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

[Collection("ConfigDirSequential")]
public sealed class GenerationQueueServiceTests
{
    [Fact]
    public void LoadAll_ReturnsEmptyWhenNoFileExists()
    {
        using var _ = new ConfigFileBackupScope(GenerationQueueService.QueueFilePath, clearForTest: true);

        Assert.Empty(GenerationQueueService.LoadAll());
    }

    [Fact]
    public void EnqueueAndLoadAll_RoundTripsAndNormalizesFields()
    {
        using var _ = new ConfigFileBackupScope(GenerationQueueService.QueueFilePath, clearForTest: true);

        var job1 = new QueuedGenerationJob
        {
            Id = "",
            Kind = "PHOTO",
            Title = "Портрет в неоне",
            Prompt = "Neon portrait in cyberpunk street",
            Engine = "flux3",
            Width = 1024,
            Height = 1024,
            BatchCount = 0, // should normalize to 1
            Status = "",    // should normalize to "pending"
            Seed = 777
        };

        var job2 = new QueuedGenerationJob
        {
            Id = "vid-001",
            Kind = "video",
            Title = "Ночной дрон",
            Prompt = "Drone flyover above misty pine forest",
            Engine = "wan14b_fp8",
            Width = 832,
            Height = 480,
            DurationSec = 5,
            BatchCount = 2,
            Status = "pending"
        };

        GenerationQueueService.Enqueue(job1);
        GenerationQueueService.Enqueue(job2);

        var loaded = GenerationQueueService.LoadAll();
        Assert.Equal(2, loaded.Count);

        Assert.False(string.IsNullOrWhiteSpace(loaded[0].Id));
        Assert.Equal("photo", loaded[0].Kind);
        Assert.Equal(1, loaded[0].BatchCount);
        Assert.Equal("pending", loaded[0].Status);
        Assert.Equal(777, loaded[0].Seed);

        Assert.Equal("vid-001", loaded[1].Id);
        Assert.Equal("video", loaded[1].Kind);
        Assert.Equal(5, loaded[1].DurationSec);
        Assert.Equal(2, loaded[1].BatchCount);
    }

    [Fact]
    public void Remove_DeletesMatchingIdCaseInsensitively()
    {
        using var _ = new ConfigFileBackupScope(GenerationQueueService.QueueFilePath, clearForTest: true);

        GenerationQueueService.Enqueue(new QueuedGenerationJob { Id = "job-aaa", Prompt = "First" });
        GenerationQueueService.Enqueue(new QueuedGenerationJob { Id = "job-bbb", Prompt = "Second" });

        GenerationQueueService.Remove("  JOB-AAA ");

        var remaining = GenerationQueueService.LoadAll();
        var single = Assert.Single(remaining);
        Assert.Equal("job-bbb", single.Id);
    }

    [Fact]
    public void ClearFinished_RemovesDoneFailedCancelledAndKeepsPendingRunning()
    {
        using var _ = new ConfigFileBackupScope(GenerationQueueService.QueueFilePath, clearForTest: true);

        GenerationQueueService.SaveAll([
            new QueuedGenerationJob { Id = "j-pending", Status = "pending" },
            new QueuedGenerationJob { Id = "j-running", Status = "running" },
            new QueuedGenerationJob { Id = "j-done", Status = "done" },
            new QueuedGenerationJob { Id = "j-failed", Status = "FAILED" },
            new QueuedGenerationJob { Id = "j-cancelled", Status = "cancelled" },
        ]);

        GenerationQueueService.ClearFinished();

        var remaining = GenerationQueueService.LoadAll();
        Assert.Equal(2, remaining.Count);
        Assert.Contains(remaining, j => j.Id == "j-pending");
        Assert.Contains(remaining, j => j.Id == "j-running");

        GenerationQueueService.ClearAll();
        Assert.Empty(GenerationQueueService.LoadAll());
    }
}

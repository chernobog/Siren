using System.Text;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Models;
using Siren.Core.Tracking;
using Siren.Core.Tts;
using Xunit;

namespace Siren.Tests;

public sealed class SpeechPrioritySchedulerTests : IDisposable
{
    private readonly string cacheDir;

    public SpeechPrioritySchedulerTests()
    {
        cacheDir = Path.Combine(Path.GetTempPath(), $"siren-priority-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheDir))
        {
            Directory.Delete(cacheDir, recursive: true);
        }
    }

    private static SirenSettings CreateSerializedSettings(int separationMs = 350, bool preempt = true) => new()
    {
        ActiveProvider = TtsProviderType.OpenAiCompatible,
        EnableDiskCache = false,
        QueueSpeech = false,
        CalloutSeparationMilliseconds = separationMs,
        CactbotBridge = new CactbotBridgeConfig
        {
            Enabled = true,
            PreemptCastCallouts = preempt,
        },
    };

    [Fact]
    public async Task CactbotHighPriority_PreemptsPlayingCastBarCalloutImmediately()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var recordedDelays = new List<TimeSpan>();
        var provider = new StubTtsProvider();
        var player = new ControlledAudioPlayer();

        var normalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var highStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var normalCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        player.OnPlay = async (label, ct) =>
        {
            if (label == "Tank buster")
            {
                normalStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    normalCanceled.TrySetResult();
                    throw;
                }
            }

            if (label == "Spread")
            {
                highStarted.TrySetResult();
            }
        };

        using var orchestrator = new TtsOrchestrator(
            [provider],
            new AudioDiskCache(cacheDir),
            player,
            clock: () => now,
            delayAsync: (d, _) =>
            {
                recordedDelays.Add(d);
                now += d;
                return Task.CompletedTask;
            });

        var settings = CreateSerializedSettings(separationMs: 350, preempt: true);
        var normalTask = orchestrator.SpeakAsync(new SpeakRequest("Tank buster", SpeechPriority.Normal), settings);
        await normalStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var highTask = orchestrator.SpeakAsync(new SpeakRequest("Spread", SpeechPriority.High), settings);
        await normalCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await highStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(SpeakOutcome.Preempted, await normalTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(SpeakOutcome.Played, await highTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(recordedDelays);
    }

    [Fact]
    public async Task PriorityQueue_RunsHighBeforeNormalAndEnforcesSeparationGap()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var recordedDelays = new List<TimeSpan>();
        var playOrder = new List<string>();
        var provider = new StubTtsProvider();
        var player = new ControlledAudioPlayer();

        var high1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHigh1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        player.OnPlay = async (label, _) =>
        {
            lock (playOrder)
            {
                playOrder.Add(label);
            }

            if (label == "High 1")
            {
                high1Started.TrySetResult();
                await releaseHigh1.Task;
                now += TimeSpan.FromSeconds(1);
            }
        };

        using var orchestrator = new TtsOrchestrator(
            [provider],
            new AudioDiskCache(cacheDir),
            player,
            clock: () => now,
            delayAsync: (d, _) =>
            {
                recordedDelays.Add(d);
                now += d;
                return Task.CompletedTask;
            });

        var settings = CreateSerializedSettings(separationMs: 350);
        var high1 = orchestrator.SpeakAsync(new SpeakRequest("High 1", SpeechPriority.High), settings);
        await high1Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var normal1 = orchestrator.SpeakAsync(new SpeakRequest("Normal 1", SpeechPriority.Normal), settings);
        var high2 = orchestrator.SpeakAsync(new SpeakRequest("High 2", SpeechPriority.High), settings);

        // Give queued continuations a brief moment to register in waitQueue before releasing High 1.
        await Task.Delay(30);
        releaseHigh1.TrySetResult();

        Assert.Equal(SpeakOutcome.Played, await high1.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(SpeakOutcome.Played, await high2.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(SpeakOutcome.Played, await normal1.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(["High 1", "High 2", "Normal 1"], playOrder);
        Assert.Equal([TimeSpan.FromMilliseconds(350), TimeSpan.FromMilliseconds(350)], recordedDelays);
    }

    [Fact]
    public async Task StaleCastCallout_DroppedByExpiryAndLivePredicateWithoutWastingSynthesis()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var provider = new StubTtsProvider();
        var player = new ControlledAudioPlayer();

        var highStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHigh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var played = new List<string>();

        player.OnPlay = async (label, _) =>
        {
            played.Add(label);
            if (label == "Cactbot alert")
            {
                highStarted.TrySetResult();
                await releaseHigh.Task;
                now += TimeSpan.FromSeconds(2);
            }
        };

        using var orchestrator = new TtsOrchestrator(
            [provider],
            new AudioDiskCache(cacheDir),
            player,
            clock: () => now,
            delayAsync: (d, _) =>
            {
                now += d;
                return Task.CompletedTask;
            });

        var settings = CreateSerializedSettings(separationMs: 350);

        // Subcase A: already expired by timestamp.
        var expiredByTime = await orchestrator.SpeakAsync(
            new SpeakRequest("Expired cast", SpeechPriority.Normal, ExpiresAtUtc: now.AddMilliseconds(-1)),
            settings);
        Assert.Equal(SpeakOutcome.DroppedStale, expiredByTime);

        // Subcase B: live predicate already false.
        var expiredByPredicate = await orchestrator.SpeakAsync(
            new SpeakRequest("Canceled cast", SpeechPriority.Normal, IsStillRelevant: () => false),
            settings);
        Assert.Equal(SpeakOutcome.DroppedStale, expiredByPredicate);
        Assert.Equal(0, provider.SynthesisCount);
        Assert.Empty(played);

        // Subcase C: expires while waiting behind High callout.
        var highTask = orchestrator.SpeakAsync(new SpeakRequest("Cactbot alert", SpeechPriority.High), settings);
        await highStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stillAlive = true;
        var waitingExpiredTime = orchestrator.SpeakAsync(
            new SpeakRequest("Late cast", SpeechPriority.Normal, ExpiresAtUtc: now.AddSeconds(1)),
            settings);
        var waitingExpiredPredicate = orchestrator.SpeakAsync(
            new SpeakRequest("Interrupted cast", SpeechPriority.Normal, IsStillRelevant: () => stillAlive),
            settings);

        await Task.Delay(30);
        stillAlive = false;
        releaseHigh.TrySetResult();

        Assert.Equal(SpeakOutcome.Played, await highTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(SpeakOutcome.DroppedStale, await waitingExpiredTime.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(SpeakOutcome.DroppedStale, await waitingExpiredPredicate.WaitAsync(TimeSpan.FromSeconds(5)));

        // Only Cactbot alert should have synthesized and played.
        Assert.Equal(1, provider.SynthesisCount);
        Assert.Equal(["Cactbot alert"], played);
    }

    [Fact]
    public async Task FreshCastCallout_PlaysAfterCactbotAndSeparationGap()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var recordedDelays = new List<TimeSpan>();
        var played = new List<string>();
        var provider = new StubTtsProvider();
        var player = new ControlledAudioPlayer();

        var highStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHigh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        player.OnPlay = async (label, _) =>
        {
            played.Add(label);
            if (label == "In")
            {
                highStarted.TrySetResult();
                await releaseHigh.Task;
                now += TimeSpan.FromSeconds(1);
            }
        };

        using var orchestrator = new TtsOrchestrator(
            [provider],
            new AudioDiskCache(cacheDir),
            player,
            clock: () => now,
            delayAsync: (d, _) =>
            {
                recordedDelays.Add(d);
                now += d;
                return Task.CompletedTask;
            });

        var settings = CreateSerializedSettings(separationMs: 350);
        var highTask = orchestrator.SpeakAsync(new SpeakRequest("In", SpeechPriority.High), settings);
        await highStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var normalTask = orchestrator.SpeakAsync(
            new SpeakRequest("Raidwide", SpeechPriority.Normal, ExpiresAtUtc: now.AddSeconds(5), IsStillRelevant: () => true),
            settings);

        await Task.Delay(20);
        releaseHigh.TrySetResult();

        Assert.Equal(SpeakOutcome.Played, await highTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(SpeakOutcome.Played, await normalTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["In", "Raidwide"], played);
        Assert.Equal([TimeSpan.FromMilliseconds(350)], recordedDelays);
    }

    [Fact]
    public async Task LeadDelay_LetsCactbotWinBeforeCastBarStarts()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var played = new List<string>();
        var recordedDelays = new List<TimeSpan>();
        var provider = new StubTtsProvider();
        var player = new ControlledAudioPlayer();

        var leadDelayEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLeadDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        player.OnPlay = (label, _) =>
        {
            played.Add(label);
            return Task.CompletedTask;
        };

        using var orchestrator = new TtsOrchestrator(
            [provider],
            new AudioDiskCache(cacheDir),
            player,
            clock: () => now,
            delayAsync: async (d, _) =>
            {
                recordedDelays.Add(d);
                if (d == TimeSpan.FromMilliseconds(150))
                {
                    leadDelayEntered.TrySetResult();
                    await releaseLeadDelay.Task;
                }

                now += d;
            });

        var settings = CreateSerializedSettings(separationMs: 350);
        var normalTask = orchestrator.SpeakAsync(
            new SpeakRequest("Cast bar", SpeechPriority.Normal, LeadDelay: TimeSpan.FromMilliseconds(150), ExpiresAtUtc: now.AddSeconds(5)),
            settings);

        await leadDelayEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, provider.SynthesisCount);
        Assert.Empty(played);

        var highTask = orchestrator.SpeakAsync(new SpeakRequest("Cactbot mechanic", SpeechPriority.High), settings);
        Assert.Equal(SpeakOutcome.Played, await highTask.WaitAsync(TimeSpan.FromSeconds(5)));

        releaseLeadDelay.TrySetResult();
        Assert.Equal(SpeakOutcome.Played, await normalTask.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(["Cactbot mechanic", "Cast bar"], played);
        // High finished at t0 (nextAllowed = t0+350ms); after Normal's 150ms lead delay completes at t0+150ms,
        // the remaining separation gap is 200ms so total gap after High is still 350ms.
        Assert.Equal([TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(200)], recordedDelays);
    }

    [Fact]
    public async Task BackToBackHighCallouts_NeverPreemptEachOtherAndKeepGapEvenWhenNormalIsWaiting()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var recordedDelays = new List<TimeSpan>();
        var playOrder = new List<string>();
        var provider = new StubTtsProvider();
        var player = new ControlledAudioPlayer();

        var high1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHigh1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var normalWaitingInGap = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNormalGap = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interceptNextGap = false;
        var high1Canceled = false;

        player.OnPlay = async (label, ct) =>
        {
            playOrder.Add(label);
            if (label == "High 1")
            {
                high1Started.TrySetResult();
                try
                {
                    await releaseHigh1.Task.WaitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    high1Canceled = true;
                    throw;
                }
            }
        };

        using var orchestrator = new TtsOrchestrator(
            [provider],
            new AudioDiskCache(cacheDir),
            player,
            clock: () => now,
            delayAsync: async (d, ct) =>
            {
                recordedDelays.Add(d);
                if (interceptNextGap)
                {
                    interceptNextGap = false;
                    normalWaitingInGap.TrySetResult();
                    await releaseNormalGap.Task.WaitAsync(ct);
                }

                now += d;
            });

        var settings = CreateSerializedSettings(separationMs: 350);

        // Part 1: High #2 arrives while High #1 is playing; High #1 must NOT be preempted.
        var high1 = orchestrator.SpeakAsync(new SpeakRequest("High 1", SpeechPriority.High), settings);
        await high1Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var high2 = orchestrator.SpeakAsync(new SpeakRequest("High 2", SpeechPriority.High), settings);
        await Task.Delay(20);
        Assert.False(high1Canceled);

        releaseHigh1.TrySetResult();
        Assert.Equal(SpeakOutcome.Played, await high1.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(SpeakOutcome.Played, await high2.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["High 1", "High 2"], playOrder);
        Assert.Equal([TimeSpan.FromMilliseconds(350)], recordedDelays);

        // Part 2: Normal acquires slot during post-High gap (IsPlaying == false); High #4 arrives 100ms in.
        // High #4 must NOT clear nextAllowedStartUtc, so it waits the remaining 250ms gap.
        playOrder.Clear();
        recordedDelays.Clear();
        var high3 = orchestrator.SpeakAsync(new SpeakRequest("High 3", SpeechPriority.High), settings);
        Assert.Equal(SpeakOutcome.Played, await high3.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal([TimeSpan.FromMilliseconds(350)], recordedDelays);

        recordedDelays.Clear();
        playOrder.Clear();
        interceptNextGap = true;
        var normal = orchestrator.SpeakAsync(new SpeakRequest("Normal", SpeechPriority.Normal), settings);
        await normalWaitingInGap.Task.WaitAsync(TimeSpan.FromSeconds(5));

        now += TimeSpan.FromMilliseconds(100);
        var high4 = orchestrator.SpeakAsync(new SpeakRequest("High 4", SpeechPriority.High), settings);
        releaseNormalGap.TrySetResult();

        Assert.Equal(SpeakOutcome.Played, await high4.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(SpeakOutcome.Played, await normal.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["High 4", "Normal"], playOrder);
        Assert.Equal(TimeSpan.FromMilliseconds(250), recordedDelays[1]);
    }

    [Fact]
    public void CastTracker_IsCastStillActive_TracksRemainingTimeAndReset()
    {
        var tracker = new CastTracker();
        var settings = new SirenSettings();
        var t0 = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var casting = new CastSnapshot(10, 10, "Boss", 1_000_000, true, true, 200, "Tankbuster", 0, DamageType.Magic, false, 1.0f, 3.0f, "Tank", WatchSourceFlags.Boss);
        tracker.Update([casting], settings, t0);

        Assert.True(tracker.IsCastStillActive(10, 200, 1.5f));
        Assert.True(tracker.IsCastStillActive(10, 200, 2.0f));
        Assert.False(tracker.IsCastStillActive(10, 200, 2.1f));
        Assert.False(tracker.IsCastStillActive(10, 999, 0.1f));
        Assert.False(tracker.IsCastStillActive(99, 200, 0.1f));

        // Cast completes / stops.
        var done = casting with { IsCasting = false, ActionId = 0, CurrentCastTime = 0f, TotalCastTime = 0f };
        tracker.Update([done], settings, t0.AddSeconds(2));
        Assert.False(tracker.IsCastStillActive(10, 200, 0.1f));

        // Reset clears snapshot.
        tracker.Update([casting], settings, t0.AddSeconds(3));
        Assert.True(tracker.IsCastStillActive(10, 200, 0.5f));
        tracker.Reset();
        Assert.False(tracker.IsCastStillActive(10, 200, 0.1f));
    }

    private sealed class StubTtsProvider : ITtsProvider
    {
        private int synthesisCount;

        public int SynthesisCount => Volatile.Read(ref synthesisCount);

        public TtsProviderType Type => TtsProviderType.OpenAiCompatible;

        public string DisplayName => "Stub";

        public string GetCacheKey(SirenSettings settings) => "stub";

        public Task<AudioPayload> SynthesizeAsync(string text, SirenSettings settings, CancellationToken ct = default)
        {
            Interlocked.Increment(ref synthesisCount);
            return Task.FromResult(new AudioPayload(Encoding.UTF8.GetBytes(text), AudioContainerFormat.Wav));
        }
    }

    private sealed class ControlledAudioPlayer : IAudioPlayer
    {
        public Func<string, CancellationToken, Task>? OnPlay { get; set; }

        public IReadOnlyList<AudioOutputDeviceInfo> GetOutputDevices() => [new AudioOutputDeviceInfo(-1, "Default")];

        public Task PlayAsync(AudioPayload payload, AudioPlaybackOptions options, CancellationToken ct = default)
        {
            var label = Encoding.UTF8.GetString(payload.Data);
            return OnPlay is null ? Task.CompletedTask : OnPlay(label, ct);
        }

        public void StopAll()
        {
        }

        public void Dispose()
        {
        }
    }
}

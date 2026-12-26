using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using ScreenRecorderLib;

namespace ScreenRecorderApp;

/// <summary>
/// Runs many link recordings at once. Each job gets its own off-screen browser (own profile, own browser process) and
/// its own <see cref="Recorder"/>, so one page crashing, stalling or playing sound never leaks into another job's video.
/// Everything here runs on the UI thread; only the recorder's own events arrive elsewhere.
/// </summary>
public sealed class BackgroundJobManager
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    private int _nextId = 1;
    private int _maxParallel = 5;

    public ObservableCollection<BackgroundJob> Jobs { get; } = new();

    /// <summary>Supplies the open session browser, whose sign-in can be shared with new jobs on request.</summary>
    public Func<BrowserWindow?>? SessionBrowser { get; set; }

    public int MaxParallel
    {
        get => _maxParallel;
        set
        {
            _maxParallel = Math.Clamp(value, 1, 16);
            Pump();
        }
    }

    public int ActiveCount => Jobs.Count(j => j.IsActive);

    public static string DefaultOutputFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Background recordings");

    /// <summary>Queues every link; they start as soon as there is a free slot.</summary>
    public async Task<List<BackgroundJob>> AddAsync(IEnumerable<Uri> links, string outputFolder, int maxMinutes, bool shareSignIn)
    {
        IReadOnlyList<CookieSnapshot>? cookies = null;
        if (shareSignIn && SessionBrowser?.Invoke() is BrowserWindow session)
            cookies = await session.GetCookiesAsync();

        var added = new List<BackgroundJob>();
        foreach (var uri in links)
        {
            var job = new BackgroundJob(_nextId++, uri, outputFolder, maxMinutes, shareSignIn) { Cookies = cookies };
            Jobs.Add(job);
            added.Add(job);
        }

        Pump();
        return added;
    }

    public void Stop(BackgroundJob job)
    {
        if (job.State == JobState.Queued)
        {
            job.State = JobState.Cancelled;
            job.Detail = "Removed from the queue";
            job.Cookies = null;
            return;
        }

        if (job.IsActive)
        {
            job.Cancel.Cancel();
            job.Detail = "Stopping…";
        }
    }

    /// <summary>Shows or hides the job's browser so you can see (or help) what it is doing.</summary>
    public void TogglePeek(BackgroundJob job)
    {
        if (job.Window is JobBrowserWindow window && job.CanPeek)
            window.SetPeek(!window.IsPeeking);
    }

    public void StopAll()
    {
        foreach (var job in Jobs.ToList())
            Stop(job);
    }

    public void Remove(BackgroundJob job)
    {
        if (job.IsFinished)
            Jobs.Remove(job);
    }

    public void ClearFinished()
    {
        foreach (var job in Jobs.Where(j => j.IsFinished).ToList())
            Jobs.Remove(job);
    }

    /// <summary>Waits (bounded) for stopped jobs to finish writing their files, e.g. before the app exits.</summary>
    public async Task WaitUntilIdleAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (ActiveCount > 0 && DateTime.UtcNow < deadline)
            await Task.Delay(200);
    }

    private void Pump()
    {
        int running = Jobs.Count(j => j.State is JobState.Starting or JobState.Recording or JobState.Finishing);

        foreach (var job in Jobs.Where(j => j.State == JobState.Queued).ToList())
        {
            if (running >= _maxParallel)
                break;

            running++;
            job.State = JobState.Starting;
            job.Detail = "Opening the page…";
            _ = RunAsync(job);
        }
    }

    private async Task RunAsync(BackgroundJob job)
    {
        JobBrowserWindow? window = null;
        Recorder? recorder = null;

        try
        {
            var ct = job.Cancel.Token;

            window = new JobBrowserWindow(job.Id);
            window.Show();
            job.Window = window;
            await window.StartAsync(job.Uri, job.Cookies, ct);
            job.Cookies = null; // delivered; don't keep sign-in material around any longer than needed

            if (!string.IsNullOrWhiteSpace(window.PageTitle))
                job.Title = CleanTitle(window.PageTitle);

            job.Detail = "Waiting for the video to start…";
            var first = await window.WaitForPlaybackAsync(StartTimeout, ct);

            if (!string.IsNullOrWhiteSpace(window.PageTitle))
                job.Title = CleanTitle(window.PageTitle);

            // The video is already running by now. Freeze it (back at its start) until the recorder is ready,
            // so the file begins at the beginning instead of a second or two in.
            await window.ProbeAsync(PlaybackAction.Hold);

            Directory.CreateDirectory(job.OutputFolder);
            job.OutputPath = NewOutputPath(job);

            var finished = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            recorder = Recorder.CreateRecorder(BuildOptions(window));
            recorder.OnRecordingComplete += (_, _) => finished.TrySetResult(null);
            recorder.OnRecordingFailed += (_, e) => finished.TrySetResult(string.IsNullOrWhiteSpace(e.Error) ? "The recorder failed." : e.Error);
            recorder.Record(job.OutputPath);

            // Give the encoder a moment to take its first frame before the picture starts moving again.
            for (int i = 0; i < 30 && recorder.Status != RecorderStatus.Recording && !finished.Task.IsCompleted; i++)
                await Task.Delay(100, CancellationToken.None);
            await Task.Delay(500, CancellationToken.None);
            await window.ProbeAsync(PlaybackAction.Play);

            var clock = Stopwatch.StartNew();
            job.State = JobState.Recording;
            job.Detail = "Recording";
            ApplyProgress(job, first);

            string? stopReason = null;
            JobState stopState = JobState.Completed;
            string? crash = null;
            int videoMissing = 0;

            while (!finished.Task.IsCompleted)
            {
                await Task.WhenAny(finished.Task, Task.Delay(1000));
                if (finished.Task.IsCompleted)
                    break;

                job.Elapsed = clock.Elapsed;
                job.RefreshFileSize();

                if (ct.IsCancellationRequested)
                {
                    stopReason = "Stopped by you";
                    stopState = JobState.Stopped;
                    break;
                }

                if (job.MaxMinutes > 0 && clock.Elapsed >= TimeSpan.FromMinutes(job.MaxMinutes))
                {
                    stopReason = $"Stopped at the {job.MaxMinutes}-minute limit";
                    break;
                }

                if (window.FailureReason is string failure)
                {
                    crash = failure;
                    break;
                }

                // Also restarts playback if the page paused itself while nobody was watching.
                var probe = await window.ProbeAsync(PlaybackAction.Play);
                ApplyProgress(job, probe);

                videoMissing = probe.Found ? 0 : videoMissing + 1;
                if (videoMissing >= 30)
                {
                    stopReason = "The video is no longer on the page";
                    break;
                }

                if (probe.Found && !probe.Ad && (probe.Ended || (probe.Duration > 0 && probe.Time >= probe.Duration - 0.5)))
                {
                    stopReason = "Video finished";
                    break;
                }
            }

            job.State = JobState.Finishing;
            job.Detail = "Saving the file…";
            if (!finished.Task.IsCompleted)
                recorder.Stop();

            var result = await Task.WhenAny(finished.Task, Task.Delay(TimeSpan.FromSeconds(60)));
            job.Elapsed = clock.Elapsed;
            job.RefreshFileSize();

            if (result != finished.Task)
                throw new TimeoutException("The recorder did not finish saving the file within a minute.");

            if (finished.Task.Result is string recorderError)
                throw new InvalidOperationException(recorderError);

            if (crash is not null)
                throw new InvalidOperationException(crash + " The recording so far was saved.");

            job.Progress = job.HasProgress && stopState == JobState.Completed && stopReason == "Video finished" ? 1 : job.Progress;
            job.State = stopState;
            job.Detail = stopReason ?? "Recording finished";
        }
        catch (OperationCanceledException)
        {
            job.State = recorder is null ? JobState.Cancelled : JobState.Stopped;
            job.Detail = recorder is null ? "Cancelled before recording started" : "Stopped by you";
        }
        catch (Exception ex)
        {
            job.State = JobState.Failed;
            job.Detail = ex.Message;
        }
        finally
        {
            job.Cookies = null;
            job.Window = null;
            job.RefreshFileSize();
            try { recorder?.Dispose(); } catch (Exception) { /* nothing more to save */ }
            window?.Shutdown();
            Pump();
        }
    }

    /// <summary>"Some lesson - YouTube" is a long, repetitive file name; keep just the lesson.</summary>
    private static string CleanTitle(string title) =>
        title.EndsWith(" - YouTube", StringComparison.Ordinal) ? title[..^" - YouTube".Length] : title;

    private static void ApplyProgress(BackgroundJob job, PlaybackProbe probe)
    {
        if (probe.Found && probe.Duration > 0)
        {
            job.HasProgress = true;
            job.Progress = Math.Clamp(probe.Time / probe.Duration, 0, 1);
        }
        else
        {
            job.HasProgress = false; // live stream, or the page doesn't say how long the video is
        }
    }

    private static RecorderOptions BuildOptions(JobBrowserWindow window)
    {
        // Audio is taken from this window's own browser process (and its helpers), not from the speakers, so
        // jobs running side by side each end up with only their own sound.
        var audio = new List<AudioSourceBase> { new ProcessAudioSource { ProcessId = window.BrowserProcessId } };

        return new RecorderOptions
        {
            SourceOptions = new SourceOptions
            {
                RecordingSources = new List<RecordingSourceBase>
                {
                    new WindowRecordingSource(window.Handle) { IsCursorCaptureEnabled = false, IsBorderRequired = false }
                }
            },
            AudioOptions = new AudioOptions { IsAudioEnabled = true, AudioSources = audio },
            // Fragmented MP4 stays playable even if the app or the machine dies mid-recording. A fixed frame rate repeats
            // the last picture while the page is still (paused video, slides, the frozen start), so the picture keeps the
            // same clock as the sound; without it the video would begin when the first frame arrives and drift from the audio.
            VideoEncoderOptions = new VideoEncoderOptions { Framerate = 30, IsFragmentedMp4Enabled = true, IsFixedFramerate = true }
        };
    }

    private static string NewOutputPath(BackgroundJob job)
    {
        string name = string.Concat(job.Title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (name.Length > 80)
            name = name[..80].TrimEnd();
        if (name.Length == 0)
            name = "recording";

        return Path.Combine(job.OutputFolder, $"{job.Id:00} - {name} - {DateTime.Now:yyyyMMdd-HHmmss}.mp4");
    }
}

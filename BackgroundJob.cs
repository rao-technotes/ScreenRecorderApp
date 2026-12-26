using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace ScreenRecorderApp;

public enum JobState { Queued, Starting, Recording, Finishing, Completed, Stopped, Failed, Cancelled }

/// <summary>One link being recorded in the background. Everything the status list shows lives here.</summary>
public sealed class BackgroundJob : INotifyPropertyChanged
{
    private JobState _state = JobState.Queued;
    private string _detail = "Waiting for a free slot";
    private string _title;
    private string? _outputPath;
    private long _fileSize;
    private TimeSpan _elapsed;
    private double _progress;
    private bool _hasProgress;

    public BackgroundJob(int id, Uri uri, string outputFolder, int maxMinutes, bool shareSignIn)
    {
        Id = id;
        Uri = uri;
        _title = uri.Host + uri.AbsolutePath.TrimEnd('/');
        OutputFolder = outputFolder;
        MaxMinutes = maxMinutes;
        ShareSignIn = shareSignIn;
    }

    public int Id { get; }
    public Uri Uri { get; }
    public string OutputFolder { get; }
    public int MaxMinutes { get; }
    public bool ShareSignIn { get; }

    /// <summary>Sign-in cookies copied from the session browser if the user opted in. Held in memory here and dropped once used.</summary>
    public IReadOnlyList<CookieSnapshot>? Cookies { get; set; }

    /// <summary>The job's hidden browser while it exists, so it can be shown on request.</summary>
    public JobBrowserWindow? Window { get; set; }

    /// <summary>Cancelling asks the job to stop; a running recording is finalized and kept, not thrown away.</summary>
    public CancellationTokenSource Cancel { get; } = new();

    public JobState State
    {
        get => _state;
        set
        {
            if (Set(ref _state, value))
            {
                Notify(nameof(StateText));
                Notify(nameof(IsActive));
                Notify(nameof(IsFinished));
                Notify(nameof(CanOpen));
                Notify(nameof(CanPlay));
                Notify(nameof(CanPeek));
            }
        }
    }

    public string Detail { get => _detail; set => Set(ref _detail, value); }

    public string Title { get => _title; set => Set(ref _title, value); }

    public string? OutputPath
    {
        get => _outputPath;
        set
        {
            if (Set(ref _outputPath, value))
                Notify(nameof(CanOpen));
        }
    }

    public long FileSize
    {
        get => _fileSize;
        private set
        {
            if (Set(ref _fileSize, value))
                Notify(nameof(SizeText));
        }
    }

    public TimeSpan Elapsed
    {
        get => _elapsed;
        set
        {
            if (Set(ref _elapsed, value))
                Notify(nameof(ElapsedText));
        }
    }

    /// <summary>How far through the video playback is (0–1). Only meaningful when <see cref="HasProgress"/>.</summary>
    public double Progress { get => _progress; set => Set(ref _progress, value); }

    /// <summary>False for live streams and pages that never report a duration.</summary>
    public bool HasProgress { get => _hasProgress; set => Set(ref _hasProgress, value); }

    public string StateText => State.ToString();
    public string ElapsedText => Elapsed.ToString(@"hh\:mm\:ss");
    public string SizeText => FileSize <= 0 ? "" : FormatSize(FileSize);

    /// <summary>Queued, starting, recording or finishing: it still occupies (or is waiting for) a slot.</summary>
    public bool IsActive => State is JobState.Queued or JobState.Starting or JobState.Recording or JobState.Finishing;

    public bool IsFinished => !IsActive;

    public bool CanOpen => OutputPath is not null && File.Exists(OutputPath);

    /// <summary>The hidden browser exists (and can be shown) while the job is starting or recording.</summary>
    public bool CanPeek => State is JobState.Starting or JobState.Recording;

    /// <summary>Only a finished file is worth playing; one still being written is incomplete.</summary>
    public bool CanPlay => IsFinished && CanOpen;

    /// <summary>Re-reads the file size from disk; called once a second while recording.</summary>
    public void RefreshFileSize()
    {
        if (OutputPath is null)
            return;

        try
        {
            FileSize = new FileInfo(OutputPath).Length;
        }
        catch (IOException)
        {
            // the encoder may hold the file open for a moment; the next tick will get it
        }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:0.0} MB",
        _ => $"{bytes / 1024.0 / 1024.0 / 1024.0:0.00} GB"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        Notify(name);
        return true;
    }
}

namespace BoldReports.Convertor.CrystalReportToSSRS.Web;

/// <summary>The state of a conversion job.</summary>
public enum JobState
{
    /// <summary>Waiting for the converter (one conversion runs at a time).</summary>
    Queued,

    /// <summary>The converter is running.</summary>
    Running,

    /// <summary>The converter ended with exit code 0 or 2.</summary>
    Finished,

    /// <summary>The converter could not run or ended with another exit code.</summary>
    Failed,
}

/// <summary>One upload and its conversion: the folders, the state and the converter's output lines.</summary>
public sealed class ConversionJob
{
    private readonly object gate = new();
    private readonly List<string> lines = [];
    private JobState state = JobState.Queued;
    private int? exitCode;
    private string? message;
    private DateTimeOffset? started;
    private DateTimeOffset? ended;

    internal ConversionJob(Guid id, string folder)
    {
        Id = id;
        Folder = folder;
        InputFolder = Path.Combine(folder, "input");
        OutputFolder = Path.Combine(folder, "output");
    }

    /// <summary>The job id.</summary>
    public Guid Id { get; }

    /// <summary>The job folder (holds <c>input</c>, <c>output</c> and the download zip).</summary>
    public string Folder { get; }

    /// <summary>The folder the uploaded reports are saved in.</summary>
    public string InputFolder { get; }

    /// <summary>The folder the converter writes to.</summary>
    public string OutputFolder { get; }

    /// <summary>The current state.</summary>
    public JobState State
    {
        get
        {
            lock (gate)
            {
                return state;
            }
        }
    }

    /// <summary>The converter's exit code, once it ended.</summary>
    public int? ExitCode
    {
        get
        {
            lock (gate)
            {
                return exitCode;
            }
        }
    }

    /// <summary>A short message about the outcome.</summary>
    public string? Message
    {
        get
        {
            lock (gate)
            {
                return message;
            }
        }
    }

    /// <summary>When the converter started.</summary>
    public DateTimeOffset? Started
    {
        get
        {
            lock (gate)
            {
                return started;
            }
        }
    }

    /// <summary>When the job ended.</summary>
    public DateTimeOffset? Ended
    {
        get
        {
            lock (gate)
            {
                return ended;
            }
        }
    }

    /// <summary>Whether the job is finished or failed.</summary>
    public bool HasEnded => State is JobState.Finished or JobState.Failed;

    /// <summary>A copy of the output lines captured so far.</summary>
    /// <returns>The lines in the order they arrived.</returns>
    public IReadOnlyList<string> GetLines()
    {
        lock (gate)
        {
            return lines.ToArray();
        }
    }

    internal void AddLine(string line)
    {
        lock (gate)
        {
            lines.Add(line);
        }
    }

    internal void MarkRunning()
    {
        lock (gate)
        {
            state = JobState.Running;
            started = DateTimeOffset.Now;
        }
    }

    internal void End(JobState endState, int? code, string text)
    {
        lock (gate)
        {
            state = endState;
            exitCode = code;
            message = text;
            ended = DateTimeOffset.Now;
        }
    }
}

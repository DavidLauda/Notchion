namespace Notchion;

internal sealed class FocusSession
{
    public int Minutes { get; private set; } = 25;
    public bool Break { get; private set; }
    public bool Running { get; private set; }
    public bool Paused { get; private set; }
    public bool Finished { get; private set; }
    public DateTime Deadline { get; private set; }
    private TimeSpan pausedAt;

    public string Label => Break ? "Break" : "Focus";

    public TimeSpan Remaining(DateTime now)
    {
        if (Paused) return pausedAt;
        if (!Running) return Finished ? TimeSpan.Zero : TimeSpan.FromMinutes(Minutes);
        if (now < Deadline) return Deadline - now;
        Running = false;
        Finished = true;
        return TimeSpan.Zero;
    }

    public string Clock(DateTime now)
    {
        int seconds = (int)Math.Ceiling(Remaining(now).TotalSeconds);
        return $"{seconds / 60:00}:{seconds % 60:00}";
    }

    public void Start(DateTime now, int minutes, bool isBreak)
    {
        if (minutes is < 1 or > 99) throw new ArgumentOutOfRangeException(nameof(minutes));
        Minutes = minutes;
        Break = isBreak;
        Deadline = now.AddMinutes(minutes);
        Running = true;
        Paused = Finished = false;
    }

    public void Toggle(DateTime now)
    {
        if (Running)
        {
            pausedAt = Remaining(now);
            if (Finished) return;
            Running = false;
            Paused = true;
        }
        else if (Paused)
        {
            Deadline = now + pausedAt;
            Running = true;
            Paused = false;
        }
    }

    public void Reset() => Running = Paused = Finished = false;
}

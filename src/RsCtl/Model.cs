using System.Globalization;

namespace RsCtl;

/// <summary>A process, identified by pid and start time because Windows reuses pids.</summary>
internal sealed record ProcessRef(int Pid, DateTime StartUtc)
{
  public bool IsSameAs(ProcessRef other) =>
      Pid == other.Pid && (StartUtc - other.StartUtc).Duration() < TimeSpan.FromSeconds(1);
}

/// <summary>Who started a RobotStudio: normally a Claude Code chat, told apart by its session id.</summary>
internal sealed record Owner(string? Id, ProcessRef? Process)
{
  public static Owner FromEnvironment()
  {
    var id = NullIfBlank(Environment.GetEnvironmentVariable("RSCTL_OWNER"))
        ?? NullIfBlank(Environment.GetEnvironmentVariable("CLAUDE_CODE_SESSION_ID"));

    ProcessRef? process = null;
    if (int.TryParse(Environment.GetEnvironmentVariable("CLAUDE_PID"), CultureInfo.InvariantCulture, out var pid))
    {
      try
      {
        using var claude = System.Diagnostics.Process.GetProcessById(pid);
        process = new ProcessRef(pid, claude.StartTime.ToUniversalTime());
      }
      catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
      {
        // The owner is still known by its id; only "abandoned" can't be told.
      }
    }

    return new Owner(id, process);
  }

  private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>One RobotStudio started by rsctl. Stored as one file per instance.</summary>
internal sealed record Instance
{
  public required string Id { get; init; }
  public required ProcessRef Process { get; init; }
  public required Owner Owner { get; init; }
  public string? StationPath { get; init; }
  public string? AddinPath { get; init; }

  /// <summary>File name only: RobotStudio moves a live log from UsageLogs to ErrorLogs when an error occurs.</summary>
  public string? LogFileName { get; init; }
  public string? LogSessionId { get; init; }
  public DateTime? ClosedUtc { get; init; }
}

internal enum InstanceState
{
  Running,
  /// <summary>Still running, but the Claude process that started it is gone.</summary>
  Abandoned,
  Closed,
  /// <summary>Running, but not started by rsctl.</summary>
  Unknown,
}

internal sealed record InstanceView(
    string? Id,
    InstanceState State,
    int Pid,
    DateTime StartUtc,
    string? Owner,
    bool Mine,
    string? StationPath,
    string? AddinPath,
    string? LogPath);

internal sealed record StopResult(string Id, bool WasRunning, bool Killed, string? SavedLogPath);

/// <summary>An expected failure whose message is meant for the person or agent running the command.</summary>
internal sealed class RsCtlException(string message) : Exception(message);

internal sealed record RsCtlPaths(string Home, string UsageLogs, string ErrorLogs)
{
  public string Instances => Path.Combine(Home, "instances");
  public string SavedLogs => Path.Combine(Home, "logs");
  public string StartLock => Path.Combine(Home, "start.lock");

  public static RsCtlPaths Default()
  {
    var logs = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ABB", "RobotStudio");
    return new RsCtlPaths(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rsctl"),
        Path.Combine(logs, "UsageLogs"),
        Path.Combine(logs, "ErrorLogs"));
  }
}

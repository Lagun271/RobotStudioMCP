namespace RsCtl.Tests;

/// <summary>Plays RobotStudio: each start creates a log in UsageLogs that the new process holds open.</summary>
internal sealed class FakeRobotStudioSystem(RsCtlPaths paths) : IRobotStudioSystem
{
  private readonly Lock _gate = new();
  private readonly List<ProcessRef> _running = [];
  private readonly Dictionary<string, ProcessRef> _logHolders = [];
  private int _nextPid = 100;

  public List<string> StartedWith { get; } = [];
  public bool CreatesLog { get; set; } = true;
  public bool ExitsAtOnce { get; set; }
  public bool ShowsSaveDialog { get; set; }

  public string? FindRobotStudioExe() => "RobotStudio.exe";

  public ProcessRef Start(string exePath, string arguments)
  {
    lock (_gate)
    {
      ClearFinishedLogs();
      StartedWith.Add(arguments);
      var process = AddProcess();
      if (ExitsAtOnce) _running.Remove(process);
      else if (CreatesLog) CreateLog(process);
      return process;
    }
  }

  public ProcessRef AddProcess() => AddProcess(_nextPid++, DateTime.UtcNow);

  public ProcessRef AddProcess(int pid, DateTime startUtc)
  {
    var process = new ProcessRef(pid, startUtc);
    _running.Add(process);
    return process;
  }

  public string CreateLog(ProcessRef process)
  {
    Directory.CreateDirectory(paths.UsageLogs);
    var name = $"RobotStudio-{process.Pid}.rslog";
    File.WriteAllLines(Path.Combine(paths.UsageLogs, name),
        ["RobotStudioUsage|V1", "----HEADER BEGIN----", $"SessionId=session-{process.Pid}", "----HEADER END----", $"log of {process.Pid}"]);
    _logHolders[name] = process;
    return name;
  }

  /// <summary>What RobotStudio does to a live log at the first error.</summary>
  public void MoveLogToErrorLogs(string name)
  {
    Directory.CreateDirectory(paths.ErrorLogs);
    File.Move(Path.Combine(paths.UsageLogs, name), Path.Combine(paths.ErrorLogs, name));
  }

  public void Exit(int pid) => _running.RemoveAll(p => p.Pid == pid);

  public bool IsRunning(ProcessRef process)
  {
    lock (_gate) return _running.Any(process.IsSameAs);
  }

  public IReadOnlyList<ProcessRef> RunningRobotStudios() => [.. _running.Where(p => p.Pid < 1000)];

  public IReadOnlyList<ProcessRef> HoldersOf(string path)
  {
    lock (_gate)
    {
      return _logHolders.TryGetValue(Path.GetFileName(path), out var holder) && _running.Contains(holder) ? [holder] : [];
    }
  }

  public bool RequestClose(ProcessRef process)
  {
    if (!ShowsSaveDialog) Exit(process.Pid);
    return true;
  }

  public void Kill(ProcessRef process) => Exit(process.Pid);

  public ProcessRef AddClaude(int pid) => AddProcess(pid, DateTime.UtcNow);

  private void ClearFinishedLogs()
  {
    foreach (var (name, _) in _logHolders.Where(l => !_running.Contains(l.Value)))
    {
      File.Delete(Path.Combine(paths.UsageLogs, name));
    }
  }
}

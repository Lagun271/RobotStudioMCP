namespace RsCtl;

/// <summary>The four commands: start, list, log and stop.</summary>
internal sealed class InstanceManager(IRobotStudioSystem system, RsCtlPaths paths, Owner me)
{
  private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
  private static readonly TimeSpan KeepClosed = TimeSpan.FromDays(14);

  private readonly InstanceStore _store = new(paths);
  private readonly LogFiles _logs = new(paths);

  /// <summary>
  /// Starts a new RobotStudio and waits until its log is known. <paramref name="onStarted"/> gets the instance
  /// as soon as the process exists, so a debugger can attach before add-ins load. One start at a time: log file
  /// names only have whole seconds, so two simultaneous starts could otherwise end up with the same name.
  /// </summary>
  public async Task<InstanceView> StartAsync(
      string? stationPath, string? addinPath, string? exePath, TimeSpan logTimeout,
      Action<InstanceView>? onStarted = null, bool loadAddins = true, CancellationToken cancellationToken = default)
  {
    stationPath = ExistingFile(stationPath, "station");
    addinPath = ExistingFile(addinPath, "add-in");
    exePath = ExistingFile(exePath, "RobotStudio.exe") ?? system.FindRobotStudioExe()
        ?? throw new RsCtlException("RobotStudio.exe was not found. Give its path with --exe.");

    using var startLock = await _store.LockAsync(logTimeout + TimeSpan.FromSeconds(30), cancellationToken);

    // Also saves the logs of instances closed by hand, before the new RobotStudio removes them.
    foreach (var old in Refresh().Where(i => i.ClosedUtc < DateTime.UtcNow - KeepClosed))
    {
      File.Delete(_logs.SavedPath(old));
      _store.Delete(old.Id);
    }

    var instance = new Instance
    {
      Id = _store.NextId(),
      Process = system.Start(exePath, Arguments(stationPath, addinPath, loadAddins)),
      Owner = me,
      StationPath = stationPath,
      AddinPath = addinPath,
    };
    _store.Save(instance); // At once: the owner can't be worked out from Windows afterwards.
    onStarted?.Invoke(View(instance));

    var deadline = DateTime.UtcNow + logTimeout;
    while (instance.LogFileName is null && DateTime.UtcNow < deadline)
    {
      if (!system.IsRunning(instance.Process))
      {
        _store.Delete(instance.Id);
        throw new RsCtlException("RobotStudio closed again before it had created a log.");
      }

      instance = LinkLog(instance);
      if (instance.LogFileName is null) await Task.Delay(PollInterval, cancellationToken);
    }

    return View(instance);
  }

  /// <summary>Everything running, also RobotStudio that rsctl did not start.</summary>
  public IReadOnlyList<InstanceView> List(bool includeClosed)
  {
    var instances = Refresh();
    var known = instances.Where(i => includeClosed || i.ClosedUtc is null).Select(View);
    var unknown = system.RunningRobotStudios()
        .Where(p => !instances.Any(i => i.Process.IsSameAs(p)))
        .Select(p => new InstanceView(null, InstanceState.Unknown, p.Pid, p.StartUtc, null, false, null, null, FindLogOf(p)));
    return [.. known, .. unknown];
  }

  public string FindLog(string id)
  {
    var instance = Get(id);
    return _logs.Find(instance) ?? throw new RsCtlException(
        instance.LogFileName is null
            ? $"{instance.Id} has no log that can be tied to it."
            : $"The log of {instance.Id} ({instance.LogFileName}) is gone.");
  }

  public string SaveLog(string id, string folder)
  {
    FindLog(id); // Explains why, if there is none.
    return _logs.CopyTo(Get(id), folder) ?? throw new RsCtlException($"The log of {id} is gone.");
  }

  /// <summary>Closes one instance. Never touches one that another owner started unless <paramref name="force"/>.</summary>
  public async Task<StopResult> StopAsync(
      string id, bool kill, bool force, TimeSpan timeout, string? saveTo = null, CancellationToken cancellationToken = default)
  {
    var instance = Get(id);
    if (instance.ClosedUtc is not null) return new StopResult(instance.Id, false, false, SaveLogs());

    if (!IsMine(instance) && !force)
    {
      throw new RsCtlException(
          $"{instance.Id} was started by {instance.Owner.Id ?? "someone without an owner id"}, not by you. " +
          "Nothing was closed. Use --force only if the person in charge has said it may be closed.");
    }

    if (saveTo is not null) Directory.CreateDirectory(saveTo); // Fail before closing, not after.

    // Before closing too, in case another RobotStudio starts and clears finished logs right after.
    _logs.SaveCopy(instance);

    system.RequestClose(instance.Process);
    var closed = await WaitForExitAsync(instance.Process, timeout, cancellationToken);
    var killed = false;
    if (!closed)
    {
      if (!kill)
      {
        throw new RsCtlException(
            $"{instance.Id} did not close within {timeout.TotalSeconds:0} s and is still running. It may be asking whether to save. " +
            "Use --kill to end it without saving.");
      }

      system.Kill(instance.Process);
      killed = true;
      if (!await WaitForExitAsync(instance.Process, TimeSpan.FromSeconds(10), cancellationToken))
      {
        throw new RsCtlException($"{instance.Id} could not be ended and is still running.");
      }
    }

    // Our own copy first, so that a failing --save-to can be tried again.
    _logs.SaveCopy(instance);
    _store.Save(instance with { ClosedUtc = DateTime.UtcNow });
    return new StopResult(instance.Id, true, killed, SaveLogs());

    string? SaveLogs()
    {
      var own = _logs.SaveCopy(instance);
      return saveTo is null ? own : _logs.CopyTo(instance, saveTo);
    }
  }

  internal static string Arguments(string? stationPath, string? addinPath, bool loadAddins)
  {
    var parts = new List<string>();
    if (stationPath is not null) parts.Add($"\"{stationPath}\"");
    if (addinPath is not null) parts.Add($"/addin:\"{addinPath}\"");
    if (loadAddins) parts.Add("/LoadAddins");
    return string.Join(' ', parts);
  }

  private Instance Get(string id) =>
      Refresh().FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase))
      ?? throw new RsCtlException($"There is no instance '{id}'. Run 'rsctl list' to see them.");

  /// <summary>Brings the stored instances up to date with what is actually running.</summary>
  private List<Instance> Refresh()
  {
    var result = new List<Instance>();
    foreach (var stored in _store.Load())
    {
      var instance = stored;
      if (instance.ClosedUtc is null)
      {
        if (system.IsRunning(instance.Process))
        {
          if (instance.LogFileName is null) instance = LinkLog(instance);
          // A resumed chat keeps its id but runs in a new Claude process.
          if (IsMine(instance) && me.Process is not null && instance.Owner != me) instance = instance with { Owner = me };
        }
        else
        {
          _logs.SaveCopy(instance);
          instance = instance with { ClosedUtc = DateTime.UtcNow };
        }

        if (instance != stored) _store.Save(instance);
      }

      result.Add(instance);
    }

    return result;
  }

  private Instance LinkLog(Instance instance)
  {
    if (FindLogOf(instance.Process) is not { } path || LogFiles.ReadSessionId(path) is not { } sessionId) return instance;
    var linked = instance with { LogFileName = Path.GetFileName(path), LogSessionId = sessionId };
    _store.Save(linked);
    return linked;
  }

  private string? FindLogOf(ProcessRef process) =>
      _logs.WrittenSince(process.StartUtc).FirstOrDefault(path => system.HoldersOf(path).Any(process.IsSameAs));

  private async Task<bool> WaitForExitAsync(ProcessRef process, TimeSpan timeout, CancellationToken cancellationToken)
  {
    var deadline = DateTime.UtcNow + timeout;
    while (system.IsRunning(process))
    {
      if (DateTime.UtcNow >= deadline) return false;
      await Task.Delay(PollInterval, cancellationToken);
    }

    return true;
  }

  private bool IsMine(Instance instance) => instance.Owner.Id == me.Id;

  private InstanceView View(Instance i)
  {
    var state = i.ClosedUtc is not null ? InstanceState.Closed
        : i.Owner.Process is { } owner && !system.IsRunning(owner) ? InstanceState.Abandoned
        : InstanceState.Running;
    return new InstanceView(
        i.Id, state, i.Process.Pid, i.Process.StartUtc, i.Owner.Id, IsMine(i), i.StationPath, i.AddinPath, _logs.Find(i));
  }

  private static string? ExistingFile(string? path, string what)
  {
    if (string.IsNullOrWhiteSpace(path)) return null;
    var full = Path.GetFullPath(path);
    return File.Exists(full) ? full : throw new RsCtlException($"The {what} file was not found: {full}");
  }
}

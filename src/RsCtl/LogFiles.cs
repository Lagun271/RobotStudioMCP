namespace RsCtl;

/// <summary>Finds and reads RobotStudio's shared .rslog files without blocking RobotStudio from writing or moving them.</summary>
internal sealed class LogFiles(RsCtlPaths paths)
{
  /// <summary>
  /// Logs that can belong to a process started at <paramref name="startUtc"/>. Only narrows the search, with some
  /// slack since file times are less exact than process times; the caller checks who has the file open.
  /// </summary>
  public IEnumerable<string> WrittenSince(DateTime startUtc)
  {
    var from = startUtc - TimeSpan.FromSeconds(5);
    foreach (var folder in new[] { paths.UsageLogs, paths.ErrorLogs })
    {
      if (!Directory.Exists(folder)) continue;
      foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.rslog"))
      {
        if (file.LastWriteTimeUtc >= from || file.CreationTimeUtc >= from) yield return file.FullName;
      }
    }
  }

  /// <summary>The instance's log wherever it is now: RobotStudio's folders first, then the copy rsctl saved.</summary>
  public string? Find(Instance instance)
  {
    if (instance.LogFileName is null) return null;

    string[] candidates =
    [
      Path.Combine(paths.UsageLogs, instance.LogFileName),
      Path.Combine(paths.ErrorLogs, instance.LogFileName),
      SavedPath(instance),
    ];
    return candidates.FirstOrDefault(c => ReadSessionId(c) is { } id && id == instance.LogSessionId);
  }

  public string SavedPath(Instance instance) => Path.Combine(paths.SavedLogs, instance.Id + ".rslog");

  /// <summary>Copies the log, because RobotStudio removes finished logs when the next RobotStudio starts.</summary>
  public string? SaveCopy(Instance instance)
  {
    var saved = SavedPath(instance);
    try
    {
      if (Find(instance) is { } source && source != saved)
      {
        Directory.CreateDirectory(paths.SavedLogs);
        var temp = $"{saved}.{Guid.NewGuid():N}.tmp";
        using (var input = OpenShared(source))
        using (var output = File.Create(temp))
        {
          input.CopyTo(output);
        }

        File.Move(temp, saved, overwrite: true);
      }
    }
    catch (IOException)
    {
      // Moved or removed while copying. An earlier copy, if any, still stands.
    }

    return File.Exists(saved) ? saved : null;
  }

  /// <summary>Copies the log to a folder of the user's choice, under the name RobotStudio gave it.</summary>
  public string? CopyTo(Instance instance, string folder)
  {
    if (Find(instance) is not { } source) return null;
    var target = Path.Combine(Path.GetFullPath(folder), instance.LogFileName!);
    if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return target;
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    using var input = OpenShared(source);
    using var output = File.Create(target);
    input.CopyTo(output);
    return target;
  }

  public static string? ReadSessionId(string path)
  {
    const string key = "SessionId=";
    try
    {
      using var reader = new StreamReader(OpenShared(path));
      while (reader.ReadLine() is { } line)
      {
        if (line.StartsWith(key, StringComparison.Ordinal)) return line[key.Length..].Trim();
        if (line.StartsWith("----HEADER END", StringComparison.Ordinal)) return null;
      }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      // Not there (any more): the caller looks in the next place or tries again.
    }

    return null;
  }

  public static IEnumerable<string> ReadLines(string path)
  {
    using var reader = new StreamReader(OpenShared(path));
    while (reader.ReadLine() is { } line) yield return line;
  }

  private static FileStream OpenShared(string path) =>
      new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}

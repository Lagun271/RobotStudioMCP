using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace RsCtl;

[SupportedOSPlatform("windows")]
internal sealed class WindowsRobotStudioSystem : IRobotStudioSystem
{
  public string? FindRobotStudioExe()
  {
    var abb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "ABB");
    if (!Directory.Exists(abb)) return null;
    return Directory.EnumerateDirectories(abb, "RobotStudio 20*")
        .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
        .Select(d => Path.Combine(d, "Bin", "RobotStudio.exe"))
        .FirstOrDefault(File.Exists);
  }

  public ProcessRef Start(string exePath, string arguments)
  {
    // ShellExecute, because a directly created child inherits our output pipe, and whoever reads
    // rsctl's output would then wait until RobotStudio closes.
    using var process = Process.Start(new ProcessStartInfo
    {
      FileName = exePath,
      Arguments = arguments,
      UseShellExecute = true,
      WorkingDirectory = Path.GetDirectoryName(exePath),
    }) ?? throw new RsCtlException("Windows did not report which process was started.");
    return new ProcessRef(process.Id, process.StartTime.ToUniversalTime());
  }

  public bool IsRunning(ProcessRef process)
  {
    using var live = Open(process);
    return live is not null;
  }

  public IReadOnlyList<ProcessRef> RunningRobotStudios()
  {
    var found = new List<ProcessRef>();
    foreach (var process in Process.GetProcessesByName("RobotStudio"))
    {
      using (process)
      {
        try
        {
          found.Add(new ProcessRef(process.Id, process.StartTime.ToUniversalTime()));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
          // Exited while being listed.
        }
      }
    }

    return found;
  }

  public bool RequestClose(ProcessRef process)
  {
    using var live = Open(process);
    return live is not null && live.CloseMainWindow();
  }

  public void Kill(ProcessRef process)
  {
    using var live = Open(process);
    live?.Kill();
  }

  private static Process? Open(ProcessRef process)
  {
    Process? candidate = null;
    try
    {
      candidate = Process.GetProcessById(process.Pid);
      if (!candidate.HasExited && process.IsSameAs(new ProcessRef(candidate.Id, candidate.StartTime.ToUniversalTime())))
      {
        return candidate;
      }
    }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
    {
      // Not running.
    }

    candidate?.Dispose();
    return null;
  }

  // Windows Restart Manager. Only its listing part is used; it never closes or restarts anything here.
  public IReadOnlyList<ProcessRef> HoldersOf(string path)
  {
    const int moreData = 234;
    var key = new char[33];
    if (RmStartSession(out var session, 0, key) != 0) return [];
    try
    {
      if (RmRegisterResources(session, 1, [path], 0, null, 0, null) != 0) return [];

      var infos = Array.Empty<RmProcessInfo>();
      while (true)
      {
        var count = (uint)infos.Length;
        uint reasons = 0;
        var result = RmGetList(session, out var needed, ref count, infos.Length == 0 ? null : infos, ref reasons);
        if (result == moreData)
        {
          infos = new RmProcessInfo[needed];
          continue;
        }

        return result == 0 ? [.. infos.Take((int)count).Select(ToRef)] : [];
      }
    }
    finally
    {
      _ = RmEndSession(session);
    }
  }

  private static ProcessRef ToRef(RmProcessInfo info)
  {
    var ticks = ((long)info.StartTime.dwHighDateTime << 32) | (uint)info.StartTime.dwLowDateTime;
    return new ProcessRef(info.ProcessId, DateTime.FromFileTimeUtc(ticks));
  }

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  private struct RmProcessInfo
  {
    public int ProcessId;
    public FileTime StartTime;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceShortName;
    public int ApplicationType;
    public uint AppStatus;
    public uint TerminalSessionId;
    [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
  }

  [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
  private static extern int RmStartSession(out uint session, int flags, [Out] char[] key);

  [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
  private static extern int RmRegisterResources(
      uint session, uint fileCount, string[] files, uint appCount, [In] RmUniqueProcess[]? apps, uint serviceCount, string[]? services);

  [DllImport("rstrtmgr.dll")]
  private static extern int RmGetList(
      uint session, out uint needed, ref uint count, [In, Out] RmProcessInfo[]? infos, ref uint rebootReasons);

  [DllImport("rstrtmgr.dll")]
  private static extern int RmEndSession(uint session);

  [StructLayout(LayoutKind.Sequential)]
  private struct RmUniqueProcess
  {
    public int ProcessId;
    public FileTime StartTime;
  }
}

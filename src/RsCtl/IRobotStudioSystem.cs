namespace RsCtl;

/// <summary>Everything rsctl asks of Windows, so the rest can be tested without RobotStudio.</summary>
internal interface IRobotStudioSystem
{
  string? FindRobotStudioExe();
  ProcessRef Start(string exePath, string arguments);
  bool IsRunning(ProcessRef process);
  IReadOnlyList<ProcessRef> RunningRobotStudios();

  /// <summary>The processes that have the file open.</summary>
  IReadOnlyList<ProcessRef> HoldersOf(string path);

  /// <summary>Asks the main window to close, as a user would. False if it could not be asked.</summary>
  bool RequestClose(ProcessRef process);
  void Kill(ProcessRef process);
}

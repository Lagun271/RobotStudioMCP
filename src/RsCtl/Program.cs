using RsCtl;

if (!OperatingSystem.IsWindows())
{
  Console.Error.WriteLine("rsctl only runs on Windows, where RobotStudio runs.");
  return 1;
}

var manager = new InstanceManager(new WindowsRobotStudioSystem(), RsCtlPaths.Default(), Owner.FromEnvironment());
return await CommandLine.Build(manager, Console.Out, Console.Error).Parse(args).InvokeAsync();

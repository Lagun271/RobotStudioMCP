using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace RsCtl.Tests;

[TestClass]
public sealed class InstanceManagerTests
{
  private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);
  private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

  private string _root = null!;
  private RsCtlPaths _paths = null!;
  private FakeRobotStudioSystem _system = null!;
  private InstanceManager _chatA = null!;
  private InstanceManager _chatB = null!;

  [TestInitialize]
  public void Setup()
  {
    _root = Directory.CreateTempSubdirectory("rsctl-test-").FullName;
    _paths = new RsCtlPaths(Path.Combine(_root, "home"), Path.Combine(_root, "UsageLogs"), Path.Combine(_root, "ErrorLogs"));
    _system = new FakeRobotStudioSystem(_paths);
    _chatA = Chat("chat-a", 1001);
    _chatB = Chat("chat-b", 1002);
  }

  [TestCleanup]
  public void Cleanup() => Directory.Delete(_root, recursive: true);

  private InstanceManager Chat(string id, int claudePid) => new(_system, _paths, new Owner(id, _system.AddClaude(claudePid)));

  private static Task<InstanceView> Start(InstanceManager chat) => chat.StartAsync(null, null, null, Long);

  [TestMethod]
  public async Task Start_TwoChatsAtOnce_EachGetsItsOwnProcessAndLog()
  {
    var started = await Task.WhenAll(Start(_chatA), Start(_chatB));

    CollectionAssert.AreEquivalent(new[] { "rs-1", "rs-2" }, started.Select(s => s.Id).ToArray());
    foreach (var s in started) StringAssert.EndsWith(s.LogPath, $"RobotStudio-{s.Pid}.rslog");
    Assert.AreNotEqual(started[0].Pid, started[1].Pid);
  }

  [TestMethod]
  public async Task Start_PassesStationAndAddinToRobotStudio()
  {
    var station = Path.Combine(_root, "my cell.rsstn");
    var addin = Path.Combine(_root, "my.rsaddin");
    File.WriteAllText(station, "");
    File.WriteAllText(addin, "");

    await _chatA.StartAsync(station, addin, null, Long);

    Assert.AreEqual($"\"{station}\" /addin:\"{addin}\" /LoadAddins", _system.StartedWith.Single());
  }

  [TestMethod]
  public async Task Start_MissingStation_StartsNothing()
  {
    await Assert.ThrowsExceptionAsync<RsCtlException>(() => _chatA.StartAsync(Path.Combine(_root, "none.rsstn"), null, null, Long));
    Assert.AreEqual(0, _system.StartedWith.Count);
  }

  [TestMethod]
  public async Task Start_RobotStudioExitsBeforeItsLog_FailsAndLeavesNoInstance()
  {
    _system.ExitsAtOnce = true;
    await Assert.ThrowsExceptionAsync<RsCtlException>(() => Start(_chatA));
    Assert.AreEqual(0, _chatA.List(includeClosed: true).Count);
  }

  [TestMethod]
  public async Task Start_LogComesLate_IsLinkedByALaterCommand()
  {
    _system.CreatesLog = false;
    var started = await _chatA.StartAsync(null, null, null, Short);
    Assert.IsNull(started.LogPath);

    _system.CreateLog(_system.RunningRobotStudios().Single());

    StringAssert.EndsWith(_chatA.FindLog(started.Id!), $"RobotStudio-{started.Pid}.rslog");
  }

  [TestMethod]
  public async Task Start_ReportsThePidBeforeTheLogExists()
  {
    _system.CreatesLog = false;
    InstanceView? early = null;

    var started = await _chatA.StartAsync(null, null, null, Long, onStarted: i =>
    {
      early = i;
      _system.CreateLog(_system.RunningRobotStudios().Single());
    });

    Assert.IsNull(early!.LogPath);
    Assert.AreEqual(started.Pid, early.Pid);
    StringAssert.EndsWith(started.LogPath, $"RobotStudio-{started.Pid}.rslog");
  }

  [TestMethod]
  public async Task Start_WithoutLoadAddins_LeavesTheSwitchOut()
  {
    var addin = Path.Combine(_root, "my.rsaddin");
    File.WriteAllText(addin, "");

    await _chatA.StartAsync(null, addin, null, Long, loadAddins: false);
    await _chatA.StartAsync(null, null, null, Long, loadAddins: false);

    CollectionAssert.AreEqual(new[] { $"/addin:\"{addin}\"", "" }, _system.StartedWith);
  }

  [TestMethod]
  public async Task Stop_SaveTo_PutsTheWholeLogInThatFolder()
  {
    var started = await Start(_chatA);
    var folder = Path.Combine(_root, "reports", "new");

    var stopped = await _chatA.StopAsync("rs-1", kill: false, force: false, Long, saveTo: folder);

    Assert.AreEqual(Path.Combine(folder, $"RobotStudio-{started.Pid}.rslog"), stopped.SavedLogPath);
    CollectionAssert.Contains(File.ReadAllLines(stopped.SavedLogPath!), $"log of {started.Pid}");
    var again = await _chatA.StopAsync("rs-1", kill: false, force: false, Long, saveTo: Path.Combine(_root, "later"));
    Assert.IsTrue(File.Exists(again.SavedLogPath));
  }

  [TestMethod]
  public async Task Stop_SaveToIsNotAFolder_ClosesNothing()
  {
    await Start(_chatA);
    var file = Path.Combine(_root, "file");
    File.WriteAllText(file, "");

    await Assert.ThrowsExceptionAsync<IOException>(() => _chatA.StopAsync("rs-1", kill: true, force: false, Long, saveTo: file));

    Assert.AreEqual(1, _system.RunningRobotStudios().Count);
  }

  [TestMethod]
  public async Task Log_SaveToTheFolderItIsIn_LeavesItIntact()
  {
    var started = await Start(_chatA);

    var saved = _chatA.SaveLog("rs-1", _paths.UsageLogs);

    CollectionAssert.Contains(File.ReadAllLines(saved), $"log of {started.Pid}");
  }

  [TestMethod]
  public async Task CommandLine_StartJson_WritesThePidOnItsOwnLineFirst()
  {
    var output = new StringWriter();

    await CommandLine.Build(_chatA, output, output).Parse(["start", "--json"]).InvokeAsync();

    var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
        .Select(l => JsonNode.Parse(l)!).ToArray();
    Assert.AreEqual(2, lines.Length, output.ToString());
    Console.WriteLine(output);
    Assert.AreEqual("started", (string?)lines[0]["event"]);
    Assert.AreEqual("log", (string?)lines[1]["event"]);
    Assert.AreEqual(100, (int)lines[0]["pid"]!);
    Assert.AreEqual("rs-1", (string?)lines[1]["id"]);
    StringAssert.EndsWith((string?)lines[1]["logPath"], "RobotStudio-100.rslog");
  }

  [TestMethod]
  public async Task Log_FollowsTheFileWhenRobotStudioMovesIt()
  {
    var started = await Start(_chatA);
    _system.MoveLogToErrorLogs(Path.GetFileName(started.LogPath!));

    var path = _chatA.FindLog("rs-1");

    Assert.AreEqual(_paths.ErrorLogs, Path.GetDirectoryName(path));
    CollectionAssert.Contains(LogFiles.ReadLines(path).ToArray(), $"log of {started.Pid}");
  }

  [TestMethod]
  public async Task Log_SameFileNameButAnotherSession_IsNotReturned()
  {
    var started = await Start(_chatA);
    File.WriteAllLines(started.LogPath!, ["SessionId=someone-else", "----HEADER END----"]);

    Assert.ThrowsException<RsCtlException>(() => _chatA.FindLog("rs-1"));
  }

  [TestMethod]
  public async Task Stop_ClosesOnlyThatOne_AndItsLogSurvivesTheNextStart()
  {
    var a = await Start(_chatA);
    var b = await Start(_chatB);

    var stopped = await _chatA.StopAsync("rs-1", kill: false, force: false, Long);
    await Start(_chatB); // Makes RobotStudio clear finished logs.

    Assert.IsTrue(stopped is { WasRunning: true, Killed: false });
    Assert.IsFalse(File.Exists(a.LogPath));
    CollectionAssert.Contains(LogFiles.ReadLines(_chatA.FindLog("rs-1")).ToArray(), $"log of {a.Pid}");
    Assert.IsTrue(_system.RunningRobotStudios().Any(p => p.Pid == b.Pid));
  }

  [TestMethod]
  public async Task Stop_SomeoneElsesInstance_IsRefusedWithoutForce()
  {
    await Start(_chatA);

    var ex = await Assert.ThrowsExceptionAsync<RsCtlException>(() => _chatB.StopAsync("rs-1", kill: true, force: false, Long));

    StringAssert.Contains(ex.Message, "chat-a");
    Assert.AreEqual(1, _system.RunningRobotStudios().Count);
    await _chatB.StopAsync("rs-1", kill: false, force: true, Long);
    Assert.AreEqual(0, _system.RunningRobotStudios().Count);
  }

  [TestMethod]
  public async Task Stop_SaveDialogOpen_LeavesItRunningUnlessKill()
  {
    await Start(_chatA);
    _system.ShowsSaveDialog = true;

    await Assert.ThrowsExceptionAsync<RsCtlException>(() => _chatA.StopAsync("rs-1", kill: false, force: false, Short));
    Assert.AreEqual(InstanceState.Running, _chatA.List(false).Single().State);

    var stopped = await _chatA.StopAsync("rs-1", kill: true, force: false, Short);
    Assert.IsTrue(stopped.Killed);
    Assert.AreEqual(0, _chatA.List(false).Count);
  }

  [TestMethod]
  public async Task Stop_UnknownId_Fails() =>
      await Assert.ThrowsExceptionAsync<RsCtlException>(() => _chatA.StopAsync("rs-9", false, false, Long));

  [TestMethod]
  public async Task List_ShowsOwnersAndRobotStudioStartedElsewhere()
  {
    await Start(_chatA);
    await Start(_chatB);
    var outside = _system.AddProcess();
    _system.CreateLog(outside);

    var list = _chatA.List(includeClosed: false);

    Assert.IsTrue(list.Single(i => i.Id == "rs-1").Mine);
    Assert.IsFalse(list.Single(i => i.Id == "rs-2").Mine);
    var unknown = list.Single(i => i.State == InstanceState.Unknown);
    Assert.AreEqual(outside.Pid, unknown.Pid);
    StringAssert.EndsWith(unknown.LogPath, $"RobotStudio-{outside.Pid}.rslog");
  }

  [TestMethod]
  public async Task List_ClaudeIsGone_ShowsAbandonedUntilTheChatIsResumed()
  {
    await Start(_chatA);
    _system.Exit(1001);
    Assert.AreEqual(InstanceState.Abandoned, _chatB.List(false).Single().State);

    var resumed = Chat("chat-a", 1003);

    Assert.AreEqual(InstanceState.Running, resumed.List(false).Single().State);
    Assert.AreEqual(InstanceState.Running, _chatB.List(false).Single().State);
  }

  [TestMethod]
  public async Task List_ClosedByHand_IsClosedAndItsLogIsSaved()
  {
    var started = await Start(_chatA);
    _system.Exit(started.Pid);

    Assert.AreEqual(0, _chatA.List(includeClosed: false).Count);
    var closed = _chatA.List(includeClosed: true).Single();
    Assert.AreEqual(InstanceState.Closed, closed.State);
    Assert.IsTrue(File.Exists(Path.Combine(_paths.SavedLogs, "rs-1.rslog")));
  }

  [TestMethod]
  public async Task Start_AfterOneWasClosedByHand_SavesItsLogFirst()
  {
    var first = await Start(_chatA);
    _system.Exit(first.Pid);

    await Start(_chatB);

    CollectionAssert.Contains(LogFiles.ReadLines(_chatA.FindLog("rs-1")).ToArray(), $"log of {first.Pid}");
  }

  [TestMethod]
  public async Task Stop_PidReusedByAnotherRobotStudio_LeavesThatOneAlone()
  {
    var started = await Start(_chatA);
    _system.Exit(started.Pid);
    _system.AddProcess(started.Pid, DateTime.UtcNow.AddMinutes(1));

    var stopped = await _chatA.StopAsync("rs-1", kill: true, force: false, Long);

    Assert.IsFalse(stopped.WasRunning);
    Assert.AreEqual(started.Pid, _system.RunningRobotStudios().Single().Pid);
  }

  [TestMethod]
  public async Task CommandLine_StartListLogStop()
  {
    var output = new StringWriter();
    var error = new StringWriter();
    async Task<int> Run(params string[] args) =>
        await CommandLine.Build(_chatA, output, error).Parse(args).InvokeAsync();

    Assert.AreEqual(0, await Run("start"));
    Assert.AreEqual(0, await Run("list", "--json"));
    Assert.AreEqual(0, await Run("log", "rs-1", "--tail", "1"));
    Assert.AreEqual(0, await Run("stop", "rs-1"));
    Assert.AreEqual(1, await Run("log", "rs-7"));

    var lines = output.ToString().Split(Environment.NewLine);
    StringAssert.StartsWith(lines[0], "rs-1  pid ");
    StringAssert.StartsWith(lines[1], "log ");
    StringAssert.Contains(output.ToString(), "\"state\": \"running\"");
    StringAssert.Contains(output.ToString(), "log of ");
    StringAssert.Contains(output.ToString(), "rs-1 closed. Log saved: ");
    StringAssert.Contains(error.ToString(), "rs-7");
  }
}

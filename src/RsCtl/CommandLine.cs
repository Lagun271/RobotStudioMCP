using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RsCtl;

internal static class CommandLine
{
  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
  {
    WriteIndented = true,
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
  };

  private static readonly JsonSerializerOptions JsonLine = new(Json) { WriteIndented = false };

  public static RootCommand Build(InstanceManager manager, TextWriter output, TextWriter error)
  {
    var json = new Option<bool>("--json") { Description = "Write the result as JSON.", Recursive = true };
    var root = new RootCommand("Start several RobotStudio at once and keep track of which process, log and owner belong together.") { json };
    root.Add(Start());
    root.Add(List());
    root.Add(Log());
    root.Add(Stop());
    return root;

    Command Start()
    {
      var station = new Option<string?>("--station") { Description = "Station or project file to open." };
      var addin = new Option<string?>("--addin") { Description = "Extra .rsaddin file to load, in the same folder as its built assembly." };
      var noLoadAddins = new Option<bool>("--no-load-addins") { Description = "Start RobotStudio without its /LoadAddins switch." };
      var exe = new Option<string?>("--exe") { Description = "RobotStudio.exe to start. Default: the newest installed version." };
      var timeout = Seconds("--timeout", "Seconds to wait for RobotStudio to create its log.", 60);
      var command = new Command("start", "Start a new RobotStudio. Prints its id and pid at once, then its log when found.") { station, addin, noLoadAddins, exe, timeout };
      command.SetAction((parsed, cancellationToken) => Run(async () =>
      {
        var asJson = parsed.GetValue(json);
        var started = await manager.StartAsync(
            parsed.GetValue(station), parsed.GetValue(addin), parsed.GetValue(exe),
            TimeSpan.FromSeconds(parsed.GetValue(timeout)),
            onStarted: i =>
            {
              if (asJson) WriteEvent("started", i);
              else output.WriteLine($"{i.Id}  pid {i.Pid}");
            },
            loadAddins: !parsed.GetValue(noLoadAddins),
            cancellationToken);
        if (asJson) WriteEvent("log", started);
        else output.WriteLine($"log {started.LogPath ?? "not found yet"}");
      }));
      return command;
    }

    Command List()
    {
      var all = new Option<bool>("--all") { Description = "Also show closed instances from the last 14 days." };
      var command = new Command("list", "Show every running RobotStudio, who started it and its log.") { all };
      command.SetAction((parsed, _) => Run(() =>
      {
        var instances = manager.List(parsed.GetValue(all));
        if (parsed.GetValue(json)) WriteJson(instances);
        else WriteTable(instances);
        return Task.CompletedTask;
      }));
      return command;
    }

    Command Log()
    {
      var id = Id();
      var tail = new Option<int?>("--tail") { Description = "Only the last N lines." };
      var pathOnly = new Option<bool>("--path") { Description = "Print where the log is instead of its contents." };
      var saveTo = SaveTo();
      var command = new Command("log", "Print the log of one instance, or save it.") { id, tail, pathOnly, saveTo };
      command.SetAction((parsed, _) => Run(() =>
      {
        var folder = parsed.GetValue(saveTo);
        var path = folder is null
            ? manager.FindLog(parsed.GetRequiredValue(id))
            : manager.SaveLog(parsed.GetRequiredValue(id), folder);
        if (parsed.GetValue(pathOnly) || folder is not null)
        {
          if (parsed.GetValue(json)) WriteJson(new { path });
          else output.WriteLine(path);
          return Task.CompletedTask;
        }

        var lines = LogFiles.ReadLines(path);
        if (parsed.GetValue(tail) is { } count) lines = lines.TakeLast(count);
        if (parsed.GetValue(json)) WriteJson(new { path, lines });
        else foreach (var line in lines) output.WriteLine(line);
        return Task.CompletedTask;
      }));
      return command;
    }

    Command Stop()
    {
      var id = Id();
      var kill = new Option<bool>("--kill") { Description = "End it without saving if it does not close by itself in time." };
      var force = new Option<bool>("--force") { Description = "Allow closing an instance that someone else started." };
      var timeout = Seconds("--timeout", "Seconds to wait for it to close.", 30);
      var saveTo = SaveTo();
      var command = new Command("stop", "Close one instance that you started and save its log.") { id, kill, force, timeout, saveTo };
      command.SetAction((parsed, cancellationToken) => Run(async () =>
      {
        var stopped = await manager.StopAsync(
            parsed.GetRequiredValue(id), parsed.GetValue(kill), parsed.GetValue(force),
            TimeSpan.FromSeconds(parsed.GetValue(timeout)), parsed.GetValue(saveTo), cancellationToken);
        if (parsed.GetValue(json))
        {
          WriteJson(stopped);
          return;
        }

        var what = !stopped.WasRunning ? "was already closed" : stopped.Killed ? "was forced to close, unsaved station changes are lost" : "closed";
        output.WriteLine($"{stopped.Id} {what}. {(stopped.SavedLogPath is null ? "No log was saved." : $"Log saved: {stopped.SavedLogPath}")}");
      }));
      return command;
    }

    static Argument<string> Id() => new("id") { Description = "Instance id from 'start' or 'list', such as rs-3." };

    static Option<string?> SaveTo() =>
        new("--save-to") { Description = "Folder to save the log in, under RobotStudio's own file name. Created if missing." };

    static Option<int> Seconds(string name, string description, int value)
    {
      var option = new Option<int>(name) { Description = description, DefaultValueFactory = _ => value };
      option.Validators.Add(result =>
      {
        if (result.GetValueOrDefault<int>() is < 1 or > 600) result.AddError($"{name} must be between 1 and 600.");
      });
      return option;
    }

    async Task<int> Run(Func<Task> action)
    {
      try
      {
        await action();
        return 0;
      }
      catch (Exception ex) when (ex is RsCtlException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
      {
        error.WriteLine(ex.Message);
        return 1;
      }
    }

    void WriteJson(object value) => output.WriteLine(JsonSerializer.Serialize(value, Json));

    // One object per line, so a script can act on the pid without waiting for the log.
    void WriteEvent(string name, InstanceView instance)
    {
      var line = new JsonObject { ["event"] = name };
      foreach (var (key, value) in JsonSerializer.SerializeToNode(instance, Json)!.AsObject()) line[key] = value?.DeepClone();
      output.WriteLine(line.ToJsonString(JsonLine));
    }

    void WriteTable(IReadOnlyList<InstanceView> instances)
    {
      if (instances.Count == 0)
      {
        output.WriteLine("No RobotStudio is running.");
        return;
      }

      foreach (var i in instances)
      {
        var owner = i.State == InstanceState.Unknown ? "not started by rsctl" : i.Mine ? "yours" : $"owner {i.Owner ?? "unknown"}";
        var started = i.StartUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        output.WriteLine($"{i.Id ?? "-"}  {i.State.ToString().ToLowerInvariant()}  pid {i.Pid}  started {started}  {owner}");
        if (i.StationPath is not null) output.WriteLine($"    station {i.StationPath}");
        if (i.AddinPath is not null) output.WriteLine($"    add-in  {i.AddinPath}");
        output.WriteLine($"    log     {i.LogPath ?? "not found"}");
      }
    }
  }
}

using System.Diagnostics;
using System.Globalization;

namespace RobotStudioMCP.Watchdog;

internal sealed class PackagePathDiagnostics
{
  public bool Installed { get; init; }
  public string PackageId { get; init; } = string.Empty;
  public IReadOnlyList<string> SearchedRoots { get; init; } = Array.Empty<string>();
  public IReadOnlyList<string> MatchedPackages { get; init; } = Array.Empty<string>();
  public IReadOnlyList<string> Evidence { get; init; } = Array.Empty<string>();
  public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}

internal sealed class RobotStudioLogFileInfo
{
  public string Path { get; init; } = string.Empty;
  public DateTime LastWriteTimeUtc { get; init; }
  public long LengthBytes { get; init; }
}

internal sealed class RobotStudioLogDiscovery
{
  public string Kind { get; init; } = string.Empty;
  public string Root { get; init; } = string.Empty;
  public IReadOnlyList<RobotStudioLogFileInfo> Files { get; init; } = Array.Empty<RobotStudioLogFileInfo>();
  public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}

internal sealed class RobotStudioLicenseDiagnostics
{
  public bool Found { get; init; }
  public string? LogPath { get; init; }
  public string? SessionStartUtc { get; init; }
  public string? AppVersion { get; init; }
  public string? LicenseLevel { get; init; }
  public string? Licenses { get; init; }
  public string? LicenseFeatures { get; init; }
  public string? PremiumLicenseType { get; init; }
  public string? Error { get; init; }
}

internal sealed class RobotStudioAddinLoadLogEvidence
{
  public string PackageId { get; init; } = string.Empty;
  public IReadOnlyList<string> LoadProgressEntries { get; init; } = Array.Empty<string>();
  public IReadOnlyList<string> LoadFailureEntries { get; init; } = Array.Empty<string>();
  public IReadOnlyList<string> IgnoredFailureEntries { get; init; } = Array.Empty<string>();
  public string? FirstFailureLine { get; init; }
  public string? FirstFailureEvidence { get; init; }
}

internal sealed class RobotStudioAddinLoadClassification
{
  public string Code { get; init; } = "ADDIN_LOAD_UNKNOWN";
  public string Status { get; init; } = "unknown";
  public bool Ok { get; init; }
  public IReadOnlyList<string> Evidence { get; init; } = Array.Empty<string>();
  public string Hint { get; init; } = string.Empty;
  public string? FirstAddinEntrypointException { get; init; }
  public string? StartupFailureReason { get; init; }
  public bool HadStartupException { get; init; }
}

internal sealed class RobotStudioAddinLoadState
{
  public RobotStudioAddinLoadLogEvidence Evidence { get; init; } = new();
  public RobotStudioAddinLoadClassification Load { get; init; } = new();
}

internal enum AddinReadinessStage
{
  Passed,
  Installation,
  Process,
  License,
  AddinLoad
}

public sealed class RobotStudioHealthTools
{
  internal const string DefaultUsageLogsRoot = @"C:\ProgramData\ABB\RobotStudio\UsageLogs";
  internal const string DefaultErrorLogsRoot = @"C:\ProgramData\ABB\RobotStudio\ErrorLogs";
  internal const string NoTargetError = "Say which add-in to wait for: pass --rsaddin-path or --addin-id.";
  private static readonly string[] AddinProgressEvents = ["AddinAdded", "AddinLoading", "AddinLoaded", "ActivatedPP"];
  private static readonly char[] LicenseFeatureSeparators = { '|', ';' };

  private static string? DefaultUserDistributionPackagesRoot
  {
    get
    {
      var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
      return string.IsNullOrWhiteSpace(localAppData) ? null : Path.Combine(localAppData, "ABB", "DistributionPackages");
    }
  }

  private static string? DefaultUserDistributionPackagesRoot2
  {
    get
    {
      var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
      return string.IsNullOrWhiteSpace(localAppData) ? null : Path.Combine(localAppData, "ABB", "DistributionPackages2");
    }
  }

  private readonly IRobotStudioProcessStateStore _stateStore;

  public RobotStudioHealthTools(IRobotStudioProcessStateStore stateStore)
  {
    _stateStore = stateStore;
  }

  public object GetRobotStudioProcessStatus()
  {
    var processes = Process.GetProcessesByName("RobotStudio");
    var ids = processes.Select(p => p.Id).ToArray();
    var tracked = _stateStore.Current;

    return new
    {
      isRunning = ids.Length > 0,
      count = ids.Length,
      processIds = ids,
      trackedProcess = tracked
    };
  }

  public static object DiscoverRobotStudioLogs(
      string kind = "all",
      int maxFilesPerKind = 5,
      string? usageLogsRoot = null,
      string? errorLogsRoot = null)
  {
    maxFilesPerKind = Math.Clamp(maxFilesPerKind, 1, 50);
    var normalizedKind = NormalizeLogKind(kind);

    var usage = normalizedKind is "usage" or "all"
        ? DiscoverLogs("usage", usageLogsRoot, maxFilesPerKind)
        : null;
    var error = normalizedKind is "error" or "all"
        ? DiscoverLogs("error", errorLogsRoot, maxFilesPerKind)
        : null;

    return new
    {
      kind = normalizedKind,
      usageLogs = usage is null ? null : ToLogDiscoveryPayload(usage),
      errorLogs = error is null ? null : ToLogDiscoveryPayload(error)
    };
  }

  public static object ReadRobotStudioLogTail(
      string logPath,
      int tailLines = 100,
      int maxChars = 12000,
      string? usageLogsRoot = null,
      string? errorLogsRoot = null)
  {
    var normalizedPath = (logPath ?? string.Empty).Trim();
    tailLines = Math.Clamp(tailLines, 1, 1000);
    maxChars = Math.Clamp(maxChars, 200, 50000);

    if (string.IsNullOrWhiteSpace(normalizedPath))
    {
      return new
      {
        ok = false,
        error = "The 'logPath' argument is required."
      };
    }

    if (!TryResolveKnownLogPath(normalizedPath, usageLogsRoot, errorLogsRoot, out var resolvedPath, out var pathError))
    {
      return new
      {
        ok = false,
        logPath = normalizedPath,
        error = pathError
      };
    }

    if (!File.Exists(resolvedPath))
    {
      return new
      {
        ok = false,
        logPath = resolvedPath,
        error = "The log file was not found."
      };
    }

    try
    {
      var allLines = ReadAllLinesShared(resolvedPath).ToArray();
      var selected = allLines.Skip(Math.Max(0, allLines.Length - tailLines)).ToArray();
      var fullContent = string.Join(Environment.NewLine, selected);
      var content = fullContent;
      if (content.Length > maxChars)
      {
        content = content[^maxChars..];
      }

      return new
      {
        ok = true,
        logPath = resolvedPath,
        lineCount = allLines.Length,
        returnedTailLines = selected.Length,
        truncated = content.Length < fullContent.Length,
        content
      };
    }
    catch (Exception ex)
    {
      return new
      {
        ok = false,
        logPath = normalizedPath,
        error = ex.Message
      };
    }
  }

  // Known roots .rslog paths must resolve under; mirrors the defaults DiscoverRobotStudioLogs uses so a
  // path it returns is always acceptable here, while blocking reads of arbitrary files elsewhere on disk.
  private static bool TryResolveKnownLogPath(string logPath, string? usageLogsRoot, string? errorLogsRoot, out string resolvedPath, out string? error)
  {
    resolvedPath = string.Empty;
    error = null;

    if (!string.Equals(Path.GetExtension(logPath), ".rslog", StringComparison.OrdinalIgnoreCase))
    {
      error = "Only '.rslog' files can be read.";
      return false;
    }

    string fullPath;
    try
    {
      fullPath = Path.GetFullPath(logPath);
    }
    catch (Exception ex)
    {
      error = $"Invalid path: {ex.Message}";
      return false;
    }

    var roots = new[]
    {
      Path.GetFullPath(string.IsNullOrWhiteSpace(usageLogsRoot) ? DefaultUsageLogsRoot : usageLogsRoot),
      Path.GetFullPath(string.IsNullOrWhiteSpace(errorLogsRoot) ? DefaultErrorLogsRoot : errorLogsRoot)
    };

    var underKnownRoot = roots.Any(root =>
        fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
        && (fullPath.Length == root.Length
            || fullPath[root.Length] == Path.DirectorySeparatorChar
            || fullPath[root.Length] == Path.AltDirectorySeparatorChar));

    if (!underKnownRoot)
    {
      error = "The 'logPath' must be under the UsageLogs or ErrorLogs root.";
      return false;
    }

    resolvedPath = fullPath;
    return true;
  }

  /// <summary>
  /// Waits until one add-in has a load outcome in the logs of the tracked RobotStudio process.
  /// The target is the add-in behind <paramref name="rsaddinPath"/>, or <paramref name="addinId"/> for one
  /// that is already installed (and to override the id when RobotStudio logs another name than the file's).
  /// </summary>
  public async Task<object> VerifyAddinReady(
      string? rsaddinPath = null,
      string? addinId = null,
      int timeoutSeconds = 30,
      int retryDelayMs = 500,
      bool requireAddinLoaded = false,
      bool requireInstalled = false,
      string? packageId = null,
      string? usageLogsRoot = null,
      string? errorLogsRoot = null,
      string? distributionPackagesRoot = null,
      string? distributionPackagesRoot2 = null,
      CancellationToken cancellationToken = default)
  {
    timeoutSeconds = Math.Clamp(timeoutSeconds, 1, 300);
    retryDelayMs = Math.Clamp(retryDelayMs, 100, 5000);

    var targetId = string.IsNullOrWhiteSpace(addinId) ? GetRsaddinId(rsaddinPath) : addinId.Trim();
    if (targetId is null)
    {
      return new { ready = false, error = NoTargetError };
    }

    // Logs outlive the process that wrote them. Without a live process to tie them to, an "AddinLoaded"
    // line from an earlier session would look like success.
    if (!_stateStore.TryGetTrackedLiveProcess(out var process, out var notRunningReason))
    {
      return new { ready = false, addinId = targetId, error = $"No tracked RobotStudio process; start it with this tool first. {notRunningReason}" };
    }

    var processId = process.Id;
    var sessionStartUtc = process.StartTime.ToUniversalTime();

    var packageScan = ScanPackagePaths(
        string.IsNullOrWhiteSpace(packageId) ? targetId : packageId,
        distributionPackagesRoot,
        distributionPackagesRoot2);

    var stopwatch = Stopwatch.StartNew();
    var timeout = TimeSpan.FromSeconds(timeoutSeconds);
    var attempts = 0;
    var consecutiveSuccesses = 0;
    AddinReadinessStage stage;
    string? failureMessage;
    var timedOut = false;
    RobotStudioAddinLoadState loadState;
    RobotStudioLicenseDiagnostics license;

    while (true)
    {
      attempts++;
      license = ParseLatestUsageLogLicenseInfo(usageLogsRoot, sessionStartUtc);
      loadState = GetAddinLoadState(targetId, rsaddinPath, usageLogsRoot, errorLogsRoot, sessionStartUtc, license);
      var load = loadState.Load;

      if (requireInstalled && !packageScan.Installed)
      {
        stage = AddinReadinessStage.Installation;
        failureMessage = $"No installed package matches '{packageScan.PackageId}'.";
        break;
      }

      if (string.Equals(license.LicenseLevel?.Trim(), "Free", StringComparison.OrdinalIgnoreCase))
      {
        stage = AddinReadinessStage.License;
        failureMessage = EvaluateLicenseReadinessForAddinLoad(license).reason;
        break;
      }

      if (IsDefinitiveAddinLoadFailure(load))
      {
        stage = load.Code == "ADDIN_LOAD_LICENSE_FEATURE_MISSING" ? AddinReadinessStage.License : AddinReadinessStage.AddinLoad;
        failureMessage = stage == AddinReadinessStage.License
            ? load.Hint
            : load.StartupFailureReason ?? (load.Evidence.Count > 0 ? load.Evidence[0] : load.Hint);
        break;
      }

      var succeeded = requireAddinLoaded ? load.Code == "ADDIN_LOAD_SUCCEEDED" : load.Ok;
      consecutiveSuccesses = succeeded ? consecutiveSuccesses + 1 : 0;

      // RobotStudio writes load progress and exceptions to different files, so a crash in the add-in's
      // entry point can appear just after "AddinLoaded". Only a success that holds for one more read counts.
      if (consecutiveSuccesses >= 2)
      {
        stage = AddinReadinessStage.Passed;
        failureMessage = null;
        break;
      }

      if (!_stateStore.TryGetTrackedLiveProcess(out _, out var exitReason))
      {
        stage = AddinReadinessStage.Process;
        failureMessage = $"RobotStudio stopped before the add-in had loaded. {exitReason}";
        break;
      }

      if (stopwatch.Elapsed >= timeout)
      {
        timedOut = true;
        stage = AddinReadinessStage.AddinLoad;
        failureMessage = $"Timed out after {timeoutSeconds} s. {load.Hint}";
        break;
      }

      await Task.Delay(retryDelayMs, cancellationToken);
    }

    var licenseReadiness = EvaluateLicenseReadinessForAddinLoad(license);

    return new
    {
      ready = stage == AddinReadinessStage.Passed,
      addinId = targetId,
      rsaddinPath,
      stage = ToStageCode(stage),
      failureMessage,
      timedOut,
      attempts,
      elapsedMs = (int)stopwatch.ElapsedMilliseconds,
      process = new { processId, startTimeUtc = sessionStartUtc },
      addinLoad = ToAddinLoadPayload(loadState.Load),
      license = new
      {
        ok = licenseReadiness.ok,
        reason = licenseReadiness.reason,
        found = license.Found,
        licenseLevel = license.LicenseLevel,
        licenses = license.Licenses,
        licenseFeatures = license.LicenseFeatures,
        premiumLicenseType = license.PremiumLicenseType
      },
      package = ToPackagePayload(packageScan),
      robotStudioLogs = BuildLogDiscoveryPayload(loadState.Evidence, usageLogsRoot, errorLogsRoot),
      requireInstalled,
      requireAddinLoaded,
      effectiveTimeouts = new { timeoutSeconds, retryDelayMs }
    };
  }

  internal static PackagePathDiagnostics ScanPackagePaths(string packageId, string? distributionPackagesRoot = null, string? distributionPackagesRoot2 = null)
  {
    var normalizedPackageId = packageId.Trim();

    var roots = ResolveDistributionPackageRoots(distributionPackagesRoot, distributionPackagesRoot2).ToArray();

    var searchedRoots = new List<string>();
    var matchedPackages = new List<string>();
    var evidence = new List<string>();
    var errors = new List<string>();

    foreach (var root in roots)
    {
      searchedRoots.Add(root);
      if (!Directory.Exists(root))
      {
        continue;
      }

      string[] packageDirectories;
      try
      {
        packageDirectories = Directory.GetDirectories(root);
      }
      catch (Exception ex)
      {
        errors.Add($"Failed to enumerate '{root}': {ex.Message}");
        continue;
      }

      foreach (var packageDir in packageDirectories.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
      {
        var directoryName = Path.GetFileName(packageDir) ?? string.Empty;
        if (!directoryName.StartsWith(normalizedPackageId, StringComparison.OrdinalIgnoreCase))
        {
          continue;
        }

        matchedPackages.Add(packageDir);

        var robotStudioFolder = Path.Combine(packageDir, "RobotStudio");
        if (Directory.Exists(robotStudioFolder))
        {
          evidence.Add($"Package '{directoryName}' contains RobotStudio payload folder.");
        }
      }
    }

    return new PackagePathDiagnostics
    {
      Installed = matchedPackages.Count > 0 && evidence.Count > 0,
      PackageId = normalizedPackageId,
      SearchedRoots = searchedRoots,
      MatchedPackages = matchedPackages,
      Evidence = evidence,
      Errors = errors
    };
  }

  internal static RobotStudioLicenseDiagnostics ParseLatestUsageLogLicenseInfo(string? usageLogsRoot = null, DateTime? notBeforeUtc = null)
  {
    var discovery = DiscoverLogs("usage", usageLogsRoot, maxFiles: 1);
    if (discovery.Errors.Count > 0 && discovery.Files.Count == 0)
    {
      return new RobotStudioLicenseDiagnostics
      {
        Found = false,
        Error = string.Join(" | ", discovery.Errors)
      };
    }

    var latest = FilterLogsForSessionWindow(discovery.Files, notBeforeUtc).FirstOrDefault();
    if (latest is null)
    {
      return new RobotStudioLicenseDiagnostics
      {
        Found = false,
        Error = "No usage log files found."
      };
    }

    try
    {
      var header = ReadRobotStudioHeader(latest.Path);
      header.TryGetValue("SessionStartUtc", out var sessionStartUtc);
      header.TryGetValue("AppVersion", out var appVersion);
      header.TryGetValue("LicenseLevel", out var licenseLevel);
      header.TryGetValue("Licenses", out var licenses);
      header.TryGetValue("LicenseFeatures", out var licenseFeatures);
      header.TryGetValue("PremiumLicenseType", out var premiumLicenseType);

      return new RobotStudioLicenseDiagnostics
      {
        Found = !string.IsNullOrWhiteSpace(licenseLevel)
            || !string.IsNullOrWhiteSpace(licenses)
            || !string.IsNullOrWhiteSpace(licenseFeatures)
            || !string.IsNullOrWhiteSpace(premiumLicenseType),
        LogPath = latest.Path,
        SessionStartUtc = sessionStartUtc,
        AppVersion = appVersion,
        LicenseLevel = licenseLevel,
        Licenses = licenses,
        LicenseFeatures = licenseFeatures,
        PremiumLicenseType = premiumLicenseType
      };
    }
    catch (Exception ex)
    {
      return new RobotStudioLicenseDiagnostics
      {
        Found = false,
        LogPath = latest.Path,
        Error = ex.Message
      };
    }
  }

  internal static RobotStudioAddinLoadLogEvidence CollectAddinLoadLogEvidenceFromLatestFiles(
      string packageId,
      string? usageLogsRoot = null,
      string? errorLogsRoot = null,
      int maxFilesPerKind = 2,
      DateTime? notBeforeUtc = null)
  {
    var normalizedPackageId = packageId.Trim();
    var loadProgressEntries = new List<string>();
    var loadFailureEntries = new List<string>();
    var ignoredFailureEntries = new List<string>();
    string? firstFailureLine = null;
    string? firstFailureEvidence = null;

    var usageFiles = FilterLogsForSessionWindow(
            DiscoverLogs("usage", usageLogsRoot, maxFilesPerKind).Files,
            notBeforeUtc)
        .OrderBy(file => file.LastWriteTimeUtc)
        .ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    foreach (var file in usageFiles)
    {
      var insideBenignExceptionBlock = false;

      foreach (var line in ReadAllLinesShared(file.Path))
      {
        if (AddinProgressEvents.Any(name => IsAddinEvent(line, name, normalizedPackageId)))
        {
          loadProgressEntries.Add($"{file.Path}: {line}");
        }

        AppendAddinFailureEvidence(
            line,
            normalizedPackageId,
            file.Path,
            loadFailureEntries,
            ignoredFailureEntries,
            ref firstFailureLine,
            ref firstFailureEvidence,
            ref insideBenignExceptionBlock);
      }
    }

    var errorFiles = FilterLogsForSessionWindow(
            DiscoverLogs("error", errorLogsRoot, maxFilesPerKind).Files,
            notBeforeUtc)
        .OrderBy(file => file.LastWriteTimeUtc)
        .ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    foreach (var file in errorFiles)
    {
      var insideBenignExceptionBlock = false;

      foreach (var line in ReadAllLinesShared(file.Path))
      {
        AppendAddinFailureEvidence(
            line,
            normalizedPackageId,
            file.Path,
            loadFailureEntries,
            ignoredFailureEntries,
            ref firstFailureLine,
            ref firstFailureEvidence,
            ref insideBenignExceptionBlock);
      }
    }

    return new RobotStudioAddinLoadLogEvidence
    {
      PackageId = normalizedPackageId,
      LoadProgressEntries = loadProgressEntries.Take(20).ToArray(),
      LoadFailureEntries = loadFailureEntries.Take(20).ToArray(),
      IgnoredFailureEntries = ignoredFailureEntries.Take(20).ToArray(),
      FirstFailureLine = firstFailureLine,
      FirstFailureEvidence = firstFailureEvidence
    };
  }

  internal static RobotStudioLogDiscovery DiscoverLogs(string kind, string? rootOverride, int maxFiles)
  {
    var normalizedKind = NormalizeLogKind(kind);
    var root = string.IsNullOrWhiteSpace(rootOverride)
        ? normalizedKind == "usage" ? DefaultUsageLogsRoot : DefaultErrorLogsRoot
        : rootOverride.Trim();

    var files = new List<RobotStudioLogFileInfo>();
    var errors = new List<string>();

    try
    {
      if (!Directory.Exists(root))
      {
        return new RobotStudioLogDiscovery
        {
          Kind = normalizedKind,
          Root = root,
          Files = files,
          Errors = errors
        };
      }

      foreach (var file in new DirectoryInfo(root)
                   .EnumerateFiles("*.rslog", SearchOption.TopDirectoryOnly)
                   .OrderByDescending(f => f.LastWriteTimeUtc)
                   .Take(maxFiles))
      {
        files.Add(new RobotStudioLogFileInfo
        {
          Path = file.FullName,
          LastWriteTimeUtc = file.LastWriteTimeUtc,
          LengthBytes = file.Length
        });
      }
    }
    catch (Exception ex)
    {
      errors.Add($"Failed to enumerate '{root}': {ex.Message}");
    }

    return new RobotStudioLogDiscovery
    {
      Kind = normalizedKind,
      Root = root,
      Files = files,
      Errors = errors
    };
  }

  private static string NormalizeLogKind(string kind)
  {
    var normalized = (kind ?? string.Empty).Trim().ToLowerInvariant();
    return normalized is "usage" or "error" ? normalized : "all";
  }

  private static IEnumerable<RobotStudioLogFileInfo> FilterLogsForSessionWindow(
      IEnumerable<RobotStudioLogFileInfo> files,
      DateTime? notBeforeUtc)
  {
    foreach (var file in files)
    {
      if (ShouldIncludeLogFileForSessionWindow(file, notBeforeUtc))
      {
        yield return file;
      }
    }
  }

  private static bool ShouldIncludeLogFileForSessionWindow(
      RobotStudioLogFileInfo file,
      DateTime? notBeforeUtc)
  {
    if (notBeforeUtc is null)
    {
      return true;
    }

    var cutoffUtc = notBeforeUtc.Value;
    if (file.LastWriteTimeUtc >= cutoffUtc)
    {
      return true;
    }

    if (TryParseRobotStudioTimestampFromLogFileName(file.Path, out var fileNameTimestampUtc)
        && fileNameTimestampUtc >= cutoffUtc)
    {
      return true;
    }

    return false;
  }

  private static bool TryParseRobotStudioTimestampFromLogFileName(string logPath, out DateTime timestampUtc)
  {
    timestampUtc = default;

    var fileName = Path.GetFileNameWithoutExtension(logPath) ?? string.Empty;
    var parts = fileName.Split('-', StringSplitOptions.RemoveEmptyEntries);
    if (parts.Length < 3)
    {
      return false;
    }

    var datePart = parts[1];
    var timePart = parts[2];
    if (datePart.Length != 8 || timePart.Length != 6)
    {
      return false;
    }

    if (!DateTime.TryParseExact(
            datePart + timePart,
            "yyyyMMddHHmmss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out var parsed))
    {
      return false;
    }

    timestampUtc = parsed.Kind == DateTimeKind.Utc ? parsed : parsed.ToUniversalTime();
    return true;
  }

  private static Dictionary<string, string> ReadRobotStudioHeader(string logPath)
  {
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var inHeader = false;

    foreach (var rawLine in ReadAllLinesShared(logPath))
    {
      var line = rawLine.Trim();
      if (string.Equals(line, "----HEADER BEGIN----", StringComparison.OrdinalIgnoreCase))
      {
        inHeader = true;
        continue;
      }

      if (string.Equals(line, "----HEADER END----", StringComparison.OrdinalIgnoreCase))
      {
        break;
      }

      if (!inHeader)
      {
        continue;
      }

      var separator = line.IndexOf('=');
      if (separator <= 0)
      {
        continue;
      }

      var key = line[..separator].Trim();
      var value = line[(separator + 1)..].Trim();
      if (!string.IsNullOrWhiteSpace(key))
      {
        result[key] = value;
      }
    }

    return result;
  }

  private static string? GetRsaddinId(string? rsaddinPath)
  {
    var normalized = (rsaddinPath ?? string.Empty).Trim();
    if (string.IsNullOrWhiteSpace(normalized))
    {
      return null;
    }

    var fileName = Path.GetFileNameWithoutExtension(normalized);
    return string.IsNullOrWhiteSpace(fileName) ? null : fileName;
  }

  private static object BuildLogDiscoveryPayload(RobotStudioAddinLoadLogEvidence addinLoadEvidence, string? usageLogsRoot, string? errorLogsRoot)
  {
    var usage = DiscoverLogs("usage", usageLogsRoot, maxFiles: 3);
    var error = DiscoverLogs("error", errorLogsRoot, maxFiles: 3);

    return new
    {
      usageLogs = ToLogDiscoveryPayload(usage),
      errorLogs = ToLogDiscoveryPayload(error),
      addinLoadEvidence = new
      {
        addinId = addinLoadEvidence.PackageId,
        loadProgressEntries = addinLoadEvidence.LoadProgressEntries,
        loadFailureEntries = addinLoadEvidence.LoadFailureEntries,
        ignoredFailureEntries = addinLoadEvidence.IgnoredFailureEntries
      }
    };
  }

  internal static (string? addinType, string? licenseFeature) ParseRsaddinManifest(string? rsaddinPath)
  {
    if (string.IsNullOrWhiteSpace(rsaddinPath) || !File.Exists(rsaddinPath))
    {
      return (null, null);
    }

    try
    {
      var content = File.ReadAllText(rsaddinPath);
      var typeMatch = System.Text.RegularExpressions.Regex.Match(content, @"<AddInType>\s*([^<]+)\s*</AddInType>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
      var featureMatch = System.Text.RegularExpressions.Regex.Match(content, @"<LicenseFeature>\s*([^<]+)\s*</LicenseFeature>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

      return (
          typeMatch.Success ? typeMatch.Groups[1].Value.Trim() : null,
          featureMatch.Success ? featureMatch.Groups[1].Value.Trim() : null
      );
    }
    catch
    {
      return (null, null);
    }
  }

  internal static RobotStudioAddinLoadState GetAddinLoadState(
      string addinId,
      string? rsaddinPath,
      string? usageLogsRoot,
      string? errorLogsRoot,
      DateTime? notBeforeUtc,
      RobotStudioLicenseDiagnostics? licenseDiagnostics = null)
  {
    var evidence = CollectAddinLoadLogEvidenceFromLatestFiles(
        addinId,
        usageLogsRoot,
        errorLogsRoot,
        maxFilesPerKind: 2,
        notBeforeUtc: notBeforeUtc);
    var load = ClassifyAddinLoad(evidence);

    if (!string.IsNullOrWhiteSpace(rsaddinPath))
    {
      var (_, manifestFeature) = ParseRsaddinManifest(rsaddinPath);

      if (!string.IsNullOrWhiteSpace(manifestFeature)
          && licenseDiagnostics is not null
          && licenseDiagnostics.Found
          && !string.Equals(licenseDiagnostics.LicenseLevel?.Trim(), "Trial", StringComparison.OrdinalIgnoreCase))
      {
        var availableFeatures = (licenseDiagnostics.LicenseFeatures ?? string.Empty)
            .Split(LicenseFeatureSeparators, StringSplitOptions.RemoveEmptyEntries);
        var hasFeature = availableFeatures.Any(f => string.Equals(f.Trim(), manifestFeature, StringComparison.OrdinalIgnoreCase));

        if (!hasFeature && load.Status is not "loaded" and not "activated")
        {
          load = new RobotStudioAddinLoadClassification
          {
            Code = "ADDIN_LOAD_LICENSE_FEATURE_MISSING",
            Status = "license_feature_missing",
            Ok = false,
            Evidence = load.Evidence.Count > 0 ? load.Evidence : new[] { $"Required license feature: {manifestFeature}" },
            Hint = $"Add-in requires license feature '{manifestFeature}', which was not found in RobotStudio license features ({licenseDiagnostics.LicenseFeatures ?? "none"}). RobotStudio silently skips loading add-ins with unfulfilled license features."
          };
        }
      }
    }

    return new RobotStudioAddinLoadState
    {
      Evidence = evidence,
      Load = load
    };
  }

  internal static RobotStudioAddinLoadClassification ClassifyAddinLoad(RobotStudioAddinLoadLogEvidence addinLoadEvidence)
  {
    var activatedSignal = addinLoadEvidence.LoadProgressEntries.FirstOrDefault(line => IsAddinEvent(line, "ActivatedPP", addinLoadEvidence.PackageId));
    var loadedSignal = addinLoadEvidence.LoadProgressEntries.FirstOrDefault(line => IsAddinEvent(line, "AddinLoaded", addinLoadEvidence.PackageId));
    var firstFailureEvidence = addinLoadEvidence.FirstFailureEvidence
        ?? (addinLoadEvidence.LoadFailureEntries.Count > 0 ? addinLoadEvidence.LoadFailureEntries[0] : null);
    var hasEntrypointFailure = !string.IsNullOrWhiteSpace(firstFailureEvidence);
    var hasTargetFailure = addinLoadEvidence.LoadFailureEntries.Count > 0;
    var hasNoProgressSignal = addinLoadEvidence.LoadProgressEntries.Count == 0;

    var startupFailureEvidence = SelectStartupFailureEvidence(addinLoadEvidence) ?? firstFailureEvidence;

    if (hasEntrypointFailure && (!string.IsNullOrWhiteSpace(loadedSignal) || !string.IsNullOrWhiteSpace(activatedSignal)))
    {
      var successSignal = activatedSignal ?? loadedSignal!;
      return new RobotStudioAddinLoadClassification
      {
        Code = "ADDIN_LOAD_SUCCEEDED",
        Status = activatedSignal is not null ? "activated" : "loaded",
        Ok = true,
        Evidence = new[] { firstFailureEvidence!, successSignal },
        Hint = "Addin load detected after a startup exception; the initial failure is preserved as primary evidence.",
        FirstAddinEntrypointException = addinLoadEvidence.FirstFailureLine,
        StartupFailureReason = StripLogEvidencePrefix(startupFailureEvidence),
        HadStartupException = true
      };
    }

    if (hasTargetFailure || (hasEntrypointFailure && hasNoProgressSignal))
    {
      var failureEvidence = hasTargetFailure
          ? addinLoadEvidence.LoadFailureEntries.Take(3).ToArray()
          : new[] { firstFailureEvidence! };
      return new RobotStudioAddinLoadClassification
      {
        Code = hasTargetFailure ? "ADDIN_LOAD_FAILED" : "ADDIN_LOAD_FAILED_WITH_EXCEPTION",
        Status = "failed",
        Ok = false,
        Evidence = failureEvidence,
        Hint = hasTargetFailure
            ? "RobotStudio ErrorLogs contain target add-in load failure entries. Use 'logs tail --path <file>' for details."
            : "RobotStudio logs contain an add-in startup exception before AddinLoaded was observed.",
        FirstAddinEntrypointException = addinLoadEvidence.FirstFailureLine,
        StartupFailureReason = StripLogEvidencePrefix(startupFailureEvidence),
        HadStartupException = false
      };
    }

    if (!string.IsNullOrWhiteSpace(activatedSignal))
    {
      return new RobotStudioAddinLoadClassification
      {
        Code = "ADDIN_LOAD_SUCCEEDED",
        Status = "activated",
        Ok = true,
        Evidence = new[] { activatedSignal },
        Hint = "ActivatedPP entry detected in latest-session usage logs."
      };
    }

    if (!string.IsNullOrWhiteSpace(loadedSignal))
    {
      return new RobotStudioAddinLoadClassification
      {
        Code = "ADDIN_LOAD_SUCCEEDED",
        Status = "loaded",
        Ok = true,
        Evidence = new[] { loadedSignal },
        Hint = "AddinLoaded entry detected in latest-session usage logs."
      };
    }

    var loadingSignal = addinLoadEvidence.LoadProgressEntries.FirstOrDefault(line => IsAddinEvent(line, "AddinLoading", addinLoadEvidence.PackageId));
    if (!string.IsNullOrWhiteSpace(loadingSignal))
    {
      return new RobotStudioAddinLoadClassification
      {
        Code = "ADDIN_LOAD_UNKNOWN",
        Status = "loading",
        Ok = false,
        Evidence = new[] { loadingSignal },
        Hint = "AddinLoading entry detected but AddinLoaded not yet observed."
      };
    }

    var addedSignal = addinLoadEvidence.LoadProgressEntries.FirstOrDefault(line => IsAddinEvent(line, "AddinAdded", addinLoadEvidence.PackageId));
    if (!string.IsNullOrWhiteSpace(addedSignal))
    {
      if (IsPowerPacAddedEntry(addedSignal))
      {
        return new RobotStudioAddinLoadClassification
        {
          Code = "ADDIN_AWAITING_ACTIVATION",
          Status = "awaiting manual activation",
          Ok = true,
          Evidence = new[] { addedSignal },
          Hint = "AddinAdded entry detected for PowerPac; awaiting manual activation in RobotStudio UI."
        };
      }

      return new RobotStudioAddinLoadClassification
      {
        Code = "ADDIN_LOAD_UNKNOWN",
        Status = "added",
        Ok = false,
        Evidence = new[] { addedSignal },
        Hint = "AddinAdded entry detected but AddinLoaded not yet observed."
      };
    }

    return new RobotStudioAddinLoadClassification
    {
      Code = "ADDIN_LOAD_UNKNOWN",
      Status = "unknown",
      Ok = false,
      Evidence = Array.Empty<string>(),
      Hint = "No definitive add-in load entries found in recent logs."
    };
  }

  private static object ToAddinLoadPayload(RobotStudioAddinLoadClassification addinLoad)
  {
    return new
    {
      code = addinLoad.Code,
      status = addinLoad.Status,
      ok = addinLoad.Ok,
      evidence = addinLoad.Evidence,
      hint = addinLoad.Hint,
      firstAddinEntrypointException = addinLoad.FirstAddinEntrypointException,
      startupFailureReason = addinLoad.StartupFailureReason,
      hadStartupException = addinLoad.HadStartupException
    };
  }

  private static string? SelectStartupFailureEvidence(RobotStudioAddinLoadLogEvidence addinLoadEvidence)
  {
    static int Rank(string entry)
    {
      if (entry.Contains("Missing or invalid", StringComparison.OrdinalIgnoreCase))
      {
        return 0;
      }

      if (entry.Contains("InvalidOperationException", StringComparison.OrdinalIgnoreCase))
      {
        return 1;
      }

      if (entry.Contains("TargetInvocationException", StringComparison.OrdinalIgnoreCase))
      {
        return 2;
      }

      if (entry.Contains("Exception has been thrown by the target of an invocation", StringComparison.OrdinalIgnoreCase))
      {
        return 3;
      }

      if (entry.Contains("RobotStudio .NET exception", StringComparison.OrdinalIgnoreCase))
      {
        return 4;
      }

      return int.MaxValue;
    }

    return addinLoadEvidence.LoadFailureEntries.Concat(addinLoadEvidence.IgnoredFailureEntries)
        .OrderBy(Rank)
        .FirstOrDefault()
        ?? (addinLoadEvidence.LoadFailureEntries.Count > 0 ? addinLoadEvidence.LoadFailureEntries[0] : null);
  }

  private static bool IsDefinitiveAddinLoadFailure(RobotStudioAddinLoadClassification addinLoad)
  {
    return string.Equals(addinLoad.Status, "failed", StringComparison.OrdinalIgnoreCase)
        || string.Equals(addinLoad.Status, "license_feature_missing", StringComparison.OrdinalIgnoreCase)
        || addinLoad.Code is "ADDIN_LOAD_FAILED" or "ADDIN_LOAD_FAILED_WITH_EXCEPTION" or "ADDIN_LOAD_LICENSE_FEATURE_MISSING"
        || addinLoad.HadStartupException;
  }

  private static void AppendAddinFailureEvidence(
      string line,
      string normalizedPackageId,
      string filePath,
      List<string> loadFailureEntries,
      List<string> ignoredFailureEntries,
      ref string? firstFailureLine,
      ref string? firstFailureEvidence,
      ref bool insideBenignExceptionBlock)
  {
    var evidence = $"{filePath}: {line}";

    // Once a benign Silent-marked exception's summary line is seen, its whole
    // "----EXCEPTION BEGIN----"..."----EXCEPTION END----" dump must stay benign too -
    // the inner stack-frame lines independently match LooksLikeAddinFailure (they
    // contain the word "Exception" as part of .NET type/parameter names) and would
    // otherwise become a *new*, unfiltered firstFailureLine right after the real one
    // was correctly suppressed (found via live verification: RobotStudio's
    // CodeSnippetManager XmlException dump re-triggered this on its "----EXCEPTION
    // BEGIN----" line even though the summary line itself was filtered).
    if (insideBenignExceptionBlock)
    {
      ignoredFailureEntries.Add(evidence);
      if (IsExceptionBlockEndMarker(line))
      {
        insideBenignExceptionBlock = false;
      }

      return;
    }

    if (!LooksLikeAddinFailure(line))
    {
      return;
    }

    if (IsBenignPlatformLogEntry(line) && !MentionsTargetAddin(line, normalizedPackageId))
    {
      ignoredFailureEntries.Add(evidence);
      if (IsSilentPlatformException(line))
      {
        insideBenignExceptionBlock = true;
      }

      return;
    }

    firstFailureLine ??= line;
    firstFailureEvidence ??= evidence;

    if (MentionsTargetAddin(line, normalizedPackageId) || LooksLikeGenericAddinLoadFailure(line))
    {
      loadFailureEntries.Add(evidence);
      return;
    }

    ignoredFailureEntries.Add(evidence);
  }

  private static bool IsExceptionBlockEndMarker(string line)
  {
    return string.Equals(line.Trim(), "----EXCEPTION END----", StringComparison.OrdinalIgnoreCase);
  }

  private static bool IsBenignPlatformLogEntry(string line)
  {
    return line.Contains("UIThreadWatchdog", StringComparison.OrdinalIgnoreCase)
        || line.Contains("ABB.Kairos.ClientApi.AiService.ApiException", StringComparison.OrdinalIgnoreCase)
        || IsSilentPlatformException(line);
  }

  /// <summary>
  /// RobotStudio tags its own generic unhandled-exception telemetry as
  /// "&lt;timestamp&gt;|Exception|&lt;guid&gt;|&lt;TypeName&gt;|Silent" (vs. "|UserVisible"
  /// for exceptions it shows to the user). This is RobotStudio's own judgment that
  /// the exception didn't warrant interrupting the user - a reasonable proxy for
  /// "not an add-in load failure" for any exception that doesn't separately mention
  /// the target add-in (MentionsTargetAddin is still checked by the caller).
  /// </summary>
  private static bool IsSilentPlatformException(string line)
  {
    return line.Contains("|Exception|", StringComparison.OrdinalIgnoreCase)
        && line.TrimEnd().EndsWith("|Silent", StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>
  /// True if the log line is "...|eventName|addinId" (optionally followed by more fields). The id must match
  /// the whole field, so that "MyAddin" is not reported as loaded because "MyAddin.Tools" was.
  /// </summary>
  private static bool IsAddinEvent(string line, string eventName, string addinId)
  {
    var fields = line.Split('|');
    for (var i = 1; i < fields.Length - 1; i++)
    {
      if (string.Equals(fields[i], eventName, StringComparison.OrdinalIgnoreCase)
          && string.Equals(fields[i + 1].Trim(), addinId, StringComparison.OrdinalIgnoreCase))
      {
        return true;
      }
    }

    return false;
  }

  private static bool IsPowerPacAddedEntry(string addedEvidence)
  {
    var rawLine = StripLogEvidencePrefix(addedEvidence) ?? addedEvidence;
    var fields = rawLine.Split('|');
    return fields.Length > 0 && string.Equals(fields[^1].Trim(), "PowerPac", StringComparison.OrdinalIgnoreCase);
  }

  private static bool MentionsTargetAddin(string line, string normalizedPackageId)
  {
    return line.Contains(normalizedPackageId, StringComparison.OrdinalIgnoreCase)
        || line.Contains($"{normalizedPackageId}.rsaddin", StringComparison.OrdinalIgnoreCase);
  }

  private static bool LooksLikeAddinFailure(string line)
  {
    return line.Contains("Failed to load", StringComparison.OrdinalIgnoreCase)
        || line.Contains("|Error|", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Exception", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Missing or invalid ROBOTSTUDIO_DEMO_MODE", StringComparison.OrdinalIgnoreCase)
        || line.Contains("ROBOTSTUDIO_DEMO_MODE", StringComparison.OrdinalIgnoreCase);
  }

  private static bool LooksLikeGenericAddinLoadFailure(string line)
  {
    return line.Contains("ReflectionTypeLoadException", StringComparison.OrdinalIgnoreCase)
        || line.Contains("LoaderException", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Unable to load one or more of the requested types", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Could not load file or assembly", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Assembly.GetTypes", StringComparison.OrdinalIgnoreCase)
        || line.Contains("RobotStudio.ExtensionManagement.Addin.TryLoad", StringComparison.OrdinalIgnoreCase);
  }

  private static string? StripLogEvidencePrefix(string? evidence)
  {
    if (string.IsNullOrWhiteSpace(evidence))
    {
      return null;
    }

    var separator = evidence.IndexOf(": ", StringComparison.Ordinal);
    return separator >= 0 && separator + 2 < evidence.Length
        ? evidence[(separator + 2)..].Trim()
        : evidence.Trim();
  }

  private static IEnumerable<string> ReadAllLinesShared(string path)
  {
    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);

    while (!reader.EndOfStream)
    {
      yield return reader.ReadLine() ?? string.Empty;
    }
  }

  internal static (bool ok, string reason) EvaluateLicenseReadinessForAddinLoad(RobotStudioLicenseDiagnostics diagnostics)
  {
    if (!diagnostics.Found)
    {
      return (false, string.IsNullOrWhiteSpace(diagnostics.Error)
          ? "License info unavailable from RobotStudio usage logs."
          : $"License info unavailable: {diagnostics.Error}");
    }

    if (string.IsNullOrWhiteSpace(diagnostics.LicenseLevel))
    {
      return (false, "RobotStudio license level is not reported in usage logs.");
    }

    if (string.Equals(diagnostics.LicenseLevel.Trim(), "Free", StringComparison.OrdinalIgnoreCase))
    {
      return (false, "RobotStudio license level is Free, which does not permit add-in startup.");
    }

    return (true, "License info indicates a non-Free license level.");
  }

  private static string ToStageCode(AddinReadinessStage stage) => stage switch
  {
    AddinReadinessStage.Passed => "passed",
    AddinReadinessStage.Installation => "installation",
    AddinReadinessStage.Process => "process",
    AddinReadinessStage.License => "license",
    _ => "addin_load"
  };

  internal static IEnumerable<string> ResolveDistributionPackageRoots(string? distributionPackagesRoot, string? distributionPackagesRoot2)
  {
    var overrides = new[] { distributionPackagesRoot, distributionPackagesRoot2 }
        .Select(root => (root ?? string.Empty).Trim())
        .Where(root => !string.IsNullOrWhiteSpace(root))
        .Select(root => root!)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    if (overrides.Length > 0)
    {
      return overrides;
    }

    return new[]
    {
      DefaultUserDistributionPackagesRoot,
      DefaultUserDistributionPackagesRoot2
    }
    .Where(root => !string.IsNullOrWhiteSpace(root))
    .Select(root => root!)
    .Distinct(StringComparer.OrdinalIgnoreCase);
  }

  private static object ToPackagePayload(PackagePathDiagnostics diagnostics) => new
  {
    installed = diagnostics.Installed,
    packageId = diagnostics.PackageId,
    searchedRoots = diagnostics.SearchedRoots,
    matchedPackages = diagnostics.MatchedPackages,
    evidence = diagnostics.Evidence,
    errors = diagnostics.Errors
  };

  private static object ToLogDiscoveryPayload(RobotStudioLogDiscovery discovery) => new
  {
    kind = discovery.Kind,
    root = discovery.Root,
    files = discovery.Files.Select(file => new
    {
      path = file.Path,
      lastWriteTimeUtc = file.LastWriteTimeUtc,
      lengthBytes = file.LengthBytes
    }).ToArray(),
    errors = discovery.Errors
  };
}

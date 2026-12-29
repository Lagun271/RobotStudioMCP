using System.Globalization;
using System.Text.Json;

namespace RsCtl;

/// <summary>One JSON file per instance, so that chats running at the same time never overwrite each other.</summary>
internal sealed class InstanceStore(RsCtlPaths paths)
{
  private const string IdPrefix = "rs-";
  private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

  public IReadOnlyList<Instance> Load()
  {
    if (!Directory.Exists(paths.Instances)) return [];

    var instances = new List<Instance>();
    foreach (var file in Directory.EnumerateFiles(paths.Instances, IdPrefix + "*.json"))
    {
      try
      {
        if (JsonSerializer.Deserialize<Instance>(File.ReadAllText(file)) is { } instance) instances.Add(instance);
      }
      catch (Exception ex) when (ex is JsonException or IOException)
      {
        // One damaged or just-removed file must not hide the other instances.
      }
    }

    return [.. instances.OrderBy(i => Number(i.Id))];
  }

  public void Save(Instance instance)
  {
    Directory.CreateDirectory(paths.Instances);
    var file = FileOf(instance.Id);
    var temp = $"{file}.{Guid.NewGuid():N}.tmp";
    File.WriteAllText(temp, JsonSerializer.Serialize(instance, Json));
    File.Move(temp, file, overwrite: true);
  }

  public void Delete(string id) => File.Delete(FileOf(id));

  /// <summary>Call only while holding the start lock. Counts files, not parsed instances, so a damaged one is never reused.</summary>
  public string NextId()
  {
    var highest = Directory.Exists(paths.Instances)
        ? Directory.EnumerateFiles(paths.Instances, IdPrefix + "*.json")
            .Select(f => Number(Path.GetFileNameWithoutExtension(f))).DefaultIfEmpty(0).Max()
        : 0;
    return IdPrefix + (highest + 1).ToString(CultureInfo.InvariantCulture);
  }

  /// <summary>Held by the open file handle, so it is released even if rsctl crashes.</summary>
  public async Task<IDisposable> LockAsync(TimeSpan timeout, CancellationToken cancellationToken)
  {
    Directory.CreateDirectory(paths.Home);
    var deadline = DateTime.UtcNow + timeout;
    while (true)
    {
      try
      {
        return new FileStream(paths.StartLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
      }
      catch (IOException) when (DateTime.UtcNow < deadline)
      {
        await Task.Delay(200, cancellationToken);
      }
      catch (IOException)
      {
        throw new RsCtlException("Another rsctl start is still in progress. Try again in a moment.");
      }
    }
  }

  private string FileOf(string id) => Path.Combine(paths.Instances, id + ".json");

  private static int Number(string id) =>
      int.TryParse(id.AsSpan(Math.Min(IdPrefix.Length, id.Length)), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
}

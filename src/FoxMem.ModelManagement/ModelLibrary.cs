using System.Text.Json;
using System.Text.Json.Serialization;

namespace FoxMem.ModelManagement;

public enum ModelSource { Launcher, Imported, Downloaded }

public sealed record LocalModel(string Id, string FileName, long Bytes, ModelSource Source, bool Available);

/// <param name="GpuLayers">Null lets llama-server choose how much of the model fits on the GPU.</param>
public sealed record ModelOptions(string? DefaultModel = null, int ContextSize = 8192, int? GpuLayers = null);

public sealed class ModelLibrary
{
    public const string LauncherId = "engram-qwen";
    private sealed record Registry(string[] Imports, string[] Downloads, ModelOptions Options,
        string? DownloadFolder = null, int Version = 0);

    private const int CurrentVersion = 1;
    // Leaving nulls out lets an earlier FoxMem read the file after a downgrade.
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly Lock _sync = new();
    private readonly string _registryPath;
    private readonly string? _launcher;
    private Registry _registry;

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxMem", "Models");

    /// <summary>Holds the registry and, unless another folder is chosen, the downloads.</summary>
    public string Folder { get; }
    public string DownloadFolder => _registry.DownloadFolder ?? Folder;
    public ModelOptions Options => _registry.Options;
    public long DiskFree => DriveInfo.GetDrives()
        .Where(d => d.IsReady && DownloadFolder.StartsWith(d.Name, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        .MaxBy(d => d.Name.Length)?.AvailableFreeSpace ?? 0;

    public ModelLibrary(string folder, string? launcher)
    {
        Folder = Directory.CreateDirectory(folder).FullName;
        _registryPath = Path.Combine(Folder, "library.json");
        _launcher = string.IsNullOrWhiteSpace(launcher) ? null : Path.GetFullPath(launcher);
        _registry = File.Exists(_registryPath)
            ? Upgrade(JsonSerializer.Deserialize<Registry>(File.ReadAllText(_registryPath))!)
            : new Registry([], [], new ModelOptions(), Version: CurrentVersion);
    }

    // Before version 1, 99 GPU layers was the default and was saved along with any other setting.
    private static Registry Upgrade(Registry registry) => registry.Version >= CurrentVersion ? registry : registry with
    {
        Version = CurrentVersion,
        Options = registry.Options.GpuLayers == 99 ? registry.Options with { GpuLayers = null } : registry.Options
    };

    private void Save(Registry registry)
    {
        var temp = _registryPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(registry, Json));
        File.Move(temp, _registryPath, true);
        _registry = registry;
    }

    private IEnumerable<(string Path, ModelSource Source)> Files()
    {
        if (_launcher != null)
        {
            yield return (_launcher, ModelSource.Launcher);
        }

        foreach (var file in _registry.Imports.Where(file => file != _launcher))
        {
            yield return (file, ModelSource.Imported);
        }

        // Older registries hold bare filenames, which belong to the default folder.
        foreach (var file in _registry.Downloads)
        {
            yield return (Path.Combine(Folder, file), ModelSource.Downloaded);
        }
    }

    public LocalModel[] List()
    {
        lock (_sync)
        {
            return Files().Select(entry =>
            {
                var file = new FileInfo(entry.Path);
                var id = entry.Source == ModelSource.Launcher ? LauncherId : file.Name;
                return new LocalModel(id, file.Name, file.Exists ? file.Length : 0, entry.Source, file.Exists);
            }).OrderByDescending(m => m.Id == Options.DefaultModel).ToArray();
        }
    }

    public static void CheckFile(string path)
    {
        using var file = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        if (file.Length < 24 || file.Read(magic) != magic.Length || !magic.SequenceEqual("GGUF"u8))
        {
            throw new InvalidDataException("Choose a GGUF model file.");
        }
    }

    public string Resolve(string id)
    {
        lock (_sync)
        {
            var entry = Files().FirstOrDefault(item => item.Source == ModelSource.Launcher
                ? id == LauncherId : id == Path.GetFileName(item.Path));
            if (entry.Path == null || !File.Exists(entry.Path))
            {
                throw new InvalidDataException("This model is missing. Select another model or import it again.");
            }

            CheckFile(entry.Path);
            return entry.Path;
        }
    }

    public void Import(string path)
    {
        if (!IsLocalPath(path) || !path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Enter the full path to a local .gguf file.");
        }

        path = Path.GetFullPath(path);
        CheckFile(path);
        lock (_sync)
        {
            CheckName(Path.GetFileName(path));
            Save(_registry with { Imports = [.. _registry.Imports, path] });
        }
    }

    private static bool IsLocalPath(string path) => !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && !path.StartsWith("//");

    /// <summary>Sets where new downloads go. Existing models stay where they are.</summary>
    internal void SetDownloadFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            path = null;
        }
        else if (!IsLocalPath(path))
        {
            throw new InvalidDataException("Enter the full path to a local folder.");
        }
        else
        {
            try
            {
                path = Directory.CreateDirectory(Path.GetFullPath(path)).FullName;
                var probe = Path.Combine(path, Path.GetRandomFileName());
                using var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1,
                    FileOptions.DeleteOnClose);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new InvalidDataException("FoxMem cannot write to this folder. Check the path and permissions.");
            }
        }

        lock (_sync)
        {
            Save(_registry with { DownloadFolder = path });
        }
    }

    private void CheckName(string name)
    {
        if (List().Any(m => m.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("This filename is already in your library.");
        }
    }

    public void Configure(ModelOptions options)
    {
        lock (_sync)
        {
            if (options.ContextSize is < 512 or > 131072 || options.GpuLayers is < 0 or > 999)
            {
                throw new InvalidDataException("Use 512 to 131072 context tokens and 0 to 999 GPU layers.");
            }

            if (options.DefaultModel != null)
            {
                Resolve(options.DefaultModel);
            }

            Save(_registry with { Options = options });
        }
    }

    internal void Install(string name, string temp)
    {
        lock (_sync)
        {
            CheckName(name);
            var path = Path.Combine(DownloadFolder, name);
            File.Move(temp, path);
            try
            {
                Save(_registry with { Downloads = [.. _registry.Downloads, path] });
            }
            catch
            {
                File.Move(path, temp);
                throw;
            }
        }
    }

    internal void Remove(string id)
    {
        lock (_sync)
        {
            var item = List().SingleOrDefault(m => m.Id == id);
            if (item == null || item.Source == ModelSource.Launcher || item.Id == Options.DefaultModel)
            {
                throw new InvalidDataException("Choose a removable model that is not the default.");
            }

            if (item.Source == ModelSource.Downloaded)
            {
                var file = _registry.Downloads.Single(p => Path.GetFileName(p) == item.FileName);
                File.Delete(Path.Combine(Folder, file));
                Save(_registry with { Downloads = _registry.Downloads.Except([file]).ToArray() });
            }
            else
            {
                Save(_registry with
                {
                    Imports = _registry.Imports.Where(p => Path.GetFileName(p) != item.FileName).ToArray()
                });
            }
        }
    }
}

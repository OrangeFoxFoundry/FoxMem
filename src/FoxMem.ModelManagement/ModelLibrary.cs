using System.Text.Json;

namespace FoxMem.ModelManagement;

public enum ModelSource { Launcher, Imported, Downloaded }

public sealed record LocalModel(string Id, string FileName, long Bytes, ModelSource Source, bool Available);

public sealed record ModelOptions(string? DefaultModel = null, int ContextSize = 8192, int GpuLayers = 99);

public sealed class ModelLibrary
{
    public const string LauncherId = "engram-qwen";
    private sealed record Registry(string[] Imports, string[] Downloads, ModelOptions Options);

    private readonly Lock _sync = new();
    private readonly string _registryPath;
    private readonly string? _launcher;
    private Registry _registry;

    public string Folder { get; }
    public ModelOptions Options => _registry.Options;

    public ModelLibrary(string folder, string? launcher)
    {
        Folder = Directory.CreateDirectory(folder).FullName;
        _registryPath = Path.Combine(Folder, "library.json");
        _launcher = string.IsNullOrWhiteSpace(launcher) ? null : Path.GetFullPath(launcher);
        _registry = File.Exists(_registryPath)
            ? JsonSerializer.Deserialize<Registry>(File.ReadAllText(_registryPath))!
            : new Registry([], [], new ModelOptions());
    }

    private void Save(Registry registry)
    {
        var temp = _registryPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(registry));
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

        foreach (var file in ModelCatalogue.Models.Where(m => _registry.Downloads.Contains(m.FileName)))
        {
            yield return (Path.Combine(Folder, file.FileName), ModelSource.Downloaded);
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
}

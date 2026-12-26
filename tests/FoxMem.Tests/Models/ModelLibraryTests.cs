using FoxMem.ModelManagement;

namespace FoxMem.Tests.Models;

public sealed class ModelLibraryTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private string Folder => Path.Combine(_root.FullName, "models");

    private string CreateFile(string name)
    {
        var path = Path.Combine(_root.FullName, name);
        File.WriteAllBytes(path, [.. "GGUF"u8, .. new byte[28]]);
        return path;
    }

    [Fact]
    public void ImportAndDefaultPersistWithoutCopyingWeights()
    {
        var launcher = CreateFile("original.gguf");
        var file = CreateFile("new model.gguf");
        var library = new ModelLibrary(Folder, launcher);
        library.Import(file);
        var options = new ModelOptions(Path.GetFileName(file), 4096, 0);
        library.Configure(options);

        var reopened = new ModelLibrary(Folder, launcher);
        Assert.Equal(options, reopened.Options);
        Assert.Equal(file, reopened.Resolve(reopened.List().First().Id));
        Assert.Equal(launcher, reopened.Resolve(ModelLibrary.LauncherId));
        Assert.Throws<InvalidDataException>(() => reopened.Remove(options.DefaultModel!));
        Assert.Throws<InvalidDataException>(() => reopened.Remove(ModelLibrary.LauncherId));
        reopened.Configure(new ModelOptions());
        reopened.Remove(options.DefaultModel!);
        Assert.Single(reopened.List());
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void OnlyDownloadedFilesAreDeleted()
    {
        var library = new ModelLibrary(Folder, null);
        var name = ModelCatalogue.Models.First().FileName;
        library.Install(name, CreateFile("partial"));
        var path = library.Resolve(name);
        library.Remove(name);
        Assert.False(File.Exists(path));
        Assert.Empty(new ModelLibrary(Folder, null).List());
    }

    [Fact]
    public void RejectsNonModelsDuplicateNamesAndUnregisteredPaths()
    {
        var file = CreateFile("model.gguf");
        var library = new ModelLibrary(Folder, null);
        var invalid = Path.Combine(_root.FullName, "broken.gguf");
        File.WriteAllText(invalid, new string('x', 64));
        Assert.Throws<InvalidDataException>(() => library.Import(invalid));
        Assert.Throws<InvalidDataException>(() => library.Import(CreateFile("example.txt")));
        Assert.Throws<InvalidDataException>(() => library.Resolve(file));
        Assert.Throws<InvalidDataException>(() => library.Remove("../model.gguf"));
        library.Import(file);
        Assert.Throws<InvalidDataException>(() => library.Import(file));
        File.Delete(file);
        Assert.False(Assert.Single(library.List()).Available);
        Assert.Throws<InvalidDataException>(() => library.Resolve("model.gguf"));
    }

    [Fact]
    public void ChangingTheDownloadFolderKeepsExistingModels()
    {
        var first = ModelCatalogue.Models[0].FileName;
        var second = ModelCatalogue.Models[1].FileName;
        var chosen = Path.Combine(_root.FullName, "other drive");
        Directory.CreateDirectory(Folder);
        File.Move(CreateFile("old"), Path.Combine(Folder, first));
        File.WriteAllText(Path.Combine(Folder, "library.json"),
            $$$"""{"Imports":[],"Downloads":["{{{first}}}"],"Options":{"ContextSize":4096,"GpuLayers":0}}""");

        var library = new ModelLibrary(Folder, null);
        Assert.Equal(Folder, library.DownloadFolder);
        library.SetDownloadFolder(chosen);
        library.Install(second, CreateFile("partial"));
        Assert.Equal([Path.Combine(chosen, second)], Directory.GetFiles(chosen));

        var reopened = new ModelLibrary(Folder, null);
        Assert.Equal(chosen, reopened.DownloadFolder);
        Assert.Equal(4096, reopened.Options.ContextSize);
        Assert.Equal(Path.Combine(Folder, first), reopened.Resolve(first));
        Assert.Equal(Path.Combine(chosen, second), reopened.Resolve(second));

        reopened.SetDownloadFolder(null);
        Assert.Equal(Folder, reopened.DownloadFolder);
        reopened.Remove(second);
        reopened.Remove(first);
        Assert.False(File.Exists(Path.Combine(chosen, second)));
        Assert.False(File.Exists(Path.Combine(Folder, first)));
        Assert.Empty(new ModelLibrary(Folder, null).List());
    }

    [Fact]
    public void TheOldGpuLayerDefaultBecomesAutomaticOnce()
    {
        Directory.CreateDirectory(Folder);
        var registry = Path.Combine(Folder, "library.json");
        File.WriteAllText(registry,
            """{"Imports":[],"Downloads":[],"Options":{"DefaultModel":null,"ContextSize":4096,"GpuLayers":99}}""");

        var library = new ModelLibrary(Folder, null);
        Assert.Equal(new ModelOptions(null, 4096), library.Options);
        library.Configure(library.Options);
        Assert.DoesNotContain("GpuLayers", File.ReadAllText(registry));

        library.Configure(library.Options with { GpuLayers = 99 });
        Assert.Equal(99, new ModelLibrary(Folder, null).Options.GpuLayers);
    }

    [Fact]
    public void RejectsUnusableDownloadFolders()
    {
        var library = new ModelLibrary(Folder, null);
        Assert.Throws<InvalidDataException>(() => library.SetDownloadFolder("models"));
        Assert.Throws<InvalidDataException>(() => library.SetDownloadFolder(@"\\server\share"));
        Assert.Throws<InvalidDataException>(() => library.SetDownloadFolder(CreateFile("file")));
        Assert.Equal(Folder, library.DownloadFolder);
    }

    [Theory]
    [InlineData(128, 1)]
    [InlineData(4096, -1)]
    [InlineData(131073, 12)]
    public void RejectsInvalidServerSettings(int context, int layers)
    {
        var library = new ModelLibrary(Folder, null);
        Assert.Throws<InvalidDataException>(() => library.Configure(new ModelOptions(null, context, layers)));
    }

    public void Dispose() => _root.Delete(true);
}

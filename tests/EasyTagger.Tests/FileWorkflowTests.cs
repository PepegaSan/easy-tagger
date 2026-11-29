using System.Text.Json;
using EasyTagger.Core;

namespace EasyTagger.Tests;

public sealed class FileWorkflowTests : IDisposable
{
    readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("easytagger-files-");
    string InFolder(string name) => Path.Combine(_folder.FullName, name);

    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    [InlineData("rename_only")]
    public void UndoLeavesAReplacementWithTheSameSizeAndDatesAlone(string action)
    {
        var source = InFolder("clip.mp4");
        File.WriteAllText(source, "first");
        var entry = Renamer.ApplyTag(source, new FaceModel { Name = "[Nova]", Folder = _folder.FullName }, action);
        var json = JsonSerializer.Serialize(entry, ConfigStore.JsonOptions);
        var reloaded = JsonSerializer.Deserialize<TagOutcome>(json, ConfigStore.JsonOptions)!;
        var archived = InFolder("archived.mp4");
        File.Move(entry.TargetPath, archived);
        File.WriteAllText(entry.TargetPath, "other");
        File.SetCreationTimeUtc(entry.TargetPath, File.GetCreationTimeUtc(archived));
        File.SetLastWriteTimeUtc(entry.TargetPath, File.GetLastWriteTimeUtc(archived));

        Assert.Throws<IOException>(() => Renamer.UndoTag(reloaded));
        Assert.Equal("other", File.ReadAllText(entry.TargetPath));
        Assert.Equal("first", File.ReadAllText(archived));
    }

    [Fact]
    public void UndoOfACopyStillWorksAfterRestart()
    {
        var path = InFolder("clip.mp4");
        File.WriteAllText(path, "source");
        var entry = Renamer.ApplyTag(path, new FaceModel { Name = "Nova", Folder = _folder.FullName }, "copy");
        var json = JsonSerializer.Serialize(entry, ConfigStore.JsonOptions);
        var reloaded = JsonSerializer.Deserialize<TagOutcome>(json, ConfigStore.JsonOptions)!;

        Assert.Equal(path, Renamer.UndoTag(reloaded));
        Assert.Equal("source", File.ReadAllText(path));
        Assert.False(File.Exists(entry.TargetPath));
    }

    [Fact]
    public void CopyBasedMoveAndUndoTrackTheDestinationFile()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var original = InFolder("clip.mp4");
        File.WriteAllText(original, "video");
        // Two Windows roots for one test directory exercise the cross-root copy/delete path.
        var model = new FaceModel { Name = "Nova", Folder = @"\\?\" + _folder.FullName };
        var entry = Renamer.ApplyTag(original, model, "move");
        Assert.False(File.Exists(original));
        Assert.Equal("video", File.ReadAllText(entry.TargetPath));
        Assert.Equal(FileVersion.TryRead(entry.TargetPath, true), entry.TargetVersion);
        Assert.Equal(original, Renamer.UndoTag(entry));
        Assert.Equal("video", File.ReadAllText(original));
        Assert.False(File.Exists(entry.TargetPath));
    }

    [Fact]
    public void OldHistoryWithoutAnIdentityCannotDeleteAFile()
    {
        var path = InFolder("clip.mp4");
        File.WriteAllText(path, "keep");
        var json = JsonSerializer.Serialize(new { source_path = InFolder("other.mp4"), target_path = path, action = "copy" });
        var legacy = JsonSerializer.Deserialize<TagOutcome>(json, ConfigStore.JsonOptions)!;

        Assert.Throws<InvalidOperationException>(() => Renamer.UndoTag(legacy));
        Assert.Equal("keep", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("clip.mkv", false)]
    [InlineData("clip.mkv", true)]
    [InlineData("clip.mp4", false)]
    [InlineData("clip.mp4", true)]
    public void FailedPublicationLeavesTheOriginalInPlace(string name, bool keepOriginal)
    {
        var source = InFolder(name);
        File.WriteAllText(source, "original");
        var version = FileVersion.TryRead(source, true)!;
        var temporary = InFolder("encoded.tmp");
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(temporary, "encoded");
            using (File.OpenRead(temporary)) // Simulate a failed final rename after a successful encode.
                Assert.ThrowsAny<IOException>(() => Encoder.PublishEncoded(temporary, source, version, keepOriginal, _ => { }));
            File.Delete(temporary);
        }
        else
        {
            Assert.ThrowsAny<IOException>(() => Encoder.PublishEncoded(temporary, source, version, keepOriginal, _ => { }));
        }
        Assert.Equal("original", File.ReadAllText(source));
        Assert.Single(_folder.EnumerateFiles());
    }

    [Theory]
    [InlineData("clip.mkv", false)]
    [InlineData("clip.mkv", true)]
    [InlineData("clip.mp4", false)]
    [InlineData("clip.mp4", true)]
    public void PublicationPreservesOccupiedNamesAndHonorsKeepOriginal(string name, bool keepOriginal)
    {
        var source = InFolder(name);
        var temporary = InFolder("encoded.tmp");
        var backup = InFolder("clip.orig" + Path.GetExtension(source));
        File.WriteAllText(source, "original");
        File.WriteAllText(temporary, "encoded");
        File.WriteAllText(backup, "older backup");
        var version = FileVersion.TryRead(source, true)!;
        var mp4 = InFolder("clip.mp4");
        if (source != mp4)
            File.WriteAllText(mp4, "other video");

        var (result, encodedVersion) = Encoder.PublishEncoded(temporary, source, version, keepOriginal, _ => { });

        Assert.NotNull(encodedVersion);
        Assert.Equal(FileVersion.TryRead(result, true), encodedVersion);
        Assert.Equal("encoded", File.ReadAllText(result));
        Assert.Equal("older backup", File.ReadAllText(backup));
        if (source != mp4)
        {
            Assert.Equal(InFolder("clip (2).mp4"), result);
            Assert.Equal("other video", File.ReadAllText(mp4));
            Assert.False(File.Exists(source));
        }
        else
        {
            Assert.Equal(source, result);
        }
        var kept = InFolder("clip.orig (2)" + Path.GetExtension(source));
        Assert.Equal(keepOriginal, File.Exists(kept));
        if (keepOriginal)
            Assert.Equal("original", File.ReadAllText(kept));
        Assert.Empty(_folder.EnumerateFiles("*.__reenc__.mp4"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WatchAcceptsANewFileAtAnIgnoredPathBetweenPolls(bool presentAtStart)
    {
        var path = InFolder("download.mp4");
        File.WriteAllText(path, "first");
        var history = new WatchHistory();
        if (presentAtStart)
            history.IgnoreExisting(path);
        else
            history.Remember(path, WatchHistory.Inspect(path));
        Assert.True(history.ContainsCurrent(path));

        var archived = InFolder("first.mp4");
        File.Move(path, archived);
        File.WriteAllText(path, "other");
        if (OperatingSystem.IsWindows())
        {
            File.SetCreationTimeUtc(path, File.GetCreationTimeUtc(archived));
            File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(archived));
        }
        Assert.False(history.ContainsCurrent(path));
    }

    [Fact]
    public void WatchIgnoresAnExistingDownloadAsItGrowsButDetectsAnUpdatedCopySource()
    {
        var path = InFolder("clip.mp4");
        File.WriteAllText(path, "download");
        var history = new WatchHistory();
        history.IgnoreExisting(path);
        File.AppendAllText(path, " in progress");
        Assert.True(history.ContainsCurrent(path));
        history.Remember(path, WatchHistory.Inspect(path));
        File.AppendAllText(path, " updated after copying");
        Assert.False(history.ContainsCurrent(path));
    }

    public void Dispose()
    {
        foreach (var file in _folder.EnumerateFiles())
            file.Delete();
        _folder.Delete();
    }
}

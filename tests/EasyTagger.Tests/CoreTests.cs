using EasyTagger.Core;

namespace EasyTagger.Tests;

public class RenamerTests
{
    [Fact]
    public void FinalNameDropsDateAndSuffix()
    {
        var result = Renamer.BuildNewStem("Vanessa Hu_260712214720_Hyb.mp4", "Realistic");
        Assert.True(result.MatchedPattern);
        Assert.Equal("Vanessa Hu_Realistic", result.NewStem);
    }

    [Fact]
    public void UnknownNameStillAppendsModel()
    {
        var result = Renamer.BuildNewStem("irgendwas.mp4", "ModelX");
        Assert.False(result.MatchedPattern);
        Assert.Equal("irgendwas_ModelX", result.NewStem);
    }

    [Fact]
    public void TitleIsCutAtTwentyCharacters()
    {
        var result = Renamer.BuildNewStem(
            "Ein ausgesprochen langer Videotitel_260712214720_Hyb.mp4",
            "[Clip] [Hund] [Sitzen]");
        Assert.Equal("Ein ausgesprochen la_[Clip] [Hund] [Sitzen]", result.NewStem);
    }

    [Fact]
    public void IntermediateFileIsNotFinal()
    {
        Assert.False(Renamer.IsFinalOutputName("260712214720_Pro.mp4"));
        Assert.True(Renamer.IsFinalOutputName("Vanessa Hu_260712214720_Hyb.mp4"));
    }

    [Fact]
    public void AlreadyTaggedWhenEveryBracketIsPresent()
    {
        Assert.True(Renamer.IsTaggedWith("clip_[Clip] [Hund] [Sitzen].mp4", "[Clip] [Hund] [Sitzen]"));
        Assert.False(Renamer.IsTaggedWith("clip_[Clip] [Hund].mp4", "[Clip] [Hund] [Sitzen]"));
    }

    [Fact]
    public void PlainModelNameCountsAsTagged()
    {
        Assert.True(Renamer.IsTaggedWith("Vanessa Hu_Realistic.mp4", "Realistic"));
        Assert.True(Renamer.IsTaggedWith("Vanessa Hu_Realistic (2).mp4", "Realistic"));
        Assert.False(Renamer.IsTaggedWith("Vanessa Hu_260712214720_Hyb.mp4", "Realistic"));
        Assert.False(Renamer.IsTaggedWith("Unrealistic.mp4", "Realistic"));
    }

    [Theory]
    [InlineData("clip_Atlas [Studio].mp4", "Nova [Studio]", false)]
    [InlineData("clip_[Studio]_Nova [Garten].mp4", "Nova [Studio]", false)]
    [InlineData("clip_Nova [Studio] (2).mp4", "Nova [Studio]", true)]
    [InlineData("old_title_Nova_X [Garten] [Studio].mp4", "Nova_X [Studio]", true)]
    public void MixedNamesMatchTheModelAndItsCategories(string file, string model, bool expected)
    {
        Assert.Equal(expected, Renamer.IsTaggedWith(file, model));
    }

    [Fact]
    public void UndoAfterReencodeKeepsTheMp4Extension()
    {
        var root = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "clip.mkv");
        var encoded = Path.Combine(root, "out", "clip_[Hund].mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(encoded)!);
        File.WriteAllText(encoded, "video");
        var entry = new TagOutcome(source, encoded, false, "move", TargetVersion: FileVersion.TryRead(encoded, true));
        var restored = Renamer.UndoTag(entry);
        Assert.Equal(Path.Combine(root, "clip.mp4"), restored);
        Assert.True(File.Exists(restored));
    }

    [Fact]
    public void MoveRenamesIntoTheModelFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N"));
        var sourceDir = Path.Combine(root, "in");
        var destDir = Path.Combine(root, "out");
        Directory.CreateDirectory(sourceDir);
        var source = Path.Combine(sourceDir, "Clip_260712214720_Hyb.mp4");
        File.WriteAllText(source, "video");
        var outcome = Renamer.ApplyTag(source, new FaceModel { Name = "[Hund]", Folder = destDir }, "move");
        Assert.False(File.Exists(source));
        Assert.Equal(Path.Combine(destDir, "Clip_[Hund].mp4"), outcome.TargetPath);
        var parked = outcome.TargetPath;
        Assert.Throws<InvalidOperationException>(() =>
            Renamer.ApplyTag(parked, new FaceModel { Name = "[Hund]", Folder = "" }, "move"));
        Assert.True(File.Exists(outcome.TargetPath));
        var restored = Renamer.UndoTag(outcome);
        Assert.Equal(source, restored);
        Assert.True(File.Exists(source));
    }
}

public class ModelGroupTests
{
    [Theory]
    [InlineData("Nova", "Nova [Studio]")]
    [InlineData("[Nova]", "[Nova] [Studio]")]
    [InlineData("Nova [Studio] XL", "Nova [Studio] XL")]
    [InlineData("[Nova] XL", "[Nova] XL [Studio]")]
    public void SavingANameWithACategoryTwiceKeepsItsFreeText(string name, string expected)
    {
        var model = new FaceModel { Name = name };
        List<ModelCategory> catalog = [new() { Id = "studio", Label = "Studio" }];
        var rows = ModelGroups.AssignmentRows(catalog, model);
        rows[0].Selected = rows[0].InName = true;
        ModelGroups.ApplyAssignment(model, rows);
        ModelGroups.ApplyAssignment(model, ModelGroups.AssignmentRows(catalog, model));
        Assert.Equal(expected, model.Name);
        Assert.Contains("studio", ModelGroups.IdsFor(model));

        rows = ModelGroups.AssignmentRows(catalog, model);
        rows[0].InName = false;
        ModelGroups.ApplyAssignment(model, rows);
        Assert.Equal(expected.Replace(" [Studio]", ""), model.Name);
    }

    [Fact]
    public void NameTagKeepsItsChipLabel()
    {
        var groups = ModelGroups.AvailableGroups(
            [new FaceModel { Name = "[Hund] [Studio]" }],
            [],
            "Sonstige");
        var studio = Assert.Single(groups, chip => chip.Id == "studio");
        Assert.Equal("Studio", studio.Label);
    }

    [Fact]
    public void EmptyCategoryStaysVisible()
    {
        var catalog = new List<ModelCategory>();
        ModelGroups.AddCategory(catalog, "Familie");
        var groups = ModelGroups.AvailableGroups([], catalog, "Other");
        Assert.Equal("familie", Assert.Single(groups).Id);
        Assert.Equal(0, groups[0].Count);
    }

    [Fact]
    public void AssignmentWithoutFilenameChangeKeepsTheName()
    {
        var model = new FaceModel { Name = "[Hund]", Folder = @"D:\Videos" };
        ModelGroups.ApplyAssignment(model, [
            new AssignmentRow { Id = "familie", Label = "Familie", Selected = true, InName = false },
        ]);
        Assert.Equal("[Hund]", model.Name);
        Assert.Equal(["familie"], model.Categories);
    }

    [Fact]
    public void FilenameHookAppendsTheCategory()
    {
        var model = new FaceModel { Name = "[Hund]" };
        ModelGroups.ApplyAssignment(model, [
            new AssignmentRow { Id = "familie", Label = "Familie", Selected = true, InName = true },
        ]);
        Assert.Equal("[Hund] [Familie]", model.Name);
    }

    [Fact]
    public void TagTypedIntoTheNameIsKept()
    {
        var model = new FaceModel { Name = "[Hund] [Katze] [Studio]" };
        ModelGroups.ApplyAssignment(model, ModelGroups.AssignmentRows([], new FaceModel { Name = "[Hund] [Katze]" }));
        Assert.Equal("[Hund] [Katze] [Studio]", model.Name);
    }

    [Fact]
    public void TurningTheFilenameHookOffRemovesOnlyThatTag()
    {
        var rows = ModelGroups.AssignmentRows([], new FaceModel { Name = "[Hund] [Katze]" });
        rows[0].InName = false;
        rows[0].Selected = false;
        var model = new FaceModel { Name = "[Hund] [Katze] [Studio]" };
        ModelGroups.ApplyAssignment(model, rows);
        Assert.Equal("[Hund] [Studio]", model.Name);
    }

    [Fact]
    public void HundAndHundeShareOneChip()
    {
        var groups = ModelGroups.AvailableGroups([
            new FaceModel { Name = "[ExampleModel] [Hund]" },
            new FaceModel { Name = "[Katze] [Hunde]" },
        ], [], "Other");
        var hund = Assert.Single(groups, chip => chip.Id == "hund");
        Assert.Equal("Hund", hund.Label);
        Assert.Equal(2, hund.Count);
    }

    [Fact]
    public void ChipsSortByNameWithOtherLast()
    {
        var groups = ModelGroups.AvailableGroups([
            new FaceModel { Name = "[Anna] [Studio]" },
            new FaceModel { Name = "[Bea] [Studio]" },
            new FaceModel { Name = "[Cleo] [Garten]" },
            new FaceModel { Name = "[Dora]" },
        ], [new ModelCategory { Id = "auto", Label = "Auto" }], "Other");
        Assert.Equal(["Auto", "Garten", "Studio", "Other"], groups.Select(chip => chip.Label));
    }

    [Fact]
    public void ModelsSortByName()
    {
        var models = ModelGroups.Filter([
            new FaceModel { Name = "[cleo]" },
            new FaceModel { Name = "[Anna]" },
            new FaceModel { Name = "[Bea]" },
        ], ModelGroups.AllId);
        Assert.Equal(["[Anna]", "[Bea]", "[cleo]"], models.Select(model => model.Name));
    }

    [Fact]
    public void FavPutsTheMostUsedFirst()
    {
        var models = ModelGroups.Filter([
            new FaceModel { Name = "[Anna]", Uses = 2 },
            new FaceModel { Name = "[Cleo]" },
            new FaceModel { Name = "[Bea]" },
            new FaceModel { Name = "[Dora]", Uses = 5 },
        ], ModelGroups.FavId);
        Assert.Equal(["[Dora]", "[Anna]", "[Bea]", "[Cleo]"], models.Select(model => model.Name));
    }
}

public class DownloadTests
{
    [Fact]
    public void ADownloadDraftCanPreviewAllThreeStepsWithoutChangingTheWatchSelection()
    {
        var picker = DownloadPicker.CreateDefault();
        var draft = picker.LastSelection.Copy();
        draft.Type = "video";
        draft.Target = "katze";
        DownloadTags.ToggleContent(picker, "laufen", draft);
        Assert.Equal("[Video] [Katze] [Sitzen] [Laufen]", DownloadTags.SelectionModel(picker, draft).Name);
        Assert.Equal("[Clip] [Hund] [Sitzen]", DownloadTags.SelectionModel(picker).Name);
    }

    [Fact]
    public void SelectionComposesNameAndFolder()
    {
        var picker = DownloadPicker.CreateDefault();
        picker.Types[0].BaseFolder = @"D:\Videos\Downloads\Clips";
        Assert.Equal("[Clip] [Hund] [Sitzen]", DownloadTags.SelectionName(picker));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(@"D:\Videos\Downloads\Clips", "hund")),
            DownloadTags.SelectionFolder(picker));
    }

    [Fact]
    public void NonVideoSkipsReencode()
    {
        var path = Path.Combine(Path.GetTempPath(), "note.txt");
        var config = TagConfig.CreateDefault();
        config.ReencodeEnabled = true;
        Assert.Equal(path, Encoder.MaybeReencode(path, config));
    }

    [Fact]
    public void DuplicateTagIsRejected()
    {
        var picker = DownloadPicker.CreateDefault();
        Assert.Throws<InvalidOperationException>(() => DownloadTags.AddItem(picker, "contents", "Sitzen"));
    }

    [Fact]
    public void EditingATargetChangesItsNameAndFolder()
    {
        var picker = DownloadPicker.CreateDefault();
        picker.Types[0].BaseFolder = @"D:\Videos";
        DownloadTags.UpdateItem(picker, "targets", "hund", "Welpe", "welpen");
        Assert.Equal("welpe", picker.LastSelection.Target);
        Assert.Equal("[Clip] [Welpe] [Sitzen]", DownloadTags.SelectionName(picker));
        Assert.Equal(Path.GetFullPath(Path.Combine(@"D:\Videos", "welpen")), DownloadTags.SelectionFolder(picker));
    }
}

public class ConfigTests
{
    [Fact]
    public void RunningJobsKeepTheirSettingsAcrossProfileChanges()
    {
        var config = TagConfig.CreateDefault();
        config.Action = "copy";
        config.ReencodeEnabled = config.ReencodeKeepOriginal = true;
        config.ReencodeCrf = 17;
        config.FfmpegPath = @"D:\tools\ffmpeg.exe";
        var activeJob = config.SettingsFor(TagConfig.ProfileModels);
        config.SwitchProfile(TagConfig.ProfileDownloads);
        var otherJob = config.SettingsFor(TagConfig.ProfileModels);
        config.SwitchProfile(TagConfig.ProfileModels);
        config.ReencodeEnabled = config.ReencodeKeepOriginal = false;
        config.ReencodeCrf = 30;
        config.Action = "move";
        config.FfmpegPath = "";
        foreach (var job in new[] { activeJob, otherJob })
        {
            Assert.Equal("copy", job.Action);
            Assert.True(job.ReencodeEnabled);
            Assert.True(job.ReencodeKeepOriginal);
            Assert.Equal(17, job.ReencodeCrf);
            Assert.Equal(@"D:\tools\ffmpeg.exe", job.FfmpegPath);
        }
    }

    [Fact]
    public void ProfileSwitchKeepsEachList()
    {
        var config = TagConfig.CreateDefault();
        config.Models[0].Name = "[ExampleModel]";
        config.SwitchProfile(TagConfig.ProfileDownloads);
        Assert.Equal(TagConfig.ProfileDownloads, config.ActiveProfile);
        Assert.Empty(config.Models);
        Assert.Equal("[Clip] [Hund] [Sitzen]", DownloadTags.SelectionName(config.DownloadPicker));
        config.SwitchProfile(TagConfig.ProfileModels);
        Assert.Equal("[ExampleModel]", config.Models[0].Name);
    }

    [Fact]
    public void ThePickerCanUseTheOtherProfileWithoutSwitching()
    {
        var config = TagConfig.CreateDefault();
        config.SwitchProfile(TagConfig.ProfileDownloads);
        config.Action = "copy";
        config.ReencodeEnabled = true;
        config.SwitchProfile(TagConfig.ProfileModels);
        config.Action = "rename_only";

        var downloads = config.PickerProfile(TagConfig.ProfileDownloads);
        downloads.DownloadPicker.LastSelection.Target = "katze";
        var settings = config.SettingsFor(TagConfig.ProfileDownloads);
        Assert.Equal(TagConfig.ProfileModels, config.ActiveProfile);
        Assert.Equal("copy", settings.Action);
        Assert.True(settings.ReencodeEnabled);
        Assert.Equal("rename_only", config.SettingsFor(TagConfig.ProfileModels).Action);

        config.SwitchProfile(TagConfig.ProfileDownloads);
        Assert.Equal("[Clip] [Katze] [Sitzen]", DownloadTags.SelectionName(config.DownloadPicker));
    }

    [Fact]
    public void ProfileSwitchKeepsNumberKeysAndUses()
    {
        var config = TagConfig.CreateDefault();
        config.Models[0].Key = 3;
        config.Models[0].Uses = 7;
        config.SwitchProfile(TagConfig.ProfileDownloads);
        config.SwitchProfile(TagConfig.ProfileModels);
        Assert.Equal(3, config.Models[0].Key);
        Assert.Equal(7, config.Models[0].Uses);
    }

    [Fact]
    public void SaveRoundTripUsesItsOwnFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N"), "config.json");
        var config = TagConfig.CreateDefault();
        config.Hotkey = "Ctrl+Alt+E";
        ConfigStore.Save(path, config);
        var loaded = ConfigStore.LoadOrCreate(path);
        Assert.Equal("Ctrl+Alt+E", loaded.Hotkey);
        Assert.Equal("[ExampleModel]", loaded.Models[0].Name);
    }

    [Fact]
    public void ABrokenFileStartsWithDefaultsAndStaysAsBackup()
    {
        var path = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N"), "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ \"models\": [ this is not json");
        var loaded = ConfigStore.LoadOrCreate(path);
        Assert.Equal("[ExampleModel]", loaded.Models[0].Name);
        Assert.True(File.Exists(path + ".broken"));
    }

    [Fact]
    public void AnOldFileWithBatchRulesStillLoads()
    {
        var path = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N"), "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "hotkey": "F20", "batch_root": "D:\\Library", "batch_rules": [ { "match": "Hund", "tags": "hund" } ] }""");
        var loaded = ConfigStore.LoadOrCreate(path);
        Assert.Equal("F20", loaded.Hotkey);
        Assert.False(File.Exists(path + ".broken"));
    }
}

public class ModelFolderTests
{
    [Fact]
    public void FolderPlanUsesTheModelNameAndDestination()
    {
        var root = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N"));
        var sourceDir = Path.Combine(root, "in");
        var destination = Path.Combine(root, "out");
        Directory.CreateDirectory(sourceDir);
        File.WriteAllText(Path.Combine(sourceDir, "clip.mp4"), "video");
        File.WriteAllText(Path.Combine(sourceDir, "clip_[Hund].mp4"), "video");
        var config = TagConfig.CreateDefault();
        config.WatchOnlyFinalNames = true;
        var plans = ModelFolder.Plan(sourceDir, new FaceModel { Name = "[Hund]", Folder = destination }, "move", config);
        var fresh = Assert.Single(plans, plan => !plan.AlreadyTagged);
        Assert.Equal(Path.Combine(destination, "clip_[Hund].mp4"), fresh.TargetPath);
        Assert.Single(plans, plan => plan.AlreadyTagged);
    }

    [Fact]
    public void FolderNameBecomesATagWhenAsked()
    {
        var root = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N"));
        var schule = Path.Combine(root, "Clips", "Schule");
        Directory.CreateDirectory(schule);
        File.WriteAllText(Path.Combine(schule, "clip.mp4"), "video");
        var config = TagConfig.CreateDefault();
        config.ModelBatchFolderTag = true;
        var model = ModelFolder.WithFolderTag(new FaceModel { Name = "[Hund] [Katze]", Folder = root }, schule, true);
        var plans = ModelFolder.Plan(schule, model, "rename_only", config);
        var fresh = Assert.Single(plans);
        Assert.Equal(Path.Combine(schule, "clip_[Hund] [Katze] [Schule].mp4"), fresh.TargetPath);
    }
}

public class FileScanTests
{
    [Fact]
    public void ALockedFileIsReportedInUse()
    {
        var path = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N") + ".mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            stream.WriteByte(1);
            Assert.True(FileScan.IsFileInUse(path));
        }
        Assert.False(FileScan.IsFileInUse(path));
    }
}

public class EncoderLookupTests
{
    [Fact]
    public void FfmpegBesideTheAppIsUsed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var ffmpeg = Path.Combine(dir, "ffmpeg.exe");
        File.WriteAllText(ffmpeg, "");
        var found = Encoder.ResolveTool("", "ffmpeg", dir, []);
        Assert.Equal(Path.GetFullPath(ffmpeg), found);
    }

    [Fact]
    public void AChosenFfmpegPathWinsOverTheCopyBesideTheApp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N"));
        var customDir = Path.Combine(dir, "custom");
        Directory.CreateDirectory(customDir);
        var beside = Path.Combine(dir, "ffmpeg.exe");
        var chosen = Path.Combine(customDir, "ffmpeg.exe");
        File.WriteAllText(beside, "");
        File.WriteAllText(chosen, "");
        var found = Encoder.ResolveTool(chosen, "ffmpeg", dir, []);
        Assert.Equal(Path.GetFullPath(chosen), found);
    }

    [Fact]
    public void ReencodeNeverTargetsTheMp4OfAnotherVideo()
    {
        var dir = Path.Combine(Path.GetTempPath(), "easytagger-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var mkv = Path.Combine(dir, "Clip_[Hund].mkv");
        var other = Path.Combine(dir, "Clip_[Hund].mp4");
        var alone = Path.Combine(dir, "Solo_[Hund].mp4");
        File.WriteAllText(mkv, "a");
        File.WriteAllText(other, "b");
        File.WriteAllText(alone, "c");
        Assert.Equal(Path.Combine(dir, "Clip_[Hund] (2).mp4"), Encoder.OutputPath(mkv));
        Assert.Equal(alone, Encoder.OutputPath(alone));
    }

    [Fact]
    public void ProgressLinesGiveSeconds()
    {
        Assert.Equal(12.5, Encoder.ProgressSeconds("out_time_us=12500000"));
        Assert.Equal(12.5, Encoder.ProgressSeconds("out_time_ms=12500000"));
        Assert.Null(Encoder.ProgressSeconds("out_time_us=N/A"));
        Assert.Null(Encoder.ProgressSeconds("out_time_us=-5000"));
        Assert.Null(Encoder.ProgressSeconds("frame=120"));
        Assert.Null(Encoder.ProgressSeconds("progress=end"));
    }
}

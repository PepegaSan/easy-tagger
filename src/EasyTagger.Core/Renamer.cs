using System.Text.RegularExpressions;

namespace EasyTagger.Core;

public static class Renamer
{
    public const int MaxTitleLength = 20;

    static readonly Regex Pattern = new(
        @"^(?<title>.+?)_(?<dt>\d{8,})(?<rest>(?:_[^_/\\]+)*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Illegal = new(@"[<>:""/\\|?*\u0000-\u001f]", RegexOptions.Compiled);
    static readonly Regex CollisionSuffix = new(@" \(\d+\)$", RegexOptions.Compiled);

    public static string Sanitize(string? name)
    {
        var cleaned = Illegal.Replace(name ?? "", "").Trim().TrimEnd(' ', '.');
        return cleaned;
    }

    public static bool IsFinalOutputName(string? filename)
    {
        var stem = Path.GetFileNameWithoutExtension(filename ?? "");
        var match = Pattern.Match(stem);
        if (!match.Success)
            return false;
        var title = match.Groups["title"].Value.Trim();
        return title.Length > 0 && !title.All(char.IsDigit);
    }

    public static RenameResult BuildNewStem(string filename, string modelName)
    {
        var stem = Path.GetFileNameWithoutExtension(filename);
        var model = Sanitize(modelName);
        if (IsFinalOutputName(filename))
        {
            var title = Pattern.Match(stem).Groups["title"].Value.Trim();
            title = TrimTitle(title);
            return new RenameResult($"{title}_{model}", true);
        }

        return new RenameResult($"{TrimTitle(stem.Trim())}_{model}", false);
    }

    public static bool IsTaggedWith(string filename, string modelName)
    {
        var stem = Path.GetFileNameWithoutExtension(filename);
        var model = Sanitize(modelName);
        if (model.Length == 0)
            return false;
        if (stem.EndsWith("_" + model, StringComparison.OrdinalIgnoreCase))
            return true;
        stem = CollisionSuffix.Replace(stem, "");
        var expected = TextIds.ParseBracketTags(model).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (expected.Count == 0)
            return stem.EndsWith("_" + model, StringComparison.OrdinalIgnoreCase);

        var plain = TextIds.Bracket.Replace(model, "").Trim();
        if (plain.Length == 0)
            return expected.IsSubsetOf(TextIds.ParseBracketTags(stem));

        // Only the part after the title can supply the model name and its categories.
        for (var cut = stem.IndexOf('_'); cut >= 0; cut = stem.IndexOf('_', cut + 1))
        {
            var suffix = stem[(cut + 1)..];
            if (string.Equals(plain, TextIds.Bracket.Replace(suffix, "").Trim(), StringComparison.OrdinalIgnoreCase)
                && expected.IsSubsetOf(TextIds.ParseBracketTags(suffix)))
                return true;
        }
        return false;
    }

    public static string ResolveCollision(string destDir, string stem, string ext)
    {
        var candidate = Path.Combine(destDir, stem + ext);
        if (!Path.Exists(candidate))
            return candidate;
        var n = 2;
        while (true)
        {
            candidate = Path.Combine(destDir, $"{stem} ({n}){ext}");
            if (!Path.Exists(candidate))
                return candidate;
            n++;
        }
    }

    public static TagOutcome ApplyTag(string srcPath, FaceModel model, string action)
    {
        srcPath = Path.GetFullPath(srcPath);
        var filename = Path.GetFileName(srcPath);
        var ext = Path.GetExtension(filename);
        var result = BuildNewStem(filename, model.Name);
        string destDir;
        if (action == "rename_only")
            destDir = Path.GetDirectoryName(srcPath)!;
        else if (string.IsNullOrWhiteSpace(model.Folder))
            throw new InvalidOperationException("no-folder");
        else
            destDir = model.Folder;
        Directory.CreateDirectory(destDir);
        var target = ResolveCollision(destDir, result.NewStem, ext);
        FileVersion? version;
        if (action == "copy")
            version = FileVersion.Copy(srcPath, target);
        else
        {
            var source = FileVersion.TryRead(srcPath, hashIfNoId: true)
                ?? throw new IOException($"Quelldatei nicht lesbar: {srcPath}");
            version = source.Move(srcPath, Path.GetFullPath(target));
        }
        return new TagOutcome(srcPath, Path.GetFullPath(target), result.MatchedPattern, action, TargetVersion: version);
    }

    public static string UndoTag(TagOutcome entry)
    {
        var targetPath = Path.GetFullPath(entry.TargetPath);
        var sourcePath = Path.GetFullPath(entry.SourcePath);
        var version = entry.TargetVersion ?? throw new InvalidOperationException(
            $"Für diesen Rückgängig-Eintrag fehlt die Dateiidentität: {targetPath}");
        if (!File.Exists(targetPath))
            throw new FileNotFoundException("Target is gone.", targetPath);
        if (entry.Action == "copy")
        {
            version.Delete(targetPath);
            return sourcePath;
        }

        // A re-encoded file is an mp4 now, so it goes back under its old name with the new extension.
        var dest = Path.ChangeExtension(sourcePath, Path.GetExtension(targetPath));
        if (Path.Exists(dest))
        {
            var dir = Path.GetDirectoryName(dest)!;
            var stem = Path.GetFileNameWithoutExtension(dest);
            var ext = Path.GetExtension(dest);
            dest = ResolveCollision(dir, stem, ext);
        }
        else
        {
            var parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
        }

        version.Move(targetPath, dest);
        return dest;
    }

    static string TrimTitle(string title)
    {
        if (title.Length <= MaxTitleLength)
            return title;
        return title[..MaxTitleLength].TrimEnd();
    }
}

public sealed record RenameResult(string NewStem, bool MatchedPattern);

// Batch groups the files of one picker run, so "undo last" can revert them together.
public sealed record TagOutcome(string SourcePath, string TargetPath, bool MatchedPattern, string Action,
    string? Batch = null, FileVersion? TargetVersion = null);

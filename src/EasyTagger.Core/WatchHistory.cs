namespace EasyTagger.Core;

public sealed class WatchHistory
{
    readonly Dictionary<string, (FileVersion? Version, bool PresentAtStart)> _files = new(StringComparer.OrdinalIgnoreCase);

    public void Clear() => _files.Clear();
    public void Forget(string path) => _files.Remove(path);

    public void IgnoreExisting(string path) => _files[path] = (Inspect(path), true);

    public void Remember(string path, FileVersion? version)
    {
        if (version != null)
            _files[path] = (version, false);
    }

    public void ForgetMissing(HashSet<string> present)
    {
        foreach (var path in _files.Keys.Where(path => !present.Contains(path)).ToList())
            _files.Remove(path);
    }

    public bool ContainsCurrent(string path)
    {
        if (!_files.TryGetValue(path, out var entry))
            return false;
        var current = Inspect(path);
        if (current == null)
            return true; // Temporarily inaccessible. Check again on the next poll.
        var previous = entry.Version;
        if (previous == null)
        {
            _files[path] = (current, entry.PresentAtStart);
            return true;
        }
        var sameFile = previous.CreatedUtc == current.CreatedUtc &&
            (previous.Id == Guid.Empty || current.Id == Guid.Empty ||
             (previous.Id == current.Id && previous.Volume == current.Volume));
        if (sameFile && (entry.PresentAtStart ||
            (previous.Length == current.Length && previous.WrittenUtc == current.WrittenUtc)))
        {
            if (previous.Id == Guid.Empty && current.Id != Guid.Empty)
                _files[path] = (current, entry.PresentAtStart);
            return true;
        }
        _files.Remove(path);
        return false;
    }

    public static FileVersion? Inspect(string path)
    {
        var version = FileVersion.TryRead(path);
        if (version != null)
            return version;
        // Directory metadata is usually available even while a downloader has an exclusive handle.
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileVersion(info.Length, info.CreationTimeUtc.Ticks,
                info.LastWriteTimeUtc.Ticks, 0, Guid.Empty, null) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

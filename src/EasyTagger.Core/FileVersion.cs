using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EasyTagger.Core;

// The filesystem ID distinguishes replacements even if their length and timestamps were copied.
public sealed record FileVersion(long Length, long CreatedUtc, long WrittenUtc, ulong Volume, Guid Id, string? Digest)
{
    public static FileVersion? TryRead(string path, bool hashIfNoId = false)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Read(stream, hashIfNoId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static FileVersion Read(FileStream stream, bool hashIfNoId)
    {
        var handle = stream.SafeFileHandle;
        NativeId id = default;
        if (OperatingSystem.IsWindows() && !GetFileInformationByHandleEx(handle, 18, out id, Marshal.SizeOf<NativeId>()))
            id = default;
        string? digest = null;
        if (id.Id == Guid.Empty && hashIfNoId)
        {
            stream.Position = 0;
            digest = Convert.ToHexString(SHA256.HashData(stream));
        }
        return new FileVersion(stream.Length, File.GetCreationTimeUtc(handle).Ticks,
            File.GetLastWriteTimeUtc(handle).Ticks, id.Volume, id.Id, digest);
    }

    internal void Verify(FileStream stream, string? path = null)
    {
        if (this != Read(stream, Digest != null) || (Id == Guid.Empty && Digest == null))
            throw new IOException($"Datei wurde ersetzt oder verändert: {path ?? stream.Name}");
    }

    // On Windows the comparison and the destructive operation use the same open file object.
    // FileShare.Read prevents another process from writing, replacing or renaming it in between.
    internal void Delete(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using var file = OpenForChange(path);
            MarkForDeletion(file.SafeFileHandle);
            return;
        }
        using var guard = File.OpenRead(path);
        Verify(guard);
        File.Delete(path);
    }

    internal FileVersion? Move(string path, string destination)
    {
        if (!OperatingSystem.IsWindows())
        {
            using var guard = File.OpenRead(path);
            Verify(guard);
            File.Move(path, destination);
            return TryRead(destination, hashIfNoId: true);
        }
        using var file = OpenForChange(path);
        if (string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase)
            && RenameOnVolume(file.SafeFileHandle, destination))
            return this;

        // File.Copy preserves streams and attributes. The source stays pinned until the copy is complete.
        var copy = Copy(path, destination);
        try
        {
            MarkForDeletion(file.SafeFileHandle);
            return copy;
        }
        catch
        {
            copy.Delete(destination);
            throw;
        }
    }

    internal static FileVersion Copy(string path, string destination)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $"{Guid.NewGuid():N}.tmp");
        using (File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            File.Copy(path, temporary, overwrite: true);
            // Record the copy before its public name can be reused by another file.
            var copy = TryRead(temporary, hashIfNoId: true)
                ?? throw new IOException($"Kopie nicht lesbar: {temporary}");
            File.Move(temporary, destination);
            return copy;
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.SetAttributes(temporary, File.GetAttributes(temporary) & ~FileAttributes.ReadOnly);
                File.Delete(temporary);
            }
        }
    }

    FileStream OpenForChange(string path)
    {
        const uint readAndDelete = 0x80000000 | 0x10000;
        var handle = CreateFileW(NativePath(path), readAndDelete, FileShare.Read, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException($"{path}: {new Win32Exception(error).Message}");
        }
        var file = new FileStream(handle, FileAccess.Read);
        try
        {
            Verify(file, path);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    static void MarkForDeletion(SafeFileHandle file)
    {
        const int fileDispositionInfo = 4;
        if (!SetFileInformationByHandle(file, fileDispositionInfo, [1], 1))
            throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    static bool RenameOnVolume(SafeFileHandle file, string destination)
    {
        // FILE_RENAME_INFO has a pointer-sized RootDirectory followed by the UTF-16 name length.
        var name = Encoding.Unicode.GetBytes(NativePath(destination));
        var lengthOffset = 2 * IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(int);
        var info = new byte[nameOffset + name.Length + sizeof(char)];
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(lengthOffset), name.Length);
        name.CopyTo(info, nameOffset);
        const int fileRenameInfo = 3;
        if (SetFileInformationByHandle(file, fileRenameInfo, info, info.Length))
            return true;
        var error = Marshal.GetLastWin32Error();
        if (error == 17) // ERROR_NOT_SAME_DEVICE, e.g. a volume mounted inside a folder.
            return false;
        throw new IOException($"{destination}: {new Win32Exception(error).Message}");
    }

    static string NativePath(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal))
            return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeId
    {
        public ulong Volume;
        public Guid Id;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out NativeId info, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, byte[] info, int size);
}

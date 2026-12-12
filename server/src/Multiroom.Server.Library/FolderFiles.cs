using System.Text.RegularExpressions;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Library.Smb;

namespace Multiroom.Server.Library;

// A file as a pass sees it. For an smb folder, Path and Directory are URIs
// (smb://nas/music/a.flac); otherwise full paths.
public sealed record LibraryFile(string Path, string Directory, long Length, DateTime LastWriteUtc)
{
    public string Extension => System.IO.Path.GetExtension(Path);
}

// The one seam for file access that the indexer and the local provider share:
// is the folder there, enumerate it, does a file exist, open a reader that
// can seek, and resolve a file at stage time. local and network folders keep
// System.IO; smb folders go through the SMB client. Nothing more general.
public abstract partial class FolderFiles
{
    // A network folder, and a NAS, get this long to answer whether they are
    // there, so a dead one holds the indexer's thread only this long.
    public static readonly TimeSpan ReachTimeout = TimeSpan.FromSeconds(5);

    // The folder's path: a full path, or the smb folder's URI. It is what the
    // library database names the folder by.
    public abstract string Root { get; }

    // Null when the folder can be read now; otherwise why not, Unreachable or
    // AuthFailed.
    public abstract Failure<LibraryError>? Reach();

    // Every file below the folder. An IOException means the folder went away
    // mid-way; what cannot be read below it is left out.
    public abstract IEnumerable<LibraryFile> Enumerate();

    // Whether a file of this folder is still there. An error is taken as gone.
    public abstract bool Exists(string path);

    // A seekable reader, for tags and the fingerprint. Throws IOException or
    // UnauthorizedAccessException.
    public abstract Stream OpenRead(string path);

    // Whether the path names a file below this folder: no escape by "..".
    public abstract bool Contains(string path);

    // The file as the media endpoint serves it, at stage time (the contract,
    // Pace and time): what can be served at once when the core's GET comes.
    public abstract Task<Result<ResolvedStream, ProviderError>> ResolveAsync(string path,
        CancellationToken cancellationToken);

    // The files directly in a directory of this folder (not below it), by
    // name and length; none when it cannot be listed.
    public abstract IReadOnlyList<(string Name, long Length)> FilesIn(string directory);

    // The picture of a file (phase 14): the one embedded in it, the front
    // cover first, else the best image beside it (BesideRank); for a file in
    // a disc's folder (CD2, Disc 1), the best image of the album's folder
    // above it. Synchronous: SMB is, so a caller runs it off any thread that
    // must not wait.
    public Result<Artwork, ProviderError> ReadPicture(string path)
    {
        try
        {
            using var tagged = TagLib.File.Create(new TagSource(path, () => OpenRead(path)));
            var pictures = tagged.Tag.Pictures;
            var picture = pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pictures.FirstOrDefault();
            if (picture?.Data?.Data is { Length: > 0 } embedded && ImageType(embedded) is { } type)
                return new Artwork(type, embedded);
        }
#pragma warning disable CA1031 // A file's bytes are untrusted: whatever TagLib throws on them only means no embedded picture.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        var separator = SmbLocation.IsUri(path) ? '/' : System.IO.Path.DirectorySeparatorChar;
        var directory = path[..path.LastIndexOf(separator)];
        if (ImageIn(directory, separator) is { } beside)
            return beside;
        var parent = directory[..Math.Max(directory.LastIndexOf(separator), 0)];
        if (DiscFolder().IsMatch(directory[(directory.LastIndexOf(separator) + 1)..]) && parent.Length > 0 &&
            Contains(parent + separator + "x") && ImageIn(parent, separator) is { } above)
        {
            return above;
        }
        return Result.Fail(ProviderError.NotFound, $"{path} has no picture, in it or beside it");
    }

    // The directory's best image that can be read, by BesideRank, the larger first of one rank.
    private Artwork? ImageIn(string directory, char separator)
    {
        var images = FilesIn(directory)
            .Where(f => f.Length is > 0 and <= MaxPictureBytes)
            .Select(f => (f.Name, f.Length, Rank: BesideRank(f.Name)))
            .Where(f => f.Rank is not null)
            .OrderBy(f => f.Rank).ThenByDescending(f => f.Length).ThenBy(f => f.Name, StringComparer.Ordinal);
        foreach (var (name, _, _) in images)
        {
            try
            {
                using var stream = OpenRead(directory + separator + name);
                if (stream.Length > MaxPictureBytes)
                    continue;
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                if (ImageType(bytes) is { } type)
                    return new Artwork(type, bytes);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Gone, or not readable: the next one.
            }
        }
        return null;
    }

    // How likely an image beside the files is the album's front cover, 0 best:
    // cover, folder or front as players name it; a name with one of those
    // words; any other image ("Artist - Album.jpg"). Null for what is not an
    // image, or ends naming a back, an inlay, a disc and the like ("Album -
    // Back.jpg"; "Back in Black.jpg" is a front): the net is asked instead.
    internal static int? BesideRank(string name)
    {
        var extension = System.IO.Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".gif" or ".webp"))
            return null;
        var stem = System.IO.Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
        if (stem is "cover" or "folder" or "front")
            return 0;
        var words = NameWords().Split(stem).Where(w => w.Length > 0).ToList();
        if (words.Count == 0 || NotFront().IsMatch(words[^1]))
            return null;
        return words.Any(w => w is "cover" or "folder" or "front") ? 1 : 2;
    }

    // A last word that names another part than the front.
    [GeneratedRegex(@"^(?:back|rear|inlay|inside|inner|tray|booklet|insert|label|proof|scan|(?:cd|dis[ck])\d*)$")]
    private static partial Regex NotFront();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NameWords();

    // A disc's own folder of an album: "CD2", "CD 1", "Disc 1", "Disk2 - Live".
    [GeneratedRegex(@"^(?:cd|dis[ck])\s*\d+\b", RegexOptions.IgnoreCase)]
    private static partial Regex DiscFolder();

    private const long MaxPictureBytes = 8 * 1024 * 1024;

    // By its first bytes: a tag's MIME type is often missing or wrong.
    internal static string? ImageType(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x89, 0x50, 0x4E, 0x47, ..] => "image/png",
        [0x47, 0x49, 0x46, 0x38, ..] => "image/gif",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        _ => null,
    };
}

// A local folder (watched) or a share the OS mounts (polled), through System.IO.
internal sealed class DiskFiles(string root, bool network) : FolderFiles
{
    public override string Root => root;

    public override Failure<LibraryError>? Reach()
    {
        var exists = network
            ? Task.Run(() => Directory.Exists(root)) is var probe && probe.Wait(ReachTimeout) && probe.Result
            : Directory.Exists(root);
        return exists ? null : Result.Fail(LibraryError.Unreachable, $"{root} does not exist or cannot be reached");
    }

    public override IEnumerable<LibraryFile> Enumerate() =>
        new DirectoryInfo(root).EnumerateFiles("*",
                new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Select(f => new LibraryFile(f.FullName, f.DirectoryName!, f.Length, f.LastWriteTimeUtc));

    public override bool Exists(string path) => File.Exists(path);

    public override IReadOnlyList<(string Name, long Length)> FilesIn(string directory)
    {
        try
        {
            return [.. new DirectoryInfo(directory).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true })
                .Select(f => (f.Name, f.Length))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public override Stream OpenRead(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);

    // GetRelativePath compares as the file system does (case-insensitively on
    // Windows) and normalizes ".." segments first.
    public override bool Contains(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            return false;
        var relative = Path.GetRelativePath(root, path);
        return relative != "." && !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public override Task<Result<ResolvedStream, ProviderError>> ResolveAsync(string path,
        CancellationToken cancellationToken) => Task.FromResult(ResolvedStream.FromFile(path));
}

// A directory on a NAS, read over SMB with the folder's own login (phase 13).
internal sealed class SmbFiles(SmbLocation location, SmbSessions sessions) : FolderFiles
{
    // Resolving wakes the NAS: a disk that spins up takes seconds, longer than
    // the core's stall timeout, so the first and the last bytes are read
    // before the URL is staged. Past this bound the file is Unavailable.
    public static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(15);

    // What resolving reads: the head the demuxer probes first, and the tail
    // where MP3 keeps its ID3v1 tag.
    private const int Head = 64 * 1024;
    private const int Tail = 128;

    public SmbLocation Location => location;

    public override string Root => location.Uri;

    public override Failure<LibraryError>? Reach()
    {
        var attempt = Task.Run<Failure<LibraryError>?>(() =>
        {
            var leased = sessions.Lease(location.Login);
            if (!leased.IsSuccess)
                return leased.Failure;
            using var lease = leased.Value;
            var root = lease.Stat(location.Share, location.PathOf(location.Uri)!);
            if (!root.IsSuccess)
                return root.Failure;
            return root.Value.IsDirectory
                ? (Failure<LibraryError>?)null
                : Result.Fail(LibraryError.NotFound, $"{location.Uri} is not a directory");
        });
        if (!attempt.Wait(ReachTimeout))
            return Result.Fail(LibraryError.Unreachable, $"{location.Uri} did not answer within {ReachTimeout.TotalSeconds:0} s");
        return attempt.Result is { Code: LibraryError.NotFound } missing
            ? Result.Fail(LibraryError.Unreachable, missing.Detail)
            : attempt.Result;
    }

    // Directory by directory, on one lease. A directory that vanished or may
    // not be read is left out; a server that stops answering ends the pass.
    public override IEnumerable<LibraryFile> Enumerate()
    {
        var leased = sessions.Lease(location.Login);
        if (!leased.IsSuccess)
            throw new IOException(leased.Failure.Detail);
        using var lease = leased.Value;
        var pending = new Queue<string>([location.PathOf(location.Uri)!]);
        while (pending.TryDequeue(out var directory))
        {
            var listed = lease.List(location.Share, directory);
            if (!listed.IsSuccess)
            {
                if (listed.Failure.Code is LibraryError.NotFound or LibraryError.AuthFailed)
                    continue;
                throw new IOException(listed.Failure.Detail);
            }
            foreach (var entry in listed.Value.OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                var path = directory.Length == 0 ? entry.Name : directory + "\\" + entry.Name;
                if (entry.IsDirectory)
                    pending.Enqueue(path);
                else
                    yield return new LibraryFile(location.UriOf(path), location.UriOf(directory), entry.Length, entry.LastWriteUtc);
            }
        }
    }

    public override bool Exists(string path)
    {
        if (location.PathOf(path) is not { } file)
            return false;
        var leased = sessions.Lease(location.Login);
        if (!leased.IsSuccess)
            return false;
        using var lease = leased.Value;
        return lease.Stat(location.Share, file) is { IsSuccess: true, Value.IsDirectory: false };
    }

    public override IReadOnlyList<(string Name, long Length)> FilesIn(string directory)
    {
        if (location.PathOf(directory) is not { } path)
            return [];
        var leased = sessions.Lease(location.Login);
        if (!leased.IsSuccess)
            return [];
        using var lease = leased.Value;
        var listed = lease.List(location.Share, path);
        return listed.IsSuccess ? [.. listed.Value.Where(e => !e.IsDirectory).Select(e => (e.Name, e.Length))] : [];
    }

    // Buffered: TagLib reads a few bytes at a time, and each read of the
    // share is a request.
    public override Stream OpenRead(string path)
    {
        var opened = Open(path);
        if (!opened.IsSuccess)
        {
            throw opened.Failure.Code == LibraryError.NotFound
                ? new FileNotFoundException(opened.Failure.Detail)
                : new IOException(opened.Failure.Detail);
        }
        return new BufferedStream(opened.Value, Head);
    }

    public override bool Contains(string path) => location.PathOf(path) is { Length: > 0 };

    // Size and write time are taken here; a GET that finds either changed is
    // Gone, as for a file on disk. The lease is held until the stream is
    // released, so the session to the NAS stays open between staging and the
    // core's GETs.
    public override async Task<Result<ResolvedStream, ProviderError>> ResolveAsync(string path,
        CancellationToken cancellationToken)
    {
        var attempt = Task.Run(() => Warm(path), CancellationToken.None);
        try
        {
            var warmed = await attempt.WaitAsync(ResolveTimeout, cancellationToken).ConfigureAwait(false);
            if (!warmed.IsSuccess)
            {
                return Result.Fail(warmed.Failure.Code == LibraryError.NotFound ? ProviderError.NotFound : ProviderError.Unavailable,
                    warmed.Failure.Detail);
            }
            var (length, written, lease) = warmed.Value;
            return ResolvedStream.KnownLength(length, ResolvedStream.ContentTypeOf(Path.GetExtension(path)),
                () => OpenUnchanged(path, written), lease.Dispose);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            // Let the session go once the NAS answers after all.
            _ = attempt.ContinueWith(t =>
            {
                if (t.Result.IsSuccess)
                    t.Result.Value.Lease.Dispose();
            }, TaskScheduler.Default);
            if (e is OperationCanceledException)
                throw;
            return Result.Fail(ProviderError.Unavailable,
                $"{path} could not be read within {ResolveTimeout.TotalSeconds:0} s");
        }
    }

    private Result<(long Length, DateTime Written, SmbLease Lease), LibraryError> Warm(string path)
    {
        if (location.PathOf(path) is not { Length: > 0 } file)
            return Result.Fail(LibraryError.NotFound, $"{path} is not in {location.Uri}");
        var leased = sessions.Lease(location.Login);
        if (!leased.IsSuccess)
            return leased.Failure;
        var lease = leased.Value;
        var opened = lease.Open(location.Share, file);
        if (!opened.IsSuccess)
        {
            lease.Dispose();
            return opened.Failure;
        }
        var handle = opened.Value;
        try
        {
            var buffer = new byte[Head];
            var head = lease.Read(handle, 0, buffer.AsSpan(0, (int)Math.Min(Head, handle.Length)));
            var tail = head.IsSuccess && handle.Length > Tail
                ? lease.Read(handle, handle.Length - Tail, buffer.AsSpan(0, Tail))
                : head;
            if (!tail.IsSuccess)
            {
                lease.Dispose();
                return tail.Failure;
            }
            return (handle.Length, handle.LastWriteUtc, lease);
        }
        finally
        {
            lease.Close(handle);
        }
    }

    private Result<SmbReadStream, LibraryError> Open(string path)
    {
        if (location.PathOf(path) is not { Length: > 0 } file)
            return Result.Fail(LibraryError.NotFound, $"{path} is not in {location.Uri}");
        var leased = sessions.Lease(location.Login);
        if (!leased.IsSuccess)
            return leased.Failure;
        var opened = leased.Value.Open(location.Share, file);
        if (!opened.IsSuccess)
        {
            leased.Value.Dispose();
            return opened.Failure;
        }
        return new SmbReadStream(leased.Value, opened.Value);
    }

    private Result<Stream, ProviderError> OpenUnchanged(string path, DateTime written)
    {
        var opened = Open(path);
        if (!opened.IsSuccess)
        {
            return Result.Fail(opened.Failure.Code == LibraryError.NotFound ? ProviderError.Gone : ProviderError.Failed,
                opened.Failure.Detail);
        }
        if (opened.Value.LastWriteUtc != written)
        {
            opened.Value.Dispose();
            return Result.Fail(ProviderError.Gone, $"{path} changed since it was resolved");
        }
        return opened.Value;
    }
}

// TagLib reads a file through this, so a file on a share is probed as one on
// disk is.
internal sealed class TagSource(string name, Func<Stream> open) : TagLib.File.IFileAbstraction
{
    public string Name => name;

    public Stream ReadStream => open();

    public Stream WriteStream => throw new NotSupportedException("the library never writes tags");

    public void CloseStream(Stream stream) => stream.Dispose();
}

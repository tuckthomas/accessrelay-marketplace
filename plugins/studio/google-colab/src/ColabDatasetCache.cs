using System.Globalization;

namespace AccessRelay.GoogleColab;

/// <summary>Optional archive cache in a Drive the user already connected to this runtime.
/// Never mounts Drive, starts authorization, creates shares, or accepts a user-provided remote path.</summary>
internal static class ColabDatasetCache
{
    internal const string Python = """
        import hashlib, os, pathlib, re, shutil, tempfile

        def ar_drive_path(digest):
            if not re.fullmatch("[a-f0-9]{64}", digest):
                raise ValueError("INVALID_CACHE_KEY")
            mount = pathlib.Path("/content/drive")
            home = mount / "MyDrive"
            if mount.is_symlink() or not mount.is_mount() or home.is_symlink() or not home.is_dir():
                raise RuntimeError("DRIVE_NOT_CONNECTED")
            directory = home / "AccessRelay Training"
            if directory.is_symlink():
                raise ValueError("UNSAFE_CACHE_DIRECTORY")
            directory.mkdir(exist_ok=True)
            target = directory / (digest + ".zip")
            if target.is_symlink() or (target.exists() and not target.is_file()):
                raise ValueError("UNSAFE_CACHE_FILE")
            return target

        def ar_copy_archive(source, destination, digest, size):
            if source.is_symlink() or not source.is_file() or source.stat().st_size != size:
                raise ValueError("INVALID_ARCHIVE_SIZE")
            temp = None
            try:
                with tempfile.NamedTemporaryFile(dir=destination.parent, delete=False) as out:
                    temp = pathlib.Path(out.name)
                    with source.open("rb") as data:
                        shutil.copyfileobj(data, out, 1024 * 1024)
                with temp.open("rb") as data:
                    if temp.stat().st_size != size or hashlib.file_digest(data, "sha256").hexdigest() != digest:
                        raise ValueError("INVALID_ARCHIVE_DIGEST")
                temp.replace(destination)
            finally:
                if temp is not None:
                    temp.unlink(missing_ok=True)

        def ar_cache_dataset(archive, digest):
            path = ar_drive_path(digest)
            if not path.exists():
                ar_copy_archive(archive, path, digest, archive.stat().st_size)

        def ar_restore_dataset(archive, digest, size):
            try:
                path = ar_drive_path(digest)
                if not path.exists():
                    print("AR_DRIVE_MISS", flush=True)
                    return
                ar_copy_archive(path, archive, digest, size)
                print("AR_DRIVE_HIT", flush=True)
            except (OSError, RuntimeError, ValueError):
                print("AR_DRIVE_UNAVAILABLE", flush=True)

        """;

    internal static async Task<bool> RestoreAsync(IColabTransferRuntime transfer, ColabJob job, string localJobDir,
        string remoteInputs, string digest, long archiveBytes, CancellationToken token)
    {
        if (!ColabPolicy.IsHash(digest) || archiveBytes <= 0 ||
            !ColabNativeCli.ValidRemotePath(job.SessionId, remoteInputs))
            throw new ColabException(ColabFailure.InvalidRequest);
        var script = Path.Combine(localJobDir, "restore_dataset.py");
        var call = $"ar_restore_dataset(pathlib.Path(\"{remoteInputs}\"), \"{digest.ToLowerInvariant()}\", {archiveBytes.ToString(CultureInfo.InvariantCulture)})";
        await File.WriteAllTextAsync(script, Python + "\n" + call, ColabNativeCli.Utf8NoBom, token).ConfigureAwait(false);
        bool? found = null;
        await transfer.ExecuteFileAsync(job.SessionId, script, TimeSpan.FromMinutes(3), line =>
        {
            if (line == "AR_DRIVE_HIT") found = true;
            if (line == "AR_DRIVE_MISS") found = false;
        }, token).ConfigureAwait(false);
        return found ?? throw new ColabException(ColabFailure.TransferFailed,
            "Connect Google Drive to the runtime and check the AccessRelay Training folder, or turn off Drive caching.");
    }
}

namespace Utils;

/// <summary>
/// Maps a process's executable path to the instance whose ExeFolder contains it.
/// Only an exact directory match counts: a process in a subfolder, a parent folder or
/// an unknown folder belongs to no instance and must never be killed.
/// </summary>
public sealed class InstanceResolver
{
    private readonly Dictionary<string, InstanceSettings> m_ByFolder;

    public InstanceResolver(IEnumerable<InstanceSettings> instances)
    {
        m_ByFolder = instances.ToDictionary(i => NormalizeFolder(i.ExeFolder), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Returns the owning instance, or null if the path is unknown or not under any configured folder.</summary>
    public InstanceSettings? Resolve(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !Path.IsPathFullyQualified(imagePath))
            return null;

        string? directory = Path.GetDirectoryName(Path.GetFullPath(imagePath));
        if (directory == null)
            return null;

        return m_ByFolder.TryGetValue(NormalizeFolder(directory), out InstanceSettings? instance) ? instance : null;
    }

    /// <summary>Full path without a trailing separator, so "C:\X\Exe\" and "c:\x\exe" compare equal (case-insensitively).</summary>
    public static string NormalizeFolder(string folder) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim()));
}

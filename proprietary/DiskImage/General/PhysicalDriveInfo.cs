namespace Duplicati.Proprietary.DiskImage.General;

/// <summary>
/// Represents a physical drive returned by PowerShell Get-Disk.
/// </summary>
public class PhysicalDriveInfo
{
    /// <summary>
    /// The drive number (e.g., 0 for \\.\PHYSICALDRIVE0), 3 for /dev/disk3, a for /dev/sda, etc.
    /// </summary>
    public string Number { get; set; } = "";

    /// <summary>
    /// The device path (e.g., \\.\PHYSICALDRIVE0, /dev/disk3, /dev/sda, etc.).
    /// </summary>
    public string Path { get; set; } = "";

    /// <summary>
    /// The size of the drive in bytes.
    /// </summary>
    public ulong Size { get; set; }

    /// <summary>
    /// The display name of the drive.
    /// </summary>
    public string DisplayName { get; set; } = "";

    /// <summary>
    /// The GUID of the drive.
    /// </summary>
    public string? Guid { get; set; }

    /// <summary>
    /// The mount points associated with this drive.
    /// </summary>
    public string[] MountPoints { get; set; } = [];

    /// <summary>
    /// Whether the drive is online.
    /// </summary>
    public bool? Online { get; set; }

    /// <summary>
    /// Reads the disk number from a Windows physical drive path such as \\.\PHYSICALDRIVE12.
    /// All trailing digits belong to the number; a path of any other form is rejected.
    /// </summary>
    /// <param name="devicePath">The device path to read.</param>
    /// <param name="number">The disk number, if the path names a physical drive.</param>
    /// <returns><c>true</c> if the path names a physical drive; otherwise <c>false</c>.</returns>
    internal static bool TryParseWindowsDiskNumber(string? devicePath, out int number)
    {
        number = -1;
        const string prefix = "PHYSICALDRIVE";
        var path = (devicePath ?? "").TrimEnd('/', '\\');
        var digits = 0;
        while (digits < path.Length && char.IsAsciiDigit(path[^(digits + 1)]))
            digits++;
        if (digits is < 1 or > 4 || !path[..^digits].EndsWith(prefix, System.StringComparison.OrdinalIgnoreCase))
            return false;
        return int.TryParse(path[^digits..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out number);
    }
}
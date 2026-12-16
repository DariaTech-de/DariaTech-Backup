using Duplicati.Proprietary.DiskImage.General;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using Assert = NUnit.Framework.Legacy.ClassicAssert;

namespace Duplicati.UnitTest.DiskImage.UnitTests;

/// <summary>
/// Tests that the disk a restore takes offline is the disk named by the device path.
/// </summary>
[TestFixture]
[Category("DiskImageUnit")]
public class WindowsDiskNumberTests
{
    [TestCase(@"\\.\PHYSICALDRIVE0", 0)]
    [TestCase(@"\\.\PhysicalDrive7", 7)]
    [TestCase(@"\\.\PHYSICALDRIVE10", 10)]
    [TestCase(@"\\.\PhysicalDrive21\", 21)]
    [TestCase(@"\\.\physicaldrive123", 123)]
    public void TheWholeDiskNumberIsRead(string path, int expected)
    {
        Assert.IsTrue(PhysicalDriveInfo.TryParseWindowsDiskNumber(path, out var number));
        Assert.AreEqual(expected, number);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase(@"\\.\PHYSICALDRIVE")]
    [TestCase(@"\\.\C:")]
    [TestCase(@"\\.\Volume1")]
    [TestCase("/dev/sda1")]
    [TestCase(@"\\.\PHYSICALDRIVE-1")]
    [TestCase(@"\\.\PHYSICALDRIVE12345")]
    public void OtherPathsNameNoDisk(string path)
    {
        Assert.IsFalse(PhysicalDriveInfo.TryParseWindowsDiskNumber(path, out _));
    }
}

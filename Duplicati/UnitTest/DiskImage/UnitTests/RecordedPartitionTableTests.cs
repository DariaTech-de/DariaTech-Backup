using System;
using System.Buffers.Binary;
using Duplicati.Proprietary.DiskImage.General;
using Duplicati.Proprietary.DiskImage.Partition;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using Assert = NUnit.Framework.Legacy.ClassicAssert;

namespace Duplicati.UnitTest.DiskImage.UnitTests;

/// <summary>
/// Tests that a restore writes the partition table recorded at backup time back
/// unchanged. These tests work on byte arrays only and need no disk.
/// </summary>
[TestFixture]
[Category("DiskImageUnit")]
public class RecordedPartitionTableTests
{
    private const long MiB = 1024 * 1024;

    /// <summary>
    /// Creates metadata for a 100 MiB GPT disk whose recorded table has a known
    /// disk identifier and partition attributes.
    /// </summary>
    private static GeometryMetadata CreateGptMetadataWithRecordedTable(out byte[] recorded)
    {
        var metadata = new GeometryMetadata
        {
            Disk = new DiskGeometry { SectorSize = 512, Size = 100 * MiB, Sectors = 100 * MiB / 512, TableType = PartitionTableType.GPT },
            PartitionTable = new PartitionTableGeometry { Type = PartitionTableType.GPT, SectorSize = 512 },
            Partitions =
            [
                new PartitionGeometry
                {
                    Number = 1,
                    Type = PartitionType.EFI,
                    FilesystemType = FileSystemType.FAT32,
                    StartOffset = 512 * 2048,
                    Size = 20 * MiB,
                    Name = "EFI system partition",
                    VolumeGuid = Guid.Parse("f83b4ebe-70ea-4175-8ca7-330a948ecc24"),
                    TableType = PartitionTableType.GPT
                }
            ]
        };

        // Start from a valid table and give it values a synthesized table never has
        recorded = PartitionTableSynthesizer.SynthesizeGPT(metadata);
        Guid.Parse("9b1c6d2e-4f3a-4e77-9c55-0a1b2c3d4e5f").ToByteArray().CopyTo(recorded, 512 + 56);
        BinaryPrimitives.WriteInt64LittleEndian(recorded.AsSpan(512 + 40, 8), 2048);
        BinaryPrimitives.WriteUInt64LittleEndian(recorded.AsSpan(1024 + 48, 8), 0x8000000000000001UL);
        recorded[0] = 0xEB; // Boot code in the protective MBR
        FixGptChecksums(recorded, 512, 1024, 128 * 128);

        metadata.PartitionTable.RawData = recorded;
        metadata.PartitionTable.Size = recorded.Length;
        return metadata;
    }

    /// <summary>
    /// Recalculates the entry array checksum and the header checksum of a GPT header.
    /// </summary>
    private static void FixGptChecksums(byte[] data, int headerOffset, int entriesOffset, int entriesSize)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(headerOffset + 88, 4), Crc32.Calculate(data, entriesOffset, entriesSize));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(headerOffset + 16, 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(headerOffset + 16, 4), Crc32.Calculate(data, headerOffset, 92));
    }

    /// <summary>
    /// Returns true if the checksum stored in a GPT header matches its content.
    /// </summary>
    private static bool GptHeaderChecksumValid(byte[] sector)
    {
        var copy = sector.AsSpan(0, 92).ToArray();
        var stored = BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(16, 4));
        copy.AsSpan(16, 4).Clear();
        return stored == Crc32.Calculate(copy, 0, 92);
    }

    [Test]
    public void BuildFromRawData_GPT_WritesRecordedTableUnchanged()
    {
        var metadata = CreateGptMetadataWithRecordedTable(out var recorded);
        var lastLba = 100 * MiB / 512 - 1;

        var writes = PartitionTableSynthesizer.BuildFromRawData(metadata, 100 * MiB, 512);

        Assert.IsNotNull(writes, "A recorded table should be used.");
        Assert.AreEqual(3, writes!.Count, "Primary table, backup entries and backup header are written.");

        Assert.AreEqual(0, writes[0].Offset, "The primary table starts at the first byte of the disk.");
        CollectionAssert.AreEqual(recorded, writes[0].Data, "The primary table must be the recorded bytes.");

        Assert.AreEqual((lastLba - 32) * 512, writes[1].Offset, "The backup entries end right before the backup header.");
        CollectionAssert.AreEqual(recorded.AsSpan(1024, 128 * 128).ToArray(), writes[1].Data, "The backup entries must equal the primary entries.");

        var backupHeader = writes[2].Data;
        Assert.AreEqual(lastLba * 512, writes[2].Offset, "The backup header is in the last sector.");
        Assert.AreEqual(lastLba, BinaryPrimitives.ReadInt64LittleEndian(backupHeader.AsSpan(24, 8)), "The backup header names its own position.");
        Assert.AreEqual(1, BinaryPrimitives.ReadInt64LittleEndian(backupHeader.AsSpan(32, 8)), "The backup header points at the primary header.");
        Assert.AreEqual(lastLba - 32, BinaryPrimitives.ReadInt64LittleEndian(backupHeader.AsSpan(72, 8)), "The backup header points at the backup entries.");
        CollectionAssert.AreEqual(recorded.AsSpan(512 + 56, 16).ToArray(), backupHeader.AsSpan(56, 16).ToArray(), "The disk identifier must be kept.");
        Assert.IsTrue(GptHeaderChecksumValid(backupHeader), "The backup header checksum must be valid.");
    }

    [Test]
    public void BuildFromRawData_GPT_LargerTargetKeepsSourceLayout()
    {
        var metadata = CreateGptMetadataWithRecordedTable(out var recorded);
        var sourceLastLba = 100 * MiB / 512 - 1;

        var writes = PartitionTableSynthesizer.BuildFromRawData(metadata, 200 * MiB, 512);

        Assert.IsNotNull(writes, "A recorded table should be used on a larger target.");
        CollectionAssert.AreEqual(recorded, writes![0].Data, "The primary table must be the recorded bytes.");
        Assert.AreEqual(sourceLastLba * 512, writes[2].Offset, "The backup header stays where the source disk had it.");
    }

    [Test]
    public void BuildFromRawData_GPT_SmallerTargetMovesBackupTable()
    {
        var metadata = CreateGptMetadataWithRecordedTable(out var recorded);
        var targetLastLba = 60 * MiB / 512 - 1;

        var writes = PartitionTableSynthesizer.BuildFromRawData(metadata, 60 * MiB, 512);

        Assert.IsNotNull(writes, "A recorded table should be used on a smaller target.");
        var primaryHeader = writes![0].Data.AsSpan(512, 512).ToArray();
        Assert.AreEqual(targetLastLba, BinaryPrimitives.ReadInt64LittleEndian(primaryHeader.AsSpan(32, 8)), "The primary header points at the moved backup header.");
        Assert.AreEqual(targetLastLba - 33, BinaryPrimitives.ReadInt64LittleEndian(primaryHeader.AsSpan(48, 8)), "The last usable sector is before the moved backup entries.");
        Assert.IsTrue(GptHeaderChecksumValid(primaryHeader), "The updated primary header checksum must be valid.");
        CollectionAssert.AreEqual(recorded.AsSpan(512 + 56, 16).ToArray(), primaryHeader.AsSpan(56, 16).ToArray(), "The disk identifier must be kept.");
        Assert.AreEqual(targetLastLba * 512, writes[2].Offset, "The backup header is in the last sector of the target.");
        Assert.IsTrue(GptHeaderChecksumValid(writes[2].Data), "The backup header checksum must be valid.");
    }

    [Test]
    public void BuildFromRawData_GPT_RejectsDamagedTable()
    {
        var metadata = CreateGptMetadataWithRecordedTable(out var recorded);

        recorded[512 + 57] ^= 0xFF; // Header no longer matches its checksum
        Assert.IsNull(PartitionTableSynthesizer.BuildFromRawData(metadata, 100 * MiB, 512), "A header with a wrong checksum must not be used.");
        recorded[512 + 57] ^= 0xFF;

        recorded[1024 + 60] ^= 0xFF; // Entries no longer match their checksum
        Assert.IsNull(PartitionTableSynthesizer.BuildFromRawData(metadata, 100 * MiB, 512), "Entries with a wrong checksum must not be used.");
        recorded[1024 + 60] ^= 0xFF;

        Assert.IsNotNull(PartitionTableSynthesizer.BuildFromRawData(metadata, 100 * MiB, 512), "The undamaged table should be used.");
    }

    [Test]
    public void BuildFromRawData_MBR_WritesRecordedSectorUnchanged()
    {
        var recorded = new byte[512];
        for (var i = 0; i < 440; i++)
            recorded[i] = (byte)(i * 7 + 1); // Boot code
        BinaryPrimitives.WriteUInt32LittleEndian(recorded.AsSpan(440, 4), 0xDEADBEEF); // Disk signature
        recorded[446] = 0x80; // Active partition
        recorded[446 + 4] = 0x07;
        BinaryPrimitives.WriteUInt32LittleEndian(recorded.AsSpan(446 + 8, 4), 2048);
        BinaryPrimitives.WriteUInt32LittleEndian(recorded.AsSpan(446 + 12, 4), 81920);
        recorded[510] = 0x55;
        recorded[511] = 0xAA;

        var metadata = new GeometryMetadata
        {
            Disk = new DiskGeometry { SectorSize = 512, Size = 100 * MiB, Sectors = 100 * MiB / 512, TableType = PartitionTableType.MBR },
            PartitionTable = new PartitionTableGeometry { Type = PartitionTableType.MBR, SectorSize = 512, RawData = recorded }
        };

        var writes = PartitionTableSynthesizer.BuildFromRawData(metadata, 100 * MiB, 512);

        Assert.IsNotNull(writes, "A recorded MBR should be used.");
        Assert.AreEqual(1, writes!.Count, "An MBR is a single write.");
        Assert.AreEqual(0, writes[0].Offset, "The MBR is the first sector.");
        CollectionAssert.AreEqual(recorded, writes[0].Data, "The MBR must be the recorded bytes, with boot code, disk signature and active flag.");

        recorded[511] = 0x00;
        Assert.IsNull(PartitionTableSynthesizer.BuildFromRawData(metadata, 100 * MiB, 512), "A sector without the boot signature must not be used.");
    }

    [Test]
    public void BuildFromRawData_ReturnsNullWithoutUsableRecord()
    {
        var metadata = CreateGptMetadataWithRecordedTable(out _);

        Assert.IsNull(PartitionTableSynthesizer.BuildFromRawData(metadata, 100 * MiB, 4096), "A table recorded with another sector size must not be used.");

        metadata.PartitionTable!.RawData = null;
        Assert.IsNull(PartitionTableSynthesizer.BuildFromRawData(metadata, 100 * MiB, 512), "Backups without a recorded table fall back to a new table.");
    }

    [Test]
    public void GeometryMetadata_RecordedTable_SurvivesSerialization()
    {
        var metadata = CreateGptMetadataWithRecordedTable(out var recorded);

        var restored = GeometryMetadata.FromJson(metadata.ToJson());

        Assert.IsNotNull(restored?.PartitionTable?.RawData, "The recorded table should be part of the metadata file.");
        CollectionAssert.AreEqual(recorded, restored!.PartitionTable!.RawData, "The recorded table must be read back unchanged.");

        var withoutRecord = GeometryMetadata.FromJson("{\"version\":1,\"disk\":{\"size\":1099511627776,\"sectorSize\":512,\"sectors\":-2147483648},\"partitionTable\":{\"type\":\"gpt\",\"sectorSize\":512}}");
        Assert.IsNull(withoutRecord?.PartitionTable?.RawData, "Metadata of older backups has no recorded table.");
        Assert.AreEqual(1099511627776, withoutRecord!.Disk!.Size, "Metadata of older backups must still be readable.");
    }
}

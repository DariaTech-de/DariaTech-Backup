// Copyright (c) 2026 Duplicati Inc. All rights reserved.

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Duplicati.Proprietary.DiskImage.Disk;
using Duplicati.Proprietary.DiskImage.General;

namespace Duplicati.Proprietary.DiskImage.Partition;

/// <summary>
/// Synthesizes MBR and GPT partition tables from geometry metadata.
/// This class handles the creation of raw byte arrays representing partition tables
/// for disk image restoration operations.
/// </summary>
internal static class PartitionTableSynthesizer
{
    // Constants from PartitionConstants
    private const int MbrSize = PartitionConstants.MbrSize;
    private const int GptHeaderSize = PartitionConstants.GptHeaderSize;
    private const ushort MbrBootSignature = PartitionConstants.MbrBootSignature;
    private const byte ProtectiveMbrType = PartitionConstants.ProtectiveMbrType;
    private const long GptSignature = PartitionConstants.GptSignature;
    private const uint GptRevision = PartitionConstants.GptRevision;
    private const int PartitionEntrySize = PartitionConstants.GptPartitionEntrySize;

    /// <summary>
    /// The largest GPT partition entry array accepted from a backup (the standard array is 16 KiB).
    /// </summary>
    private const long MaxGptEntriesSize = 16 * 1024 * 1024;

    /// <summary>
    /// One write that puts a part of a partition table on the target disk.
    /// </summary>
    /// <param name="Offset">The byte offset on the disk.</param>
    /// <param name="Data">The bytes to write; always whole sectors.</param>
    internal readonly record struct TableWrite(long Offset, byte[] Data);

    /// <summary>
    /// Builds the writes that put the partition table of the source disk back on the
    /// target disk, from the bytes recorded at backup time. The table is written as it
    /// was: disk identifier, partition attributes, partition type identifiers and MBR
    /// boot code are kept, which a restored system disk needs to start.
    /// </summary>
    /// <param name="metadata">The geometry metadata from the backup.</param>
    /// <param name="targetDiskSize">The size of the target disk in bytes.</param>
    /// <param name="targetSectorSize">The sector size of the target disk in bytes.</param>
    /// <returns>The writes in the order to apply them, or null if the backup has no
    /// recorded table or the recorded bytes cannot be used on this target. The caller
    /// then builds a new table with <see cref="SynthesizePartitionTable"/>.</returns>
    public static IReadOnlyList<TableWrite>? BuildFromRawData(GeometryMetadata metadata, long targetDiskSize, int targetSectorSize)
    {
        var table = metadata.PartitionTable;
        var raw = table?.RawData;
        if (table == null || raw == null)
            return null;

        // Partition tables address sectors, so the recorded table only describes
        // the target if both disks use the same sector size
        var sectorSize = metadata.Disk?.SectorSize ?? table.SectorSize;
        if (sectorSize < MbrSize || sectorSize != targetSectorSize)
            return null;

        return table.Type switch
        {
            PartitionTableType.MBR => BuildMbrFromRawData(raw, sectorSize),
            PartitionTableType.GPT => BuildGptFromRawData(raw, sectorSize, targetDiskSize),
            _ => null
        };
    }

    /// <summary>
    /// Builds the write for a recorded MBR sector.
    /// </summary>
    private static IReadOnlyList<TableWrite>? BuildMbrFromRawData(byte[] raw, int sectorSize)
    {
        if (raw.Length < MbrSize || raw[510] != 0x55 || raw[511] != 0xAA)
            return null;

        return [new TableWrite(0, PadToSectors(raw, sectorSize))];
    }

    /// <summary>
    /// Builds the writes for a recorded GPT: the primary table as recorded, and the
    /// backup table derived from it, as the GPT layout defines it.
    /// </summary>
    private static IReadOnlyList<TableWrite>? BuildGptFromRawData(byte[] raw, int sectorSize, long targetDiskSize)
    {
        var header = sectorSize; // The primary header is in sector 1
        if (raw.Length < 2L * sectorSize)
            return null;
        if (BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(header, 8)) != GptSignature)
            return null;

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(header + 12, 4));
        if (headerSize < GptHeaderSize || headerSize > sectorSize)
            return null;

        var primary = PadToSectors(raw, sectorSize);
        if (GptHeaderCrc(primary, header, (int)headerSize) != BinaryPrimitives.ReadUInt32LittleEndian(primary.AsSpan(header + 16, 4)))
            return null;

        var headerLba = BinaryPrimitives.ReadInt64LittleEndian(primary.AsSpan(header + 24, 8));
        var backupLba = BinaryPrimitives.ReadInt64LittleEndian(primary.AsSpan(header + 32, 8));
        var firstUsableLba = BinaryPrimitives.ReadInt64LittleEndian(primary.AsSpan(header + 40, 8));
        var entriesLba = BinaryPrimitives.ReadInt64LittleEndian(primary.AsSpan(header + 72, 8));
        var numEntries = BinaryPrimitives.ReadUInt32LittleEndian(primary.AsSpan(header + 80, 4));
        var entrySize = BinaryPrimitives.ReadUInt32LittleEndian(primary.AsSpan(header + 84, 4));

        var entriesSize = (long)numEntries * entrySize;
        if (headerLba != 1 || entriesLba < 2 || entrySize < PartitionEntrySize || numEntries == 0 || entriesSize > MaxGptEntriesSize)
            return null;

        var entriesOffset = entriesLba * sectorSize;
        if (entriesOffset + entriesSize > raw.Length)
            return null;
        if (Crc32.Calculate(primary, (int)entriesOffset, (int)entriesSize) != BinaryPrimitives.ReadUInt32LittleEndian(primary.AsSpan(header + 88, 4)))
            return null;

        var entriesSectors = (entriesSize + sectorSize - 1) / sectorSize;
        var targetSectors = targetDiskSize / sectorSize;

        // The backup table stays where the source disk had it, so the target matches
        // the source. A larger target then looks like a disk that was grown. Only if
        // that place does not exist on the target is the backup table moved to the
        // end of the target and the primary header updated to point at it.
        if (backupLba <= firstUsableLba || backupLba >= targetSectors)
        {
            backupLba = targetSectors - 1;
            var lastUsableLba = backupLba - entriesSectors - 1;
            if (lastUsableLba < firstUsableLba)
                return null;

            BinaryPrimitives.WriteInt64LittleEndian(primary.AsSpan(header + 32, 8), backupLba);
            BinaryPrimitives.WriteInt64LittleEndian(primary.AsSpan(header + 48, 8), lastUsableLba);
            BinaryPrimitives.WriteUInt32LittleEndian(primary.AsSpan(header + 16, 4), GptHeaderCrc(primary, header, (int)headerSize));
        }

        var backupEntriesLba = backupLba - entriesSectors;
        if (backupEntriesLba * sectorSize < primary.Length)
            return null;

        var backupEntries = new byte[entriesSectors * sectorSize];
        Array.Copy(primary, entriesOffset, backupEntries, 0, entriesSize);

        // The backup header is the primary header with the two header positions
        // swapped and the entry array position set to the backup array
        var backupHeader = new byte[sectorSize];
        Array.Copy(primary, header, backupHeader, 0, sectorSize);
        BinaryPrimitives.WriteInt64LittleEndian(backupHeader.AsSpan(24, 8), backupLba);
        BinaryPrimitives.WriteInt64LittleEndian(backupHeader.AsSpan(32, 8), headerLba);
        BinaryPrimitives.WriteInt64LittleEndian(backupHeader.AsSpan(72, 8), backupEntriesLba);
        BinaryPrimitives.WriteUInt32LittleEndian(backupHeader.AsSpan(16, 4), GptHeaderCrc(backupHeader, 0, (int)headerSize));

        return
        [
            new TableWrite(0, primary),
            new TableWrite(backupEntriesLba * sectorSize, backupEntries),
            new TableWrite(backupLba * sectorSize, backupHeader)
        ];
    }

    /// <summary>
    /// Calculates the checksum of a GPT header, which is taken with the checksum field set to zero.
    /// </summary>
    private static uint GptHeaderCrc(byte[] buffer, int headerOffset, int headerSize)
    {
        var copy = new byte[headerSize];
        Array.Copy(buffer, headerOffset, copy, 0, headerSize);
        copy.AsSpan(16, 4).Clear();
        return Crc32.Calculate(copy, 0, headerSize);
    }

    /// <summary>
    /// Returns a copy of the data, extended with zeros to a whole number of sectors.
    /// </summary>
    private static byte[] PadToSectors(byte[] data, int sectorSize)
    {
        var padded = new byte[(data.Length + sectorSize - 1) / sectorSize * sectorSize];
        data.CopyTo(padded, 0);
        return padded;
    }

    /// <summary>
    /// Synthesizes a partition table (MBR or GPT) from geometry metadata into a byte array.
    /// Auto-detects whether to create MBR or GPT based on the metadata.
    /// </summary>
    /// <param name="metadata">The geometry metadata containing partition table information.</param>
    /// <returns>A byte array containing the synthesized partition table data, or null if no partition table is specified.</returns>
    public static byte[]? SynthesizePartitionTable(GeometryMetadata metadata)
    {
        if (metadata.PartitionTable == null)
            return null;

        return metadata.PartitionTable.Type switch
        {
            PartitionTableType.MBR => SynthesizeMBR(metadata),
            PartitionTableType.GPT => SynthesizeGPT(metadata),
            _ => null
        };
    }

    /// <summary>
    /// Synthesizes an MBR partition table from geometry metadata.
    /// </summary>
    /// <param name="metadata">The geometry metadata containing partition information.</param>
    /// <returns>A byte array containing the synthesized MBR partition table.</returns>
    public static byte[] SynthesizeMBR(GeometryMetadata metadata)
    {
        var sectorSize = metadata.Disk?.SectorSize ?? MbrSize;
        var mbrData = new byte[sectorSize];

        // Boot code area (first 446 bytes) - typically zeros for new MBR
        // Could copy from original if available, but zeros are fine for restore

        // Partition entries start at offset 446
        int partitionEntryOffset = 446;
        int partitionEntrySize = 16;

        if (metadata.Partitions != null)
        {
            // MBR supports up to 4 primary partitions
            var mbrPartitions = metadata.Partitions
                .Where(p => p.TableType == PartitionTableType.MBR)
                .OrderBy(p => p.Number)
                .Take(4)
                .ToList();

            for (int i = 0; i < mbrPartitions.Count && i < 4; i++)
            {
                var part = mbrPartitions[i];
                int offset = partitionEntryOffset + (i * partitionEntrySize);

                WriteMBRPartitionEntry(mbrData, offset, part, sectorSize);
            }
        }

        // Boot signature at offset 510-511 (0xAA55)
        mbrData[510] = 0x55;
        mbrData[511] = 0xAA;

        return mbrData;
    }

    /// <summary>
    /// Writes a single MBR partition entry to the specified offset.
    /// </summary>
    /// <param name="mbrData">The MBR data buffer.</param>
    /// <param name="offset">The offset in the buffer to write the entry.</param>
    /// <param name="part">The partition geometry.</param>
    /// <param name="sectorSize">The sector size in bytes.</param>
    private static void WriteMBRPartitionEntry(byte[] mbrData, int offset, PartitionGeometry part, int sectorSize)
    {
        // Status byte (0x80 = bootable, 0x00 = not bootable)
        // Default to not bootable, could be enhanced to detect bootable partitions
        mbrData[offset] = 0x00;

        // CHS start (3 bytes) - use LBA translation or zeros
        // Modern systems use LBA, so we can set these to 0xFF for invalid CHS
        mbrData[offset + 1] = 0xFF;
        mbrData[offset + 2] = 0xFF;
        mbrData[offset + 3] = 0xFF;

        // Partition type byte
        mbrData[offset + 4] = MbrPartitionTypes.ToTypeByte(part.FilesystemType, part.Type);

        // CHS end (3 bytes) - use LBA translation or zeros
        mbrData[offset + 5] = 0xFF;
        mbrData[offset + 6] = 0xFF;
        mbrData[offset + 7] = 0xFF;

        // Start LBA (4 bytes, little-endian)
        uint startLba = (uint)(part.StartOffset / sectorSize);
        BinaryPrimitives.WriteUInt32LittleEndian(mbrData.AsSpan(offset + 8, 4), startLba);

        // Size in sectors (4 bytes, little-endian)
        uint sizeInSectors = (uint)(part.Size / sectorSize);
        BinaryPrimitives.WriteUInt32LittleEndian(mbrData.AsSpan(offset + 12, 4), sizeInSectors);
    }

    /// <summary>
    /// Synthesizes a GPT partition table from geometry metadata.
    /// </summary>
    /// <param name="metadata">The geometry metadata containing partition information.</param>
    /// <returns>A byte array containing the synthesized GPT partition table.</returns>
    public static byte[] SynthesizeGPT(GeometryMetadata metadata)
    {
        var sectorSize = metadata.Disk?.SectorSize ?? MbrSize;
        var diskSize = metadata.Disk?.Size ?? 0;
        var diskSectors = diskSize / sectorSize;

        // Calculate sizes
        int numPartitionEntries = 128;  // Standard GPT supports 128 entries
        int partitionEntriesSize = numPartitionEntries * PartitionEntrySize;
        int partitionEntriesSectors = (partitionEntriesSize + sectorSize - 1) / sectorSize;

        // Total GPT data: Protective MBR (1 sector) + GPT Header (1 sector) + Partition Entries
        int totalGptSectors = 2 + partitionEntriesSectors;
        long totalSize = totalGptSectors * sectorSize;

        var gptData = new byte[totalSize];

        // Write protective MBR at LBA 0
        WriteProtectiveMBR(gptData, metadata, sectorSize, diskSectors);

        // Write GPT header at LBA 1 (sectorSize offset)
        WriteGPTHeader(gptData, metadata, sectorSize, partitionEntriesSectors, numPartitionEntries, diskSectors);

        // Write partition entries starting at LBA 2 (2 * sectorSize offset)
        WriteGPTPartitionEntries(gptData, metadata, sectorSize, partitionEntriesSectors);

        return gptData;
    }

    /// <summary>
    /// Writes the protective MBR for GPT.
    /// </summary>
    /// <param name="gptData">The GPT data buffer.</param>
    /// <param name="metadata">The geometry metadata.</param>
    /// <param name="sectorSize">The sector size in bytes.</param>
    /// <param name="diskSectors">The total number of sectors on the disk.</param>
    private static void WriteProtectiveMBR(byte[] gptData, GeometryMetadata metadata, int sectorSize, long diskSectors)
    {
        // Boot code (first 446 bytes) - zeros
        gptData.AsSpan(0, 446).Clear();

        // Partition entry 1 (at offset 446): Protective MBR entry
        // Status byte
        gptData[446] = 0x00;

        // CHS start
        gptData[447] = 0x00;
        gptData[448] = 0x02;
        gptData[449] = 0x00;

        // Partition type: 0xEE (GPT protective)
        gptData[450] = ProtectiveMbrType;

        // CHS end (max values for large disks)
        gptData[451] = 0xFF;
        gptData[452] = 0xFF;
        gptData[453] = 0xFF;

        // Start LBA = 1 (GPT header is at LBA 1)
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(454, 4), 1u);

        // Size in sectors (max 0xFFFFFFFF for protective MBR)
        uint sizeInSectors = diskSectors > uint.MaxValue ? uint.MaxValue : (uint)(diskSectors - 1);
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(458, 4), sizeInSectors);

        // Boot signature at offset 510-511
        gptData[510] = 0x55;
        gptData[511] = 0xAA;
    }

    /// <summary>
    /// Writes the GPT header.
    /// </summary>
    /// <param name="gptData">The GPT data buffer.</param>
    /// <param name="metadata">The geometry metadata.</param>
    /// <param name="sectorSize">The sector size in bytes.</param>
    /// <param name="partitionEntriesSectors">The number of sectors for partition entries.</param>
    /// <param name="numPartitionEntries">The number of partition entries.</param>
    /// <param name="diskSectors">The total number of sectors on the disk.</param>
    private static void WriteGPTHeader(byte[] gptData, GeometryMetadata metadata, int sectorSize,
        int partitionEntriesSectors, int numPartitionEntries, long diskSectors)
    {
        int headerOffset = sectorSize;  // GPT header is at LBA 1

        // Signature: "EFI PART" in little-endian
        BinaryPrimitives.WriteInt64LittleEndian(gptData.AsSpan(headerOffset + 0, 8), GptSignature);

        // Revision: 1.0 (0x00010000)
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 8, 4), GptRevision);

        // Header size: 92 bytes
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 12, 4), (uint)GptHeaderSize);

        // CRC32 of header (calculated later) - set to 0 for now
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 16, 4), 0u);

        // Reserved: must be 0
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 20, 4), 0u);

        // Current LBA: 1 (this header is at LBA 1)
        BinaryPrimitives.WriteInt64LittleEndian(gptData.AsSpan(headerOffset + 24, 8), (long)1);

        // Backup LBA: last sector of disk
        long backupLba = diskSectors - 1;
        BinaryPrimitives.WriteInt64LittleEndian(gptData.AsSpan(headerOffset + 32, 8), backupLba);

        // First usable LBA: after partition entries
        long firstUsableLba = 2 + partitionEntriesSectors;
        BinaryPrimitives.WriteInt64LittleEndian(gptData.AsSpan(headerOffset + 40, 8), firstUsableLba);

        // Last usable LBA: before backup header
        long lastUsableLba = diskSectors - partitionEntriesSectors - 2;
        BinaryPrimitives.WriteInt64LittleEndian(gptData.AsSpan(headerOffset + 48, 8), lastUsableLba);

        // Disk GUID - generate new or use from metadata if available
        var diskGuid = Guid.NewGuid();
        diskGuid.ToByteArray().CopyTo(gptData, headerOffset + 56);

        // Partition entry LBA: 2 (entries start at LBA 2)
        BinaryPrimitives.WriteInt64LittleEndian(gptData.AsSpan(headerOffset + 72, 8), (long)2);

        // Number of partition entries
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 80, 4), (uint)numPartitionEntries);

        // Size of partition entry: 128 bytes
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 84, 4), (uint)PartitionEntrySize);

        // CRC32 of partition entries (calculated later)
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 88, 4), 0u);

        // Calculate and write CRC32 of header
        uint headerCrc = Crc32.Calculate(gptData, headerOffset, GptHeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 16, 4), headerCrc);
    }

    /// <summary>
    /// Writes GPT partition entries.
    /// </summary>
    /// <param name="gptData">The GPT data buffer.</param>
    /// <param name="metadata">The geometry metadata.</param>
    /// <param name="sectorSize">The sector size in bytes.</param>
    /// <param name="partitionEntriesSectors">The number of sectors for partition entries.</param>
    private static void WriteGPTPartitionEntries(byte[] gptData, GeometryMetadata metadata, int sectorSize, int partitionEntriesSectors)
    {
        int entriesOffset = 2 * sectorSize;  // Entries start at LBA 2

        if (metadata.Partitions == null)
            return;

        var gptPartitions = metadata.Partitions
            .Where(p => p.TableType == PartitionTableType.GPT)
            .OrderBy(p => p.Number)
            .Take(128)  // GPT standard supports 128 entries
            .ToList();

        // Calculate partition entries CRC32
        var entriesData = new byte[partitionEntriesSectors * sectorSize];

        for (int i = 0; i < gptPartitions.Count; i++)
        {
            var part = gptPartitions[i];
            int entryOffset = i * PartitionEntrySize;
            WriteGPTPartitionEntry(entriesData, entryOffset, part, sectorSize);
        }

        // Copy entries to main buffer
        entriesData.CopyTo(gptData, entriesOffset);

        // Calculate and write CRC32 of partition entries to header
        uint entriesCrc = Crc32.Calculate(entriesData, 0, entriesData.Length);
        int headerOffset = sectorSize;
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 88, 4), entriesCrc);

        // Recalculate header CRC with updated partition entries CRC
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 16, 4), 0u); // Clear header CRC before calculation
        uint headerCrc = Crc32.Calculate(gptData, headerOffset, GptHeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(gptData.AsSpan(headerOffset + 16, 4), headerCrc);
    }

    /// <summary>
    /// Writes a single GPT partition entry.
    /// </summary>
    /// <param name="entriesData">The partition entries buffer.</param>
    /// <param name="offset">The offset in the buffer to write the entry.</param>
    /// <param name="part">The partition geometry.</param>
    /// <param name="sectorSize">The sector size in bytes.</param>
    private static void WriteGPTPartitionEntry(byte[] entriesData, int offset, PartitionGeometry part, int sectorSize)
    {
        // Partition type GUID (16 bytes)
        var typeGuid = GptPartitionTypeGuids.ToGuid(part.Type);
        typeGuid.ToByteArray().CopyTo(entriesData, offset + 0);

        // Unique partition GUID (16 bytes) - use VolumeGuid if available, otherwise generate
        var uniqueGuid = part.VolumeGuid ?? Guid.NewGuid();
        uniqueGuid.ToByteArray().CopyTo(entriesData, offset + 16);

        // Starting LBA (8 bytes)
        long startLba = part.StartOffset / sectorSize;
        BinaryPrimitives.WriteInt64LittleEndian(entriesData.AsSpan(offset + 32, 8), startLba);

        // Ending LBA (8 bytes)
        long sizeInSectors = part.Size / sectorSize;
        long endLba = startLba + sizeInSectors - 1;
        BinaryPrimitives.WriteInt64LittleEndian(entriesData.AsSpan(offset + 40, 8), endLba);

        // Attributes (8 bytes) - default to 0
        BinaryPrimitives.WriteInt64LittleEndian(entriesData.AsSpan(offset + 48, 8), (long)0);

        // Partition name (72 bytes, UTF-16LE)
        string name = part.Name ?? "";
        var nameBytes = Encoding.Unicode.GetBytes(name);
        int nameLength = Math.Min(nameBytes.Length, 72);
        Array.Copy(nameBytes, 0, entriesData, offset + 56, nameLength);
        // Pad remainder with zeros (already zeroed)
    }

    /// <summary>
    /// Writes the secondary (backup) GPT header and partition entries to the end of the disk.
    /// </summary>
    /// <param name="targetDisk">The raw disk to write to.</param>
    /// <param name="geometryMetadata">The geometry metadata.</param>
    /// <param name="primaryGptData">The primary GPT data.</param>
    /// <param name="cancel">Cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public static async Task WriteSecondaryGPTAsync(IRawDisk targetDisk, GeometryMetadata geometryMetadata, byte[] primaryGptData, CancellationToken cancel)
    {
        if (targetDisk == null || geometryMetadata?.Disk == null)
            return;

        var sectorSize = geometryMetadata.Disk.SectorSize;
        // Calculated from the size: the Sectors field of older backups is a 32-bit
        // value that is wrong for disks of 1 TiB and more with 512-byte sectors
        var diskSectors = geometryMetadata.Disk.Size / sectorSize;

        // Calculate sizes
        int numPartitionEntries = 128;
        int partitionEntriesSize = numPartitionEntries * PartitionEntrySize;
        int partitionEntriesSectors = (partitionEntriesSize + sectorSize - 1) / sectorSize;

        // Secondary GPT layout:
        // - Partition entries (before header)
        // - Secondary GPT header (last sector)

        // Read primary header to get disk GUID and other fields
        int primaryHeaderOffset = sectorSize;
        var diskGuid = new byte[16];
        Array.Copy(primaryGptData, primaryHeaderOffset + 56, diskGuid, 0, 16);

        // Read partition entries CRC from primary
        byte[] partitionEntriesCrcBytes = new byte[4];
        Array.Copy(primaryGptData, primaryHeaderOffset + 88, partitionEntriesCrcBytes, 0, 4);

        // Create secondary header
        var secondaryHeader = new byte[GptHeaderSize];

        // Signature: "EFI PART"
        BinaryPrimitives.WriteInt64LittleEndian(secondaryHeader.AsSpan(0, 8), GptSignature);

        // Revision: 1.0
        BinaryPrimitives.WriteUInt32LittleEndian(secondaryHeader.AsSpan(8, 4), GptRevision);

        // Header size: 92 bytes
        BinaryPrimitives.WriteUInt32LittleEndian(secondaryHeader.AsSpan(12, 4), (uint)GptHeaderSize);

        // CRC32 (calculated later)
        BinaryPrimitives.WriteUInt32LittleEndian(secondaryHeader.AsSpan(16, 4), 0u);

        // Reserved
        BinaryPrimitives.WriteUInt32LittleEndian(secondaryHeader.AsSpan(20, 4), 0u);

        // Current LBA: last sector (backup header location)
        long secondaryHeaderLba = diskSectors - 1;
        BinaryPrimitives.WriteInt64LittleEndian(secondaryHeader.AsSpan(24, 8), secondaryHeaderLba);

        // Backup LBA: 1 (primary header location)
        BinaryPrimitives.WriteInt64LittleEndian(secondaryHeader.AsSpan(32, 8), (long)1);

        // First usable LBA
        long firstUsableLba = 2 + partitionEntriesSectors;
        BinaryPrimitives.WriteInt64LittleEndian(secondaryHeader.AsSpan(40, 8), firstUsableLba);

        // Last usable LBA
        long lastUsableLba = diskSectors - partitionEntriesSectors - 2;
        BinaryPrimitives.WriteInt64LittleEndian(secondaryHeader.AsSpan(48, 8), lastUsableLba);

        // Disk GUID (same as primary)
        diskGuid.CopyTo(secondaryHeader, 56);

        // Partition entry LBA: right before the secondary header
        long secondaryEntriesLba = diskSectors - partitionEntriesSectors - 1;
        BinaryPrimitives.WriteInt64LittleEndian(secondaryHeader.AsSpan(72, 8), secondaryEntriesLba);

        // Number of partition entries
        BinaryPrimitives.WriteUInt32LittleEndian(secondaryHeader.AsSpan(80, 4), (uint)numPartitionEntries);

        // Size of partition entry
        BinaryPrimitives.WriteUInt32LittleEndian(secondaryHeader.AsSpan(84, 4), (uint)PartitionEntrySize);

        // Partition entries CRC32 (same as primary)
        partitionEntriesCrcBytes.CopyTo(secondaryHeader, 88);

        // Calculate and write CRC32 of secondary header
        uint headerCrc = Crc32.Calculate(secondaryHeader, 0, GptHeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(secondaryHeader.AsSpan(16, 4), headerCrc);

        // Write secondary partition entries (same as primary)
        long entriesStartOffset = 2 * sectorSize;
        int entriesByteSize = partitionEntriesSectors * sectorSize;
        var partitionEntries = new byte[entriesByteSize];
        Array.Copy(primaryGptData, entriesStartOffset, partitionEntries, 0, entriesByteSize);

        long secondaryEntriesOffset = secondaryEntriesLba * sectorSize;
        await targetDisk.WriteBytesAsync(secondaryEntriesOffset, partitionEntries, cancel).ConfigureAwait(false);

        // Write secondary header at the last sector
        long secondaryHeaderOffset = secondaryHeaderLba * sectorSize;
        await targetDisk.WriteBytesAsync(secondaryHeaderOffset, secondaryHeader, cancel).ConfigureAwait(false);
    }
}

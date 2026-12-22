using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace TSKDetail.Core;

public static class ClientReleaseVersion
{
    public const string SupportedVersion = "01.03.14";

    public static string? ReadInstalled(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return null;

        try
        {
            string dataDirectory = GetDataDirectory(Path.GetFullPath(executablePath));
            return ReadPlayerSettings(File.ReadAllBytes(Path.Combine(dataDirectory, "globalgamemanagers")));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static bool HasSupportedLayout([NotNullWhen(true)] string? version) => version == SupportedVersion;

    public static string UnavailableLayoutMessage(string? version) => version is null
        ? $"The installed game version could not be determined. The legacy reader supports {SupportedVersion}."
        : $"Installed game version {version} has no calibrated layout. The legacy reader supports {SupportedVersion}.";

    private static string GetDataDirectory(string fullPath) => Path.ChangeExtension(fullPath, null) + "_Data";

    private static string? ReadPlayerSettings(ReadOnlySpan<byte> asset)
    {
        const int headerSize = 48;
        const int objectSize = 24;
        const int playerSettingsClass = 129;
        if (asset.Length < headerSize || BinaryPrimitives.ReadUInt32BigEndian(asset[8..]) != 22 || asset[16] != 0)
            return null;

        // The v22 header is big-endian. The Windows build's stripped metadata and data are little-endian.
        uint metadataSize = BinaryPrimitives.ReadUInt32BigEndian(asset[20..]);
        long fileSize = BinaryPrimitives.ReadInt64BigEndian(asset[24..]);
        long dataOffset = BinaryPrimitives.ReadInt64BigEndian(asset[32..]);
        if (fileSize != asset.Length || dataOffset > fileSize || dataOffset < headerSize + (long)metadataSize)
            return null;

        ReadOnlySpan<byte> metadata = asset.Slice(headerSize, (int)metadataSize);
        int unityVersionEnd = metadata.IndexOf((byte)0);
        int typeTreeFlag = unityVersionEnd + 1 + sizeof(int);
        if (unityVersionEnd <= 0 || typeTreeFlag > metadata.Length - 5 || metadata[typeTreeFlag] != 0)
            return null;

        int typeCount = BinaryPrimitives.ReadInt32LittleEndian(metadata[(typeTreeFlag + 1)..]);
        int cursor = typeTreeFlag + 5;
        if (typeCount <= 0 || typeCount > (metadata.Length - cursor) / 23)
            return null;

        var classIds = new int[typeCount];
        for (int i = 0; i < typeCount; i++)
        {
            if (cursor > metadata.Length - 23)
                return null;
            int classId = BinaryPrimitives.ReadInt32LittleEndian(metadata[cursor..]);
            classIds[i] = classId;
            // Class ID, stripped flag, script type index, and a 16-byte type hash.
            // MonoBehaviour also carries a 16-byte script ID.
            cursor += classId == 114 ? 39 : 23;
        }

        if (cursor > metadata.Length - sizeof(int))
            return null;
        int objectCount = BinaryPrimitives.ReadInt32LittleEndian(metadata[cursor..]);
        cursor = (cursor + sizeof(int) + 3) & ~3;
        if (objectCount <= 0 || objectCount > (metadata.Length - cursor) / objectSize)
            return null;

        for (int i = 0; i < objectCount; i++, cursor += objectSize)
        {
            ReadOnlySpan<byte> entry = metadata.Slice(cursor, objectSize);
            int typeIndex = BinaryPrimitives.ReadInt32LittleEndian(entry[20..]);
            if ((uint)typeIndex >= (uint)classIds.Length)
                return null;
            if (classIds[typeIndex] != playerSettingsClass)
                continue;

            long offset = BinaryPrimitives.ReadInt64LittleEndian(entry[8..]);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]);
            if (offset < 0 || offset > fileSize - dataOffset || length > fileSize - dataOffset - offset)
                return null;

            return ReadReleaseString(asset.Slice((int)(dataOffset + offset), (int)length));
        }
        return null;
    }

    private static string? ReadReleaseString(ReadOnlySpan<byte> settings)
    {
        // PlayerSettings stores this game's release as an aligned length-prefixed NN.NN.NN string.
        // Infer it only when the settings object contains a single matching field.
        const int releaseLength = 8;
        const int fieldSize = sizeof(int) + releaseLength;
        string? release = null;
        for (int offset = 0; offset <= settings.Length - fieldSize; offset += sizeof(int))
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(settings[offset..]) != releaseLength)
                continue;
            ReadOnlySpan<byte> text = settings.Slice(offset + sizeof(int), releaseLength);
            if (text[2] != '.' || text[5] != '.' ||
                !IsDigit(text[0]) || !IsDigit(text[1]) || !IsDigit(text[3]) ||
                !IsDigit(text[4]) || !IsDigit(text[6]) || !IsDigit(text[7]))
                continue;
            if (release is not null)
                return null;
            release = Encoding.ASCII.GetString(text);
        }
        return release;
    }

    private static bool IsDigit(byte value) => value is >= (byte)'0' and <= (byte)'9';
}

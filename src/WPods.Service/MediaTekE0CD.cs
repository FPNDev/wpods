namespace WPods.Service;

internal static class MediaTekE0CD
{
    // This firmware sometimes rejects the same product read with ERROR_BAD_COMMAND
    // after re-enumeration. Replay only the observed English string for revision 1.00.
    internal static string? Product(ReadOnlySpan<byte> device, byte type, byte request, ushort value, ushort language)
        => type == 0x80 && request == 6 && value == 0x0304 && language == 0x0409
            && device.Length == 18 && device.Slice(8, 8).SequenceEqual((ReadOnlySpan<byte>)[0x89, 4, 0xCD, 0xE0, 0, 1, 5, 4])
            ? "BT_FUNCTION" : null;
}

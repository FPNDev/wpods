using WPods.Service;
byte[] device = Convert.FromHexString("12010002EF0201408904CDE000010504E001");
if (MediaTekE0CD.Product(device, 128, 6, 772, 1033) != "BT_FUNCTION")
    throw new Exception("Captured product read missed");
foreach (var (type, request, value, lang) in new[] { (128,6,771,1033), (128,6,772,1041), (192,6,772,1033), (128,5,772,1033) })
    if (MediaTekE0CD.Product(device, (byte)type, (byte)request, (ushort)value, (ushort)lang) != null)
        throw new Exception("Unexpected interception");
foreach (int i in Enumerable.Range(8, 8))
{
    byte[] other = (byte[])device.Clone();
    other[i] ^= 1;
    if (MediaTekE0CD.Product(other, 128, 6, 772, 1033) != null)
        throw new Exception("Different adapter matched");
}
Console.WriteLine("13 checks passed");

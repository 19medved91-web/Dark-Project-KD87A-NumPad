// Packet framing only. No device access, polling, implicit Fn write or filesystem use.
using System;
namespace MedvedControl.EventProtocol
{
    internal static class HidServiceContract
    {
        internal const ushort UsagePage = 0xff4d;
        internal const int PacketBytes = 64;
        internal const byte ReportId = 0x4d;
        internal const int FeatureBufferBytes = 64;
        internal const byte StoreThemeOperation = 40;
        internal const byte KeyIndicatorsOperation = 41;
        internal const byte KeyIndicatorsEvent = 0xe2;

        // The future NUM firmware must explicitly implement its own collection contract.
        // A matching collection still needs INFO/CAPABILITIES and map validation.
        internal static bool MatchesCollection(byte target, ushort vendor, ushort product,
                                                ushort page, ushort usage,
                                                ushort featureBytes, ushort inputBytes,
                                                ushort outputBytes)
        {
            if (target != 1 && target != 2) return false;
            return vendor == 0x0c45 && product == (target == 1 ? 0x8009 : 0x8007) &&
                   page == UsagePage && usage == target && featureBytes == FeatureBufferBytes &&
                   inputBytes == FeatureBufferBytes && outputBytes == 0;
        }

        internal static bool TryEncodeRequest(byte target, byte[] packet, out byte[] report)
        {
            report = null;
            if ((target != 1 && target != 2) || !Wire.Valid(packet) || packet[6] != target ||
                (packet[5] & 0x80) != 0) return false;
            report = new byte[FeatureBufferBytes];
            // The first MVE2 magic byte is also the explicit HID Report ID.
            Array.Copy(packet, 0, report, 0, PacketBytes);
            return true;
        }

        internal static bool TryDecodeReply(byte target, byte[] report, out byte[] packet)
        {
            packet = null;
            if ((target != 1 && target != 2) || report == null ||
                report.Length != FeatureBufferBytes || report[0] != ReportId) return false;
            byte[] candidate = new byte[PacketBytes];
            Array.Copy(report, 0, candidate, 0, PacketBytes);
            if (!Wire.Valid(candidate) || candidate[6] != target || (candidate[5] & 0x80) == 0)
                return false;
            packet = candidate;
            return true;
        }
    }
}

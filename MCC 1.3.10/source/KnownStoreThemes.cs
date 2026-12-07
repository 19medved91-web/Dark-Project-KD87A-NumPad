namespace MedvedControl
{
    internal static class KnownStoreThemes
    {
        // The KD reports the CRC and length of the uncompressed MTH1 payload.
        // These are the default packages exported by the bundled store pages.
        internal static string Find(uint total, uint crc)
        {
            switch (crc)
            {
                // Bear, formats 1–10. Format 2 uses the shipped bear-kd.md.theme.
                case 0xfc6a59ed: return total == 82201 ? "bear" : null;
                case 0x2fab5164: return total == 82207 ? "bear" : null;
                case 0xd283dd36: return total == 106045 ? "bear" : null;
                case 0xe187fcbe: return total == 526953 ? "bear" : null;
                case 0xe7ca9606: return total == 1826635 ? "bear" : null;
                case 0x5851ec63: return total == 1826635 ? "bear" : null;
                case 0x8d0703dd: return total == 2664747 ? "bear" : null;
                case 0xef5449e7: return total == 1739760 ? "bear" : null;
                case 0x3cb15d40: return total == 1716720 ? "bear" : null;
                case 0x895e2439: return total == 1925616 ? "bear" : null;

                // Base, formats 1–10.
                case 0x08e532b0: return total == 80207 ? "base" : null;
                case 0x32c3b141: return total == 80231 ? "base" : null;
                case 0xa1bbb0ab: return total == 92015 ? "base" : null;
                case 0x01e07055: return total == 255604 ? "base" : null;
                case 0x4bc87708: return total == 787829 ? "base" : null;
                case 0xeaeeb543: return total == 787829 ? "base" : null;
                case 0xc24951ec: return total == 1537919 ? "base" : null;
                case 0x65e3ce06: return total == 1218544 ? "base" : null;
                case 0x833d61e8: return total == 1189872 ? "base" : null;
                case 0xca29db77: return total == 1315312 ? "base" : null;

                // Default Clock, formats 1–6, 8–10. Its format 7 exceeds capacity.
                case 0xac93f06c: return total == 102318 ? "clock" : null;
                case 0x8a11e57d: return total == 102342 ? "clock" : null;
                case 0xf5f0c347: return total == 118756 ? "clock" : null;
                case 0x164fc9f0: return total == 839831 ? "clock" : null;
                case 0xc14ccb46: return total == 2103925 ? "clock" : null;
                case 0x2812e3ab: return total == 4004293 ? "clock" : null;
                case 0x75804790: return total == 3312112 ? "clock" : null;
                case 0xba1b1612: return total == 3130352 ? "clock" : null;
                case 0xa39f62e8: return total == 3491824 ? "clock" : null;

                // Daisy requires format 10.
                case 0x7d9bdb6e: return total == 2214384 ? "daisy" : null;
                default: return null;
            }
        }
    }
}

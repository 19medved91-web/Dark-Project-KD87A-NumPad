using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MedvedControl.Firmware
{
    internal sealed class NumSignalSnapshot
    {
        public bool Supported { get; private set; }
        public string Message { get; private set; }
        public int DiagnosticRevision { get { return Supported ? 3 : 0; } }
        public bool MatrixKnown { get { return Supported; } }
        public uint MatrixRaw24 { get; private set; }
        public uint ScanTick { get; private set; }
        public uint Gpio0Data { get; private set; }
        public uint Gpio1Data { get; private set; }
        public uint Gpio2Data { get; private set; }
        public uint Gpio3Data { get; private set; }
        public uint Gpio0Mode { get; private set; }
        public uint Gpio1Mode { get; private set; }
        public uint Gpio2Mode { get; private set; }
        public uint Gpio3Mode { get; private set; }
        public uint Gpio3Cfg { get; private set; }
        public uint SwdCtrl { get; private set; }
        public bool Gpio3DataKnown { get { return Supported; } }

        internal NumSignalSnapshot(string message)
        {
            Message = message;
        }

        internal NumSignalSnapshot(byte[] reply)
        {
            Supported = true;
            Message = "Снимок сигналов NUM прочитан. Состояния выводов не определяют назначение контактов платы.";
            MatrixRaw24 = NumFirmwareImage.U32(reply, 13);
            Gpio0Data = NumFirmwareImage.U32(reply, 17);
            Gpio1Data = NumFirmwareImage.U32(reply, 21);
            Gpio2Data = NumFirmwareImage.U32(reply, 25);
            Gpio3Data = NumFirmwareImage.U32(reply, 29);
            Gpio0Mode = NumFirmwareImage.U32(reply, 33);
            Gpio1Mode = NumFirmwareImage.U32(reply, 37);
            Gpio2Mode = NumFirmwareImage.U32(reply, 41);
            Gpio3Mode = NumFirmwareImage.U32(reply, 45);
            Gpio3Cfg = NumFirmwareImage.U32(reply, 49);
            SwdCtrl = NumFirmwareImage.U32(reply, 53);
            ScanTick = NumFirmwareImage.U32(reply, 57);
        }
    }

    internal sealed partial class NumRomWorker
    {
        internal async Task<NumSignalSnapshot> ReadSignalSnapshot(CancellationToken cancellation)
        {
            NumSignalSnapshot result = null;
            await Start(cancellation, delegate(CancellationToken token) {
                // One manual USER-only query reads the firmware's existing
                // matrix cache and fixed GPIO registers. It performs no scan,
                // configuration write, BOOT transition or settings operation.
                Target target = Select(Capture(token), null);
                if (target == null || target.User == null || target.Rom != null)
                    throw new InvalidDataException("Снимок сигналов доступен только через управляющий USER-интерфейс NUM 8007.");
                Endpoint source = target.User;
                Target current = Select(Capture(token), source);
                if (current == null || current.User == null || current.Rom != null ||
                    !String.Equals(current.User.Path, source.Path, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Подключение NUM изменилось перед чтением сигналов.");

                using (var session = new FeatureSession(source)) {
                    ConfirmUser(session, token);
                    token.ThrowIfCancellationRequested();
                    var request = new byte[ReportBytes];
                    request[1] = 4; request[2] = 0x7c; request[3] = 9; request[4] = 1; request[9] = 2;
                    Buffer.BlockCopy(Encoding.ASCII.GetBytes("MRG3"), 0, request, 5, 4);
                    session.Set(request, token);
                    byte[] reply = session.Get(token);
                    if (reply.Length != ReportBytes)
                        throw new InvalidDataException("Неверная длина снимка сигналов NUM.");
                    for (int i = 0; i <= 8; i++) if (reply[i] != request[i])
                        throw new InvalidDataException("NUM вернул ответ другой команды вместо снимка сигналов.");
                    if (reply[9] == 0) {
                        result = new NumSignalSnapshot("Эта прошивка NUM не поддерживает полный снимок сигналов MRG3 op9 mode2/schema3.");
                        return;
                    }
                    if (reply[9] != 1 || reply[10] != 3 || reply[11] != 52 || reply[12] != 21)
                        throw new InvalidDataException("Неизвестная версия или длина снимка сигналов NUM.");
                    if (reply[16] != 0)
                        throw new InvalidDataException("Неверные старшие биты 24 ячеек матрицы NUM.");
                    for (int i = 61; i < ReportBytes; i++) if (reply[i] != 0)
                        throw new InvalidDataException("Неверные резервные поля снимка сигналов NUM.");
                    result = new NumSignalSnapshot(reply);
                }
            }).ConfigureAwait(false);
            return result;
        }
    }
}

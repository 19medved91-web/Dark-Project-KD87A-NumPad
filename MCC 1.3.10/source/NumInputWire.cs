using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;

namespace MedvedControl.Firmware
{
    internal sealed class NumInputState
    {
        private byte[] map = new byte[0];
        public bool Supported { get; internal set; }
        public bool ExtendedTargets { get; internal set; }
        public uint Epoch { get; internal set; }
        public uint Revision { get; internal set; }
        public bool InvertNumLock { get; internal set; }
        public bool Pending { get; internal set; }
        public int Status { get; internal set; }
        public int Error { get; internal set; }
        public bool Busy { get { return Status == 3; } }
        public string Message { get; internal set; }
        public byte[] Map { get { return (byte[])map.Clone(); } internal set { map = value == null ? new byte[0] : (byte[])value.Clone(); } }
        public byte[] DefaultMap { get { return DefaultMapBytes(); } }
        internal string ControlPath, Hub, Device;
        internal uint Port;

        internal static byte[] DefaultMapBytes()
        {
            return new byte[] { 0xf0, 0xf1, 0xf2, 0xf3, 0x53, 0x54, 0x55, 0x56,
                0x5f, 0x60, 0x61, 0x57, 0x5c, 0x5d, 0x5e, 0x59, 0x5a, 0x5b, 0x58, 0x62, 0x63 };
        }
        internal static bool ValidTarget(byte code, bool extendedTargets = false)
        {
            return code >= 4 && code <= 0x65 || code >= 0xe0 && code <= 0xe7 ||
                code >= 0xf0 && code <= 0xf3 || extendedTargets && RemapConsumerTargets.Contains(code);
        }
        internal static bool SameMap(byte[] first, byte[] second)
        { return NumPreservedRgb.Equal(first, second); }
    }

    // Input configuration has its own schema and CAS contract. RGB schema4 is unchanged.
    internal sealed partial class NumRomWorker
    {
        private static string InputStatusMessage(int status)
        {
            switch (status) {
                case 1: return "NUM отклонил формат настройки клавиш.";
                case 2: return "Состояние клавиш NUM изменилось. Прочитайте настройки заново.";
                case 3: return "Отпустите клавиши NUM и дождитесь завершения сохранения RGB, затем повторите действие.";
                case 4: return "NUM сообщает ошибку сохранения настроек клавиш.";
                case 5: return "Счётчик настроек клавиш NUM исчерпан. Переподключите устройство и прочитайте настройки заново.";
                default: return "";
            }
        }
        private static void InputIdentity(NumInputState state, Endpoint source)
        {
            state.ControlPath = source.Path; state.Hub = source.Hub;
            state.Port = source.Port; state.Device = source.Device;
        }
        private static bool InputSameIdentity(NumInputState state, Endpoint source)
        {
            return state != null && source != null && source.Located && state.Port == source.Port &&
                String.Equals(state.ControlPath, source.Path, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(state.Hub, source.Hub, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(state.Device, source.Device, StringComparison.OrdinalIgnoreCase);
        }
        private static bool InputUnsupportedReply(byte[] request, byte[] reply)
        {
            // Confirmed pre-input schema4 stub. This recognizes a query only,
            // and never grants permission to send a configuration write.
            if (request[9] != 0 || reply[9] != 0 || reply[10] != 4 || reply[11] != 0 || reply[12] != 0) return false;
            for (int i = 17; i < ReportBytes; i++) if (reply[i] != 0) return false;
            return true;
        }
        private static NumInputState InputExchange(FeatureSession session, byte[] request, CancellationToken token)
        {
            session.Set(request, token); // Exactly one SET; stale replies never replay a write.
            for (int attempt = 0; attempt < 4; attempt++) {
                byte[] reply = session.Get(token);
                bool matches = reply.Length == ReportBytes;
                for (int i = 0; matches && i <= 8; i++) matches = reply[i] == request[i];
                for (int i = 13; matches && i <= 16; i++) matches = reply[i] == request[i];
                if (matches) {
                    if (InputUnsupportedReply(request, reply)) {
                        var unsupported = new NumInputState { Supported = false,
                            Message = "Прошивка NUM не поддерживает переназначение клавиш и инверсию индикатора." };
                        InputIdentity(unsupported, session.BoundEndpoint); return unsupported;
                    }
                    bool extendedTargets = reply[10] == 2;
                    if (reply[9] > 5 || (reply[10] != 1 && !extendedTargets) || reply[11] > 1 || reply[12] > 1 ||
                        NumFirmwareImage.U32(reply, 17) == 0 || NumFirmwareImage.U32(reply, 21) == 0 || reply[46] > 3)
                        throw new InvalidDataException("Неизвестный формат настроек клавиш NUM.");
                    for (int i = 47; i < ReportBytes; i++) if (reply[i] != 0)
                        throw new InvalidDataException("Неизвестное расширение настроек клавиш NUM.");
                    var map = new byte[21];
                    for (int i = 0; i < map.Length; i++) {
                        map[i] = reply[25 + i];
                        if (!NumInputState.ValidTarget(map[i], extendedTargets)) throw new InvalidDataException("NUM вернул недопустимое назначение клавиши.");
                    }
                    var state = new NumInputState { Supported = true, ExtendedTargets = extendedTargets, Status = reply[9],
                        InvertNumLock = reply[11] != 0, Pending = reply[12] != 0,
                        Epoch = NumFirmwareImage.U32(reply, 17), Revision = NumFirmwareImage.U32(reply, 21),
                        Map = map, Error = reply[46], Message = InputStatusMessage(reply[9]) };
                    if (state.Error != 0 && state.Message.Length == 0) state.Message = "NUM сообщает ошибку сохранения настроек.";
                    InputIdentity(state, session.BoundEndpoint); return state;
                }
                if (attempt < 3) Pause(5, token);
            }
            throw new InvalidDataException("Настройки клавиш NUM не подтверждены. Другие функции устройства не изменены.");
        }
        private static NumInputState InputRead(FeatureSession session, CancellationToken token)
        { return InputExchange(session, RgbCommand(0x21), token); }

        private static NumInputState InputSettle(FeatureSession session, NumInputState state, CancellationToken token)
        {
            uint epoch = state.Epoch, revision = state.Revision;
            var elapsed = Stopwatch.StartNew();
            while (state.Supported && state.Status == 0 && state.Error == 0 && state.Pending) {
                if (elapsed.ElapsedMilliseconds >= 10000)
                    throw new TimeoutException("Настройка NUM применена, но сохранение ещё не подтверждено. Отпустите клавиши и прочитайте настройки заново.");
                Pause(25, token); state = InputRead(session, token);
                if (!state.Supported || state.Epoch != epoch || state.Revision != revision)
                    throw new IOException("Состояние клавиш NUM изменилось во время сохранения.");
            }
            return state;
        }
        private async Task<NumInputState> WithNumInput(CancellationToken cancellation,
            Func<FeatureSession, CancellationToken, NumInputState> operation, NumInputState expected)
        {
            NumInputState result = null;
            await Start(cancellation, delegate(CancellationToken token) {
                Target target = Select(Capture(token), null);
                if (target == null || target.User == null || target.Rom != null)
                    throw new InvalidDataException("Настройки клавиш NUM доступны только в рабочем режиме NumPad.");
                Endpoint source = target.User;
                Target current = Select(Capture(token), source);
                if (current == null || current.User == null || current.Rom != null || !SameControlEndpoint(source, current.User) ||
                    expected != null && !InputSameIdentity(expected, source))
                    throw new IOException("Подключение NUM изменилось до передачи настроек клавиш.");
                using (var session = new FeatureSession(source)) {
                    ConfirmUser(session, token); result = operation(session, token);
                }
            }).ConfigureAwait(false);
            return result;
        }
        internal Task<NumInputState> ReadInputConfig(CancellationToken cancellation)
        { return WithNumInput(cancellation, (session, token) => InputSettle(session, InputRead(session, token), token), null); }

        internal Task<NumInputState> WriteInputConfig(int fields, bool invertNumLock, byte[] map,
            uint expectedEpoch, uint expectedRevision, NumInputState expectedIdentity, CancellationToken cancellation)
        {
            if (fields < 1 || fields > 3 || expectedEpoch == 0 || expectedRevision == 0 ||
                expectedIdentity == null || !expectedIdentity.Supported || expectedIdentity.Epoch != expectedEpoch || expectedIdentity.Revision != expectedRevision)
                throw new ArgumentException("Настройки клавиш NUM должны быть прочитаны перед изменением.");
            byte[] snapshot = null;
            if ((fields & 2) != 0) {
                if (map == null || map.Length != 21) throw new ArgumentException("Нужны назначения всех 21 клавиши NUM.");
                snapshot = (byte[])map.Clone();
                foreach (byte code in snapshot)
                    if (!NumInputState.ValidTarget(code, expectedIdentity.ExtendedTargets))
                        throw new ArgumentException("Прочитанная прошивка NumPad не поддерживает это назначение.");
            }
            return WithNumInput(cancellation, delegate(FeatureSession session, CancellationToken token) {
                NumInputState before = InputRead(session, token);
                if (!before.Supported) throw new NotSupportedException(before.Message);
                // An inversion-only click is an absolute user choice. A physical
                // switch edge can advance the revision after the displayed state
                // was read; use this fresh snapshot for its CAS. Map writes still
                // require the exact reviewed revision and cannot overwrite a map
                // changed by another action.
                if (before.Epoch != expectedEpoch || fields != 1 &&
                    (before.Revision != expectedRevision || before.ExtendedTargets != expectedIdentity.ExtendedTargets))
                    throw new IOException("Сеанс или настройки клавиш NUM изменились. Прочитайте их заново.");
                if (before.Status != 0 || before.Error != 0) return before;
                uint writeRevision = before.Revision;
                bool desiredInvert = (fields & 1) != 0 ? invertNumLock : before.InvertNumLock;
                byte[] desiredMap = (fields & 2) != 0 ? snapshot : before.Map;
                bool changed = desiredInvert != before.InvertNumLock || !NumInputState.SameMap(desiredMap, before.Map);
                byte[] request = RgbCommand(0x21); request[9] = (byte)fields;
                if ((fields & 1) != 0) request[10] = invertNumLock ? (byte)1 : (byte)0;
                RgbPut32(request, 17, expectedEpoch); RgbPut32(request, 21, writeRevision);
                if ((fields & 2) != 0) Buffer.BlockCopy(snapshot, 0, request, 25, 21);
                NumInputState state = InputExchange(session, request, token);
                if (state.Status != 0 || state.Error != 0) return state;
                uint revision = changed ? unchecked(writeRevision + 1u) : writeRevision;
                if (revision == 0 || state.ExtendedTargets != before.ExtendedTargets || state.Epoch != expectedEpoch || state.Revision != revision ||
                    state.InvertNumLock != desiredInvert || !NumInputState.SameMap(state.Map, desiredMap))
                    throw new IOException("NUM не подтвердил применение настроек клавиш.");
                if ((fields & 2) != 0 && !state.Pending) state = InputRead(session, token);
                state = InputSettle(session, state, token);
                if (state.Status == 0 && state.Error == 0 && (!state.Supported || state.ExtendedTargets != before.ExtendedTargets ||
                    state.Epoch != expectedEpoch || state.Revision != revision ||
                    state.InvertNumLock != desiredInvert || !NumInputState.SameMap(state.Map, desiredMap)))
                    throw new IOException("Сохранённые настройки клавиш NUM отличаются от отправленных.");
                return state;
            }, expectedIdentity);
        }
        private static void MatchInputInfo(NumInputState first, NumInputState second)
        {
            if (first.Supported != second.Supported || first.Supported &&
                (first.Status != 0 || second.Status != 0 || first.Error != 0 || second.Error != 0 || first.Pending || second.Pending ||
                 first.Epoch != second.Epoch || first.Revision != second.Revision || first.InvertNumLock != second.InvertNumLock ||
                 !NumInputState.SameMap(first.Map, second.Map)))
                throw new IOException("Настройки клавиш NUM изменились при сохранении памяти перед BOOT.");
        }
    }
}

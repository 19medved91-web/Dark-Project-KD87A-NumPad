using System;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal sealed class PairPhaseObservation
    {
        private struct Sample
        {
            internal uint Phase;
            internal long Start, End;
        }

        private sealed class Reading
        {
            internal Sample Kd, Num;
            internal uint Epoch;
            internal byte KdProfile, NumProfile, Side, Speed;
        }

        private struct Progress
        {
            internal long Phase, MinTime, MaxTime, MinExpected, MaxExpected;

            internal bool Measure(Sample first, Sample last, byte speed)
            {
                if (last.Start < first.End) return false;
                MinTime = last.Start - first.End;
                MaxTime = last.End - first.Start;
                // A signed 32-bit difference spans a normal counter wrap. Beyond
                // half the range we cannot distinguish forward and backward motion.
                if (MaxTime > (long)int.MaxValue * 8 / speed) return false;
                Phase = unchecked((int)(last.Phase - first.Phase));
                MinExpected = MinTime * speed / 8;
                MaxExpected = (MaxTime * speed + 7) / 8;
                return true;
            }

            internal string Describe(string name)
            {
                return String.Format("{0} {1} ед. за {2} мс (расчёт {3} ед.)",
                    name, Phase, Range(MinTime, MaxTime), Range(MinExpected, MaxExpected));
            }
        }

        private Reading baseline;

        internal void Reset() { baseline = null; }

        internal void Capture(byte[] kd, long kdStart, long kdEnd, byte[] num, long numStart, long numEnd)
        {
            baseline = Read(kd, kdStart, kdEnd, num, numStart, numEnd);
        }

        // A normal event receipt can reveal drift even when only one device is being used.
        // This estimate may request a live comparison. It never authorizes a repair by itself.
        internal bool OutsideClockWindow(bool num, byte[] reply, long start, long end)
        {
            if (baseline == null || start > end || !ValidState(reply, num ? 21 : 85) ||
                baseline.Epoch != Wire.U32(reply, 4) || (num ? baseline.NumProfile : baseline.KdProfile) != reply[16] ||
                baseline.Speed != reply[18] || baseline.Side != reply[20]) return false;
            var progress = new Progress();
            if (!progress.Measure(num ? baseline.Num : baseline.Kd,
                new Sample { Phase = Wire.U32(reply, 8), Start = start, End = end }, baseline.Speed)) return false;
            const int frameAllowance = 96;
            return progress.Phase < progress.MinExpected - frameAllowance ||
                progress.Phase > progress.MaxExpected + frameAllowance;
        }

        internal string Describe(byte[] kd, long kdStart, long kdEnd, byte[] num, long numStart, long numEnd)
        {
            Reading last = Read(kd, kdStart, kdEnd, num, numStart, numEnd);
            if (baseline == null || last == null || baseline.Epoch != last.Epoch ||
                baseline.KdProfile != last.KdProfile || baseline.NumProfile != last.NumProfile || baseline.Side != last.Side ||
                baseline.Speed != last.Speed) return null;

            var keyboard = new Progress();
            var numpad = new Progress();
            if (!keyboard.Measure(baseline.Kd, last.Kd, last.Speed) ||
                !numpad.Measure(baseline.Num, last.Num, last.Speed)) return null;

            long difference = keyboard.Phase - numpad.Phase;
            long minimum = difference - keyboard.MaxExpected + numpad.MinExpected;
            long maximum = difference - keyboard.MinExpected + numpad.MaxExpected;
            // GL reports the last rendered/ticked phase, without a device-side timestamp.
            return String.Format("Оценка при непрерывной подсветке и неизменной скорости, {0}/8 ед. фазы за мс по часам ПК. " +
                "{1}, {2}. Изменение опережения KD по ответам с учётом времени обмена {3} ед. фазы. " +
                "Возраст кадра неизвестен.",
                last.Speed, keyboard.Describe("KD"), numpad.Describe("NumPad"), Range(minimum, maximum));
        }

        private static string Range(long min, long max)
        {
            return min == max ? min.ToString() : String.Format("{0}…{1}", min, max);
        }

        private static bool ValidState(byte[] state, int slots)
        {
            return state != null && state.Length >= 23 && state[0] == 'G' && state[1] == 'L' &&
                state[2] == 3 && state[3] == 63 && Wire.U32(state, 4) != 0 && state[16] < 3 &&
                state[17] >= 1 && state[17] <= 5 && state[18] >= 1 && state[18] <= 6 && state[19] == 1 &&
                (state[20] == 1 || state[20] == 2) && state[21] == slots && (state[22] & 1) != 0;
        }

        private static Reading Read(byte[] kd, long kdStart, long kdEnd, byte[] num, long numStart, long numEnd)
        {
            if (kdStart < 0 || kdEnd < kdStart || numStart < kdEnd || numEnd < numStart ||
                !ValidState(kd, 85) || !ValidState(num, 21) || Wire.U32(kd, 4) != Wire.U32(num, 4) ||
                kd[18] != num[18] || kd[20] != num[20]) return null;
            return new Reading {
                Kd = new Sample { Phase = Wire.U32(kd, 8), Start = kdStart, End = kdEnd },
                Num = new Sample { Phase = Wire.U32(num, 8), Start = numStart, End = numEnd },
                Epoch = Wire.U32(kd, 4), KdProfile = kd[16], NumProfile = num[16], Side = kd[20], Speed = kd[18]
            };
        }
    }
}

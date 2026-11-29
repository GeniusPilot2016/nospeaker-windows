using System;
using System.Collections.Generic;

namespace nospeaker_windows
{
    public class SystemSpeakerUtility
    {
        private static PawnIOWrapper pawnIO;

        private const int MaxBatchCommands = 64;
        private const int MaxStallPerCmdUs = 50;
        private const int MaxStallPerBatchUs = 1000;

        private const long OP_PIT_MODE = 0x01;
        private const long OP_PIT_CH2_COUNT = 0x02;
        private const long OP_PPI_WRITE = 0x05;
        private const long OP_STALL = 0x07;

        private const int OpcodeShift = 56;

        // How fast the PWM "center" (idle duty) ramps up/down per sample in
        // sign-preserving mode. Prevents a hard step when sound starts/stops.
        private const double CenterSlewPerSample = 0.03;

        private static readonly long CmdSilence =
            PpiWrite(0x03, 0x00);

        private static readonly long CmdSpeakerHigh =
            PpiWrite(0x03, 0x02);

        private static readonly long CmdSpeakerLow =
            CmdSilence;

        public static volatile bool StopRequested;

        public SystemSpeakerUtility()
        {
            pawnIO = new PawnIOWrapper(Resources.PcSpeaker_module);
        }

        /// <summary>
        /// Plays unsigned 8-bit mono PCM through the PC speaker with loudness gain,
        /// hysteresis noise gating, optional pre-emphasis, 1-pole smoothing,
        /// and duty error diffusion.
        ///
        /// Timing, batching and silence behaviour are identical to the original:
        /// the speaker idles LOW when there is no signal, and there is exactly
        /// one PWM cycle per sample (no extra carrier).
        /// </summary>
        /// <param name="gain">Loudness gain (clipping is harsh above ~2).</param>
        /// <param name="smoothing">1-pole low-pass. Lower = brighter / clearer speech.</param>
        /// <param name="preEmphasis">
        /// Small treble boost to offset the speaker's weak highs. 0 = off.
        /// </param>
        /// <param name="preserveSign">
        /// false (default): original behaviour, duty follows |amplitude|.
        /// true: duty follows the signed waveform around a 50% center, which
        /// removes the rectification distortion. Try this if you want the
        /// biggest clarity gain; if you hear a whine on your hardware, set it
        /// back to false.
        /// </param>
        public static void PlayPCMSoundAsPWM(
            byte[] pcmData,
            int sampleRate,
            float gain = 1.5f,
            int gateCloseThreshold = 3,
            int gateOpenThreshold = 6,
            float smoothing = 0.1f,
            float preEmphasis = 0.2f,
            bool preserveSign = false,
            bool autoNormalize = true,
            bool softClip = true)
        {
            if (pawnIO == null)
                throw new InvalidOperationException(
                    "Create a SystemSpeakerUtility instance first.");

            if (pcmData == null || pcmData.Length == 0)
                return;

            if (sampleRate < 1000)
                throw new ArgumentOutOfRangeException(
                    nameof(sampleRate));

            if (gain <= 0f || float.IsNaN(gain) || float.IsInfinity(gain))
                throw new ArgumentOutOfRangeException(nameof(gain));

            if (gateCloseThreshold < 0 || gateCloseThreshold > 127)
                throw new ArgumentOutOfRangeException(nameof(gateCloseThreshold));

            if (gateOpenThreshold < gateCloseThreshold || gateOpenThreshold > 127)
                throw new ArgumentOutOfRangeException(nameof(gateOpenThreshold));

            if (smoothing < 0f || smoothing >= 1f || float.IsNaN(smoothing))
                throw new ArgumentOutOfRangeException(nameof(smoothing));

            if (preEmphasis < 0f || preEmphasis >= 1f || float.IsNaN(preEmphasis))
                throw new ArgumentOutOfRangeException(nameof(preEmphasis));

            StopRequested = false;

            // Fractional sample-period compensation.
            long periodRemainder = 0;

            // Filter, gate, and PWM duty error state.
            double filteredAmplitude = 0.0;
            double prevGated = 0.0;
            double dutyErrorUs = 0.0;
            double center = 0.0;
            bool gateOpen = false;

            // Pre-analysis (done before playback, so it cannot affect timing).
            // 1) DC offset: recordings are rarely centered exactly on 128. An
            //    offset makes the gate stick open and adds a constant bias.
            // 2) Normalization: quiet recordings are boosted (never attenuated,
            //    max 4x) so the gate/PWM resolution is used fully.
            double dcOffset = 128.0;
            double normGain = 1.0;
            {
                double sum = 0.0;
                foreach (byte b in pcmData)
                    sum += b;

                dcOffset = sum / pcmData.Length;

                if (autoNormalize)
                {
                    double peak = 0.0;
                    foreach (byte b in pcmData)
                    {
                        double a = Math.Abs(b - dcOffset);
                        if (a > peak)
                            peak = a;
                    }

                    if (peak > 1.0)
                        normGain = Math.Clamp(90.0 / peak, 1.0, 4.0);
                }
            }

            var batch = new List<long>(MaxBatchCommands);
            int batchStallUs = 0;

            bool speakerHigh = false;

            try
            {
                // Initialize speaker.
                Cmd("ioctl_batch", new long[]
                {
                    CmdSilence,
                    Make(OP_PIT_MODE, 0xB6),
                    Make(OP_PIT_CH2_COUNT, 0x0000),
                    CmdSilence
                }, 0);

                foreach (byte sample in pcmData)
                {
                    if (StopRequested)
                        break;

                    // Calculate exact average period using
                    // fractional error compensation.
                    long periodNumerator = 1_000_000L +
                                           periodRemainder;

                    int periodUs = (int)(
                        periodNumerator / sampleRate);

                    periodRemainder =
                        periodNumerator % sampleRate;

                    // Center on the measured DC offset (128 for ideal PCM).
                    double centered = sample - dcOffset;
                    double absRaw = Math.Abs(centered);

                    // Hysteresis noise gate prevents rapid chattering on noisy floors.
                    if (gateOpen)
                    {
                        if (absRaw <= gateCloseThreshold)
                            gateOpen = false;
                    }
                    else
                    {
                        if (absRaw >= gateOpenThreshold)
                            gateOpen = true;
                    }

                    double gatedAmplitude = gateOpen ? centered * normGain : 0.0;

                    // Pre-emphasis: first-order treble boost. Pure signal math,
                    // does not touch timing.
                    double emphasized =
                        gatedAmplitude - preEmphasis * prevGated;
                    prevGated = gatedAmplitude;

                    // 1-pole low-pass filter to reduce high-frequency hiss/grit.
                    filteredAmplitude =
                        smoothing * filteredAmplitude +
                        (1.0 - smoothing) * emphasized;

                    // Apply loudness gain and clamp to [-128, 127].
                    // Soft clipping rounds off peaks instead of chopping them,
                    // which sounds much less harsh when the signal is driven hard.
                    double driven = filteredAmplitude * gain;
                    if (softClip)
                        driven = 127.0 * Math.Tanh(driven / 127.0);

                    int amplitude = (int)Math.Round(driven);
                    amplitude = Math.Clamp(amplitude, -128, 127);

                    // ------------------------------------------------------
                    // Optional sign-preserving mode (off by default).
                    // Same one-cycle-per-sample timing, same low idle during
                    // silence; the duty just follows the signed waveform.
                    // ------------------------------------------------------
                    if (preserveSign)
                    {
                        bool active = gateOpen || amplitude != 0;
                        double target = active ? 0.5 : 0.0;
                        center += Math.Clamp(
                            target - center,
                            -CenterSlewPerSample,
                            CenterSlewPerSample);

                        if (center <= 0.0 && amplitude == 0)
                        {
                            dutyErrorUs = 0.0;

                            if (speakerHigh)
                            {
                                AddCommand(
                                    CmdSpeakerLow,
                                    batch,
                                    ref batchStallUs);

                                speakerHigh = false;
                            }

                            AddStall(
                                periodUs,
                                batch,
                                ref batchStallUs);

                            continue;
                        }

                        double duty = Math.Clamp(
                            center + amplitude / 256.0, 0.0, 1.0);

                        double idealUs = duty * periodUs + dutyErrorUs;
                        int signedHighUs = (int)Math.Round(idealUs);
                        signedHighUs = Math.Clamp(signedHighUs, 0, periodUs);

                        dutyErrorUs = idealUs - signedHighUs;

                        int signedLowUs = periodUs - signedHighUs;

                        if (signedHighUs > 0)
                        {
                            AddCommand(
                                CmdSpeakerHigh,
                                batch,
                                ref batchStallUs);

                            speakerHigh = true;

                            AddStall(
                                signedHighUs,
                                batch,
                                ref batchStallUs);
                        }

                        if (speakerHigh)
                        {
                            AddCommand(
                                CmdSpeakerLow,
                                batch,
                                ref batchStallUs);

                            speakerHigh = false;
                        }

                        AddStall(
                            signedLowUs,
                            batch,
                            ref batchStallUs);

                        continue;
                    }

                    // ----------------------------------------------------------
                    // Original behaviour below (unchanged).
                    // ----------------------------------------------------------

                    // Silence must not create a 50% duty tone.
                    if (amplitude == 0)
                    {
                        dutyErrorUs = 0.0;

                        if (speakerHigh)
                        {
                            AddCommand(
                                CmdSpeakerLow,
                                batch,
                                ref batchStallUs);

                            speakerHigh = false;
                        }

                        AddStall(
                            periodUs,
                            batch,
                            ref batchStallUs);

                        continue;
                    }

                    // Conventional PWM duty cycle with 1st-order duty error diffusion.
                    // Signed amplitude is retained in the choice of speaker state.
                    int magnitude = Math.Abs(amplitude);

                    double idealHighUs = (magnitude * (double)periodUs / 127.0) + dutyErrorUs;
                    int highUs = (int)Math.Round(idealHighUs);
                    highUs = Math.Clamp(highUs, 0, periodUs);

                    dutyErrorUs = idealHighUs - highUs;

                    int lowUs = periodUs - highUs;

                    // A short low-amplitude dead zone reduces
                    // switching caused by quantization noise.
                    // The threshold is deliberately small.
                    if (magnitude <= 1)
                    {
                        if (speakerHigh)
                        {
                            AddCommand(
                                CmdSpeakerLow,
                                batch,
                                ref batchStallUs);

                            speakerHigh = false;
                        }

                        AddStall(
                            periodUs,
                            batch,
                            ref batchStallUs);

                        continue;
                    }

                    // Keep negative and positive excursions
                    // distinguishable by alternating the
                    // active PWM polarity.
                    if (amplitude > 0)
                    {
                        AddCommand(
                            CmdSpeakerHigh,
                            batch,
                            ref batchStallUs);

                        speakerHigh = true;

                        AddStall(
                            highUs,
                            batch,
                            ref batchStallUs);

                        AddCommand(
                            CmdSpeakerLow,
                            batch,
                            ref batchStallUs);

                        speakerHigh = false;

                        AddStall(
                            lowUs,
                            batch,
                            ref batchStallUs);
                    }
                    else
                    {
                        AddCommand(
                            CmdSpeakerLow,
                            batch,
                            ref batchStallUs);

                        speakerHigh = false;

                        AddStall(
                            lowUs,
                            batch,
                            ref batchStallUs);

                        AddCommand(
                            CmdSpeakerHigh,
                            batch,
                            ref batchStallUs);

                        speakerHigh = true;

                        AddStall(
                            highUs,
                            batch,
                            ref batchStallUs);

                        AddCommand(
                            CmdSpeakerLow,
                            batch,
                            ref batchStallUs);

                        speakerHigh = false;
                    }
                }

                Flush(batch, ref batchStallUs);
            }
            finally
            {
                // Always silence speaker.
                Cmd("ioctl_batch", new long[]
                {
                    CmdSilence
                }, 0);
            }
        }

        private static void AddCommand(
            long command,
            List<long> batch,
            ref int batchStallUs)
        {
            if (batch.Count >= MaxBatchCommands)
                Flush(batch, ref batchStallUs);

            batch.Add(command);
        }

        private static void AddStall(
            int duration,
            List<long> batch,
            ref int batchStallUs)
        {
            while (duration > 0)
            {
                int chunk = Math.Min(
                    duration,
                    MaxStallPerCmdUs);

                if (batch.Count >= MaxBatchCommands ||
                    batchStallUs + chunk >
                        MaxStallPerBatchUs)
                {
                    Flush(batch, ref batchStallUs);
                }

                batch.Add(Make(OP_STALL, chunk));

                batchStallUs += chunk;
                duration -= chunk;
            }
        }

        private static void Flush(
            List<long> batch,
            ref int batchStallUs)
        {
            if (batch.Count == 0)
                return;

            Cmd(
                "ioctl_batch",
                batch.ToArray(),
                0);

            batch.Clear();
            batchStallUs = 0;
        }

        private static long Make(
            long opcode,
            long payload)
        {
            return (opcode << OpcodeShift) |
                   (payload & 0x00FFFFFFFFFFFFFF);
        }

        private static long PpiWrite(
            int mask,
            int value)
        {
            return Make(
                OP_PPI_WRITE,
                ((long)(mask & 0xFF) << 8) |
                (long)(value & 0xFF));
        }

        private static void Cmd(
            string command,
            long[] inArray,
            int outLength)
        {
            pawnIO.Execute(
                command,
                inArray,
                outLength);
        }
    }
}
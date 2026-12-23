using System;

namespace SF2MusicCooker
{
    public sealed class DACPeriod
    {
        public readonly int ClockRate;
        public readonly int MinimalCycles;
        public readonly int AdditionalCycles;
        public readonly int VanillaCycles;

        /// <summary>
        /// Get sample rate from 'period'.
        /// </summary>
        public int ComputeRate(int period)
        {
            if (ClockRate == 0) return LegacyComputeRate(period);

            // Typical values:
            // CR = 3579545
            // MC = 99
            // AC = 13
            return ClockRate / (MinimalCycles + AdditionalCycles * (period - 1));
        }

        /// <summary>
        /// Given a sample 'rate', compute the optimal period to play the sample at.
        /// </summary>
        public int ComputePeriod(int rate)
        {
            int[] periods = new int[255];
            for (int i = 0; i < periods.Length; i++) periods[i] = i + 1;
            return Tools.SelectMin(periods, period => Math.Abs(ComputeRate(period) - rate));
        }

        /// <summary>
        /// Adjust the period from a vanilla PCM sample so it works with the hacked sound driver.
        /// </summary>
        public int TranslateVanillaPeriod(int vanillaPeriod)
        {
            if (VanillaCycles == 0) return ComputePeriod(LegacyComputeRate(vanillaPeriod));

            int rate = ClockRate / (VanillaCycles + AdditionalCycles * (vanillaPeriod - 1));
            return ComputePeriod(rate);
        }

        public DACPeriod(int clockRate, int minimalCycles, int additionalCycles, int vanillaCycles)
        {
            if (clockRate <= 0 || minimalCycles <= 0 || additionalCycles <= 0) return;

            ClockRate = clockRate;
            MinimalCycles = minimalCycles;
            AdditionalCycles = additionalCycles;
            VanillaCycles = vanillaCycles;
        }

        private static int LegacyComputeRate(int period)
        {
            // Borrowed from Wiz code, some notable values => 1: 13250, 20: 7000, 40: 4600, 80: 2800
            return (int)(3012000 * Math.Pow(period + 32.07, -1.573) + 1005) / 50 * 50;
        }
    }
}

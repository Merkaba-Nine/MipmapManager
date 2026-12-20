using System;

namespace MipmapManager
{
    /// <summary>
    /// Frame time tracking with no per-frame allocations.
    /// - A ring of recent frames for the overlay's FPS and 1% low.
    /// - A short window that becomes one graph sample (average FPS and worst frame).
    /// - A histogram for whole-raid stats, so a 40 minute raid costs the same as a 1 minute one.
    /// </summary>
    internal sealed class FrameStats
    {
        private const int RingSize = 1024;
        private readonly float[] _ring = new float[RingSize];
        private readonly float[] _sorted = new float[RingSize];
        private int _ringIndex;
        private int _ringCount;

        private float _windowSum;
        private int _windowCount;
        private float _windowWorst;

        // Raid histogram: 0.1 ms bins up to 250 ms, last bin catches everything slower.
        private const float BinMs = 0.1f;
        private const int BinCount = 2500;
        private readonly int[] _raidBins = new int[BinCount];
        public long RaidFrames { get; private set; }
        public double RaidSeconds { get; private set; }

        public float RollingAvgMs { get; private set; } = 16.7f;

        public void Add(float dt)
        {
            _ring[_ringIndex] = dt;
            _ringIndex = (_ringIndex + 1) % RingSize;
            if (_ringCount < RingSize) _ringCount++;

            _windowSum += dt;
            _windowCount++;
            if (dt > _windowWorst) _windowWorst = dt;

            // Cheap exponential average used by the stutter logger.
            RollingAvgMs += (dt * 1000f - RollingAvgMs) * 0.05f;
        }

        public void AddRaid(float dt)
        {
            int bin = (int)(dt * 1000f / BinMs);
            if (bin >= BinCount) bin = BinCount - 1;
            _raidBins[bin]++;
            RaidFrames++;
            RaidSeconds += dt;
        }

        public void ResetRaid()
        {
            Array.Clear(_raidBins, 0, BinCount);
            RaidFrames = 0;
            RaidSeconds = 0;
        }

        /// <summary>Average FPS, frame time and 1% low over the recent ring.</summary>
        public void ComputeRecent(out float avgFps, out float avgMs, out float onePercentLowFps)
        {
            avgFps = avgMs = onePercentLowFps = 0f;
            int n = _ringCount;
            if (n == 0) return;

            float sum = 0f;
            for (int i = 0; i < n; i++)
            {
                sum += _ring[i];
                _sorted[i] = _ring[i];
            }
            avgMs = sum / n * 1000f;
            avgFps = sum > 0f ? n / sum : 0f;

            Array.Sort(_sorted, 0, n);
            int idx = (int)(n * 0.99f);
            if (idx > n - 1) idx = n - 1;
            float worst = _sorted[idx];
            onePercentLowFps = worst > 0f ? 1f / worst : 0f;
        }

        /// <summary>Ends the current graph window. Returns false if no frames landed in it.</summary>
        public bool TakeWindow(out float avgFps, out float worstFps)
        {
            avgFps = worstFps = 0f;
            if (_windowCount == 0 || _windowSum <= 0f) return false;
            avgFps = _windowCount / _windowSum;
            worstFps = _windowWorst > 0f ? 1f / _windowWorst : avgFps;
            _windowSum = 0f;
            _windowCount = 0;
            _windowWorst = 0f;
            return true;
        }

        public float RaidAvgFps => RaidSeconds > 0 ? (float)(RaidFrames / RaidSeconds) : 0f;

        /// <summary>99th percentile frame time across the raid, as FPS.</summary>
        public float RaidOnePercentLowFps()
        {
            if (RaidFrames == 0) return 0f;
            long threshold = Math.Max(1, RaidFrames / 100);
            long seen = 0;
            for (int b = BinCount - 1; b >= 0; b--)
            {
                seen += _raidBins[b];
                if (seen >= threshold)
                {
                    float ms = (b + 0.5f) * BinMs;
                    return ms > 0f ? 1000f / ms : 0f;
                }
            }
            return 0f;
        }
    }
}

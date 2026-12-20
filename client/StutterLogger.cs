using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace MipmapManager
{
    /// <summary>
    /// Optional debug logger. Writes one CSV line per frame spike to BepInEx\MipmapManager_stutters.csv.
    /// Lines are buffered in memory and written to disk every few seconds, never inside the spike frame.
    /// </summary>
    internal sealed class StutterLogger : IDisposable
    {
        private readonly string _path;
        private readonly StringBuilder _pending = new StringBuilder(4096);
        private bool _headerWritten;
        private int _lastGcCount = -1;

        public int Count { get; private set; }
        public string FilePath => _path;

        public StutterLogger(string path)
        {
            _path = path;
        }

        public void Record(string map, float frameMs, float avgMs, float sysVram, float gameVram,
                           float texMb, float budgetMb, int pendingLoads)
        {
            int gc = GC.CollectionCount(0);
            bool gcHappened = _lastGcCount >= 0 && gc != _lastGcCount;
            _lastGcCount = gc;

            if (!_headerWritten && !File.Exists(_path))
            {
                _pending.Append("time,map,frame_ms,avg_ms,system_vram_mb,tarkov_vram_mb,textures_mb,budget_mb,pending_texture_loads,gc_during_frame\n");
            }
            _headerWritten = true;

            var c = CultureInfo.InvariantCulture;
            _pending.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", c)).Append(',')
                    .Append(string.IsNullOrEmpty(map) ? "menu" : map).Append(',')
                    .Append(frameMs.ToString("F1", c)).Append(',')
                    .Append(avgMs.ToString("F1", c)).Append(',')
                    .Append(sysVram.ToString("F0", c)).Append(',')
                    .Append(gameVram.ToString("F0", c)).Append(',')
                    .Append(texMb.ToString("F0", c)).Append(',')
                    .Append(budgetMb.ToString("F0", c)).Append(',')
                    .Append(pendingLoads).Append(',')
                    .Append(gcHappened ? "yes" : "no").Append('\n');
            Count++;
        }

        /// <summary>Keeps the GC counter current so a spike only reports a GC that happened in that frame.</summary>
        public void TrackGc() => _lastGcCount = GC.CollectionCount(0);

        public void Flush()
        {
            if (_pending.Length == 0) return;
            try
            {
                File.AppendAllText(_path, _pending.ToString());
            }
            catch
            {
                // Disk errors must never break the game; drop the batch.
            }
            _pending.Length = 0;
        }

        public void Dispose() => Flush();
    }
}

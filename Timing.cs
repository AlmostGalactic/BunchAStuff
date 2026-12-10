using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace BunchAStuff
{
    /// <summary>
    /// How long each part of the mod takes a frame: the total and the worst single frame, for the self-test's
    /// performance report. Costs a stopwatch read per part per frame.
    /// </summary>
    internal static class Timing
    {
        private static readonly Dictionary<string, (double Total, double Worst)> Parts = new();
        private static readonly Stopwatch Watch = new();

        internal static void Run(string part, Action update)
        {
            Watch.Restart();
            update();
            double ms = Watch.Elapsed.TotalMilliseconds;
            Parts.TryGetValue(part, out var was);
            Parts[part] = (was.Total + ms, Math.Max(was.Worst, ms));
        }

        /// <summary>"Fights 0.12 ms a frame (worst 9.3), ..." over the frames since the last <see cref="Clear"/>, busiest first.</summary>
        internal static string Report(int frames)
            => string.Join(", ", Parts.OrderByDescending(p => p.Value.Worst)
                .Select(p => $"{p.Key} {p.Value.Total / Math.Max(1, frames):0.00} ms (worst {p.Value.Worst:0.0})"));

        internal static void Clear() => Parts.Clear();
    }
}

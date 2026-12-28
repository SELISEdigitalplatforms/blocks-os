using System;
using System.Collections.Generic;
using System.Linq;

namespace Blocks.Lmt.Utilities
{
    /// <summary>
    /// The names one log level is stored under. .NET services write Serilog's names
    /// (<c>Information</c>, <c>Error</c>) and Python services write the logging module's
    /// (<c>INFO</c>, <c>ERROR</c>), so a level filter has to match both.
    /// </summary>
    public static class LogLevelNames
    {
        private static readonly string[][] _groups =
        [
            ["Debug", "DEBUG"],
            ["Information", "INFO"],
            ["Warning", "WARNING", "WARN"],
            ["Error", "ERROR"],
            ["Fatal", "FATAL", "CRITICAL"],
        ];

        /// <summary>
        /// Every stored name for the level <paramref name="level"/> names, in any casing. A level
        /// outside the known groups matches only itself.
        /// </summary>
        public static IReadOnlyList<string> Matching(string level)
        {
            var name = level.Trim();
            return _groups.FirstOrDefault(group => group.Contains(name, StringComparer.OrdinalIgnoreCase)) ?? [name];
        }
    }
}

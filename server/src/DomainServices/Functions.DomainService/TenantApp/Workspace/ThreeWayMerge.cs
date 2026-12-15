namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>The result of a text merge: the merged text, with conflict markers where both sides changed the same lines.</summary>
    public sealed record TextMergeResult(string Text, bool HasConflicts);

    /// <summary>
    /// Line-based 3-way merge (diff3). Where only one side changed a region, that side wins; where both made the
    /// same change, it is taken once; otherwise the region becomes:
    /// <code>
    /// &lt;&lt;&lt;&lt;&lt;&lt;&lt; yours
    /// ...
    /// ||||||| base
    /// ...
    /// =======
    /// ...
    /// &gt;&gt;&gt;&gt;&gt;&gt;&gt; theirs
    /// </code>
    /// </summary>
    public static class ThreeWayMerge
    {
        public const string YoursMarker = "<<<<<<< yours";
        public const string BaseMarker = "||||||| base";
        public const string SplitMarker = "=======";
        public const string TheirsMarker = ">>>>>>> theirs";

        public static TextMergeResult Merge(string? baseText, string? yours, string? theirs)
        {
            var b = LineDiff.Lines(baseText ?? string.Empty);
            var y = LineDiff.Lines(yours ?? string.Empty);
            var t = LineDiff.Lines(theirs ?? string.Empty);
            var toYours = MapOf(b.Length, LineDiff.Matches(b, y));
            var toTheirs = MapOf(b.Length, LineDiff.Matches(b, t));

            var output = new List<string>();
            var conflicts = false;
            int i = 0, j = 0, k = 0;
            while (true)
            {
                while (i < b.Length && toYours[i] == j && toTheirs[i] == k)
                {
                    output.Add(b[i]);
                    i++;
                    j++;
                    k++;
                }
                if (i >= b.Length && j >= y.Length && k >= t.Length) break;

                var next = i;
                while (next < b.Length && (toYours[next] < 0 || toTheirs[next] < 0)) next++;
                var nextYours = next < b.Length ? toYours[next] : y.Length;
                var nextTheirs = next < b.Length ? toTheirs[next] : t.Length;

                conflicts |= AddRegion(output, b[i..next], y[j..nextYours], t[k..nextTheirs]);
                i = next;
                j = nextYours;
                k = nextTheirs;
            }
            return new TextMergeResult(string.Join('\n', output), conflicts);
        }

        /// <summary>True when a text still holds a conflict block.</summary>
        public static bool HasMarkers(string text)
            => LineDiff.Lines(text).Any(line => line.TrimEnd('\r') is YoursMarker || line.TrimEnd('\r') is TheirsMarker);

        /// <summary>Adds one changed region; true when it is a conflict.</summary>
        private static bool AddRegion(List<string> output, string[] baseLines, string[] yourLines, string[] theirLines)
        {
            if (Same(yourLines, baseLines))
            {
                output.AddRange(theirLines);
                return false;
            }
            if (Same(theirLines, baseLines) || Same(yourLines, theirLines))
            {
                output.AddRange(yourLines);
                return false;
            }
            output.Add(YoursMarker);
            output.AddRange(yourLines);
            output.Add(BaseMarker);
            output.AddRange(baseLines);
            output.Add(SplitMarker);
            output.AddRange(theirLines);
            output.Add(TheirsMarker);
            return true;
        }

        private static int[] MapOf(int length, List<(int A, int B)> matches)
        {
            var map = Enumerable.Repeat(-1, length).ToArray();
            foreach (var (a, b) in matches) map[a] = b;
            return map;
        }

        private static bool Same(string[] left, string[] right) => left.AsSpan().SequenceEqual(right);
    }
}

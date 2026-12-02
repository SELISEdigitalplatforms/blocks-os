namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// Line matching between two texts (Myers' O(ND) diff after trimming the common start and end). Above
    /// <see cref="MaxEdits"/> edits in the middle part, that part counts as fully changed (no matches): a merge then
    /// shows it as one conflict instead of spending unbounded time and memory.
    /// </summary>
    public static class LineDiff
    {
        public const int MaxEdits = 1000;

        /// <summary>Splits on '\n' keeping '\r'; joining the parts with '\n' gives the text back exactly.</summary>
        public static string[] Lines(string text) => (text ?? string.Empty).Split('\n');

        /// <summary>Matched line pairs (index in <paramref name="a"/>, index in <paramref name="b"/>), both increasing.</summary>
        public static List<(int A, int B)> Matches(IReadOnlyList<string> a, IReadOnlyList<string> b)
        {
            ArgumentNullException.ThrowIfNull(a);
            ArgumentNullException.ThrowIfNull(b);
            var result = new List<(int A, int B)>();
            var start = 0;
            while (start < a.Count && start < b.Count && string.Equals(a[start], b[start], StringComparison.Ordinal))
            {
                result.Add((start, start));
                start++;
            }

            int endA = a.Count, endB = b.Count;
            var suffix = new List<(int A, int B)>();
            while (endA > start && endB > start && string.Equals(a[endA - 1], b[endB - 1], StringComparison.Ordinal))
            {
                endA--;
                endB--;
                suffix.Add((endA, endB));
            }

            result.AddRange(Middle(a, b, start, endA - start, start, endB - start));
            suffix.Reverse();
            result.AddRange(suffix);
            return result;
        }

        private static List<(int A, int B)> Middle(IReadOnlyList<string> a, IReadOnlyList<string> b, int a0, int n, int b0, int m)
        {
            if (n == 0 || m == 0) return [];
            var limit = Math.Min(n + m, MaxEdits);
            var offset = limit + 1;
            var v = new int[(2 * limit) + 3];
            var trace = new List<int[]>();
            for (var d = 0; d <= limit; d++)
            {
                trace.Add((int[])v.Clone());
                for (var k = -d; k <= d; k += 2)
                {
                    var x = Snake(a, b, (a0, n, b0, m), StartX(v, k, d, offset), k);
                    v[k + offset] = x;
                    if (x >= n && x - k >= m) return Backtrack(trace, offset, n, m, a0, b0);
                }
            }
            return [];
        }

        /// <summary>Where diagonal k starts at step d: one down from k+1 or one right from k-1, whichever reached further.</summary>
        private static int StartX(int[] v, int k, int d, int offset)
            => FromAbove(v, k, d, offset) ? v[k + 1 + offset] : v[k - 1 + offset] + 1;

        private static bool FromAbove(int[] v, int k, int d, int offset)
            => k == -d || (k != d && v[k - 1 + offset] < v[k + 1 + offset]);

        /// <summary>Follows equal lines along diagonal k from x; returns the x where they stop matching.</summary>
        private static int Snake(IReadOnlyList<string> a, IReadOnlyList<string> b, (int A0, int N, int B0, int M) range, int x, int k)
        {
            var (a0, n, b0, m) = range;
            var y = x - k;
            while (x < n && y < m && string.Equals(a[a0 + x], b[b0 + y], StringComparison.Ordinal))
            {
                x++;
                y++;
            }
            return x;
        }

        private static List<(int A, int B)> Backtrack(List<int[]> trace, int offset, int n, int m, int a0, int b0)
        {
            var matches = new List<(int A, int B)>();
            int x = n, y = m;
            for (var d = trace.Count - 1; d >= 0; d--)
            {
                var v = trace[d];
                var k = x - y;
                var previousK = FromAbove(v, k, d, offset) ? k + 1 : k - 1;
                var previousX = v[previousK + offset];
                var previousY = previousX - previousK;
                while (x > previousX && y > previousY)
                {
                    matches.Add((a0 + x - 1, b0 + y - 1));
                    x--;
                    y--;
                }
                if (d > 0)
                {
                    x = previousX;
                    y = previousY;
                }
            }
            matches.Reverse();
            return matches;
        }
    }
}

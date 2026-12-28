namespace PF.Services
{
    /// <summary>配置里的「实现类」找不到工厂时，给出最接近的名称和全部可用名称。</summary>
    internal static class FactoryKeyHint
    {
        /// <summary>生成提示文字，如：是否要填 'MvCodeReaderBarcodeScan'？可用的实现类：……</summary>
        public static string Describe(string? key, IEnumerable<string> available)
        {
            var keys = available.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            var closest = FindClosest(key, keys);
            return (closest == null ? string.Empty : $"是否要填 '{closest}'？")
                   + $"可用的实现类：{(keys.Count == 0 ? "（无）" : string.Join("、", keys))}";
        }

        /// <summary>找最接近的名称；差得太远时返回 null，不乱猜。</summary>
        private static string? FindClosest(string? key, List<string> keys)
        {
            var input = Normalize(key);
            if (input.Length == 0) return null;

            // 只差大小写、空格、下划线的排最前，其次一方包含另一方，最后按编辑距离
            var best = keys
                .Select(k => (Key: k, Score: Score(input, Normalize(k))))
                .OrderBy(x => x.Score)
                .FirstOrDefault();
            return best.Key != null && best.Score <= Math.Max(2, input.Length / 3) ? best.Key : null;
        }

        private static int Score(string a, string b)
        {
            if (a == b) return 0;
            if (a.Length >= 4 && b.Length >= 4 && (a.Contains(b) || b.Contains(a))) return 1;
            return EditDistance(a, b);
        }

        private static string Normalize(string? s)
            => new string((s ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        private static int EditDistance(string a, string b)
        {
            var prev = Enumerable.Range(0, b.Length + 1).ToArray();
            for (int i = 1; i <= a.Length; i++)
            {
                var cur = new int[b.Length + 1];
                cur[0] = i;
                for (int j = 1; j <= b.Length; j++)
                    cur[j] = Math.Min(Math.Min(cur[j - 1], prev[j]) + 1, prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = cur;
            }
            return prev[b.Length];
        }
    }
}

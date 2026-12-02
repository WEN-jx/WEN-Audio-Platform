namespace WEN.Audio.Discovery;

/// <summary>
/// 文件系统遍历助手。所有扫描器共用，保证三条共同纪律：
/// 1. 深度有上限——不为了找插件把整块盘遍历一遍；
/// 2. 单个目录条目有上限——异常目录不会拖死扫描；
/// 3. 异常转成错误文本，不抛出——一个目录没权限不该让整轮扫描失败。
/// </summary>
internal static class FsScan
{
    public static bool DirectoryExists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static long? SizeOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>按扩展名在限定深度内找文件。</summary>
    public static IEnumerable<string> Files(string root, string pattern, int maxDepth, int limit, List<string> errors)
    {
        var results = new List<string>();
        var pending = new Queue<(string Path, int Depth)>();
        pending.Enqueue((root, 0));

        while (pending.Count > 0 && results.Count < limit)
        {
            var (current, depth) = pending.Dequeue();

            try
            {
                results.AddRange(Directory.EnumerateFiles(current, pattern, SearchOption.TopDirectoryOnly));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add($"{current}: {ex.GetType().Name}: {ex.Message}");
                continue;
            }

            if (depth >= maxDepth)
            {
                continue;
            }

            try
            {
                foreach (var child in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
                {
                    pending.Enqueue((child, depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add($"{current}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        return results.Take(limit);
    }

    /// <summary>按目录名模式在限定深度内找目录。</summary>
    public static IEnumerable<string> Directories(string root, string pattern, int maxDepth, int limit, List<string> errors)
    {
        var results = new List<string>();
        var pending = new Queue<(string Path, int Depth)>();
        pending.Enqueue((root, 0));

        while (pending.Count > 0 && results.Count < limit)
        {
            var (current, depth) = pending.Dequeue();

            List<string> children;
            try
            {
                children = Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add($"{current}: {ex.GetType().Name}: {ex.Message}");
                continue;
            }

            foreach (var child in children)
            {
                if (Matches(Path.GetFileName(child), pattern))
                {
                    results.Add(child);
                }

                if (depth < maxDepth)
                {
                    pending.Enqueue((child, depth + 1));
                }
            }
        }

        return results.Take(limit);
    }

    /// <summary>极简通配（只支持前后 *），避免为几个模式引入正则。</summary>
    private static bool Matches(string name, string pattern)
    {
        if (pattern == "*")
        {
            return true;
        }

        var prefix = pattern.StartsWith('*') ? pattern[1..] : null;
        if (prefix is null)
        {
            return name.Equals(pattern, StringComparison.OrdinalIgnoreCase);
        }

        if (prefix.EndsWith('*'))
        {
            var core = prefix[..^1];
            return name.Contains(core, StringComparison.OrdinalIgnoreCase);
        }

        return name.EndsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

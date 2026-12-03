using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace WEN.Audio.Discovery;

/// <summary>注册表根键。</summary>
public enum RegistryHiveKind
{
    LocalMachine = 0,
    CurrentUser = 1,
    ClassesRoot = 2,
}

/// <summary>注册表视图：32 位软件与 64 位软件在不同视图下，必须都查。</summary>
public enum RegistryViewKind
{
    Default = 0,
    Registry64 = 1,
    Registry32 = 2,
}

/// <summary>
/// 极简注册表只读封装（advapi32 P/Invoke）。
///
/// 为什么不用 Microsoft.Win32.Registry：那需要额外 NuGet 包，
/// 而本项目在离线环境下构建；P/Invoke 只依赖系统 DLL，行为也更可控
/// （能明确区分 32/64 视图，不会因为进程位数默默查错地方）。
///
/// 只读：不提供任何写入入口，发现过程绝不改变系统状态。
/// </summary>
public static class NativeRegistry
{
    private const int ErrorSuccess = 0;
    private const int ErrorNoMoreItems = 259;

    private const uint KeyRead = 0x20019;
    private const uint Wow64_64 = 0x0100;
    private const uint Wow64_32 = 0x0200;

    private static readonly IntPtr Hklm = new(unchecked((int)0x80000002));
    private static readonly IntPtr Hkcu = new(unchecked((int)0x80000001));
    private static readonly IntPtr Hkcr = new(unchecked((int)0x80000000));

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegOpenKeyExW(IntPtr hKey, string lpSubKey, uint ulOptions, uint samDesired, out IntPtr phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegEnumKeyExW(
        IntPtr hKey, uint dwIndex, StringBuilder lpName, ref uint lpcchName,
        IntPtr lpReserved, IntPtr lpClass, IntPtr lpcchClass, IntPtr lpftLastWriteTime);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegEnumValueW(
        IntPtr hKey, uint dwIndex, StringBuilder lpValueName, ref uint lpcchValueName,
        IntPtr lpReserved, out uint lpType, byte[]? lpData, ref uint lpcbData);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegCloseKey(IntPtr hKey);

    private static IntPtr Hive(RegistryHiveKind hive) => hive switch
    {
        RegistryHiveKind.LocalMachine => Hklm,
        RegistryHiveKind.CurrentUser => Hkcu,
        RegistryHiveKind.ClassesRoot => Hkcr,
        _ => throw new ArgumentOutOfRangeException(nameof(hive)),
    };

    private static uint Sam(RegistryViewKind view) => view switch
    {
        RegistryViewKind.Registry64 => KeyRead | Wow64_64,
        RegistryViewKind.Registry32 => KeyRead | Wow64_32,
        _ => KeyRead,
    };

    private static IntPtr Open(RegistryHiveKind hive, string subKey, RegistryViewKind view)
    {
        var result = RegOpenKeyExW(Hive(hive), subKey, 0, Sam(view), out var handle);
        return result == ErrorSuccess ? handle : IntPtr.Zero;
    }

    /// <summary>枚举子键名；键不存在返回空集合（不是错误：这台机器可能根本没装）。</summary>
    public static IReadOnlyList<string> EnumSubKeys(
        RegistryHiveKind hive, string subKey, RegistryViewKind view = RegistryViewKind.Default)
    {
        var handle = Open(hive, subKey, view);
        if (handle == IntPtr.Zero)
        {
            return [];
        }

        var names = new List<string>();
        try
        {
            var name = new StringBuilder(512);
            for (uint index = 0; ; index++)
            {
                var length = (uint)name.Capacity;
                var result = RegEnumKeyExW(handle, index, name, ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (result == ErrorNoMoreItems)
                {
                    break;
                }

                if (result != ErrorSuccess)
                {
                    // 枚举中断：已拿到的部分仍然有效，交给调用方按"不完整"处理。
                    break;
                }

                names.Add(name.ToString());
                name.Clear();
                if (names.Count > 8192)
                {
                    break; // 防御：异常注册表结构不应拖死扫描
                }
            }
        }
        finally
        {
            RegCloseKey(handle);
        }

        return names;
    }

    /// <summary>读取一个字符串值；不存在或类型不符返回 null。</summary>
    public static string? ReadString(
        RegistryHiveKind hive, string subKey, string valueName, RegistryViewKind view = RegistryViewKind.Default)
    {
        var values = ReadValues(hive, subKey, view);
        return values.TryGetValue(valueName, out var value) ? value as string : null;
    }

    public static int? ReadInt(
        RegistryHiveKind hive, string subKey, string valueName, RegistryViewKind view = RegistryViewKind.Default)
    {
        var values = ReadValues(hive, subKey, view);
        return values.TryGetValue(valueName, out var value) ? value as int? : null;
    }

    /// <summary>读取某个键下的全部值（类型解码为 string / int / long / string[] / byte[]）。</summary>
    public static IReadOnlyDictionary<string, object?> ReadValues(
        RegistryHiveKind hive, string subKey, RegistryViewKind view = RegistryViewKind.Default)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var handle = Open(hive, subKey, view);
        if (handle == IntPtr.Zero)
        {
            return result;
        }

        try
        {
            var name = new StringBuilder(512);
            for (uint index = 0; ; index++)
            {
                var nameLength = (uint)name.Capacity;
                uint type = 0;
                uint size = 0;

                var probe = RegEnumValueW(handle, index, name, ref nameLength, IntPtr.Zero, out type, null, ref size);
                if (probe == ErrorNoMoreItems)
                {
                    break;
                }

                if (probe != ErrorSuccess && probe != 234 /* ERROR_MORE_DATA */)
                {
                    break;
                }

                byte[]? buffer = null;
                if (size > 0)
                {
                    buffer = new byte[size];

                    // 关键：必须把名称缓冲区长度重置回容量。
                    // 探针调用会把 nameLength 改成"实际名称长度"，若原样传回去，
                    // 缓冲区刚好没有空字符的位置，第二次调用会返回 ERROR_MORE_DATA(234)，
                    // 值全部读成 null —— 表现为"注册表能打开但一个值都读不到"。
                    nameLength = (uint)name.Capacity;

                    var dataLength = size;
                    var read = RegEnumValueW(handle, index, name, ref nameLength, IntPtr.Zero, out type, buffer, ref dataLength);
                    if (read != ErrorSuccess)
                    {
                        buffer = null;
                    }
                    else if (dataLength < size)
                    {
                        Array.Resize(ref buffer, (int)dataLength);
                    }
                }

                result[name.ToString()] = Decode(type, buffer);
                name.Clear();
                if (result.Count > 4096)
                {
                    break;
                }
            }
        }
        finally
        {
            RegCloseKey(handle);
        }

        return result;
    }

    private static object? Decode(uint type, byte[]? data)
    {
        if (data is null || data.Length == 0)
        {
            return type == 4 /* REG_DWORD */ ? 0 : null;
        }

        switch (type)
        {
            case 1: // REG_SZ
            case 2: // REG_EXPAND_SZ
                return Encoding.Unicode.GetString(data).TrimEnd('\0');
            case 4: // REG_DWORD
                return data.Length >= 4 ? BitConverter.ToInt32(data, 0) : (object?)null;
            case 11: // REG_QWORD
                return data.Length >= 8 ? BitConverter.ToInt64(data, 0) : (object?)null;
            case 7: // REG_MULTI_SZ
                return Encoding.Unicode.GetString(data)
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            default:
                return data;
        }
    }

    /// <summary>键是否存在（用于区分"没装"和"装了但读不出"）。</summary>
    public static bool KeyExists(
        RegistryHiveKind hive, string subKey, RegistryViewKind view = RegistryViewKind.Default)
    {
        var handle = Open(hive, subKey, view);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        RegCloseKey(handle);
        return true;
    }

    /// <summary>
    /// 某个键下所有子键的最新写入时间（FILETIME ticks），以及子键数量。
    ///
    /// 用途：注册表没有"目录大小"，但每个键有自己的 LastWriteTime。
    /// 装软件、卸软件、升级版本都会改写对应子键，所以"子键数 + 最新写入时间"
    /// 是一个既便宜又不会漏掉就地升级的信号——比只数子键数强得多。
    /// </summary>
    public static (int SubKeyCount, long MaxWriteTicks) SubKeyActivity(
        RegistryHiveKind hive, string subKey, RegistryViewKind view = RegistryViewKind.Default)
    {
        var handle = Open(hive, subKey, view);
        if (handle == IntPtr.Zero)
        {
            return (0, 0);
        }

        var count = 0;
        long latest = 0;
        var timeBuffer = Marshal.AllocHGlobal(8);

        try
        {
            var name = new StringBuilder(512);
            for (uint index = 0; ; index++)
            {
                var length = (uint)name.Capacity;
                var result = RegEnumKeyExW(
                    handle, index, name, ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, timeBuffer);

                if (result == ErrorNoMoreItems || result != ErrorSuccess)
                {
                    break;
                }

                count++;
                var stamp = Marshal.ReadInt64(timeBuffer);
                if (stamp > latest)
                {
                    latest = stamp;
                }

                name.Clear();
                if (count > 8192)
                {
                    break;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(timeBuffer);
            RegCloseKey(handle);
        }

        return (count, latest);
    }

    /// <summary>把 Win32 错误码转成人类可读文本（诊断用）。</summary>
    public static string Describe(int errorCode) => new Win32Exception(errorCode).Message;
}

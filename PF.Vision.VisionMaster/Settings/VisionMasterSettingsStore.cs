using System.Text.Encodings.Web;
using System.Text.Json;
using PF.Core.Constants;
using PF.Core.Interfaces.Logging;
using PF.Infrastructure.Persistence;

namespace PF.Vision.VisionMaster.Settings;

/// <summary>
/// VisionMaster 配置文件读写：<c>{ConstGlobalParam.ConfigPath}\VisionMaster\VisionMasterSettings.json</c>，原子写入。
/// <para>不放进参数数据库：系统参数表会在启动时清理"不在项目默认参数集里"的行，每个项目都得记得把它写进默认集，否则保存后重启就丢；
/// 按 pf-params 的约定，这类模块自有配置用 JSON 文件 + AtomicFile。</para>
/// </summary>
public static class VisionMasterSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // 中文原样写出，现场直接打开文件能看懂
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>配置文件完整路径（属性：必须在 ConstGlobalParam.Initialize 之后求值）。</summary>
    public static string FilePath => Path.Combine(ConstGlobalParam.ConfigPath, "VisionMaster", "VisionMasterSettings.json");

    /// <summary>方案相对路径的基准目录：<c>{配置目录}\Vision\VisionMaster\</c>。</summary>
    public static string SolutionDirectory => Path.Combine(ConstGlobalParam.VisionPath, "VisionMaster");

    /// <summary>
    /// 读取配置。文件不存在时用 <paramref name="defaults"/>（为 null 则为空配置）并写出一份，方便现场照着改；
    /// 文件损坏时先备份坏文件再按默认值继续，不覆盖坏文件以外的东西。
    /// </summary>
    public static VisionMasterSettings Load(ILogService? logger, Func<VisionMasterSettings>? defaults = null)
    {
        var path = FilePath;
        if (!File.Exists(path))
        {
            var created = defaults?.Invoke() ?? new VisionMasterSettings();
            try
            {
                Save(created);
                logger?.Info($"[VisionMaster] 未找到配置文件，已按默认值创建：{path}", LogCategories.Vision);
            }
            catch (Exception ex)
            {
                logger?.Warn($"[VisionMaster] 写出默认配置失败：{ex.Message}", LogCategories.Vision);
            }
            return created;
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<VisionMasterSettings>(json, JsonOptions) ?? new VisionMasterSettings();
        }
        catch (Exception ex)
        {
            var backup = AtomicFile.BackupCorrupt(path);
            logger?.Error($"[VisionMaster] 配置文件读取失败，已备份为 {backup ?? "(备份失败)"}，本次按默认值运行：{ex.Message}", LogCategories.Vision);
            return defaults?.Invoke() ?? new VisionMasterSettings();
        }
    }

    /// <summary>保存配置（原子写入）。</summary>
    public static void Save(VisionMasterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
    }

    /// <summary>把方案路径解析成完整路径（相对路径按 <see cref="SolutionDirectory"/>）。</summary>
    public static string ResolveSolutionPath(string solutionPath)
    {
        if (string.IsNullOrWhiteSpace(solutionPath)) return "";
        return Path.IsPathRooted(solutionPath)
            ? Path.GetFullPath(solutionPath)
            : Path.GetFullPath(Path.Combine(SolutionDirectory, solutionPath));
    }
}

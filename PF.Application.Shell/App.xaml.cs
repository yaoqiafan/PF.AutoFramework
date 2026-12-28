using PF.Application.Base;
using PF.Application.Base.ViewModels;
using PF.Application.Shell.CustomConfiguration.Param;
using PF.Application.Shell.ViewModels;
using PF.Core.Constants;
using PF.Core.Enums;
using PF.Core.Interfaces.Configuration;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.IO;
using PF.Core.Interfaces.Device.Mechanisms;
using PF.Core.Interfaces.Logging;
using PF.Core.Interfaces.Recipe;
using PF.Core.Interfaces.Station;
using PF.Core.Interfaces.Timer;
using PF.Core.Interfaces.TowerLight;
using PF.Core.Models;
using PF.Data.Entity.Category.Basic;
using PF.Infrastructure.Mechanisms.Vision;
using PF.Infrastructure.Station.Basic;
using PF.Modules.Alarm;
using PF.Modules.Debug;
using PF.Modules.Halcon;
using PF.Modules.Identity;
using PF.Modules.Logging;
using PF.Modules.Parameter;
using PF.Modules.Production;
using PF.Modules.SecsGem;
using PF.Modules.VisionMaster;
using PF.UI.Infrastructure.Dialog.Basic;
using PF.Vision.Halcon.Extensions;
using PF.Vision.VisionMaster.Extensions;
using PF.Vision.VisionMaster.Settings;
using PF.Workstation.AutoOcr.CostParam;
using PF.WorkStation.AutoOcr.CostParam;
using PF.WorkStation.AutoOcr.Mechanisms;
using PF.WorkStation.AutoOcr.Recipe;
using PF.WorkStation.AutoOcr.Stations;
using PF.WorkStation.AutoOcr.UI;
using System.IO;
using System.Windows;

namespace PF.Application.Shell
{
    /// <summary>AutoOCR 演示工站应用程序入口，继承 PFApplicationBase 并实现全部项目钩子。</summary>
    public partial class App : PFApplicationBase
    {
        /// <summary>AutoOCR 应用全局互斥体唯一标识。</summary>
        protected override string AppMutexId => "OCRAppID-12345678-ABCD-EFGH-IJKL-1234567890AB";

        /// <summary> 项目名称 </summary>
        protected override string ProjectName => "FrameWork";

        /// <summary>  是否使用SecsGem服务 </summary>
        protected override bool UsesSecsGemService => true;

        /// <summary>返回 AutoOCR 项目默认参数集。</summary>
        protected override IDefaultParam CreateDefaultParameters() => new DefaultParameters();

        /// <summary>注册项目主窗口 ViewModel 实现类 MainWindowViewModel。</summary>
        protected override void RegisterMainWindowViewModel(IContainerRegistry containerRegistry)
            => containerRegistry.RegisterSingleton<MainWindowViewModelBase, MainWindowViewModel>();

        // 本 Demo 用到的通讯和硬件都是框架标准实现，工厂由 PFApplicationBase 自动注册，
        // 实现类名称见 HardwareKeys / CommunicationKeys。项目自己的设备重写 RegisterHardwareFactories 注册：
        //   protected override void RegisterHardwareFactories(IHardwareManagerService hwManager, ICommunicationManagerService commManager)
        //       => hwManager.RegisterFactory("MyDevice", cfg => new MyDevice(cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, LogService));

        #region IO 映射

        /// <summary>注册 IO 映射枚举（输入 E_InPutName、输出 E_OutPutName）。</summary>
        protected override void RegisterIOMappings(IIOMappingService ioMappingService)
        {
            ioMappingService.RegisterInputEnum<E_InPutName>("IO_Collectorll");
            ioMappingService.RegisterOutputEnum<E_OutPutName>("IO_Collectorll");
        }

        #endregion

        #region 机构、工站、主控注册

        /// <summary>注册 7 个机构、5 个工站及 AutoOCR 主控（DryIoc 多键 Singleton）。</summary>
        protected override void RegisterMechanismsAndStations(IContainerRegistry containerRegistry)
        {
            var container = containerRegistry.GetContainer();

            containerRegistry.RegisterSingleton<IPanelIoConfig, PF.WorkStation.AutoOcr.CostParam.PanelIoConfig>();
            containerRegistry.RegisterSingleton<ITowerLightDoWriterConfig, TowerLightDoWriterConfig>();
            // IO 联动规则与仿真默认值（仿真下气缸到位跟着阀走；真机上供"按输出推断"屏蔽使用）
            containerRegistry.RegisterSingleton<PF.Core.Interfaces.Device.Hardware.IO.Basic.IIOSignalConfig, IoSignalConfig>();

            container.RegisterMany(
                [typeof(WS1FeedingModel), typeof(IMechanism)],
                typeof(WS1FeedingModel), reuse: DryIoc.Reuse.Singleton,
                serviceKey: nameof(WS1FeedingModel));

            container.RegisterMany(
                [typeof(WSDetectionModule), typeof(IMechanism)],
                typeof(WSDetectionModule), reuse: DryIoc.Reuse.Singleton,
                serviceKey: nameof(WSDetectionModule));

            container.RegisterMany(
                [typeof(WS1MaterialPullingModule), typeof(IMechanism)],
                typeof(WS1MaterialPullingModule), reuse: DryIoc.Reuse.Singleton,
                serviceKey: nameof(WS1MaterialPullingModule));

            container.RegisterMany(
                [typeof(WSDataModule), typeof(IMechanism)],
                typeof(WSDataModule), reuse: DryIoc.Reuse.Singleton,
                serviceKey: nameof(WSDataModule));

            // WSSecsGemModule 的构造函数依赖 ISecsGemManager，而 UsesSecsGemService=false 时
            // 框架不会注册该服务。这里必须一起关掉——MainWindow 的构造函数注入的是
            // IEnumerable<IMechanism>，DryIoc 会把【每一个】已注册的机构都构造出来，
            // 只要这条注册还在，启动时就会以 UnableToResolveUnknownService 崩在解析 MainWindow 上。
            if (UsesSecsGemService)
            {
                container.RegisterMany(
                    [typeof(WSSecsGemModule), typeof(IMechanism)],
                    typeof(WSSecsGemModule), reuse: DryIoc.Reuse.Singleton,
                    serviceKey: nameof(WSSecsGemModule));
            }

            container.RegisterMany(
                [typeof(WS2FeedingModel), typeof(IMechanism)],
                typeof(WS2FeedingModel), reuse: DryIoc.Reuse.Singleton,
                serviceKey: nameof(WS2FeedingModel));

            container.RegisterMany(
                [typeof(WS2MaterialPullingModule), typeof(IMechanism)],
                typeof(WS2MaterialPullingModule), reuse: DryIoc.Reuse.Singleton,
                serviceKey: nameof(WS2MaterialPullingModule));

            // ── 线扫检测模组（框架级模组，示例注册）────────────────────────────
            //
            // 与上面几个模组的区别：LineScanDetectionModule 在 PF.Infrastructure 里，
            // 是可复用的框架组件，不像 WSDetectionModule 那样把设备 ID 写死在自己的构造函数里。
            // 扫描轴与相机的 DeviceId 由注册处传入，因此不能用 RegisterMany 让容器自动构造
            // （容器解析不了 string 参数），必须用 RegisterDelegate 显式给出。
            //
            // 一台设备上有多条扫描线时，就在这里注册多个实例、各用不同的 serviceKey 和设备 ID；
            // 模组调试面板按类型枚举 IMechanism，会把它们都列进下拉框。
            container.RegisterDelegate(
                r => new LineScanDetectionModule(
                    name: "线扫检测模组",
                    scanAxisDeviceId: E_AxisName.视觉X轴.ToString(),
                    cameraDeviceId: "LineScan_Camera_0",
                    r.Resolve<IHardwareManagerService>(),
                    r.Resolve<IParamService>(),
                    r.Resolve<ILogService>()),
                reuse: DryIoc.Reuse.Singleton,
                serviceKey: nameof(LineScanDetectionModule));

            // 让它同时能以 IMechanism 被解析到——模组调试页拿的是 IEnumerable<IMechanism>，
            // 只注册具体类型的话，这个模组不会出现在调试树里
            container.RegisterMapping(typeof(IMechanism), typeof(LineScanDetectionModule),
                registeredServiceKey: nameof(LineScanDetectionModule),
                serviceKey: nameof(LineScanDetectionModule));

            container.RegisterMany(
                [typeof(WS1FeedingStation), typeof(IStation)],
                typeof(WS1FeedingStation), reuse: DryIoc.Reuse.Singleton,
                serviceKey: nameof(WS1FeedingStation));

            container.RegisterMany(
                [typeof(WSDetectionStation<StationMemoryBaseParam>), typeof(IStation)],
                typeof(WSDetectionStation<StationMemoryBaseParam>), reuse: DryIoc.Reuse.Singleton,
                serviceKey: nameof(WSDetectionStation<StationMemoryBaseParam>));

            container.RegisterMany(
                [typeof(WS1MaterialPullingStation), typeof(IStation)],
                typeof(WS1MaterialPullingStation), reuse: DryIoc.Reuse.Singleton);

            container.RegisterMany(
                [typeof(WS2FeedingStation), typeof(IStation)],
                typeof(WS2FeedingStation), reuse: DryIoc.Reuse.Singleton,
                serviceKey: nameof(WS2FeedingStation));

            container.RegisterMany(
                [typeof(WS2MaterialPullingStation), typeof(IStation)],
                typeof(WS2MaterialPullingStation), reuse: DryIoc.Reuse.Singleton);

            containerRegistry.RegisterSingleton<IMasterController, AutoOCRMachineController>();
        }

        #endregion

        #region 配方注册

        /// <summary>注册 OCR 配方服务（IRecipeService&lt;OCRRecipeParam&gt;）。</summary>
        protected override void RegisterRecipes(IContainerRegistry containerRegistry)
        {
            containerRegistry.GetContainer().RegisterMany(
                [typeof(IRecipeService<OCRRecipeParam>), typeof(OCRRecipe<OCRRecipeParam>)],
                typeof(OCRRecipe<OCRRecipeParam>),
                reuse: DryIoc.Reuse.Singleton);
        }

        #endregion

        #region 机构初始化序列

        /// <summary>按顺序初始化 7 个机构（任一失败立即返回 false）。</summary>
        protected override async Task<bool> InitializeMechanismsAsync(IProgress<SplashProgressPayload>? progress = null)
        {
            var c = this.Container;

            // 机构名称与显示名对应，便于进度反馈。
            // WSSecsGemModule 只在启用 SECS/GEM 时才注册，名单要跟着走，
            // 否则这里会去 Resolve 一个没注册的 ServiceKey。
            var names = new List<string>
            {
                nameof(WS1FeedingModel), nameof(WS1MaterialPullingModule),
                nameof(WS2FeedingModel), nameof(WS2MaterialPullingModule),
                nameof(WSDetectionModule), nameof(WSDataModule)
            };
            if (UsesSecsGemService)
            {
                names.Add(nameof(WSSecsGemModule));
            }
            var mechanismNames = names.ToArray();

            for (int i = 0; i < mechanismNames.Length; i++)
            {
                var name = mechanismNames[i];
                progress?.Report(new SplashProgressPayload
                {
                    Status = $"正在初始化机构 ({i + 1}/{mechanismNames.Length}): {name}",
                    MsgType = MsgType.Info
                });
             

                try
                {
                    var mechanism = c.Resolve<IMechanism>(name);
                    bool initialized = await mechanism.InitializeAsync();
                    if (!initialized)
                    {
                        progress?.Report(new SplashProgressPayload
                        {
                            Status = $"机构初始化失败: {name} 返回 false",
                            MsgType = MsgType.Error
                        });
                      
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    progress?.Report(new SplashProgressPayload
                    {
                        Status = $"机构初始化异常: {name} - {ex.Message}",
                        MsgType = MsgType.Error
                    });
                    
                    return false;
                }

                progress?.Report(new SplashProgressPayload
                {
                    Status = $"机构初始化成功: {name}",
                    MsgType = MsgType.Success
                });
             
            }

            progress?.Report(new SplashProgressPayload
            {
                Status = "所有机构初始化完成",
                MsgType = MsgType.Success
            });
            await Task.Delay(300);
            return true;
        }

        #endregion

        #region 模块目录

        /// <summary>注册 9 个 Prism 模块（Identity、Alarm、Logging、Parameter、Debug、Production、SecsGem、AutoOcrUI、Halcon）。</summary>
        protected override void ConfigureModuleCatalog(IModuleCatalog moduleCatalog)
        {
            moduleCatalog.AddModule<IdentityModule>();
            moduleCatalog.AddModule<AlarmModule>();
            moduleCatalog.AddModule<LoggingModule>();
            moduleCatalog.AddModule<ParameterModule>();
            moduleCatalog.AddModule<DebugModule>();
            moduleCatalog.AddModule<ProductionRecordModule>();
            // 显式加门表达意图；即便这里漏了，框架的模块目录也会按 UsesSecsGemService 兜底拦下
            if (UsesSecsGemService)
            {
                moduleCatalog.AddModule<SecsGemModule>();
            }
            moduleCatalog.AddModule<AutoOcrUIModule>();
            moduleCatalog.AddModule<HalconModule>();
            // VisionMaster 调试页（可选模块，配合 RegisterVisionServices 里的 AddVisionMaster）
            moduleCatalog.AddModule<VisionMasterModule>();
        }

        #endregion

        #region 视觉服务

        /// <summary>
        /// 注册视觉服务：Halcon（AddVisionServices，含三模式引擎管理器）+ VisionMaster（AddVisionMaster）。
        /// <para>VisionMaster 示例实例「主方案」默认仿真，开发电脑不需要 VisionMaster 运行时；现场改
        /// {配置目录}\VisionMaster\VisionMasterSettings.json 里的 IsSimulated / SolutionPath。</para>
        /// </summary>
        protected override void RegisterVisionServices(IContainerRegistry containerRegistry)
        {
            containerRegistry.AddVisionServices(
                procedureDirectory: ConstGlobalParam.VisionProceduresPath,
                pipelineDirectory: ConstGlobalParam.VisionWorkflowsPath);

            containerRegistry.AddVisionMaster(() => new VisionMasterSettings
            {
                Instances =
                {
                    new VisionMasterInstanceSettings
                    {
                        Name = "主方案",
                        SolutionPath = "主方案.sol",   // 相对 {配置目录}\Vision\VisionMaster\
                        IsSimulated = true,
                        SimulatedProcedures =
                        {
                            ["读码"] = new SimulatedProcedureResult
                            {
                                DelayMs = 50,
                                StringOutputs = { ["条码识别1.CodeStr"] = new[] { "SIM-0001" } },
                            },
                        },
                    },
                },
            });
        }

        #endregion

        #region 每日定时任务

        /// <summary>注册每日 08:00 执行的磁盘预警和 OCR 图片清理定时任务。</summary>
        protected override void RegisterProjectDailyTasks()
        {
            var timer = Container.Resolve<IAppTimerService>();

            timer.RegisterDailyAt(
                key: "DiskWarning_OCRImagePath",
                timeOfDay: new TimeSpan(8, 0, 0),
                callback: () => _ = CheckDiskUsageAsync(),
                catchUpOnStart: true);

            UILogger.Info("[磁盘预警] 定时任务已注册（每日 08:00）");

            timer.RegisterDailyAt(
                key: "ImageCleanup_OCRImagePath",
                timeOfDay: new TimeSpan(8, 0, 0),
                callback: () => _ = CleanupOldImagesAsync(),
                catchUpOnStart: true);
            UILogger.Info("[图片清理] 定时任务已注册（每日 08:00）");
        }

        private async Task CheckDiskUsageAsync()
        {
            try
            {
                var paramService = Container.Resolve<IParamService>();

                var imagePath = await paramService.GetParamAsync<string>(
                    E_Params.OCRCameraImageSavePath.ToString());
                var threshold = await paramService.GetParamAsync<double>(
                    E_Params.DiskWarningThreshold.ToString(), 80.0);

                if (string.IsNullOrWhiteSpace(imagePath))
                {
                    UILogger.Warn("[磁盘预警] 图片保存路径参数为空，跳过检查");
                    return;
                }

                var normalized = NormalizeImagePath(imagePath);
                var root = Path.GetPathRoot(normalized);
                if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(normalized))
                {
                    UILogger.Warn($"[磁盘预警] 无法从路径 [{imagePath}] 解析驱动器，跳过检查");
                    return;
                }

                var drive = new DriveInfo(root);
                if (!drive.IsReady)
                {
                    UILogger.Warn($"[磁盘预警] 驱动器 {root} 未就绪，跳过检查");
                    return;
                }

                double usedPercent = (1.0 - (double)drive.AvailableFreeSpace / drive.TotalSize) * 100.0;
                double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                double totalGb = drive.TotalSize / (1024.0 * 1024 * 1024);

                UILogger.Info($"[磁盘预警] 驱动器 {root}  使用率 {usedPercent:F1}%，" +
                               $"剩余 {freeGb:F2} GB / 总计 {totalGb:F2} GB，阈值 {threshold}%");

                if (usedPercent < threshold) return;

                UILogger.Warn($"[磁盘预警] 触发预警：使用率 {usedPercent:F1}% ≥ 阈值 {threshold}%");

                await this.Dispatcher.InvokeAsync(() =>
                {
                    Container.Resolve<IMessageService>().ShowMessage(
                        $"图片保存路径所在驱动器：{root}\n" +
                        $"当前使用率：{usedPercent:F1}%（预警阈值：{threshold}%）\n" +
                        $"剩余空间：{freeGb:F2} GB / 总容量：{totalGb:F2} GB\n\n" +
                        $"请及时清理磁盘，避免影响生产图片的正常存储！",
                        "磁盘存储预警",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                });
            }
            catch (Exception ex)
            {
                UILogger.Error("[磁盘预警] 检查过程发生异常", ex);
            }
        }

        private async Task CleanupOldImagesAsync()
        {
            try
            {
                var paramService = Container.Resolve<IParamService>();

                var rawPath = await paramService.GetParamAsync<string>(
                    E_Params.OCRCameraImageSavePath.ToString());
                var retentionMonths = await paramService.GetParamAsync<int>(
                    E_Params.OCRCameraImageRetentionMonths.ToString(), 3);

                if (retentionMonths <= 0)
                {
                    UILogger.Info("[图片清理] 存储时间参数为 0，自动清理已禁用，跳过");
                    return;
                }

                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    UILogger.Warn("[图片清理] 图片保存路径参数为空，跳过");
                    return;
                }

                var basePath = NormalizeImagePath(rawPath);
                if (!IsSafeCleanupRoot(basePath, out var unsafeReason))
                {
                    UILogger.Error($"[图片清理] 图片保存路径 [{rawPath}] 不允许作为清理目录（{unsafeReason}），已跳过本次清理，请检查参数");
                    return;
                }
                if (!Directory.Exists(basePath))
                {
                    UILogger.Info($"[图片清理] 路径不存在，跳过: {basePath}");
                    return;
                }

                var cutoff = DateTime.Now.AddMonths(-retentionMonths);
                UILogger.Info($"[图片清理] 开始扫描 {basePath}，保留近 {retentionMonths} 个月，截止日期: {cutoff:yyyy-MM-dd}");

                int deleted = 0, skipped = 0;

                // 文件 I/O 在线程池执行，避免阻塞定时器线程
                await Task.Run(() =>
                {
                    foreach (var dir in Directory.EnumerateDirectories(basePath))
                    {
                        try
                        {
                            // 按目录里最新文件的修改时间判断，而不是目录创建时间：批次目录可能很早就建了、
                            // 最近还在往里存图，按创建时间会把仍在使用的目录整个删掉。
                            // 只要有一个文件在保留期内，整个目录就保留。
                            var newest = GetNewestWriteTime(dir);
                            if (newest >= cutoff)
                                continue;

                            UILogger.Info($"[图片清理] 准备删除: {dir}（最后写入 {newest:yyyy-MM-dd}）");

                            if (TryDeleteDirectorySafe(dir))
                                deleted++;
                            else
                                skipped++;
                        }
                        catch (Exception ex)
                        {
                            UILogger.Warn($"[图片清理] 处理目录异常: {dir} — {ex.Message}");
                            skipped++;
                        }
                    }
                });

                UILogger.Info($"[图片清理] 完成，已删除: {deleted} 个目录，跳过: {skipped} 个目录");
            }
            catch (Exception ex)
            {
                UILogger.Error("[图片清理] 清理过程发生异常", ex);
            }
        }

        /// <summary>
        /// 归一化图片路径参数。兼容 "E:/path"、"E:\path" 以及缺冒号的 "E//path"、"E\path"
        /// （默认值写成了 "E//OCRImagePath"，此前只把 "//" 换成 "\"，得到的 "E\OCRImagePath"
        /// 是个相对路径：磁盘预警因取不到盘符永远跳过）。
        /// </summary>
        private static string NormalizeImagePath(string raw)
        {
            var s = raw.Trim().Replace('/', '\\');
            while (s.Contains("\\\\") && !s.StartsWith("\\\\")) s = s.Replace("\\\\", "\\");
            // 单个盘符字母后直接跟分隔符、缺冒号 → 补上冒号
            if (s.Length >= 2 && char.IsAsciiLetter(s[0]) && s[1] == '\\')
                s = $"{s[0]}:{s[1..]}";
            return s;
        }

        /// <summary>
        /// 判断路径能否作为图片清理的根目录。清理会删除其下所有过期的一级子目录，
        /// 参数一旦误配成盘符根目录或系统/配置/日志/程序目录，后果是整片目录被删，所以这里严格拦截。
        /// </summary>
        private static bool IsSafeCleanupRoot(string path, out string reason)
        {
            reason = string.Empty;
            if (!Path.IsPathFullyQualified(path))
            {
                reason = "不是完整的绝对路径";
                return false;
            }

            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            string? root = Path.GetPathRoot(full);
            if (root != null && string.Equals(Path.TrimEndingDirectorySeparator(root), full, StringComparison.OrdinalIgnoreCase))
            {
                reason = "不能是盘符根目录";
                return false;
            }

            var protectedDirs = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? string.Empty,
                ConstGlobalParam.ConfigRoot,
                @"D:\PF_Logs",
                AppContext.BaseDirectory,
            };

            foreach (var dir in protectedDirs)
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                string p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
                bool same = string.Equals(full, p, StringComparison.OrdinalIgnoreCase);
                bool isAncestor = p.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase);
                bool isInside = full.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase);
                if (same || isAncestor || isInside)
                {
                    reason = $"与受保护目录 {p} 重叠";
                    return false;
                }
            }
            return true;
        }

        /// <summary>目录下（递归）最新文件的修改时间；没有文件时取目录自身的修改时间。</summary>
        private static DateTime GetNewestWriteTime(string dir)
        {
            var newest = Directory.GetLastWriteTime(dir);
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var t = File.GetLastWriteTime(file);
                if (t > newest) newest = t;
            }
            return newest;
        }

        /// <summary>
        /// 尝试安全删除指定目录（含子目录和文件）。
        /// 遇到文件锁或权限不足时记录警告并返回 false，不抛出异常。
        /// </summary>
        private bool TryDeleteDirectorySafe(string dirPath)
        {
            try
            {
                // 逐文件去除只读属性，防止只读标记阻止删除
                foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); }
                    catch { /* 属性清除失败时忽略，后续 Delete 若失败会被外层捕获 */ }
                }

                Directory.Delete(dirPath, recursive: true);
                UILogger.Info($"[图片清理] 已删除: {dirPath}");
                return true;
            }
            catch (IOException ex)
            {
                // 文件被其他进程占用（文件锁）
                UILogger.Warn($"[图片清理] 文件被占用，跳过本次: {dirPath} — {ex.Message}");
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                // 权限不足
                UILogger.Warn($"[图片清理] 无访问权限，跳过: {dirPath} — {ex.Message}");
                return false;
            }
        }

        #endregion
    }
}

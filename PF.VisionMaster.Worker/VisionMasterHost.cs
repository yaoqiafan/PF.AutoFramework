using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using ImageSourceModuleCs;
using PF.Vision.VisionMaster.Protocol;
using VM.Core;
using VM.PlatformSDKCS;

namespace PF.VisionMaster.Worker
{
    /// <summary>
    /// VisionMaster SDK 的进程内封装：方案生命周期、跑流程、按 VmIO.TypeName 通用取结果、SDK 事件转发。
    /// 从 WinForms 版 PF.VisionWorker 移植，那边现场踩出来的坑都在注释里，改动前先看。
    /// </summary>
    internal sealed class VisionMasterHost : IDisposable
    {
        /// <summary>
        /// 是否成功加载过方案。VmSolution.Instance 第一次被访问时 SDK 会自动创建与 VisionMasterServer 的连接句柄，
        /// 未 Load 就 Dispose 会把这个新句柄销毁，紧接着的 Load 报 IMVS_EC_INVALID_HANDLE——只有真加载过才允许 Dispose。
        /// </summary>
        private bool _solutionLoaded;

        private string _solutionPath = "";

        /// <summary>
        /// 各图像源模块"方案保存时"的取图方式缓存（键：流程名.模块名）。必须在第一次喂图前读一次并缓存——
        /// 运行时改模式不会真正生效，但之后读回的是改过的假值（实测坑），只有首次读取可信。
        /// </summary>
        private readonly Dictionary<string, ImageSourceParam.ImageSourceTypeEnum> _savedSourceModes = new Dictionary<string, ImageSourceParam.ImageSourceTypeEnum>();

        /// <summary>相机模式图像源上一次的"取图失败次数"（键：流程名.模块名），增加了就判为本次取图失败。</summary>
        private readonly Dictionary<string, int> _cameraFailCounts = new Dictionary<string, int>();

        /// <summary>本地图像模式喂图用的临时文件（键：流程名.模块名），换新时删旧、退出时清理。</summary>
        private readonly Dictionary<string, string> _feedFiles = new Dictionary<string, string>();
        private int _feedCounter;

        private SharedFrameReader? _frameReader;
        private string? _frameReaderName;

        private readonly Action<string, object> _pushEvent;
        private readonly object _cameraLock = new object();
        private readonly HashSet<string> _cameraSerials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<string> _loadWarnings = new List<string>();
        private bool _disposed;

        public VisionMasterHost(Action<string, object> pushEvent)
        {
            _pushEvent = pushEvent;
            SubscribeSdkEvents();
        }

        /// <summary>VM.Core.dll 的文件版本（实际加载的那份，GAC 里装的是现场版本）。</summary>
        public static string SdkVersion
        {
            get
            {
                try
                {
                    string path = typeof(VmSolution).Assembly.Location;
                    return FileVersionInfo.GetVersionInfo(path).FileVersion ?? "";
                }
                catch (Exception ex)
                {
                    return "未知（" + ex.Message + "）";
                }
            }
        }

        // ── SDK 事件 ────────────────────────────────────────────────────────

        private void SubscribeSdkEvents()
        {
            // 用 VM.PlatformSDKCS 里的委托版本（OnXxxEvent）；同名的 OnXxxCallBack 版本的委托类型在 Apps.UIHelper 里，不引用
            try
            {
                VmSolution.OnCameraConnectStatusCallBackEvent += info =>
                {
                    string sn = BytesToString(info.strCameraSN);
                    if (!string.IsNullOrEmpty(sn))
                        lock (_cameraLock) _cameraSerials.Add(sn);
                    // 状态值含义 SDK 文档未写明：按"非 0 = 在线"处理，原始值随事件带出并记日志，上机核实（设计稿 §14.3）
                    bool connected = info.nConnectStatus != 0;
                    WorkerLog.Info($"相机连接状态：ID {info.nCameraID}，SN {sn}，状态值 {info.nConnectStatus}");
                    Push(WorkerEvents.CameraConnectStatus, new CameraStatusEvent
                    {
                        CameraId = info.nCameraID,
                        SerialNumber = sn,
                        ConnectStatus = info.nConnectStatus,
                        Connected = connected,
                    });
                };
                VmSolution.OnDongleEvent += info =>
                {
                    WorkerLog.Info($"加密狗状态：0x{info.nDongleStatus:X8}，型号 {BytesToString(info.strDongleType)}");
                    Push(WorkerEvents.Dongle, new DongleEvent { Status = info.nDongleStatus, DongleType = BytesToString(info.strDongleType) });
                };
                VmSolution.OnServerStatusEvent += info =>
                {
                    WorkerLog.Warn($"VisionMaster 服务状态回调：{info.nServerStatus}");
                    Push(WorkerEvents.ServerStatus, new ServiceStatusEvent { Status = info.nServerStatus });
                };
                VmSolution.OnProxyCrashEvent += info =>
                {
                    WorkerLog.Error($"VisionMaster 代理进程崩溃回调：{info.nHasSolStatu}");
                    Push(WorkerEvents.ProxyCrash, new ServiceStatusEvent { Status = info.nHasSolStatu });
                };
                VmSolution.OnSolutionLoadProgressEvent += info =>
                    Push(WorkerEvents.LoadProgress, new LoadProgressEvent { Percent = info.nProcess });
                VmSolution.OnModelLoadWarnEvent += info =>
                {
                    var list = new List<string>();
                    if (info.astLoadModuErrInfo != null)
                    {
                        int n = (int)Math.Min(info.nModuleNum, (uint)info.astLoadModuErrInfo.Length);
                        for (int i = 0; i < n; i++)
                        {
                            var e = info.astLoadModuErrInfo[i];
                            list.Add($"{BytesToString(e.strModuleName)}(ID {e.nModuleID}) 0x{e.nErrorCode:X8}");
                        }
                    }
                    WorkerLog.Warn("模块加载告警：" + string.Join("；", list));
                    lock (_cameraLock) _loadWarnings.AddRange(list);
                };
            }
            catch (Exception ex)
            {
                // 事件订阅失败不影响执行，只是少了相机 / 加密狗 / 服务状态的及时报警
                WorkerLog.Warn("订阅 VisionMaster 事件失败：" + ex);
            }
        }

        private void Push(string name, object payload)
        {
            try { _pushEvent(name, payload); }
            catch (Exception ex) { WorkerLog.Warn($"推送事件 {name} 失败：{ex.Message}"); }
        }

        private static string BytesToString(byte[]? bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";
            int len = Array.IndexOf(bytes, (byte)0);
            if (len < 0) len = bytes.Length;
            return Encoding.UTF8.GetString(bytes, 0, len).Trim();
        }

        // ── 方案 ────────────────────────────────────────────────────────────

        /// <summary>加载方案（已加载时先关闭旧方案）。</summary>
        public LoadSolutionResult LoadSolution(string path, string password)
        {
            if (!File.Exists(path))
                throw new InvalidRequestException("方案文件不存在：" + path);

            if (_solutionLoaded)
            {
                // 换方案用 CloseSolution（只关方案、保住与 VisionMasterServer 的连接句柄）。
                // 不能用 Dispose——它销毁整个句柄，紧接着的 Load 报 IMVS_EC_INVALID_HANDLE（实测）；Dispose 只留给退出
                VmSolution.Instance?.CloseSolution();
                _solutionLoaded = false;
            }
            ClearFeedState();
            lock (_cameraLock)
            {
                _cameraSerials.Clear();
                _loadWarnings = new List<string>();
            }

            var sw = Stopwatch.StartNew();
            VmSolution.Load(path, password ?? "", false); // 第三个参数 isSilentExecute：不需要静默执行
            _solutionLoaded = true;
            _solutionPath = path;

            lock (_cameraLock)
            {
                return new LoadSolutionResult
                {
                    LoadMs = sw.Elapsed.TotalMilliseconds,
                    ModuleLoadWarnings = _loadWarnings.ToList(),
                    CameraSerials = _cameraSerials.ToList(),
                };
            }
        }

        /// <summary>关闭当前方案（进程保持存活）。</summary>
        public void CloseSolution()
        {
            if (!_solutionLoaded) return;
            VmSolution.Instance?.CloseSolution();
            _solutionLoaded = false;
            ClearFeedState();
        }

        /// <summary>方案概况：流程列表、各流程图像源模块及其保存时的取图方式。</summary>
        public SolutionDescription DescribeSolution()
        {
            EnsureLoaded();
            var desc = new SolutionDescription { SolutionPath = _solutionPath };
            var list = VmSolution.Instance.GetAllProcedureList();
            int n = (int)Math.Min((long)list.nNum, list.astProcessInfo?.Length ?? 0);
            for (int i = 0; i < n; i++)
            {
                string name = list.astProcessInfo![i].strProcessName ?? "";
                if (string.IsNullOrEmpty(name)) continue;
                var proc = new ProcedureDescription { Name = name };
                if (VmSolution.Instance[name] is VmProcedure procedure)
                {
                    foreach (VmModule m in procedure.Modules)
                    {
                        if (m is not ImageSourceModuleTool src) continue;
                        proc.ImageSources.Add(new ImageSourceDescription { ModuleName = m.Name, Mode = ToWireMode(GetSavedMode(name, m.Name, src)) });
                    }
                }
                desc.Procedures.Add(proc);
            }
            lock (_cameraLock) desc.CameraSerials = _cameraSerials.ToList();
            return desc;
        }

        private static string ToWireMode(ImageSourceParam.ImageSourceTypeEnum mode) => mode switch
        {
            ImageSourceParam.ImageSourceTypeEnum.SDK => ImageSourceModes.Sdk,
            ImageSourceParam.ImageSourceTypeEnum.LocalImage => ImageSourceModes.LocalImage,
            ImageSourceParam.ImageSourceTypeEnum.Camera => ImageSourceModes.Camera,
            _ => ImageSourceModes.Unknown,
        };

        /// <summary>方案保存时的取图方式（首次读取后缓存，见 <see cref="_savedSourceModes"/>）。</summary>
        private ImageSourceParam.ImageSourceTypeEnum GetSavedMode(string procedureName, string moduleName, ImageSourceModuleTool src)
        {
            string key = procedureName + "." + moduleName;
            if (!_savedSourceModes.TryGetValue(key, out var mode))
            {
                mode = src.ModuParams.ImageSourceType;
                _savedSourceModes[key] = mode;
            }
            return mode;
        }

        public string[] ListModules(string procedureName)
        {
            var procedure = ResolveProcedure(procedureName);
            var names = new List<string>();
            foreach (VmModule m in procedure.Modules) names.Add(m.Name);
            return names.ToArray();
        }

        public IoInfo[] ListOutputs(string procedureName, string moduleName)
        {
            var procedure = ResolveProcedure(procedureName);
            var node = procedure[moduleName] as VmModule
                ?? throw new InvalidRequestException($"流程「{procedureName}」中找不到模块「{moduleName}」");
            var list = new List<IoInfo>();
            foreach (VmIO io in node.Outputs)
                list.Add(new IoInfo { Name = io.Name ?? "", TypeName = io.TypeName ?? "" });
            return list.ToArray();
        }

        // ── 执行 ────────────────────────────────────────────────────────────

        /// <summary>
        /// 跑一次流程：取共享内存帧 → 喂图（程序传图时）→ 清历史结果 → Run（同步，等执行完）→ 判定失败原因 → 采集输出。
        /// 失败（取图失败 / 算法失败）不抛异常，按 FailureKind 返回，输出照样采集。
        /// </summary>
        public RunResultPayload Run(RunPayload request)
        {
            var procedure = ResolveProcedure(request.ProcedureName);
            var timings = new Dictionary<string, float>();
            var sw = Stopwatch.StartNew();

            if (!string.IsNullOrEmpty(request.FrameChannelName) && request.Image != null)
            {
                request.Image.Pixels = ReadFrameChannel(request.FrameChannelName!, request.FrameSlotIndex, request.Image);
                timings["FrameMs"] = Lap(sw);
            }

            var cameraSources = new List<(string Key, ImageSourceModuleTool Tool)>();
            var sourceNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (VmModule m in procedure.Modules)
            {
                if (m is not ImageSourceModuleTool src) continue;
                sourceNames.Add(m.Name);
                if (GetSavedMode(request.ProcedureName, m.Name, src) == ImageSourceParam.ImageSourceTypeEnum.Camera)
                    cameraSources.Add((request.ProcedureName + "." + m.Name, src));
            }

            if (!string.IsNullOrEmpty(request.ImageSourceModuleName))
                FeedImage(procedure, request.ProcedureName, request.ImageSourceModuleName!, request.Image);
            timings["FeedMs"] = Lap(sw);

            // 每次执行前清空历史结果：否则取图失败或流程中途 NG 时，读到的可能是上一次的输出
            ClearHistory(procedure);
            timings["ClearMs"] = Lap(sw);

            procedure.Run(false); // 同步：执行完才返回（SDK 指南）；bIsRespondToUI=false，不驱动界面
            timings["RunMs"] = Lap(sw);

            var result = new RunResultPayload();
            Classify(procedure, request.ProcedureName, sourceNames, cameraSources, result);
            timings["CheckMs"] = Lap(sw);

            var wantedImages = new HashSet<string>(request.OutputImages ?? new List<string>(), StringComparer.Ordinal);
            foreach (var moduleName in request.OutputModules ?? new List<string>())
            {
                var node = procedure[moduleName] as VmModule
                    ?? throw new InvalidRequestException($"流程「{request.ProcedureName}」中找不到模块「{moduleName}」");
                CollectModuleOutputs(node, moduleName, result, wantedImages);
            }
            // 点名要图、但所在模块不在 OutputModules 里的，也单独取回
            foreach (var full in wantedImages)
            {
                if (result.ImageValues.ContainsKey(full)) continue;
                int dot = full.LastIndexOf('.');
                if (dot <= 0) continue;
                if (procedure[full.Substring(0, dot)] is not VmModule extra) continue;
                var img = TryReadImage(extra, full.Substring(dot + 1), full);
                if (img != null) result.ImageValues[full] = img;
            }
            timings["CollectMs"] = Lap(sw);
            result.Timings = timings;
            return result;
        }

        private static float Lap(Stopwatch sw)
        {
            float ms = (float)sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            return ms;
        }

        /// <summary>
        /// 判定失败原因（设计稿 §5.6）：
        /// 取图失败 = 模块错误来自图像源模块、或错误码在相机号段（0x8000xxxx）、或相机模式图像源结果带错误码 / 取图失败次数增加；
        /// 其余流程执行不正常的为算法失败。
        /// </summary>
        private void Classify(VmProcedure procedure, string procedureName, HashSet<string> sourceNames,
            List<(string Key, ImageSourceModuleTool Tool)> cameraSources, RunResultPayload result)
        {
            uint normal = 1;
            try { normal = procedure.GetIsExecuteNormal(); }
            catch (Exception ex) { WorkerLog.Warn("GetIsExecuteNormal 失败：" + ex.Message); }
            result.ExecuteNormal = normal == 1;

            bool acquireFailed = false;
            try
            {
                var errors = procedure.GetModuErrorInfoList();
                if (errors != null)
                {
                    foreach (var e in errors)
                    {
                        if (e.nErrorCode == 0) continue;
                        result.ModuleErrors.Add(new ModuleError { ModuleName = e.strModuleName ?? "", DisplayName = e.strDisplayName ?? "", ErrorCode = e.nErrorCode });
                        bool fromSource = sourceNames.Contains(e.strDisplayName ?? "") || sourceNames.Contains(e.strModuleName ?? "")
                                          || (e.strModuleName ?? "").IndexOf("ImageSource", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool cameraCode = ((uint)e.nErrorCode & 0xFFFF0000u) == 0x80000000u;
                        if (fromSource || cameraCode) acquireFailed = true;
                    }
                }
            }
            catch (Exception ex)
            {
                WorkerLog.Warn("GetModuErrorInfoList 失败：" + ex.Message);
            }

            foreach (var (key, tool) in cameraSources)
            {
                try
                {
                    var r = tool.ModuResult;
                    if (r == null) continue;
                    if (r.ErrorCode != 0)
                    {
                        acquireFailed = true;
                        result.ModuleErrors.Add(new ModuleError { ModuleName = "ImageSource", DisplayName = tool.Name, ErrorCode = unchecked((int)r.ErrorCode) });
                    }
                    int fails = r.GetCameraFailCount;
                    if (_cameraFailCounts.TryGetValue(key, out int last) && fails > last) acquireFailed = true;
                    _cameraFailCounts[key] = fails;
                }
                catch (Exception ex)
                {
                    WorkerLog.Warn($"读取图像源 {key} 结果失败：{ex.Message}");
                }
            }

            if (acquireFailed) result.FailureKind = RunFailureKinds.ImageAcquireFailed;
            else if (!result.ExecuteNormal) result.FailureKind = RunFailureKinds.AlgorithmFailed;
            else result.FailureKind = RunFailureKinds.None;

            if (result.FailureKind != RunFailureKinds.None)
                WorkerLog.Warn($"流程 {procedureName} {result.FailureKind}（GetIsExecuteNormal={normal}）：" +
                               string.Join("；", result.ModuleErrors.Select(e => $"{e.DisplayName}({e.ModuleName}) 0x{e.ErrorCode:X8}")));
        }

        /// <summary>清历史结果；老版本 SDK 没有这个方法时只记一次日志、不再调用。</summary>
        private static bool _clearHistoryUnsupported;

        private static void ClearHistory(VmProcedure procedure)
        {
            if (_clearHistoryUnsupported) return;
            try
            {
                ClearHistoryCore(procedure);
            }
            catch (MissingMethodException)
            {
                _clearHistoryUnsupported = true;
                WorkerLog.Warn("当前 VisionMaster 版本没有 ClearHistoryResultData，请在方案里勾选「执行前清空缓存」");
            }
            catch (Exception ex)
            {
                WorkerLog.Warn("清空历史结果失败：" + ex.Message);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ClearHistoryCore(VmProcedure procedure) => procedure.ClearHistoryResultData();

        private byte[] ReadFrameChannel(string channelName, int slotIndex, WireImage image)
        {
            if (_frameReader == null || _frameReaderName != channelName)
            {
                try { _frameReader?.Dispose(); } catch { }
                _frameReader = new SharedFrameReader(channelName);
                _frameReaderName = channelName;
            }
            int channels = image.Format == WireImage.FormatRgb24 ? 3 : 1;
            return _frameReader.ReadFrame(slotIndex, image.Width * image.Height * channels);
        }

        /// <summary>
        /// 采集模块全部输出，按 VmIO.TypeName 分派。不认识的类型（FIXTURE、ELLIPSE、POLYGON、DEBUG 等）跳过不报错，
        /// 个别输出取不到值（未跑到的分支）也只记日志——采集一个输出出问题不该让整次识别失败。
        /// </summary>
        private static void CollectModuleOutputs(VmModule node, string moduleName, RunResultPayload result, HashSet<string> wantedImages)
        {
            foreach (VmIO io in node.Outputs)
            {
                string key = moduleName + "." + io.Name;
                string typeName = (io.TypeName ?? "").ToUpperInvariant();
                try
                {
                    switch (typeName)
                    {
                        case "INT":
                            result.IntValues[key] = (node.GetVmIOIntValue(io.Name) ?? Array.Empty<int?>()).Select(v => v ?? 0).ToArray();
                            break;
                        case "FLOAT":
                            result.FloatValues[key] = (node.GetVmIOFloatValue(io.Name) ?? Array.Empty<float?>()).Select(v => v ?? 0f).ToArray();
                            break;
                        case "STRING":
                            result.StringValues[key] = (node.GetVmIOStringValue(io.Name) ?? Array.Empty<string>()).Select(v => v ?? "").ToArray();
                            break;
                        case "ROIBOX":
                        {
                            var boxes = node.GetVmIORoiBoxValue(io.Name);
                            // 元素可能是 null（模块没跑出结果时 SDK 返回等长空位数组，实测），先滤空
                            if (boxes != null)
                                result.RectValues[key] = boxes.Where(b => b != null).Select(b => new WireRect
                                {
                                    CenterX = b.CenterPoint?.X ?? 0,
                                    CenterY = b.CenterPoint?.Y ?? 0,
                                    Width = b.Width,
                                    Height = b.Height,
                                    Angle = b.Angle,
                                }).ToArray();
                            break;
                        }
                        case "RECT":
                        {
                            var rects = node.GetVmIORectValue(io.Name);
                            if (rects != null)
                                result.RectValues[key] = rects.Where(r => r != null).Select(r => new WireRect
                                {
                                    CenterX = r.CenterPoint?.X ?? 0,
                                    CenterY = r.CenterPoint?.Y ?? 0,
                                    Width = r.Width,
                                    Height = r.Height,
                                }).ToArray();
                            break;
                        }
                        case "POINT":
                        {
                            var points = node.GetVmIOPointValue(io.Name);
                            if (points != null)
                                result.PointValues[key] = points.Where(p => p != null).Select(p => new WirePoint { X = p.X, Y = p.Y }).ToArray();
                            break;
                        }
                        case "POINTSET":
                        {
                            var sets = node.GetVmIOPointSetValue(io.Name);
                            if (sets != null)
                                result.PointSetValues[key] = sets.Select(set => (set ?? Array.Empty<IVmLevelPoint>())
                                    .Where(lp => lp?.Point != null)
                                    .Select(lp => new WirePoint { X = lp.Point.X, Y = lp.Point.Y })
                                    .ToArray()).ToArray();
                            break;
                        }
                        case "CIRCLE":
                        {
                            var circles = node.GetVmIOCircleValue(io.Name);
                            if (circles != null)
                                result.CircleValues[key] = circles.Where(c => c != null).Select(c => new WireCircle
                                {
                                    CenterX = c.CenterPoint?.X ?? 0,
                                    CenterY = c.CenterPoint?.Y ?? 0,
                                    Radius = c.Radius,
                                }).ToArray();
                            break;
                        }
                        case "LINE":
                        {
                            var lines = node.GetVmIOLineValue(io.Name);
                            if (lines != null)
                                result.LineValues[key] = lines.Where(l => l != null).Select(l => new WireLine
                                {
                                    StartX = l.StartPoint?.X ?? 0,
                                    StartY = l.StartPoint?.Y ?? 0,
                                    EndX = l.EndPoint?.X ?? 0,
                                    EndY = l.EndPoint?.Y ?? 0,
                                }).ToArray();
                            break;
                        }
                        case "ROIANNULUS":
                        {
                            var rings = node.GetVmIOROIAnnulusValue(io.Name);
                            if (rings != null)
                                result.AnnulusValues[key] = rings.Where(a => a != null).Select(a => new WireAnnulus
                                {
                                    CenterX = a.CenterPoint?.X ?? 0,
                                    CenterY = a.CenterPoint?.Y ?? 0,
                                    InnerRadius = a.InnerRadius,
                                    OuterRadius = a.OuterRadius,
                                    StartAngle = a.StartAngle,
                                    AngleExtend = a.AngleExtend,
                                }).ToArray();
                            break;
                        }
                        case "IMAGE":
                            // 图像默认不采（一张几 MB），只取调用方点名的
                            if (wantedImages.Contains(key))
                            {
                                var img = TryReadImage(node, io.Name, key);
                                if (img != null) result.ImageValues[key] = img;
                            }
                            break;
                    }
                }
                catch (Exception ex)
                {
                    WorkerLog.Warn($"采集输出 {key}（{typeName}）失败，已跳过：{ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 往图像源模块喂图。必须按方案保存时的取图方式走（运行时切换模式不生效，实测）：
        /// SDK 模式 SetImageData 灌像素（按图像源配置的像素格式先转换，格式不对后级模块不执行，实测）；
        /// 本地图像模式写临时 BMP 挂进图片列表（自己写的干净文件，避开 SDK 解码带 ICC 的 JPEG 报 0xE0000510）；
        /// 相机模式不能喂图。不要用 SetImagePath 喂原始 JPEG。
        /// </summary>
        private void FeedImage(VmProcedure procedure, string procedureName, string moduleName, WireImage? img)
        {
            if (img?.Pixels == null || img.Pixels.Length == 0)
                throw new InvalidRequestException("指定了图像源模块但没有图像数据");
            int channels = img.Format == WireImage.FormatRgb24 ? 3 : 1;
            if (img.Pixels.Length != img.Width * img.Height * channels)
                throw new InvalidRequestException($"图像数据长度（{img.Pixels.Length}）与 {img.Width}x{img.Height}x{channels} 不符");

            var src = procedure[moduleName] as ImageSourceModuleTool
                ?? throw new InvalidRequestException($"流程「{procedureName}」中找不到图像源模块「{moduleName}」");
            var savedMode = GetSavedMode(procedureName, moduleName, src);
            string key = procedureName + "." + moduleName;

            if (savedMode == ImageSourceParam.ImageSourceTypeEnum.SDK)
            {
                int target = src.ModuParams.PixelFormat == ImageSourceParam.PixelFormatEnum.RGB24 ? WireImage.FormatRgb24 : WireImage.FormatMono8;
                byte[] pixels = ConvertPixels(img, target);
                var format = target == WireImage.FormatRgb24 ? VMPixelFormat.VM_PIXEL_RGB24_C3 : VMPixelFormat.VM_PIXEL_MONO_08;
                src.SetImageData(new ImageBaseData(pixels, (uint)pixels.Length, img.Width, img.Height, format), true);
                return;
            }

            if (savedMode != ImageSourceParam.ImageSourceTypeEnum.LocalImage)
                throw new InvalidRequestException(
                    $"图像源「{moduleName}」在方案里保存为 {savedMode} 模式，不能程序传图。要程序传图，请在 VisionMaster 里把它改为「SDK」或「本地图像」后重新保存方案");

            // 每次换新文件名，避免 SDK 按路径缓存旧图
            string feedFile = Path.Combine(Path.GetTempPath(), $"PF.VisionMaster.Worker_{Process.GetCurrentProcess().Id}_{++_feedCounter}.bmp");
            WriteBmp(feedFile, img);
            src.ClearAllInputImage();
            src.AddInputImageByPath(feedFile);
            if (_feedFiles.TryGetValue(key, out var oldFile)) TryDelete(oldFile);
            _feedFiles[key] = feedFile;
        }

        /// <summary>
        /// 取 IMAGE 输出的像素：SDK 给的是非托管指针，下一次 Run 会被覆盖，必须在这里拷成托管数组带走。
        /// </summary>
        private static WireImage? TryReadImage(VmModule node, string ioName, string key)
        {
            try
            {
                var data = node.GetVmIOImageValue(ioName);
                if (data == null || data.Data == IntPtr.Zero || data.Width <= 0 || data.Height <= 0)
                    return null;

                int pixels = data.Width * data.Height;
                int format, expected;
                switch (data.ImageFormat)
                {
                    case 1: format = WireImage.FormatMono8; expected = pixels; break;
                    case 2: format = WireImage.FormatRgb24; expected = pixels * 3; break;
                    default:
                        int bpp = pixels > 0 ? data.DataLenth / pixels : 0;
                        if (bpp == 1) { format = WireImage.FormatMono8; expected = pixels; }
                        else if (bpp == 3) { format = WireImage.FormatRgb24; expected = pixels * 3; }
                        else
                        {
                            WorkerLog.Warn($"图像输出 {key} 格式暂不支持（ImageFormat={data.ImageFormat}，{data.Width}x{data.Height}，{data.DataLenth} 字节），跳过");
                            return null;
                        }
                        break;
                }
                if (data.DataLenth < expected)
                {
                    WorkerLog.Warn($"图像输出 {key} 数据长度不够（{data.DataLenth} < {expected}），跳过");
                    return null;
                }

                var buffer = new byte[expected];
                Marshal.Copy(data.Data, buffer, 0, expected);
                return new WireImage { Width = data.Width, Height = data.Height, Format = format, Pixels = buffer };
            }
            catch (Exception ex)
            {
                WorkerLog.Warn($"取图像输出 {key} 失败，已跳过：{ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        /// <summary>RGB24 → Mono8 按 BT.601 加权；Mono8 → RGB24 三通道复制；格式一致原样返回。</summary>
        private static byte[] ConvertPixels(WireImage img, int target)
        {
            if (img.Format == target) return img.Pixels!;
            var src = img.Pixels!;
            int count = img.Width * img.Height;
            if (target == WireImage.FormatMono8)
            {
                var gray = new byte[count];
                for (int i = 0; i < count; i++)
                {
                    int p = i * 3;
                    gray[i] = (byte)((src[p] * 299 + src[p + 1] * 587 + src[p + 2] * 114) / 1000);
                }
                return gray;
            }
            var rgb = new byte[count * 3];
            for (int i = 0; i < count; i++)
            {
                byte v = src[i];
                int p = i * 3;
                rgb[p] = v; rgb[p + 1] = v; rgb[p + 2] = v;
            }
            return rgb;
        }

        /// <summary>像素写成 24 位 BMP（不含 ICC 等元数据，SDK 解码稳定）。</summary>
        private static void WriteBmp(string path, WireImage img)
        {
            var src = img.Pixels!;
            using var bmp = new System.Drawing.Bitmap(img.Width, img.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, img.Width, img.Height),
                System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            try
            {
                var row = new byte[data.Stride];
                for (int y = 0; y < img.Height; y++)
                {
                    if (img.Format == WireImage.FormatRgb24)
                    {
                        int s = y * img.Width * 3;
                        for (int x = 0; x < img.Width; x++)
                        {
                            int p = x * 3;
                            row[p] = src[s + p + 2];     // RGB → GDI+ 的 BGR
                            row[p + 1] = src[s + p + 1];
                            row[p + 2] = src[s + p];
                        }
                    }
                    else
                    {
                        int s = y * img.Width;
                        for (int x = 0; x < img.Width; x++)
                        {
                            byte v = src[s + x];
                            int p = x * 3;
                            row[p] = v; row[p + 1] = v; row[p + 2] = v;
                        }
                    }
                    Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, data.Stride);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Bmp);
        }

        private void ClearFeedState()
        {
            _savedSourceModes.Clear();
            _cameraFailCounts.Clear();
            foreach (var f in _feedFiles.Values) TryDelete(f);
            _feedFiles.Clear();
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private void EnsureLoaded()
        {
            if (!_solutionLoaded) throw new NoSolutionException();
        }

        private VmProcedure ResolveProcedure(string procedureName)
        {
            EnsureLoaded();
            return VmSolution.Instance[procedureName] as VmProcedure
                ?? throw new InvalidRequestException($"方案中找不到流程「{procedureName}」");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_solutionLoaded)
                {
                    VmSolution.Instance?.Dispose();
                    _solutionLoaded = false;
                    WorkerLog.Info("已释放 VisionMaster 方案");
                }
                ClearFeedState();
            }
            catch (Exception ex)
            {
                WorkerLog.Warn("释放方案异常：" + ex.Message);
            }
            try { _frameReader?.Dispose(); } catch { }
            _frameReader = null;
        }
    }
}

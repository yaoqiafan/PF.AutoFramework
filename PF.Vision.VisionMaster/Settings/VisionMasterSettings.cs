namespace PF.Vision.VisionMaster.Settings;

/// <summary>
/// VisionMaster 配置（整份存一个 JSON 文件：<see cref="VisionMasterSettingsStore.FilePath"/>，随项目配置目录隔离）。
/// <para>整机只能运行一个 worker：<see cref="Instances"/> 里最多一个非仿真实例，第二个起会被拒绝（写 Error 日志）。</para>
/// </summary>
public sealed class VisionMasterSettings
{
    /// <summary>方案实例列表。</summary>
    public List<VisionMasterInstanceSettings> Instances { get; set; } = new();
}

/// <summary>一个方案实例的配置。</summary>
public sealed class VisionMasterInstanceSettings
{
    /// <summary>实例名，业务代码用它取实例（<c>IVisionMasterManager.Get(name)</c>）。必填、不可重复。</summary>
    public string Name { get; set; } = "";

    /// <summary>方案文件（.sol）路径；相对路径按 <c>{配置目录}\Vision\VisionMaster\</c> 解析。</summary>
    public string SolutionPath { get; set; } = "";

    /// <summary>方案密码。</summary>
    public string SolutionPassword { get; set; } = "";

    /// <summary>仿真：不启动 worker，不需要 VisionMaster 运行时与授权，执行返回 <see cref="SimulatedProcedures"/> 中配置的结果。</summary>
    public bool IsSimulated { get; set; }

    /// <summary>程序启动后在后台预加载方案（默认开），避免第一次初始化工站时等方案加载。</summary>
    public bool PreloadOnStartup { get; set; } = true;

    /// <summary>
    /// 本方案用到的相机序列号（逗号分隔，可空）。启动前与框架硬件配置里的相机序列号比对，重复就报相机归属冲突、不启动。
    /// 加载后从相机上线事件里读到的序列号也会再比对一次，这里只作补充。
    /// </summary>
    public string CameraSerials { get; set; } = "";

    /// <summary>
    /// 加载方案超时（毫秒，默认 180000）。按日志里的实际加载耗时设置，并在主控里把 ResetTimeout / InitializeTimeout 调到比它大
    /// （复位、初始化都可能要等方案重新加载）。
    /// </summary>
    public int LoadTimeoutMs { get; set; } = 180_000;

    /// <summary>非执行类请求（查询流程、模块、输出）的超时（毫秒，默认 30000）。执行请求用请求自带的 Timeout。</summary>
    public int RequestTimeoutMs { get; set; } = 30_000;

    /// <summary>连接 worker 超时（毫秒，默认 30000）。</summary>
    public int ConnectTimeoutMs { get; set; } = 30_000;

    /// <summary>图像优先走共享内存（默认开）；关掉或帧超过槽容量时退回 JSON 内联传输（慢）。</summary>
    public bool UseFrameChannel { get; set; } = true;

    /// <summary>共享内存槽位个数（默认 2）。</summary>
    public int FrameSlotCount { get; set; } = 2;

    /// <summary>共享内存单槽容量（字节，默认 64MB），按最大帧（宽×高×通道数）设置。</summary>
    public long FrameSlotBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>方案（重新）加载后的第一次执行先空跑一遍、结果丢弃（深度学习模型首帧慢，默认开）。</summary>
    public bool WarmupFirstRun { get; set; } = true;

    /// <summary>调试时显示 worker 控制台窗口（默认关）。</summary>
    public bool ShowWorkerWindow { get; set; }

    /// <summary>worker 完整路径；留空按"主程序目录\VisionWorker\" → 主程序目录查找。</summary>
    public string WorkerExePath { get; set; } = "";

    /// <summary>仿真时各流程返回的结果，键为流程名。没配置的流程返回成功、输出为空。</summary>
    public Dictionary<string, SimulatedProcedureResult> SimulatedProcedures { get; set; } = new();

    /// <summary>解析出的相机序列号列表。</summary>
    public IReadOnlyList<string> GetCameraSerials()
        => (CameraSerials ?? "").Split(new[] { ',', '，', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>仿真时一个流程返回的结果。</summary>
public sealed class SimulatedProcedureResult
{
    /// <summary>
    /// 该流程是否需要程序传图：true = 必须带图（模拟 SDK / 本地图像模式），false = 不能带图（模拟相机模式），null = 不校验。
    /// 用来在开发电脑上暴露工站里传错图的调用。
    /// </summary>
    public bool? RequiresImage { get; set; }

    /// <summary>是否返回成功（默认 true）；false 时按算法失败返回。</summary>
    public bool Success { get; set; } = true;

    /// <summary>模拟耗时（毫秒）。</summary>
    public int DelayMs { get; set; }

    /// <summary>int 输出（键为"模块名.输出名"）。</summary>
    public Dictionary<string, int[]> IntOutputs { get; set; } = new();

    /// <summary>float 输出。</summary>
    public Dictionary<string, float[]> FloatOutputs { get; set; } = new();

    /// <summary>string 输出。</summary>
    public Dictionary<string, string[]> StringOutputs { get; set; } = new();
}

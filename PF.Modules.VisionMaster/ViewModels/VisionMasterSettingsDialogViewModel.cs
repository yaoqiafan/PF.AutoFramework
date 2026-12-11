using Microsoft.Win32;
using PF.UI.Infrastructure.PrismBase;
using PF.Vision.VisionMaster.Settings;
using Prism.Commands;
using Prism.Dialogs;
using Prism.Mvvm;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace PF.Modules.VisionMaster.ViewModels;

/// <summary>配置对话框里一个实例的编辑项（PropertyGrid 显示）。仿真结果表 <c>SimulatedProcedures</c> 不在这里编辑，原样保留。</summary>
public sealed class InstanceEditItem : BindableBase
{
    internal InstanceEditItem(VisionMasterInstanceSettings s, bool isNew)
    {
        Source = s;
        OriginalName = isNew ? null : s.Name;
        _name = s.Name;
        _solutionPath = s.SolutionPath;
        _solutionPassword = s.SolutionPassword;
        _isSimulated = s.IsSimulated;
        _preloadOnStartup = s.PreloadOnStartup;
        _cameraSerials = s.CameraSerials;
        _loadTimeoutMs = s.LoadTimeoutMs;
        _requestTimeoutMs = s.RequestTimeoutMs;
        _connectTimeoutMs = s.ConnectTimeoutMs;
        _warmupFirstRun = s.WarmupFirstRun;
        _useFrameChannel = s.UseFrameChannel;
        _frameSlotCount = s.FrameSlotCount;
        _frameSlotMB = (int)Math.Max(1, s.FrameSlotBytes / (1024 * 1024));
        _showWorkerWindow = s.ShowWorkerWindow;
        _workerExePath = s.WorkerExePath;
    }

    internal VisionMasterInstanceSettings Source { get; }

    /// <summary>打开对话框时的名称（新增的为 null），用于改名提示。</summary>
    internal string? OriginalName { get; }

    private string _name;
    [Category("A. 基本"), DisplayName("1.实例名"), Description("业务代码用它取实例（IVisionMasterManager.Get）。改名 = 删旧建新，按旧名取过实例的模组要重新初始化。")]
    public string Name { get => _name; set { if (SetProperty(ref _name, value ?? "")) RaisePropertyChanged(nameof(ListTitle)); } }

    private string _solutionPath;
    [Category("A. 基本"), DisplayName("2.方案路径"), Description(".sol 文件；相对路径按 {配置目录}\\Vision\\VisionMaster\\ 解析。非仿真时必填。")]
    public string SolutionPath { get => _solutionPath; set => SetProperty(ref _solutionPath, value ?? ""); }

    private string _solutionPassword;
    [Category("A. 基本"), DisplayName("3.方案密码"), Description("方案没设密码留空。")]
    public string SolutionPassword { get => _solutionPassword; set => SetProperty(ref _solutionPassword, value ?? ""); }

    private bool _isSimulated;
    [Category("A. 基本"), DisplayName("4.仿真"), Description("仿真不启动 worker，不需要 VisionMaster 运行时与授权。整机最多一个非仿真实例。")]
    public bool IsSimulated { get => _isSimulated; set { if (SetProperty(ref _isSimulated, value)) RaisePropertyChanged(nameof(ListTitle)); } }

    private bool _preloadOnStartup;
    [Category("A. 基本"), DisplayName("5.启动时预加载"), Description("程序启动后在后台加载方案；保存配置后也会立即重新加载。")]
    public bool PreloadOnStartup { get => _preloadOnStartup; set => SetProperty(ref _preloadOnStartup, value); }

    private string _cameraSerials;
    [Category("A. 基本"), DisplayName("6.相机序列号"), Description("本方案用到的相机序列号（逗号分隔，可空）。与框架硬件配置里的相机重复时报相机归属冲突、不启动。")]
    public string CameraSerials { get => _cameraSerials; set => SetProperty(ref _cameraSerials, value ?? ""); }

    private int _loadTimeoutMs;
    [Category("B. 超时"), DisplayName("1.加载方案超时(ms)"), Description("按日志里的实际加载耗时设置；主控 ResetTimeout / InitializeTimeout 要比它大。")]
    public int LoadTimeoutMs { get => _loadTimeoutMs; set => SetProperty(ref _loadTimeoutMs, value); }

    private int _requestTimeoutMs;
    [Category("B. 超时"), DisplayName("2.查询请求超时(ms)"), Description("查询流程、模块、输出的超时；执行请求用请求自带的超时。")]
    public int RequestTimeoutMs { get => _requestTimeoutMs; set => SetProperty(ref _requestTimeoutMs, value); }

    private int _connectTimeoutMs;
    [Category("B. 超时"), DisplayName("3.连接 worker 超时(ms)")]
    public int ConnectTimeoutMs { get => _connectTimeoutMs; set => SetProperty(ref _connectTimeoutMs, value); }

    private bool _warmupFirstRun;
    [Category("C. 高级"), DisplayName("1.首次执行预热"), Description("方案加载后的第一次执行先空跑一遍、结果丢弃（深度学习首帧慢）。")]
    public bool WarmupFirstRun { get => _warmupFirstRun; set => SetProperty(ref _warmupFirstRun, value); }

    private bool _useFrameChannel;
    [Category("C. 高级"), DisplayName("2.共享内存传图")]
    public bool UseFrameChannel { get => _useFrameChannel; set => SetProperty(ref _useFrameChannel, value); }

    private int _frameSlotCount;
    [Category("C. 高级"), DisplayName("3.共享内存槽位数")]
    public int FrameSlotCount { get => _frameSlotCount; set => SetProperty(ref _frameSlotCount, value); }

    private int _frameSlotMB;
    [Category("C. 高级"), DisplayName("4.单槽容量(MB)"), Description("按最大帧（宽×高×通道数）设置。")]
    public int FrameSlotMB { get => _frameSlotMB; set => SetProperty(ref _frameSlotMB, value); }

    private bool _showWorkerWindow;
    [Category("C. 高级"), DisplayName("5.显示 worker 窗口"), Description("调试时显示 worker 控制台窗口。")]
    public bool ShowWorkerWindow { get => _showWorkerWindow; set => SetProperty(ref _showWorkerWindow, value); }

    private string _workerExePath;
    [Category("C. 高级"), DisplayName("6.worker 路径"), Description("留空按\"主程序目录\\VisionWorker\\\" → 主程序目录查找。")]
    public string WorkerExePath { get => _workerExePath; set => SetProperty(ref _workerExePath, value ?? ""); }

    /// <summary>列表显示。</summary>
    [Browsable(false)]
    public string ListTitle => $"{(string.IsNullOrWhiteSpace(_name) ? "（未命名）" : _name)}{(_isSimulated ? "  [仿真]" : "")}";

    internal VisionMasterInstanceSettings ToSettings()
    {
        // 复制一份原配置（保留 SimulatedProcedures 等不在这里编辑的字段），再覆盖编辑过的字段
        var s = JsonSerializer.Deserialize<VisionMasterInstanceSettings>(JsonSerializer.Serialize(Source))!;
        s.Name = _name.Trim();
        s.SolutionPath = _solutionPath.Trim();
        s.SolutionPassword = _solutionPassword;
        s.IsSimulated = _isSimulated;
        s.PreloadOnStartup = _preloadOnStartup;
        s.CameraSerials = _cameraSerials;
        s.LoadTimeoutMs = _loadTimeoutMs;
        s.RequestTimeoutMs = _requestTimeoutMs;
        s.ConnectTimeoutMs = _connectTimeoutMs;
        s.WarmupFirstRun = _warmupFirstRun;
        s.UseFrameChannel = _useFrameChannel;
        s.FrameSlotCount = _frameSlotCount;
        s.FrameSlotBytes = (long)Math.Max(1, _frameSlotMB) * 1024 * 1024;
        s.ShowWorkerWindow = _showWorkerWindow;
        s.WorkerExePath = _workerExePath.Trim();
        return s;
    }
}

/// <summary>VisionMaster 实例配置对话框：增删实例、编辑字段；确认后由调用方 <c>ApplySettingsAsync</c>（保存即生效）。</summary>
public class VisionMasterSettingsDialogViewModel : PFDialogViewModelBase
{
    /// <summary>构造。</summary>
    public VisionMasterSettingsDialogViewModel()
    {
        Title = "VisionMaster 实例配置";
        AddCommand = new DelegateCommand(Add, () => !IsReadOnly);
        RemoveCommand = new DelegateCommand(Remove, () => !IsReadOnly && SelectedItem != null);
        BrowseCommand = new DelegateCommand(Browse, () => !IsReadOnly && SelectedItem != null);
        ConfirmCommand = new DelegateCommand(Confirm, () => !IsReadOnly);
        CancelCommand = new DelegateCommand(() => RequestClose.Invoke(new DialogResult { Result = ButtonResult.Cancel }));
    }

    /// <summary>实例列表。</summary>
    public ObservableCollection<InstanceEditItem> Items { get; } = new();

    private InstanceEditItem? _selectedItem;
    /// <summary>选中的实例。</summary>
    public InstanceEditItem? SelectedItem
    {
        get => _selectedItem;
        set { if (SetProperty(ref _selectedItem, value)) { RemoveCommand.RaiseCanExecuteChanged(); BrowseCommand.RaiseCanExecuteChanged(); } }
    }

    private bool _isReadOnly;
    /// <summary>整机运行中 / 例程占用：只能看不能保存。</summary>
    public bool IsReadOnly { get => _isReadOnly; private set => SetProperty(ref _isReadOnly, value); }

    /// <summary>配置文件路径（提示用）。</summary>
    public string FilePath => VisionMasterSettingsStore.FilePath;

    /// <summary>新增实例。</summary>
    public DelegateCommand AddCommand { get; }

    /// <summary>删除选中实例。</summary>
    public DelegateCommand RemoveCommand { get; }

    /// <summary>浏览方案文件。</summary>
    public DelegateCommand BrowseCommand { get; }

    /// <summary>保存并应用。</summary>
    public DelegateCommand ConfirmCommand { get; }

    /// <summary>取消。</summary>
    public DelegateCommand CancelCommand { get; }

    /// <inheritdoc/>
    public override void OnDialogOpened(IDialogParameters parameters)
    {
        base.OnDialogOpened(parameters);
        if (parameters.TryGetValue<VisionMasterSettings>("Settings", out var settings))
            foreach (var s in settings.Instances) Items.Add(new InstanceEditItem(s, isNew: false));
        IsReadOnly = parameters.TryGetValue<bool>("ReadOnly", out var ro) && ro;
        SelectedItem = Items.FirstOrDefault();
        AddCommand.RaiseCanExecuteChanged();
        ConfirmCommand.RaiseCanExecuteChanged();
    }

    private void Add()
    {
        int n = 1;
        while (Items.Any(i => i.Name == $"方案{n}")) n++;
        var item = new InstanceEditItem(new VisionMasterInstanceSettings { Name = $"方案{n}", IsSimulated = true }, isNew: true);
        Items.Add(item);
        SelectedItem = item;
    }

    private void Remove()
    {
        if (SelectedItem == null) return;
        int idx = Items.IndexOf(SelectedItem);
        Items.Remove(SelectedItem);
        SelectedItem = Items.Count == 0 ? null : Items[Math.Min(idx, Items.Count - 1)];
    }

    private void Browse()
    {
        if (SelectedItem == null) return;
        var dir = VisionMasterSettingsStore.SolutionDirectory;
        var dlg = new OpenFileDialog { Title = "选择 VisionMaster 方案", Filter = "VisionMaster 方案 (*.sol)|*.sol" };
        if (Directory.Exists(dir)) dlg.InitialDirectory = dir;
        if (dlg.ShowDialog() != true) return;
        // 在方案目录下的存相对路径，便于整个配置目录拷到别的机器
        var full = Path.GetFullPath(dlg.FileName);
        var root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        SelectedItem.SolutionPath = full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full[root.Length..] : full;
    }

    private void Confirm()
    {
        // 简单校验在这里给出明确提示；单 worker 等规则由 ApplySettingsAsync 再校验一次
        if (Items.Any(i => string.IsNullOrWhiteSpace(i.Name)))
        {
            MessageService.ShowMessage("有实例没填名称。", "VisionMaster 配置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dup = Items.GroupBy(i => i.Name.Trim()).FirstOrDefault(g => g.Count() > 1);
        if (dup != null)
        {
            MessageService.ShowMessage($"实例名「{dup.Key}」重复。", "VisionMaster 配置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var real = Items.Where(i => !i.IsSimulated).ToList();
        if (real.Count > 1)
        {
            MessageService.ShowMessage($"整机只能运行一个 VisionMaster worker：「{real[0].Name}」和「{real[1].Name}」不能同时是非仿真。",
                "VisionMaster 配置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (real.Count == 1 && string.IsNullOrWhiteSpace(real[0].SolutionPath))
        {
            MessageService.ShowMessage($"非仿真实例「{real[0].Name}」没填方案路径。", "VisionMaster 配置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var renamed = Items.Where(i => i.OriginalName != null && i.OriginalName != i.Name.Trim()).ToList();
        if (renamed.Count > 0)
        {
            bool go = false;
            MessageService.ShowMessage(
                $"改名的实例：{string.Join("、", renamed.Select(i => $"「{i.OriginalName}」→「{i.Name.Trim()}」"))}。\n\n" +
                "改名会关闭旧实例、新建一个实例。按旧名取过实例的模组（代码里写死的名字）将取不到实例，要改代码或重新初始化。\n\n确定保存吗？",
                "VisionMaster 配置", MessageBoxButton.YesNo, MessageBoxImage.Warning, r => go = r == ButtonResult.Yes);
            if (!go) return;
        }

        var settings = new VisionMasterSettings { Instances = Items.Select(i => i.ToSettings()).ToList() };
        RequestClose.Invoke(new DialogResult
        {
            Result = ButtonResult.OK,
            Parameters = new DialogParameters { { "Settings", settings } },
        });
    }
}

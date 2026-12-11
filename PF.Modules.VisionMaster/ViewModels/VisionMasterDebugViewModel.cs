using Microsoft.Win32;
using PF.Core.Entities.Vision;
using PF.Core.Enums;
using PF.Core.Interfaces.Identity;
using PF.Core.Interfaces.Station;
using PF.Modules.VisionMaster.Models;
using PF.UI.Infrastructure.PrismBase;
using PF.Vision.VisionMaster;
using PF.Vision.VisionMaster.Models;
using PF.Vision.VisionMaster.Settings;
using Prism.Commands;
using Prism.Dialogs;
using Prism.Ioc;
using Prism.Mvvm;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PF.Modules.VisionMaster.ViewModels;

/// <summary>勾选项（采集模块 / 取回图像）。</summary>
public sealed class CheckItem : BindableBase
{
    /// <summary>名称。</summary>
    public string Name { get; init; } = "";

    private bool _isChecked;
    /// <summary>是否勾选。</summary>
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
}

/// <summary>
/// VisionMaster 调试页：实例状态与配置、流程执行、本地图片传图、结果表格与叠加显示。
/// 用的就是业务在用的同一个实例，不另开 worker（整机只能一个 worker）。设计见 DOC/调试观察页设计稿.md §6。
/// </summary>
public class VisionMasterDebugViewModel : RegionViewModelBase
{
    private static readonly Brush OkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x02, 0xAD, 0x8B)));
    private static readonly Brush FailBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xDB, 0x33, 0x40)));
    private static readonly Brush BusyBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x32, 0x6C, 0xF3)));
    private static readonly Brush OffBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0x9E)));

    private static readonly MachineState[] BlockedStates = { MachineState.Running, MachineState.Initializing, MachineState.Resetting };
    private static readonly MachineState[] SettingsAllowedStates =
        { MachineState.Idle, MachineState.Uninitialized, MachineState.InitAlarm, MachineState.RunAlarm };

    private readonly IVisionMasterManager? _manager;
    private readonly IMasterController? _master;
    private readonly IUserService? _users;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _continuousCts;
    private VisionMasterInstanceState? _lastState;
    private int _procedureLoadVersion;
    private VisionImage? _currentImage;
    private bool _destroyed;

    /// <summary>构造。没有注册 VisionMaster 管理服务时页面显示提示。</summary>
    public VisionMasterDebugViewModel(IContainerProvider container)
    {
        _manager = TryResolve<IVisionMasterManager>(container);
        _master = TryResolve<IMasterController>(container);
        _users = TryResolve<IUserService>(container);

        StartCommand = new DelegateCommand(async () => await StartAsync(restart: false), () => SelectedInstance != null && !IsBusy);
        RestartCommand = new DelegateCommand(async () => await StartAsync(restart: true), () => SelectedInstance != null && !IsBusy);
        SettingsCommand = new DelegateCommand(OpenSettings, () => _manager != null && !IsBusy);
        RefreshSolutionCommand = new DelegateCommand(async () => await RefreshSolutionAsync(), () => SelectedInstance != null && !IsBusy);
        OpenImageCommand = new DelegateCommand(OpenImage);
        OpenFolderCommand = new DelegateCommand(OpenFolder);
        PrevCommand = new DelegateCommand(async () => await StepImageAsync(-1), () => _files.Count > 1);
        NextCommand = new DelegateCommand(async () => await StepImageAsync(+1), () => _files.Count > 1);
        RunCommand = new DelegateCommand(async () => await RunOnceAsync(fromUser: true), () => CanRun);
        ContinuousCommand = new DelegateCommand(ToggleContinuous, () => IsContinuous || CanRun);

        ImageOutputs.CollectionChanged += (_, _) => RaisePropertyChanged(nameof(NoImageOutputs));
        if (_manager != null) _manager.InstancesChanged += OnInstancesChanged;
        ReloadInstances();

        _timer = new DispatcherTimer(DispatcherPriority.DataBind) { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => RefreshState();
        _timer.Start();
    }

    // ══════════ 实例 ══════════

    /// <summary>是否注册了 VisionMaster 管理服务。</summary>
    public bool HasManager => _manager != null;

    /// <summary>没有注册管理服务（显示提示）。</summary>
    public bool NoManager => _manager == null;

    /// <summary>全部实例。</summary>
    public ObservableCollection<IVisionMasterService> Instances { get; } = new();

    private IVisionMasterService? _selectedInstance;
    /// <summary>当前实例。</summary>
    public IVisionMasterService? SelectedInstance
    {
        get => _selectedInstance;
        set
        {
            if (!SetProperty(ref _selectedInstance, value)) return;
            StopContinuous();
            _lastState = null;
            RefreshState();
            LoadProcedures();
            RaiseCommands();
        }
    }

    private string _stateText = "";
    /// <summary>状态文字。</summary>
    public string StateText { get => _stateText; private set => SetProperty(ref _stateText, value); }

    private Brush _stateBrush = OffBrush;
    /// <summary>状态颜色。</summary>
    public Brush StateBrush { get => _stateBrush; private set => SetProperty(ref _stateBrush, value); }

    private string _instanceInfo = "";
    /// <summary>方案路径、worker 与 SDK 版本。</summary>
    public string InstanceInfo { get => _instanceInfo; private set => SetProperty(ref _instanceInfo, value); }

    private string _alarmText = "";
    /// <summary>当前报警（无为空）。</summary>
    public string AlarmText { get => _alarmText; private set { if (SetProperty(ref _alarmText, value)) RaisePropertyChanged(nameof(HasAlarm)); } }

    /// <summary>是否有报警。</summary>
    public bool HasAlarm => !string.IsNullOrEmpty(_alarmText);

    private bool _isBusy;
    /// <summary>正在启动 / 执行 / 保存配置。</summary>
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) RaiseCommands(); } }

    /// <summary>启动（幂等）。</summary>
    public DelegateCommand StartCommand { get; }

    /// <summary>重启实例（VisionMaster 软件里改完方案后点它）。</summary>
    public DelegateCommand RestartCommand { get; }

    /// <summary>编辑实例配置。</summary>
    public DelegateCommand SettingsCommand { get; }

    /// <summary>重新读取方案概况。</summary>
    public DelegateCommand RefreshSolutionCommand { get; }

    // ══════════ 方案 / 流程 ══════════

    /// <summary>流程列表。</summary>
    public ObservableCollection<ProcedureInfo> Procedures { get; } = new();

    private ProcedureInfo? _selectedProcedure;
    /// <summary>当前流程。</summary>
    public ProcedureInfo? SelectedProcedure
    {
        get => _selectedProcedure;
        set
        {
            if (!SetProperty(ref _selectedProcedure, value)) return;
            StopContinuous();
            RaisePropertyChanged(nameof(ImageSourceText));
            RaisePropertyChanged(nameof(AcceptsImage));
            RaisePropertyChanged(nameof(IsCameraMode));
            ImageSources.Clear();
            foreach (var s in value?.ImageSources.Where(s => s.AcceptsImage) ?? Enumerable.Empty<ImageSourceInfo>()) ImageSources.Add(s);
            SelectedImageSource = ImageSources.FirstOrDefault();
            RaisePropertyChanged(nameof(HasMultipleImageSources));
            _ = LoadModulesAsync();
            RaiseCommands();
        }
    }

    /// <summary>图像源说明，如"图像源1 = SDK"。</summary>
    public string ImageSourceText
    {
        get
        {
            var src = _selectedProcedure?.ImageSources;
            if (src == null || src.Count == 0) return "无图像源（或仿真未声明）";
            return string.Join("；", src.Select(s => $"{s.ModuleName} = {ModeText(s.Mode)}"));
        }
    }

    /// <summary>当前流程有接收程序传图的图像源（显示图片区）。</summary>
    public bool AcceptsImage => _selectedProcedure?.ImageSources.Any(s => s.AcceptsImage) == true;

    /// <summary>当前流程由 VisionMaster 自己取图（执行 = 软触发）。</summary>
    public bool IsCameraMode => _selectedProcedure?.ImageSources.Any(s => s.Mode == ImageSourceMode.Camera) == true && !AcceptsImage;

    /// <summary>接收传图的图像源。</summary>
    public ObservableCollection<ImageSourceInfo> ImageSources { get; } = new();

    private ImageSourceInfo? _selectedImageSource;
    /// <summary>传图喂给哪个图像源。</summary>
    public ImageSourceInfo? SelectedImageSource { get => _selectedImageSource; set => SetProperty(ref _selectedImageSource, value); }

    /// <summary>有多个接收传图的图像源（显示下拉框）。</summary>
    public bool HasMultipleImageSources => ImageSources.Count > 1;

    /// <summary>采集模块。</summary>
    public ObservableCollection<CheckItem> Modules { get; } = new();

    /// <summary>可取回的图像输出（"模块名.输出名"）。</summary>
    public ObservableCollection<CheckItem> ImageOutputs { get; } = new();

    /// <summary>没有可取回的图像输出（显示提示）。</summary>
    public bool NoImageOutputs => ImageOutputs.Count == 0;

    private string _modulesHint = "";
    /// <summary>模块列表的提示（加载中 / 仿真 / 失败原因）。</summary>
    public string ModulesHint { get => _modulesHint; private set => SetProperty(ref _modulesHint, value); }

    // ══════════ 图片 ══════════

    private readonly List<string> _files = new();
    private int _fileIndex = -1;

    private string _imageIndexText = "未选择图片";
    /// <summary>"3/20 文件名"。</summary>
    public string ImageIndexText { get => _imageIndexText; private set => SetProperty(ref _imageIndexText, value); }

    private bool _runOnNext = true;
    /// <summary>上一张 / 下一张后自动执行。</summary>
    public bool RunOnNext { get => _runOnNext; set => SetProperty(ref _runOnNext, value); }

    /// <summary>打开图片。</summary>
    public DelegateCommand OpenImageCommand { get; }

    /// <summary>打开文件夹。</summary>
    public DelegateCommand OpenFolderCommand { get; }

    /// <summary>上一张。</summary>
    public DelegateCommand PrevCommand { get; }

    /// <summary>下一张。</summary>
    public DelegateCommand NextCommand { get; }

    private BitmapSource? _displayImage;
    /// <summary>显示的图像（传入的图，或相机模式下取回的第一张图）。</summary>
    public BitmapSource? DisplayImage
    {
        get => _displayImage;
        private set
        {
            if (!SetProperty(ref _displayImage, value)) return;
            RaisePropertyChanged(nameof(ImageWidth));
            RaisePropertyChanged(nameof(ImageHeight));
            RaisePropertyChanged(nameof(OverlayStroke));
            RaisePropertyChanged(nameof(HasDisplayImage));
            RaisePropertyChanged(nameof(NoDisplayImage));
        }
    }

    /// <summary>是否有图可显示。</summary>
    public bool HasDisplayImage => _displayImage != null;

    /// <summary>没有图（显示提示）。</summary>
    public bool NoDisplayImage => _displayImage == null;

    /// <summary>图像宽（像素，叠加层画布尺寸）。</summary>
    public double ImageWidth => _displayImage?.PixelWidth ?? 0;

    /// <summary>图像高（像素）。</summary>
    public double ImageHeight => _displayImage?.PixelHeight ?? 0;

    /// <summary>叠加线宽（按图像尺寸缩放，缩放显示后约 2 像素）。</summary>
    public double OverlayStroke => Math.Max(1, Math.Max(ImageWidth, ImageHeight) / 400.0);

    /// <summary>叠加图形。</summary>
    public ObservableCollection<OverlayItem> Overlays { get; } = new();

    // ══════════ 执行 ══════════

    private int _timeoutMs = 10_000;
    /// <summary>单次执行超时（毫秒）。</summary>
    public int TimeoutMs { get => _timeoutMs; set => SetProperty(ref _timeoutMs, Math.Max(100, value)); }

    private int _intervalMs = 200;
    /// <summary>连续执行间隔（毫秒）。</summary>
    public int IntervalMs { get => _intervalMs; set => SetProperty(ref _intervalMs, Math.Max(0, value)); }

    private bool _isContinuous;
    /// <summary>正在连续执行。</summary>
    public bool IsContinuous
    {
        get => _isContinuous;
        private set { if (SetProperty(ref _isContinuous, value)) { RaisePropertyChanged(nameof(ContinuousText)); RaiseCommands(); } }
    }

    /// <summary>连续执行按钮文字。</summary>
    public string ContinuousText => _isContinuous ? "停止连续执行" : "连续执行";

    /// <summary>执行一次。</summary>
    public DelegateCommand RunCommand { get; }

    /// <summary>开始 / 停止连续执行。</summary>
    public DelegateCommand ContinuousCommand { get; }

    private bool CanRun => SelectedInstance != null && SelectedProcedure != null && !IsBusy && !IsContinuous;

    // ══════════ 结果 ══════════

    private string _resultSummary = "尚未执行";
    /// <summary>成功 / 失败类型 / 耗时。</summary>
    public string ResultSummary { get => _resultSummary; private set => SetProperty(ref _resultSummary, value); }

    private Brush _resultBrush = OffBrush;
    /// <summary>结果颜色。</summary>
    public Brush ResultBrush { get => _resultBrush; private set => SetProperty(ref _resultBrush, value); }

    private string _segmentText = "";
    /// <summary>worker 侧分段耗时。</summary>
    public string SegmentText { get => _segmentText; private set => SetProperty(ref _segmentText, value); }

    private string _moduleErrorText = "";
    /// <summary>模块错误。</summary>
    public string ModuleErrorText { get => _moduleErrorText; private set { if (SetProperty(ref _moduleErrorText, value)) RaisePropertyChanged(nameof(HasModuleErrors)); } }

    /// <summary>是否有模块错误。</summary>
    public bool HasModuleErrors => !string.IsNullOrEmpty(_moduleErrorText);

    private string _statsText = "";
    /// <summary>连续执行统计（次数、成功率、平均 / 最大耗时）。</summary>
    public string StatsText { get => _statsText; private set => SetProperty(ref _statsText, value); }

    /// <summary>结果行。</summary>
    public ObservableCollection<ResultRow> Rows { get; } = new();

    private ResultRow? _selectedRow;
    /// <summary>选中的结果行（只高亮它的叠加图形；IMAGE 行显示该图）。</summary>
    public ResultRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!SetProperty(ref _selectedRow, value)) return;
            foreach (var o in Overlays)
            {
                o.IsHighlighted = value != null && o.Key == value.Key;
                o.IsDimmed = value != null && o.Key != value.Key;
            }
            if (value?.Image != null && ImageHelper.ToDisplay(value.Image) is { } bmp) DisplayImage = bmp;
        }
    }

    // ══════════ 实例与状态 ══════════

    private void OnInstancesChanged(object? sender, EventArgs e)
        => Application.Current?.Dispatcher.InvokeAsync(() => { if (!_destroyed) ReloadInstances(); });

    private void ReloadInstances()
    {
        var keep = _selectedInstance?.Name;
        Instances.Clear();
        if (_manager != null)
            foreach (var i in _manager.Instances) Instances.Add(i);
        var next = Instances.FirstOrDefault(i => i.Name == keep) ?? Instances.FirstOrDefault();
        if (ReferenceEquals(next, _selectedInstance))
        {
            _lastState = null;   // 同一个对象就地换了配置：强制重读方案
            RefreshState();
            LoadProcedures();
        }
        else SelectedInstance = next;
    }

    private void RefreshState()
    {
        var inst = _selectedInstance;
        if (inst == null)
        {
            StateText = _manager == null ? "" : "没有实例（点「配置…」新增）";
            StateBrush = OffBrush;
            InstanceInfo = AlarmText = "";
            return;
        }

        VisionMasterInstanceState state;
        try
        {
            state = inst.State;
            bool alarm = inst.HasAlarm;
            StateText = (inst.StatusText ?? state.ToString()) + (alarm ? "（报警）" : "");
            StateBrush = alarm || state == VisionMasterInstanceState.Faulted ? FailBrush
                : state == VisionMasterInstanceState.Starting ? BusyBrush
                : state == VisionMasterInstanceState.Ready ? OkBrush : OffBrush;
            AlarmText = alarm && inst.LastAlarm is { } a ? $"{a.ErrorCode} {a.Message}" : "";
            var w = inst.WorkerInfo;
            InstanceInfo = inst.IsSimulated
                ? "仿真（不启动 worker，执行返回配置里的仿真结果）"
                : $"{inst.SolutionPath}" + (w == null ? "" : $"    worker 协议 {w.ProtocolVersion} / SDK {w.SdkVersion} / 进程 {w.ProcessId}");
        }
        catch
        {
            return;
        }

        // 变成就绪（启动完成 / 后台重启完成）时重新读流程
        if (_lastState != state)
        {
            bool becameReady = state == VisionMasterInstanceState.Ready && _lastState is not null and not VisionMasterInstanceState.Ready;
            _lastState = state;
            if (becameReady) LoadProcedures();
            RaiseCommands();
        }
    }

    private void LoadProcedures()
    {
        var keep = _selectedProcedure?.Name;
        Procedures.Clear();
        var sol = _selectedInstance?.Solution;
        if (sol != null)
            foreach (var p in sol.Procedures) Procedures.Add(p);
        SelectedProcedure = Procedures.FirstOrDefault(p => p.Name == keep) ?? Procedures.FirstOrDefault();
        if (SelectedProcedure == null) { Modules.Clear(); ImageOutputs.Clear(); ModulesHint = sol == null ? "方案未加载（点「启动」）" : "方案里没有流程"; }
    }

    private async Task LoadModulesAsync()
    {
        int version = ++_procedureLoadVersion;
        Modules.Clear();
        ImageOutputs.Clear();
        var inst = _selectedInstance;
        var proc = _selectedProcedure;
        if (inst == null || proc == null) return;
        if (inst.IsSimulated) { ModulesHint = "仿真实例：执行后列出配置里的全部仿真输出"; return; }
        if (!inst.IsReady) { ModulesHint = "实例未就绪"; return; }

        ModulesHint = "正在读取模块…";
        try
        {
            var modules = await inst.ListModulesAsync(proc.Name);
            if (version != _procedureLoadVersion) return;
            foreach (var m in modules) Modules.Add(new CheckItem { Name = m });
            ModulesHint = modules.Count == 0 ? "流程里没有模块" : "";

            foreach (var m in modules)
            {
                var outs = await inst.ListOutputsAsync(proc.Name, m);
                if (version != _procedureLoadVersion) return;
                foreach (var o in outs.Where(o => o.IsImage)) ImageOutputs.Add(new CheckItem { Name = $"{m}.{o.Name}" });
            }
        }
        catch (Exception ex)
        {
            if (version == _procedureLoadVersion) ModulesHint = "读取模块失败：" + ex.Message;
        }
    }

    private async Task StartAsync(bool restart)
    {
        var inst = _selectedInstance;
        if (inst == null) return;
        if (!Allowed(restart ? "重启 VisionMaster 实例" : "启动 VisionMaster 实例")) return;
        StopContinuous();
        IsBusy = true;
        try
        {
            LogService?.Info($"[VisionMaster 调试] 用户[{CurrentUserName}] {(restart ? "重启" : "启动")}实例「{inst.Name}」", "操作日志");
            bool ok = restart ? await inst.RestartAsync() : await inst.EnsureStartedAsync();
            if (!ok) MessageService.ShowMessage($"实例「{inst.Name}」{(restart ? "重启" : "启动")}失败，原因见报警列表与日志（D:\\PF_Logs\\Vision\\）。");
        }
        catch (Exception ex)
        {
            MessageService.ShowMessage($"实例「{inst.Name}」{(restart ? "重启" : "启动")}异常：{ex.Message}");
        }
        finally
        {
            IsBusy = false;
            _lastState = null;
            RefreshState();
            LoadProcedures();
        }
    }

    private async Task RefreshSolutionAsync()
    {
        var inst = _selectedInstance;
        if (inst == null) return;
        try
        {
            await inst.DescribeSolutionAsync();
            LoadProcedures();
        }
        catch (Exception ex)
        {
            MessageService.ShowMessage("读取方案信息失败：" + ex.Message);
        }
    }

    // ══════════ 配置 ══════════

    private void OpenSettings()
    {
        if (_manager == null) return;
        VisionMasterSettings settings;
        try { settings = _manager.LoadSettings(); }
        catch (Exception ex) { MessageService.ShowMessage("读取配置失败：" + ex.Message); return; }

        var p = new DialogParameters { { "Settings", settings }, { "ReadOnly", !CanSaveSettings(out _) } };
        DialogService.ShowDialog(VisionMasterNavigationConstants.Dialogs.VisionMasterSettingsDialog, p, async r =>
        {
            if (r.Result != ButtonResult.OK || !r.Parameters.TryGetValue<VisionMasterSettings>("Settings", out var edited)) return;
            await ApplySettingsAsync(edited);
        });
    }

    private bool CanSaveSettings(out string reason)
    {
        reason = "";
        if (_master == null) return true;
        try
        {
            var state = _master.CurrentState;
            if (Array.IndexOf(SettingsAllowedStates, state) < 0)
            {
                reason = $"整机当前为【{state}】，只能在待机 / 未初始化 / 报警状态下修改 VisionMaster 配置";
                return false;
            }
            if (_master.OccupiedBy is { } who)
            {
                reason = $"例程「{who}」正在运行，结束后再修改 VisionMaster 配置";
                return false;
            }
        }
        catch { }
        return true;
    }

    private async Task ApplySettingsAsync(VisionMasterSettings edited)
    {
        if (_manager == null) return;
        if (!CanSaveSettings(out var reason)) { MessageService.ShowMessage(reason + "。配置未保存。"); return; }
        StopContinuous();
        IsBusy = true;
        try
        {
            var result = await _manager.ApplySettingsAsync(edited);
            LogService?.Warn($"[VisionMaster 调试] 用户[{CurrentUserName}] 保存 VisionMaster 配置：{(result.Success ? result.Message : "失败，" + result.Message)}", "操作日志");
            MessageService.ShowMessage(result.Success ? result.Message : "配置未保存：" + result.Message);
        }
        catch (Exception ex)
        {
            MessageService.ShowMessage("应用配置异常：" + ex.Message);
        }
        finally
        {
            IsBusy = false;
            ReloadInstances();
        }
    }

    // ══════════ 图片 ══════════

    private void OpenImage()
    {
        var dlg = new OpenFileDialog { Title = "选择图片", Filter = ImageHelper.FileFilter };
        if (dlg.ShowDialog() != true) return;
        _files.Clear();
        _files.Add(dlg.FileName);
        _fileIndex = 0;
        LoadCurrentFile();
    }

    private void OpenFolder()
    {
        var dlg = new OpenFolderDialog { Title = "选择图片文件夹" };
        if (dlg.ShowDialog() != true) return;
        var files = Directory.EnumerateFiles(dlg.FolderName)
            .Where(f => ImageHelper.Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files.Count == 0) { MessageService.ShowMessage("文件夹里没有 bmp / png / jpg / tif 图片。"); return; }
        _files.Clear();
        _files.AddRange(files);
        _fileIndex = 0;
        LoadCurrentFile();
    }

    private async Task StepImageAsync(int delta)
    {
        if (_files.Count == 0) return;
        _fileIndex = (_fileIndex + delta + _files.Count) % _files.Count;
        if (LoadCurrentFile() && RunOnNext && CanRun) await RunOnceAsync(fromUser: true);
    }

    private bool LoadCurrentFile()
    {
        PrevCommand.RaiseCanExecuteChanged();
        NextCommand.RaiseCanExecuteChanged();
        if (_fileIndex < 0 || _fileIndex >= _files.Count) return false;
        var path = _files[_fileIndex];
        ImageIndexText = $"{_fileIndex + 1}/{_files.Count}  {Path.GetFileName(path)}";
        try
        {
            var (img, display) = ImageHelper.Load(path);
            _currentImage = img;
            DisplayImage = display;
            ClearOverlays();
            return true;
        }
        catch (Exception ex)
        {
            _currentImage = null;
            MessageService.ShowMessage($"读取图片失败（{path}）：{ex.Message}");
            return false;
        }
    }

    // ══════════ 执行 ══════════

    private VisionMasterRequest? BuildRequest(out string? error)
    {
        error = null;
        var proc = _selectedProcedure!;
        VisionImage? image = null;
        if (AcceptsImage)
        {
            image = _currentImage;
            if (image == null) { error = "这个流程需要程序传图，请先打开图片。"; return null; }
        }
        return new VisionMasterRequest
        {
            ProcedureName = proc.Name,
            Timeout = TimeSpan.FromMilliseconds(TimeoutMs),
            Image = image,
            ImageSourceModule = image == null ? null : _selectedImageSource?.ModuleName,
            OutputModules = Modules.Where(m => m.IsChecked).Select(m => m.Name).ToList(),
            OutputImages = ImageOutputs.Where(m => m.IsChecked).Select(m => m.Name).ToList(),
        };
    }

    private async Task<VisionMasterResult?> RunOnceAsync(bool fromUser, CancellationToken token = default)
    {
        var inst = _selectedInstance;
        if (inst == null || _selectedProcedure == null) return null;
        if (fromUser && !Allowed("执行 VisionMaster 流程")) return null;
        var request = BuildRequest(out var error);
        if (request == null) { if (fromUser) MessageService.ShowMessage(error!); return null; }

        if (fromUser) IsBusy = true;
        try
        {
            var result = await inst.RunAsync(request, token);
            if (!_destroyed) ShowResult(result);
            return result;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            ResultSummary = "执行异常：" + ex.Message;
            ResultBrush = FailBrush;
            return null;
        }
        finally
        {
            if (fromUser) IsBusy = false;
        }
    }

    private void ShowResult(VisionMasterResult r)
    {
        ResultSummary = (r.Success ? "成功" : $"失败（{KindText(r.FailureKind)}）") +
                        $"    耗时 {r.ElapsedTime.TotalMilliseconds:0.0} ms" +
                        (r.IsSimulated ? "    仿真" : "") +
                        (r.Success || string.IsNullOrEmpty(r.ErrorMessage) ? "" : $"    {r.ErrorMessage}");
        ResultBrush = r.Success ? OkBrush : FailBrush;
        SegmentText = r.SegmentTimings.Count == 0 ? "" : string.Join("  ", r.SegmentTimings.Select(kv => $"{kv.Key} {kv.Value:0.0}"));
        ModuleErrorText = string.Join("；", r.ModuleErrors.Select(e => e.ToString()));

        Rows.Clear();
        foreach (var row in ResultFormatter.BuildRows(r)) Rows.Add(row);

        // 相机模式没有传入的图：用取回的第一张图当底图
        if (!AcceptsImage)
        {
            var first = r.IconicOutputs.Values.OfType<VisionImage>().FirstOrDefault();
            DisplayImage = first == null ? null : ImageHelper.ToDisplay(first);
        }

        Overlays.Clear();
        double pr = Math.Max(2, Math.Max(ImageWidth, ImageHeight) / 250.0);
        foreach (var o in ResultFormatter.BuildOverlays(r, pr)) Overlays.Add(o);
        _selectedRow = null;
        RaisePropertyChanged(nameof(SelectedRow));
    }

    private void ClearOverlays()
    {
        Overlays.Clear();
        Rows.Clear();
        ResultSummary = "尚未执行";
        ResultBrush = OffBrush;
        SegmentText = ModuleErrorText = "";
    }

    private void ToggleContinuous()
    {
        if (IsContinuous) { StopContinuous(); return; }
        if (!Allowed("连续执行 VisionMaster 流程")) return;
        var request = BuildRequest(out var error);
        if (request == null) { MessageService.ShowMessage(error!); return; }
        LogService?.Info($"[VisionMaster 调试] 用户[{CurrentUserName}] 开始连续执行「{_selectedProcedure?.Name}」", "操作日志");
        _continuousCts = new CancellationTokenSource();
        IsContinuous = true;
        _ = ContinuousLoopAsync(_continuousCts.Token);
    }

    private async Task ContinuousLoopAsync(CancellationToken token)
    {
        int count = 0, ok = 0;
        double sum = 0, max = 0;
        StatsText = "";
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (_files.Count > 1 && AcceptsImage && count > 0)
                {
                    _fileIndex = (_fileIndex + 1) % _files.Count;
                    if (!LoadCurrentFile()) break;
                }
                var r = await RunOnceAsync(fromUser: false, token);
                if (r == null) break;
                count++;
                if (r.Success) ok++;
                double ms = r.ElapsedTime.TotalMilliseconds;
                sum += ms;
                max = Math.Max(max, ms);
                StatsText = $"已执行 {count} 次，成功 {ok}（{100.0 * ok / count:0.#}%），平均 {sum / count:0.0} ms，最大 {max:0.0} ms";
                // 超时 / 未就绪时停下，别在 worker 重启期间一直刷失败
                if (r.FailureKind is VisionMasterFailureKind.Timeout or VisionMasterFailureKind.NotReady or VisionMasterFailureKind.InvalidRequest) break;
                await Task.Delay(IntervalMs, token);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (!_destroyed) IsContinuous = false;
        }
    }

    private void StopContinuous()
    {
        if (_continuousCts == null) return;
        try { _continuousCts.Cancel(); } catch (ObjectDisposedException) { }
        _continuousCts.Dispose();
        _continuousCts = null;
        IsContinuous = false;
    }

    // ══════════ 工具 ══════════

    /// <summary>运行 / 初始化 / 复位中：非超级用户拒绝；超级用户确认后放行（与调试页守卫一致）。</summary>
    private bool Allowed(string action)
    {
        if (_master == null) return true;
        MachineState state;
        try { state = _master.CurrentState; } catch { return true; }
        if (Array.IndexOf(BlockedStates, state) < 0) return true;

        bool superUser = _users?.IsAuthorized(UserLevel.SuperUser) == true;
        if (!superUser)
        {
            MessageService.ShowMessage($"设备当前处于【{state}】状态，禁止在调试页{action}（工站可能正在使用这个实例）。\n请先停止设备后再操作。",
                "操作受限", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        bool confirmed = false;
        MessageService.ShowMessage($"设备当前处于【{state}】状态，工站可能正在使用这个实例。\n\n此时{action}会打断或拖慢生产中的视觉执行，确定继续吗？",
            "超级用户确认", MessageBoxButton.YesNo, MessageBoxImage.Warning, r => confirmed = r == ButtonResult.Yes);
        if (confirmed) LogService?.Warn($"[VisionMaster 调试] 超级用户[{CurrentUserName}] 在机台【{state}】状态下确认执行：{action}", "操作日志");
        return confirmed;
    }

    private void RaiseCommands()
    {
        StartCommand.RaiseCanExecuteChanged();
        RestartCommand.RaiseCanExecuteChanged();
        SettingsCommand.RaiseCanExecuteChanged();
        RefreshSolutionCommand.RaiseCanExecuteChanged();
        RunCommand.RaiseCanExecuteChanged();
        ContinuousCommand.RaiseCanExecuteChanged();
    }

    private static string ModeText(ImageSourceMode m) => m switch
    {
        ImageSourceMode.Sdk => "SDK（程序传图）",
        ImageSourceMode.LocalImage => "本地图像（程序传图）",
        ImageSourceMode.Camera => "相机（软触发）",
        _ => "未识别",
    };

    private static string KindText(VisionMasterFailureKind k) => k switch
    {
        VisionMasterFailureKind.ImageAcquireFailed => "取图失败",
        VisionMasterFailureKind.AlgorithmFailed => "算法失败",
        VisionMasterFailureKind.Timeout => "超时",
        VisionMasterFailureKind.NotReady => "未就绪",
        VisionMasterFailureKind.InvalidRequest => "请求不合法",
        _ => k.ToString(),
    };

    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    private static T? TryResolve<T>(IContainerProvider container) where T : class
    {
        try { return container.Resolve<T>(); }
        catch { return null; }
    }

    /// <summary>离开页面：停定时器、停连续执行、退订事件。</summary>
    public override void Destroy()
    {
        _destroyed = true;
        _timer.Stop();
        StopContinuous();
        if (_manager != null) _manager.InstancesChanged -= OnInstancesChanged;
        base.Destroy();
    }
}
